using VisorTray.Core.Updates;
using Xunit;

namespace VisorTray.Tests;

public sealed class ReleaseVersionCheckerTests
{
    [Fact]
    public void EvaluateGitHubReleaseJson_DetectsNewerReleaseAndSetupAssetUrl()
    {
        const string json = """
            {
              "tag_name": "v0.2.0",
              "draft": false,
              "prerelease": false,
              "html_url": "https://github.com/nova-jb-dev/VisorTray/releases/tag/v0.2.0",
              "assets": [
                {
                  "name": "VisorTray.exe",
                  "browser_download_url": "https://github.com/nova-jb-dev/VisorTray/releases/download/v0.2.0/VisorTray.exe"
                },
                {
                  "name": "VisorTray-Setup.exe",
                  "browser_download_url": "https://github.com/nova-jb-dev/VisorTray/releases/download/v0.2.0/VisorTray-Setup.exe"
                }
              ]
            }
            """;

        var update = ReleaseVersionChecker.EvaluateGitHubReleaseJson(json, "0.1.0");

        Assert.NotNull(update);
        Assert.Equal("v0.2.0", update!.LatestTag);
        Assert.Equal(new Version(0, 2, 0), update.LatestVersion);
        Assert.Equal("https://github.com/nova-jb-dev/VisorTray/releases/download/v0.2.0/VisorTray-Setup.exe", update.SetupDownloadUrl.AbsoluteUri);
    }

    [Fact]
    public void EvaluateGitHubReleaseJson_ReturnsNull_WhenCurrentOrOlderOrDraft()
    {
        const string sameVersion = """{ "tag_name": "v0.1.0", "draft": false, "prerelease": false }""";
        const string olderVersion = """{ "tag_name": "v0.0.9", "draft": false, "prerelease": false }""";
        const string draftNewer = """{ "tag_name": "v0.3.0", "draft": true, "prerelease": false }""";
        const string preNewer = """{ "tag_name": "v0.3.0-beta", "draft": false, "prerelease": true }""";

        Assert.Null(ReleaseVersionChecker.EvaluateGitHubReleaseJson(sameVersion, "0.1.0"));
        Assert.Null(ReleaseVersionChecker.EvaluateGitHubReleaseJson(olderVersion, "0.1.0"));
        Assert.Null(ReleaseVersionChecker.EvaluateGitHubReleaseJson(draftNewer, "0.1.0"));
        Assert.Null(ReleaseVersionChecker.EvaluateGitHubReleaseJson(preNewer, "0.1.0"));
    }
}
