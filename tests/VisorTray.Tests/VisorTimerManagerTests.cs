using VisorTray.Core.Omnisearch;
using VisorTray.Core.Settings;
using VisorTray.Core.Timers;
using Xunit;

namespace VisorTray.Tests;

public sealed class VisorTimerManagerTests
{
    [Theory]
    [InlineData("timer 10m", 600, "Timer")]
    [InlineData("timer 25m focus", 1500, "Focus")]
    [InlineData("timer 1h 30m standup", 5400, "Standup")]
    [InlineData("timer 1h30m", 5400, "Timer")]
    [InlineData("timer 45s tea", 45, "Tea")]
    [InlineData("timer 1:30 stretch", 90, "Stretch")]
    [InlineData("timer 1:05:00 build", 3900, "Build")]
    [InlineData("timer 5 break", 300, "Break")]
    [InlineData("t 2m coffee", 120, "Coffee")]
    public void TryParseCommand_ParsesNaturalDurationsAndLabels(
        string command,
        int expectedSeconds,
        string expectedLabel)
    {
        Assert.True(VisorTimerManager.TryParseCommand(command, out ParsedTimerSpec spec));
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), spec.Duration);
        Assert.Equal(expectedLabel, spec.Label);
    }

    [Theory]
    [InlineData("timer")]
    [InlineData("timer 0m")]
    [InlineData("timer abc")]
    [InlineData("not a timer 10m")]
    public void TryParseCommand_RejectsInvalidInputs(string command)
    {
        Assert.False(VisorTimerManager.TryParseCommand(command, out _));
    }

    [Fact]
    public void Lifecycle_StartPauseResumeAddTimeAndComplete()
    {
        var mgr = new VisorTimerManager();
        var t0 = new DateTimeOffset(2026, 12, 28, 18, 0, 0, TimeSpan.Zero);

        Assert.False(mgr.HasRunningTimers);

        VisorTimerSnapshot started = mgr.StartTimer(TimeSpan.FromSeconds(60), "Focus", t0);
        Assert.True(mgr.HasRunningTimers);
        Assert.Equal("Focus", started.Label);

        // 20s elapsed -> 40s left
        VisorTimerSnapshot mid = mgr.GetPrimaryTimer(t0.AddSeconds(20))!;
        Assert.Equal(TimeSpan.FromSeconds(40), mid.Remaining);

        // Pause at t+20s -> stops running loop, freezes remaining at 40s even 5 minutes later
        Assert.True(mgr.TogglePause(started.Id, t0.AddSeconds(20)));
        Assert.False(mgr.HasRunningTimers);
        Assert.True(mgr.HasAnyTimers);
        Assert.Equal(TimeSpan.FromSeconds(40), mgr.GetPrimaryTimer(t0.AddMinutes(5))!.Remaining);

        // Resume at t+5m -> ends at t+5m40s
        Assert.True(mgr.TogglePause(started.Id, t0.AddMinutes(5)));
        Assert.True(mgr.HasRunningTimers);

        // Add 20s -> ends at t+6m00s
        Assert.True(mgr.AddTime(started.Id, TimeSpan.FromSeconds(20), t0.AddMinutes(5)));
        Assert.Empty(mgr.Tick(t0.AddMinutes(5).AddSeconds(59)));

        // Reaches completion at t+6m00s -> removed and returned in completed list
        IReadOnlyList<VisorTimerSnapshot> done = mgr.Tick(t0.AddMinutes(6));
        Assert.Single(done);
        Assert.Equal("Focus", done[0].Label);
        Assert.False(mgr.HasAnyTimers);
        Assert.False(mgr.HasRunningTimers);
    }

    [Fact]
    public void Formatting_DisplaysCleanCountdownAndShortDuration()
    {
        Assert.Equal("10:00", VisorTimerManager.FormatCountdown(TimeSpan.FromMinutes(10)));
        Assert.Equal("09:59", VisorTimerManager.FormatCountdown(TimeSpan.FromSeconds(598.4)));
        Assert.Equal("1:05:00", VisorTimerManager.FormatCountdown(new TimeSpan(1, 5, 0)));
        Assert.Equal("25m", VisorTimerManager.FormatDurationShort(TimeSpan.FromMinutes(25)));
        Assert.Equal("1h 30m", VisorTimerManager.FormatDurationShort(TimeSpan.FromMinutes(90)));
        Assert.Equal("45s", VisorTimerManager.FormatDurationShort(TimeSpan.FromSeconds(45)));
    }

    [Fact]
    public void OmnisearchEngine_IntegratesTimerStartListPauseAndStopCommands()
    {
        var engine = new OmnisearchEngine();
        var active = new[]
        {
            new VisorTimerSnapshot("tmr-1", "Focus", TimeSpan.FromMinutes(25), TimeSpan.FromMinutes(12), IsPaused: false)
        };

        var startRes = engine.Search(new OmnisearchContext("timer 10m tea", OmnisearchWebEngine.Google, [], [], false));
        Assert.Equal(OmnisearchActionType.StartTimer, startRes[0].ActionType);
        Assert.Equal("600|Tea", startRes[0].Payload);

        var stopRes = engine.Search(new OmnisearchContext("stop timer", OmnisearchWebEngine.Google, [], [], false, active));
        Assert.Equal(OmnisearchActionType.CancelAllTimers, stopRes[0].ActionType);

        var listRes = engine.Search(new OmnisearchContext("timers", OmnisearchWebEngine.Google, [], [], false, active));
        Assert.Equal(OmnisearchActionType.ToggleTimerPause, listRes[0].ActionType);
        Assert.Contains("12:00", listRes[0].Title);
    }
}
