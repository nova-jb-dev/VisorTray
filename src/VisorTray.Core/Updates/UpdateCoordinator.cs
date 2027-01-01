namespace VisorTray.Core.Updates;

public enum ManifestFetchStatus
{
    Ok,
    NoInternet,
    NotFound,
    ServerError,
    TooLarge,
    InsecureRedirect
}

public sealed record ManifestFetchResult(
    ManifestFetchStatus Status,
    byte[]? Bytes = null,
    int? HttpStatusCode = null);

public sealed record InstallerDownloadResult(
    bool Success,
    string? ErrorMessage = null);

public interface IUpdateTransport
{
    Task<ManifestFetchResult> FetchSignedManifestAsync(
        string manifestUrl,
        int maxBytes,
        CancellationToken cancellationToken = default);

    Task<InstallerDownloadResult> DownloadInstallerAsync(
        Uri downloadUrl,
        string destinationPath,
        IProgress<int>? progressPercent,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Pure-C# state machine coordinating daily update checks, cached manifest signature
/// re-verification on startup, two-click download -> ready -> restart flow, defer/resume,
/// busy/unsaved-work refusal, and portable-vs-installed handling.
/// </summary>
public sealed class UpdateCoordinator
{
    private readonly IUpdateTransport _transport;
    private readonly UpdateCacheStore _cacheStore;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly IReadOnlyList<string>? _trustedPublicKeys;
    private readonly string _expectedProduct;
    private readonly string _repoBaseUrl;
    private readonly string _manifestUrl;

    private readonly SemaphoreSlim _operationGate = new(1, 1);

    private CachedUpdateState _cachedState;
    private UpdateWorkflowPhase _phase = UpdateWorkflowPhase.Idle;
    private UpdateAvailability? _availableUpdate;
    private int _downloadProgressPercent;
    private string? _stagedInstallerPath;
    private string? _lastErrorMessage;
    private bool _autoCheckEnabled = true;

    public string CurrentVersion { get; }
    public bool IsInstalledCopy { get; }
    public bool IsUpdateLaunchLocked => _phase == UpdateWorkflowPhase.LaunchingInstaller;

    public event EventHandler<UpdateStatusSnapshot>? StatusChanged;

    public UpdateCoordinator(
        string currentVersion,
        bool isInstalledCopy,
        IUpdateTransport transport,
        UpdateCacheStore? cacheStore = null,
        Func<DateTimeOffset>? utcNow = null,
        IReadOnlyList<string>? trustedPublicKeys = null,
        string? expectedProduct = null,
        string? repoBaseUrl = null)
    {
        CurrentVersion = currentVersion;
        IsInstalledCopy = isInstalledCopy;
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _cacheStore = cacheStore ?? new UpdateCacheStore();
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _trustedPublicKeys = trustedPublicKeys;
        _expectedProduct = string.IsNullOrWhiteSpace(expectedProduct)
            ? UpdateBuildConfig.ProductName
            : expectedProduct;
        _repoBaseUrl = string.IsNullOrWhiteSpace(repoBaseUrl)
            ? UpdateBuildConfig.PublicRepoBaseUrl
            : repoBaseUrl.TrimEnd('/');
        _manifestUrl = $"{_repoBaseUrl}/releases/latest/download/release-signed.json";

        _cachedState = _cacheStore.LoadState();
    }

    public void ConfigureAutoCheck(bool enabled)
    {
        _autoCheckEnabled = enabled;
    }

    /// <summary>
    /// Runs on startup: clears old installer downloads and re-verifies the cached
    /// signed manifest signature so any waiting update reappears without contacting GitHub.
    /// </summary>
    public UpdateStatusSnapshot InitializeFromCache()
    {
        _cacheStore.CleanupOldDownloads();
        _cachedState = _cacheStore.LoadState();

        byte[]? cachedManifest = _cacheStore.TryLoadLastSignedManifest();
        if (cachedManifest is not null)
        {
            UpdateAvailability? verified = SignedUpdateVerifier.VerifyManifestBytes(
                cachedManifest,
                CurrentVersion,
                _trustedPublicKeys,
                _expectedProduct,
                _repoBaseUrl);

            if (verified is not null)
            {
                _availableUpdate = verified;
                _phase = UpdateWorkflowPhase.UpdateAvailable;
                _cachedState.LastOutcome = UpdateCheckOutcomeKind.UpdateAvailable;
                _cachedState.LastOutcomeMessage = $"Version {verified.LatestVersion} is available.";
            }
            else
            {
                // Cached manifest is now stale (user updated to it or tampered on disk) -> clean it out
                _cacheStore.ClearLastSignedManifest();
                _availableUpdate = null;
                _phase = UpdateWorkflowPhase.Idle;
                if (_cachedState.LastOutcome == UpdateCheckOutcomeKind.UpdateAvailable)
                {
                    _cachedState.LastOutcome = UpdateCheckOutcomeKind.UpToDate;
                    _cachedState.LastOutcomeMessage = "You're up to date.";
                    _cachedState.DismissedVersion = null;
                    _cacheStore.SaveState(_cachedState);
                }
            }
        }

        return PublishSnapshot();
    }

    public bool ShouldRunBackgroundCheckNow()
    {
        if (_phase is UpdateWorkflowPhase.Downloading or UpdateWorkflowPhase.ReadyToInstall or UpdateWorkflowPhase.LaunchingInstaller)
        {
            return false;
        }

        return UpdateSchedulePolicy.ShouldRunBackgroundCheck(
            _autoCheckEnabled,
            _cachedState.LastCheckedUtc,
            _utcNow());
    }

    public async Task<UpdateStatusSnapshot> CheckForUpdatesAsync(
        bool isManual,
        CancellationToken cancellationToken = default)
    {
        if (!isManual && !ShouldRunBackgroundCheckNow())
        {
            return GetSnapshot();
        }

        if (!await _operationGate.WaitAsync(0, cancellationToken))
        {
            return GetSnapshot();
        }

        try
        {
            if (_phase is UpdateWorkflowPhase.Downloading or UpdateWorkflowPhase.ReadyToInstall or UpdateWorkflowPhase.LaunchingInstaller)
            {
                return GetSnapshot();
            }

            UpdateWorkflowPhase previousPhase = _phase;
            _phase = UpdateWorkflowPhase.Checking;
            if (isManual)
            {
                _lastErrorMessage = null;
            }
            PublishSnapshot();

            ManifestFetchResult fetch = await _transport.FetchSignedManifestAsync(
                _manifestUrl,
                SignedUpdateVerifier.MaxManifestBytes,
                cancellationToken);

            DateTimeOffset nowUtc = _utcNow();

            if (fetch.Status != ManifestFetchStatus.Ok || fetch.Bytes is null)
            {
                (UpdateCheckOutcomeKind outcome, string plainMessage) = fetch.Status switch
                {
                    ManifestFetchStatus.NoInternet => (UpdateCheckOutcomeKind.NoInternet, "No internet connection."),
                    ManifestFetchStatus.NotFound => (UpdateCheckOutcomeKind.NoReleaseYet, "No signed release published yet."),
                    ManifestFetchStatus.TooLarge or ManifestFetchStatus.InsecureRedirect => (UpdateCheckOutcomeKind.UnsignedOrInvalid, "The update isn't signed."),
                    _ => (UpdateCheckOutcomeKind.ServerError, "GitHub returned an error. Try again later.")
                };

                _phase = _availableUpdate is not null ? UpdateWorkflowPhase.UpdateAvailable : UpdateWorkflowPhase.Idle;

                if (isManual)
                {
                    _cachedState.LastCheckedUtc = nowUtc;
                    _cachedState.LastOutcome = outcome;
                    _cachedState.LastOutcomeMessage = plainMessage;
                    _cacheStore.SaveState(_cachedState);
                    _lastErrorMessage = plainMessage;
                }
                else
                {
                    // Background checks stay quiet on failure and keep any previously verified cached update
                    _phase = previousPhase == UpdateWorkflowPhase.Checking ? UpdateWorkflowPhase.Idle : previousPhase;
                }

                return PublishSnapshot();
            }

            // Re-verify bytes (enforces 64 KB cap, signature BEFORE JSON parsing, product, 3-part version, plain filename, 64-hex sha256)
            SignedManifestCheckDetail check = VerifyWithReason(fetch.Bytes);
            _cachedState.LastCheckedUtc = nowUtc;

            if (check.IsSignatureOrSchemaInvalid)
            {
                _phase = _availableUpdate is not null ? UpdateWorkflowPhase.UpdateAvailable : UpdateWorkflowPhase.Idle;
                if (isManual)
                {
                    _cachedState.LastOutcome = UpdateCheckOutcomeKind.UnsignedOrInvalid;
                    _cachedState.LastOutcomeMessage = "The update isn't signed.";
                    _cacheStore.SaveState(_cachedState);
                    _lastErrorMessage = "The update isn't signed.";
                }
                return PublishSnapshot();
            }

            if (check.AvailableUpdate is not null)
            {
                _cacheStore.SaveLastSignedManifest(fetch.Bytes);
                _availableUpdate = check.AvailableUpdate;
                _phase = UpdateWorkflowPhase.UpdateAvailable;
                _cachedState.LastOutcome = UpdateCheckOutcomeKind.UpdateAvailable;
                _cachedState.LastOutcomeMessage = $"Version {check.AvailableUpdate.LatestVersion} is available.";
                _lastErrorMessage = null;
                _cacheStore.SaveState(_cachedState);
                return PublishSnapshot();
            }

            // Valid signed manifest, but current version is already >= latest
            _cacheStore.ClearLastSignedManifest();
            _availableUpdate = null;
            _stagedInstallerPath = null;
            _phase = UpdateWorkflowPhase.Idle;
            _cachedState.LastOutcome = UpdateCheckOutcomeKind.UpToDate;
            _cachedState.LastOutcomeMessage = "You're up to date.";
            _cachedState.DismissedVersion = null;
            _lastErrorMessage = null;
            _cacheStore.SaveState(_cachedState);
            return PublishSnapshot();
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public UpdateStatusSnapshot DeferCurrentUpdate()
    {
        if (_availableUpdate is not null)
        {
            _cachedState.DismissedVersion = _availableUpdate.LatestVersion.ToString();
            _cacheStore.SaveState(_cachedState);
        }

        return PublishSnapshot();
    }

    public UpdateStatusSnapshot ResumeDeferredUpdate()
    {
        if (_cachedState.DismissedVersion is not null)
        {
            _cachedState.DismissedVersion = null;
            _cacheStore.SaveState(_cachedState);
        }

        return PublishSnapshot();
    }

    /// <summary>
    /// Click #1 ("Download update"): downloads the installer into the user-private folder
    /// with live progress while the user keeps working, then checks SHA-256.
    /// Does NOT close the app. Refuses on portable copies (they open the release page instead).
    /// </summary>
    public async Task<UpdateStatusSnapshot> DownloadUpdateAsync(CancellationToken cancellationToken = default)
    {
        if (!IsInstalledCopy || _availableUpdate is null)
        {
            return GetSnapshot();
        }

        if (!await _operationGate.WaitAsync(0, cancellationToken))
        {
            return GetSnapshot();
        }

        string? destinationPath = null;
        try
        {
            if (_phase == UpdateWorkflowPhase.ReadyToInstall &&
                !string.IsNullOrWhiteSpace(_stagedInstallerPath) &&
                SignedUpdateVerifier.VerifyFileSha256(_stagedInstallerPath, _availableUpdate.Sha256))
            {
                return GetSnapshot();
            }

            UpdateAvailability target = _availableUpdate;
            if (!SignedUpdateVerifier.IsSafePlainFileName(target.InstallerFileName) ||
                !SignedUpdateVerifier.IsValidSha256Hex(target.Sha256))
            {
                _lastErrorMessage = "The update couldn't be verified.";
                return PublishSnapshot();
            }

            _phase = UpdateWorkflowPhase.Downloading;
            _downloadProgressPercent = 0;
            _lastErrorMessage = null;
            _stagedInstallerPath = null;
            _cacheStore.CleanupOldDownloads();
            PublishSnapshot();

            Directory.CreateDirectory(_cacheStore.UpdatesDirectory);
            destinationPath = Path.Combine(_cacheStore.UpdatesDirectory, target.InstallerFileName);

            int lastReported = -1;
            var progress = new Progress<int>(pct =>
            {
                int clamped = Math.Clamp(pct, 0, 100);
                if (clamped != lastReported)
                {
                    lastReported = clamped;
                    _downloadProgressPercent = clamped;
                    PublishSnapshot();
                }
            });

            InstallerDownloadResult download = await _transport.DownloadInstallerAsync(
                target.SetupDownloadUrl,
                destinationPath,
                progress,
                cancellationToken);

            if (!download.Success || !File.Exists(destinationPath))
            {
                _cacheStore.CleanupOldDownloads();
                _phase = UpdateWorkflowPhase.UpdateAvailable;
                _downloadProgressPercent = 0;
                _lastErrorMessage = string.IsNullOrWhiteSpace(download.ErrorMessage)
                    ? "The download did not complete. Please try again."
                    : download.ErrorMessage;
                return PublishSnapshot();
            }

            // SHA-256 check #1 right after download finishes
            if (!SignedUpdateVerifier.VerifyFileSha256(destinationPath, target.Sha256))
            {
                _cacheStore.CleanupOldDownloads();
                _phase = UpdateWorkflowPhase.UpdateAvailable;
                _downloadProgressPercent = 0;
                _lastErrorMessage = "The update couldn't be verified and was deleted.";
                return PublishSnapshot();
            }

            _stagedInstallerPath = destinationPath;
            _downloadProgressPercent = 100;
            _phase = UpdateWorkflowPhase.ReadyToInstall;
            _lastErrorMessage = null;
            return PublishSnapshot();
        }
        catch (OperationCanceledException)
        {
            _cacheStore.CleanupOldDownloads();
            _phase = _availableUpdate is not null ? UpdateWorkflowPhase.UpdateAvailable : UpdateWorkflowPhase.Idle;
            _downloadProgressPercent = 0;
            _lastErrorMessage = "Download cancelled.";
            return PublishSnapshot();
        }
        catch
        {
            _cacheStore.CleanupOldDownloads();
            _phase = _availableUpdate is not null ? UpdateWorkflowPhase.UpdateAvailable : UpdateWorkflowPhase.Idle;
            _downloadProgressPercent = 0;
            _lastErrorMessage = "The update couldn't be downloaded or verified.";
            return PublishSnapshot();
        }
        finally
        {
            _operationGate.Release();
        }
    }

    /// <summary>
    /// Click #2 ("Update and restart"): checks busy/unsaved-work guard first, re-verifies
    /// SHA-256 immediately before launching, locks out new work, and invokes launchInstaller.
    /// </summary>
    public (bool Started, string? ErrorMessage) TryBeginUpdateAndRestart(
        Func<UpdateBlockerInfo> evaluateBusyGuard,
        Func<string, bool> launchInstaller)
    {
        ArgumentNullException.ThrowIfNull(evaluateBusyGuard);
        ArgumentNullException.ThrowIfNull(launchInstaller);

        if (!IsInstalledCopy || _availableUpdate is null || _phase != UpdateWorkflowPhase.ReadyToInstall)
        {
            return (false, "No verified update is ready to install.");
        }

        // 1. Refuse if the app is busy or has unfinished/unsaved work
        UpdateBlockerInfo guard = evaluateBusyGuard();
        if (!guard.CanProceed)
        {
            _lastErrorMessage = guard.Reason ?? "Finish your current task before updating.";
            PublishSnapshot();
            return (false, _lastErrorMessage);
        }

        // 2. Re-verify SHA-256 immediately before launching (check #2)
        if (string.IsNullOrWhiteSpace(_stagedInstallerPath) ||
            !SignedUpdateVerifier.VerifyBeforeExecuteOrDelete(_stagedInstallerPath, _availableUpdate.Sha256))
        {
            _stagedInstallerPath = null;
            _cacheStore.CleanupOldDownloads();
            _phase = UpdateWorkflowPhase.UpdateAvailable;
            _downloadProgressPercent = 0;
            _lastErrorMessage = "The update couldn't be verified and was deleted.";
            PublishSnapshot();
            return (false, _lastErrorMessage);
        }

        // 3. Lock out new work and start the silent installer
        _phase = UpdateWorkflowPhase.LaunchingInstaller;
        _lastErrorMessage = null;
        PublishSnapshot();

        bool launched = launchInstaller(_stagedInstallerPath);
        if (!launched)
        {
            _phase = UpdateWorkflowPhase.ReadyToInstall;
            _lastErrorMessage = "Could not start the update installer.";
            PublishSnapshot();
            return (false, _lastErrorMessage);
        }

        return (true, null);
    }

    public UpdateStatusSnapshot GetSnapshot()
    {
        bool isDeferred = _availableUpdate is not null &&
                          string.Equals(
                              _cachedState.DismissedVersion,
                              _availableUpdate.LatestVersion.ToString(),
                              StringComparison.OrdinalIgnoreCase);

        return new UpdateStatusSnapshot(
            CurrentVersion: CurrentVersion,
            IsInstalledCopy: IsInstalledCopy,
            Phase: _phase,
            AvailableUpdate: _availableUpdate,
            IsDeferred: isDeferred,
            DownloadProgressPercent: _downloadProgressPercent,
            LastCheckedUtc: _cachedState.LastCheckedUtc,
            LastOutcome: _cachedState.LastOutcome,
            LastCheckSummary: _cachedState.LastOutcomeMessage,
            ErrorMessage: _lastErrorMessage,
            StagedInstallerPath: _stagedInstallerPath);
    }

    private UpdateStatusSnapshot PublishSnapshot()
    {
        UpdateStatusSnapshot snap = GetSnapshot();
        StatusChanged?.Invoke(this, snap);
        return snap;
    }

    private readonly record struct SignedManifestCheckDetail(
        UpdateAvailability? AvailableUpdate,
        bool IsSignatureOrSchemaInvalid);

    private SignedManifestCheckDetail VerifyWithReason(byte[] rawBytes)
    {
        // First verify with normal running version
        UpdateAvailability? update = SignedUpdateVerifier.VerifyManifestBytes(
            rawBytes,
            CurrentVersion,
            _trustedPublicKeys,
            _expectedProduct,
            _repoBaseUrl);

        if (update is not null)
        {
            return new SignedManifestCheckDetail(update, IsSignatureOrSchemaInvalid: false);
        }

        // Distinguish "valid signed manifest, just not newer than running version" vs "unsigned/invalid"
        UpdateAvailability? validAgainstZero = SignedUpdateVerifier.VerifyManifestBytes(
            rawBytes,
            "0.0.0",
            _trustedPublicKeys,
            _expectedProduct,
            _repoBaseUrl);

        if (validAgainstZero is not null)
        {
            // Signature and schema are 100% valid — user is simply up to date!
            return new SignedManifestCheckDetail(null, IsSignatureOrSchemaInvalid: false);
        }

        return new SignedManifestCheckDetail(null, IsSignatureOrSchemaInvalid: true);
    }
}
