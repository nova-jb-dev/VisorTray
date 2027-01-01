using System.Security.Cryptography;
using System.Text;

namespace VisorTray.Core.QuickLaunch;

/// <summary>
/// Pure-C# manager for the Quick Launch Dock (up to 5 pinned apps or browser bookmarks).
/// Handles normalization, URL validation, deterministic colour badges, deduplication, and ordering.
/// </summary>
public static class QuickLaunchManager
{
    public const int MaxPins = 5;

    private static readonly string[] BookmarkPalette =
    [
        "#38BDF8", // Sky
        "#34D399", // Emerald
        "#A78BFA", // Violet
        "#FB923C", // Orange
        "#F472B6", // Pink
        "#FACC15", // Amber
        "#2DD4BF", // Teal
        "#60A5FA"  // Blue
    ];

    public static List<QuickLaunchItem> NormalizePins(IEnumerable<QuickLaunchItem>? items)
    {
        var result = new List<QuickLaunchItem>(MaxPins);
        if (items is null)
        {
            return result;
        }

        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (QuickLaunchItem? raw in items)
        {
            if (raw is null || result.Count >= MaxPins)
            {
                continue;
            }

            string target = (raw.Target ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(target))
            {
                continue;
            }

            string normalizedTarget;
            string title = (raw.Title ?? string.Empty).Trim();

            if (raw.Kind == QuickLaunchItemKind.Bookmark)
            {
                if (!TryNormalizeBookmarkUrl(target, out normalizedTarget))
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(title))
                {
                    title = GetHostLabel(normalizedTarget);
                }
            }
            else
            {
                normalizedTarget = target;
                if (string.IsNullOrWhiteSpace(title))
                {
                    title = Path.GetFileNameWithoutExtension(normalizedTarget);
                    if (string.IsNullOrWhiteSpace(title))
                    {
                        title = normalizedTarget;
                    }
                }
            }

            string dedupKey = $"{raw.Kind}|{normalizedTarget}";
            if (!seenTargets.Add(dedupKey))
            {
                continue;
            }

            string id = string.IsNullOrWhiteSpace(raw.Id)
                ? CreateStableId(raw.Kind, normalizedTarget)
                : raw.Id.Trim();

            string accent = NormalizeHexColor(raw.AccentHex)
                ?? (raw.Kind == QuickLaunchItemKind.Bookmark
                    ? PickAccentHex(GetHostLabel(normalizedTarget))
                    : "#38BDF8");

            result.Add(new QuickLaunchItem
            {
                Id = id,
                Title = TruncateTitle(title),
                Target = normalizedTarget,
                Kind = raw.Kind,
                IsAppUserModelId = raw.Kind == QuickLaunchItemKind.App && raw.IsAppUserModelId,
                IconPath = raw.Kind == QuickLaunchItemKind.App && !string.IsNullOrWhiteSpace(raw.IconPath)
                    ? raw.IconPath.Trim()
                    : null,
                AccentHex = accent,
                SourceBrowser = raw.Kind == QuickLaunchItemKind.Bookmark && !string.IsNullOrWhiteSpace(raw.SourceBrowser)
                    ? raw.SourceBrowser.Trim()
                    : null
            });
        }

