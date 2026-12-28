using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using VisorTray.Core.Abstractions;
using VisorTray.Core.Hud;
using VisorTray.Core.Media;
using VisorTray.Core.Physics;
using VisorTray.Core.Settings;
using VisorTray.Core.Shelf;
using VisorTray.Core.Visor;
using VisorTray.Native;
using VisorTray.Services;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using Image = System.Windows.Controls.Image;
using MediaColorConverter = System.Windows.Media.ColorConverter;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;

namespace VisorTray.Views;

public partial class VisorWindow : Window
{
    private readonly VisorStateMachine _stateMachine;
    private readonly VisorSpringEngine _springEngine;
    private readonly SpringDamper _hudFillSpring = new(0.5, new SpringParameters(Stiffness: 420.0, Damping: 32.0, PositionTolerance: 0.002, VelocityTolerance: 0.002));
    private readonly DispatcherTimer _hoverLeaveTimer;
    private readonly DispatcherTimer _transientPeekTimer;
    private readonly DispatcherTimer _dragLeaveTimer;
    private readonly DispatcherTimer _waveformTimer;
    private readonly DispatcherTimer _timelineTimer;
    private readonly Stopwatch _frameClock = new();
    private readonly Stopwatch _waveformClock = new();
    private readonly TrackChangeDetector _trackChangeDetector = new();
    private readonly AudioWaveformSmoother _waveformSmoother = new();
    private readonly PowerStatusEvaluator _powerStatusEvaluator = new();
    private readonly LocalFileShelfStore _shelfStore = new();
    private readonly Dictionary<string, ImageSource?> _shelfIconCache = new(StringComparer.OrdinalIgnoreCase);

    private VisorHudKind _activeHudKind = VisorHudKind.None;
    private IReadOnlyList<ShelfItem> _shelfItems = Array.Empty<ShelfItem>();
    private bool _isDraggingOut;
    private Point _dragStartPoint;
    private string[]? _pendingDragPaths;
    private string? _shelfStatusFlash;

    private VisorSettings _settings;
    private HwndSource? _hwndSource;
    private nint _hwnd;
    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;

    private VisorFrameState _currentFrame;
    private NativeMethods.RECT _cachedPillScreenRectPx;
    private bool _isRenderingHooked;
    private long _lastFrameTicks;
    private long _lastWaveTicks;
    private int _activeTabIndex;

    private GlobalHotkeyService? _hotkeyService;
    private FullscreenMonitorService? _fullscreenService;
    private DismissInputHookService? _dismissHookService;
    private MediaSessionService? _mediaService;
    private CoreAudioService? _audioService;

    private string? _lastRenderedArtKey;
    private BitmapImage? _cachedArtworkImage;
    private bool _isScrubbing;
    private bool _updatingVolumeSlider;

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

