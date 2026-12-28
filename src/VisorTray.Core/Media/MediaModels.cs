namespace VisorTray.Core.Media;

public sealed record MediaSessionSnapshot(
    string SessionId,
    string SourceAppId,
    string AppDisplayName,
    string AppBadgeText,
    string AccentHex,
    string Title,
    string Artist,
    string AlbumTitle,
    bool IsPlaying,
    bool CanPlayPause,
    bool CanSkipNext,
    bool CanSkipPrevious,
    bool CanSeek,
    TimeSpan Position,
    TimeSpan Duration,
    DateTimeOffset TimelineUpdatedUtc,
    byte[]? ArtworkBytes = null)
{
    public string TrackKey => $"{SourceAppId}|{Title.Trim()}|{Artist.Trim()}";
}

public sealed record AudioOutputDeviceInfo(
    string Id,
    string Name,
    bool IsDefault);

public sealed record AudioInputDeviceInfo(
    string Id,
    string Name,
    bool IsDefault);

public static class TimelineEstimator
{
    public static TimeSpan EstimatePosition(MediaSessionSnapshot session, DateTimeOffset nowUtc)
    {
        TimeSpan pos = session.Position;
        if (session.IsPlaying && session.TimelineUpdatedUtc != default)
        {
            TimeSpan elapsed = nowUtc - session.TimelineUpdatedUtc;
            if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromHours(6))
            {
                pos += elapsed;
            }
        }

        if (pos < TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        if (session.Duration > TimeSpan.Zero && pos > session.Duration)
        {
            return session.Duration;
        }

        return pos;
    }

    public static string FormatTimestamp(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
        {
            value = TimeSpan.Zero;
        }

        return value.TotalHours >= 1.0
            ? $"{(int)value.TotalHours}:{value.Minutes:D2}:{value.Seconds:D2}"
            : $"{value.Minutes}:{value.Seconds:D2}";
    }
}

public sealed class TrackChangeDetector
{
    private string? _lastTrackKey;
    private bool _hasBaseline;

