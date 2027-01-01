using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using VisorTray.Core.Scratchpad;
using VisorTray.Native;
using VisorTray.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace VisorTray.Views;

/// <summary>
/// Stage 9B: Ephemeral Scratchpad Tab ("Notes") with atomic local persistence,
/// debounced auto-save, zero-focus-steal activation on click, and Omnisearch quick-append.
/// </summary>
public partial class VisorWindow
{
    private readonly LocalScratchpadStore _scratchpadStore = new();
    private DispatcherTimer? _scratchpadSaveTimer;
    private DispatcherTimer? _scratchpadFeedbackTimer;
    private bool _scratchpadLoaded;
    private bool _scratchpadSuppressChange;
    private bool _scratchpadDirty;
    private bool _scratchpadInputActivated;

    public bool IsScratchpadEditing => _scratchpadInputActivated && ScratchpadTextBox.IsKeyboardFocusWithin;

    public void FlushScratchpadNow() => FlushScratchpadSaveIfDirty();

    private void InitializeScratchpad()
    {
        _scratchpadSaveTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        _scratchpadSaveTimer.Tick += (_, _) =>
        {
            _scratchpadSaveTimer.Stop();
            FlushScratchpadSaveIfDirty();
        };

        _scratchpadFeedbackTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1600)
        };
        _scratchpadFeedbackTimer.Tick += (_, _) =>
        {
            _scratchpadFeedbackTimer.Stop();
            NotesSavedBadge.Opacity = 0;
            NotesCopyAllButton.Content = "Copy All";
        };

        SyncScratchpadTabVisibility();
        UpdateScratchpadPlaceholderText();
    }

    private void UpdateScratchpadPlaceholderText()
    {
        string hotkey = string.IsNullOrWhiteSpace(_settings.OmnisearchHotkey)
            ? "Ctrl+Alt+K"
            : _settings.OmnisearchHotkey;
        ScratchpadPlaceholder.Text =
            $"Jot down quick notes, phone numbers, or snippets...\nTip: {hotkey} → note <text> appends a line from anywhere.";
    }

    private void SyncScratchpadTabVisibility()
    {
        bool enabled = _settings.EnableScratchpad;
        TabNotes.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        ModuleTabGrid.Columns = enabled ? 5 : 4;

        if (!enabled && _activeTabIndex == 4)
        {
            SelectTab(0);
        }
    }

    private void EnsureScratchpadLoaded()
    {
        UpdateScratchpadPlaceholderText();
        if (_scratchpadLoaded)
        {
            UpdateScratchpadMetaUi(ScratchpadTextBox.Text);
            return;
        }

        string text = _scratchpadStore.Load();
        SetScratchpadEditorTextSilently(text);
        _scratchpadLoaded = true;
        _scratchpadDirty = false;
        UpdateScratchpadMetaUi(text);
    }

    private void SetScratchpadEditorTextSilently(string text)
    {
        _scratchpadSuppressChange = true;
        try
        {
            ScratchpadTextBox.Text = text;
        }
        finally
        {
            _scratchpadSuppressChange = false;
        }
    }

    private void UpdateScratchpadMetaUi(string? text)
    {
        ScratchpadStats stats = LocalScratchpadStore.ComputeStats(text);
        ScratchpadPlaceholder.Visibility = string.IsNullOrEmpty(text)
            ? Visibility.Visible
            : Visibility.Collapsed;

        NotesStatsText.Text = stats.IsEmpty
            ? "Empty"
            : $"{stats.LineCount} {(stats.LineCount == 1 ? "line" : "lines")} · {stats.CharacterCount} chars";

        bool hasText = !string.IsNullOrEmpty(text);
        NotesCopyAllButton.IsEnabled = hasText;
        NotesCopyAllButton.Opacity = hasText ? 1.0 : 0.4;
        NotesClearButton.IsEnabled = hasText;
        NotesClearButton.Opacity = hasText ? 1.0 : 0.4;
    }

    private void FlushScratchpadSaveIfDirty()
    {
        _scratchpadSaveTimer?.Stop();
        if (!_scratchpadDirty || !_scratchpadLoaded)
        {
            return;
        }

        _scratchpadDirty = false;
        try
        {
            _scratchpadStore.Save(ScratchpadTextBox.Text);
            ShowScratchpadSavedBadge("Saved ✓");
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Scratchpad.Save", ex);
        }
    }

    private void ShowScratchpadSavedBadge(string label)
    {
        NotesSavedBadgeText.Text = label;
        NotesSavedBadge.Opacity = 1;
        _scratchpadFeedbackTimer?.Stop();
        _scratchpadFeedbackTimer?.Start();
    }

    private void ActivateScratchpadInputFocus()
    {
        if (_activeTabIndex != 4 || !_stateMachine.IsPinnedExpanded)
        {
            return;
        }

        _scratchpadInputActivated = true;
        if (_hwnd != 0)
        {
            NativeMethods.SetVisorNoActivate(_hwnd, noActivate: false);
            NativeMethods.SetForegroundWindow(_hwnd);
        }

        Activate();
        ScratchpadTextBox.Focus();
        Keyboard.Focus(ScratchpadTextBox);
    }

    private void DeactivateScratchpadInputFocus()
    {
        FlushScratchpadSaveIfDirty();

        if (!_scratchpadInputActivated)
        {
            return;
        }

        _scratchpadInputActivated = false;
        if (_hwnd != 0 && !_isOmnisearchMode && !IsQuickLaunchPickerOpen)
        {
            NativeMethods.SetVisorNoActivate(_hwnd, noActivate: true);
        }
    }

    private void AppendQuickNoteFromOmnisearch(string noteText)
    {
        if (string.IsNullOrWhiteSpace(noteText))
        {
            return;
        }

        FlushScratchpadSaveIfDirty();
        string? current = _scratchpadLoaded ? ScratchpadTextBox.Text : null;
        string updated = _scratchpadStore.AppendLine(noteText, current);

        SetScratchpadEditorTextSilently(updated);
        _scratchpadLoaded = true;
        _scratchpadDirty = false;
        UpdateScratchpadMetaUi(updated);
    }

    private void DisposeScratchpad()
    {
        FlushScratchpadSaveIfDirty();
        _scratchpadSaveTimer?.Stop();
        _scratchpadFeedbackTimer?.Stop();
    }

    private void ScratchpadTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_scratchpadSuppressChange)
        {
            return;
        }

        UpdateScratchpadMetaUi(ScratchpadTextBox.Text);
        _scratchpadDirty = true;
        _scratchpadSaveTimer?.Stop();
        _scratchpadSaveTimer?.Start();
    }

    private void ScratchpadTextBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_scratchpadInputActivated || !ScratchpadTextBox.IsKeyboardFocusWithin)
        {
            ActivateScratchpadInputFocus();
        }
    }

    private void ScratchpadTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            FlushScratchpadSaveIfDirty();
            Collapse();
            e.Handled = true;
        }
    }

    private void NotesCopyAllButton_Click(object sender, RoutedEventArgs e)
    {
        string text = ScratchpadTextBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(text);
            NotesCopyAllButton.Content = "Copied ✓";
            _scratchpadFeedbackTimer?.Stop();
            _scratchpadFeedbackTimer?.Start();
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Scratchpad.CopyAll", ex);
        }
    }

    private void NotesClearButton_Click(object sender, RoutedEventArgs e)
    {
        _scratchpadSaveTimer?.Stop();
        _scratchpadDirty = false;

        SetScratchpadEditorTextSilently(string.Empty);
        _scratchpadLoaded = true;
        try
        {
            _scratchpadStore.Clear();
            UpdateScratchpadMetaUi(string.Empty);
            ShowScratchpadSavedBadge("Cleared");
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Scratchpad.Clear", ex);
        }
    }
}
