using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using VisorTray.Core.Settings;
using VisorTray.Core.Visor;
using VisorTray.Native;
using VisorTray.Services;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;

namespace VisorTray.Views;

public partial class VisorWindow : Window
{
    private readonly VisorStateMachine _stateMachine;
    private readonly VisorSpringEngine _springEngine;
    private readonly DispatcherTimer _hoverLeaveTimer;
    private readonly Stopwatch _frameClock = new();

    private VisorSettings _settings;
    private HwndSource? _hwndSource;
    private nint _hwnd;
    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;

    private VisorFrameState _currentFrame;
    private NativeMethods.RECT _cachedPillScreenRectPx;
    private bool _isRenderingHooked;
    private long _lastFrameTicks;
    private int _activeTabIndex;

    private GlobalHotkeyService? _hotkeyService;
    private FullscreenMonitorService? _fullscreenService;
    private DismissInputHookService? _dismissHookService;

    public bool IsPinnedExpanded => _stateMachine.IsPinnedExpanded;
    public bool IsManuallyHidden => _stateMachine.IsManuallyHidden;
    public event EventHandler? VisualStateChanged;

    public VisorWindow(VisorSettings settings)
    {
        _settings = settings.Clone();
        _stateMachine = new VisorStateMachine(_settings.IdleMode);

        VisorTargetMetrics initialTarget = VisorLayoutCalculator.GetTargetMetrics(_stateMachine.CurrentState, _settings.Style);
        _springEngine = new VisorSpringEngine(initialTarget);
        _currentFrame = _springEngine.CurrentFrame;

        InitializeComponent();

        Width = VisorLayoutCalculator.CanvasWidth;
        Height = VisorLayoutCalculator.CanvasHeight;

        _hoverLeaveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(220)
        };
        _hoverLeaveTimer.Tick += (_, _) =>
        {
            _hoverLeaveTimer.Stop();
            if (!PillSurface.IsMouseOver && !_stateMachine.IsPinnedExpanded)
            {
                _stateMachine.SetHovered(false);
            }
        };

        _stateMachine.StateChanged += OnVisorStateChanged;

        SelectTab(0);
        ApplyFrame(_currentFrame);
        UpdateChromeForState(_stateMachine.CurrentState);

