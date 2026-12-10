using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CCP.Core.Vr;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Vr;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// The WPF side of the CCP home bridge (lane HOOK, C:/wt-vr-kit/ccp/BRIEF-BRIDGE.md): what the bridge
/// reads from the app (answered as the kit servers read settings.json), the open-page reader that takes
/// the video address from the in-app browser, and the bridge host (one start, one stop; WHEN it runs is
/// VrBridgeLifeTests). No network and no listener: the bridge itself is a fake here.
/// </summary>
public class VrBridgeHookTests
{
    // ---------------------------------------------------------------- the sources

    [Fact]
    public void Media_settings_read_as_the_kit_reads_them()
    {
        Assert.Equal(new VrMediaSettings("local", false, false), VrBridgeSources.MediaSettingsFrom(null));

        var s = new AppSettings { MediaSource = "mixed", OfflineMode = true };
        s.FypOnlineConsented = true;   // either consent counts (AppSettings.HasRemoteMediaConsent)
        Assert.Equal(new VrMediaSettings("mixed", true, true), VrBridgeSources.MediaSettingsFrom(s));

        var t = new AppSettings { MediaSource = "online" };
        t.RemoteMediaConsented = true;
        t.FypOnlineConsented = false;
        Assert.Equal(new VrMediaSettings("online", true, false), VrBridgeSources.MediaSettingsFrom(t));

        var u = new AppSettings { MediaSource = "sideways" };   // the setter keeps it to the three words
        u.RemoteMediaConsented = false;
        u.FypOnlineConsented = false;
        Assert.Equal(new VrMediaSettings("local", false, false), VrBridgeSources.MediaSettingsFrom(u));
    }

    [Fact]
    public void Only_the_phrases_switched_on_go_to_the_headset_in_pool_order()
    {
        var pool = new Dictionary<string, bool>
        {
            ["GOOD GIRL"] = true, ["OFF ONE"] = false, ["  "] = true, ["DROP"] = true,
        };
        Assert.Equal(new[] { "GOOD GIRL", "DROP" }, VrBridgeSources.ActivePhrases(pool));
        Assert.Empty(VrBridgeSources.ActivePhrases(null));
    }

    [Fact]
    public void Own_files_keep_their_kind_and_a_big_library_is_cut_keeping_the_ratio()
    {
        var pool = Enumerable.Range(0, 30).Select(i => ($"C:/m/images/{i}.jpg", $"images/{i}.jpg", 10L, true))
            .Concat(Enumerable.Range(0, 10).Select(i => ($"C:/m/videos/{i}.mp4", $"videos/{i}.mp4", 10L, false)))
            .ToList();

        var all = VrBridgeSources.OwnFilesFrom(pool, 5000, new Random(1));
        Assert.Equal(40, all.Count);
        Assert.Equal(30, all.Count(f => f.Kind == VrOwnKind.Image));
        Assert.Contains(all, f => f.FullPath == "C:/m/videos/3.mp4" && f.Kind == VrOwnKind.Video);

        var cut = VrBridgeSources.OwnFilesFrom(pool, 8, new Random(1));
        Assert.Equal(8, cut.Count);
        Assert.Equal(6, cut.Count(f => f.Kind == VrOwnKind.Image));
        Assert.Equal(2, cut.Count(f => f.Kind == VrOwnKind.Video));
        Assert.Equal(cut.Count, cut.Select(f => f.FullPath).Distinct().Count());
    }

