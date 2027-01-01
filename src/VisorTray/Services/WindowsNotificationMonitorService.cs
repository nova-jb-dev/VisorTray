using System.Diagnostics;
using System.Windows.Automation;
using System.Windows.Threading;
using VisorTray.Core.Notifications;
using VisorTray.Native;

namespace VisorTray.Services;

/// <summary>
/// Event-driven Windows toast notification detector backed by lightweight Win32
/// <c>SetWinEventHook</c> hooks (<c>EVENT_OBJECT_SHOW</c>, <c>EVENT_OBJECT_UNCLOAKED</c>,
/// <c>EVENT_OBJECT_NAMECHANGE</c>). Uses a single-round-trip UIA <see cref="CacheRequest"/>
/// filtered to <see cref="ControlType.Text"/> so extraction completes in ~10 ms with 0% idle CPU.
/// </summary>
internal sealed class WindowsNotificationMonitorService : IDisposable
{
    private static readonly HashSet<string> NonToastShellTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Start",
        "Search",
        "Quick settings",
        "Control Center",
        "Notification Center",
        "Action center",
        "Task View",
        "Jump List",
        "Network Connections",
        "Volume Control",
        "Clock",
        "Calendar",
        "Battery",
        "Input Indicator",
        "Windows Default Lock Screen"
    };

    private static readonly HashSet<string> IgnoredToastButtonLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "Dismiss",
        "Close",
        "Settings",
        "More options",
        "Notification settings",
        "Clear",
        "Expand",
        "Collapse",
        "Reply",
        "Send"
    };

    private static readonly PropertyCondition TextControlCondition =
        new(AutomationElement.ControlTypeProperty, ControlType.Text);

    private readonly Dispatcher _dispatcher;
    private readonly NativeMethods.WinEventDelegate _winEventCallback;
    private readonly object _dedupLock = new();
    private readonly Dictionary<uint, bool> _toastHostPidCache = new();

    private nint _showHookHandle;
    private nint _uncloakHookHandle;
    private nint _nameChangeHookHandle;
    private bool _enabled;
    private bool _disposed;
    private nint _lastHookHwnd;
    private long _lastHookTickMs;
    private string? _lastEmittedSignature;
    private long _lastEmittedTickMs;

    public event EventHandler<IncomingNotification>? NotificationReceived;

    public WindowsNotificationMonitorService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _winEventCallback = OnWinEvent;
    }

    public void Configure(bool enabled)
    {
        if (_disposed)
        {
            return;
        }

        _enabled = enabled;
        if (enabled)
        {
            AttachHooks();
        }
        else
        {
            DetachHooks();
        }
    }

    private void AttachHooks()
    {
        const uint flags = NativeMethods.WineventOutOfContext | NativeMethods.WineventSkipOwnProcess;

        if (_showHookHandle == 0)
        {
            _showHookHandle = NativeMethods.SetWinEventHook(
                NativeMethods.EventObjectShow,
                NativeMethods.EventObjectShow,
                0,
                _winEventCallback,
                0,
                0,
                flags);
        }

        if (_uncloakHookHandle == 0)
        {
            _uncloakHookHandle = NativeMethods.SetWinEventHook(
                NativeMethods.EventObjectUncloaked,
                NativeMethods.EventObjectUncloaked,
                0,
                _winEventCallback,
                0,
                0,
                flags);
        }

        if (_nameChangeHookHandle == 0)
        {
            _nameChangeHookHandle = NativeMethods.SetWinEventHook(
                NativeMethods.EventObjectNameChange,
                NativeMethods.EventObjectNameChange,
                0,
                _winEventCallback,
                0,
                0,
                flags);
        }
    }

    private void DetachHooks()
    {
        if (_showHookHandle != 0)
        {
            NativeMethods.UnhookWinEvent(_showHookHandle);
            _showHookHandle = 0;
        }

        if (_uncloakHookHandle != 0)
        {
            NativeMethods.UnhookWinEvent(_uncloakHookHandle);
            _uncloakHookHandle = 0;
        }

        if (_nameChangeHookHandle != 0)
        {
            NativeMethods.UnhookWinEvent(_nameChangeHookHandle);
            _nameChangeHookHandle = 0;
        }
    }

    private void OnWinEvent(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (!_enabled || _disposed || hwnd == 0 || idChild != 0)
        {
            return;
        }

        if (eventType == NativeMethods.EventObjectNameChange)
        {
            if (idObject != NativeMethods.ObjidWindow)
            {
                return;
            }
        }
        else if (idObject != NativeMethods.ObjidWindow && idObject != NativeMethods.ObjidClient)
        {
            return;
        }

        // Fast class check before any process or UIA work
        string className = NativeMethods.GetWindowClassName(hwnd);
        if (!string.Equals(className, "Windows.UI.Core.CoreWindow", StringComparison.Ordinal))
        {
            return;
        }

        if (!IsToastHostProcess(hwnd))
        {
            return;
        }

        // Fast title rejection for known non-toast Windows shell flyouts
        string windowTitle = NativeMethods.GetWindowTitle(hwnd);
        if (!string.IsNullOrEmpty(windowTitle) && NonToastShellTitles.Contains(windowTitle))
        {
            return;
        }

        if (eventType == NativeMethods.EventObjectNameChange &&
            !windowTitle.Contains("notification", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        long nowMs = Environment.TickCount64;
        lock (_dedupLock)
        {
            if (hwnd == _lastHookHwnd && (nowMs - _lastHookTickMs) < 160)
            {
                return;
            }

            _lastHookHwnd = hwnd;
            _lastHookTickMs = nowMs;
        }

        _ = InspectToastWindowAsync(hwnd, windowTitle);
    }

    private bool IsToastHostProcess(nint hwnd)
    {
        _ = NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0)
        {
            return false;
        }

        if (_toastHostPidCache.TryGetValue(pid, out bool cached))
        {
            return cached;
        }

        bool allowed = false;
        try
        {
            using Process proc = Process.GetProcessById((int)pid);
            allowed = IsAllowedToastHostName(proc.ProcessName);
        }
        catch
        {
            return false;
        }

        if (_toastHostPidCache.Count >= 64)
        {
            _toastHostPidCache.Clear();
        }

        _toastHostPidCache[pid] = allowed;
        return allowed;
    }

    private static bool IsAllowedToastHostName(string processName) =>
        string.Equals(processName, "ShellExperienceHost", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(processName, "ShellHost", StringComparison.OrdinalIgnoreCase);

    private async Task InspectToastWindowAsync(nint hwnd, string windowTitle)
    {
        try
        {
            // Short settle so XAML text blocks hydrate without perceptible lag
            await Task.Delay(40).ConfigureAwait(false);

            if (!_enabled || _disposed || !NativeMethods.IsWindowVisible(hwnd))
            {
                return;
            }

            IncomingNotification? parsed = TryExtractToast(hwnd, windowTitle);
            if (parsed is null)
            {
                // Single fast retry in case WinUI 3 toast text populated a frame later
                await Task.Delay(110).ConfigureAwait(false);
                if (!_enabled || _disposed || !NativeMethods.IsWindowVisible(hwnd))
                {
                    return;
                }

                parsed = TryExtractToast(hwnd, windowTitle);
                if (parsed is null)
                {
                    return;
                }
            }

            string signature = $"{parsed.AppName}|{parsed.Title}|{parsed.Body}";
            long nowMs = Environment.TickCount64;
            lock (_dedupLock)
            {
                if (string.Equals(signature, _lastEmittedSignature, StringComparison.Ordinal) &&
                    (nowMs - _lastEmittedTickMs) < 1800)
                {
                    return;
                }

                _lastEmittedSignature = signature;
                _lastEmittedTickMs = nowMs;
            }

            _ = _dispatcher.BeginInvoke(() =>
            {
                if (_enabled && !_disposed)
                {
                    NotificationReceived?.Invoke(this, parsed);
                }
            });
        }
        catch
        {
            // Toast window closed mid-inspection or UIA unavailable — ignore gracefully
        }
    }

    private static IncomingNotification? TryExtractToast(nint hwnd, string windowTitle)
    {
        // Reject oversized full-height flyouts (Notification Center / Calendar sidebar)
        if (NativeMethods.GetWindowRect(hwnd, out var rect) && (rect.Width > 820 || rect.Height > 680))
        {
            return null;
        }

        AutomationElement? root;
        try
        {
            root = AutomationElement.FromHandle(hwnd);
        }
        catch
        {
            return null;
        }

        if (root is null)
        {
            return null;
        }

        string rootName = SafeGetCurrentName(root);
        if (!string.IsNullOrEmpty(rootName) && NonToastShellTitles.Contains(rootName))
        {
            return null;
        }

        bool hasToastMarker =
            IsNotificationWindowTitle(windowTitle) ||
            IsNotificationWindowTitle(rootName);

        // Single-round-trip cached query for Text descendants only (~5-10 ms vs hundreds of COM calls)
        var cacheRequest = new CacheRequest
        {
            TreeScope = TreeScope.Element,
            AutomationElementMode = AutomationElementMode.None
        };
        cacheRequest.Add(AutomationElement.NameProperty);
        cacheRequest.Add(AutomationElement.AutomationIdProperty);

        AutomationElementCollection? textNodes;
        try
        {
            using (cacheRequest.Activate())
            {
                textNodes = root.FindAll(TreeScope.Descendants, TextControlCondition);
            }
        }
        catch
        {
            return null;
        }

        // Flyouts like Quick Settings or Notification Center contain dozens of text elements;
        // a single toast banner typically contains 1–8 text elements.
        if (textNodes is null || textNodes.Count == 0 || textNodes.Count > 14)
        {
            return null;
        }

        string? appName = null;
        string? title = null;
        var bodyParts = new List<string>(3);
        var fallbackTexts = new List<string>(6);

        for (int i = 0; i < textNodes.Count; i++)
        {
            AutomationElement? el;
            try
            {
                el = textNodes[i];
            }
            catch
            {
                continue;
            }

            if (el is null)
            {
                continue;
            }

            string autoId = SafeGetCachedAutomationId(el);
            string text = SafeGetCachedName(el).Trim();
            if (string.IsNullOrEmpty(text) || IgnoredToastButtonLabels.Contains(text))
            {
                continue;
            }

            if (autoId.Equals("AppNameText", StringComparison.OrdinalIgnoreCase) ||
                autoId.Equals("HeaderTitleText", StringComparison.OrdinalIgnoreCase) ||
                autoId.Equals("AttributionText", StringComparison.OrdinalIgnoreCase))
            {
                appName ??= text;
                hasToastMarker = true;
            }
            else if (autoId.Equals("TitleText", StringComparison.OrdinalIgnoreCase) ||
                     autoId.Equals("TitleTextBlock", StringComparison.OrdinalIgnoreCase))
            {
                title ??= text;
                hasToastMarker = true;
            }
            else if (autoId.Equals("MessageText", StringComparison.OrdinalIgnoreCase) ||
                     autoId.Equals("MessageTextBlock", StringComparison.OrdinalIgnoreCase) ||
                     autoId.Equals("BodyText", StringComparison.OrdinalIgnoreCase))
            {
                if (bodyParts.Count < 3)
                {
                    bodyParts.Add(text);
                }
                hasToastMarker = true;
            }
            else
            {
                if (autoId.Contains("Toast", StringComparison.OrdinalIgnoreCase))
                {
                    hasToastMarker = true;
                }

                if (fallbackTexts.Count < 6)
                {
                    fallbackTexts.Add(text);
                }
            }
        }

        if (!hasToastMarker)
        {
            return null;
        }

        // Fill any missing slots from ordered fallback text nodes
        foreach (string text in fallbackTexts)
        {
            if (string.Equals(text, appName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, title, StringComparison.OrdinalIgnoreCase) ||
                bodyParts.Contains(text, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.IsNullOrEmpty(appName) && fallbackTexts.Count >= 2 && string.IsNullOrEmpty(title))
            {
                appName = text;
            }
            else if (string.IsNullOrEmpty(title))
            {
                title = text;
            }
            else if (bodyParts.Count < 2)
            {
                bodyParts.Add(text);
            }
        }

        string finalApp = appName ?? string.Empty;
        string finalTitle = title ?? string.Empty;
        string finalBody = bodyParts.Count > 0 ? string.Join(" · ", bodyParts) : string.Empty;

        if (string.IsNullOrEmpty(finalApp) && string.IsNullOrEmpty(finalTitle) && string.IsNullOrEmpty(finalBody))
        {
            return null;
        }

        return new IncomingNotification(
            AppName: finalApp,
            Title: finalTitle,
            Body: finalBody,
            ReceivedUtc: DateTimeOffset.UtcNow);
    }

    private static bool IsNotificationWindowTitle(string title) =>
        !string.IsNullOrEmpty(title) &&
        title.Contains("notification", StringComparison.OrdinalIgnoreCase) &&
        !title.Contains("center", StringComparison.OrdinalIgnoreCase);

    private static string SafeGetCurrentName(AutomationElement element)
    {
        try
        {
            return element.Current.Name ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string SafeGetCachedName(AutomationElement element)
    {
        try
        {
            return element.Cached.Name ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string SafeGetCachedAutomationId(AutomationElement element)
    {
        try
        {
            return element.Cached.AutomationId ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _enabled = false;
        DetachHooks();
    }
}
