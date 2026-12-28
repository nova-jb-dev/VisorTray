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
    private VisorSettings? _settings;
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
        _settings = _settingsStore.Load();

        // Ensure settings file is created on first run for easy verification
        if (!File.Exists(_settingsStore.FilePath))
        {
            _settingsStore.Save(_settings);
        }

        SetupTrayIcon();

        _visorWindow = new VisorWindow(_settings);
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
        menu.Items.Add("Toggle Visor Pill", null, (_, _) => ToggleVisorVisibility());
        menu.Items.Add("Open Data Folder", null, (_, _) => OpenSettingsFolder());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Exit VisorTray", null, (_, _) => ShutdownApp());

        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "VisorTray v0.1.0-beta",
            Icon = LoadTrayIcon(),
            ContextMenuStrip = menu,
            Visible = true
        };

        _trayIcon.DoubleClick += (_, _) => ToggleVisorVisibility();
    }

    private void ToggleVisorVisibility()
    {
        if (_visorWindow is null)
        {
            return;
        }

        if (_visorWindow.IsVisible)
        {
            _visorWindow.Hide();
        }
        else
        {
            _visorWindow.PositionTopCenter();
            _visorWindow.Show();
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
