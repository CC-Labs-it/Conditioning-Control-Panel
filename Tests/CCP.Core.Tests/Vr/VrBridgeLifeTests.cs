// Moved from Tests/ConditioningControlPanel.Tests (lane zvr, 2026-12-11) with the VR services it tests: it runs on Linux too.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Vr;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests.Vr;

/// <summary>
/// VR first (C:/wt-vr-kit/ccp/BRIEF-VRFIRST.md): WHEN the home bridge runs. It opens while the app is open, signed in
/// with Prime and a headset is paired, posts its address to the website (POST /api/vr/bridge) when it starts and on
/// every beat, and closes with <c>bridge: null</c> on panic, Lockdown, sign-out, exit, unpair and a lost Prime. No
/// network and no listener: the website and the bridge are fakes here.
/// </summary>
public class VrBridgeLifeTests
{
    private sealed class FakeRun : IVrBridgeRun
    {
        private static int _made;
        public bool Disposed;
        public Uri BaseUrl { get; } = new("https://192.168.1.20:47820/");
        public string Token { get; } = "tok" + Interlocked.Increment(ref _made) + "-abcdefghijklmnopqrstuvwxyz012345";
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }

    /// <summary>The website, as the client sees it: records every call, answers the heartbeat from its fields.</summary>
    private sealed class Site
    {
        public volatile bool Paired = true;
        public volatile string State = "idle";
        private readonly List<(string Method, string Path, JObject? Body)> _calls = new();

        public Task<VrResult> Answer(HttpMethod method, string path, JObject? body)
        {
            lock (_calls) _calls.Add((method.Method, path, body));
            if (path == "/api/vr/unpair")
            {
                Paired = false;
                State = "none";
            }
            if (path == "/api/vr/headset")
                return Task.FromResult(new VrResult(VrOutcome.Ok, new JObject { ["paired"] = Paired, ["state"] = State }));
            return Task.FromResult(new VrResult(VrOutcome.Ok, new JObject()));
        }

        public List<JToken?> BridgePosts()
        {
            lock (_calls) return _calls.Where(c => c.Path == "/api/vr/bridge").Select(c => c.Body?["bridge"]).ToList();
        }

        public List<string?> Stops()
        {
            lock (_calls) return _calls.Where(c => c.Path == "/api/vr/stop").Select(c => c.Body?["reason"]?.ToString()).ToList();
        }
    }

    private sealed class Rig
    {
        public readonly Site Site = new();
        public readonly List<FakeRun> Runs = new();
        public volatile bool SignedIn = true;
        public volatile bool Prime = true;
        public volatile bool Lockdown;
        public readonly VrService Vr;
        public readonly VrBridgeHost Host;

        public Rig()
        {
            Host = new VrBridgeHost(_ =>
            {
                var r = new FakeRun();
                lock (Runs) Runs.Add(r);
                return Task.FromResult<IVrBridgeRun>(r);
            });
            var client = new VrRemoteClient
            {
                Credential = () => SignedIn ? ("token", "uid") : null,
                Transport = Site.Answer,
            };
            var index = new VrIndexService(Path.Combine(Path.GetTempPath(), "vr-life-" + Guid.NewGuid().ToString("N"), "index.json"));
            Vr = new VrService(client, index) { Bridge = Host, PrimeProbe = () => Prime, LockdownProbe = () => Lockdown };
        }

        public FakeRun? Last { get { lock (Runs) return Runs.LastOrDefault(); } }
    }

    private static async Task WaitFor(Func<bool> cond)
    {
        for (var i = 0; i < 300 && !cond(); i++) await Task.Delay(10);
        Assert.True(cond());
    }

    [Fact]
    public void The_bridge_is_wanted_only_signed_in_prime_paired_and_clear_of_lockdown_and_a_panic()
    {
        Assert.True(VrService.BridgeWanted(signedIn: true, prime: true, paired: true, lockdown: false, panicHeld: false));
        Assert.False(VrService.BridgeWanted(false, true, true, false, false));
        Assert.False(VrService.BridgeWanted(true, false, true, false, false));
        Assert.False(VrService.BridgeWanted(true, true, false, false, false));
        Assert.False(VrService.BridgeWanted(true, true, true, true, false));
        Assert.False(VrService.BridgeWanted(true, true, true, false, true));
    }

