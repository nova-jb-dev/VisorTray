using System.Text.Json;
using System.Text.Json.Serialization;
using VisorTray.Core.QuickLaunch;

namespace VisorTray.Core.Settings;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public string FilePath { get; }

    public event EventHandler<VisorSettings>? SettingsChanged;

    public SettingsStore(string? filePath = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePath)
            ? GetDefaultSettingsPath()
            : filePath;
    }

    public static string GetDefaultSettingsPath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
        {
            appData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".config");
        }

        return Path.Combine(appData, "VisorTray", "settings.json");
    }

    public VisorSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return new VisorSettings();
            }

            string json = File.ReadAllText(FilePath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new VisorSettings();
            }

            var loaded = JsonSerializer.Deserialize<VisorSettings>(json, SerializerOptions);
            return Normalize(loaded ?? new VisorSettings());
        }
        catch
        {
            return new VisorSettings();
        }
    }

    public void Save(VisorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var normalized = Normalize(settings.Clone());
        string? directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string json = JsonSerializer.Serialize(normalized, SerializerOptions);
        string tempPath = $"{FilePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort cleanup */ }
            }
        }

        SettingsChanged?.Invoke(this, normalized.Clone());
    }

    private static VisorSettings Normalize(VisorSettings s)
    {
        if (s.ClipboardMaxItems is not (5 or 10 or 25))
        {
            s.ClipboardMaxItems = 25;
        }

        if (s.ShelfRetentionHours is not (0 or 6 or 24 or 168 or 720))
        {
            s.ShelfRetentionHours = 24;
        }

        if (s.PreMeetingAlertMinutes < 0 || s.PreMeetingAlertMinutes > 60)
        {
            s.PreMeetingAlertMinutes = 5;
        }

        if (string.IsNullOrWhiteSpace(s.AccentHex))
        {
            s.AccentHex = "#38BDF8";
        }

        if (string.IsNullOrWhiteSpace(s.ToggleHotkey))
        {
            s.ToggleHotkey = "Ctrl+Alt+Space";
        }

        if (string.IsNullOrWhiteSpace(s.ClipboardHotkey))
        {
            s.ClipboardHotkey = "Ctrl+Alt+V";
        }

        if (string.IsNullOrWhiteSpace(s.OmnisearchHotkey))
        {
            s.OmnisearchHotkey = "Ctrl+Alt+K";
        }

        s.PinnedQuickLaunchItems = QuickLaunchManager.NormalizePins(s.PinnedQuickLaunchItems);

        return s;
    }
}
