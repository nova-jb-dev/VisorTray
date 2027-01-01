using VisorTray.Core.Notifications;
using Xunit;

namespace VisorTray.Tests;

public sealed class NotificationPingPolicyTests
{
    [Fact]
    public void Suppressed_WhenPingDisabledOrFocusAssistOrFullscreen()
    {
        var policy = new NotificationPingPolicy();
        var note = new IncomingNotification("Microsoft Teams", "Alex", "Ready for standup?", DateTimeOffset.UtcNow);

        var disabled = policy.Evaluate(note, enableNotificationPing: false, enableNotificationPeek: true, privacyMode: false, isSuppressedByFullscreenOrFocusAssist: false, isVisorExpanded: false, isBusyWithInteractivePeek: false);
        Assert.Equal(NotificationPingMode.None, disabled.Mode);

        var focusAssist = policy.Evaluate(note, enableNotificationPing: true, enableNotificationPeek: true, privacyMode: false, isSuppressedByFullscreenOrFocusAssist: true, isVisorExpanded: false, isBusyWithInteractivePeek: false);
        Assert.Equal(NotificationPingMode.None, focusAssist.Mode);
    }

    [Fact]
    public void ReturnsPeekAndPulse_WhenBothEnabled_AndPulseOnly_WhenPeekDisabledOrExpanded()
    {
        var policy = new NotificationPingPolicy();
        DateTimeOffset t0 = new(2027, 1, 1, 13, 0, 0, TimeSpan.Zero);

        var peekAndPulse = policy.Evaluate(
            new IncomingNotification("Microsoft Teams", "Alex", "Ready for standup?", t0),
            enableNotificationPing: true,
            enableNotificationPeek: true,
            privacyMode: false,
            isSuppressedByFullscreenOrFocusAssist: false,
            isVisorExpanded: false,
            isBusyWithInteractivePeek: false);

        Assert.Equal(NotificationPingMode.PeekAndPulse, peekAndPulse.Mode);
        Assert.Equal("Alex", peekAndPulse.DisplayTitle);
        Assert.Equal("Microsoft Teams · Ready for standup?", peekAndPulse.DisplaySubtitle);
        Assert.Equal("💬", peekAndPulse.Glyph);

        var pulseOnly = policy.Evaluate(
            new IncomingNotification("Outlook", "Invoice #123", "Attached PDF", t0.AddSeconds(5)),
            enableNotificationPing: true,
            enableNotificationPeek: false,
            privacyMode: false,
            isSuppressedByFullscreenOrFocusAssist: false,
            isVisorExpanded: false,
            isBusyWithInteractivePeek: false);

        Assert.Equal(NotificationPingMode.PulseOnly, pulseOnly.Mode);
        Assert.Equal("✉", pulseOnly.Glyph);

        // When visor is already expanded, downgrade PeekAndPulse to PulseOnly so it never hijacks open tabs
        var expanded = policy.Evaluate(
            new IncomingNotification("Discord", "New DM", "Hello!", t0.AddSeconds(10)),
            enableNotificationPing: true,
            enableNotificationPeek: true,
            privacyMode: false,
            isSuppressedByFullscreenOrFocusAssist: false,
            isVisorExpanded: true,
            isBusyWithInteractivePeek: false);

        Assert.Equal(NotificationPingMode.PulseOnly, expanded.Mode);
    }

    [Fact]
    public void PrivacyMode_MasksNotificationTitleAndBody()
    {
        var policy = new NotificationPingPolicy();
        var note = new IncomingNotification("Slack", "Secret Project", "Password reset code 123456", DateTimeOffset.UtcNow);

        var decision = policy.Evaluate(note, true, true, privacyMode: true, false, false, false);

        Assert.Equal(NotificationPingMode.PeekAndPulse, decision.Mode);
        Assert.Equal("New notification", decision.DisplayTitle);
        Assert.DoesNotContain("Secret", decision.DisplayTitle);
        Assert.DoesNotContain("123456", decision.DisplaySubtitle);
        Assert.Equal("🔔", decision.Glyph);
    }

    [Fact]
    public void CoalescesRapidBurstsWithinCooldownWindow_AndAllowsAfterCooldown()
    {
        var policy = new NotificationPingPolicy();
        DateTimeOffset t0 = new(2027, 1, 1, 13, 0, 0, TimeSpan.Zero);

        var first = policy.Evaluate(new IncomingNotification("Discord", "Msg 1", "Hi", t0), true, true, false, false, false, false);
        var burst1 = policy.Evaluate(new IncomingNotification("Discord", "Msg 2", "Are you there?", t0.AddMilliseconds(400)), true, true, false, false, false, false);
        var burst2 = policy.Evaluate(new IncomingNotification("Discord", "Msg 3", "Ping", t0.AddSeconds(1.5)), true, true, false, false, false, false);
        var afterCooldown = policy.Evaluate(new IncomingNotification("Discord", "Msg 4", "Later", t0.AddSeconds(3.0)), true, true, false, false, false, false);

        Assert.Equal(NotificationPingMode.PeekAndPulse, first.Mode);
        Assert.Equal(NotificationPingMode.None, burst1.Mode);
        Assert.Equal(NotificationPingMode.None, burst2.Mode);
        Assert.Equal(NotificationPingMode.PeekAndPulse, afterCooldown.Mode);
    }
}
