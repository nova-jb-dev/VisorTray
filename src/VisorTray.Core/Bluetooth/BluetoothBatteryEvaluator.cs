namespace VisorTray.Core.Bluetooth;

public sealed record BluetoothDeviceBattery(
    string DeviceInstanceId,
    string DeviceName,
    int BatteryPercent,
    bool IsConnected = true);

public sealed record BluetoothBatteryBadge(
    int Percent,
    string Text,
    string AccentHex,
    bool IsLow);

public sealed record LowBatteryPeekAlert(
    string DeviceInstanceId,
    string DeviceName,
    int BatteryPercent,
    string Glyph,
    string AccentHex);

/// <summary>
/// Pure-C# evaluator for Bluetooth peripheral battery levels: matches Windows PnP
/// Bluetooth device names to Core Audio render/capture endpoints, formats battery badges,
/// and tracks low-battery alert cooldowns (once per charge cycle at &lt;= 20%).
/// </summary>
public sealed class BluetoothBatteryEvaluator
{
    public const int LowBatteryThreshold = 20;
    public const int ReArmThreshold = 25;

    private static readonly string[] NoiseSuffixes =
    [
        "hands-free ag audio",
        "hands-free audio",
        "hands-free ag",
        "hands-free",
        "avrcp transport",
        "a2dp snk",
        "stereo",
        "headset",
        "headphones",
        "earbuds",
        "speakers",
        "microphone",
        "audio",
        "find my"
    ];

    private readonly HashSet<string> _alertedDeviceKeys = new(StringComparer.OrdinalIgnoreCase);

    public static BluetoothBatteryBadge FormatBadge(int batteryPercent)
    {
        int pct = Math.Clamp(batteryPercent, 0, 100);
        if (pct <= LowBatteryThreshold)
        {
            return new BluetoothBatteryBadge(pct, $"🪫 {pct}%", "#EF4444", IsLow: true);
        }

        if (pct <= 45)
        {
            return new BluetoothBatteryBadge(pct, $"🔋 {pct}%", "#F59E0B", IsLow: false);
        }

        return new BluetoothBatteryBadge(pct, $"🔋 {pct}%", "#34D399", IsLow: false);
    }

