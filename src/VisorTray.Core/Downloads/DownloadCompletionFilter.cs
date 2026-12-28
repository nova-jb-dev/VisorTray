namespace VisorTray.Core.Downloads;

public sealed record CompletedDownloadInfo(
    string FilePath,
    string FileName,
    long SizeBytes,
    DateTimeOffset CompletedUtc);

/// <summary>
/// Pure-C# filter that ignores incomplete browser downloads and temporary/system files
/// so the Downloads Watcher peek only triggers when a real download completes.
/// </summary>
public static class DownloadCompletionFilter
{
    private static readonly HashSet<string> IgnoredExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".crdownload",
        ".part",
        ".partial",
        ".tmp",
        ".temp",
        ".opdownload",
        ".download",
        ".filepart",
        ".!ut",
        ".!qb",
        ".aria2",
        ".bc!",
        ".unconfirmed",
        ".zone",
        ".lnk"
    };

    private static readonly HashSet<string> IgnoredExactNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop.ini",
        "thumbs.db",
        ".ds_store"
    };

    public static bool IsEligibleFileName(string? filePathOrName)
    {
        if (string.IsNullOrWhiteSpace(filePathOrName))
        {
            return false;
        }

        string fileName = Path.GetFileName(filePathOrName.Trim());
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        if (fileName.StartsWith('.') || fileName.StartsWith("~$", StringComparison.Ordinal))
        {
            return false;
        }

        if (IgnoredExactNames.Contains(fileName))
        {
            return false;
        }

        // Chromium temporary downloads sometimes appear as "Unconfirmed 123456.crdownload" or ".tmp"
        if (fileName.StartsWith("Unconfirmed ", StringComparison.OrdinalIgnoreCase) &&
            fileName.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string ext = Path.GetExtension(fileName);
        if (!string.IsNullOrEmpty(ext) && IgnoredExtensions.Contains(ext))
        {
            return false;
        }

        // Reject double-extension temp files like "archive.zip.part" or "video.mp4.tmp"
        if (fileName.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith(".opdownload", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }
}

/// <summary>
/// Prevents duplicate download peeks when FileSystemWatcher emits rapid Created/Changed/Renamed
/// bursts for the same finalized download file.
/// </summary>
public sealed class DownloadNotificationDeduplicator
{
    private readonly TimeSpan _cooldown;
    private readonly Dictionary<string, DateTimeOffset> _recent = new(StringComparer.OrdinalIgnoreCase);

    public DownloadNotificationDeduplicator(TimeSpan? cooldown = null)
    {
        _cooldown = cooldown ?? TimeSpan.FromSeconds(12);
    }

    public bool ShouldNotify(string filePath, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        string normalized = filePath.Trim();
        PruneExpired(nowUtc);

        if (_recent.TryGetValue(normalized, out DateTimeOffset lastUtc) &&
            (nowUtc - lastUtc) < _cooldown)
        {
            return false;
        }

        _recent[normalized] = nowUtc;
        return true;
    }

    public void Reset() => _recent.Clear();

    private void PruneExpired(DateTimeOffset nowUtc)
    {
        if (_recent.Count == 0)
        {
            return;
        }

        var expired = _recent
            .Where(kv => (nowUtc - kv.Value) >= _cooldown)
            .Select(kv => kv.Key)
            .ToList();

        foreach (string key in expired)
        {
            _recent.Remove(key);
        }
    }
}
