namespace VisorTray.Core.Abstractions;

public enum ClipboardItemKind
{
    Text,
    Image,
    FileDrop,
    Color
}

public sealed record ClipboardEntry(
    string Id,
    ClipboardItemKind Kind,
    string? TextPreview,
    string ContentHash,
    DateTimeOffset CapturedUtc,
    bool IsPinned,
    string? PayloadPath = null,
    string? SourceApp = null,
    string? FullText = null,
    string? ExtraMeta = null);

public interface IClipboardHistoryStore
{
    Task<ClipboardEntry> AddAsync(ClipboardEntry entry, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ClipboardEntry>> QueryAsync(string? search = null, int limit = 100, CancellationToken cancellationToken = default);
    Task SetPinnedAsync(string id, bool pinned, CancellationToken cancellationToken = default);
    Task DeleteAsync(string id, CancellationToken cancellationToken = default);
    Task ClearUnpinnedAsync(CancellationToken cancellationToken = default);
    Task<int> PruneExcessUnpinnedAsync(int maxUnpinnedItems, CancellationToken cancellationToken = default);
}