    [Fact]
    public void The_posted_body_is_the_address_and_token_or_null()
    {
        var link = new VrBridgeLink(new Uri("https://192.168.1.20:47820/"), "abcdefghijklmnopqrstuvwxyz012345");
        var body = VrRemoteClient.BridgeBody(link);
        Assert.Equal("https://192.168.1.20:47820/", body["bridge"]!["url"]!.ToString());
        Assert.Equal("abcdefghijklmnopqrstuvwxyz012345", body["bridge"]!["token"]!.ToString());
        Assert.Equal(2, ((JObject)body["bridge"]!).Count);
        Assert.Equal(JTokenType.Null, VrRemoteClient.BridgeBody(null)["bridge"]!.Type);
    }

    [Fact]
    public async Task A_paired_prime_account_opens_the_bridge_on_the_beat_and_posts_its_address_every_beat()
    {
        var rig = new Rig();
        await rig.Vr.TickBridgeAsync();
        Assert.True(rig.Host.Running);
        Assert.True(rig.Vr.Headset.Paired);
        var posts = rig.Site.BridgePosts();
        Assert.NotEmpty(posts);
        Assert.Equal("https://192.168.1.20:47820/", posts[^1]!["url"]!.ToString());
        Assert.Equal(rig.Last!.Token, posts[^1]!["token"]!.ToString());

        var before = posts.Count;
        await rig.Vr.TickBridgeAsync();
        Assert.Single(rig.Runs);   // the same bridge, posted again
        Assert.Equal(before + 1, rig.Site.BridgePosts().Count);
    }

    [Fact]
    public async Task No_headset_paired_or_no_prime_opens_nothing_and_posts_nothing()
    {
        var unpaired = new Rig();
        unpaired.Site.Paired = false;
        unpaired.Site.State = "none";
        await unpaired.Vr.TickBridgeAsync();
        Assert.False(unpaired.Host.Running);
        Assert.Empty(unpaired.Site.BridgePosts());

        var basic = new Rig { Prime = false };
        await basic.Vr.TickBridgeAsync();
        Assert.False(basic.Host.Running);
        Assert.Empty(basic.Site.BridgePosts());

        var signedOut = new Rig { SignedIn = false };
        await signedOut.Vr.TickBridgeAsync();
        Assert.False(signedOut.Host.Running);
        Assert.Empty(signedOut.Site.BridgePosts());
    }

    [Fact]
    public async Task Panic_closes_the_bridge_tells_the_website_and_keeps_it_closed_until_the_player_acts_on_this_pc()
    {
        var rig = new Rig();
        await rig.Vr.TickBridgeAsync();
        var run = rig.Last!;

        rig.Vr.StopFor(VrWire.StopPanic);
        Assert.True(rig.Vr.PanicHeld);
        await WaitFor(() => run.Disposed);
        await WaitFor(() => rig.Site.BridgePosts().LastOrDefault()?.Type == JTokenType.Null);
        await WaitFor(() => rig.Site.Stops().Contains(VrWire.StopPanic));

        // The beat never reopens it on its own.
        await rig.Vr.TickBridgeAsync();
        Assert.False(rig.Host.Running);
        Assert.Single(rig.Runs);

        // Opening the VR page (or Open in VR) on this PC ends the hold.
        rig.Vr.ReleasePanicHold();
        await WaitFor(() => rig.Host.Running);
        Assert.False(rig.Vr.PanicHeld);
        await WaitFor(() => rig.Site.BridgePosts().LastOrDefault()?.Type == JTokenType.Object);
    }

    [Fact]
    public async Task Lockdown_a_lost_prime_and_an_unpaired_headset_each_close_it_and_say_null()
    {
        foreach (var flip in new Action<Rig>[] { r => r.Lockdown = true, r => r.Prime = false, r => { r.Site.Paired = false; r.Site.State = "none"; } })
        {
            var rig = new Rig();
            await rig.Vr.TickBridgeAsync();
            var run = rig.Last!;
            flip(rig);
            await rig.Vr.TickBridgeAsync();   // a lost pairing shows on the beat's heartbeat read
            await WaitFor(() => run.Disposed);
            Assert.False(rig.Host.Running);
            await WaitFor(() => rig.Site.BridgePosts().LastOrDefault()?.Type == JTokenType.Null);
        }

        // Lockdown ends: the next beat opens it again.
        var held = new Rig { Lockdown = true };
        await held.Vr.TickBridgeAsync();
        Assert.False(held.Host.Running);
        held.Lockdown = false;
        await held.Vr.TickBridgeAsync();
        Assert.True(held.Host.Running);
    }

