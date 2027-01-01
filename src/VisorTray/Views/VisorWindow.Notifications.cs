using System.Windows;
using System.Windows.Threading;
using VisorTray.Core.Hud;
using VisorTray.Core.Notifications;
using VisorTray.Core.Settings;
using VisorTray.Core.Visor;
using VisorTray.Native;
using VisorTray.Services;

namespace VisorTray.Views;

public partial class VisorWindow
{
    private const double NotificationPulseWaveDurationPeek = 1.15;
    private const double NotificationPulseWaveDurationOnly = 0.95;

    private readonly NotificationPingPolicy _notificationPolicy = new();
    private WindowsNotificationMonitorService? _notificationMonitorService;
    private DispatcherTimer? _notificationReduceMotionTimer;

    private bool _notificationPulseActive;
    private double _notificationPulseElapsed;
    private double _notificationPulseWaveDuration = NotificationPulseWaveDurationPeek;
    private int _notificationPulseWaves = 2;
    private bool _notificationPulseReduceMotion;

    private bool IsNotificationPulseActive => _notificationPulseActive && !_notificationPulseReduceMotion;

    private void InitializeNotificationMonitor()
    {
        _notificationMonitorService = new WindowsNotificationMonitorService(Dispatcher);
        _notificationMonitorService.NotificationReceived += (_, notification) =>
            OnIncomingWindowsNotification(notification);
        _notificationMonitorService.Configure(_settings.EnableNotificationPing);
    }

    private void ConfigureNotificationMonitor()
    {
        _notificationMonitorService?.Configure(_settings.EnableNotificationPing);
        if (!_settings.EnableNotificationPing)
        {
            StopNotificationPulse();
            if (_activeHudKind == VisorHudKind.NotificationPeek)
            {
                _transientPeekTimer.Stop();
                _activeHudKind = VisorHudKind.None;
                _stateMachine.SetTransientPeek(false);
                UpdateTargetAndAnimate();
                UpdateChromeForState(_stateMachine.CurrentState);
            }
        }
    }

    private void DisposeNotificationMonitor()
    {
        StopNotificationPulse();
        _notificationReduceMotionTimer?.Stop();
        _notificationReduceMotionTimer = null;

        _notificationMonitorService?.Dispose();
        _notificationMonitorService = null;
    }

    private void OnIncomingWindowsNotification(IncomingNotification notification)
    {
        if (_stateMachine.CurrentState == VisorVisualState.Hidden)
        {
            return;
        }

        bool suppressed = IsSuppressedByFullscreenOrFocusAssist();
        bool isExpanded = _stateMachine.CurrentState == VisorVisualState.Expanded;
        bool isBusyInteractivePeek = _activeHudKind is VisorHudKind.DownloadPeek or VisorHudKind.TimerComplete;

        NotificationPingDecision decision = _notificationPolicy.Evaluate(
            notification,
            enableNotificationPing: _settings.EnableNotificationPing,
            enableNotificationPeek: _settings.EnableNotificationPeek,
            privacyMode: _settings.PrivacyMode,
            isSuppressedByFullscreenOrFocusAssist: suppressed,
            isVisorExpanded: isExpanded,
            isBusyWithInteractivePeek: isBusyInteractivePeek);

        if (decision.Mode == NotificationPingMode.None)
        {
            return;
        }

        if (decision.Mode == NotificationPingMode.PeekAndPulse)
        {
            _activeHudKind = VisorHudKind.NotificationPeek;
            _activeHudActionUrl = null;
            _activeDownloadPeek = null;
            _completedTimerPeek = null;

            NotificationPeekGlyphText.Text = decision.Glyph;
            NotificationPeekTitleText.Text = decision.DisplayTitle;
            NotificationPeekSubtitleText.Text = decision.DisplaySubtitle;

            _transientPeekTimer.Stop();
            _transientPeekTimer.Interval = NotificationPingPolicy.PeekDuration;
            _stateMachine.SetTransientPeek(true);
            _transientPeekTimer.Start();

            StartNotificationPulse(waveCount: 2, waveDurationSeconds: NotificationPulseWaveDurationPeek);
            UpdateTargetAndAnimate();
            UpdateChromeForState(_stateMachine.CurrentState);
            SyncMediaTimers();
            return;
        }

        // PulseOnly: keep current pill or Auto-Hide Edge Strip geometry and pulse off its outside edges
        StartNotificationPulse(waveCount: 2, waveDurationSeconds: NotificationPulseWaveDurationOnly);
        ApplyNotificationPulseFrame(_currentFrame, IsCurrentFrameFlush());
    }

    private bool IsSuppressedByFullscreenOrFocusAssist()
    {
        if (_fullscreenService?.IsFullscreenActive == true)
        {
            return true;
        }

        if (NativeMethods.SHQueryUserNotificationState(out var state) == 0)
        {
            if (state is NativeMethods.QueryUserNotificationState.Busy
                or NativeMethods.QueryUserNotificationState.RunningD3DFullScreen
                or NativeMethods.QueryUserNotificationState.PresentationMode
                or NativeMethods.QueryUserNotificationState.QuietTime)
            {
                return true;
            }
        }

        return false;
    }

