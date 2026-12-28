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
    public void ComputeCanvasLeftDip_CentersCanvasOnPrimaryMonitor()
    {
        double left = VisorLayoutCalculator.ComputeCanvasLeftDip(0.0, 1920.0, 640.0);
        Assert.Equal(640.0, left);

        double scaledLeft = VisorLayoutCalculator.ComputeCanvasLeftDip(0.0, 1536.0, 640.0);
        Assert.Equal(448.0, scaledLeft);
    }
}
