using VisorTray.Core.QuickLaunch;
using VisorTray.Core.Settings;
using Xunit;

namespace VisorTray.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _tempDir;

    public SettingsStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"VisorTrayTests_{Guid.NewGuid():N}");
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
    public void Load_ReturnsDefaults_WhenFileDoesNotExist()
    {
        var store = new SettingsStore(Path.Combine(_tempDir, "missing.json"));

        VisorSettings loaded = store.Load();

        Assert.Equal(VisorStyle.FlushTopEdge, loaded.Style);
        Assert.Equal(VisorIdleMode.CompactPill, loaded.IdleMode);
        Assert.True(loaded.ExcludeFromScreenCapture);
        Assert.Equal(CalendarProviderMode.ClassicOutlook, loaded.CalendarProvider);
        Assert.Equal(25, loaded.ClipboardMaxItems);
        Assert.Equal(24, loaded.ShelfRetentionHours);
        Assert.True(loaded.EnableMediaPrivacyIndicators);
        Assert.True(loaded.EnableDownloadsWatcher);
        Assert.True(loaded.EnableOmnisearch);
        Assert.Equal("Ctrl+Alt+K", loaded.OmnisearchHotkey);
        Assert.Equal(OmnisearchWebEngine.Google, loaded.SearchEngine);
        Assert.True(loaded.EnableQuickLaunch);
        Assert.True(loaded.EnableScratchpad);
        Assert.True(loaded.EnableBluetoothBattery);
        Assert.True(loaded.EnableLowBatteryPeek);
        Assert.True(loaded.EnableNotificationPing);
        Assert.False(loaded.EnableNotificationPeek);
        Assert.Empty(loaded.PinnedQuickLaunchItems);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsSettings_AndRaisesChangedEvent()
    {
        string path = Path.Combine(_tempDir, "nested", "settings.json");
        var store = new SettingsStore(path);
        VisorSettings? eventPayload = null;
        store.SettingsChanged += (_, updated) => eventPayload = updated;

        var original = new VisorSettings
        {
            Style = VisorStyle.FloatingCapsule,
            IdleMode = VisorIdleMode.AutoHideEdgeStrip,
            ReduceMotion = true,
            PrivacyMode = true,
            ClipboardMaxItems = 10,
            ShelfRetentionHours = 720,
            CalendarProvider = CalendarProviderMode.IcsFallback,
            IcsSourcePathOrUrl = @"C:\Calendars\work.ics",
            PreMeetingAlertMinutes = 10,
            EnableMediaPrivacyIndicators = false,
            EnableDownloadsWatcher = false,
            EnableOmnisearch = false,
            OmnisearchHotkey = "Alt+Space",
            SearchEngine = OmnisearchWebEngine.DuckDuckGo,
            EnableQuickLaunch = false,
            EnableScratchpad = false,
            EnableBluetoothBattery = false,
            EnableLowBatteryPeek = false,
            EnableNotificationPing = false,
            EnableNotificationPeek = true,
            PinnedQuickLaunchItems =
            [
                new QuickLaunchItem
                {
                    Id = "app1",
                    Title = "Visual Studio Code",
                    Target = @"C:\Users\Test\AppData\Local\Programs\Microsoft VS Code\Code.exe",
                    Kind = QuickLaunchItemKind.App,
                    IconPath = @"C:\Users\Test\AppData\Local\Programs\Microsoft VS Code\Code.exe"
                },
                new QuickLaunchItem
                {
                    Id = "bm1",
                    Title = "GitHub",
                    Target = "https://github.com",
                    Kind = QuickLaunchItemKind.Bookmark,
                    SourceBrowser = "Chrome"
                }
            ]
        };

        store.Save(original);
        VisorSettings reloaded = store.Load();

        Assert.True(File.Exists(path));
        Assert.NotNull(eventPayload);
        Assert.Equal(VisorStyle.FloatingCapsule, reloaded.Style);
        Assert.Equal(VisorIdleMode.AutoHideEdgeStrip, reloaded.IdleMode);
        Assert.True(reloaded.ReduceMotion);
        Assert.True(reloaded.PrivacyMode);
        Assert.Equal(10, reloaded.ClipboardMaxItems);
        Assert.Equal(720, reloaded.ShelfRetentionHours);
        Assert.Equal(CalendarProviderMode.IcsFallback, reloaded.CalendarProvider);
        Assert.Equal(@"C:\Calendars\work.ics", reloaded.IcsSourcePathOrUrl);
        Assert.Equal(10, reloaded.PreMeetingAlertMinutes);
        Assert.False(reloaded.EnableMediaPrivacyIndicators);
        Assert.False(reloaded.EnableDownloadsWatcher);
        Assert.False(reloaded.EnableOmnisearch);
        Assert.Equal("Alt+Space", reloaded.OmnisearchHotkey);
        Assert.Equal(OmnisearchWebEngine.DuckDuckGo, reloaded.SearchEngine);
        Assert.False(reloaded.EnableQuickLaunch);
        Assert.False(reloaded.EnableScratchpad);
        Assert.False(reloaded.EnableBluetoothBattery);
        Assert.False(reloaded.EnableLowBatteryPeek);
        Assert.False(reloaded.EnableNotificationPing);
        Assert.True(reloaded.EnableNotificationPeek);
        Assert.Equal(2, reloaded.PinnedQuickLaunchItems.Count);
        Assert.Equal("Visual Studio Code", reloaded.PinnedQuickLaunchItems[0].Title);
        Assert.Equal(QuickLaunchItemKind.App, reloaded.PinnedQuickLaunchItems[0].Kind);
        Assert.Equal("https://github.com/", reloaded.PinnedQuickLaunchItems[1].Target);
        Assert.Equal("Chrome", reloaded.PinnedQuickLaunchItems[1].SourceBrowser);
    }

    [Fact]
    public void Load_ReturnsDefaults_WhenJsonIsCorrupt()
    {
        string path = Path.Combine(_tempDir, "corrupt.json");
        File.WriteAllText(path, "{ this is not valid json");

        var store = new SettingsStore(path);
        VisorSettings loaded = store.Load();

        Assert.Equal(VisorStyle.FlushTopEdge, loaded.Style);
        Assert.Equal(25, loaded.ClipboardMaxItems);
    }

    [Fact]
    public void Load_MigratesLegacyClipboardRetentionHoursJson_ToDefaultMaxItems()
    {
        string path = Path.Combine(_tempDir, "legacy.json");
        File.WriteAllText(path, """
            {
              "style": "FloatingCapsule",
              "clipboardRetentionHours": 168,
              "shelfRetentionHours": 24
            }
            """);

        var store = new SettingsStore(path);
        VisorSettings loaded = store.Load();

        Assert.Equal(VisorStyle.FloatingCapsule, loaded.Style);
        Assert.Equal(25, loaded.ClipboardMaxItems);
        Assert.Equal(24, loaded.ShelfRetentionHours);
    }

    [Fact]
    public void Save_NormalizesOutOfRangeValues()
    {
        string path = Path.Combine(_tempDir, "normalized.json");
        var store = new SettingsStore(path);

        store.Save(new VisorSettings
        {
            ClipboardMaxItems = 999,
            ShelfRetentionHours = 999,
            PreMeetingAlertMinutes = -5,
            AccentHex = "",
            OmnisearchHotkey = "  ",
            PinnedQuickLaunchItems =
            [
                new QuickLaunchItem { Title = "One", Target = "https://one.example.com", Kind = QuickLaunchItemKind.Bookmark },
                new QuickLaunchItem { Title = "Duplicate", Target = "https://one.example.com/", Kind = QuickLaunchItemKind.Bookmark },
                new QuickLaunchItem { Title = "Bad", Target = "javascript:alert(1)", Kind = QuickLaunchItemKind.Bookmark },
                new QuickLaunchItem { Title = "Two", Target = "https://two.example.com", Kind = QuickLaunchItemKind.Bookmark },
                new QuickLaunchItem { Title = "Three", Target = "https://three.example.com", Kind = QuickLaunchItemKind.Bookmark },
                new QuickLaunchItem { Title = "Four", Target = "https://four.example.com", Kind = QuickLaunchItemKind.Bookmark },
                new QuickLaunchItem { Title = "Five", Target = "https://five.example.com", Kind = QuickLaunchItemKind.Bookmark },
                new QuickLaunchItem { Title = "SixOverLimit", Target = "https://six.example.com", Kind = QuickLaunchItemKind.Bookmark }
            ]
        });

        VisorSettings reloaded = store.Load();

        Assert.Equal(25, reloaded.ClipboardMaxItems);
        Assert.Equal(24, reloaded.ShelfRetentionHours);
        Assert.Equal(5, reloaded.PreMeetingAlertMinutes);
        Assert.Equal("#38BDF8", reloaded.AccentHex);
        Assert.Equal("Ctrl+Alt+K", reloaded.OmnisearchHotkey);
        Assert.Equal(QuickLaunchManager.MaxPins, reloaded.PinnedQuickLaunchItems.Count);
        Assert.DoesNotContain(reloaded.PinnedQuickLaunchItems, i => i.Title == "SixOverLimit");
        Assert.DoesNotContain(reloaded.PinnedQuickLaunchItems, i => i.Title == "Bad");
    }

    [Fact]
    public void Clone_DeepCopiesPinnedQuickLaunchItems()
    {
        var original = new VisorSettings
        {
            PinnedQuickLaunchItems =
            [
                new QuickLaunchItem { Id = "p1", Title = "GitHub", Target = "https://github.com/", Kind = QuickLaunchItemKind.Bookmark }
            ]
        };

        VisorSettings clone = original.Clone();
        clone.PinnedQuickLaunchItems[0].Title = "Mutated";
        clone.PinnedQuickLaunchItems.Add(new QuickLaunchItem { Id = "p2", Title = "Docs", Target = "https://docs.example.com/", Kind = QuickLaunchItemKind.Bookmark });

        Assert.Single(original.PinnedQuickLaunchItems);
        Assert.Equal("GitHub", original.PinnedQuickLaunchItems[0].Title);
    }
}