    private bool IsCurrentFrameFlush() =>
        _settings.Style == VisorStyle.FlushTopEdge || _stateMachine.CurrentState == VisorVisualState.EdgeStrip;

    private void StartNotificationPulse(int waveCount, double waveDurationSeconds)
    {
        _notificationReduceMotionTimer?.Stop();

        _notificationPulseActive = true;
        _notificationPulseElapsed = 0.0;
        _notificationPulseWaves = Math.Max(1, waveCount);
        _notificationPulseWaveDuration = Math.Max(0.4, waveDurationSeconds);
        _notificationPulseReduceMotion = _settings.ReduceMotion;

        if (_notificationPulseReduceMotion)
        {
            ApplyNotificationPulseFrame(_currentFrame, IsCurrentFrameFlush());

            _notificationReduceMotionTimer ??= new DispatcherTimer();
            _notificationReduceMotionTimer.Tick -= OnNotificationReduceMotionTick;
            _notificationReduceMotionTimer.Tick += OnNotificationReduceMotionTick;
            _notificationReduceMotionTimer.Interval = _activeHudKind == VisorHudKind.NotificationPeek
                ? TimeSpan.FromMilliseconds(2600)
                : TimeSpan.FromMilliseconds(950);
            _notificationReduceMotionTimer.Start();
            return;
        }

        StartAnimationLoop();
    }

    private void OnNotificationReduceMotionTick(object? sender, EventArgs e)
    {
        _notificationReduceMotionTimer?.Stop();
        StopNotificationPulse();
    }

    private void StopNotificationPulse()
    {
        _notificationPulseActive = false;
        _notificationPulseElapsed = 0.0;
        _notificationPulseReduceMotion = false;
        NotificationPulseRing.Visibility = Visibility.Collapsed;
        NotificationPulseRing.Opacity = 0.0;
    }

    private void StepNotificationPulse(double dt)
    {
        if (!_notificationPulseActive || _notificationPulseReduceMotion)
        {
            return;
        }

        _notificationPulseElapsed += dt;
        double totalDuration = _notificationPulseWaves * _notificationPulseWaveDuration;
        if (_notificationPulseElapsed >= totalDuration)
        {
            StopNotificationPulse();
        }
    }

    private void ApplyNotificationPulseFrame(VisorFrameState frame, bool flush)
    {
        if (!_notificationPulseActive || frame.Opacity <= 0.02 || frame.Width <= 1.0 || frame.Height <= 1.0)
        {
            if (NotificationPulseRing.Visibility != Visibility.Collapsed)
            {
                NotificationPulseRing.Visibility = Visibility.Collapsed;
                NotificationPulseRing.Opacity = 0.0;
            }

            return;
        }

        double expandPx;
        double opacity;
        double stroke;

        if (_notificationPulseReduceMotion)
        {
            // Clean static green perimeter glow under Reduce Motion (no animated wave)
            expandPx = 3.0;
            opacity = 0.85;
            stroke = 2.0;
        }
        else
        {
            double waveProgress = (_notificationPulseElapsed % _notificationPulseWaveDuration) / _notificationPulseWaveDuration;
            double eased = 1.0 - Math.Pow(1.0 - waveProgress, 3.0);

            bool isEdgeStrip = _stateMachine.CurrentState == VisorVisualState.EdgeStrip;
            double maxExpand = isEdgeStrip ? 13.0 : 16.0;
            expandPx = eased * maxExpand;

            opacity = waveProgress < 0.12
                ? (waveProgress / 0.12) * 0.96
                : 0.96 * Math.Pow(1.0 - ((waveProgress - 0.12) / 0.88), 1.50);

            stroke = 2.6 - (1.4 * eased);
        }

        NotificationPulseRing.Visibility = Visibility.Visible;
        NotificationPulseRing.Opacity = Math.Clamp(opacity, 0.0, 1.0);
        NotificationPulseRing.Width = frame.Width + (expandPx * 2.0);

        if (flush)
        {
            // Flush top-edge pill or Auto-Hide Edge Strip: radiate strictly off the bottom and sides
            NotificationPulseRing.Height = frame.Height + expandPx;
            NotificationPulseRing.Margin = new Thickness(0, 0, 0, 0);
            NotificationPulseRing.BorderThickness = new Thickness(stroke, 0, stroke, stroke);
            NotificationPulseRing.CornerRadius = new CornerRadius(
                0,
                0,
                frame.CornerRadiusBottom + expandPx,
                frame.CornerRadiusBottom + expandPx);
        }
        else
        {
            // Floating capsule: radiate off all outside edges while staying within top monitor edge
            double topExpand = Math.Min(expandPx, frame.TopOffset);
            NotificationPulseRing.Height = frame.Height + topExpand + expandPx;
            NotificationPulseRing.Margin = new Thickness(0, frame.TopOffset - topExpand, 0, 0);
            NotificationPulseRing.BorderThickness = new Thickness(stroke);
            NotificationPulseRing.CornerRadius = new CornerRadius(
                frame.CornerRadiusTop + topExpand,
                frame.CornerRadiusTop + topExpand,
                frame.CornerRadiusBottom + expandPx,
                frame.CornerRadiusBottom + expandPx);
        }
    }
}
