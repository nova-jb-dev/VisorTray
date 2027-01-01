using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VisorTray.Core.Omnisearch;
using VisorTray.Core.QuickLaunch;
using VisorTray.Native;
using VisorTray.Services;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MediaColorConverter = System.Windows.Media.ColorConverter;
using Orientation = System.Windows.Controls.Orientation;

namespace VisorTray.Views;

/// <summary>
/// Stage 9A: Quick Launch Empty State (pinned apps &amp; local browser bookmarks)
/// and inline + Pin picker overlay inside the Now Playing card.
/// </summary>
public partial class VisorWindow
{
    private enum QuickLaunchPickerMode
    {
        Apps,
        Bookmarks,
        CustomUrl
    }

    private readonly Dictionary<string, ImageSource?> _quickLaunchIconCache = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ImportedBrowserBookmark> _cachedBrowserBookmarks = Array.Empty<ImportedBrowserBookmark>();
    private DateTimeOffset _bookmarksLoadedUtc = DateTimeOffset.MinValue;
    private bool _isLoadingBookmarks;
    private QuickLaunchPickerMode _quickLaunchPickerMode = QuickLaunchPickerMode.Apps;

    private bool IsQuickLaunchPickerOpen => QuickLaunchPickerOverlay.Visibility == Visibility.Visible;

