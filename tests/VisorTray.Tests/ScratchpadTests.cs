using VisorTray.Core.Scratchpad;
using Xunit;

namespace VisorTray.Tests;

public sealed class ScratchpadTests : IDisposable
{
    private readonly string _tempDir;

    public ScratchpadTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"VisorTrayScratchpad_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void Load_ReturnsEmpty_WhenFileMissing()
    {
        var store = new LocalScratchpadStore(Path.Combine(_tempDir, "missing.txt"));
        Assert.Equal(string.Empty, store.Load());
    }

    [Fact]
    public void SaveAndLoad_RoundTripsMultilineUtf8TextAtomically()
    {
        string file = Path.Combine(_tempDir, "nested", "scratchpad.txt");
        var store = new LocalScratchpadStore(file);

        string sample = "Call back 07700 900123\nOrder HDMI cable — 2m ✓";
        ScratchpadStats stats = store.Save(sample);

        Assert.True(File.Exists(file));
        Assert.Equal(sample, store.Load());
        Assert.Equal(2, stats.LineCount);
        Assert.Equal(sample.Length, stats.CharacterCount);
        Assert.False(stats.IsEmpty);
    }

    [Fact]
    public void AppendLine_AddsLinesWithoutLeadingBlankLine_AndPersists()
    {
        string file = Path.Combine(_tempDir, "scratchpad.txt");
        var store = new LocalScratchpadStore(file);

        string first = store.AppendLine("  First task  ");
        Assert.Equal("First task", first);
        Assert.Equal("First task", store.Load());

        string second = store.AppendLine("Second task");
        Assert.Equal($"First task{Environment.NewLine}Second task", second);
        Assert.Equal(second, store.Load());

        // Blank append leaves existing text intact
        string unchanged = store.AppendLine("   ");
        Assert.Equal(second, unchanged);
    }

    [Fact]
    public void Clear_EmptiesFileAndResetsStats()
    {
        string file = Path.Combine(_tempDir, "scratchpad.txt");
        var store = new LocalScratchpadStore(file);
        store.Save("Temporary note");

        ScratchpadStats cleared = store.Clear();

        Assert.Equal(string.Empty, store.Load());
        Assert.True(cleared.IsEmpty);
        Assert.Equal(0, cleared.CharacterCount);
        Assert.Equal(0, cleared.LineCount);
        Assert.Equal(0, cleared.WordCount);
    }

    [Theory]
    [InlineData("", 0, 0, 0, true)]
    [InlineData("   \r\n  ", 6, 2, 0, true)]
    [InlineData("hello world", 11, 1, 2, false)]
    [InlineData("line one\r\nline two\r\nline three", 28, 3, 6, false)]
    public void ComputeStats_CalculatesCharactersLinesWordsAndEmptyState(
        string text,
        int expectedChars,
        int expectedLines,
        int expectedWords,
        bool expectedEmpty)
    {
        ScratchpadStats stats = LocalScratchpadStore.ComputeStats(text);

        Assert.Equal(expectedChars, stats.CharacterCount);
        Assert.Equal(expectedLines, stats.LineCount);
        Assert.Equal(expectedWords, stats.WordCount);
        Assert.Equal(expectedEmpty, stats.IsEmpty);
    }
}
