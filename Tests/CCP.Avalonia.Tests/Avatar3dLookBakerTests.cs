using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Companion;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Her look bake (owner pick 2026-12-10, "local bake on close"), with a stand-in page: the look she left the room in is
/// baked into its encrypted pack and announced, it stands down for the show, her room, a battery and a panic and picks
/// up after the clips already in, her start look renders nothing, and the tube reads a baked look's clips while the
/// shipped set keeps everything else.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public sealed class Avatar3dLookBakerTests : IDisposable
{
    private const int W = Avatar3dLookBakeJob.Width, H = Avatar3dLookBakeJob.Height;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ccp-look-bake-" + Guid.NewGuid().ToString("N"));
    private readonly Avatar3dTestPack _shipped;
    private string? _saved = Record("warrior");
    private bool _busy, _battery;
    private DateTime _now = new(2026, 12, 10, 20, 0, 0, DateTimeKind.Utc);
    private readonly List<FakePage> _pages = new();
    private readonly List<(Action Run, TimeSpan Delay)> _held = new();
    private readonly List<string> _landed = new();
    private readonly List<(string? Look, double Done)> _progress = new();

    private sealed class FakePage : Avatar3dLookBaker.IBakePage
    {
        public readonly List<JObject> Sent = new();
        public Action<string> Answer = _ => { };
        public bool Disposed;
        public void Post(string json) => Sent.Add(JObject.Parse(json));
        public void Dispose() => Disposed = true;
    }

    public Avatar3dLookBakerTests()
    {
        var emotes = Path.Combine(_root, "shipped");
        Directory.CreateDirectory(emotes);
        File.WriteAllText(Path.Combine(emotes, "idle.webp"), "SHIPPED-IDLE");
        File.WriteAllText(Path.Combine(emotes, "giggle.webp"), "SHIPPED-GIGGLE");
        File.WriteAllText(Path.Combine(emotes, "emotes.json"), "{\"fadeMs\":0}");
        File.WriteAllText(Path.Combine(emotes, "clip_timing.json"), "{\"idle\":{\"durationMs\":133},\"giggle\":{\"durationMs\":200}}");
        _shipped = Avatar3dTestPack.Build(emotes);
        Avatar3dLookBaker.ResetForTests();
        Avatar3dShipped.WearLook(null, null);
        Avatar3dLookBaker.CacheRoot = () => Path.Combine(_root, "looks");
        Avatar3dLookBaker.SavedLook = () => _saved;
        Avatar3dLookBaker.ShippedPack = () => Avatar3dShipped.Pack;
        Avatar3dLookBaker.FilesInstalled = () => true;
        Avatar3dLookBaker.Busy = () => _busy;
        Avatar3dLookBaker.OnBattery = () => _battery;
        Avatar3dLookBaker.Now = () => _now;
        Avatar3dLookBaker.PageUrl = () => new Uri("http://127.0.0.1:1/dressing/bake/index.html");
        Avatar3dLookBaker.PageFactory = (_, onMessage) => { var p = new FakePage { Answer = onMessage }; _pages.Add(p); return p; };
        Avatar3dLookBaker.Scheduler = (run, delay) => { var item = (run, delay); _held.Add(item); return new Gone(() => _held.Remove(item)); };
        Avatar3dLookBaker.Worker = work => { work(); return Task.CompletedTask; };
        Avatar3dLookBaker.Landed += h => _landed.Add(h);
        Avatar3dLookBaker.ProgressChanged += (h, d) => _progress.Add((h, d));
    }

    public void Dispose()
    {
        Avatar3dLookBaker.ResetForTests();
        Avatar3dShipped.WearLook(null, null);
        _shipped.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private sealed class Gone(Action onDispose) : IDisposable { public void Dispose() => onDispose(); }

    private static string Record(string look, params string[] parts)
        => new JObject { ["v"] = 1, ["look"] = look, ["parts"] = new JArray(parts.Length > 0 ? parts : new[] { "outfit_" + look + "_top" }), ["hair"] = "own", ["tints"] = new JObject(), ["morphs"] = new JObject() }.ToString(Newtonsoft.Json.Formatting.None);

    private static string Hash(string? record) => Avatar3dLookHash.Of(record)!;

    /// <summary>Runs the dispatcher until <paramref name="until"/> holds (the encode's way back is posted).</summary>
    private static void Pump(Func<bool> until)
    {
        var end = DateTime.UtcNow.AddSeconds(10);
        while (!until() && DateTime.UtcNow < end) { Dispatcher.UIThread.RunJobs(); System.Threading.Thread.Sleep(2); }
        Dispatcher.UIThread.RunJobs();
        Assert.True(until());
    }

    /// <summary>Runs the rests between frames (never the watchdogs).</summary>
    private void RunRests()
    {
        foreach (var h in _held.Where(h => h.Delay < TimeSpan.FromSeconds(5)).ToList()) { _held.Remove(h); h.Run(); }
    }

    private static string Frame(string clip, int i)
    {
        var rgba = new byte[W * H * 4];
        for (int y = 300; y < 400; y++)
            for (int x = 150; x < 200; x++) { int o = (y * W + x) * 4; rgba[o] = 200; rgba[o + 3] = 255; }
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true)) z.Write(rgba);
        return new JObject { ["type"] = "frame", ["clip"] = clip, ["i"] = i, ["w"] = W, ["h"] = H, ["enc"] = "deflate", ["data"] = Convert.ToBase64String(ms.ToArray()) }.ToString();
    }

    private const string Baking = "{\"type\":\"baking\",\"start\":false,\"w\":384,\"h\":618,\"fps\":15,\"clips\":[{\"name\":\"idle\",\"frames\":2},{\"name\":\"giggle\",\"frames\":3},{\"name\":\"dazed\",\"frames\":9}]}";

    private FakePage StartBake()
    {
        Avatar3dLookBaker.Kick();
        var page = Assert.Single(_pages.Where(p => !p.Disposed));
        page.Answer("{\"type\":\"ready\",\"protocol\":1}");
        Pump(() => page.Sent.Any(m => (string?)m["type"] == "bake"));
        page.Answer("{\"type\":\"ready\",\"protocol\":1}");   // the finished load says it again: one bake only
        Pump(() => true);
        Assert.Single(page.Sent, m => (string?)m["type"] == "bake");
        return page;
    }

    private void Bake(FakePage page, int frames = int.MaxValue)
    {
        page.Answer(Baking);
        Pump(() => page.Sent.Any(m => (string?)m["type"] == "frame"));
        for (int n = 0; n < frames; n++)
        {
            var ask = page.Sent.Last(m => (string?)m["type"] == "frame");
            int asked = page.Sent.Count(m => (string?)m["type"] == "frame");
            page.Answer(Frame((string)ask["clip"]!, (int)ask["i"]!));
            Pump(() => _held.Any(h => h.Delay < TimeSpan.FromSeconds(5)) || _landed.Count > 0 || page.Disposed);
            if (_landed.Count > 0 || page.Disposed) return;
            RunRests();
            if (page.Disposed || page.Sent.Count(m => (string?)m["type"] == "frame") == asked) return;
        }
    }

    private const string LoadReady = "{\"type\":\"ready\",\"protocol\":1,\"from\":\"load\"}";
    private const string OwnReady = "{\"type\":\"ready\",\"protocol\":1}";
    private static int Orders(FakePage page) => page.Sent.Count(m => (string?)m["type"] == "bake");

    // Preview bug 39: on Linux the finished load is reported before the page's script listens, so the order sent then
    // is lost and the page's own ready has to send it again.
    [Fact]
    public Task AnOrderSentOnTheFinishedLoadIsSentAgainWhenThePageItselfSaysReady() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Avatar3dLookBaker.Kick();
        var page = Assert.Single(_pages.Where(p => !p.Disposed));
        page.Answer(LoadReady);
        Pump(() => Orders(page) == 1);
        page.Answer(LoadReady);          // a second finished load never orders again
        Pump(() => true);
        Assert.Equal(1, Orders(page));
        page.Answer(OwnReady);           // the page listens now: the order goes out once more
        Pump(() => Orders(page) == 2);
        page.Answer(OwnReady);
        Pump(() => true);
        Assert.Equal(2, Orders(page));
        Assert.Equal(page.Sent[0].ToString(), page.Sent[1].ToString());   // the same look both times

        page.Answer(Baking);
        Pump(() => page.Sent.Any(m => (string?)m["type"] == "frame"));
        page.Answer(OwnReady);           // answered: a late ready orders nothing
        page.Answer(LoadReady);
        Pump(() => true);
        Assert.Equal(2, Orders(page));
        return Task.CompletedTask;
    });

    [Fact]
    public Task ThePagesOwnReadyFirstThenTheFinishedLoadIsOneOrder() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Avatar3dLookBaker.Kick();
        var page = Assert.Single(_pages.Where(p => !p.Disposed));
        page.Answer(OwnReady);
        Pump(() => Orders(page) == 1);
        page.Answer(LoadReady);
        Pump(() => true);
        Assert.Equal(1, Orders(page));
        return Task.CompletedTask;
    });

    [Fact]
    public Task TheLookSheLeftTheRoomInIsBakedIntoItsEncryptedPackAndAnnounced() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var page = StartBake();
        Assert.Equal(Hash(_saved), Avatar3dLookBaker.Baking);
        var bake = page.Sent.Single(m => (string?)m["type"] == "bake");
        Assert.Equal("warrior", (string?)bake["look"]!["look"]);
        Bake(page);

        Assert.Equal(new[] { Hash(_saved) }, _landed);
        Assert.True(page.Disposed);
        Assert.Null(Avatar3dLookBaker.Baking);
        var asked = page.Sent.Where(m => (string?)m["type"] == "frame").Select(m => $"{m["clip"]}:{m["i"]}");
        Assert.Equal(new[] { "idle:0", "idle:1", "giggle:0", "giggle:1", "giggle:2" }, asked);   // dazed is not in her shipped set
        var pack = Avatar3dLookBaker.CompletePack(Hash(_saved))!;
        Assert.Equal(new[] { "emotes/giggle.webp", "emotes/idle.webp" }, pack.Paths.OrderBy(p => p));
        Assert.Equal((null, 1.0), _progress[^1]);
        foreach (var file in Directory.GetFiles(Path.Combine(_root, "looks"), "*", SearchOption.AllDirectories))
        {
            Assert.Matches("^([0-9a-f]{20}|pack)\\.bin$|^used$", Path.GetFileName(file));
            Assert.DoesNotContain("WEBP", Encoding.Latin1.GetString(File.ReadAllBytes(file)));
        }
        Avatar3dLookBaker.Kick();
        Assert.Single(_pages);   // baked: never again
        return Task.CompletedTask;
    });

    [Fact]
    public Task TheShowHerRoomABatteryAndAPanicStandItDownAndItResumesAfterTheClipsIn() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var page = StartBake();
        Bake(page, frames: 2);                        // idle is in
        _busy = true;                                 // the engine starts (the gate's change kicks the bake)
        Avatar3dLookBaker.Kick();
        Assert.True(page.Disposed);
        Assert.Null(Avatar3dLookBaker.Baking);
        Avatar3dLookBaker.Kick();
        Assert.Single(_pages);

        _busy = false; _battery = true;
        Avatar3dLookBaker.Kick();
        Assert.Single(_pages);
        _battery = false;
        Avatar3dLookBaker.StopForPanic();
        Avatar3dLookBaker.Kick();
        Assert.Single(_pages);
        _now = _now.AddMinutes(11);

        var again = StartBake();
        Bake(again);
        var asked = again.Sent.Where(m => (string?)m["type"] == "frame").Select(m => (string?)m["clip"]).Distinct();
        Assert.Equal(new[] { "giggle" }, asked);      // idle was in already
        Assert.Equal(new[] { Hash(_saved) }, _landed);
        Assert.NotNull(Avatar3dLookBaker.CompletePack(Hash(_saved)));
        return Task.CompletedTask;
    });

    [Fact]
    public Task HerStartLookRendersNothingAndAnotherLookMidBakeTakesOver() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var page = StartBake();
        var first = Hash(_saved);
        _saved = Record("pinup");                     // she went back into the room and out in another look
        Avatar3dLookBaker.Kick();
        Assert.True(page.Disposed);
        var next = StartBake();
        next.Answer("{\"type\":\"baking\",\"start\":true}");
        Pump(() => _landed.Count > 0);
        Assert.Equal(new[] { Hash(_saved) }, _landed);
        var pack = Avatar3dLookBaker.CompletePack(Hash(_saved));
        Assert.NotNull(pack);
        Assert.Empty(pack!.Paths);                    // every clip stays the shipped one
        Assert.Null(Avatar3dLookBaker.CompletePack(first));
        return Task.CompletedTask;
    });

    [Fact]
    public Task GoingBackToAHalfBakedLookResumesItsBakeAfterTheClipsAlreadyIn() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        // preview bug 34: a new look's bake used to evict every other look's half-done clips, so trying several looks
        // in a row restarted each bake from zero
        var first = _saved;
        var page = StartBake();
        Bake(page, frames: 2);                        // idle is in for the first look
        _saved = Record("latex");                     // she leaves the room in another look
        Avatar3dLookBaker.Kick();
        Assert.True(page.Disposed);
        var other = StartBake();
        Assert.Equal(Hash(_saved), Avatar3dLookBaker.Baking);
        Bake(other, frames: 2);                       // idle is in for the other look too

        _saved = first;                               // and back in the first one
        Avatar3dLookBaker.Kick();
        Assert.True(other.Disposed);
        var again = StartBake();
        Bake(again);
        var asked = again.Sent.Where(m => (string?)m["type"] == "frame").Select(m => (string?)m["clip"]).Distinct();
        Assert.Equal(new[] { "giggle" }, asked);      // idle was kept: the bake picked up where it stopped
        Assert.Equal(new[] { Hash(first) }, _landed);
        Assert.NotNull(Avatar3dLookBaker.CompletePack(Hash(first)));
        Assert.True(Avatar3dLookBaker.Cache.Begin(Hash(Record("latex"))).Has("emotes/idle.webp"));   // the other look keeps its clip for its turn
        return Task.CompletedTask;
    });

    [Fact]
    public Task APageThatFailsLeavesTheClipsSheHasAndIsTriedAgainAfterARestThatGrows() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        // preview bug 4: a failed look used to be dropped until the next launch
        var page = StartBake();
        page.Answer("{\"type\":\"error\",\"msg\":\"the page stopped\"}");
        Pump(() => page.Disposed);
        Assert.Null(Avatar3dLookBaker.Baking);
        Assert.Empty(_landed);
        Assert.Null(Avatar3dLookBaker.CompletePack(Hash(_saved)));
        Avatar3dLookBaker.Kick();
        Assert.Single(_pages);                        // never at once: no busy loop

        _now += Avatar3dLookBaker.RetryAfter(1) - TimeSpan.FromSeconds(1);
        Avatar3dLookBaker.Kick();
        Assert.Single(_pages);
        _now += TimeSpan.FromSeconds(1);              // the rest is over: the next poll tries again
        var second = StartBake();
        Assert.Equal(2, _pages.Count);

        // a watchdog (no frame) fails it again: the next rest is longer
        var watchdog = _held.Single(h => h.Delay == Avatar3dLookBaker.PrepareTimeout);
        _held.Remove(watchdog); watchdog.Run();
        Assert.True(second.Disposed);
        Assert.True(Avatar3dLookBaker.RetryAfter(2) > Avatar3dLookBaker.RetryAfter(1));
        _now += Avatar3dLookBaker.RetryAfter(1);
        Avatar3dLookBaker.Kick();
        Assert.Equal(2, _pages.Count);
        _now += Avatar3dLookBaker.RetryAfter(2) - Avatar3dLookBaker.RetryAfter(1);
        var third = StartBake();
        Bake(third);
        Assert.Equal(new[] { Hash(_saved) }, _landed);   // it lands in the same launch
        Assert.NotNull(Avatar3dLookBaker.CompletePack(Hash(_saved)));
        return Task.CompletedTask;
    });

    [Fact]
    public void TheRestAfterAFailureDoublesAndStopsGrowingAtHalfAnHour()
    {
        Assert.Equal(TimeSpan.FromMinutes(2), Avatar3dLookBaker.RetryAfter(1));
        Assert.Equal(TimeSpan.FromMinutes(4), Avatar3dLookBaker.RetryAfter(2));
        Assert.Equal(TimeSpan.FromMinutes(16), Avatar3dLookBaker.RetryAfter(4));
        Assert.Equal(TimeSpan.FromMinutes(30), Avatar3dLookBaker.RetryAfter(5));
        Assert.Equal(TimeSpan.FromMinutes(30), Avatar3dLookBaker.RetryAfter(50));
    }

    [Fact]
    public void TheTubeReadsABakedLooksClipsAndTheShippedSetForEverythingElse()
    {
        var hash = Hash(_saved);
        var w = new Avatar3dLookCache(Path.Combine(_root, "looks")).Begin(hash);
        w.Add("emotes/idle.webp", Encoding.UTF8.GetBytes("LOOK-IDLE"));
        w.Complete();
        static string Read(Uri u) { using var s = Avatar3dShipped.OpenMedia(u); return new StreamReader(s).ReadToEnd(); }

        Assert.Equal("ccp-avatar3d:///emotes/idle.webp", Avatar3dShipped.ResolveUri("avatar3d_emotes/idle.webp")!.ToString());
        Avatar3dShipped.WearLook(hash, Avatar3dLookBaker.CompletePack(hash));
        var idle = Avatar3dShipped.ResolveUri("avatar3d_emotes/idle.webp")!;
        Assert.Equal($"ccp-avatar3d:///look/{hash}/emotes/idle.webp", idle.ToString());
        Assert.Equal("LOOK-IDLE", Read(idle));
        using (var s = Avatar3dShipped.TryOpen("avatar3d_emotes/idle.webp")!) Assert.Equal("LOOK-IDLE", new StreamReader(s).ReadToEnd());
        Assert.Equal("SHIPPED-GIGGLE", Read(Avatar3dShipped.ResolveUri("avatar3d_emotes/giggle.webp")!));   // not baked: shipped
        using (var s = Avatar3dShipped.TryOpen("avatar3d_emotes/emotes.json")!) Assert.Contains("fadeMs", new StreamReader(s).ReadToEnd());
        Assert.Null(Avatar3dShipped.ResolveUri("avatar3d_emotes/dazed.webp"));   // never a clip the shipped set lacks

        Avatar3dShipped.WearLook(null, null);         // back to her start look
        Assert.Equal("ccp-avatar3d:///emotes/idle.webp", Avatar3dShipped.ResolveUri("avatar3d_emotes/idle.webp")!.ToString());
        Assert.Equal("SHIPPED-IDLE", Read(idle));     // a player still holding the old address gets the shipped clip
    }
}
