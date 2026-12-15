using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using ConditioningControlPanel.Services.Companion;
using Newtonsoft.Json.Linq;
using SkiaSharp;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// The look bake without its web view: it renders only the clips of her shipped set the page makes alike (name, size,
/// fps, length), resumes after the clips already in, and writes each finished clip into the look's encrypted pack
/// under the shipped path, so the tube's timing JSON stays true for every baked clip.
/// </summary>
public sealed class Avatar3dLookBakeJobTests : IDisposable
{
    private const int W = Avatar3dLookBakeJob.Width, H = Avatar3dLookBakeJob.Height;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "avatar3d-bake-tests-" + Guid.NewGuid().ToString("N"));
    private static readonly string Look = new string('a', 32);

    // giggle: 3 frames = 200 ms at 15 fps; idle: 2 frames = 133 ms
    private static readonly IReadOnlyDictionary<string, int> Shipped = new Dictionary<string, int> { ["giggle"] = 200, ["idle"] = 133, ["joy"] = 999 };

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static JObject Baking(params (string Name, int Frames)[] clips) => new()
    {
        ["type"] = "baking", ["w"] = W, ["h"] = H, ["fps"] = 15,
        ["clips"] = new JArray(clips.Select(c => new JObject { ["name"] = c.Name, ["frames"] = c.Frames })),
    };

    [Fact]
    public void WhereSheStandsGoesIntoTheLooksPack()
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "stand-" + Guid.NewGuid());
        try
        {
            var cache = new Avatar3dLookCache(root);
            var hash = new string('a', Avatar3dLookHash.Length);
            var job = new Avatar3dLookBakeJob(cache.Begin(hash), new System.Collections.Generic.Dictionary<string, int>());
            var baking = Baking();
            baking["stand"] = JObject.Parse("{k:1.05,d:41.5}");
            job.Start(baking);
            job.Complete();
            var pack = cache.OpenComplete(hash, Array.Empty<string>())!;
            using var r = new System.IO.StreamReader(pack.ReadToMemory(Avatar3dLookBakeJob.StandFile));
            Assert.Equal(new TubePoke.Stand(1.05, 41.5), TubePoke.Stand.Read(JObject.Parse(r.ReadToEnd())));
        }
        finally { try { System.IO.Directory.Delete(root, true); } catch { } }
    }

    private static JObject FrameMsg(string clip, int i, bool deflate = true)
    {
        var rgba = new byte[W * H * 4];
        for (int y = 200; y < 300; y++)
            for (int x = 100 + i * 10; x < 160 + i * 10; x++)
            {
                int o = (y * W + x) * 4;
                rgba[o] = 220; rgba[o + 1] = 90; rgba[o + 2] = 140; rgba[o + 3] = 255;
            }
        byte[] data = rgba;
        if (deflate)
        {
            using var ms = new MemoryStream();
            using (var z = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true)) z.Write(rgba);
            data = ms.ToArray();
        }
        return new JObject { ["type"] = "frame", ["clip"] = clip, ["i"] = i, ["w"] = W, ["h"] = H, ["enc"] = deflate ? "deflate" : "raw", ["data"] = Convert.ToBase64String(data) };
    }

    private static void RunAll(Avatar3dLookBakeJob job)
    {
        while (job.Next is { } n) Assert.True(job.AddFrame(FrameMsg(n.Clip, n.Frame, deflate: n.Frame % 2 == 0)));
    }

    /// <summary>Her turntable (lane TUBE, avwear-1215): 72 frames at 15 fps is 4800 ms. A shipped set that carries it bakes
    /// it for every look; a pack built before the clip leaves it out, so that look simply does not turn.</summary>
    [Fact]
    public void TheTurntableBakesOnlyWhenTheShippedSetCarriesIt()
    {
        Assert.Equal(4800, Avatar3dClipWriter.FrameDurations(72, 15).Sum());
        var cache = new Avatar3dLookCache(_root);
        var with = new Avatar3dLookBakeJob(cache.Begin(Look), new Dictionary<string, int>(Shipped) { ["turn"] = 4800 });
        with.Start(Baking(("idle", 2), ("turn", 72)));
        Assert.Equal(new[] { "idle", "turn" }, with.Clips.Select(c => c.Name));
        var without = new Avatar3dLookBakeJob(cache.Begin(new string('b', 32)), Shipped);
        without.Start(Baking(("idle", 2), ("turn", 72)));
        Assert.Equal(new[] { "idle" }, without.Clips.Select(c => c.Name));
        Assert.Equal(new[] { "turn" }, without.Skipped);
    }

    [Fact]
    public void OnlyShippedClipsOfTheSameLengthAreBaked()
    {
        var cache = new Avatar3dLookCache(_root);
        var job = new Avatar3dLookBakeJob(cache.Begin(Look), Shipped);
        job.Start(Baking(("idle", 2), ("giggle", 3), ("joy", 4), ("dazed", 5)));   // joy: another length; dazed: not shipped
        Assert.Equal(new[] { "idle", "giggle" }, job.Clips.Select(c => c.Name));
        Assert.Equal(new[] { "joy", "dazed" }, job.Skipped);
        Assert.Equal(5, job.FramesTotal);
        Assert.Equal(("idle", 0), job.Next);

        RunAll(job);
        Assert.True(job.Done);
        Assert.Equal(1, job.Progress);
        job.Complete();

        var pack = cache.OpenComplete(Look, Array.Empty<string>())!;
        Assert.Equal(new[] { "emotes/giggle.webp", "emotes/idle.webp" }, pack.Paths.OrderBy(p => p));
        using var codec = SKCodec.Create(pack.ReadToMemory("emotes/giggle.webp"));
        Assert.Equal(3, codec.FrameCount);
        Assert.Equal(200, codec.FrameInfo.Sum(f => f.Duration));   // the shipped clip's length, so clip_timing.json holds
    }

    [Fact]
    public void AFrameOutOfOrderIsDroppedAndBadBytesAreRefused()
    {
        var job = new Avatar3dLookBakeJob(new Avatar3dLookCache(_root).Begin(Look), Shipped);
        job.Start(Baking(("idle", 2)));
        Assert.False(job.AddFrame(FrameMsg("idle", 1)));
        Assert.False(job.AddFrame(FrameMsg("giggle", 0)));
        var bad = FrameMsg("idle", 0);
        bad["data"] = Convert.ToBase64String(new byte[] { 1, 2, 3 });
        bad["enc"] = "raw";
        Assert.Throws<InvalidDataException>(() => job.AddFrame(bad));
        Assert.Equal(0, job.FramesDone);
    }

    [Fact]
    public void ACutBakeResumesAfterTheClipsAlreadyIn()
    {
        var cache = new Avatar3dLookCache(_root);
        var first = new Avatar3dLookBakeJob(cache.Begin(Look), Shipped);
        first.Start(Baking(("idle", 2), ("giggle", 3)));
        Assert.True(first.AddFrame(FrameMsg("idle", 0)));
        Assert.True(first.AddFrame(FrameMsg("idle", 1)));      // idle is in
        Assert.True(first.AddFrame(FrameMsg("giggle", 0)));    // then the app quits

        var again = new Avatar3dLookBakeJob(cache.Begin(Look), Shipped);
        again.Start(Baking(("idle", 2), ("giggle", 3)));
        Assert.Equal(new[] { "giggle" }, again.Clips.Select(c => c.Name));
        Assert.Contains("idle", again.Skipped);
        // The ring shows the whole look: idle's 2 frames are in, giggle's 3 are left (preview bug 34).
        Assert.Equal(2, again.FramesAlreadyIn);
        Assert.Equal(3, again.FramesTotal);
        Assert.Equal(2 / 5.0, again.Progress, 6);
        Assert.True(again.AddFrame(FrameMsg("giggle", 0)));
        Assert.Equal(3 / 5.0, again.Progress, 6);
        RunAll(again);
        Assert.Equal(1, again.Progress);
        again.Complete();
        Assert.NotNull(cache.OpenComplete(Look, new[] { "emotes/idle.webp", "emotes/giggle.webp" }));
    }

    [Fact]
    public void HerStartLookRendersNothingAndLeavesAnEmptyFinishedPack()
    {
        var cache = new Avatar3dLookCache(_root);
        var job = new Avatar3dLookBakeJob(cache.Begin(Look), Shipped);
        job.Start(new JObject { ["type"] = "baking", ["start"] = true });
        Assert.True(job.Done);
        Assert.Null(job.Next);
        job.Complete();
        var pack = cache.OpenComplete(Look, Array.Empty<string>());
        Assert.NotNull(pack);
        Assert.Empty(pack!.Paths);   // every clip falls back to the shipped set
    }

    [Fact]
    public void APageOfAnotherSizeOrRateIsRefused()
    {
        var job = new Avatar3dLookBakeJob(new Avatar3dLookCache(_root).Begin(Look), Shipped);
        var b = Baking(("idle", 2));
        b["fps"] = 24;
        Assert.Throws<InvalidDataException>(() => job.Start(b));
    }

    [Fact]
    public void TheShippedClipListComesFromThePackAndItsTiming()
    {
        var src = Path.Combine(_root, "src");
        Directory.CreateDirectory(src);
        File.WriteAllBytes(Path.Combine(src, "idle.webp"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(src, "giggle.webp"), new byte[] { 1, 2, 3 });
        File.WriteAllText(Path.Combine(src, "emotes.json"), "{}");
        File.WriteAllText(Path.Combine(src, "clip_timing.json"), "{\"_comment\":\"x\",\"idle\":{\"durationMs\":9800},\"giggle\":{\"durationMs\":4267},\"gone\":{\"durationMs\":5}}");
        var outDir = Path.Combine(_root, "pack");
        Avatar3dPack.Build(outDir, src, null, null);
        var clips = Avatar3dLookBakeJob.ShippedClips(Avatar3dPack.Open(outDir)!);
        Assert.Equal(new Dictionary<string, int> { ["giggle"] = 4267, ["idle"] = 9800 }, clips.OrderBy(k => k.Key).ToDictionary(k => k.Key, k => k.Value));
    }
}
