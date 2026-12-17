using System;
using System.IO;
using ConditioningControlPanel.Services.Moderation;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Row B76 (CO3): 7.4.9 kept the AI moderation counter in the local folder, 5a6f9880e4 moved it back to the
/// roaming folder the old app used, so a member's strikes and running cooldown from a 7.4.9 run were forgotten. The
/// local file is adopted once: merged, saved to the roaming file, then deleted; the stricter state wins.</summary>
public sealed class ModerationCounterAdoptTests
{
    private static string Iso(DateTime t) => t.ToUniversalTime().ToString("o");

    private static string Json(DateTime? cooldown, params DateTime[] hits) =>
        "{\"hits\":[" + string.Join(",", Array.ConvertAll(hits, h => "\"" + Iso(h) + "\"")) + "],\"cooldownEndsAt\":"
        + (cooldown is { } c ? "\"" + Iso(c) + "\"" : "null") + "}";

    private static (string Dir, string Roaming, string Local) Folder()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-modcounter-").FullName;
        Directory.CreateDirectory(Path.Combine(dir, "roaming"));
        Directory.CreateDirectory(Path.Combine(dir, "local"));
        return (dir, Path.Combine(dir, "roaming", "moderation-counter.json"), Path.Combine(dir, "local", "moderation-counter.json"));
    }

    private static ModerationCounter Seed(string roaming, string local)
    {
        var counter = new ModerationCounter(roaming);
        counter.LoadFromDisk();
        counter.AdoptOnce(local);
        return counter;
    }

    [Fact]
    public void A_cooldown_kept_in_the_local_file_carries_over_and_the_local_file_goes()
    {
        var (dir, roaming, local) = Folder();
        try
        {
            var now = DateTime.UtcNow;
            File.WriteAllText(local, Json(now.AddMinutes(3), now.AddMinutes(-2), now.AddMinutes(-3), now.AddMinutes(-4), now.AddMinutes(-5), now.AddMinutes(-6)));
            var state = Seed(roaming, local).GetState();
            Assert.True(state.CooldownActive);
            Assert.Equal(5, state.HitsInLastTenMinutes);
            Assert.False(File.Exists(local));
            // The adopted state is on disk where the next launch reads it.
            var next = new ModerationCounter(roaming);
            next.LoadFromDisk();
            Assert.True(next.GetState().CooldownActive);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Both_files_merge_and_the_later_cooldown_wins_and_a_second_adoption_adds_nothing()
    {
        var (dir, roaming, local) = Folder();
        try
        {
            var now = DateTime.UtcNow;
            var shared = now.AddMinutes(-1);
            File.WriteAllText(roaming, Json(now.AddMinutes(4), shared));
            File.WriteAllText(local, Json(now.AddMinutes(2), shared, now.AddMinutes(-2), now.AddMinutes(-30)));
            var state = Seed(roaming, local).GetState();
            Assert.Equal(2, state.HitsInLastTenMinutes);   // the shared hit once, the old one pruned
            Assert.True(state.CooldownActive);
            Assert.True(state.CooldownEndsAt > now.AddMinutes(3));

            // A delete that failed last time: the same file adopted again adds no hit.
            File.WriteAllText(local, Json(null, shared, now.AddMinutes(-2)));
            Assert.Equal(2, Seed(roaming, local).GetState().HitsInLastTenMinutes);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_local_file_that_cannot_be_read_is_left_for_the_next_launch()
    {
        var (dir, roaming, local) = Folder();
        try
        {
            var now = DateTime.UtcNow;
            File.WriteAllText(local, Json(now.AddMinutes(3), now.AddMinutes(-1)));
            ModerationCounter counter;
            using (new FileStream(local, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                counter = Seed(roaming, local);
            Assert.False(counter.GetState().CooldownActive);
            Assert.True(File.Exists(local));
            Assert.True(Seed(roaming, local).GetState().CooldownActive);
            Assert.False(File.Exists(local));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_same_file_is_never_adopted_into_itself()
    {
        var (dir, roaming, _) = Folder();
        try
        {
            var now = DateTime.UtcNow;
            File.WriteAllText(roaming, Json(null, now.AddMinutes(-1)));
            var counter = new ModerationCounter(roaming);
            counter.LoadFromDisk();
            Assert.False(counter.AdoptOnce(roaming));
            Assert.True(File.Exists(roaming));
            Assert.Equal(1, counter.GetState().HitsInLastTenMinutes);
        }
        finally { Directory.Delete(dir, true); }
    }
}
