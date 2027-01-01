using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VisorTray.Core.Updates;

public sealed record UpdateAvailability(
    string CurrentVersion,
    string LatestTag,
    Version LatestVersion,
    string InstallerFileName,
    string Sha256,
    Uri SetupDownloadUrl,
    Uri ReleasePageUrl);

/// <summary>
/// Cryptographic verifier for signed VisorTray updates.
/// Verifies ECDSA P-256 (SHA-256, IEEE P1363 64-byte raw format) signatures against
/// embedded public keys BEFORE parsing anything inside the signed payload.
/// </summary>
public static class SignedUpdateVerifier
{
    public const string ProductName = UpdateBuildConfig.ProductName;
    public static string PublicRepoBaseUrl => UpdateBuildConfig.PublicRepoBaseUrl;
    public static string SignedManifestUrl => UpdateBuildConfig.SignedManifestUrl;
    public const int MaxManifestBytes = 64 * 1024;
    public const int RawP256SignatureLength = 64;

    private const string EmbeddedKeysResourceName = "VisorTray.Core.update-keys.txt";

    private static readonly Lazy<IReadOnlyList<string>> EmbeddedPublicKeys = new(LoadEmbeddedPublicKeysCore);

    public static IReadOnlyList<string> LoadEmbeddedPublicKeys() => EmbeddedPublicKeys.Value;

    public static IReadOnlyList<string> ParsePublicKeysText(string? keysText)
    {
        if (string.IsNullOrWhiteSpace(keysText))
        {
            return Array.Empty<string>();
        }

        var keys = new List<string>();
        using var reader = new StringReader(keysText);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            keys.Add(trimmed);
        }