        _transientPeekTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(2800)
        };
        _transientPeekTimer.Tick += (_, _) =>
        {
            _transientPeekTimer.Stop();
            _activeHudKind = VisorHudKind.None;
            _stateMachine.SetTransientPeek(false);
            UpdateChromeForState(_stateMachine.CurrentState);
            SyncMediaTimers();
        };

        _dragLeaveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(320)
        };
        _dragLeaveTimer.Tick += (_, _) =>
        {
            _dragLeaveTimer.Stop();
            ShelfDropOverlay.Visibility = Visibility.Collapsed;
        };

        _waveformTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(45)
        };
        _waveformTimer.Tick += OnWaveformTimerTick;

        _timelineTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _timelineTimer.Tick += (_, _) => UpdateTimelineUi();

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

        _audioService = new CoreAudioService();
        _audioService.AudioDevicesChanged += (_, _) => Dispatcher.BeginInvoke(RefreshAudioUi);
        _audioService.VolumeChanged += (_, args) => Dispatcher.BeginInvoke(() => OnSystemVolumeChanged(args));
        RefreshAudioUi();

        if (NativeMethods.TryGetPowerStatus(out var initialPower))
        {
            _powerStatusEvaluator.Observe(initialPower);
        }

        _mediaService = new MediaSessionService();
        _mediaService.SessionsUpdated += (_, _) => Dispatcher.BeginInvoke(OnMediaSessionsUpdated);
        if (_settings.EnableNowPlaying)
        {
            _ = _mediaService.StartAsync();
        }

        _ = RefreshShelfAsync();

        AnchorToPrimaryMonitor();
        UpdateCachedPillScreenRect();
    }

    public void ApplySettings(VisorSettings updated)
    {
        bool hotkeyChanged = !string.Equals(_settings.ToggleHotkey, updated.ToggleHotkey, StringComparison.OrdinalIgnoreCase);
        bool captureChanged = _settings.ExcludeFromScreenCapture != updated.ExcludeFromScreenCapture;
        bool fullscreenChanged = _settings.HideInFullscreen != updated.HideInFullscreen;
        bool nowPlayingChanged = _settings.EnableNowPlaying != updated.EnableNowPlaying;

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

        if (nowPlayingChanged)
        {
            if (_settings.EnableNowPlaying && _mediaService is not null)
            {
                _ = _mediaService.StartAsync();
            }

            OnMediaSessionsUpdated();
        }

        _stateMachine.SetIdleMode(_settings.IdleMode);
        UpdateTargetAndAnimate();
        UpdateChromeForState(_stateMachine.CurrentState);
    }

    public void TogglePinnedExpanded()
    {
        _hoverLeaveTimer.Stop();
        _transientPeekTimer.Stop();
        _activeHudKind = VisorHudKind.None;
        _stateMachine.TogglePinnedExpanded();
    }

    public void ToggleManualVisibility()
    {
        _hoverLeaveTimer.Stop();
        _transientPeekTimer.Stop();
        _activeHudKind = VisorHudKind.None;
        _stateMachine.SetManuallyHidden(!_stateMachine.IsManuallyHidden);
    }

    public void Collapse()
    {
        _hoverLeaveTimer.Stop();
        _transientPeekTimer.Stop();
        _activeHudKind = VisorHudKind.None;
        OutputDeviceOverlay.Visibility = Visibility.Collapsed;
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

        if (state == VisorVisualState.Expanded)
        {
            _transientPeekTimer.Stop();
            _activeHudKind = VisorHudKind.None;
            RefreshAudioUi();
            UpdateTimelineUi();
        }
        else
        {
            OutputDeviceOverlay.Visibility = Visibility.Collapsed;
            ShelfDropOverlay.Visibility = Visibility.Collapsed;
            if (state == VisorVisualState.Hidden)
            {
                _transientPeekTimer.Stop();
                _activeHudKind = VisorHudKind.None;
            }
        }

        UpdateTargetAndAnimate();
        UpdateChromeForState(state);
        SyncMediaTimers();
        VisualStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateTargetAndAnimate()
    {
        VisorTargetMetrics target = VisorLayoutCalculator.GetTargetMetrics(_stateMachine.CurrentState, _settings.Style);
        _springEngine.SetTarget(target, snapImmediately: _settings.ReduceMotion);

        if (_settings.ReduceMotion || (_springEngine.IsSettled && _hudFillSpring.IsSettled))
        {
            StopAnimationLoop();
            ApplyFrame(_springEngine.CurrentFrame);
            ApplyHudBarFill();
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
        _hudFillSpring.Step(dt, _settings.ReduceMotion);
        ApplyFrame(frame);
        ApplyHudBarFill();

        if (_springEngine.IsSettled && _hudFillSpring.IsSettled)
        {
            StopAnimationLoop();
        }
    }

    private void ApplyHudBarFill()
    {
        if (HudPeekOverlay.Visibility != Visibility.Visible)
        {
            return;
        }

        double trackWidth = HudBarTrack.ActualWidth;
        if (trackWidth <= 1.0)
        {
            // Estimate track width while opening before layout pass settles
            trackWidth = Math.Max(80.0, _currentFrame.Width - 170.0);
        }

        HudBarFill.Width = Math.Clamp(_hudFillSpring.Position, 0.0, 1.0) * trackWidth;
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

        double headerOpacity = Math.Clamp((frame.Height - 14.0) / 16.0, 0.0, 1.0);
        MainContentGrid.Opacity = headerOpacity;
        EdgeStripIndicator.Opacity = _stateMachine.CurrentState == VisorVisualState.EdgeStrip
            ? Math.Clamp(1.0 - headerOpacity, 0.0, 1.0)
            : 0.0;

        ExpandedBody.Opacity = frame.ExpandedContentOpacity;
        ExpandedBody.IsHitTestVisible = frame.ExpandedContentOpacity > 0.65;

        UpdateCachedPillScreenRect();
    }

    private void OnMediaSessionsUpdated()
    {
        MediaSessionSnapshot? active = _settings.EnableNowPlaying ? _mediaService?.ActiveSession : null;
        IReadOnlyList<MediaSessionSnapshot> allSessions = _settings.EnableNowPlaying && _mediaService is not null
            ? _mediaService.Sessions
            : Array.Empty<MediaSessionSnapshot>();

        bool isNewTrack = _trackChangeDetector.Observe(active);
        if (isNewTrack &&
            _activeHudKind == VisorHudKind.None &&
            _stateMachine.CurrentState is VisorVisualState.Compact or VisorVisualState.EdgeStrip)
        {
            _transientPeekTimer.Stop();
            _transientPeekTimer.Interval = TimeSpan.FromMilliseconds(2800);
            _stateMachine.SetTransientPeek(true);
            _transientPeekTimer.Start();
        }

        UpdateArtworkCache(active);
        UpdateExpandedNowPlayingUi(active, allSessions);
        UpdateChromeForState(_stateMachine.CurrentState);
        SyncMediaTimers();
    }

    private void UpdateArtworkCache(MediaSessionSnapshot? session)
    {
        if (session is null)
        {
            _lastRenderedArtKey = null;
            _cachedArtworkImage = null;
            return;
        }

        string artKey = $"{session.TrackKey}|{session.ArtworkBytes?.Length ?? 0}";
        if (string.Equals(_lastRenderedArtKey, artKey, StringComparison.Ordinal))
        {
            return;
        }

        _lastRenderedArtKey = artKey;
        _cachedArtworkImage = DecodeArtwork(session.ArtworkBytes);
    }

    private static BitmapImage? DecodeArtwork(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 128;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private void UpdateChromeForState(VisorVisualState state)
    {
        MediaSessionSnapshot? active = _settings.EnableNowPlaying ? _mediaService?.ActiveSession : null;
        bool hasMedia = active is not null;

        bool isPeek = state == VisorVisualState.Peek;
        bool isExpanded = state == VisorVisualState.Expanded;
        bool showingHud = _activeHudKind != VisorHudKind.None && !isExpanded && state != VisorVisualState.Hidden;

        HeaderRow.Height = isPeek ? 48 : 34;

        if (showingHud)
        {
            AccentDot.Visibility = Visibility.Collapsed;
            CompactArtBorder.Visibility = Visibility.Collapsed;
            HeaderPrimaryText.Visibility = Visibility.Collapsed;
            HeaderSecondaryText.Visibility = Visibility.Collapsed;
            CompactSourceBadge.Visibility = Visibility.Collapsed;
            CompactWaveformPanel.Visibility = Visibility.Collapsed;
            StatusBadge.Visibility = Visibility.Collapsed;
            CollapseButton.Visibility = Visibility.Collapsed;
            HudPeekOverlay.Visibility = Visibility.Visible;
            ApplyHudBarFill();
        }
        else if (hasMedia && active is not null && !isExpanded)
        {
            HudPeekOverlay.Visibility = Visibility.Collapsed;
            HeaderPrimaryText.Visibility = Visibility.Visible;

            Brush accent = ParseBrush(active.AccentHex, "#38BDF8");
            Brush softAccent = ParseSoftBrush(active.AccentHex, 0x26);

            AccentDot.Visibility = Visibility.Collapsed;
            CompactArtBorder.Visibility = Visibility.Visible;
            CompactArtBorder.Width = isPeek ? 28 : 20;
            CompactArtBorder.Height = isPeek ? 28 : 20;
            CompactArtBorder.CornerRadius = new CornerRadius(isPeek ? 8 : 6);
            CompactArtImage.Source = _cachedArtworkImage;
            CompactArtFallback.Visibility = _cachedArtworkImage is null ? Visibility.Visible : Visibility.Collapsed;
            CompactArtFallback.Foreground = accent;

            HeaderPrimaryText.Text = active.Title;
            HeaderSecondaryText.Text = string.IsNullOrWhiteSpace(active.Artist)
                ? active.AppDisplayName
                : $"{active.Artist} · {active.AppDisplayName}";
            HeaderSecondaryText.Visibility = isPeek ? Visibility.Visible : Visibility.Collapsed;

            CompactSourceBadge.Visibility = Visibility.Visible;
            CompactSourceBadge.Background = softAccent;
            CompactSourceBadgeText.Text = active.AppBadgeText;
            CompactSourceBadgeText.Foreground = accent;

            CompactWaveformPanel.Visibility = Visibility.Visible;
            ApplyWaveformAccent(accent);

            StatusBadge.Visibility = Visibility.Collapsed;
            CollapseButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            HudPeekOverlay.Visibility = Visibility.Collapsed;
            HeaderPrimaryText.Visibility = Visibility.Visible;
            AccentDot.Visibility = Visibility.Visible;
            CompactArtBorder.Visibility = Visibility.Collapsed;
            CompactSourceBadge.Visibility = Visibility.Collapsed;
            CompactWaveformPanel.Visibility = Visibility.Collapsed;
            HeaderSecondaryText.Visibility = Visibility.Collapsed;

            if (isExpanded)
            {
                HeaderPrimaryText.Text = "VisorTray";
                StatusBadge.Visibility = Visibility.Collapsed;
                CollapseButton.Visibility = Visibility.Visible;
            }
            else if (isPeek)
            {
                HeaderPrimaryText.Text = "VisorTray · Click to pin";
                StatusBadgeText.Text = _settings.ToggleHotkey;
                StatusBadge.Visibility = Visibility.Visible;
                CollapseButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                HeaderPrimaryText.Text = "VisorTray";
                if (_settings.EnableFileShelf && _shelfItems.Count > 0)
                {
                    StatusBadgeText.Text = $"📎 {_shelfItems.Count}";
                }
                else
                {
                    StatusBadgeText.Text = "v0.1";
                }
                StatusBadge.Visibility = Visibility.Visible;
                CollapseButton.Visibility = Visibility.Collapsed;
            }
        }

        string styleLabel = _settings.Style == VisorStyle.FlushTopEdge ? "Flush Top-Edge" : "Floating Capsule";
        string idleLabel = _settings.IdleMode == VisorIdleMode.CompactPill ? "Compact Pill" : "Auto-Hide Edge Strip";
        FooterModeText.Text = $"{styleLabel} · {idleLabel}";
        FooterHintText.Text = $"{_settings.ToggleHotkey} · Esc to close";
    }

    private void UpdateExpandedNowPlayingUi(MediaSessionSnapshot? active, IReadOnlyList<MediaSessionSnapshot> allSessions)
    {
        // Multi-session switcher chips
        SessionSwitcherPanel.Children.Clear();
        if (allSessions.Count > 1)
        {
            SessionSwitcherPanel.Visibility = Visibility.Visible;
            foreach (var session in allSessions)
            {
                bool isSelected = active is not null &&
                    string.Equals(session.SessionId, active.SessionId, StringComparison.OrdinalIgnoreCase);

                Brush accent = ParseBrush(session.AccentHex, "#38BDF8");
                var chip = new Button
                {
                    Style = (Style)FindResource("VisorPillChipButtonStyle"),
                    Margin = new Thickness(0, 0, 6, 0),
                    Padding = new Thickness(8, 3, 8, 3),
                    Background = isSelected ? ParseSoftBrush(session.AccentHex, 0x33) : ParseSoftBrush("#FFFFFF", 0x10),
                    Foreground = isSelected ? accent : (Brush)FindResource("VisorTextSecondaryBrush"),
                    Tag = session.SessionId
                };

                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(new System.Windows.Shapes.Ellipse
                {
                    Width = 6,
                    Height = 6,
                    Margin = new Thickness(0, 0, 5, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Fill = session.IsPlaying ? accent : (Brush)FindResource("VisorTextMutedBrush")
                });
                content.Children.Add(new TextBlock
                {
                    Text = session.AppDisplayName,
                    FontSize = 10.5,
                    FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                    VerticalAlignment = VerticalAlignment.Center
                });

                chip.Content = content;
                chip.Click += (_, _) => _mediaService?.SelectSession(session.SessionId);
                SessionSwitcherPanel.Children.Add(chip);
            }
        }
        else
        {
            SessionSwitcherPanel.Visibility = Visibility.Collapsed;
        }

        if (active is null)
        {
            ExpandedArtImage.Source = null;
            ExpandedArtFallback.Visibility = Visibility.Visible;
            ExpandedArtFallback.Foreground = (Brush)FindResource("VisorAccentBrush");

            ExpandedSourceBadge.Background = (Brush)FindResource("VisorAccentSoftBrush");
            ExpandedSourceText.Foreground = (Brush)FindResource("VisorAccentBrush");
            ExpandedSourceText.Text = _settings.EnableNowPlaying ? "No Active Media" : "Now Playing Off";

            ExpandedTrackTitle.Text = "Nothing Playing";
            ExpandedTrackArtist.Text = "Start Spotify, YouTube, or VLC to control media here";

            PlayPauseGlyph.Text = "▶";
            PlayPauseButton.IsEnabled = false;
            PrevTrackButton.IsEnabled = false;
            NextTrackButton.IsEnabled = false;

            ScrubSlider.IsEnabled = false;
            ScrubSlider.Maximum = 100;
            ScrubSlider.Value = 0;
            ElapsedTimeText.Text = "0:00";
            DurationTimeText.Text = "0:00";
            return;
        }

        Brush sessionAccent = ParseBrush(active.AccentHex, "#38BDF8");
        ExpandedArtImage.Source = _cachedArtworkImage;
        ExpandedArtFallback.Visibility = _cachedArtworkImage is null ? Visibility.Visible : Visibility.Collapsed;
        ExpandedArtFallback.Foreground = sessionAccent;

        ExpandedSourceBadge.Background = ParseSoftBrush(active.AccentHex, 0x26);
        ExpandedSourceText.Foreground = sessionAccent;
        ExpandedSourceText.Text = active.AppDisplayName;

        ExpandedTrackTitle.Text = active.Title;
        ExpandedTrackArtist.Text = string.IsNullOrWhiteSpace(active.Artist)
            ? (string.IsNullOrWhiteSpace(active.AlbumTitle) ? active.AppDisplayName : active.AlbumTitle)
            : (string.IsNullOrWhiteSpace(active.AlbumTitle) ? active.Artist : $"{active.Artist} · {active.AlbumTitle}");

        PlayPauseGlyph.Text = active.IsPlaying ? "⏸" : "▶";
        PlayPauseButton.IsEnabled = active.CanPlayPause;
        PrevTrackButton.IsEnabled = active.CanSkipPrevious;
        NextTrackButton.IsEnabled = active.CanSkipNext;

        UpdateTimelineUi();
    }

    private void UpdateTimelineUi()
    {
        if (_isScrubbing)
        {
            return;
        }

        MediaSessionSnapshot? active = _settings.EnableNowPlaying ? _mediaService?.ActiveSession : null;
        if (active is null || active.Duration <= TimeSpan.Zero)
        {
            ScrubSlider.IsEnabled = false;
            ScrubSlider.Maximum = 100;
            ScrubSlider.Value = 0;
            ElapsedTimeText.Text = "0:00";
            DurationTimeText.Text = "--:--";
            return;
        }

        TimeSpan estimated = TimelineEstimator.EstimatePosition(active, DateTimeOffset.UtcNow);
        ScrubSlider.IsEnabled = active.CanSeek;
        ScrubSlider.Maximum = Math.Max(1.0, active.Duration.TotalSeconds);
        ScrubSlider.Value = Math.Clamp(estimated.TotalSeconds, 0.0, ScrubSlider.Maximum);

        ElapsedTimeText.Text = TimelineEstimator.FormatTimestamp(estimated);
        DurationTimeText.Text = TimelineEstimator.FormatTimestamp(active.Duration);
    }

    private void RefreshAudioUi()
    {
        if (_audioService is null)
        {
            return;
        }

        ApplyVolumeSnapshotToExpandedControls(_audioService.GetMasterVolume());

        var devices = _audioService.GetOutputDevices();
        var current = devices.FirstOrDefault(d => d.IsDefault) ?? devices.FirstOrDefault();
        OutputDeviceButtonText.Text = current?.Name ?? "No Audio Output";

        if (OutputDeviceOverlay.Visibility == Visibility.Visible)
        {
            PopulateOutputDeviceList(devices);
        }
    }

    private void ApplyVolumeSnapshotToExpandedControls(VolumeHudSnapshot snapshot)
    {
        _updatingVolumeSlider = true;
        try
        {
            VolumeSlider.Value = snapshot.Percent;
            VolumePercentText.Text = $"{snapshot.Percent}%";
            MuteGlyph.Text = snapshot.Glyph;
        }
        finally
        {
            _updatingVolumeSlider = false;
        }
    }

    private void OnSystemVolumeChanged(VolumeChangedEventArgs args)
    {
        ApplyVolumeSnapshotToExpandedControls(args.Snapshot);

        if (!_settings.EnableVolumeHud ||
            args.IsFromExpandedSlider ||
            _stateMachine.CurrentState is VisorVisualState.Expanded or VisorVisualState.Hidden)
        {
            return;
        }

        ShowVolumeHud(args.Snapshot);
    }

    private void ShowVolumeHud(VolumeHudSnapshot snapshot)
    {
        bool wasAlreadyVolumeHud = _activeHudKind == VisorHudKind.Volume;
        _activeHudKind = VisorHudKind.Volume;

        HudGlyphText.Text = snapshot.Glyph;
        HudTitleText.Text = "Volume";
        HudValueText.Text = snapshot.Label;
        HudBarFill.Background = snapshot.IsMuted
            ? ParseBrush("#64748B", "#64748B")
            : ParseBrush(_settings.AccentHex, "#38BDF8");

        double targetFill = snapshot.IsMuted ? 0.0 : snapshot.LevelScalar;
        if (!wasAlreadyVolumeHud || _settings.ReduceMotion)
        {
            _hudFillSpring.SnapTo(targetFill);
        }
        else
        {
            _hudFillSpring.Target = targetFill;
        }

        _transientPeekTimer.Stop();
        _transientPeekTimer.Interval = TimeSpan.FromMilliseconds(1500);
        _stateMachine.SetTransientPeek(true);
        _transientPeekTimer.Start();

        UpdateChromeForState(_stateMachine.CurrentState);
        if (!_hudFillSpring.IsSettled && !_settings.ReduceMotion)
        {
            StartAnimationLoop();
        }
        else
        {
            ApplyHudBarFill();
        }

        SyncMediaTimers();
    }

    private void HandlePowerStatusChange()
    {
        if (!_settings.EnableChargingPeek ||
            _stateMachine.CurrentState is VisorVisualState.Expanded or VisorVisualState.Hidden)
        {
            return;
        }

        if (!NativeMethods.TryGetPowerStatus(out var powerStatus))
        {
            return;
        }

        PowerPeekNotification? peek = _powerStatusEvaluator.Observe(powerStatus);
        if (peek is null)
        {
            return;
        }

        ShowPowerHud(peek.Value);
    }

    private void ShowPowerHud(PowerPeekNotification peek)
    {
        _activeHudKind = VisorHudKind.Power;

        HudGlyphText.Text = peek.Glyph;
        HudTitleText.Text = peek.Title;
        HudValueText.Text = $"{peek.BatteryPercent}%";
        HudBarFill.Background = ParseBrush(peek.AccentHex, "#22C55E");
        _hudFillSpring.SnapTo(peek.BatteryPercent / 100.0);

        _transientPeekTimer.Stop();
        _transientPeekTimer.Interval = TimeSpan.FromMilliseconds(2400);
        _stateMachine.SetTransientPeek(true);
        _transientPeekTimer.Start();

        UpdateChromeForState(_stateMachine.CurrentState);
        ApplyHudBarFill();
        SyncMediaTimers();
    }

    private void PopulateOutputDeviceList(IReadOnlyList<AudioOutputDeviceInfo> devices)
    {
        OutputDeviceListPanel.Children.Clear();

        if (devices.Count == 0)
        {
            OutputDeviceListPanel.Children.Add(new TextBlock
            {
                Text = "No active audio output devices detected.",
                Foreground = (Brush)FindResource("VisorTextMutedBrush"),
                FontSize = 11.5,
                Margin = new Thickness(4, 6, 4, 6)
            });
            return;
        }

        Brush accent = (Brush)FindResource("VisorAccentBrush");
        foreach (var device in devices)
        {
            var btn = new Button
            {
                Style = (Style)FindResource("VisorTabButtonStyle"),
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 3),
                Padding = new Thickness(10, 6, 10, 6),
                Background = device.IsDefault ? ParseSoftBrush("#38BDF8", 0x22) : System.Windows.Media.Brushes.Transparent,
                Foreground = device.IsDefault ? accent : (Brush)FindResource("VisorTextSecondaryBrush")
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var check = new TextBlock
            {
                Text = device.IsDefault ? "✓" : "",
                FontWeight = FontWeights.Bold,
                Foreground = accent,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(check, 0);

            var name = new TextBlock
            {
                Text = device.Name,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(name, 1);

            row.Children.Add(check);
            row.Children.Add(name);
            btn.Content = row;

            string targetId = device.Id;
            btn.Click += (_, _) =>
            {
                _audioService?.SetDefaultOutputDevice(targetId);
                OutputDeviceOverlay.Visibility = Visibility.Collapsed;
                RefreshAudioUi();
            };

            OutputDeviceListPanel.Children.Add(btn);
        }
    }

    private void SyncMediaTimers()
    {
        MediaSessionSnapshot? active = _settings.EnableNowPlaying ? _mediaService?.ActiveSession : null;
        bool visible = _stateMachine.CurrentState != VisorVisualState.Hidden;
        bool isExpanded = _stateMachine.CurrentState == VisorVisualState.Expanded;

        bool shouldAnimateWave = visible && !isExpanded && _activeHudKind == VisorHudKind.None && active is not null && active.IsPlaying && !_settings.ReduceMotion;
        if (shouldAnimateWave)
        {
            if (!_waveformClock.IsRunning)
            {
                _waveformClock.Start();
            }

            if (!_waveformTimer.IsEnabled)
            {
                _lastWaveTicks = _waveformClock.ElapsedTicks;
                _waveformTimer.Start();
            }
        }
        else if (!visible || isExpanded || active is null || _settings.ReduceMotion)
        {
            _waveformTimer.Stop();
            SetFlatWaveformBars();
        }

        bool shouldTickTimeline = isExpanded && _activeTabIndex == 0 && active is not null && active.IsPlaying;
        if (shouldTickTimeline)
        {
            if (!_timelineTimer.IsEnabled)
            {
                _timelineTimer.Start();
            }
        }
        else
        {
            _timelineTimer.Stop();
        }
    }

    private void OnWaveformTimerTick(object? sender, EventArgs e)
    {
        long now = _waveformClock.ElapsedTicks;
        double dt = (now - _lastWaveTicks) / (double)Stopwatch.Frequency;
        _lastWaveTicks = now;

        MediaSessionSnapshot? active = _settings.EnableNowPlaying ? _mediaService?.ActiveSession : null;
        bool isPlaying = active is not null && active.IsPlaying;
        float peak = isPlaying ? (_audioService?.GetPeakLevel() ?? 0f) : 0f;

        _waveformSmoother.Update(peak, isPlaying, dt);

        Border[] bars = [WaveBar0, WaveBar1, WaveBar2, WaveBar3, WaveBar4];
        for (int i = 0; i < bars.Length; i++)
        {
            bars[i].Height = Math.Round(2.5 + _waveformSmoother.Bars[i] * 13.0, 1);
        }

        if (!isPlaying && _waveformSmoother.IsIdle)
        {
            _waveformTimer.Stop();
            SetFlatWaveformBars();
        }
    }

    private void SetFlatWaveformBars()
    {
        Border[] bars = [WaveBar0, WaveBar1, WaveBar2, WaveBar3, WaveBar4];
        double[] idleHeights = [4, 6, 5, 7, 4];
        for (int i = 0; i < bars.Length; i++)
        {
            bars[i].Height = idleHeights[i];
        }
    }

    private void ApplyWaveformAccent(Brush brush)
    {
        WaveBar0.Background = brush;
        WaveBar1.Background = brush;
        WaveBar2.Background = brush;
        WaveBar3.Background = brush;
        WaveBar4.Background = brush;
    }

    private static Brush ParseBrush(string? hex, string fallbackHex)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex))
            {
                return new SolidColorBrush((Color)MediaColorConverter.ConvertFromString(hex));
            }
        }
        catch { /* fallback */ }

        return new SolidColorBrush((Color)MediaColorConverter.ConvertFromString(fallbackHex));
    }

    private static Brush ParseSoftBrush(string? hex, byte alpha)
    {
        try
        {
            Color baseColor = (Color)MediaColorConverter.ConvertFromString(string.IsNullOrWhiteSpace(hex) ? "#38BDF8" : hex);
            return new SolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));
        }
        catch
        {
            return new SolidColorBrush(Color.FromArgb(alpha, 0x38, 0xBD, 0xF8));
        }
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

        if (msg == NativeMethods.WmPowerBroadcast && wParam.ToInt32() == NativeMethods.PbtApmPowerStatusChange)
        {
            Dispatcher.BeginInvoke(HandlePowerStatusChange);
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
            _transientPeekTimer.Stop();
            _activeHudKind = VisorHudKind.None;
            _stateMachine.PinExpanded();
            e.Handled = true;
        }
    }

    private void PillSurface_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_audioService is null || e.Delta == 0)
        {
            return;
        }

        // When expanded and viewing scrollable lists, let the ScrollViewer handle the wheel
        if (_stateMachine.IsPinnedExpanded &&
            (OutputDeviceOverlay.Visibility == Visibility.Visible ||
             (_activeTabIndex == 1 && ShelfItemsScroller.IsMouseOver)))
        {
            return;
        }

        // Adjust system volume directly when scrolling over the pill (or over the header/Now Playing bar)
        if (!_stateMachine.IsPinnedExpanded || HeaderRow.IsMouseOver)
        {
            VolumeHudSnapshot updated = _audioService.AdjustMasterVolumeByWheel(e.Delta);
            ApplyVolumeSnapshotToExpandedControls(updated);
            if (!_stateMachine.IsPinnedExpanded && _settings.EnableVolumeHud)
            {
                ShowVolumeHud(updated);
            }

            e.Handled = true;
        }
    }

    private void CollapseButton_Click(object sender, RoutedEventArgs e) => Collapse();

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_mediaService is not null)
        {
            _ = _mediaService.TogglePlayPauseAsync();
        }
    }

    private void NextTrackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_mediaService is not null)
        {
            _ = _mediaService.SkipNextAsync();
        }
    }

    private void PrevTrackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_mediaService is not null)
        {
            _ = _mediaService.SkipPreviousAsync();
        }
    }

    private void ScrubSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isScrubbing = true;
    }

    private void ScrubSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isScrubbing)
        {
            return;
        }

        _isScrubbing = false;
        if (_mediaService is not null)
        {
            _ = _mediaService.SeekAsync(TimeSpan.FromSeconds(ScrubSlider.Value));
        }
    }

    private void ScrubSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isScrubbing)
        {
            ElapsedTimeText.Text = TimelineEstimator.FormatTimestamp(TimeSpan.FromSeconds(e.NewValue));
        }
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingVolumeSlider || _audioService is null)
        {
            return;
        }

        int pct = (int)Math.Round(e.NewValue);
        VolumePercentText.Text = $"{pct}%";
        MuteGlyph.Text = pct == 0 ? "🔇" : pct < 40 ? "🔉" : "🔊";
        _audioService.SetMasterVolume((float)(e.NewValue / 100.0));
    }

    private void MuteButton_Click(object sender, RoutedEventArgs e)
    {
        _audioService?.ToggleMute();
        RefreshAudioUi();
    }

    private void OutputDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        if (OutputDeviceOverlay.Visibility == Visibility.Visible)
        {
            OutputDeviceOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        if (_audioService is not null)
        {
            PopulateOutputDeviceList(_audioService.GetOutputDevices());
            OutputDeviceOverlay.Visibility = Visibility.Visible;
        }
    }

    private void CloseOutputOverlayButton_Click(object sender, RoutedEventArgs e)
    {
        OutputDeviceOverlay.Visibility = Visibility.Collapsed;
    }

    // -------------------------------------------------------------------------
    // Stage 4: Temporary File Shelf (Drag-in, Stage, Quick Actions, Native Drag-out)
    // -------------------------------------------------------------------------

    private void PillSurface_PreviewDragEnter(object sender, DragEventArgs e)
    {
        if (!_settings.EnableFileShelf || _isDraggingOut)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        string[] paths = ExtractDroppablePaths(e.Data);
        if (paths.Length == 0)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        _dragLeaveTimer.Stop();
        _hoverLeaveTimer.Stop();
        _transientPeekTimer.Stop();
        _activeHudKind = VisorHudKind.None;

        SelectTab(1);
        _stateMachine.PinExpanded();
        ShelfDropOverlay.Visibility = Visibility.Visible;

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void PillSurface_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (!_settings.EnableFileShelf || _isDraggingOut)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (ExtractDroppablePaths(e.Data).Length > 0)
        {
            _dragLeaveTimer.Stop();
            ShelfDropOverlay.Visibility = Visibility.Visible;
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void PillSurface_PreviewDragLeave(object sender, DragEventArgs e)
    {
        if (_isDraggingOut)
        {
            return;
        }

        _dragLeaveTimer.Stop();
        _dragLeaveTimer.Start();
    }

    private async void PillSurface_PreviewDrop(object sender, DragEventArgs e)
    {
        _dragLeaveTimer.Stop();
        ShelfDropOverlay.Visibility = Visibility.Collapsed;

        if (!_settings.EnableFileShelf || _isDraggingOut)
        {
            e.Handled = true;
            return;
        }

        string[] paths = ExtractDroppablePaths(e.Data);
        e.Handled = true;
        if (paths.Length == 0)
        {
            return;
        }

        int stagedCount = 0;
        string? lastError = null;

        foreach (string path in paths)
        {
            try
            {
                await _shelfStore.StageFileAsync(path);
                stagedCount++;
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
                CrashLogger.Log("FileShelf.Stage", ex);
            }
        }

        _shelfStatusFlash = lastError is not null && stagedCount == 0
            ? lastError
            : stagedCount == 1
                ? "Staged 1 item"
                : $"Staged {stagedCount} items";

        await RefreshShelfAsync();
        SelectTab(1);
        _stateMachine.PinExpanded();
    }

    private static string[] ExtractDroppablePaths(System.Windows.IDataObject data)
    {
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop) &&
                data.GetData(DataFormats.FileDrop) is string[] files &&
                files.Length > 0)
            {
                return files.Where(p => File.Exists(p) || Directory.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }

            if (data.GetDataPresent(DataFormats.UnicodeText) &&
                data.GetData(DataFormats.UnicodeText) is string text &&
                Uri.TryCreate(text.Trim(), UriKind.Absolute, out Uri? uri) &&
                uri.IsFile &&
                (File.Exists(uri.LocalPath) || Directory.Exists(uri.LocalPath)))
            {
                return [uri.LocalPath];
            }
        }
        catch
        {
            // Ignore malformed external drag payloads
        }

        return Array.Empty<string>();
    }

    private async Task RefreshShelfAsync()
    {
        try
        {
            _shelfItems = await _shelfStore.GetItemsAsync();
        }
        catch (Exception ex)
        {
            CrashLogger.Log("FileShelf.Load", ex);
            _shelfItems = Array.Empty<ShelfItem>();
        }

        Dispatcher.Invoke(RenderShelfUi);
    }

    private void RenderShelfUi()
    {
        ShelfItemsPanel.Children.Clear();

        int count = _shelfItems.Count;
        long totalBytes = _shelfItems.Sum(i => i.SizeBytes);

        if (count == 0)
        {
            ShelfSummaryText.Text = string.IsNullOrWhiteSpace(_shelfStatusFlash)
                ? "· Empty"
                : $"· {_shelfStatusFlash}";
            ShelfEmptyState.Visibility = Visibility.Visible;
            ShelfItemsScroller.Visibility = Visibility.Collapsed;
            ShelfClearAllButton.Visibility = Visibility.Collapsed;
            ShelfDragAllHandle.Visibility = Visibility.Collapsed;
        }
        else
        {
            string itemLabel = count == 1 ? "1 item" : $"{count} items";
            ShelfSummaryText.Text = $"· {itemLabel} · {LocalFileShelfStore.FormatFileSize(totalBytes)}";
            ShelfEmptyState.Visibility = Visibility.Collapsed;
            ShelfItemsScroller.Visibility = Visibility.Visible;
            ShelfClearAllButton.Visibility = Visibility.Visible;

            if (count > 1)
            {
                ShelfDragAllText.Text = $"⇪ Drag All ({count})";
                ShelfDragAllHandle.Visibility = Visibility.Visible;
            }
            else
            {
                ShelfDragAllHandle.Visibility = Visibility.Collapsed;
            }

            foreach (var item in _shelfItems)
            {
                ShelfItemsPanel.Children.Add(BuildShelfItemRow(item));
            }
        }

        _shelfStatusFlash = null;

        TabShelf.Content = count > 0 ? $"Shelf ({count})" : "File Shelf";
        UpdateChromeForState(_stateMachine.CurrentState);
    }

    private UIElement BuildShelfItemRow(ShelfItem item)
    {
        var rowBorder = new Border
        {
            Background = ParseSoftBrush("#FFFFFF", 0x0C),
            BorderBrush = ParseSoftBrush("#FFFFFF", 0x14),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8, 5, 6, 5),
            Margin = new Thickness(0, 0, 0, 5),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = $"{item.DisplayName}\nDrag out to any app · Double-click to open"
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // drag grip
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // icon/thumb
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // name + size
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // action buttons

        var grip = new TextBlock
        {
            Text = "⋮⋮",
            FontSize = 11,
            Foreground = (Brush)FindResource("VisorTextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };
        Grid.SetColumn(grip, 0);

        if (!_shelfIconCache.TryGetValue(item.StagedPath, out ImageSource? iconSource))
        {
            iconSource = ShellThumbnailService.LoadThumbnailOrIcon(item.StagedPath);
            _shelfIconCache[item.StagedPath] = iconSource;
        }

        var thumbBorder = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(6),
            Background = ParseSoftBrush("#FFFFFF", 0x12),
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        if (iconSource is not null)
        {
            thumbBorder.Child = new Image
            {
                Source = iconSource,
                Stretch = Stretch.UniformToFill,
                Width = 28,
                Height = 28
            };
        }
        else
        {
            thumbBorder.Child = new TextBlock
            {
                Text = Directory.Exists(item.StagedPath) ? "📁" : "📄",
                FontSize = 13,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        Grid.SetColumn(thumbBorder, 1);

        var metaStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        metaStack.Children.Add(new TextBlock
        {
            Text = item.DisplayName,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("VisorTextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        metaStack.Children.Add(new TextBlock
        {
            Text = Directory.Exists(item.StagedPath)
                ? $"Folder · {LocalFileShelfStore.FormatFileSize(item.SizeBytes)}"
                : LocalFileShelfStore.FormatFileSize(item.SizeBytes),
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 10,
            Foreground = (Brush)FindResource("VisorTextMutedBrush")
        });
        Grid.SetColumn(metaStack, 2);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        actions.Children.Add(MakeShelfActionButton("↗", "Open", () => OpenShelfItem(item)));
        actions.Children.Add(MakeShelfActionButton("📋", "Copy Path", () => CopyShelfItemPath(item)));
        actions.Children.Add(MakeShelfActionButton("📁", "Reveal in Explorer", () => RevealShelfItem(item)));
        actions.Children.Add(MakeShelfActionButton("✕", "Remove from Shelf", () => _ = RemoveShelfItemAsync(item)));
        Grid.SetColumn(actions, 3);

        grid.Children.Add(grip);
        grid.Children.Add(thumbBorder);
        grid.Children.Add(metaStack);
        grid.Children.Add(actions);
        rowBorder.Child = grid;

        rowBorder.MouseEnter += (_, _) => rowBorder.Background = ParseSoftBrush("#38BDF8", 0x18);
        rowBorder.MouseLeave += (_, _) => rowBorder.Background = ParseSoftBrush("#FFFFFF", 0x0C);

        rowBorder.PreviewMouseLeftButtonDown += (_, args) =>
        {
            if (IsClickInsideButton(args.OriginalSource as DependencyObject))
            {
                return;
            }

            if (args.ClickCount == 2)
            {
                OpenShelfItem(item);
                args.Handled = true;
                return;
            }

            _dragStartPoint = args.GetPosition(this);
            _pendingDragPaths = [item.StagedPath];
        };

        rowBorder.PreviewMouseMove += (_, args) =>
        {
            TryStartNativeDragOut(rowBorder, args);
        };

        rowBorder.PreviewMouseLeftButtonUp += (_, _) => _pendingDragPaths = null;

        return rowBorder;
    }

    private Button MakeShelfActionButton(string glyph, string tooltip, Action onClick)
    {
        var btn = new Button
        {
            Style = (Style)FindResource("VisorTransportButtonStyle"),
            Width = 24,
            Height = 24,
            ToolTip = tooltip,
            Content = new TextBlock { Text = glyph, FontSize = 11 }
        };
        btn.Click += (_, e) =>
        {
            e.Handled = true;
            onClick();
        };
        return btn;
    }

    private static bool IsClickInsideButton(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is Button)
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private void ShelfDragAll_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(this);
        _pendingDragPaths = _shelfItems
            .Select(i => i.StagedPath)
            .Where(p => File.Exists(p) || Directory.Exists(p))
            .ToArray();
    }

    private void ShelfDragAll_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _pendingDragPaths = null;
            return;
        }

        TryStartNativeDragOut(ShelfDragAllHandle, e);
    }

    private void TryStartNativeDragOut(DependencyObject dragSource, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed ||
            _isDraggingOut ||
            _pendingDragPaths is null ||
            _pendingDragPaths.Length == 0)
        {
            return;
        }

        Point current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        string[] pathsToDrag = _pendingDragPaths
            .Where(p => File.Exists(p) || Directory.Exists(p))
            .ToArray();
        _pendingDragPaths = null;

        if (pathsToDrag.Length == 0)
        {
            return;
        }

        var dropList = new StringCollection();
        dropList.AddRange(pathsToDrag);

        var dataObject = new DataObject();
        dataObject.SetFileDropList(dropList);

        _isDraggingOut = true;
        _dismissHookService?.SetArmed(false);
        try
        {
            DragDrop.DoDragDrop(dragSource, dataObject, DragDropEffects.Copy);
        }
        catch (Exception ex)
        {
            CrashLogger.Log("FileShelf.DragOut", ex);
        }
        finally
        {
            _isDraggingOut = false;
            _dismissHookService?.SetArmed(_stateMachine.CurrentState == VisorVisualState.Expanded);
        }
    }

    private void OpenShelfItem(ShelfItem item)
    {
        try
        {
            if (File.Exists(item.StagedPath) || Directory.Exists(item.StagedPath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = item.StagedPath,
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("FileShelf.Open", ex);
        }
    }

    private void CopyShelfItemPath(ShelfItem item)
    {
        try
        {
            System.Windows.Clipboard.SetText(item.StagedPath);
            ShelfSummaryText.Text = "· Path copied";
        }
        catch (Exception ex)
        {
            CrashLogger.Log("FileShelf.CopyPath", ex);
        }
    }

    private static void RevealShelfItem(ShelfItem item)
    {
        try
        {
            string target = item.StagedPath;
            if (File.Exists(target) || Directory.Exists(target))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{target}\"",
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("FileShelf.Reveal", ex);
        }
    }

    private async Task RemoveShelfItemAsync(ShelfItem item)
    {
        _shelfIconCache.Remove(item.StagedPath);
        await _shelfStore.RemoveAsync(item.Id);
        await RefreshShelfAsync();
    }

    private async void ShelfClearAllButton_Click(object sender, RoutedEventArgs e)
    {
        _shelfIconCache.Clear();
        await _shelfStore.ClearAsync();
        _shelfStatusFlash = "Shelf cleared";
        await RefreshShelfAsync();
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
        OutputDeviceOverlay.Visibility = Visibility.Collapsed;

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

        if (_activeTabIndex == 0)
        {
            NowPlayingCard.Visibility = Visibility.Visible;
            FileShelfCard.Visibility = Visibility.Collapsed;
            PlaceholderCard.Visibility = Visibility.Collapsed;
            RefreshAudioUi();
            UpdateTimelineUi();
        }
        else if (_activeTabIndex == 1)
        {
            NowPlayingCard.Visibility = Visibility.Collapsed;
            FileShelfCard.Visibility = Visibility.Visible;
            PlaceholderCard.Visibility = Visibility.Collapsed;
            RenderShelfUi();
        }
        else
        {
            NowPlayingCard.Visibility = Visibility.Collapsed;
            FileShelfCard.Visibility = Visibility.Collapsed;
            PlaceholderCard.Visibility = Visibility.Visible;
            (TabTitleText.Text, TabDescriptionText.Text) = _activeTabIndex switch
            {
                2 => ("Clipboard History", "Stage 5 will index text, screenshots, colour codes, and files locally in SQLite with instant search, pinning, and password-manager privacy."),
                3 => ("Outlook Calendar", "Stage 6 will read today's meetings locally from Classic Outlook (zero network calls) with countdown badges and one-click Join links."),
                _ => ("VisorTray", string.Empty)
            };
        }

        SyncMediaTimers();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        StopAnimationLoop();
        _hoverLeaveTimer.Stop();
        _transientPeekTimer.Stop();
        _dragLeaveTimer.Stop();
        _waveformTimer.Stop();
        _timelineTimer.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        _dismissHookService?.Dispose();
        _dismissHookService = null;

        _fullscreenService?.Dispose();
        _fullscreenService = null;

        _hotkeyService?.Dispose();
        _hotkeyService = null;

        _mediaService?.Dispose();
        _mediaService = null;

        _audioService?.Dispose();
        _audioService = null;

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
    }
}