    private static bool AreQuickLaunchPinsEqual(
        IReadOnlyList<QuickLaunchItem>? left,
        IReadOnlyList<QuickLaunchItem>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        for (int i = 0; i < left.Count; i++)
        {
            QuickLaunchItem a = left[i];
            QuickLaunchItem b = right[i];
            if (!string.Equals(a.Id, b.Id, StringComparison.Ordinal) ||
                !string.Equals(a.Title, b.Title, StringComparison.Ordinal) ||
                !string.Equals(a.Target, b.Target, StringComparison.OrdinalIgnoreCase) ||
                a.Kind != b.Kind ||
                a.IsAppUserModelId != b.IsAppUserModelId ||
                !string.Equals(a.IconPath, b.IconPath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(a.AccentHex, b.AccentHex, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private void RenderQuickLaunchDock()
    {
        IReadOnlyList<QuickLaunchItem> pins = _settings.PinnedQuickLaunchItems;
        int count = pins.Count;
        bool isFull = count >= QuickLaunchManager.MaxPins;

        QuickLaunchCountText.Text = $"{count}/{QuickLaunchManager.MaxPins} pinned · Nothing playing";
        QuickLaunchAddPinButton.Content = isFull ? "5/5 Full" : "+ Pin";
        QuickLaunchAddPinButton.IsEnabled = !isFull;
        QuickLaunchAddPinButton.Opacity = isFull ? 0.45 : 1.0;

        QuickLaunchTilesGrid.Children.Clear();

        if (count == 0)
        {
            QuickLaunchTilesGrid.Visibility = Visibility.Collapsed;
            QuickLaunchZeroStatePanel.Visibility = Visibility.Visible;
            return;
        }

        QuickLaunchZeroStatePanel.Visibility = Visibility.Collapsed;
        QuickLaunchTilesGrid.Visibility = Visibility.Visible;

        foreach (QuickLaunchItem pin in pins)
        {
            QuickLaunchTilesGrid.Children.Add(BuildQuickLaunchTile(pin));
        }

        if (!isFull)
        {
            QuickLaunchTilesGrid.Children.Add(BuildQuickLaunchAddSlotTile());
        }
    }

    private UIElement BuildQuickLaunchTile(QuickLaunchItem pin)
    {
        Brush accent = ParseBrush(pin.AccentHex, "#38BDF8");
        Brush accentSoft = ParseSoftBrush(pin.AccentHex, 0x26);
        Brush cardHover = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#20FFFFFF"));
        Brush cardIdle = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#10FFFFFF"));
        Brush borderIdle = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#1CFFFFFF"));
        Brush borderHover = ParseSoftBrush(pin.AccentHex, 0x77);

        string detailTip = pin.Kind == QuickLaunchItemKind.Bookmark
            ? $"{pin.Title}\n{QuickLaunchManager.GetHostLabel(pin.Target)}" +
              (string.IsNullOrWhiteSpace(pin.SourceBrowser) ? string.Empty : $" · {pin.SourceBrowser}") +
              "\nClick to open"
            : $"{pin.Title}\nClick to launch";

        var tileHost = new Border
        {
            Background = cardIdle,
            BorderBrush = borderIdle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(2.5, 0, 2.5, 0),
            Height = 76,
            Cursor = Cursors.Hand,
            ToolTip = detailTip
        };

        var root = new Grid();

        // Main tile body
        var body = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 6, 4, 4)
        };

        var iconFrame = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(8),
            Background = pin.Kind == QuickLaunchItemKind.Bookmark ? accentSoft : new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#18FFFFFF")),
            BorderBrush = pin.Kind == QuickLaunchItemKind.Bookmark ? ParseSoftBrush(pin.AccentHex, 0x55) : new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#22FFFFFF")),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            ClipToBounds = true
        };

        ImageSource? appIcon = pin.Kind == QuickLaunchItemKind.App
            ? GetCachedQuickLaunchAppIcon(pin.IconPath, pin.Target, pin.IsAppUserModelId)
            : null;
        if (appIcon is not null)
        {
            iconFrame.Child = new Image
            {
                Source = appIcon,
                Width = 22,
                Height = 22,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        else
        {
            iconFrame.Child = new TextBlock
            {
                Text = QuickLaunchManager.GetMonogram(pin.Title),
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = accent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        var label = new TextBlock
        {
            Text = pin.Title,
            Margin = new Thickness(0, 5, 0, 0),
            MaxWidth = 70,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 10,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)FindResource("VisorTextPrimaryBrush")
        };

        body.Children.Add(iconFrame);
        body.Children.Add(label);
        root.Children.Add(body);

        // Subtle unpin button in top-right corner (brightens on tile hover)
        var unpinButton = new Button
        {
            Style = (Style)FindResource("VisorCloseButtonStyle"),
            Width = 16,
            Height = 16,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 3, 3, 0),
            Opacity = 0.0,
            ToolTip = $"Unpin {pin.Title}",
            Content = new TextBlock
            {
                Text = "✕",
                FontSize = 8,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        string pinId = pin.Id;
        unpinButton.Click += (_, e) =>
        {
            e.Handled = true;
            UnpinQuickLaunchItem(pinId);
        };

        root.Children.Add(unpinButton);
        tileHost.Child = root;

        tileHost.MouseEnter += (_, _) =>
        {
            tileHost.Background = cardHover;
            tileHost.BorderBrush = borderHover;
            unpinButton.Opacity = 0.92;
        };

        tileHost.MouseLeave += (_, _) =>
        {
            tileHost.Background = cardIdle;
            tileHost.BorderBrush = borderIdle;
            unpinButton.Opacity = 0.0;
        };

        tileHost.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled)
            {
                return;
            }

            e.Handled = true;
            LaunchQuickLaunchItem(pin);
        };

        return tileHost;
    }

    private UIElement BuildQuickLaunchAddSlotTile()
    {
        Brush idleBg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#08FFFFFF"));
        Brush hoverBg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#1638BDF8"));
        Brush idleBorder = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#1FFFFFFF"));
        Brush hoverBorder = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#5538BDF8"));

        var slot = new Border
        {
            Background = idleBg,
            BorderBrush = idleBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(2.5, 0, 2.5, 0),
            Height = 76,
            Cursor = Cursors.Hand,
            ToolTip = "Pin an app or browser bookmark"
        };

        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        stack.Children.Add(new TextBlock
        {
            Text = "+",
            FontSize = 18,
            FontWeight = FontWeights.Light,
            Foreground = (Brush)FindResource("VisorTextMutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Center
        });
        stack.Children.Add(new TextBlock
        {
            Text = "Add",
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 9.5,
            Foreground = (Brush)FindResource("VisorTextMutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Center
        });

        slot.Child = stack;
        slot.MouseEnter += (_, _) =>
        {
            slot.Background = hoverBg;
            slot.BorderBrush = hoverBorder;
        };
        slot.MouseLeave += (_, _) =>
        {
            slot.Background = idleBg;
            slot.BorderBrush = idleBorder;
        };
        slot.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            OpenQuickLaunchPickerOverlay(QuickLaunchPickerMode.Apps);
        };

        return slot;
    }

    private void RenderQuickLaunchMiniStrip(bool hasMultipleSessions)
    {
        QuickLaunchMiniIconsPanel.Children.Clear();

        IReadOnlyList<QuickLaunchItem> pins = _settings.PinnedQuickLaunchItems;
        bool showStrip = _settings.EnableQuickLaunch && pins.Count > 0;

        if (showStrip)
        {
            foreach (QuickLaunchItem pin in pins)
            {
                QuickLaunchMiniIconsPanel.Children.Add(BuildQuickLaunchMiniIconButton(pin));
            }

            if (pins.Count < QuickLaunchManager.MaxPins)
            {
                QuickLaunchMiniIconsPanel.Children.Add(BuildQuickLaunchMiniAddButton());
            }
        }

        QuickLaunchMiniStripBorder.Visibility = showStrip ? Visibility.Visible : Visibility.Collapsed;
        MediaTopUtilityRow.Visibility = (showStrip || hasMultipleSessions)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private UIElement BuildQuickLaunchMiniIconButton(QuickLaunchItem pin)
    {
        Brush accent = ParseBrush(pin.AccentHex, "#38BDF8");
        Brush idleBg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#12FFFFFF"));
        Brush hoverBg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#28FFFFFF"));
        Brush idleBorder = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#1AFFFFFF"));
        Brush hoverBorder = ParseSoftBrush(pin.AccentHex, 0x88);

        string tip = pin.Kind == QuickLaunchItemKind.Bookmark
            ? $"{pin.Title} ({QuickLaunchManager.GetHostLabel(pin.Target)})\nClick to open"
            : $"{pin.Title}\nClick to launch";

        var chip = new Border
        {
            Width = 24,
            Height = 20,
            CornerRadius = new CornerRadius(5.5),
            Background = idleBg,
            BorderBrush = idleBorder,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(1.5, 0, 1.5, 0),
            Cursor = Cursors.Hand,
            ToolTip = tip,
            ClipToBounds = true
        };

        ImageSource? appIcon = pin.Kind == QuickLaunchItemKind.App
            ? GetCachedQuickLaunchAppIcon(pin.IconPath, pin.Target, pin.IsAppUserModelId)
            : null;

        if (appIcon is not null)
        {
            chip.Child = new Image
            {
                Source = appIcon,
                Width = 14,
                Height = 14,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        else
        {
            chip.Background = ParseSoftBrush(pin.AccentHex, 0x26);
            chip.Child = new TextBlock
            {
                Text = QuickLaunchManager.GetMonogram(pin.Title),
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 8.5,
                FontWeight = FontWeights.Bold,
                Foreground = accent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        Brush restoredBg = chip.Background;
        chip.MouseEnter += (_, _) =>
        {
            chip.Background = hoverBg;
            chip.BorderBrush = hoverBorder;
        };
        chip.MouseLeave += (_, _) =>
        {
            chip.Background = restoredBg;
            chip.BorderBrush = idleBorder;
        };
        chip.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            LaunchQuickLaunchItem(pin);
        };

        return chip;
    }

    private UIElement BuildQuickLaunchMiniAddButton()
    {
        Brush idleBg = System.Windows.Media.Brushes.Transparent;
        Brush hoverBg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#2438BDF8"));

        var addBtn = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(5.5),
            Background = idleBg,
            Margin = new Thickness(2, 0, 0, 0),
            Cursor = Cursors.Hand,
            ToolTip = "Pin an app or browser bookmark"
        };

        addBtn.Child = new TextBlock
        {
            Text = "+",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("VisorTextMutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        addBtn.MouseEnter += (_, _) => addBtn.Background = hoverBg;
        addBtn.MouseLeave += (_, _) => addBtn.Background = idleBg;
        addBtn.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            OpenQuickLaunchPickerOverlay(QuickLaunchPickerMode.Apps);
        };

        return addBtn;
    }

    private ImageSource? GetCachedQuickLaunchAppIcon(string? iconPath, string? target, bool isAppUserModelId)
    {
        string cacheKey = !string.IsNullOrWhiteSpace(iconPath)
            ? iconPath
            : (isAppUserModelId && !string.IsNullOrWhiteSpace(target)
                ? $"shell:AppsFolder\\{target}"
                : target ?? string.Empty);

        if (string.IsNullOrWhiteSpace(cacheKey))
        {
            return null;
        }

        if (_quickLaunchIconCache.TryGetValue(cacheKey, out ImageSource? cached))
        {
            return cached;
        }

        ImageSource? loaded = ShellThumbnailService.LoadAppIcon(iconPath, target, isAppUserModelId);
        _quickLaunchIconCache[cacheKey] = loaded;
        return loaded;
    }

    private void LaunchQuickLaunchItem(QuickLaunchItem pin)
    {
        bool launched = false;
        if (pin.Kind == QuickLaunchItemKind.App)
        {
            launched = WindowsAppIndexerService.Launch(pin.Target, pin.IsAppUserModelId);
        }
        else if (QuickLaunchManager.TryNormalizeBookmarkUrl(pin.Target, out string safeUrl))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = safeUrl,
                    UseShellExecute = true
                });
                launched = true;
            }
            catch (Exception ex)
            {
                CrashLogger.Log("QuickLaunch.OpenBookmark", ex);
            }
        }

        if (launched)
        {
            Collapse();
        }
    }

    private void UnpinQuickLaunchItem(string pinId)
    {
        List<QuickLaunchItem> updated = QuickLaunchManager.RemoveById(_settings.PinnedQuickLaunchItems, pinId);
        CommitQuickLaunchPins(updated);
    }

    private void CommitQuickLaunchPins(List<QuickLaunchItem> updated)
    {
        if (MutateSettingsRequested is not null)
        {
            MutateSettingsRequested(s => s.PinnedQuickLaunchItems = updated.Select(i => i.Clone()).ToList());
        }
        else
        {
            _settings.PinnedQuickLaunchItems = updated.Select(i => i.Clone()).ToList();
            RenderQuickLaunchDock();
        }
    }

    // -------------------------------------------------------------------------
    // Inline + Pin Picker Overlay (Apps / Bookmarks / Custom URL)
    // -------------------------------------------------------------------------

    private void QuickLaunchAddPinButton_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.PinnedQuickLaunchItems.Count >= QuickLaunchManager.MaxPins)
        {
            return;
        }

        OpenQuickLaunchPickerOverlay(QuickLaunchPickerMode.Apps);
    }

    private void OpenQuickLaunchPickerOverlay(QuickLaunchPickerMode mode)
    {
        CloseAudioDeviceOverlay();

        _quickLaunchPickerMode = mode;
        QuickLaunchUrlErrorText.Visibility = Visibility.Collapsed;
        QuickLaunchUrlErrorText.Text = string.Empty;
        QuickLaunchSearchBox.Text = string.Empty;
        QuickLaunchUrlBox.Text = string.Empty;
        QuickLaunchTitleBox.Text = string.Empty;

        QuickLaunchPickerOverlay.Visibility = Visibility.Visible;

        if (_hwnd != 0)
        {
            NativeMethods.SetVisorNoActivate(_hwnd, noActivate: false);
        }

        ApplyQuickLaunchPickerModeUi();
        FocusQuickLaunchPickerInput();
    }

    private void CloseQuickLaunchPickerOverlay()
    {
        if (QuickLaunchPickerOverlay.Visibility != Visibility.Visible)
        {
            return;
        }

        QuickLaunchPickerOverlay.Visibility = Visibility.Collapsed;
        QuickLaunchUrlErrorText.Visibility = Visibility.Collapsed;
        QuickLaunchPickerListPanel.Children.Clear();

        if (_hwnd != 0 && !_isOmnisearchMode)
        {
            NativeMethods.SetVisorNoActivate(_hwnd, noActivate: true);
        }
    }

    private void ApplyQuickLaunchPickerModeUi()
    {
        Brush accent = ParseBrush("#38BDF8", "#38BDF8");
        Brush activeBg = ParseSoftBrush("#38BDF8", 0x2E);
        Brush inactiveBg = ParseSoftBrush("#FFFFFF", 0x10);
        Brush inactiveFg = (Brush)FindResource("VisorTextSecondaryBrush");

        void StyleTab(Button btn, bool active)
        {
            btn.Background = active ? activeBg : inactiveBg;
            btn.Foreground = active ? accent : inactiveFg;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        StyleTab(QuickLaunchModeAppsButton, _quickLaunchPickerMode == QuickLaunchPickerMode.Apps);
        StyleTab(QuickLaunchModeBookmarksButton, _quickLaunchPickerMode == QuickLaunchPickerMode.Bookmarks);
        StyleTab(QuickLaunchModeUrlButton, _quickLaunchPickerMode == QuickLaunchPickerMode.CustomUrl);

        bool isCustomUrl = _quickLaunchPickerMode == QuickLaunchPickerMode.CustomUrl;
        QuickLaunchSearchBorder.Visibility = isCustomUrl ? Visibility.Collapsed : Visibility.Visible;
        QuickLaunchListContainer.Visibility = isCustomUrl ? Visibility.Collapsed : Visibility.Visible;
        QuickLaunchCustomUrlPanel.Visibility = isCustomUrl ? Visibility.Visible : Visibility.Collapsed;

        if (isCustomUrl)
        {
            UpdateCustomUrlPlaceholders();
            return;
        }

        QuickLaunchSearchPlaceholder.Text = _quickLaunchPickerMode == QuickLaunchPickerMode.Apps
            ? "Filter installed Windows apps..."
            : "Filter Chrome, Edge & Brave bookmarks...";

        UpdateQuickLaunchSearchVisuals();

        if (_quickLaunchPickerMode == QuickLaunchPickerMode.Apps)
        {
            if (_appIndexer.CachedApps.Count == 0)
            {
                ShowQuickLaunchPickerEmpty("Indexing installed Windows apps...");
                _ = LoadQuickLaunchAppsAsync();
            }
            else
            {
                RenderQuickLaunchPickerList();
            }
        }
        else
        {
            bool stale = _cachedBrowserBookmarks.Count == 0 ||
                         (DateTimeOffset.UtcNow - _bookmarksLoadedUtc) > TimeSpan.FromMinutes(10);
            if (stale && !_isLoadingBookmarks)
            {
                ShowQuickLaunchPickerEmpty("Reading local Chrome, Edge & Brave bookmarks...");
                _ = LoadQuickLaunchBookmarksAsync();
            }
            else
            {
                RenderQuickLaunchPickerList();
            }
        }
    }

    private async Task LoadQuickLaunchAppsAsync()
    {
        await _appIndexer.EnsureIndexedAsync(forceRefresh: false);
        await Dispatcher.InvokeAsync(() =>
        {
            if (IsQuickLaunchPickerOpen && _quickLaunchPickerMode == QuickLaunchPickerMode.Apps)
            {
                RenderQuickLaunchPickerList();
            }
        });
    }

    private async Task LoadQuickLaunchBookmarksAsync()
    {
        _isLoadingBookmarks = true;
        try
        {
            IReadOnlyList<ImportedBrowserBookmark> loaded = await Task.Run(() =>
                ChromiumBookmarkImporter.LoadFromLocalBrowsers(maxPerBrowser: 180));

            _cachedBrowserBookmarks = loaded;
            _bookmarksLoadedUtc = DateTimeOffset.UtcNow;
        }
        catch (Exception ex)
        {
            CrashLogger.Log("QuickLaunch.LoadBookmarks", ex);
        }
        finally
        {
            _isLoadingBookmarks = false;
        }

        await Dispatcher.InvokeAsync(() =>
        {
            if (IsQuickLaunchPickerOpen && _quickLaunchPickerMode == QuickLaunchPickerMode.Bookmarks)
            {
                RenderQuickLaunchPickerList();
            }
        });
    }

    private void RenderQuickLaunchPickerList()
    {
        QuickLaunchPickerListPanel.Children.Clear();
        string query = (QuickLaunchSearchBox.Text ?? string.Empty).Trim();

        if (_quickLaunchPickerMode == QuickLaunchPickerMode.Apps)
        {
            RenderQuickLaunchAppPickerRows(query);
        }
        else if (_quickLaunchPickerMode == QuickLaunchPickerMode.Bookmarks)
        {
            RenderQuickLaunchBookmarkPickerRows(query);
        }
    }

    private void RenderQuickLaunchAppPickerRows(string query)
    {
        IReadOnlyList<InstalledAppEntry> apps = _appIndexer.CachedApps;
        if (apps.Count == 0)
        {
            ShowQuickLaunchPickerEmpty("No installed apps found yet.");
            return;
        }

        IEnumerable<InstalledAppEntry> filtered = string.IsNullOrWhiteSpace(query)
            ? apps.Take(36)
            : apps
                .Select(app => (App: app, Score: FuzzyMatcher.Score(query, app.DisplayName)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.App.DisplayName, StringComparer.OrdinalIgnoreCase)
                .Take(36)
                .Select(x => x.App);

        InstalledAppEntry[] rows = filtered.ToArray();
        if (rows.Length == 0)
        {
            ShowQuickLaunchPickerEmpty($"No apps matching \"{query}\".");
            return;
        }

        QuickLaunchPickerEmptyText.Visibility = Visibility.Collapsed;

        foreach (InstalledAppEntry app in rows)
        {
            bool alreadyPinned = _settings.PinnedQuickLaunchItems.Any(p =>
                p.Kind == QuickLaunchItemKind.App &&
                string.Equals(p.Target, app.LaunchTarget, StringComparison.OrdinalIgnoreCase));

            QuickLaunchPickerListPanel.Children.Add(BuildQuickLaunchPickerRow(
                title: app.DisplayName,
                subtitle: app.IsAppUserModelId ? "Windows App" : "Desktop App",
                accentHex: QuickLaunchManager.PickAccentHex(app.DisplayName),
                iconPath: app.IconPath,
                target: app.LaunchTarget,
                isAppUserModelId: app.IsAppUserModelId,
                alreadyPinned: alreadyPinned,
                onPin: () => PinInstalledApp(app)));
        }
    }

    private void RenderQuickLaunchBookmarkPickerRows(string query)
    {
        if (_cachedBrowserBookmarks.Count == 0)
        {
            ShowQuickLaunchPickerEmpty("No local Chrome, Edge, or Brave bookmarks found.\nUse Custom URL to pin any website.");
            return;
        }

        IEnumerable<ImportedBrowserBookmark> filtered = string.IsNullOrWhiteSpace(query)
            ? _cachedBrowserBookmarks.Take(40)
            : _cachedBrowserBookmarks
                .Select(b => (
                    Bookmark: b,
                    Score: Math.Max(
                        FuzzyMatcher.Score(query, b.Title),
                        FuzzyMatcher.Score(query, QuickLaunchManager.GetHostLabel(b.Url)))))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Bookmark.Title, StringComparer.OrdinalIgnoreCase)
                .Take(40)
                .Select(x => x.Bookmark);

        ImportedBrowserBookmark[] rows = filtered.ToArray();
        if (rows.Length == 0)
        {
            ShowQuickLaunchPickerEmpty($"No bookmarks matching \"{query}\".");
            return;
        }

        QuickLaunchPickerEmptyText.Visibility = Visibility.Collapsed;

        foreach (ImportedBrowserBookmark bookmark in rows)
        {
            string host = QuickLaunchManager.GetHostLabel(bookmark.Url);
            bool alreadyPinned = _settings.PinnedQuickLaunchItems.Any(p =>
                p.Kind == QuickLaunchItemKind.Bookmark &&
                string.Equals(p.Target, bookmark.Url, StringComparison.OrdinalIgnoreCase));

            QuickLaunchPickerListPanel.Children.Add(BuildQuickLaunchPickerRow(
                title: bookmark.Title,
                subtitle: $"{host} · {bookmark.BrowserName}",
                accentHex: QuickLaunchManager.PickAccentHex(host),
                iconPath: null,
                target: null,
                isAppUserModelId: false,
                alreadyPinned: alreadyPinned,
                onPin: () => PinBrowserBookmark(bookmark)));
        }
    }

    private UIElement BuildQuickLaunchPickerRow(
        string title,
        string subtitle,
        string accentHex,
        string? iconPath,
        string? target,
        bool isAppUserModelId,
        bool alreadyPinned,
        Action onPin)
    {
        Brush accent = ParseBrush(accentHex, "#38BDF8");

        var btn = new Button
        {
            Style = (Style)FindResource("VisorTabButtonStyle"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(7, 4.5, 7, 4.5),
            Margin = new Thickness(0, 0, 0, 2),
            IsEnabled = !alreadyPinned,
            Opacity = alreadyPinned ? 0.55 : 1.0
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var badge = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(6),
            Background = ParseSoftBrush(accentHex, 0x26),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true
        };

        ImageSource? icon = !string.IsNullOrWhiteSpace(iconPath) || !string.IsNullOrWhiteSpace(target)
            ? GetCachedQuickLaunchAppIcon(iconPath, target, isAppUserModelId)
            : null;
        if (icon is not null)
        {
            badge.Child = new Image
            {
                Source = icon,
                Width = 16,
                Height = 16,
                Stretch = Stretch.Uniform
            };
        }
        else
        {
            badge.Child = new TextBlock
            {
                Text = QuickLaunchManager.GetMonogram(title),
                FontSize = 9,
                FontWeight = FontWeights.Bold,
                Foreground = accent,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        Grid.SetColumn(badge, 0);

        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)FindResource("VisorTextPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        textStack.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 9.5,
            Foreground = (Brush)FindResource("VisorTextMutedBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(textStack, 1);

        var actionChip = new Border
        {
            Background = alreadyPinned ? ParseSoftBrush("#34D399", 0x22) : ParseSoftBrush("#38BDF8", 0x22),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = alreadyPinned ? "Pinned ✓" : "+ Pin",
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = alreadyPinned ? ParseBrush("#34D399", "#34D399") : (Brush)FindResource("VisorAccentBrush")
            }
        };
        Grid.SetColumn(actionChip, 2);

        grid.Children.Add(badge);
        grid.Children.Add(textStack);
        grid.Children.Add(actionChip);
        btn.Content = grid;

        btn.Click += (_, _) => onPin();
        return btn;
    }

    private void PinInstalledApp(InstalledAppEntry app)
    {
        if (QuickLaunchManager.TryAddApp(
                _settings.PinnedQuickLaunchItems,
                app.DisplayName,
                app.LaunchTarget,
                app.IsAppUserModelId,
                app.IconPath,
                out List<QuickLaunchItem> updated,
                out _))
        {
            CommitQuickLaunchPins(updated);
            CloseQuickLaunchPickerOverlay();
        }
    }

    private void PinBrowserBookmark(ImportedBrowserBookmark bookmark)
    {
        if (QuickLaunchManager.TryAddBookmark(
                _settings.PinnedQuickLaunchItems,
                bookmark.Title,
                bookmark.Url,
                bookmark.BrowserName,
                out List<QuickLaunchItem> updated,
                out _))
        {
            CommitQuickLaunchPins(updated);
            CloseQuickLaunchPickerOverlay();
        }
    }

    private void PinCustomUrlFromForm()
    {
        if (QuickLaunchManager.TryAddBookmark(
                _settings.PinnedQuickLaunchItems,
                QuickLaunchTitleBox.Text,
                QuickLaunchUrlBox.Text,
                sourceBrowser: null,
                out List<QuickLaunchItem> updated,
                out string? error))
        {
            CommitQuickLaunchPins(updated);
            CloseQuickLaunchPickerOverlay();
        }
        else
        {
            QuickLaunchUrlErrorText.Text = error ?? "Could not pin URL.";
            QuickLaunchUrlErrorText.Visibility = Visibility.Visible;
        }
    }

    private void ShowQuickLaunchPickerEmpty(string message)
    {
        QuickLaunchPickerListPanel.Children.Clear();
        QuickLaunchPickerEmptyText.Text = message;
        QuickLaunchPickerEmptyText.Visibility = Visibility.Visible;
    }

    private void FocusQuickLaunchPickerInput()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!IsQuickLaunchPickerOpen || !_stateMachine.IsPinnedExpanded)
            {
                return;
            }

            if (_hwnd != 0)
            {
                NativeMethods.SetVisorNoActivate(_hwnd, noActivate: false);
                NativeMethods.SetForegroundWindow(_hwnd);
            }

            Activate();
            if (_quickLaunchPickerMode == QuickLaunchPickerMode.CustomUrl)
            {
                QuickLaunchUrlBox.Focus();
                Keyboard.Focus(QuickLaunchUrlBox);
            }
            else
            {
                QuickLaunchSearchBox.Focus();
                Keyboard.Focus(QuickLaunchSearchBox);
            }
        });
    }

    private void UpdateQuickLaunchSearchVisuals()
    {
        bool hasText = !string.IsNullOrEmpty(QuickLaunchSearchBox.Text);
        QuickLaunchSearchPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        QuickLaunchSearchClearButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateCustomUrlPlaceholders()
    {
        QuickLaunchUrlPlaceholder.Visibility = string.IsNullOrEmpty(QuickLaunchUrlBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        QuickLaunchTitlePlaceholder.Visibility = string.IsNullOrEmpty(QuickLaunchTitleBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void QuickLaunchModeAppsButton_Click(object sender, RoutedEventArgs e)
    {
        _quickLaunchPickerMode = QuickLaunchPickerMode.Apps;
        ApplyQuickLaunchPickerModeUi();
        FocusQuickLaunchPickerInput();
    }

    private void QuickLaunchModeBookmarksButton_Click(object sender, RoutedEventArgs e)
    {
        _quickLaunchPickerMode = QuickLaunchPickerMode.Bookmarks;
        ApplyQuickLaunchPickerModeUi();
        FocusQuickLaunchPickerInput();
    }

    private void QuickLaunchModeUrlButton_Click(object sender, RoutedEventArgs e)
    {
        _quickLaunchPickerMode = QuickLaunchPickerMode.CustomUrl;
        ApplyQuickLaunchPickerModeUi();
        FocusQuickLaunchPickerInput();
    }

    private void CloseQuickLaunchPickerButton_Click(object sender, RoutedEventArgs e)
    {
        CloseQuickLaunchPickerOverlay();
    }

    private void QuickLaunchSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateQuickLaunchSearchVisuals();
        if (IsQuickLaunchPickerOpen && _quickLaunchPickerMode != QuickLaunchPickerMode.CustomUrl)
        {
            RenderQuickLaunchPickerList();
        }
    }

    private void QuickLaunchSearchClearButton_Click(object sender, RoutedEventArgs e)
    {
        QuickLaunchSearchBox.Text = string.Empty;
        FocusQuickLaunchPickerInput();
    }

    private void QuickLaunchUrlBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateCustomUrlPlaceholders();
        QuickLaunchUrlErrorText.Visibility = Visibility.Collapsed;
    }

    private void QuickLaunchTitleBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateCustomUrlPlaceholders();
    }

    private void QuickLaunchPickerInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseQuickLaunchPickerOverlay();
            e.Handled = true;
        }
    }

    private void QuickLaunchUrlBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseQuickLaunchPickerOverlay();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            PinCustomUrlFromForm();
            e.Handled = true;
        }
    }

    private void QuickLaunchPinCustomUrlButton_Click(object sender, RoutedEventArgs e)
    {
        PinCustomUrlFromForm();
    }
}
