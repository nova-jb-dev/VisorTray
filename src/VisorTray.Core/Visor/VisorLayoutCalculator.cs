using VisorTray.Core.Settings;

namespace VisorTray.Core.Visor;

public enum VisorVisualState
{
    Hidden,
    EdgeStrip,
    Compact,
    Peek,
    Expanded
}

public readonly record struct VisorRect(double X, double Y, double Width, double Height)
{
    public bool Contains(double x, double y) =>
        Width > 0 && Height > 0 &&
        x >= X && x <= X + Width &&
        y >= Y && y <= Y + Height;
}

public readonly record struct VisorTargetMetrics(
    double Width,
    double Height,
    double TopOffset,
    double CornerRadiusTop,
    double CornerRadiusBottom,
    double Opacity,
    double ExpandedContentOpacity);

public readonly record struct VisorFrameState(
    double Width,
    double Height,
    double TopOffset,
    double CornerRadiusTop,
    double CornerRadiusBottom,
    double Opacity,
    double ExpandedContentOpacity,
    VisorRect InteractiveRect);

public static class VisorLayoutCalculator
{
    public const double CanvasWidth = 640.0;
    public const double CanvasHeight = 360.0;

    public const double FloatingTopMargin = 8.0;

    public const double EdgeStripWidth = 168.0;
    public const double EdgeStripHeight = 7.0;

    public const double CompactWidth = 246.0;
    public const double CompactMinimalDotWidth = 60.0;
    public const double CompactMinimalWithBatteryWidth = 84.0;
    public const double CompactHeight = 34.0;

    public const double PeekWidth = 344.0;
    public const double PeekHeight = 48.0;

    public const double DownloadPeekWidth = 446.0;
    public const double DownloadPeekHeight = 52.0;

    public const double TimerCompletePeekWidth = 412.0;
    public const double TimerCompletePeekHeight = 52.0;

    public const double NotificationPeekWidth = 410.0;
    public const double NotificationPeekHeight = 52.0;

    public const double ExpandedWidth = 480.0;
    public const double ExpandedHeight = 296.0;

    public static VisorTargetMetrics GetTargetMetrics(
        VisorVisualState state,
        VisorStyle style,
        VisorTray.Core.Hud.VisorHudKind activeHudKind = VisorTray.Core.Hud.VisorHudKind.None,
        double? compactWidthOverride = null)
    {
        bool floating = style == VisorStyle.FloatingCapsule;

        if (state == VisorVisualState.Peek && activeHudKind == VisorTray.Core.Hud.VisorHudKind.DownloadPeek)
        {
            return new VisorTargetMetrics(
                Width: DownloadPeekWidth,
                Height: DownloadPeekHeight,
                TopOffset: floating ? FloatingTopMargin : 0.0,
                CornerRadiusTop: floating ? 20.0 : 0.0,
                CornerRadiusBottom: 20.0,
                Opacity: 1.0,
                ExpandedContentOpacity: 0.0);
        }

        if (state == VisorVisualState.Peek && activeHudKind == VisorTray.Core.Hud.VisorHudKind.TimerComplete)
        {
            return new VisorTargetMetrics(
                Width: TimerCompletePeekWidth,
                Height: TimerCompletePeekHeight,
                TopOffset: floating ? FloatingTopMargin : 0.0,
                CornerRadiusTop: floating ? 20.0 : 0.0,
                CornerRadiusBottom: 20.0,
                Opacity: 1.0,
                ExpandedContentOpacity: 0.0);
        }

        if (state == VisorVisualState.Peek && activeHudKind == VisorTray.Core.Hud.VisorHudKind.NotificationPeek)
        {
            return new VisorTargetMetrics(
                Width: NotificationPeekWidth,
                Height: NotificationPeekHeight,
                TopOffset: floating ? FloatingTopMargin : 0.0,
                CornerRadiusTop: floating ? 20.0 : 0.0,
                CornerRadiusBottom: 20.0,
                Opacity: 1.0,
                ExpandedContentOpacity: 0.0);
        }

        return state switch
        {
            VisorVisualState.Hidden => new VisorTargetMetrics(
                Width: 120.0,
                Height: 0.0,
                TopOffset: 0.0,
                CornerRadiusTop: floating ? 12.0 : 0.0,
                CornerRadiusBottom: 12.0,
                Opacity: 0.0,
                ExpandedContentOpacity: 0.0),

            VisorVisualState.EdgeStrip => new VisorTargetMetrics(
                Width: EdgeStripWidth,
                Height: EdgeStripHeight,
                TopOffset: 0.0,
                CornerRadiusTop: 0.0,
                CornerRadiusBottom: 5.0,
                Opacity: 0.85,
                ExpandedContentOpacity: 0.0),

            VisorVisualState.Compact => new VisorTargetMetrics(
                Width: compactWidthOverride is > 0 ? compactWidthOverride.Value : CompactWidth,
                Height: CompactHeight,
                TopOffset: floating ? FloatingTopMargin : 0.0,
                CornerRadiusTop: floating ? 17.0 : 0.0,
                CornerRadiusBottom: 17.0,
                Opacity: 1.0,
                ExpandedContentOpacity: 0.0),

            VisorVisualState.Peek => new VisorTargetMetrics(
                Width: PeekWidth,
                Height: PeekHeight,
                TopOffset: floating ? FloatingTopMargin : 0.0,
                CornerRadiusTop: floating ? 20.0 : 0.0,
                CornerRadiusBottom: 20.0,
                Opacity: 1.0,
                ExpandedContentOpacity: 0.0),

            VisorVisualState.Expanded => new VisorTargetMetrics(
                Width: ExpandedWidth,
                Height: ExpandedHeight,
                TopOffset: floating ? FloatingTopMargin : 0.0,
                CornerRadiusTop: floating ? 22.0 : 0.0,
                CornerRadiusBottom: 24.0,
                Opacity: 1.0,
                ExpandedContentOpacity: 1.0),

            _ => GetTargetMetrics(VisorVisualState.Compact, style)
        };
    }

