using VisorTray.Core.Abstractions;
using VisorTray.Core.Calendar;
using Xunit;

namespace VisorTray.Tests;

public sealed class CalendarTests
{
    [Fact]
    public void IcsCalendarParser_ParsesFoldedLinesLinksRecurrenceAndSkipsCancelled()
    {
        const string ics = """
            BEGIN:VCALENDAR
            VERSION:2.0
            BEGIN:VEVENT
            UID:standup-1
            SUMMARY:Daily Standup
            DTSTART:20261221T093000
            DTEND:20261221T094500
            RRULE:FREQ=DAILY
            DESCRIPTION:Join Microsoft Teams Meeting\nhttps://teams.microsoft.com/l/me
             etup-join/19%3ameeting_daily123/0
            END:VEVENT
            BEGIN:VEVENT
            UID:cancelled-1
            SUMMARY:Canceled: Old Sync
            STATUS:CANCELLED
            DTSTART:20261228T100000
            DTEND:20261228T103000
            END:VEVENT
            BEGIN:VEVENT
            UID:zoom-1
            SUMMARY:Design Review
            DTSTART:20261228T150000
            DTEND:20261228T160000
            LOCATION:https://acme.zoom.us/j/987654321
            END:VEVENT
            BEGIN:VEVENT
            UID:holiday-1
            SUMMARY:Company Holiday
            DTSTART;VALUE=DATE:20261228
            DTEND;VALUE=DATE:20261229
            END:VEVENT
            END:VCALENDAR
            """;

        var events = IcsCalendarParser.ParseEventsForDate(ics, new DateOnly(2026, 12, 28), TimeZoneInfo.Utc);

        Assert.Equal(3, events.Count);

        var holiday = Assert.Single(events, e => e.Id == "holiday-1");
        Assert.True(holiday.IsAllDay);

        var standup = Assert.Single(events, e => e.Id == "standup-1");
        Assert.Equal(MeetingPlatform.Teams, standup.Platform);
        Assert.Equal("https://teams.microsoft.com/l/meetup-join/19%3ameeting_daily123/0", standup.JoinUrl?.AbsoluteUri);

        var review = Assert.Single(events, e => e.Id == "zoom-1");
        Assert.Equal(MeetingPlatform.Zoom, review.Platform);
        Assert.Equal("https://acme.zoom.us/j/987654321", review.JoinUrl?.AbsoluteUri);
    }

    [Fact]
    public void CalendarScheduleEvaluator_ComputesCompactCountdownAndOngoingBadges()
    {
        var baseTime = new DateTimeOffset(2026, 12, 28, 14, 0, 0, TimeSpan.Zero);
        var standup = new CalendarEvent(
            "1",
            "Standup",
            baseTime.AddMinutes(5),
            baseTime.AddMinutes(30),
            Platform: MeetingPlatform.Teams);

        var farMeeting = new CalendarEvent(
            "2",
            "Late Sync",
            baseTime.AddHours(3),
            baseTime.AddHours(4));

        // 5 minutes before Standup
        var soon = CalendarScheduleEvaluator.Evaluate([standup, farMeeting], baseTime);
        Assert.Equal("Standup · 5m", soon.CompactBadgeText);
        Assert.False(soon.IsHighlightOngoing);

        // During Standup
        var live = CalendarScheduleEvaluator.Evaluate([standup, farMeeting], baseTime.AddMinutes(10));
        Assert.Equal("Standup · Now", live.CompactBadgeText);
        Assert.True(live.IsHighlightOngoing);

        // After Standup, next meeting is > 60m away -> compact pill stays uncluttered
        var quiet = CalendarScheduleEvaluator.Evaluate([standup, farMeeting], baseTime.AddMinutes(40));
        Assert.Null(quiet.CompactBadgeText);
        Assert.Equal("2", quiet.NextUpcomingEvent?.Id);
    }

    [Fact]
    public void PreMeetingAlertTracker_FiresOncePerMeetingInLeadWindow()
    {
        var tracker = new PreMeetingAlertTracker();
        var start = new DateTimeOffset(2026, 12, 28, 15, 0, 0, TimeSpan.Zero);
        var meeting = new CalendarEvent("m1", "Client Call", start, start.AddMinutes(30));

        // 10m before -> outside 5m window
        Assert.Null(tracker.CheckForAlert([meeting], start.AddMinutes(-10), alertLeadMinutes: 5));

        // 4m before -> fires once
        var alert = tracker.CheckForAlert([meeting], start.AddMinutes(-4), alertLeadMinutes: 5);
        Assert.NotNull(alert);
        Assert.Equal("m1", alert!.Id);

        // 2m before -> does NOT re-fire for same meeting
        Assert.Null(tracker.CheckForAlert([meeting], start.AddMinutes(-2), alertLeadMinutes: 5));
    }
}
