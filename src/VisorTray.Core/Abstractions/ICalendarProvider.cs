using System.Text.RegularExpressions;

namespace VisorTray.Core.Abstractions;

public enum MeetingPlatform
{
    None,
    Teams,
    Zoom,
    GoogleMeet,
    Webex,
    Other
}

public sealed record CalendarEvent(
    string Id,
    string Subject,
    DateTimeOffset StartLocal,
    DateTimeOffset EndLocal,
    string? Location = null,
    Uri? JoinUrl = null,
    MeetingPlatform Platform = MeetingPlatform.None,
    bool IsAllDay = false);

public interface ICalendarProvider
{
    string ProviderName { get; }
    bool IsAvailable { get; }
    Task<IReadOnlyList<CalendarEvent>> GetTodayEventsAsync(DateOnly localDate, CancellationToken cancellationToken = default);
}

public static partial class MeetingLinkExtractor
{
    private static readonly (MeetingPlatform Platform, Regex Pattern)[] Matchers =
    [
        (MeetingPlatform.Teams, TeamsRegex()),
        (MeetingPlatform.Zoom, ZoomRegex()),
        (MeetingPlatform.GoogleMeet, GoogleMeetRegex()),
        (MeetingPlatform.Webex, WebexRegex())
    ];

    public static (Uri? JoinUrl, MeetingPlatform Platform) Extract(params string?[] fields)
    {
        foreach (string? field in fields)
        {
            if (string.IsNullOrWhiteSpace(field))
            {
                continue;
            }

            foreach (var (platform, regex) in Matchers)
            {
                Match match = regex.Match(field);
                if (match.Success)
                {
                    string raw = match.Value.TrimEnd('.', ',', ';', ')', ']', '>', '"', '\'');
                    if (Uri.TryCreate(raw, UriKind.Absolute, out Uri? uri))
                    {
                        return (uri, platform);
                    }
                }
            }
        }

        return (null, MeetingPlatform.None);
    }

    [GeneratedRegex(@"https://(?:teams\.microsoft\.com/l/meetup-join/[^\s<>""']+|teams\.live\.com/meet/[^\s<>""']+)", RegexOptions.IgnoreCase)]
    private static partial Regex TeamsRegex();

    [GeneratedRegex(@"https://(?:[\w-]+\.)?zoom\.us/(?:j|my|w)/[^\s<>""']+", RegexOptions.IgnoreCase)]
    private static partial Regex ZoomRegex();

    [GeneratedRegex(@"https://meet\.google\.com/[a-z]{3}-[a-z]{4}-[a-z]{3}(?:\?[^\s<>""']*)?", RegexOptions.IgnoreCase)]
    private static partial Regex GoogleMeetRegex();

    [GeneratedRegex(@"https://[\w-]+\.webex\.com/(?:[\w-]+/)?(?:j\.php|meet|join)[^\s<>""']*", RegexOptions.IgnoreCase)]
    private static partial Regex WebexRegex();
}
