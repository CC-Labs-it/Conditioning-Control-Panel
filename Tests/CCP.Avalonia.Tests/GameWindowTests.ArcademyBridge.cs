using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Fyp.Online;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    private static void Settle(Task? task)
    {
        Assert.NotNull(task);
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!task!.IsCompleted && DateTime.UtcNow < until) Dispatcher.UIThread.RunJobs();
        Dispatcher.UIThread.RunJobs();
        Assert.True(task.IsCompleted);
    }

    // WPF ArcademyHostService.cs:5063-5185: local piles are sampled from the library, deselected files left out.
    [Fact]
    public void Arcademy_LocalSampleServesTheActiveLibraryOnly() => Run((_, _) =>
    {
        var lib = Directory.CreateTempSubdirectory("arc-local-").FullName;
        var s = CoreSettings.Current;
        var old = (CorePaths.EffectiveAssetsProvider, s.DisabledAssetPaths.ToHashSet(), s.MediaSource);
        var w = new GameWindow(GameWindow.Games["arcademy"]);
        var frames = new List<JObject>(); w.Posted += json => frames.Add(JObject.Parse(json));
        try
        {
            Directory.CreateDirectory(Path.Combine(lib, "images", "pile"));
            Directory.CreateDirectory(Path.Combine(lib, "videos"));
            File.WriteAllBytes(Path.Combine(lib, "images", "pile", "a.png"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(lib, "images", "off.png"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(lib, "videos", "v.mp4"), new byte[] { 1 });
            CorePaths.EffectiveAssetsProvider = () => lib;
            s.DisabledAssetPaths = new() { "images/off.png" };
            s.MediaSource = "local";   // local piles are not gated on remote media
            w.HandleMessage("{\"type\":\"local-sample-request\",\"reqId\":\"r1\",\"kind\":\"still\",\"count\":8,\"tag\":\"Target!\"}");
            Settle(w.ArcademyLastLocalSample);
            var still = frames.Last(f => (string?)f["reqId"] == "r1");
            Assert.Equal("assets", (string?)still["type"]); Assert.True((bool?)still["done"]); Assert.Equal("target", (string?)still["tag"]);
            var row = Assert.Single((JArray)still["urls"]!);
            Assert.EndsWith("/ccp.assets/images/pile/a.png", (string?)row["url"]);
            Assert.Equal(("still", "image/png", "images/pile"), ((string?)row["kind"], (string?)row["mime"], (string?)row["src"]));
            w.HandleMessage("{\"type\":\"local-sample-request\",\"reqId\":\"r2\",\"kind\":\"loop\",\"folders\":[\"../..\",\"videos\"]}");
            Settle(w.ArcademyLastLocalSample);
            Assert.EndsWith("/ccp.assets/videos/v.mp4", (string?)((JArray)frames.Last()["urls"]!).Single()["url"]);
            // A path that climbs out of the library is refused, so the default roots are used.
            w.HandleMessage("{\"type\":\"local-sample-request\",\"reqId\":\"r3\",\"kind\":\"still\",\"folders\":[\"../..\"]}");
            Settle(w.ArcademyLastLocalSample);
            Assert.Single((JArray)frames.Last()["urls"]!);
        }
        finally { w.Close(); (CorePaths.EffectiveAssetsProvider, s.DisabledAssetPaths, s.MediaSource) = old; Directory.Delete(lib, true); }
    });

    // WPF ArcademyHostService.cs:1498-1511, 1533-1604: init.settings carries the folders and presets SORT's setup
    // door picks from, and the folder or preset it picks is what local-sample-request samples.
    [Fact]
    public void Arcademy_InitOffersLocalPilesThatSortCanSample() => Run((_, _) =>
    {
        var lib = Directory.CreateTempSubdirectory("arc-piles-").FullName;
        var s = CoreSettings.Current;
        var old = (CorePaths.EffectiveAssetsProvider, s.DisabledAssetPaths.ToHashSet(), s.AssetPresets.ToList());
        var w = new GameWindow(GameWindow.Games["arcademy"]);
        var frames = new List<JObject>(); w.Posted += json => frames.Add(JObject.Parse(json));
        try
        {
            Directory.CreateDirectory(Path.Combine(lib, "images", "pile", "deep"));
            Directory.CreateDirectory(Path.Combine(lib, "videos"));
            File.WriteAllBytes(Path.Combine(lib, "images", "pile", "a.png"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(lib, "images", "pile", "deep", "b.gif"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(lib, "images", "off.png"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(lib, "videos", "v.mp4"), new byte[] { 1 });
            CorePaths.EffectiveAssetsProvider = () => lib;
            s.DisabledAssetPaths = new() { "images/off.png" };
            s.AssetPresets = new() { new ConditioningControlPanel.Models.AssetPreset { Id = "p1", Name = "Mine", DisabledAssetPaths = new() { "images/pile/a.png" } } };
            w.HandleMessage("{\"type\":\"ready\"}");
            var bag = (JObject)frames.Single(f => (string?)f["type"] == "init")["settings"]!;
            var folders = ((JArray)bag["localFolders"]!).ToDictionary(f => (string)f["path"]!, f => ((int)f["gifs"]!, (int)f["stills"]!, (int)f["videos"]!));
            Assert.Equal(new[] { "images", "images/pile", "images/pile/deep", "videos" }, folders.Keys);
            Assert.Equal((1, 1, 0), folders["images"]);   // off.png is deselected, so it is not counted
            Assert.Equal((1, 1, 0), folders["images/pile"]);
            Assert.Equal((0, 0, 1), folders["videos"]);
            var preset = Assert.Single((JArray)bag["assetPresets"]!);
            Assert.Equal(("p1", "Mine"), ((string?)preset["id"], (string?)preset["name"]));
            // games/sort/setup.js:174-178 opens the local door on a preset, or on a non-root media folder plus a second one.
            Assert.Contains(folders, f => f.Key is not ("images" or "videos") && f.Value != (0, 0, 0));
            Assert.True(folders.Count(f => f.Value != (0, 0, 0)) >= 2);
            w.HandleMessage("{\"type\":\"local-sample-request\",\"reqId\":\"f\",\"kind\":\"still\",\"tag\":\"target\",\"folders\":[\"images/pile\"]}");
            Settle(w.ArcademyLastLocalSample);
            var row = Assert.Single((JArray)frames.Last(f => (string?)f["reqId"] == "f")["urls"]!);
            // Root-relative, so the page's isLocalUrl (provider/inventory.js:37) counts it as local.
            Assert.Equal(("/ccp.assets/images/pile/a.png", "images/pile"), ((string?)row["url"], (string?)row["src"]));
            w.HandleMessage("{\"type\":\"local-sample-request\",\"reqId\":\"p\",\"kind\":\"loop\",\"tag\":\"noise\",\"presetId\":\"p1\"}");
            Settle(w.ArcademyLastLocalSample);
            var urls = ((JArray)frames.Last(f => (string?)f["reqId"] == "p")["urls"]!).Select(r => ((string?)r["url"], (string?)r["src"])).OrderBy(r => r.Item1).ToArray();
            Assert.Equal(new[] { ("/ccp.assets/images/pile/deep/b.gif?ccp_preset=p1", "preset:p1"), ("/ccp.assets/videos/v.mp4?ccp_preset=p1", "preset:p1") }, urls);
            // off.png is out of the current selection but in p1's: the server serves the preset's own sample (WPF ccp.assets serves the folder).
            w.HandleMessage("{\"type\":\"local-sample-request\",\"reqId\":\"o\",\"kind\":\"still\",\"tag\":\"noise\",\"presetId\":\"p1\"}");
            Settle(w.ArcademyLastLocalSample);
            var off = (string)Assert.Single((JArray)frames.Last(f => (string?)f["reqId"] == "o")["urls"]!)["url"]!;
            Assert.Equal("/ccp.assets/images/off.png?ccp_preset=p1", off);
            var web = Directory.CreateTempSubdirectory("arc-web-").FullName;
            try
            {
                using var server = new WebAssetServer(web) { AssetsRoot = () => lib };
                using var http = new System.Net.Http.HttpClient();
                HttpStatusCode Get(string path) => http.GetAsync($"http://127.0.0.1:{server.Port}{path}&ccp_t={server.Token}").GetAwaiter().GetResult().StatusCode;
                Assert.Equal(HttpStatusCode.OK, Get(off));
                Assert.Equal(HttpStatusCode.NotFound, Get("/ccp.assets/images/off.png?x=1"));   // the current selection still holds
                Assert.Equal(HttpStatusCode.NotFound, Get("/ccp.assets/images/pile/a.png?ccp_preset=p1"));   // and p1 its own
            }
            finally { Directory.Delete(web, true); }
        }
        finally { w.Close(); (CorePaths.EffectiveAssetsProvider, s.DisabledAssetPaths, s.AssetPresets) = old; Directory.Delete(lib, true); }
    });

    // WPF ArcademyHostService.cs:1476,1617 and provider/index.js:229-232: init.settings.localAssets lists the
    // active library through this head's asset URLs; the saved bag is never given it.
    [Fact]
    public void Arcademy_InitSettingsCarryTheLocalAssetsManifest() => Run((_, _) =>
    {
        var lib = Directory.CreateTempSubdirectory("arc-manifest-").FullName;
        var s = CoreSettings.Current;
        var old = (CorePaths.EffectiveAssetsProvider, s.DisabledAssetPaths.ToHashSet(), s.ArcademySettingsJson);
        var w = new GameWindow(GameWindow.Games["arcademy"]);
        var frames = new List<JObject>(); w.Posted += json => frames.Add(JObject.Parse(json));
        try
        {
            Directory.CreateDirectory(Path.Combine(lib, "images"));
            File.WriteAllBytes(Path.Combine(lib, "images", "a b.png"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(lib, "images", "off.gif"), new byte[] { 1 });
            var webp = new byte[21]; "RIFF"u8.CopyTo(webp); "WEBPVP8X"u8.CopyTo(webp.AsSpan(8)); webp[20] = 2;   // VP8X animation flag
            File.WriteAllBytes(Path.Combine(lib, "images", "x.webp"), webp);
            CorePaths.EffectiveAssetsProvider = () => lib;
            s.DisabledAssetPaths = new() { "images/off.gif" };
            s.ArcademySettingsJson = "{\"dt_hard_mode\":true}";
            w.HandleMessage("{\"type\":\"ready\"}");
            var settings = (JObject)frames.Single(f => (string?)f["type"] == "init")["settings"]!;
            Assert.True((bool?)settings["dt_hard_mode"]);
            Assert.Equal("/ccp.assets/images/x.webp#.gif", ((JArray)settings["localAssets"]!["gifs"]!).Values<string>().Single());
            Assert.Equal("/ccp.assets/images/a%20b.png", ((JArray)settings["localAssets"]!["stills"]!).Values<string>().Single());
            Assert.DoesNotContain("localAssets", s.ArcademySettingsJson);
            // The page's own rule (provider resolveManifest + inventory buildLocalPools) must keep what the host sent.
            Assert.Equal("{\"loop\":[\"/ccp.assets/images/x.webp#.gif\"],\"still\":[\"/ccp.assets/images/a%20b.png\"]}", ArcademyPagePools(settings));
        }
        finally { w.Close(); (CorePaths.EffectiveAssetsProvider, s.DisabledAssetPaths, s.ArcademySettingsJson) = old; Directory.Delete(lib, true); }
    });

    // Runs Assets/web/arcademy/provider in node on an init.settings bag; returns the local pools as JSON.
    private static string ArcademyPagePools(JObject settings)
    {
        var dir = new Uri(Path.Combine(ConditioningControlPanel.Tests.SourceRoots.RepoRoot, "Assets", "web", "arcademy", "provider") + Path.DirectorySeparatorChar).AbsoluteUri;
        var js = $"import {{ resolveManifest }} from '{dir}index.js'; import {{ buildLocalPools }} from '{dir}inventory.js';"
            + "let s = ''; process.stdin.on('data', d => s += d).on('end', () => process.stdout.write(JSON.stringify(buildLocalPools(resolveManifest({ settings: JSON.parse(s) }), {}))));";
        var psi = new System.Diagnostics.ProcessStartInfo("node") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "--input-type=module", "-e", js }) psi.ArgumentList.Add(a);
        System.Diagnostics.Process p;
        try { p = System.Diagnostics.Process.Start(psi)!; }
        catch (System.ComponentModel.Win32Exception) { Assert.Skip("node is not on PATH"); throw; }
        using (p)
        {
            p.StandardInput.Write(settings.ToString(Newtonsoft.Json.Formatting.None)); p.StandardInput.Close();
            var err = p.StandardError.ReadToEndAsync(); var output = p.StandardOutput.ReadToEnd();
            Assert.True(p.WaitForExit(30_000)); Assert.True(p.ExitCode == 0, err.Result);
            return output;
        }
    }

    // WPF ArcademyHostService.cs:5281-5376: one sub-probe per reqId; a found sub joins the library, never the feed.
    [Fact]
    public void Arcademy_ProbeSubAnswersEveryRequestAndKeepsTheFeed() => Run((_, _) =>
    {
        var s = CoreSettings.Current;
        var old = (s.RemoteSubLibrary.ToList(), new Dictionary<string, ConditioningControlPanel.Models.RemoteSubVerdict>(s.FypOnlineSubVerdicts),
            s.FypOnlineCustomSubs.ToList(), s.OfflineMode, s.MediaSource, s.RemoteMediaConsented);
        var w = new GameWindow(GameWindow.Games["arcademy"]);
        var frames = new List<JObject>(); w.Posted += json => frames.Add(JObject.Parse(json));
        int calls = 0;
        w.FypProbeOverride = (_, _) => { calls++; return Task.FromResult(new SubProbe { Ok = true, VideoCount = 3 }); };
        try
        {
            s.RemoteSubLibrary = new(); s.FypOnlineSubVerdicts = new(); s.FypOnlineCustomSubs = new();
            w.HandleMessage("{\"type\":\"probe-sub\",\"reqId\":\"bad\",\"name\":\"!!\"}");
            Assert.Equal(("bad", "invalid"), ((string?)frames.Last()["reqId"], (string?)frames.Last()["error"]));
            s.OfflineMode = true;
            w.HandleMessage("{\"type\":\"probe-sub\",\"reqId\":\"off\",\"name\":\"cats\"}");
            Assert.Equal(("off", "offline"), ((string?)frames.Last()["reqId"], (string?)frames.Last()["error"]));
            Assert.Equal(0, calls);
            (s.OfflineMode, s.MediaSource, s.RemoteMediaConsented) = (false, "online", true);
            w.HandleMessage("{\"type\":\"probe-sub\",\"reqId\":\"yes\",\"name\":\"cats\"}");
            Settle(w.ArcademyLastProbe);
            var probe = frames.Single(f => (string?)f["reqId"] == "yes");
            Assert.Equal(("sub-probe", "cats", true, 3), ((string?)probe["type"], (string?)probe["name"], (bool)probe["ok"]!, (int)probe["videoCount"]!));
            Assert.Equal("library", (string?)frames.Last()["type"]);
            Assert.True(s.LibraryHasSub("cats"));
            Assert.Empty(s.FypOnlineCustomSubs);
            // A fresh verdict is answered from the cache without a second round trip.
            w.HandleMessage("{\"type\":\"probe-sub\",\"reqId\":\"again\",\"name\":\"cats\"}");
            Assert.Equal(("again", true), ((string?)frames.Last()["reqId"], (bool)frames.Last()["ok"]!));
            Assert.Equal(1, calls);
        }
        finally
        {
            w.Close();
            (s.RemoteSubLibrary, s.FypOnlineSubVerdicts, s.FypOnlineCustomSubs, s.OfflineMode, s.MediaSource, s.RemoteMediaConsented) = old;
        }
    });

    // WPF ArcademyHostService.cs:5537-5600: a PNG reaches the clipboard, anything else is refused, one reply each.
    [Fact]
    public void Arcademy_ShareImageRepliesOnceWithTheClipboardResult() => Run((_, launcher) =>
    {
        var w = new GameWindow(GameWindow.Games["arcademy"]);
        var frames = new List<JObject>(); w.Posted += json => frames.Add(JObject.Parse(json));
        try
        {
            launcher.Hide(); w.Show();
            using var ms = new MemoryStream();
            using (var bmp = new RenderTargetBitmap(new PixelSize(2, 2))) bmp.Save(ms);
            var png = Convert.ToBase64String(ms.ToArray());
            w.HandleMessage(new JObject { ["type"] = "share-image", ["png"] = png }.ToString());
            Settle(w.ArcademyLastShare);
            Assert.True((bool?)frames.Single(f => (string?)f["type"] == "share-image-result")["ok"]);
            w.HandleMessage(new JObject { ["type"] = "share-image", ["png"] = Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }) }.ToString());
            Settle(w.ArcademyLastShare);
            w.HandleMessage("{\"type\":\"share-image\",\"png\":\"%%%\"}");
            Settle(w.ArcademyLastShare);
            Assert.Equal(new bool?[] { true, false, false }, frames.Where(f => (string?)f["type"] == "share-image-result").Select(f => (bool?)f["ok"]).ToArray());
        }
        finally { w.Close(); }
    });

    // WPF ArcademyHostService.cs:1510-1561, 5462-5471, 5651-5655: init.settings carries loomSpirals,
    // remoteCatalog, subLibrary, remoteMediaEnabled, remoteConsent, and mediaSource with WPF values.
    [Fact]
    public void Arcademy_InitSettingsBagCarriesAllSixMediaAndLoomKeys() => Run((_, _) =>
    {
        const string gif = "R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7";
        var slug = "arc-" + Guid.NewGuid().ToString("N")[..10];
        var s = CoreSettings.Current;
        var old = (s.RemoteSubLibrary.ToList(), new Dictionary<string, RemoteSubVerdict>(s.FypOnlineSubVerdicts),
            s.FypOnlineCustomSubs.ToList(), s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode);
        var w = new GameWindow(GameWindow.Games["arcademy"]);
        var frames = new List<JObject>(); w.Posted += json => frames.Add(JObject.Parse(json));
        try
        {
            Assert.Equal(TestUserDataProfile.Root, CorePaths.UserData);
            Assert.True(DtrhLoomStore.Save(slug, gif, null, false).Ok);
            s.RemoteSubLibrary = new();
            s.FypOnlineSubVerdicts = new()
            {
                ["cats"] = new RemoteSubVerdict { Ok = true, VideoCount = 4, CheckedAtUtc = DateTime.UtcNow },
                ["stills"] = new RemoteSubVerdict { Ok = true, VideoCount = 0, CheckedAtUtc = DateTime.UtcNow },
            };
            s.TryAddLibrarySub("cats");
            s.TryAddLibrarySub("stills");
            s.FypOnlineCustomSubs = new() { "cats" };
            (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode) = ("mixed", true, false, true);

            w.HandleMessage("{\"type\":\"ready\"}");
            var bag = (JObject)frames.Single(f => (string?)f["type"] == "init")["settings"]!;

            var spirals = Assert.IsType<JArray>(bag["loomSpirals"]).Values<string>().ToArray();
            var expectedSpiral = $"/__spirals__/loom_{slug}.gif";
            Assert.Contains(expectedSpiral, spirals);
            Assert.DoesNotContain(spirals, u => u != null && u.Contains("ccp.spirals", StringComparison.OrdinalIgnoreCase));

            // End-to-end: the exact projected URL fetches HTTP 200 with the saved GIF bytes via cookie auth,
            // and the served arcademy scripts accept it while rejecting non-matching/arbitrary strings.
            var webRoot = Path.Combine(ConditioningControlPanel.Tests.SourceRoots.RepoRoot, "Assets", "web");
            using var server = new WebAssetServer(webRoot);
            using var http = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler { UseCookies = true, CookieContainer = new CookieContainer() });
            Assert.Equal(HttpStatusCode.OK, http.GetAsync(server.Url("arcademy/index.html")).GetAwaiter().GetResult().StatusCode);
            var origin = $"http://127.0.0.1:{server.Port}";
            var gifRes = http.GetAsync(origin + expectedSpiral).GetAwaiter().GetResult();
            Assert.Equal(HttpStatusCode.OK, gifRes.StatusCode);
            Assert.Equal("image/gif", gifRes.Content.Headers.ContentType!.MediaType);
            Assert.Equal(Convert.FromBase64String(gif), gifRes.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult());
            var servedShell = http.GetStringAsync(origin + "/arcademy/shell/shell.js").GetAwaiter().GetResult();
            var servedSpirals = http.GetStringAsync(origin + "/arcademy/games/instant-recall/spirals.js").GetAwaiter().GetResult();
            VerifyServedArcademySpiralScripts(servedShell, servedSpirals, expectedSpiral);

            var catalog = Assert.IsType<JArray>(bag["remoteCatalog"]);
            Assert.Equal(FypOnlineCoordinator.Catalog.Length, catalog.Count);
            var hypno = Assert.IsType<JObject>(catalog.Single(c => (string?)c["id"] == "hypno"));
            Assert.Equal(new[] { "id", "label", "subs" }, hypno.Properties().Select(p => p.Name).ToArray());
            Assert.Equal("Hypno", (string?)hypno["label"]);
            Assert.Contains("EroticHypnosis", Assert.IsType<JArray>(hypno["subs"]).Values<string>());

            var subLibrary = Assert.IsType<JArray>(bag["subLibrary"]);
            Assert.All(subLibrary, r => Assert.Equal(new[] { "name", "ok", "videoCount", "stillOnly", "selected" },
                Assert.IsType<JObject>(r).Properties().Select(p => p.Name).ToArray()));
            var library = subLibrary
                .Select(r => ((string?)r["name"], (bool?)r["ok"], (int?)r["videoCount"], (bool?)r["stillOnly"], (bool?)r["selected"]))
                .ToDictionary(r => r.Item1!);
            Assert.Equal(2, library.Count);
            Assert.Equal(("cats", true, 4, false, true), library["cats"]);
            Assert.Equal(("stills", true, 0, true, false), library["stills"]);

            Assert.Equal(JTokenType.Boolean, bag["remoteMediaEnabled"]?.Type);
            Assert.True((bool)bag["remoteMediaEnabled"]!);
            Assert.Equal(JTokenType.Boolean, bag["remoteConsent"]?.Type);
            Assert.True((bool)bag["remoteConsent"]!);
            Assert.Equal(JTokenType.String, bag["mediaSource"]?.Type);
            Assert.Equal("mixed", (string?)bag["mediaSource"]);
        }
        finally
        {
            w.Close();
            DtrhLoomStore.Delete(slug);
            (s.RemoteSubLibrary, s.FypOnlineSubVerdicts, s.FypOnlineCustomSubs, s.MediaSource,
                s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode) = old;
        }
    });

    // WPF ArcademyHostService.cs:1553-1561, 5651-5655: remoteConsent is a read-only projection of
    // HasRemoteMediaConsent and is never granted by init, persisted bag values, or set-setting.
    [Fact]
    public void Arcademy_InitSettingsBagRemoteConsentIsReadOnlyNeverGranted() => Run((_, _) =>
    {
        var s = CoreSettings.Current;
        var old = (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.ArcademySettingsJson);
        GameWindow? w1 = null, w2 = null, w3 = null;
        try
        {
            (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented) = ("online", false, false);
            s.ArcademySettingsJson = "{\"remoteConsent\":true,\"remoteMediaEnabled\":true,\"mediaSource\":\"mixed\"}";
            w1 = new GameWindow(GameWindow.Games["arcademy"]);
            var f1 = new List<JObject>(); w1.Posted += json => f1.Add(JObject.Parse(json));
            w1.HandleMessage("{\"type\":\"ready\"}");
            var bag1 = (JObject)f1.Single(f => (string?)f["type"] == "init")["settings"]!;
            Assert.False((bool)bag1["remoteConsent"]!);
            Assert.False((bool)bag1["remoteMediaEnabled"]!);
            Assert.Equal("online", (string?)bag1["mediaSource"]);
            Assert.False(s.RemoteMediaConsented);
            Assert.False(s.FypOnlineConsented);
            Assert.False(s.HasRemoteMediaConsent);

            w1.HandleMessage("{\"type\":\"set-setting\",\"key\":\"remoteConsent\",\"value\":true}");
            w1.HandleMessage("{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":true}");
            Assert.False(s.RemoteMediaConsented);
            Assert.False(s.FypOnlineConsented);
            Assert.False(s.HasRemoteMediaConsent);

            w2 = new GameWindow(GameWindow.Games["arcademy"]);
            var f2 = new List<JObject>(); w2.Posted += json => f2.Add(JObject.Parse(json));
            w2.HandleMessage("{\"type\":\"ready\"}");
            var bag2 = (JObject)f2.Single(f => (string?)f["type"] == "init")["settings"]!;
            Assert.False((bool)bag2["remoteConsent"]!);
            Assert.False((bool)bag2["remoteMediaEnabled"]!);

            (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented) = ("local", false, true);
            w3 = new GameWindow(GameWindow.Games["arcademy"]);
            var f3 = new List<JObject>(); w3.Posted += json => f3.Add(JObject.Parse(json));
            w3.HandleMessage("{\"type\":\"ready\"}");
            var bag3 = (JObject)f3.Single(f => (string?)f["type"] == "init")["settings"]!;
            Assert.True((bool)bag3["remoteConsent"]!);
            Assert.False((bool)bag3["remoteMediaEnabled"]!);
            Assert.Equal("local", (string?)bag3["mediaSource"]);
            Assert.False(s.RemoteMediaConsented);
        }
        finally
        {
            w1?.Close(); w2?.Close(); w3?.Close();
            (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.ArcademySettingsJson) = old;
        }
    });

    // Empty-fallback check: zero saved Loom spirals and default/empty sub library project [] rather than null/missing.
    [Fact]
    public void Arcademy_InitSettingsBagEmptyFallbacksWhenNoLoomsOrSubs() => Run((_, _) =>
    {
        var s = CoreSettings.Current;
        var old = (s.RemoteSubLibrary.ToList(), new Dictionary<string, RemoteSubVerdict>(s.FypOnlineSubVerdicts),
            s.FypOnlineCustomSubs.ToList());
        var w = new GameWindow(GameWindow.Games["arcademy"]);
        var frames = new List<JObject>(); w.Posted += json => frames.Add(JObject.Parse(json));
        try
        {
            Assert.Equal(TestUserDataProfile.Root, CorePaths.UserData);
            Assert.Empty(DtrhLoomStore.List());
            s.RemoteSubLibrary = new();
            s.FypOnlineSubVerdicts = new();
            s.FypOnlineCustomSubs = new();
            w.HandleMessage("{\"type\":\"ready\"}");
            var bag = (JObject)frames.Single(f => (string?)f["type"] == "init")["settings"]!;
            Assert.Empty(Assert.IsType<JArray>(bag["loomSpirals"]));
            Assert.Empty(Assert.IsType<JArray>(bag["subLibrary"]));
        }
        finally
        {
            w.Close();
            (s.RemoteSubLibrary, s.FypOnlineSubVerdicts, s.FypOnlineCustomSubs) = old;
        }
    });

    // Syntax-checks the served shell.js and spirals.js and runs loomSpiralRows, spiralUrlFor, spiralPoolRows, and kinOf.
    private static void VerifyServedArcademySpiralScripts(string servedShell, string servedSpirals, string expectedSpiral)
    {
        var seededUri = new Uri(Path.Combine(ConditioningControlPanel.Tests.SourceRoots.RepoRoot,
            "Assets", "web", "arcademy", "engine", "loom", "seeded.js")).AbsoluteUri;
        var js = $"import {{ LOOM_ID_RE }} from '{seededUri}';" + @"
let raw = '';
process.stdin.on('data', d => raw += d).on('end', () => {
  const { shell, spirals, url } = JSON.parse(raw);
  const start = shell.indexOf('const SPIRAL_POOL');
  const end = shell.indexOf('function pickSpiralUrl(');
  if (start < 0 || end < 0) throw new Error('spiral helpers not found in served shell.js');
  const slice = shell.slice(start, end).replaceAll('import.meta.url', JSON.stringify('http://127.0.0.1/arcademy/shell/shell.js'));
  const sh = new Function(slice + '\nreturn { loomSpiralRows, spiralUrlFor, spiralPoolRows };')();
  const rows = sh.loomSpiralRows({
    loomSpirals: [
      url, url,
      'https://ccp.spirals/loom_unmapped.gif',
      '/__spirals__/../secret.gif',
      '/__spirals__/other.gif',
      '/__spirals__/loom_bad""quote.gif',
      '/etc/passwd',
      'http://evil.example/x.gif',
      'javascript:alert(1)',
      '',
      null,
    ],
  });
  const pool = sh.spiralPoolRows({ loomSpirals: [url] });
  const kStart = spirals.indexOf('export const SPIRAL_KIN');
  const kEnd = spirals.indexOf('/** 0..1, clamped');
  if (kStart < 0 || kEnd < 0) throw new Error('kinOf not found in served spirals.js');
  const kSlice = spirals.slice(kStart, kEnd).replaceAll('export ', '');
  const sp = new Function('LOOM_ID_RE', kSlice + '\nreturn { kinOf };')(LOOM_ID_RE);
  process.stdout.write(JSON.stringify({
    rows,
    resolvedLoom: sh.spiralUrlFor(url),
    resolvedBundled: sh.spiralUrlFor('sp6.gif'),
    poolHasLoom: pool.some(r => r.url === url && r.weight === 20),
    kin: sp.kinOf(url),
  }));
});";
        string RunNode(string[] args, string stdin)
        {
            // Node reads stdin as UTF-8. Left unset, .NET writes stdin in the console code page once any test has
            // run QRCoder (its static constructor registers CodePagesEncodingProvider): on an en-US runner that is
            // 437, which writes the section sign in shell.js as 0x15, and JSON.parse refuses a control character.
            var utf8 = new System.Text.UTF8Encoding(false);
            var psi = new System.Diagnostics.ProcessStartInfo("node") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8 };
            foreach (var a in args) psi.ArgumentList.Add(a);
            System.Diagnostics.Process p;
            try { p = System.Diagnostics.Process.Start(psi)!; }
            catch (System.ComponentModel.Win32Exception) { Assert.Skip("node is not on PATH"); throw; }
            using (p)
            {
                p.StandardInput.Write(stdin); p.StandardInput.Close();
                var err = p.StandardError.ReadToEndAsync(); var output = p.StandardOutput.ReadToEnd();
                Assert.True(p.WaitForExit(30_000)); Assert.True(p.ExitCode == 0, err.Result);
                return output;
            }
        }
        RunNode(new[] { "--input-type=module", "--check" }, servedShell);
        RunNode(new[] { "--input-type=module", "--check" }, servedSpirals);
        var payload = new JObject { ["shell"] = servedShell, ["spirals"] = servedSpirals, ["url"] = expectedSpiral }
            .ToString(Newtonsoft.Json.Formatting.None);
        var result = JObject.Parse(RunNode(new[] { "--input-type=module", "-e", js }, payload));
        var row = Assert.Single((JArray)result["rows"]!);
        Assert.Equal(expectedSpiral, (string?)row[0]);
        Assert.Equal(20, (int)row[1]!);
        Assert.Equal(expectedSpiral, (string?)result["resolvedLoom"]);
        Assert.Equal("http://127.0.0.1/dtrh/assets/bubbles/effects/spirals/sp6.gif", (string?)result["resolvedBundled"]);
        Assert.True((bool)result["poolHasLoom"]!);
        Assert.Equal("loom", (string?)result["kin"]);
    }

    // LIBRARIES > 200 WEBP FILES: lifting the 200-probe cap classifies animated webps #201+ and caches verdicts.
    [Fact]
    public void Arcademy_LocalSampleProbesPast200WebpFilesAndCachesHeaderVerdicts() => Run((_, _) =>
    {
        var lib = Directory.CreateTempSubdirectory("arc-webp200-").FullName;
        var s = CoreSettings.Current;
        var old = (CorePaths.EffectiveAssetsProvider, s.DisabledAssetPaths.ToHashSet(), s.MediaSource);
        var w = new GameWindow(GameWindow.Games["arcademy"]);
        var frames = new List<JObject>(); w.Posted += json => frames.Add(JObject.Parse(json));
        try
        {
            ConditioningControlPanel.Services.Arcademy.ArcademyLocalAssets.ResetWebpProbeCacheForTests();
            var dir = Path.Combine(lib, "images", "pile");
            Directory.CreateDirectory(dir);
            var stillHeader = new byte[21];
            "RIFF"u8.CopyTo(stillHeader); "WEBPVP8X"u8.CopyTo(stillHeader.AsSpan(8));
            for (int i = 0; i < 210; i++)
                File.WriteAllBytes(Path.Combine(dir, $"still_{i:D3}.webp"), stillHeader);
            var animHeader = (byte[])stillHeader.Clone();
            animHeader[20] = 2;
            File.WriteAllBytes(Path.Combine(dir, "z_anim_after_200.webp"), animHeader);

            CorePaths.EffectiveAssetsProvider = () => lib;
            s.DisabledAssetPaths = new();
            s.MediaSource = "local";

            w.HandleMessage("{\"type\":\"local-sample-request\",\"reqId\":\"loop1\",\"kind\":\"loop\",\"count\":8}");
            Settle(w.ArcademyLastLocalSample);
            var loop1 = frames.Last(f => (string?)f["reqId"] == "loop1");
            var row = Assert.Single((JArray)loop1["urls"]!);
            Assert.EndsWith("/ccp.assets/images/pile/z_anim_after_200.webp#.gif", (string?)row["url"]);
            Assert.Equal("loop", (string?)row["kind"]);
            long readsAfterFirst = ConditioningControlPanel.Services.Arcademy.ArcademyLocalAssets.WebpHeaderReadsForTests;
            Assert.Equal(211, readsAfterFirst);

            // Second sample reuses the cached (Length, LastWriteTicks) verdicts without re-reading headers.
            w.HandleMessage("{\"type\":\"local-sample-request\",\"reqId\":\"loop2\",\"kind\":\"loop\",\"count\":8}");
            Settle(w.ArcademyLastLocalSample);
            var loop2 = frames.Last(f => (string?)f["reqId"] == "loop2");
            Assert.EndsWith("/ccp.assets/images/pile/z_anim_after_200.webp#.gif", (string?)((JArray)loop2["urls"]!).Single()["url"]);
            Assert.Equal(readsAfterFirst, ConditioningControlPanel.Services.Arcademy.ArcademyLocalAssets.WebpHeaderReadsForTests);
        }
        finally
        {
            w.Close();
            ConditioningControlPanel.Services.Arcademy.ArcademyLocalAssets.ResetWebpProbeCacheForTests();
            (CorePaths.EffectiveAssetsProvider, s.DisabledAssetPaths, s.MediaSource) = old;
            Directory.Delete(lib, true);
        }
    });
}
