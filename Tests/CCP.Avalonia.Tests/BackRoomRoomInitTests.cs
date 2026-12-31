using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Avalonia.Views.BackRoom;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.GoonGame;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The room's init and settings frames, its option handling and its media feed against WPF 7.4.5
/// (BackRoomHostService.BuildInit :659-693, SettingsMessage :700-714, ApplyRoomOption :64-91, BackRoomMedia).</summary>
public sealed class BackRoomRoomInitTests
{
    private static readonly string[] WpfInitFields =
    {
        "type", "protocol", "racingTracks", "breakout", "breakoutStandalone", "sp", "reduced", "invertLook", "welcomeSeen",
        "motion", "intensity", "lang", "gates", "media", "audio", "intensityChoice", "lex", "stations", "open",
        "prizeCounter", "plans", "bubbleSkin",
    };

    private static readonly string[] WpfSettingsFields =
    {
        "type", "motion", "intensity", "breakout", "breakoutStandalone", "reduced", "gates", "intensityChoice", "invertLook",
        "media", "audio", "bubbleSkin",
    };

    private static AppSettings Settings() => new()
    {
        SkillPoints = 77, MotionLevel = MotionLevel.Full, BackRoomFxIntensity = BackRoomFxIntensity.Full,
        BackRoomTunnel = true, BackRoomMelt = false, BackRoomInvertLook = true, BackRoomWelcomeSeen = true,
        BackRoomMediaSource = "mixed", MediaSource = "local", RemoteMediaRatio = 40,
        BackRoomSubVolume = 50, BackRoomSfxVolume = 60, BackRoomMusicVolume = 20,
        BreakoutSubVolume = 11, BreakoutSfxVolume = 12, BreakoutMusicVolume = 13,
    };

    [Fact]
    public void TheInitFrameCarriesEveryWpfField_WithWpfsValues()
    {
        var s = Settings();
        s.BackRoomMediaSubs = new List<string> { "hypnohentai", "bimbofication" };
        s.BackRoomMediaSubsOff = new List<string> { "bimbofication" };
        var plans = new JObject { ["plans"] = new JArray("prime") };
        var init = GameWindow.RoomInitWire(s, fullBreakout: true, "it", new Dictionary<string, string> { ["br_a"] = "A" },
            plans, "pearl", new[] { 0, 2 });
        Assert.Equal(WpfInitFields.OrderBy(x => x), init.Properties().Select(p => p.Name).OrderBy(x => x));
        Assert.Equal("init", (string?)init["type"]);
        Assert.Equal(BackRoomBridge.Protocol, (int)init["protocol"]!);
        Assert.Equal(new[] { 0, 2 }, init["racingTracks"]!.Values<int>());
        Assert.Equal(8, (int)init["breakout"]!["storyLimit"]!);
        Assert.True((bool)init["breakout"]!["endless"]!);
        Assert.False((bool)init["breakout"]!["demo"]!);
        Assert.False((bool)init["breakoutStandalone"]!);
        Assert.Equal(77, (int)init["sp"]!);
        Assert.False((bool)init["reduced"]!);
        Assert.Equal("full", (string?)init["motion"]);
        Assert.Equal("full", (string?)init["intensity"]);
        Assert.Equal("full", (string?)init["intensityChoice"]);
        Assert.Equal("it", (string?)init["lang"]);
        Assert.True((bool)init["gates"]!["flash"]!);
        Assert.True((bool)init["gates"]!["tunnel"]!);
        Assert.False((bool)init["gates"]!["melt"]!);
        // The room's media panel (WPF MediaWire): no consent narrows "mixed" to local.
        Assert.Equal("mixed", (string?)init["media"]!["source"]);
        Assert.Equal("local", (string?)init["media"]!["effective"]);
        Assert.Equal(new[] { "hypnohentai", "bimbofication" }, init["media"]!["subs"]!.Values<string>());
        Assert.Equal(new[] { "bimbofication" }, init["media"]!["off"]!.Values<string>());
        Assert.Equal(AppSettings.BackRoomMediaSubCap, (int)init["media"]!["cap"]!);
        Assert.False((bool)init["media"]!["consented"]!);
        Assert.Equal(40, (int)init["media"]!["ratio"]!);
        // The room's own levels, never the standalone Breakout page's.
        Assert.Equal(0.5, (double)init["audio"]!["sub"]!);
        Assert.Equal(0.6, (double)init["audio"]!["sfx"]!);
        Assert.Equal(0.2, (double)init["audio"]!["music"]!);
        Assert.Equal("A", (string?)init["lex"]!["br_a"]);
        Assert.Contains("slot", init["stations"]!.Values<string>());
        Assert.Equal(JTokenType.Null, init["open"]!.Type);
        Assert.True((bool)init["prizeCounter"]!);
        Assert.Equal("prime", (string?)init["plans"]!["plans"]![0]);
        Assert.Equal("pearl", (string?)init["bubbleSkin"]);
    }

