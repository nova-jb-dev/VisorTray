using VisorTray.Core.Abstractions;
using VisorTray.Core.Settings;
using VisorTray.Core.Timers;

namespace VisorTray.Core.Omnisearch;

public enum OmnisearchResultKind
{
    App,
    Calculator,
    WebSearch,
    Clipboard,
    SystemCommand,
    Url,
    Timer,
    Note
}

public enum OmnisearchActionType
{
    LaunchApp,
    OpenUrl,
    CopyText,
    CopyClipboardEntry,
    RunSystemCommand,
    FillQueryPrefix,
    StartTimer,
    ToggleTimerPause,
    CancelTimer,
    CancelAllTimers,
    AppendNote
}

public sealed record InstalledAppEntry(
    string DisplayName,
    string LaunchTarget,
    bool IsAppUserModelId,
    string? IconPath = null);

public sealed record OmnisearchResult(
    string Id,
    OmnisearchResultKind Kind,
    OmnisearchActionType ActionType,
    string Title,
    string Subtitle,
    string BadgeText,
    string Glyph,
    string Payload,
    int Score,
    string? IconPath = null,
    bool IsAppUserModelId = false);

public sealed record OmnisearchContext(
    string RawQuery,
    OmnisearchWebEngine SearchEngine,
    IReadOnlyList<InstalledAppEntry> Apps,
    IReadOnlyList<ClipboardEntry> ClipboardEntries,
    bool PrivacyMode,
    IReadOnlyList<VisorTimerSnapshot>? ActiveTimers = null,
    bool EnableScratchpad = true);

/// <summary>
/// Extensible provider contract so future quick actions (timers, snippets, integrations)
/// can plug cleanly into OmnisearchEngine.
/// </summary>
public interface IOmnisearchProvider
{
    IEnumerable<OmnisearchResult> Query(OmnisearchContext context);
}
