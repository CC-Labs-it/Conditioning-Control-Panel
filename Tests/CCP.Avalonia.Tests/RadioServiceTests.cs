using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Content;
using ConditioningControlPanel.Services.Radio;
using ConditioningControlPanel.Services.Tc;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class RadioServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ccp-radio-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _baseDir, _userData, _audioDir;
    private readonly List<RadioService> _created = new();

    public RadioServiceTests()
    {
        _baseDir = Path.Combine(_root, "app");
        _userData = Path.Combine(_root, "user");
        _audioDir = Path.Combine(_baseDir, "Resources", "web", "fuzz", "assets", "lofi", "audio");
        Directory.CreateDirectory(_audioDir);
        Directory.CreateDirectory(_userData);
    }

    public void Dispose()
    {
        foreach (var svc in _created) svc.Shutdown();
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { }
    }

    private sealed class FakePlayer : RadioService.IRadioPlayer
    {
        public string? OpenedPath { get; private set; }
        public float LastGain { get; private set; } = -1f;
        public bool IsPlaying { get; private set; }
        public bool IsPaused { get; private set; }
        public bool Muted { get; private set; }
        public bool Disposed { get; private set; }
        public int StopCount { get; private set; }
        public bool ReleaseNowCalled { get; private set; }
        public float Gain { set { LastGain = value; Muted = value <= 0f; } }
        public event Action? Ended;
        public event Action? Failed;

        public bool Open(string path, float gain) { OpenedPath = path; LastGain = gain; Muted = gain <= 0f; IsPlaying = true; IsPaused = false; return true; }
        public void Pause() { if (!IsPlaying) return; IsPlaying = false; IsPaused = true; }
        public void Resume() { if (!IsPaused) return; IsPaused = false; IsPlaying = true; }
        public void Mute() => Muted = true;
        public void Stop(bool releaseNow = false) { StopCount++; if (releaseNow) ReleaseNowCalled = true; IsPlaying = IsPaused = false; OpenedPath = null; }
        public void RaiseEnded() => Ended?.Invoke();
        public void RaiseFailed() => Failed?.Invoke();
        public void Dispose() { Disposed = true; Stop(releaseNow: true); }
    }

    private void WriteShipped(params (string Id, string Title, string Station)[] tracks)
    {
        var lofi = Path.Combine(_baseDir, "Resources", "web", "fuzz", "assets", "lofi");
        var rows = string.Join(",", tracks.Select(t => $"{{\"id\":\"{t.Id}\",\"title\":\"{t.Title}\",\"station\":\"{t.Station}\",\"duration\":120}}"));
        File.WriteAllText(Path.Combine(lofi, "tracks.js"), $"window.FUZZ_TRACKS = [{rows}];");
        foreach (var t in tracks) File.WriteAllBytes(Path.Combine(_audioDir, t.Id + ".mp3"), Encoding.UTF8.GetBytes("shipped-" + t.Id));
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private RadioService CreateService(FakePlayer player, AppSettings settings, Func<bool>? session = null,
        Func<string, Task<string?>>? fetchText = null, Func<string, Stream, Task<bool>>? downloadTo = null, Action? save = null,
        Func<DateTime>? utcNow = null)
    {
        var svc = new RadioService(player, () => settings, save ?? (() => { }), session ?? (() => false), () => _userData, _baseDir,
            fetchText ?? (_ => Task.FromResult<string?>(null)), downloadTo ?? ((_, _) => Task.FromResult(false)),
            postUi: a => a(), randomNext: _ => 0, useTimer: false, utcNow: utcNow);
        _created.Add(svc);
        return svc;
    }

    [Fact]
    public async Task The_wired_radio_hands_the_manifests_season_window_to_the_winter_gate()
    {
        WriteShipped(("bambi-1", "Bambi One", "bimbo"));
        var manifest = "{\"winter\":{\"on\":true,\"from\":\"2026-12-01\",\"to\":\"2027-01-06\"},\"tracks\":[]}";
        var seen = new List<(bool On, DateTime? From, DateTime? To)>();
        var want = (true, (DateTime?)new DateTime(2026, 12, 1), (DateTime?)new DateTime(2027, 1, 6));

        // wired before the manifest arrives: the block is passed on when it lands
        var svc = CreateService(new FakePlayer(), new AppSettings { RadioAutoStart = false }, fetchText: _ => Task.FromResult<string?>(manifest));
        RadioService.WireSeason(svc, (on, from, to) => seen.Add((on, from, to)));
        svc.EnsureStarted();
        await svc.WaitForPendingWorkAsync();
        Assert.Contains(want, seen);

        // wired after the manifest arrived: the block already held is replayed at once
        var late = new List<(bool On, DateTime? From, DateTime? To)>();
        RadioService.WireSeason(svc, (on, from, to) => late.Add((on, from, to)));
        Assert.Equal(want, Assert.Single(late));
    }

    [Fact]
    public async Task Station_selection_Mix_Winter_and_never_auto_starts_by_itself()
    {
        WriteShipped(("bambi-1", "Bambi One", "bimbo"), ("drone-1", "Drone One", "drone"));
        var manifest = "{\"winter\":{\"on\":true,\"from\":\"2026-12-15\",\"to\":\"2027-01-06\"},\"tracks\":["
                     + "{\"id\":\"snow-1\",\"title\":\"Snow One\",\"playlist\":\"winter\",\"duration\":150,\"url\":\"" + MediaHost.RadioSongs + "snow-1.mp3\",\"sha256\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}]}";
        var settings = new AppSettings { ActiveModId = BuiltInMods.DronificationId, RadioAutoStart = false };
        var saves = 0;
        var svc = CreateService(new FakePlayer(), settings, fetchText: _ => Task.FromResult<string?>(manifest), save: () => saves++);
        RadioWinter? seenWinter = null;
        svc.WinterChanged += w => seenWinter = w;

        svc.EnsureStarted();
        await svc.WaitForPendingWorkAsync();

        Assert.False(svc.IsPlaying);
        Assert.True(svc.AutoPicked);
        Assert.Equal("drone", svc.ModPlaylist);
        Assert.Equal("drone", svc.Playlist);
        Assert.Equal(svc.Winter, seenWinter);
        Assert.True(svc.Winter!.On);

        settings.ActiveModId = BuiltInMods.BambiSleepId;
        CoreMods.RaiseModChanged(null, new ModPackage(BuiltInMods.BambiSleep, null, isBuiltIn: true));
        Assert.Equal("bimbo", svc.Playlist);
        Assert.Equal("bambi-1", svc.Current?.Id);

        svc.SelectPlaylist(RadioCatalog.Mix);
        Assert.False(svc.AutoPicked);
        Assert.Equal(RadioCatalog.Mix, settings.RadioPlaylist);
        Assert.True(saves >= 1);
        Assert.Equal(new[] { "bambi-1", "drone-1" }, svc.TracksOf(RadioCatalog.Mix).Select(t => t.Id));

        svc.SelectPlaylist(RadioCatalog.Winter);
        Assert.Equal(new[] { "snow-1" }, svc.TracksOf(RadioCatalog.Winter).Select(t => t.Id));
        Assert.Equal("snow-1", svc.Current?.Id);

        var autoSession = CreateService(new FakePlayer(), new AppSettings { RadioAutoStart = true }, session: () => true);
        autoSession.EnsureStarted();
        Assert.False(autoSession.IsPlaying);

        var autoFree = CreateService(new FakePlayer(), new AppSettings { RadioAutoStart = true }, session: () => false);
        autoFree.EnsureStarted();
        Assert.True(autoFree.IsPlaying);
    }

    [Fact]
    public async Task Remote_track_downloads_verifies_sha256_and_plays_from_cache_next_time()
    {
        var goodBytes = Encoding.UTF8.GetBytes("valid-mp3-payload");
        var badBytes = Encoding.UTF8.GetBytes("corrupted-mp3-payload");
        var goodSha = Sha256Hex(goodBytes);
        var manifest = "{\"tracks\":["
                     + "{\"id\":\"good-song\",\"title\":\"Good\",\"playlist\":\"trance\",\"duration\":120,\"url\":\"" + MediaHost.RadioSongs + "good-song.mp3\",\"sha256\":\"" + goodSha + "\"},"
                     + "{\"id\":\"bad-song\",\"title\":\"Bad\",\"playlist\":\"trance\",\"duration\":120,\"url\":\"" + MediaHost.RadioSongs + "bad-song.mp3\",\"sha256\":\"" + goodSha + "\"},"
                     + "{\"id\":\"fail-song\",\"title\":\"Fail\",\"playlist\":\"trance\",\"duration\":120,\"url\":\"" + MediaHost.RadioSongs + "fail-song.mp3\",\"sha256\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}]}";
        var fetches = new Dictionary<string, int>();
        Stream? failedDst = null;
        var player = new FakePlayer();
        var svc = CreateService(player, new AppSettings { RadioPlaylist = "trance" },
            fetchText: _ => Task.FromResult<string?>(manifest),
            downloadTo: async (url, dst) =>
            {
                fetches[url] = fetches.GetValueOrDefault(url) + 1;
                if (url.EndsWith("fail-song.mp3")) { failedDst = dst; await dst.WriteAsync(badBytes); return false; }
                await dst.WriteAsync(url.EndsWith("good-song.mp3") ? goodBytes : badBytes);
                return true;
            });

        svc.EnsureStarted();
        await svc.WaitForPendingWorkAsync();
        Assert.True(File.Exists(Path.Combine(_userData, "radio", "radio.json")));

        var good = svc.All.Single(t => t.Id == "good-song");
        var bad = svc.All.Single(t => t.Id == "bad-song");
        var fail = svc.All.Single(t => t.Id == "fail-song");

        // Failed download closes destination stream before deleting .part
        svc.Play(fail);
        await svc.WaitForPendingWorkAsync();
        Assert.False(svc.IsPlaying);
        Assert.NotNull(failedDst);
        Assert.False(failedDst!.CanWrite);
        Assert.False(File.Exists(Path.Combine(_userData, "radio", "cache", "fail-song.mp3.part")));
        Assert.False(File.Exists(Path.Combine(_userData, "radio", "cache", "fail-song.mp3")));

        svc.Play(bad);
        await svc.WaitForPendingWorkAsync();
        Assert.False(svc.IsPlaying);
        Assert.False(File.Exists(Path.Combine(_userData, "radio", "cache", "bad-song.mp3")));
        Assert.False(File.Exists(Path.Combine(_userData, "radio", "cache", "bad-song.mp3.part")));

        svc.Play(good);
        await svc.WaitForPendingWorkAsync();
        var cachedPath = Path.Combine(_userData, "radio", "cache", "good-song.mp3");
        Assert.True(File.Exists(cachedPath));
        Assert.True(svc.IsPlaying);
        Assert.Equal(cachedPath, player.OpenedPath);
        Assert.Equal(1, fetches[good.Url!]);

        svc.Stop();
        svc.Play(good);
        await svc.WaitForPendingWorkAsync();
        Assert.True(svc.IsPlaying);
        Assert.Equal(cachedPath, player.OpenedPath);
        Assert.Equal(1, fetches[good.Url!]);
    }

    [Fact]
    public async Task Offline_mode_plays_shipped_or_cached_and_stops_silently_at_uncached_like_wpf()
    {
        WriteShipped(("shipped-1", "Shipped One", "trance"));
        var cachedBytes = Encoding.UTF8.GetBytes("already-cached-mp3");
        var cacheDir = Path.Combine(_userData, "radio", "cache");
        Directory.CreateDirectory(cacheDir);
        var cachedFile = Path.Combine(cacheDir, "cached-1.mp3");
        File.WriteAllBytes(cachedFile, cachedBytes);
        File.WriteAllText(Path.Combine(_userData, "radio", "radio.json"),
            "{\"tracks\":[{\"id\":\"uncached-1\",\"playlist\":\"trance\",\"url\":\"" + MediaHost.RadioSongs + "uncached-1.mp3\",\"sha256\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"},"
          + "{\"id\":\"cached-1\",\"playlist\":\"trance\",\"url\":\"" + MediaHost.RadioSongs + "cached-1.mp3\",\"sha256\":\"" + Sha256Hex(cachedBytes) + "\"}]}");

        int net = 0;
        var player = new FakePlayer();
        var svc = CreateService(player, new AppSettings { OfflineMode = true, RadioPlaylist = "trance" },
            fetchText: _ => { net++; return Task.FromResult<string?>(null); },
            downloadTo: (_, _) => { net++; return Task.FromResult(false); });

        svc.EnsureStarted();
        await svc.WaitForPendingWorkAsync();
        Assert.Equal(0, net);

        svc.Play(svc.All.Single(t => t.Id == "uncached-1"));
        await svc.WaitForPendingWorkAsync();
        Assert.False(svc.IsPlaying);
        Assert.Equal(0, net);

        var shipped = svc.All.Single(t => t.Id == "shipped-1");
        svc.Play(shipped);
        Assert.Equal(shipped.LocalPath, player.OpenedPath);

        player.RaiseEnded();
        Assert.False(svc.IsPlaying);
        Assert.False(svc.IsLoading);
        Assert.Equal("uncached-1", svc.Current?.Id);
        Assert.Equal(0, net);

        svc.Play(svc.All.Single(t => t.Id == "cached-1"));
        Assert.True(svc.IsPlaying);
        Assert.Equal(cachedFile, player.OpenedPath);
        Assert.Equal(0, net);
    }

    /// <summary>WPF RadioService.Play(track) (:219-225) raises SeasonCues.TrackChanged once the new track is current,
    /// before it opens or fetches; this head raises it at the same moment.</summary>
    [Fact]
    public async Task Playing_a_track_raises_the_season_track_change_cue()
    {
        WriteShipped(("tc-1", "TC1", "drone"), ("tc-2", "TC2", "drone"));
        var player = new FakePlayer();
        var svc = CreateService(player, new AppSettings { RadioPlaylist = "drone", RadioAutoStart = false });
        svc.EnsureStarted();
        await svc.WaitForPendingWorkAsync();
        var seen = new List<(string? Id, string? Opened)>();
        Action onTrack = () => seen.Add((svc.Current?.Id, player.OpenedPath));
        global::ConditioningControlPanel.Services.Season.SeasonCues.TrackChanged += onTrack;
        try
        {
            svc.Play(svc.All.Single(t => t.Id == "tc-1"));
            svc.Next();
            // Raised after Current is set and before the new file is opened (the old one is already stopped).
            Assert.Contains(("tc-1", (string?)null), seen);
            Assert.Contains(("tc-2", (string?)null), seen);
        }
        finally { global::ConditioningControlPanel.Services.Season.SeasonCues.TrackChanged -= onTrack; }
    }

    [Fact]
    public void Tc_holds_music_until_all_windows_and_sessions_end_and_respects_pause_and_panic()
    {
        WriteShipped(("s-1", "S1", "drone"));
        bool session = false;
        var player = new FakePlayer();
        var svc = CreateService(player, new AppSettings { RadioPlaylist = "drone" }, session: () => session);
        svc.Play();
        var first = svc.HoldForTc();
        Assert.True(player.IsPaused);
        var second = svc.HoldForTc();
        first.Dispose();
        first.Dispose();
        svc.Play();
        svc.Next();
        svc.CheckSession();
        Assert.True(player.IsPaused);
        session = true;
        second.Dispose();
        svc.CheckSession();
        Assert.True(player.IsPaused);
        session = false;
        svc.CheckSession();
        Assert.True(svc.IsPlaying);

        using (svc.HoldForTc()) svc.Pause();
        svc.CheckSession();
        Assert.True(player.IsPaused);
        svc.Play();
        using (svc.HoldForTc()) { }
        Assert.False(svc.IsPlaying);
        svc.Panic();
        svc.CheckSession();
        Assert.False(svc.IsPlaying);
    }

    [Fact]
    public void Session_pauses_radio_and_resumes_when_session_ends()
    {
        WriteShipped(("s-1", "S1", "drone"));
        bool session = false;
        var player = new FakePlayer();
        var svc = CreateService(player, new AppSettings { RadioPlaylist = "drone" }, session: () => session);

        svc.Play();
        Assert.True(svc.IsPlaying);

        session = true; svc.CheckSession();
        Assert.False(svc.IsPlaying);
        Assert.True(player.IsPaused && svc.PausedForSession);

        session = false; svc.CheckSession();
        Assert.True(svc.IsPlaying);
        Assert.False(svc.PausedForSession);
    }

    [Fact]
    public void Volume_mute_track_end_and_playback_errors_behave_as_specified()
    {
        WriteShipped(("t-1", "T1", "goon"), ("t-2", "T2", "goon"));
        var player = new FakePlayer();
        var settings = new AppSettings { RadioPlaylist = "goon" };
        int saves = 0;
        var svc = CreateService(player, settings, save: () => saves++);

        svc.Play();
        svc.SetVolume(0.5);
        Assert.Equal(0.5, settings.RadioVolume, 3);
        Assert.Equal(0.25f, player.LastGain, 3);
        svc.SaveVolume();
        Assert.Equal(1, saves);

        settings.WinterSoundsMuted = true; Assert.Equal(0f, player.LastGain, 3);
        settings.WinterSoundsMuted = false; Assert.Equal(0.25f, player.LastGain, 3);

        player.RaiseEnded();
        Assert.Equal("t-2", svc.Current?.Id);
        Assert.True(svc.IsPlaying);

        player.RaiseFailed();
        Assert.False(svc.IsPlaying);

        File.Delete(Path.Combine(_audioDir, "t-1.mp3"));
        svc.Play(svc.All.Single(t => t.Id == "t-1"));
        Assert.False(svc.IsPlaying);
        Assert.Equal("t-1", svc.Current?.Id);
    }

    [Fact]
    public void Panic_stops_radio_through_PanicSurfaces_and_never_resumes_after_session()
    {
        WriteShipped(("p-1", "P1", "drone"));
        bool session = false;
        var player = new FakePlayer();
        var svc = CreateService(player, new AppSettings { RadioPlaylist = "drone" }, session: () => session);
        using var _ = RadioService.UseInstanceForTests(svc);

        svc.Play();
        PanicSurfaces.StopAll("radio panic test", aftermathArmed: true);
        Assert.False(svc.IsPlaying);
        Assert.True(player.Muted && player.StopCount > 0);

        svc.Play();
        session = true; svc.CheckSession();
        Assert.True(svc.PausedForSession);
        PanicSurfaces.StopAll("radio panic while paused", aftermathArmed: true);
        Assert.False(svc.PausedForSession);
        session = false; svc.CheckSession();
        Assert.False(svc.IsPlaying);
    }

    /// <summary>Row B88: the panic fallback's radio step mutes the player and nothing else (the stop posts to the
    /// window's thread, so it stays with the panic pass).</summary>
    [Fact]
    public void The_panic_fallback_mutes_the_radio_without_the_stop()
    {
        WriteShipped(("f-1", "F1", "drone"));
        var player = new FakePlayer();
        var svc = CreateService(player, new AppSettings { RadioPlaylist = "drone" });   // its UI post runs inline
        using var _ = RadioService.UseInstanceForTests(svc);

        svc.Play();
        var stopsBefore = player.StopCount;
        RadioService.MuteForPanic();
        Assert.True(player.Muted);
        Assert.Equal(stopsBefore, player.StopCount);   // no Stop: nothing went through the UI post
        Assert.True(svc.IsPlaying);
    }

    [Fact]
    public void App_exit_stops_and_disposes_radio_before_libvlc_shutdown()
    {
        WriteShipped(("e-1", "E1", "drone"));
        var player = new FakePlayer();
        var svc = CreateService(player, new AppSettings { RadioPlaylist = "drone" });
        using var _ = RadioService.UseInstanceForTests(svc);

        svc.Play();
        App.StopRadioOnExit();
        Assert.False(svc.IsPlaying);
        Assert.True(player.Disposed && player.ReleaseNowCalled);

        var appSrc = File.ReadAllText(Path.Combine(ConditioningControlPanel.Tests.SourceRoots.RepoRoot, "CCP.Avalonia", "App.axaml.cs"));
        var exitBody = appSrc[appSrc.IndexOf("private void OnDesktopExit", StringComparison.Ordinal)..];
        var radioIdx = exitBody.IndexOf("StopRadioOnExit()", StringComparison.Ordinal);
        var vlcIdx = exitBody.IndexOf("Platform.LibVlcAudio.Instance?.Shutdown()", StringComparison.Ordinal);
        Assert.True(radioIdx > 0 && radioIdx < vlcIdx, "OnDesktopExit must call StopRadioOnExit() before LibVlcAudio shutdown");
    }

    // 7.4.10: the T&C Christmas switch rides on the same manifest, apart from the winter block.

    [Fact]
    public async Task The_wired_radio_hands_the_tc_block_to_its_own_sink_cached_first_then_fresh()
    {
        WriteShipped(("bambi-1", "Bambi One", "bimbo"));
        Directory.CreateDirectory(Path.Combine(_userData, "radio"));
        File.WriteAllText(Path.Combine(_userData, "radio", "radio.json"), "{\"tc\":{\"christmas\":\"off\"},\"tracks\":[]}");
        var fresh = "{\"winter\":{\"on\":true,\"from\":\"2026-12-15\",\"to\":\"2027-01-06\"},\"tc\":{\"christmas\":\"on\"},\"tracks\":[]}";
        var seen = new List<TcChristmas>();
        var winter = new List<(bool On, DateTime? From, DateTime? To)>();

        var svc = CreateService(new FakePlayer(), new AppSettings { RadioAutoStart = false }, fetchText: _ => Task.FromResult<string?>(fresh));
        RadioService.WireTcSeason(svc, seen.Add);
        RadioService.WireSeason(svc, (on, from, to) => winter.Add((on, from, to)));
        svc.EnsureStarted();
        await svc.WaitForPendingWorkAsync();

        Assert.Equal(new[] { TcChristmas.Off, TcChristmas.On }, seen);
        Assert.Equal(TcChristmas.On, svc.TcChristmas);
        // the winter block reads as before and is not moved by the tc block
        Assert.Equal((true, (DateTime?)new DateTime(2026, 12, 15), (DateTime?)new DateTime(2027, 1, 6)), Assert.Single(winter));

        // wired late: the word already held is replayed at once
        var late = new List<TcChristmas>();
        RadioService.WireTcSeason(svc, late.Add);
        Assert.Equal(TcChristmas.On, Assert.Single(late));
    }

    [Fact]
    public async Task A_fresh_manifest_without_the_block_hands_the_dates_back_to_the_game()
    {
        Directory.CreateDirectory(Path.Combine(_userData, "radio"));
        File.WriteAllText(Path.Combine(_userData, "radio", "radio.json"), "{\"tc\":{\"christmas\":\"on\"},\"tracks\":[]}");
        var svc = CreateService(new FakePlayer(), new AppSettings { RadioAutoStart = false },
            fetchText: _ => Task.FromResult<string?>("{\"winter\":{\"on\":true}}"));
        var seen = new List<TcChristmas>();
        RadioService.WireTcSeason(svc, seen.Add);
        svc.EnsureStarted();
        await svc.WaitForPendingWorkAsync();
        Assert.Equal(new[] { TcChristmas.On, TcChristmas.Unset }, seen);
    }

    [Fact]
    public async Task A_manifest_with_only_the_tc_block_is_dropped_like_any_file_without_tracks_or_winter()
    {
        // The T&C block rides the full manifest. A file that carries nothing else is an upload slip: keeping it would
        // write it over the cached good copy and lose the radio's remote tracks and the winter block at the next start.
        var svc = CreateService(new FakePlayer(), new AppSettings { RadioAutoStart = false },
            fetchText: _ => Task.FromResult<string?>("{\"tc\":{\"christmas\":\"off\"}}"));
        svc.EnsureStarted();
        await svc.WaitForPendingWorkAsync();
        Assert.Equal(TcChristmas.Unset, svc.TcChristmas);
        Assert.False(File.Exists(Path.Combine(_userData, "radio", "radio.json")));
        Assert.Null(svc.Winter);
    }

    [Fact]
    public async Task No_network_offline_or_junk_leaves_the_tc_word_unset()
    {
        var failing = CreateService(new FakePlayer(), new AppSettings { RadioAutoStart = false },
            fetchText: _ => throw new HttpRequestException("refused"));
        var seen = new List<TcChristmas>();
        RadioService.WireTcSeason(failing, seen.Add);
        failing.EnsureStarted();
        await failing.WaitForPendingWorkAsync();
        Assert.Equal(TcChristmas.Unset, failing.TcChristmas);
        Assert.All(seen, v => Assert.Equal(TcChristmas.Unset, v));

        var asked = 0;
        var offline = CreateService(new FakePlayer(), new AppSettings { RadioAutoStart = false, OfflineMode = true },
            fetchText: _ => { asked++; return Task.FromResult<string?>("{\"tc\":{\"christmas\":\"on\"}}"); });
        offline.EnsureStarted();
        await offline.WaitForPendingWorkAsync();
        offline.RefreshManifestIfStale();
        Assert.Equal(0, asked);
        Assert.Equal(TcChristmas.Unset, offline.TcChristmas);

        var junk = CreateService(new FakePlayer(), new AppSettings { RadioAutoStart = false },
            fetchText: _ => Task.FromResult<string?>("<html>502</html>"));
        junk.EnsureStarted();
        await junk.WaitForPendingWorkAsync();
        Assert.Equal(TcChristmas.Unset, junk.TcChristmas);
        Assert.False(File.Exists(Path.Combine(_userData, "radio", "radio.json")));
    }

    [Fact]
    public async Task The_tc_open_asks_the_same_fetch_again_at_most_every_30_minutes()
    {
        var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        var asked = 0;
        const string winter = "\"winter\":{\"on\":true,\"from\":\"2026-12-15\",\"to\":\"2027-01-06\"},";
        var answer = "{" + winter + "\"tc\":{\"christmas\":\"on\"}}";
        var svc = CreateService(new FakePlayer(), new AppSettings { RadioAutoStart = false },
            fetchText: url => { asked++; Assert.Equal(RadioCatalog.ManifestUrl, url); return Task.FromResult<string?>(answer); },
            utcNow: () => now);

        svc.RefreshManifestIfStale();   // never before the title bar started the radio
        Assert.Equal(0, asked);

        svc.EnsureStarted();
        await svc.WaitForPendingWorkAsync();
        Assert.Equal(1, asked);
        Assert.Equal(TcChristmas.On, svc.TcChristmas);

        now = now.AddMinutes(29);
        svc.RefreshManifestIfStale();
        await svc.WaitForPendingWorkAsync();
        Assert.Equal(1, asked);

        answer = "{" + winter + "\"tc\":{\"christmas\":\"off\"}}";
        now = now.AddMinutes(1);
        svc.RefreshManifestIfStale();
        await svc.WaitForPendingWorkAsync();
        Assert.Equal(2, asked);
        Assert.Equal(TcChristmas.Off, svc.TcChristmas);

        // the static door only reaches a radio that exists
        using (RadioService.UseInstanceForTests(svc))
        {
            now = now.AddMinutes(31);
            RadioService.RefreshManifestIfCreated();
            await svc.WaitForPendingWorkAsync();
            Assert.Equal(3, asked);
        }
    }

    // ---- WPF main #6819 port: "Quiet other audio during mandatory videos" (VideoAudioQuiet) ----

    private RadioService PlayingRadio(FakePlayer player, Func<bool>? session = null)
    {
        WriteShipped(("bambi-1", "Bambi One", "bimbo"));
        var svc = CreateService(player, new AppSettings { RadioAutoStart = true, RadioVolume = 1.0 }, session: session);
        svc.EnsureStarted();
        Assert.True(svc.IsPlaying);
        return svc;
    }

    [Fact]
    public void A_mandatory_video_pauses_the_radio_and_its_end_resumes_it()
    {
        var player = new FakePlayer();
        var svc = PlayingRadio(player);
        svc.QuietForVideo(ConditioningControlPanel.Services.Audio.VideoQuietMode.Pause);
        Assert.False(svc.IsPlaying);
        Assert.True(player.IsPaused);
        svc.RestoreAfterVideo(resume: true);
        Assert.True(svc.IsPlaying);
    }

    [Fact]
    public void Lower_drops_the_radio_to_a_fifth_of_its_gain_and_puts_it_back()
    {
        var player = new FakePlayer();
        var svc = PlayingRadio(player);
        var full = player.LastGain;
        svc.QuietForVideo(ConditioningControlPanel.Services.Audio.VideoQuietMode.Lower);
        Assert.True(svc.IsPlaying);
        Assert.Equal(full * ConditioningControlPanel.Services.Audio.VideoAudioQuiet.LowerGain, player.LastGain, 3);
        svc.RestoreAfterVideo(resume: true);
        Assert.Equal(full, player.LastGain, 3);
    }

    [Fact]
    public void The_players_own_pause_during_the_video_wins_and_a_panic_restore_never_resumes()
    {
        var mine = new FakePlayer();
        var svc = PlayingRadio(mine);
        svc.QuietForVideo(ConditioningControlPanel.Services.Audio.VideoQuietMode.Pause);
        svc.Pause();   // the player's choice during the video
        svc.RestoreAfterVideo(resume: true);
        Assert.False(svc.IsPlaying);

        svc.Play();
        Assert.True(svc.IsPlaying);
        svc.QuietForVideo(ConditioningControlPanel.Services.Audio.VideoQuietMode.Pause);
        svc.RestoreAfterVideo(resume: false);   // ForceCleanup: panic is never undone by a restore
        Assert.False(svc.IsPlaying);
    }

    [Fact]
    public void A_radio_that_was_off_stays_off_after_the_video()
    {
        WriteShipped(("bambi-1", "Bambi One", "bimbo"));
        var svc = CreateService(new FakePlayer(), new AppSettings { RadioAutoStart = false });
        svc.EnsureStarted();
        svc.QuietForVideo(ConditioningControlPanel.Services.Audio.VideoQuietMode.Pause);
        svc.RestoreAfterVideo(resume: true);
        Assert.False(svc.IsPlaying);
    }

    [Fact]
    public void A_session_running_when_the_video_ends_keeps_the_radio_paused_for_the_session()
    {
        var session = false;
        var svc = PlayingRadio(new FakePlayer(), () => session);
        svc.QuietForVideo(ConditioningControlPanel.Services.Audio.VideoQuietMode.Pause);
        session = true;
        svc.RestoreAfterVideo(resume: true);
        Assert.False(svc.IsPlaying);
        Assert.True(svc.PausedForSession);
    }
}
