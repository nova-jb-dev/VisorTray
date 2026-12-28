using VisorTray.Core.Settings;
using VisorTray.Core.Visor;
using Xunit;

namespace VisorTray.Tests;

public sealed class VisorStateMachineTests
{
    [Fact]
    public void CompactMode_TransitionsHoverPinCollapseCleanly()
    {
        var sm = new VisorStateMachine(VisorIdleMode.CompactPill);
        Assert.Equal(VisorVisualState.Compact, sm.CurrentState);

        sm.SetHovered(true);
        Assert.Equal(VisorVisualState.Peek, sm.CurrentState);

        sm.SetHovered(false);
        Assert.Equal(VisorVisualState.Compact, sm.CurrentState);

        sm.PinExpanded();
        Assert.Equal(VisorVisualState.Expanded, sm.CurrentState);
        Assert.True(sm.IsPinnedExpanded);

        sm.Collapse();
        Assert.Equal(VisorVisualState.Compact, sm.CurrentState);
        Assert.False(sm.IsPinnedExpanded);
    }

    [Fact]
    public void AutoHideMode_ReturnsToEdgeStripAfterHoverOrHotkey()
    {
        var sm = new VisorStateMachine(VisorIdleMode.AutoHideEdgeStrip);
        Assert.Equal(VisorVisualState.EdgeStrip, sm.CurrentState);

        sm.SetHovered(true);
        Assert.Equal(VisorVisualState.Peek, sm.CurrentState);

        sm.SetHovered(false);
        Assert.Equal(VisorVisualState.EdgeStrip, sm.CurrentState);

        sm.TogglePinnedExpanded();
        Assert.Equal(VisorVisualState.Expanded, sm.CurrentState);

        sm.TogglePinnedExpanded();
        Assert.Equal(VisorVisualState.EdgeStrip, sm.CurrentState);
    }

    [Fact]
    public void FullscreenAutoHide_HidesEvenWhenExpanded_AndRestoresIdleOnExit()
    {
        var sm = new VisorStateMachine(VisorIdleMode.CompactPill);
        sm.PinExpanded();
        Assert.Equal(VisorVisualState.Expanded, sm.CurrentState);

        sm.SetFullscreenHidden(true);
        Assert.Equal(VisorVisualState.Hidden, sm.CurrentState);
        Assert.False(sm.IsPinnedExpanded);

        sm.SetFullscreenHidden(false);
        Assert.Equal(VisorVisualState.Compact, sm.CurrentState);
    }

    [Fact]
    public void SwitchingIdleModeLive_UpdatesIdleStateImmediately()
    {
        var sm = new VisorStateMachine(VisorIdleMode.CompactPill);
        Assert.Equal(VisorVisualState.Compact, sm.CurrentState);

        sm.SetIdleMode(VisorIdleMode.AutoHideEdgeStrip);
        Assert.Equal(VisorVisualState.EdgeStrip, sm.CurrentState);

        sm.SetIdleMode(VisorIdleMode.CompactPill);
        Assert.Equal(VisorVisualState.Compact, sm.CurrentState);
    }
}
