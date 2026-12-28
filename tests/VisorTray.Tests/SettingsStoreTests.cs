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
        Assert.Equal(168, loaded.ClipboardRetentionHours);
        Assert.Equal(24, loaded.ShelfRetentionHours);
        Assert.True(loaded.EnableMediaPrivacyIndicators);
        Assert.True(loaded.EnableDownloadsWatcher);
        Assert.True(loaded.EnableOmnisearch);
        Assert.Equal("Ctrl+Alt+K", loaded.OmnisearchHotkey);
        Assert.Equal(OmnisearchWebEngine.Google, loaded.SearchEngine);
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
            ClipboardRetentionHours = 6,
            ShelfRetentionHours = 720,
            CalendarProvider = CalendarProviderMode.IcsFallback,
            IcsSourcePathOrUrl = @"C:\Calendars\work.ics",
            PreMeetingAlertMinutes = 10,
            EnableMediaPrivacyIndicators = false,
            EnableDownloadsWatcher = false,
            EnableOmnisearch = false,
            OmnisearchHotkey = "Alt+Space",
            SearchEngine = OmnisearchWebEngine.DuckDuckGo
        };

        store.Save(original);
        VisorSettings reloaded = store.Load();

        Assert.True(File.Exists(path));
        Assert.NotNull(eventPayload);
        Assert.Equal(VisorStyle.FloatingCapsule, reloaded.Style);
        Assert.Equal(VisorIdleMode.AutoHideEdgeStrip, reloaded.IdleMode);
        Assert.True(reloaded.ReduceMotion);
        Assert.True(reloaded.PrivacyMode);
        Assert.Equal(6, reloaded.ClipboardRetentionHours);
        Assert.Equal(720, reloaded.ShelfRetentionHours);
        Assert.Equal(CalendarProviderMode.IcsFallback, reloaded.CalendarProvider);
        Assert.Equal(@"C:\Calendars\work.ics", reloaded.IcsSourcePathOrUrl);
        Assert.Equal(10, reloaded.PreMeetingAlertMinutes);
        Assert.False(reloaded.EnableMediaPrivacyIndicators);
        Assert.False(reloaded.EnableDownloadsWatcher);
        Assert.False(reloaded.EnableOmnisearch);
        Assert.Equal("Alt+Space", reloaded.OmnisearchHotkey);
        Assert.Equal(OmnisearchWebEngine.DuckDuckGo, reloaded.SearchEngine);
    }

    [Fact]
    public void Load_ReturnsDefaults_WhenJsonIsCorrupt()
    {
        string path = Path.Combine(_tempDir, "corrupt.json");
        File.WriteAllText(path, "{ this is not valid json");

        var store = new SettingsStore(path);
        VisorSettings loaded = store.Load();

        Assert.Equal(VisorStyle.FlushTopEdge, loaded.Style);
        Assert.Equal(168, loaded.ClipboardRetentionHours);
    }

    [Fact]
    public void Save_NormalizesOutOfRangeValues()
    {
        string path = Path.Combine(_tempDir, "normalized.json");
        var store = new SettingsStore(path);

        store.Save(new VisorSettings
        {
            ClipboardRetentionHours = 999,
            ShelfRetentionHours = 999,
            PreMeetingAlertMinutes = -5,
            AccentHex = "",
            OmnisearchHotkey = "  "
        });

        VisorSettings reloaded = store.Load();

        Assert.Equal(168, reloaded.ClipboardRetentionHours);
        Assert.Equal(24, reloaded.ShelfRetentionHours);
        Assert.Equal(5, reloaded.PreMeetingAlertMinutes);
        Assert.Equal("#38BDF8", reloaded.AccentHex);
        Assert.Equal("Ctrl+Alt+K", reloaded.OmnisearchHotkey);
    }
}
