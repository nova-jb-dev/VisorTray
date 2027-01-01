namespace VisorTray.Core.QuickLaunch;

public enum QuickLaunchItemKind
{
    App,
    Bookmark
}

public sealed class QuickLaunchItem
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public QuickLaunchItemKind Kind { get; set; } = QuickLaunchItemKind.App;
    public bool IsAppUserModelId { get; set; }
    public string? IconPath { get; set; }
    public string AccentHex { get; set; } = "#38BDF8";
    public string? SourceBrowser { get; set; }

    public QuickLaunchItem Clone() => (QuickLaunchItem)MemberwiseClone();
}

public sealed record ImportedBrowserBookmark(
    string Title,
    string Url,
    string BrowserName,
    string FolderPath);
