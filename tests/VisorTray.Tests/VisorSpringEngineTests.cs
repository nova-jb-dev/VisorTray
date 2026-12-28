using VisorTray.Core.Settings;
using VisorTray.Core.Visor;
using Xunit;

namespace VisorTray.Tests;

public sealed class VisorSpringEngineTests
{
    [Fact]
    public void Engine_AnimatesFromCompactToExpandedAndSettles()
    {
        var compact = VisorLayoutCalculator.GetTargetMetrics(VisorVisualState.Compact, VisorStyle.FlushTopEdge);
        var expanded = VisorLayoutCalculator.GetTargetMetrics(VisorVisualState.Expanded, VisorStyle.FlushTopEdge);

        var engine = new VisorSpringEngine(compact);
        Assert.True(engine.IsSettled);

        engine.SetTarget(expanded);
        Assert.False(engine.IsSettled);

        VisorFrameState frame = engine.CurrentFrame;
        for (int i = 0; i < 240; i++)
        {
            frame = engine.Step(1.0 / 60.0);
        }

        Assert.True(engine.IsSettled);
        Assert.Equal(expanded.Width, frame.Width, precision: 1);
        Assert.Equal(expanded.Height, frame.Height, precision: 1);
        Assert.Equal(1.0, frame.ExpandedContentOpacity, precision: 2);
    }

    [Fact]
    public void Engine_InterruptibleRetarget_KeepsValuesClampedAndSettles()
    {
        var compact = VisorLayoutCalculator.GetTargetMetrics(VisorVisualState.Compact, VisorStyle.FloatingCapsule);
        var expanded = VisorLayoutCalculator.GetTargetMetrics(VisorVisualState.Expanded, VisorStyle.FloatingCapsule);
        var strip = VisorLayoutCalculator.GetTargetMetrics(VisorVisualState.EdgeStrip, VisorStyle.FloatingCapsule);

        var engine = new VisorSpringEngine(compact);
        engine.SetTarget(expanded);

        for (int i = 0; i < 8; i++)
        {
            engine.Step(1.0 / 60.0);
        }

        engine.SetTarget(strip);
        VisorFrameState frame = engine.CurrentFrame;
        for (int i = 0; i < 240; i++)
        {
            frame = engine.Step(1.0 / 60.0);
            Assert.InRange(frame.Opacity, 0.0, 1.0);
            Assert.InRange(frame.ExpandedContentOpacity, 0.0, 1.0);
            Assert.True(frame.Width >= 0.0);
            Assert.True(frame.Height >= 0.0);
        }

        Assert.True(engine.IsSettled);
        Assert.Equal(strip.Width, frame.Width, precision: 1);
        Assert.Equal(strip.Height, frame.Height, precision: 1);
    }

    [Fact]
    public void Engine_ReduceMotion_SnapsImmediately()
    {
        var compact = VisorLayoutCalculator.GetTargetMetrics(VisorVisualState.Compact, VisorStyle.FlushTopEdge);
        var expanded = VisorLayoutCalculator.GetTargetMetrics(VisorVisualState.Expanded, VisorStyle.FlushTopEdge);

        var engine = new VisorSpringEngine(compact);
        engine.SetTarget(expanded);

        VisorFrameState frame = engine.Step(1.0 / 60.0, reduceMotion: true);

        Assert.True(engine.IsSettled);
        Assert.Equal(expanded.Width, frame.Width);
        Assert.Equal(expanded.Height, frame.Height);
        Assert.Equal(1.0, frame.ExpandedContentOpacity);
    }
}
