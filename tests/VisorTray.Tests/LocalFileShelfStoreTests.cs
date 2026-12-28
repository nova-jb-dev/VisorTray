using VisorTray.Core.Shelf;
using Xunit;

namespace VisorTray.Tests;

public sealed class LocalFileShelfStoreTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _sourceDir;
    private readonly string _shelfDir;

    public LocalFileShelfStoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"VisorTrayShelfTests_{Guid.NewGuid():N}");
        _sourceDir = Path.Combine(_tempRoot, "source");
        _shelfDir = Path.Combine(_tempRoot, "shelf");
        Directory.CreateDirectory(_sourceDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task StageRemoveAndClear_CopiesFilesPreservingFilename_AndLeavesOriginalsUntouched()
    {
        string orig1 = Path.Combine(_sourceDir, "Quarterly Report.pdf");
        string orig2 = Path.Combine(_sourceDir, "Screenshot.png");
        await File.WriteAllTextAsync(orig1, "report-bytes-12345");
        await File.WriteAllTextAsync(orig2, "png-bytes-67890");

        var store = new LocalFileShelfStore(_shelfDir);

        var item1 = await store.StageFileAsync(orig1);
        var item2 = await store.StageFileAsync(orig2);

        // Exact filenames preserved for drag-out
        Assert.Equal("Quarterly Report.pdf", Path.GetFileName(item1.StagedPath));
        Assert.Equal("Screenshot.png", Path.GetFileName(item2.StagedPath));
        Assert.NotEqual(orig1, item1.StagedPath);
        Assert.True(File.Exists(item1.StagedPath));
        Assert.True(File.Exists(item2.StagedPath));

        // Reload from fresh store instance confirms persistence
        var reloadedStore = new LocalFileShelfStore(_shelfDir);
        var items = await reloadedStore.GetItemsAsync();
        Assert.Equal(2, items.Count);

        // Remove single item deletes staged copy, leaves original untouched
        await reloadedStore.RemoveAsync(item1.Id);
        Assert.False(File.Exists(item1.StagedPath));
        Assert.True(File.Exists(orig1));
        Assert.Single(await reloadedStore.GetItemsAsync());

        // ClearAll removes remaining staged copy, leaves both originals untouched
        await reloadedStore.ClearAsync();
        Assert.False(File.Exists(item2.StagedPath));
        Assert.True(File.Exists(orig1));
        Assert.True(File.Exists(orig2));
        Assert.Empty(await reloadedStore.GetItemsAsync());
    }

    [Fact]
    public async Task StageFolder_CopiesNestedFilesAndComputesTotalSize()
    {
        string folder = Path.Combine(_sourceDir, "ProjectAssets");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        await File.WriteAllTextAsync(Path.Combine(folder, "a.txt"), "hello");
        await File.WriteAllTextAsync(Path.Combine(folder, "sub", "b.txt"), "world!");

        var store = new LocalFileShelfStore(_shelfDir);
        var staged = await store.StageFileAsync(folder);

        Assert.Equal("ProjectAssets", staged.DisplayName);
        Assert.True(Directory.Exists(staged.StagedPath));
        Assert.True(File.Exists(Path.Combine(staged.StagedPath, "sub", "b.txt")));
        Assert.Equal(11, staged.SizeBytes);

        await store.ClearAsync();
        Assert.False(Directory.Exists(staged.StagedPath));
        Assert.True(File.Exists(Path.Combine(folder, "sub", "b.txt")));
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(512, "512 B")]
    [InlineData(2048, "2 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(2621440, "2.5 MB")]
    public void FormatFileSize_FormatsHumanReadableUnits(long bytes, string expected)
    {
        Assert.Equal(expected, LocalFileShelfStore.FormatFileSize(bytes));
    }
}
