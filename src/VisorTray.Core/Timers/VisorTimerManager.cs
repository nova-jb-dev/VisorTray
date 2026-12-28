using System.Globalization;
using System.Text.RegularExpressions;

namespace VisorTray.Core.Timers;

public sealed record ParsedTimerSpec(
    TimeSpan Duration,
    string Label);

public sealed record VisorTimerSnapshot(
    string Id,
    string Label,
    TimeSpan OriginalDuration,
    TimeSpan Remaining,
    bool IsPaused)
{
    public bool IsDefaultLabel => string.Equals(Label, "Timer", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Parses natural timer commands ("timer 10m", "timer 25m focus", "timer 1h 30m standup",
/// "timer 45s", "timer 5:00", "t 15m") and manages live countdown timers deterministically.
/// </summary>
public sealed partial class VisorTimerManager
{
    private sealed class TimerRecord
    {
        public required string Id { get; init; }
        public required string Label { get; init; }
        public required TimeSpan OriginalDuration { get; set; }
        public DateTimeOffset TargetEndUtc { get; set; }
        public TimeSpan? PausedRemaining { get; set; }
        public bool IsPaused => PausedRemaining.HasValue;

        public TimeSpan GetRemaining(DateTimeOffset nowUtc)
        {
            if (PausedRemaining.HasValue)
            {
                return PausedRemaining.Value < TimeSpan.Zero ? TimeSpan.Zero : PausedRemaining.Value;
            }

            TimeSpan left = TargetEndUtc - nowUtc;
            return left < TimeSpan.Zero ? TimeSpan.Zero : left;
        }
    }

    private readonly List<TimerRecord> _timers = new();
    private int _nextId = 1;

    public bool HasAnyTimers => _timers.Count > 0;
    public bool HasRunningTimers => _timers.Any(t => !t.IsPaused);

    public VisorTimerSnapshot StartTimer(TimeSpan duration, string? label, DateTimeOffset nowUtc)
    {
        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), "Timer duration must be positive.");
        }

        string cleanLabel = NormalizeLabel(label);
        var rec = new TimerRecord
        {
            Id = $"tmr-{_nextId++}",
            Label = cleanLabel,
            OriginalDuration = duration,
            TargetEndUtc = nowUtc + duration
        };

        _timers.Add(rec);
        return ToSnapshot(rec, nowUtc);
    }

    public bool TogglePause(string id, DateTimeOffset nowUtc)
    {
        TimerRecord? rec = Find(id);
        if (rec is null)
        {
            return false;
        }

        if (rec.IsPaused)
        {
            TimeSpan rem = rec.PausedRemaining!.Value;
            rec.PausedRemaining = null;
            rec.TargetEndUtc = nowUtc + rem;
        }
        else
        {
            rec.PausedRemaining = rec.GetRemaining(nowUtc);
        }

        return true;
    }

    public bool SetPaused(string id, bool paused, DateTimeOffset nowUtc)
    {
        TimerRecord? rec = Find(id);
        if (rec is null || rec.IsPaused == paused)
        {
            return false;
        }

        return TogglePause(id, nowUtc);
    }

    public bool AddTime(string id, TimeSpan delta, DateTimeOffset nowUtc)
    {
        TimerRecord? rec = Find(id);
        if (rec is null || delta == TimeSpan.Zero)
        {
            return false;
        }

        if (rec.IsPaused)
        {
            TimeSpan next = rec.PausedRemaining!.Value + delta;
            rec.PausedRemaining = next < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : next;
        }
        else
        {
            DateTimeOffset nextEnd = rec.TargetEndUtc + delta;
            rec.TargetEndUtc = nextEnd < nowUtc + TimeSpan.FromSeconds(1)
                ? nowUtc + TimeSpan.FromSeconds(1)
                : nextEnd;
        }

        if (delta > TimeSpan.Zero)
        {
            rec.OriginalDuration += delta;
        }

        return true;
    }

    public bool Cancel(string id)
    {
        int idx = _timers.FindIndex(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            return false;
        }

        _timers.RemoveAt(idx);
        return true;
    }

    public int CancelAll()
    {
        int count = _timers.Count;
        _timers.Clear();
        return count;
    }

    public IReadOnlyList<VisorTimerSnapshot> Tick(DateTimeOffset nowUtc)
    {
        if (_timers.Count == 0)
        {
            return Array.Empty<VisorTimerSnapshot>();
        }

        List<VisorTimerSnapshot>? completed = null;
        for (int i = _timers.Count - 1; i >= 0; i--)
        {
            TimerRecord rec = _timers[i];
            if (rec.IsPaused)
            {
                continue;
            }

            if (nowUtc >= rec.TargetEndUtc)
            {
                completed ??= new List<VisorTimerSnapshot>();
                completed.Add(new VisorTimerSnapshot(rec.Id, rec.Label, rec.OriginalDuration, TimeSpan.Zero, false));
                _timers.RemoveAt(i);
            }
        }

        return completed ?? (IReadOnlyList<VisorTimerSnapshot>)Array.Empty<VisorTimerSnapshot>();
    }

    public IReadOnlyList<VisorTimerSnapshot> GetSnapshots(DateTimeOffset nowUtc) =>
        _timers
            .OrderBy(t => t.IsPaused)
            .ThenBy(t => t.GetRemaining(nowUtc))
            .Select(t => ToSnapshot(t, nowUtc))
            .ToArray();

    public VisorTimerSnapshot? GetPrimaryTimer(DateTimeOffset nowUtc)
    {
        if (_timers.Count == 0)
        {
            return null;
        }

        TimerRecord best = _timers
            .OrderBy(t => t.IsPaused)
            .ThenBy(t => t.GetRemaining(nowUtc))
            .First();

        return ToSnapshot(best, nowUtc);
    }

    public static bool TryParseCommand(string? input, out ParsedTimerSpec spec)
    {
        spec = default!;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        string trimmed = input.Trim();
        string body;
        if (trimmed.StartsWith("timer ", StringComparison.OrdinalIgnoreCase))
        {
            body = trimmed[6..].Trim();
        }
        else if (trimmed.StartsWith("t ", StringComparison.OrdinalIgnoreCase))
        {
            body = trimmed[2..].Trim();
        }
        else
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            return false;
        }

        // 1. Colon format: "1:30" (mm:ss) or "1:05:00" (hh:mm:ss) with optional label
        Match colonMatch = ColonDurationPattern().Match(body);
        if (colonMatch.Success)
        {
            int a = int.Parse(colonMatch.Groups[1].Value, CultureInfo.InvariantCulture);
            int b = int.Parse(colonMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            string cStr = colonMatch.Groups[3].Value;
            TimeSpan dur = string.IsNullOrEmpty(cStr)
                ? new TimeSpan(0, a, b)
                : new TimeSpan(a, b, int.Parse(cStr, CultureInfo.InvariantCulture));

            if (dur <= TimeSpan.Zero || dur > TimeSpan.FromHours(24))
            {
                return false;
            }

            string label = NormalizeLabel(colonMatch.Groups[4].Value);
            spec = new ParsedTimerSpec(dur, label);
            return true;
        }

        // 2. Natural unit sequence at start: "10m", "25m focus", "1h 30m standup", "1h30m", "45s tea"
        double totalSeconds = 0;
        int pos = 0;
        bool matchedAnyUnit = false;

        while (pos < body.Length)
        {
            while (pos < body.Length && char.IsWhiteSpace(body[pos]))
            {
                pos++;
            }

            Match unitMatch = UnitTokenPattern().Match(body, pos);
            if (!unitMatch.Success || unitMatch.Index != pos)
            {
                break;
            }

            if (!double.TryParse(unitMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double amount) ||
                amount <= 0)
            {
                return false;
            }

            string unit = unitMatch.Groups[2].Value.ToLowerInvariant();
            double multiplier = unit[0] switch
            {
                'h' => 3600.0,
                'm' => 60.0,
                's' => 1.0,
                _ => 0.0
            };

            if (multiplier <= 0)
            {
                break;
            }

            totalSeconds += amount * multiplier;
            matchedAnyUnit = true;
            pos = unitMatch.Index + unitMatch.Length;
        }

        if (matchedAnyUnit)
        {
            long roundedSec = (long)Math.Round(totalSeconds);
            if (roundedSec <= 0 || roundedSec > 24 * 3600)
            {
                return false;
            }

            string remainderLabel = body[pos..].Trim();
            spec = new ParsedTimerSpec(TimeSpan.FromSeconds(roundedSec), NormalizeLabel(remainderLabel));
            return true;
        }

        // 3. Bare integer minutes: "timer 5" or "timer 15 break"
        Match bareMinMatch = BareMinutesPattern().Match(body);
        if (bareMinMatch.Success &&
            int.TryParse(bareMinMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mins) &&
            mins > 0 && mins <= 24 * 60)
        {
            spec = new ParsedTimerSpec(TimeSpan.FromMinutes(mins), NormalizeLabel(bareMinMatch.Groups[2].Value));
            return true;
        }

        return false;
    }

    public static string FormatCountdown(TimeSpan remaining)
    {
        if (remaining < TimeSpan.Zero)
        {
            remaining = TimeSpan.Zero;
        }

        // Ceiling to whole seconds so a 10m timer shows 10:00 -> 09:59 cleanly without prematurely displaying 00:00
        long totalSec = (long)Math.Ceiling(remaining.TotalSeconds);
        TimeSpan display = TimeSpan.FromSeconds(totalSec);

        return display.TotalHours >= 1.0
            ? $"{(int)display.TotalHours}:{display.Minutes:D2}:{display.Seconds:D2}"
            : $"{display.Minutes:D2}:{display.Seconds:D2}";
    }

    public static string FormatDurationShort(TimeSpan duration)
    {
        if (duration.TotalHours >= 1.0)
        {
            int h = (int)duration.TotalHours;
            int m = duration.Minutes;
            return m > 0 ? $"{h}h {m}m" : $"{h}h";
        }

        if (duration.TotalMinutes >= 1.0)
        {
            int m = (int)duration.TotalMinutes;
            int s = duration.Seconds;
            return s > 0 ? $"{m}m {s}s" : $"{m}m";
        }

        return $"{Math.Max(1, (int)Math.Round(duration.TotalSeconds))}s";
    }

    private static string NormalizeLabel(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "Timer";
        }

        string cleaned = raw.Trim();
        return cleaned.Length > 1
            ? char.ToUpperInvariant(cleaned[0]) + cleaned[1..]
            : cleaned.ToUpperInvariant();
    }

    private TimerRecord? Find(string id) =>
        _timers.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

    private static VisorTimerSnapshot ToSnapshot(TimerRecord rec, DateTimeOffset nowUtc) =>
        new(rec.Id, rec.Label, rec.OriginalDuration, rec.GetRemaining(nowUtc), rec.IsPaused);

    [GeneratedRegex(@"^(\d{1,2}):(\d{2})(?::(\d{2}))?(?:\s+(.+))?$")]
    private static partial Regex ColonDurationPattern();

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*(hours?|hrs?|hr|h|minutes?|mins?|min|m|seconds?|secs?|sec|s)(?=\s|\d|$)", RegexOptions.IgnoreCase)]
    private static partial Regex UnitTokenPattern();

    [GeneratedRegex(@"^(\d{1,4})(?:\s+(.+))?$")]
    private static partial Regex BareMinutesPattern();
}
