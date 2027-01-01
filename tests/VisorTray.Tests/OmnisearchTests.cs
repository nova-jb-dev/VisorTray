using VisorTray.Core.Abstractions;
using VisorTray.Core.Omnisearch;
using VisorTray.Core.Settings;
using Xunit;

namespace VisorTray.Tests;

public sealed class OmnisearchTests
{
    private static readonly IReadOnlyList<InstalledAppEntry> SampleApps =
    [
        new("Visual Studio Code", @"C:\StartMenu\Visual Studio Code.lnk", false, @"C:\StartMenu\Visual Studio Code.lnk"),
        new("Windows Terminal", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", true),
        new("Spotify", @"C:\StartMenu\Spotify.lnk", false),
        new("Notepad", @"C:\StartMenu\Notepad.lnk", false),
        new("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", true)
    ];

    private static readonly IReadOnlyList<ClipboardEntry> SampleClips =
    [
        new("c1", ClipboardItemKind.Text, "https://github.com/nova-jb-dev/VisorTray", "h1", DateTimeOffset.UtcNow, IsPinned: true, FullText: "https://github.com/nova-jb-dev/VisorTray"),
        new("c2", ClipboardItemKind.Text, "Meeting agenda for Q4 release", "h2", DateTimeOffset.UtcNow.AddMinutes(-5), IsPinned: false, FullText: "Meeting agenda for Q4 release")
    ];

    [Fact]
    public void FuzzyMatcher_RanksExactPrefixAcronymAndRejectsNonMatches()
    {
        int exact = FuzzyMatcher.Score("Spotify", "Spotify");
        int prefix = FuzzyMatcher.Score("Spot", "Spotify");
        int acronym = FuzzyMatcher.Score("vsc", "Visual Studio Code");
        int none = FuzzyMatcher.Score("xyz", "Spotify");

        Assert.Equal(1000, exact);
        Assert.True(prefix > 750);
        Assert.True(acronym > 400);
        Assert.Equal(0, none);
    }

    [Theory]
    [InlineData("24 * 7", "168")]
    [InlineData("(120 + 45) / 3", "55")]
    [InlineData("15% of 200", "30")]
    [InlineData("2^10", "1,024")]
    [InlineData("sqrt(81) + 1", "10")]
    [InlineData("1920x1080", "2,073,600")]
    [InlineData("0.1 + 0.2", "0.3")]
    public void InlineCalculator_EvaluatesOfflineExpressions(string expr, string expected)
    {
        Assert.True(InlineCalculator.TryEvaluate(expr, out string actual));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("10 / 0")]
    [InlineData("not math")]
    [InlineData("(1 + 2")]
    public void InlineCalculator_RejectsInvalidAndDivideByZero(string expr)
    {
        Assert.False(InlineCalculator.TryEvaluate(expr, out _));
    }

    [Fact]
    public void OmnisearchEngine_FindsAppsWithFuzzySearch()
    {
        var engine = new OmnisearchEngine();
        var ctx = new OmnisearchContext("vsc", OmnisearchWebEngine.Google, SampleApps, SampleClips, PrivacyMode: false);

        var results = engine.Search(ctx);

        Assert.NotEmpty(results);
        Assert.Equal(OmnisearchResultKind.App, results[0].Kind);
        Assert.Equal("Visual Studio Code", results[0].Title);
        Assert.Equal(OmnisearchActionType.LaunchApp, results[0].ActionType);
    }

    [Fact]
    public void OmnisearchEngine_PrioritizesExplicitWebSearchAndUsesConfiguredEngine()
    {
        var engine = new OmnisearchEngine();
        var ctx = new OmnisearchContext("search dotnet 10 wpf", OmnisearchWebEngine.DuckDuckGo, SampleApps, SampleClips, PrivacyMode: false);

        var results = engine.Search(ctx);

        Assert.NotEmpty(results);
        Assert.Equal(OmnisearchResultKind.WebSearch, results[0].Kind);
        Assert.Equal("https://duckduckgo.com/?q=dotnet%2010%20wpf", results[0].Payload);
    }

    [Fact]
    public void OmnisearchEngine_SupportsCalculatorAndClipboardJumpWithPrivacyMode()
    {
        var engine = new OmnisearchEngine();

        var calcResults = engine.Search(new OmnisearchContext("calc 12 * 12", OmnisearchWebEngine.Google, SampleApps, SampleClips, false));
        Assert.Equal("= 144", calcResults[0].Title);
        Assert.Equal("144", calcResults[0].Payload);
        Assert.Equal(OmnisearchActionType.CopyText, calcResults[0].ActionType);

        var clipResults = engine.Search(new OmnisearchContext("clip agenda", OmnisearchWebEngine.Google, SampleApps, SampleClips, PrivacyMode: false));
        Assert.Single(clipResults);
        Assert.Equal("c2", clipResults[0].Payload);

        var privateClips = engine.Search(new OmnisearchContext("clip agenda", OmnisearchWebEngine.Google, SampleApps, SampleClips, PrivacyMode: true));
        Assert.Single(privateClips);
        Assert.Contains("Private", privateClips[0].Title);
    }

    [Fact]
    public void OmnisearchEngine_SupportsCustomPluggedInProvider()
    {
        var engine = new OmnisearchEngine();
        engine.RegisterProvider(new StubTimerProvider());

        var results = engine.Search(new OmnisearchContext("timer 10m", OmnisearchWebEngine.Google, SampleApps, SampleClips, false));

        Assert.Contains(results, r => r.Id == "stub:timer");
    }

    [Fact]
    public void OmnisearchEngine_SupportsQuickNoteAppendAndNotesTabCommand()
    {
        var engine = new OmnisearchEngine();

        var appendResults = engine.Search(new OmnisearchContext(
            "note call back 07700 900123",
            OmnisearchWebEngine.Google,
            SampleApps,
            SampleClips,
            PrivacyMode: false));

        Assert.Single(appendResults);
        Assert.Equal(OmnisearchResultKind.Note, appendResults[0].Kind);
        Assert.Equal(OmnisearchActionType.AppendNote, appendResults[0].ActionType);
        Assert.Equal("call back 07700 900123", appendResults[0].Payload);

        var openResults = engine.Search(new OmnisearchContext(
            "notes",
            OmnisearchWebEngine.Google,
            SampleApps,
            SampleClips,
            PrivacyMode: false));

        Assert.NotEmpty(openResults);
        Assert.Equal(OmnisearchActionType.RunSystemCommand, openResults[0].ActionType);
        Assert.Equal("notes", openResults[0].Payload);

        // Disabled scratchpad suppresses note results
        var disabledResults = engine.Search(new OmnisearchContext(
            "note hidden",
            OmnisearchWebEngine.Google,
            SampleApps,
            SampleClips,
            PrivacyMode: false,
            EnableScratchpad: false));

        Assert.DoesNotContain(disabledResults, r => r.Kind == OmnisearchResultKind.Note);
    }

    private sealed class StubTimerProvider : IOmnisearchProvider
    {
        public IEnumerable<OmnisearchResult> Query(OmnisearchContext context)
        {
            if (context.RawQuery.StartsWith("timer ", StringComparison.OrdinalIgnoreCase))
            {
                yield return new OmnisearchResult(
                    "stub:timer",
                    OmnisearchResultKind.SystemCommand,
                    OmnisearchActionType.RunSystemCommand,
                    "Start 10m Timer",
                    "Custom provider test",
                    "TIMER",
                    "⏱",
                    "timer:10m",
                    1200);
            }
        }
    }
}