    [Fact]
    public async Task Sign_out_says_null_while_the_account_is_still_known_and_exit_waits_for_it()
    {
        var rig = new Rig();
        await rig.Vr.TickBridgeAsync();
        var run = rig.Last!;
        rig.Vr.SignedOut();
        rig.SignedIn = false;   // the account's data is cleared right after
        await WaitFor(() => run.Disposed);
        await WaitFor(() => rig.Site.BridgePosts().LastOrDefault()?.Type == JTokenType.Null);

        var exit = new Rig();
        await exit.Vr.TickBridgeAsync();
        var posts = exit.Site.BridgePosts().Count;
        exit.Vr.Shutdown();
        Assert.True(exit.Last!.Disposed);
        Assert.False(exit.Host.Running);
        Assert.Equal(posts + 1, exit.Site.BridgePosts().Count);
        Assert.Equal(JTokenType.Null, exit.Site.BridgePosts()[^1]!.Type);
    }

    [Fact]
    public async Task Unpair_signs_the_headset_out_closes_the_bridge_says_null_and_the_beat_keeps_it_closed()
    {
        var rig = new Rig();
        await rig.Vr.TickBridgeAsync();
        var run = rig.Last!;
        var result = await rig.Vr.UnpairAsync();
        Assert.True(result.Ok);
        Assert.False(rig.Vr.Headset.Paired);
        await WaitFor(() => run.Disposed);
        Assert.False(rig.Host.Running);
        await WaitFor(() => rig.Site.BridgePosts().LastOrDefault()?.Type == JTokenType.Null);
        await rig.Vr.TickBridgeAsync();
        Assert.False(rig.Host.Running);
        Assert.Single(rig.Runs);

        // Lockdown never blocks an unpair: it only takes access away.
        var locked = new Rig { Lockdown = true };
        Assert.True((await locked.Vr.UnpairAsync()).Ok);
    }

    [Fact]
    public async Task The_players_stop_leaves_the_bridge_running()
    {
        var rig = new Rig();
        await rig.Vr.TickBridgeAsync();
        rig.Vr.StopUser();
        await WaitFor(() => rig.Site.Stops().Contains(VrWire.StopUser));
        Assert.True(rig.Host.Running);
        Assert.DoesNotContain(rig.Site.BridgePosts(), p => p?.Type == JTokenType.Null);
    }

    private sealed class Sink : Serilog.Core.ILogEventSink
    {
        public readonly List<string> Lines = new();
        public void Emit(Serilog.Events.LogEvent e) { lock (Lines) Lines.Add(e.RenderMessage()); }
    }

    /// <summary>A member's log keeps Information and up. A failed beat shows there as the kind of failure only: the
    /// message can carry the PC's address or the bridge's token.</summary>
    [Fact]
    public async Task A_failed_beat_reaches_a_members_log_without_an_address_or_a_token()
    {
        var rig = new Rig();
        rig.Vr.PrimeProbe = () => throw new InvalidOperationException("https://192.168.1.20:47820/ tok1-secret");
        var sink = new Sink();
        var old = Serilog.Log.Logger;
        Serilog.Log.Logger = new Serilog.LoggerConfiguration().MinimumLevel.Information().WriteTo.Sink(sink).CreateLogger();
        try { await rig.Vr.TickBridgeAsync(); }
        finally { Serilog.Log.Logger = old; }
        string[] lines;
        lock (sink.Lines) lines = sink.Lines.ToArray();
        var line = Assert.Single(lines, l => l.Contains("[VR bridge] beat failed", StringComparison.Ordinal));
        Assert.Contains(nameof(InvalidOperationException), line);
        Assert.DoesNotContain(lines, l => l.Contains("192.168", StringComparison.Ordinal) || l.Contains("tok1", StringComparison.Ordinal));
    }
}
