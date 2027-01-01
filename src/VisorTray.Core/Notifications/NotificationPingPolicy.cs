namespace VisorTray.Core.Notifications;

public enum NotificationPingMode
{
    None,
    PulseOnly,
    PeekAndPulse
}

public sealed record IncomingNotification(
    string AppName,
    string Title,
    string Body,
    DateTimeOffset ReceivedUtc);

public sealed record NotificationPingDecision(
    NotificationPingMode Mode,
    string DisplayTitle,
    string DisplaySubtitle,
    string Glyph,
    int CoalescedCount)
{
    public static readonly NotificationPingDecision Suppressed =
        new(NotificationPingMode.None, string.Empty, string.Empty, string.Empty, 0);
}

/// <summary>
/// Pure-C# notification ping policy handling cooldown/burst coalescing, Privacy Mode masking,
/// Focus Assist / Fullscreen suppression, and Peek-vs-PulseOnly mode selection.
/// </summary>
public sealed class NotificationPingPolicy
{
    public static readonly TimeSpan BurstCoalesceWindow = TimeSpan.FromSeconds(2.5);
    public static readonly TimeSpan PeekDuration = TimeSpan.FromSeconds(3.0);

    private DateTimeOffset _lastAcceptedUtc = DateTimeOffset.MinValue;
    private int _burstCount;

    public NotificationPingDecision Evaluate(
        IncomingNotification notification,
        bool enableNotificationPing,
        bool enableNotificationPeek,
        bool privacyMode,
        bool isSuppressedByFullscreenOrFocusAssist,
        bool isVisorExpanded,
        bool isBusyWithInteractivePeek)
    {
        ArgumentNullException.ThrowIfNull(notification);

        if (!enableNotificationPing || isSuppressedByFullscreenOrFocusAssist)
        {
            return NotificationPingDecision.Suppressed;
        }

        DateTimeOffset now = notification.ReceivedUtc;
        bool withinBurstWindow = _lastAcceptedUtc != DateTimeOffset.MinValue &&
                                 (now - _lastAcceptedUtc) < BurstCoalesceWindow;

        if (withinBurstWindow)
        {
            _burstCount++;
            // Suppress redundant pulse spam during a rapid burst (coalesce silently)
            return NotificationPingDecision.Suppressed;
        }

        _lastAcceptedUtc = now;
        _burstCount = 1;

        NotificationPingMode mode = enableNotificationPeek && !isVisorExpanded && !isBusyWithInteractivePeek
            ? NotificationPingMode.PeekAndPulse
            : NotificationPingMode.PulseOnly;

        if (privacyMode)
        {
            return new NotificationPingDecision(
                Mode: mode,
                DisplayTitle: "New notification",
                DisplaySubtitle: "Hidden while Privacy Mode is on",
                Glyph: "🔔",
                CoalescedCount: _burstCount);
        }

        string app = CleanOneLine(notification.AppName);
        string title = CleanOneLine(notification.Title);
        string body = CleanOneLine(notification.Body);

        string displayTitle = !string.IsNullOrEmpty(title)
            ? Truncate(title, 64)
            : (!string.IsNullOrEmpty(app) ? Truncate(app, 64) : "New notification");

        string displaySubtitle;
        if (!string.IsNullOrEmpty(app) && !string.IsNullOrEmpty(body) &&
            !string.Equals(app, displayTitle, StringComparison.OrdinalIgnoreCase))
        {
            displaySubtitle = Truncate($"{app} · {body}", 80);
        }
        else if (!string.IsNullOrEmpty(body))
        {
            displaySubtitle = Truncate(body, 80);
        }
        else if (!string.IsNullOrEmpty(app) && !string.Equals(app, displayTitle, StringComparison.OrdinalIgnoreCase))
        {
            displaySubtitle = Truncate(app, 80);
        }
        else
        {
            displaySubtitle = "Windows notification";
        }

        return new NotificationPingDecision(
            Mode: mode,
            DisplayTitle: displayTitle,
            DisplaySubtitle: displaySubtitle,
            Glyph: ClassifyAppGlyph(app),
            CoalescedCount: _burstCount);
    }

    public void Reset()
    {
        _lastAcceptedUtc = DateTimeOffset.MinValue;
        _burstCount = 0;
    }

    public static string ClassifyAppGlyph(string? appName)
    {
        if (string.IsNullOrWhiteSpace(appName))
        {
            return "🔔";
        }

        string lower = appName.Trim().ToLowerInvariant();
        if (lower.Contains("teams", StringComparison.Ordinal) ||
            lower.Contains("slack", StringComparison.Ordinal) ||
            lower.Contains("discord", StringComparison.Ordinal) ||
            lower.Contains("whatsapp", StringComparison.Ordinal) ||
            lower.Contains("telegram", StringComparison.Ordinal) ||
            lower.Contains("signal", StringComparison.Ordinal) ||
            lower.Contains("message", StringComparison.Ordinal))
        {
            return "💬";
        }

        if (lower.Contains("outlook", StringComparison.Ordinal) ||
            lower.Contains("mail", StringComparison.Ordinal) ||
            lower.Contains("thunderbird", StringComparison.Ordinal))
        {
            return "✉";
        }

        if (lower.Contains("calendar", StringComparison.Ordinal) ||
            lower.Contains("reminder", StringComparison.Ordinal))
        {
            return "📅";
        }

        return "🔔";
    }

    private static string CleanOneLine(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return string.Join(" ", value.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Trim();
    }

    private static string Truncate(string text, int maxLen) =>
        text.Length <= maxLen ? text : text[..(maxLen - 1)].TrimEnd() + "…";
}
