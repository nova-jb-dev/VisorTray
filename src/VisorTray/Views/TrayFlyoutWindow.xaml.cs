using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using VisorTray.Core.Settings;
using VisorTray.Core.Updates;
using VisorTray.Services;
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
    private readonly Func<UpdateStatusSnapshot> _getUpdateStatus;
    private readonly Action<Action<VisorSettings>> _mutateSettings;
    private readonly Action _onToggleExpand;
    private readonly Action _onOpenClipboard;
    private readonly Action _onOpenOmnisearch;
    private readonly Action _onToggleVisorVisible;
    private readonly Action _onOpenSettings;
    private readonly Action _onOpenUserGuide;
    private readonly Action _onOpenDataFolder;
    private readonly Action _onDownloadUpdate;
    private readonly Action _onUpdateAndRestart;
    private readonly Action _onOpenReleaseNotes;
    private readonly Action _onDeferUpdate;
    private readonly Action _onResumeUpdate;
    private readonly Action _onExit;

    private DateTimeOffset _lastDeactivatedUtc = DateTimeOffset.MinValue;

    public bool WasJustClosed => (DateTimeOffset.UtcNow - _lastDeactivatedUtc).TotalMilliseconds < 250;

    public TrayFlyoutWindow(
        Func<VisorSettings> getSettings,
        Func<bool> isVisorHidden,
        Func<string> getLiveStatus,
        Func<UpdateStatusSnapshot> getUpdateStatus,
        Action<Action<VisorSettings>> mutateSettings,
        Action onToggleExpand,
        Action onOpenClipboard,
        Action onOpenOmnisearch,
        Action onToggleVisorVisible,
        Action onOpenSettings,
        Action onOpenUserGuide,
        Action onOpenDataFolder,
        Action onDownloadUpdate,
        Action onUpdateAndRestart,
        Action onOpenReleaseNotes,
        Action onDeferUpdate,
        Action onResumeUpdate,
        Action onExit)
    {
        _getSettings = getSettings;
        _isVisorHidden = isVisorHidden;
        _getLiveStatus = getLiveStatus;
        _getUpdateStatus = getUpdateStatus;
        _mutateSettings = mutateSettings;
        _onToggleExpand = onToggleExpand;
        _onOpenClipboard = onOpenClipboard;
        _onOpenOmnisearch = onOpenOmnisearch;
        _onToggleVisorVisible = onToggleVisorVisible;
        _onOpenSettings = onOpenSettings;
        _onOpenUserGuide = onOpenUserGuide;
        _onOpenDataFolder = onOpenDataFolder;
        _onDownloadUpdate = onDownloadUpdate;
        _onUpdateAndRestart = onUpdateAndRestart;
        _onOpenReleaseNotes = onOpenReleaseNotes;
        _onDeferUpdate = onDeferUpdate;
        _onResumeUpdate = onResumeUpdate;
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

        UpdateStatusSnapshot updateSnap = _getUpdateStatus();
        RenderUpdateUi(updateSnap);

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

    private void RenderUpdateUi(UpdateStatusSnapshot snap)
    {
        if (snap.AvailableUpdate is null)
        {
            UpdateBannerCard.Visibility = Visibility.Collapsed;
            UpdateDeferredChip.Visibility = Visibility.Collapsed;
            return;
        }

        string ver = snap.AvailableUpdate.LatestVersion.ToString();
        bool showFullCard = !snap.IsDeferred ||
                            snap.Phase is UpdateWorkflowPhase.Downloading or UpdateWorkflowPhase.ReadyToInstall or UpdateWorkflowPhase.LaunchingInstaller;

        if (!showFullCard)
        {
            UpdateBannerCard.Visibility = Visibility.Collapsed;
            UpdateDeferredText.Text = $"Version {ver} available";
            UpdateDeferredChip.Visibility = Visibility.Visible;
            return;
        }

        UpdateDeferredChip.Visibility = Visibility.Collapsed;
        UpdateBannerCard.Visibility = Visibility.Visible;

        if (!snap.IsInstalledCopy)
        {
            UpdateBannerTitle.Text = $"Version {ver} available";
            UpdateBannerSubtitle.Text = "Signed update verified · Portable copy";
            UpdateProgressTrack.Visibility = Visibility.Collapsed;
            UpdatePrimaryActionButton.Content = "Go to download page";
            UpdatePrimaryActionButton.IsEnabled = true;
            UpdateLaterButton.Visibility = Visibility.Visible;
        }
        else if (snap.Phase == UpdateWorkflowPhase.Downloading)
        {
            UpdateBannerTitle.Text = $"Downloading version {ver} ({snap.DownloadProgressPercent}%)…";
            UpdateBannerSubtitle.Text = "You can carry on working while it verifies.";
            UpdateProgressTrack.Visibility = Visibility.Visible;
            UpdateProgressFill.Width = Math.Max(4.0, Math.Round(246.0 * Math.Clamp(snap.DownloadProgressPercent, 0, 100) / 100.0, 1));
            UpdatePrimaryActionButton.Content = $"Downloading {snap.DownloadProgressPercent}%";
            UpdatePrimaryActionButton.IsEnabled = false;
            UpdateLaterButton.Visibility = Visibility.Collapsed;
        }
        else if (snap.Phase == UpdateWorkflowPhase.ReadyToInstall)
        {
            UpdateBannerTitle.Text = $"Version {ver} is ready";
            UpdateBannerSubtitle.Text = $"Version {ver} is ready. VisorTray will close, update and open again.";
            UpdateProgressTrack.Visibility = Visibility.Collapsed;
            UpdatePrimaryActionButton.Content = "Update and restart";
            UpdatePrimaryActionButton.IsEnabled = true;
            UpdateLaterButton.Visibility = Visibility.Visible;
        }
        else if (snap.Phase == UpdateWorkflowPhase.LaunchingInstaller)
        {
            UpdateBannerTitle.Text = $"Updating to {ver}…";
            UpdateBannerSubtitle.Text = "Closing VisorTray to apply the verified update…";
            UpdateProgressTrack.Visibility = Visibility.Collapsed;
            UpdatePrimaryActionButton.Content = "Updating…";
            UpdatePrimaryActionButton.IsEnabled = false;
            UpdateLaterButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            UpdateBannerTitle.Text = $"Version {ver} available";
            UpdateBannerSubtitle.Text = "Signed update verified · Click to download";
            UpdateProgressTrack.Visibility = Visibility.Collapsed;
            UpdatePrimaryActionButton.Content = "Download update";
            UpdatePrimaryActionButton.IsEnabled = true;
            UpdateLaterButton.Visibility = Visibility.Visible;
        }

        if (!string.IsNullOrWhiteSpace(snap.ErrorMessage))
        {
            TrayUpdateErrorText.Text = snap.ErrorMessage;
            TrayUpdateErrorText.Visibility = Visibility.Visible;
        }
        else
        {
            TrayUpdateErrorText.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdatePrimaryActionButton_Click(object sender, RoutedEventArgs e)
    {
        UpdateStatusSnapshot snap = _getUpdateStatus();
        if (snap.AvailableUpdate is null)
        {
            return;
        }

        if (!snap.IsInstalledCopy)
        {
            Hide();
            _onOpenReleaseNotes();
            return;
        }

        if (snap.Phase == UpdateWorkflowPhase.ReadyToInstall)
        {
            _onUpdateAndRestart();
            return;
        }

        if (snap.Phase == UpdateWorkflowPhase.UpdateAvailable)
        {
            _onDownloadUpdate();
        }
    }

    private void UpdateWhatsNewButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        _onOpenReleaseNotes();
    }

    private void UpdateLaterButton_Click(object sender, RoutedEventArgs e)
    {
        _onDeferUpdate();
        RefreshState();
    }

    private void UpdateResumeButton_Click(object sender, RoutedEventArgs e)
    {
        _onResumeUpdate();
        RefreshState();
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        _onExit();
    }
}
