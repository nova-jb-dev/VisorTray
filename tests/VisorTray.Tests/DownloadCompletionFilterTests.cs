using VisorTray.Core.Downloads;
using Xunit;

namespace VisorTray.Tests;

public sealed class DownloadCompletionFilterTests
{
    [Theory]
    [InlineData("report.pdf", true)]
    [InlineData(@"C:\Users\jake\Downloads\installer-v0.2.0.exe", true)]
    [InlineData("photo.png", true)]
    [InlineData("archive.tar.gz", true)]
    [InlineData("report.pdf.crdownload", false)]
    [InlineData("Unconfirmed 482910.crdownload", false)]
    [InlineData("video.mp4.part", false)]
    [InlineData("file.tmp", false)]
    [InlineData("download.opdownload", false)]
    [InlineData("~$budget.xlsx", false)]
    [InlineData(".hidden", false)]
    [InlineData("desktop.ini", false)]
    [InlineData("Thumbs.db", false)]
    [InlineData("", false)]
    public void IsEligibleFileName_FiltersTempAndSystemFiles(string path, bool expected)
    {
        Assert.Equal(expected, DownloadCompletionFilter.IsEligibleFileName(path));
    }

    [Fact]
    public void Deduplicator_SuppressesBurstDuplicatesWithinCooldown_AndAllowsAfterCooldown()
    {
        var dedup = new DownloadNotificationDeduplicator(TimeSpan.FromSeconds(10));
        var t0 = new DateTimeOffset(2026, 12, 28, 17, 0, 0, TimeSpan.Zero);

        Assert.True(dedup.ShouldNotify(@"C:\Downloads\file.zip", t0));
        Assert.False(dedup.ShouldNotify(@"c:\downloads\file.zip", t0.AddSeconds(3)));
        Assert.True(dedup.ShouldNotify(@"C:\Downloads\other.pdf", t0.AddSeconds(3)));
        Assert.True(dedup.ShouldNotify(@"C:\Downloads\file.zip", t0.AddSeconds(11)));
    }
}
