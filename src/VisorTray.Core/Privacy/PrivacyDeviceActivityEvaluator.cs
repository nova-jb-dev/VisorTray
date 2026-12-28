namespace VisorTray.Core.Privacy;

public enum PrivacyDeviceKind
{
    Microphone,
    Camera
}

public sealed record PrivacyConsentEntry(
    PrivacyDeviceKind Kind,
    string KeyName,
    bool IsNonPackaged,
    long LastUsedTimeStart,
    long LastUsedTimeStop);

public sealed record ActivePrivacyApp(
    string DisplayName,
    string RawKeyName,
    bool UsesMicrophone,
    bool UsesCamera,
    long LastUsedTimeStart);

public sealed record PrivacyActivitySnapshot(
    bool IsMicrophoneActive,
    bool IsCameraActive,
    IReadOnlyList<ActivePrivacyApp> ActiveApps)
{
    public static PrivacyActivitySnapshot Empty { get; } = new(false, false, Array.Empty<ActivePrivacyApp>());

    public bool IsAnyActive => IsMicrophoneActive || IsCameraActive;

    public string PrimaryAppName => ActiveApps.Count > 0 ? ActiveApps[0].DisplayName : string.Empty;

    public string CompactStatusLabel => (IsMicrophoneActive, IsCameraActive) switch
    {
        (true, true) => "Cam & Mic",
        (false, true) => "Cam in use",
        (true, false) => "Mic in use",
        _ => string.Empty
    };

    public string CompactTooltip
    {
        get
        {
            if (!IsAnyActive)
            {
                return string.Empty;
            }

            string deviceLabel = (IsMicrophoneActive, IsCameraActive) switch
            {
                (true, true) => "Cam & Mic in use",
                (false, true) => "Cam in use",
                _ => "Mic in use"
            };

            if (ActiveApps.Count == 0)
            {
                return deviceLabel;
            }

            string appList = ActiveApps.Count == 1
                ? ActiveApps[0].DisplayName
                : $"{ActiveApps[0].DisplayName} (+{ActiveApps.Count - 1})";

            return $"{deviceLabel} · {appList}";
        }
    }

    public string ExpandedBadgeText
    {
        get
        {
            if (!IsAnyActive)
            {
                return string.Empty;
            }

            string prefix = CompactStatusLabel;
            if (ActiveApps.Count == 0)
            {
                return prefix;
            }

            return ActiveApps.Count == 1
                ? $"{prefix} · {ActiveApps[0].DisplayName}"
                : $"{prefix} · {ActiveApps[0].DisplayName} +{ActiveApps.Count - 1}";
        }
    }

    public bool StructurallyEquals(PrivacyActivitySnapshot? other)
    {
        if (other is null)
        {
            return false;
        }

        if (IsMicrophoneActive != other.IsMicrophoneActive ||
            IsCameraActive != other.IsCameraActive ||
            ActiveApps.Count != other.ActiveApps.Count)
        {
            return false;
        }

        for (int i = 0; i < ActiveApps.Count; i++)
        {
            ActivePrivacyApp left = ActiveApps[i];
            ActivePrivacyApp right = other.ActiveApps[i];
            if (!string.Equals(left.DisplayName, right.DisplayName, StringComparison.OrdinalIgnoreCase) ||
                left.UsesMicrophone != right.UsesMicrophone ||
                left.UsesCamera != right.UsesCamera)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Pure-C# evaluator for Windows CapabilityAccessManager\ConsentStore microphone &amp; webcam entries.
/// </summary>
public static class PrivacyDeviceActivityEvaluator
{
    private static readonly Dictionary<string, string> KnownAppNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ms-teams"] = "Teams",
        ["msteams"] = "Teams",
        ["teams"] = "Teams",
        ["zoom"] = "Zoom",
        ["cpthost"] = "Zoom",
        ["discord"] = "Discord",
        ["discordptb"] = "Discord",
        ["discordcanary"] = "Discord",
        ["slack"] = "Slack",
        ["chrome"] = "Chrome",
        ["msedge"] = "Edge",
        ["brave"] = "Brave",
        ["firefox"] = "Firefox",
        ["opera"] = "Opera",
        ["vivaldi"] = "Vivaldi",
        ["obs64"] = "OBS Studio",
        ["obs32"] = "OBS Studio",
        ["obs"] = "OBS Studio",
        ["webexhost"] = "Webex",
        ["ciscocollabhost"] = "Webex",
        ["atmgr"] = "Webex",
        ["whatsapp"] = "WhatsApp",
        ["whatsappdesktop"] = "WhatsApp",
        ["telegram"] = "Telegram",
        ["signal"] = "Signal",
        ["skype"] = "Skype",
        ["skypeapp"] = "Skype",
        ["windowscamera"] = "Camera",
        ["windowssoundrecorder"] = "Sound Recorder",
        ["soundrec"] = "Sound Recorder",
        ["soundrecorder"] = "Sound Recorder",
        ["voicerecorder"] = "Sound Recorder",
        ["audacity"] = "Audacity",
        ["nvidia broadcast"] = "NVIDIA Broadcast",
        ["nvidia broadcast ui"] = "NVIDIA Broadcast",
        ["loom"] = "Loom",
        ["snagit32"] = "Snagit",
        ["snagit64"] = "Snagit",
        ["sharex"] = "ShareX",
        ["steam"] = "Steam",
        ["steamwebhelper"] = "Steam"
    };

    public static PrivacyActivitySnapshot Evaluate(IEnumerable<PrivacyConsentEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var byApp = new Dictionary<string, ActivePrivacyApp>(StringComparer.OrdinalIgnoreCase);

        foreach (PrivacyConsentEntry entry in entries)
        {
            // Windows marks active access either with LastUsedTimeStop == 0 OR by updating
            // LastUsedTimeStart ahead of the previous session's LastUsedTimeStop.
            bool isActive = entry.LastUsedTimeStart > 0 &&
                            (entry.LastUsedTimeStop == 0 || entry.LastUsedTimeStop < entry.LastUsedTimeStart);
            if (!isActive)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(entry.KeyName))
            {
                continue;
            }

            string displayName = ResolveFriendlyAppName(entry.KeyName, entry.IsNonPackaged);
            if (string.IsNullOrWhiteSpace(displayName) ||
                string.Equals(displayName, "VisorTray", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            bool isMic = entry.Kind == PrivacyDeviceKind.Microphone;
            bool isCam = entry.Kind == PrivacyDeviceKind.Camera;

            if (byApp.TryGetValue(displayName, out ActivePrivacyApp? existing))
            {
                byApp[displayName] = existing with
                {
                    UsesMicrophone = existing.UsesMicrophone || isMic,
                    UsesCamera = existing.UsesCamera || isCam,
                    LastUsedTimeStart = Math.Max(existing.LastUsedTimeStart, entry.LastUsedTimeStart)
                };
            }
            else
            {
                byApp[displayName] = new ActivePrivacyApp(
                    DisplayName: displayName,
                    RawKeyName: entry.KeyName,
                    UsesMicrophone: isMic,
                    UsesCamera: isCam,
                    LastUsedTimeStart: entry.LastUsedTimeStart);
            }
        }

        if (byApp.Count == 0)
        {
            return PrivacyActivitySnapshot.Empty;
        }

        var ordered = byApp.Values
            .OrderByDescending(a => a.LastUsedTimeStart)
            .ThenBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        bool micActive = ordered.Any(a => a.UsesMicrophone);
        bool camActive = ordered.Any(a => a.UsesCamera);

        return new PrivacyActivitySnapshot(micActive, camActive, ordered);
    }

    public static string ResolveFriendlyAppName(string keyName, bool isNonPackaged)
    {
        if (string.IsNullOrWhiteSpace(keyName))
        {
            return string.Empty;
        }

        string token = keyName.Trim();

        if (isNonPackaged)
        {
            // NonPackaged keys escape path separators with '#' (e.g. C:#Program Files#...#Discord.exe)
            string[] segments = token.Split(['#', '\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            token = segments.Length > 0 ? segments[^1] : token;

            if (token.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                token = token[..^4];
            }
        }
        else
        {
            // Packaged app family names look like "MSTeams_8wekyb3d8bbwe" or "5319275A.WhatsAppDesktop_cv1g1gvanyjgm"
            int underscore = token.LastIndexOf('_');
            if (underscore > 0)
            {
                token = token[..underscore];
            }

            if (token.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase))
            {
                token = token["Microsoft.".Length..];
            }

            // Strip Store hex publisher prefixes like "5319275A.WhatsAppDesktop"
            int dot = token.IndexOf('.');
            if (dot > 0 && dot < token.Length - 1)
            {
                string prefix = token[..dot];
                bool isHexOrNumeric = prefix.All(c => char.IsAsciiHexDigit(c));
                if (isHexOrNumeric)
                {
                    token = token[(dot + 1)..];
                }
            }
        }

        token = token.Trim();
        if (string.IsNullOrEmpty(token))
        {
            return "App";
        }

        if (KnownAppNames.TryGetValue(token, out string? mapped))
        {
            return mapped;
        }

        // Substring fallbacks for versioned / multi-part identifiers (e.g. "MicrosoftTeams" or "ZoomWorkplace")
        if (token.Contains("Teams", StringComparison.OrdinalIgnoreCase))
        {
            return "Teams";
        }

        if (token.Contains("WhatsApp", StringComparison.OrdinalIgnoreCase))
        {
            return "WhatsApp";
        }

        if (token.Contains("Webex", StringComparison.OrdinalIgnoreCase))
        {
            return "Webex";
        }

        if (token.Contains("WindowsCamera", StringComparison.OrdinalIgnoreCase))
        {
            return "Camera";
        }

        // Clean up separators and capitalize first character
        string cleaned = token.Replace('_', ' ').Replace('-', ' ').Trim();
        return cleaned.Length > 1
            ? char.ToUpperInvariant(cleaned[0]) + cleaned[1..]
            : cleaned.ToUpperInvariant();
    }
}
