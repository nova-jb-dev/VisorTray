using System.Windows.Threading;
using VisorTray.Core.Updates;

namespace VisorTray.Services;

/// <summary>
/// Manages VisorTray's signed self-update lifecycle on the desktop:
/// - Cleans old downloads &amp; re-verifies cached signed manifest on startup
/// - Checks in the background shortly after start at most once per 24 hours
/// - Re-checks if the app stays open past 24 hours
/// - Exposes manual "Check now", "Download update" (with progress), "Update and restart",
///   and "Later" / resume actions.
/// </summary>
internal sealed class UpdateCheckService : IDisposable
{
    private readonly UpdateCoordinator _coordinator;
    private readonly DispatcherTimer _initialDelayTimer;
    private readonly DispatcherTimer _cadenceTimer;
    private bool _disposed;

    public string CurrentVersion => _coordinator.CurrentVersion;
    public bool IsInstalledCopy => _coordinator.IsInstalledCopy;
    public bool IsUpdateLaunchLocked => _coordinator.IsUpdateLaunchLocked;
    public UpdateStatusSnapshot Snapshot => _coordinator.GetSnapshot();
    public UpdateAvailability? AvailableUpdate => Snapshot.AvailableUpdate;

    public event EventHandler<UpdateStatusSnapshot>? StatusChanged;

    public UpdateCheckService()
    {
        _coordinator = new UpdateCoordinator(
            currentVersion: AppVersionInfo.SemVer,
            isInstalledCopy: UpdateInstallService.IsInstalledCopy(),
            transport: new HttpUpdateTransport());

        _coordinator.StatusChanged += (_, snap) => StatusChanged?.Invoke(this, snap);

        // Clean stale downloads and re-verify cached signed manifest without contacting GitHub
        _coordinator.InitializeFromCache();

        // Non-blocking startup delay so app startup stays instant
        _initialDelayTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(10)
        };
        _initialDelayTimer.Tick += (_, _) =>
        {
            _initialDelayTimer.Stop();
            if (!_disposed && _coordinator.ShouldRunBackgroundCheckNow())
            {
                _ = _coordinator.CheckForUpdatesAsync(isManual: false);
            }
        };

        // Light hourly wake to check whether 24 hours have passed when left open
        _cadenceTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromHours(1)
        };
        _cadenceTimer.Tick += (_, _) =>
        {
            if (!_disposed && _coordinator.ShouldRunBackgroundCheckNow())
            {
                _ = _coordinator.CheckForUpdatesAsync(isManual: false);
            }
        };
    }

    public void Configure(bool checkOnceADay)
    {
        if (_disposed)
        {
            return;
        }

        _coordinator.ConfigureAutoCheck(checkOnceADay);

        if (checkOnceADay)
        {
            if (!_cadenceTimer.IsEnabled)
            {
                _cadenceTimer.Start();
            }

            if (_coordinator.ShouldRunBackgroundCheckNow() && !_initialDelayTimer.IsEnabled)
            {
                _initialDelayTimer.Start();
            }
        }
        else
        {
            _initialDelayTimer.Stop();
            _cadenceTimer.Stop();
        }
    }

    public Task<UpdateStatusSnapshot> CheckNowManualAsync()
    {
        if (_disposed)
        {
            return Task.FromResult(Snapshot);
        }

        return _coordinator.CheckForUpdatesAsync(isManual: true);
    }

    public Task<UpdateStatusSnapshot> DownloadUpdateAsync()
    {
        if (_disposed)
        {
            return Task.FromResult(Snapshot);
        }

        return _coordinator.DownloadUpdateAsync();
    }

    public UpdateStatusSnapshot DeferCurrentUpdate() => _coordinator.DeferCurrentUpdate();

    public UpdateStatusSnapshot ResumeDeferredUpdate() => _coordinator.ResumeDeferredUpdate();

    public (bool Started, string? ErrorMessage) TryBeginUpdateAndRestart(Func<UpdateBlockerInfo> evaluateBusyGuard)
    {
        return _coordinator.TryBeginUpdateAndRestart(
            evaluateBusyGuard,
            UpdateInstallService.LaunchSilentInstaller);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _initialDelayTimer.Stop();
        _cadenceTimer.Stop();
    }
}
