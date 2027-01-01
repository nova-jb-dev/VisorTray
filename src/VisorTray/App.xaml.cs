using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows;
using VisorTray.Core.Settings;
using VisorTray.Core.Updates;
using VisorTray.Services;
using VisorTray.Views;
using Application = System.Windows.Application;

namespace VisorTray;

public partial class App : Application
{
    private SingleInstanceGuard? _singleInstance;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private VisorWindow? _visorWindow;
    private TrayFlyoutWindow? _trayFlyout;
    private SettingsWindow? _settingsWindow;
    private SettingsStore? _settingsStore;
    private UpdateCheckService? _updateService;
    private VisorSettings _settings = new();
    private bool _isShuttingDown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        RegisterExceptionHandlers();

        _singleInstance = new SingleInstanceGuard("VisorTray_SingleInstance_Mutex");
        if (!_singleInstance.IsPrimaryInstance)
        {
            System.Windows.MessageBox.Show(
                "VisorTray is already running in your system tray.",
                "VisorTray",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        _settingsStore = new SettingsStore();
        bool launchedAtStartup = e.Args.Any(a => string.Equals(a, "--startup", StringComparison.OrdinalIgnoreCase));
        bool isFirstRun = !File.Exists(_settingsStore.FilePath);

        _settings = _settingsStore.Load();
        StartupRegistrationService.SyncFromSettings(_settings);

        if (isFirstRun)
        {
            _settingsStore.Save(_settings);
        }

        _visorWindow = new VisorWindow(_settings)
        {
            OpenSettingsRequested = () => OpenSettingsWindow(openUserGuide: false),
            OpenUserGuideRequested = () => OpenSettingsWindow(openUserGuide: true),
            MutateSettingsRequested = UpdateSettings
        };

        _updateService = new UpdateCheckService();
        _updateService.StatusChanged += (_, snap) => Dispatcher.BeginInvoke(() => ApplyUpdateStatusToUi(snap));
        _updateService.Configure(_settings.CheckForUpdates);

        SetupTrayIcon();
        ApplyUpdateStatusToUi(_updateService.Snapshot);
        _visorWindow.Show();

        if (isFirstRun && !launchedAtStartup)
        {
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Loaded,
                () => OpenSettingsWindow(openUserGuide: true));
        }
    }

