using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VisorTray.Core.Input;
using VisorTray.Core.Settings;
using VisorTray.Core.Updates;
using VisorTray.Services;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MediaColorConverter = System.Windows.Media.ColorConverter;

namespace VisorTray.Views;

public partial class SettingsWindow : Window
{
    private enum CaptureTarget
    {
        None,
        ToggleVisor,
        ClipboardHistory,
        Omnisearch
    }

    private readonly Func<VisorSettings> _getSettings;
    private readonly Action<Action<VisorSettings>> _mutateSettings;
    private readonly Func<string, string, string, (bool ToggleOk, bool ClipboardOk, bool OmnisearchOk)> _validateHotkeys;
    private readonly Action<bool> _setHotkeysSuspended;
    private readonly Action _onOpenDataFolder;
    private readonly Func<UpdateStatusSnapshot> _getUpdateStatus;
    private readonly Action _onCheckUpdatesNow;
    private readonly Action _onDownloadUpdate;
    private readonly Action _onUpdateAndRestart;
    private readonly Action _onOpenReleaseNotes;
    private readonly Action _onDeferUpdate;
    private readonly DispatcherTimer _savedFadeTimer;

    private bool _isLoading;
    private CaptureTarget _captureTarget = CaptureTarget.None;
    private bool _hotkeysSuspended;

    public bool IsEditingOrCapturing =>
        _captureTarget != CaptureTarget.None ||
        (IsVisible && IcsPathTextBox.IsKeyboardFocusWithin);