    public static IReadOnlyList<BluetoothDeviceBattery> SortConnectedByLowestBattery(
        IReadOnlyList<BluetoothDeviceBattery>? readings)
    {
        if (readings is null || readings.Count == 0)
        {
            return Array.Empty<BluetoothDeviceBattery>();
        }

        return readings
            .Where(r => r.IsConnected && r.BatteryPercent is >= 0 and <= 100)
            .OrderBy(r => r.BatteryPercent)
            .ThenBy(r => r.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static BluetoothDeviceBattery? GetLowestConnectedBattery(
        IReadOnlyList<BluetoothDeviceBattery>? readings)
    {
        IReadOnlyList<BluetoothDeviceBattery> sorted = SortConnectedByLowestBattery(readings);
        if (sorted.Count == 0)
        {
            return null;
        }

        return sorted.FirstOrDefault(r => r.BatteryPercent > 0) ?? sorted[0];
    }

    public static string ClassifyDeviceGlyph(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return "🔋";
        }

        string lower = deviceName.Trim().ToLowerInvariant();
        if (lower.Contains("mouse", StringComparison.Ordinal) ||
            lower.Contains("mx master", StringComparison.Ordinal) ||
            lower.Contains("mx anywhere", StringComparison.Ordinal) ||
            lower.Contains("mx vertical", StringComparison.Ordinal) ||
            lower.Contains("trackball", StringComparison.Ordinal) ||
            lower.Contains("deathadder", StringComparison.Ordinal) ||
            lower.Contains("viper", StringComparison.Ordinal) ||
            lower.Contains("basilisk", StringComparison.Ordinal) ||
            lower.Contains("superlight", StringComparison.Ordinal))
        {
            return "🖱";
        }

        if (lower.Contains("keyboard", StringComparison.Ordinal) ||
            lower.Contains("keychron", StringComparison.Ordinal) ||
            lower.Contains("mx keys", StringComparison.Ordinal) ||
            lower.Contains("nuphy", StringComparison.Ordinal) ||
            lower.Contains("k380", StringComparison.Ordinal))
        {
            return "⌨";
        }

        if (lower.Contains("controller", StringComparison.Ordinal) ||
            lower.Contains("xbox", StringComparison.Ordinal) ||
            lower.Contains("dualsense", StringComparison.Ordinal) ||
            lower.Contains("dualshock", StringComparison.Ordinal) ||
            lower.Contains("gamepad", StringComparison.Ordinal) ||
            lower.Contains("pro controller", StringComparison.Ordinal))
        {
            return "🎮";
        }

        if (lower.Contains("mic", StringComparison.Ordinal))
        {
            return "🎙";
        }

        if (lower.Contains("headphone", StringComparison.Ordinal) ||
            lower.Contains("headset", StringComparison.Ordinal) ||
            lower.Contains("airpod", StringComparison.Ordinal) ||
            lower.Contains("buds", StringComparison.Ordinal) ||
            lower.Contains("earbud", StringComparison.Ordinal) ||
            lower.Contains("wh-", StringComparison.Ordinal) ||
            lower.Contains("wf-", StringComparison.Ordinal) ||
            lower.Contains("bose", StringComparison.Ordinal) ||
            lower.Contains("qc", StringComparison.Ordinal) ||
            lower.Contains("jabra", StringComparison.Ordinal) ||
            lower.Contains("beats", StringComparison.Ordinal) ||
            lower.Contains("sennheiser", StringComparison.Ordinal) ||
            lower.Contains("momentum", StringComparison.Ordinal) ||
            lower.Contains("arctis", StringComparison.Ordinal))
        {
            return "🎧";
        }

        return "🔌";
    }

    public static bool TryMatchAudioEndpoint(
        string? endpointName,
        IReadOnlyList<BluetoothDeviceBattery>? readings,
        out BluetoothDeviceBattery match)
    {
        match = null!;
        if (string.IsNullOrWhiteSpace(endpointName) || readings is null || readings.Count == 0)
        {
            return false;
        }

        string endpointFull = NormalizeDeviceName(endpointName);
        string endpointParen = NormalizeDeviceName(ExtractParenthesizedName(endpointName));
        if (string.IsNullOrEmpty(endpointFull) && string.IsNullOrEmpty(endpointParen))
        {
            return false;
        }

        BluetoothDeviceBattery? best = null;
        int bestScore = 0;

        foreach (BluetoothDeviceBattery reading in readings)
        {
            if (!reading.IsConnected || reading.BatteryPercent is < 0 or > 100)
            {
                continue;
            }

            string candidate = NormalizeDeviceName(reading.DeviceName);
            if (candidate.Length < 2)
            {
                continue;
            }

            int score = ScoreMatch(endpointFull, endpointParen, candidate);
            if (score > bestScore)
            {
                bestScore = score;
                best = reading;
            }
        }

        if (best is not null && bestScore >= 70)
        {
            match = best;
            return true;
        }

        return false;
    }

    public IReadOnlyList<LowBatteryPeekAlert> ObserveSnapshot(IReadOnlyList<BluetoothDeviceBattery>? readings)
    {
        var alerts = new List<LowBatteryPeekAlert>();
        var presentKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (readings is not null)
        {
            foreach (BluetoothDeviceBattery reading in readings)
            {
                if (!reading.IsConnected)
                {
                    continue;
                }

                string key = BuildAlertKey(reading);
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                presentKeys.Add(key);
                int pct = Math.Clamp(reading.BatteryPercent, 0, 100);

                if (pct >= ReArmThreshold)
                {
                    _alertedDeviceKeys.Remove(key);
                    continue;
                }

                // Ignore 0% sentinel values reported by some drivers during initial connect before GATT reads complete
                if (pct >= 1 && pct <= LowBatteryThreshold && _alertedDeviceKeys.Add(key))
                {
                    alerts.Add(new LowBatteryPeekAlert(
                        DeviceInstanceId: reading.DeviceInstanceId,
                        DeviceName: reading.DeviceName.Trim(),
                        BatteryPercent: pct,
                        Glyph: "🪫",
                        AccentHex: "#EF4444"));
                }
            }
        }

        // Re-arm any device that disconnected so it can alert cleanly on a future reconnect
        _alertedDeviceKeys.RemoveWhere(k => !presentKeys.Contains(k));
        return alerts;
    }

    public void Reset() => _alertedDeviceKeys.Clear();

    public static string NormalizeDeviceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        string lower = name.Trim().ToLowerInvariant();
        foreach (string suffix in NoiseSuffixes)
        {
            lower = lower.Replace(suffix, " ", StringComparison.Ordinal);
        }

        var chars = new char[lower.Length];
        int len = 0;
        bool lastWasSpace = true;

        foreach (char c in lower)
        {
            if (char.IsLetterOrDigit(c))
            {
                chars[len++] = c;
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                chars[len++] = ' ';
                lastWasSpace = true;
            }
        }

        return new string(chars, 0, len).Trim();
    }

    private static string ExtractParenthesizedName(string endpointName)
    {
        int open = endpointName.IndexOf('(');
        int close = endpointName.LastIndexOf(')');
        if (open >= 0 && close > open + 1)
        {
            return endpointName[(open + 1)..close];
        }

        return string.Empty;
    }

    private static int ScoreMatch(string endpointFull, string endpointParen, string candidate)
    {
        int score = 0;

        if (!string.IsNullOrEmpty(endpointParen))
        {
            score = Math.Max(score, CompareNormalized(endpointParen, candidate));
        }

        if (!string.IsNullOrEmpty(endpointFull))
        {
            score = Math.Max(score, CompareNormalized(endpointFull, candidate));
        }

        return score;
    }

    private static int CompareNormalized(string endpoint, string candidate)
    {
        if (string.Equals(endpoint, candidate, StringComparison.Ordinal))
        {
            return 100;
        }

        if (candidate.Length >= 3 && endpoint.Contains(candidate, StringComparison.Ordinal))
        {
            return 90;
        }

        if (endpoint.Length >= 3 && candidate.Contains(endpoint, StringComparison.Ordinal))
        {
            return 85;
        }

        string[] epTokens = endpoint.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] candTokens = candidate.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (epTokens.Length == 0 || candTokens.Length == 0)
        {
            return 0;
        }

        int overlap = 0;
        int longestOverlap = 0;
        foreach (string ct in candTokens)
        {
            if (epTokens.Contains(ct, StringComparer.Ordinal))
            {
                overlap++;
                if (ct.Length > longestOverlap)
                {
                    longestOverlap = ct.Length;
                }
            }
        }

        if (overlap >= 2)
        {
            return 80;
        }

        if (overlap == 1 && longestOverlap >= 5)
        {
            return 72;
        }

        return 0;
    }

    private static string BuildAlertKey(BluetoothDeviceBattery reading)
    {
        string normalized = NormalizeDeviceName(reading.DeviceName);
        if (!string.IsNullOrEmpty(normalized))
        {
            return normalized;
        }

        return reading.DeviceInstanceId?.Trim() ?? string.Empty;
    }
}
