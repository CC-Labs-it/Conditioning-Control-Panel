using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.Safety;
using Xunit;
using static ConditioningControlPanel.Services.Safety.PanicPolicy;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// Cross-head guard scans ported from the WPF test suite into CCP.Core.Tests so CI runs them
/// on both Linux and Windows:
///   1. No synthetic speech in shipped client code (C# or web).
///   2. Scrolller credit, honest identity, log redaction, localization, and web attribution guards.
///   3. Panic over web pages and kept-Escape routing guards.
/// </summary>
public sealed class SharedGuardScansTests
{
    // =========================================================================
    // 1. NO SYNTHETIC SPEECH GUARD (ported from NoSyntheticSpeechTests.cs)
    // =========================================================================

    private static readonly Regex[] BannedSpeech =
    {
        new(@"speech\s*synthes", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"System\.Speech\.Synthesis", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"Include\s*=\s*""System\.Speech""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"\bI?SpVoice\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
    };

    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".axaml", ".xaml", ".csproj", ".props", ".targets", ".js", ".mjs", ".cjs", ".ts", ".html", ".htm",
    };

    private static readonly HashSet<string> SkippedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", ".git", "tests", "test", "__tests__",
    };

    internal static bool IsBannedSpeech(string line) => BannedSpeech.Any(r => r.IsMatch(line));

    internal static bool IsTestFile(string name)
        => name.Contains(".test.", StringComparison.OrdinalIgnoreCase)
           || name.Contains(".spec.", StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData("const S = globalThis.speechSynthesis;")]
    [InlineData("new SpeechSynthesisUtterance(text)")]
    [InlineData("window['speechSynthesis'].speak(u)")]
    [InlineData("using var synth = new Windows.Media.SpeechSynthesis.SpeechSynthesizer();")]
    [InlineData("using System.Speech.Synthesis;")]
    [InlineData("var s = new SpeechSynthesizer();")]
    [InlineData("<PackageReference Include=\"System.Speech\" Version=\"8.0.0\" />")]
    [InlineData("dynamic v = Activator.CreateInstance(Type.GetTypeFromProgID(\"SAPI.SpVoice\"));")]
    public void SyntheticSpeechMatcher_CatchesEverySynthesiser(string line) => Assert.True(IsBannedSpeech(line), line);

    [Theory]
    [InlineData("vox.speak(text, { face: 'idle' });")]
    [InlineData("App.Audio?.PlayOneShot(path, vol, \"chaos-narrator\");")]
    [InlineData("using Vosk; // speech RECOGNITION is fine, only synthesis is banned")]
    [InlineData("var action = SynthesizeEffectAction(item);")]
    public void SyntheticSpeechMatcher_LeavesOrdinaryCodeAlone(string line) => Assert.False(IsBannedSpeech(line), line);

    [Fact]
    public void NoClientCodeUsesASpeechSynthesiser()
    {
        var root = SourceRoots.RepoRoot;
        var hits = new List<string>();
        int scanned = 0;
        foreach (var file in SourceRoots.ProductDirectories.Append(Path.Combine(root, "Assets")).SelectMany(WalkCode))
        {
            scanned++;
            string text;
            try { text = File.ReadAllText(file); } catch (IOException) { continue; }
            var lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd('\r');
                if (IsBannedSpeech(line))
                    hits.Add(Path.GetRelativePath(root, file) + ":" + (i + 1) + ": " + line.Trim());
            }
        }

        Assert.True(scanned > 400, "the scan found only " + scanned + " files under " + root);
        Assert.True(hits.Count == 0,
            "Synthetic speech is banned (owner, 2026-09-25). A phrase with no recorded clip stays silent. Found:\n"
            + string.Join("\n", hits));
    }

    private static IEnumerable<string> WalkCode(string dir)
    {
        if (!Directory.Exists(dir)) yield break;
        foreach (var file in Directory.EnumerateFiles(dir))
        {
            var name = Path.GetFileName(file);
            if (!CodeExtensions.Contains(Path.GetExtension(name))) continue;
            if (IsTestFile(name)) continue;
            yield return file;
        }
        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            var name = Path.GetFileName(sub);
            if (SkippedDirs.Contains(name)) continue;
            foreach (var f in WalkCode(sub)) yield return f;
        }
    }

    // =========================================================================
    // 2. SCROLLLER CREDIT, LICENCE, HONEST IDENTITY & LOG REDACTION GUARDS
    // =========================================================================

    private static readonly string[] Languages = { "de", "en", "es", "fr", "it", "ja", "ko", "pt-BR", "ru", "zh-CN" };

    [Theory]
    [InlineData("api")]
    [InlineData("media")]
    public void ScrolllerHttpClients_SendHonestUserAgentAndNeverSpoofScrolllerOrigin(string which)
    {
        using HttpClient client = which == "api" ? ScrolllerSource.CreateClient() : ScrolllerDiskCache.CreateClient();
        var ua = string.Join(" ", client.DefaultRequestHeaders.GetValues("User-Agent"));
        Assert.StartsWith("ConditioningControlPanel/", ua, StringComparison.Ordinal);
        Assert.Contains("cclabs.app", ua, StringComparison.Ordinal);
        Assert.DoesNotContain("Mozilla", ua, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Chrome", ua, StringComparison.OrdinalIgnoreCase);
        Assert.False(client.DefaultRequestHeaders.Contains("Origin"));
        Assert.Null(client.DefaultRequestHeaders.Referrer);
        Assert.DoesNotContain(client.DefaultRequestHeaders, h => h.Value.Any(v => v.Contains("scrolller.com", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void ScrolllerTempPrefix_MatchesDiskCache()
    {
        var core = SourceRoots.ReadProductFile("Services", "Fyp", "Online", "ScrolllerDiskCache.cs");
        Assert.Contains("TempPrefix = \"" + ScrolllerDiskCache.TempPrefix + "\"", core);
        Assert.True(ScrolllerCreditRules.IsScrolllerMedia("/tmp/" + ScrolllerDiskCache.TempPrefix + "abc.jpg"));
    }

    [Fact]
    public void ScrolllerLogScrubber_RedactsFeedIdsAndScrolllerUrls()
    {
        var (idText, idCounts) = LogScrubber.Scrub("[FYP] media-error for scrolller/EroticHypnosis/abc-123_x");
        Assert.Equal("[FYP] media-error for scrolller/[redacted]", idText);
        Assert.Equal(1, idCounts.Scrolller);

        var (urlText, urlCounts) = LogScrubber.Scrub("fetch https://images.scrolller.com/abc/def-1080.jpg failed");
        Assert.Equal("fetch [scrolller url] failed", urlText);
        Assert.Equal(1, urlCounts.Scrolller);

        var (plainText, plainCounts) = LogScrubber.Scrub("https://example.com/scrolller.jpg");
        Assert.Equal("https://example.com/scrolller.jpg", plainText);
        Assert.Equal(0, plainCounts.Scrolller);
    }

    [Fact]
    public void ScrolllerCreditAndDayLine_AreCleanInAllTenLanguages()
    {
        var dir = SourceRoots.LanguagesDirectory;
        Assert.Equal(Languages.Length, Directory.GetFiles(dir, "*.json").Length);
        foreach (var lang in Languages)
        {
            var path = Path.Combine(dir, lang + ".json");
            var bytes = File.ReadAllBytes(path);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, lang + " carries a BOM");
            var text = File.ReadAllText(path);
            Assert.Contains("\"label_online_media_credit\"", text);
            Assert.Contains("Scrolller", text);

            var dayLine = File.ReadAllLines(path)
                .SingleOrDefault(l => l.TrimStart().StartsWith("\"online_cache_day_line\"", StringComparison.Ordinal));
            Assert.True(dayLine != null, lang + " has no online_cache_day_line");
            Assert.DoesNotContain("\u00C3", dayLine);
            Assert.DoesNotContain("\uFFFD", dayLine);
            Assert.DoesNotContain("\u2014", dayLine);
            Assert.DoesNotContain("\u2013", dayLine);
            Assert.DoesNotContain("!", dayLine);
        }
    }

    [Fact]
    public void InlineUiHintKeys_ExistCleanlyInAllTenLanguages()
    {
        var dir = SourceRoots.LanguagesDirectory;
        Assert.Equal(Languages.Length, Directory.GetFiles(dir, "*.json").Length);
        var requiredKeys = new[]
        {
            "visuals_duration_audio_note",
            "braindrain_melt_unified_warning",
            "super_unified_host_warning",
        };
        foreach (var lang in Languages)
        {
            var path = Path.Combine(dir, lang + ".json");
            var bytes = File.ReadAllBytes(path);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, lang + " carries a BOM");
            var dict = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;
            foreach (var key in requiredKeys)
            {
                Assert.True(dict.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val), $"{lang}.json missing {key}");
                Assert.DoesNotContain("\u2014", val);
                Assert.DoesNotContain("\u2013", val);
                Assert.DoesNotContain("\uFFFD", val);
                Assert.DoesNotContain("\u00C3", val);
            }
        }
    }

    [Fact]
    public void WebPages_FypPlayerSharedMarkAndAtlasCarryScrolllerCreditGuards()
    {
        var fypSurfaces = ReadAsset("web", "fyp", "surfaces.js");
        var fypMain = ReadAsset("web", "fyp", "main.js");
        Assert.Equal("online", RemoteMediaFormats.OriginOnline);
        Assert.Contains("online: t.cut.asset.origin === 'online'", fypSurfaces);
        Assert.Contains("cap?.online", fypMain);
        Assert.Contains("'via Scrolller'", fypMain);
        Assert.Contains(": (cap?.folder ?? '')", fypMain);

        var playerJs = ReadAsset("web", "player", "player.js");
        var playerHtml = ReadAsset("web", "player", "index.html");
        Assert.Contains("post({ type: 'creditClick' })", playerJs);
        Assert.Contains("case 'creditQueued':", playerJs);
        Assert.Contains("showOutro(c)", playerJs);
        Assert.Contains("clearCredit();", playerJs);
        Assert.Contains("post({ type: 'mediaEnded' })", playerJs);
        Assert.Contains("id=\"credit\"", playerHtml);
        Assert.Contains("id=\"outro\"", playerHtml);

        if (TryReadAsset(out var sharedMark, "web", "shared", "scrolllerMark.js"))
        {
            Assert.Contains("SCROLLLER_TEXT = 'via Scrolller'", sharedMark);
            Assert.Contains("pointer-events:none", sharedMark);
        }

        if (TryReadAsset(out var sharedAtlas, "web", "shared", "mediaAtlas.js"))
        {
            Assert.Contains("SCROLLLER_CREDIT_MARK = 'via Scrolller'", sharedAtlas);
            Assert.Contains("export function isScrolllerMediaUrl", sharedAtlas);
            Assert.Contains("drawScrolllerCreditStrip", sharedAtlas);
        }

        var glassroadBoot = ReadAsset("web", "glassroad", "boot.js");
        var atlasEntriesStart = glassroadBoot.IndexOf("function atlasEntriesForSource()", StringComparison.Ordinal);
        if (atlasEntriesStart >= 0)
        {
            var atlasEntriesEnd = glassroadBoot.IndexOf("function syncAtlasSource", atlasEntriesStart, StringComparison.Ordinal);
            Assert.True(atlasEntriesEnd > atlasEntriesStart, "glassroad/boot.js missing syncAtlasSource after atlasEntriesForSource");
            var atlasEntriesBody = glassroadBoot[atlasEntriesStart..atlasEntriesEnd];
            var filesArmStart = atlasEntriesBody.IndexOf("if (coursePick.source === 'files')", StringComparison.Ordinal);
            var scrolllerArmStart = atlasEntriesBody.IndexOf("if (coursePick.source === 'scrolller'", filesArmStart, StringComparison.Ordinal);
            Assert.True(filesArmStart >= 0 && scrolllerArmStart > filesArmStart);
            var filesArm = atlasEntriesBody[filesArmStart..scrolllerArmStart];
            Assert.DoesNotContain("scrolller", filesArm, StringComparison.OrdinalIgnoreCase);
        }
    }

    // =========================================================================
    // 3. PANIC OVER WEB PAGES GUARD (ported from PanicPolicyTests,
    //    PanicEscapePauseReadyTests, and FypDeadFeedEscapeTests)
    // =========================================================================

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PanicPolicy_LockCardAndPaletteOutrankModesAndNeverAdvanceExitLadder(bool overrideAll)
    {
        Assert.Equal(Rung.DismissLockCard, Decide(lockCardOpen: true, paletteClaimedPress: true, overrideAll: overrideAll));
        Assert.Equal(Rung.DismissSettingsPalette, Decide(lockCardOpen: false, paletteClaimedPress: true, overrideAll: overrideAll));
        Assert.Equal(overrideAll ? Rung.StopEverything : Rung.RunLadder,
            Decide(lockCardOpen: false, paletteClaimedPress: false, overrideAll: overrideAll));

        Assert.False(AdvancesExitLadder(Rung.DismissLockCard));
        Assert.False(AdvancesExitLadder(Rung.DismissSettingsPalette));
        Assert.False(AdvancesExitLadder(Rung.StopEverything, aGameSurfaceOwnedTheScreen: true));
        Assert.True(AdvancesExitLadder(Rung.StopEverything, aGameSurfaceOwnedTheScreen: false));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void PanicOverWebPages_OnlyAReadyGameKeyPressClaimsEscapeAsPause(bool ready, bool fromKey, bool expected)
    {
        var t0 = new DateTime(2026, 10, 22, 2, 0, 0, DateTimeKind.Utc);
        Assert.Equal(expected, GameClaimsEscapeAsPause("Escape", gameInFront: true, engineRunning: false,
            lockCardOpen: false, lastClaimUtc: null, nowUtc: t0, frontGameReady: ready, fromPanicKey: fromKey));
    }

    [Fact]
    public void PanicOverWebPages_SecondEscapeInsideDoubleTapWindowIsAFullPanic()
    {
        var t0 = new DateTime(2026, 10, 22, 2, 0, 0, DateTimeKind.Utc);
        Assert.True(GameClaimsEscapeAsPause("Escape", true, false, false, null, t0, frontGameReady: true, fromPanicKey: true));
        Assert.False(GameClaimsEscapeAsPause("Escape", true, false, false, t0, t0.AddMilliseconds(800), frontGameReady: true, fromPanicKey: true));
    }

    [Fact]
    public void PanicOverWebPages_DefaultInstallOverrideOwnsEscapeInVideoAndRespectsNonPanicDoors()
    {
        var fresh = new AppSettings();
        Assert.True(EscapeIsThePanicKey(fresh.PanicKeyEnabled, fresh.PanicKey));
        Assert.False(AllowGracePause(fromPanicKey: true, overrideAll: OverrideEnabled(fresh)));
        Assert.True(AllowGracePause(fromPanicKey: false, overrideAll: true));
        Assert.False(EscapeDismissesVideo(true, false, false, fresh.PanicKeyEnabled, fresh.PanicKey, false));
        Assert.True(SurfaceTakesEscape(fresh.PanicKeyEnabled, fresh.PanicKey, lockCardOpen: false,
            ccpInFront: true, surfaceHasTheKeyboard: true, takenPressOnItsWay: false));
    }

    [Theory]
    [InlineData("arcademy/shell/host-escape.js", "kept-escape")]
    [InlineData("backroom/shared/host-escape.js", "kept-escape")]
    [InlineData("dtrh/race/hostEscape.js", "kept-escape")]
    [InlineData("fuzz/host-escape.js", "kept-escape")]
    [InlineData("goon/host-escape.js", "kept-escape")]
    [InlineData("intake/host-escape.js", "kept-escape")]
    [InlineData("piecebypiece/ui/host-escape.js", "pbp:escape")]
    [InlineData("prizecounter/host-escape.js", "kept-escape")]
    public void EveryWebGameHostEscape_MatchesHostFrameAndStaysInsideDoubleTapWindow(string relativeWebPath, string expectedFrame)
    {
        var page = ReadAsset(new[] { "web" }.Concat(relativeWebPath.Split('/')).ToArray());
        Assert.Contains($"export const HOST_ESCAPE = '{expectedFrame}';", page);
        var match = Regex.Match(page, @"(?:export const LOOK_BACK_MS = |at - lastReal < )(\d+)");
        Assert.True(match.Success, $"{relativeWebPath} missing look-back window");
        int lookBackMs = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.True(lookBackMs > 0 && lookBackMs < GamePauseDoubleTap.TotalMilliseconds,
            $"{relativeWebPath} LOOK_BACK_MS ({lookBackMs}) must stay inside GamePauseDoubleTap ({GamePauseDoubleTap.TotalMilliseconds})");
    }

    [Fact]
    public void WebFypDeadFeedEscape_KeepsChromeAndOptionsAboveEmptyAndCrashSheets()
    {
        var css = ReadAsset("web", "fyp", "fyp.css");
        int empty = ZIndexOf(css, "#empty");
        int crash = ZIndexOf(css, "#crash");
        int chrome = ZIndexOf(css, "#chrome");
        int options = ZIndexOf(css, "#options-scrim");
        int consent = ZIndexOf(css, "#consent-scrim");
        Assert.True(chrome > empty, $"#chrome ({chrome}) must paint above #empty ({empty})");
        Assert.True(chrome > crash, $"#chrome ({chrome}) must paint above #crash ({crash})");
        Assert.True(options > empty, $"#options-scrim ({options}) must paint above #empty ({empty})");
        Assert.True(consent > options, $"#consent-scrim ({consent}) must paint above #options-scrim ({options})");

        var html = ReadAsset("web", "fyp", "index.html");
        var js = ReadAsset("web", "fyp", "main.js");
        Assert.Contains("id=\"btn-use-library\"", html, StringComparison.Ordinal);
        Assert.Matches(@"btn-use-library'\)\.addEventListener\('click',\s*\(\)\s*=>\s*requestSourceChange\('library'\)", js);
    }

    [Fact]
    public void WebPlayer_TeardownReleasesStrictMediaKeyGuardAndCredit()
    {
        var js = ReadAsset("web", "player", "player.js");
        Assert.Contains("setMediaKeyGuard(false)", js);
        Assert.Contains("clearCredit();", js);
    }

    private static string ReadAsset(params string[] parts)
    {
        var path = Path.Combine(new[] { SourceRoots.RepoRoot, "Assets" }.Concat(parts).ToArray());
        Assert.True(File.Exists(path), "missing asset: " + path);
        return File.ReadAllText(path);
    }

    private static bool TryReadAsset(out string content, params string[] parts)
    {
        var path = Path.Combine(new[] { SourceRoots.RepoRoot, "Assets" }.Concat(parts).ToArray());
        if (!File.Exists(path))
        {
            content = string.Empty;
            return false;
        }
        content = File.ReadAllText(path);
        return true;
    }

    private static int ZIndexOf(string css, string selector)
    {
        foreach (Match rule in Regex.Matches(css, @"([^{}]+)\{([^}]*)\}"))
        {
            var selectors = rule.Groups[1].Value;
            if (!Regex.IsMatch(selectors, @"(^|[\s,>])" + Regex.Escape(selector) + @"($|[\s,{:])")) continue;
            var z = Regex.Match(rule.Groups[2].Value, @"z-index:\s*(-?\d+)");
            if (z.Success) return int.Parse(z.Groups[1].Value, CultureInfo.InvariantCulture);
        }
        Assert.Fail($"no z-index found for {selector}");
        return 0;
    }
}
