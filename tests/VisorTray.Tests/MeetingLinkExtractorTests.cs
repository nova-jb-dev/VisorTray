using VisorTray.Core.Abstractions;
using Xunit;

namespace VisorTray.Tests;

public sealed class MeetingLinkExtractorTests
{
    [Theory]
    [InlineData("Join here: https://teams.microsoft.com/l/meetup-join/19%3ameeting_abc123/0.", MeetingPlatform.Teams, "https://teams.microsoft.com/l/meetup-join/19%3ameeting_abc123/0")]
    [InlineData("Zoom link (https://company.zoom.us/j/1234567890?pwd=xyz)", MeetingPlatform.Zoom, "https://company.zoom.us/j/1234567890?pwd=xyz")]
    [InlineData("Meet: https://meet.google.com/abc-defg-hij", MeetingPlatform.GoogleMeet, "https://meet.google.com/abc-defg-hij")]
    [InlineData("Webex: https://acme.webex.com/acme/j.php?MTID=m12345", MeetingPlatform.Webex, "https://acme.webex.com/acme/j.php?MTID=m12345")]
    public void Extract_FindsExpectedMeetingPlatformAndCleanUrl(
        string text,
        MeetingPlatform expectedPlatform,
        string expectedUrl)
    {
        var (uri, platform) = MeetingLinkExtractor.Extract(null, text);

        Assert.Equal(expectedPlatform, platform);
        Assert.NotNull(uri);
        Assert.Equal(expectedUrl, uri!.AbsoluteUri);
    }

    [Fact]
    public void Extract_ReturnsNone_WhenNoKnownMeetingUrlExists()
    {
        var (uri, platform) = MeetingLinkExtractor.Extract("Conference Room B", "Bring coffee");

        Assert.Null(uri);
        Assert.Equal(MeetingPlatform.None, platform);
    }
}
