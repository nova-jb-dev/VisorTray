using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using VisorTray.Core.Abstractions;

namespace VisorTray.Services;

/// <summary>
/// 100% local Classic Outlook desktop COM/MAPI calendar provider.
/// Attaches ONLY to an already-running Classic Outlook instance via GetActiveObject
/// on an isolated STA thread with a strict timeout, ensuring zero network calls,
/// zero UI blocking, and graceful fallback when Outlook is closed.
/// </summary>
internal sealed class ClassicOutlookCalendarProvider : ICalendarProvider
{
    private const int OlFolderCalendar = 9;
    private const int MaxRestrictedItems = 200;

    public string ProviderName => "Classic Outlook";
    public bool IsAvailable { get; private set; }
    public string LastStatusMessage { get; private set; } = "Checking Classic Outlook…";

    [DllImport("ole32.dll", CharSet = CharSet.Unicode)]
    private static extern int CLSIDFromProgID(string lpszProgID, out Guid pclsid);

    [DllImport("oleaut32.dll")]
    private static extern int GetActiveObject(ref Guid rclsid, nint pvReserved, [MarshalAs(UnmanagedType.IUnknown)] out object? ppunk);

    public async Task<IReadOnlyList<CalendarEvent>> GetTodayEventsAsync(
        DateOnly localDate,
        CancellationToken cancellationToken = default)
    {
        var tcs = new TaskCompletionSource<IReadOnlyList<CalendarEvent>>(TaskCreationOptions.RunContinuationsAsynchronously);

        var staThread = new Thread(() =>
        {
            try
            {
                var events = QueryOutlookOnStaThread(localDate);
                tcs.TrySetResult(events);
            }
            catch (Exception ex)
            {
                IsAvailable = false;
                LastStatusMessage = "Classic Outlook temporarily unavailable";
                CrashLogger.Log("Calendar.Outlook", ex);
                tcs.TrySetResult(Array.Empty<CalendarEvent>());
            }
        })
        {
            IsBackground = true,
            Name = "VisorTray-OutlookSTA"
        };

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));

        try
        {
            return await tcs.Task.WaitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            LastStatusMessage = "Classic Outlook busy — retrying soon";
            return Array.Empty<CalendarEvent>();
        }
    }

    private IReadOnlyList<CalendarEvent> QueryOutlookOnStaThread(DateOnly localDate)
    {
        if (CLSIDFromProgID("Outlook.Application", out Guid clsid) != 0)
        {
            IsAvailable = false;
            LastStatusMessage = "Classic Outlook is not installed";
            return Array.Empty<CalendarEvent>();
        }

        object? outlookApp = null;
        object? mapiNamespace = null;
        object? calendarFolder = null;
        object? items = null;
        object? restricted = null;

        try
        {
            int hr = GetActiveObject(ref clsid, nint.Zero, out outlookApp);
            if (hr != 0 || outlookApp is null)
            {
                IsAvailable = false;
                LastStatusMessage = "Classic Outlook is not running";
                return Array.Empty<CalendarEvent>();
            }

            mapiNamespace = InvokeMethod(outlookApp, "GetNamespace", "MAPI");
            if (mapiNamespace is null)
            {
                IsAvailable = false;
                LastStatusMessage = "Unable to open Outlook MAPI profile";
                return Array.Empty<CalendarEvent>();
            }

            calendarFolder = InvokeMethod(mapiNamespace, "GetDefaultFolder", OlFolderCalendar);
            if (calendarFolder is null)
            {
                IsAvailable = false;
                LastStatusMessage = "Unable to open Outlook Calendar folder";
                return Array.Empty<CalendarEvent>();
            }

            items = GetProperty(calendarFolder, "Items");
            if (items is null)
            {
                IsAvailable = true;
                LastStatusMessage = "Connected to Classic Outlook";
                return Array.Empty<CalendarEvent>();
            }

            // CRITICAL MAPI order: Sort("[Start]") BEFORE IncludeRecurrences = true, THEN Restrict()
            InvokeMethod(items, "Sort", "[Start]", false);
            SetProperty(items, "IncludeRecurrences", true);

            DateTime dayStart = localDate.ToDateTime(TimeOnly.MinValue);
            DateTime dayEnd = dayStart.AddDays(1);

            // Use CurrentCulture short date+time ("g") so UK dd/MM/yyyy and US MM/dd/yyyy both work
            string startFilter = dayStart.ToString("g", CultureInfo.CurrentCulture);
            string endFilter = dayEnd.ToString("g", CultureInfo.CurrentCulture);
            string jetFilter = $"[Start] < '{endFilter}' AND [End] >= '{startFilter}'";

            restricted = InvokeMethod(items, "Restrict", jetFilter);
            if (restricted is null)
            {
                IsAvailable = true;
                LastStatusMessage = "Connected to Classic Outlook";
                return Array.Empty<CalendarEvent>();
            }

            var results = new List<CalendarEvent>();
            object? current = InvokeMethod(restricted, "GetFirst");
            int scanned = 0;

            while (current is not null && scanned < MaxRestrictedItems)
            {
                scanned++;
                try
                {
                    CalendarEvent? parsed = TryMapAppointment(current, dayStart, dayEnd);
                    if (parsed is not null)
                    {
                        results.Add(parsed);
                    }
                }
                finally
                {
                    ReleaseCom(current);
                }

                current = InvokeMethod(restricted, "GetNext");
            }

            IsAvailable = true;
            LastStatusMessage = "Connected to Classic Outlook (local)";

            return results
                .OrderBy(e => e.IsAllDay ? 0 : 1)
                .ThenBy(e => e.StartLocal)
                .ThenBy(e => e.Subject, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        finally
        {
            ReleaseCom(restricted);
            ReleaseCom(items);
            ReleaseCom(calendarFolder);
            ReleaseCom(mapiNamespace);
            ReleaseCom(outlookApp);
        }
    }

    private static CalendarEvent? TryMapAppointment(object item, DateTime dayStart, DateTime dayEnd)
    {
        try
        {
            string subject = Convert.ToString(GetProperty(item, "Subject")) ?? string.Empty;
            if (subject.StartsWith("Canceled:", StringComparison.OrdinalIgnoreCase) ||
                subject.StartsWith("Cancelled:", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            // olMeetingCanceled = 5, olMeetingReceivedAndCanceled = 7
            int meetingStatus = Convert.ToInt32(GetProperty(item, "MeetingStatus") ?? 0, CultureInfo.InvariantCulture);
            if (meetingStatus is 5 or 7)
            {
                return null;
            }

            if (GetProperty(item, "Start") is not DateTime startDt ||
                GetProperty(item, "End") is not DateTime endDt)
            {
                return null;
            }

            if (startDt >= dayEnd || endDt <= dayStart)
            {
                return null;
            }

            bool isAllDay = Convert.ToBoolean(GetProperty(item, "AllDayEvent") ?? false, CultureInfo.InvariantCulture);
            string entryId = Convert.ToString(GetProperty(item, "EntryID")) ?? Guid.NewGuid().ToString("N")[..12];
            string location = Convert.ToString(GetProperty(item, "Location")) ?? string.Empty;
            string body = Convert.ToString(GetProperty(item, "Body")) ?? string.Empty;

            var (joinUrl, platform) = MeetingLinkExtractor.Extract(location, body);

            DateTimeOffset startLocal = new(DateTime.SpecifyKind(startDt, DateTimeKind.Local));
            DateTimeOffset endLocal = new(DateTime.SpecifyKind(endDt, DateTimeKind.Local));

            return new CalendarEvent(
                Id: entryId,
                Subject: string.IsNullOrWhiteSpace(subject) ? "(No Subject)" : subject.Trim(),
                StartLocal: startLocal,
                EndLocal: endLocal,
                Location: string.IsNullOrWhiteSpace(location) ? null : location.Trim(),
                JoinUrl: joinUrl,
                Platform: platform,
                IsAllDay: isAllDay);
        }
        catch
        {
            return null;
        }
    }

    private static object? InvokeMethod(object target, string methodName, params object[] args) =>
        target.GetType().InvokeMember(methodName, BindingFlags.InvokeMethod, null, target, args);

    private static object? GetProperty(object target, string propName) =>
        target.GetType().InvokeMember(propName, BindingFlags.GetProperty, null, target, null);

    private static void SetProperty(object target, string propName, object value) =>
        target.GetType().InvokeMember(propName, BindingFlags.SetProperty, null, target, [value]);

    private static void ReleaseCom(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj))
        {
            try { Marshal.ReleaseComObject(obj); } catch { /* ignore */ }
        }
    }
}
