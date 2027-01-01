namespace VisorTray.Core.Updates;

/// <summary>
/// Backwards-compatible wrapper exposing semver parsing helpers alongside SignedUpdateVerifier.
/// All update checks strictly require a valid signed release-signed.json manifest.
/// </summary>
public static class ReleaseVersionChecker
{
    public static string SignedManifestUrl => UpdateBuildConfig.SignedManifestUrl;
    public static string DefaultLatestReleasePageUrl => $"{UpdateBuildConfig.PublicRepoBaseUrl}/releases/latest";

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

        return SignedUpdateVerifier.TryParseThreePartVersion(cleaned, out version);
    }
}
