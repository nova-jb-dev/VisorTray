using System.Windows;
using System.Windows.Interop;
using VisorTray.Core.Settings;
using VisorTray.Native;

namespace VisorTray.Views;

public partial class VisorWindow : Window
{
    private readonly VisorSettings _settings;

    public VisorWindow(VisorSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        Loaded += (_, _) => PositionTopCenter();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0)
        {
            NativeMethods.ApplyVisorWindowStyles(hwnd, _settings.ExcludeFromScreenCapture);
        }

        PositionTopCenter();
    }

    public void PositionTopCenter()
    {
        var primary = System.Windows.Forms.Screen.PrimaryScreen;
        if (primary is null)
        {
            Left = (SystemParameters.PrimaryScreenWidth - Width) / 2.0;
            Top = 0;
            return;
        }

        double scaleX = 1.0;
        double scaleY = 1.0;

        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            scaleX = source.CompositionTarget.TransformToDevice.M11;
            scaleY = source.CompositionTarget.TransformToDevice.M22;
        }

        double screenLeftDip = primary.Bounds.Left / scaleX;
        double screenTopDip = primary.Bounds.Top / scaleY;
        double screenWidthDip = primary.Bounds.Width / scaleX;

        Left = screenLeftDip + (screenWidthDip - Width) / 2.0;
        Top = _settings.Style == VisorStyle.FloatingCapsule ? screenTopDip + 6.0 : screenTopDip;
    }
}
