using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;
using Point = System.Windows.Point;
using UserControl = System.Windows.Controls.UserControl;

namespace VisorTray.Views;

public partial class UserGuideControl : UserControl
{
    private readonly Button[] _tocButtons;
    private readonly FrameworkElement[] _sections;
    private readonly Brush _activeBg;
    private readonly Brush _activeFg;
    private readonly Brush _inactiveFg;

    private int _activeIndex = -1;
    private bool _isProgrammaticScroll;

    public UserGuideControl()
    {
        InitializeComponent();

        _activeBg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#2638BDF8"));
        _activeFg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#FFF8FAFC"));
        _inactiveFg = new SolidColorBrush((Color)MediaColorConverter.ConvertFromString("#FF94A3B8"));

        _tocButtons =
        [
            TocQuickStart,
            TocUsingVisor,
            TocOmnisearch,
            TocNowPlaying,
            TocVolumeHud,
            TocFileShelf,
            TocClipboard,
            TocCalendar,
            TocNotes,
            TocShortcuts,
            TocTroubleshooting,
            TocYourData
        ];

        _sections =
        [
            SecQuickStart,
            SecUsingVisor,
            SecOmnisearch,
            SecNowPlaying,
            SecVolumeHud,
            SecFileShelf,
            SecClipboard,
            SecCalendar,
            SecNotes,
            SecShortcuts,
            SecTroubleshooting,
            SecYourData
        ];

        SetActiveToc(0);
    }

    public void ScrollToTop()
    {
        GuideScrollViewer.ScrollToVerticalOffset(0);
        SetActiveToc(0);
    }

    private void TocButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || !int.TryParse(btn.Tag?.ToString(), out int idx))
        {
            return;
        }

        if (idx < 0 || idx >= _sections.Length)
        {
            return;
        }

        try
        {
            _isProgrammaticScroll = true;
            Point pos = _sections[idx].TransformToAncestor(GuideContentStack).Transform(new Point(0, 0));
            GuideScrollViewer.ScrollToVerticalOffset(Math.Max(0.0, pos.Y - 8.0));
            SetActiveToc(idx);
        }
        finally
        {
            _isProgrammaticScroll = false;
        }
    }

    private void GuideScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_isProgrammaticScroll || !IsLoaded)
        {
            return;
        }

        // If scrolled all the way to the bottom, highlight the final section cleanly
        if (GuideScrollViewer.ScrollableHeight > 0 &&
            GuideScrollViewer.VerticalOffset >= GuideScrollViewer.ScrollableHeight - 8.0)
        {
            SetActiveToc(_sections.Length - 1);
            return;
        }

        double threshold = GuideScrollViewer.VerticalOffset + 56.0;
        int bestIndex = 0;

        for (int i = 0; i < _sections.Length; i++)
        {
            try
            {
                double top = _sections[i].TransformToAncestor(GuideContentStack).Transform(new Point(0, 0)).Y;
                if (top <= threshold)
                {
                    bestIndex = i;
                }
                else
                {
                    break;
                }
            }
            catch
            {
                break;
            }
        }

        SetActiveToc(bestIndex);
    }

    private void SetActiveToc(int index)
    {
        if (_activeIndex == index || index < 0 || index >= _tocButtons.Length)
        {
            return;
        }

        _activeIndex = index;

        for (int i = 0; i < _tocButtons.Length; i++)
        {
            bool active = i == index;
            _tocButtons[i].Background = active ? _activeBg : System.Windows.Media.Brushes.Transparent;
            _tocButtons[i].Foreground = active ? _activeFg : _inactiveFg;
            _tocButtons[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
