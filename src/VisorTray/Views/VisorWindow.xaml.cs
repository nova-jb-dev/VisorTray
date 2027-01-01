using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using VisorTray.Core.Abstractions;
using VisorTray.Core.Bluetooth;
using VisorTray.Core.Calendar;
using VisorTray.Core.Clipboard;
using VisorTray.Core.Downloads;
using VisorTray.Core.Hud;
using VisorTray.Core.Media;
using VisorTray.Core.Omnisearch;
using VisorTray.Core.Physics;
using VisorTray.Core.Privacy;
using VisorTray.Core.Settings;
using VisorTray.Core.Shelf;
using VisorTray.Core.Timers;
using VisorTray.Core.Updates;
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
    private readonly DispatcherTimer _hoverMonitorTimer;
    private readonly DispatcherTimer _transientPeekTimer;
    private readonly DispatcherTimer _dragLeaveTimer;
    private readonly DispatcherTimer _shelfPruneTimer;
    private readonly DispatcherTimer _waveformTimer;
    private readonly DispatcherTimer _timelineTimer;
    private readonly DispatcherTimer _visorTimerTick;
    private readonly Stopwatch _frameClock = new();
    private readonly Stopwatch _waveformClock = new();
    private readonly TrackChangeDetector _trackChangeDetector = new();
    private readonly AudioWaveformSmoother _waveformSmoother = new();
    private readonly PowerStatusEvaluator _powerStatusEvaluator = new();
    private readonly LocalFileShelfStore _shelfStore = new();
    private readonly SqliteClipboardHistoryStore _clipboardStore = new();
    private readonly OmnisearchEngine _omnisearchEngine = new();
    private readonly WindowsAppIndexerService _appIndexer = new();
    private readonly VisorTimerManager _timerManager = new();
    private VisorTimerSnapshot? _completedTimerPeek;
    private bool _showUpdateAttentionRing;
    private string? _updateAttentionTooltip;
    private bool _isUpdateRingAnimating;
    private int _activeShelfStagingCount;
    private bool _isUpdateLocked;
    private readonly Dictionary<string, ImageSource?> _shelfIconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImageSource?> _clipboardThumbCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImageSource?> _omnisearchIconCache = new(StringComparer.OrdinalIgnoreCase);

    private VisorHudKind _activeHudKind = VisorHudKind.None;
    private IReadOnlyList<ShelfItem> _shelfItems = Array.Empty<ShelfItem>();
    private IReadOnlyList<ClipboardEntry> _clipboardEntries = Array.Empty<ClipboardEntry>();
    private IReadOnlyList<OmnisearchResult> _omnisearchResults = Array.Empty<OmnisearchResult>();
    private int _omnisearchSelectedIndex;
    private bool _isOmnisearchMode;
    private bool _isDraggingOut;
    private Point _dragStartPoint;
    private string[]? _pendingDragPaths;
    private string? _shelfStatusFlash;
    private DateTimeOffset _lastInsideHoverZoneUtc = DateTimeOffset.MinValue;
    private nint _lastExternalForegroundHwnd;
    private ClipboardMonitorService? _clipboardService;
    private CalendarCoordinatorService? _calendarService;
    private Uri? _activeHudActionUrl;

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

    private enum AudioDeviceOverlayMode
    {
        None,
        Output,
        Input
    }

    private GlobalHotkeyService? _hotkeyService;
    private FullscreenMonitorService? _fullscreenService;
    private DismissInputHookService? _dismissHookService;
    private MediaSessionService? _mediaService;
    private CoreAudioService? _audioService;
    private PrivacyDeviceMonitorService? _privacyMonitorService;
    private DownloadsWatcherService? _downloadsWatcherService;
    private DeviceConnectionMonitorService? _deviceMonitorService;
    private BluetoothBatteryService? _bluetoothBatteryService;
    private IReadOnlyList<BluetoothDeviceBattery> _bluetoothBatteries = Array.Empty<BluetoothDeviceBattery>();
    private PrivacyActivitySnapshot _privacyActivity = PrivacyActivitySnapshot.Empty;
    private AudioDeviceOverlayMode _audioOverlayMode = AudioDeviceOverlayMode.None;
    private CompletedDownloadInfo? _activeDownloadPeek;

    private bool _hadActiveMediaSession;
    private MediaSessionSnapshot? _lastActiveMediaSnapshot;
    private BitmapImage? _lastActiveMediaArtwork;
    private MediaSessionSnapshot? _exitingMediaSnapshot;
    private BitmapImage? _exitingMediaArtwork;
    private bool _isMediaExiting;
    private int _mediaTransitionToken;

    private string? _lastRenderedArtKey;
    private BitmapImage? _cachedArtworkImage;
    private bool _isScrubbing;
    private bool _updatingVolumeSlider;

    public bool IsPinnedExpanded => _stateMachine.IsPinnedExpanded;
    public bool IsManuallyHidden => _stateMachine.IsManuallyHidden;
    public event EventHandler? VisualStateChanged;
    public Action? OpenSettingsRequested { get; set; }
    public Action? OpenUserGuideRequested { get; set; }
    public Action<Action<VisorSettings>>? MutateSettingsRequested { get; set; }

    public VisorWindow(VisorSettings settings)
    {
        _settings = settings.Clone();
        _stateMachine = new VisorStateMachine(_settings.IdleMode);

        VisorTargetMetrics initialTarget = VisorLayoutCalculator.GetTargetMetrics(
            _stateMachine.CurrentState,
            _settings.Style,
            compactWidthOverride: _settings.IdleMode == VisorIdleMode.CompactPill
                ? VisorLayoutCalculator.CompactMinimalDotWidth
                : null);
        _springEngine = new VisorSpringEngine(initialTarget);
        _currentFrame = _springEngine.CurrentFrame;

        InitializeComponent();

        Width = VisorLayoutCalculator.CanvasWidth;
        Height = VisorLayoutCalculator.CanvasHeight;

        _hoverMonitorTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(55)
        };
        _hoverMonitorTimer.Tick += OnHoverMonitorTick;

        _transientPeekTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(2800)
        };
        _transientPeekTimer.Tick += (_, _) =>
        {
            // Keep interactive Download / Timer Complete peeks alive while hovered
            if ((_activeHudKind is VisorHudKind.DownloadPeek or VisorHudKind.TimerComplete) && PillSurface.IsMouseOver)
            {
                _transientPeekTimer.Interval = TimeSpan.FromMilliseconds(1200);
                return;
            }

            _transientPeekTimer.Stop();
            _activeHudKind = VisorHudKind.None;
            _activeHudActionUrl = null;
            _activeDownloadPeek = null;
            _completedTimerPeek = null;
            _stateMachine.SetTransientPeek(false);
            UpdateTargetAndAnimate();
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

        _shelfPruneTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMinutes(30)
        };
        _shelfPruneTimer.Tick += (_, _) => _ = PruneShelfIfConfiguredAsync();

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

        _visorTimerTick = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _visorTimerTick.Tick += OnVisorTimerTick;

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

            _clipboardService = new ClipboardMonitorService(_clipboardStore, Dispatcher);
            _clipboardService.HistoryChanged += (_, _) => Dispatcher.BeginInvoke(() => _ = RefreshClipboardAsync());
            _clipboardService.Attach(_hwndSource, _settings.EnableClipboardHistory, _settings.ClipboardMaxItems);

            _deviceMonitorService = new DeviceConnectionMonitorService();
            _deviceMonitorService.DeviceConnected += (_, notification) =>
            {
                ShowDeviceConnectedHud(notification);
                _bluetoothBatteryService?.NotifyDeviceTopologyChanged();
            };
            _deviceMonitorService.Attach(_hwndSource, _settings.EnableDeviceConnectedPeek);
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

        _audioService = new CoreAudioService(Dispatcher);
        _audioService.AudioDevicesChanged += (_, _) =>
        {
            RefreshAudioUi();
            _bluetoothBatteryService?.NotifyDeviceTopologyChanged();
        };
        _audioService.VolumeChanged += (_, args) => OnSystemVolumeChanged(args);
        RefreshAudioUi();

        _bluetoothBatteryService = new BluetoothBatteryService(Dispatcher);
        _bluetoothBatteryService.ReadingsUpdated += (_, readings) =>
        {
            _bluetoothBatteries = readings;
            RefreshAudioUi();
            if (_isBluetoothBatteryMode)
            {
                RenderBluetoothBatteryPanel();
            }
            UpdateChromeForState(_stateMachine.CurrentState);
            UpdateTargetAndAnimate();
        };
        _bluetoothBatteryService.LowBatteryDetected += (_, alert) => ShowBluetoothLowBatteryHud(alert);
        _bluetoothBatteryService.Configure(_settings.EnableBluetoothBattery, _settings.EnableLowBatteryPeek);

        _privacyMonitorService = new PrivacyDeviceMonitorService(Dispatcher);
        _privacyMonitorService.ActivityChanged += (_, snapshot) => OnPrivacyActivityChanged(snapshot);
        _privacyMonitorService.Configure(_settings.EnableMediaPrivacyIndicators);

        _downloadsWatcherService = new DownloadsWatcherService(Dispatcher);
        _downloadsWatcherService.DownloadCompleted += (_, download) => ShowDownloadPeekHud(download);
        _downloadsWatcherService.Configure(_settings.EnableDownloadsWatcher);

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
        OnMediaSessionsUpdated();

        _shelfPruneTimer.Start();
        _ = PruneShelfIfConfiguredAsync();
        _ = RefreshShelfAsync();
        _ = RefreshClipboardAsync();

        _calendarService = new CalendarCoordinatorService();
        _calendarService.CalendarUpdated += (_, _) => Dispatcher.BeginInvoke(OnCalendarUpdated);
        _calendarService.PreMeetingAlertTriggered += (_, ev) => Dispatcher.BeginInvoke(() => ShowMeetingAlertHud(ev));
        _calendarService.Configure(_settings, refreshImmediately: true);

        AnchorToPrimaryMonitor();
        UpdateCachedPillScreenRect();
        InitializeScratchpad();
        InitializeNotificationMonitor();
        OmnisearchHeaderButton.ToolTip = $"Omnisearch ({_settings.OmnisearchHotkey})";
    }

    public void ApplySettings(VisorSettings updated)
    {
        bool hotkeyChanged =
            !string.Equals(_settings.ToggleHotkey, updated.ToggleHotkey, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(_settings.ClipboardHotkey, updated.ClipboardHotkey, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(_settings.OmnisearchHotkey, updated.OmnisearchHotkey, StringComparison.OrdinalIgnoreCase) ||
            _settings.EnableOmnisearch != updated.EnableOmnisearch;
        bool captureChanged = _settings.ExcludeFromScreenCapture != updated.ExcludeFromScreenCapture;
        bool fullscreenChanged = _settings.HideInFullscreen != updated.HideInFullscreen;
        bool nowPlayingChanged = _settings.EnableNowPlaying != updated.EnableNowPlaying;
        bool quickLaunchChanged =
            _settings.EnableQuickLaunch != updated.EnableQuickLaunch ||
            !AreQuickLaunchPinsEqual(_settings.PinnedQuickLaunchItems, updated.PinnedQuickLaunchItems);
        bool scratchpadChanged = _settings.EnableScratchpad != updated.EnableScratchpad;
        bool privacyIndicatorsChanged = _settings.EnableMediaPrivacyIndicators != updated.EnableMediaPrivacyIndicators;
        bool downloadsWatcherChanged = _settings.EnableDownloadsWatcher != updated.EnableDownloadsWatcher;
        bool deviceConnectedPeekChanged = _settings.EnableDeviceConnectedPeek != updated.EnableDeviceConnectedPeek;
        bool bluetoothBatteryChanged =
            _settings.EnableBluetoothBattery != updated.EnableBluetoothBattery ||
            _settings.EnableLowBatteryPeek != updated.EnableLowBatteryPeek;
        bool notificationPingChanged =
            _settings.EnableNotificationPing != updated.EnableNotificationPing ||
            _settings.EnableNotificationPeek != updated.EnableNotificationPeek;
        bool clipboardConfigChanged =
            _settings.EnableClipboardHistory != updated.EnableClipboardHistory ||
            _settings.ClipboardMaxItems != updated.ClipboardMaxItems;
        bool privacyChanged = _settings.PrivacyMode != updated.PrivacyMode;
        bool shelfRetentionChanged = _settings.ShelfRetentionHours != updated.ShelfRetentionHours;
        bool calendarChanged =
            _settings.EnableCalendar != updated.EnableCalendar ||
            _settings.CalendarProvider != updated.CalendarProvider ||
            !string.Equals(_settings.IcsSourcePathOrUrl, updated.IcsSourcePathOrUrl, StringComparison.OrdinalIgnoreCase) ||
            _settings.PreMeetingAlertMinutes != updated.PreMeetingAlertMinutes;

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
            OmnisearchHeaderButton.ToolTip = $"Omnisearch ({_settings.OmnisearchHotkey})";
            UpdateScratchpadPlaceholderText();
        }

        if (!_settings.EnableOmnisearch && _isOmnisearchMode)
        {
            SetOmnisearchMode(false);
        }
        else if (_isOmnisearchMode)
        {
            RefreshOmnisearchResults();
        }

        if (nowPlayingChanged)
        {
            if (_settings.EnableNowPlaying && _mediaService is not null)
            {
                _ = _mediaService.StartAsync();
            }

            OnMediaSessionsUpdated();
        }
        else if (quickLaunchChanged)
        {
            OnMediaSessionsUpdated();
        }

        if (privacyIndicatorsChanged)
        {
            _privacyMonitorService?.Configure(_settings.EnableMediaPrivacyIndicators);
            if (!_settings.EnableMediaPrivacyIndicators)
            {
                _privacyActivity = PrivacyActivitySnapshot.Empty;
            }
        }

        if (downloadsWatcherChanged)
        {
            _downloadsWatcherService?.Configure(_settings.EnableDownloadsWatcher);
        }

        if (deviceConnectedPeekChanged)
        {
            _deviceMonitorService?.Configure(_settings.EnableDeviceConnectedPeek);
        }

        if (bluetoothBatteryChanged)
        {
            _bluetoothBatteryService?.Configure(_settings.EnableBluetoothBattery, _settings.EnableLowBatteryPeek);
            if (!_settings.EnableBluetoothBattery && _isBluetoothBatteryMode)
            {
                SetBluetoothBatteryMode(false);
            }
            RefreshAudioUi();
            UpdateChromeForState(_stateMachine.CurrentState);
        }

        if (notificationPingChanged)
        {
            ConfigureNotificationMonitor();
        }

        if (clipboardConfigChanged)
        {
            _clipboardService?.Configure(_settings.EnableClipboardHistory, _settings.ClipboardMaxItems);
        }

        if (privacyChanged || clipboardConfigChanged)
        {
            RenderClipboardUi();
        }

        if (shelfRetentionChanged)
        {
            _ = PruneShelfIfConfiguredAsync();
            RenderShelfUi();
        }

        if (calendarChanged)
        {
            _calendarService?.Configure(_settings, refreshImmediately: true);
            RenderCalendarUi();
        }

        if (scratchpadChanged)
        {
            SyncScratchpadTabVisibility();
        }

        _stateMachine.SetIdleMode(_settings.IdleMode);
        UpdateTargetAndAnimate();
        UpdateChromeForState(_stateMachine.CurrentState);
    }

    public void SetUpdateStatus(UpdateStatusSnapshot snapshot)
    {
        _showUpdateAttentionRing = snapshot.ShowAttentionIndicator;
        _updateAttentionTooltip = snapshot.AvailableUpdate is null
            ? null
            : snapshot.Phase == UpdateWorkflowPhase.ReadyToInstall
                ? $"VisorTray {snapshot.AvailableUpdate.LatestTag} ready · Open tray popout to update and restart"
                : $"VisorTray {snapshot.AvailableUpdate.LatestTag} available · Open tray popout to view";
        UpdateChromeForState(_stateMachine.CurrentState);
    }

    public void SetUpdateLock(bool locked)
    {
        _isUpdateLocked = locked;
    }

    public bool HasActiveTimers => _timerManager.HasAnyTimers;

    public string? GetActiveTimerSummary()
    {
        VisorTimerSnapshot? primary = _timerManager.GetPrimaryTimer(DateTimeOffset.UtcNow);
        if (primary is null)
        {
            return null;
        }

        string countdown = VisorTimerManager.FormatCountdown(primary.Remaining);
        return string.IsNullOrWhiteSpace(primary.Label)
            ? countdown
            : $"{primary.Label} · {countdown}";
    }

    public bool IsFileShelfBusy => _isDraggingOut || Volatile.Read(ref _activeShelfStagingCount) > 0;

    public void TogglePinnedExpanded()
    {
        _hoverMonitorTimer.Stop();
        _transientPeekTimer.Stop();
        _activeHudKind = VisorHudKind.None;
        _stateMachine.TogglePinnedExpanded();
    }

    public void ToggleManualVisibility()
    {
        _hoverMonitorTimer.Stop();
        _transientPeekTimer.Stop();
        _activeHudKind = VisorHudKind.None;
        _stateMachine.SetManuallyHidden(!_stateMachine.IsManuallyHidden);
    }

    public void Collapse()
    {
        _hoverMonitorTimer.Stop();
        _transientPeekTimer.Stop();
        _activeHudKind = VisorHudKind.None;
        _activeDownloadPeek = null;
        SetOmnisearchMode(false);
        SetBluetoothBatteryMode(false);
        CloseAudioDeviceOverlay();
        CloseQuickLaunchPickerOverlay();
        DeactivateScratchpadInputFocus();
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

    public void OpenClipboardTab()
    {
        CaptureExternalForegroundWindow();
        _hoverMonitorTimer.Stop();
        _transientPeekTimer.Stop();
        _activeHudKind = VisorHudKind.None;
        _activeDownloadPeek = null;
        SetOmnisearchMode(false);
        SelectTab(2);
        _stateMachine.PinExpanded();
        _ = RefreshClipboardAsync();
    }

    public void OpenOmnisearch()
    {
        if (!_settings.EnableOmnisearch)
        {
            return;
        }

        CaptureExternalForegroundWindow();
        _hoverMonitorTimer.Stop();
        _transientPeekTimer.Stop();
        _activeHudKind = VisorHudKind.None;
        _activeDownloadPeek = null;

        SetOmnisearchMode(true);
        OmnisearchBox.Text = string.Empty;
        _omnisearchSelectedIndex = 0;
        _stateMachine.PinExpanded();
        RefreshOmnisearchResults();
        FocusOmnisearchInput();
        _ = EnsureAppsIndexedAndRefreshAsync();
    }

    public (bool ToggleOk, bool ClipboardOk, bool OmnisearchOk) TryApplyHotkeys(
        string toggleShortcut,
        string clipboardShortcut,
        string omnisearchShortcut)
    {
        if (_hotkeyService is null)
        {
            return (true, true, true);
        }

        bool toggleOk = _hotkeyService.Register(
            GlobalHotkeyService.ToggleVisorHotkeyId,
            toggleShortcut,
            () =>
            {
                CaptureExternalForegroundWindow();
                if (_stateMachine.IsPinnedExpanded && _isOmnisearchMode)
                {
                    SetOmnisearchMode(false);
                }
                else
                {
                    SetOmnisearchMode(false);
                    _stateMachine.TogglePinnedExpanded();
                }
            });

        bool clipboardOk = _hotkeyService.Register(
            GlobalHotkeyService.ClipboardHotkeyId,
            clipboardShortcut,
            () =>
            {
                if (_stateMachine.IsPinnedExpanded && !_isOmnisearchMode && _activeTabIndex == 2)
                {
                    Collapse();
                }
                else
                {
                    OpenClipboardTab();
                }
            });

        bool omnisearchOk = true;
        if (_settings.EnableOmnisearch)
        {
            omnisearchOk = _hotkeyService.Register(
                GlobalHotkeyService.OmnisearchHotkeyId,
                omnisearchShortcut,
                () =>
                {
                    if (_stateMachine.IsPinnedExpanded && _isOmnisearchMode)
                    {
                        Collapse();
                    }
                    else
                    {
                        OpenOmnisearch();
                    }
                });
        }
        else
        {
            _hotkeyService.Unregister(GlobalHotkeyService.OmnisearchHotkeyId);
        }

        return (toggleOk, clipboardOk, omnisearchOk);
    }

    public void SuspendHotkeys()
    {
        _hotkeyService?.UnregisterAll();
    }

    public void ResumeHotkeys()
    {
        RegisterHotkeys();
    }

    public string GetLiveStatusSummary()
    {
        var activeMedia = _settings.EnableNowPlaying ? _mediaService?.ActiveSession : null;
        if (activeMedia is not null && activeMedia.IsPlaying)
        {
            return $"Playing · {activeMedia.AppDisplayName}";
        }

        VisorTimerSnapshot? primaryTimer = _timerManager.GetPrimaryTimer(DateTimeOffset.UtcNow);
        if (primaryTimer is not null)
        {
            string tStr = VisorTimerManager.FormatCountdown(primaryTimer.Remaining);
            return primaryTimer.IsDefaultLabel
                ? $"Timer · {tStr}"
                : $"{primaryTimer.Label} · {tStr}";
        }

        string? meeting = _settings.EnableCalendar ? _calendarService?.Summary.CompactBadgeText : null;
        if (!string.IsNullOrWhiteSpace(meeting))
        {
            return meeting;
        }

        if (_settings.EnableFileShelf && _shelfItems.Count > 0)
        {
            return _shelfItems.Count == 1 ? "1 file on Shelf" : $"{_shelfItems.Count} files on Shelf";
        }

        if (_settings.EnableMediaPrivacyIndicators && _privacyActivity.IsAnyActive)
        {
            return _privacyActivity.ExpandedBadgeText;
        }

        return $"{AppVersionInfo.DisplayTag} · Ready";
    }

    private void RegisterHotkeys()
    {
        TryApplyHotkeys(_settings.ToggleHotkey, _settings.ClipboardHotkey, _settings.OmnisearchHotkey);
    }

    private void CaptureExternalForegroundWindow()
    {
        nint fg = NativeMethods.GetForegroundWindow();
        if (fg != nint.Zero && fg != _hwnd)
        {
            _lastExternalForegroundHwnd = fg;
        }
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
            CaptureExternalForegroundWindow();
            _transientPeekTimer.Stop();
            _activeHudKind = VisorHudKind.None;
            _activeHudActionUrl = null;
            RefreshAudioUi();
            UpdateTimelineUi();
            if (_activeTabIndex == 2)
            {
                _ = RefreshClipboardAsync();
            }
            else if (_activeTabIndex == 3)
            {
                RenderCalendarUi();
            }
            else if (_activeTabIndex == 4)
            {
                EnsureScratchpadLoaded();
            }
        }
        else
        {
            SetOmnisearchMode(false);
            SetBluetoothBatteryMode(false);
            CloseAudioDeviceOverlay();
            CloseQuickLaunchPickerOverlay();
            DeactivateScratchpadInputFocus();
            ShelfDropOverlay.Visibility = Visibility.Collapsed;
            if (state == VisorVisualState.Hidden)
            {
                _transientPeekTimer.Stop();
                _activeHudKind = VisorHudKind.None;
                StopNotificationPulse();
            }
        }

        UpdateTargetAndAnimate();
        UpdateChromeForState(state);
        SyncMediaTimers();
        VisualStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private double GetEffectiveCompactWidth()
    {
        if (!IsMinimalIdleCompactPill())
        {
            return VisorLayoutCalculator.CompactWidth;
        }

        bool hasBtRing = _settings.EnableBluetoothBattery &&
                         BluetoothBatteryEvaluator.GetLowestConnectedBattery(_bluetoothBatteries) is not null;
        bool privacyActive = _settings.EnableMediaPrivacyIndicators && _privacyActivity.IsAnyActive;
        bool dualPrivacy = privacyActive && _privacyActivity.IsCameraActive && _privacyActivity.IsMicrophoneActive;

        if (privacyActive)
        {
            double baseWidth = dualPrivacy ? 174.0 : 134.0;
            return hasBtRing ? baseWidth + 24.0 : baseWidth;
        }

        return hasBtRing
            ? VisorLayoutCalculator.CompactMinimalWithBatteryWidth
            : VisorLayoutCalculator.CompactMinimalDotWidth;
    }

    private bool IsMinimalIdleCompactPill()
    {
        if (_settings.IdleMode != VisorIdleMode.CompactPill)
        {
            return false;
        }

        bool hasMedia = _settings.EnableNowPlaying &&
                        (_mediaService?.ActiveSession is not null || _exitingMediaSnapshot is not null);
        if (hasMedia)
        {
            return false;
        }

        bool hasMeetingBadge = _settings.EnableCalendar &&
                               !string.IsNullOrWhiteSpace(_calendarService?.Summary.CompactBadgeText);
        if (hasMeetingBadge)
        {
            return false;
        }

        if (_timerManager.HasAnyTimers)
        {
            return false;
        }

        if (_settings.EnableFileShelf && _shelfItems.Count > 0)
        {
            return false;
        }

        return true;
    }

    private void UpdateTargetAndAnimate()
    {
        VisorTargetMetrics target = VisorLayoutCalculator.GetTargetMetrics(
            _stateMachine.CurrentState,
            _settings.Style,
            _activeHudKind,
            compactWidthOverride: GetEffectiveCompactWidth());
        _springEngine.SetTarget(target, snapImmediately: _settings.ReduceMotion);

        if ((_settings.ReduceMotion || (_springEngine.IsSettled && _hudFillSpring.IsSettled)) && !IsNotificationPulseActive)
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
        StepNotificationPulse(dt);
        ApplyFrame(frame);
        ApplyHudBarFill();

        if (_springEngine.IsSettled && _hudFillSpring.IsSettled && !IsNotificationPulseActive)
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
        ApplyNotificationPulseFrame(frame, flush);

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

        bool hasActiveNow = active is not null;
        bool hadActiveBefore = _hadActiveMediaSession;
        bool canAnimateCompactTransition =
            !_settings.ReduceMotion &&
            _activeHudKind == VisorHudKind.None &&
            _stateMachine.CurrentState is VisorVisualState.Compact or VisorVisualState.Peek;

        // Track-change peek only when a track changes (keeps source-to-source swaps snappy)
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

        MediaSessionSnapshot? previousSnapshot = _lastActiveMediaSnapshot;
        BitmapImage? previousArtwork = _lastActiveMediaArtwork;

        UpdateArtworkCache(active);
        UpdateExpandedNowPlayingUi(active, allSessions);

        _hadActiveMediaSession = hasActiveNow;
        if (hasActiveNow && active is not null)
        {
            _lastActiveMediaSnapshot = active;
            _lastActiveMediaArtwork = _cachedArtworkImage;
        }
        else
        {
            _lastActiveMediaSnapshot = null;
            _lastActiveMediaArtwork = null;
        }

        if (hasActiveNow && !hadActiveBefore)
        {
            // None -> Media: cancel any in-flight exit, render media, and blow out from the right edge
            CancelMediaTransitionAnimation(resetVisuals: true);
            UpdateChromeForState(_stateMachine.CurrentState);
            if (canAnimateCompactTransition)
            {
                PlayMediaBlowOutAnimation();
            }
        }
        else if (!hasActiveNow && hadActiveBefore && previousSnapshot is not null && canAnimateCompactTransition)
        {
            // Media -> None: hoover outgoing media into the right-hand edge, then fade in idle VisorTray
            BeginMediaVacuumExitAnimation(previousSnapshot, previousArtwork);
        }
        else
        {
            // Direct Media A -> Media B swap (e.g. YouTube <-> Spotify) or non-compact state: instant & concise
            CancelMediaTransitionAnimation(resetVisuals: true);
            UpdateChromeForState(_stateMachine.CurrentState);
        }

        SyncMediaTimers();
    }

    private void CancelMediaTransitionAnimation(bool resetVisuals)
    {
        _mediaTransitionToken++;
        _isMediaExiting = false;
        _exitingMediaSnapshot = null;
        _exitingMediaArtwork = null;

        if (resetVisuals)
        {
            HeaderMediaScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            HeaderMediaScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            HeaderMediaTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            NormalHeaderLayer.BeginAnimation(OpacityProperty, null);

            HeaderMediaScale.ScaleX = 1.0;
            HeaderMediaScale.ScaleY = 1.0;
            HeaderMediaTranslate.X = 0.0;
            NormalHeaderLayer.Opacity = 1.0;
        }
    }

    private void PlayMediaBlowOutAnimation()
    {
        int token = ++_mediaTransitionToken;
        var duration = new Duration(TimeSpan.FromMilliseconds(240));
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.24 };

        var scaleX = new DoubleAnimation(0.20, 1.0, duration) { EasingFunction = ease };
        var scaleY = new DoubleAnimation(0.70, 1.0, duration) { EasingFunction = ease };
        var translateX = new DoubleAnimation(28.0, 0.0, duration) { EasingFunction = ease };
        var fadeIn = new DoubleAnimation(0.0, 1.0, new Duration(TimeSpan.FromMilliseconds(160)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        scaleX.Completed += (_, _) =>
        {
            if (token != _mediaTransitionToken)
            {
                return;
            }

            CancelMediaTransitionAnimation(resetVisuals: true);
        };

        HeaderMediaScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
        HeaderMediaScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);
        HeaderMediaTranslate.BeginAnimation(TranslateTransform.XProperty, translateX);
        NormalHeaderLayer.BeginAnimation(OpacityProperty, fadeIn);
    }

    private void BeginMediaVacuumExitAnimation(MediaSessionSnapshot outgoing, BitmapImage? outgoingArtwork)
    {
        int token = ++_mediaTransitionToken;
        _isMediaExiting = true;
        _exitingMediaSnapshot = outgoing;
        _exitingMediaArtwork = outgoingArtwork;

        UpdateChromeForState(_stateMachine.CurrentState);

        var duration = new Duration(TimeSpan.FromMilliseconds(200));
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };

        var scaleX = new DoubleAnimation(1.0, 0.12, duration) { EasingFunction = ease };
        var scaleY = new DoubleAnimation(1.0, 0.56, duration) { EasingFunction = ease };
        var translateX = new DoubleAnimation(0.0, 34.0, duration) { EasingFunction = ease };
        var fadeOut = new DoubleAnimation(1.0, 0.0, duration) { EasingFunction = ease };

        fadeOut.Completed += (_, _) =>
        {
            if (token != _mediaTransitionToken)
            {
                return;
            }

            _isMediaExiting = false;
            _exitingMediaSnapshot = null;
            _exitingMediaArtwork = null;

            HeaderMediaScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            HeaderMediaScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            HeaderMediaTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            HeaderMediaScale.ScaleX = 1.0;
            HeaderMediaScale.ScaleY = 1.0;
            HeaderMediaTranslate.X = 0.0;

            UpdateChromeForState(_stateMachine.CurrentState);
            SyncMediaTimers();

            // Softly fade the idle VisorTray pill back into place
            var idleFade = new DoubleAnimation(0.0, 1.0, new Duration(TimeSpan.FromMilliseconds(140)))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            idleFade.Completed += (_, _) =>
            {
                if (token == _mediaTransitionToken)
                {
                    NormalHeaderLayer.BeginAnimation(OpacityProperty, null);
                    NormalHeaderLayer.Opacity = 1.0;
                }
            };
            NormalHeaderLayer.BeginAnimation(OpacityProperty, idleFade);
        };

        HeaderMediaScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
        HeaderMediaScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);
        HeaderMediaTranslate.BeginAnimation(TranslateTransform.XProperty, translateX);
        NormalHeaderLayer.BeginAnimation(OpacityProperty, fadeOut);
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
        MediaSessionSnapshot? liveActive = _settings.EnableNowPlaying ? _mediaService?.ActiveSession : null;
        bool isPeek = state == VisorVisualState.Peek;
        bool isExpanded = state == VisorVisualState.Expanded;
        bool showingHud = _activeHudKind != VisorHudKind.None && !isExpanded && state != VisorVisualState.Hidden;
        bool showingDownloadPeek = showingHud && _activeHudKind == VisorHudKind.DownloadPeek;
        bool showingTimerCompletePeek = showingHud && _activeHudKind == VisorHudKind.TimerComplete;
        bool showingNotificationPeek = showingHud && _activeHudKind == VisorHudKind.NotificationPeek;

        // Keep magnifier hidden in all dormant/non-expanded states and whenever Omnisearch is disabled
        OmnisearchHeaderButton.Visibility = Visibility.Collapsed;

        if ((isExpanded || showingHud || state == VisorVisualState.Hidden) && _isMediaExiting)
        {
            CancelMediaTransitionAnimation(resetVisuals: true);
        }

        MediaSessionSnapshot? active = liveActive ?? (_isMediaExiting ? _exitingMediaSnapshot : null);
        BitmapImage? displayArtwork = liveActive is not null ? _cachedArtworkImage : _exitingMediaArtwork;
        bool hasMedia = active is not null;

        HeaderRow.Height = (showingDownloadPeek || showingTimerCompletePeek || showingNotificationPeek)
            ? VisorLayoutCalculator.DownloadPeekHeight
            : (isPeek ? 48 : 34);

        // Reset left-visual alignment before applying state-specific layout
        Grid.SetColumnSpan(HeaderLeftVisualHost, 1);
        HeaderLeftVisualHost.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        HeaderLeftVisualHost.Margin = new Thickness(0, 0, 9, 0);

        if (showingDownloadPeek)
        {
            NormalHeaderLayer.Visibility = Visibility.Collapsed;
            HudPeekOverlay.Visibility = Visibility.Collapsed;
            TimerCompleteOverlay.Visibility = Visibility.Collapsed;
            NotificationPeekOverlay.Visibility = Visibility.Collapsed;
            DownloadPeekOverlay.Visibility = Visibility.Visible;
        }
        else if (showingTimerCompletePeek)
        {
            NormalHeaderLayer.Visibility = Visibility.Collapsed;
            HudPeekOverlay.Visibility = Visibility.Collapsed;
            DownloadPeekOverlay.Visibility = Visibility.Collapsed;
            NotificationPeekOverlay.Visibility = Visibility.Collapsed;
            TimerCompleteOverlay.Visibility = Visibility.Visible;
        }
        else if (showingNotificationPeek)
        {
            NormalHeaderLayer.Visibility = Visibility.Collapsed;
            HudPeekOverlay.Visibility = Visibility.Collapsed;
            DownloadPeekOverlay.Visibility = Visibility.Collapsed;
            TimerCompleteOverlay.Visibility = Visibility.Collapsed;
            NotificationPeekOverlay.Visibility = Visibility.Visible;
        }
        else if (showingHud)
        {
            NormalHeaderLayer.Visibility = Visibility.Collapsed;
            DownloadPeekOverlay.Visibility = Visibility.Collapsed;
            TimerCompleteOverlay.Visibility = Visibility.Collapsed;
            NotificationPeekOverlay.Visibility = Visibility.Collapsed;
            HudPeekOverlay.Visibility = Visibility.Visible;
            ApplyHudBarFill();
        }
        else if (hasMedia && active is not null && !isExpanded)
        {
            NormalHeaderLayer.Visibility = Visibility.Visible;
            HudPeekOverlay.Visibility = Visibility.Collapsed;
            DownloadPeekOverlay.Visibility = Visibility.Collapsed;
            TimerCompleteOverlay.Visibility = Visibility.Collapsed;
            NotificationPeekOverlay.Visibility = Visibility.Collapsed;
            HeaderPrimaryText.Visibility = Visibility.Visible;

            Brush accent = ParseBrush(active.AccentHex, "#38BDF8");
            Brush softAccent = ParseSoftBrush(active.AccentHex, 0x26);

            AccentDotsPanel.Visibility = Visibility.Collapsed;
            CompactArtBorder.Visibility = Visibility.Visible;
            CompactArtBorder.Width = isPeek ? 28 : 20;
            CompactArtBorder.Height = isPeek ? 28 : 20;
            CompactArtBorder.CornerRadius = new CornerRadius(isPeek ? 8 : 6);
            CompactArtImage.Source = displayArtwork;
            CompactArtFallback.Visibility = displayArtwork is null ? Visibility.Visible : Visibility.Collapsed;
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
            NormalHeaderLayer.Visibility = Visibility.Visible;
            HudPeekOverlay.Visibility = Visibility.Collapsed;
            DownloadPeekOverlay.Visibility = Visibility.Collapsed;
            TimerCompleteOverlay.Visibility = Visibility.Collapsed;
            NotificationPeekOverlay.Visibility = Visibility.Collapsed;
            HeaderPrimaryText.Visibility = Visibility.Visible;
            AccentDotsPanel.Visibility = Visibility.Visible;
            AccentDot.Fill = (Brush)FindResource("VisorAccentBrush");
            SecondaryAccentDot.Visibility = Visibility.Collapsed;
            CompactArtBorder.Visibility = Visibility.Collapsed;
            CompactSourceBadge.Visibility = Visibility.Collapsed;
            CompactWaveformPanel.Visibility = Visibility.Collapsed;
            HeaderSecondaryText.Visibility = Visibility.Collapsed;

            if (isExpanded)
            {
                HeaderPrimaryText.Text = _isOmnisearchMode
                    ? "VisorTray · Omnisearch"
                    : (_isBluetoothBatteryMode ? "VisorTray · Bluetooth" : "VisorTray");
                StatusBadge.Visibility = Visibility.Collapsed;
                OmnisearchHeaderButton.Visibility = _settings.EnableOmnisearch ? Visibility.Visible : Visibility.Collapsed;
                OmnisearchHeaderButton.ToolTip = _isOmnisearchMode
                    ? "Back to tabs"
                    : $"Omnisearch ({_settings.OmnisearchHotkey})";
                CollapseButton.Visibility = Visibility.Visible;
            }
            else if (isPeek)
            {
                HeaderPrimaryText.Text = "VisorTray · Click to pin";
                bool showBtBatteryChip = ShouldShowPeekBluetoothBatteryChip(isPeek: true, showingHud: false);
                StatusBadgeText.Text = _settings.ToggleHotkey;
                StatusBadge.Visibility = showBtBatteryChip ? Visibility.Collapsed : Visibility.Visible;
                OmnisearchHeaderButton.Visibility = Visibility.Collapsed;
                CollapseButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                OmnisearchHeaderButton.Visibility = Visibility.Collapsed;
                string? meetingBadge = _settings.EnableCalendar ? _calendarService?.Summary.CompactBadgeText : null;
                bool meetingOngoing = _settings.EnableCalendar && (_calendarService?.Summary.IsHighlightOngoing ?? false);

                if (!string.IsNullOrWhiteSpace(meetingBadge))
                {
                    HeaderPrimaryText.Text = meetingBadge;
                    AccentDot.Fill = meetingOngoing
                        ? ParseBrush("#22C55E", "#22C55E")
                        : ParseBrush("#38BDF8", "#38BDF8");
                    StatusBadgeText.Text = meetingOngoing ? "LIVE" : "CAL";
                    StatusBadge.Background = meetingOngoing
                        ? ParseSoftBrush("#22C55E", 0x26)
                        : (Brush)FindResource("VisorAccentSoftBrush");
                    StatusBadgeText.Foreground = meetingOngoing
                        ? ParseBrush("#22C55E", "#22C55E")
                        : (Brush)FindResource("VisorAccentBrush");
                    StatusBadge.Visibility = Visibility.Visible;
                }
                else
                {
                    AccentDot.Fill = (Brush)FindResource("VisorAccentBrush");
                    StatusBadge.Background = (Brush)FindResource("VisorAccentSoftBrush");
                    StatusBadgeText.Foreground = (Brush)FindResource("VisorAccentBrush");
                    if (_settings.EnableFileShelf && _shelfItems.Count > 0)
                    {
                        HeaderPrimaryText.Text = "VisorTray";
                        HeaderPrimaryText.Visibility = Visibility.Visible;
                        StatusBadgeText.Text = $"📎 {_shelfItems.Count}";
                        StatusBadge.Visibility = Visibility.Visible;
                    }
                    else if (IsMinimalIdleCompactPill())
                    {
                        // Minimalist Compact Pill idle mode: dot (+ optional circular BT battery ring), no text
                        HeaderPrimaryText.Visibility = Visibility.Collapsed;
                        StatusBadge.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        HeaderPrimaryText.Text = "VisorTray";
                        HeaderPrimaryText.Visibility = Visibility.Visible;
                        StatusBadge.Visibility = Visibility.Collapsed;
                    }
                }

                CollapseButton.Visibility = Visibility.Collapsed;
            }
        }

        UpdatePrivacyIndicatorUi(state, showingHud, hasMedia && active is not null && !isExpanded);
        UpdateBluetoothBatteryHeaderChip(state, isPeek, isExpanded, showingHud);
        UpdateTimerChromeUi(state, showingHud, hasMedia && active is not null && !isExpanded);
        UpdateAvailableRingUi(state, showingHud, hasMedia && active is not null && !isExpanded);

        // Symmetrically position dot(s), optional privacy badge, and optional circular BT ring in minimalist idle Compact Pill
        if (state == VisorVisualState.Compact && !showingHud && HeaderPrimaryText.Visibility == Visibility.Collapsed)
        {
            bool btRingVisible = CompactBluetoothBatteryRing.Visibility == Visibility.Visible;
            bool privacyBadgeVisible = PrivacyIndicatorBadge.Visibility == Visibility.Visible;
            CompactBluetoothBatteryRing.Margin = new Thickness(0);

            if (privacyBadgeVisible && btRingVisible)
            {
                PrivacyIndicatorBadge.Margin = new Thickness(0, 0, 7, 0);
            }

            if (!btRingVisible && !privacyBadgeVisible)
            {
                Grid.SetColumnSpan(HeaderLeftVisualHost, 3);
                HeaderLeftVisualHost.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
                HeaderLeftVisualHost.Margin = new Thickness(0);
            }
            else
            {
                HeaderLeftVisualHost.Margin = new Thickness(0, 0, 6, 0);
            }
        }
        else
        {
            CompactBluetoothBatteryRing.Margin = new Thickness(0, 0, 6, 0);
            if (isPeek && PrivacyIndicatorBadge.Visibility == Visibility.Visible && BluetoothBatteryChip.Visibility == Visibility.Visible)
            {
                PrivacyIndicatorBadge.Margin = new Thickness(0, 0, 6, 0);
            }
        }

        string styleLabel = _settings.Style == VisorStyle.FlushTopEdge ? "Flush Top-Edge" : "Floating Capsule";
        string idleLabel = _settings.IdleMode == VisorIdleMode.CompactPill ? "Compact Pill" : "Auto-Hide Edge Strip";
        FooterModeText.Text = _isOmnisearchMode
            ? "↑↓ Select · Enter Run · Tab Prefix"
            : $"{styleLabel} · {idleLabel}";
        FooterHintText.Text = _isOmnisearchMode
            ? $"{_settings.OmnisearchHotkey} · Esc to close"
            : $"{_settings.ToggleHotkey} · Esc to close";

        if (state == VisorVisualState.Compact)
        {
            UpdateTargetAndAnimate();
        }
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
            if (_settings.EnableQuickLaunch)
            {
                NowPlayingMediaSection.Visibility = Visibility.Collapsed;
                QuickLaunchEmptySection.Visibility = Visibility.Visible;
                RenderQuickLaunchDock();
                return;
            }

            CloseQuickLaunchPickerOverlay();
            QuickLaunchEmptySection.Visibility = Visibility.Collapsed;
            NowPlayingMediaSection.Visibility = Visibility.Visible;
            QuickLaunchMiniStripBorder.Visibility = Visibility.Collapsed;
            MediaTopUtilityRow.Visibility = Visibility.Collapsed;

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

        if (QuickLaunchEmptySection.Visibility == Visibility.Visible)
        {
            CloseQuickLaunchPickerOverlay();
        }

        QuickLaunchEmptySection.Visibility = Visibility.Collapsed;
        NowPlayingMediaSection.Visibility = Visibility.Visible;
        RenderQuickLaunchMiniStrip(allSessions.Count > 1);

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

    private void OnPrivacyActivityChanged(PrivacyActivitySnapshot snapshot)
    {
        _privacyActivity = snapshot;
        UpdateChromeForState(_stateMachine.CurrentState);
        UpdateTargetAndAnimate();
        RefreshInputActiveHighlight();
    }

    private void UpdatePrivacyIndicatorUi(VisorVisualState state, bool showingHud, bool showingCompactMedia)
    {
        bool show = _settings.EnableMediaPrivacyIndicators &&
                    _privacyActivity.IsAnyActive &&
                    !showingHud &&
                    state is VisorVisualState.Compact or VisorVisualState.Peek or VisorVisualState.Expanded;

        if (!show)
        {
            PrivacyIndicatorBadge.Visibility = Visibility.Collapsed;
            SecondaryAccentDot.Visibility = Visibility.Collapsed;
            return;
        }

        bool mic = _privacyActivity.IsMicrophoneActive;
        bool cam = _privacyActivity.IsCameraActive;
        bool isExpanded = state == VisorVisualState.Expanded;
        bool isPeek = state == VisorVisualState.Peek;

        // Green for camera, orange for mic — switch the left blue AccentDot directly whenever it's visible!
        if (!showingCompactMedia)
        {
            if (cam && mic)
            {
                AccentDot.Fill = ParseBrush("#22C55E", "#22C55E");
                SecondaryAccentDot.Fill = ParseBrush("#F97316", "#F97316");
                SecondaryAccentDot.Visibility = Visibility.Visible;
            }
            else if (cam)
            {
                AccentDot.Fill = ParseBrush("#22C55E", "#22C55E");
                SecondaryAccentDot.Visibility = Visibility.Collapsed;
            }
            else
            {
                AccentDot.Fill = ParseBrush("#F97316", "#F97316");
                SecondaryAccentDot.Visibility = Visibility.Collapsed;
            }

            // When idle/peek (no media), keep the header crisp: "VisorTray" + message badge ("Cam in use" / "Mic in use")
            if (isPeek && !string.IsNullOrWhiteSpace(_privacyActivity.PrimaryAppName))
            {
                HeaderSecondaryText.Text = _privacyActivity.PrimaryAppName;
                HeaderSecondaryText.Visibility = Visibility.Visible;
            }

            // In compact/peek idle mode, let the privacy status pill take the right slot cleanly
            if (!isExpanded)
            {
                StatusBadge.Visibility = Visibility.Collapsed;
            }

            // Left dot already shows the color, so right pill shows clean text message only
            MicActiveDot.Visibility = Visibility.Collapsed;
            CamActiveDot.Visibility = Visibility.Collapsed;
            PrivacyIndicatorText.Margin = new Thickness(0);
            PrivacyIndicatorText.Text = isExpanded
                ? _privacyActivity.ExpandedBadgeText
                : _privacyActivity.CompactStatusLabel;
            PrivacyIndicatorText.Visibility = Visibility.Visible;
            PrivacyIndicatorBadge.Padding = new Thickness(7, 2, 7, 2);
            PrivacyIndicatorBadge.Margin = isExpanded ? new Thickness(0, 0, 6, 0) : new Thickness(0);
            PrivacyIndicatorBadge.Cursor = isExpanded
                ? System.Windows.Input.Cursors.Hand
                : System.Windows.Input.Cursors.Arrow;
        }
        else
        {
            // While Now Playing artwork replaces the left dot, show compact glowing green/orange dot(s) before waveform
            MicActiveDot.Visibility = mic ? Visibility.Visible : Visibility.Collapsed;
            CamActiveDot.Visibility = cam ? Visibility.Visible : Visibility.Collapsed;
            CamActiveDot.Margin = mic && cam ? new Thickness(4, 0, 0, 0) : new Thickness(0);
            PrivacyIndicatorText.Visibility = Visibility.Collapsed;
            PrivacyIndicatorBadge.Padding = new Thickness(5.5, 3, 5.5, 3);
            PrivacyIndicatorBadge.Margin = new Thickness(0, 0, 6, 0);
            PrivacyIndicatorBadge.Cursor = System.Windows.Input.Cursors.Arrow;
        }

        if (cam && !mic)
        {
            PrivacyIndicatorBadge.Background = ParseSoftBrush("#22C55E", 0x26);
            PrivacyIndicatorBadge.BorderBrush = ParseSoftBrush("#22C55E", 0x5C);
            PrivacyIndicatorText.Foreground = ParseBrush("#86EFAC", "#86EFAC");
        }
        else if (mic && !cam)
        {
            PrivacyIndicatorBadge.Background = ParseSoftBrush("#F97316", 0x26);
            PrivacyIndicatorBadge.BorderBrush = ParseSoftBrush("#F97316", 0x5C);
            PrivacyIndicatorText.Foreground = ParseBrush("#FDBA74", "#FDBA74");
        }
        else
        {
            PrivacyIndicatorBadge.Background = ParseSoftBrush("#FFFFFF", 0x1E);
            PrivacyIndicatorBadge.BorderBrush = ParseSoftBrush("#FFFFFF", 0x38);
            PrivacyIndicatorText.Foreground = (Brush)FindResource("VisorTextPrimaryBrush");
        }

        PrivacyIndicatorBadge.ToolTip = isExpanded
            ? $"{_privacyActivity.CompactTooltip} · Click to switch microphone"
            : _privacyActivity.CompactTooltip;
        PrivacyIndicatorBadge.Visibility = Visibility.Visible;
    }

    private void UpdateAvailableRingUi(VisorVisualState state, bool showingHud, bool showingCompactMedia)
    {
        bool privacyActive = _settings.EnableMediaPrivacyIndicators && _privacyActivity.IsAnyActive;
        bool showRing = _showUpdateAttentionRing &&
                        !privacyActive &&
                        !showingHud &&
                        !showingCompactMedia &&
                        state is VisorVisualState.Compact or VisorVisualState.Peek or VisorVisualState.Expanded;

        if (!showRing)
        {
            StopUpdateRingAnimation();
            UpdateRingPulse.Visibility = Visibility.Collapsed;
            PrimaryDotHost.ToolTip = null;
            return;
        }

        UpdateRingPulse.Visibility = Visibility.Visible;
        PrimaryDotHost.ToolTip = _updateAttentionTooltip ?? "Update available · Open tray popout";

        if (_settings.ReduceMotion)
        {
            StopUpdateRingAnimation();
            UpdateRingPulse.Opacity = 0.92;
            UpdateRingScale.ScaleX = 1.0;
            UpdateRingScale.ScaleY = 1.0;
            return;
        }

        StartUpdateRingAnimation();
    }

    private void StartUpdateRingAnimation()
    {
        if (_isUpdateRingAnimating)
        {
            return;
        }

        _isUpdateRingAnimating = true;
        var duration = new Duration(TimeSpan.FromMilliseconds(1400));
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };

        var opacityAnim = new DoubleAnimation(0.38, 1.0, duration)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = ease
        };
        var scaleAnim = new DoubleAnimation(0.94, 1.12, duration)
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = ease
        };

        UpdateRingPulse.BeginAnimation(OpacityProperty, opacityAnim);
        UpdateRingScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
        UpdateRingScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
    }

    private void StopUpdateRingAnimation()
    {
        if (!_isUpdateRingAnimating)
        {
            return;
        }

        _isUpdateRingAnimating = false;
        UpdateRingPulse.BeginAnimation(OpacityProperty, null);
        UpdateRingScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        UpdateRingScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        UpdateRingPulse.Opacity = 1.0;
        UpdateRingScale.ScaleX = 1.0;
        UpdateRingScale.ScaleY = 1.0;
    }

    private void RefreshInputActiveHighlight()
    {
        bool micActive = _settings.EnableMediaPrivacyIndicators && _privacyActivity.IsMicrophoneActive;
        InputDeviceLiveDot.Visibility = micActive ? Visibility.Visible : Visibility.Collapsed;
        InputDeviceButton.BorderBrush = micActive
            ? ParseSoftBrush("#F97316", 0x66)
            : System.Windows.Media.Brushes.Transparent;
        InputDeviceButton.BorderThickness = micActive ? new Thickness(1) : new Thickness(0);
    }

    private void PrivacyIndicatorBadge_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_stateMachine.IsPinnedExpanded)
        {
            return;
        }

        SelectTab(0);
        OpenAudioDeviceOverlay(AudioDeviceOverlayMode.Input);
        e.Handled = true;
    }

    private void RefreshAudioUi()
    {
        if (_audioService is null)
        {
            return;
        }

        ApplyVolumeSnapshotToExpandedControls(_audioService.GetMasterVolume());

        var outputDevices = _audioService.GetOutputDevices();
        var currentOutput = outputDevices.FirstOrDefault(d => d.IsDefault) ?? outputDevices.FirstOrDefault();
        OutputDeviceButtonText.Text = currentOutput?.Name ?? "No Output";
        OutputDeviceButton.ToolTip = "Switch Audio Output Device";

        var inputDevices = _audioService.GetInputDevices();
        var currentInput = inputDevices.FirstOrDefault(d => d.IsDefault) ?? inputDevices.FirstOrDefault();
        InputDeviceButtonText.Text = currentInput?.Name ?? "No Input";
        InputDeviceButton.ToolTip = "Switch Audio Input (Microphone)";

        _deviceMonitorService?.ObserveAudioEndpoints(outputDevices, inputDevices);

        RefreshInputActiveHighlight();

        if (OutputDeviceOverlay.Visibility == Visibility.Visible)
        {
            if (_audioOverlayMode == AudioDeviceOverlayMode.Input)
            {
                PopulateInputDeviceList(inputDevices);
            }
            else
            {
                PopulateOutputDeviceList(outputDevices);
            }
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
        _activeHudActionUrl = null;
        _activeDownloadPeek = null;

        HudGlyphText.Text = snapshot.Glyph;
        HudTitleText.Text = "Volume";
        HudTitleText.MaxWidth = 165;
        HudBarTrack.Visibility = Visibility.Visible;
        HudValueText.Visibility = Visibility.Visible;
        HudActionButton.Visibility = Visibility.Collapsed;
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

        UpdateTargetAndAnimate();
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

    private void ShowBluetoothLowBatteryHud(LowBatteryPeekAlert alert)
    {
        if (!_settings.EnableBluetoothBattery ||
            !_settings.EnableLowBatteryPeek ||
            _stateMachine.CurrentState is VisorVisualState.Expanded or VisorVisualState.Hidden)
        {
            return;
        }

        // Don't interrupt active interactive peeks
        if (_activeHudKind is VisorHudKind.DownloadPeek or VisorHudKind.TimerComplete)
        {
            return;
        }

        _activeHudKind = VisorHudKind.BluetoothLowBattery;
        _activeHudActionUrl = null;
        _activeDownloadPeek = null;

        HudGlyphText.Text = alert.Glyph;
        HudTitleText.Text = $"{alert.DeviceName} low battery";
        HudTitleText.MaxWidth = 175;
        HudBarTrack.Visibility = Visibility.Visible;
        HudValueText.Visibility = Visibility.Visible;
        HudActionButton.Visibility = Visibility.Collapsed;
        HudValueText.Text = $"{alert.BatteryPercent}%";
        HudBarFill.Background = ParseBrush(alert.AccentHex, "#EF4444");
        _hudFillSpring.SnapTo(alert.BatteryPercent / 100.0);

        _transientPeekTimer.Stop();
        _transientPeekTimer.Interval = TimeSpan.FromMilliseconds(2800);
        _stateMachine.SetTransientPeek(true);
        _transientPeekTimer.Start();

        UpdateTargetAndAnimate();
        UpdateChromeForState(_stateMachine.CurrentState);
        ApplyHudBarFill();
        SyncMediaTimers();
    }

    private void ShowPowerHud(PowerPeekNotification peek)
    {
        _activeHudKind = VisorHudKind.Power;
        _activeHudActionUrl = null;

        HudGlyphText.Text = peek.Glyph;
        HudTitleText.Text = peek.Title;
        HudTitleText.MaxWidth = 165;
        HudBarTrack.Visibility = Visibility.Visible;
        HudValueText.Visibility = Visibility.Visible;
        HudActionButton.Visibility = Visibility.Collapsed;
        HudValueText.Text = $"{peek.BatteryPercent}%";
        HudBarFill.Background = ParseBrush(peek.AccentHex, "#22C55E");
        _hudFillSpring.SnapTo(peek.BatteryPercent / 100.0);

        _transientPeekTimer.Stop();
        _transientPeekTimer.Interval = TimeSpan.FromMilliseconds(2400);
        _stateMachine.SetTransientPeek(true);
        _transientPeekTimer.Start();

        UpdateTargetAndAnimate();
        UpdateChromeForState(_stateMachine.CurrentState);
        ApplyHudBarFill();
        SyncMediaTimers();
    }

    private void ShowDeviceConnectedHud(DeviceConnectedNotification notification)
    {
        if (!_settings.EnableDeviceConnectedPeek ||
            _stateMachine.CurrentState is VisorVisualState.Expanded or VisorVisualState.Hidden)
        {
            return;
        }

        // Don't interrupt an active Download Peek while user is deciding what to do with a downloaded file
        if (_activeHudKind == VisorHudKind.DownloadPeek)
        {
            return;
        }

        _activeHudKind = VisorHudKind.DeviceConnected;
        _activeHudActionUrl = null;
        _activeDownloadPeek = null;

        HudGlyphText.Text = notification.Glyph;
        HudTitleText.Text = notification.DisplayMessage;
        HudTitleText.MaxWidth = 285;
        HudBarTrack.Visibility = Visibility.Collapsed;
        HudValueText.Visibility = Visibility.Collapsed;
        HudActionButton.Visibility = Visibility.Collapsed;

        _transientPeekTimer.Stop();
        _transientPeekTimer.Interval = TimeSpan.FromMilliseconds(2400);
        _stateMachine.SetTransientPeek(true);
        _transientPeekTimer.Start();

        UpdateTargetAndAnimate();
        UpdateChromeForState(_stateMachine.CurrentState);
        SyncMediaTimers();
    }

    private void ShowDownloadPeekHud(CompletedDownloadInfo download)
    {
        if (!_settings.EnableDownloadsWatcher ||
            _stateMachine.CurrentState is VisorVisualState.Expanded or VisorVisualState.Hidden)
        {
            return;
        }

        _activeHudKind = VisorHudKind.DownloadPeek;
        _activeHudActionUrl = null;
        _activeDownloadPeek = download;

        DownloadPeekFileNameText.Text = download.FileName;
        DownloadPeekMetaText.Text = $"Downloaded · {LocalFileShelfStore.FormatFileSize(download.SizeBytes)}";
        DownloadAddToShelfButton.Content = "Add to Shelf";
        DownloadAddToShelfButton.IsEnabled = true;
        DownloadCopyButton.Content = "Copy";
        DownloadCopyButton.IsEnabled = true;
        DownloadOpenButton.IsEnabled = true;

        ImageSource? icon = ShellThumbnailService.LoadThumbnailOrIcon(download.FilePath);
        DownloadPeekIconImage.Source = icon;
        DownloadPeekIconFallback.Visibility = icon is null ? Visibility.Visible : Visibility.Collapsed;

        _transientPeekTimer.Stop();
        _transientPeekTimer.Interval = TimeSpan.FromMilliseconds(4200);
        _stateMachine.SetTransientPeek(true);
        _transientPeekTimer.Start();

        UpdateTargetAndAnimate();
        UpdateChromeForState(_stateMachine.CurrentState);
        SyncMediaTimers();
    }

    private async void DownloadAddToShelfButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        CompletedDownloadInfo? download = _activeDownloadPeek;
        if (download is null || !File.Exists(download.FilePath))
        {
            DismissActiveHudPeek();
            return;
        }

        if (_isUpdateLocked)
        {
            DismissActiveHudPeek();
            return;
        }

        DownloadAddToShelfButton.IsEnabled = false;
        DownloadAddToShelfButton.Content = "Adding…";

        Interlocked.Increment(ref _activeShelfStagingCount);
        try
        {
            await _shelfStore.StageFileAsync(download.FilePath);
            await RefreshShelfAsync();

            DownloadAddToShelfButton.Content = "✓ Shelved";
            DownloadPeekMetaText.Text = "Added to File Shelf";
            ScheduleQuickHudDismiss(900);
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Downloads.AddToShelf", ex);
            DownloadPeekMetaText.Text = "Could not add file";
            ScheduleQuickHudDismiss(1400);
        }
        finally
        {
            Interlocked.Decrement(ref _activeShelfStagingCount);
        }
    }

    private void DownloadCopyButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        CompletedDownloadInfo? download = _activeDownloadPeek;
        if (download is null || !File.Exists(download.FilePath))
        {
            DismissActiveHudPeek();
            return;
        }

        try
        {
            var files = new StringCollection { download.FilePath };
            System.Windows.Clipboard.SetFileDropList(files);
            DownloadCopyButton.Content = "✓ Copied";
            DownloadCopyButton.IsEnabled = false;
            DownloadPeekMetaText.Text = "Copied file — press Ctrl+V to paste";
            ScheduleQuickHudDismiss(900);
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Downloads.Copy", ex);
            DownloadPeekMetaText.Text = "Could not copy file";
            ScheduleQuickHudDismiss(1400);
        }
    }

    private void DownloadOpenButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        CompletedDownloadInfo? download = _activeDownloadPeek;
        DismissActiveHudPeek();

        if (download is null || !File.Exists(download.FilePath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = download.FilePath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Downloads.Open", ex);
        }
    }

    private void ScheduleQuickHudDismiss(int delayMs)
    {
        _transientPeekTimer.Stop();
        _transientPeekTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _transientPeekTimer.Start();
    }

    private void DismissActiveHudPeek()
    {
        _transientPeekTimer.Stop();
        _activeHudKind = VisorHudKind.None;
        _activeHudActionUrl = null;
        _activeDownloadPeek = null;
        _stateMachine.SetTransientPeek(false);
        UpdateTargetAndAnimate();
        UpdateChromeForState(_stateMachine.CurrentState);
        SyncMediaTimers();
    }

    private void PopulateOutputDeviceList(IReadOnlyList<AudioOutputDeviceInfo> devices)
    {
        PopulateAudioDeviceList(
            devices.Select(d => (d.Id, d.Name, d.IsDefault)).ToList(),
            emptyMessage: "No active audio output devices detected.",
            accentHex: "#38BDF8",
            onSelect: targetId => _audioService?.SetDefaultOutputDevice(targetId));
    }

    private void PopulateInputDeviceList(IReadOnlyList<AudioInputDeviceInfo> devices)
    {
        PopulateAudioDeviceList(
            devices.Select(d => (d.Id, d.Name, d.IsDefault)).ToList(),
            emptyMessage: "No active microphone / input devices detected.",
            accentHex: "#F97316",
            onSelect: targetId => _audioService?.SetDefaultInputDevice(targetId));
    }

    private void PopulateAudioDeviceList(
        IReadOnlyList<(string Id, string Name, bool IsDefault)> devices,
        string emptyMessage,
        string accentHex,
        Action<string> onSelect)
    {
        OutputDeviceListPanel.Children.Clear();

        if (devices.Count == 0)
        {
            OutputDeviceListPanel.Children.Add(new TextBlock
            {
                Text = emptyMessage,
                Foreground = (Brush)FindResource("VisorTextMutedBrush"),
                FontSize = 11.5,
                Margin = new Thickness(4, 6, 4, 6)
            });
            return;
        }

        Brush accent = ParseBrush(accentHex, "#38BDF8");
        foreach (var device in devices)
        {
            var btn = new Button
            {
                Style = (Style)FindResource("VisorTabButtonStyle"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 3),
                Padding = new Thickness(10, 6, 10, 6),
                Background = device.IsDefault ? ParseSoftBrush(accentHex, 0x22) : System.Windows.Media.Brushes.Transparent,
                Foreground = device.IsDefault ? accent : (Brush)FindResource("VisorTextSecondaryBrush")
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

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

            if (_settings.EnableBluetoothBattery &&
                BluetoothBatteryEvaluator.TryMatchAudioEndpoint(device.Name, _bluetoothBatteries, out var btReading))
            {
                BluetoothBatteryBadge badge = BluetoothBatteryEvaluator.FormatBadge(btReading.BatteryPercent);
                var batteryPill = new Border
                {
                    Background = ParseSoftBrush(badge.AccentHex, 0x26),
                    BorderBrush = ParseSoftBrush(badge.AccentHex, 0x66),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(6, 1.5, 6, 1.5),
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = $"{btReading.DeviceName} battery: {badge.Percent}%",
                    Child = new TextBlock
                    {
                        Text = badge.Text,
                        FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI Symbol, Segoe UI"),
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ParseBrush(badge.AccentHex, "#34D399")
                    }
                };
                Grid.SetColumn(batteryPill, 2);
                row.Children.Add(batteryPill);
            }

            btn.Content = row;

            string targetId = device.Id;
            btn.Click += (_, _) =>
            {
                onSelect(targetId);
                CloseAudioDeviceOverlay();
                RefreshAudioUi();
            };

            OutputDeviceListPanel.Children.Add(btn);
        }
    }

    private void OpenAudioDeviceOverlay(AudioDeviceOverlayMode mode)
    {
        if (_audioService is null || mode == AudioDeviceOverlayMode.None)
        {
            return;
        }

        _audioOverlayMode = mode;
        CloseQuickLaunchPickerOverlay();
        UpdateAudioOverlayTabStyles();
        _bluetoothBatteryService?.RequestRefreshIfStale();

        if (mode == AudioDeviceOverlayMode.Input)
        {
            PopulateInputDeviceList(_audioService.GetInputDevices());
        }
        else
        {
            PopulateOutputDeviceList(_audioService.GetOutputDevices());
        }

        OutputDeviceOverlay.Visibility = Visibility.Visible;
    }

    private void CloseAudioDeviceOverlay()
    {
        _audioOverlayMode = AudioDeviceOverlayMode.None;
        OutputDeviceOverlay.Visibility = Visibility.Collapsed;
    }

    private void UpdateAudioOverlayTabStyles()
    {
        bool isOutput = _audioOverlayMode == AudioDeviceOverlayMode.Output;
        Brush outputAccent = ParseBrush("#38BDF8", "#38BDF8");
        Brush inputAccent = ParseBrush("#F97316", "#F97316");
        Brush inactiveBg = ParseSoftBrush("#FFFFFF", 0x10);
        Brush inactiveFg = (Brush)FindResource("VisorTextSecondaryBrush");

        AudioOverlayOutputTab.Background = isOutput ? ParseSoftBrush("#38BDF8", 0x2E) : inactiveBg;
        AudioOverlayOutputTab.Foreground = isOutput ? outputAccent : inactiveFg;
        AudioOverlayOutputTab.FontWeight = isOutput ? FontWeights.SemiBold : FontWeights.Normal;

        AudioOverlayInputTab.Background = !isOutput ? ParseSoftBrush("#F97316", 0x2E) : inactiveBg;
        AudioOverlayInputTab.Foreground = !isOutput ? inputAccent : inactiveFg;
        AudioOverlayInputTab.FontWeight = !isOutput ? FontWeights.SemiBold : FontWeights.Normal;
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
            // Allow activation when interacting with Omnisearch, the Quick Launch pin picker,
            // the Clipboard search box, or clicking directly inside the Notes scratchpad editor
            bool allowQuickLaunchInput = _activeTabIndex == 0 && IsQuickLaunchPickerOpen &&
                (IsCursorOverElement(QuickLaunchSearchBox) ||
                 IsCursorOverElement(QuickLaunchUrlBox) ||
                 IsCursorOverElement(QuickLaunchTitleBox));
            bool allowScratchpadInput = _activeTabIndex == 4 && IsCursorOverElement(ScratchpadTextBox);

            if (_stateMachine.IsPinnedExpanded &&
                (_isOmnisearchMode ||
                 allowQuickLaunchInput ||
                 allowScratchpadInput ||
                 (_activeTabIndex == 2 && IsCursorOverElement(ClipboardSearchBox))))
            {
                if (allowScratchpadInput && _hwnd != 0)
                {
                    _scratchpadInputActivated = true;
                    NativeMethods.SetVisorNoActivate(_hwnd, noActivate: false);
                }
                else if (!_isOmnisearchMode && !allowQuickLaunchInput)
                {
                    CaptureExternalForegroundWindow();
                }

                handled = true;
                return (nint)NativeMethods.MaActivate;
            }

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
        if (!_stateMachine.IsPinnedExpanded)
        {
            _lastInsideHoverZoneUtc = DateTimeOffset.UtcNow;
            _stateMachine.SetHovered(true);
            if (!_hoverMonitorTimer.IsEnabled)
            {
                _hoverMonitorTimer.Start();
            }
        }
    }

    private void PillSurface_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_stateMachine.IsPinnedExpanded &&
            _stateMachine.CurrentState == VisorVisualState.Peek &&
            !_hoverMonitorTimer.IsEnabled)
        {
            _hoverMonitorTimer.Start();
        }
    }

    private void OnHoverMonitorTick(object? sender, EventArgs e)
    {
        if (_stateMachine.IsPinnedExpanded || _stateMachine.CurrentState != VisorVisualState.Peek)
        {
            _hoverMonitorTimer.Stop();
            return;
        }

        if (IsCursorInsideHoverKeepAliveZone())
        {
            _lastInsideHoverZoneUtc = DateTimeOffset.UtcNow;
            return;
        }

        if ((DateTimeOffset.UtcNow - _lastInsideHoverZoneUtc).TotalMilliseconds >= 260)
        {
            _hoverMonitorTimer.Stop();
            _stateMachine.SetHovered(false);
        }
    }

    private bool IsCursorInsideHoverKeepAliveZone()
    {
        if (_hwnd == 0 ||
            !NativeMethods.GetCursorPos(out var cursorPx) ||
            !NativeMethods.GetWindowRect(_hwnd, out var winRect))
        {
            return false;
        }

        double dipX = (cursorPx.X - winRect.Left) / _dpiScaleX;
        double dipY = (cursorPx.Y - winRect.Top) / _dpiScaleY;

        VisorRect keepAlive = VisorLayoutCalculator.ComputeHoverKeepAliveRect(
            _currentFrame,
            _stateMachine.CurrentState,
            _settings.Style,
            compactWidthOverride: GetEffectiveCompactWidth());

        return keepAlive.Contains(dipX, dipY);
    }

    private void PillSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Keep interactive Download / Timer Complete peeks from accidentally expanding the visor on stray clicks
        if (_activeHudKind is VisorHudKind.DownloadPeek or VisorHudKind.TimerComplete)
        {
            e.Handled = true;
            return;
        }

        if (!_stateMachine.IsPinnedExpanded)
        {
            _hoverMonitorTimer.Stop();
            _transientPeekTimer.Stop();
            _activeHudKind = VisorHudKind.None;
            _activeDownloadPeek = null;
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

        // When expanded and viewing scrollable lists or editors, let them handle the wheel
        if (_stateMachine.IsPinnedExpanded &&
            (OutputDeviceOverlay.Visibility == Visibility.Visible ||
             IsQuickLaunchPickerOpen ||
             (_isBluetoothBatteryMode && BluetoothBatteryScroller.IsMouseOver) ||
             (_isOmnisearchMode && OmnisearchResultsScroller.IsMouseOver) ||
             (_activeTabIndex == 1 && ShelfItemsScroller.IsMouseOver) ||
             (_activeTabIndex == 2 && ClipboardItemsScroller.IsMouseOver) ||
             (_activeTabIndex == 3 && CalendarItemsScroller.IsMouseOver) ||
             (_activeTabIndex == 4 && ScratchpadTextBox.IsMouseOver)))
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
        if (OutputDeviceOverlay.Visibility == Visibility.Visible && _audioOverlayMode == AudioDeviceOverlayMode.Output)
        {
            CloseAudioDeviceOverlay();
            return;
        }

        OpenAudioDeviceOverlay(AudioDeviceOverlayMode.Output);
    }

    private void InputDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        if (OutputDeviceOverlay.Visibility == Visibility.Visible && _audioOverlayMode == AudioDeviceOverlayMode.Input)
        {
            CloseAudioDeviceOverlay();
            return;
        }

        OpenAudioDeviceOverlay(AudioDeviceOverlayMode.Input);
    }

    private void AudioOverlayOutputTab_Click(object sender, RoutedEventArgs e) =>
        OpenAudioDeviceOverlay(AudioDeviceOverlayMode.Output);

    private void AudioOverlayInputTab_Click(object sender, RoutedEventArgs e) =>
        OpenAudioDeviceOverlay(AudioDeviceOverlayMode.Input);

    private void CloseOutputOverlayButton_Click(object sender, RoutedEventArgs e)
    {
        CloseAudioDeviceOverlay();
    }

    // -------------------------------------------------------------------------
    // Stage 4: Temporary File Shelf (Drag-in, Stage, Quick Actions, Native Drag-out)
    // -------------------------------------------------------------------------

    private void PillSurface_PreviewDragEnter(object sender, DragEventArgs e)
    {
        if (!_settings.EnableFileShelf || _isDraggingOut || _isUpdateLocked)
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
        _hoverMonitorTimer.Stop();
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
        if (!_settings.EnableFileShelf || _isDraggingOut || _isUpdateLocked)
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

        Interlocked.Increment(ref _activeShelfStagingCount);
        try
        {
            foreach (string path in paths)
            {
                if (_isUpdateLocked)
                {
                    break;
                }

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
        }
        finally
        {
            Interlocked.Decrement(ref _activeShelfStagingCount);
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

        if (Dispatcher.CheckAccess())
        {
            RenderShelfUi();
        }
        else
        {
            await Dispatcher.InvokeAsync(RenderShelfUi);
        }
    }

    private async Task PruneShelfIfConfiguredAsync()
    {
        if (_settings.ShelfRetentionHours <= 0)
        {
            return;
        }

        try
        {
            int removed = await _shelfStore.PruneExpiredAsync(TimeSpan.FromHours(_settings.ShelfRetentionHours));
            if (removed > 0)
            {
                await RefreshShelfAsync();
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("FileShelf.Prune", ex);
        }
    }

    private void RenderShelfUi()
    {
        ShelfItemsPanel.Children.Clear();
        ShelfRetentionText.Text = _settings.ShelfRetentionHours <= 0
            ? "Auto: Off"
            : $"Auto: {LocalFileShelfStore.FormatRetentionLabel(_settings.ShelfRetentionHours)}";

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

    // -------------------------------------------------------------------------
    // Stage 5: Clipboard History (SQLite, Search, Pin, Preview, Re-Copy/Paste)
    // -------------------------------------------------------------------------

    private bool IsCursorOverElement(FrameworkElement element)
    {
        if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
        {
            return false;
        }

        if (!NativeMethods.GetCursorPos(out var pt))
        {
            return false;
        }

        try
        {
            Point topLeft = element.PointToScreen(new Point(0, 0));
            Point bottomRight = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
            return pt.X >= topLeft.X && pt.X <= bottomRight.X &&
                   pt.Y >= topLeft.Y && pt.Y <= bottomRight.Y;
        }
        catch
        {
            return false;
        }
    }

    private async Task RefreshClipboardAsync()
    {
        try
        {
            string query = Dispatcher.CheckAccess()
                ? ClipboardSearchBox.Text
                : await Dispatcher.InvokeAsync(() => ClipboardSearchBox.Text);
            _clipboardEntries = await _clipboardStore.QueryAsync(query, limit: 80);
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Clipboard.Query", ex);
            _clipboardEntries = Array.Empty<ClipboardEntry>();
        }

        if (Dispatcher.CheckAccess())
        {
            RenderClipboardUi();
        }
        else
        {
            await Dispatcher.InvokeAsync(RenderClipboardUi);
        }
    }

    private void RenderClipboardUi()
    {
        ClipboardItemsPanel.Children.Clear();
        ClipboardPrivacyBadge.Visibility = _settings.PrivacyMode ? Visibility.Visible : Visibility.Collapsed;

        bool hasSearch = !string.IsNullOrWhiteSpace(ClipboardSearchBox.Text);
        ClipboardSearchPlaceholder.Visibility = hasSearch ? Visibility.Collapsed : Visibility.Visible;
        ClipboardSearchClearButton.Visibility = hasSearch ? Visibility.Visible : Visibility.Collapsed;

        if (_clipboardEntries.Count == 0)
        {
            ClipboardEmptyTitle.Text = hasSearch
                ? "No matching clipboard entries"
                : (_settings.EnableClipboardHistory ? "Clipboard history is empty" : "Clipboard history is paused");
            ClipboardEmptyState.Visibility = Visibility.Visible;
            ClipboardItemsScroller.Visibility = Visibility.Collapsed;
            ClipboardPreviewBar.Visibility = Visibility.Collapsed;
            return;
        }

        ClipboardEmptyState.Visibility = Visibility.Collapsed;
        ClipboardItemsScroller.Visibility = Visibility.Visible;

        foreach (var entry in _clipboardEntries)
        {
            ClipboardItemsPanel.Children.Add(BuildClipboardRow(entry));
        }

        ShowClipboardPreview(_clipboardEntries[0]);
    }

    private UIElement BuildClipboardRow(ClipboardEntry entry)
    {
        var rowBorder = new Border
        {
            Background = entry.IsPinned ? ParseSoftBrush("#38BDF8", 0x14) : ParseSoftBrush("#FFFFFF", 0x0A),
            BorderBrush = entry.IsPinned ? ParseSoftBrush("#38BDF8", 0x33) : ParseSoftBrush("#FFFFFF", 0x12),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 4, 5, 4),
            Margin = new Thickness(0, 0, 0, 4),
            Cursor = System.Windows.Input.Cursors.Hand
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // kind visual
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // preview + meta
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // actions

        UIElement visual = BuildClipboardKindVisual(entry);
        Grid.SetColumn(visual, 0);

        string displayPreview = _settings.PrivacyMode
            ? "•••••••••••• (Privacy Mode)"
            : (entry.TextPreview ?? entry.Kind.ToString());

        string age = FormatRelativeTime(entry.CapturedUtc);
        string metaParts = string.Join(" · ", new[]
        {
            entry.IsPinned ? "Pinned" : null,
            entry.SourceApp,
            entry.ExtraMeta,
            age
        }.Where(s => !string.IsNullOrWhiteSpace(s)));

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        textStack.Children.Add(new TextBlock
        {
            Text = displayPreview,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 11.2,
            FontWeight = entry.IsPinned ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = (Brush)FindResource("VisorTextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        textStack.Children.Add(new TextBlock
        {
            Text = metaParts,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 9.5,
            Foreground = (Brush)FindResource("VisorTextMutedBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(textStack, 1);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var pinBtn = MakeShelfActionButton(entry.IsPinned ? "★" : "☆", entry.IsPinned ? "Unpin" : "Pin", () => _ = TogglePinClipboardAsync(entry));
        if (entry.IsPinned)
        {
            pinBtn.Foreground = (Brush)FindResource("VisorAccentBrush");
        }

        actions.Children.Add(pinBtn);
        actions.Children.Add(MakeShelfActionButton("📋", "Copy to Clipboard", () => CopyClipboardEntry(entry)));
        actions.Children.Add(MakeShelfActionButton("⚡", "Paste into Active App", () => _ = PasteClipboardEntryAsync(entry)));
        actions.Children.Add(MakeShelfActionButton("✕", "Delete Entry", () => _ = DeleteClipboardEntryAsync(entry)));
        Grid.SetColumn(actions, 2);

        grid.Children.Add(visual);
        grid.Children.Add(textStack);
        grid.Children.Add(actions);
        rowBorder.Child = grid;

        rowBorder.MouseEnter += (_, _) =>
        {
            rowBorder.Background = ParseSoftBrush("#38BDF8", 0x1E);
            ShowClipboardPreview(entry);
        };
        rowBorder.MouseLeave += (_, _) =>
        {
            rowBorder.Background = entry.IsPinned ? ParseSoftBrush("#38BDF8", 0x14) : ParseSoftBrush("#FFFFFF", 0x0A);
        };

        rowBorder.PreviewMouseLeftButtonDown += (_, args) =>
        {
            if (IsClickInsideButton(args.OriginalSource as DependencyObject))
            {
                return;
            }

            if (args.ClickCount == 2)
            {
                _ = PasteClipboardEntryAsync(entry);
            }
            else
            {
                CopyClipboardEntry(entry);
            }

            args.Handled = true;
        };

        return rowBorder;
    }

    private UIElement BuildClipboardKindVisual(ClipboardEntry entry)
    {
        if (entry.Kind == ClipboardItemKind.Color)
        {
            string swatchHex = entry.ExtraMeta ?? entry.TextPreview ?? "#38BDF8";
            return new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(6),
                Background = _settings.PrivacyMode ? ParseBrush("#334155", "#334155") : ParseBrush(swatchHex, "#38BDF8"),
                BorderBrush = ParseSoftBrush("#FFFFFF", 0x55),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        if (entry.Kind == ClipboardItemKind.Image && !_settings.PrivacyMode && !string.IsNullOrWhiteSpace(entry.PayloadPath))
        {
            ImageSource? thumb = LoadClipboardThumbnailCached(entry.PayloadPath);
            if (thumb is not null)
            {
                return new Border
                {
                    Width = 26,
                    Height = 22,
                    CornerRadius = new CornerRadius(5),
                    ClipToBounds = true,
                    Background = ParseSoftBrush("#FFFFFF", 0x12),
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new Image { Source = thumb, Stretch = Stretch.UniformToFill }
                };
            }
        }

        string label = entry.Kind switch
        {
            ClipboardItemKind.Image => _settings.PrivacyMode ? "🔒" : "🖼",
            ClipboardItemKind.FileDrop => "📁",
            _ => "Aa"
        };

        return new Border
        {
            Width = 24,
            Height = 22,
            CornerRadius = new CornerRadius(6),
            Background = ParseSoftBrush("#FFFFFF", 0x12),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = label,
                FontSize = entry.Kind == ClipboardItemKind.Text ? 10 : 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("VisorTextSecondaryBrush"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    private ImageSource? LoadClipboardThumbnailCached(string path)
    {
        if (_clipboardThumbCache.TryGetValue(path, out ImageSource? cached))
        {
            return cached;
        }

        ImageSource? loaded = ShellThumbnailService.LoadThumbnailOrIcon(path);
        if (_clipboardThumbCache.Count > 60)
        {
            _clipboardThumbCache.Clear();
        }

        _clipboardThumbCache[path] = loaded;
        return loaded;
    }

    private void ShowClipboardPreview(ClipboardEntry entry)
    {
        ClipboardPreviewBar.Visibility = Visibility.Visible;
        ClipboardPreviewSwatch.Visibility = Visibility.Collapsed;
        ClipboardPreviewImageBorder.Visibility = Visibility.Collapsed;

        if (_settings.PrivacyMode)
        {
            ClipboardPreviewText.Text = "Privacy Mode active — hover preview masked";
            ClipboardPreviewMeta.Text = entry.Kind.ToString();
            return;
        }

        if (entry.Kind == ClipboardItemKind.Color)
        {
            string hex = entry.ExtraMeta ?? "#38BDF8";
            ClipboardPreviewSwatch.Background = ParseBrush(hex, "#38BDF8");
            ClipboardPreviewSwatch.Visibility = Visibility.Visible;
            ClipboardPreviewText.Text = $"{entry.FullText ?? entry.TextPreview}  →  {hex}";
            ClipboardPreviewMeta.Text = "Colour";
            return;
        }

        if (entry.Kind == ClipboardItemKind.Image && !string.IsNullOrWhiteSpace(entry.PayloadPath))
        {
            ImageSource? img = LoadClipboardThumbnailCached(entry.PayloadPath);
            if (img is not null)
            {
                ClipboardPreviewImage.Source = img;
                ClipboardPreviewImageBorder.Visibility = Visibility.Visible;
            }

            ClipboardPreviewText.Text = $"Screenshot / Image · {entry.ExtraMeta ?? "PNG"} · Click to copy or ⚡ to paste";
            ClipboardPreviewMeta.Text = FormatRelativeTime(entry.CapturedUtc);
            return;
        }

        string full = (entry.FullText ?? entry.TextPreview ?? string.Empty).Replace("\r\n", " ↵ ").Replace('\n', ' ');
        ClipboardPreviewText.Text = full.Length > 220 ? full[..219] + "…" : full;
        ClipboardPreviewMeta.Text = entry.ExtraMeta ?? entry.Kind.ToString();
    }

    private void CopyClipboardEntry(ClipboardEntry entry)
    {
        if (_clipboardService?.CopyEntryToClipboard(entry) == true)
        {
            ClipboardPreviewBar.Visibility = Visibility.Visible;
            ClipboardPreviewMeta.Text = "Copied ✓";
        }
    }

    private async Task PasteClipboardEntryAsync(ClipboardEntry entry)
    {
        if (_clipboardService?.CopyEntryToClipboard(entry) != true)
        {
            return;
        }

        nint targetHwnd = _lastExternalForegroundHwnd;
        Collapse();

        if (targetHwnd != nint.Zero && targetHwnd != _hwnd)
        {
            NativeMethods.SetForegroundWindow(targetHwnd);
        }

        await Task.Delay(70);
        NativeMethods.SendCtrlV();
    }

    private async Task TogglePinClipboardAsync(ClipboardEntry entry)
    {
        await _clipboardStore.SetPinnedAsync(entry.Id, !entry.IsPinned);
        await RefreshClipboardAsync();
    }

    private async Task DeleteClipboardEntryAsync(ClipboardEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.PayloadPath))
        {
            _clipboardThumbCache.Remove(entry.PayloadPath);
        }

        await _clipboardStore.DeleteAsync(entry.Id);
        await RefreshClipboardAsync();
    }

    private async void ClipboardClearButton_Click(object sender, RoutedEventArgs e)
    {
        _clipboardThumbCache.Clear();
        await _clipboardStore.ClearUnpinnedAsync();
        await RefreshClipboardAsync();
    }

    private void ClipboardSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _ = RefreshClipboardAsync();
    }

    private void ClipboardSearchClearButton_Click(object sender, RoutedEventArgs e)
    {
        ClipboardSearchBox.Text = string.Empty;
    }

    private static string FormatRelativeTime(DateTimeOffset utc)
    {
        TimeSpan age = DateTimeOffset.UtcNow - utc.ToUniversalTime();
        if (age.TotalSeconds < 60) return "just now";
        if (age.TotalMinutes < 60) return $"{(int)age.TotalMinutes}m ago";
        if (age.TotalHours < 24) return $"{(int)age.TotalHours}h ago";
        return $"{(int)age.TotalDays}d ago";
    }

    // -------------------------------------------------------------------------
    // Stage 6: Outlook Calendar Integration (Today / Next Meeting / 1-Click Join)
    // -------------------------------------------------------------------------

    private void OnCalendarUpdated()
    {
        RenderCalendarUi();
        UpdateChromeForState(_stateMachine.CurrentState);
    }

    private void ShowMeetingAlertHud(CalendarEvent meeting)
    {
        if (_stateMachine.CurrentState is VisorVisualState.Expanded or VisorVisualState.Hidden)
        {
            return;
        }

        _activeHudKind = VisorHudKind.MeetingAlert;
        _activeHudActionUrl = meeting.JoinUrl;
        _activeDownloadPeek = null;

        TimeSpan until = meeting.StartLocal - DateTimeOffset.Now;
        string countdown = CalendarScheduleEvaluator.FormatCountdownShort(until);

        HudGlyphText.Text = "📅";
        HudTitleText.Text = meeting.Subject;
        HudTitleText.MaxWidth = 165;
        HudBarTrack.Visibility = Visibility.Collapsed;
        HudValueText.Visibility = Visibility.Visible;
        HudValueText.Text = until <= TimeSpan.Zero ? "Now" : $"in {countdown}";

        if (meeting.JoinUrl is not null)
        {
            var (label, accentHex) = CalendarScheduleEvaluator.GetPlatformDisplay(meeting.Platform);
            HudActionButton.Content = $"Join {label}";
            HudActionButton.Background = ParseSoftBrush(accentHex, 0x38);
            HudActionButton.Foreground = ParseBrush(accentHex, "#38BDF8");
            HudActionButton.Visibility = Visibility.Visible;
        }
        else
        {
            HudActionButton.Visibility = Visibility.Collapsed;
        }

        _transientPeekTimer.Stop();
        _transientPeekTimer.Interval = TimeSpan.FromMilliseconds(5000);
        _stateMachine.SetTransientPeek(true);
        _transientPeekTimer.Start();

        UpdateTargetAndAnimate();
        UpdateChromeForState(_stateMachine.CurrentState);
        SyncMediaTimers();
    }

    private void HudActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeHudActionUrl is not null)
        {
            OpenMeetingUrl(_activeHudActionUrl);
        }

        _transientPeekTimer.Stop();
        _activeHudKind = VisorHudKind.None;
        _activeHudActionUrl = null;
        _stateMachine.SetTransientPeek(false);
        UpdateChromeForState(_stateMachine.CurrentState);
        e.Handled = true;
    }

    private void CalendarRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_calendarService is not null)
        {
            CalendarProviderBadgeText.Text = "Refreshing…";
            _ = _calendarService.RefreshNowAsync();
        }
    }

    private void RenderCalendarUi()
    {
        CalendarDateHeaderText.Text = DateTime.Now.ToString("ddd, dd MMM");
        CalendarItemsPanel.Children.Clear();

        if (_calendarService is null)
        {
            return;
        }

        bool available = _calendarService.IsProviderAvailable;
        string providerLabel = _calendarService.ActiveProviderLabel;

        CalendarProviderBadgeText.Text = providerLabel;
        if (available)
        {
            CalendarProviderBadge.Background = ParseSoftBrush("#22C55E", 0x24);
            CalendarProviderBadgeText.Foreground = ParseBrush("#22C55E", "#22C55E");
        }
        else
        {
            CalendarProviderBadge.Background = ParseSoftBrush("#F59E0B", 0x24);
            CalendarProviderBadgeText.Foreground = ParseBrush("#FBBF24", "#FBBF24");
        }

        var events = _calendarService.TodayEvents;
        DateTimeOffset now = DateTimeOffset.Now;
        int upcomingCount = events.Count(e => e.IsAllDay || e.EndLocal > now);
        TabCalendar.Content = upcomingCount > 0 ? $"Calendar ({upcomingCount})" : "Calendar";

        if (events.Count == 0)
        {
            CalendarItemsScroller.Visibility = Visibility.Collapsed;
            CalendarEmptyState.Visibility = Visibility.Visible;

            if (!_settings.EnableCalendar || _settings.CalendarProvider == CalendarProviderMode.Disabled)
            {
                CalendarEmptyTitle.Text = "Calendar is turned off";
                CalendarEmptySubtitle.Text = "Enable Calendar Integration from the system tray menu.";
            }
            else if (!available)
            {
                CalendarEmptyTitle.Text = _calendarService.StatusMessage;
                CalendarEmptySubtitle.Text = "Open Classic Outlook desktop to load today's schedule locally (zero network calls), or configure a local .ics file in settings.json.";
            }
            else
            {
                CalendarEmptyTitle.Text = "All clear for today";
                CalendarEmptySubtitle.Text = "No meetings scheduled on your calendar for the rest of today.";
            }

            return;
        }

        CalendarEmptyState.Visibility = Visibility.Collapsed;
        CalendarItemsScroller.Visibility = Visibility.Visible;

        var ongoing = _calendarService.Summary.OngoingEvent;
        var next = _calendarService.Summary.NextUpcomingEvent;

        // Show ongoing & upcoming first, then earlier completed events dimmed below
        var ordered = events
            .OrderBy(e => (!e.IsAllDay && e.EndLocal <= now) ? 1 : 0)
            .ThenBy(e => e.IsAllDay ? 0 : 1)
            .ThenBy(e => e.StartLocal)
            .ToList();

        foreach (var ev in ordered)
        {
            bool isOngoing = ongoing is not null && ev.Id == ongoing.Id && ev.StartLocal == ongoing.StartLocal;
            bool isNext = !isOngoing && next is not null && ev.Id == next.Id && ev.StartLocal == next.StartLocal;
            bool isPast = !ev.IsAllDay && ev.EndLocal <= now;

            CalendarItemsPanel.Children.Add(BuildCalendarEventRow(ev, now, isOngoing, isNext, isPast));
        }
    }

    private UIElement BuildCalendarEventRow(
        CalendarEvent ev,
        DateTimeOffset now,
        bool isOngoing,
        bool isNext,
        bool isPast)
    {
        Brush rowBg = isOngoing
            ? ParseSoftBrush("#22C55E", 0x1A)
            : isNext
                ? ParseSoftBrush("#38BDF8", 0x16)
                : ParseSoftBrush("#FFFFFF", 0x0A);

        Brush rowBorder = isOngoing
            ? ParseSoftBrush("#22C55E", 0x55)
            : isNext
                ? ParseSoftBrush("#38BDF8", 0x44)
                : ParseSoftBrush("#FFFFFF", 0x12);

        var card = new Border
        {
            Background = rowBg,
            BorderBrush = rowBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(9, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 5),
            Opacity = isPast ? 0.45 : 1.0
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var timeStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        timeStack.Children.Add(new TextBlock
        {
            Text = CalendarScheduleEvaluator.FormatEventTimeRange(ev),
            FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI"),
            FontSize = 10,
            FontWeight = isOngoing || isNext ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = isOngoing
                ? ParseBrush("#22C55E", "#22C55E")
                : isNext
                    ? (Brush)FindResource("VisorAccentBrush")
                    : (Brush)FindResource("VisorTextSecondaryBrush")
        });

        if (isOngoing)
        {
            timeStack.Children.Add(new TextBlock
            {
                Text = "● Live now",
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ParseBrush("#22C55E", "#22C55E")
            });
        }
        else if (isNext)
        {
            timeStack.Children.Add(new TextBlock
            {
                Text = $"in {CalendarScheduleEvaluator.FormatCountdownShort(ev.StartLocal - now)}",
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("VisorAccentBrush")
            });
        }

        Grid.SetColumn(timeStack, 0);

        var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        infoStack.Children.Add(new TextBlock
        {
            Text = ev.Subject,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("VisorTextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        string subLine = !string.IsNullOrWhiteSpace(ev.Location)
            ? ev.Location
            : (ev.Platform != MeetingPlatform.None ? CalendarScheduleEvaluator.GetPlatformDisplay(ev.Platform).Label : "Outlook Calendar");

        infoStack.Children.Add(new TextBlock
        {
            Text = subLine,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 10,
            Foreground = (Brush)FindResource("VisorTextMutedBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(infoStack, 1);

        if (ev.JoinUrl is not null)
        {
            var (platformLabel, accentHex) = CalendarScheduleEvaluator.GetPlatformDisplay(ev.Platform);
            var joinBtn = new Button
            {
                Content = $"Join {platformLabel}",
                Style = (Style)FindResource("VisorPillChipButtonStyle"),
                Background = ParseSoftBrush(accentHex, 0x33),
                Foreground = ParseBrush(accentHex, "#38BDF8"),
                Padding = new Thickness(9, 4, 9, 4),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = ev.JoinUrl.AbsoluteUri
            };
            Uri targetUri = ev.JoinUrl;
            joinBtn.Click += (_, e) =>
            {
                e.Handled = true;
                OpenMeetingUrl(targetUri);
            };
            Grid.SetColumn(joinBtn, 2);
            grid.Children.Add(joinBtn);
        }

        grid.Children.Add(timeStack);
        grid.Children.Add(infoStack);
        card.Child = grid;
        return card;
    }

    private static void OpenMeetingUrl(Uri url)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url.AbsoluteUri,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Calendar.Join", ex);
        }
    }

    private void TabButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out int index))
        {
            SelectTab(index);
        }
    }

    // -------------------------------------------------------------------------
    // Stage 8C: Visor Omnisearch & Quick Actions Command Bar
    // -------------------------------------------------------------------------

    private void SetOmnisearchMode(bool active)
    {
        bool changed = _isOmnisearchMode != active;
        _isOmnisearchMode = active;

        if (active && _isBluetoothBatteryMode)
        {
            _isBluetoothBatteryMode = false;
            BluetoothBatteryOverlayPanel.Visibility = Visibility.Collapsed;
        }

        if (_hwnd != 0)
        {
            // Temporarily allow keyboard focus ONLY while Omnisearch is active; restore WS_EX_NOACTIVATE immediately on exit
            NativeMethods.SetVisorNoActivate(_hwnd, noActivate: !active);
        }

        ModuleTabBarBorder.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        ModuleTabContentGrid.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        OmnisearchOverlayPanel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        ActiveTimerBanner.Visibility = !active && _timerManager.HasAnyTimers ? Visibility.Visible : Visibility.Collapsed;

        if (changed)
        {
            UpdateChromeForState(_stateMachine.CurrentState);
        }
    }

    private void FocusOmnisearchInput()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!_isOmnisearchMode || !_stateMachine.IsPinnedExpanded)
            {
                return;
            }

            if (_hwnd != 0)
            {
                NativeMethods.SetVisorNoActivate(_hwnd, noActivate: false);
                NativeMethods.SetForegroundWindow(_hwnd);
            }

            Activate();
            OmnisearchBox.Focus();
            Keyboard.Focus(OmnisearchBox);
            OmnisearchBox.CaretIndex = OmnisearchBox.Text.Length;
        });
    }

    private async Task EnsureAppsIndexedAndRefreshAsync(bool forceRefresh = false)
    {
        await _appIndexer.EnsureIndexedAsync(forceRefresh);
        if (_isOmnisearchMode)
        {
            await Dispatcher.InvokeAsync(RefreshOmnisearchResults);
        }
    }

    private void OmnisearchHeaderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isOmnisearchMode)
        {
            SetOmnisearchMode(false);
            return;
        }

        OpenOmnisearch();
    }

    private void OmnisearchBackToTabsButton_Click(object sender, RoutedEventArgs e)
    {
        SetOmnisearchMode(false);
    }

    private void OmnisearchClearButton_Click(object sender, RoutedEventArgs e)
    {
        OmnisearchBox.Text = string.Empty;
        OmnisearchBox.Focus();
    }

    private void OmnisearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool hasText = !string.IsNullOrEmpty(OmnisearchBox.Text);
        OmnisearchPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        OmnisearchClearButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        _omnisearchSelectedIndex = 0;
        RefreshOmnisearchResults();
    }

    private void OmnisearchBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Collapse();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down)
        {
            if (_omnisearchResults.Count > 0)
            {
                _omnisearchSelectedIndex = (_omnisearchSelectedIndex + 1) % _omnisearchResults.Count;
                RenderOmnisearchResults();
            }

            e.Handled = true;
            return;
        }

        if (e.Key == Key.Up)
        {
            if (_omnisearchResults.Count > 0)
            {
                _omnisearchSelectedIndex = (_omnisearchSelectedIndex - 1 + _omnisearchResults.Count) % _omnisearchResults.Count;
                RenderOmnisearchResults();
            }

            e.Handled = true;
            return;
        }

        if (e.Key == Key.Tab)
        {
            if (_omnisearchResults.Count > 0 && _omnisearchSelectedIndex < _omnisearchResults.Count)
            {
                OmnisearchResult selected = _omnisearchResults[_omnisearchSelectedIndex];
                if (selected.ActionType == OmnisearchActionType.FillQueryPrefix)
                {
                    OmnisearchBox.Text = selected.Payload;
                    OmnisearchBox.CaretIndex = OmnisearchBox.Text.Length;
                    e.Handled = true;
                }
            }

            return;
        }

        if (e.Key == Key.Enter)
        {
            if (_omnisearchResults.Count > 0 && _omnisearchSelectedIndex < _omnisearchResults.Count)
            {
                ExecuteOmnisearchResult(_omnisearchResults[_omnisearchSelectedIndex]);
            }

            e.Handled = true;
        }
    }

    private void RefreshOmnisearchResults()
    {
        var ctx = new OmnisearchContext(
            RawQuery: OmnisearchBox.Text ?? string.Empty,
            SearchEngine: _settings.SearchEngine,
            Apps: _appIndexer.CachedApps,
            ClipboardEntries: _clipboardEntries,
            PrivacyMode: _settings.PrivacyMode,
            ActiveTimers: _timerManager.GetSnapshots(DateTimeOffset.UtcNow),
            EnableScratchpad: _settings.EnableScratchpad);

        _omnisearchResults = _omnisearchEngine.Search(ctx, maxResults: 8);
        if (_omnisearchSelectedIndex >= _omnisearchResults.Count)
        {
            _omnisearchSelectedIndex = 0;
        }

        RenderOmnisearchResults();
    }

    private void RenderOmnisearchResults()
    {
        OmnisearchResultsPanel.Children.Clear();

        if (_omnisearchResults.Count == 0)
        {
            OmnisearchResultsScroller.Visibility = Visibility.Collapsed;
            OmnisearchEmptyState.Visibility = Visibility.Visible;
            return;
        }

        OmnisearchEmptyState.Visibility = Visibility.Collapsed;
        OmnisearchResultsScroller.Visibility = Visibility.Visible;

        Brush selectedBg = ParseSoftBrush("#38BDF8", 0x28);
        Brush selectedBorder = ParseSoftBrush("#38BDF8", 0x55);
        Brush normalBg = System.Windows.Media.Brushes.Transparent;
        Brush textPrimary = (Brush)FindResource("VisorTextPrimaryBrush");
        Brush textMuted = (Brush)FindResource("VisorTextMutedBrush");
        Brush accentBrush = (Brush)FindResource("VisorAccentBrush");

        FrameworkElement? selectedElement = null;

        for (int i = 0; i < _omnisearchResults.Count; i++)
        {
            OmnisearchResult item = _omnisearchResults[i];
            bool isSelected = i == _omnisearchSelectedIndex;
            int capturedIndex = i;

            var rowBorder = new Border
            {
                Background = isSelected ? selectedBg : normalBg,
                BorderBrush = isSelected ? selectedBorder : System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 3),
                Cursor = System.Windows.Input.Cursors.Hand
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Left icon box (real Windows shell icon for .lnk apps, crisp white symbol otherwise)
            var iconBox = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(6),
                Background = ParseSoftBrush("#FFFFFF", 0x10),
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ClipToBounds = true
            };

            ImageSource? appIcon = GetCachedOmnisearchIcon(item.IconPath);
            if (appIcon is not null)
            {
                iconBox.Child = new Image
                {
                    Source = appIcon,
                    Width = 18,
                    Height = 18,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
            else
            {
                iconBox.Child = new TextBlock
                {
                    Text = item.Glyph,
                    FontFamily = new System.Windows.Media.FontFamily("Segoe UI Symbol, Segoe UI Emoji, Segoe UI"),
                    FontSize = 12,
                    Foreground = item.Kind == OmnisearchResultKind.Calculator
                        ? ParseBrush("#4ADE80", "#4ADE80")
                        : textPrimary,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }

            Grid.SetColumn(iconBox, 0);
            grid.Children.Add(iconBox);

            // Center title + subtitle
            var textStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            textStack.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 11.5,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Medium,
                Foreground = item.Kind == OmnisearchResultKind.Calculator
                    ? ParseBrush("#86EFAC", "#86EFAC")
                    : textPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            textStack.Children.Add(new TextBlock
            {
                Text = item.Subtitle,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 9.5,
                Foreground = textMuted,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(textStack, 1);
            grid.Children.Add(textStack);

            // Right category badge + Enter hint on selected row
            var rightStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var badge = new Border
            {
                Background = isSelected ? ParseSoftBrush("#38BDF8", 0x33) : ParseSoftBrush("#FFFFFF", 0x12),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                VerticalAlignment = VerticalAlignment.Center
            };
            badge.Child = new TextBlock
            {
                Text = item.BadgeText,
                FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI"),
                FontSize = 9,
                FontWeight = FontWeights.SemiBold,
                Foreground = isSelected ? accentBrush : textMuted
            };
            rightStack.Children.Add(badge);

            if (isSelected)
            {
                rightStack.Children.Add(new TextBlock
                {
                    Text = "↵",
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Foreground = accentBrush,
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            Grid.SetColumn(rightStack, 2);
            grid.Children.Add(rightStack);

            rowBorder.Child = grid;

            rowBorder.MouseEnter += (_, _) =>
            {
                if (_omnisearchSelectedIndex != capturedIndex)
                {
                    _omnisearchSelectedIndex = capturedIndex;
                    RenderOmnisearchResults();
                }
            };

            rowBorder.MouseLeftButtonDown += (_, args) =>
            {
                args.Handled = true;
                ExecuteOmnisearchResult(item);
            };

            OmnisearchResultsPanel.Children.Add(rowBorder);
            if (isSelected)
            {
                selectedElement = rowBorder;
            }
        }

        selectedElement?.BringIntoView();
    }

    private ImageSource? GetCachedOmnisearchIcon(string? iconPath)
    {
        if (string.IsNullOrWhiteSpace(iconPath))
        {
            return null;
        }

        if (_omnisearchIconCache.TryGetValue(iconPath, out ImageSource? cached))
        {
            return cached;
        }

        ImageSource? loaded = ShellThumbnailService.LoadThumbnailOrIcon(iconPath);
        if (_omnisearchIconCache.Count > 120)
        {
            _omnisearchIconCache.Clear();
        }

        _omnisearchIconCache[iconPath] = loaded;
        return loaded;
    }

    private void ExecuteOmnisearchResult(OmnisearchResult result)
    {
        switch (result.ActionType)
        {
            case OmnisearchActionType.FillQueryPrefix:
                OmnisearchBox.Text = result.Payload;
                OmnisearchBox.CaretIndex = OmnisearchBox.Text.Length;
                OmnisearchBox.Focus();
                return;

            case OmnisearchActionType.LaunchApp:
                Collapse();
                WindowsAppIndexerService.Launch(result.Payload, result.IsAppUserModelId);
                return;

            case OmnisearchActionType.OpenUrl:
                Collapse();
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = result.Payload,
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    CrashLogger.Log("Omnisearch.OpenUrl", ex);
                }
                return;

            case OmnisearchActionType.CopyText:
                try
                {
                    System.Windows.Clipboard.SetText(result.Payload);
                }
                catch (Exception ex)
                {
                    CrashLogger.Log("Omnisearch.CopyText", ex);
                }
                Collapse();
                return;

            case OmnisearchActionType.CopyClipboardEntry:
                ClipboardEntry? entry = _clipboardEntries.FirstOrDefault(e =>
                    string.Equals(e.Id, result.Payload, StringComparison.OrdinalIgnoreCase));
                if (entry is not null)
                {
                    _clipboardService?.CopyEntryToClipboard(entry);
                }
                Collapse();
                return;

            case OmnisearchActionType.RunSystemCommand:
                ExecuteOmnisearchSystemCommand(result.Payload);
                return;

            case OmnisearchActionType.StartTimer:
                StartTimerFromOmnisearchPayload(result.Payload);
                Collapse();
                return;

            case OmnisearchActionType.ToggleTimerPause:
                _timerManager.TogglePause(result.Payload, DateTimeOffset.UtcNow);
                SyncVisorTimerLoop();
                UpdateChromeForState(_stateMachine.CurrentState);
                RefreshOmnisearchResults();
                return;

            case OmnisearchActionType.CancelTimer:
                _timerManager.Cancel(result.Payload);
                SyncVisorTimerLoop();
                UpdateChromeForState(_stateMachine.CurrentState);
                RefreshOmnisearchResults();
                return;

            case OmnisearchActionType.CancelAllTimers:
                _timerManager.CancelAll();
                SyncVisorTimerLoop();
                UpdateChromeForState(_stateMachine.CurrentState);
                Collapse();
                return;

            case OmnisearchActionType.AppendNote:
                AppendQuickNoteFromOmnisearch(result.Payload);
                Collapse();
                return;
        }
    }

    // -------------------------------------------------------------------------
    // Stage 8D: Live Visor Timers & Countdowns
    // -------------------------------------------------------------------------

    private void StartTimerFromOmnisearchPayload(string payload)
    {
        if (_isUpdateLocked || string.IsNullOrWhiteSpace(payload))
        {
            return;
        }

        string[] parts = payload.Split('|', 2);
        if (!long.TryParse(parts[0], out long seconds) || seconds <= 0)
        {
            return;
        }

        string label = parts.Length > 1 ? parts[1] : "Timer";
        _timerManager.StartTimer(TimeSpan.FromSeconds(seconds), label, DateTimeOffset.UtcNow);
        SyncVisorTimerLoop();
        UpdateChromeForState(_stateMachine.CurrentState);
    }

    private void SyncVisorTimerLoop()
    {
        if (_timerManager.HasRunningTimers)
        {
            if (!_visorTimerTick.IsEnabled)
            {
                _visorTimerTick.Start();
            }
        }
        else if (_visorTimerTick.IsEnabled)
        {
            _visorTimerTick.Stop();
        }
    }

    private void OnVisorTimerTick(object? sender, EventArgs e)
    {
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        IReadOnlyList<VisorTimerSnapshot> completed = _timerManager.Tick(nowUtc);
        SyncVisorTimerLoop();

        if (completed.Count > 0)
        {
            ShowTimerCompletePeek(completed[0]);
            return;
        }

        UpdateTimerChromeUi(
            _stateMachine.CurrentState,
            _activeHudKind != VisorHudKind.None && !_stateMachine.IsPinnedExpanded && _stateMachine.CurrentState != VisorVisualState.Hidden,
            _settings.EnableNowPlaying && (_mediaService?.ActiveSession is not null) && !_stateMachine.IsPinnedExpanded);
    }

    private void UpdateTimerChromeUi(VisorVisualState state, bool showingHud, bool showingCompactMedia)
    {
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        IReadOnlyList<VisorTimerSnapshot> allTimers = _timerManager.GetSnapshots(nowUtc);
        VisorTimerSnapshot? primary = allTimers.Count > 0 ? allTimers[0] : null;

        // 1. Expanded Active Timer Banner
        if (primary is not null && state == VisorVisualState.Expanded && !_isOmnisearchMode)
        {
            ActiveTimerCountdownText.Text = VisorTimerManager.FormatCountdown(primary.Remaining);
            ActiveTimerLabelText.Text = allTimers.Count > 1
                ? $"{primary.Label} (+{allTimers.Count - 1})"
                : primary.Label;
            ActiveTimerPauseButton.Content = primary.IsPaused ? "▶" : "⏸";
            ActiveTimerBanner.Visibility = Visibility.Visible;
        }
        else
        {
            ActiveTimerBanner.Visibility = Visibility.Collapsed;
        }

        // 2. Compact / Peek Pill Countdown Chip
        bool showPillChip = primary is not null &&
                            !showingHud &&
                            state is VisorVisualState.Compact or VisorVisualState.Peek;

        if (!showPillChip || primary is null)
        {
            TimerPillChip.Visibility = Visibility.Collapsed;
            return;
        }

        string countdown = VisorTimerManager.FormatCountdown(primary.Remaining);
        bool urgent = !primary.IsPaused && primary.Remaining <= TimeSpan.FromSeconds(60);

        TimerPillChipText.Text = primary.IsPaused ? $"⏸ {countdown}" : $"⏱ {countdown}";
        TimerPillChip.Background = urgent
            ? ParseSoftBrush("#F59E0B", 0x28)
            : ParseSoftBrush("#38BDF8", 0x24);
        TimerPillChip.BorderBrush = urgent
            ? ParseSoftBrush("#F59E0B", 0x58)
            : ParseSoftBrush("#38BDF8", 0x48);
        TimerPillChipText.Foreground = urgent
            ? ParseBrush("#FBBF24", "#FBBF24")
            : (Brush)FindResource("VisorAccentBrush");
        TimerPillChip.Margin = showingCompactMedia ? new Thickness(0, 0, 6, 0) : new Thickness(0);
        TimerPillChip.ToolTip = primary.IsPaused
            ? $"{primary.Label} paused ({countdown} left)"
            : $"{primary.Label} · {countdown} remaining";
        TimerPillChip.Visibility = Visibility.Visible;

        // When idle without media or active privacy indicator, show the timer's label cleanly in the pill
        if (!showingCompactMedia &&
            !(_settings.EnableMediaPrivacyIndicators && _privacyActivity.IsAnyActive))
        {
            StatusBadge.Visibility = Visibility.Collapsed;
            if (state == VisorVisualState.Compact && !primary.IsDefaultLabel)
            {
                HeaderPrimaryText.Text = primary.Label;
            }
        }
    }

    private void ShowTimerCompletePeek(VisorTimerSnapshot completed)
    {
        _completedTimerPeek = completed;

        // Play subtle native Windows chime unless system audio is muted
        bool isMuted = _audioService?.GetMasterVolume().IsMuted ?? false;
        if (!isMuted)
        {
            try { System.Media.SystemSounds.Asterisk.Play(); } catch { /* ignore */ }
        }

        if (_stateMachine.CurrentState == VisorVisualState.Hidden)
        {
            UpdateChromeForState(_stateMachine.CurrentState);
            return;
        }

        if (_stateMachine.IsPinnedExpanded)
        {
            Collapse();
        }

        _activeHudKind = VisorHudKind.TimerComplete;
        _activeHudActionUrl = null;
        _activeDownloadPeek = null;

        TimerCompleteTitleText.Text = completed.IsDefaultLabel
            ? "Timer complete"
            : $"{completed.Label} complete";
        TimerCompleteSubtitleText.Text = $"{VisorTimerManager.FormatDurationShort(completed.OriginalDuration)} countdown finished";

        _transientPeekTimer.Stop();
        _transientPeekTimer.Interval = TimeSpan.FromMilliseconds(10000);
        _stateMachine.SetTransientPeek(true);
        _transientPeekTimer.Start();

        UpdateTargetAndAnimate();
        UpdateChromeForState(_stateMachine.CurrentState);
        SyncMediaTimers();
    }

    private void TimerAddFiveButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        string label = _completedTimerPeek?.Label ?? "Timer";
        _completedTimerPeek = null;
        _timerManager.StartTimer(TimeSpan.FromMinutes(5), label, DateTimeOffset.UtcNow);
        SyncVisorTimerLoop();
        DismissActiveHudPeek();
    }

    private void TimerDismissButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _completedTimerPeek = null;
        DismissActiveHudPeek();
    }

    private void ActiveTimerPauseButton_Click(object sender, RoutedEventArgs e)
    {
        VisorTimerSnapshot? primary = _timerManager.GetPrimaryTimer(DateTimeOffset.UtcNow);
        if (primary is not null)
        {
            _timerManager.TogglePause(primary.Id, DateTimeOffset.UtcNow);
            SyncVisorTimerLoop();
            UpdateChromeForState(_stateMachine.CurrentState);
        }
    }

    private void ActiveTimerPlusFiveButton_Click(object sender, RoutedEventArgs e)
    {
        VisorTimerSnapshot? primary = _timerManager.GetPrimaryTimer(DateTimeOffset.UtcNow);
        if (primary is not null)
        {
            _timerManager.AddTime(primary.Id, TimeSpan.FromMinutes(5), DateTimeOffset.UtcNow);
            SyncVisorTimerLoop();
            UpdateChromeForState(_stateMachine.CurrentState);
        }
    }

    private void ActiveTimerCancelButton_Click(object sender, RoutedEventArgs e)
    {
        VisorTimerSnapshot? primary = _timerManager.GetPrimaryTimer(DateTimeOffset.UtcNow);
        if (primary is not null)
        {
            _timerManager.Cancel(primary.Id);
            SyncVisorTimerLoop();
            UpdateChromeForState(_stateMachine.CurrentState);
        }
    }

    private void ExecuteOmnisearchSystemCommand(string commandKey)
    {
        switch (commandKey)
        {
            case "mute":
                _audioService?.ToggleMute(fromExpandedSlider: false);
                RefreshAudioUi();
                Collapse();
                break;

            case "lock":
                Collapse();
                try { NativeMethods.LockWorkStation(); } catch { /* ignore */ }
                break;

            case "settings":
                Collapse();
                OpenSettingsRequested?.Invoke();
                break;

            case "guide":
                Collapse();
                OpenUserGuideRequested?.Invoke();
                break;

            case "privacy":
                MutateSettingsRequested?.Invoke(s => s.PrivacyMode = !s.PrivacyMode);
                Collapse();
                break;

            case "shelf":
                ExitOmnisearchToTab(1);
                break;

            case "clipboard":
                ExitOmnisearchToTab(2);
                break;

            case "calendar":
                ExitOmnisearchToTab(3);
                break;

            case "notes":
                if (_settings.EnableScratchpad)
                {
                    ExitOmnisearchToTab(4);
                }
                break;

            case "media":
                ExitOmnisearchToTab(0);
                break;

            case "refresh-apps":
                OmnisearchBox.Text = string.Empty;
                _ = EnsureAppsIndexedAndRefreshAsync(forceRefresh: true);
                break;
        }
    }

    private void ExitOmnisearchToTab(int tabIndex)
    {
        SetOmnisearchMode(false);
        SelectTab(tabIndex);
    }

    private void SelectTab(int index)
    {
        if (index == 4 && !_settings.EnableScratchpad)
        {
            index = 0;
        }

        if (_activeTabIndex == 4 && index != 4)
        {
            DeactivateScratchpadInputFocus();
        }

        _activeTabIndex = index;
        CloseAudioDeviceOverlay();
        CloseQuickLaunchPickerOverlay();

        Button[] tabs = [TabNowPlaying, TabShelf, TabClipboard, TabCalendar, TabNotes];
        Brush activeBg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#2238BDF8"));
        Brush activeFg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#38BDF8"));
        Brush mutedFg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#94A3B8"));

        for (int i = 0; i < tabs.Length; i++)
        {
            bool selected = i == _activeTabIndex;
            tabs[i].Background = selected ? activeBg : System.Windows.Media.Brushes.Transparent;
            tabs[i].Foreground = selected ? activeFg : mutedFg;
        }

        NowPlayingCard.Visibility = _activeTabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        FileShelfCard.Visibility = _activeTabIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        ClipboardCard.Visibility = _activeTabIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        CalendarCard.Visibility = _activeTabIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        NotesCard.Visibility = _activeTabIndex == 4 ? Visibility.Visible : Visibility.Collapsed;

        if (_activeTabIndex == 0)
        {
            RefreshAudioUi();
            UpdateTimelineUi();
        }
        else if (_activeTabIndex == 1)
        {
            RenderShelfUi();
        }
        else if (_activeTabIndex == 2)
        {
            _ = RefreshClipboardAsync();
        }
        else if (_activeTabIndex == 3)
        {
            RenderCalendarUi();
        }
        else if (_activeTabIndex == 4)
        {
            EnsureScratchpadLoaded();
        }

        SyncMediaTimers();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        DisposeScratchpad();
        DisposeNotificationMonitor();
        StopAnimationLoop();
        StopUpdateRingAnimation();
        _hoverMonitorTimer.Stop();
        _transientPeekTimer.Stop();
        _dragLeaveTimer.Stop();
        _shelfPruneTimer.Stop();
        _waveformTimer.Stop();
        _timelineTimer.Stop();
        _visorTimerTick.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        _clipboardService?.Dispose();
        _clipboardService = null;

        _calendarService?.Dispose();
        _calendarService = null;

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

        _privacyMonitorService?.Dispose();
        _privacyMonitorService = null;

        _downloadsWatcherService?.Dispose();
        _downloadsWatcherService = null;

        _deviceMonitorService?.Dispose();
        _deviceMonitorService = null;

        _bluetoothBatteryService?.Dispose();
        _bluetoothBatteryService = null;

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
    }
}
