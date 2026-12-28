using System.Text.Json;
using VisorTray.Core.Abstractions;

namespace VisorTray.Core.Shelf;

/// <summary>
/// Stages copies of dropped files/folders inside %LOCALAPPDATA%\VisorTray\shelf
/// while preserving exact filenames (under per-item ID folders) and leaving originals untouched.
/// </summary>
public sealed class LocalFileShelfStore : IFileShelfStore
{
    private const long MaxFolderCopyBytes = 500L * 1024 * 1024; // 500 MB safety guard for folder drops
    private const int MaxFolderCopyFiles = 1000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<ShelfItem> _items = new();
    private bool _loaded;

    public string RootDirectory { get; }
    private string IndexPath => Path.Combine(RootDirectory, "shelf.json");

    public LocalFileShelfStore(string? rootDirectory = null)
    {
        RootDirectory = string.IsNullOrWhiteSpace(rootDirectory)
            ? GetDefaultShelfDirectory()
            : rootDirectory;
    }

    public static string GetDefaultShelfDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local",
                "share");
        }

        return Path.Combine(localAppData, "VisorTray", "shelf");
    }

    public async Task<IReadOnlyList<ShelfItem>> GetItemsAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureLoadedLocked();
            PruneMissingEntriesLocked();
            return _items.ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ShelfItem> StageFileAsync(string sourceFilePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath))
        {
            throw new ArgumentException("Source path cannot be empty.", nameof(sourceFilePath));
        }

        string fullSource = Path.GetFullPath(sourceFilePath);
        bool isFile = File.Exists(fullSource);
        bool isDir = !isFile && Directory.Exists(fullSource);

        if (!isFile && !isDir)
        {
            throw new FileNotFoundException("Source file or folder does not exist.", fullSource);
        }

        Directory.CreateDirectory(RootDirectory);

        string id = Guid.NewGuid().ToString("N")[..12];
        string itemDir = Path.Combine(RootDirectory, id);
        Directory.CreateDirectory(itemDir);

        string displayName = Path.GetFileName(fullSource.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(displayName))
        {
            displayName = "staged-item";
        }

        string stagedPath = Path.Combine(itemDir, displayName);
        long sizeBytes;

        try
        {
            if (isFile)
            {
                await Task.Run(() => File.Copy(fullSource, stagedPath, overwrite: true), cancellationToken);
                sizeBytes = new FileInfo(stagedPath).Length;
            }
            else
            {
                sizeBytes = await Task.Run(() => CopyDirectoryWithLimits(fullSource, stagedPath, cancellationToken), cancellationToken);
            }
        }
        catch
        {
            TryDeleteDirectory(itemDir);
            throw;
        }

        var item = new ShelfItem(
            Id: id,
            DisplayName: displayName,
            StagedPath: stagedPath,
            OriginalPath: fullSource,
            SizeBytes: sizeBytes,
            AddedUtc: DateTimeOffset.UtcNow);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureLoadedLocked();
            _items.Insert(0, item);
            SaveIndexLocked();
            return item;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RemoveAsync(string id, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        string? dirToDelete = null;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureLoadedLocked();
            int index = _items.FindIndex(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                ShelfItem removed = _items[index];
                _items.RemoveAt(index);
                dirToDelete = GetItemContainerDirectory(removed);
                SaveIndexLocked();
            }
        }
        finally
        {
            _gate.Release();
        }

        if (dirToDelete is not null)
        {
            await Task.Run(() => TryDeleteDirectory(dirToDelete), cancellationToken);
        }
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        List<string> dirsToDelete;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureLoadedLocked();
            dirsToDelete = _items
                .Select(GetItemContainerDirectory)
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            _items.Clear();
            SaveIndexLocked();
        }
        finally
        {
            _gate.Release();
        }

        await Task.Run(() =>
        {
            foreach (string dir in dirsToDelete)
            {
                TryDeleteDirectory(dir);
            }

            // Also clean up any orphaned staging subdirectories left behind from interrupted runs
            if (Directory.Exists(RootDirectory))
            {
                foreach (string subDir in Directory.GetDirectories(RootDirectory))
                {
                    TryDeleteDirectory(subDir);
                }
            }
        }, cancellationToken);
    }

    public async Task<int> PruneExpiredAsync(TimeSpan maxAge, CancellationToken cancellationToken = default)
    {
        if (maxAge <= TimeSpan.Zero)
        {
            return 0;
        }

        DateTimeOffset cutoff = DateTimeOffset.UtcNow - maxAge;
        List<string> dirsToDelete = new();
        int removedCount;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureLoadedLocked();
            var expired = _items.Where(i => i.AddedUtc < cutoff).ToList();
            removedCount = expired.Count;

            if (removedCount > 0)
            {
                foreach (var item in expired)
                {
                    _items.Remove(item);
                    string? dir = GetItemContainerDirectory(item);
                    if (!string.IsNullOrWhiteSpace(dir))
                    {
                        dirsToDelete.Add(dir);
                    }
                }

                SaveIndexLocked();
            }
        }
        finally
        {
            _gate.Release();
        }

        if (dirsToDelete.Count > 0)
        {
            await Task.Run(() =>
            {
                foreach (string dir in dirsToDelete)
                {
                    TryDeleteDirectory(dir);
                }
            }, cancellationToken);
        }

        return removedCount;
    }

    public static string FormatRetentionLabel(int hours) => hours switch
    {
        <= 0 => "Off",
        6 => "6h",
        24 => "24h",
        168 => "7d",
        720 => "30d",
        _ => $"{hours}h"
    };

    public static string FormatFileSize(long bytes)
    {
        if (bytes < 0) bytes = 0;
        if (bytes < 1024) return $"{bytes} B";

        double kb = bytes / 1024.0;
        if (kb < 1024.0) return $"{kb:0.#} KB";

        double mb = kb / 1024.0;
        if (mb < 1024.0) return $"{mb:0.#} MB";

        double gb = mb / 1024.0;
        return $"{gb:0.##} GB";
    }

    private void EnsureLoadedLocked()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        _items.Clear();

        try
        {
            if (!File.Exists(IndexPath))
            {
                return;
            }

            string json = File.ReadAllText(IndexPath);
            var deserialized = JsonSerializer.Deserialize<List<ShelfItem>>(json, JsonOptions);
            if (deserialized is not null)
            {
                _items.AddRange(deserialized);
            }
        }
        catch
        {
            // Recover cleanly if index is corrupt
            _items.Clear();
        }
    }

    private void PruneMissingEntriesLocked()
    {
        int removed = _items.RemoveAll(i => !File.Exists(i.StagedPath) && !Directory.Exists(i.StagedPath));
        if (removed > 0)
        {
            SaveIndexLocked();
        }
    }

    private void SaveIndexLocked()
    {
        Directory.CreateDirectory(RootDirectory);
        string json = JsonSerializer.Serialize(_items, JsonOptions);
        string temp = $"{IndexPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, json);
            File.Move(temp, IndexPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch { /* ignore */ }
            }
        }
    }

    private string? GetItemContainerDirectory(ShelfItem item)
    {
        string? parent = Path.GetDirectoryName(item.StagedPath);
        if (string.IsNullOrWhiteSpace(parent))
        {
            return null;
        }

        string fullRoot = Path.GetFullPath(RootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullParent = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // Safety guard: never delete anything outside RootDirectory
        return fullParent.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? fullParent
            : null;
    }

    private static long CopyDirectoryWithLimits(string sourceDir, string targetDir, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(targetDir);
        long totalBytes = 0;
        int fileCount = 0;

        var stack = new Stack<(string Src, string Dst)>();
        stack.Push((sourceDir, targetDir));

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (src, dst) = stack.Pop();
            Directory.CreateDirectory(dst);

            foreach (string file in Directory.GetFiles(src))
            {
                cancellationToken.ThrowIfCancellationRequested();
                fileCount++;
                if (fileCount > MaxFolderCopyFiles)
                {
                    throw new InvalidOperationException($"Folder exceeds the {MaxFolderCopyFiles}-file shelf staging limit.");
                }

                long len = new FileInfo(file).Length;
                totalBytes += len;
                if (totalBytes > MaxFolderCopyBytes)
                {
                    throw new InvalidOperationException("Folder exceeds the 500 MB shelf staging limit.");
                }

                string destFile = Path.Combine(dst, Path.GetFileName(file));
                File.Copy(file, destFile, overwrite: true);
            }

            foreach (string subDir in Directory.GetDirectories(src))
            {
                string destSubDir = Path.Combine(dst, Path.GetFileName(subDir));
                stack.Push((subDir, destSubDir));
            }
        }

        return totalBytes;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }
}