    [Fact]
    public void Unticked_files_never_reach_the_bridge_because_the_pool_is_the_active_one()
    {
        // The default pool is DtrhAssetManifest.EnumerateActive, the same walk the DtRH manifest and the
        // transfer planner use (DisabledAssetPaths honoured there); the sources never walk a folder themselves.
        var src = new VrBridgeSources((_, _) => Task.FromResult<VrVideoInfo?>(null))
        {
            OwnPool = () => new[] { ("C:/m/images/a.png", "images/a.png", 1L, true) },
        };
        Assert.Single(src.GetOwnFiles());
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "Services", "Vr", "VrBridgeSources.cs"));
        Assert.Contains("Chaos.DtrhAssetManifest.EnumerateActive", text);
        Assert.DoesNotContain("Directory.Enumerate", text);
    }

    [Fact]
    public void The_stats_file_goes_as_is_only_when_it_is_json()
    {
        var dir = Directory.CreateTempSubdirectory("vr-hook-stats").FullName;
        try
        {
            var path = Path.Combine(dir, "fyp_stats.json");
            Assert.Null(VrBridgeSources.ReadStatsFile(path));
            File.WriteAllText(path, "{\"seen\":{\"a\":3}}");
            Assert.Equal("{\"seen\":{\"a\":3}}", VrBridgeSources.ReadStatsFile(path));
            File.WriteAllText(path, "{\"seen\":");
            Assert.Null(VrBridgeSources.ReadStatsFile(path));

            var src = new VrBridgeSources((_, _) => Task.FromResult<VrVideoInfo?>(null)) { StatsPath = () => path };
            Assert.Null(src.GetFypStatsJson());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_resolve_refuses_a_non_numeric_id_and_swallows_a_resolver_failure()
    {
        var calls = 0;
        var src = new VrBridgeSources((_, _) => { calls++; throw new InvalidOperationException("browser gone"); });
        Assert.Null(await src.ResolveVideoAsync("../etc", CancellationToken.None));
        Assert.Equal(0, calls);
        Assert.Null(await src.ResolveVideoAsync("107110", CancellationToken.None));
        Assert.Equal(1, calls);
    }

    // ---------------------------------------------------------------- posters (lane POSTER)

    private const string Thumb = "https://lxv.supabase.co/storage/v1/object/public/enhancements/thumbnails/a.jpg";

    [Fact]
    public async Task A_poster_is_the_index_thumbnail_and_never_opens_the_page()
    {
        var resolves = 0;
        var lookups = 0;
        var src = new VrBridgeSources((_, _) => { resolves++; return Task.FromResult<VrVideoInfo?>(null); })
        {
            IndexThumbnail = id => id == "107110" ? Thumb : null,
            CatalogueLookup = (_, _) => { lookups++; return Task.FromResult<(string?, string?)>((null, null)); },
        };
        IVrBridgeSources asBridge = src;   // the bridge calls it through the contract
        Assert.Equal(Thumb, (await asBridge.GetPosterUrlAsync("107110", CancellationToken.None))!.AbsoluteUri);
        Assert.Equal(0, lookups);
        Assert.Equal(0, resolves);
    }

    [Fact]
    public async Task With_no_index_thumbnail_the_catalogue_is_asked_once_per_id_and_never_the_page()
    {
        var resolves = 0;
        var lookups = new List<string>();
        var src = new VrBridgeSources((_, _) => { resolves++; return Task.FromResult<VrVideoInfo?>(null); })
        {
            IndexThumbnail = id => id == "2" ? "   " : null,   // a blank thumbnail in the cache file reads as none
            CatalogueLookup = (id, _) =>
            {
                lock (lookups) lookups.Add(id);
                return Task.FromResult<(string?, string?)>(id switch
                {
                    "1" => ("T", Thumb),
                    "2" => ("T", "http://plain.example/a.jpg"),   // not https: none
                    _ => ("T", null),
                });
            },
        };
        Assert.Equal(Thumb, (await src.GetPosterUrlAsync("1", CancellationToken.None))!.AbsoluteUri);
        Assert.Equal(Thumb, (await src.GetPosterUrlAsync("1", CancellationToken.None))!.AbsoluteUri);
        Assert.Null(await src.GetPosterUrlAsync("2", CancellationToken.None));
        Assert.Null(await src.GetPosterUrlAsync("3", CancellationToken.None));
        Assert.Null(await src.GetPosterUrlAsync("3", CancellationToken.None));
        Assert.Null(await src.GetPosterUrlAsync("../etc", CancellationToken.None));
        Assert.Equal(new[] { "1", "2", "3" }, lookups.ToArray());
        Assert.Equal(0, resolves);
    }

    [Fact]
    public async Task A_failed_catalogue_lookup_is_asked_again_next_time()
    {
        var calls = 0;
        var src = new VrBridgeSources((_, _) => Task.FromResult<VrVideoInfo?>(null))
        {
            IndexThumbnail = _ => null,
            CatalogueLookup = (_, _) =>
            {
                if (Interlocked.Increment(ref calls) == 1) throw new System.Net.Http.HttpRequestException("offline");
                return Task.FromResult<(string?, string?)>(("T", Thumb));
            },
        };
        Assert.Null(await src.GetPosterUrlAsync("77", CancellationToken.None));
        Assert.Equal(Thumb, (await src.GetPosterUrlAsync("77", CancellationToken.None))!.AbsoluteUri);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Poster_addresses_are_absolute_https_only()
    {
        Assert.Equal(Thumb, VrBridgeSources.PosterUriOf(" " + Thumb + " ")!.AbsoluteUri);
        Assert.Null(VrBridgeSources.PosterUriOf(null));
        Assert.Null(VrBridgeSources.PosterUriOf(""));
        Assert.Null(VrBridgeSources.PosterUriOf("thumbnails/a.jpg"));
        Assert.Null(VrBridgeSources.PosterUriOf("http://lxv.supabase.co/a.jpg"));
        Assert.Null(VrBridgeSources.PosterUriOf("file:///C:/a.jpg"));
    }

    // ---------------------------------------------------------------- the open-page reader

    private static string PageAnswer(string href, params (string src, int size)[] sources) => new JObject
    {
        ["href"] = href,
        ["sources"] = new JArray(sources.Select(s => new JObject { ["src"] = s.src, ["size"] = s.size })),
        ["title"] = "A Trance Title",
        ["poster"] = "https://cdn.hypnotube.com/thumbs/107110.jpg",
        ["w"] = 1280, ["h"] = 720, ["d"] = 612.5, ["iso"] = "PT10M12S",
    }.ToString();

    [Fact]
    public void The_page_answer_becomes_the_largest_hypnotube_source()
    {
        var json = PageAnswer("https://hypnotube.com/video/a-trance-title-107110.html",
            ("https://media.hypnotube.com/v/107110_480.mp4?s=x", 480),
            ("https://media.hypnotube.com/v/107110_720.mp4?s=y", 720));
        var info = VrPageReader.Parse(json, "107110");
        Assert.NotNull(info);
        Assert.Equal("107110", info!.Id);
        Assert.Equal("https://media.hypnotube.com/v/107110_720.mp4?s=y", info.MediaUrl.AbsoluteUri);
        Assert.Equal("720", info.Label);
        Assert.Equal("A Trance Title", info.Title);
        Assert.Equal(612.5, info.DurationS);
        Assert.Equal(1280, info.Width);
        Assert.Equal(720, info.Height);
        Assert.Equal("https://cdn.hypnotube.com/thumbs/107110.jpg", info.PosterUrl!.AbsoluteUri);
        Assert.Equal("https://hypnotube.com/video/a-trance-title-107110.html", info.PageUrl!.AbsoluteUri);
    }

    [Fact]
    public void The_reader_refuses_another_page_and_any_address_off_hypnotube()
    {
        var other = PageAnswer("https://hypnotube.com/video/other-99.html", ("https://media.hypnotube.com/v/99.mp4", 720));
        Assert.Null(VrPageReader.Parse(other, "107110"));

        var href = "https://hypnotube.com/video/video-107110.html";
        Assert.Null(VrPageReader.Parse(PageAnswer(href, ("http://media.hypnotube.com/v/1.mp4", 720)), "107110"));
        Assert.Null(VrPageReader.Parse(PageAnswer(href, ("https://evil.example/hypnotube.com.mp4", 720)), "107110"));
        Assert.Null(VrPageReader.Parse(PageAnswer(href, ("https://hypnotube.com.evil.example/v.mp4", 720)), "107110"));
        Assert.Null(VrPageReader.Parse(PageAnswer(href, ("https://user@media.hypnotube.com/v.mp4", 720)), "107110"));
        Assert.Null(VrPageReader.Parse(PageAnswer(href, ("https://media.hypnotube.com:8443/v.mp4", 720)), "107110"));
        Assert.Null(VrPageReader.Parse(PageAnswer(href, ("https://192.168.1.1/v.mp4", 720)), "107110"));
        Assert.Null(VrPageReader.Parse("null", "107110"));
        Assert.Null(VrPageReader.Parse("{not json", "107110"));

        // A bad poster is dropped, the video still goes.
        var o = JObject.Parse(PageAnswer(href, ("https://media.hypnotube.com/v/1.mp4", 720)));
        o["poster"] = "https://tracker.example/p.jpg";
        var info = VrPageReader.Parse(o.ToString(), "107110");
        Assert.NotNull(info);
        Assert.Null(info!.PosterUrl);
    }

    [Fact]
    public void A_missing_duration_falls_back_to_the_page_iso_duration_and_size_can_be_unknown()
    {
        var o = JObject.Parse(PageAnswer("https://hypnotube.com/video/video-5.html", ("https://media.hypnotube.com/5.mp4", 0)));
        o["d"] = null; o["w"] = 0; o["h"] = 0;
        var info = VrPageReader.Parse(o.ToString(), "5")!;
        Assert.Equal(612, info.DurationS);
        Assert.Equal("", info.Label);
        Assert.False(VrPageReader.HasSize(info));
        Assert.Equal(3723, VrPageReader.IsoSeconds("PT1H2M3S"));
        Assert.Equal(0, VrPageReader.IsoSeconds("ten minutes"));
    }

    [Fact]
    public void The_page_address_is_the_kits_slugged_form()
    {
        var url = VrPageReader.PageUrlFor("107110");
        Assert.Equal("https://hypnotube.com/video/video-107110.html", url);
        Assert.Equal("107110", ConditioningControlPanel.Helpers.HtUrlHelper.TryExtractHtVideoId(url));
    }

    [Fact]
    public async Task The_wait_polls_until_the_source_shows_and_then_briefly_for_the_size()
    {
        var clock = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var href = "https://hypnotube.com/video/video-7.html";
        var full = PageAnswer(href, ("https://media.hypnotube.com/7.mp4", 720));
        var noSize = JObject.Parse(full); noSize["w"] = 0; noSize["h"] = 0;
        var answers = new Queue<string?>(new[] { null, "null", noSize.ToString(), full });
        var reads = 0;
        Task<string?> Read(CancellationToken _) { reads++; clock += TimeSpan.FromMilliseconds(400); return Task.FromResult(answers.Count > 0 ? answers.Dequeue() : full); }

        var info = await VrPageReader.WaitAsync(Read, "7", TimeSpan.FromSeconds(25), TimeSpan.Zero, CancellationToken.None, () => clock);
        Assert.NotNull(info);
        Assert.Equal(1280, info!.Width);
        Assert.Equal(4, reads);
    }

    [Fact]
    public async Task The_wait_gives_up_with_null_when_the_page_never_shows_a_source()
    {
        var clock = DateTime.UtcNow;
        Task<string?> Read(CancellationToken _) { clock += TimeSpan.FromSeconds(1); return Task.FromResult<string?>("null"); }
        var info = await VrPageReader.WaitAsync(Read, "7", TimeSpan.FromSeconds(5), TimeSpan.Zero, CancellationToken.None, () => clock);
        Assert.Null(info);
    }

    [Fact]
    public void The_page_script_pauses_and_mutes_the_player_and_only_reads()
    {
        var s = VrPageReader.Script;
        Assert.Contains("v.pause()", s);
        Assert.Contains("v.muted = true", s);
        Assert.Contains("plyr_player", s);
        foreach (var banned in new[] { "fetch(", "XMLHttpRequest", "location.href =", "location.assign", ".remove()", "display", "visibility" })
            Assert.DoesNotContain(banned, s);
    }

    [Fact]
    public void The_browser_hook_shows_the_page_in_the_vr_page_panel_and_never_hides_it()
    {
        // Owner decision 2026-12-10 ("Show it inside the VR page"): the page shows in the VR page's panel, visible and
        // muted; VrVideoPagePanelTests holds the panel's own rules. The hook may READ a minimised window (VR first: a pick
        // made in the headset then shows as a toast), never minimise or hide anything itself.
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "MainWindow", "MainWindow.Vr.Bridge.cs"));
        Assert.Contains("view.ShowVideoPage(page)", text);
        var panel = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "Controls", "VrVideoPageView.cs"));
        Assert.Contains("IsMuted = true", panel);
        foreach (var banned in new[] { "WindowState = WindowState.Minimized", ".Hide()", "Visibility.Collapsed", "Visibility.Hidden", "new WebView2", "CoreWebView2Environment", "HttpClient", "NavigateToUrlInBrowser(" })
            Assert.DoesNotContain(banned, text);
    }

    // ---------------------------------------------------------------- the lifecycle

    private sealed class FakeRun : IVrBridgeRun
    {
        public static int Made;
        public bool Disposed;
        public Uri BaseUrl { get; } = new("https://192.168.1.20:47820/");
        public string Token { get; } = "tok-" + Interlocked.Increment(ref Made) + "-abcdefghijklmnopqrstuvwxyz012345";
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }

    private static (VrBridgeHost Host, List<FakeRun> Runs) FakeHost(Func<Task>? gate = null)
    {
        var runs = new List<FakeRun>();
        var host = new VrBridgeHost(async _ =>
        {
            if (gate != null) await gate();
            var r = new FakeRun();
            lock (runs) runs.Add(r);
            return r;
        });
        return (host, runs);
    }

    private static async Task WaitFor(Func<bool> cond)
    {
        for (var i = 0; i < 200 && !cond(); i++) await Task.Delay(10);
        Assert.True(cond());
    }

    [Fact]
    public async Task A_second_send_reuses_the_running_bridge_and_a_stop_closes_it()
    {
        var (host, runs) = FakeHost();
        var stopped = 0;
        host.Stopped += () => Interlocked.Increment(ref stopped);

        var a = await host.EnsureStartedAsync();
        var b = await host.EnsureStartedAsync();
        Assert.NotNull(a);
        Assert.Equal(a, b);
        Assert.Single(runs);
        Assert.True(host.Running);

        host.Stop("panic");
        Assert.False(host.Running);
        await WaitFor(() => runs[0].Disposed && Volatile.Read(ref stopped) == 1);

        var c = await host.EnsureStartedAsync();
        Assert.NotEqual(a!.Token, c!.Token);   // a fresh token per start
        Assert.Equal(2, runs.Count);
    }

    [Fact]
    public async Task A_stop_while_the_bridge_is_starting_means_it_never_opens()
    {
        var release = new TaskCompletionSource();
        var (host, runs) = FakeHost(() => release.Task);
        var starting = host.EnsureStartedAsync();
        await WaitFor(() => !starting.IsCompleted);
        host.Stop("lockdown");
        release.SetResult();
        Assert.Null(await starting);
        Assert.False(host.Running);
        Assert.True(runs.Single().Disposed);
    }

    [Fact]
    public async Task Concurrent_sends_start_one_bridge()
    {
        var release = new TaskCompletionSource();
        var (host, runs) = FakeHost(() => release.Task);
        var all = Enumerable.Range(0, 5).Select(_ => host.EnsureStartedAsync()).ToList();
        release.SetResult();
        var links = await Task.WhenAll(all);
        Assert.Single(runs);
        Assert.All(links, l => Assert.Equal(links[0], l));
    }

    [Fact]
    public async Task A_bridge_that_cannot_start_answers_null_and_is_tried_again_next_time()
    {
        var tries = 0;
        var host = new VrBridgeHost(_ =>
        {
            tries++;
            if (tries == 1) throw new IOException("no private address");
            return Task.FromResult<IVrBridgeRun>(new FakeRun());
        });
        Assert.Null(await host.EnsureStartedAsync());
        Assert.False(host.Running);
        Assert.NotNull(await host.EnsureStartedAsync());
        Assert.Equal(2, tries);
        Assert.Equal(VrBridgeFailure.None, host.LastFailure);
    }

    [Fact]
    public async Task A_pc_with_no_lan_address_is_named_on_the_page_and_never_crashes_the_send()
    {
        // CCP.Core's StartAsync throws InvalidOperationException when the PC has no private LAN address.
        var noLan = new VrBridgeHost(_ => throw new InvalidOperationException("no private LAN address on this PC"));
        Assert.Null(await noLan.EnsureStartedAsync());
        Assert.Equal(VrBridgeFailure.NoLanAddress, noLan.LastFailure);
        Assert.Equal("vr_bridge_no_lan", MainWindow.BridgeFailureKey(noLan));

        var broken = new VrBridgeHost(_ => throw new System.Security.Cryptography.CryptographicException("cert"));
        Assert.Null(await broken.EnsureStartedAsync());
        Assert.Equal(VrBridgeFailure.Other, broken.LastFailure);
        Assert.Equal("vr_bridge_failed", MainWindow.BridgeFailureKey(broken));

        var (fine, _) = FakeHost();
        await fine.EnsureStartedAsync();
        Assert.Null(MainWindow.BridgeFailureKey(fine));
        Assert.Null(MainWindow.BridgeFailureKey(null));

        // The send still goes out, without the bridge field.
        var vr = ServiceWith(noLan, signedIn: true);
        var intent = await vr.WithBridgeAsync(VrIntent.Drift(null, false), CancellationToken.None);
        Assert.Null(intent.ToJson()["bridge"]);

        var en = File.ReadAllText(Path.Combine(RepoRoot(), "ConditioningControlPanel", "Localization", "Languages", "en.json"));
        foreach (var key in new[] { "vr_bridge_no_lan", "vr_bridge_failed" }) Assert.Contains($"\"{key}\"", en);
    }

    [Fact]
    public void Exit_waits_for_the_bridge_to_close()
    {
        var (host, runs) = FakeHost();
        host.EnsureStartedAsync().GetAwaiter().GetResult();
        host.StopNow("exit", TimeSpan.FromSeconds(2));
        Assert.True(runs.Single().Disposed);
        Assert.False(host.Running);
    }

    private static VrService ServiceWith(VrBridgeHost host, bool signedIn)
    {
        // No test reaches the network: a signed call is answered here.
        var client = new VrRemoteClient { Credential = () => signedIn ? ("token", "uid") : null,
                                          Transport = (_, _, _) => Task.FromResult(new VrResult(VrOutcome.Ok)) };
        var index = new VrIndexService(Path.Combine(Path.GetTempPath(), "vr-hook-" + Guid.NewGuid().ToString("N"), "index.json"));
        return new VrService(client, index) { Bridge = host };
    }

    [Fact]
    public async Task A_send_starts_the_bridge_and_the_intent_carries_its_address_and_token()
    {
        var (host, runs) = FakeHost();
        var vr = ServiceWith(host, signedIn: true);
        var intent = await vr.WithBridgeAsync(VrIntent.Session("107110", "plain", null, false, "T"), CancellationToken.None);

        Assert.True(host.Running);
        var o = intent.ToJson();
        Assert.Equal("https://192.168.1.20:47820/", (string?)o["bridge"]!["url"]);
        Assert.Equal(runs.Single().Token, (string?)o["bridge"]!["token"]);
        Assert.Equal(new[] { "token", "url" }, ((JObject)o["bridge"]!).Properties().Select(p => p.Name).OrderBy(n => n));
    }

    [Fact]
    public async Task Nobody_signed_in_means_no_bridge_and_no_bridge_field()
    {
        var (host, runs) = FakeHost();
        var vr = ServiceWith(host, signedIn: false);
        var intent = await vr.WithBridgeAsync(VrIntent.Drift(null, false), CancellationToken.None);
        Assert.False(host.Running);
        Assert.Empty(runs);
        Assert.Null(intent.ToJson()["bridge"]);
    }

    [Fact]
    public async Task Every_stop_sign_out_and_exit_close_the_bridge()
    {
        foreach (var close in new Action<VrService>[]
                 {
                     vr => vr.StopFor(VrWire.StopPanic),      // GameSurfaces "vr" close
                     vr => vr.StopFor(VrWire.StopLockdown),   // LockdownActivated
                     vr => vr.SignedOut(),                    // MainWindow.ClearAccountData
                     vr => vr.Shutdown(),                     // App.OnExit
                 })
        {
            var (host, runs) = FakeHost();
            var vr = ServiceWith(host, signedIn: false);   // no server call: nothing was sent, nothing paired
            await host.EnsureStartedAsync();
            close(vr);
            Assert.False(host.Running);
            await WaitFor(() => runs.Single().Disposed);
        }
    }

    [Fact]
    public void The_app_wires_the_bridge_to_sign_out_exit_and_the_browser()
    {
        var root = RepoRoot();
        var app = File.ReadAllText(Path.Combine(root, "ConditioningControlPanel", "App.xaml.cs"));
        Assert.Contains("VrBridgeHost.CreateDefault(", app);
        Assert.Contains("mw.ResolveVrVideoAsync(id, ct)", app);
        Assert.Contains("Vr?.Shutdown()", app);
        var login = File.ReadAllText(Path.Combine(root, "ConditioningControlPanel", "MainWindow", "MainWindow.Login.cs"));
        Assert.Contains("App.Vr?.SignedOut()", login);
        Assert.Equal(new[] { "https://app.cclabs.app" }, VrBridgeHost.SiteOrigins);
    }

