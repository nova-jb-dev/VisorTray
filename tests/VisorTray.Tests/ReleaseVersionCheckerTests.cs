using VisorTray.Core.Updates;
using Xunit;

namespace VisorTray.Tests;

public sealed class ReleaseVersionCheckerTests
{
    [Theory]
    [InlineData("v0.2.1", true, 0, 2, 1)]
    [InlineData("0.2.0", true, 0, 2, 0)]
    [InlineData("v1.0.0-beta", true, 1, 0, 0)]
    [InlineData("1.2", false, 0, 0, 0)]
    [InlineData("not-a-version", false, 0, 0, 0)]
    public void TryParseSemVer_ParsesStrictThreePartVersions(
        string input,
        bool expectedOk,
        int major,
        int minor,
        int patch)
    {
        bool ok = ReleaseVersionChecker.TryParseSemVer(input, out Version parsed);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
        {
            Assert.Equal(new Version(major, minor, patch), parsed);
        }
    }
}
