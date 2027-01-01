using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using VisorTray.Core.Bluetooth;
using VisorTray.Core.Hud;
using VisorTray.Core.Settings;
using VisorTray.Core.Visor;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MediaColorConverter = System.Windows.Media.ColorConverter;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using ToolTip = System.Windows.Controls.ToolTip;

namespace VisorTray.Views;

/// <summary>
/// Stage 9C: Compact Pill circular battery ring, Peek pill Bluetooth battery icon chip
/// (coloured by lowest connected device with stylised colour-coded hover breakdown tooltip),
/// and dedicated pinned Bluetooth battery menu.
/// </summary>
public partial class VisorWindow
{
    private bool _isBluetoothBatteryMode;

    private bool ShouldShowPeekBluetoothBatteryChip(bool isPeek, bool showingHud)
    {
        return isPeek &&
               !showingHud &&
               _settings.EnableBluetoothBattery &&
               BluetoothBatteryEvaluator.GetLowestConnectedBattery(_bluetoothBatteries) is not null;
    }

    private void UpdateBluetoothBatteryHeaderChip(VisorVisualState state, bool isPeek, bool isExpanded, bool showingHud)
    {
        BluetoothDeviceBattery? lowest = _settings.EnableBluetoothBattery && !showingHud
            ? BluetoothBatteryEvaluator.GetLowestConnectedBattery(_bluetoothBatteries)
            : null;

        if (lowest is null || isExpanded)
        {
            BluetoothBatteryChip.Visibility = Visibility.Collapsed;
            CompactBluetoothBatteryRing.Visibility = Visibility.Collapsed;
            return;
        }

        BluetoothBatteryBadge lowestBadge = BluetoothBatteryEvaluator.FormatBadge(lowest.BatteryPercent);
        Brush levelBrush = ParseBrush(lowestBadge.AccentHex, "#34D399");

        if (isPeek)
        {
            CompactBluetoothBatteryRing.Visibility = Visibility.Collapsed;

            BluetoothBatteryIconShell.BorderBrush = levelBrush;
            BluetoothBatteryIconFill.Background = levelBrush;
            BluetoothBatteryIconCap.Background = levelBrush;

            // Inner fill width spans 2..11 DIP proportional to lowest device %
            double ratio = Math.Clamp(lowest.BatteryPercent, 0, 100) / 100.0;
            BluetoothBatteryIconFill.Width = Math.Max(2.0, Math.Round(11.0 * ratio, 1));

            BluetoothBatteryChip.Background = ParseSoftBrush(lowestBadge.AccentHex, 0x20);
            BluetoothBatteryChip.BorderBrush = ParseSoftBrush(lowestBadge.AccentHex, 0x66);
            BluetoothBatteryChip.ToolTip = BuildStylisedBluetoothTooltip();
            BluetoothBatteryChip.Visibility = Visibility.Visible;
            return;
        }

        BluetoothBatteryChip.Visibility = Visibility.Collapsed;

        // Show circular battery ring at rest when Idle Mode is Compact Pill
        if (state == VisorVisualState.Compact && _settings.IdleMode == VisorIdleMode.CompactPill)
        {
            CompactBluetoothBatteryArc.Stroke = levelBrush;
            CompactBluetoothBatteryCenterDot.Fill = levelBrush;
            CompactBluetoothBatteryArc.Data = BuildCircularBatteryArcGeometry(lowest.BatteryPercent);
            CompactBluetoothBatteryRing.ToolTip = BuildStylisedBluetoothTooltip();
            CompactBluetoothBatteryRing.Visibility = Visibility.Visible;
        }
        else
        {
            CompactBluetoothBatteryRing.Visibility = Visibility.Collapsed;
        }
    }