    public bool Observe(MediaSessionSnapshot? activeSession)
    {
        if (activeSession is null || string.IsNullOrWhiteSpace(activeSession.Title))
        {
            _lastTrackKey = null;
            return false;
        }

        string key = activeSession.TrackKey;

        if (!_hasBaseline)
        {
            _hasBaseline = true;
            _lastTrackKey = key;
            return false;
        }

        if (string.Equals(_lastTrackKey, key, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        _lastTrackKey = key;
        return activeSession.IsPlaying;
    }

    public void Reset()
    {
        _lastTrackKey = null;
        _hasBaseline = false;
    }
}

public sealed class AudioWaveformSmoother
{
    private static readonly double[] BarWeights = [0.68, 1.0, 0.84, 0.94, 0.62];
    private static readonly double[] PhaseOffsets = [0.0, 1.1, 2.3, 3.6, 4.9];

    private readonly double[] _bars = [0.18, 0.18, 0.18, 0.18, 0.18];
    private double _phase;

    public IReadOnlyList<double> Bars => _bars;

    public bool IsIdle
    {
        get
        {
            for (int i = 0; i < _bars.Length; i++)
            {
                if (_bars[i] > 0.20)
                {
                    return false;
                }
            }

            return true;
        }
    }

    public void Update(double audioPeak, bool isPlaying, double deltaSeconds)
    {
        double dt = Math.Clamp(deltaSeconds, 0.001, 0.1);
        _phase += dt * (isPlaying ? 9.5 : 2.0);

        double clampedPeak = Math.Clamp(audioPeak, 0.0, 1.0);
        // Apply perceptual curve so quiet speech/music still animates visibly
        double boosted = isPlaying
            ? Math.Max(0.18, Math.Pow(clampedPeak, 0.58))
            : 0.0;

        double attack = 1.0 - Math.Exp(-dt * 22.0);
        double release = 1.0 - Math.Exp(-dt * 9.0);

        for (int i = 0; i < _bars.Length; i++)
        {
            double target = 0.18;
            if (isPlaying)
            {
                double wave = 0.72 + 0.28 * Math.Sin(_phase + PhaseOffsets[i]);
                target = Math.Clamp(0.18 + boosted * BarWeights[i] * wave * 0.82, 0.18, 1.0);
            }

            double rate = target > _bars[i] ? attack : release;
            _bars[i] += (target - _bars[i]) * rate;
        }
    }
}

/// <summary>
/// Selects which active media session should be displayed in the visor,
/// automatically switching whenever a paused session resumes playback or the active session pauses while another plays.
/// </summary>
public sealed class MediaSessionSelector
{
    private readonly Dictionary<string, bool> _previousPlayingState = new(StringComparer.OrdinalIgnoreCase);
    private string? _manualSessionId;
    private bool _manualWasPausedWhenSelected;

    public void SelectManual(string sessionId, IReadOnlyList<MediaSessionSnapshot> currentSessions)
    {
        _manualSessionId = sessionId;
        var chosen = currentSessions.FirstOrDefault(s =>
            string.Equals(s.SessionId, sessionId, StringComparison.OrdinalIgnoreCase));
        _manualWasPausedWhenSelected = chosen is not null && !chosen.IsPlaying;
    }

    public void ClearManual()
    {
        _manualSessionId = null;
        _manualWasPausedWhenSelected = false;
    }

    public MediaSessionSnapshot? SelectActive(
        IReadOnlyList<MediaSessionSnapshot> sessions,
        string? windowsCurrentAppId)
    {
        if (sessions.Count == 0)
        {
            _previousPlayingState.Clear();
            ClearManual();
            return null;
        }

        // 1. Detect any session that just transitioned from Paused/New -> Playing
        MediaSessionSnapshot? newlyStarted = null;
        foreach (var session in sessions)
        {
            bool wasPlaying = _previousPlayingState.TryGetValue(session.SessionId, out bool prev) && prev;
            if (session.IsPlaying && !wasPlaying)
            {
                // Prefer a newly playing session that isn't already our manual pick
                if (newlyStarted is null ||
                    string.Equals(session.SourceAppId, windowsCurrentAppId, StringComparison.OrdinalIgnoreCase))
                {
                    newlyStarted = session;
                }
            }
        }

        // Update tracked playing states for next refresh
        _previousPlayingState.Clear();
        foreach (var session in sessions)
        {
            _previousPlayingState[session.SessionId] = session.IsPlaying;
        }

        if (newlyStarted is not null)
        {
            ClearManual();
            return newlyStarted;
        }

        // 2. Respect explicit user session chip selection ONLY while valid:
        //    - If it's playing, keep it
        //    - If it was paused when the user clicked it (to inspect/hit play), keep it until another app newly starts playing
        //    - If it WAS playing and has now paused while another app is playing, automatically yield to the playing app!
        if (!string.IsNullOrEmpty(_manualSessionId))
        {
            var manual = sessions.FirstOrDefault(s =>
                string.Equals(s.SessionId, _manualSessionId, StringComparison.OrdinalIgnoreCase));

            if (manual is null)
            {
                ClearManual();
            }
            else if (manual.IsPlaying)
            {
                _manualWasPausedWhenSelected = false;
                return manual;
            }
            else if (_manualWasPausedWhenSelected || !sessions.Any(s => s.IsPlaying))
            {
                return manual;
            }
            else
            {
                // Manual session was playing and got paused while another session is actively playing -> auto-switch!
                ClearManual();
            }
        }

        // 3. Default priority: playing Windows-current session -> any playing session -> Windows-current -> first
        return sessions.FirstOrDefault(s =>
                   s.IsPlaying && string.Equals(s.SourceAppId, windowsCurrentAppId, StringComparison.OrdinalIgnoreCase))
               ?? sessions.FirstOrDefault(s => s.IsPlaying)
               ?? sessions.FirstOrDefault(s =>
                   string.Equals(s.SourceAppId, windowsCurrentAppId, StringComparison.OrdinalIgnoreCase))
               ?? sessions[0];
    }
}