    public static VisorRect ComputeInteractiveRect(
        double pillWidth,
        double pillHeight,
        double topOffset,
        double opacity,
        double canvasWidth = CanvasWidth)
    {
        if (opacity <= 0.02 || pillWidth <= 1.0 || pillHeight <= 1.0)
        {
            return new VisorRect(0, 0, 0, 0);
        }

        double x = (canvasWidth - pillWidth) / 2.0;
        return new VisorRect(x, topOffset, pillWidth, pillHeight);
    }

    /// <summary>
    /// Computes the cursor keep-alive region while hovering/peeking.
    /// Bridges the top-edge gap (y = 0..FloatingTopMargin) in Floating Capsule + Auto-Hide mode
    /// and adds a gentle hysteresis cushion so waking from the top screen edge never oscillates.
    /// </summary>
    public static VisorRect ComputeHoverKeepAliveRect(
        VisorFrameState currentFrame,
        VisorVisualState state,
        VisorStyle style,
        double canvasWidth = CanvasWidth,
        double? compactWidthOverride = null)
    {
        if (state == VisorVisualState.Hidden)
        {
            return new VisorRect(0, 0, 0, 0);
        }

        const double cushion = 8.0;
        VisorTargetMetrics target = GetTargetMetrics(state, style, compactWidthOverride: compactWidthOverride);

        double effectiveWidth = Math.Max(currentFrame.Width, target.Width) + (cushion * 2.0);
        double effectiveBottom = Math.Max(
            currentFrame.TopOffset + currentFrame.Height,
            target.TopOffset + target.Height) + cushion;

        double left = Math.Max(0.0, (canvasWidth - effectiveWidth) / 2.0);
        double clampedWidth = Math.Min(canvasWidth - left, effectiveWidth);

        // Always start at y = 0 so moving from the top edge strip into a floating capsule never drops hover
        return new VisorRect(left, 0.0, clampedWidth, effectiveBottom);
    }

    /// <summary>
    /// Computes the centered horizontal X position (in DIPs) for the fixed canvas on the primary monitor.
    /// </summary>
    public static double ComputeCanvasLeftDip(double monitorLeftDip, double monitorWidthDip, double canvasWidth = CanvasWidth)
    {
        return monitorLeftDip + (monitorWidthDip - canvasWidth) / 2.0;
    }
}