        Loaded += (_, _) => AnchorToPrimaryMonitor();
        Closed += OnWindowClosed;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);

        if (_hwnd != 0)
        {
            NativeMethods.ApplyVisorWindowStyles(_hwnd, _settings.ExcludeFromScreenCapture);
        }

        if (_hwndSource is not null)
        {
            _hwndSource.AddHook(WndProc);

            _hotkeyService = new GlobalHotkeyService();
            _hotkeyService.Attach(_hwndSource);
            RegisterHotkeys();
        }

        _dismissHookService = new DismissInputHookService(
            Dispatcher,
            () => _cachedPillScreenRectPx,
            () => _stateMachine.Collapse());

        _fullscreenService = new FullscreenMonitorService(() => _hwnd);
        _fullscreenService.FullscreenStateChanged += (_, isFullscreen) =>
        {
            _stateMachine.SetFullscreenHidden(isFullscreen);
        };
        _fullscreenService.Start(_settings.HideInFullscreen);

        AnchorToPrimaryMonitor();
        UpdateCachedPillScreenRect();
    }

    public void ApplySettings(VisorSettings updated)
    {
        bool hotkeyChanged = !string.Equals(_settings.ToggleHotkey, updated.ToggleHotkey, StringComparison.OrdinalIgnoreCase);
        bool captureChanged = _settings.ExcludeFromScreenCapture != updated.ExcludeFromScreenCapture;
        bool fullscreenChanged = _settings.HideInFullscreen != updated.HideInFullscreen;

        _settings = updated.Clone();

        if (captureChanged && _hwnd != 0)
        {
            NativeMethods.SetCaptureExclusion(_hwnd, _settings.ExcludeFromScreenCapture);
        }

        if (fullscreenChanged)
        {
            _fullscreenService?.SetEnabled(_settings.HideInFullscreen);
        }

        if (hotkeyChanged)
        {
            RegisterHotkeys();
        }

        _stateMachine.SetIdleMode(_settings.IdleMode);
        UpdateTargetAndAnimate();
        UpdateChromeForState(_stateMachine.CurrentState);
    }

    public void TogglePinnedExpanded()
    {
        _hoverLeaveTimer.Stop();
        _stateMachine.TogglePinnedExpanded();
    }

    public void ToggleManualVisibility()
    {
        _hoverLeaveTimer.Stop();
        _stateMachine.SetManuallyHidden(!_stateMachine.IsManuallyHidden);
    }

    public void Collapse()
    {
        _hoverLeaveTimer.Stop();
        _stateMachine.Collapse();
    }

    public void AnchorToPrimaryMonitor()
    {
        if (NativeMethods.TryGetPrimaryMonitor(out var monPx, out double scaleX, out double scaleY))
        {
            _dpiScaleX = scaleX;
            _dpiScaleY = scaleY;

            int canvasWidthPx = (int)Math.Round(VisorLayoutCalculator.CanvasWidth * scaleX);
            int canvasHeightPx = (int)Math.Round(VisorLayoutCalculator.CanvasHeight * scaleY);
            int leftPx = monPx.Left + (monPx.Width - canvasWidthPx) / 2;
            int topPx = monPx.Top;

            if (_hwnd != 0)
            {
                NativeMethods.SetWindowPos(
                    _hwnd,
                    NativeMethods.HwndTopMost,
                    leftPx,
                    topPx,
                    canvasWidthPx,
                    canvasHeightPx,
                    NativeMethods.SwpNoActivate | NativeMethods.SwpNoOwnerZOrder);
            }
            else
            {
                Left = VisorLayoutCalculator.ComputeCanvasLeftDip(monPx.Left / scaleX, monPx.Width / scaleX);
                Top = monPx.Top / scaleY;
            }
        }
        else
        {
            Left = VisorLayoutCalculator.ComputeCanvasLeftDip(0, SystemParameters.PrimaryScreenWidth);
            Top = 0;
        }

        UpdateCachedPillScreenRect();
    }

    private void RegisterHotkeys()
    {
        if (_hotkeyService is null)
        {
            return;
        }

        _hotkeyService.Register(
            GlobalHotkeyService.ToggleVisorHotkeyId,
            _settings.ToggleHotkey,
            () => _stateMachine.TogglePinnedExpanded());
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(AnchorToPrimaryMonitor);
    }

    private void OnVisorStateChanged(object? sender, VisorVisualState state)
    {
        _dismissHookService?.SetArmed(state == VisorVisualState.Expanded);
        UpdateTargetAndAnimate();
        UpdateChromeForState(state);
        VisualStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateTargetAndAnimate()
    {
        VisorTargetMetrics target = VisorLayoutCalculator.GetTargetMetrics(_stateMachine.CurrentState, _settings.Style);
        _springEngine.SetTarget(target, snapImmediately: _settings.ReduceMotion);

        if (_settings.ReduceMotion || _springEngine.IsSettled)
        {
            StopAnimationLoop();
            ApplyFrame(_springEngine.CurrentFrame);
            return;
        }

        StartAnimationLoop();
    }

    private void StartAnimationLoop()
    {
        if (_isRenderingHooked)
        {
            return;
        }

        if (!_frameClock.IsRunning)
        {
            _frameClock.Start();
        }

        _lastFrameTicks = _frameClock.ElapsedTicks;
        CompositionTarget.Rendering += OnCompositionTargetRendering;
        _isRenderingHooked = true;
    }

    private void StopAnimationLoop()
    {
        if (!_isRenderingHooked)
        {
            return;
        }

        CompositionTarget.Rendering -= OnCompositionTargetRendering;
        _isRenderingHooked = false;
    }

    private void OnCompositionTargetRendering(object? sender, EventArgs e)
    {
        long nowTicks = _frameClock.ElapsedTicks;
        double dt = (nowTicks - _lastFrameTicks) / (double)Stopwatch.Frequency;
        _lastFrameTicks = nowTicks;

        if (dt <= 0.0)
        {
            dt = 1.0 / 60.0;
        }

        VisorFrameState frame = _springEngine.Step(dt, _settings.ReduceMotion);
        ApplyFrame(frame);

        if (_springEngine.IsSettled)
        {
            StopAnimationLoop();
        }
    }

    private void ApplyFrame(VisorFrameState frame)
    {
        _currentFrame = frame;

        PillSurface.Width = frame.Width;
        PillSurface.Height = frame.Height;
        PillSurface.Margin = new Thickness(0, frame.TopOffset, 0, 0);
        PillSurface.CornerRadius = new CornerRadius(
            frame.CornerRadiusTop,
            frame.CornerRadiusTop,
            frame.CornerRadiusBottom,
            frame.CornerRadiusBottom);
        PillSurface.Opacity = frame.Opacity;

        bool flush = _settings.Style == VisorStyle.FlushTopEdge || _stateMachine.CurrentState == VisorVisualState.EdgeStrip;
        PillSurface.BorderThickness = flush ? new Thickness(1, 0, 1, 1) : new Thickness(1);

        // Smoothly cross-fade between EdgeStrip cue and full header content
        double headerOpacity = Math.Clamp((frame.Height - 14.0) / 16.0, 0.0, 1.0);
        MainContentGrid.Opacity = headerOpacity;
        EdgeStripIndicator.Opacity = _stateMachine.CurrentState == VisorVisualState.EdgeStrip
            ? Math.Clamp(1.0 - headerOpacity, 0.0, 1.0)
            : 0.0;

        // Expanded content fades in once the pill grows tall enough
        ExpandedBody.Opacity = frame.ExpandedContentOpacity;
        ExpandedBody.IsHitTestVisible = frame.ExpandedContentOpacity > 0.65;

        UpdateCachedPillScreenRect();
    }

    private void UpdateChromeForState(VisorVisualState state)
    {
        switch (state)
        {
            case VisorVisualState.Peek:
                HeaderSubtitleText.Text = "· Click to pin";
                StatusBadgeText.Text = _settings.ToggleHotkey;
                StatusBadge.Visibility = Visibility.Visible;
                CollapseButton.Visibility = Visibility.Collapsed;
                break;

            case VisorVisualState.Expanded:
                HeaderSubtitleText.Text = "· Pinned";
                StatusBadge.Visibility = Visibility.Collapsed;
                CollapseButton.Visibility = Visibility.Visible;
                break;

            default:
                HeaderSubtitleText.Text = "· Ready";
                StatusBadgeText.Text = "v0.1";
                StatusBadge.Visibility = Visibility.Visible;
                CollapseButton.Visibility = Visibility.Collapsed;
                break;
        }

        string styleLabel = _settings.Style == VisorStyle.FlushTopEdge ? "Flush Top-Edge" : "Floating Capsule";
        string idleLabel = _settings.IdleMode == VisorIdleMode.CompactPill ? "Compact Pill" : "Auto-Hide Edge Strip";
        FooterModeText.Text = $"{styleLabel} · {idleLabel}";
        FooterHintText.Text = $"{_settings.ToggleHotkey} · Esc to close";
    }

    private void UpdateCachedPillScreenRect()
    {
        if (_hwnd == 0 || !NativeMethods.GetWindowRect(_hwnd, out var winRect))
        {
            _cachedPillScreenRectPx = default;
            return;
        }

        VisorRect r = _currentFrame.InteractiveRect;
        if (r.Width <= 0 || r.Height <= 0)
        {
            _cachedPillScreenRectPx = default;
            return;
        }

        _cachedPillScreenRectPx = new NativeMethods.RECT
        {
            Left = winRect.Left + (int)Math.Floor(r.X * _dpiScaleX),
            Top = winRect.Top + (int)Math.Floor(r.Y * _dpiScaleY),
            Right = winRect.Left + (int)Math.Ceiling((r.X + r.Width) * _dpiScaleX),
            Bottom = winRect.Top + (int)Math.Ceiling((r.Y + r.Height) * _dpiScaleY)
        };
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeMethods.WmMouseActivate)
        {
            handled = true;
            return (nint)NativeMethods.MaNoActivate;
        }

        if (msg == NativeMethods.WmNcHitTest)
        {
            if (_stateMachine.CurrentState == VisorVisualState.Hidden)
            {
                handled = true;
                return NativeMethods.HtTransparent;
            }

            var (screenX, screenY) = NativeMethods.UnpackSignedCoordinates(lParam);
            if (!NativeMethods.GetWindowRect(hwnd, out var winRect))
            {
                handled = true;
                return NativeMethods.HtTransparent;
            }

            double dipX = (screenX - winRect.Left) / _dpiScaleX;
            double dipY = (screenY - winRect.Top) / _dpiScaleY;

            handled = true;
            return _currentFrame.InteractiveRect.Contains(dipX, dipY)
                ? NativeMethods.HtClient
                : NativeMethods.HtTransparent;
        }

        if (msg == NativeMethods.WmDpiChanged)
        {
            Dispatcher.BeginInvoke(AnchorToPrimaryMonitor);
        }

        return nint.Zero;
    }

    private void PillSurface_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _hoverLeaveTimer.Stop();
        if (!_stateMachine.IsPinnedExpanded)
        {
            _stateMachine.SetHovered(true);
        }
    }

    private void PillSurface_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_stateMachine.IsPinnedExpanded)
        {
            _hoverLeaveTimer.Stop();
            _hoverLeaveTimer.Start();
        }
    }

    private void PillSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_stateMachine.IsPinnedExpanded)
        {
            _hoverLeaveTimer.Stop();
            _stateMachine.PinExpanded();
            e.Handled = true;
        }
    }

    private void CollapseButton_Click(object sender, RoutedEventArgs e)
    {
        Collapse();
    }

    private void TabButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out int index))
        {
            SelectTab(index);
        }
    }

    private void SelectTab(int index)
    {
        _activeTabIndex = index;

        Button[] tabs = [TabNowPlaying, TabShelf, TabClipboard, TabCalendar];
        Brush activeBg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#2238BDF8"));
        Brush activeFg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#38BDF8"));
        Brush mutedFg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#94A3B8"));

        for (int i = 0; i < tabs.Length; i++)
        {
            bool selected = i == _activeTabIndex;
            tabs[i].Background = selected ? activeBg : System.Windows.Media.Brushes.Transparent;
            tabs[i].Foreground = selected ? activeFg : mutedFg;
        }

        (TabTitleText.Text, TabDescriptionText.Text) = _activeTabIndex switch
        {
            0 => ("Now Playing", "Stage 2 will connect Spotify, YouTube, and system media sessions with live artwork, waveform metering, scrubbing, and audio output switching."),
            1 => ("Temporary File Shelf", "Stage 4 will let you drag files onto the visor to hold them across apps and drag them straight back out into Outlook, Teams, or browsers."),
            2 => ("Clipboard History", "Stage 5 will index text, screenshots, colour codes, and files locally in SQLite with instant search, pinning, and password-manager privacy."),
            3 => ("Outlook Calendar", "Stage 6 will read today's meetings locally from Classic Outlook (zero network calls) with countdown badges and one-click Join links."),
            _ => ("VisorTray", string.Empty)
        };
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        StopAnimationLoop();
        _hoverLeaveTimer.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        _dismissHookService?.Dispose();
        _dismissHookService = null;

        _fullscreenService?.Dispose();
        _fullscreenService = null;

        _hotkeyService?.Dispose();
        _hotkeyService = null;

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
    }
}
