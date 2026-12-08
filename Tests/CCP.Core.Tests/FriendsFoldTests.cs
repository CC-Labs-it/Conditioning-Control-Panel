using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Dares;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.Leash;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>The Core fold rules ported from WPF Controls/Friends/FriendsFold.cs: feed preview, leash keys,
/// bubble, summary, and the trimmed save.</summary>
public class FriendsFoldTests
{
    private static readonly DateTime T0 = new(2026, 11, 22, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTimeOffset N0 = new(T0);

    private static FeedEntry Line(string key, double hoursAgo, bool read = true)
        => new(new FriendEvent(FriendEventKind.PokeReceived, "sam", "Sam", T0.AddHours(-hoursAgo), key), read);

    private static LeashPerson P(string id) => new(id, id.ToUpperInvariant(), null);

    private static HeldLeash Held(string id, Assignment? a = null)
        => new(P(id), true, default, N0, 1, null, null, Array.Empty<WeekDay>(), Array.Empty<Punishment>(), a, 0);

    [Fact]
    public void FeedPreview_keeps_two_newest_fresh_or_new_lines_after_the_clear()
    {
        var lines = new[] { Line("a", 1), Line("b", 30, read: false), Line("c", 30), Line("d", 2) };
        Assert.Equal(new[] { "a", "b" }, FriendsFold.FeedPreviewLines(lines, l => !l.Read, T0, null).Select(l => l.Event.Key));
        Assert.Equal(new[] { "a" }, FriendsFold.FeedPreviewLines(lines, l => !l.Read, T0, T0.AddHours(-1.5)).Select(l => l.Event.Key));
    }

    [Fact]
    public void LeashKeys_cover_offers_my_items_and_settled_held_tasks()
    {
        var me = new MyLeash(P("h"), default, N0, 1, null, default,
            new[] { new Punishment("p1", default, 1, null, P("h"), N0, N0) },
            new Assignment("a1", default, 1, null, "d", AssignStatus.Open, N0), 0, Array.Empty<Sticker>());
        var s = new LeashSnapshot(me,
            new[] { Held("x", new Assignment("a2", default, 1, null, "d", AssignStatus.Done, N0)), Held("y") },
            new[] { new LeashOffer(P("z"), N0, N0.AddMinutes(5)) { Id = "o1" }, new LeashOffer(P("q"), N0, N0.AddMinutes(-1)) });
        var keys = FriendsFold.LeashKeys(s, _ => throw new InvalidOperationException());
        Assert.Equal(new[] { "o:o1", "o:q@" + N0.ToUnixTimeSeconds(), "p:p1", "a:a1", "ha:a2:Done" }, keys);
        Assert.Equal(new[] { "o:o1" }, FriendsFold.LiveOfferKeys(s, N0));
        Assert.True(FriendsFold.LeashShownOpen(false, new[] { "o:o1" }, new HashSet<string>()));
        Assert.False(FriendsFold.LeashShownOpen(false, new[] { "o:o1" }, new HashSet<string> { "o:o1" }));
        Assert.Equal(0, FriendsFold.LeashUnseen(keys, null));
        Assert.Equal(4, FriendsFold.LeashUnseen(keys, new[] { "p:p1" }));
    }

    [Fact]
    public void LeashSummary_names_holder_and_first_two_held()
    {
        var s = new LeashSnapshot(null, new[] { Held("a"), Held("b"), Held("c"), Held("d") }, Array.Empty<LeashOffer>());
        Assert.Equal(new[] { ("friends_leash_holding", "A, B +2") }, FriendsFold.LeashSummary(s));
    }

    [Fact]
    public void Update_trims_remembered_ids_and_saves_even_when_save_throws()
    {
        FriendsFold.UseMemory();
        FriendsFoldState? saved = null;
        FriendsFold.Save = s => saved = s;
        FriendsFold.Update(s => s.DaresDismissed.AddRange(Enumerable.Range(0, FriendsFold.KeepMax + 5).Select(i => "d" + i)));
        Assert.Equal(FriendsFold.KeepMax, saved!.DaresDismissed.Count);
        Assert.Equal("d5", saved.DaresDismissed[0]);
        FriendsFold.Save = _ => throw new System.IO.IOException();
        FriendsFold.Update(s => s.FeedOpen = true);
        Assert.True(FriendsFold.State.FeedOpen);
        FriendsFold.UseMemory();
    }

    private static DareBet Bet(string id, DareSide me = DareSide.From, DareState state = DareState.Running,
        DateTimeOffset? at = null, DateTimeOffset? settledAt = null)
    {
        var when = at ?? N0;
        return new DareBet(id, me, new DareFriend("f", "Fen", null), DareType.Cant,
            new DareWhat(DareKind.Pics, "100"), DareDeadline.ThreeHours, when.AddHours(3), false,
            new DareStake(DareStakeKind.Sp, 50), new DareStake(DareStakeKind.Sp, 50),
            Array.Empty<DareSeal>(), state, null, 0, 0, null, null, null, when, when, settledAt, null);
    }

    [Fact]
    public void Dare_fold_rules_pick_top_row_chrono_open_and_only_settled_dismiss()
    {
        var bets = new[]
        {
            Bet("off", me: DareSide.To, state: DareState.Sent, at: N0.AddMinutes(-10)),
            Bet("run", at: N0.AddHours(-2)),
            Bet("s0", state: DareState.Passed, at: N0.AddHours(-5), settledAt: N0.AddHours(-1)),
            Bet("s1", state: DareState.Passed, at: N0.AddHours(-6), settledAt: N0.AddHours(-3)),
        };
        var snap = new DaresSnapshot(true, new DaresMe(null, true, true, 0), bets);
        var none = new HashSet<string>();
        Assert.Equal("off", FriendsFold.DareFolded(snap, none)!.Id);
        Assert.Equal(new[] { "off", "s0", "run", "s1" }, FriendsFold.DaresChrono(snap, none).Select(b => b.Id));
        Assert.Equal(new[] { "off", "run", "s1" }, FriendsFold.DaresChrono(snap, new HashSet<string> { "s0" }).Select(b => b.Id));
        Assert.False(FriendsFold.CanDismiss(bets[0]));
        Assert.False(FriendsFold.CanDismiss(bets[1]));
        Assert.True(FriendsFold.CanDismiss(bets[2]));
    }

    [Fact]
    public void SaveFile_and_LoadFile_round_trip_atomically_in_temp_dir()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ccp-friends-fold-core-" + Guid.NewGuid().ToString("N"));
        var foldFile = Path.Combine(tempDir, "friends_folds.json");
        var realProfile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ConditioningControlPanel", "friends_folds.json");
        DateTime? realBefore = File.Exists(realProfile) ? File.GetLastWriteTimeUtc(realProfile) : null;

        var saved = (FriendsFold.FilePath, FriendsFold.Load, FriendsFold.Save);
        try
        {
            FriendsFold.FilePath = () => foldFile;
            FriendsFold.Load = FriendsFold.LoadFile;
            FriendsFold.Save = FriendsFold.SaveFile;
            FriendsFold.ClearCache();

            FriendsFold.Update(s =>
            {
                s.LeashOpen = true;
                s.FeedOpen = true;
                s.DaresOpen = true;
                s.FeedClearedUtc = T0;
                s.DaresDismissed.AddRange(new[] { "b1", "b2" });
                s.LeashSeen = new List<string> { "a:1", "p:2" };
            });

            Assert.True(File.Exists(foldFile));
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));

