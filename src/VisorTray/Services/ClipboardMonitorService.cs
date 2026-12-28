using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VisorTray.Core.Abstractions;
using VisorTray.Core.Clipboard;
using VisorTray.Native;

namespace VisorTray.Services;

/// <summary>
/// Event-driven Win32 AddClipboardFormatListener service that stores text, colour codes,
/// screenshots/images, and file drops in local SQLite while honoring Windows clipboard privacy
/// formats (password managers are never stored).
/// </summary>
internal sealed class ClipboardMonitorService : IDisposable
{
    private readonly SqliteClipboardHistoryStore _store;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _pruneTimer;

    private readonly uint _fmtExcludeMonitor;
    private readonly uint _fmtCanIncludeHistory;
    private readonly uint _fmtViewerIgnore;
    private readonly uint _fmtConcealed;
    private readonly uint _fmtPassword;

    private HwndSource? _hwndSource;
    private nint _hwnd;
    private bool _listening;
    private bool _enabled = true;
    private int _retentionHours = 168;
    private DateTimeOffset _suppressSelfCopyUntilUtc = DateTimeOffset.MinValue;
    private bool _disposed;

    public SqliteClipboardHistoryStore Store => _store;
    public event EventHandler? HistoryChanged;

    public ClipboardMonitorService(SqliteClipboardHistoryStore store, Dispatcher dispatcher)
    {
        _store = store;
        _dispatcher = dispatcher;

        _fmtExcludeMonitor = NativeMethods.RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing");
        _fmtCanIncludeHistory = NativeMethods.RegisterClipboardFormatW("CanIncludeInClipboardHistory");
        _fmtViewerIgnore = NativeMethods.RegisterClipboardFormatW("Clipboard Viewer Ignore");
        _fmtConcealed = NativeMethods.RegisterClipboardFormatW("org.nspasteboard.ConcealedType");
        _fmtPassword = NativeMethods.RegisterClipboardFormatW("Password");

        _pruneTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromHours(1)
        };
        _pruneTimer.Tick += (_, _) => _ = PruneAsync();
    }

    public void Attach(HwndSource hwndSource, bool enabled, int retentionHours)
    {
        Detach();
        _hwndSource = hwndSource;
        _hwnd = hwndSource.Handle;
        _enabled = enabled;
        _retentionHours = retentionHours;

        _hwndSource.AddHook(WndProc);
        if (_hwnd != 0 && NativeMethods.AddClipboardFormatListener(_hwnd))
        {
            _listening = true;
        }

        _pruneTimer.Start();
        _ = PruneAsync();
    }

    public void Configure(bool enabled, int retentionHours)
    {
        bool retentionChanged = _retentionHours != retentionHours;
        _enabled = enabled;
        _retentionHours = retentionHours;

        if (retentionChanged)
        {
            _ = PruneAsync();
        }
    }

    public async Task PruneAsync()
    {
        if (_disposed || _retentionHours <= 0)
        {
            return;
        }

        try
        {
            int removed = await _store.PruneExpiredAsync(TimeSpan.FromHours(_retentionHours));
            if (removed > 0)
            {
                HistoryChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Clipboard.Prune", ex);
        }
    }

    public bool CopyEntryToClipboard(ClipboardEntry entry)
    {
        try
        {
            _suppressSelfCopyUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(600);

            switch (entry.Kind)
            {
                case ClipboardItemKind.Text:
                case ClipboardItemKind.Color:
                    string text = entry.FullText ?? entry.TextPreview ?? string.Empty;
                    System.Windows.Clipboard.SetText(text);
                    return true;

                case ClipboardItemKind.FileDrop:
                    string[] paths = (entry.FullText ?? string.Empty)
                        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Where(p => File.Exists(p) || Directory.Exists(p))
                        .ToArray();
                    if (paths.Length > 0)
                    {
                        var dropList = new StringCollection();
                        dropList.AddRange(paths);
                        System.Windows.Clipboard.SetFileDropList(dropList);
                        return true;
                    }

                    if (!string.IsNullOrWhiteSpace(entry.FullText))
                    {
                        System.Windows.Clipboard.SetText(entry.FullText);
                        return true;
                    }

                    return false;

                case ClipboardItemKind.Image:
                    if (!string.IsNullOrWhiteSpace(entry.PayloadPath) && File.Exists(entry.PayloadPath))
                    {
                        byte[] bytes = File.ReadAllBytes(entry.PayloadPath);
                        using var ms = new MemoryStream(bytes);
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                        bmp.Freeze();
                        System.Windows.Clipboard.SetImage(bmp);
                        return true;
                    }

                    return false;

                default:
                    return false;
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Clipboard.Restore", ex);
            return false;
        }
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeMethods.WmClipboardUpdate && _enabled && !_disposed)
        {
            if (DateTimeOffset.UtcNow < _suppressSelfCopyUntilUtc)
            {
                return nint.Zero;
            }

            _ = CaptureClipboardWithRetryAsync();
        }

        return nint.Zero;
    }

    private async Task CaptureClipboardWithRetryAsync()
    {
        // Brief delay lets the copying app finish releasing OpenClipboard
        await Task.Delay(65);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (_disposed || !_enabled)
            {
                return;
            }

            if (DateTimeOffset.UtcNow < _suppressSelfCopyUntilUtc)
            {
                return;
            }

            try
            {
                ClipboardEntry? captured = await _dispatcher.InvokeAsync(TryCaptureOnUiThread);
                if (captured is not null)
                {
                    await _store.AddAsync(captured);
                    HistoryChanged?.Invoke(this, EventArgs.Empty);
                }

                return;
            }
            catch (COMException)
            {
                await Task.Delay(60);
            }
            catch (Exception ex)
            {
                CrashLogger.Log("Clipboard.Capture", ex);
                return;
            }
        }
    }

    private ClipboardEntry? TryCaptureOnUiThread()
    {
        if (ShouldExcludeForPrivacy())
        {
            return null;
        }

        string? sourceApp = TryGetForegroundProcessName();

        // 1. File drop (CF_HDROP)
        if (System.Windows.Clipboard.ContainsFileDropList())
        {
            StringCollection? files = System.Windows.Clipboard.GetFileDropList();
            if (files is not null && files.Count > 0)
            {
                var list = new List<string>(files.Count);
                foreach (string? f in files)
                {
                    if (!string.IsNullOrWhiteSpace(f))
                    {
                        list.Add(f);
                    }
                }

                if (list.Count > 0)
                {
                    string joined = string.Join("\n", list);
                    string firstName = Path.GetFileName(list[0].TrimEnd('\\', '/'));
                    string preview = list.Count == 1
                        ? firstName
                        : $"{list.Count} files · {firstName} + {list.Count - 1} more";

                    return new ClipboardEntry(
                        Id: string.Empty,
                        Kind: ClipboardItemKind.FileDrop,
                        TextPreview: preview,
                        ContentHash: SqliteClipboardHistoryStore.ComputeTextHash("FILES|" + joined),
                        CapturedUtc: DateTimeOffset.UtcNow,
                        IsPinned: false,
                        SourceApp: sourceApp,
                        FullText: joined,
                        ExtraMeta: list.Count == 1 ? "1 file" : $"{list.Count} files");
                }
            }
        }

        // 2. Image / Screenshot
        if (System.Windows.Clipboard.ContainsImage())
        {
            BitmapSource? image = System.Windows.Clipboard.GetImage();
            if (image is not null && image.PixelWidth > 0 && image.PixelHeight > 0)
            {
                byte[] pngBytes = EncodePng(image);
                if (pngBytes.Length > 0)
                {
                    string hash = SqliteClipboardHistoryStore.ComputeSha256Hex(pngBytes);
                    string savedPath = _store.SaveImagePayload(hash, pngBytes);
                    string dims = $"{image.PixelWidth}×{image.PixelHeight}";

                    return new ClipboardEntry(
                        Id: string.Empty,
                        Kind: ClipboardItemKind.Image,
                        TextPreview: $"Image ({dims})",
                        ContentHash: hash,
                        CapturedUtc: DateTimeOffset.UtcNow,
                        IsPinned: false,
                        PayloadPath: savedPath,
                        SourceApp: sourceApp,
                        ExtraMeta: dims);
                }
            }
        }

        // 3. Text & Colour codes
        if (System.Windows.Clipboard.ContainsText())
        {
            string text = System.Windows.Clipboard.GetText();
            if (!string.IsNullOrWhiteSpace(text))
            {
                // Cap stored text at 256 KB so massive copies never bloat SQLite
                string storedText = text.Length > 262_144 ? text[..262_144] : text;
                string singleLinePreview = CollapsePreview(storedText, 140);

                if (ClipboardColorDetector.TryParseColor(storedText, out string normalizedHex))
                {
                    return new ClipboardEntry(
                        Id: string.Empty,
                        Kind: ClipboardItemKind.Color,
                        TextPreview: storedText.Trim(),
                        ContentHash: SqliteClipboardHistoryStore.ComputeTextHash("COLOR|" + storedText.Trim()),
                        CapturedUtc: DateTimeOffset.UtcNow,
                        IsPinned: false,
                        SourceApp: sourceApp,
                        FullText: storedText.Trim(),
                        ExtraMeta: normalizedHex);
                }

                return new ClipboardEntry(
                    Id: string.Empty,
                    Kind: ClipboardItemKind.Text,
                    TextPreview: singleLinePreview,
                    ContentHash: SqliteClipboardHistoryStore.ComputeTextHash("TEXT|" + storedText),
                    CapturedUtc: DateTimeOffset.UtcNow,
                    IsPinned: false,
                    SourceApp: sourceApp,
                    FullText: storedText,
                    ExtraMeta: $"{storedText.Length} chars");
            }
        }

        return null;
    }

    private bool ShouldExcludeForPrivacy()
    {
        if ((_fmtExcludeMonitor != 0 && NativeMethods.IsClipboardFormatAvailable(_fmtExcludeMonitor)) ||
            (_fmtViewerIgnore != 0 && NativeMethods.IsClipboardFormatAvailable(_fmtViewerIgnore)) ||
            (_fmtConcealed != 0 && NativeMethods.IsClipboardFormatAvailable(_fmtConcealed)) ||
            (_fmtPassword != 0 && NativeMethods.IsClipboardFormatAvailable(_fmtPassword)))
        {
            return true;
        }

        if (_fmtCanIncludeHistory != 0 && NativeMethods.IsClipboardFormatAvailable(_fmtCanIncludeHistory))
        {
            if (NativeMethods.OpenClipboard(_hwnd))
            {
                try
                {
                    nint handle = NativeMethods.GetClipboardData(_fmtCanIncludeHistory);
                    if (handle != nint.Zero)
                    {
                        nint ptr = NativeMethods.GlobalLock(handle);
                        if (ptr != nint.Zero)
                        {
                            try
                            {
                                nuint size = NativeMethods.GlobalSize(handle);
                                if (size >= 4)
                                {
                                    int allowed = Marshal.ReadInt32(ptr);
                                    if (allowed == 0)
                                    {
                                        return true;
                                    }
                                }
                            }
                            finally
                            {
                                NativeMethods.GlobalUnlock(handle);
                            }
                        }
                    }
                }
                finally
                {
                    NativeMethods.CloseClipboard();
                }
            }
        }

        return false;
    }

    private static byte[] EncodePng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static string CollapsePreview(string text, int maxLen)
    {
        string normalized = text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ').Trim();
        while (normalized.Contains("  ", StringComparison.Ordinal))
        {
            normalized = normalized.Replace("  ", " ", StringComparison.Ordinal);
        }

        return normalized.Length <= maxLen ? normalized : normalized[..(maxLen - 1)] + "…";
    }

    private static string? TryGetForegroundProcessName()
    {
        try
        {
            nint fg = NativeMethods.GetForegroundWindow();
            if (fg == nint.Zero)
            {
                return null;
            }

            NativeMethods.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0)
            {
                return null;
            }

            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    public void Detach()
    {
        _pruneTimer.Stop();

        if (_listening && _hwnd != 0)
        {
            NativeMethods.RemoveClipboardFormatListener(_hwnd);
            _listening = false;
        }

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        _hwnd = 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Detach();
    }
}
