using VisorTray.Core.Abstractions;

namespace VisorTray.Core.Calendar;

public sealed record CalendarScheduleSummary(
    CalendarEvent? OngoingEvent,
    CalendarEvent? NextUpcomingEvent,
    CalendarEvent? HighlightedEvent,
    string? CompactBadgeText,
    bool IsHighlightOngoing);

public static class CalendarScheduleEvaluator
{
    public static readonly TimeSpan CompactCountdownLeadWindow = TimeSpan.FromMinutes(60);

    public static CalendarScheduleSummary Evaluate(
        IReadOnlyList<CalendarEvent> todayEvents,
        DateTimeOffset nowLocal)
    {
        var timed = todayEvents
            .Where(e => !e.IsAllDay)
            .OrderBy(e => e.StartLocal)
            .ToList();

        CalendarEvent? ongoing = timed.FirstOrDefault(e => e.StartLocal <= nowLocal && e.EndLocal > nowLocal);
        CalendarEvent? upcoming = timed.FirstOrDefault(e => e.StartLocal > nowLocal);

        CalendarEvent? highlighted = ongoing ?? upcoming;
        bool isOngoing = ongoing is not null;
        string? compactBadge = null;

        if (ongoing is not null)
        {
            compactBadge = $"{TrimSubject(ongoing.Subject, 16)} · Now";
        }
        else if (upcoming is not null)
        {
            TimeSpan until = upcoming.StartLocal - nowLocal;
            if (until <= CompactCountdownLeadWindow)
            {
                compactBadge = $"{TrimSubject(upcoming.Subject, 16)} · {FormatCountdownShort(until)}";
            }
        }

        return new CalendarScheduleSummary(ongoing, upcoming, highlighted, compactBadge, isOngoing);
    }

    public static string FormatCountdownShort(TimeSpan until)
    {
        if (until <= TimeSpan.Zero)
        {
            return "Now";
        }

        int totalMinutes = (int)Math.Ceiling(until.TotalMinutes);
        if (totalMinutes <= 1)
        {
            return "1m";
        }

        if (totalMinutes < 60)
        {
            return $"{totalMinutes}m";
        }

        int hours = totalMinutes / 60;
        int mins = totalMinutes % 60;
        return mins == 0 ? $"{hours}h" : $"{hours}h {mins}m";
    }

    public static string FormatEventTimeRange(CalendarEvent ev)
    {
        if (ev.IsAllDay)
        {
            return "All day";
        }

        return $"{ev.StartLocal:HH:mm} – {ev.EndLocal:HH:mm}";
    }

    public static (string Label, string AccentHex) GetPlatformDisplay(MeetingPlatform platform) => platform switch
    {
        MeetingPlatform.Teams => ("Teams", "#7B83EB"),
        MeetingPlatform.Zoom => ("Zoom", "#2D8CFF"),
        MeetingPlatform.GoogleMeet => ("Meet", "#34D399"),
        MeetingPlatform.Webex => ("Webex", "#22D3EE"),
        _ => ("Join", "#38BDF8")
    };

    private static string TrimSubject(string subject, int maxLength)
    {
        string clean = subject.Trim();
        return clean.Length <= maxLength ? clean : clean[..(maxLength - 1)].TrimEnd() + "…";
    }
}

public sealed class PreMeetingAlertTracker
{
    private readonly HashSet<string> _alertedKeys = new(StringComparer.OrdinalIgnoreCase);

    public CalendarEvent? CheckForAlert(
        IReadOnlyList<CalendarEvent> todayEvents,
        DateTimeOffset nowLocal,
        int alertLeadMinutes)
    {
        if (alertLeadMinutes <= 0)
        {
            return null;
        }

        TimeSpan lead = TimeSpan.FromMinutes(alertLeadMinutes);

        foreach (var ev in todayEvents.Where(e => !e.IsAllDay).OrderBy(e => e.StartLocal))
        {
            TimeSpan until = ev.StartLocal - nowLocal;
            if (until > TimeSpan.Zero && until <= lead)
            {
                string key = $"{ev.Id}|{ev.StartLocal:O}";
                if (_alertedKeys.Add(key))
                {
                    return ev;
                }
            }
        }

        return null;
    }

    public void Reset() => _alertedKeys.Clear();
}