            FriendsFold.ClearCache();
            var reloaded = FriendsFold.State;
            Assert.True(reloaded.LeashOpen);
            Assert.True(reloaded.FeedOpen);
            Assert.True(reloaded.DaresOpen);
            Assert.Equal(T0, reloaded.FeedClearedUtc);
            Assert.Equal(new[] { "b1", "b2" }, reloaded.DaresDismissed);
            Assert.Equal(new[] { "a:1", "p:2" }, reloaded.LeashSeen);

            DateTime? realAfter = File.Exists(realProfile) ? File.GetLastWriteTimeUtc(realProfile) : null;
            Assert.Equal(realBefore, realAfter);
        }
        finally
        {
            (FriendsFold.FilePath, FriendsFold.Load, FriendsFold.Save) = saved;
            FriendsFold.ClearCache();
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Concurrent_Update_calls_stay_thread_safe_and_produce_valid_file()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ccp-friends-fold-race-" + Guid.NewGuid().ToString("N"));
        var foldFile = Path.Combine(tempDir, "friends_folds.json");
        var saved = (FriendsFold.FilePath, FriendsFold.Load, FriendsFold.Save);
        try
        {
            FriendsFold.FilePath = () => foldFile;
            FriendsFold.Load = FriendsFold.LoadFile;
            FriendsFold.Save = FriendsFold.SaveFile;
            FriendsFold.ClearCache();

            var tasks = Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
            {
                for (int i = 0; i < 40; i++)
                {
                    int w = worker, idx = i;
                    FriendsFold.Update(s =>
                    {
                        s.DaresOpen = (idx & 1) == 0;
                        s.DaresDismissed.Add($"w{w}-d{idx}");
                        s.LeashSeen ??= new List<string>();
                        s.LeashSeen.Add($"w{w}-l{idx}");
                    });
                }
            })).ToArray();

            await Task.WhenAll(tasks);

            Assert.True(File.Exists(foldFile));
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));

            FriendsFold.ClearCache();
            var reloaded = FriendsFold.State;
            Assert.Equal(FriendsFold.KeepMax, reloaded.DaresDismissed.Count);
            Assert.NotNull(reloaded.LeashSeen);
            Assert.Equal(FriendsFold.KeepMax, reloaded.LeashSeen!.Count);
        }
        finally
        {
            (FriendsFold.FilePath, FriendsFold.Load, FriendsFold.Save) = saved;
            FriendsFold.ClearCache();
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
