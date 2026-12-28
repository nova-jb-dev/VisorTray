using VisorTray.Core.Media;
using VisorTray.Core.Settings;
using VisorTray.Core.Visor;
using Xunit;

namespace VisorTray.Tests;

public sealed class MediaModelsTests
{
    [Theory]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Song", "Artist", "Spotify", "SPOT", "#1DB954")]
    [InlineData("Spotify.exe", "Track", "Band", "Spotify", "SPOT", "#1DB954")]
    [InlineData("Chrome", "Lofi Girl - YouTube", "", "YouTube · Chrome", "YT", "#FF4444")]
    [InlineData("MSEdge", "Podcast Episode", "Channel", "Edge", "EDGE", "#38BDF8")]
    [InlineData("vlc.exe", "Movie.mkv", "", "VLC", "VLC", "#FF8800")]
    public void MediaAppResolver_IdentifiesAppsAndYouTubeHints(
        string aumid,
        string title,
        string subtitle,
        string expectedName,
        string expectedBadge,
        string expectedAccent)
    {
        var id = MediaAppResolver.Resolve(aumid, title, subtitle);

        Assert.Equal(expectedName, id.DisplayName);
        Assert.Equal(expectedBadge, id.ShortBadge);
        Assert.Equal(expectedAccent, id.AccentHex);
    }

    [Fact]
    public void TimelineEstimator_ExtrapolatesWhenPlaying_AndClampsToDuration()
    {
        var updated = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        var playing = new MediaSessionSnapshot(
            SessionId: "s1",
            SourceAppId: "Spotify.exe",
            AppDisplayName: "Spotify",
            AppBadgeText: "SPOT",
            AccentHex: "#1DB954",
            Title: "Track",
            Artist: "Artist",
            AlbumTitle: "Album",
            IsPlaying: true,
            CanPlayPause: true,
            CanSkipNext: true,
            CanSkipPrevious: true,
            CanSeek: true,
            Position: TimeSpan.FromSeconds(30),
            Duration: TimeSpan.FromSeconds(100),
            TimelineUpdatedUtc: updated);

        Assert.Equal(TimeSpan.FromSeconds(45), TimelineEstimator.EstimatePosition(playing, updated.AddSeconds(15)));
        Assert.Equal(TimeSpan.FromSeconds(100), TimelineEstimator.EstimatePosition(playing, updated.AddSeconds(500)));

        var paused = playing with { IsPlaying = false };
        Assert.Equal(TimeSpan.FromSeconds(30), TimelineEstimator.EstimatePosition(paused, updated.AddSeconds(15)));
    }

    [Fact]
    public void TimelineEstimator_FormatsMinutesAndHoursCleanly()
    {
        Assert.Equal("0:05", TimelineEstimator.FormatTimestamp(TimeSpan.FromSeconds(5)));
        Assert.Equal("3:42", TimelineEstimator.FormatTimestamp(TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(42)));
        Assert.Equal("1:05:09", TimelineEstimator.FormatTimestamp(new TimeSpan(1, 5, 9)));
    }

    [Fact]
    public void TrackChangeDetector_IgnoresInitialLoadAndDuplicates_FiresOnNewPlayingTrack()
    {
        var detector = new TrackChangeDetector();
        var trackA = MakeSession("Song A", "Artist 1", isPlaying: true);
        var trackB = MakeSession("Song B", "Artist 2", isPlaying: true);
        var trackBPaused = MakeSession("Song B", "Artist 2", isPlaying: false);

        // First observation establishes baseline without triggering peek
        Assert.False(detector.Observe(trackA));
        // Duplicate metadata refresh does not re-trigger
        Assert.False(detector.Observe(trackA));
        // New playing track triggers peek
        Assert.True(detector.Observe(trackB));
        // Pausing same track does not re-trigger
        Assert.False(detector.Observe(trackBPaused));
    }

    [Fact]
    public void AudioWaveformSmoother_RisesWithPeakAndDecaysToIdleWhenPaused()
    {
        var smoother = new AudioWaveformSmoother();
        Assert.True(smoother.IsIdle);

        for (int i = 0; i < 15; i++)
        {
            smoother.Update(audioPeak: 0.85, isPlaying: true, deltaSeconds: 0.045);
        }

        Assert.False(smoother.IsIdle);
        Assert.All(smoother.Bars, b => Assert.InRange(b, 0.18, 1.0));

        for (int i = 0; i < 40; i++)
        {
            smoother.Update(audioPeak: 0.0, isPlaying: false, deltaSeconds: 0.045);
        }

        Assert.True(smoother.IsIdle);
    }

