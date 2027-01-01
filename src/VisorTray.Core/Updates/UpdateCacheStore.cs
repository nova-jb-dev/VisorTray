using System.Text.Json;
using System.Text.Json.Serialization;

namespace VisorTray.Core.Updates;

/// <summary>
/// Manages local update cache files inside the user-private directory
/// (%LOCALAPPDATA%\VisorTray\updates): last check state, cached signed manifest bytes,
/// and cleanup of old/failed installer downloads.
/// </summary>
public sealed class UpdateCacheStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public string UpdatesDirectory { get; }
    public string StateFilePath => Path.Combine(UpdatesDirectory, "update-state.json");
    public string LastSignedManifestPath => Path.Combine(UpdatesDirectory, "last-signed.json");

    public UpdateCacheStore(string? updatesDirectory = null)
    {
        UpdatesDirectory = string.IsNullOrWhiteSpace(updatesDirectory)
            ? GetDefaultUpdatesDirectory()
            : updatesDirectory;
    }

    public static string GetDefaultUpdatesDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local",
                "share");
        }

        return Path.Combine(localAppData, "VisorTray", "updates");
    }

    public CachedUpdateState LoadState()
    {
        try
        {
            if (!File.Exists(StateFilePath))
            {
                return new CachedUpdateState();
            }

            string json = File.ReadAllText(StateFilePath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new CachedUpdateState();
            }

            return JsonSerializer.Deserialize<CachedUpdateState>(json, SerializerOptions)
                   ?? new CachedUpdateState();
        }
        catch
        {
            return new CachedUpdateState();
        }
    }

    public void SaveState(CachedUpdateState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        Directory.CreateDirectory(UpdatesDirectory);
        string json = JsonSerializer.Serialize(state, SerializerOptions);
        string tempPath = $"{StateFilePath}.{Guid.NewGuid():N}.tmp";

        try
        {
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, StateFilePath, overwrite: true);
        }
        finally
        {
            TryDeleteQuietly(tempPath);
        }
    }

    public byte[]? TryLoadLastSignedManifest()
    {
        try
        {
            if (!File.Exists(LastSignedManifestPath))
            {
                return null;
            }

            var info = new FileInfo(LastSignedManifestPath);
            if (info.Length <= 0 || info.Length > SignedUpdateVerifier.MaxManifestBytes)
            {
                TryDeleteQuietly(LastSignedManifestPath);
                return null;
            }

            return File.ReadAllBytes(LastSignedManifestPath);
        }
        catch
        {
            return null;
        }
    }

    public void SaveLastSignedManifest(byte[] rawBytes)
    {
        if (rawBytes is null || rawBytes.Length == 0 || rawBytes.Length > SignedUpdateVerifier.MaxManifestBytes)
        {
            return;
        }

        Directory.CreateDirectory(UpdatesDirectory);
        string tempPath = $"{LastSignedManifestPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tempPath, rawBytes);
            File.Move(tempPath, LastSignedManifestPath, overwrite: true);
        }
        finally
        {
            TryDeleteQuietly(tempPath);
        }
    }

    public void ClearLastSignedManifest() => TryDeleteQuietly(LastSignedManifestPath);

    /// <summary>
    /// Removes stale installer downloads (*.exe, *.tmp, *.part) from the user updates folder
    /// on startup or after a failed download, while preserving update-state.json and last-signed.json.
    /// </summary>
    public void CleanupOldDownloads(string? keepFilePath = null)
    {
        try
        {
            if (!Directory.Exists(UpdatesDirectory))
            {
                return;
            }

            string? keepFull = string.IsNullOrWhiteSpace(keepFilePath)
                ? null
                : Path.GetFullPath(keepFilePath);

            foreach (string file in Directory.EnumerateFiles(UpdatesDirectory))
            {
                string fileName = Path.GetFileName(file);
                if (string.Equals(fileName, "update-state.json", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(fileName, "last-signed.json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (keepFull is not null &&
                    string.Equals(Path.GetFullPath(file), keepFull, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                TryDeleteQuietly(file);
            }
        }
        catch
        {
            // best-effort cleanup
        }
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // best-effort cleanup
        }
    }
}
