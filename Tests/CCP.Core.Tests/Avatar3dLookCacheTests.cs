using System;
using System.IO;
using System.Linq;
using System.Text;
using ConditioningControlPanel.Services.Companion;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// Her tube clips for a look baked on the player's PC (owner pick 2026-12-10, "local bake on close") live in one
/// encrypted pack per look, the shipped pack's scheme: nothing of hers is ever on disk in the clear, a cut bake resumes
/// after the clips already in, and only the last three looks worn are kept.
/// </summary>
public sealed class Avatar3dLookCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "avatar3d-look-tests-" + Guid.NewGuid().ToString("N"));
    private static readonly string[] Clips = { "emotes/idle.webp", "emotes/giggle.webp" };

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static string Look(int n) => n.ToString("x32");

    private static byte[] Clip(string tag) => Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("RIFF....WEBPVP8X her-" + tag + " ", 500)));

    private string Bake(Avatar3dLookCache cache, int n, DateTime worn)
    {
        var w = cache.Begin(Look(n));
        foreach (var c in Clips) w.Add(c, Clip(c + n));
        w.Complete();
        cache.Touch(Look(n));
        File.SetLastWriteTimeUtc(Path.Combine(cache.FolderOf(Look(n)), Avatar3dLookCache.StampName), worn);
        return Look(n);
    }

    [Fact]
    public void ABakedLookOpensAndEveryClipComesBackExactly()
    {
        var cache = new Avatar3dLookCache(_root);
        Bake(cache, 1, DateTime.UtcNow);
        var pack = cache.OpenComplete(Look(1), Clips);
        Assert.NotNull(pack);
        foreach (var c in Clips)
            Assert.Equal(Clip(c + 1), pack!.ReadToMemory(c).ToArray());
    }

    [Fact]
    public void NothingOfHersIsOnDiskInTheClear()
    {
        var cache = new Avatar3dLookCache(_root);
        var w = cache.Begin(Look(2));
        w.Add(Clips[0], Clip("first"));   // a bake cut half way leaves only encrypted files too
        foreach (var file in Directory.GetFiles(_root, "*", SearchOption.AllDirectories))
        {
            Assert.Matches("^([0-9a-f]{20}|pack)\\.bin$", Path.GetFileName(file));
            var text = Encoding.Latin1.GetString(File.ReadAllBytes(file));
            foreach (var plain in new[] { "WEBP", "her-first", "idle.webp", "emotes/", "partial" })
                Assert.DoesNotContain(plain, text);
        }
    }

    [Fact]
    public void ACutBakeIsNotWornAndResumesAfterTheClipsAlreadyIn()
    {
        var cache = new Avatar3dLookCache(_root);
        var first = cache.Begin(Look(3));
        first.Add(Clips[0], Clip("kept"));
        Assert.Null(cache.OpenComplete(Look(3), Clips));          // partial: the tube keeps what it shows
        Assert.True(Avatar3dPack.Open(cache.FolderOf(Look(3)))!.IsPartial);

        var again = cache.Begin(Look(3));                           // the app quit, the bake starts again
        Assert.True(again.Has(Clips[0]));
        Assert.False(again.Has(Clips[1]));
        again.Add(Clips[1], Clip("new"));
        Assert.Null(cache.OpenComplete(Look(3), Clips));
        again.Complete();
        var pack = cache.OpenComplete(Look(3), Clips);
        Assert.NotNull(pack);
        Assert.Equal(Clip("kept"), pack!.ReadToMemory(Clips[0]).ToArray());
    }

    [Fact]
    public void ALookBakedBeforeAClipJoinedTheSetIsNotWorn()
    {
        var cache = new Avatar3dLookCache(_root);
        Bake(cache, 4, DateTime.UtcNow);
        Assert.Null(cache.OpenComplete(Look(4), Clips.Append("emotes/wave.webp")));
        Assert.Null(cache.OpenComplete(null, Clips));               // her start look: the shipped clips
        Assert.Null(cache.OpenComplete("../escape", Clips));
    }

    [Fact]
    public void OnlyTheLastThreeLooksWornAreKept()
    {
        var cache = new Avatar3dLookCache(_root);
        var t = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        for (int n = 1; n <= 5; n++) Bake(cache, n, t.AddMinutes(n));
        cache.Touch(Look(1));                                       // worn again just now: the newest
        var removed = cache.Evict();
        Assert.Equal(new[] { Look(2), Look(3) }.OrderBy(x => x), removed.OrderBy(x => x));
        Assert.Equal(new[] { Look(1), Look(4), Look(5) }.OrderBy(x => x), cache.Looks().OrderBy(x => x));
    }

    [Fact]
    public void TheLookSheWearsAndTheOneBakingAreNeverEvicted()
    {
        var cache = new Avatar3dLookCache(_root);
        var t = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        for (int n = 1; n <= 4; n++) Bake(cache, n, t.AddMinutes(n));
        cache.Begin(Look(9)).Add(Clips[0], Clip("baking"));        // a bake in flight
        cache.Begin(Look(8)).Add(Clips[0], Clip("stale"));         // a bake nobody wants any more
        File.WriteAllText(Path.Combine(_root, "stray.txt"), "x");
        Directory.CreateDirectory(Path.Combine(_root, "not-a-look"));

        cache.Evict(Look(1), Look(9));                              // she wears the oldest; 9 is baking

        // the worn one counts toward the three, the bake in flight does not
        Assert.Equal(new[] { Look(1), Look(3), Look(4), Look(9) }.OrderBy(x => x), cache.Looks().OrderBy(x => x));
        Assert.Empty(Directory.GetFiles(_root));
        Assert.False(Directory.Exists(Path.Combine(_root, "not-a-look")));
    }
}
