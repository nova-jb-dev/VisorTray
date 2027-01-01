using VisorTray.Core.Abstractions;
using VisorTray.Core.Clipboard;
using Xunit;

namespace VisorTray.Tests;

public sealed class ClipboardHistoryTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public ClipboardHistoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"VisorTrayClipTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "clipboard.db");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("#38bdf8", "#38BDF8")]
    [InlineData("#0f0", "#00FF00")]
    [InlineData("#123456EE", "#123456")]
    [InlineData("rgb(56, 189, 248)", "#38BDF8")]
    [InlineData("rgba(255, 0, 128, 0.5)", "#FF0080")]
    [InlineData("hsl(120, 100%, 50%)", "#00FF00")]
    public void ColorDetector_ParsesValidColorFormats(string input, string expectedHex)
    {
        bool ok = ClipboardColorDetector.TryParseColor(input, out string hex);
        Assert.True(ok);
        Assert.Equal(expectedHex, hex);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello world")]
    [InlineData("#12345")]
    [InlineData("rgb(300, 0, 0)")]
    [InlineData("Issue #123456 in repo")]
    public void ColorDetector_RejectsNonColors(string input)
    {
        Assert.False(ClipboardColorDetector.TryParseColor(input, out _));
    }

    [Fact]
    public async Task SqliteStore_DeduplicatesPinsSearchesAndPrunesCorrectly()
    {
        var store = new SqliteClipboardHistoryStore(_dbPath);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        var oldUnpinned = await store.AddAsync(new ClipboardEntry(
            Id: string.Empty,
            Kind: ClipboardItemKind.Text,
            TextPreview: "Old note",
            ContentHash: SqliteClipboardHistoryStore.ComputeTextHash("Old note"),
            CapturedUtc: now.AddDays(-10),
            IsPinned: false,
            FullText: "Old note",
            SourceApp: "notepad"));

        var oldPinned = await store.AddAsync(new ClipboardEntry(
            Id: string.Empty,
            Kind: ClipboardItemKind.Text,
            TextPreview: "Important snippet",
            ContentHash: SqliteClipboardHistoryStore.ComputeTextHash("Important snippet"),
            CapturedUtc: now.AddDays(-10),
            IsPinned: false,
            FullText: "Important snippet",
            SourceApp: "Code"));
        await store.SetPinnedAsync(oldPinned.Id, true);

        // Re-adding same content deduplicates and keeps pinned flag
        var deduped = await store.AddAsync(new ClipboardEntry(
            Id: string.Empty,
            Kind: ClipboardItemKind.Text,
            TextPreview: "Important snippet",
            ContentHash: SqliteClipboardHistoryStore.ComputeTextHash("Important snippet"),
            CapturedUtc: now.AddDays(-9),
            IsPinned: false,
            FullText: "Important snippet"));
        Assert.Equal(oldPinned.Id, deduped.Id);
        Assert.True(deduped.IsPinned);

        var color = await store.AddAsync(new ClipboardEntry(
            Id: string.Empty,
            Kind: ClipboardItemKind.Color,
            TextPreview: "#38BDF8",
            ContentHash: SqliteClipboardHistoryStore.ComputeTextHash("COLOR|#38BDF8"),
            CapturedUtc: now,
            IsPinned: false,
            FullText: "#38BDF8",
            ExtraMeta: "#38BDF8"));

        // Pinned entry sorts first even though older than color entry
        var all = await store.QueryAsync();
        Assert.Equal(3, all.Count);
        Assert.Equal(oldPinned.Id, all[0].Id);
        Assert.Equal(color.Id, all[1].Id);

        // Search filter works case-insensitively
        var filtered = await store.QueryAsync("38bdf8");
        Assert.Single(filtered);
        Assert.Equal(ClipboardItemKind.Color, filtered[0].Kind);

        // Prune to 1 newest unpinned item deletes oldUnpinned, keeps oldPinned and fresh color
        int pruned = await store.PruneExcessUnpinnedAsync(maxUnpinnedItems: 1);
        Assert.Equal(1, pruned);

        var remaining = await store.QueryAsync();
        Assert.Equal(2, remaining.Count);
        Assert.DoesNotContain(remaining, e => e.Id == oldUnpinned.Id);
        Assert.Contains(remaining, e => e.Id == oldPinned.Id);
        Assert.Contains(remaining, e => e.Id == color.Id);

        // ClearUnpinned removes color, keeps pinned item
        await store.ClearUnpinnedAsync();
        var afterClear = await store.QueryAsync();
        Assert.Single(afterClear);
        Assert.Equal(oldPinned.Id, afterClear[0].Id);
    }

    [Fact]
    public async Task SqliteStore_PruneExcessUnpinned_KeepsNewestNAndAllPinned_AndDeletesOrphanedImages()
    {
        var store = new SqliteClipboardHistoryStore(_dbPath);
        DateTimeOffset baseTime = DateTimeOffset.UtcNow.AddMinutes(-30);

        // Add 2 pinned items (oldest timestamps)
        var pin1 = await store.AddAsync(new ClipboardEntry(
            Id: string.Empty,
            Kind: ClipboardItemKind.Text,
            TextPreview: "Pin 1",
            ContentHash: SqliteClipboardHistoryStore.ComputeTextHash("Pin 1"),
            CapturedUtc: baseTime.AddMinutes(1),
            IsPinned: true,
            FullText: "Pin 1"));

        var pin2 = await store.AddAsync(new ClipboardEntry(
            Id: string.Empty,
            Kind: ClipboardItemKind.Text,
            TextPreview: "Pin 2",
            ContentHash: SqliteClipboardHistoryStore.ComputeTextHash("Pin 2"),
            CapturedUtc: baseTime.AddMinutes(2),
            IsPinned: true,
            FullText: "Pin 2"));

        // Add oldest unpinned image (should be pruned + file deleted)
        byte[] oldImgBytes = [137, 80, 78, 71, 13, 10, 26, 10, 9, 8, 7];
        string oldImgHash = SqliteClipboardHistoryStore.ComputeSha256Hex(oldImgBytes);
        string oldImgPath = store.SaveImagePayload(oldImgHash, oldImgBytes);
        var oldImgEntry = await store.AddAsync(new ClipboardEntry(
            Id: string.Empty,
            Kind: ClipboardItemKind.Image,
            TextPreview: "Old image",
            ContentHash: oldImgHash,
            CapturedUtc: baseTime.AddMinutes(3),
            IsPinned: false,
            PayloadPath: oldImgPath));

        // Add 6 more unpinned text items (total 7 unpinned)
        var unpinnedIds = new List<string> { oldImgEntry.Id };
        for (int i = 1; i <= 6; i++)
        {
            var entry = await store.AddAsync(new ClipboardEntry(
                Id: string.Empty,
                Kind: ClipboardItemKind.Text,
                TextPreview: $"Item {i}",
                ContentHash: SqliteClipboardHistoryStore.ComputeTextHash($"Item {i}"),
                CapturedUtc: baseTime.AddMinutes(3 + i),
                IsPinned: false,
                FullText: $"Item {i}"));
            unpinnedIds.Add(entry.Id);
        }

        // Prune to Last 5 unpinned items -> removes oldImgEntry + Item 1 (2 items)
        int removed = await store.PruneExcessUnpinnedAsync(5);
        Assert.Equal(2, removed);
        Assert.False(File.Exists(oldImgPath));

        var remaining = await store.QueryAsync();
        Assert.Equal(7, remaining.Count); // 2 pinned + 5 newest unpinned
        Assert.Contains(remaining, e => e.Id == pin1.Id);
        Assert.Contains(remaining, e => e.Id == pin2.Id);
        Assert.DoesNotContain(remaining, e => e.Id == unpinnedIds[0]);
        Assert.DoesNotContain(remaining, e => e.Id == unpinnedIds[1]);
        for (int i = 2; i < unpinnedIds.Count; i++)
        {
            Assert.Contains(remaining, e => e.Id == unpinnedIds[i]);
        }
    }

    [Fact]
    public async Task SqliteStore_DeletesOrphanedImagePayloadWhenEntryDeleted()
    {
        var store = new SqliteClipboardHistoryStore(_dbPath);
        byte[] fakePng = [137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3];
        string hash = SqliteClipboardHistoryStore.ComputeSha256Hex(fakePng);
        string savedPath = store.SaveImagePayload(hash, fakePng);
        Assert.True(File.Exists(savedPath));

        var entry = await store.AddAsync(new ClipboardEntry(
            Id: string.Empty,
            Kind: ClipboardItemKind.Image,
            TextPreview: "Image (100×100)",
            ContentHash: hash,
            CapturedUtc: DateTimeOffset.UtcNow,
            IsPinned: false,
            PayloadPath: savedPath));

        await store.DeleteAsync(entry.Id);
        Assert.False(File.Exists(savedPath));
    }
}
