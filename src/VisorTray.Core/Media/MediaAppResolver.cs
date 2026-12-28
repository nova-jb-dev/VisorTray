namespace VisorTray.Core.Media;

public readonly record struct MediaAppIdentity(string DisplayName, string ShortBadge, string AccentHex);

public static class MediaAppResolver
{
    public static MediaAppIdentity Resolve(string? sourceAppUserModelId, string? title = null, string? subtitle = null)
    {
        string raw = sourceAppUserModelId ?? string.Empty;
        string lower = raw.ToLowerInvariant();
        string combinedMeta = $"{title} {subtitle}".ToLowerInvariant();

        if (lower.Contains("spotify"))
        {
            return new MediaAppIdentity("Spotify", "SPOT", "#1DB954");
        }

        if (lower.Contains("applemusic") || lower.Contains("itunes"))
        {
            return new MediaAppIdentity("Apple Music", "AM", "#FA243C");
        }

        if (lower.Contains("vlc"))
        {
            return new MediaAppIdentity("VLC", "VLC", "#FF8800");
        }

        if (lower.Contains("tidal"))
        {
            return new MediaAppIdentity("TIDAL", "TDL", "#38BDF8");
        }

        if (lower.Contains("foobar"))
        {
            return new MediaAppIdentity("foobar2000", "FB2K", "#F59E0B");
        }

        if (lower.Contains("zunemusic") || lower.Contains("mediaplayer"))
        {
            return new MediaAppIdentity("Media Player", "MP", "#60A5FA");
        }

        bool isYouTubeHint = combinedMeta.Contains("youtube");

        if (lower.Contains("chrome"))
        {
            return isYouTubeHint
                ? new MediaAppIdentity("YouTube · Chrome", "YT", "#FF4444")
                : new MediaAppIdentity("Chrome", "CHR", "#60A5FA");
        }

        if (lower.Contains("msedge") || lower.Contains("edge"))
        {
            return isYouTubeHint
                ? new MediaAppIdentity("YouTube · Edge", "YT", "#FF4444")
                : new MediaAppIdentity("Edge", "EDGE", "#38BDF8");
        }

        if (lower.Contains("firefox") || lower.Contains("308046b0af4a39cb"))
        {
            return isYouTubeHint
                ? new MediaAppIdentity("YouTube · Firefox", "YT", "#FF4444")
                : new MediaAppIdentity("Firefox", "FF", "#FB923C");
        }

        if (lower.Contains("brave"))
        {
            return isYouTubeHint
                ? new MediaAppIdentity("YouTube · Brave", "YT", "#FF4444")
                : new MediaAppIdentity("Brave", "BRV", "#F97316");
        }

        if (lower.Contains("opera"))
        {
            return new MediaAppIdentity("Opera", "OPR", "#EF4444");
        }

        if (lower.Contains("vivaldi"))
        {
            return new MediaAppIdentity("Vivaldi", "VIV", "#EF4444");
        }

        string cleaned = CleanRawAppId(raw);
        string badge = cleaned.Length <= 4
            ? cleaned.ToUpperInvariant()
            : cleaned[..3].ToUpperInvariant();

        return new MediaAppIdentity(cleaned, badge, "#38BDF8");
    }

    private static string CleanRawAppId(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "Media";
        }

        string name = raw.Trim();
        int bang = name.LastIndexOf('!');
        if (bang >= 0 && bang < name.Length - 1)
        {
            name = name[(bang + 1)..];
        }

        int slash = Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/'));
        if (slash >= 0 && slash < name.Length - 1)
        {
            name = name[(slash + 1)..];
        }

        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        int underscore = name.IndexOf('_');
        if (underscore > 0)
        {
            name = name[..underscore];
        }

        return string.IsNullOrWhiteSpace(name) ? "Media" : name;
    }
}