    [Fact]
    public void VisorStateMachine_TransientPeek_WakesAndReturnsToIdle()
    {
        var sm = new VisorStateMachine(VisorIdleMode.AutoHideEdgeStrip);
        Assert.Equal(VisorVisualState.EdgeStrip, sm.CurrentState);

        sm.SetTransientPeek(true);
        Assert.Equal(VisorVisualState.Peek, sm.CurrentState);

        sm.SetTransientPeek(false);
        Assert.Equal(VisorVisualState.EdgeStrip, sm.CurrentState);
    }

    [Fact]
    public void MediaSessionSelector_AutoSwitchesBackToYouTube_WhenSpotifyPausedAndYouTubeResumed()
    {
        var selector = new MediaSessionSelector();

        var bravePlaying = MakeSession("YouTube Video", "Channel", isPlaying: true, id: "brave.exe", appId: "brave.exe");
        var spotifyPlaying = MakeSession("Track 1", "Band", isPlaying: true, id: "Spotify.exe", appId: "Spotify.exe");
        var spotifyPaused = spotifyPlaying with { IsPlaying = false };
        var bravePaused = bravePlaying with { IsPlaying = false };

        // 1. Brave YouTube is playing
        Assert.Equal("brave.exe", selector.SelectActive([bravePlaying], "brave.exe")?.SessionId);

        // 2. Spotify opens and starts playing -> switches to Spotify
        Assert.Equal("Spotify.exe", selector.SelectActive([bravePaused, spotifyPlaying], "Spotify.exe")?.SessionId);

        // Even if user previously clicked Spotify chip in switcher
        selector.SelectManual("Spotify.exe", [bravePaused, spotifyPlaying]);
        Assert.Equal("Spotify.exe", selector.SelectActive([bravePaused, spotifyPlaying], "Spotify.exe")?.SessionId);

        // 3. User pauses Spotify
        Assert.Equal("Spotify.exe", selector.SelectActive([bravePaused, spotifyPaused], "Spotify.exe")?.SessionId);

        // 4. User resumes Brave YouTube -> MUST auto-switch back to Brave YouTube immediately!
        Assert.Equal("brave.exe", selector.SelectActive([bravePlaying, spotifyPaused], "Spotify.exe")?.SessionId);
    }

    [Fact]
    public void MediaSessionSelector_YieldsFromManualSelection_WhenActivePausesWhileAnotherPlays()
    {
        var selector = new MediaSessionSelector();

        var bravePlaying = MakeSession("YouTube Video", "Channel", isPlaying: true, id: "brave.exe", appId: "brave.exe");
        var spotifyPlaying = MakeSession("Track 1", "Band", isPlaying: true, id: "Spotify.exe", appId: "Spotify.exe");
        var spotifyPaused = spotifyPlaying with { IsPlaying = false };

        // Both playing, user clicks Spotify chip
        selector.SelectActive([bravePlaying, spotifyPlaying], "Spotify.exe");
        selector.SelectManual("Spotify.exe", [bravePlaying, spotifyPlaying]);
        Assert.Equal("Spotify.exe", selector.SelectActive([bravePlaying, spotifyPlaying], "Spotify.exe")?.SessionId);

        // User pauses Spotify while Brave is still playing -> automatically switches to Brave
        Assert.Equal("brave.exe", selector.SelectActive([bravePlaying, spotifyPaused], "Spotify.exe")?.SessionId);
    }

    private static MediaSessionSnapshot MakeSession(
        string title,
        string artist,
        bool isPlaying,
        string id = "s1",
        string appId = "Spotify.exe") =>
        new(
            SessionId: id,
            SourceAppId: appId,
            AppDisplayName: appId,
            AppBadgeText: "APP",
            AccentHex: "#1DB954",
            Title: title,
            Artist: artist,
            AlbumTitle: string.Empty,
            IsPlaying: isPlaying,
            CanPlayPause: true,
            CanSkipNext: true,
            CanSkipPrevious: true,
            CanSeek: true,
            Position: TimeSpan.Zero,
            Duration: TimeSpan.FromMinutes(3),
            TimelineUpdatedUtc: DateTimeOffset.UtcNow);
}
