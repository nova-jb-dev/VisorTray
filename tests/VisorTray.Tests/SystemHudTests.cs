using VisorTray.Core.Hud;
using Xunit;

namespace VisorTray.Tests;

public sealed class SystemHudTests
{
    [Fact]
    public void VolumeHudSnapshot_FormatsGlyphAndLabelAccurately()
    {
        Assert.Equal("🔇", new VolumeHudSnapshot(0.5f, IsMuted: true).Glyph);
        Assert.Equal("Muted", new VolumeHudSnapshot(0.5f, IsMuted: true).Label);
        Assert.Equal("🔇", new VolumeHudSnapshot(0.0f, IsMuted: false).Glyph);
        Assert.Equal("🔈", new VolumeHudSnapshot(0.2f, IsMuted: false).Glyph);
        Assert.Equal("🔉", new VolumeHudSnapshot(0.5f, IsMuted: false).Glyph);
        Assert.Equal("🔊", new VolumeHudSnapshot(0.85f, IsMuted: false).Glyph);
        Assert.Equal("85%", new VolumeHudSnapshot(0.85f, IsMuted: false).Label);
    }

    [Fact]
    public void VolumeStepCalculator_AdjustsClampsAndUnmutesOnScrollUp()
    {
        var (upLevel, upMuted) = VolumeStepCalculator.ApplyScrollDelta(0.50f, currentlyMuted: true, wheelDelta: 120);
        Assert.Equal(0.54f, upLevel, precision: 2);
        Assert.False(upMuted);

        var (downLevel, downMuted) = VolumeStepCalculator.ApplyScrollDelta(0.02f, currentlyMuted: false, wheelDelta: -120);
        Assert.Equal(0.0f, downLevel, precision: 2);
        Assert.False(downMuted);

        var (clampedHigh, _) = VolumeStepCalculator.ApplyScrollDelta(0.99f, currentlyMuted: false, wheelDelta: 240);
        Assert.Equal(1.0f, clampedHigh, precision: 2);
    }

    [Fact]
    public void PowerStatusEvaluator_IgnoresDesktopAndInitialBaseline_FiresOnPlugAndUnplug()
    {
        var evaluator = new PowerStatusEvaluator();

        // Desktop PC with no battery never fires
        Assert.Null(evaluator.Observe(new PowerStatusSnapshot(HasBattery: false, IsPluggedIn: true, BatteryPercent: 100)));

        // Laptop initial baseline does not fire
        Assert.Null(evaluator.Observe(new PowerStatusSnapshot(HasBattery: true, IsPluggedIn: false, BatteryPercent: 72)));

        // Same state does not fire
        Assert.Null(evaluator.Observe(new PowerStatusSnapshot(HasBattery: true, IsPluggedIn: false, BatteryPercent: 71)));

        // Plugged in -> fires Charging peek
        var plugged = evaluator.Observe(new PowerStatusSnapshot(HasBattery: true, IsPluggedIn: true, BatteryPercent: 71));
        Assert.NotNull(plugged);
        Assert.True(plugged!.Value.IsPluggedIn);
        Assert.Equal("Charging", plugged.Value.Title);
        Assert.Equal("⚡", plugged.Value.Glyph);

        // Unplugged -> fires On Battery peek
        var unplugged = evaluator.Observe(new PowerStatusSnapshot(HasBattery: true, IsPluggedIn: false, BatteryPercent: 75));
        Assert.NotNull(unplugged);
        Assert.False(unplugged!.Value.IsPluggedIn);
        Assert.Equal("On Battery", unplugged.Value.Title);
        Assert.Equal("🔋", unplugged.Value.Glyph);
    }
}
