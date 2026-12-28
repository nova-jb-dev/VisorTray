using System.Windows.Threading;
using VisorTray.Core.Abstractions;
using VisorTray.Core.Calendar;
using VisorTray.Core.Settings;

namespace VisorTray.Services;

internal sealed class CalendarCoordinatorService : IDisposable
{
    private readonly ClassicOutlookCalendarProvider _outlookProvider = new();
    private readonly IcsCalendarProvider _icsProvider = new();
    private readonly PreMeetingAlertTracker _alertTracker = new();
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _tickTimer;

    private CalendarProviderMode _providerMode = CalendarProviderMode.ClassicOutlook;
    private bool _enabled = true;
    private int _alertLeadMinutes = 5;
    private DateOnly _lastDay = DateOnly.FromDateTime(DateTime.Now);
    private bool _isRefreshing;
    private bool _disposed;

    public IReadOnlyList<CalendarEvent> TodayEvents { get; private set; } = Array.Empty<CalendarEvent>();
    public CalendarScheduleSummary Summary { get; private set; } = new(null, null, null, null, false);
    public bool IsProviderAvailable { get; private set; }
    public string ActiveProviderLabel { get; private set; } = "Classic Outlook";
    public string StatusMessage { get; private set; } = "Loading calendar…";

    public event EventHandler? CalendarUpdated;
    public event EventHandler<CalendarEvent>? PreMeetingAlertTriggered;

    public CalendarCoordinatorService()
    {
        _refreshTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(60)
        };
        _refreshTimer.Tick += (_, _) => _ = RefreshNowAsync();

        _tickTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(20)
        };
        _tickTimer.Tick += (_, _) => ReevaluateSchedule(fireAlerts: true);
    }

    public void Configure(VisorSettings settings, bool refreshImmediately = true)
    {
        _enabled = settings.EnableCalendar && settings.CalendarProvider != CalendarProviderMode.Disabled;
        _providerMode = settings.CalendarProvider;
        _alertLeadMinutes = settings.PreMeetingAlertMinutes;
        _icsProvider.Configure(settings.IcsSourcePathOrUrl);

        if (_enabled)
        {
            if (!_refreshTimer.IsEnabled) _refreshTimer.Start();
            if (!_tickTimer.IsEnabled) _tickTimer.Start();
            if (refreshImmediately)
            {
                _ = RefreshNowAsync();
            }
        }
        else
        {
            _refreshTimer.Stop();
            _tickTimer.Stop();
            TodayEvents = Array.Empty<CalendarEvent>();
            Summary = new CalendarScheduleSummary(null, null, null, null, false);
            IsProviderAvailable = false;
            ActiveProviderLabel = "Disabled";
            StatusMessage = "Calendar integration is turned off";
            CalendarUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task RefreshNowAsync()
    {
        if (_disposed || !_enabled || _isRefreshing)
        {
            return;
        }

        _isRefreshing = true;
        try
        {
            DateOnly today = DateOnly.FromDateTime(DateTime.Now);
            if (today != _lastDay)
            {
                _lastDay = today;
                _alertTracker.Reset();
            }

            IReadOnlyList<CalendarEvent> events = Array.Empty<CalendarEvent>();

            if (_providerMode == CalendarProviderMode.ClassicOutlook)
            {
                events = await _outlookProvider.GetTodayEventsAsync(today);
                if (_outlookProvider.IsAvailable)
                {
                    IsProviderAvailable = true;
                    ActiveProviderLabel = _outlookProvider.ProviderName;
                    StatusMessage = _outlookProvider.LastStatusMessage;
                }
                else if (_icsProvider.IsAvailable)
                {
                    // Seamless fallback to local .ics when Classic Outlook is closed
                    events = await _icsProvider.GetTodayEventsAsync(today);
                    IsProviderAvailable = _icsProvider.IsAvailable;
                    ActiveProviderLabel = "ICS Fallback";
                    StatusMessage = _icsProvider.LastStatusMessage;
                }
                else
                {
                    IsProviderAvailable = false;
                    ActiveProviderLabel = "Outlook Closed";
                    StatusMessage = _outlookProvider.LastStatusMessage;
                }
            }
            else if (_providerMode == CalendarProviderMode.IcsFallback)
            {
                events = await _icsProvider.GetTodayEventsAsync(today);
                IsProviderAvailable = _icsProvider.IsAvailable;
                ActiveProviderLabel = _icsProvider.ProviderName;
                StatusMessage = _icsProvider.LastStatusMessage;
            }

            TodayEvents = events;
            ReevaluateSchedule(fireAlerts: true);
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private void ReevaluateSchedule(bool fireAlerts)
    {
        if (_disposed)
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.Now;
        Summary = CalendarScheduleEvaluator.Evaluate(TodayEvents, now);
        CalendarUpdated?.Invoke(this, EventArgs.Empty);

        if (fireAlerts && _enabled)
        {
            CalendarEvent? alert = _alertTracker.CheckForAlert(TodayEvents, now, _alertLeadMinutes);
            if (alert is not null)
            {
                PreMeetingAlertTriggered?.Invoke(this, alert);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _refreshTimer.Stop();
        _tickTimer.Stop();
    }
}
