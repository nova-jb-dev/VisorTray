namespace VisorTray.Core.Abstractions;

public sealed record ShelfItem(
    string Id,
    string DisplayName,
    string StagedPath,
    string? OriginalPath,
    long SizeBytes,
    DateTimeOffset AddedUtc);

public interface IFileShelfStore
{
    Task<IReadOnlyList<ShelfItem>> GetItemsAsync(CancellationToken cancellationToken = default);
    Task<ShelfItem> StageFileAsync(string sourceFilePath, CancellationToken cancellationToken = default);
    Task RemoveAsync(string id, CancellationToken cancellationToken = default);
    Task ClearAsync(CancellationToken cancellationToken = default);
}