    [Fact]
    public void BelowFullMotion_TheRoomIsCalm_AndADemoAccountGetsTheDemo()
    {
        var s = Settings();
        s.MotionLevel = MotionLevel.Reduced;
        var init = GameWindow.RoomInitWire(s, fullBreakout: false, "en", new Dictionary<string, string>(), null, "soap", Array.Empty<int>());
        Assert.True((bool)init["reduced"]!);
        Assert.Equal("calm", (string?)init["intensity"]);
        Assert.Equal("full", (string?)init["intensityChoice"]);
        Assert.Equal(3, (int)init["breakout"]!["storyLimit"]!);
        Assert.False((bool)init["breakout"]!["endless"]!);
        Assert.True((bool)init["breakout"]!["demo"]!);
    }

    [Fact]
    public void TheSettingsFrameCarriesEveryWpfField()
    {
        var s = Settings();
        s.RemoteMediaConsented = true;
        var frame = GameWindow.RoomSettingsWire("settings", s, fullBreakout: true, "soap");
        Assert.Equal(WpfSettingsFields.OrderBy(x => x), frame.Properties().Select(p => p.Name).OrderBy(x => x));
        Assert.Equal("mixed", (string?)frame["media"]!["effective"]);
        Assert.True((bool)frame["media"]!["consented"]!);
        Assert.False((bool)frame["breakout"]!["demo"]!);
        Assert.Equal(0.5, (double)frame["audio"]!["sub"]!);
    }

    // B31 (review G2): with Gentle Visuals on, Motion Full reaches the room as Reduced in both frames; Reduced and
    // Off are unchanged, and with the switch off Full stays full.
    [Theory]
    [InlineData(MotionLevel.Full, false, "full", false, "full")]
    [InlineData(MotionLevel.Full, true, "reduced", true, "calm")]
    [InlineData(MotionLevel.Reduced, true, "reduced", true, "calm")]
    [InlineData(MotionLevel.Off, true, "off", true, "calm")]
    public void GentleVisuals_ReachesTheRoomAsReducedMotion(MotionLevel level, bool gentle, string motion, bool reduced, string intensity)
    {
        var s = Settings();
        (s.MotionLevel, s.GentleVisuals) = (level, gentle);
        var init = GameWindow.RoomInitWire(s, fullBreakout: true, "en", new Dictionary<string, string>(), null, "soap", Array.Empty<int>());
        var frame = GameWindow.RoomSettingsWire("settings", s, fullBreakout: true, "soap");
        foreach (var f in new[] { init, frame })
        {
            Assert.Equal(motion, (string?)f["motion"]);
            Assert.Equal(reduced, (bool)f["reduced"]!);
            Assert.Equal(intensity, (string?)f["intensity"]);
            Assert.Equal("full", (string?)f["intensityChoice"]);   // the member's own choice is never rewritten
        }
        Assert.Equal(level, s.MotionLevel);
    }

