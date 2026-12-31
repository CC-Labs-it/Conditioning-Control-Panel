using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ConditioningControlPanel.Services.Tc;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;
using static ConditioningControlPanel.Services.Tc.TcLegacySave;

namespace CCP.Core.Tests;

/// <summary>The pure half of the 7.4.7 T&amp;C save import (handoff-1216/safety-749/SAVE-IMPORT-PLAN.md). The seed
/// script is run in node against a stand-in localStorage, so what the page will do is proven, not read.</summary>
public class TcLegacySaveTests
{
    private const string Origin = "http://127.0.0.1:5173";
    private static string Save(double runs = 0, string extra = "") => "{\"v\":2,\"run\":null,\"life\":{\"runs\":" + runs.ToString(System.Globalization.CultureInfo.InvariantCulture) + extra + "},\"extras\":{}}";

    private static Dictionary<string, string?> Map(params (string k, string? v)[] pairs) => pairs.ToDictionary(p => p.k, p => p.v);

    // ----- Filter: the page's own acceptance rule (sim/save.js parse) -----

    [Fact]
    public void Filter_keeps_every_tc_key_family_and_nothing_else()
    {
        var kept = Filter(Map((SaveKey, Save()), ("fuzz.tips.v1", "[1]"), ("fuzz.save.v2.once.ll_end.planterDetour", "1"),
            ("expo.camera.v1", "{}"), ("tc.meta-count.v1.a", "3"), ("pbp-solo-current-v1", "x"), ("FUZZ.upper", "x"),
            ("ccp.other", "x"), ("glassroad.ghost.v1.a", "x")))!;
        Assert.Equal(new[] { "expo.camera.v1", "fuzz.save.v2", "fuzz.save.v2.once.ll_end.planterDetour", "fuzz.tips.v1", "tc.meta-count.v1.a" },
            kept.Keys.OrderBy(k => k, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{\"v\":1,\"life\":{}}")]            // the old ladder save reads as no save
    [InlineData("{\"v\":\"2\"}")]                    // v === 2 is strict
    [InlineData("[{\"v\":2}]")]
    [InlineData("2")]
    [InlineData("null")]
    [InlineData("{\"v\":2,}")]                       // JSON.parse refuses a trailing comma
    [InlineData("{/*c*/\"v\":2}")]                   // and comments
    [InlineData("{'v':2}")]
    [InlineData("\uFEFF{\"v\":2}")]                  // and a byte order mark
    [InlineData("{\"v\":2,\"v\":1}")]                // a duplicate key counts its last value, as JSON.parse
    [InlineData("{\"v\":2")]
    public void A_save_the_page_would_refuse_imports_nothing(string? save)
    {
        Assert.False(AcceptsSave(save));
        Assert.Null(Filter(Map((SaveKey, save), ("fuzz.tips.v1", "[1]"))));
    }

    [Theory]
    [InlineData("{\"v\":2}")]
    [InlineData("{\"v\":2.0}")]
    [InlineData("{\"v\":20e-1}")]
    [InlineData("{\"v\":1,\"v\":2}")]
    [InlineData(" {\"v\":2} ")]
    public void A_save_the_page_would_load_is_accepted(string save) => Assert.True(AcceptsSave(save));

    [Fact]
    public void The_size_cap_is_the_pages_own_400000_characters()
    {
        var head = "{\"v\":2,\"pad\":\"";
        var exact = head + new string('a', MaxSaveChars - head.Length - 2) + "\"}";
        Assert.Equal(MaxSaveChars, exact.Length);
        Assert.True(AcceptsSave(exact));
        var over = head + new string('a', MaxSaveChars - head.Length - 1) + "\"}";
        Assert.False(AcceptsSave(over));
        Assert.Null(Filter(Map((SaveKey, over))));
    }

    [Fact]
    public void No_save_key_means_nothing_to_import_even_with_other_keys()
    {
        Assert.Null(Filter(Map(("fuzz.tips.v1", "[1]"), ("tc.meta-count.v1.a", "3"))));
        Assert.Null(Filter(null));
    }

    [Fact]
    public void The_marker_and_the_seeds_own_keys_never_come_across()
    {
        var kept = Filter(Map((SaveKey, Save()), (MarkerKey, "seeded"), (ParkKey, "x"), (BackupKey, "y"), (ReplacedKey, "z")))!;
        Assert.Equal(new[] { SaveKey }, kept.Keys);   // ccp.import.747 has no tc prefix; the save neighbours are dropped
    }

    [Fact]
    public void Oversized_side_keys_stay_behind_and_the_save_still_comes()
    {
        var big = new string('x', MaxValueChars + 1);
        var kept = Filter(Map((SaveKey, Save()), ("tc.big", big), ("tc.small", "1")))!;
        Assert.Equal(new[] { SaveKey, "tc.small" }, kept.Keys.OrderBy(k => k, StringComparer.Ordinal));
    }

    [Fact]
    public void FilterJson_reads_the_import_pages_answer_and_refuses_anything_else()
    {
        var json = JsonConvert.SerializeObject(new Dictionary<string, object> { [SaveKey] = Save(1), ["fuzz.tips.v1"] = "[1]", ["tc.n"] = 3 });
        var kept = FilterJson(json)!;
        Assert.Equal(new[] { SaveKey, "fuzz.tips.v1" }, kept.Keys.OrderBy(k => k, StringComparer.Ordinal));   // a non-string value is dropped
        Assert.Null(FilterJson("[]"));
        Assert.Null(FilterJson("not json"));
        Assert.Null(FilterJson(null));
    }

    [Fact]
    public void The_host_file_round_trips_through_the_filter()
    {
        var kept = Filter(Map((SaveKey, Save(2)), ("fuzz.tips.v1", "a\u2028b\"c"), ("tc.x", "\ud83d\ude00")))!;
        var back = FromHostJson(ToHostJson(kept))!;
        Assert.Equal(kept.OrderBy(p => p.Key), back.OrderBy(p => p.Key));
    }

    // ----- progress and the both-saves rule -----

    [Theory]
    [InlineData("{\"v\":2,\"life\":{\"runs\":1}}", 1, 0)]
    [InlineData("{\"v\":2,\"life\":{\"runs\":7.9}}", 7, 0)]
    [InlineData("{\"v\":2,\"life\":{\"runs\":0.9}}", 0, 0)]                // parseLife floors it
    [InlineData("{\"v\":2,\"life\":{\"runs\":\"5\"},\"run\":{\"clock\":\"9\"}}", 0, 0)]   // num() takes numbers only
    [InlineData("{\"v\":2,\"life\":{\"runs\":-4},\"run\":{\"clock\":-9}}", 0, 0)]
    [InlineData("{\"v\":2,\"life\":{\"runs\":1e400},\"run\":{\"clock\":-1e400}}", 0, 0)]  // JSON.parse gives Infinity, num() 0
    [InlineData("{\"v\":2,\"life\":{\"runs\":1e300},\"run\":{\"clock\":1e300}}", 9007199254740991, 9007199254740991)]   // clamped
    [InlineData("{\"v\":2,\"life\":[1],\"run\":[5]}", 0, 0)]
    [InlineData("{\"v\":2,\"run\":{\"clock\":1234.5}}", 0, 1234.5)]       // played ms in the current run, not floored
    [InlineData("{\"v\":2,\"run\":null,\"life\":{\"runs\":2}}", 2, 0)]    // between runs
    [InlineData("{\"v\":2}", 0, 0)]
    [InlineData("{\"v\":1,\"life\":{\"runs\":3},\"run\":{\"clock\":5}}", 0, 0)]   // a refused save has no progress
    [InlineData("garbage", 0, 0)]
    [InlineData("{\"v\":2,\"life\":{\"runs\":3},\"life\":{},\"run\":{\"clock\":5},\"run\":null}", 0, 0)]   // the last key wins
    public void Progress_reads_runs_and_clock_as_the_page_does(string save, double runs, double clock)
        => Assert.Equal(new SaveProgress(runs, clock), Progress(save));

    [Fact]
    public void Decide_seeds_an_empty_origin_and_parks_by_default()
    {
        var old = Filter(Map((SaveKey, Save(3))))!;
        Assert.Equal(Verdict.Seed, Decide(old, null));
        Assert.Equal(Verdict.Park, Decide(old, Save(0)));   // the owner's open call: the safe rule is the default
        Assert.Equal(BothSaves.Park, BothSavesRule);
        Assert.Equal(Verdict.Nothing, Decide(null, null));
        Assert.Equal(Verdict.Nothing, Decide(new Dictionary<string, string> { [SaveKey] = "{\"v\":1}" }, null));
    }

    private static string At(string runs, string clock)
        => "{\"v\":2,\"run\":" + (clock == "null" ? "null" : "{\"clock\":" + clock + "}") + ",\"life\":{\"runs\":" + runs + "},\"extras\":{}}";

    /// <summary>A 7.4.9 save the page would refuse for its size alone: a good v2 save padded past 400,000 characters.</summary>
    private static readonly string Oversized = "{\"v\":2,\"run\":{\"clock\":1},\"life\":{\"runs\":0},\"pad\":\"" + new string('a', MaxSaveChars) + "\"}";

    /// <summary>Old save (runs, clock) against the 7.4.9 save (runs, clock, or a whole raw text): the verdict under
    /// PreferFurther. Park is always Park. "null" as a clock is a save between runs.</summary>
    [Theory]
    [InlineData("0", "5000", "0", "1000", null, true)]      // equal runs, longer old clock
    [InlineData("0", "1000", "0", "5000", null, false)]     // equal runs, longer new clock
    [InlineData("0", "null", "0", "10", null, false)]       // old between runs, new run with a clock
    [InlineData("2", "10", "1", "99999999", null, true)]    // more finished runs beats a longer current run
    [InlineData("1", "99999999", "2", "0", null, false)]    // and fewer loses to it
    [InlineData("1", "100", "1", "100", null, false)]       // equal progress keeps the 7.4.9 save
    [InlineData("0", "null", "0", "null", null, false)]     // no progress on either side
    [InlineData("0", "10", null, null, "garbage", true)]    // a 7.4.9 save the page would refuse is no progress
    [InlineData("0", "10", null, null, "{\"v\":1,\"life\":{\"runs\":9}}", true)]
    [InlineData("0", "10", null, null, "OVERSIZED", true)]
    [InlineData("0", "10", null, null, "", true)]
    [InlineData("0", "null", null, null, "garbage", false)] // an old save with no progress never replaces anything
    [InlineData("0", "0", null, null, "garbage", false)]
    [InlineData("0.9", "-5", null, null, "garbage", false)] // floored and clamped to nothing
    [InlineData("0", "1e400", "0", "1", null, false)]       // Infinity reads as 0
    [InlineData("0", "5", "0", "1e400", null, true)]
    [InlineData("0", "-5", "0", "0", null, false)]          // negative reads as 0: equal
    [InlineData("0", "1", "-3", "0", null, true)]
    [InlineData("\"5\"", "1", "1", "0", null, false)]        // a string count reads as 0
    [InlineData("0", "1", null, null, "{\"v\":2,\"run\":[5],\"life\":{}}", true)]
    [InlineData("0", "1", null, null, "{\"v\":2,\"run\":{\"clock\":99999},\"run\":null}", true)]   // last key wins
    [InlineData("1e300", "0", "9007199254740991", "1", null, false)]   // both clamp to 2^53-1 runs
    public void PreferFurther_compares_runs_then_clock_and_the_page_agrees_with_Decide(
        string oldRuns, string oldClock, string? newRuns, string? newClock, string? newRaw, bool replace)
    {
        var oldSave = At(oldRuns, oldClock);
        var mine = newRaw == "OVERSIZED" ? Oversized : newRaw ?? At(newRuns!, newClock!);
        var old = Filter(Map((SaveKey, oldSave), ("fuzz.tips.v1", "[1]")))!;
        Assert.NotNull(old);

        Assert.Equal(replace ? Verdict.Replace : Verdict.Park, Decide(old, mine, BothSaves.PreferFurther));
        Assert.Equal(Verdict.Park, Decide(old, mine, BothSaves.Park));
        Assert.Equal(Verdict.Park, Decide(old, mine));

        foreach (var rule in new[] { BothSaves.PreferFurther, BothSaves.Park })
        {
            var verdict = Decide(old, mine, rule);
            var after = RunSeed(SeedScript(old, Origin, rule), new() { [SaveKey] = mine });
            if (verdict == Verdict.Replace)
            {
                Assert.Equal(oldSave, after[SaveKey]);
                Assert.Equal(mine, after[ReplacedKey]);   // the 7.4.9 save is backed up first
                Assert.Equal("[1]", after["fuzz.tips.v1"]);
                Assert.Equal(MarkReplaced, after[MarkerKey]);
            }
            else
            {
                Assert.Equal(Verdict.Park, verdict);
                Assert.Equal(mine, after[SaveKey]);
                Assert.Equal(oldSave, after[ParkKey]);
                Assert.False(after.ContainsKey(BackupKey));
                Assert.False(after.ContainsKey("fuzz.tips.v1"));
                Assert.Equal(MarkParked, after[MarkerKey]);
            }
        }
    }

    [Fact]
    public void PreferFurther_replaces_only_a_save_that_got_less_far()
    {
        var further = Filter(Map((SaveKey, Save(3))))!;
        var fresh = Filter(Map((SaveKey, Save(0))))!;
        Assert.Equal(Verdict.Replace, Decide(further, Save(0), BothSaves.PreferFurther));
        Assert.Equal(Verdict.Replace, Decide(further, Save(2), BothSaves.PreferFurther));
        Assert.Equal(Verdict.Replace, Decide(further, "garbage", BothSaves.PreferFurther));   // the page reads that as no save
        Assert.Equal(Verdict.Park, Decide(further, Save(3), BothSaves.PreferFurther));
        Assert.Equal(Verdict.Park, Decide(further, Save(4), BothSaves.PreferFurther));
        Assert.Equal(Verdict.Park, Decide(fresh, Save(0), BothSaves.PreferFurther));
        Assert.Equal(Verdict.Seed, Decide(fresh, null, BothSaves.PreferFurther));
    }

    // ----- the seed script, run in node -----

    [Fact]
    public void Seed_writes_every_key_into_an_empty_origin_and_marks_it()
    {
        var old = Filter(Map((SaveKey, Save(2)), ("fuzz.tips.v1", "[1]"), ("expo.camera.v1", "{}")))!;
        var after = RunSeed(SeedScript(old, Origin), new());
        Assert.Equal(old[SaveKey], after[SaveKey]);
        Assert.Equal("[1]", after["fuzz.tips.v1"]);
        Assert.Equal("{}", after["expo.camera.v1"]);
        Assert.Equal(MarkSeeded, after[MarkerKey]);
        Assert.Equal(Verdict.Seed, Decide(old, null));
    }

    [Fact]
    public void Seed_never_overwrites_a_key_the_new_origin_already_has()
    {
        var old = Filter(Map((SaveKey, Save(2)), ("fuzz.tips.v1", "[1]")))!;
        var after = RunSeed(SeedScript(old, Origin), new() { ["fuzz.tips.v1"] = "[9]" });
        Assert.Equal("[9]", after["fuzz.tips.v1"]);
        Assert.Equal(old[SaveKey], after[SaveKey]);
    }

    [Fact]
    public void Park_keeps_the_new_save_and_writes_the_old_one_beside_it_only()
    {
        var old = Filter(Map((SaveKey, Save(5)), ("fuzz.tips.v1", "[1]")))!;
        var mine = Save(0);
        var after = RunSeed(SeedScript(old, Origin), new() { [SaveKey] = mine });
        Assert.Equal(mine, after[SaveKey]);
        Assert.Equal(old[SaveKey], after[ParkKey]);
        Assert.False(after.ContainsKey("fuzz.tips.v1"));   // the old side keys belong to the old save
        Assert.False(after.ContainsKey(BackupKey));
        Assert.Equal(MarkParked, after[MarkerKey]);
        Assert.Equal(Verdict.Park, Decide(old, mine));
    }

    [Fact]
    public void PreferFurther_in_the_page_backs_up_the_new_save_and_matches_Decide()
    {
        var old = Filter(Map((SaveKey, Save(4)), ("fuzz.tips.v1", "[1]")))!;
        var mine = Save(0);
        var after = RunSeed(SeedScript(old, Origin, BothSaves.PreferFurther), new() { [SaveKey] = mine });
        Assert.Equal(old[SaveKey], after[SaveKey]);
        Assert.Equal(mine, after[ReplacedKey]);
        Assert.Equal("[1]", after["fuzz.tips.v1"]);
        Assert.Equal(MarkReplaced, after[MarkerKey]);
        Assert.Equal(Verdict.Replace, Decide(old, mine, BothSaves.PreferFurther));

        Assert.False(after.ContainsKey(BackupKey));
        var existing = RunSeed(SeedScript(old, Origin, BothSaves.PreferFurther),
            new() { [SaveKey] = mine, [ReplacedKey] = "original", [BackupKey] = "game" });
        Assert.Equal("original", existing[ReplacedKey]);
        Assert.Equal("game", existing[BackupKey]);

        var played = Save(5);
        var kept = RunSeed(SeedScript(old, Origin, BothSaves.PreferFurther), new() { [SaveKey] = played });
        Assert.Equal(played, kept[SaveKey]);
        Assert.Equal(MarkParked, kept[MarkerKey]);
        Assert.Equal(Verdict.Park, Decide(old, played, BothSaves.PreferFurther));
    }

    [Fact]
    public void The_probe_only_confirms_a_marker_seen_on_a_later_document()
    {
        var old = Filter(Map((SaveKey, Save(2))))!;
        var script = SeedScript(old, Origin) + "m.set('probe'," + MarkerProbeScript + ");";
        var first = RunSeed(script, new());
        Assert.Equal("", first["probe"]);
        var second = RunSeed(script, first);
        Assert.Equal(MarkSeeded, second["probe"]);
    }

    [Fact]
    public void The_marker_stops_a_second_seed_so_Forget_everything_stays_forgotten()
    {
        var old = Filter(Map((SaveKey, Save(2))))!;
        var script = SeedScript(old, Origin);
        // The page's Forget everything removes only fuzz.save.v2 (main.js forget), then reloads: the script runs again.
        var after = RunSeed(script, new(), forgetThenReload: true);
        Assert.False(after.ContainsKey(SaveKey));
        Assert.Equal(MarkSeeded, after[MarkerKey]);
    }

    [Fact]
    public void The_seed_does_nothing_on_another_origin_or_in_a_frame()
    {
        var old = Filter(Map((SaveKey, Save(2))))!;
        Assert.Empty(RunSeed(SeedScript(old, Origin), new(), origin: "http://127.0.0.1:5174"));
        Assert.Empty(RunSeed(SeedScript(old, Origin), new(), origin: "https://ccp.game"));
        Assert.Empty(RunSeed(SeedScript(old, Origin), new(), inFrame: true));
    }

    [Fact]
    public void A_storage_that_throws_never_breaks_the_page()
    {
        var old = Filter(Map((SaveKey, Save(2))))!;
        var after = RunSeed(SeedScript(old, Origin), new(), quota: true);   // node exits 0: every error is caught
        Assert.False(after.ContainsKey(MarkerKey));
    }

    [Fact]
    public void Hostile_values_survive_byte_for_byte_and_cannot_end_the_script()
    {
        // The save text itself carries a raw closing script tag and raw U+2028/U+2029 (JSON.stringify leaves them raw);
        // the side keys also carry lone surrogates, which a JavaScript string may hold.
        var text = "</script><script>alert(1)</script>\"'`${x}\\\u2028\u2029\0\r\n\t\ud83d\ude00</SCRIPT><!--";
        var hostile = text + "\ud800!\udfff";
        var save = "{\"v\":2,\"life\":{\"runs\":1},\"x\":" + JsonConvert.ToString(text) + "}";
        Assert.Contains("</script>", save);
        Assert.True(AcceptsSave(save));
        var old = Filter(Map((SaveKey, save), ("tc.h", hostile), ("tc." + hostile, "k")))!;
        var script = SeedScript(old, Origin);
        Assert.All(script, ch => Assert.InRange(ch, (char)0x20, (char)0x7E));   // pure printable ASCII
        Assert.DoesNotContain("</", script);
        Assert.DoesNotContain("<!--", script);
        var lit = JsString(hostile);
        Assert.Equal('"', lit[0]);
        Assert.Equal('"', lit[^1]);
        // Inside the quotes every backslash starts an escape (\\, \" or \uXXXX), so no quote can end the literal early.
        var inner = Regex.Replace(lit[1..^1], "\\\\(\\\\|\"|u[0-9a-f]{4})", "");
        Assert.DoesNotContain('"', inner);
        Assert.DoesNotContain('\\', inner);
        Assert.Single(Regex.Matches(script, Regex.Escape(JsString(save))));   // the save is carried once
        var after = RunSeed(script, new());
        Assert.Equal(save, after[SaveKey]);
        Assert.Equal(hostile, after["tc.h"]);
        Assert.Equal("k", after["tc." + hostile]);
    }

    [Theory]
    [InlineData("\"seeded\"", "seeded")]
    [InlineData("\"parked\"", "parked")]
    [InlineData("replaced", "replaced")]   // an adapter that hands back the bare text
    [InlineData("\"\"", null)]
    [InlineData("null", null)]
    [InlineData(null, null)]
    [InlineData("\"kept\"", null)]
    [InlineData("\"seeded", null)]
    public void ReadMarker_takes_only_a_mark_the_seed_writes(string? answer, string? mark) => Assert.Equal(mark, ReadMarker(answer));

    [Fact]
    public void The_marker_probe_reads_the_key_the_seed_sets()
    {
        Assert.Contains("\"" + MarkerKey + "\"", MarkerProbeScript);
        Assert.Contains("catch", MarkerProbeScript);
    }

    // ----- state file, old folder, copy first -----

    [Fact]
    public void The_state_file_reads_three_tries_then_none()
    {
        Assert.Equal(new State(Stage.Pending, 0), ParseState(null));
        Assert.Equal(new State(Stage.Pending, 0), ParseState(""));   // a 0-byte file from a full disk is a first try
        Assert.Equal(new State(Stage.None, 0), ParseState("garbage"));
        var s = ParseState(null);
        s = AfterFailure(s); Assert.Equal("pending 1", FormatState(s));
        s = AfterFailure(ParseState(FormatState(s))); Assert.Equal("pending 2", FormatState(s));
        s = AfterFailure(ParseState(FormatState(s))); Assert.Equal("none", FormatState(s));
        Assert.Equal(new State(Stage.None, 0), ParseState("pending 3"));
        foreach (var st in new[] { Stage.Read, Stage.Done, Stage.None })
            Assert.Equal(st, ParseState(FormatState(new State(st, 0))).Stage);
    }

    [Fact]
    public void Read_and_seed_follow_the_state_and_the_host_file()
    {
        Assert.True(ShouldRead(new State(Stage.Pending, 2), false));
        Assert.True(ShouldRead(new State(Stage.Read, 0), false));   // a read whose host file went missing reads again
        Assert.False(ShouldRead(new State(Stage.Read, 0), true));
        Assert.False(ShouldRead(new State(Stage.Done, 0), false));
        Assert.False(ShouldRead(new State(Stage.None, 0), false));
        Assert.True(ShouldSeed(new State(Stage.Read, 0), true));
        Assert.False(ShouldSeed(new State(Stage.Done, 0), true));
        Assert.False(ShouldSeed(new State(Stage.None, 0), true));
        Assert.False(ShouldSeed(new State(Stage.Read, 0), false));
    }

    [Fact]
    public void A_sandbox_reads_the_old_profile_inside_the_sandbox_only()
    {
        var sandbox = Path.Combine(Path.GetTempPath(), "sbx");
        var wpf = Path.Combine(Path.GetTempPath(), "wpf");
        Assert.Equal(Path.Combine(sandbox, "browser_data_tc", "EBWebView", "Default", "Local Storage"), OldStorageFolder(sandbox, wpf, sandboxed: true));
        Assert.Equal(Path.Combine(wpf, "browser_data_tc", "EBWebView", "Default", "Local Storage"), OldStorageFolder(sandbox, wpf, sandboxed: false));
    }

    [Fact]
    public void CopyStorage_skips_LOCK_and_leaves_the_old_folder_exactly_as_it_was()
    {
        var root = Path.Combine(Path.GetTempPath(), "ccp-tcimport-" + Guid.NewGuid().ToString("N"));
        try
        {
            var src = Path.Combine(root, "old", "Local Storage");
            var db = Path.Combine(src, "leveldb");
            Directory.CreateDirectory(db);
            File.WriteAllText(Path.Combine(db, "LOCK"), "");
            File.WriteAllText(Path.Combine(db, "CURRENT"), "MANIFEST-000001\n");
            File.WriteAllBytes(Path.Combine(db, "000003.log"), Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray());
            File.WriteAllText(Path.Combine(db, "MANIFEST-000001"), "m");
            var before = Snapshot(src);
            var dst = Path.Combine(root, "copy", "Local Storage");
            long bytes;
            // A browser still holding a file open for writing (shared) does not stop the copy.
            using (new FileStream(Path.Combine(db, "000003.log"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                bytes = CopyStorage(src, dst);
            Assert.Equal(5000 + "MANIFEST-000001\n".Length + 1, bytes);
            Assert.False(File.Exists(Path.Combine(dst, "leveldb", "LOCK")));
            Assert.Equal(File.ReadAllBytes(Path.Combine(db, "000003.log")), File.ReadAllBytes(Path.Combine(dst, "leveldb", "000003.log")));
            Assert.Equal(before, Snapshot(src));   // same files, same bytes, same write times
            Directory.Delete(Path.Combine(root, "copy"), true);   // the copy holds no handle open afterwards
            Assert.Equal(-1, CopyStorage(src, Path.Combine(root, "small"), maxBytes: 10));
            Assert.False(Directory.Exists(Path.Combine(root, "small")));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void CopyStorage_never_opens_the_old_files_for_writing()
    {
        var root = Path.Combine(Path.GetTempPath(), "ccp-tcimport-" + Guid.NewGuid().ToString("N"));
        try
        {
            var src = Path.Combine(root, "old");
            Directory.CreateDirectory(src);
            var f = Path.Combine(src, "000003.log");
            File.WriteAllText(f, "save");
            File.SetAttributes(f, FileAttributes.ReadOnly);   // a write open would throw
            var before = Snapshot(src);
            Assert.Equal(4, CopyStorage(src, Path.Combine(root, "copy")));
            Assert.Equal(before, Snapshot(src));
            File.SetAttributes(f, FileAttributes.Normal);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    private readonly record struct Entry(string Hash, DateTime Time);

    private static Dictionary<string, Entry> Snapshot(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(dir, f), f => new Entry(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))), File.GetLastWriteTimeUtc(f)));

    /// <summary>Runs <paramref name="script"/> in node with a stand-in window, location and localStorage, then returns the
    /// storage. Skips when node is not on PATH (as CCP.Avalonia.Tests PageContract).</summary>
    private static Dictionary<string, string> RunSeed(string script, Dictionary<string, string> storage, string origin = Origin,
        bool inFrame = false, bool quota = false, bool forgetThenReload = false)
    {
        var program = new StringBuilder()
            .Append("const m=new Map(Object.entries(").Append(JsonConvert.SerializeObject(storage)).Append("));")
            .Append("globalThis.window=globalThis;window.top=").Append(inFrame ? "{}" : "window").Append(";")
            .Append("globalThis.location={origin:").Append(JsonConvert.ToString(origin)).Append("};")
            .Append("window.localStorage={getItem:k=>m.has(k)?m.get(k):null,setItem:(k,v)=>{")
            .Append(quota ? "throw new Error('QuotaExceededError');" : "m.set(k,String(v));").Append("},removeItem:k=>m.delete(k)};")
            .Append("const run=()=>{").Append(script).Append("};run();")
            .Append(forgetThenReload ? "m.delete('fuzz.save.v2');run();" : "")
            // UTF-16 code units, not JSON strings: Newtonsoft reads a lone surrogate escape as U+FFFD.
            .Append("const u=t=>Array.from({length:t.length},(_,i)=>t.charCodeAt(i));")
            .Append("process.stdout.write(JSON.stringify([...m].map(([k,v])=>[u(k),u(v)])));")
            .ToString();
        var utf8 = new UTF8Encoding(false);
        var psi = new ProcessStartInfo("node") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8, UseShellExecute = false };
        psi.ArgumentList.Add("-");
        Process p;
        try { p = Process.Start(psi)!; }
        catch (Win32Exception) { Assert.Skip("node is not on PATH: the seed script checks need it"); throw; }
        using (p)
        {
            p.StandardInput.Write(program); p.StandardInput.Close();
            var err = p.StandardError.ReadToEndAsync(); var output = p.StandardOutput.ReadToEnd();
            Assert.True(p.WaitForExit(30_000), "node timed out");
            Assert.True(p.ExitCode == 0, "node failed: " + err.Result);
            static string Text(JToken codes) => new(codes.Select(c => (char)(int)c).ToArray());
            return JArray.Parse(output).ToDictionary(pair => Text(pair[0]!), pair => Text(pair[1]!));
        }
    }
}
