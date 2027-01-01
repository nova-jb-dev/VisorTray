using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VisorTray.Core.Updates;
using Xunit;

namespace VisorTray.Tests;

public sealed class SignedUpdateVerifierTests : IDisposable
{
    private const string ExamplePublicKey =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE1PwZ7ZCvlO7L0XlNXZAJX1JMyE+RLGxiH3kF7U5yG0Hx5xZJWk5I52G012JMgP20ln723TnQQEhEA79OkgoZtg==";

    private const string ExampleSignedManifestJson = """
        {
          "signed": "{\"product\":\"ExampleApp\",\"version\":\"1.2.0\",\"files\":{\"windows\":{\"name\":\"ExampleApp-Setup.exe\",\"sha256\":\"9c0d294c05fc1d88d698034609bb81c0c69196327594e4c69d2915c80fd9850c\"}}}",
          "signature": "n+v0OZChB/JEHShRyBB4qaO86NU/iN7GRiitHezlTifV0cHrrEqlFh5XMvPjI2gd2cQ+e/IxBTm73fMCCY2VKA=="
        }
        """;

    private readonly string _tempDir;

    public SignedUpdateVerifierTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"VisorTraySignedUpdate_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void RealExampleFromSigningScript_PassesVerification()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(ExampleSignedManifestJson);

        UpdateAvailability? result = SignedUpdateVerifier.VerifyManifestBytes(
            bytes,
            currentVersionText: "1.1.0",
            trustedPublicKeys: [ExamplePublicKey],
            expectedProduct: "ExampleApp",
            publicRepoBaseUrl: "https://github.com/nova-jb-dev/ExampleApp");