    [Fact]
    public void TheFrameIncludesGentleVisualsWithoutRepooling()
    {
        Assert.Equal(new[]
        {
            "BackRoomFxIntensity", "BackRoomInvertLook", "BackRoomMediaSource", "BackRoomMediaSubs", "BackRoomMediaSubsOff",
            "BackRoomMelt", "BackRoomMusicVolume", "BackRoomSfxVolume", "BackRoomSubVolume", "BackRoomTunnel",
            "BreakoutMusicVolume", "BreakoutSfxVolume", "BreakoutSubVolume", "GentleVisuals", "MediaSource", "MotionLevel", "RemoteMediaRatio",
        }, BackRoomWire.SettingsFrameProperties.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(new[]
        {
            "BackRoomMediaSource", "BackRoomMediaSubs", "BackRoomMediaSubsOff", "FypOnlineConsented", "MediaSource", "RemoteMediaConsented",
        }, BackRoomWire.RepoolProperties.OrderBy(x => x, StringComparer.Ordinal));
    }

    // WPF ApplyRoomOption: the media source and the niche list are the room's to write, one niche at a time.
    [Fact]
    public void MediaOptions_WriteTheSourceAndTheNicheList()
    {
        var s = new AppSettings();
        void Apply(string json) => BackRoomWire.ApplyRoomOption(s, BackRoomBridge.ReadRoomOption(JObject.Parse(json))!);
        Apply("{type:'room-option',key:'mediaSource',value:'online'}");
        Assert.Equal("online", s.BackRoomMediaSource);
        Apply("{type:'room-option',key:'mediaSubAdd',value:'hypnohentai'}");
        Apply("{type:'room-option',key:'mediaSubAdd',value:'HypnoHentai'}");   // one community, any case
        Apply("{type:'room-option',key:'mediaSubAdd',value:'bimbofication'}");
        Assert.Equal(new[] { "hypnohentai", "bimbofication" }, s.BackRoomMediaSubs);
        Apply("{type:'room-option',key:'mediaSubToggle',value:'bimbofication'}");
        Assert.Equal(new[] { "bimbofication" }, s.BackRoomMediaSubsOff);
        Apply("{type:'room-option',key:'mediaSubToggle',value:'notinlist'}");   // a stale press parks nothing
        Assert.Equal(new[] { "bimbofication" }, s.BackRoomMediaSubsOff);
        Apply("{type:'room-option',key:'mediaSubRemove',value:'bimbofication'}");
        Assert.Equal(new[] { "hypnohentai" }, s.BackRoomMediaSubs);
        Assert.Empty(s.BackRoomMediaSubsOff);   // a removed niche loses its disabled flag too
        Assert.Null(BackRoomBridge.ReadRoomOption(JObject.Parse("{type:'room-option',key:'mediaSource',value:'everything'}")));
    }

    // ---------------------------------------------------------------- the media feed (WPF BackRoomMedia)

    private sealed class Lib : IDisposable
    {
        public readonly string Root = Directory.CreateTempSubdirectory("room-media-").FullName;
        public readonly List<string> Files = new();
        public string Add(string name, byte[] bytes)
        {
            var path = Path.Combine(Root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
            Files.Add(path);
            return path;
        }
        public void Dispose() { try { Directory.Delete(Root, true); } catch { } }
    }

    private static byte[] Gif(int w, int h) => new byte[] { (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', (byte)w, 0, (byte)h, 0, 0, 0 };

    private static byte[] Webp(bool animated)
    {
        var b = new byte[30];
        "RIFF"u8.CopyTo(b); "WEBP"u8.CopyTo(b.AsSpan(8)); "VP8X"u8.CopyTo(b.AsSpan(12));
        b[20] = animated ? (byte)0x02 : (byte)0;
        b[24] = 99; b[27] = 49;   // 100 x 50
        return b;
    }

    private sealed class FakePool : IRoomClipPool
    {
        public List<RoomClip> Clips = new();
        public int Warms, Drains;
        public bool Wanted => true;
        public void EnsureWarm() => Warms++;
        public Task WarmAsync(CancellationToken ct = default) { Warms++; return Task.CompletedTask; }
        public IReadOnlyList<RoomClip> Ready() => Clips;
        public Task? WarmInFlight() => null;
        public void Drain() => Drains++;
    }

    private static RoomMediaFeed Feed(Lib lib, AppSettings s, IRoomClipPool? pool = null, IReadOnlyList<string>? words = null) => new(
        () => lib.Files, () => words ?? Array.Empty<string>(), () => lib.Root, null, () => s, () => pool,
        rel => "http://127.0.0.1:1/ccp.assets/" + rel, rel => "http://127.0.0.1:1/" + rel);

    [Fact]
    public void ALocalDeal_GivesThePlayersOwnAnimatedPictures_WithTheirSize()
    {
        using var lib = new Lib();
        lib.Add("a.gif", Gif(40, 30));
        lib.Add("b.webp", Webp(animated: true));
        lib.Add("still.webp", Webp(animated: false));   // a webp that does not animate is never dealt
        lib.Add("c.png", Gif(1, 1));                    // only .gif and .webp can loop
        var deal = Feed(lib, new AppSettings { BackRoomMediaSource = "local" }).Deal("slot", 7);
        Assert.Equal("local", deal.Source);
        Assert.Equal(2, deal.Gifs.Count);
        Assert.All(deal.Gifs, g => Assert.Equal("pool", g.Src));
        var gif = deal.Gifs.Single(g => g.Url.Contains("a.gif"));
        Assert.Equal((40, 30), (gif.W, gif.H));
        var webp = deal.Gifs.Single(g => g.Url.Contains("b.webp"));
        Assert.EndsWith("b.webp" + RoomMediaFeed.AnimatedImageHint, webp.Url);
        Assert.Equal((100, 50), (webp.W, webp.H));
        Assert.Equal(new[] { "g0", "g1" }, deal.Gifs.Select(g => g.Key));
        // Four words: none in the pool, so the presets.
        Assert.Equal(new[] { "Drop", "Relax", "Let Go", "Sink" }, deal.Words.Select(w => w.Text));
        Assert.Equal(deal.Gifs.Select(g => g.Url), Feed(lib, new AppSettings()).Deal("slot", 7).Gifs.Select(g => g.Url));
    }

    [Fact]
    public void NoPicturesAnywhere_DealsTheBundledLoops_NeverAnEmptyWall()
    {
        using var lib = new Lib();
        var deal = Feed(lib, new AppSettings()).Deal("slot", 1);
        Assert.Equal(4, deal.Gifs.Count);
        Assert.All(deal.Gifs, g => Assert.Equal("fallback", g.Src));
        Assert.Equal("http://127.0.0.1:1/backroom/stations/slot/fallback/gif0.webp", deal.Gifs[0].Url);
        Assert.Equal((180, 180), (deal.Gifs[0].W, deal.Gifs[0].H));
        var bundled = Feed(lib, new AppSettings { BackRoomMediaSource = "bundled" }).Deal("slot", 1);
        Assert.Equal("bundled", bundled.Source);
    }

    [Fact]
    public void AnOnlineDeal_DealsWarmClips_AndARemoteRequestNeverWidensPastConsent()
    {
        using var lib = new Lib();
        lib.Add("own.gif", Gif(10, 10));
        var clip = lib.Add(".temp/clip1.mp4", new byte[] { 1 });
        var pool = new FakePool { Clips = { new RoomClip(clip, 0, 0) } };
        var s = new AppSettings { BackRoomMediaSource = "online", RemoteMediaConsented = true };
        var feed = Feed(lib, s, pool);
        var deal = feed.DealAsync("slot", 3).GetAwaiter().GetResult();
        Assert.Equal("online", deal.Source);
        var only = Assert.Single(deal.Gifs);
        Assert.Equal("online", only.Src);
        Assert.Equal("http://127.0.0.1:1/ccp.assets/.temp/clip1.mp4", only.Url);
        Assert.True(pool.Warms > 0);

        // A cold pool degrades to the player's folders, not an empty wall.
        pool.Clips.Clear();
        Assert.Equal("pool", Assert.Single(feed.Deal("slot", 3).Gifs).Src);

        // Consent withdrawn: the room's own source resolves to local, and a page asking for online gets local too.
        s.RemoteMediaConsented = false;
        Assert.Equal("local", feed.EffectiveSource(null));
        Assert.Equal("local", feed.EffectiveSource("online"));
        Assert.Equal("bundled", feed.EffectiveSource("bundled"));
    }

    [Fact]
    public void AMixedDeal_BlendsBothHalvesAgainstTheRatio()
    {
        using var lib = new Lib();
        for (int i = 0; i < 6; i++) lib.Add($"own{i}.gif", Gif(10, 10));
        var pool = new FakePool();
        for (int i = 0; i < 6; i++) pool.Clips.Add(new RoomClip(lib.Add($".temp/c{i}.mp4", new byte[] { 1 }), 0, 0));
        var s = new AppSettings { BackRoomMediaSource = "mixed", RemoteMediaConsented = true, RemoteMediaRatio = 100 };
        Assert.All(Feed(lib, s, pool).Deal("slot", 5, 4).Gifs, g => Assert.Equal("online", g.Src));
        s.RemoteMediaRatio = 0;
        Assert.All(Feed(lib, s, pool).Deal("slot", 5, 4).Gifs, g => Assert.Equal("pool", g.Src));
        s.RemoteMediaRatio = 50;
        var both = Feed(lib, s, pool).Deal("slot", 5, 13).Gifs;
        Assert.Contains(both, g => g.Src == "online");
        Assert.Contains(both, g => g.Src == "pool");
    }

    [Fact]
    public void ThePlayersWordsComeFirst_ThenThePresets()
    {
        using var lib = new Lib();
        var s = new AppSettings();
        var words = RoomMediaFeed.ActiveWords(new AppSettings
        {
            SubliminalPool = new Dictionary<string, bool> { ["obey"] = true, ["off"] = false },
            KeywordTriggers = new List<KeywordTrigger>
            {
                new() { Keyword = "good", Enabled = true, MatchType = KeywordMatchType.PlainText },
                new() { Keyword = "\\bx\\w*", Enabled = true, MatchType = KeywordMatchType.Regex },
            },
        });
        Assert.Equal(new[] { "obey", "good" }, words.OrderByDescending(w => w));
        var deal = Feed(lib, s, words: words).Deal("slot", 2);
        Assert.Equal(new[] { "good", "obey" }, deal.Words.Where(w => w.Src == "pool").Select(w => w.Text).OrderBy(w => w));
        Assert.Equal(new[] { "Drop", "Relax" }, deal.Words.Where(w => w.Src == "preset").Select(w => w.Text));
    }

    // ---------------------------------------------------------------- the warm clip pool (WPF BackRoomRemotePool)

    private sealed class FakeDeck(Action<GoonOnlineMedia.Snapshot> onSnapshot) : RoomClipPool.IClipDeck
    {
        public readonly Action<GoonOnlineMedia.Snapshot> OnSnapshot = onSnapshot;
        public IReadOnlyList<string>? Channels;
        public int Mores, Disposed;
        public void Start(IReadOnlyList<string> channels) => Channels = channels;
        public bool More() { Mores++; return true; }
        public void Dispose() => Disposed++;
    }

    private static GoonOnlineMedia.Snapshot Snap(string state, params string[] paths) => new(state, Array.Empty<string>(),
        Array.Empty<GoonOnlineMedia.Item>(), paths.Select(p => new GoonOnlineMedia.Item(Path.GetFileName(p), "https://x/" + p, p)).ToArray(),
        paths.Length, 16);

    [Fact]
    public void TheClipPool_FillsOnlyWithConsentAndARemoteSource_OnTheRoomsNiches()
    {
        using var lib = new Lib();
        var s = new AppSettings { BackRoomMediaSource = "online" };
        var decks = new List<FakeDeck>();
        long now = 0;
        var pool = new RoomClipPool(() => s, cb => { var d = new FakeDeck(cb); decks.Add(d); return d; }, () => now);
        pool.EnsureWarm();
        Assert.Empty(decks);   // no consent: no fetch at all
        Assert.False(pool.Wanted);

        s.RemoteMediaConsented = true;
        s.BackRoomMediaSubs = new List<string> { "hypnohentai", "bimbofication" };
        s.BackRoomMediaSubsOff = new List<string> { "bimbofication" };
        pool.EnsureWarm();
        var deck = Assert.Single(decks);
        Assert.Equal(new[] { "hypnohentai" }, deck.Channels);
        var clip = lib.Add(".temp/a.mp4", new byte[] { 1 });
        deck.OnSnapshot(Snap("ready", clip, Path.Combine(lib.Root, ".temp", "gone.mp4")));
        Assert.Equal(clip, Assert.Single(pool.Ready()).Path);   // a swept file is never dealt

        // Below the target, a refill waits out the 8 s gap.
        pool.EnsureWarm();
        Assert.Equal(0, deck.Mores);
        now = RoomClipPool.WarmGapMs;
        pool.EnsureWarm();
        Assert.Equal(1, deck.Mores);

        // A niche change is a new key: the old deck goes back before the new one fills.
        s.BackRoomMediaSubs = new List<string> { "bimbofication" };
        s.BackRoomMediaSubsOff = new List<string>();
        pool.EnsureWarm();
        Assert.Equal(1, deck.Disposed);
        Assert.Equal(2, decks.Count);
        deck.OnSnapshot(Snap("ready", clip));   // the old deck's late snapshot never lands
        Assert.Empty(pool.Ready());

        pool.Drain();
        Assert.Equal(1, decks[1].Disposed);
        Assert.Empty(pool.Ready());
    }

    [Fact]
    public void AColdPool_HoldsADealAtMostTwoSeconds()
    {
        var s = new AppSettings { BackRoomMediaSource = "online", RemoteMediaConsented = true };
        var pool = new RoomClipPool(() => s, cb => new FakeDeck(cb), () => 0);
        var started = DateTime.UtcNow;
        pool.WarmAsync().GetAwaiter().GetResult();
        var waited = DateTime.UtcNow - started;
        Assert.InRange(waited.TotalMilliseconds, RoomClipPool.WarmWaitMs - 100, RoomClipPool.WarmWaitMs + 1500);
        pool.Drain();
    }
}
