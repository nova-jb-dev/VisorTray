using VisorTray.Core.Settings;
using VisorTray.Core.Visor;
using Xunit;

namespace VisorTray.Tests;

public sealed class VisorLayoutCalculatorTests
{
    [Fact]
    public void FlushTopEdge_HasZeroTopOffsetAndFlatTopCorners()
    {
        var metrics = VisorLayoutCalculator.GetTargetMetrics(VisorVisualState.Compact, VisorStyle.FlushTopEdge);

        Assert.Equal(0.0, metrics.TopOffset);
        Assert.Equal(0.0, metrics.CornerRadiusTop);
        Assert.True(metrics.CornerRadiusBottom > 0);
    }

    [Fact]
    public void FloatingCapsule_HasTopMarginAndRoundedTopCorners()
    {
        var metrics = VisorLayoutCalculator.GetTargetMetrics(VisorVisualState.Compact, VisorStyle.FloatingCapsule);

        Assert.Equal(VisorLayoutCalculator.FloatingTopMargin, metrics.TopOffset);
        Assert.True(metrics.CornerRadiusTop > 0);
        Assert.True(metrics.CornerRadiusBottom > 0);
    }

    [Fact]
    public void InteractiveRect_ExcludesTransparentSideMarginsAndBelowPill()
    {
        var metrics = VisorLayoutCalculator.GetTargetMetrics(VisorVisualState.Compact, VisorStyle.FlushTopEdge);
        var rect = VisorLayoutCalculator.ComputeInteractiveRect(metrics.Width, metrics.Height, metrics.TopOffset, metrics.Opacity);

        // Center of pill is hit-testable
        Assert.True(rect.Contains(VisorLayoutCalculator.CanvasWidth / 2.0, 16.0));

        // Left & right transparent margins (where maximized browser tabs live) pass clicks through
        Assert.False(rect.Contains(20.0, 16.0));
        Assert.False(rect.Contains(VisorLayoutCalculator.CanvasWidth - 20.0, 16.0));

        // Area below compact pill passes clicks through
        Assert.False(rect.Contains(VisorLayoutCalculator.CanvasWidth / 2.0, 60.0));
    }

    [Fact]
    public void HiddenState_ProducesNonInteractiveRect()
    {
        var metrics = VisorLayoutCalculator.GetTargetMetrics(VisorVisualState.Hidden, VisorStyle.FlushTopEdge);
        var rect = VisorLayoutCalculator.ComputeInteractiveRect(metrics.Width, metrics.Height, metrics.TopOffset, metrics.Opacity);

        Assert.Equal(0.0, rect.Width);
        Assert.Equal(0.0, rect.Height);
        Assert.False(rect.Contains(VisorLayoutCalculator.CanvasWidth / 2.0, 0.0));
    }

    [Fact]
    public void HoverKeepAliveRect_BridgesTopEdgeGapInFloatingCapsuleAutoHide()
    {
        var peekMetrics = VisorLayoutCalculator.GetTargetMetrics(VisorVisualState.Peek, VisorStyle.FloatingCapsule);
        var frame = new VisorFrameState(
            peekMetrics.Width,
            peekMetrics.Height,
            peekMetrics.TopOffset,
            peekMetrics.CornerRadiusTop,
            peekMetrics.CornerRadiusBottom,
            peekMetrics.Opacity,
            peekMetrics.ExpandedContentOpacity,
            VisorLayoutCalculator.ComputeInteractiveRect(peekMetrics.Width, peekMetrics.Height, peekMetrics.TopOffset, peekMetrics.Opacity));

        var keepAlive = VisorLayoutCalculator.ComputeHoverKeepAliveRect(frame, VisorVisualState.Peek, VisorStyle.FloatingCapsule);

        // Cursor resting at top edge (y = 2) above the 8px floating gap MUST stay inside keep-alive zone (no flicker!)
        Assert.True(keepAlive.Contains(VisorLayoutCalculator.CanvasWidth / 2.0, 2.0));
        // Cursor moving down into the floating pill stays inside keep-alive zone
        Assert.True(keepAlive.Contains(VisorLayoutCalculator.CanvasWidth / 2.0, 24.0));
        // Cursor far to the side (on browser tabs) or below the pill exits cleanly
        Assert.False(keepAlive.Contains(20.0, 12.0));
        Assert.False(keepAlive.Contains(VisorLayoutCalculator.CanvasWidth / 2.0, 90.0));
    }

    [Fact]
    public void ComputeCanvasLeftDip_CentersCanvasOnPrimaryMonitor()
    {
        double left = VisorLayoutCalculator.ComputeCanvasLeftDip(0.0, 1920.0, 640.0);
        Assert.Equal(640.0, left);

        double scaledLeft = VisorLayoutCalculator.ComputeCanvasLeftDip(0.0, 1536.0, 640.0);
        Assert.Equal(448.0, scaledLeft);
    }

    [Fact]
    public void CompactWidthOverride_AppliesOnlyToCompactState()
    {
        var compact = VisorLayoutCalculator.GetTargetMetrics(
            VisorVisualState.Compact,
            VisorStyle.FloatingCapsule,
            compactWidthOverride: VisorLayoutCalculator.CompactMinimalWithBatteryWidth);
        var peek = VisorLayoutCalculator.GetTargetMetrics(
            VisorVisualState.Peek,
            VisorStyle.FloatingCapsule,
            compactWidthOverride: VisorLayoutCalculator.CompactMinimalWithBatteryWidth);

        Assert.Equal(VisorLayoutCalculator.CompactMinimalWithBatteryWidth, compact.Width);
        Assert.Equal(VisorLayoutCalculator.PeekWidth, peek.Width);
    }
}