    private static Geometry BuildCircularBatteryArcGeometry(int batteryPercent)
    {
        const double cx = 8.0;
        const double cy = 8.0;
        const double r = 5.5;

        int pct = Math.Clamp(batteryPercent, 0, 100);
        if (pct >= 99)
        {
            var full = new EllipseGeometry(new Point(cx, cy), r, r);
            full.Freeze();
            return full;
        }

        double angleDeg = Math.Max(12.0, pct * 3.6);
        double angleRad = (angleDeg - 90.0) * Math.PI / 180.0;
        double endX = cx + r * Math.Cos(angleRad);
        double endY = cy + r * Math.Sin(angleRad);

        var figure = new PathFigure
        {
            StartPoint = new Point(cx, cy - r),
            IsClosed = false,
            IsFilled = false
        };
        figure.Segments.Add(new ArcSegment(
            point: new Point(endX, endY),
            size: new Size(r, r),
            rotationAngle: 0,
            isLargeArc: angleDeg > 180.0,
            sweepDirection: SweepDirection.Clockwise,
            isStroked: true));

        var geom = new PathGeometry([figure]);
        geom.Freeze();
        return geom;
    }

    private ToolTip BuildStylisedBluetoothTooltip()
    {
        IReadOnlyList<BluetoothDeviceBattery> sorted =
            BluetoothBatteryEvaluator.SortConnectedByLowestBattery(_bluetoothBatteries);

        var body = new StackPanel { MinWidth = 175 };

        body.Children.Add(new TextBlock
        {
            Text = "BLUETOOTH BATTERY",
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 9,
            FontWeight = FontWeights.SemiBold,
            Foreground = ParseBrush("#94A3B8", "#94A3B8"),
            Margin = new Thickness(0, 0, 0, 6)
        });

        foreach (BluetoothDeviceBattery device in sorted)
        {
            BluetoothBatteryBadge badge = BluetoothBatteryEvaluator.FormatBadge(device.BatteryPercent);
            Brush rowBrush = ParseBrush(badge.AccentHex, "#34D399");

            var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBlock = new TextBlock
            {
                Text = device.DeviceName,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = rowBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 190,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameBlock, 0);

            var pctBlock = new TextBlock
            {
                Text = $"{badge.Percent}%",
                FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI"),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = rowBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(pctBlock, 1);

            row.Children.Add(nameBlock);
            row.Children.Add(pctBlock);
            body.Children.Add(row);
        }

        body.Children.Add(new TextBlock
        {
            Text = "Click to view all Bluetooth devices",
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = 9.5,
            Foreground = ParseBrush("#64748B", "#64748B"),
            Margin = new Thickness(0, 3, 0, 0)
        });

        var template = new ControlTemplate(typeof(ToolTip));
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.SetValue(Border.BackgroundProperty, new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#F60B0F19")));
        borderFactory.SetValue(Border.BorderBrushProperty, new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#36FFFFFF")));
        borderFactory.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        borderFactory.SetValue(Border.PaddingProperty, new Thickness(11, 8, 11, 8));
        borderFactory.SetValue(Border.MarginProperty, new Thickness(4));
        borderFactory.SetValue(UIElement.EffectProperty, new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 14,
            ShadowDepth = 3,
            Opacity = 0.55
        });

        var presenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
        borderFactory.AppendChild(presenterFactory);
        template.VisualTree = borderFactory;

        return new ToolTip
        {
            Template = template,
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HasDropShadow = false,
            Content = body
        };
    }

    private void OpenBluetoothBatteryView()
    {
        if (!_settings.EnableBluetoothBattery)
        {
            return;
        }

        _hoverMonitorTimer.Stop();
        _transientPeekTimer.Stop();
        _activeHudKind = VisorHudKind.None;
        _activeDownloadPeek = null;
        CloseAudioDeviceOverlay();
        CloseQuickLaunchPickerOverlay();
        DeactivateScratchpadInputFocus();
        SetOmnisearchMode(false);

        SetBluetoothBatteryMode(true);
        _stateMachine.PinExpanded();
        _bluetoothBatteryService?.RequestRefreshIfStale(TimeSpan.FromSeconds(5));
        RenderBluetoothBatteryPanel();
        UpdateChromeForState(_stateMachine.CurrentState);
    }

    private void SetBluetoothBatteryMode(bool active)
    {
        bool changed = _isBluetoothBatteryMode != active;
        _isBluetoothBatteryMode = active;

        BluetoothBatteryOverlayPanel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;

        if (!_isOmnisearchMode)
        {
            ModuleTabBarBorder.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
            ModuleTabContentGrid.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
            ActiveTimerBanner.Visibility = !active && _timerManager.HasAnyTimers ? Visibility.Visible : Visibility.Collapsed;
        }

        if (active)
        {
            RenderBluetoothBatteryPanel();
        }

        if (changed)
        {
            UpdateChromeForState(_stateMachine.CurrentState);
        }
    }

    private void RenderBluetoothBatteryPanel()
    {
        BluetoothBatteryListPanel.Children.Clear();

        IReadOnlyList<BluetoothDeviceBattery> sorted =
            BluetoothBatteryEvaluator.SortConnectedByLowestBattery(_bluetoothBatteries);

        BluetoothBatteryCountText.Text = sorted.Count == 1
            ? "1 connected device"
            : $"{sorted.Count} connected devices";

        if (sorted.Count == 0)
        {
            BluetoothBatteryEmptyText.Visibility = Visibility.Visible;
            return;
        }

        BluetoothBatteryEmptyText.Visibility = Visibility.Collapsed;

        foreach (BluetoothDeviceBattery device in sorted)
        {
            BluetoothBatteryBadge badge = BluetoothBatteryEvaluator.FormatBadge(device.BatteryPercent);
            Brush levelBrush = ParseBrush(badge.AccentHex, "#34D399");
            string glyph = BluetoothBatteryEvaluator.ClassifyDeviceGlyph(device.DeviceName);

            var card = new Border
            {
                Background = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#10FFFFFF")),
                BorderBrush = badge.IsLow
                    ? ParseSoftBrush(badge.AccentHex, 0x66)
                    : new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#1CFFFFFF")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 5)
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconBox = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(7),
                Background = ParseSoftBrush(badge.AccentHex, 0x22),
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = new System.Windows.Media.FontFamily("Segoe UI Symbol, Segoe UI Emoji, Segoe UI"),
                    FontSize = 13,
                    Foreground = levelBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(iconBox, 0);

            var infoStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            infoStack.Children.Add(new TextBlock
            {
                Text = device.DeviceName,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("VisorTextPrimaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            infoStack.Children.Add(new TextBlock
            {
                Text = badge.IsLow ? "Low battery — charge soon" : "Connected · Bluetooth",
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 9.5,
                Foreground = badge.IsLow ? levelBrush : (Brush)FindResource("VisorTextMutedBrush")
            });
            Grid.SetColumn(infoStack, 1);

            // Right side: mini progress bar + coloured % readout
            var rightStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var barTrack = new Border
            {
                Width = 54,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#24FFFFFF")),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                ClipToBounds = true,
                Child = new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Height = 6,
                    Width = Math.Max(3.0, Math.Round(54.0 * Math.Clamp(badge.Percent, 0, 100) / 100.0, 1)),
                    CornerRadius = new CornerRadius(3),
                    Background = levelBrush
                }
            };

            var pctText = new TextBlock
            {
                Text = $"{badge.Percent}%",
                MinWidth = 34,
                TextAlignment = TextAlignment.Right,
                FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI"),
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = levelBrush,
                VerticalAlignment = VerticalAlignment.Center
            };

            rightStack.Children.Add(barTrack);
            rightStack.Children.Add(pctText);
            Grid.SetColumn(rightStack, 2);

            row.Children.Add(iconBox);
            row.Children.Add(infoStack);
            row.Children.Add(rightStack);
            card.Child = row;
            BluetoothBatteryListPanel.Children.Add(card);
        }
    }

    private void BluetoothBatteryChip_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (ReferenceEquals(sender, CompactBluetoothBatteryRing))
        {
            CompactBluetoothBatteryRing.ToolTip = BuildStylisedBluetoothTooltip();
            return;
        }

        BluetoothBatteryChip.ToolTip = BuildStylisedBluetoothTooltip();
        BluetoothBatteryChip.Opacity = 0.95;
    }

    private void BluetoothBatteryChip_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        BluetoothBatteryChip.Opacity = 1.0;
    }

    private void BluetoothBatteryChip_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenBluetoothBatteryView();
    }

    private void BluetoothBatteryRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        _bluetoothBatteryService?.RequestRefreshIfStale(TimeSpan.Zero);
    }

    private void BluetoothBatteryBackButton_Click(object sender, RoutedEventArgs e)
    {
        SetBluetoothBatteryMode(false);
    }
}
