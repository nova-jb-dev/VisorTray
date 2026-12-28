namespace VisorTray.Core.Settings;

public enum VisorStyle
{
    FlushTopEdge,
    FloatingCapsule
}

public enum VisorIdleMode
{
    CompactPill,
    AutoHideEdgeStrip
}

public enum CalendarProviderMode
{
    ClassicOutlook,
    IcsFallback,
    Disabled
}

public enum OmnisearchWebEngine
{
    Google,
    DuckDuckGo,
    Bing,
    Brave
}

public sealed class VisorSettings
{
    public VisorStyle Style { get; set; } = VisorStyle.FlushTopEdge;
    public VisorIdleMode IdleMode { get; set; } = VisorIdleMode.CompactPill;
    public string? TargetMonitorDeviceName { get; set; }
    public bool ReduceMotion { get; set; }
    public string AccentHex { get; set; } = "#38BDF8";

    public bool ExcludeFromScreenCapture { get; set; } = true;
    public bool PrivacyMode { get; set; }
    public bool HideInFullscreen { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool CheckForUpdates { get; set; } = true;

    public string ToggleHotkey { get; set; } = "Ctrl+Alt+Space";
    public string ClipboardHotkey { get; set; } = "Ctrl+Alt+V";
    public string OmnisearchHotkey { get; set; } = "Ctrl+Alt+K";

    public bool EnableNowPlaying { get; set; } = true;
    public bool EnableVolumeHud { get; set; } = true;
    public bool EnableChargingPeek { get; set; } = true;
    public bool EnableDeviceConnectedPeek { get; set; } = true;
    public bool EnableMediaPrivacyIndicators { get; set; } = true;
    public bool EnableFileShelf { get; set; } = true;
    public bool EnableDownloadsWatcher { get; set; } = true;
    public bool EnableClipboardHistory { get; set; } = true;
    public bool EnableCalendar { get; set; } = true;
    public bool EnableOmnisearch { get; set; } = true;

    public OmnisearchWebEngine SearchEngine { get; set; } = OmnisearchWebEngine.Google;

    /// <summary>
    /// Auto-remove unpinned Clipboard History items after this many hours (0 = Off/Manual, 6, 24, 168, 720).
    /// </summary>
    public int ClipboardRetentionHours { get; set; } = 168;

    /// <summary>
    /// Auto-remove staged File Shelf items after this many hours (0 = Off/Manual, 6, 24, 168, 720).
    /// </summary>
    public int ShelfRetentionHours { get; set; } = 24;

    public CalendarProviderMode CalendarProvider { get; set; } = CalendarProviderMode.ClassicOutlook;
    public string? IcsSourcePathOrUrl { get; set; }
    public int PreMeetingAlertMinutes { get; set; } = 5;

    public VisorSettings Clone() => (VisorSettings)MemberwiseClone();
}
