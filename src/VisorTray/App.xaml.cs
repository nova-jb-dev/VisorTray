using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows;
using VisorTray.Core.Settings;
using VisorTray.Services;
using VisorTray.Views;
using Application = System.Windows.Application;

namespace VisorTray;

public partial class App : Application
{
    private SingleInstanceGuard? _singleInstance;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private VisorWindow? _visorWindow;
    private SettingsStore? _settingsStore;
    private VisorSettings _settings = new();
    private bool _isShuttingDown;

    private System.Windows.Forms.ToolStripMenuItem? _flushStyleItem;
    private System.Windows.Forms.ToolStripMenuItem? _floatingStyleItem;
    private System.Windows.Forms.ToolStripMenuItem? _compactIdleItem;
    private System.Windows.Forms.ToolStripMenuItem? _autoHideIdleItem;
    private System.Windows.Forms.ToolStripMenuItem? _reduceMotionItem;
    private System.Windows.Forms.ToolStripMenuItem? _fullscreenHideItem;
    private System.Windows.Forms.ToolStripMenuItem? _captureExcludeItem;
    private System.Windows.Forms.ToolStripMenuItem? _privacyModeItem;
    private System.Windows.Forms.ToolStripMenuItem? _nowPlayingItem;
    private System.Windows.Forms.ToolStripMenuItem? _volumeHudItem;
    private System.Windows.Forms.ToolStripMenuItem? _chargingPeekItem;
    private System.Windows.Forms.ToolStripMenuItem? _fileShelfItem;
    private System.Windows.Forms.ToolStripMenuItem? _clipboardHistoryItem;
    private System.Windows.Forms.ToolStripMenuItem? _calendarItem;
    private System.Windows.Forms.ToolStripMenuItem? _shelfRetOffItem;
    private System.Windows.Forms.ToolStripMenuItem? _shelfRet5hItem;
    private System.Windows.Forms.ToolStripMenuItem? _shelfRet1dItem;
    private System.Windows.Forms.ToolStripMenuItem? _shelfRet7dItem;
    private System.Windows.Forms.ToolStripMenuItem? _shelfRet30dItem;
    private System.Windows.Forms.ToolStripMenuItem? _clipRet1dItem;
    private System.Windows.Forms.ToolStripMenuItem? _clipRet7dItem;
    private System.Windows.Forms.ToolStripMenuItem? _clipRet30dItem;
    private System.Windows.Forms.ToolStripMenuItem? _toggleHideItem;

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
        _settings = _settingsStore.Load();

        if (!File.Exists(_settingsStore.FilePath))
        {
            _settingsStore.Save(_settings);
        }

        _visorWindow = new VisorWindow(_settings);
        _visorWindow.VisualStateChanged += (_, _) => SyncTrayMenuChecks();

        SetupTrayIcon();
        _visorWindow.Show();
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
        var menu = new System.Windows.Forms.ContextMenuStrip();

        menu.Items.Add($"Expand / Collapse Visor ({_settings.ToggleHotkey})", null, (_, _) => _visorWindow?.TogglePinnedExpanded());
        menu.Items.Add($"Open Clipboard History ({_settings.ClipboardHotkey})", null, (_, _) => _visorWindow?.OpenClipboardTab());

        _toggleHideItem = new System.Windows.Forms.ToolStripMenuItem("Hide Visor");
        _toggleHideItem.Click += (_, _) => _visorWindow?.ToggleManualVisibility();
        menu.Items.Add(_toggleHideItem);

        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

        var styleMenu = new System.Windows.Forms.ToolStripMenuItem("Appearance Style");
        _flushStyleItem = new System.Windows.Forms.ToolStripMenuItem("Flush Top-Edge", null, (_, _) => UpdateSettings(s => s.Style = VisorStyle.FlushTopEdge));
        _floatingStyleItem = new System.Windows.Forms.ToolStripMenuItem("Floating Capsule", null, (_, _) => UpdateSettings(s => s.Style = VisorStyle.FloatingCapsule));
        styleMenu.DropDownItems.Add(_flushStyleItem);
        styleMenu.DropDownItems.Add(_floatingStyleItem);
        menu.Items.Add(styleMenu);

        var idleMenu = new System.Windows.Forms.ToolStripMenuItem("Idle Mode");
        _compactIdleItem = new System.Windows.Forms.ToolStripMenuItem("Compact Pill", null, (_, _) => UpdateSettings(s => s.IdleMode = VisorIdleMode.CompactPill));
        _autoHideIdleItem = new System.Windows.Forms.ToolStripMenuItem("Auto-Hide Edge Strip", null, (_, _) => UpdateSettings(s => s.IdleMode = VisorIdleMode.AutoHideEdgeStrip));
        idleMenu.DropDownItems.Add(_compactIdleItem);
        idleMenu.DropDownItems.Add(_autoHideIdleItem);
        menu.Items.Add(idleMenu);

