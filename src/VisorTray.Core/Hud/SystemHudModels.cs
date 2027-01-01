namespace VisorTray.Core.Hud;

public enum VisorHudKind
{
    None,
    Volume,
    Power,
    MeetingAlert,
    DownloadPeek,
    DeviceConnected,
    TimerComplete,
    BluetoothLowBattery,
    NotificationPeek
}

public readonly record struct VolumeHudSnapshot(float LevelScalar, bool IsMuted)
{
    public int Percent => (int)Math.Round(Math.Clamp(LevelScalar, 0f, 1f) * 100f);

    public string Glyph => IsMuted || Percent == 0
        ? "🔇"
        : Percent <= 30
            ? "🔈"
            : Percent <= 68
                ? "🔉"
                : "🔊";

    public string Label => IsMuted ? "Muted" : $"{Percent}%";
}

public readonly record struct PowerStatusSnapshot(
    bool HasBattery,
    bool IsPluggedIn,
    int BatteryPercent);

public readonly record struct PowerPeekNotification(
    bool IsPluggedIn,
    int BatteryPercent,
    string Title,
    string AccentHex,
    string Glyph);

public static class VolumeStepCalculator
{
    public const float DefaultScrollStep = 0.04f;

    public static (float NewLevel, bool NewMuted) ApplyScrollDelta(
        float currentLevel,
        bool currentlyMuted,
        int wheelDelta,
        float step = DefaultScrollStep)
    {
        if (wheelDelta == 0)
        {
            return (Math.Clamp(currentLevel, 0f, 1f), currentlyMuted);
        }

        int notches = Math.Sign(wheelDelta) * Math.Max(1, Math.Abs(wheelDelta) / 120);
        float raw = Math.Clamp(currentLevel + notches * step, 0f, 1f);
        // Snap cleanly to whole percentage increments so 50% -> 54% -> 58% feels crisp
        float snapped = (float)(Math.Round(raw * 100.0) / 100.0);
        bool nextMuted = notches > 0 && snapped > 0f ? false : currentlyMuted;

        return (snapped, nextMuted);
    }
}

public sealed class PowerStatusEvaluator
{
    private bool? _lastPluggedIn;

    public PowerPeekNotification? Observe(PowerStatusSnapshot status)
    {
        if (!status.HasBattery)
        {
            return null;
        }

        int pct = Math.Clamp(status.BatteryPercent, 0, 100);

        if (_lastPluggedIn is null)
        {
            _lastPluggedIn = status.IsPluggedIn;
            return null;
        }

        if (_lastPluggedIn.Value == status.IsPluggedIn)
        {
            return null;
        }

        _lastPluggedIn = status.IsPluggedIn;

        if (status.IsPluggedIn)
        {
            string title = pct >= 100 ? "Fully Charged" : "Charging";
            return new PowerPeekNotification(
                IsPluggedIn: true,
                BatteryPercent: pct,
                Title: title,
                AccentHex: "#22C55E",
                Glyph: "⚡");
        }

        string batteryAccent = pct <= 20 ? "#EF4444" : "#F59E0B";
        return new PowerPeekNotification(
            IsPluggedIn: false,
            BatteryPercent: pct,
            Title: "On Battery",
            AccentHex: batteryAccent,
            Glyph: "🔋");
    }

    public void Reset() => _lastPluggedIn = null;
}
