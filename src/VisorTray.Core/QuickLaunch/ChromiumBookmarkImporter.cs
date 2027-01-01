using System.Text.Json;

namespace VisorTray.Core.QuickLaunch;

/// <summary>
/// 100% local, read-only Chromium Bookmarks JSON importer for Chrome, Edge, and Brave.
/// Zero network calls and opens browser files with shared read/write access so running browsers are never locked.
/// </summary>
public static class ChromiumBookmarkImporter
{
    private static readonly (string BrowserName, string[] RelativeUserDataParts)[] KnownBrowsers =
    [
        ("Chrome", ["Google", "Chrome", "User Data"]),
        ("Edge", ["Microsoft", "Edge", "User Data"]),
        ("Brave", ["BraveSoftware", "Brave-Browser", "User Data"])
    ];

    private static readonly string[] ProfileCandidates = ["Default", "Profile 1", "Profile 2"];

    public static IReadOnlyList<ImportedBrowserBookmark> LoadFromLocalBrowsers(
        string? localAppDataPath = null,
        int maxPerBrowser = 150)
    {
        string baseDir = string.IsNullOrWhiteSpace(localAppDataPath)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : localAppDataPath;

        if (string.IsNullOrWhiteSpace(baseDir) || !Directory.Exists(baseDir))
        {
            return Array.Empty<ImportedBrowserBookmark>();
        }

        var results = new List<ImportedBrowserBookmark>();
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (browserName, relParts) in KnownBrowsers)
        {
            string userDataDir = Path.Combine([baseDir, .. relParts]);
            if (!Directory.Exists(userDataDir))
            {
                continue;
            }

            int addedForBrowser = 0;
            foreach (string profile in ProfileCandidates)
            {
                if (addedForBrowser >= maxPerBrowser)
                {
                    break;
                }

                string bookmarksFile = Path.Combine(userDataDir, profile, "Bookmarks");
                if (!File.Exists(bookmarksFile))
                {
                    continue;
                }

                string? json = TryReadFileShared(bookmarksFile);
                if (string.IsNullOrWhiteSpace(json))
                {
                    continue;
                }

                IReadOnlyList<ImportedBrowserBookmark> parsed = ParseBookmarksJson(
                    json,
                    browserName,
                    maxResults: maxPerBrowser - addedForBrowser);

                foreach (ImportedBrowserBookmark bookmark in parsed)
                {
                    if (seenUrls.Add(bookmark.Url))
                    {
                        results.Add(bookmark);
                        addedForBrowser++;
                        if (addedForBrowser >= maxPerBrowser)
                        {
                            break;
                        }
                    }
                }
            }
        }

        return results;
    }

    public static IReadOnlyList<ImportedBrowserBookmark> ParseBookmarksJson(
        string json,
        string browserName,
        int maxResults = 250)
    {
        if (string.IsNullOrWhiteSpace(json) || maxResults <= 0)
        {
            return Array.Empty<ImportedBrowserBookmark>();
        }

        var results = new List<ImportedBrowserBookmark>();
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("roots", out JsonElement roots) ||
                roots.ValueKind != JsonValueKind.Object)
            {
                return results;
            }

            string[] rootKeys = ["bookmark_bar", "other", "synced"];
            foreach (string key in rootKeys)
            {
                if (results.Count >= maxResults)
                {
                    break;
                }

                if (roots.TryGetProperty(key, out JsonElement rootNode) &&
                    rootNode.ValueKind == JsonValueKind.Object)
                {
                    string rootLabel = key switch
                    {
                        "bookmark_bar" => "Bookmarks Bar",
                        "other" => "Other Bookmarks",
                        "synced" => "Mobile Bookmarks",
                        _ => key
                    };

                    TraverseNode(rootNode, browserName, rootLabel, results, seenUrls, maxResults, depth: 0);
                }
            }
        }
        catch
        {
            // Ignore malformed JSON silently
        }

        return results;
    }

    private static void TraverseNode(
        JsonElement node,
        string browserName,
        string folderPath,
        List<ImportedBrowserBookmark> results,
        HashSet<string> seenUrls,
        int maxResults,
        int depth)
    {
        if (results.Count >= maxResults || depth > 16)
        {
            return;
        }

        string? type = node.TryGetProperty("type", out JsonElement typeProp) && typeProp.ValueKind == JsonValueKind.String
            ? typeProp.GetString()
            : null;

        if (string.Equals(type, "url", StringComparison.OrdinalIgnoreCase))
        {
            string? rawUrl = node.TryGetProperty("url", out JsonElement urlProp) && urlProp.ValueKind == JsonValueKind.String
                ? urlProp.GetString()
                : null;

            if (!QuickLaunchManager.TryNormalizeBookmarkUrl(rawUrl, out string normalizedUrl))
            {
                return;
            }

            if (!seenUrls.Add(normalizedUrl))
            {
                return;
            }

            string? name = node.TryGetProperty("name", out JsonElement nameProp) && nameProp.ValueKind == JsonValueKind.String
                ? nameProp.GetString()
                : null;

            string title = string.IsNullOrWhiteSpace(name)
                ? QuickLaunchManager.GetHostLabel(normalizedUrl)
                : name.Trim();

            results.Add(new ImportedBrowserBookmark(
                Title: title,
                Url: normalizedUrl,
                BrowserName: browserName,
                FolderPath: folderPath));
            return;
        }

        if (!node.TryGetProperty("children", out JsonElement children) ||
            children.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        string nextFolder = folderPath;
        if (depth > 0 &&
            node.TryGetProperty("name", out JsonElement folderNameProp) &&
            folderNameProp.ValueKind == JsonValueKind.String)
        {
            string? folderName = folderNameProp.GetString()?.Trim();
            if (!string.IsNullOrWhiteSpace(folderName))
            {
                nextFolder = string.IsNullOrWhiteSpace(folderPath)
                    ? folderName
                    : $"{folderPath} / {folderName}";
            }
        }

        foreach (JsonElement child in children.EnumerateArray())
        {
            if (results.Count >= maxResults)
            {
                break;
            }

            if (child.ValueKind == JsonValueKind.Object)
            {
                TraverseNode(child, browserName, nextFolder, results, seenUrls, maxResults, depth + 1);
            }
        }
    }

    private static string? TryReadFileShared(string path)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }
}