        _reduceMotionItem = new System.Windows.Forms.ToolStripMenuItem("Reduce Motion", null, (_, _) => UpdateSettings(s => s.ReduceMotion = !s.ReduceMotion));
        _fullscreenHideItem = new System.Windows.Forms.ToolStripMenuItem("Auto-Hide in Fullscreen", null, (_, _) => UpdateSettings(s => s.HideInFullscreen = !s.HideInFullscreen));
        _captureExcludeItem = new System.Windows.Forms.ToolStripMenuItem("Exclude from Screen Capture", null, (_, _) => UpdateSettings(s => s.ExcludeFromScreenCapture = !s.ExcludeFromScreenCapture));
        _privacyModeItem = new System.Windows.Forms.ToolStripMenuItem("Privacy Mode (Mask Clipboard)", null, (_, _) => UpdateSettings(s => s.PrivacyMode = !s.PrivacyMode));
        _nowPlayingItem = new System.Windows.Forms.ToolStripMenuItem("Now Playing Module", null, (_, _) => UpdateSettings(s => s.EnableNowPlaying = !s.EnableNowPlaying));
        _volumeHudItem = new System.Windows.Forms.ToolStripMenuItem("Volume HUD Peek", null, (_, _) => UpdateSettings(s => s.EnableVolumeHud = !s.EnableVolumeHud));
        _chargingPeekItem = new System.Windows.Forms.ToolStripMenuItem("Charging / Battery Peek", null, (_, _) => UpdateSettings(s => s.EnableChargingPeek = !s.EnableChargingPeek));
        _fileShelfItem = new System.Windows.Forms.ToolStripMenuItem("Temporary File Shelf", null, (_, _) => UpdateSettings(s => s.EnableFileShelf = !s.EnableFileShelf));
        _clipboardHistoryItem = new System.Windows.Forms.ToolStripMenuItem("Clipboard History", null, (_, _) => UpdateSettings(s => s.EnableClipboardHistory = !s.EnableClipboardHistory));
        _calendarItem = new System.Windows.Forms.ToolStripMenuItem("Outlook Calendar", null, (_, _) => UpdateSettings(s => s.EnableCalendar = !s.EnableCalendar));

        var shelfRetMenu = new System.Windows.Forms.ToolStripMenuItem("File Shelf Auto-Remove");
        _shelfRetOffItem = new System.Windows.Forms.ToolStripMenuItem("Off (Manual only)", null, (_, _) => UpdateSettings(s => s.ShelfRetentionHours = 0));
        _shelfRet5hItem = new System.Windows.Forms.ToolStripMenuItem("After 5 Hours", null, (_, _) => UpdateSettings(s => s.ShelfRetentionHours = 5));
        _shelfRet1dItem = new System.Windows.Forms.ToolStripMenuItem("After 1 Day", null, (_, _) => UpdateSettings(s => s.ShelfRetentionHours = 24));
        _shelfRet7dItem = new System.Windows.Forms.ToolStripMenuItem("After 7 Days", null, (_, _) => UpdateSettings(s => s.ShelfRetentionHours = 168));
        _shelfRet30dItem = new System.Windows.Forms.ToolStripMenuItem("After 30 Days", null, (_, _) => UpdateSettings(s => s.ShelfRetentionHours = 720));
        shelfRetMenu.DropDownItems.AddRange([_shelfRetOffItem, _shelfRet5hItem, _shelfRet1dItem, _shelfRet7dItem, _shelfRet30dItem]);

        var clipRetMenu = new System.Windows.Forms.ToolStripMenuItem("Clipboard Retention");
        _clipRet1dItem = new System.Windows.Forms.ToolStripMenuItem("24 Hours", null, (_, _) => UpdateSettings(s => s.ClipboardRetentionDays = 1));
        _clipRet7dItem = new System.Windows.Forms.ToolStripMenuItem("7 Days", null, (_, _) => UpdateSettings(s => s.ClipboardRetentionDays = 7));
        _clipRet30dItem = new System.Windows.Forms.ToolStripMenuItem("30 Days", null, (_, _) => UpdateSettings(s => s.ClipboardRetentionDays = 30));
        clipRetMenu.DropDownItems.AddRange([_clipRet1dItem, _clipRet7dItem, _clipRet30dItem]);