        return result;
    }

    public static bool TryAddApp(
        IReadOnlyList<QuickLaunchItem>? current,
        string displayName,
        string launchTarget,
        bool isAppUserModelId,
        string? iconPath,
        out List<QuickLaunchItem> updated,
        out string? error)
    {
        updated = NormalizePins(current);
        error = null;

        if (updated.Count >= MaxPins)
        {
            error = $"Quick Launch is full ({MaxPins}/{MaxPins} pins). Remove a pin first.";
            return false;
        }

        string target = (launchTarget ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(target))
        {
            error = "App launch target cannot be empty.";
            return false;
        }

        if (updated.Any(i => i.Kind == QuickLaunchItemKind.App &&
                             string.Equals(i.Target, target, StringComparison.OrdinalIgnoreCase)))
        {
            error = "That app is already pinned.";
            return false;
        }

        string title = string.IsNullOrWhiteSpace(displayName)
            ? Path.GetFileNameWithoutExtension(target)
            : displayName.Trim();

        updated.Add(new QuickLaunchItem
        {
            Id = CreateStableId(QuickLaunchItemKind.App, target),
            Title = TruncateTitle(string.IsNullOrWhiteSpace(title) ? target : title),
            Target = target,
            Kind = QuickLaunchItemKind.App,
            IsAppUserModelId = isAppUserModelId,
            IconPath = string.IsNullOrWhiteSpace(iconPath) ? null : iconPath.Trim(),
            AccentHex = PickAccentHex(title)
        });

        return true;
    }

    public static bool TryAddBookmark(
        IReadOnlyList<QuickLaunchItem>? current,
        string? title,
        string rawUrl,
        string? sourceBrowser,
        out List<QuickLaunchItem> updated,
        out string? error)
    {
        updated = NormalizePins(current);
        error = null;

        if (updated.Count >= MaxPins)
        {
            error = $"Quick Launch is full ({MaxPins}/{MaxPins} pins). Remove a pin first.";
            return false;
        }

        if (!TryNormalizeBookmarkUrl(rawUrl, out string normalizedUrl))
        {
            error = "Enter a valid http:// or https:// website URL.";
            return false;
        }

        if (updated.Any(i => i.Kind == QuickLaunchItemKind.Bookmark &&
                             string.Equals(i.Target, normalizedUrl, StringComparison.OrdinalIgnoreCase)))
        {
            error = "That bookmark is already pinned.";
            return false;
        }

        string host = GetHostLabel(normalizedUrl);
        string resolvedTitle = string.IsNullOrWhiteSpace(title) ? host : title.Trim();

        updated.Add(new QuickLaunchItem
        {
            Id = CreateStableId(QuickLaunchItemKind.Bookmark, normalizedUrl),
            Title = TruncateTitle(resolvedTitle),
            Target = normalizedUrl,
            Kind = QuickLaunchItemKind.Bookmark,
            IsAppUserModelId = false,
            IconPath = null,
            AccentHex = PickAccentHex(host),
            SourceBrowser = string.IsNullOrWhiteSpace(sourceBrowser) ? null : sourceBrowser.Trim()
        });

        return true;
    }

    public static List<QuickLaunchItem> RemoveById(IReadOnlyList<QuickLaunchItem>? current, string id)
    {
        var updated = NormalizePins(current);
        if (string.IsNullOrWhiteSpace(id))
        {
            return updated;
        }

        updated.RemoveAll(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
        return updated;
    }

    public static List<QuickLaunchItem> Move(IReadOnlyList<QuickLaunchItem>? current, string id, int delta)
    {
        var updated = NormalizePins(current);
        if (delta == 0 || string.IsNullOrWhiteSpace(id))
        {
            return updated;
        }

        int index = updated.FindIndex(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return updated;
        }

        int targetIndex = Math.Clamp(index + delta, 0, updated.Count - 1);
        if (targetIndex == index)
        {
            return updated;
        }

        QuickLaunchItem item = updated[index];
        updated.RemoveAt(index);
        updated.Insert(targetIndex, item);
        return updated;
    }

    public static bool TryNormalizeBookmarkUrl(string? rawUrl, out string normalizedUrl)
    {
        normalizedUrl = string.Empty;
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return false;
        }

        string trimmed = rawUrl.Trim();
        if (trimmed.Contains(' ', StringComparison.Ordinal))
        {
            return false;
        }

        string candidate = trimmed;
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            // Reject explicit non-web schemes such as javascript:, mailto:, file:, etc.
            int colonIdx = trimmed.IndexOf(':');
            int slashIdx = trimmed.IndexOf('/');
            int dotIdx = trimmed.IndexOf('.');
            if (colonIdx > 0 && (dotIdx < 0 || colonIdx < dotIdx) && (slashIdx < 0 || colonIdx < slashIdx))
            {
                return false;
            }

            candidate = $"https://{trimmed}";
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            return false;
        }

        // Require either localhost or a dotted host so random single words like "foo" aren't accepted as URLs
        if (!string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) &&
            !uri.Host.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        normalizedUrl = uri.AbsoluteUri;
        return true;
    }

    public static string GetHostLabel(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && !string.IsNullOrWhiteSpace(uri.Host))
        {
            string host = uri.Host;
            if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && host.Length > 4)
            {
                host = host[4..];
            }

            return host;
        }

        return url;
    }

    public static string GetMonogram(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return "•";
        }

        string[] parts = title
            .Split([' ', '-', '_', '.', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (parts.Length >= 2)
        {
            char first = FirstAlphanumeric(parts[0]);
            char second = FirstAlphanumeric(parts[1]);
            if (first != '\0' && second != '\0')
            {
                return $"{char.ToUpperInvariant(first)}{char.ToUpperInvariant(second)}";
            }
        }

        string letters = new(title.Where(char.IsLetterOrDigit).Take(2).ToArray());
        return letters.Length == 0 ? "•" : letters.ToUpperInvariant();
    }

    public static string PickAccentHex(string? seed)
    {
        if (string.IsNullOrWhiteSpace(seed))
        {
            return BookmarkPalette[0];
        }

        uint hash = 2166136261u;
        foreach (char c in seed.Trim().ToLowerInvariant())
        {
            hash ^= c;
            hash *= 16777619u;
        }

        return BookmarkPalette[hash % BookmarkPalette.Length];
    }

    private static char FirstAlphanumeric(string text)
    {
        foreach (char c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                return c;
            }
        }

        return '\0';
    }

    private static string CreateStableId(QuickLaunchItemKind kind, string target)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{kind}|{target.ToLowerInvariant()}"));
        return Convert.ToHexString(bytes.AsSpan(0, 6)).ToLowerInvariant();
    }

    private static string TruncateTitle(string title)
    {
        string trimmed = title.Trim();
        return trimmed.Length <= 48 ? trimmed : trimmed[..48].TrimEnd();
    }

    private static string? NormalizeHexColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return null;
        }

        string trimmed = hex.Trim();
        if (!trimmed.StartsWith('#'))
        {
            trimmed = "#" + trimmed;
        }

        if (trimmed.Length is not (7 or 9))
        {
            return null;
        }

        for (int i = 1; i < trimmed.Length; i++)
        {
            if (!Uri.IsHexDigit(trimmed[i]))
            {
                return null;
            }
        }

        return trimmed.ToUpperInvariant();
    }
}
