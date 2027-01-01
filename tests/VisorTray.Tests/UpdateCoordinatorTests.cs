using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VisorTray.Core.Updates;
using Xunit;

namespace VisorTray.Tests;

public sealed class UpdateCoordinatorTests : IDisposable
{
    private readonly string _tempDir;
    private readonly ECDsa _mainKey;
    private readonly ECDsa _spareKey;
    private readonly string _mainPub;
    private readonly string _sparePub;

    public UpdateCoordinatorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"VisorTrayUpdateCoord_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _mainKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _spareKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _mainPub = Convert.ToBase64String(_mainKey.ExportSubjectPublicKeyInfo());
        _sparePub = Convert.ToBase64String(_spareKey.ExportSubjectPublicKeyInfo());
    }

    public void Dispose()
    {
        _mainKey.Dispose();
        _spareKey.Dispose();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void NumericVersionComparison_Treats1_10_0AsNewerThan1_9_0_AndRejectsSameOrOlder()
    {
        byte[] manifest110 = CreateSignedManifest(_mainKey, "VisorTray", "1.10.0", "VisorTray-Setup.exe", new string('a', 64));

        var newer = SignedUpdateVerifier.VerifyManifestBytes(manifest110, "1.9.0", [_mainPub, _sparePub]);
        Assert.NotNull(newer);
        Assert.Equal(new Version(1, 10, 0), newer!.LatestVersion);

        Assert.Null(SignedUpdateVerifier.VerifyManifestBytes(manifest110, "1.10.0", [_mainPub, _sparePub]));
        Assert.Null(SignedUpdateVerifier.VerifyManifestBytes(manifest110, "1.11.0", [_mainPub, _sparePub]));
        Assert.Null(SignedUpdateVerifier.VerifyManifestBytes(manifest110, "2.0.0", [_mainPub, _sparePub]));
    }

    [Theory]
    [InlineData(ManifestFetchStatus.NoInternet, UpdateCheckOutcomeKind.NoInternet, "No internet")]
    [InlineData(ManifestFetchStatus.NotFound, UpdateCheckOutcomeKind.NoReleaseYet, "No signed release")]
    [InlineData(ManifestFetchStatus.ServerError, UpdateCheckOutcomeKind.ServerError, "GitHub returned an error")]
    public async Task NetworkAndServerErrors_AreQuietInBackground_AndExplainWhyOnManualCheck(
        ManifestFetchStatus fetchStatus,
        UpdateCheckOutcomeKind expectedOutcome,
        string expectedSnippet)
    {
        var transport = new StubTransport { NextManifestResult = new ManifestFetchResult(fetchStatus) };
        var cache = new UpdateCacheStore(_tempDir);
        var coord = new UpdateCoordinator("0.2.1", isInstalledCopy: true, transport, cache, trustedPublicKeys: [_mainPub, _sparePub]);

        // Background check stays quiet (no ErrorMessage surfaced)
        UpdateStatusSnapshot bg = await coord.CheckForUpdatesAsync(isManual: false);
        Assert.Null(bg.ErrorMessage);
        Assert.Null(bg.AvailableUpdate);

        // Manual "Check now" explains why in plain words
        UpdateStatusSnapshot manual = await coord.CheckForUpdatesAsync(isManual: true);
        Assert.Equal(expectedOutcome, manual.LastOutcome);
        Assert.NotNull(manual.ErrorMessage);
        Assert.Contains(expectedSnippet, manual.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UnsignedManifest_IsQuietInBackground_AndExplainsNotSignedOnManualCheck()
    {
        byte[] unsignedJson = Encoding.UTF8.GetBytes("""{"signed":"{}","signature":"invalid"}""");
        var transport = new StubTransport { NextManifestResult = new ManifestFetchResult(ManifestFetchStatus.Ok, unsignedJson) };
        var cache = new UpdateCacheStore(_tempDir);
        var coord = new UpdateCoordinator("0.2.1", isInstalledCopy: true, transport, cache, trustedPublicKeys: [_mainPub, _sparePub]);

        UpdateStatusSnapshot bg = await coord.CheckForUpdatesAsync(isManual: false);
        Assert.Null(bg.ErrorMessage);
        Assert.Null(bg.AvailableUpdate);

        UpdateStatusSnapshot manual = await coord.CheckForUpdatesAsync(isManual: true);
        Assert.Equal(UpdateCheckOutcomeKind.UnsignedOrInvalid, manual.LastOutcome);
        Assert.Contains("isn't signed", manual.ErrorMessage ?? manual.LastCheckSummary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DailyCadence_RunsAtMostOnceADay_CanBeTurnedOff_AndReverifiesCachedManifestOnRestart()
    {
        DateTimeOffset clock = new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);
        byte[] installerBytes = Encoding.UTF8.GetBytes("installer-v0.2.2");
        string sha = Convert.ToHexString(SHA256.HashData(installerBytes)).ToLowerInvariant();
        byte[] manifest = CreateSignedManifest(_spareKey, "VisorTray", "0.2.2", "VisorTray-Setup.exe", sha);

        var transport = new StubTransport { NextManifestResult = new ManifestFetchResult(ManifestFetchStatus.Ok, manifest) };
        var cache = new UpdateCacheStore(_tempDir);

        // Stale installer file from an earlier run should be cleaned on startup
        string staleExe = Path.Combine(_tempDir, "old-stale.exe");
        File.WriteAllText(staleExe, "stale");

        var coord1 = new UpdateCoordinator("0.2.1", true, transport, cache, () => clock, [_mainPub, _sparePub]);
        coord1.InitializeFromCache();
        Assert.False(File.Exists(staleExe));
        Assert.True(coord1.ShouldRunBackgroundCheckNow());

        // Turn off daily auto-check -> background check must not run
        coord1.ConfigureAutoCheck(false);
        Assert.False(coord1.ShouldRunBackgroundCheckNow());
        await coord1.CheckForUpdatesAsync(isManual: false);
        Assert.Equal(0, transport.ManifestFetchCount);

        // Turn on daily auto-check -> runs once now
        coord1.ConfigureAutoCheck(true);
        UpdateStatusSnapshot first = await coord1.CheckForUpdatesAsync(isManual: false);
        Assert.Equal(1, transport.ManifestFetchCount);
        Assert.NotNull(first.AvailableUpdate);
        Assert.Equal("v0.2.2", first.AvailableUpdate!.LatestTag);

        // 12 hours later -> still within 24h, must NOT hit GitHub again
        clock = clock.AddHours(12);
        Assert.False(coord1.ShouldRunBackgroundCheckNow());
        await coord1.CheckForUpdatesAsync(isManual: false);
        Assert.Equal(1, transport.ManifestFetchCount);

        // Restart app (new coordinator) -> re-verifies cached manifest WITHOUT hitting GitHub
        var coord2 = new UpdateCoordinator("0.2.1", true, transport, cache, () => clock, [_mainPub, _sparePub]);
        UpdateStatusSnapshot restored = coord2.InitializeFromCache();
        Assert.Equal(1, transport.ManifestFetchCount);
        Assert.NotNull(restored.AvailableUpdate);
        Assert.Equal("v0.2.2", restored.AvailableUpdate!.LatestTag);

        // 24 hours later -> eligible to check again
        clock = clock.AddHours(13);
        Assert.True(coord2.ShouldRunBackgroundCheckNow());
        await coord2.CheckForUpdatesAsync(isManual: false);
        Assert.Equal(2, transport.ManifestFetchCount);

        // If cached manifest on disk is tampered, restart refuses and deletes it
        File.WriteAllText(cache.LastSignedManifestPath, """{"signed":"tampered","signature":"bad"}""");
        var coord3 = new UpdateCoordinator("0.2.1", true, transport, cache, () => clock, [_mainPub, _sparePub]);
        UpdateStatusSnapshot tamperedRestart = coord3.InitializeFromCache();
        Assert.Null(tamperedRestart.AvailableUpdate);
        Assert.False(File.Exists(cache.LastSignedManifestPath));
    }

    [Fact]
    public async Task DeferAndResume_AllowsUserToPutOffAndGetBackToWaitingUpdate()
    {
        byte[] manifest = CreateSignedManifest(_mainKey, "VisorTray", "0.2.2", "VisorTray-Setup.exe", new string('c', 64));
        var transport = new StubTransport { NextManifestResult = new ManifestFetchResult(ManifestFetchStatus.Ok, manifest) };
        var cache = new UpdateCacheStore(_tempDir);
        var coord = new UpdateCoordinator("0.2.1", true, transport, cache, trustedPublicKeys: [_mainPub, _sparePub]);

        UpdateStatusSnapshot found = await coord.CheckForUpdatesAsync(isManual: true);
        Assert.True(found.ShowAttentionIndicator);
        Assert.False(found.IsDeferred);

        UpdateStatusSnapshot deferred = coord.DeferCurrentUpdate();
        Assert.True(deferred.IsDeferred);
        Assert.False(deferred.ShowAttentionIndicator);
        Assert.NotNull(deferred.AvailableUpdate); // Still reachable in Settings & Tray

        UpdateStatusSnapshot resumed = coord.ResumeDeferredUpdate();
        Assert.False(resumed.IsDeferred);
        Assert.True(resumed.ShowAttentionIndicator);
    }

    [Fact]
    public async Task PartialDownload_AndPostDownloadTampering_AreRefusedAndDeleted()
    {
        byte[] realInstaller = Encoding.UTF8.GetBytes("genuine-visortray-installer-v0.2.2");
        string sha = Convert.ToHexString(SHA256.HashData(realInstaller)).ToLowerInvariant();
        byte[] manifest = CreateSignedManifest(_mainKey, "VisorTray", "0.2.2", "VisorTray-Setup.exe", sha);

        var transport = new StubTransport
        {
            NextManifestResult = new ManifestFetchResult(ManifestFetchStatus.Ok, manifest),
            DownloadHandler = (_, dest, _) =>
            {
                // Simulate partial download stopping part way
                File.WriteAllBytes(dest, realInstaller[..10]);
                return Task.FromResult(new InstallerDownloadResult(false, "The download stopped part way."));
            }
        };

        var cache = new UpdateCacheStore(_tempDir);
        var coord = new UpdateCoordinator("0.2.1", true, transport, cache, trustedPublicKeys: [_mainPub, _sparePub]);
        await coord.CheckForUpdatesAsync(isManual: true);

        // 1. Partial download fails and cleans up partial file
        UpdateStatusSnapshot partial = await coord.DownloadUpdateAsync();
        Assert.Equal(UpdateWorkflowPhase.UpdateAvailable, partial.Phase);
        Assert.Contains("part way", partial.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(_tempDir, "VisorTray-Setup.exe")));

        // 2. Clean download succeeds and reaches ReadyToInstall (two-click state)
        transport.DownloadHandler = (_, dest, progress) =>
        {
            progress?.Report(50);
            File.WriteAllBytes(dest, realInstaller);
            progress?.Report(100);
            return Task.FromResult(new InstallerDownloadResult(true));
        };

        UpdateStatusSnapshot ready = await coord.DownloadUpdateAsync();
        Assert.Equal(UpdateWorkflowPhase.ReadyToInstall, ready.Phase);
        Assert.Equal(100, ready.DownloadProgressPercent);
        Assert.NotNull(ready.StagedInstallerPath);

        // 3. Installer modified on disk AFTER download -> pre-launch check #2 refuses AND deletes it
        File.WriteAllBytes(ready.StagedInstallerPath!, Encoding.UTF8.GetBytes("evil-tampered-bytes"));
        bool launched = false;
        var (started, error) = coord.TryBeginUpdateAndRestart(
            () => UpdateBlockerInfo.Ready,
            _ => { launched = true; return true; });

        Assert.False(started);
        Assert.False(launched);
        Assert.Contains("verified", error!, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(ready.StagedInstallerPath!));
    }

    [Fact]
    public async Task UpdateAndRestart_RefusesWhileBusyOrUnsaved_AndLocksOnceStarted()
    {
        byte[] realInstaller = Encoding.UTF8.GetBytes("genuine-visortray-installer-v0.2.2");
        string sha = Convert.ToHexString(SHA256.HashData(realInstaller)).ToLowerInvariant();
        byte[] manifest = CreateSignedManifest(_mainKey, "VisorTray", "0.2.2", "VisorTray-Setup.exe", sha);

        var transport = new StubTransport
        {
            NextManifestResult = new ManifestFetchResult(ManifestFetchStatus.Ok, manifest),
            DownloadHandler = (_, dest, progress) =>
            {
                File.WriteAllBytes(dest, realInstaller);
                progress?.Report(100);
                return Task.FromResult(new InstallerDownloadResult(true));
            }
        };

        var cache = new UpdateCacheStore(_tempDir);
        var coord = new UpdateCoordinator("0.2.1", true, transport, cache, trustedPublicKeys: [_mainPub, _sparePub]);
        await coord.CheckForUpdatesAsync(isManual: true);
        await coord.DownloadUpdateAsync();

        // Busy guard refuses when timer is running
        bool launched = false;
        var (startedTimer, timerErr) = coord.TryBeginUpdateAndRestart(
            () => UpdateReadinessGuard.Evaluate(hasActiveTimers: true, activeTimerSummary: "Focus · 09:42", isFileShelfBusy: false, isSettingsEditing: false),
            _ => { launched = true; return true; });

        Assert.False(startedTimer);
        Assert.False(launched);
        Assert.Contains("Focus · 09:42", timerErr!, StringComparison.Ordinal);

        // Busy guard refuses when File Shelf transfer is active
        var (startedShelf, shelfErr) = coord.TryBeginUpdateAndRestart(
            () => UpdateReadinessGuard.Evaluate(false, null, isFileShelfBusy: true, isSettingsEditing: false),
            _ => { launched = true; return true; });
        Assert.False(startedShelf);
        Assert.Contains("File Shelf", shelfErr!, StringComparison.OrdinalIgnoreCase);

        // Busy guard refuses when Settings is capturing/editing
        var (startedSettings, settingsErr) = coord.TryBeginUpdateAndRestart(
            () => UpdateReadinessGuard.Evaluate(false, null, false, isSettingsEditing: true),
            _ => { launched = true; return true; });
        Assert.False(startedSettings);
        Assert.Contains("Settings", settingsErr!, StringComparison.OrdinalIgnoreCase);

        // Busy guard refuses when Scratchpad notes are actively being edited
        var (startedNotes, notesErr) = coord.TryBeginUpdateAndRestart(
            () => UpdateReadinessGuard.Evaluate(false, null, false, false, hasUnsavedNotes: true),
            _ => { launched = true; return true; });
        Assert.False(startedNotes);
        Assert.Contains("Scratchpad", notesErr!, StringComparison.OrdinalIgnoreCase);

        // Once clear -> launches installer and locks out new work
        var (startedOk, okErr) = coord.TryBeginUpdateAndRestart(
            () => UpdateReadinessGuard.Evaluate(false, null, false, false),
            _ => { launched = true; return true; });
        Assert.True(startedOk);
        Assert.Null(okErr);
        Assert.True(launched);
        Assert.True(coord.IsUpdateLaunchLocked);
    }

    [Fact]
    public async Task PortableCopy_DetectsSignedUpdate_ButNeverDownloadsOrInstalls()
    {
        byte[] manifest = CreateSignedManifest(_mainKey, "VisorTray", "0.2.2", "VisorTray-Setup.exe", new string('d', 64));
        var transport = new StubTransport
        {
            NextManifestResult = new ManifestFetchResult(ManifestFetchStatus.Ok, manifest),
            DownloadHandler = (_, _, _) => throw new InvalidOperationException("Portable copy must never download installer")
        };

        var cache = new UpdateCacheStore(_tempDir);
        var coord = new UpdateCoordinator("0.2.1", isInstalledCopy: false, transport, cache, trustedPublicKeys: [_mainPub, _sparePub]);

        UpdateStatusSnapshot found = await coord.CheckForUpdatesAsync(isManual: true);
        Assert.NotNull(found.AvailableUpdate);
        Assert.False(found.IsInstalledCopy);
        Assert.Equal("https://github.com/nova-jb-dev/VisorTray/releases/tag/v0.2.2", found.AvailableUpdate!.ReleasePageUrl.AbsoluteUri);

        // Attempting download or restart on portable copy must never call download or installer
        UpdateStatusSnapshot afterDownload = await coord.DownloadUpdateAsync();
        Assert.Equal(UpdateWorkflowPhase.UpdateAvailable, afterDownload.Phase);

        var (started, _) = coord.TryBeginUpdateAndRestart(() => UpdateBlockerInfo.Ready, _ => true);
        Assert.False(started);
    }

    private static byte[] CreateSignedManifest(
        ECDsa signingKey,
        string product,
        string version,
        string fileName,
        string sha256)
    {
        string signedText = JsonSerializer.Serialize(new
        {
            product,
            version,
            files = new
            {
                windows = new
                {
                    name = fileName,
                    sha256
                }
            }
        });

        byte[] sig = signingKey.SignData(
            Encoding.UTF8.GetBytes(signedText),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        string envelope = JsonSerializer.Serialize(new
        {
            signed = signedText,
            signature = Convert.ToBase64String(sig)
        });

        return Encoding.UTF8.GetBytes(envelope);
    }

    private sealed class StubTransport : IUpdateTransport
    {
        public int ManifestFetchCount { get; private set; }
        public ManifestFetchResult NextManifestResult { get; set; } = new(ManifestFetchStatus.NotFound);
        public Func<Uri, string, IProgress<int>?, Task<InstallerDownloadResult>>? DownloadHandler { get; set; }

        public Task<ManifestFetchResult> FetchSignedManifestAsync(
            string manifestUrl,
            int maxBytes,
            CancellationToken cancellationToken = default)
        {
            ManifestFetchCount++;
            return Task.FromResult(NextManifestResult);
        }

        public Task<InstallerDownloadResult> DownloadInstallerAsync(
            Uri downloadUrl,
            string destinationPath,
            IProgress<int>? progressPercent,
            CancellationToken cancellationToken = default)
        {
            if (DownloadHandler is not null)
            {
                return DownloadHandler(downloadUrl, destinationPath, progressPercent);
            }

            return Task.FromResult(new InstallerDownloadResult(false, "No download handler configured."));
        }
    }
}
