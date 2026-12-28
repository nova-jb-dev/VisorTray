using VisorTray.Core.Privacy;
using Xunit;

namespace VisorTray.Tests;

public sealed class PrivacyDeviceActivityEvaluatorTests
{
    [Fact]
    public void Evaluate_ReturnsEmpty_WhenNoEntriesAreActive()
    {
        var entries = new[]
        {
            new PrivacyConsentEntry(PrivacyDeviceKind.Microphone, @"C:#Program Files#Discord#Discord.exe", true, 133700000000000000, 133700000050000000),
            new PrivacyConsentEntry(PrivacyDeviceKind.Camera, "Microsoft.WindowsCamera_8wekyb3d8bbwe", false, 0, 0)
        };

        PrivacyActivitySnapshot snapshot = PrivacyDeviceActivityEvaluator.Evaluate(entries);

        Assert.False(snapshot.IsAnyActive);
        Assert.False(snapshot.IsMicrophoneActive);
        Assert.False(snapshot.IsCameraActive);
        Assert.Empty(snapshot.ActiveApps);
        Assert.Equal(string.Empty, snapshot.CompactTooltip);
        Assert.Equal(string.Empty, snapshot.ExpandedBadgeText);
    }

    [Fact]
    public void Evaluate_CombinesMicAndCameraForSameApp_AndOrdersMostRecentFirst()
    {
        var entries = new[]
        {
            new PrivacyConsentEntry(PrivacyDeviceKind.Microphone, "MSTeams_8wekyb3d8bbwe", false, 200, 0),
            new PrivacyConsentEntry(PrivacyDeviceKind.Camera, "MSTeams_8wekyb3d8bbwe", false, 250, 0),
            new PrivacyConsentEntry(PrivacyDeviceKind.Microphone, @"C:#Users#jake#AppData#Local#Discord#app-1.0#Discord.exe", true, 100, 0)
        };

        PrivacyActivitySnapshot snapshot = PrivacyDeviceActivityEvaluator.Evaluate(entries);

        Assert.True(snapshot.IsAnyActive);
        Assert.True(snapshot.IsMicrophoneActive);
        Assert.True(snapshot.IsCameraActive);
        Assert.Equal(2, snapshot.ActiveApps.Count);

        Assert.Equal("Teams", snapshot.ActiveApps[0].DisplayName);
        Assert.True(snapshot.ActiveApps[0].UsesMicrophone);
        Assert.True(snapshot.ActiveApps[0].UsesCamera);

        Assert.Equal("Discord", snapshot.ActiveApps[1].DisplayName);
        Assert.True(snapshot.ActiveApps[1].UsesMicrophone);
        Assert.False(snapshot.ActiveApps[1].UsesCamera);

        Assert.Equal("Cam & Mic in use · Teams (+1)", snapshot.CompactTooltip);
        Assert.Equal("Cam & Mic", snapshot.CompactStatusLabel);
        Assert.Equal("Cam & Mic · Teams +1", snapshot.ExpandedBadgeText);
    }

    [Fact]
    public void Evaluate_DetectsActiveSession_WhenStopTimeIsEarlierThanStartTime()
    {
        var entries = new[]
        {
            // Repeat session on Windows 11 where LastUsedTimeStop retains previous session's stop timestamp
            new PrivacyConsentEntry(
                PrivacyDeviceKind.Microphone,
                "Microsoft.WindowsSoundRecorder_8wekyb3d8bbwe",
                IsNonPackaged: false,
                LastUsedTimeStart: 133700000200000000,
                LastUsedTimeStop: 133700000100000000)
        };

        PrivacyActivitySnapshot snapshot = PrivacyDeviceActivityEvaluator.Evaluate(entries);

        Assert.True(snapshot.IsMicrophoneActive);
        Assert.False(snapshot.IsCameraActive);
        Assert.Equal("Sound Recorder", snapshot.PrimaryAppName);
        Assert.Equal("Mic in use", snapshot.CompactStatusLabel);
        Assert.Equal("Mic in use · Sound Recorder", snapshot.CompactTooltip);
        Assert.Equal("Mic in use · Sound Recorder", snapshot.ExpandedBadgeText);
    }

    [Fact]
    public void Evaluate_IgnoresVisorTrayItself()
    {
        var entries = new[]
        {
            new PrivacyConsentEntry(PrivacyDeviceKind.Microphone, @"C:#Users#jake#AppData#Local#Programs#VisorTray#VisorTray.exe", true, 500, 0)
        };

        PrivacyActivitySnapshot snapshot = PrivacyDeviceActivityEvaluator.Evaluate(entries);

        Assert.False(snapshot.IsAnyActive);
        Assert.Empty(snapshot.ActiveApps);
    }

    [Theory]
    [InlineData(@"C:#Program Files#BraveSoftware#Brave-Browser#Application#brave.exe", true, "Brave")]
    [InlineData(@"C:#Users#jake#AppData#Roaming#Zoom#bin#Zoom.exe", true, "Zoom")]
    [InlineData(@"C:#Program Files#obs-studio#bin#64bit#obs64.exe", true, "OBS Studio")]
    [InlineData(@"C:#Program Files#Google#Chrome#Application#chrome.exe", true, "Chrome")]
    [InlineData("MSTeams_8wekyb3d8bbwe", false, "Teams")]
    [InlineData("Microsoft.WindowsCamera_8wekyb3d8bbwe", false, "Camera")]
    [InlineData("Microsoft.WindowsSoundRecorder_8wekyb3d8bbwe", false, "Sound Recorder")]
    [InlineData("WindowsCamera", true, "Camera")]
    [InlineData("SoundRec", true, "Sound Recorder")]
    [InlineData("5319275A.WhatsAppDesktop_cv1g1gvanyjgm", false, "WhatsApp")]
    [InlineData(@"C:#Tools#custom_recorder.exe", true, "Custom recorder")]
    public void ResolveFriendlyAppName_NormalizesPackagedAndNonPackagedKeys(
        string rawKey,
        bool isNonPackaged,
        string expected)
    {
        Assert.Equal(expected, PrivacyDeviceActivityEvaluator.ResolveFriendlyAppName(rawKey, isNonPackaged));
    }

    [Fact]
    public void StructurallyEquals_DetectsIdenticalAndDifferentSnapshots()
    {
        var a = PrivacyDeviceActivityEvaluator.Evaluate([
            new PrivacyConsentEntry(PrivacyDeviceKind.Camera, "Microsoft.WindowsCamera_8wekyb3d8bbwe", false, 1234, 0)
        ]);
        var b = PrivacyDeviceActivityEvaluator.Evaluate([
            new PrivacyConsentEntry(PrivacyDeviceKind.Camera, "Microsoft.WindowsCamera_8wekyb3d8bbwe", false, 1234, 0)
        ]);
        var c = PrivacyDeviceActivityEvaluator.Evaluate([
            new PrivacyConsentEntry(PrivacyDeviceKind.Microphone, "Microsoft.WindowsCamera_8wekyb3d8bbwe", false, 1234, 0)
        ]);

        Assert.True(a.StructurallyEquals(b));
        Assert.False(a.StructurallyEquals(c));
        Assert.Equal("Cam in use", a.CompactStatusLabel);
        Assert.Equal("Cam in use · Camera", a.CompactTooltip);
        Assert.Equal("Cam in use · Camera", a.ExpandedBadgeText);
    }
}
