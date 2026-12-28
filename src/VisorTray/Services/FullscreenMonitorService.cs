using System.Windows.Threading;
using VisorTray.Native;

namespace VisorTray.Services;

/// <summary>
/// Detects fullscreen apps, games, and fullscreen browser video on the primary monitor
/// using SHQueryUserNotificationState plus a foreground-window primary-monitor coverage check.
/// </summary>
internal sealed class FullscreenMonitorService : IDisposable
{
    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "Windows.UI.Core.CoreWindow"
    };

    private readonly DispatcherTimer _timer;
    private readonly Func<nint> _getOwnHwnd;
    private bool _enabled = true;
    private bool _isFullscreenActive;

    public bool IsFullscreenActive => _isFullscreenActive;
    public event EventHandler<bool>? FullscreenStateChanged;

    public FullscreenMonitorService(Func<nint> getOwnHwnd)
    {
        _getOwnHwnd = getOwnHwnd;
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(750)
        };
        _timer.Tick += (_, _) => Poll();
    }

    public void Start(bool enabled)
    {
        _enabled = enabled;
        if (_enabled)
        {
            Poll();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            SetFullscreen(false);
        }
    }

    public void SetEnabled(bool enabled)
    {
        if (_enabled == enabled)
        {
            return;
        }

        Start(enabled);
    }

    private void Poll()
    {
        if (!_enabled)
        {
            SetFullscreen(false);
            return;
        }

        bool detected = DetectFullscreenOnPrimaryMonitor();
        SetFullscreen(detected);
    }

    private void SetFullscreen(bool active)
    {
        if (_isFullscreenActive == active)
        {
            return;
        }

        _isFullscreenActive = active;
        FullscreenStateChanged?.Invoke(this, active);
    }

    private bool DetectFullscreenOnPrimaryMonitor()
    {
        // 1. Official Windows notification state (games, D3D exclusive, presentations, F11 fullscreen)
        if (NativeMethods.SHQueryUserNotificationState(out var state) == 0)
        {
            if (state is NativeMethods.QueryUserNotificationState.Busy
                or NativeMethods.QueryUserNotificationState.RunningD3DFullScreen
                or NativeMethods.QueryUserNotificationState.PresentationMode)
            {
                return true;
            }
        }

        // 2. Fallback check for borderless fullscreen browsers (e.g. YouTube fullscreen) on the primary monitor
        nint fg = NativeMethods.GetForegroundWindow();
        nint own = _getOwnHwnd();
        if (fg == 0 || fg == own || !NativeMethods.IsWindowVisible(fg) || NativeMethods.IsIconic(fg))
        {
            return false;
        }

        string className = NativeMethods.GetWindowClassName(fg);
        if (ShellClasses.Contains(className))
        {
            return false;
        }

        nint primaryMonitor = NativeMethods.MonitorFromPoint(new NativeMethods.POINT { X = 0, Y = 0 }, NativeMethods.MonitorDefaultToPrimary);
        nint fgMonitor = NativeMethods.MonitorFromWindow(fg, NativeMethods.MonitorDefaultToNearest);
        if (primaryMonitor == 0 || fgMonitor != primaryMonitor)
        {
            return false;
        }

        if (!NativeMethods.TryGetPrimaryMonitor(out var monRect, out _, out _))
        {
            return false;
        }

        if (!NativeMethods.GetWindowRect(fg, out var winRect))
        {
            return false;
        }

        bool coversEntireMonitor =
            winRect.Left <= monRect.Left &&
            winRect.Top <= monRect.Top &&
            winRect.Right >= monRect.Right &&
            winRect.Bottom >= monRect.Bottom;

        if (!coversEntireMonitor)
        {
            return false;
        }

        // Distinguish true fullscreen from maximized window when taskbar is auto-hidden:
        // True fullscreen windows drop WS_CAPTION or extend past work area; maximized windows keep WS_CAPTION
        nint style = NativeMethods.GetWindowLongPtr(fg, NativeMethods.GwlStyle);
        bool hasCaption = (style & NativeMethods.WsCaption) == NativeMethods.WsCaption;
        return !hasCaption;
    }

    public void Dispose()
    {
        _timer.Stop();
    }
}
