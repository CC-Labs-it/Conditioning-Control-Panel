using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Tc;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The Llama Expo download (WPF TcHostService.Expo.cs, main 6dca5d6d5b, 1dbdeaebae) through a fake HTTP
/// handler into the test sandbox: fetch, sha, unpack, stamp, the served base, and cancel / panic / close.</summary>
public sealed partial class GameWindowTests
{
    private static TcExpoFake TcFake = new();
    private static string TcRoot = "";

    internal sealed class TcExpoFake : HttpMessageHandler
    {
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Answer =
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Answer(r, ct);
        }
    }

    private static string TcManifest(long bytes, string sha) =>
        $"{{\"v\":1,\"file\":\"expo-1.zip\",\"bytes\":{bytes},\"sha256\":\"{sha}\",\"version\":\"1.0.0\",\"minApp\":\"1.0\"}}";

    private static byte[] TcExpoZip(string zones)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            using (var w = new StreamWriter(zip.CreateEntry(TcExpoPackRules.RootProbe).Open())) w.Write(zones);
        return ms.ToArray();
    }

    /// <summary>The release tag through the fake: the manifest for <paramref name="zip"/> (sha as given) and the zip.</summary>
    private static void ServeTcExpo(byte[] zip, string? sha = null, Func<CancellationToken, Task>? beforeZip = null)
    {
        var manifest = TcManifest(zip.Length, sha ?? Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant());
        TcFake.Answer = async (r, ct) =>
        {
            var url = r.RequestUri!.ToString();
            if (url == TcExpoPackRules.ManifestUrl) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifest) };
            if (url != TcExpoPackRules.ReleaseBase + "expo-1.zip") return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (beforeZip != null) await beforeZip(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
        };
    }

    private static bool PumpUntil(Func<bool> done)
    {
        var sw = Stopwatch.StartNew();
        while (!done())
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(15)) return false;
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        return true;
    }

    [Fact]
    public void Tc_ExpoDownloadsIntoTheSandbox_AndTheBaseItSendsIsServed() => RunTc("full", (_, w, sent) =>
    {
        ServeTcExpo(TcExpoZip("{\"zones\":1}"));
        w.HandleMessage("{\"type\":\"ready\"}");
        w.HandleMessage("{\"type\":\"expo-fetch\"}");
        Assert.True(PumpUntil(() => sent.Any(f => (string?)f["type"] is "expo-ready" or "expo-failed")));
        var ready = sent.Last(f => (string?)f["type"] is "expo-ready" or "expo-failed");
        Assert.Equal("expo-ready", (string?)ready["type"]);
        Assert.Contains(sent, f => (string?)f["type"] == "expo-progress");
        Assert.True(File.Exists(TcExpoPackRules.StampPath(TcRoot, "1.0.0")));
        Assert.False(Directory.Exists(Path.Combine(TcRoot, ".downloads")) && Directory.EnumerateFiles(Path.Combine(TcRoot, ".downloads")).Any());

        // A real fetch through the server the window uses: the base the page got serves the pack, nothing above it.
        var server = GameWindow.Server();
        Assert.Equal(server.ExpoBase, (string?)ready["base"]);
        using var http = new HttpClient();
        var zones = http.GetAsync((string)ready["base"]! + "zones/zones.json?ccp_t=" + server.Token).GetAwaiter().GetResult();
        Assert.Equal(HttpStatusCode.OK, zones.StatusCode);
        Assert.Equal("{\"zones\":1}", zones.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        var above = http.GetAsync((string)ready["base"]! + "..%2F1.0.0.ready?ccp_t=" + server.Token).GetAwaiter().GetResult();
        Assert.Equal(HttpStatusCode.NotFound, above.StatusCode);

        // The next ready reads it as ready; closing the window stops serving it.
        w.HandleMessage("{\"type\":\"ready\"}");
        var expo = (JObject)sent.Last(f => (string?)f["type"] == "init")["caps"]!["expo"]!;
        Assert.Equal("ready", (string?)expo["state"]);
        w.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(HttpStatusCode.NotFound, http.GetAsync(server.ExpoBase + "zones/zones.json?ccp_t=" + server.Token).GetAwaiter().GetResult().StatusCode);
    });

    [Fact]
    public void Tc_ExpoShaMismatchIsRefused() => RunTc("full", (_, w, sent) =>
    {
        ServeTcExpo(TcExpoZip("{}"), sha: new string('0', 64));
        w.HandleMessage("{\"type\":\"expo-fetch\"}");
        Assert.True(PumpUntil(() => sent.Any(f => (string?)f["type"] == "expo-failed")));
        Assert.Equal(TcExpoRules.ReasonRefused, (string?)sent.Last()["reason"]);
        Assert.False(File.Exists(TcExpoPackRules.StampPath(TcRoot, "1.0.0")));
    });

    [Fact]
    public void Tc_ExpoSmallEditionIsRefusedWithoutARequest() => RunTc("small", (_, w, sent) =>
    {
        w.HandleMessage("{\"type\":\"expo-fetch\"}");
        Assert.Equal(TcExpoRules.ReasonRefused, (string?)Assert.Single(sent, f => (string?)f["type"] == "expo-failed")["reason"]);
        Assert.Equal(0, TcFake.Calls);
    });

    [Theory]
    [InlineData("cancel")]
    [InlineData("panic")]
    [InlineData("close")]
    public void Tc_ExpoCancelPanicAndCloseStopARunningDownload(string route) => RunTc("full", (shell, w, sent) =>
    {
        var entered = new ManualResetEventSlim();
        var stopped = new ManualResetEventSlim();
        ServeTcExpo(TcExpoZip("{}"), beforeZip: async ct =>
        {
            entered.Set();
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally { if (ct.IsCancellationRequested) stopped.Set(); }
        });
        w.HandleMessage("{\"type\":\"expo-fetch\"}");
        Assert.True(PumpUntil(() => entered.IsSet));
        Assert.Equal(TcExpoPhase.Fetching, w.TcExpo.Phase);
        if (route == "cancel") w.HandleMessage("{\"type\":\"expo-cancel\"}");
        else if (route == "panic") PanicSurfaces.StopAll("tc expo panic test", shell);
        else w.Close();
        Assert.True(PumpUntil(() => stopped.IsSet));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(TcExpoPhase.Absent, w.TcExpo.Phase);
        Assert.DoesNotContain(sent, f => (string?)f["type"] is "expo-ready" or "expo-failed");
        Assert.Null(WebAssetServer.ExpoFolder);
    });

    /// <summary>WPF ExpoCap: the full edition is offered the Expo on this head too (decision 2026-12-09-tc-expo-offered). With no
    /// engine to map https://ccp.expo/ (Linux, headless) the ready base is the page's own loopback origin + ccp.expo/, which
    /// the page's expoBaseOk takes on desktop (Assets/web/fuzz/tests/editions.test.mjs pins that side).</summary>
    [Fact]
    public void Tc_ExpoIsOfferedToTheFullEdition_WithTheLoopbackBaseWhereNoEngineMapsIt() => RunTc("full", (_, w, sent) =>
    {
        w.HandleMessage("{\"type\":\"ready\"}");
        Assert.Equal("{\"state\":\"absent\",\"mb\":131}", sent.Last(f => (string?)f["type"] == "init")["caps"]!["expo"]!.ToString(Newtonsoft.Json.Formatting.None));
        ServeTcExpo(TcExpoZip("{}"));
        w.HandleMessage("{\"type\":\"expo-fetch\"}");
        Assert.True(PumpUntil(() => sent.Any(f => (string?)f["type"] is "expo-ready" or "expo-failed")));
        var ready = sent.Last(f => (string?)f["type"] is "expo-ready" or "expo-failed");
        Assert.Equal("expo-ready", (string?)ready["type"]);
        var origin = new Uri(GameWindow.Server().Url("fuzz/index.html")).GetLeftPart(UriPartial.Authority);
        Assert.Equal(origin + "/ccp.expo/", (string?)ready["base"]);   // the page's OWN origin, as expoBaseOk asks
    });

    /// <summary>WPF MapExpo on Windows: once this window's WebView2 core maps the folder, the page gets https://ccp.expo/ in
    /// expo-ready and in every later init, exactly as WPF sends it; the mapping names the unpacked version folder.</summary>
    [Fact]
    public void Tc_ExpoOnAWindowsEngineIsServedAsHttpsCcpExpo()
    {
        var mapped = new List<string>();
        RunTc("full", (_, w, sent) =>
        {
            ServeTcExpo(TcExpoZip("{\"zones\":2}"));
            w.HandleMessage("{\"type\":\"ready\"}");
            w.HandleMessage("{\"type\":\"expo-fetch\"}");
            Assert.True(PumpUntil(() => sent.Any(f => (string?)f["type"] is "expo-ready" or "expo-failed")));
            var ready = sent.Last(f => (string?)f["type"] is "expo-ready" or "expo-failed");
            Assert.Equal("expo-ready", (string?)ready["type"]);
            Assert.Equal(TcRules.ExpoBase, (string?)ready["base"]);
            Assert.Equal(TcExpoPackRules.VersionDir(TcRoot, "1.0.0"), Assert.Single(mapped));
            Assert.Equal("{\"zones\":2}", File.ReadAllText(Path.Combine(mapped[0], TcExpoPackRules.RootProbe)));
            w.HandleMessage("{\"type\":\"ready\"}");
            var cap = (JObject)sent.Last(f => (string?)f["type"] == "init")["caps"]!["expo"]!;
            Assert.Equal("{\"state\":\"ready\",\"base\":\"https://ccp.expo/\"}", cap.ToString(Newtonsoft.Json.Formatting.None));
        }, expoMap: (_, folder) => { mapped.Add(folder); return true; });
    }

    /// <summary>A pack already on disk at launch, on an engine whose core is not there yet when the window opens: the init the
    /// page gets once ready asks again and carries https://ccp.expo/ (WPF maps it in OnCoreCreated).</summary>
    [Fact]
    public void Tc_ExpoReadyAtLaunchIsMappedOnceTheEngineExists()
    {
        var core = false;
        var calls = 0;
        RunTc("full", (_, w, sent) =>
        {
            // Nothing was on disk when RunTc opened the window: put a ready pack there and reopen the T&C state.
            var dir = TcExpoPackRules.VersionDir(TcRoot, "1.0.0");
            Directory.CreateDirectory(dir);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, TcExpoPackRules.RootProbe))!);
            File.WriteAllText(Path.Combine(dir, TcExpoPackRules.RootProbe), "{}");
            File.WriteAllText(TcExpoPackRules.StampPath(TcRoot, "1.0.0"), "{}");
            w.Close();
            Dispatcher.UIThread.RunJobs();
            var again = GameWindow.Launch(GameWindow.TcId)!;
            Dispatcher.UIThread.RunJobs();
            var seen = new List<JObject>();
            again.Posted += json => seen.Add(JObject.Parse(json));
            Assert.Equal(TcExpoPhase.Ready, again.TcExpo.Phase);
            Assert.True(calls >= 1);   // tried at open, no core yet
            core = true;
            again.HandleMessage("{\"type\":\"ready\"}");
            Assert.Equal(TcRules.ExpoBase, (string?)seen.Last(f => (string?)f["type"] == "init")["caps"]!["expo"]!["base"]);
            again.Close();
            Dispatcher.UIThread.RunJobs();
        }, expoMap: (_, _) => { calls++; return core; });
    }

    /// <summary>The download path against a real local server (loopback HTTP, not a stub handler): a partial already on disk is
    /// resumed with a Range request, the bytes are checked against the manifest's size and sha256 before the unpack, progress
    /// frames climb, and bytes that do not match the manifest's sha256 are thrown away, fetched once more whole, then refused
    /// with no stamp (WPF ExpoRunAsync).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tc_ExpoDownloadAgainstALocalServer_ResumesAndChecksTheSha(bool corrupt) => RunTc("full", (_, w, sent) =>
    {
        // Hex noise, so the zip stays near its unpacked size (a run of one letter would trip the unpack-size guard).
        var noise = new byte[150_000];
        new Random(7).NextBytes(noise);
        var zip = TcExpoZip("{\"zones\":\"" + Convert.ToHexString(noise) + "\"}");
        var served = (byte[])zip.Clone();
        if (corrupt) served[^20] ^= 0x5A;   // same size, other bytes
        using var server = new TcExpoLoopback(served, Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant());
        GameWindow.TcExpoHandler = () => server.Handler();
        var manifest = TcExpoPackRules.Parse(server.Manifest, "99.0.0", out var why)!;
        var partial = TcExpoPackRules.PartialPath(TcRoot, manifest);
        Directory.CreateDirectory(Path.GetDirectoryName(partial)!);
        var half = zip.Length / 2;
        File.WriteAllBytes(partial, zip.AsSpan(0, half).ToArray());
        w.HandleMessage("{\"type\":\"ready\"}");
        w.HandleMessage("{\"type\":\"expo-fetch\"}");
        Assert.True(PumpUntil(() => sent.Any(f => (string?)f["type"] is "expo-ready" or "expo-failed")));
        var end = sent.Last(f => (string?)f["type"] is "expo-ready" or "expo-failed");
        Assert.Contains("bytes=" + half + "-", server.Ranges);
        if (corrupt)
        {
            Assert.Equal("expo-failed", (string?)end["type"]);
            Assert.Equal(TcExpoRules.ReasonRefused, (string?)end["reason"]);
            Assert.Equal(2, server.ZipRequests);   // the resumed pass, then one whole pass from zero
            Assert.False(File.Exists(TcExpoPackRules.StampPath(TcRoot, "1.0.0")));
            Assert.False(File.Exists(partial));
            return;
        }
        Assert.True((string?)end["type"] == "expo-ready", end.ToString());
        Assert.Equal(1, server.ZipRequests);
        var pcts = sent.Where(f => (string?)f["type"] == "expo-progress").Select(f => (int)f["pct"]!).ToList();
        Assert.NotEmpty(pcts);
        Assert.Equal(pcts.OrderBy(p => p), pcts);
        Assert.True(File.Exists(TcExpoPackRules.StampPath(TcRoot, "1.0.0")));
        Assert.False(File.Exists(partial));
        Assert.StartsWith("{\"zones\":\"" + Convert.ToHexString(noise)[..16], File.ReadAllText(Path.Combine(TcExpoPackRules.VersionDir(TcRoot, "1.0.0"), TcExpoPackRules.RootProbe)));
    });

    /// <summary>A loopback HTTP server standing in for the release tag: the manifest and the zip (Range honoured), every
    /// request reached through a handler that rewrites the GitHub address to this server.</summary>
    private sealed class TcExpoLoopback : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly byte[] _zip;
        private readonly string _origin;
        public readonly string Manifest;
        public readonly List<string> Ranges = new();
        public int ZipRequests;

        public TcExpoLoopback(byte[] zip, string sha)
        {
            _zip = zip;
            Manifest = TcManifest(zip.Length, sha);
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _origin = $"http://127.0.0.1:{port}";
            _listener.Prefixes.Add(_origin + "/");
            _listener.Start();
            _ = Task.Run(Serve);
        }

        private async Task Serve()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext c;
                try { c = await _listener.GetContextAsync(); } catch { return; }
                try
                {
                    var path = c.Request.Url!.AbsolutePath;
                    if (path.EndsWith("/expo-manifest.json", StringComparison.Ordinal) || path.EndsWith(".json", StringComparison.Ordinal))
                    {
                        var body = Encoding.UTF8.GetBytes(Manifest);
                        c.Response.ContentType = "application/json";
                        await c.Response.OutputStream.WriteAsync(body);
                    }
                    else if (path.EndsWith("/expo-1.zip", StringComparison.Ordinal))
                    {
                        Interlocked.Increment(ref ZipRequests);
                        var range = c.Request.Headers["Range"];
                        long from = 0;
                        if (range is { } r)
                        {
                            lock (Ranges) Ranges.Add(r);
                            from = long.Parse(r["bytes=".Length..].TrimEnd('-'));
                            c.Response.StatusCode = 206;
                            c.Response.AddHeader("Content-Range", $"bytes {from}-{_zip.Length - 1}/{_zip.Length}");
                        }
                        c.Response.ContentLength64 = _zip.Length - from;
                        await c.Response.OutputStream.WriteAsync(_zip.AsMemory((int)from));
                    }
                    else c.Response.StatusCode = 404;
                }
                catch { }
                finally { try { c.Response.Close(); } catch { } }
            }
        }

        public HttpMessageHandler Handler() => new Rewrite(_origin);

        private sealed class Rewrite(string origin) : DelegatingHandler(new HttpClientHandler())
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                request.RequestUri = new Uri(origin + request.RequestUri!.AbsolutePath);
                return base.SendAsync(request, ct);
            }
        }

        public void Dispose() { try { _listener.Stop(); _listener.Close(); } catch { } }
    }

    /// <summary>The cached size on the card (WPF 1dbdeaebae).</summary>
    [Fact]
    public void Tc_ExpoCapCarriesTheCachedSize() => RunTc("full", (_, w, sent) =>
    {
        w.HandleMessage("{\"type\":\"ready\"}");
        Assert.Equal("{\"state\":\"absent\",\"mb\":131}", sent.Last(f => (string?)f["type"] == "init")["caps"]!["expo"]!.ToString(Newtonsoft.Json.Formatting.None));
    });
}
