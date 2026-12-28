using System.Globalization;
using System.Text;
using VisorTray.Core.Abstractions;

namespace VisorTray.Core.Calendar;

/// <summary>
/// Lightweight, zero-dependency RFC 5545 (.ics) parser supporting today's events,
/// folded lines, UTC/local/all-day dates, basic DAILY/WEEKLY recurrences, and meeting link extraction.
/// </summary>
public static class IcsCalendarParser
{
    public static IReadOnlyList<CalendarEvent> ParseEventsForDate(
        string icsContent,
        DateOnly targetLocalDate,
        TimeZoneInfo? localTimeZone = null)
    {
        if (string.IsNullOrWhiteSpace(icsContent))
        {
            return Array.Empty<CalendarEvent>();
        }

        TimeZoneInfo tz = localTimeZone ?? TimeZoneInfo.Local;
        DateTime dayStart = targetLocalDate.ToDateTime(TimeOnly.MinValue);
        DateTime dayEnd = dayStart.AddDays(1);

        var lines = UnfoldLines(icsContent);
        var results = new List<CalendarEvent>();

        bool inEvent = false;
        string? uid = null;
        string? summary = null;
        string? location = null;
        string? description = null;
        string? url = null;
        string? status = null;
        string? rrule = null;
        DateTimeOffset? start = null;
        DateTimeOffset? end = null;
        bool isAllDay = false;

        foreach (string line in lines)
        {
            if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                inEvent = true;
                uid = summary = location = description = url = status = rrule = null;
                start = end = null;
                isAllDay = false;
                continue;
            }

            if (line.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                if (inEvent && start.HasValue && !IsCancelled(status, summary))
                {
                    DateTimeOffset resolvedStart = start.Value;
                    DateTimeOffset resolvedEnd = end ?? (isAllDay ? resolvedStart.AddDays(1) : resolvedStart.AddMinutes(30));
                    if (resolvedEnd < resolvedStart)
                    {
                        resolvedEnd = resolvedStart.AddMinutes(30);
                    }

                    var occurrence = TryMatchOccurrenceForDate(resolvedStart, resolvedEnd, rrule, targetLocalDate, tz, isAllDay);
                    if (occurrence.HasValue)
                    {
                        var (occStart, occEnd) = occurrence.Value;
                        if (occStart.LocalDateTime < dayEnd && occEnd.LocalDateTime > dayStart)
                        {
                            var (joinUrl, platform) = MeetingLinkExtractor.Extract(location, url, description);
                            results.Add(new CalendarEvent(
                                Id: string.IsNullOrWhiteSpace(uid) ? Guid.NewGuid().ToString("N")[..12] : uid,
                                Subject: string.IsNullOrWhiteSpace(summary) ? "(No Title)" : UnescapeText(summary),
                                StartLocal: occStart,
                                EndLocal: occEnd,
                                Location: string.IsNullOrWhiteSpace(location) ? null : UnescapeText(location),
                                JoinUrl: joinUrl,
                                Platform: platform,
                                IsAllDay: isAllDay));
                        }
                    }
                }

                inEvent = false;
                continue;
            }

            if (!inEvent)
            {
                continue;
            }

            int colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            string propHeader = line[..colon];
            string propValue = line[(colon + 1)..];
            string propName = propHeader.Split(';')[0].Trim().ToUpperInvariant();

            switch (propName)
            {
                case "UID":
                    uid = propValue.Trim();
                    break;
                case "SUMMARY":
                    summary = propValue.Trim();
                    break;
                case "LOCATION":
                    location = propValue.Trim();
                    break;
                case "DESCRIPTION":
                case "X-ALT-DESC":
                    description = string.IsNullOrEmpty(description) ? propValue : $"{description}\n{propValue}";
                    break;
                case "URL":
                    url = propValue.Trim();
                    break;
                case "STATUS":
                    status = propValue.Trim();
                    break;
                case "RRULE":
                    rrule = propValue.Trim();
                    break;
                case "DTSTART":
                    if (TryParseIcsDateTime(propHeader, propValue, tz, out DateTimeOffset parsedStart, out bool allDayStart))
                    {
                        start = parsedStart;
                        isAllDay = allDayStart;
                    }
                    break;
                case "DTEND":
                    if (TryParseIcsDateTime(propHeader, propValue, tz, out DateTimeOffset parsedEnd, out _))
                    {
                        end = parsedEnd;
                    }
                    break;
            }
        }