        menu.Items.Add(_reduceMotionItem);
        menu.Items.Add(_fullscreenHideItem);
        menu.Items.Add(_captureExcludeItem);
        menu.Items.Add(_privacyModeItem);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(_nowPlayingItem);
        menu.Items.Add(_volumeHudItem);
        menu.Items.Add(_chargingPeekItem);
        menu.Items.Add(_fileShelfItem);
        menu.Items.Add(shelfRetMenu);
        menu.Items.Add(_clipboardHistoryItem);
        menu.Items.Add(clipRetMenu);
        menu.Items.Add(_calendarItem);

        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("⚙  VisorTray Settings (Stage 7)", null, (_, _) => OpenSettingsFolder());
        menu.Items.Add("Open Data Folder", null, (_, _) => OpenSettingsFolder());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Exit VisorTray", null, (_, _) => ShutdownApp());

        SyncTrayMenuChecks();

        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "VisorTray v0.1.0-beta",
            Icon = LoadTrayIcon(),
            ContextMenuStrip = menu,
            Visible = true
        };

        // Single left-click opens the tray menu directly (same UX for quick cogwheel / settings access)
        _trayIcon.MouseUp += (_, args) =>
        {
            if (args.Button == System.Windows.Forms.MouseButtons.Left)
            {
                var showContextMenu = typeof(System.Windows.Forms.NotifyIcon).GetMethod(
                    "ShowContextMenu",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                showContextMenu?.Invoke(_trayIcon, null);
            }
        };
    }

    private void UpdateSettings(Action<VisorSettings> mutate)
    {
        mutate(_settings);
        _settingsStore?.Save(_settings);
        _visorWindow?.ApplySettings(_settings);
        SyncTrayMenuChecks();
    }

    private void SyncTrayMenuChecks()
    {
        if (_flushStyleItem is not null) _flushStyleItem.Checked = _settings.Style == VisorStyle.FlushTopEdge;
        if (_floatingStyleItem is not null) _floatingStyleItem.Checked = _settings.Style == VisorStyle.FloatingCapsule;
        if (_compactIdleItem is not null) _compactIdleItem.Checked = _settings.IdleMode == VisorIdleMode.CompactPill;
        if (_autoHideIdleItem is not null) _autoHideIdleItem.Checked = _settings.IdleMode == VisorIdleMode.AutoHideEdgeStrip;
        if (_reduceMotionItem is not null) _reduceMotionItem.Checked = _settings.ReduceMotion;
        if (_fullscreenHideItem is not null) _fullscreenHideItem.Checked = _settings.HideInFullscreen;
        if (_captureExcludeItem is not null) _captureExcludeItem.Checked = _settings.ExcludeFromScreenCapture;
        if (_privacyModeItem is not null) _privacyModeItem.Checked = _settings.PrivacyMode;
        if (_nowPlayingItem is not null) _nowPlayingItem.Checked = _settings.EnableNowPlaying;
        if (_volumeHudItem is not null) _volumeHudItem.Checked = _settings.EnableVolumeHud;
        if (_chargingPeekItem is not null) _chargingPeekItem.Checked = _settings.EnableChargingPeek;
        if (_fileShelfItem is not null) _fileShelfItem.Checked = _settings.EnableFileShelf;
        if (_clipboardHistoryItem is not null) _clipboardHistoryItem.Checked = _settings.EnableClipboardHistory;
        if (_calendarItem is not null) _calendarItem.Checked = _settings.EnableCalendar;
        if (_shelfRetOffItem is not null) _shelfRetOffItem.Checked = _settings.ShelfRetentionHours == 0;
        if (_shelfRet5hItem is not null) _shelfRet5hItem.Checked = _settings.ShelfRetentionHours == 5;
        if (_shelfRet1dItem is not null) _shelfRet1dItem.Checked = _settings.ShelfRetentionHours == 24;
        if (_shelfRet7dItem is not null) _shelfRet7dItem.Checked = _settings.ShelfRetentionHours == 168;
        if (_shelfRet30dItem is not null) _shelfRet30dItem.Checked = _settings.ShelfRetentionHours == 720;
        if (_clipRet1dItem is not null) _clipRet1dItem.Checked = _settings.ClipboardRetentionDays == 1;
        if (_clipRet7dItem is not null) _clipRet7dItem.Checked = _settings.ClipboardRetentionDays == 7;
        if (_clipRet30dItem is not null) _clipRet30dItem.Checked = _settings.ClipboardRetentionDays == 30;
        if (_toggleHideItem is not null && _visorWindow is not null)
        {
            _toggleHideItem.Checked = _visorWindow.IsManuallyHidden;
        }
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

        _visorWindow?.Close();
        _visorWindow = null;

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