        Assert.NotNull(result);
        Assert.Equal("v1.2.0", result!.LatestTag);
        Assert.Equal(new Version(1, 2, 0), result.LatestVersion);
        Assert.Equal("ExampleApp-Setup.exe", result.InstallerFileName);
        Assert.Equal("9c0d294c05fc1d88d698034609bb81c0c69196327594e4c69d2915c80fd9850c", result.Sha256);
        Assert.Equal("https://github.com/nova-jb-dev/ExampleApp/releases/download/v1.2.0/ExampleApp-Setup.exe", result.SetupDownloadUrl.AbsoluteUri);
        Assert.Equal("https://github.com/nova-jb-dev/ExampleApp/releases/tag/v1.2.0", result.ReleasePageUrl.AbsoluteUri);
    }

    [Fact]
    public void EmbeddedProductionKeys_AreLoadedValidAndExcludeExampleKey()
    {
        IReadOnlyList<string> embeddedKeys = SignedUpdateVerifier.LoadEmbeddedPublicKeys();

        Assert.Equal(2, embeddedKeys.Count);
        Assert.NotEqual(embeddedKeys[0], embeddedKeys[1]);
        Assert.DoesNotContain(ExamplePublicKey, embeddedKeys);

        foreach (string key in embeddedKeys)
        {
            Assert.StartsWith("MFkwEwYH", key, StringComparison.Ordinal);
            byte[] spki = Convert.FromBase64String(key);
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spki, out int read);
            Assert.Equal(spki.Length, read);
        }

        // Example manifest must be refused by VisorTray's embedded production keys
        UpdateAvailability? rejected = SignedUpdateVerifier.VerifyManifestBytes(
            Encoding.UTF8.GetBytes(ExampleSignedManifestJson),
            currentVersionText: "0.2.0");
        Assert.Null(rejected);
    }

    [Fact]
    public void Refuses_WhenOneCharacterOfSignedTextIsChanged()
    {
        string tampered = ExampleSignedManifestJson.Replace("1.2.0", "1.2.1", StringComparison.Ordinal);
        UpdateAvailability? result = SignedUpdateVerifier.VerifyManifestBytes(
            Encoding.UTF8.GetBytes(tampered),
            "1.1.0",
            [ExamplePublicKey],
            "ExampleApp");

        Assert.Null(result);
    }

    [Fact]
    public void Refuses_WhenOneByteOfSignatureIsChanged()
    {
        byte[] sig = Convert.FromBase64String("n+v0OZChB/JEHShRyBB4qaO86NU/iN7GRiitHezlTifV0cHrrEqlFh5XMvPjI2gd2cQ+e/IxBTm73fMCCY2VKA==");
        sig[0] ^= 0x01;
        string tamperedSig = Convert.ToBase64String(sig);

        string tampered = ExampleSignedManifestJson.Replace(
            "n+v0OZChB/JEHShRyBB4qaO86NU/iN7GRiitHezlTifV0cHrrEqlFh5XMvPjI2gd2cQ+e/IxBTm73fMCCY2VKA==",
            tamperedSig,
            StringComparison.Ordinal);

        UpdateAvailability? result = SignedUpdateVerifier.VerifyManifestBytes(
            Encoding.UTF8.GetBytes(tampered),
            "1.1.0",
            [ExamplePublicKey],
            "ExampleApp");

        Assert.Null(result);
    }

    [Fact]
    public void Refuses_WhenVerifiedAgainstDifferentPublicKey()
    {
        using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string otherPub = Convert.ToBase64String(otherKey.ExportSubjectPublicKeyInfo());

        UpdateAvailability? result = SignedUpdateVerifier.VerifyManifestBytes(
            Encoding.UTF8.GetBytes(ExampleSignedManifestJson),
            "1.1.0",
            [otherPub],
            "ExampleApp");

        Assert.Null(result);
    }

    [Fact]
    public void Refuses_WrongProductName()
    {
        UpdateAvailability? result = SignedUpdateVerifier.VerifyManifestBytes(
            Encoding.UTF8.GetBytes(ExampleSignedManifestJson),
            "1.1.0",
            [ExamplePublicKey],
            expectedProduct: "VisorTray");

        Assert.Null(result);
    }

    [Theory]
    [InlineData("1.2.0")] // equal version
    [InlineData("1.2.1")] // older manifest than running
    [InlineData("2.0.0")] // older major than running
    public void Refuses_OlderOrEqualVersions(string runningVersion)
    {
        UpdateAvailability? result = SignedUpdateVerifier.VerifyManifestBytes(
            Encoding.UTF8.GetBytes(ExampleSignedManifestJson),
            runningVersion,
            [ExamplePublicKey],
            "ExampleApp");

        Assert.Null(result);
    }

    [Fact]
    public void Refuses_MissingEmptyNonsenseAndOversizedManifest()
    {
        Assert.Null(SignedUpdateVerifier.VerifyManifestBytes(null, "1.0.0", [ExamplePublicKey], "ExampleApp"));
        Assert.Null(SignedUpdateVerifier.VerifyManifestBytes(Array.Empty<byte>(), "1.0.0", [ExamplePublicKey], "ExampleApp"));
        Assert.Null(SignedUpdateVerifier.VerifyManifestBytes(Encoding.UTF8.GetBytes("not json at all!!!"), "1.0.0", [ExamplePublicKey], "ExampleApp"));

        byte[] oversized = new byte[SignedUpdateVerifier.MaxManifestBytes + 1];
        Array.Fill(oversized, (byte)' ');
        Assert.Null(SignedUpdateVerifier.VerifyManifestBytes(oversized, "1.0.0", [ExamplePublicKey], "ExampleApp"));
    }

    [Theory]
    [InlineData("../VisorTray-Setup.exe")]
    [InlineData("sub/VisorTray-Setup.exe")]
    [InlineData(@"sub\VisorTray-Setup.exe")]
    [InlineData(@"C:\VisorTray-Setup.exe")]
    [InlineData("VisorTray..Setup.exe")]
    public void Refuses_FolderOrPathTraversalInInstallerName(string badName)
    {
        using var mainKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string pub = Convert.ToBase64String(mainKey.ExportSubjectPublicKeyInfo());
        string sha = new('a', 64);

        byte[] manifest = CreateSignedManifest(mainKey, "VisorTray", "0.3.0", badName, sha);

        UpdateAvailability? result = SignedUpdateVerifier.VerifyManifestBytes(manifest, "0.2.1", [pub], "VisorTray");
        Assert.Null(result);
    }

    [Fact]
    public void Accepts_SpareKey_WhenMainKeyDoesNotMatch()
    {
        using var mainKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var spareKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        string mainPub = Convert.ToBase64String(mainKey.ExportSubjectPublicKeyInfo());
        string sparePub = Convert.ToBase64String(spareKey.ExportSubjectPublicKeyInfo());
        string sha = new('b', 64);

        // Sign with SPARE key, verify with [main, spare]
        byte[] manifest = CreateSignedManifest(spareKey, "VisorTray", "0.3.0", "VisorTray-Setup.exe", sha);

        UpdateAvailability? result = SignedUpdateVerifier.VerifyManifestBytes(
            manifest,
            "0.2.1",
            [mainPub, sparePub],
            "VisorTray");

        Assert.NotNull(result);
        Assert.Equal("v0.3.0", result!.LatestTag);
        Assert.Equal("VisorTray-Setup.exe", result.InstallerFileName);
    }

    [Fact]
    public async Task SaveAndVerifyInstallerAsync_RefusesAndDeletes_WhenSha256DoesNotMatch()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string pub = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

        byte[] realInstaller = Encoding.UTF8.GetBytes("real-visortray-installer-payload");
        string realSha = Convert.ToHexString(SHA256.HashData(realInstaller)).ToLowerInvariant();
        byte[] manifest = CreateSignedManifest(key, "VisorTray", "0.3.0", "VisorTray-Setup.exe", realSha);

        UpdateAvailability? update = SignedUpdateVerifier.VerifyManifestBytes(manifest, "0.2.1", [pub], "VisorTray");
        Assert.NotNull(update);

        // 1. Tampered download must be refused and deleted
        byte[] fakeInstaller = Encoding.UTF8.GetBytes("tampered-evil-installer-payload");
        await using (var badStream = new MemoryStream(fakeInstaller))
        {
            var (ok, path) = await SignedUpdateVerifier.SaveAndVerifyInstallerAsync(badStream, _tempDir, update!);
            Assert.False(ok);
            Assert.Null(path);
            Assert.False(File.Exists(Path.Combine(_tempDir, "VisorTray-Setup.exe")));
        }

        // 2. Genuine download passes check #1 and pre-launch check #2
        string stagedPath;
        await using (var goodStream = new MemoryStream(realInstaller))
        {
            var (ok, path) = await SignedUpdateVerifier.SaveAndVerifyInstallerAsync(goodStream, _tempDir, update!);
            Assert.True(ok);
            Assert.NotNull(path);
            stagedPath = path!;
            Assert.True(SignedUpdateVerifier.VerifyBeforeExecuteOrDelete(stagedPath, update!.Sha256));
        }

        // 3. If tampered on disk right before execution, check #2 refuses AND deletes it
        File.WriteAllBytes(stagedPath, fakeInstaller);
        Assert.False(SignedUpdateVerifier.VerifyBeforeExecuteOrDelete(stagedPath, update!.Sha256));
        Assert.False(File.Exists(stagedPath));
    }

    private static byte[] CreateSignedManifest(
        ECDsa signingKey,
        string product,
        string version,
        string fileName,
        string sha256)
    {
        string signedText = JsonSerializer.Serialize(new
        {
            product,
            version,
            files = new
            {
                windows = new
                {
                    name = fileName,
                    sha256
                }
            }
        });

        byte[] sig = signingKey.SignData(
            Encoding.UTF8.GetBytes(signedText),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        string envelope = JsonSerializer.Serialize(new
        {
            signed = signedText,
            signature = Convert.ToBase64String(sig)
        });

        return Encoding.UTF8.GetBytes(envelope);
    }
}