#if DEBUG
    // ---------------------------------------------------------------- DEBUG-only kit switches

    [Fact]
    public void Debug_base_url_takes_loopback_http_with_a_port_or_https_only()
    {
        Assert.Equal("http://127.0.0.1:8962", VrWire.DebugBaseUrl("http://127.0.0.1:8962"));
        Assert.Equal("http://127.0.0.1:8962", VrWire.DebugBaseUrl(" http://127.0.0.1:8962/ "));
        Assert.Equal("https://192.168.1.204", VrWire.DebugBaseUrl("https://192.168.1.204/"));
        Assert.Null(VrWire.DebugBaseUrl(null));
        Assert.Null(VrWire.DebugBaseUrl(""));
        Assert.Null(VrWire.DebugBaseUrl("http://127.0.0.1"));            // no port
        Assert.Null(VrWire.DebugBaseUrl("http://192.168.1.204:8962"));   // plain http off loopback
        Assert.Null(VrWire.DebugBaseUrl("http://localhost:8962"));
        Assert.Null(VrWire.DebugBaseUrl("https://x.test/api"));          // a path
        Assert.Null(VrWire.DebugBaseUrl("https://u:p@x.test"));
        Assert.Null(VrWire.DebugBaseUrl("ftp://127.0.0.1:21"));
        Assert.Null(VrWire.DebugBaseUrl("not a url"));
    }

    [Fact]
    public void Debug_extra_origins_add_bare_https_origins_after_the_site()
    {
        Assert.Equal(new[] { "https://app.cclabs.app" }, VrBridgeHost.WithExtraOrigins(VrBridgeHost.SiteOrigins, null));
        Assert.Equal(new[] { "https://app.cclabs.app", "https://192.168.1.204", "https://192.168.1.204:8443" },
            VrBridgeHost.WithExtraOrigins(VrBridgeHost.SiteOrigins,
                " https://192.168.1.204 , https://192.168.1.204/,http://192.168.1.9,https://x.test/path,https://192.168.1.204:8443,,https://app.cclabs.app"));
        Assert.Equal(new[] { "https://app.cclabs.app" }, VrBridgeHost.SiteOrigins);   // the site list itself never changes
    }
#endif

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ConditioningControlPanel.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
