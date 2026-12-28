using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using VisorTray.Core.Settings;
using VisorTray.Core.Updates;
using VisorTray.Native;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;

namespace VisorTray.Views;

public partial class TrayFlyoutWindow : Window
{
    private readonly Func<VisorSettings> _getSettings;
    private readonly Func<bool> _isVisorHidden;
    private readonly Func<string> _getLiveStatus;
    private readonly Func<UpdateAvailability?> _getAvailableUpdate;
    private readonly Action<Action<VisorSettings>> _mutateSettings;
    private readonly Action _onToggleExpand;
    private readonly Action _onOpenClipboard;
    private readonly Action _onOpenOmnisearch;
    private readonly Action _onToggleVisorVisible;
    private readonly Action _onOpenSettings;
    private readonly Action _onOpenUserGuide;
    private readonly Action _onOpenDataFolder;
    private readonly Action<UpdateAvailability> _onDownloadUpdate;
    private readonly Action _onExit;

    private DateTimeOffset _lastDeactivatedUtc = DateTimeOffset.MinValue;

    public bool WasJustClosed => (DateTimeOffset.UtcNow - _lastDeactivatedUtc).TotalMilliseconds < 250;

    public TrayFlyoutWindow(
        Func<VisorSettings> getSettings,
        Func<bool> isVisorHidden,
        Func<string> getLiveStatus,
        Func<UpdateAvailability?> getAvailableUpdate,
        Action<Action<VisorSettings>> mutateSettings,
        Action onToggleExpand,
        Action onOpenClipboard,
        Action onOpenOmnisearch,
        Action onToggleVisorVisible,
        Action onOpenSettings,
        Action onOpenUserGuide,
        Action onOpenDataFolder,
        Action<UpdateAvailability> onDownloadUpdate,
        Action onExit)
    {
        _getSettings = getSettings;
        _isVisorHidden = isVisorHidden;
        _getLiveStatus = getLiveStatus;
        _getAvailableUpdate = getAvailableUpdate;
        _mutateSettings = mutateSettings;
        _onToggleExpand = onToggleExpand;
        _onOpenClipboard = onOpenClipboard;
        _onOpenOmnisearch = onOpenOmnisearch;
        _onToggleVisorVisible = onToggleVisorVisible;
        _onOpenSettings = onOpenSettings;
        _onOpenUserGuide = onOpenUserGuide;
        _onOpenDataFolder = onOpenDataFolder;
        _onDownloadUpdate = onDownloadUpdate;
        _onExit = onExit;

        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0)
        {
            nint ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle);
            ex |= NativeMethods.WsExToolWindow | NativeMethods.WsExTopMost;
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlExStyle, ex);
        }
    }

    public void ShowNearTray()
    {
        RefreshState();

        // Ensure layout calculates ActualHeight accurately before positioning
        Opacity = 0;
        Show();
        UpdateLayout();
        PositionAboveTray();
        Opacity = 1;
        Activate();
    }

    private void PositionAboveTray()
    {
        double scaleX = 1.0;
        double scaleY = 1.0;

        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            scaleX = source.CompositionTarget.TransformToDevice.M11;
            scaleY = source.CompositionTarget.TransformToDevice.M22;
        }

        var workArea = SystemParameters.WorkArea;
        double popupW = ActualWidth > 0 ? ActualWidth : Width;
        double popupH = ActualHeight > 0 ? ActualHeight : 300;

        double targetLeft = workArea.Right - popupW - 6;
        double targetTop = workArea.Bottom - popupH - 4;

        if (NativeMethods.GetCursorPos(out var cursorPx))
        {
            double cursorX = cursorPx.X / scaleX;
            double cursorY = cursorPx.Y / scaleY;

            // Center horizontally over the clicked tray icon while staying clamped inside the work area
            double centeredLeft = cursorX - (popupW / 2.0);
            targetLeft = Math.Clamp(centeredLeft, workArea.Left + 8, workArea.Right - popupW - 6);

            // If taskbar is at top, drop below it; otherwise sit cleanly above it
            if (cursorY < workArea.Top + 40)
            {
                targetTop = workArea.Top + 6;
            }
            else
            {
                targetTop = workArea.Bottom - popupH - 4;
            }
        }

        Left = targetLeft;
        Top = Math.Max(workArea.Top + 6, targetTop);
    }

    public void RefreshUpdateBanner()
    {
        if (!IsVisible)
        {
            return;
        }

        RefreshState();
        UpdateLayout();
        PositionAboveTray();
    }

    private void RefreshState()
    {
        var s = _getSettings();
        bool hidden = _isVisorHidden();

        StatusLineText.Text = _getLiveStatus();
        ToggleHotkeyHint.Text = s.ToggleHotkey;
        ClipboardHotkeyHint.Text = s.ClipboardHotkey;
        OmnisearchHotkeyHint.Text = s.OmnisearchHotkey;
        OpenOmnisearchButton.Visibility = s.EnableOmnisearch ? Visibility.Visible : Visibility.Collapsed;

        UpdateAvailability? update = _getAvailableUpdate();
        if (update is not null)
        {
            UpdateBannerTitle.Text = $"New release available ({update.LatestTag})";
            UpdateBannerButton.Visibility = Visibility.Visible;
        }
        else
        {
            UpdateBannerButton.Visibility = Visibility.Collapsed;
        }

        StyleToggleText.Text = s.Style == VisorStyle.FlushTopEdge ? "Style: Flush" : "Style: Capsule";
        IdleToggleText.Text = s.IdleMode == VisorIdleMode.CompactPill ? "Idle: Pill" : "Idle: Auto-Hide";

        PrivacyToggleText.Text = s.PrivacyMode ? "🔒 Privacy: On" : "Privacy: Off";
        PrivacyToggleButton.Background = s.PrivacyMode
            ? MakeBrush("#2CF59E0B")
            : MakeBrush("#14FFFFFF");
        PrivacyToggleButton.Foreground = s.PrivacyMode
            ? MakeBrush("#FFFBBF24")
            : (Brush)FindResource("VisorTextSecondaryBrush");

        HideVisorToggleText.Text = hidden ? "Visor: Hidden" : "Visor: Visible";
        HideVisorToggleButton.Background = hidden
            ? MakeBrush("#28EF4444")
            : MakeBrush("#2238BDF8");
        HideVisorToggleButton.Foreground = hidden
            ? MakeBrush("#FFF87171")
            : (Brush)FindResource("VisorAccentBrush");
    }

    private static Brush MakeBrush(string hex) =>
        new SolidColorBrush((Color)MediaColorConverter.ConvertFromString(hex));

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        _lastDeactivatedUtc = DateTimeOffset.UtcNow;
        if (IsVisible)
        {
            Hide();
        }
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
        }
    }

    private void SettingsCogButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        _onOpenSettings();
    }

    private void UserGuideButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        _onOpenUserGuide();
    }

    private void ExpandToggleButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        _onToggleExpand();
    }

    private void OpenClipboardButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        _onOpenClipboard();
    }

    private void OpenOmnisearchButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        _onOpenOmnisearch();
    }

    private void StyleToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _mutateSettings(s => s.Style = s.Style == VisorStyle.FlushTopEdge
            ? VisorStyle.FloatingCapsule
            : VisorStyle.FlushTopEdge);
        RefreshState();
    }

    private void IdleToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _mutateSettings(s => s.IdleMode = s.IdleMode == VisorIdleMode.CompactPill
            ? VisorIdleMode.AutoHideEdgeStrip
            : VisorIdleMode.CompactPill);
        RefreshState();
    }

    private void PrivacyToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _mutateSettings(s => s.PrivacyMode = !s.PrivacyMode);
        RefreshState();
    }

    private void HideVisorToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _onToggleVisorVisible();
        RefreshState();
    }

    private void OpenDataFolderButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        _onOpenDataFolder();
    }

    private void UpdateBannerButton_Click(object sender, RoutedEventArgs e)
    {
        UpdateAvailability? update = _getAvailableUpdate();
        Hide();
        if (update is not null)
        {
            _onDownloadUpdate(update);
        }
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        _onExit();
    }
}