    private void RegisterExceptionHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            CrashLogger.Log("UI", args.Exception);
            System.Windows.MessageBox.Show(
                $"VisorTray encountered an unexpected error:\n{args.Exception.Message}\n\nLog saved to:\n{CrashLogger.LogFilePath}",
                "VisorTray Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                CrashLogger.Log("AppDomain", ex);
            }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            CrashLogger.Log("Task", args.Exception);
            args.SetObserved();
        };
    }

    private void SetupTrayIcon()
    {
        _trayFlyout = new TrayFlyoutWindow(
            getSettings: () => _settings,
            isVisorHidden: () => _visorWindow?.IsManuallyHidden ?? false,
            getLiveStatus: () => _visorWindow?.GetLiveStatusSummary() ?? $"{AppVersionInfo.DisplayTag} · Ready",
            getUpdateStatus: () => _updateService?.Snapshot ?? CreateFallbackUpdateSnapshot(),
            mutateSettings: UpdateSettings,
            onToggleExpand: () => _visorWindow?.TogglePinnedExpanded(),
            onOpenClipboard: () => _visorWindow?.OpenClipboardTab(),
            onOpenOmnisearch: () => _visorWindow?.OpenOmnisearch(),
            onToggleVisorVisible: () => _visorWindow?.ToggleManualVisibility(),
            onOpenSettings: () => OpenSettingsWindow(openUserGuide: false),
            onOpenUserGuide: () => OpenSettingsWindow(openUserGuide: true),
            onOpenDataFolder: OpenSettingsFolder,
            onDownloadUpdate: StartUpdateDownload,
            onUpdateAndRestart: TriggerUpdateAndRestart,
            onOpenReleaseNotes: OpenAvailableReleaseNotes,
            onDeferUpdate: DeferUpdate,
            onResumeUpdate: ResumeUpdate,
            onExit: ShutdownApp);

        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = $"VisorTray {AppVersionInfo.DisplayTag}",
            Icon = LoadTrayIcon(),
            Visible = true
        };

        // Both left-click and right-click open the stylised PulseDesk-style custom tray popout
        _trayIcon.MouseUp += (_, args) =>
        {
            if (args.Button is System.Windows.Forms.MouseButtons.Left or System.Windows.Forms.MouseButtons.Right)
            {
                Dispatcher.BeginInvoke(ToggleTrayFlyout);
            }
        };
    }

    private void ToggleTrayFlyout()
    {
        if (_trayFlyout is null)
        {
            return;
        }

        if (_trayFlyout.IsVisible)
        {
            _trayFlyout.Hide();
            return;
        }

        if (_trayFlyout.WasJustClosed)
        {
            return;
        }

        _trayFlyout.ShowNearTray();
    }

    private void OpenSettingsWindow(bool openUserGuide = false)
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.LoadFromSettings();
            _settingsWindow.ShowSection(openUserGuide);
            if (_settingsWindow.WindowState == WindowState.Minimized)
            {
                _settingsWindow.WindowState = WindowState.Normal;
            }
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(
            getSettings: () => _settings,
            mutateSettings: UpdateSettings,
            validateHotkeys: (toggle, clip, omni) => _visorWindow?.TryApplyHotkeys(toggle, clip, omni) ?? (true, true, true),
            setHotkeysSuspended: suspended =>
            {
                if (suspended)
                {
                    _visorWindow?.SuspendHotkeys();
                }
                else
                {
                    _visorWindow?.ResumeHotkeys();
                }
            },
            onOpenDataFolder: OpenSettingsFolder,
            getUpdateStatus: () => _updateService?.Snapshot ?? CreateFallbackUpdateSnapshot(),
            onCheckUpdatesNow: () => _ = _updateService?.CheckNowManualAsync(),
            onDownloadUpdate: StartUpdateDownload,
            onUpdateAndRestart: TriggerUpdateAndRestart,
            onOpenReleaseNotes: OpenAvailableReleaseNotes,
            onDeferUpdate: DeferUpdate,
            startInUserGuide: openUserGuide);

        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void UpdateSettings(Action<VisorSettings> mutate)
    {
        mutate(_settings);
        _settingsStore?.Save(_settings);
        _visorWindow?.ApplySettings(_settings);
        _updateService?.Configure(_settings.CheckForUpdates);
    }

    private UpdateStatusSnapshot CreateFallbackUpdateSnapshot() => new(
        CurrentVersion: AppVersionInfo.SemVer,
        IsInstalledCopy: UpdateInstallService.IsInstalledCopy(),
        Phase: UpdateWorkflowPhase.Idle,
        AvailableUpdate: null,
        IsDeferred: false,
        DownloadProgressPercent: 0,
        LastCheckedUtc: null,
        LastOutcome: UpdateCheckOutcomeKind.NeverChecked,
        LastCheckSummary: "Not checked yet.",
        ErrorMessage: null,
        StagedInstallerPath: null);

    private void ApplyUpdateStatusToUi(UpdateStatusSnapshot snap)
    {
        UpdateTrayTooltip(snap);
        _visorWindow?.SetUpdateStatus(snap);
        _trayFlyout?.RefreshUpdateBanner();
        _settingsWindow?.RefreshUpdateUi(snap);
    }

    private void UpdateTrayTooltip(UpdateStatusSnapshot snap)
    {
        if (_trayIcon is null)
        {
            return;
        }

        string text = snap.AvailableUpdate is not null && snap.Phase == UpdateWorkflowPhase.ReadyToInstall
            ? $"VisorTray · {snap.AvailableUpdate.LatestTag} ready to install"
            : snap.AvailableUpdate is not null
                ? $"VisorTray · Update {snap.AvailableUpdate.LatestTag} available"
                : $"VisorTray {AppVersionInfo.DisplayTag}";
        _trayIcon.Text = text.Length <= 63 ? text : text[..63];
    }

    private void StartUpdateDownload()
    {
        if (_updateService is null)
        {
            return;
        }

        _ = _updateService.DownloadUpdateAsync();
    }

    private void TriggerUpdateAndRestart()
    {
        if (_updateService is null)
        {
            return;
        }

        var (started, _) = _updateService.TryBeginUpdateAndRestart(EvaluateUpdateReadiness);
        if (started)
        {
            _visorWindow?.SetUpdateLock(true);
            ShutdownApp();
        }
    }

    private UpdateBlockerInfo EvaluateUpdateReadiness()
    {
        _visorWindow?.FlushScratchpadNow();

        bool hasTimers = _visorWindow?.HasActiveTimers ?? false;
        string? timerSummary = _visorWindow?.GetActiveTimerSummary();
        bool shelfBusy = _visorWindow?.IsFileShelfBusy ?? false;
        bool settingsEditing = _settingsWindow?.IsEditingOrCapturing ?? false;
        bool notesEditing = _visorWindow?.IsScratchpadEditing ?? false;

        return UpdateReadinessGuard.Evaluate(
            hasActiveTimers: hasTimers,
            activeTimerSummary: timerSummary,
            isFileShelfBusy: shelfBusy,
            isSettingsEditing: settingsEditing,
            hasUnsavedNotes: notesEditing);
    }

    private void OpenAvailableReleaseNotes()
    {
        UpdateAvailability? update = _updateService?.AvailableUpdate;
        if (update is not null)
        {
            UpdateInstallService.OpenReleasePage(update);
        }
    }

    private void DeferUpdate()
    {
        _updateService?.DeferCurrentUpdate();
    }

    private void ResumeUpdate()
    {
        _updateService?.ResumeDeferredUpdate();
    }

    private void OpenSettingsFolder()
    {
        if (_settingsStore is null)
        {
            return;
        }

        string? dir = Path.GetDirectoryName(_settingsStore.FilePath);
        if (string.IsNullOrWhiteSpace(dir))
        {
            return;
        }

        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo
        {
            FileName = dir,
            UseShellExecute = true
        });
    }

    private static Icon LoadTrayIcon()
    {
        try
        {
            var info = GetResourceStream(new Uri("pack://application:,,,/Assets/VisorTray.ico"));
            if (info is not null)
            {
                using var stream = info.Stream;
                return new Icon(stream);
            }
        }
        catch
        {
            // Fall back to default application icon
        }

        return SystemIcons.Application;
    }

    private void ShutdownApp()
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _settingsWindow?.Close();
        _settingsWindow = null;

        _trayFlyout?.Close();
        _trayFlyout = null;

        _visorWindow?.Close();
        _visorWindow = null;

        _updateService?.Dispose();
        _updateService = null;

        _singleInstance?.Dispose();
        _singleInstance = null;

        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _singleInstance?.Dispose();
        _singleInstance = null;

        base.OnExit(e);
    }
}
