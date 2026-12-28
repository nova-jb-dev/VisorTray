using System.Text.Json;

namespace VisorTray.Core.Updates;

public sealed record UpdateAvailability(
    string CurrentVersion,
    string LatestTag,
    Version LatestVersion,
    Uri SetupDownloadUrl,
    Uri ReleasePageUrl);

public static class ReleaseVersionChecker
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/nova-jb-dev/VisorTray/releases/latest";
    public const string DefaultLatestSetupUrl = "https://github.com/nova-jb-dev/VisorTray/releases/latest/download/VisorTray-Setup.exe";
    public const string DefaultLatestReleasePageUrl = "https://github.com/nova-jb-dev/VisorTray/releases/latest";

    public static bool TryParseSemVer(string? tagOrVersion, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tagOrVersion))
        {
            return false;
        }

        string cleaned = tagOrVersion.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
        {
            cleaned = cleaned[1..];
        }

        int dash = cleaned.IndexOf('-');
        if (dash >= 0)
        {
            cleaned = cleaned[..dash];
        }

        int plus = cleaned.IndexOf('+');
        if (plus >= 0)
        {
            cleaned = cleaned[..plus];
        }

        if (!Version.TryParse(cleaned, out Version? parsed) || parsed is null)
        {
            return false;
        }

        version = new Version(
            Math.Max(0, parsed.Major),
            Math.Max(0, parsed.Minor),
            Math.Max(0, parsed.Build));
        return true;
    }

    public static UpdateAvailability? EvaluateGitHubReleaseJson(string releaseJson, string currentVersionText)
    {
        if (string.IsNullOrWhiteSpace(releaseJson) ||
            !TryParseSemVer(currentVersionText, out Version currentVersion))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(releaseJson);
            JsonElement root = doc.RootElement;

            if (root.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
            {
                return null;
            }

            if (root.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True)
            {
                return null;
            }

            if (!root.TryGetProperty("tag_name", out var tagProp) || tagProp.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            string latestTag = tagProp.GetString() ?? string.Empty;
            if (!TryParseSemVer(latestTag, out Version latestVersion))
            {
                return null;
            }

            if (latestVersion <= currentVersion)
            {
                return null;
            }

            Uri releasePage = new(DefaultLatestReleasePageUrl);
            if (root.TryGetProperty("html_url", out var htmlProp) &&
                htmlProp.ValueKind == JsonValueKind.String &&
                Uri.TryCreate(htmlProp.GetString(), UriKind.Absolute, out Uri? parsedHtml))
            {
                releasePage = parsedHtml;
            }

            Uri setupDownload = new(DefaultLatestSetupUrl);
            if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assetsProp.EnumerateArray())
                {
                    if (asset.TryGetProperty("name", out var nameProp) &&
                        asset.TryGetProperty("browser_download_url", out var urlProp) &&
                        nameProp.ValueKind == JsonValueKind.String &&
                        urlProp.ValueKind == JsonValueKind.String &&
                        (nameProp.GetString()?.EndsWith("Setup.exe", StringComparison.OrdinalIgnoreCase) ?? false) &&
                        Uri.TryCreate(urlProp.GetString(), UriKind.Absolute, out Uri? parsedAsset))
                    {
                        setupDownload = parsedAsset;
                        break;
                    }
                }
            }

            return new UpdateAvailability(
                CurrentVersion: currentVersionText,
                LatestTag: latestTag,
                LatestVersion: latestVersion,
                SetupDownloadUrl: setupDownload,
                ReleasePageUrl: releasePage);
        }
        catch
        {
            return null;
        }
    }
}
