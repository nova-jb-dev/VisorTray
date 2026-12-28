using System.Text.RegularExpressions;

namespace VisorTray.Core.Hud;

public enum ConnectedDeviceCategory
{
    Headphones,
    Speakers,
    Microphone,
    Keyboard,
    Mouse,
    Camera,
    Controller,
    UsbDevice
}

public sealed record DeviceConnectedNotification(
    ConnectedDeviceCategory Category,
    string Glyph,
    string DeviceName,
    string AccentHex,
    int Priority,
    bool IsConnected = true)
{
    public string DisplayMessage => IsConnected
        ? $"{DeviceName} connected"
        : $"{DeviceName} disconnected";
}

/// <summary>
/// Classifies newly connected audio endpoints and USB/HID peripherals into clean
/// heads-up visor notifications with icons, cleaned names, and noise filtering.
/// </summary>
public static partial class DeviceConnectionClassifier
{
    private static readonly string[] IgnoredGenericNames =
    [
        "usb composite device",
        "usb input device",
        "usb root hub",
        "generic usb hub",
        "generic superspeed usb hub",
        "hid-compliant vendor-defined device",
        "hid-compliant consumer control device",
        "hid-compliant system controller",
        "hid-compliant device",
        "hid-compliant wireless radio controls",
        "microsoft input configuration device",
        "converted portable device control device"
    ];

    public static DeviceConnectedNotification? Classify(
        string? rawDeviceName,
        ConnectedDeviceCategory? hintCategory = null,
        bool isAudioEndpoint = false,
        bool isConnected = true)
    {
        if (string.IsNullOrWhiteSpace(rawDeviceName))
        {
            return null;
        }

        string trimmed = rawDeviceName.Trim();
        if (!isAudioEndpoint && IsGenericNoise(trimmed))
        {
            return null;
        }

        string cleaned = CleanDeviceName(trimmed, isAudioEndpoint);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return null;
        }

        ConnectedDeviceCategory category = ResolveCategory(trimmed, cleaned, hintCategory, isAudioEndpoint);
        string glyph = GetGlyph(category);
        string accentHex = isConnected ? GetAccentHex(category) : "#94A3B8";
        int priority = GetPriority(category, isAudioEndpoint);