        return results
            .OrderBy(e => e.IsAllDay ? 0 : 1)
            .ThenBy(e => e.StartLocal)
            .ThenBy(e => e.Subject, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static (DateTimeOffset Start, DateTimeOffset End)? TryMatchOccurrenceForDate(
        DateTimeOffset start,
        DateTimeOffset end,
        string? rrule,
        DateOnly targetDate,
        TimeZoneInfo tz,
        bool isAllDay)
    {
        DateTime dayStart = targetDate.ToDateTime(TimeOnly.MinValue);
        DateTime dayEnd = dayStart.AddDays(1);

        if (start.LocalDateTime < dayEnd && end.LocalDateTime > dayStart)
        {
            return (start, end);
        }

        if (string.IsNullOrWhiteSpace(rrule) || DateOnly.FromDateTime(start.LocalDateTime) > targetDate)
        {
            return null;
        }

        var parts = ParseRRule(rrule);
        if (!parts.TryGetValue("FREQ", out string? freq))
        {
            return null;
        }

        if (parts.TryGetValue("UNTIL", out string? untilRaw) &&
            TryParseIcsDateTime("UNTIL", untilRaw, tz, out var untilDto, out _) &&
            DateOnly.FromDateTime(untilDto.LocalDateTime) < targetDate)
        {
            return null;
        }

        int interval = 1;
        if (parts.TryGetValue("INTERVAL", out string? intervalRaw) && int.TryParse(intervalRaw, out int parsedInterval) && parsedInterval > 0)
        {
            interval = parsedInterval;
        }

        TimeSpan duration = end - start;
        DateOnly startDate = DateOnly.FromDateTime(start.LocalDateTime);
        int daysDiff = targetDate.DayNumber - startDate.DayNumber;
        if (daysDiff < 0)
        {
            return null;
        }

        bool matches = false;
        if (freq.Equals("DAILY", StringComparison.OrdinalIgnoreCase))
        {
            matches = daysDiff % interval == 0;
        }
        else if (freq.Equals("WEEKLY", StringComparison.OrdinalIgnoreCase))
        {
            int weeksDiff = daysDiff / 7;
            if (weeksDiff % interval == 0)
            {
                if (parts.TryGetValue("BYDAY", out string? byDay) && !string.IsNullOrWhiteSpace(byDay))
                {
                    string targetCode = DayOfWeekToIcsCode(targetDate.DayOfWeek);
                    matches = byDay.Split(',').Any(d => d.Trim().EndsWith(targetCode, StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    matches = targetDate.DayOfWeek == startDate.DayOfWeek;
                }
            }
        }

        if (!matches)
        {
            return null;
        }

        DateTime occLocal = isAllDay
            ? targetDate.ToDateTime(TimeOnly.MinValue)
            : targetDate.ToDateTime(TimeOnly.FromDateTime(start.LocalDateTime));

        DateTimeOffset occStart = new(occLocal, tz.GetUtcOffset(occLocal));
        return (occStart, occStart + duration);
    }

    private static Dictionary<string, string> ParseRRule(string rrule)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string token in rrule.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = token.IndexOf('=');
            if (eq > 0 && eq < token.Length - 1)
            {
                map[token[..eq].Trim()] = token[(eq + 1)..].Trim();
            }
        }

        return map;
    }

    private static string DayOfWeekToIcsCode(DayOfWeek dow) => dow switch
    {
        DayOfWeek.Monday => "MO",
        DayOfWeek.Tuesday => "TU",
        DayOfWeek.Wednesday => "WE",
        DayOfWeek.Thursday => "TH",
        DayOfWeek.Friday => "FR",
        DayOfWeek.Saturday => "SA",
        _ => "SU"
    };

    private static bool TryParseIcsDateTime(
        string propHeader,
        string value,
        TimeZoneInfo localTz,
        out DateTimeOffset result,
        out bool isAllDay)
    {
        result = default;
        isAllDay = false;
        string v = value.Trim();

        if (propHeader.Contains("VALUE=DATE", StringComparison.OrdinalIgnoreCase) || v.Length == 8)
        {
            if (DateTime.TryParseExact(v, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dateOnly))
            {
                isAllDay = true;
                result = new DateTimeOffset(dateOnly, localTz.GetUtcOffset(dateOnly));
                return true;
            }
        }

        if (v.EndsWith('Z') &&
            DateTime.TryParseExact(v, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime utcDt))
        {
            DateTime localDt = TimeZoneInfo.ConvertTimeFromUtc(utcDt, localTz);
            result = new DateTimeOffset(localDt, localTz.GetUtcOffset(localDt));
            return true;
        }

        if (DateTime.TryParseExact(v, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime floatingDt))
        {
            result = new DateTimeOffset(floatingDt, localTz.GetUtcOffset(floatingDt));
            return true;
        }

        return false;
    }

    private static bool IsCancelled(string? status, string? summary)
    {
        if (!string.IsNullOrWhiteSpace(status) && status.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(summary) &&
            (summary.StartsWith("Canceled:", StringComparison.OrdinalIgnoreCase) ||
             summary.StartsWith("Cancelled:", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    private static List<string> UnfoldLines(string content)
    {
        var rawLines = content.Replace("\r\n", "\n").Split('\n');
        var unfolded = new List<string>(rawLines.Length);
        var current = new StringBuilder();

        foreach (string line in rawLines)
        {
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t'))
            {
                current.Append(line.AsSpan(1));
            }
            else
            {
                if (current.Length > 0)
                {
                    unfolded.Add(current.ToString());
                    current.Clear();
                }

                current.Append(line);
            }
        }

        if (current.Length > 0)
        {
            unfolded.Add(current.ToString());
        }

        return unfolded;
    }

    private static string UnescapeText(string raw) =>
        raw.Replace(@"\n", "\n")
           .Replace(@"\N", "\n")
           .Replace(@"\,", ",")
           .Replace(@"\;", ";")
           .Replace(@"\\", @"\");
}