    public SettingsWindow(
        Func<VisorSettings> getSettings,
        Action<Action<VisorSettings>> mutateSettings,
        Func<string, string, string, (bool ToggleOk, bool ClipboardOk, bool OmnisearchOk)> validateHotkeys,
        Action<bool> setHotkeysSuspended,
        Action onOpenDataFolder,
        Func<UpdateStatusSnapshot> getUpdateStatus,
        Action onCheckUpdatesNow,
        Action onDownloadUpdate,
        Action onUpdateAndRestart,
        Action onOpenReleaseNotes,
        Action onDeferUpdate,
        bool startInUserGuide = false)
    {
        _getSettings = getSettings;
        _mutateSettings = mutateSettings;
        _validateHotkeys = validateHotkeys;
        _setHotkeysSuspended = setHotkeysSuspended;
        _onOpenDataFolder = onOpenDataFolder;
        _getUpdateStatus = getUpdateStatus;
        _onCheckUpdatesNow = onCheckUpdatesNow;
        _onDownloadUpdate = onDownloadUpdate;
        _onUpdateAndRestart = onUpdateAndRestart;
        _onOpenReleaseNotes = onOpenReleaseNotes;
        _onDeferUpdate = onDeferUpdate;

        InitializeComponent();
        FooterVersionText.Text = $"VisorTray {AppVersionInfo.DisplayTag} · Brackley Dev";
        SettingsVersionText.Text = $"VisorTray {AppVersionInfo.DisplayTag}";
        Deactivated += (_, _) => CancelCapture();
        Closed += (_, _) => CancelCapture();

        _savedFadeTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1600)
        };
        _savedFadeTimer.Tick += (_, _) =>
        {
            _savedFadeTimer.Stop();
            SavedBadge.Opacity = 0;
        };

        LoadFromSettings();
        RefreshUpdateUi(_getUpdateStatus());
        ShowSection(startInUserGuide);
    }

    public void ShowSection(bool showUserGuide)
    {
        Brush activeBg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#2638BDF8"));
        Brush activeFg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#FF38BDF8"));
        Brush inactiveFg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#FF94A3B8"));

        if (showUserGuide)
        {
            CancelCapture();
            SettingsViewRoot.Visibility = Visibility.Collapsed;
            UserGuideView.Visibility = Visibility.Visible;
            WindowHeaderTitle.Text = "VisorTray User Guide";
            WindowHeaderSubtitle.Text = "Quick reference · How everything works";

            NavGuideButton.Background = activeBg;
            NavGuideButton.Foreground = activeFg;
            NavGuideButton.FontWeight = FontWeights.SemiBold;
            NavSettingsButton.Background = System.Windows.Media.Brushes.Transparent;
            NavSettingsButton.Foreground = inactiveFg;
            NavSettingsButton.FontWeight = FontWeights.Normal;

            ResizeKeepingCenter(targetWidth: 860, targetHeight: 680);
            UserGuideView.ScrollToTop();
        }
        else
        {
            UserGuideView.Visibility = Visibility.Collapsed;
            SettingsViewRoot.Visibility = Visibility.Visible;
            WindowHeaderTitle.Text = "VisorTray Settings";
            WindowHeaderSubtitle.Text = "Instant-save · Local configuration";

            NavSettingsButton.Background = activeBg;
            NavSettingsButton.Foreground = activeFg;
            NavSettingsButton.FontWeight = FontWeights.SemiBold;
            NavGuideButton.Background = System.Windows.Media.Brushes.Transparent;
            NavGuideButton.Foreground = inactiveFg;
            NavGuideButton.FontWeight = FontWeights.Normal;

            ResizeKeepingCenter(targetWidth: 600, targetHeight: 660);
        }
    }

    private void ResizeKeepingCenter(double targetWidth, double targetHeight)
    {
        if (Math.Abs(Width - targetWidth) < 1 && Math.Abs(Height - targetHeight) < 1)
        {
            return;
        }

        double centerX = Left + Width / 2.0;
        double centerY = Top + Height / 2.0;

        Width = targetWidth;
        Height = targetHeight;

        if (IsLoaded)
        {
            var wa = SystemParameters.WorkArea;
            Left = Math.Clamp(centerX - Width / 2.0, wa.Left + 10, wa.Right - Width - 10);
            Top = Math.Clamp(centerY - Height / 2.0, wa.Top + 10, wa.Bottom - Height - 10);
        }
    }

    private void NavSettingsButton_Click(object sender, RoutedEventArgs e) => ShowSection(showUserGuide: false);

    private void NavGuideButton_Click(object sender, RoutedEventArgs e) => ShowSection(showUserGuide: true);

    public void LoadFromSettings()
    {
        _isLoading = true;
        try
        {
            var s = _getSettings();

            SelectComboByTag(StyleCombo, s.Style.ToString());
            SelectComboByTag(IdleModeCombo, s.IdleMode.ToString());
            ReduceMotionCheck.IsChecked = s.ReduceMotion;
            HideFullscreenCheck.IsChecked = s.HideInFullscreen;
            StartWithWindowsCheck.IsChecked = StartupRegistrationService.IsPackagedExe()
                ? StartupRegistrationService.IsEnabledInWindowsStartup() || s.StartWithWindows
                : s.StartWithWindows;
            CheckUpdatesCheck.IsChecked = s.CheckForUpdates;

            ToggleHotkeyButton.Content = s.ToggleHotkey;
            ClipboardHotkeyButton.Content = s.ClipboardHotkey;
            OmnisearchHotkeyButton.Content = s.OmnisearchHotkey;

            ExcludeCaptureCheck.IsChecked = s.ExcludeFromScreenCapture;
            PrivacyModeCheck.IsChecked = s.PrivacyMode;

            EnableNowPlayingCheck.IsChecked = s.EnableNowPlaying;
            EnableQuickLaunchCheck.IsChecked = s.EnableQuickLaunch;
            EnableVolumeHudCheck.IsChecked = s.EnableVolumeHud;
            EnableChargingPeekCheck.IsChecked = s.EnableChargingPeek;
            EnableDeviceConnectedPeekCheck.IsChecked = s.EnableDeviceConnectedPeek;
            EnableBluetoothBatteryCheck.IsChecked = s.EnableBluetoothBattery;
            EnableLowBatteryPeekCheck.IsChecked = s.EnableLowBatteryPeek;
            EnableMediaPrivacyIndicatorsCheck.IsChecked = s.EnableMediaPrivacyIndicators;
            EnableNotificationPingCheck.IsChecked = s.EnableNotificationPing;
            EnableNotificationPeekCheck.IsChecked = s.EnableNotificationPeek;
            UpdateNotificationPeekRowState();
            EnableFileShelfCheck.IsChecked = s.EnableFileShelf;
            EnableDownloadsWatcherCheck.IsChecked = s.EnableDownloadsWatcher;
            SelectComboByTag(ShelfRetentionCombo, s.ShelfRetentionHours.ToString());

            EnableClipboardCheck.IsChecked = s.EnableClipboardHistory;
            SelectComboByTag(ClipboardRetentionCombo, s.ClipboardMaxItems.ToString());

            EnableOmnisearchCheck.IsChecked = s.EnableOmnisearch;
            SelectComboByTag(SearchEngineCombo, s.SearchEngine.ToString());
            EnableScratchpadCheck.IsChecked = s.EnableScratchpad;

            EnableCalendarCheck.IsChecked = s.EnableCalendar;
            SelectComboByTag(CalendarProviderCombo, s.CalendarProvider.ToString());
            SelectComboByTag(PreMeetingAlertCombo, s.PreMeetingAlertMinutes.ToString());
            IcsPathTextBox.Text = s.IcsSourcePathOrUrl ?? string.Empty;
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void SettingControl_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        PersistFromUi();
    }

    private void StartWithWindowsCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        bool enabled = StartWithWindowsCheck.IsChecked == true;
        StartupRegistrationService.SetStartupEnabled(enabled);
        PersistFromUi();
    }

    private void IcsPathTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        PersistFromUi();
    }

    private void BrowseIcsButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select Local .ics Calendar File",
            Filter = "iCalendar Files (*.ics)|*.ics|All Files (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true)
        {
            IcsPathTextBox.Text = dialog.FileName;
            SelectComboByTag(CalendarProviderCombo, CalendarProviderMode.IcsFallback.ToString());
            PersistFromUi();
        }
    }

    public void RefreshUpdateUi(UpdateStatusSnapshot snap)
    {
        SettingsVersionText.Text = $"VisorTray v{snap.CurrentVersion}";
        SettingsInstallModeText.Text = snap.IsInstalledCopy ? "Installed" : "Portable";

        bool isChecking = snap.Phase == UpdateWorkflowPhase.Checking;
        bool isBusyInstalling = snap.Phase is UpdateWorkflowPhase.Downloading or UpdateWorkflowPhase.LaunchingInstaller;
        CheckUpdatesNowButton.Content = isChecking ? "Checking…" : "Check now";
        CheckUpdatesNowButton.IsEnabled = !isChecking && !isBusyInstalling;

        string timePart = snap.LastCheckedUtc is DateTimeOffset ts
            ? $" · Checked {ts.ToLocalTime():MMM d, HH:mm}"
            : string.Empty;
        SettingsLastCheckText.Text = $"{snap.LastCheckSummary}{timePart}";

        if (snap.AvailableUpdate is null)
        {
            SettingsUpdateActionPanel.Visibility = Visibility.Collapsed;
            return;
        }

        string ver = snap.AvailableUpdate.LatestVersion.ToString();
        SettingsUpdateActionPanel.Visibility = Visibility.Visible;

        if (!snap.IsInstalledCopy)
        {
            SettingsUpdateHeadlineText.Text = $"Version {ver} available";
            SettingsUpdateDetailText.Text = snap.IsDeferred
                ? "Put off for now · Portable copies download manually from the release page."
                : "Signed update verified · Portable copies open the release page to download.";
            SettingsUpdateProgressTrack.Visibility = Visibility.Collapsed;
            SettingsUpdatePrimaryButton.Content = "Go to download page";
            SettingsUpdatePrimaryButton.IsEnabled = true;
            SettingsUpdateLaterButton.Visibility = snap.IsDeferred ? Visibility.Collapsed : Visibility.Visible;
        }
        else if (snap.Phase == UpdateWorkflowPhase.Downloading)
        {
            SettingsUpdateHeadlineText.Text = $"Downloading version {ver} ({snap.DownloadProgressPercent}%)…";
            SettingsUpdateDetailText.Text = "Downloading and checking SHA-256 in the background. You can keep working.";
            SettingsUpdateProgressTrack.Visibility = Visibility.Visible;
            SettingsUpdateProgressFill.Width = Math.Max(6.0, Math.Round(480.0 * Math.Clamp(snap.DownloadProgressPercent, 0, 100) / 100.0, 1));
            SettingsUpdatePrimaryButton.Content = $"Downloading {snap.DownloadProgressPercent}%";
            SettingsUpdatePrimaryButton.IsEnabled = false;
            SettingsUpdateLaterButton.Visibility = Visibility.Collapsed;
        }
        else if (snap.Phase == UpdateWorkflowPhase.ReadyToInstall)
        {
            SettingsUpdateHeadlineText.Text = $"Version {ver} is ready. VisorTray will close, update and open again";
            SettingsUpdateDetailText.Text = "Signature and SHA-256 verified. Click below when you're ready to restart and install.";
            SettingsUpdateProgressTrack.Visibility = Visibility.Collapsed;
            SettingsUpdatePrimaryButton.Content = "Update and restart";
            SettingsUpdatePrimaryButton.IsEnabled = true;
            SettingsUpdateLaterButton.Visibility = Visibility.Visible;
        }
        else if (snap.Phase == UpdateWorkflowPhase.LaunchingInstaller)
        {
            SettingsUpdateHeadlineText.Text = $"Updating to version {ver}…";
            SettingsUpdateDetailText.Text = "Closing VisorTray to apply the verified update…";
            SettingsUpdateProgressTrack.Visibility = Visibility.Collapsed;
            SettingsUpdatePrimaryButton.Content = "Updating…";
            SettingsUpdatePrimaryButton.IsEnabled = false;
            SettingsUpdateLaterButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            SettingsUpdateHeadlineText.Text = $"Version {ver} available";
            SettingsUpdateDetailText.Text = snap.IsDeferred
                ? "Put off for now — you can download it here whenever you're ready."
                : "Signed update verified. Nothing is downloaded until you click Download update.";
            SettingsUpdateProgressTrack.Visibility = Visibility.Collapsed;
            SettingsUpdatePrimaryButton.Content = "Download update";
            SettingsUpdatePrimaryButton.IsEnabled = true;
            SettingsUpdateLaterButton.Visibility = snap.IsDeferred ? Visibility.Collapsed : Visibility.Visible;
        }

        if (!string.IsNullOrWhiteSpace(snap.ErrorMessage))
        {
            SettingsUpdateErrorText.Text = snap.ErrorMessage;
            SettingsUpdateErrorText.Visibility = Visibility.Visible;
        }
        else
        {
            SettingsUpdateErrorText.Visibility = Visibility.Collapsed;
        }
    }

    private void CheckUpdatesNowButton_Click(object sender, RoutedEventArgs e) => _onCheckUpdatesNow();

    private void SettingsUpdatePrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        UpdateStatusSnapshot snap = _getUpdateStatus();
        if (snap.AvailableUpdate is null)
        {
            return;
        }

        if (!snap.IsInstalledCopy)
        {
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

    private void SettingsUpdateWhatsNewButton_Click(object sender, RoutedEventArgs e) => _onOpenReleaseNotes();

    private void SettingsUpdateLaterButton_Click(object sender, RoutedEventArgs e) => _onDeferUpdate();

    private void PersistFromUi()
    {
        _mutateSettings(s =>
        {
            if (Enum.TryParse<VisorStyle>(GetSelectedTag(StyleCombo), out var style))
            {
                s.Style = style;
            }

            if (Enum.TryParse<VisorIdleMode>(GetSelectedTag(IdleModeCombo), out var idle))
            {
                s.IdleMode = idle;
            }

            s.ReduceMotion = ReduceMotionCheck.IsChecked == true;
            s.HideInFullscreen = HideFullscreenCheck.IsChecked == true;
            s.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
            s.CheckForUpdates = CheckUpdatesCheck.IsChecked == true;

            s.ExcludeFromScreenCapture = ExcludeCaptureCheck.IsChecked == true;
            s.PrivacyMode = PrivacyModeCheck.IsChecked == true;

            s.EnableNowPlaying = EnableNowPlayingCheck.IsChecked == true;
            s.EnableQuickLaunch = EnableQuickLaunchCheck.IsChecked == true;
            s.EnableVolumeHud = EnableVolumeHudCheck.IsChecked == true;
            s.EnableChargingPeek = EnableChargingPeekCheck.IsChecked == true;
            s.EnableDeviceConnectedPeek = EnableDeviceConnectedPeekCheck.IsChecked == true;
            s.EnableBluetoothBattery = EnableBluetoothBatteryCheck.IsChecked == true;
            s.EnableLowBatteryPeek = EnableLowBatteryPeekCheck.IsChecked == true;
            s.EnableMediaPrivacyIndicators = EnableMediaPrivacyIndicatorsCheck.IsChecked == true;
            s.EnableNotificationPing = EnableNotificationPingCheck.IsChecked == true;
            s.EnableNotificationPeek = EnableNotificationPeekCheck.IsChecked == true;
            UpdateNotificationPeekRowState();
            s.EnableFileShelf = EnableFileShelfCheck.IsChecked == true;
            s.EnableDownloadsWatcher = EnableDownloadsWatcherCheck.IsChecked == true;
            if (int.TryParse(GetSelectedTag(ShelfRetentionCombo), out int shelfHours))
            {
                s.ShelfRetentionHours = shelfHours;
            }

            s.EnableClipboardHistory = EnableClipboardCheck.IsChecked == true;
            if (int.TryParse(GetSelectedTag(ClipboardRetentionCombo), out int clipMaxItems))
            {
                s.ClipboardMaxItems = clipMaxItems;
            }

            s.EnableOmnisearch = EnableOmnisearchCheck.IsChecked == true;
            if (Enum.TryParse<OmnisearchWebEngine>(GetSelectedTag(SearchEngineCombo), out var searchEngine))
            {
                s.SearchEngine = searchEngine;
            }
            s.EnableScratchpad = EnableScratchpadCheck.IsChecked == true;

            s.EnableCalendar = EnableCalendarCheck.IsChecked == true;
            if (Enum.TryParse<CalendarProviderMode>(GetSelectedTag(CalendarProviderCombo), out var calMode))
            {
                s.CalendarProvider = calMode;
            }

            if (int.TryParse(GetSelectedTag(PreMeetingAlertCombo), out int alertMins))
            {
                s.PreMeetingAlertMinutes = alertMins;
            }

            s.IcsSourcePathOrUrl = string.IsNullOrWhiteSpace(IcsPathTextBox.Text)
                ? null
                : IcsPathTextBox.Text.Trim();
        });

        FlashSaved();
    }

    // -------------------------------------------------------------------------
    // Live Shortcut Capture with Conflict Detection
    // -------------------------------------------------------------------------

    private void ToggleHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_captureTarget == CaptureTarget.ToggleVisor)
        {
            CancelCapture();
            return;
        }

        BeginCapture(CaptureTarget.ToggleVisor);
    }

    private void ClipboardHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_captureTarget == CaptureTarget.ClipboardHistory)
        {
            CancelCapture();
            return;
        }

        BeginCapture(CaptureTarget.ClipboardHistory);
    }

    private void OmnisearchHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_captureTarget == CaptureTarget.Omnisearch)
        {
            CancelCapture();
            return;
        }

        BeginCapture(CaptureTarget.Omnisearch);
    }

    private void ResetToggleHotkey_Click(object sender, RoutedEventArgs e)
    {
        ApplyCapturedShortcut(CaptureTarget.ToggleVisor, "Ctrl+Alt+Space");
    }

    private void ResetClipboardHotkey_Click(object sender, RoutedEventArgs e)
    {
        ApplyCapturedShortcut(CaptureTarget.ClipboardHistory, "Ctrl+Alt+V");
    }

    private void ResetOmnisearchHotkey_Click(object sender, RoutedEventArgs e)
    {
        ApplyCapturedShortcut(CaptureTarget.Omnisearch, "Ctrl+Alt+K");
    }

    private void BeginCapture(CaptureTarget target)
    {
        _captureTarget = target;
        SuspendHotkeysForCapture();
        var s = _getSettings();
        ToggleHotkeyButton.Content = target == CaptureTarget.ToggleVisor ? "Press shortcut… (Esc)" : s.ToggleHotkey;
        ClipboardHotkeyButton.Content = target == CaptureTarget.ClipboardHistory ? "Press shortcut… (Esc)" : s.ClipboardHotkey;
        OmnisearchHotkeyButton.Content = target == CaptureTarget.Omnisearch ? "Press shortcut… (Esc)" : s.OmnisearchHotkey;
        ShowHotkeyStatus("Press a modifier (Ctrl / Alt / Shift / Win) + key, or Esc to cancel.");
    }

    private void SuspendHotkeysForCapture()
    {
        if (_hotkeysSuspended)
        {
            return;
        }

        _hotkeysSuspended = true;
        _setHotkeysSuspended(true);
    }

    private void ResumeHotkeysAfterCapture()
    {
        if (!_hotkeysSuspended)
        {
            return;
        }

        _hotkeysSuspended = false;
        _setHotkeysSuspended(false);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_captureTarget == CaptureTarget.None)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && SettingsViewRoot.Visibility == Visibility.Visible)
            {
                SettingsSearchBox.Focus();
                SettingsSearchBox.SelectAll();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape)
            {
                if (SettingsViewRoot.Visibility == Visibility.Visible && !string.IsNullOrEmpty(SettingsSearchBox.Text))
                {
                    SettingsSearchBox.Clear();
                    e.Handled = true;
                    return;
                }

                Close();
                e.Handled = true;
            }
            return;
        }

        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            CancelCapture();
            return;
        }

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }

        ModifierKeys mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.None)
        {
            ShowHotkeyStatus("Include at least one modifier key (Ctrl, Alt, Shift, or Win).");
            return;
        }

        string? keyName = MapWpfKeyToToken(key);
        if (string.IsNullOrEmpty(keyName))
        {
            ShowHotkeyStatus($"Key '{key}' is not supported as a global hotkey.");
            return;
        }

        var parts = new List<string>(5);
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(keyName);

        string candidate = string.Join("+", parts);
        if (!HotkeyParser.TryParse(candidate, out var chord))
        {
            ShowHotkeyStatus($"Invalid shortcut: {candidate}");
            return;
        }

        ApplyCapturedShortcut(_captureTarget, chord.CanonicalText);
    }

    private void ApplyCapturedShortcut(CaptureTarget target, string canonicalShortcut)
    {
        _captureTarget = CaptureTarget.None;
        var current = _getSettings();

        string nextToggle = target == CaptureTarget.ToggleVisor ? canonicalShortcut : current.ToggleHotkey;
        string nextClipboard = target == CaptureTarget.ClipboardHistory ? canonicalShortcut : current.ClipboardHotkey;
        string nextOmnisearch = target == CaptureTarget.Omnisearch ? canonicalShortcut : current.OmnisearchHotkey;

        bool hasInternalConflict =
            string.Equals(nextToggle, nextClipboard, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(nextToggle, nextOmnisearch, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(nextClipboard, nextOmnisearch, StringComparison.OrdinalIgnoreCase);

        if (hasInternalConflict)
        {
            ResumeHotkeysAfterCapture();
            LoadFromSettings();
            ShowHotkeyStatus($"Conflict: '{canonicalShortcut}' is already assigned to another VisorTray shortcut.");
            return;
        }

        _hotkeysSuspended = false;
        var (toggleOk, clipboardOk, omnisearchOk) = _validateHotkeys(nextToggle, nextClipboard, nextOmnisearch);
        bool targetOk = target switch
        {
            CaptureTarget.ToggleVisor => toggleOk,
            CaptureTarget.ClipboardHistory => clipboardOk,
            CaptureTarget.Omnisearch => omnisearchOk,
            _ => false
        };

        if (!targetOk)
        {
            // Restore previous bindings
            _validateHotkeys(current.ToggleHotkey, current.ClipboardHotkey, current.OmnisearchHotkey);
            LoadFromSettings();
            ShowHotkeyStatus($"Conflict: '{canonicalShortcut}' is already in use by Windows or another app.");
            return;
        }

        _mutateSettings(s =>
        {
            s.ToggleHotkey = nextToggle;
            s.ClipboardHotkey = nextClipboard;
            s.OmnisearchHotkey = nextOmnisearch;
        });

        LoadFromSettings();
        HotkeyStatusText.Visibility = Visibility.Collapsed;
        FlashSaved();
    }

    private void CancelCapture()
    {
        bool wasCapturing = _captureTarget != CaptureTarget.None || _hotkeysSuspended;
        _captureTarget = CaptureTarget.None;
        ResumeHotkeysAfterCapture();
        if (wasCapturing)
        {
            LoadFromSettings();
            HotkeyStatusText.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowHotkeyStatus(string message)
    {
        HotkeyStatusText.Text = message;
        HotkeyStatusText.Visibility = Visibility.Visible;
    }

    private static string? MapWpfKeyToToken(Key key)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            return key.ToString();
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            return ((char)('0' + (key - Key.D0))).ToString();
        }

        if (key is >= Key.F1 and <= Key.F24)
        {
            return key.ToString();
        }

        return key switch
        {
            Key.Space => "Space",
            Key.Tab => "Tab",
            Key.Return => "Enter",
            Key.Back => "Backspace",
            Key.Delete => "Delete",
            Key.Insert => "Insert",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.Up => "Up",
            Key.Down => "Down",
            Key.Left => "Left",
            Key.Right => "Right",
            Key.Oem3 => "OemTilde",
            _ => null
        };
    }

    private static void SelectComboByTag(System.Windows.Controls.ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }

        if (combo.Items.Count > 0)
        {
            combo.SelectedIndex = 0;
        }
    }

    private static string GetSelectedTag(System.Windows.Controls.ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;

    private void FlashSaved()
    {
        SavedBadge.Opacity = 1;
        _savedFadeTimer.Stop();
        _savedFadeTimer.Start();
    }

    private void UpdateNotificationPeekRowState()
    {
        bool pingEnabled = EnableNotificationPingCheck.IsChecked == true;
        NotificationPeekSettingRow.IsEnabled = pingEnabled;
        NotificationPeekSettingRow.Opacity = pingEnabled ? 1.0 : 0.45;
    }

    // -------------------------------------------------------------------------
    // Live Settings Search Filter
    // -------------------------------------------------------------------------

    private void SettingsSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ApplySettingsSearchFilter(SettingsSearchBox.Text);
    }

    private void SettingsSearchBox_FocusChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        string borderHex = SettingsSearchBox.IsKeyboardFocused ? "#FF38BDF8" : "#28FFFFFF";
        SettingsSearchBorder.BorderBrush = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString(borderHex));
    }

    private void ClearSettingsSearchButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsSearchBox.Clear();
        SettingsSearchBox.Focus();
    }

    private void ApplySettingsSearchFilter(string? rawQuery)
    {
        string query = (rawQuery ?? string.Empty).Trim();
        bool hasQuery = query.Length > 0;

        SettingsSearchPlaceholder.Visibility = hasQuery ? Visibility.Collapsed : Visibility.Visible;
        ClearSettingsSearchButton.Visibility = hasQuery ? Visibility.Visible : Visibility.Collapsed;

        string[] tokens = hasQuery
            ? query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : Array.Empty<string>();

        int visibleSections = 0;

        foreach (UIElement child in SettingsSectionsHost.Children)
        {
            if (child is not StackPanel section || section == SettingsNoResultsPanel)
            {
                continue;
            }

            string sectionKeywords = section.Tag as string ?? string.Empty;
            string sectionHeader = section.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? string.Empty;
            Border? cardBorder = section.Children.OfType<Border>().FirstOrDefault();
            StackPanel? cardRows = cardBorder?.Child as StackPanel;

            if (cardRows is null)
            {
                continue;
            }

            int visibleRows = 0;
            foreach (UIElement rowObj in cardRows.Children)
            {
                if (rowObj is not FrameworkElement row || row.Tag is not string tag || !tag.StartsWith("row:", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!hasQuery)
                {
                    row.Visibility = Visibility.Visible;
                    visibleRows++;
                    continue;
                }

                string searchable = $"{sectionHeader} {sectionKeywords} {tag} {CollectTextBlocks(row)}";
                bool allMatch = true;
                foreach (string token in tokens)
                {
                    if (!searchable.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        allMatch = false;
                        break;
                    }
                }

                row.Visibility = allMatch ? Visibility.Visible : Visibility.Collapsed;
                if (allMatch)
                {
                    visibleRows++;
                }
            }

            section.Visibility = visibleRows > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (visibleRows > 0)
            {
                visibleSections++;
            }
        }

        if (hasQuery && visibleSections == 0)
        {
            SettingsNoResultsText.Text = $"No settings match \"{query}\".";
            SettingsNoResultsPanel.Visibility = Visibility.Visible;
        }
        else
        {
            SettingsNoResultsPanel.Visibility = Visibility.Collapsed;
        }

        SettingsScrollViewer.ScrollToTop();
    }

    private static string CollectTextBlocks(DependencyObject root)
    {
        var sb = new System.Text.StringBuilder();
        CollectTextBlocksRecursive(root, sb);
        return sb.ToString();
    }

    private static void CollectTextBlocksRecursive(DependencyObject node, System.Text.StringBuilder sb)
    {
        if (node is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text))
        {
            sb.Append(' ').Append(tb.Text);
        }

        foreach (object child in LogicalTreeHelper.GetChildren(node))
        {
            if (child is DependencyObject depChild)
            {
                CollectTextBlocksRecursive(depChild, sb);
            }
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            DragMove();
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OpenDataFolderButton_Click(object sender, RoutedEventArgs e) => _onOpenDataFolder();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
