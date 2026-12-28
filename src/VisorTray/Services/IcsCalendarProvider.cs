using System.IO;
using System.Net.Http;
using VisorTray.Core.Abstractions;
using VisorTray.Core.Calendar;

namespace VisorTray.Services;

/// <summary>
/// Optional fallback calendar provider reading a local .ics file (100% offline)
/// or an explicitly user-configured .ics URL.
/// </summary>
internal sealed class IcsCalendarProvider : ICalendarProvider
{
    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    private string? _source;

    public string ProviderName => "ICS Calendar";
    public bool IsAvailable { get; private set; }
    public string LastStatusMessage { get; private set; } = "No .ics path configured";

    public void Configure(string? pathOrUrl)
    {
        _source = string.IsNullOrWhiteSpace(pathOrUrl) ? null : pathOrUrl.Trim();
        IsAvailable = !string.IsNullOrWhiteSpace(_source);
        LastStatusMessage = IsAvailable ? "ICS source configured" : "No .ics path configured";
    }

    public async Task<IReadOnlyList<CalendarEvent>> GetTodayEventsAsync(
        DateOnly localDate,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_source))
        {
            IsAvailable = false;
            LastStatusMessage = "No .ics path configured";
            return Array.Empty<CalendarEvent>();
        }

        try
        {
            string? content = null;

            if (Uri.TryCreate(_source, UriKind.Absolute, out Uri? uri) &&
                (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
                 uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)))
            {
                content = await SharedHttp.GetStringAsync(uri, cancellationToken);
            }
            else if (File.Exists(_source))
            {
                content = await File.ReadAllTextAsync(_source, cancellationToken);
            }
            else
            {
                IsAvailable = false;
                LastStatusMessage = "ICS file not found";
                return Array.Empty<CalendarEvent>();
            }

            IsAvailable = true;
            LastStatusMessage = "Loaded from ICS";
            return IcsCalendarParser.ParseEventsForDate(content, localDate);
        }
        catch (Exception ex)
        {
            IsAvailable = false;
            LastStatusMessage = "Unable to read ICS calendar";
            CrashLogger.Log("Calendar.ICS", ex);
            return Array.Empty<CalendarEvent>();
        }
    }
}
