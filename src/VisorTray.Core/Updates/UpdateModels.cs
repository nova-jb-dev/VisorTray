namespace VisorTray.Core.Updates;

/// <summary>
/// Single source of truth for the public repository address used by VisorTray updates.
/// Optional compile-time test overrides exist only when explicitly passed to MSBuild during
/// local self-update test builds; normal/release builds have no override mechanism.
/// </summary>
public static partial class UpdateBuildConfig
{
    public const string DefaultPublicRepoBaseUrl = "https://github.com/nova-jb-dev/VisorTray";
    public const string ProductName = "VisorTray";
    public const string UserAgentName = "VisorTray";

    public static string PublicRepoBaseUrl { get; }
    public static string SignedManifestUrl { get; }
    public static string? CompileTimeTestPublicKey { get; }
    public static bool IsTestOverrideBuild => !string.IsNullOrWhiteSpace(CompileTimeTestPublicKey);

    static UpdateBuildConfig()
    {
        string repo = DefaultPublicRepoBaseUrl;
        string? testKey = null;
        ApplyTestOverride(ref repo, ref testKey);

        PublicRepoBaseUrl = repo.TrimEnd('/');
        SignedManifestUrl = $"{PublicRepoBaseUrl}/releases/latest/download/release-signed.json";
        CompileTimeTestPublicKey = string.IsNullOrWhiteSpace(testKey) ? null : testKey.Trim();
    }

    static partial void ApplyTestOverride(ref string repoBaseUrl, ref string? testPublicKey);
}

public enum UpdateWorkflowPhase
{
    Idle,
    Checking,
    UpdateAvailable,
    Downloading,
    ReadyToInstall,
    LaunchingInstaller
}

public enum UpdateCheckOutcomeKind
{
    NeverChecked,
    UpToDate,
    UpdateAvailable,
    NoInternet,
    NoReleaseYet,
    UnsignedOrInvalid,
    ServerError
}

public sealed class CachedUpdateState
{
    public DateTimeOffset? LastCheckedUtc { get; set; }
    public UpdateCheckOutcomeKind LastOutcome { get; set; } = UpdateCheckOutcomeKind.NeverChecked;
    public string LastOutcomeMessage { get; set; } = "Not checked yet.";
    public string? DismissedVersion { get; set; }
}

public sealed record UpdateStatusSnapshot(
    string CurrentVersion,
    bool IsInstalledCopy,
    UpdateWorkflowPhase Phase,
    UpdateAvailability? AvailableUpdate,
    bool IsDeferred,
    int DownloadProgressPercent,
    DateTimeOffset? LastCheckedUtc,
    UpdateCheckOutcomeKind LastOutcome,
    string LastCheckSummary,
    string? ErrorMessage,
    string? StagedInstallerPath)
{
    public bool HasWaitingUpdate => AvailableUpdate is not null;

    public bool ShowAttentionIndicator =>
        AvailableUpdate is not null &&
        (!IsDeferred || Phase == UpdateWorkflowPhase.ReadyToInstall);
}

public readonly record struct UpdateBlockerInfo(bool CanProceed, string? Reason)
{
    public static readonly UpdateBlockerInfo Ready = new(true, null);
}

public static class UpdateSchedulePolicy
{
    public static readonly TimeSpan DailyCheckInterval = TimeSpan.FromHours(24);

    public static bool ShouldRunBackgroundCheck(
        bool autoCheckEnabled,
        DateTimeOffset? lastCheckedUtc,
        DateTimeOffset nowUtc)
    {
        if (!autoCheckEnabled)
        {
            return false;
        }

        if (lastCheckedUtc is null)
        {
            return true;
        }

        return (nowUtc - lastCheckedUtc.Value) >= DailyCheckInterval;
    }
}

public static class UpdateReadinessGuard
{
    public static UpdateBlockerInfo Evaluate(
        bool hasActiveTimers,
        string? activeTimerSummary,
        bool isFileShelfBusy,
        bool isSettingsEditing,
        bool hasUnsavedNotes = false)
    {
        if (hasActiveTimers)
        {
            string detail = string.IsNullOrWhiteSpace(activeTimerSummary)
                ? "an active timer"
                : $"an active timer ({activeTimerSummary.Trim()})";
            return new UpdateBlockerInfo(
                false,
                $"You have {detail}. Finish or cancel it before updating.");
        }

        if (isFileShelfBusy)
        {
            return new UpdateBlockerInfo(
                false,
                "A File Shelf transfer is in progress. Wait for it to finish before updating.");
        }

        if (isSettingsEditing)
        {
            return new UpdateBlockerInfo(
                false,
                "Finish editing VisorTray Settings before updating.");
        }

        if (hasUnsavedNotes)
        {
            return new UpdateBlockerInfo(
                false,
                "Finish editing your Scratchpad notes before updating.");
        }

        return UpdateBlockerInfo.Ready;
    }
}
