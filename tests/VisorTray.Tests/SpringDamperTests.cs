using VisorTray.Core.Physics;
using Xunit;

namespace VisorTray.Tests;

public sealed class SpringDamperTests
{
    [Fact]
    public void Step_ConvergesAndSettlesAtTarget()
    {
        var spring = new SpringDamper(initialValue: 0.0, SpringParameters.Snappy)
        {
            Target = 320.0
        };

        for (int i = 0; i < 240; i++)
        {
            spring.Step(1.0 / 60.0);
        }

        Assert.True(spring.IsSettled);
        Assert.Equal(320.0, spring.Position);
        Assert.Equal(0.0, spring.Velocity);
    }

    [Fact]
    public void Step_WithReduceMotion_SnapsImmediately()
    {
        var spring = new SpringDamper(initialValue: 40.0)
        {
            Target = 420.0
        };

        double position = spring.Step(1.0 / 60.0, reduceMotion: true);

        Assert.Equal(420.0, position);
        Assert.True(spring.IsSettled);
    }

    [Fact]
    public void Step_InterruptibleRetargeting_RemainsFiniteAndConverges()
    {
        var spring = new SpringDamper(initialValue: 180.0, SpringParameters.Smooth)
        {
            Target = 480.0
        };

        // Advance mid-flight
        for (int i = 0; i < 10; i++)
        {
            spring.Step(1.0 / 60.0);
        }

        Assert.False(spring.IsSettled);

        // Interrupt and reverse target
        spring.Target = 180.0;
        for (int i = 0; i < 240; i++)
        {
            double pos = spring.Step(1.0 / 60.0);
            Assert.False(double.IsNaN(pos));
            Assert.False(double.IsInfinity(pos));
        }

        Assert.True(spring.IsSettled);
        Assert.Equal(180.0, spring.Position);
    }

    [Fact]
    public void Step_HandlesLargeFrameSpikeWithoutDiverging()
    {
        var spring = new SpringDamper(initialValue: 0.0, SpringParameters.Snappy)
        {
            Target = 100.0
        };

        double pos = spring.Step(deltaSeconds: 5.0);

        Assert.False(double.IsNaN(pos));
        Assert.False(double.IsInfinity(pos));
        Assert.InRange(pos, 0.0, 150.0);
    }
}
