using VisorTray.Core.QuickLaunch;
using Xunit;

namespace VisorTray.Tests;

public sealed class QuickLaunchTests : IDisposable
{
    private readonly string _tempDir;

    public QuickLaunchTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"VisorTrayQuickLaunch_{Guid.NewGuid():N}");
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
    public void TryAddApp_AndBookmark_EnforcesMaxFiveAndDeduplicates()
    {
        List<QuickLaunchItem> pins = new();

        Assert.True(QuickLaunchManager.TryAddApp(pins, "Terminal", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", true, null, out pins, out _));
        Assert.True(QuickLaunchManager.TryAddApp(pins, "VS Code", @"C:\Apps\Code.lnk", false, @"C:\Apps\Code.lnk", out pins, out _));

        // Duplicate app rejected
        Assert.False(QuickLaunchManager.TryAddApp(pins, "VS Code Copy", @"c:\apps\code.lnk", false, null, out _, out string? dupErr));
        Assert.Contains("already pinned", dupErr, StringComparison.OrdinalIgnoreCase);

        Assert.True(QuickLaunchManager.TryAddBookmark(pins, "GitHub", "github.com/nova-jb-dev", "Chrome", out pins, out _));
        Assert.True(QuickLaunchManager.TryAddBookmark(pins, null, "https://www.youtube.com", "Edge", out pins, out _));
        Assert.True(QuickLaunchManager.TryAddBookmark(pins, "Docs", "https://learn.microsoft.com", "Brave", out pins, out _));

        Assert.Equal(5, pins.Count);
        Assert.Equal("https://github.com/nova-jb-dev", pins[2].Target);
        Assert.Equal("youtube.com", pins[3].Title);

        // 6th pin rejected
        Assert.False(QuickLaunchManager.TryAddBookmark(pins, "Extra", "https://example.org", null, out _, out string? fullErr));
        Assert.Contains("full", fullErr, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("github.com", true, "https://github.com/")]
    [InlineData("https://docs.github.com/en", true, "https://docs.github.com/en")]
    [InlineData("http://localhost:3000/dashboard", true, "http://localhost:3000/dashboard")]
    [InlineData("javascript:alert(1)", false, "")]
    [InlineData("file:///C:/Windows/System32", false, "")]
    [InlineData("chrome://settings", false, "")]
    [InlineData("not a url", false, "")]
    [InlineData("singleword", false, "")]
    public void TryNormalizeBookmarkUrl_ValidatesAndNormalizesSchemes(string input, bool expectedValid, string expectedUrl)
    {
        bool ok = QuickLaunchManager.TryNormalizeBookmarkUrl(input, out string normalized);

        Assert.Equal(expectedValid, ok);
        if (expectedValid)
        {
            Assert.Equal(expectedUrl, normalized);
        }
    }

    [Fact]
    public void RemoveAndMove_ReordersAndDeletesPinsCleanly()
    {
        List<QuickLaunchItem> pins = new();
        QuickLaunchManager.TryAddBookmark(pins, "One", "https://one.example.com", null, out pins, out _);
        QuickLaunchManager.TryAddBookmark(pins, "Two", "https://two.example.com", null, out pins, out _);
        QuickLaunchManager.TryAddBookmark(pins, "Three", "https://three.example.com", null, out pins, out _);

        string thirdId = pins[2].Id;
        pins = QuickLaunchManager.Move(pins, thirdId, -1);
        Assert.Equal("Three", pins[1].Title);

        pins = QuickLaunchManager.RemoveById(pins, thirdId);
        Assert.Equal(2, pins.Count);
        Assert.DoesNotContain(pins, i => i.Id == thirdId);
    }

    [Fact]
    public void MonogramAndAccentHelpers_ProduceCleanDeterministicValues()
    {
        Assert.Equal("VS", QuickLaunchManager.GetMonogram("Visual Studio Code"));
        Assert.Equal("GH", QuickLaunchManager.GetMonogram("Git Hub"));
        Assert.Equal("NO", QuickLaunchManager.GetMonogram("Notion"));
        Assert.Equal("github.com", QuickLaunchManager.GetHostLabel("https://www.github.com/nova-jb-dev"));

        string color1 = QuickLaunchManager.PickAccentHex("github.com");
        string color2 = QuickLaunchManager.PickAccentHex("GITHUB.COM");
        Assert.Equal(color1, color2);
        Assert.StartsWith("#", color1);
    }

    [Fact]
    public void ChromiumBookmarkImporter_ParsesNestedFoldersAndIgnoresNonWebUrls()
    {
        const string sampleJson = """
        {
          "checksum": "abc",
          "roots": {
            "bookmark_bar": {
              "type": "folder",
              "name": "Bookmarks bar",
              "children": [
                { "type": "url", "name": "GitHub", "url": "https://github.com/" },
                { "type": "url", "name": "Settings", "url": "chrome://settings" },
                {
                  "type": "folder",
                  "name": "Work",
                  "children": [
                    { "type": "url", "name": "Portal", "url": "https://portal.azure.com/" },
                    { "type": "url", "name": "Duplicate GH", "url": "https://github.com/" }
                  ]
                }
              ]
            },
            "other": {
              "type": "folder",
              "name": "Other bookmarks",
              "children": [
                { "type": "url", "name": "Docs", "url": "https://learn.microsoft.com/en-us/" }
              ]
            },
            "synced": {
              "type": "folder",
              "name": "Mobile bookmarks",
              "children": [
                { "type": "url", "name": "Bookmarklet", "url": "javascript:void(0)" },
                { "type": "url", "name": "News", "url": "https://news.ycombinator.com/" }
              ]
            }
          }
        }
        """;

        IReadOnlyList<ImportedBrowserBookmark> parsed = ChromiumBookmarkImporter.ParseBookmarksJson(sampleJson, "Chrome");

        Assert.Equal(4, parsed.Count);
        Assert.Equal("GitHub", parsed[0].Title);
        Assert.Equal("Bookmarks Bar", parsed[0].FolderPath);
        Assert.Equal("Portal", parsed[1].Title);
        Assert.Equal("Bookmarks Bar / Work", parsed[1].FolderPath);
        Assert.Equal("Docs", parsed[2].Title);
        Assert.Equal("Other Bookmarks", parsed[2].FolderPath);
        Assert.Equal("News", parsed[3].Title);
        Assert.Equal("Mobile Bookmarks", parsed[3].FolderPath);
    }

    [Fact]
    public void ChromiumBookmarkImporter_LoadsFromLocalBrowserDirectories_AndDeduplicatesAcrossBrowsers()
    {
        string chromeDir = Path.Combine(_tempDir, "Google", "Chrome", "User Data", "Default");
        string edgeDir = Path.Combine(_tempDir, "Microsoft", "Edge", "User Data", "Default");
        string braveDir = Path.Combine(_tempDir, "BraveSoftware", "Brave-Browser", "User Data", "Profile 1");
        Directory.CreateDirectory(chromeDir);
        Directory.CreateDirectory(edgeDir);
        Directory.CreateDirectory(braveDir);

        File.WriteAllText(Path.Combine(chromeDir, "Bookmarks"), """
        { "roots": { "bookmark_bar": { "type": "folder", "children": [
          { "type": "url", "name": "GitHub", "url": "https://github.com/" }
        ] } } }
        """);

        File.WriteAllText(Path.Combine(edgeDir, "Bookmarks"), """
        { "roots": { "bookmark_bar": { "type": "folder", "children": [
          { "type": "url", "name": "GitHub Edge", "url": "https://github.com/" },
          { "type": "url", "name": "Outlook", "url": "https://outlook.office.com/" }
        ] } } }
        """);

        File.WriteAllText(Path.Combine(braveDir, "Bookmarks"), """
        { "roots": { "bookmark_bar": { "type": "folder", "children": [
          { "type": "url", "name": "Brave Search", "url": "https://search.brave.com/" }
        ] } } }
        """);

        IReadOnlyList<ImportedBrowserBookmark> loaded = ChromiumBookmarkImporter.LoadFromLocalBrowsers(_tempDir);

        Assert.Equal(3, loaded.Count);
        Assert.Contains(loaded, b => b.BrowserName == "Chrome" && b.Url == "https://github.com/");
        Assert.Contains(loaded, b => b.BrowserName == "Edge" && b.Url == "https://outlook.office.com/");
        Assert.Contains(loaded, b => b.BrowserName == "Brave" && b.Url == "https://search.brave.com/");
    }

    [Fact]
    public void ChromiumBookmarkImporter_ReturnsEmpty_OnCorruptJson()
    {
        IReadOnlyList<ImportedBrowserBookmark> parsed = ChromiumBookmarkImporter.ParseBookmarksJson("{ broken json", "Chrome");
        Assert.Empty(parsed);
    }
}
