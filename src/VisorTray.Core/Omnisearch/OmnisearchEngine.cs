using System.Text.RegularExpressions;
using VisorTray.Core.Abstractions;
using VisorTray.Core.Settings;
using VisorTray.Core.Timers;

namespace VisorTray.Core.Omnisearch;

/// <summary>
/// Orchestrates pluggable IOmnisearchProvider instances (App Launcher, Calculator,
/// Web Search, Clipboard Search, and System Commands) and ranks results cleanly.
/// </summary>
public sealed partial class OmnisearchEngine
{
    private readonly List<IOmnisearchProvider> _providers;

    public OmnisearchEngine(IEnumerable<IOmnisearchProvider>? providers = null)
    {
        _providers = providers?.ToList() ??
        [
            new TimerOmnisearchProvider(),
            new NotesOmnisearchProvider(),
            new CalculatorOmnisearchProvider(),
            new WebSearchOmnisearchProvider(),
            new ClipboardOmnisearchProvider(),
            new SystemCommandOmnisearchProvider(),
            new AppLauncherOmnisearchProvider()
        ];
    }

    public void RegisterProvider(IOmnisearchProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _providers.Add(provider);
    }

    public IReadOnlyList<OmnisearchResult> Search(OmnisearchContext context, int maxResults = 8)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (string.IsNullOrWhiteSpace(context.RawQuery))
        {
            return BuildStarterSuggestions(context.SearchEngine, context.EnableScratchpad);
        }

        var results = new List<OmnisearchResult>(16);
        foreach (IOmnisearchProvider provider in _providers)
        {
            results.AddRange(provider.Query(context));
        }