        return new DeviceConnectedNotification(category, glyph, cleaned, accentHex, priority, isConnected);
    }

    public static string CleanDeviceName(string rawName, bool isAudioEndpoint)
    {
        string name = rawName.Trim();

        // Windows audio endpoints often look like "Headphones (WH-1000XM5)" or "Headset (AirPods Pro Hands-Free)"
        if (isAudioEndpoint)
        {
            Match parenMatch = AudioPrefixPattern().Match(name);
            if (parenMatch.Success && !string.IsNullOrWhiteSpace(parenMatch.Groups[1].Value))
            {
                name = parenMatch.Groups[1].Value.Trim();
            }

            name = BluetoothProfileSuffixPattern().Replace(name, string.Empty).Trim();
        }

        name = MultiSpacePattern().Replace(name, " ").Trim(' ', '-', '–');
        return string.IsNullOrWhiteSpace(name) ? rawName.Trim() : name;
    }

    public static bool IsGenericNoise(string deviceName)
    {
        string lower = deviceName.Trim().ToLowerInvariant();
        if (lower.Length < 2)
        {
            return true;
        }

        foreach (string noise in IgnoredGenericNames)
        {
            if (lower == noise || lower.StartsWith(noise + " (", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static ConnectedDeviceCategory ResolveCategory(
        string rawName,
        string cleanedName,
        ConnectedDeviceCategory? hint,
        bool isAudioEndpoint)
    {
        string text = $"{rawName} {cleanedName}".ToLowerInvariant();

        if (ContainsAny(text, "headphone", "headset", "earbud", "airpod", "galaxy buds", "pixel buds", "wh-1000", "wf-1000", "quietcomfort", "arctis", "kraken", "jabra", "beats", "hands-free", "earphone"))
        {
            return ConnectedDeviceCategory.Headphones;
        }

        if (ContainsAny(text, "webcam", "camera", "brio", "c920", "c922", "streamcam", "facecam", "cam link"))
        {
            return ConnectedDeviceCategory.Camera;
        }

        if (ContainsAny(text, "controller", "gamepad", "xbox", "dualsense", "dualshock", "joystick", "8bitdo"))
        {
            return ConnectedDeviceCategory.Controller;
        }

        if (ContainsAny(text, "keyboard", "keychron", "numpad", "hid keyboard"))
        {
            return ConnectedDeviceCategory.Keyboard;
        }

        if (ContainsAny(text, "mouse", "trackball", "trackpad", "touchpad", "mx master", "deathadder", "superlight", "g502", "g305", "viper"))
        {
            return ConnectedDeviceCategory.Mouse;
        }

        if (ContainsAny(text, "microphone", "quadcast", "yeti", "shure", "snowball", "wave:3", "wave:1", "fifine", "at2020", "podmic", "mic "))
        {
            return ConnectedDeviceCategory.Microphone;
        }

        if (hint.HasValue)
        {
            return hint.Value;
        }

        if (isAudioEndpoint)
        {
            return ConnectedDeviceCategory.Speakers;
        }

        return ConnectedDeviceCategory.UsbDevice;
    }

    public static string GetGlyph(ConnectedDeviceCategory category) => category switch
    {
        ConnectedDeviceCategory.Headphones => "🎧",
        ConnectedDeviceCategory.Speakers => "🔊",
        ConnectedDeviceCategory.Microphone => "🎙",
        ConnectedDeviceCategory.Keyboard => "⌨",
        ConnectedDeviceCategory.Mouse => "🖱",
        ConnectedDeviceCategory.Camera => "📷",
        ConnectedDeviceCategory.Controller => "🎮",
        _ => "🔌"
    };

    private static string GetAccentHex(ConnectedDeviceCategory category) => category switch
    {
        ConnectedDeviceCategory.Headphones or ConnectedDeviceCategory.Speakers => "#38BDF8",
        ConnectedDeviceCategory.Microphone => "#F97316",
        ConnectedDeviceCategory.Camera => "#22C55E",
        ConnectedDeviceCategory.Controller => "#A855F7",
        _ => "#38BDF8"
    };

    private static int GetPriority(ConnectedDeviceCategory category, bool isAudioEndpoint) => category switch
    {
        ConnectedDeviceCategory.Headphones when isAudioEndpoint => 100,
        ConnectedDeviceCategory.Headphones => 95,
        ConnectedDeviceCategory.Camera => 90,
        ConnectedDeviceCategory.Controller => 85,
        ConnectedDeviceCategory.Keyboard => 80,
        ConnectedDeviceCategory.Mouse => 80,
        ConnectedDeviceCategory.Speakers when isAudioEndpoint => 75,
        ConnectedDeviceCategory.Microphone when isAudioEndpoint => 70,
        ConnectedDeviceCategory.Microphone => 65,
        _ => 40
    };

    private static bool ContainsAny(string haystack, params string[] needles)
    {
        foreach (string needle in needles)
        {
            if (haystack.Contains(needle, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"^(?:Headphones|Headset|Headset Earphone|Headset Microphone|Speakers|Speaker|Microphone|Line In|Digital Audio(?: \(S/PDIF\))?)\s*\((.+)\)$", RegexOptions.IgnoreCase)]
    private static partial Regex AudioPrefixPattern();

    [GeneratedRegex(@"\s*(?:Hands-Free(?:\s+AG)?\s*Audio|Hands-Free|Stereo|Audio)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex BluetoothProfileSuffixPattern();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpacePattern();
}

/// <summary>
/// Coalesces multi-interface hardware arrivals (e.g. a USB headset firing USB + HID + Output + Input
/// within ~450ms) into a single clean notification and suppresses rapid duplicates.
/// </summary>
public sealed class DeviceArrivalCoalescer
{
    private readonly TimeSpan _duplicateCooldown;
    private readonly Dictionary<string, DateTimeOffset> _recentlyNotified = new(StringComparer.OrdinalIgnoreCase);
    private DeviceConnectedNotification? _pendingBest;

    public DeviceArrivalCoalescer(TimeSpan? duplicateCooldown = null)
    {
        _duplicateCooldown = duplicateCooldown ?? TimeSpan.FromSeconds(5);
    }

    public bool Offer(DeviceConnectedNotification candidate, DateTimeOffset nowUtc)
    {
        PruneExpired(nowUtc);

        string key = NormalizeKey(candidate);
        if (_recentlyNotified.TryGetValue(key, out DateTimeOffset lastUtc) &&
            (nowUtc - lastUtc) < _duplicateCooldown)
        {
            return false;
        }

        if (_pendingBest is null || candidate.Priority > _pendingBest.Priority)
        {
            _pendingBest = candidate;
        }

        return true;
    }

    public DeviceConnectedNotification? FlushBest(DateTimeOffset nowUtc)
    {
        DeviceConnectedNotification? best = _pendingBest;
        _pendingBest = null;

        if (best is null)
        {
            return null;
        }

        PruneExpired(nowUtc);
        string key = NormalizeKey(best);
        if (_recentlyNotified.TryGetValue(key, out DateTimeOffset lastUtc) &&
            (nowUtc - lastUtc) < _duplicateCooldown)
        {
            return null;
        }

        _recentlyNotified[key] = nowUtc;
        return best;
    }

    public void Reset()
    {
        _pendingBest = null;
        _recentlyNotified.Clear();
    }

    private static string NormalizeKey(DeviceConnectedNotification item) =>
        $"{(item.IsConnected ? "in" : "out")}|{item.DeviceName.Trim().ToLowerInvariant()}";

    private void PruneExpired(DateTimeOffset nowUtc)
    {
        if (_recentlyNotified.Count == 0)
        {
            return;
        }

        var expired = _recentlyNotified
            .Where(kv => (nowUtc - kv.Value) >= _duplicateCooldown)
            .Select(kv => kv.Key)
            .ToList();

        foreach (string key in expired)
        {
            _recentlyNotified.Remove(key);
        }
    }
}
