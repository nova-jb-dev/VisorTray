using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using VisorTray.Core.Media;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace VisorTray.Services;

internal sealed class MediaSessionService : IDisposable
{
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly Dictionary<string, GlobalSystemMediaTransportControlsSession> _trackedSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]?> _artworkCache = new(StringComparer.OrdinalIgnoreCase);

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private string? _preferredSessionId;
    private CancellationTokenSource? _debounceCts;
    private bool _disposed;

    public IReadOnlyList<MediaSessionSnapshot> Sessions { get; private set; } = Array.Empty<MediaSessionSnapshot>();
    public MediaSessionSnapshot? ActiveSession { get; private set; }

    public event EventHandler? SessionsUpdated;

    public async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (_manager is null || _disposed)
            {
                return;
            }

            _manager.SessionsChanged += Manager_SessionsChanged;
            _manager.CurrentSessionChanged += Manager_CurrentSessionChanged;

            await RefreshAsync();
        }
        catch (Exception ex)
        {
            CrashLogger.Log("MediaSession.Start", ex);
        }
    }

    public void SelectSession(string sessionId)
    {
        _preferredSessionId = sessionId;
        ScheduleRefresh(immediate: true);
    }

    public async Task TogglePlayPauseAsync()
    {
        var session = GetActiveWinRtSession();
        if (session is null)
        {
            return;
        }

        try
        {
            await session.TryTogglePlayPauseAsync();
            ScheduleRefresh(immediate: false);
        }
        catch (Exception ex)
        {
            CrashLogger.Log("MediaSession.PlayPause", ex);
        }
    }

    public async Task SkipNextAsync()
    {
        var session = GetActiveWinRtSession();
        if (session is null)
        {
            return;
        }

        try
        {
            await session.TrySkipNextAsync();
            ScheduleRefresh(immediate: false);
        }
        catch (Exception ex)
        {
            CrashLogger.Log("MediaSession.Next", ex);
        }
    }

    public async Task SkipPreviousAsync()
    {
        var session = GetActiveWinRtSession();
        if (session is null)
        {
            return;
        }

        try
        {
            await session.TrySkipPreviousAsync();
            ScheduleRefresh(immediate: false);
        }
        catch (Exception ex)
        {
            CrashLogger.Log("MediaSession.Previous", ex);
        }
    }

    public async Task SeekAsync(TimeSpan position)
    {
        var session = GetActiveWinRtSession();
        if (session is null)
        {
            return;
        }

        try
        {
            long ticks = Math.Max(0L, position.Ticks);
            await session.TryChangePlaybackPositionAsync(ticks);
            ScheduleRefresh(immediate: false);
        }
        catch (Exception ex)
        {
            CrashLogger.Log("MediaSession.Seek", ex);
        }
    }

    private GlobalSystemMediaTransportControlsSession? GetActiveWinRtSession()
    {
        string? activeId = ActiveSession?.SessionId;
        if (activeId is not null && _trackedSessions.TryGetValue(activeId, out var found))
        {
            return found;
        }

        return _manager?.GetCurrentSession();
    }

    private void Manager_SessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args)
    {
        ScheduleRefresh(immediate: false);
    }

    private void Manager_CurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        ScheduleRefresh(immediate: false);
    }

    private void Session_MediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        ScheduleRefresh(immediate: false);
    }

    private void Session_PlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
    {
        ScheduleRefresh(immediate: false);
    }

    private void Session_TimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
    {
        ScheduleRefresh(immediate: false);
    }

    private void ScheduleRefresh(bool immediate)
    {
        if (_disposed)
        {
            return;
        }

        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _debounceCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                if (!immediate)
                {
                    await Task.Delay(70, cts.Token);
                }

                if (!cts.IsCancellationRequested && !_disposed)
                {
                    await RefreshAsync();
                }
            }
            catch (OperationCanceledException)
            {
                // Coalesced by newer event
            }
            catch (Exception ex)
            {
                CrashLogger.Log("MediaSession.Refresh", ex);
            }
        });
    }

    private async Task RefreshAsync()
    {
        if (_disposed || _manager is null)
        {
            return;
        }

        await _refreshGate.WaitAsync();
        try
        {
            if (_disposed || _manager is null)
            {
                return;
            }

            var rawSessions = _manager.GetSessions();
            var currentSession = _manager.GetCurrentSession();
            string? currentAppId = currentSession?.SourceAppUserModelId;

            ReconcileSubscriptions(rawSessions);

            var snapshots = new List<MediaSessionSnapshot>(rawSessions.Count);
            int index = 0;

            foreach (var session in rawSessions)
            {
                string sessionId = BuildSessionId(session, index++);
                MediaSessionSnapshot? snapshot = await BuildSnapshotAsync(session, sessionId);
                if (snapshot is not null)
                {
                    snapshots.Add(snapshot);
                }
            }

            // Pick active session: user preference -> playing current -> any playing -> current -> first
            MediaSessionSnapshot? active = null;
            if (!string.IsNullOrEmpty(_preferredSessionId))
            {
                active = snapshots.FirstOrDefault(s =>
                    string.Equals(s.SessionId, _preferredSessionId, StringComparison.OrdinalIgnoreCase));
            }

            if (active is null)
            {
                _preferredSessionId = null;
                active = snapshots.FirstOrDefault(s =>
                    s.IsPlaying && string.Equals(s.SourceAppId, currentAppId, StringComparison.OrdinalIgnoreCase))
                    ?? snapshots.FirstOrDefault(s => s.IsPlaying)
                    ?? snapshots.FirstOrDefault(s => string.Equals(s.SourceAppId, currentAppId, StringComparison.OrdinalIgnoreCase))
                    ?? snapshots.FirstOrDefault();
            }

            Sessions = snapshots;
            ActiveSession = active;
            SessionsUpdated?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private void ReconcileSubscriptions(IReadOnlyList<GlobalSystemMediaTransportControlsSession> currentSessions)
    {
        var nextMap = new Dictionary<string, GlobalSystemMediaTransportControlsSession>(StringComparer.OrdinalIgnoreCase);
        int idx = 0;
        foreach (var s in currentSessions)
        {
            string id = BuildSessionId(s, idx++);
            nextMap[id] = s;
        }

        foreach (var (oldId, oldSession) in _trackedSessions)
        {
            if (!nextMap.ContainsKey(oldId))
            {
                UnhookSession(oldSession);
            }
        }

        foreach (var (id, session) in nextMap)
        {
            if (!_trackedSessions.TryGetValue(id, out var existing) || !ReferenceEquals(existing, session))
            {
                if (existing is not null)
                {
                    UnhookSession(existing);
                }

                session.MediaPropertiesChanged += Session_MediaPropertiesChanged;
                session.PlaybackInfoChanged += Session_PlaybackInfoChanged;
                session.TimelinePropertiesChanged += Session_TimelinePropertiesChanged;
            }
        }

        _trackedSessions.Clear();
        foreach (var kv in nextMap)
        {
            _trackedSessions[kv.Key] = kv.Value;
        }
    }

    private void UnhookSession(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            session.MediaPropertiesChanged -= Session_MediaPropertiesChanged;
            session.PlaybackInfoChanged -= Session_PlaybackInfoChanged;
            session.TimelinePropertiesChanged -= Session_TimelinePropertiesChanged;
        }
        catch
        {
            // Session may already be closed
        }
    }

    private async Task<MediaSessionSnapshot?> BuildSnapshotAsync(
        GlobalSystemMediaTransportControlsSession session,
        string sessionId)
    {
        try
        {
            string sourceAppId = session.SourceAppUserModelId ?? string.Empty;
            var playbackInfo = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();

            string title = string.Empty;
            string artist = string.Empty;
            string album = string.Empty;
            string subtitle = string.Empty;
            IRandomAccessStreamReference? thumbRef = null;

            try
            {
                var props = await session.TryGetMediaPropertiesAsync();
                if (props is not null)
                {
                    title = props.Title ?? string.Empty;
                    artist = props.Artist ?? string.Empty;
                    album = props.AlbumTitle ?? string.Empty;
                    subtitle = props.Subtitle ?? string.Empty;
                    thumbRef = props.Thumbnail;
                }
            }
            catch
            {
                // Some sessions briefly reject media properties during track transitions
            }

            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(artist))
            {
                // Keep playing sessions with fallback app title; drop completely empty ghost sessions
                if (playbackInfo?.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                {
                    return null;
                }
            }

            var identity = MediaAppResolver.Resolve(sourceAppId, title, $"{artist} {album} {subtitle}");
            bool isPlaying = playbackInfo?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var controls = playbackInfo?.Controls;

            TimeSpan start = timeline?.StartTime ?? TimeSpan.Zero;
            TimeSpan end = timeline?.EndTime ?? TimeSpan.Zero;
            TimeSpan rawPos = timeline?.Position ?? TimeSpan.Zero;
            TimeSpan duration = end > start ? end - start : TimeSpan.Zero;
            TimeSpan position = rawPos > start ? rawPos - start : TimeSpan.Zero;
            DateTimeOffset lastUpdated = timeline?.LastUpdatedTime ?? DateTimeOffset.UtcNow;
            if (lastUpdated.Year < 2000)
            {
                lastUpdated = DateTimeOffset.UtcNow;
            }

            string cacheKey = $"{sourceAppId}|{title}|{artist}";
            byte[]? artBytes = await LoadArtworkCachedAsync(cacheKey, thumbRef);

            return new MediaSessionSnapshot(
                SessionId: sessionId,
                SourceAppId: sourceAppId,
                AppDisplayName: identity.DisplayName,
                AppBadgeText: identity.ShortBadge,
                AccentHex: identity.AccentHex,
                Title: string.IsNullOrWhiteSpace(title) ? identity.DisplayName : title.Trim(),
                Artist: artist.Trim(),
                AlbumTitle: album.Trim(),
                IsPlaying: isPlaying,
                CanPlayPause: controls?.IsPlayPauseToggleEnabled ?? true,
                CanSkipNext: controls?.IsNextEnabled ?? false,
                CanSkipPrevious: controls?.IsPreviousEnabled ?? false,
                CanSeek: (controls?.IsPlaybackPositionEnabled ?? false) && duration > TimeSpan.Zero,
                Position: position,
                Duration: duration,
                TimelineUpdatedUtc: lastUpdated,
                ArtworkBytes: artBytes);
        }
        catch
        {
            return null;
        }
    }

    private async Task<byte[]?> LoadArtworkCachedAsync(string cacheKey, IRandomAccessStreamReference? thumbRef)
    {
        if (thumbRef is null)
        {
            return null;
        }

        if (_artworkCache.TryGetValue(cacheKey, out byte[]? cached))
        {
            return cached;
        }

        try
        {
            using IRandomAccessStreamWithContentType stream = await thumbRef.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > 8 * 1024 * 1024)
            {
                return null;
            }

            using var netStream = stream.AsStreamForRead();
            using var ms = new MemoryStream((int)stream.Size);
            await netStream.CopyToAsync(ms);
            byte[] bytes = ms.ToArray();

            if (_artworkCache.Count > 24)
            {
                _artworkCache.Clear();
            }

            _artworkCache[cacheKey] = bytes;
            return bytes;
        }
        catch
        {
            return null;
        }
    }

    private static string BuildSessionId(GlobalSystemMediaTransportControlsSession session, int index)
    {
        string app = string.IsNullOrWhiteSpace(session.SourceAppUserModelId) ? "unknown" : session.SourceAppUserModelId;
        return $"{app}#{index}";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();

        if (_manager is not null)
        {
            try
            {
                _manager.SessionsChanged -= Manager_SessionsChanged;
                _manager.CurrentSessionChanged -= Manager_CurrentSessionChanged;
            }
            catch { /* ignore */ }
            _manager = null;
        }

        foreach (var session in _trackedSessions.Values)
        {
            UnhookSession(session);
        }

        _trackedSessions.Clear();
        _artworkCache.Clear();
        _refreshGate.Dispose();
    }
}