        return keys;
    }

    public static bool TryParseThreePartVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string trimmed = text.Trim();
        string[] parts = trimmed.Split('.');
        if (parts.Length != 3)
        {
            return false;
        }

        if (!TryParseUnsignedDecimalPart(parts[0], out int major) ||
            !TryParseUnsignedDecimalPart(parts[1], out int minor) ||
            !TryParseUnsignedDecimalPart(parts[2], out int patch))
        {
            return false;
        }

        version = new Version(major, minor, patch);
        return true;
    }

    public static bool IsSafePlainFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        if (!string.Equals(name, name.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        if (name is "." or ".." || name.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        if (name.Contains('/') || name.Contains('\\') || name.Contains(':'))
        {
            return false;
        }

        foreach (char c in name)
        {
            if (char.IsControl(c))
            {
                return false;
            }
        }

        return string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal);
    }

    public static bool IsValidSha256Hex(string? sha256)
    {
        if (string.IsNullOrEmpty(sha256) || sha256.Length != 64)
        {
            return false;
        }

        foreach (char c in sha256)
        {
            if (!Uri.IsHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    public static UpdateAvailability? VerifyManifestBytes(
        byte[]? rawManifestBytes,
        string currentVersionText,
        IReadOnlyList<string>? trustedPublicKeys = null,
        string expectedProduct = ProductName,
        string? publicRepoBaseUrl = null)
    {
        if (rawManifestBytes is null ||
            rawManifestBytes.Length == 0 ||
            rawManifestBytes.Length > MaxManifestBytes)
        {
            return null;
        }

        string cleanedCurrent = StripLeadingV(currentVersionText);
        if (!TryParseThreePartVersion(cleanedCurrent, out Version currentVersion))
        {
            return null;
        }

        IReadOnlyList<string> keys = trustedPublicKeys ?? LoadEmbeddedPublicKeys();
        if (keys.Count == 0)
        {
            return null;
        }

        string signedText;
        byte[] signatureBytes;

        try
        {
            using JsonDocument envelopeDoc = JsonDocument.Parse(rawManifestBytes);
            JsonElement root = envelopeDoc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!root.TryGetProperty("signed", out JsonElement signedProp) ||
                signedProp.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("signature", out JsonElement sigProp) ||
                sigProp.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            signedText = signedProp.GetString() ?? string.Empty;
            string signatureBase64 = sigProp.GetString() ?? string.Empty;
            if (string.IsNullOrEmpty(signedText) || string.IsNullOrWhiteSpace(signatureBase64))
            {
                return null;
            }

            signatureBytes = Convert.FromBase64String(signatureBase64.Trim());
            if (signatureBytes.Length != RawP256SignatureLength)
            {
                return null;
            }
        }
        catch
        {
            return null;
        }

        // Verify cryptographic signature against exact UTF-8 bytes of "signed" BEFORE parsing its JSON contents.
        byte[] signedUtf8 = Encoding.UTF8.GetBytes(signedText);
        if (!VerifyWithAnyKey(signedUtf8, signatureBytes, keys))
        {
            return null;
        }

        // Signature is valid — now parse and strictly validate the signed payload.
        try
        {
            using JsonDocument payloadDoc = JsonDocument.Parse(signedText);
            JsonElement payload = payloadDoc.RootElement;
            if (payload.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!payload.TryGetProperty("product", out JsonElement productProp) ||
                productProp.ValueKind != JsonValueKind.String ||
                !string.Equals(productProp.GetString(), expectedProduct, StringComparison.Ordinal))
            {
                return null;
            }

            if (!payload.TryGetProperty("version", out JsonElement versionProp) ||
                versionProp.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            string versionText = versionProp.GetString() ?? string.Empty;
            if (!TryParseThreePartVersion(versionText, out Version latestVersion))
            {
                return null;
            }

            if (latestVersion <= currentVersion)
            {
                return null;
            }

            if (!payload.TryGetProperty("files", out JsonElement filesProp) ||
                filesProp.ValueKind != JsonValueKind.Object ||
                !filesProp.TryGetProperty("windows", out JsonElement winProp) ||
                winProp.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!winProp.TryGetProperty("name", out JsonElement nameProp) ||
                nameProp.ValueKind != JsonValueKind.String ||
                !winProp.TryGetProperty("sha256", out JsonElement shaProp) ||
                shaProp.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            string fileName = nameProp.GetString() ?? string.Empty;
            string sha256 = shaProp.GetString() ?? string.Empty;
            if (!IsSafePlainFileName(fileName) || !IsValidSha256Hex(sha256))
            {
                return null;
            }

            string baseUrl = (string.IsNullOrWhiteSpace(publicRepoBaseUrl) ? PublicRepoBaseUrl : publicRepoBaseUrl).TrimEnd('/');
            string tag = $"v{versionText}";
            if (!Uri.TryCreate($"{baseUrl}/releases/download/{tag}/{Uri.EscapeDataString(fileName)}", UriKind.Absolute, out Uri? downloadUri) ||
                !IsAllowedUpdateUriScheme(downloadUri) ||
                !Uri.TryCreate($"{baseUrl}/releases/tag/{tag}", UriKind.Absolute, out Uri? releasePageUri) ||
                !IsAllowedUpdateUriScheme(releasePageUri))
            {
                return null;
            }

            return new UpdateAvailability(
                CurrentVersion: cleanedCurrent,
                LatestTag: tag,
                LatestVersion: latestVersion,
                InstallerFileName: fileName,
                Sha256: sha256.ToLowerInvariant(),
                SetupDownloadUrl: downloadUri,
                ReleasePageUrl: releasePageUri);
        }
        catch
        {
            return null;
        }
    }

    public static bool VerifyFileSha256(string filePath, string expectedSha256Hex)
    {
        if (string.IsNullOrWhiteSpace(filePath) ||
            !File.Exists(filePath) ||
            !IsValidSha256Hex(expectedSha256Hex))
        {
            return false;
        }

        try
        {
            byte[] expectedBytes = Convert.FromHexString(expectedSha256Hex);
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            byte[] actualBytes = SHA256.HashData(stream);
            return CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
        }
        catch
        {
            return false;
        }
    }

    public static async Task<(bool Verified, string? FilePath)> SaveAndVerifyInstallerAsync(
        Stream installerStream,
        string targetDirectory,
        UpdateAvailability update,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(installerStream);
        ArgumentNullException.ThrowIfNull(update);

        if (string.IsNullOrWhiteSpace(targetDirectory) ||
            !IsSafePlainFileName(update.InstallerFileName) ||
            !IsValidSha256Hex(update.Sha256))
        {
            return (false, null);
        }

        Directory.CreateDirectory(targetDirectory);
        string destinationPath = Path.Combine(targetDirectory, update.InstallerFileName);

        try
        {
            if (File.Exists(destinationPath))
            {
                File.Delete(destinationPath);
            }

            await using (var fs = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await installerStream.CopyToAsync(fs, cancellationToken);
                await fs.FlushAsync(cancellationToken);
            }

            // Check #1: verify SHA-256 right after download finishes
            if (!VerifyFileSha256(destinationPath, update.Sha256))
            {
                TryDeleteQuietly(destinationPath);
                return (false, null);
            }

            return (true, destinationPath);
        }
        catch
        {
            TryDeleteQuietly(destinationPath);
            return (false, null);
        }
    }

    public static bool VerifyBeforeExecuteOrDelete(string filePath, string expectedSha256Hex)
    {
        if (VerifyFileSha256(filePath, expectedSha256Hex))
        {
            return true;
        }

        TryDeleteQuietly(filePath);
        return false;
    }

    private static bool VerifyWithAnyKey(byte[] data, byte[] rawSignature, IReadOnlyList<string> base64SpkiKeys)
    {
        foreach (string keyText in base64SpkiKeys)
        {
            try
            {
                byte[] spkiBytes = Convert.FromBase64String(keyText.Trim());
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(spkiBytes, out _);
                if (ecdsa.VerifyData(
                        data,
                        rawSignature,
                        HashAlgorithmName.SHA256,
                        DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                {
                    return true;
                }
            }
            catch
            {
                // Skip malformed key entry and continue checking remaining keys
            }
        }

        return false;
    }

    private static bool IsAllowedUpdateUriScheme(Uri uri)
    {
        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Local HTTP loopback is permitted ONLY in compile-time test override builds (never in normal/release builds)
        return UpdateBuildConfig.IsTestOverrideBuild &&
               string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
               uri.IsLoopback;
    }

    private static IReadOnlyList<string> LoadEmbeddedPublicKeysCore()
    {
        if (UpdateBuildConfig.IsTestOverrideBuild &&
            !string.IsNullOrWhiteSpace(UpdateBuildConfig.CompileTimeTestPublicKey))
        {
            return [UpdateBuildConfig.CompileTimeTestPublicKey];
        }

        using Stream? stream = typeof(SignedUpdateVerifier).Assembly.GetManifestResourceStream(EmbeddedKeysResourceName);
        if (stream is null)
        {
            return Array.Empty<string>();
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return ParsePublicKeysText(reader.ReadToEnd());
    }

    private static bool TryParseUnsignedDecimalPart(string part, out int value)
    {
        value = 0;
        if (part.Length == 0)
        {
            return false;
        }

        foreach (char c in part)
        {
            if (c < '0' || c > '9')
            {
                return false;
            }
        }

        return int.TryParse(part, out value) && value >= 0;
    }

    private static string StripLeadingV(string? versionText)
    {
        if (string.IsNullOrWhiteSpace(versionText))
        {
            return string.Empty;
        }

        string trimmed = versionText.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        int dash = trimmed.IndexOf('-');
        if (dash >= 0)
        {
            trimmed = trimmed[..dash];
        }

        int plus = trimmed.IndexOf('+');
        if (plus >= 0)
        {
            trimmed = trimmed[..plus];
        }

        return trimmed;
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
