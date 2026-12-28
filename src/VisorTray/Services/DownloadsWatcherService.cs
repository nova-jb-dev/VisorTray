using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using VisorTray.Core.Downloads;

namespace VisorTray.Services;

/// <summary>
/// Watches the Windows Known Folder "Downloads" for newly completed files
/// (filtering out incomplete browser temp files like .crdownload / .part / .tmp
/// until finalized and unlocked) and raises DownloadCompleted on the UI thread.
/// </summary>
internal sealed class DownloadsWatcherService : IDisposable
{
    private static readonly Guid FolderIdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");

    private readonly Dispatcher _dispatcher;
    private readonly DownloadNotificationDeduplicator _deduplicator = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _pendingChecks = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    private FileSystemWatcher? _watcher;
    private bool _enabled;
    private volatile bool _disposed;

    public string DownloadsPath { get; }
    public event EventHandler<CompletedDownloadInfo>? DownloadCompleted;

    public DownloadsWatcherService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        DownloadsPath = ResolveDownloadsFolderPath();
    }

    public void Configure(bool enabled)
    {
        if (_disposed)
        {
            return;
        }

        lock (_gate)
        {
            if (_enabled == enabled)
            {
                return;
            }

            _enabled = enabled;
            if (enabled)
            {
                StartWatcherLocked();
            }
            else
            {
                StopWatcherLocked();
            }
        }
    }

    private void StartWatcherLocked()
    {
        StopWatcherLocked();

        try
        {
            if (string.IsNullOrWhiteSpace(DownloadsPath) || !Directory.Exists(DownloadsPath))
            {
                return;
            }

            var watcher = new FileSystemWatcher(DownloadsPath)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 32768
            };

            watcher.Created += OnFileEvent;
            watcher.Renamed += OnRenamedEvent;
            watcher.Changed += OnFileEvent;
            watcher.Error += OnWatcherError;
            watcher.EnableRaisingEvents = true;

            _watcher = watcher;
        }
        catch (Exception ex)
        {
            CrashLogger.Log("DownloadsWatcher.Start", ex);
        }
    }

    private void StopWatcherLocked()
    {
        if (_watcher is not null)
        {
            try
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Created -= OnFileEvent;
                _watcher.Renamed -= OnRenamedEvent;
                _watcher.Changed -= OnFileEvent;
                _watcher.Error -= OnWatcherError;
                _watcher.Dispose();
            }
            catch
            {
                // Best-effort cleanup
            }

            _watcher = null;
        }

        CancelAllPendingChecks();
    }

    private void CancelAllPendingChecks()
    {
        foreach (string key in _pendingChecks.Keys.ToList())
        {
            if (_pendingChecks.TryRemove(key, out var cts))
            {
                try
                {
                    cts.Cancel();
                    cts.Dispose();
                }
                catch
                {
                    // Ignore
                }
            }
        }
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        if (_disposed || !_enabled)
        {
            return;
        }

        ScheduleCandidate(e.FullPath);
    }

    private void OnRenamedEvent(object sender, RenamedEventArgs e)
    {
        if (_disposed || !_enabled)
        {
            return;
        }

        // Browsers typically finalize downloads by renaming "*.crdownload" / "*.part" -> final name
        ScheduleCandidate(e.FullPath);
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        if (_disposed || !_enabled)
        {
            return;
        }

        // Recover gracefully if the watcher buffer overflowed
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_disposed)
            {
                return;
            }

            lock (_gate)
            {
                if (_enabled)
                {
                    StartWatcherLocked();
                }
            }
        });
    }

    private void ScheduleCandidate(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) ||
            !DownloadCompletionFilter.IsEligibleFileName(fullPath))
        {
            return;
        }

        var nextCts = new CancellationTokenSource();
        if (_pendingChecks.TryGetValue(fullPath, out var existing))
        {
            try { existing.Cancel(); existing.Dispose(); } catch { /* ignore */ }
        }

        _pendingChecks[fullPath] = nextCts;
        _ = WaitForFileStableAndNotifyAsync(fullPath, nextCts);
    }

    private async Task WaitForFileStableAndNotifyAsync(string fullPath, CancellationTokenSource cts)
    {
        CancellationToken ct = cts.Token;
        try
        {
            // Initial debounce for rapid write/rename bursts
            await Task.Delay(350, ct);

            long previousSize = -1;
            int stableChecks = 0;

            // Wait up to ~12 seconds for browser/downloader to release write lock and finish flushing
            for (int attempt = 0; attempt < 40; attempt++)
            {
                ct.ThrowIfCancellationRequested();

                if (!File.Exists(fullPath) || Directory.Exists(fullPath))
                {
                    return;
                }

                // Skip hidden/system files
                FileAttributes attrs = File.GetAttributes(fullPath);
                if (attrs.HasFlag(FileAttributes.Hidden) || attrs.HasFlag(FileAttributes.System))
                {
                    return;
                }

                if (TryInspectUnlockedFile(fullPath, out long currentSize))
                {
                    if (currentSize == previousSize && (currentSize > 0 || attempt >= 2))
                    {
                        stableChecks++;
                        if (stableChecks >= 1)
                        {
                            EmitIfNotDuplicate(fullPath, currentSize);
                            return;
                        }
                    }
                    else
                    {
                        previousSize = currentSize;
                        stableChecks = 0;
                    }
                }
                else
                {
                    previousSize = -1;
                    stableChecks = 0;
                }

                await Task.Delay(280, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer event or shutdown
        }
        catch
        {
            // File moved/deleted before settling — stay quiet
        }
        finally
        {
            if (_pendingChecks.TryGetValue(fullPath, out var current) && ReferenceEquals(current, cts))
            {
                _pendingChecks.TryRemove(fullPath, out _);
            }

            try { cts.Dispose(); } catch { /* ignore */ }
        }
    }

    private static bool TryInspectUnlockedFile(string path, out long sizeBytes)
    {
        sizeBytes = 0;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            sizeBytes = stream.Length;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void EmitIfNotDuplicate(string fullPath, long sizeBytes)
    {
        if (_disposed || !_enabled)
        {
            return;
        }

        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            if (!_deduplicator.ShouldNotify(fullPath, nowUtc))
            {
                return;
            }
        }

        string fileName = Path.GetFileName(fullPath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return;
        }

        var info = new CompletedDownloadInfo(fullPath, fileName, sizeBytes, nowUtc);
        _dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            if (!_disposed && _enabled)
            {
                DownloadCompleted?.Invoke(this, info);
            }
        });
    }

    private static string ResolveDownloadsFolderPath()
    {
        nint ptr = nint.Zero;
        try
        {
            Guid folderId = FolderIdDownloads;
            if (SHGetKnownFolderPath(ref folderId, 0, nint.Zero, out ptr) == 0 && ptr != nint.Zero)
            {
                string? knownPath = Marshal.PtrToStringUni(ptr);
                if (!string.IsNullOrWhiteSpace(knownPath))
                {
                    return knownPath;
                }
            }
        }
        catch
        {
            // Fall back to %USERPROFILE%\Downloads
        }
        finally
        {
            if (ptr != nint.Zero)
            {
                Marshal.FreeCoTaskMem(ptr);
            }
        }

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(profile)
            ? string.Empty
            : Path.Combine(profile, "Downloads");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_gate)
        {
            _enabled = false;
            StopWatcherLocked();
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(
        ref Guid rfid,
        uint dwFlags,
        nint hToken,
        out nint ppszPath);
}