        return results
            .OrderByDescending(r => r.Score)
            .ThenBy(r => r.Title, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, maxResults))
            .ToList();
    }

    public static string BuildWebSearchUrl(OmnisearchWebEngine engine, string query)
    {
        string encoded = Uri.EscapeDataString(query.Trim());
        return engine switch
        {
            OmnisearchWebEngine.DuckDuckGo => $"https://duckduckgo.com/?q={encoded}",
            OmnisearchWebEngine.Bing => $"https://www.bing.com/search?q={encoded}",
            OmnisearchWebEngine.Brave => $"https://search.brave.com/search?q={encoded}",
            _ => $"https://www.google.com/search?q={encoded}"
        };
    }

    public static string GetSearchEngineName(OmnisearchWebEngine engine) => engine switch
    {
        OmnisearchWebEngine.DuckDuckGo => "DuckDuckGo",
        OmnisearchWebEngine.Bing => "Bing",
        OmnisearchWebEngine.Brave => "Brave Search",
        _ => "Google"
    };

    private static IReadOnlyList<OmnisearchResult> BuildStarterSuggestions(OmnisearchWebEngine engine, bool enableScratchpad = true)
    {
        string engineName = GetSearchEngineName(engine);
        var list = new List<OmnisearchResult>
        {
            new("hint:timer", OmnisearchResultKind.Timer, OmnisearchActionType.FillQueryPrefix,
                "timer 10m [label]", "Start a live countdown pill in the visor (e.g. timer 25m focus)", "TIMER", "⏱", "timer ", 105),
            new("hint:search", OmnisearchResultKind.WebSearch, OmnisearchActionType.FillQueryPrefix,
                "search <prompt>", $"Search {engineName} in your default browser (or g <prompt>)", "WEB", "🌐", "search ", 100),
            new("hint:calc", OmnisearchResultKind.Calculator, OmnisearchActionType.FillQueryPrefix,
                "calc <expression>", "Instant offline calculator (e.g. 24 * 7 or 15% of 200)", "CALC", "🧮", "calc ", 95),
            new("hint:clip", OmnisearchResultKind.Clipboard, OmnisearchActionType.FillQueryPrefix,
                "clip <query>", "Search and copy from local Clipboard History", "CLIP", "📋", "clip ", 90)
        };

        if (enableScratchpad)
        {
            list.Add(new("hint:note", OmnisearchResultKind.Note, OmnisearchActionType.FillQueryPrefix,
                "note <text>", "Append a quick note straight to the Notes scratchpad", "NOTE", "📝", "note ", 88));
        }

        list.Add(new("cmd:mute", OmnisearchResultKind.SystemCommand, OmnisearchActionType.RunSystemCommand,
            "Toggle System Mute", "Mute or unmute system audio immediately", "CMD", "🔇", "mute", 85));
        list.Add(new("cmd:settings", OmnisearchResultKind.SystemCommand, OmnisearchActionType.RunSystemCommand,
            "VisorTray Settings", "Configure shortcuts, modules, and search engine", "CMD", "⚙", "settings", 80));

        return list;
    }

    public sealed class NotesOmnisearchProvider : IOmnisearchProvider
    {
        public IEnumerable<OmnisearchResult> Query(OmnisearchContext context)
        {
            if (!context.EnableScratchpad)
            {
                yield break;
            }

            string raw = context.RawQuery.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                yield break;
            }

            if (raw.StartsWith("note ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("notes ", StringComparison.OrdinalIgnoreCase))
            {
                int spaceIdx = raw.IndexOf(' ');
                string text = spaceIdx >= 0 ? raw[(spaceIdx + 1)..].Trim() : string.Empty;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return new OmnisearchResult(
                        Id: $"note:append:{text}",
                        Kind: OmnisearchResultKind.Note,
                        ActionType: OmnisearchActionType.AppendNote,
                        Title: $"Add Note: {text}",
                        Subtitle: "Appends a new line to VisorTray Notes scratchpad",
                        BadgeText: "NOTE",
                        Glyph: "📝",
                        Payload: text,
                        Score: 1170);
                }

                yield break;
            }

            if (string.Equals(raw, "notes", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "note", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "scratchpad", StringComparison.OrdinalIgnoreCase))
            {
                yield return new OmnisearchResult(
                    Id: "note:open-tab",
                    Kind: OmnisearchResultKind.Note,
                    ActionType: OmnisearchActionType.RunSystemCommand,
                    Title: "Open Notes Scratchpad",
                    Subtitle: "View or edit persistent quick notes in VisorTray",
                    BadgeText: "NOTE",
                    Glyph: "📝",
                    Payload: "notes",
                    Score: 1120);

                yield return new OmnisearchResult(
                    Id: "note:fill-prefix",
                    Kind: OmnisearchResultKind.Note,
                    ActionType: OmnisearchActionType.FillQueryPrefix,
                    Title: "note <text>",
                    Subtitle: "Type a quick note to append without opening the tab",
                    BadgeText: "NOTE",
                    Glyph: "✏",
                    Payload: "note ",
                    Score: 1110);
            }
        }
    }

    public sealed class TimerOmnisearchProvider : IOmnisearchProvider
    {
        public IEnumerable<OmnisearchResult> Query(OmnisearchContext context)
        {
            string raw = context.RawQuery.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                yield break;
            }

            IReadOnlyList<VisorTimerSnapshot> activeTimers = context.ActiveTimers ?? Array.Empty<VisorTimerSnapshot>();

            // 1. Stop / cancel timer commands
            if (string.Equals(raw, "stop timer", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "cancel timer", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "clear timers", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "stop timers", StringComparison.OrdinalIgnoreCase))
            {
                if (activeTimers.Count > 0)
                {
                    yield return new OmnisearchResult(
                        Id: "timer:cancel-all",
                        Kind: OmnisearchResultKind.Timer,
                        ActionType: OmnisearchActionType.CancelAllTimers,
                        Title: activeTimers.Count == 1
                            ? $"Stop Timer ({activeTimers[0].Label} · {VisorTimerManager.FormatCountdown(activeTimers[0].Remaining)})"
                            : $"Stop All Timers ({activeTimers.Count} active)",
                        Subtitle: "Clears active visor countdown immediately",
                        BadgeText: "TIMER",
                        Glyph: "⏹",
                        Payload: "all",
                        Score: 1180);
                }

                yield break;
            }

            // 2. Pause / resume primary timer
            if (string.Equals(raw, "pause timer", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "resume timer", StringComparison.OrdinalIgnoreCase))
            {
                if (activeTimers.Count > 0)
                {
                    VisorTimerSnapshot primary = activeTimers[0];
                    yield return new OmnisearchResult(
                        Id: $"timer:toggle:{primary.Id}",
                        Kind: OmnisearchResultKind.Timer,
                        ActionType: OmnisearchActionType.ToggleTimerPause,
                        Title: primary.IsPaused
                            ? $"Resume {primary.Label} ({VisorTimerManager.FormatCountdown(primary.Remaining)})"
                            : $"Pause {primary.Label} ({VisorTimerManager.FormatCountdown(primary.Remaining)})",
                        Subtitle: "Press Enter to toggle timer state",
                        BadgeText: "TIMER",
                        Glyph: primary.IsPaused ? "▶" : "⏸",
                        Payload: primary.Id,
                        Score: 1180);
                }

                yield break;
            }

            // 3. Natural timer start command ("timer 10m", "timer 25m focus", "t 45s tea")
            if (VisorTimerManager.TryParseCommand(raw, out ParsedTimerSpec spec))
            {
                string durLabel = VisorTimerManager.FormatDurationShort(spec.Duration);
                string title = spec.Label.Equals("Timer", StringComparison.OrdinalIgnoreCase)
                    ? $"Start {durLabel} Timer"
                    : $"Start {durLabel} Timer · {spec.Label}";

                yield return new OmnisearchResult(
                    Id: $"timer:start:{spec.Duration.TotalSeconds}:{spec.Label}",
                    Kind: OmnisearchResultKind.Timer,
                    ActionType: OmnisearchActionType.StartTimer,
                    Title: title,
                    Subtitle: "Shows live countdown directly in the visor pill",
                    BadgeText: "TIMER",
                    Glyph: "⏱",
                    Payload: $"{(long)Math.Round(spec.Duration.TotalSeconds)}|{spec.Label}",
                    Score: 1160);
                yield break;
            }

            // 4. Bare "timer" or "timers" -> show active timers + quick presets
            if (string.Equals(raw, "timer", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "timers", StringComparison.OrdinalIgnoreCase))
            {
                int rank = 1140;
                foreach (VisorTimerSnapshot t in activeTimers)
                {
                    string timeText = VisorTimerManager.FormatCountdown(t.Remaining);
                    string stateLabel = t.IsPaused ? "Paused · Enter to resume" : "Running · Enter to pause";
                    yield return new OmnisearchResult(
                        Id: $"timer:active:{t.Id}",
                        Kind: OmnisearchResultKind.Timer,
                        ActionType: OmnisearchActionType.ToggleTimerPause,
                        Title: $"{timeText} · {t.Label}",
                        Subtitle: stateLabel,
                        BadgeText: t.IsPaused ? "PAUSED" : "LIVE",
                        Glyph: t.IsPaused ? "⏸" : "⏱",
                        Payload: t.Id,
                        Score: rank);
                    rank -= 5;
                }

                if (activeTimers.Count > 0)
                {
                    yield return new OmnisearchResult(
                        Id: "timer:cancel-all-inline",
                        Kind: OmnisearchResultKind.Timer,
                        ActionType: OmnisearchActionType.CancelAllTimers,
                        Title: activeTimers.Count == 1 ? "Cancel Active Timer" : $"Cancel All {activeTimers.Count} Timers",
                        Subtitle: "Stop and clear running countdowns",
                        BadgeText: "STOP",
                        Glyph: "⏹",
                        Payload: "all",
                        Score: rank);
                    rank -= 5;
                }

                yield return new OmnisearchResult(
                    Id: "timer:preset:5m",
                    Kind: OmnisearchResultKind.Timer,
                    ActionType: OmnisearchActionType.StartTimer,
                    Title: "Start 5m Timer",
                    Subtitle: "Quick preset · Or type 'timer 10m focus'",
                    BadgeText: "TIMER",
                    Glyph: "⏱",
                    Payload: "300|Timer",
                    Score: rank - 10);

                yield return new OmnisearchResult(
                    Id: "timer:preset:25m",
                    Kind: OmnisearchResultKind.Timer,
                    ActionType: OmnisearchActionType.StartTimer,
                    Title: "Start 25m Timer · Focus",
                    Subtitle: "Focus block · Or type 'timer 1h 30m'",
                    BadgeText: "TIMER",
                    Glyph: "⏱",
                    Payload: "1500|Focus",
                    Score: rank - 20);
            }
        }
    }

    public sealed class CalculatorOmnisearchProvider : IOmnisearchProvider
    {
        public IEnumerable<OmnisearchResult> Query(OmnisearchContext context)
        {
            string raw = context.RawQuery.Trim();
            string expr;
            bool explicitPrefix = false;

            if (raw.StartsWith("calc ", StringComparison.OrdinalIgnoreCase))
            {
                expr = raw[5..].Trim();
                explicitPrefix = true;
            }
            else if (raw.StartsWith('='))
            {
                expr = raw[1..].Trim();
                explicitPrefix = true;
            }
            else if (InlineCalculator.LooksLikeMathExpression(raw))
            {
                expr = raw;
            }
            else
            {
                yield break;
            }

            if (string.IsNullOrWhiteSpace(expr))
            {
                yield break;
            }

            if (InlineCalculator.TryEvaluate(expr, out string result))
            {
                // Copy raw unformatted numeric result without thousands commas? Keep clean value without commas for easy pasting!
                string copyValue = result.Replace(",", string.Empty);
                yield return new OmnisearchResult(
                    Id: $"calc:{expr}",
                    Kind: OmnisearchResultKind.Calculator,
                    ActionType: OmnisearchActionType.CopyText,
                    Title: $"= {result}",
                    Subtitle: $"{expr} · Press Enter to copy",
                    BadgeText: "CALC",
                    Glyph: "🧮",
                    Payload: copyValue,
                    Score: explicitPrefix ? 1150 : 1080);
            }
        }
    }

    public sealed class WebSearchOmnisearchProvider : IOmnisearchProvider
    {
        public IEnumerable<OmnisearchResult> Query(OmnisearchContext context)
        {
            string raw = context.RawQuery.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                yield break;
            }

            // Explicit web search prefixes
            if (TryStripPrefix(raw, "search ", out string prompt) ||
                TryStripPrefix(raw, "g ", out prompt))
            {
                if (!string.IsNullOrWhiteSpace(prompt))
                {
                    string engineName = GetSearchEngineName(context.SearchEngine);
                    yield return new OmnisearchResult(
                        Id: $"web:default:{prompt}",
                        Kind: OmnisearchResultKind.WebSearch,
                        ActionType: OmnisearchActionType.OpenUrl,
                        Title: $"Search {engineName}: {prompt}",
                        Subtitle: "Opens in your default browser",
                        BadgeText: "WEB",
                        Glyph: "🌐",
                        Payload: BuildWebSearchUrl(context.SearchEngine, prompt),
                        Score: 1120);
                }

                yield break;
            }

            if (TryStripPrefix(raw, "ddg ", out string ddgPrompt) && !string.IsNullOrWhiteSpace(ddgPrompt))
            {
                yield return new OmnisearchResult(
                    Id: $"web:ddg:{ddgPrompt}",
                    Kind: OmnisearchResultKind.WebSearch,
                    ActionType: OmnisearchActionType.OpenUrl,
                    Title: $"Search DuckDuckGo: {ddgPrompt}",
                    Subtitle: "Opens in your default browser",
                    BadgeText: "WEB",
                    Glyph: "🌐",
                    Payload: BuildWebSearchUrl(OmnisearchWebEngine.DuckDuckGo, ddgPrompt),
                    Score: 1120);
                yield break;
            }

            if (TryStripPrefix(raw, "bing ", out string bingPrompt) && !string.IsNullOrWhiteSpace(bingPrompt))
            {
                yield return new OmnisearchResult(
                    Id: $"web:bing:{bingPrompt}",
                    Kind: OmnisearchResultKind.WebSearch,
                    ActionType: OmnisearchActionType.OpenUrl,
                    Title: $"Search Bing: {bingPrompt}",
                    Subtitle: "Opens in your default browser",
                    BadgeText: "WEB",
                    Glyph: "🌐",
                    Payload: BuildWebSearchUrl(OmnisearchWebEngine.Bing, bingPrompt),
                    Score: 1120);
                yield break;
            }

            if (TryStripPrefix(raw, "yt ", out string ytPrompt) && !string.IsNullOrWhiteSpace(ytPrompt))
            {
                yield return new OmnisearchResult(
                    Id: $"web:yt:{ytPrompt}",
                    Kind: OmnisearchResultKind.WebSearch,
                    ActionType: OmnisearchActionType.OpenUrl,
                    Title: $"Search YouTube: {ytPrompt}",
                    Subtitle: "Opens in your default browser",
                    BadgeText: "YT",
                    Glyph: "▶",
                    Payload: $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(ytPrompt.Trim())}",
                    Score: 1120);
                yield break;
            }

            // Direct URL detection (e.g., https://github.com or github.com/nova-jb-dev)
            if (TryParseDirectUrl(raw, out string directUrl))
            {
                yield return new OmnisearchResult(
                    Id: $"url:{directUrl}",
                    Kind: OmnisearchResultKind.Url,
                    ActionType: OmnisearchActionType.OpenUrl,
                    Title: $"Open {raw}",
                    Subtitle: directUrl,
                    BadgeText: "URL",
                    Glyph: "🔗",
                    Payload: directUrl,
                    Score: 980);
            }

            // Don't offer generic fallback web search when user is clearly using clip/calc/timer/note prefixes
            if (raw.StartsWith("clip", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("calc", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("timer", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("t ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("note ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("notes ", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "notes", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith('='))
            {
                yield break;
            }

            // Low-priority fallback web search at bottom of results
            string fallbackEngine = GetSearchEngineName(context.SearchEngine);
            yield return new OmnisearchResult(
                Id: $"web:fallback:{raw}",
                Kind: OmnisearchResultKind.WebSearch,
                ActionType: OmnisearchActionType.OpenUrl,
                Title: $"Search {fallbackEngine} for \"{raw}\"",
                Subtitle: "Opens in your default browser",
                BadgeText: "WEB",
                Glyph: "🌐",
                Payload: BuildWebSearchUrl(context.SearchEngine, raw),
                Score: 120);
        }

        private static bool TryStripPrefix(string input, string prefix, out string remainder)
        {
            if (input.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                remainder = input[prefix.Length..].Trim();
                return true;
            }

            remainder = string.Empty;
            return false;
        }

        private static bool TryParseDirectUrl(string raw, out string url)
        {
            url = string.Empty;
            if (raw.Contains(' '))
            {
                return false;
            }

            if ((raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                 raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) &&
                Uri.TryCreate(raw, UriKind.Absolute, out Uri? absUri))
            {
                url = absUri.AbsoluteUri;
                return true;
            }

            if (BareDomainPattern().IsMatch(raw) &&
                Uri.TryCreate($"https://{raw}", UriKind.Absolute, out Uri? bareUri))
            {
                url = bareUri.AbsoluteUri;
                return true;
            }

            return false;
        }
    }

    public sealed class ClipboardOmnisearchProvider : IOmnisearchProvider
    {
        public IEnumerable<OmnisearchResult> Query(OmnisearchContext context)
        {
            string raw = context.RawQuery.Trim();
            if (!string.Equals(raw, "clip", StringComparison.OrdinalIgnoreCase) &&
                !raw.StartsWith("clip ", StringComparison.OrdinalIgnoreCase))
            {
                yield break;
            }

            string filter = raw.Length > 4 ? raw[4..].Trim() : string.Empty;
            int rank = 1100;
            int returned = 0;

            foreach (ClipboardEntry entry in context.ClipboardEntries)
            {
                string searchable = $"{entry.TextPreview} {entry.FullText}";
                int matchScore = string.IsNullOrEmpty(filter)
                    ? rank
                    : FuzzyMatcher.Score(filter, searchable);

                if (matchScore <= 0)
                {
                    continue;
                }

                string title = context.PrivacyMode
                    ? $"🔒 Private {entry.Kind} entry"
                    : NormalizeOneLine(entry.TextPreview);

                string subtitle = entry.IsPinned
                    ? $"Pinned · {entry.Kind} · Enter to copy"
                    : $"{entry.Kind} · Enter to copy";

                yield return new OmnisearchResult(
                    Id: $"clip:{entry.Id}",
                    Kind: OmnisearchResultKind.Clipboard,
                    ActionType: OmnisearchActionType.CopyClipboardEntry,
                    Title: title,
                    Subtitle: subtitle,
                    BadgeText: entry.IsPinned ? "PIN" : "CLIP",
                    Glyph: entry.Kind switch
                    {
                        ClipboardItemKind.Image => "🖼",
                        ClipboardItemKind.Color => "🎨",
                        ClipboardItemKind.FileDrop => "📁",
                        _ => "📋"
                    },
                    Payload: entry.Id,
                    Score: string.IsNullOrEmpty(filter) ? rank : 500 + matchScore / 2);

                rank -= 5;
                returned++;
                if (returned >= 7)
                {
                    yield break;
                }
            }
        }

        private static string NormalizeOneLine(string? text) =>
            string.IsNullOrWhiteSpace(text)
                ? "(empty)"
                : text.Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    public sealed class SystemCommandOmnisearchProvider : IOmnisearchProvider
    {
        private static readonly (string Key, string Title, string Subtitle, string Glyph, string[] Keywords)[] Commands =
        [
            ("mute", "Toggle System Mute", "Mute or unmute master system volume", "🔇", ["mute", "unmute", "silence", "audio"]),
            ("lock", "Lock PC", "Lock your Windows workstation", "🔒", ["lock", "lock screen", "sleep"]),
            ("settings", "Open VisorTray Settings", "Customize shortcuts, modules, and privacy", "⚙", ["settings", "preferences", "config", "options"]),
            ("guide", "Open User Guide", "View VisorTray shortcuts and feature walkthrough", "❓", ["guide", "help", "docs", "manual"]),
            ("privacy", "Toggle Privacy Mode", "Mask or unmask clipboard history previews", "🛡", ["privacy", "private", "mask"]),
            ("shelf", "Open File Shelf", "Jump to staged temporary files", "📎", ["shelf", "files", "file shelf"]),
            ("clipboard", "Open Clipboard History", "Jump to full Clipboard History tab", "📋", ["clipboard", "history", "paste"]),
            ("calendar", "Open Calendar", "View today's meetings and Join links", "📅", ["calendar", "meetings", "schedule", "outlook"]),
            ("notes", "Open Notes Scratchpad", "Jump to persistent quick-notes scratchpad", "📝", ["notes", "scratchpad", "memo"]),
            ("media", "Open Now Playing", "Jump to media controls & audio switcher", "🎵", ["now playing", "media", "music", "audio"]),
            ("refresh-apps", "Refresh App Index", "Rescan installed Windows apps & Start Menu", "↻", ["refresh apps", "reindex", "rescan"])
        ];

        public IEnumerable<OmnisearchResult> Query(OmnisearchContext context)
        {
            string raw = context.RawQuery.Trim();
            if (string.IsNullOrWhiteSpace(raw) ||
                raw.StartsWith("search ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("g ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("clip ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("calc ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("note ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("notes ", StringComparison.OrdinalIgnoreCase))
            {
                yield break;
            }

            foreach (var cmd in Commands)
            {
                if (cmd.Key == "notes" && !context.EnableScratchpad)
                {
                    continue;
                }
                int bestScore = FuzzyMatcher.Score(raw, cmd.Title);
                foreach (string kw in cmd.Keywords)
                {
                    int kwScore = FuzzyMatcher.Score(raw, kw);
                    if (kwScore > bestScore)
                    {
                        bestScore = kwScore;
                    }
                }

                // Require stronger match for commands so short app queries don't get cluttered
                if (bestScore >= 520)
                {
                    yield return new OmnisearchResult(
                        Id: $"cmd:{cmd.Key}",
                        Kind: OmnisearchResultKind.SystemCommand,
                        ActionType: OmnisearchActionType.RunSystemCommand,
                        Title: cmd.Title,
                        Subtitle: cmd.Subtitle,
                        BadgeText: "CMD",
                        Glyph: cmd.Glyph,
                        Payload: cmd.Key,
                        Score: bestScore - 30);
                }
            }
        }
    }

    public sealed class AppLauncherOmnisearchProvider : IOmnisearchProvider
    {
        public IEnumerable<OmnisearchResult> Query(OmnisearchContext context)
        {
            string raw = context.RawQuery.Trim();
            if (string.IsNullOrWhiteSpace(raw) ||
                raw.StartsWith("search ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("g ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("ddg ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("bing ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("yt ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("clip ", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "clip", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("timer ", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "timer", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "timers", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("t ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("note ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("notes ", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "notes", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("calc ", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith('='))
            {
                yield break;
            }

            foreach (InstalledAppEntry app in context.Apps)
            {
                int score = FuzzyMatcher.Score(raw, app.DisplayName);
                if (score <= 0)
                {
                    continue;
                }

                yield return new OmnisearchResult(
                    Id: $"app:{app.LaunchTarget}",
                    Kind: OmnisearchResultKind.App,
                    ActionType: OmnisearchActionType.LaunchApp,
                    Title: app.DisplayName,
                    Subtitle: app.IsAppUserModelId ? "Windows App · Enter to launch" : "Application · Enter to launch",
                    BadgeText: "APP",
                    Glyph: "▶",
                    Payload: app.LaunchTarget,
                    Score: score,
                    IconPath: app.IconPath,
                    IsAppUserModelId: app.IsAppUserModelId);
            }
        }
    }

    [GeneratedRegex(@"^[a-zA-Z0-9][a-zA-Z0-9-]*\.[a-zA-Z]{2,}(?:/\S*)?$")]
    private static partial Regex BareDomainPattern();
}
