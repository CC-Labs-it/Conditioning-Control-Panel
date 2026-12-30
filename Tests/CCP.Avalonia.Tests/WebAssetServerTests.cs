using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using CCP.Testing;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

public class WebAssetServerTests
{
    static (WebAssetServer server, string root) Make()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-web-").FullName;
        var root = Path.Combine(dir, "web");
        Directory.CreateDirectory(Path.Combine(root, "game"));
        File.WriteAllText(Path.Combine(root, "game", "index.html"), "<p>hi</p>");
        File.WriteAllText(Path.Combine(dir, "secret.txt"), "outside");
        return (new WebAssetServer(root), root);
    }

    static HttpClient Client(bool cookies = true) =>
        new(new HttpClientHandler { UseCookies = cookies, CookieContainer = new CookieContainer() });

    /// <summary>The For You feed seeks a clip window inside each video (fyp/surfaces.js): a media element asks for a
    /// byte range and must get only that slice (206), never the whole file.</summary>
    [Fact]
    public async Task M4v_is_served_as_video_for_the_browser_gate()
    {
        var (server, root) = Make();
        using (server)
        using (var http = Client())
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "bubblecount-2s.mp4"), Path.Combine(root, "clip.m4v"));
            var response = await http.GetAsync(server.Url("clip.m4v"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("video/mp4", response.Content.Headers.ContentType!.MediaType);
            Assert.NotEmpty(await response.Content.ReadAsByteArrayAsync());
        }
        Directory.Delete(Path.GetDirectoryName(root)!, true);
    }

    [Fact]
    public async Task ServesOneByteRange_AsWebView2DoesForSeekingMedia()
    {
        using var s = Make().server;
        using var http = Client();
        async Task<HttpResponseMessage> Get(string? range, string method = "GET")
        {
            var req = new HttpRequestMessage(new HttpMethod(method), s.Url("game/index.html"));
            if (range != null) req.Headers.TryAddWithoutValidation("Range", range);
            return await http.SendAsync(req);
        }
        var mid = await Get("bytes=3-6");                  // "<p>hi</p>" -> "hi</"
        Assert.Equal(HttpStatusCode.PartialContent, mid.StatusCode);
        Assert.Equal("hi</", await mid.Content.ReadAsStringAsync());
        Assert.Equal("bytes 3-6/9", mid.Content.Headers.ContentRange!.ToString());
        Assert.Equal("p>", await (await Get("bytes=-2")).Content.ReadAsStringAsync());
        Assert.Equal("</p>", await (await Get("bytes=5-")).Content.ReadAsStringAsync());
        var past = await Get("bytes=50-");
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, past.StatusCode);
        Assert.Equal("bytes */9", past.Content.Headers.GetValues("Content-Range").Single());
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, (await Get("bytes=-0")).StatusCode);   // RFC 7233 2.1
        // A backward range and a multi-range request are ignored: the whole file, 200.
        foreach (var ignored in new[] { "bytes=6-3", "bytes=0-1,3-4" })
        {
            var r = await Get(ignored);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Equal("<p>hi</p>", await r.Content.ReadAsStringAsync());
        }
        var head = await Get("bytes=3-6", "HEAD");
        Assert.Equal(HttpStatusCode.PartialContent, head.StatusCode);
        Assert.Equal(4, head.Content.Headers.ContentLength);
        var whole = await Get(null);
        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal("bytes", Assert.Single(whole.Headers.AcceptRanges));
    }

    [Fact]
    public async Task ServesWithToken_AndCookieCarriesLaterLoads()
    {
        using var s = Make().server;
        using var http = Client();
        var first = await http.GetAsync(s.Url("game/index.html"));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("text/html", first.Content.Headers.ContentType!.MediaType);
        Assert.Equal("<p>hi</p>", await first.Content.ReadAsStringAsync());
        Assert.Equal("nosniff", Assert.Single(first.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-referrer", Assert.Single(first.Headers.GetValues("Referrer-Policy")));
        Assert.StartsWith($"ccp_t_{s.Port}=", Assert.Single(first.Headers.GetValues("Set-Cookie")));
        // A root-relative load from the page carries no query: the cookie must authorise it.
        var second = await http.GetAsync($"http://127.0.0.1:{s.Port}/game/");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
    }

    [Fact]
    public async Task RefusesWithoutToken_WrongToken_AndForeignHost()
    {
        using var s = Make().server;
        using var http = Client(cookies: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync($"http://127.0.0.1:{s.Port}/game/index.html")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync($"http://127.0.0.1:{s.Port}/game/index.html?ccp_t=00")).StatusCode);
        var rebind = new HttpRequestMessage(HttpMethod.Get, s.Url("game/index.html"));
        rebind.Headers.Host = "evil.example";
        // HttpListener matches the 127.0.0.1 prefix on the Host header and answers 404 for any other name.
        Assert.Equal(HttpStatusCode.NotFound, (await http.SendAsync(rebind)).StatusCode);
    }

    [Fact]
    public void NeverResolvesOutsideRoot()
    {
        var (s, root) = Make();
        using (s)
        {
            Assert.Equal(Path.Combine(root, "game", "index.html"), s.ResolveFile("/game/index.html"));
            Assert.Null(s.ResolveFile("/../secret.txt"));
            Assert.Null(s.ResolveFile("/%2e%2e/secret.txt"));
            Assert.Null(s.ResolveFile("/game/%2e%2e/%2e%2e/secret.txt"));
            Assert.Null(s.ResolveFile("/" + Path.Combine(Path.GetDirectoryName(root)!, "secret.txt")));
        }
    }

    [Fact]
    public void RefusesSymlinksThatLeaveTheRoot()
    {
        Symlinks.RequireOrSkip();
        var (s, root) = Make();
        using (s)
        {
            var outside = Path.Combine(Path.GetDirectoryName(root)!, "secret.txt");
            File.CreateSymbolicLink(Path.Combine(root, "leak.txt"), outside);
            Directory.CreateSymbolicLink(Path.Combine(root, "up"), Path.GetDirectoryName(root)!);
            File.CreateSymbolicLink(Path.Combine(root, "ok.html"), Path.Combine(root, "game", "index.html"));
            Assert.Null(s.ResolveFile("/leak.txt"));
            Assert.Null(s.ResolveFile("/up/secret.txt"));
            Assert.NotNull(s.ResolveFile("/ok.html"));
        }
    }

    /// <summary>ccp-bugs#1703: a library folder linked from elsewhere (FypAssetManifest.Walk follows it) must play in
    /// For You, as WPF's WebView2 folder mapping follows links (FypHostService.cs:96). Only media, never the profile
    /// or a dot-folder, and still behind the token.</summary>
    [Fact]
    public async Task AssetsServeMediaThroughALinkedFolderOutsideTheRoot_ButNotSecrets()
    {
        Symlinks.RequireOrSkip();
        var web = Directory.CreateTempSubdirectory("fyp-web-").FullName;
        var assets = Directory.CreateTempSubdirectory("fyp-assets-").FullName;
        var outside = Directory.CreateTempSubdirectory("fyp-outside-").FullName;
        var profileClip = Path.Combine(CorePaths.UserData, "leak.mp4");
        try
        {
            File.WriteAllText(Path.Combine(outside, "clip.mp4"), "clip");
            File.WriteAllText(Path.Combine(outside, "notes.txt"), "secret");
            Directory.CreateDirectory(Path.Combine(outside, ".hidden"));
            File.WriteAllText(Path.Combine(outside, ".hidden", "h.mp4"), "secret");
            Directory.CreateDirectory(CorePaths.UserData);
            File.WriteAllText(profileClip, "secret");
            Directory.CreateSymbolicLink(Path.Combine(assets, "videos"), outside);
            File.CreateSymbolicLink(Path.Combine(outside, "notes.mp4"), Path.Combine(outside, "notes.txt"));
            File.CreateSymbolicLink(Path.Combine(outside, "hidden.mp4"), Path.Combine(outside, ".hidden", "h.mp4"));
            File.CreateSymbolicLink(Path.Combine(outside, "profile.mp4"), profileClip);

            using var server = new WebAssetServer(web) { AssetsRoot = () => assets, DisabledAssets = () => null };
            using var http = Client();
            var url = server.AssetUrl("videos/clip.mp4");
            using (var stranger = Client())
                Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync(url)).StatusCode);
            var response = await http.GetAsync(url + "?ccp_t=" + server.Token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("clip", await response.Content.ReadAsStringAsync());
            string P(string rel) => "/" + WebAssetServer.AssetsPrefix + rel;
            Assert.Null(server.ResolveFile(P("videos/notes.txt")));     // not media
            Assert.Null(server.ResolveFile(P("videos/notes.mp4")));     // media name, non-media target
            Assert.Null(server.ResolveFile(P("videos/hidden.mp4")));    // target in a dot-folder
            Assert.Null(server.ResolveFile(P("videos/profile.mp4")));   // target in the profile
        }
        finally
        {
            File.Delete(profileClip);
            Directory.Delete(web, true);
            Directory.Delete(assets, true);
            Directory.Delete(outside, true);
        }
    }

    /// <summary>ccp-bugs#1703, 7.5.1: a player's link may lead to a hidden folder (~/.media/gifs) or to the default library
    /// in the profile. For You, Candy Rose and the Back Room walls got a 404 for every file in it while flashes, which read
    /// the file directly, showed them. Nothing hidden past the link, and nothing else in the profile, is served.</summary>
    [Fact]
    public void AssetsServeALinkIntoAHiddenFolderOrTheDefaultLibrary_ButNothingHiddenPastIt()
    {
        Symlinks.RequireOrSkip();
        var dir = Directory.CreateTempSubdirectory("ccp-hidden-link-").FullName;
        var library = Path.Combine(CorePaths.UserData, "assets");
        var old = Path.Combine(library, "images", "ccp-link-" + Guid.NewGuid().ToString("N"));
        var temp = Path.Combine(library, ".temp", "ccp-link-" + Guid.NewGuid().ToString("N"));
        try
        {
            string Folder(params string[] parts) => Directory.CreateDirectory(Path.Combine(new[] { dir }.Concat(parts).ToArray())).FullName;
            string web = Folder("web"), images = Folder("assets", "images"), hidden = Folder(".media", "gifs"), other = Folder(".other");
            File.WriteAllText(Path.Combine(hidden, "a.gif"), "a");
            File.WriteAllText(Path.Combine(Folder(".media", "gifs", ".private"), "b.gif"), "b");
            File.WriteAllText(Path.Combine(other, "c.gif"), "c");
            Directory.CreateDirectory(old);
            Directory.CreateDirectory(temp);
            File.WriteAllText(Path.Combine(old, "d.gif"), "d");
            File.WriteAllText(Path.Combine(temp, "e.gif"), "e");
            Directory.CreateSymbolicLink(Path.Combine(images, "GIFS"), hidden);
            File.CreateSymbolicLink(Path.Combine(images, "one.gif"), Path.Combine(hidden, "a.gif"));
            File.CreateSymbolicLink(Path.Combine(hidden, "private.gif"), Path.Combine(hidden, ".private", "b.gif"));
            File.CreateSymbolicLink(Path.Combine(hidden, "other.gif"), Path.Combine(other, "c.gif"));
            Directory.CreateSymbolicLink(Path.Combine(images, "old"), old);
            Directory.CreateSymbolicLink(Path.Combine(images, "temp"), temp);

            using var server = new WebAssetServer(web) { AssetsRoot = () => Path.Combine(dir, "assets"), DisabledAssets = () => null };
            string? Serve(string rel) => server.ResolveFile("/" + WebAssetServer.AssetsPrefix + rel);
            Assert.NotNull(Serve("images/GIFS/a.gif"));
            Assert.NotNull(Serve("images/one.gif"));
            Assert.NotNull(Serve("images/old/d.gif"));
            Assert.Null(Serve("images/GIFS/.private/b.gif"));    // the request itself names a dot-folder
            Assert.Null(Serve("images/GIFS/private.gif"));       // a second link into one
            Assert.Null(Serve("images/GIFS/other.gif"));
            Assert.Null(Serve("images/temp/e.gif"));             // the app's own temporary files
            Assert.Null(Serve("images/GIFS/../../../.other/c.gif"));
        }
        finally
        {
            Directory.Delete(dir, true);
            if (Directory.Exists(old)) Directory.Delete(old, true);
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    /// <summary>T&amp;C lists the files behind a link in the picked folder (EnumerateTcFolderSources), so it must serve them.</summary>
    [Fact]
    public void ThePickedTcFolderServesLinkedMedia_ButNotOtherFilesOrTheProfile()
    {
        Symlinks.RequireOrSkip();
        var dir = Directory.CreateTempSubdirectory("ccp-tc-link-").FullName;
        var profileImage = Path.Combine(CorePaths.UserData, "tc-link-leak.png");
        try
        {
            string web = Directory.CreateDirectory(Path.Combine(dir, "web")).FullName, picked = Directory.CreateDirectory(Path.Combine(dir, "picked")).FullName;
            var outside = Directory.CreateDirectory(Path.Combine(dir, "outside")).FullName;
            File.WriteAllText(Path.Combine(outside, "a.png"), "a");
            File.WriteAllText(Path.Combine(outside, "notes.txt"), "secret");
            Directory.CreateDirectory(CorePaths.UserData);
            File.WriteAllText(profileImage, "secret");
            Directory.CreateSymbolicLink(Path.Combine(picked, "linked"), outside);
            File.CreateSymbolicLink(Path.Combine(picked, "notes.png"), Path.Combine(outside, "notes.txt"));
            File.CreateSymbolicLink(Path.Combine(picked, "profile.png"), profileImage);

            using var server = new WebAssetServer(web) { AssetsRoot = () => null, DisabledAssets = () => null };
            server.SetTcFolder(picked);
            string? Serve(string rel) => server.ResolveFile(new Uri(server.TcFolderUrl(rel)).AbsolutePath);
            Assert.NotNull(Serve("linked/a.png"));
            Assert.Null(Serve("linked/notes.txt"));
            Assert.Null(Serve("notes.png"));
            Assert.Null(Serve("profile.png"));
            Assert.Null(Serve("../outside/a.png"));
        }
        finally
        {
            File.Delete(profileImage);
            Directory.Delete(dir, true);
        }
    }

    /// <summary>A link target with <c>..</c> after a folder link: the OS follows the folder link first, so
    /// <c>s/../secret.txt</c> leaves the root even though the text collapses to a path inside it.</summary>
    [Fact]
    public void AssetLinkWithDotDotAfterAFolderLink_DoesNotEscapeTheRoot()
    {
        Symlinks.RequireOrSkip();
        var web = Directory.CreateTempSubdirectory("fyp-web-").FullName;
        var assets = Directory.CreateTempSubdirectory("fyp-assets-").FullName;
        var outside = Directory.CreateTempSubdirectory("fyp-outside-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(outside, "inner"));
            File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
            Directory.CreateDirectory(Path.Combine(assets, "videos"));
            Directory.CreateSymbolicLink(Path.Combine(assets, "videos", "s"), Path.Combine(outside, "inner"));
            // The target uses the platform separator: Windows reads a '/' inside a link target as part of a
            // name ("The filename, directory name, or volume label syntax is incorrect").
            File.CreateSymbolicLink(Path.Combine(assets, "videos", "a.mp4"), Path.Combine("s", "..", "secret.txt"));
            // POSIX follows s first, so the OS does escape. Windows may collapse the '..' in the target text
            // before it follows s, so the escape itself is pinned on POSIX only; the server refuses it on both.
            if (!OperatingSystem.IsWindows())
                Assert.Equal("secret", File.ReadAllText(Path.Combine(assets, "videos", "a.mp4")));

            using var server = new WebAssetServer(web) { AssetsRoot = () => assets, DisabledAssets = () => null };
            Assert.Null(server.ResolveFile("/" + WebAssetServer.AssetsPrefix + "videos/a.mp4"));
        }
        finally
        {
            Directory.Delete(web, true);
            Directory.Delete(assets, true);
            Directory.Delete(outside, true);
        }
    }

    [Fact]
    public async Task WhisperHosts_ServeOnlyAudioWithToken_AndRefuseTraversalAndLinks()
    {
        var dir = Directory.CreateTempSubdirectory("pbp-audio-").FullName;
        try
        {
            var audio = Directory.CreateDirectory(Path.Combine(dir, "audio")).FullName;
            File.WriteAllText(Path.Combine(audio, "a one.mp3"), "clip");
            File.WriteAllText(Path.Combine(audio, "words.json"), "manifest");
            File.WriteAllText(Path.Combine(dir, "outside.mp3"), "outside");
            using var server = new WebAssetServer(dir) { SubAudioRoot = () => audio, WordsRoot = () => audio };
            using var http = Client();
            foreach (var host in new[] { "ccp.subaudio", "ccp.words" })
            {
                var url = server.WhisperUrl($"https://{host}/a%20one.mp3");
                using var first = Client();
                Assert.Equal(HttpStatusCode.Forbidden, (await first.GetAsync(url)).StatusCode);
                var response = await http.GetAsync(url + "?ccp_t=" + server.Token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal("audio/mpeg", response.Content.Headers.ContentType!.MediaType);
                Assert.Equal("clip", await response.Content.ReadAsStringAsync());
                Assert.Null(server.ResolveFile($"/{host}/words.json"));
                Assert.Null(server.ResolveFile($"/{host}/%2e%2e/outside.mp3"));
                // A new client proves each host still needs authentication after a cookie-bearing request.
                using var unauth = Client();
                Assert.Equal(HttpStatusCode.Forbidden, (await unauth.GetAsync(url)).StatusCode);
            }
            Symlinks.RequireOrSkip();   // last, so the token and traversal checks above always run
            File.CreateSymbolicLink(Path.Combine(audio, "link.mp3"), Path.Combine(dir, "outside.mp3"));
            Assert.Null(server.ResolveFile("/ccp.words/link.mp3"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task ArtPrefix_ServesShippedImagesWithCookie_AndConfinesPaths()
    {
        using var s = Make().server;
        using var http = Client();
        var origin = $"http://127.0.0.1:{s.Port}/";
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(origin + "__art__/boons/afterglow.png")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(s.Url("game/index.html"))).StatusCode);
        foreach (var rel in new[] { "boons/afterglow.png", "biomes/casino.png", "bubbles/gold_droplet.png", "guide/intro.png" })
        {
            var expected = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "assets", "Chaos", rel));
            var response = await http.GetAsync(origin + "__art__/" + rel);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/png", response.Content.Headers.ContentType!.MediaType);
            Assert.Equal(expected, await response.Content.ReadAsByteArrayAsync());
        }
        Assert.Null(s.ResolveFile("/__art__/%2e%2e/secret.txt"));
        Assert.Null(s.ResolveFile("/__art__/missing.png"));
    }

    [Fact]
    public async Task SharedServer_ServesTheShippedIntakePage()
    {
        using var http = Client();
        var res = await http.GetAsync(WebAssetServer.Shared.Url("intake/index.html"));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("<html", (await res.Content.ReadAsStringAsync()).ToLowerInvariant());
    }

    [Fact]
    public async Task ArcademySpiralScripts_RewriteOnServe_ForGetAndHead_AndServeSavedLoomGif()
    {
        const string gif = "R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7";
        var slug = "ws-" + Guid.NewGuid().ToString("N")[..10];
        var webRoot = Path.Combine(ConditioningControlPanel.Tests.SourceRoots.RepoRoot, "Assets", "web");
        Assert.Equal(TestUserDataProfile.Root, CorePaths.UserData);
        Assert.True(ConditioningControlPanel.Services.Chaos.DtrhLoomStore.Save(slug, gif, null, false).Ok);
        try
        {
            using var server = new WebAssetServer(webRoot);
            using var http = Client();
            var origin = $"http://127.0.0.1:{server.Port}";
            var spiralPath = $"/__spirals__/loom_{slug}.gif";
            using (var unauth = Client(cookies: false))
                Assert.Equal(HttpStatusCode.Forbidden, (await unauth.GetAsync(origin + spiralPath)).StatusCode);

            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(server.Url("arcademy/index.html"))).StatusCode);

            var gifRes = await http.GetAsync(origin + spiralPath);
            Assert.Equal(HttpStatusCode.OK, gifRes.StatusCode);
            Assert.Equal("image/gif", gifRes.Content.Headers.ContentType!.MediaType);
            Assert.Equal(Convert.FromBase64String(gif), await gifRes.Content.ReadAsByteArrayAsync());

            var shellGet = await http.GetAsync(origin + "/arcademy/shell/shell.js");
            Assert.Equal(HttpStatusCode.OK, shellGet.StatusCode);
            Assert.Equal("text/javascript", shellGet.Content.Headers.ContentType!.MediaType);
            var shellBody = await shellGet.Content.ReadAsStringAsync();
            Assert.Contains("!/^\\/__spirals__\\/loom_[a-z0-9_-]{1,24}\\.gif$/.test(u)", shellBody);
            Assert.Contains("if (/^(?:https:\\/\\/|\\/__spirals__\\/)/.test(file)) return file;", shellBody);
            Assert.DoesNotContain("!/^https:\\/\\/ccp\\.spirals\\//.test(u)", shellBody);

            var shellHead = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, origin + "/arcademy/shell/shell.js"));
            Assert.Equal(HttpStatusCode.OK, shellHead.StatusCode);
            Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(shellBody), shellHead.Content.Headers.ContentLength);
            Assert.Empty(await shellHead.Content.ReadAsByteArrayAsync());

            var spiralsGet = await http.GetAsync(origin + "/arcademy/games/instant-recall/spirals.js");
            Assert.Equal(HttpStatusCode.OK, spiralsGet.StatusCode);
            var spiralsBody = await spiralsGet.Content.ReadAsStringAsync();
            Assert.Contains("const LOOM_RE = /^\\/__spirals__\\/loom_/;", spiralsBody);
            Assert.DoesNotContain("const LOOM_RE = /^https:\\/\\/ccp\\.spirals\\/loom_/;", spiralsBody);

            var spiralsHead = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, origin + "/arcademy/games/instant-recall/spirals.js"));
            Assert.Equal(HttpStatusCode.OK, spiralsHead.StatusCode);
            Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(spiralsBody), spiralsHead.Content.Headers.ContentLength);
            Assert.Empty(await spiralsHead.Content.ReadAsByteArrayAsync());
        }
        finally
        {
            ConditioningControlPanel.Services.Chaos.DtrhLoomStore.Delete(slug);
        }
    }

    /// <summary>The dressing room's ../build/ (owner 2026-12-08): her files from the private folder, only the model,
    /// index, texture and sound files DressingRoom.Serves lists; nothing at all when the folder is not set.</summary>
    [Fact]
    public void DressingRoomFilesComeOnlyFromHerFolder()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-dress-").FullName;
        var web = Path.Combine(dir, "web");
        var files = Path.Combine(dir, "her");
        Directory.CreateDirectory(web);
        Directory.CreateDirectory(Path.Combine(files, "hair"));
        Directory.CreateDirectory(Path.Combine(files, "work"));
        File.WriteAllText(Path.Combine(files, "manifest.json"), "{}");
        File.WriteAllText(Path.Combine(files, "hair", "index.json"), "{}");
        File.WriteAllText(Path.Combine(files, "work", "notes.json"), "{}");
        File.WriteAllText(Path.Combine(dir, "secret.json"), "{}");
        string? folder = null;
        using var server = new WebAssetServer(web) { Avatar3dRoot = () => folder };
        Assert.Null(server.ResolveFile("/dressing/build/manifest.json"));
        folder = files;
        Assert.Equal(Path.Combine(files, "manifest.json"), server.ResolveFile("/dressing/build/manifest.json"));
        Assert.Equal(Path.Combine(files, "hair", "index.json"), server.ResolveFile("/dressing/build/hair/index.json"));
        Assert.Null(server.ResolveFile("/dressing/build/work/notes.json"));
        Assert.Null(server.ResolveFile("/dressing/build/hair/missing.glb"));
        Assert.Null(server.ResolveFile("/dressing/build/../secret.json"));
        Assert.Null(server.ResolveFile("/dressing/build/hair/%2e%2e/%2e%2e/secret.json"));
        Assert.Null(server.ResolveFile("/dressing/build/"));
    }

    static byte[] MakePng(int width, int height, Func<int, int, SKColor> pixelAt)
    {
        using var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                bmp.SetPixel(x, y, pixelAt(x, y));
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    static byte[] MakeDeltaTestGif()
    {
        // Minimal valid 4-frame 4x4 GIF89a exercising Keep and RestorePrevious delta frames.
        // Color indices: 0=Red, 1=Green, 2=Blue, 3=Transparent(index 3).
        var ms = new MemoryStream();
        void W(params byte[] b) => ms.Write(b, 0, b.Length);
        void W16(ushort v) { ms.WriteByte((byte)(v & 0xFF)); ms.WriteByte((byte)(v >> 8)); }
        // Write 5-bit LZW helper (minCodeSize = 4 -> 5 bits per code, dictionary starts at 18 and doesn't reach 32 until 15th pixel, while frames have <= 16 pixels if we emit Clear!).
        void WriteFrame(int left, int top, int w, int h, int disposal, int transparentIdx, byte[] pixels)
        {
            // Graphic Control Extension: disposal bits [4:2], transparent flag bit 0
            byte packedGce = (byte)(((disposal & 0x07) << 2) | (transparentIdx >= 0 ? 1 : 0));
            W(0x21, 0xF9, 0x04, packedGce);
            W16(10); // 100 ms delay -> 10 fps
            W((byte)(transparentIdx >= 0 ? transparentIdx : 0), 0x00);
            // Image Descriptor
            W(0x2C);
            W16((ushort)left); W16((ushort)top); W16((ushort)w); W16((ushort)h);
            W(0x00); // no local color table

            // 5-bit LZW (minCodeSize = 4) with periodic Clear every 10 pixels so code width stays 5 bits always.
            ms.WriteByte(4);
            var bytes = new List<byte>();
            int acc = 0, bits = 0;
            void Emit5(int code)
            {
                acc |= code << bits;
                bits += 5;
                while (bits >= 8) { bytes.Add((byte)(acc & 0xFF)); acc >>= 8; bits -= 8; }
            }
            Emit5(16); // Clear
            for (int i = 0; i < pixels.Length; i++)
            {
                if (i > 0 && i % 10 == 0) Emit5(16);
                Emit5(pixels[i]);
            }
            Emit5(17); // EOI
            if (bits > 0) bytes.Add((byte)(acc & 0xFF));
            ms.WriteByte((byte)bytes.Count);
            ms.Write(bytes.ToArray(), 0, bytes.Count);
            ms.WriteByte(0x00); // block terminator
        }

        // Header + Logical Screen Descriptor (4x4, Global Color Table size 2^(3+1)=16 entries -> 0xF3)
        W(0x47, 0x49, 0x46, 0x38, 0x39, 0x61); // GIF89a
        W16(4); W16(4);
        W(0xF3, 0x00, 0x00);
        // 16 RGB palette entries: 0=Red, 1=Green, 2=Blue, 3..15=Black
        W(255, 0, 0);
        W(0, 255, 0);
        W(0, 0, 255);
        for (int i = 3; i < 16; i++) W(0, 0, 0);
        // Netscape loop extension
        W(0x21, 0xFF, 0x0B);
        W(System.Text.Encoding.ASCII.GetBytes("NETSCAPE2.0"));
        W(0x03, 0x01, 0x00, 0x00, 0x00);

        // Frame 0: full 4x4 red (disposal=1 Keep)
        WriteFrame(0, 0, 4, 4, disposal: 1, transparentIdx: -1, Enumerable.Repeat((byte)0, 16).ToArray());
        // Frame 1: 2x4 right half green (disposal=1 Keep -> left red, right green)
        WriteFrame(2, 0, 2, 4, disposal: 1, transparentIdx: -1, Enumerable.Repeat((byte)1, 8).ToArray());
        // Frame 2: 2x2 top-left blue (disposal=3 RestorePrevious -> shows blue top-left + green right, then restores to Frame 1!)
        WriteFrame(0, 0, 2, 2, disposal: 3, transparentIdx: -1, Enumerable.Repeat((byte)2, 4).ToArray());
        // Frame 3: 1x1 bottom-right red-delta (disposal=1 Keep -> top-left MUST be RED again from Frame 1, not Blue from Frame 2!)
        WriteFrame(3, 3, 1, 1, disposal: 1, transparentIdx: 3, new byte[] { 3 });

        W(0x3B); // GIF trailer
        return ms.ToArray();
    }

    [Fact]
    public async Task RaceAtlas_DecodesStillPngWithCabinetBackgroundAndCorsHeaders()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-atlas-still-").FullName;
        try
        {
            var web = Directory.CreateDirectory(Path.Combine(dir, "web")).FullName;
            var assets = Directory.CreateDirectory(Path.Combine(dir, "assets", "images")).FullName;
            var assetsRoot = Path.Combine(dir, "assets");
            // Left half transparent, right half bright green, 40x20 aspect=2
            File.WriteAllBytes(Path.Combine(assets, "split.png"),
                MakePng(40, 20, (x, _) => x < 20 ? SKColors.Transparent : new SKColor(0, 220, 40, 255)));

            using var server = new WebAssetServer(web) { AssetsRoot = () => assetsRoot, DisabledAssets = () => null };
            using var http = Client();

            // OPTIONS preflight returns 204 + CORS headers without requiring token
            var optReq = new HttpRequestMessage(HttpMethod.Options, server.RaceAtlasAssetUrl("images/split.png", 256));
            optReq.Headers.TryAddWithoutValidation("Origin", "ccp-race://game");
            var optRes = await http.SendAsync(optReq);
            Assert.Equal(HttpStatusCode.NoContent, optRes.StatusCode);
            Assert.Equal("ccp-race://game", Assert.Single(optRes.Headers.GetValues("Access-Control-Allow-Origin")));
            Assert.Contains("X-Atlas-Frames", Assert.Single(optRes.Headers.GetValues("Access-Control-Expose-Headers")));

            var url = server.RaceAtlasAssetUrl("images/split.png", 256) + "&ccp_t=" + server.Token;
            var getReq = new HttpRequestMessage(HttpMethod.Get, url);
            getReq.Headers.TryAddWithoutValidation("Origin", "ccp-race://game");
            var res = await http.SendAsync(getReq);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("ccp-race://game", Assert.Single(res.Headers.GetValues("Access-Control-Allow-Origin")));
            Assert.Equal("1", Assert.Single(res.Headers.GetValues("X-Atlas-Frames")));
            Assert.Equal("1", Assert.Single(res.Headers.GetValues("X-Atlas-Cols")));
            Assert.Equal("0", Assert.Single(res.Headers.GetValues("X-Atlas-Fps")));
            Assert.Equal("2", Assert.Single(res.Headers.GetValues("X-Atlas-Aspect")));
            Assert.Equal("256", Assert.Single(res.Headers.GetValues("X-Atlas-TilePx")));

            var bytes = await res.Content.ReadAsByteArrayAsync();
            using var decoded = SKBitmap.Decode(bytes);
            Assert.NotNull(decoded);
            Assert.Equal(256, decoded!.Width);
            Assert.Equal(256, decoded.Height);
            // Left half composited onto #15121b cabinet color
            var left = decoded.GetPixel(32, 128);
            Assert.InRange(left.Red, 18, 25);
            Assert.InRange(left.Green, 15, 22);
            Assert.InRange(left.Blue, 24, 31);
            // Right half stays bright green
            var right = decoded.GetPixel(220, 128);
            Assert.True(right.Green > 180 && right.Red < 40);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task RaceAtlas_DecodesDeltaAnimatedGifHonoringKeepAndRestorePrevious()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-atlas-gif-").FullName;
        try
        {
            var web = Directory.CreateDirectory(Path.Combine(dir, "web")).FullName;
            var assets = Directory.CreateDirectory(Path.Combine(dir, "assets")).FullName;
            File.WriteAllBytes(Path.Combine(assets, "delta.gif"), MakeDeltaTestGif());

            using var server = new WebAssetServer(web) { AssetsRoot = () => assets, DisabledAssets = () => null };
            using var http = Client();
            var res = await http.GetAsync(server.RaceAtlasAssetUrl("delta.gif", 256) + "&ccp_t=" + server.Token);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.Equal("4", Assert.Single(res.Headers.GetValues("X-Atlas-Frames")));
            Assert.Equal("4", Assert.Single(res.Headers.GetValues("X-Atlas-Cols")));
            double fps = double.Parse(Assert.Single(res.Headers.GetValues("X-Atlas-Fps")), CultureInfo.InvariantCulture);
            Assert.InRange(fps, 0.5, 18.0);
            Assert.Equal("256", Assert.Single(res.Headers.GetValues("X-Atlas-TilePx")));

            var bytes = await res.Content.ReadAsByteArrayAsync();
            using var sheet = SKBitmap.Decode(bytes);
            Assert.NotNull(sheet);
            Assert.Equal(256, sheet!.Width);
            Assert.Equal(256, sheet.Height);

            // Cell size = 64x64 on row 0 (y=16 top-left quadrant, y=48 bottom-right)
            // Cell 0: full red
            var c0 = sheet.GetPixel(16, 16);
            Assert.True(c0.Red > 200 && c0.Green < 40 && c0.Blue < 40);
            // Cell 1 (x=64..128): left red, right green
            var c1Left = sheet.GetPixel(64 + 12, 16);
            var c1Right = sheet.GetPixel(64 + 52, 16);
            Assert.True(c1Left.Red > 200 && c1Left.Green < 40);
            Assert.True(c1Right.Green > 200 && c1Right.Red < 40);
            // Cell 2 (x=128..192): blue top-left, green top-right
            var c2TopLeft = sheet.GetPixel(128 + 12, 12);
            var c2TopRight = sheet.GetPixel(128 + 52, 12);
            Assert.True(c2TopLeft.Blue > 200 && c2TopLeft.Red < 40);
            Assert.True(c2TopRight.Green > 200 && c2TopRight.Red < 40);
            // Cell 3 (x=192..256): RestorePrevious on frame 2 restored red top-left + green top-right!
            var c3TopLeft = sheet.GetPixel(192 + 12, 12);
            var c3TopRight = sheet.GetPixel(192 + 52, 12);
            Assert.True(c3TopLeft.Red > 200 && c3TopLeft.Blue < 40);
            Assert.True(c3TopRight.Green > 200 && c3TopRight.Red < 40);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task RaceAtlas_ExtractsVideoPosterWithOpenCvSharp()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-atlas-mp4-").FullName;
        try
        {
            var web = Directory.CreateDirectory(Path.Combine(dir, "web")).FullName;
            var assets = Directory.CreateDirectory(Path.Combine(dir, "assets")).FullName;
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "bubblecount-2s.mp4"), Path.Combine(assets, "clip.mp4"));

            using var server = new WebAssetServer(web) { AssetsRoot = () => assets, DisabledAssets = () => null };
            using var http = Client();
            var res = await http.GetAsync(server.RaceAtlasAssetUrl("clip.mp4", 256) + "&ccp_t=" + server.Token);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            int frames = int.Parse(Assert.Single(res.Headers.GetValues("X-Atlas-Frames")), CultureInfo.InvariantCulture);
            Assert.InRange(frames, 2, 16);
            Assert.Equal("4", Assert.Single(res.Headers.GetValues("X-Atlas-Cols")));
            double fps = double.Parse(Assert.Single(res.Headers.GetValues("X-Atlas-Fps")), CultureInfo.InvariantCulture);
            Assert.InRange(fps, 0.5, 18.0);
            Assert.Equal("256", Assert.Single(res.Headers.GetValues("X-Atlas-TilePx")));

            var bytes = await res.Content.ReadAsByteArrayAsync();
            using var poster = SKBitmap.Decode(bytes);
            Assert.NotNull(poster);
            Assert.Equal(256, poster!.Width);
            Assert.Equal(256, poster.Height);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task RaceAtlas_EnforcesPxWhitelistSecurityAndScrolllerEndpoint()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-atlas-sec-").FullName;
        try
        {
            var web = Directory.CreateDirectory(Path.Combine(dir, "web")).FullName;
            var assets = Directory.CreateDirectory(Path.Combine(dir, "assets")).FullName;
            var folder = Directory.CreateDirectory(Path.Combine(dir, "picked")).FullName;
            var scrolller = Directory.CreateDirectory(Path.Combine(dir, "scrolller-cache")).FullName;
            var outside = Directory.CreateDirectory(Path.Combine(dir, "outside")).FullName;
            var png = MakePng(8, 8, (_, _) => SKColors.White);

            File.WriteAllBytes(Path.Combine(assets, "ok.png"), png);
            File.WriteAllBytes(Path.Combine(assets, "disabled.png"), png);
            File.WriteAllBytes(Path.Combine(assets, "audio.mp3"), new byte[] { 1, 2 });
            File.WriteAllText(Path.Combine(assets, "icon.svg"), "<svg/>");
            File.WriteAllText(Path.Combine(assets, "data.json"), "{}");
            Directory.CreateDirectory(Path.Combine(assets, ".hidden"));
            File.WriteAllBytes(Path.Combine(assets, ".hidden", "secret.png"), png);
            File.WriteAllBytes(Path.Combine(folder, "pick.png"), png);
            File.WriteAllBytes(Path.Combine(scrolller, "cached.png"), png);
            File.WriteAllBytes(Path.Combine(outside, "leak.png"), png);

            using var server = new WebAssetServer(web)
            {
                AssetsRoot = () => assets,
                DisabledAssets = () => new[] { "disabled.png" }
            };
            server.SetGlassroadFolder(folder);
            server.SetGlassroadScrolllerFolder(scrolller);
            using var http = Client(cookies: false);
            var origin = $"http://127.0.0.1:{server.Port}";

            // Valid sizes (128, 256, 512, omitted=512) and HEAD
            foreach (var q in new[] { "", "?px=128", "?px=256", "?px=512" })
            {
                var sep = q.Length == 0 ? "?" : "&";
                var r = await http.GetAsync($"{origin}/ccp.race-atlas/assets/ok.png{q}{sep}ccp_t={server.Token}");
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
                var expectedPx = q.Length == 0 ? "512" : q[4..];
                Assert.Equal(expectedPx, Assert.Single(r.Headers.GetValues("X-Atlas-TilePx")));
            }
            var head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head,
                $"{origin}/ccp.race-atlas/assets/ok.png?px=128&ccp_t={server.Token}"));
            Assert.Equal(HttpStatusCode.OK, head.StatusCode);
            Assert.Empty(await head.Content.ReadAsByteArrayAsync());

            // Bad ?px values -> 400
            foreach (var badPx in new[] { "64", "1024", "0", "abc", "128,256" })
                Assert.Equal(HttpStatusCode.BadRequest,
                    (await http.GetAsync($"{origin}/ccp.race-atlas/assets/ok.png?px={badPx}&ccp_t={server.Token}")).StatusCode);

            // Missing/bad token -> 403
            Assert.Equal(HttpStatusCode.Forbidden,
                (await http.GetAsync($"{origin}/ccp.race-atlas/assets/ok.png?px=256")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden,
                (await http.GetAsync($"{origin}/ccp.race-atlas/assets/ok.png?px=256&ccp_t=wrong")).StatusCode);

            // Dot-segments, traversal, audio/svg/json, disabled asset -> 404
            Assert.Equal(HttpStatusCode.NotFound,
                (await http.GetAsync($"{origin}/ccp.race-atlas/assets/.hidden/secret.png?px=256&ccp_t={server.Token}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await http.GetAsync($"{origin}/ccp.race-atlas/assets/%2e%2e/outside/leak.png?px=256&ccp_t={server.Token}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await http.GetAsync($"{origin}/ccp.race-atlas/assets/audio.mp3?px=256&ccp_t={server.Token}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await http.GetAsync($"{origin}/ccp.race-atlas/assets/icon.svg?px=256&ccp_t={server.Token}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await http.GetAsync($"{origin}/ccp.race-atlas/assets/data.json?px=256&ccp_t={server.Token}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await http.GetAsync($"{origin}/ccp.race-atlas/assets/disabled.png?px=256&ccp_t={server.Token}")).StatusCode);

            // Folder route & generation check + symlink check
            var folderAtlas = server.RaceAtlasFolderUrl("pick.png", 128) + $"&ccp_t={server.Token}";
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(folderAtlas)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await http.GetAsync($"{origin}/ccp.race-atlas/folder/99999/pick.png?px=128&ccp_t={server.Token}")).StatusCode);

            // Scrolller persistent cache routes (/ccp.race-scrolller/ and /ccp.race-atlas/scrolller/)
            Assert.Equal(HttpStatusCode.OK,
                (await http.GetAsync(server.GlassroadScrolllerUrl("cached.png") + $"?ccp_t={server.Token}")).StatusCode);
            Assert.Equal(HttpStatusCode.OK,
                (await http.GetAsync(server.RaceAtlasScrolllerUrl("cached.png", 256) + $"&ccp_t={server.Token}")).StatusCode);

            if (OperatingSystem.IsLinux())
            {
                var profileImage = Path.Combine(CorePaths.UserData, "gr-link-leak.png");
                Directory.CreateDirectory(CorePaths.UserData);
                File.WriteAllBytes(profileImage, png);
                Directory.CreateDirectory(Path.Combine(outside, ".hidden"));
                File.WriteAllBytes(Path.Combine(outside, ".hidden", "secret.png"), png);
                File.WriteAllText(Path.Combine(outside, "notes.txt"), "secret");
                File.WriteAllBytes(Path.Combine(outside, "song.mp3"), new byte[] { 1, 2 });
                try
                {
                    File.CreateSymbolicLink(Path.Combine(folder, "escape.png"), Path.Combine(outside, "leak.png"));
                    Directory.CreateSymbolicLink(Path.Combine(folder, "linked"), outside);
                    File.CreateSymbolicLink(Path.Combine(folder, "profile.png"), profileImage);
                    File.CreateSymbolicLink(Path.Combine(folder, "bad.png"), Path.Combine(outside, "notes.txt"));
                    File.CreateSymbolicLink(Path.Combine(folder, "audio.png"), Path.Combine(outside, "song.mp3"));

                    // User-placed external media symlinks are allowed
                    Assert.Equal(HttpStatusCode.OK,
                        (await http.GetAsync(server.RaceAtlasFolderUrl("escape.png", 128) + $"&ccp_t={server.Token}")).StatusCode);
                    Assert.Equal(HttpStatusCode.OK,
                        (await http.GetAsync(server.RaceAtlasFolderUrl("linked/leak.png", 128) + $"&ccp_t={server.Token}")).StatusCode);
                    Assert.Equal(HttpStatusCode.OK,
                        (await http.GetAsync(server.GlassroadFolderUrl("escape.png") + $"?ccp_t={server.Token}")).StatusCode);
                    Assert.Equal(HttpStatusCode.OK,
                        (await http.GetAsync(server.GlassroadFolderUrl("linked/leak.png") + $"?ccp_t={server.Token}")).StatusCode);

                    // Profile folder, dot-folder past the link, non-media, and audio remain refused
                    Assert.Equal(HttpStatusCode.NotFound,
                        (await http.GetAsync(server.RaceAtlasFolderUrl("profile.png", 128) + $"&ccp_t={server.Token}")).StatusCode);
                    Assert.Equal(HttpStatusCode.NotFound,
                        (await http.GetAsync(server.RaceAtlasFolderUrl("linked/.hidden/secret.png", 128) + $"&ccp_t={server.Token}")).StatusCode);
                    Assert.Equal(HttpStatusCode.NotFound,
                        (await http.GetAsync(server.RaceAtlasFolderUrl("bad.png", 128) + $"&ccp_t={server.Token}")).StatusCode);
                    Assert.Equal(HttpStatusCode.NotFound,
                        (await http.GetAsync(server.RaceAtlasFolderUrl("audio.png", 128) + $"&ccp_t={server.Token}")).StatusCode);
                    Assert.Equal(HttpStatusCode.NotFound,
                        (await http.GetAsync(server.GlassroadFolderUrl("profile.png") + $"?ccp_t={server.Token}")).StatusCode);
                    Assert.Equal(HttpStatusCode.NotFound,
                        (await http.GetAsync(server.GlassroadFolderUrl("linked/.hidden/secret.png") + $"?ccp_t={server.Token}")).StatusCode);
                    Assert.Equal(HttpStatusCode.NotFound,
                        (await http.GetAsync(server.GlassroadFolderUrl("bad.png") + $"?ccp_t={server.Token}")).StatusCode);
                    Assert.Equal(HttpStatusCode.NotFound,
                        (await http.GetAsync(server.GlassroadFolderUrl("audio.png") + $"?ccp_t={server.Token}")).StatusCode);
                }
                finally { try { File.Delete(profileImage); } catch { } }
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task RaceAtlas_IsolatesDecodeSemaphoreFromPageServingAndTimesOutSlowDecodes()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-atlas-iso-").FullName;
        try
        {
            var web = Directory.CreateDirectory(Path.Combine(dir, "web", "game")).FullName;
            File.WriteAllText(Path.Combine(web, "index.html"), "<p>fast</p>");
            var assets = Directory.CreateDirectory(Path.Combine(dir, "assets")).FullName;
            var png = MakePng(4, 4, (_, _) => SKColors.Red);
            for (int i = 0; i < 4; i++) File.WriteAllBytes(Path.Combine(assets, $"p{i}.png"), png);

            using var releaseGate = new ManualResetEventSlim(false);
            using var threeEntered = new CountdownEvent(3);
            using var server = new WebAssetServer(Path.Combine(dir, "web"))
            {
                AssetsRoot = () => assets,
                DisabledAssets = () => null,
                AtlasDecodeTimeout = TimeSpan.FromMilliseconds(250),
                AtlasDecodeOverride = (path, px, _, ct) =>
                {
                    if (Path.GetFileName(path) == "p3.png")
                    {
                        WaitHandle.WaitAny(new[] { ct.WaitHandle });
                        ct.ThrowIfCancellationRequested();
                    }
                    threeEntered.Signal();
                    releaseGate.Wait(ct);
                    return new WebAssetServer.RaceAtlasEntry(new byte[] { 1, 2, 3 }, "image/webp", 1, 1, 0, "1", px);
                }
            };
            using var http = Client();
            var slowTasks = Enumerable.Range(0, 3)
                .Select(i => http.GetAsync(server.RaceAtlasAssetUrl($"p{i}.png", 128) + $"&ccp_t={server.Token}"))
                .ToArray();
            Assert.True(threeEntered.Wait(3000));

            // Even with all 3 atlas decode slots occupied, regular page/JS serving completes immediately!
            var pageRes = await http.GetAsync(server.Url("game/index.html"));
            Assert.Equal(HttpStatusCode.OK, pageRes.StatusCode);
            Assert.Equal("<p>fast</p>", await pageRes.Content.ReadAsStringAsync());

            releaseGate.Set();
            var slowResults = await Task.WhenAll(slowTasks);
            Assert.All(slowResults, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));

            // Hung decode returns 504 GatewayTimeout
            var hungRes = await http.GetAsync(server.RaceAtlasAssetUrl("p3.png", 128) + $"&ccp_t={server.Token}");
            Assert.Equal(HttpStatusCode.GatewayTimeout, hungRes.StatusCode);
        }
        finally { Directory.Delete(dir, true); }
    }

    internal static byte[] MakeExifJpeg(int width, int height, int orientation, Func<int, int, SKColor> pixelAt)
    {
        using var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                bmp.SetPixel(x, y, pixelAt(x, y));
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Jpeg, 95);
        var raw = data.ToArray();
        var exif = new byte[]
        {
            0xFF, 0xE1, 0x00, 0x22,
            (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0x00, 0x00,
            (byte)'I', (byte)'I', 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00,
            0x01, 0x00,
            0x12, 0x01, 0x03, 0x00, 0x01, 0x00, 0x00, 0x00, (byte)orientation, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00
        };
        var output = new byte[raw.Length + exif.Length];
        Buffer.BlockCopy(raw, 0, output, 0, 2);
        Buffer.BlockCopy(exif, 0, output, 2, exif.Length);
        Buffer.BlockCopy(raw, 2, output, 2 + exif.Length, raw.Length - 2);
        return output;
    }

    [Fact]
    public async Task RaceAtlas_AppliesExifLeftTopAndRightBottomInsideTileBounds()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-atlas-exif-").FullName;
        try
        {
            var web = Directory.CreateDirectory(Path.Combine(dir, "web")).FullName;
            var assets = Directory.CreateDirectory(Path.Combine(dir, "assets")).FullName;
            // 20x10 source: top-left quadrant (x < 10, y < 5) is bright red, rest is bright green.
            static SKColor Pixel(int x, int y) => x < 10 && y < 5 ? new SKColor(230, 20, 20, 255) : new SKColor(20, 220, 40, 255);
            File.WriteAllBytes(Path.Combine(assets, "lefttop.jpg"), MakeExifJpeg(20, 10, 5, Pixel));
            File.WriteAllBytes(Path.Combine(assets, "rightbottom.jpg"), MakeExifJpeg(20, 10, 7, Pixel));

            using var server = new WebAssetServer(web) { AssetsRoot = () => assets, DisabledAssets = () => null };
            using var http = Client();

            // LeftTop (5): (x, y) -> (y, x): red stays at top-left, green at bottom-right, aspect swapped 10/20 = 0.5
            var ltRes = await http.GetAsync(server.RaceAtlasAssetUrl("lefttop.jpg", 256) + $"&ccp_t={server.Token}");
            Assert.Equal(HttpStatusCode.OK, ltRes.StatusCode);
            Assert.Equal("0.5", Assert.Single(ltRes.Headers.GetValues("X-Atlas-Aspect")));
            using var ltBmp = SKBitmap.Decode(await ltRes.Content.ReadAsByteArrayAsync());
            Assert.NotNull(ltBmp);
            var ltRed = ltBmp!.GetPixel(32, 32);
            var ltGreen = ltBmp.GetPixel(220, 220);
            Assert.True(ltRed.Red > 160 && ltRed.Green < 70, $"Expected red at (32,32), got {ltRed}");
            Assert.True(ltGreen.Green > 160 && ltGreen.Red < 70, $"Expected green at (220,220), got {ltGreen}");

            // RightBottom (7): (x, y) -> (w - y, h - x): red moves to bottom-right, green at top-left, aspect 0.5
            var rbRes = await http.GetAsync(server.RaceAtlasAssetUrl("rightbottom.jpg", 256) + $"&ccp_t={server.Token}");
            Assert.Equal(HttpStatusCode.OK, rbRes.StatusCode);
            Assert.Equal("0.5", Assert.Single(rbRes.Headers.GetValues("X-Atlas-Aspect")));
            using var rbBmp = SKBitmap.Decode(await rbRes.Content.ReadAsByteArrayAsync());
            Assert.NotNull(rbBmp);
            var rbRed = rbBmp!.GetPixel(220, 220);
            var rbGreen = rbBmp.GetPixel(32, 32);
            Assert.True(rbRed.Red > 160 && rbRed.Green < 70, $"Expected red at (220,220), got {rbRed}");
            Assert.True(rbGreen.Green > 160 && rbGreen.Red < 70, $"Expected green at (32,32), got {rbGreen}");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task MediaAtlas_AliasServesAssetsFoldersTcFolderScrolllerAndWindowsWebView2Origins()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-media-atlas-").FullName;
        try
        {
            var web = Directory.CreateDirectory(Path.Combine(dir, "web")).FullName;
            // Dot-prefixed parent mimics Linux ~/.local/share/ConditioningControlPanel/assets
            var assets = Directory.CreateDirectory(Path.Combine(dir, ".local", "share", "ccp", "assets")).FullName;
            var hiddenInside = Directory.CreateDirectory(Path.Combine(assets, ".hidden")).FullName;
            var raceFolder = Directory.CreateDirectory(Path.Combine(dir, "picked-race")).FullName;
            var tcFolder = Directory.CreateDirectory(Path.Combine(dir, "picked-tc")).FullName;
            var scrolller = Directory.CreateDirectory(Path.Combine(dir, ".local", "share", "ccp", "scrolller-cache")).FullName;
            var png = MakePng(16, 16, (_, _) => SKColors.CornflowerBlue);

            File.WriteAllBytes(Path.Combine(assets, "pic.png"), png);
            File.WriteAllBytes(Path.Combine(hiddenInside, "secret.png"), png);
            File.WriteAllText(Path.Combine(assets, "vector.svg"), "<svg/>");
            File.WriteAllBytes(Path.Combine(raceFolder, "race.png"), png);
            File.WriteAllBytes(Path.Combine(tcFolder, "tc.png"), png);
            File.WriteAllBytes(Path.Combine(scrolller, "cached.png"), png);

            using var server = new WebAssetServer(web) { AssetsRoot = () => assets, DisabledAssets = () => null };
            server.SetGlassroadFolder(raceFolder);
            server.SetTcFolder(tcFolder);
            server.SetGlassroadScrolllerFolder(scrolller);
            using var http = Client();
            var origin = $"http://127.0.0.1:{server.Port}";

            // All 4 sub-routes under /ccp.media-atlas/ work (including ~/.local parent on Linux)
            foreach (var url in new[]
            {
                server.MediaAtlasAssetUrl("pic.png", 256) + $"&ccp_t={server.Token}",
                server.MediaAtlasFolderUrl("race.png", 128) + $"&ccp_t={server.Token}",
                server.MediaAtlasTcFolderUrl("tc.png", 128) + $"&ccp_t={server.Token}",
                server.MediaAtlasScrolllerUrl("cached.png", 256) + $"&ccp_t={server.Token}",
            })
            {
                var r = await http.GetAsync(url);
                Assert.Equal(HttpStatusCode.OK, r.StatusCode);
                Assert.Equal("1", Assert.Single(r.Headers.GetValues("X-Atlas-Frames")));
            }

            // Stale tc-folder generation, dot-folder inside root, SVG, and missing token stay refused
            Assert.Equal(HttpStatusCode.NotFound,
                (await http.GetAsync($"{origin}/ccp.media-atlas/tc-folder/9999/tc.png?px=128&ccp_t={server.Token}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await http.GetAsync($"{origin}/ccp.media-atlas/assets/.hidden/secret.png?px=128&ccp_t={server.Token}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await http.GetAsync($"{origin}/ccp.media-atlas/assets/vector.svg?px=128&ccp_t={server.Token}")).StatusCode);
            // Fresh client with no token/cookie is rejected with 403; client with cookie from prior query-token auth succeeds
            using (var unauth = Client())
                Assert.Equal(HttpStatusCode.Forbidden,
                    (await unauth.GetAsync($"{origin}/ccp.media-atlas/assets/pic.png?px=128")).StatusCode);
            Assert.Equal(HttpStatusCode.OK,
                (await http.GetAsync($"{origin}/ccp.media-atlas/assets/pic.png?px=128")).StatusCode);

            // Windows WebView2 (https://ccp.game, https://ccp.assets), Linux Electron (ccp-race://game), and loopback origins get CORS
            foreach (var allowedOrigin in new[] { "ccp-race://game", "https://ccp.game", "https://ccp.assets", $"http://127.0.0.1:{server.Port}", "http://localhost:8080" })
            {
                Assert.True(WebAssetServer.IsAllowedAtlasOrigin(allowedOrigin, server.Port), allowedOrigin);
                var req = new HttpRequestMessage(HttpMethod.Get, server.MediaAtlasAssetUrl("pic.png", 128) + $"&ccp_t={server.Token}");
                req.Headers.TryAddWithoutValidation("Origin", allowedOrigin);
                var res = await http.SendAsync(req);
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);
                Assert.Equal(allowedOrigin, Assert.Single(res.Headers.GetValues("Access-Control-Allow-Origin")));

                // Raw /ccp.assets/ also returns CORS for allowed origins (Electron https://ccp.assets & WebView2)
                var rawReq = new HttpRequestMessage(HttpMethod.Get, server.AssetUrl("pic.png") + $"?ccp_t={server.Token}");
                rawReq.Headers.TryAddWithoutValidation("Origin", allowedOrigin);
                var rawRes = await http.SendAsync(rawReq);
                Assert.Equal(HttpStatusCode.OK, rawRes.StatusCode);
                Assert.Equal(allowedOrigin, Assert.Single(rawRes.Headers.GetValues("Access-Control-Allow-Origin")));
            }

            // Foreign origin never gets Access-Control-Allow-Origin and fails OPTIONS preflight on /ccp.assets/
            Assert.False(WebAssetServer.IsAllowedAtlasOrigin("https://evil.example", server.Port));
            Assert.False(WebAssetServer.IsAllowedAtlasOrigin("http://user@127.0.0.1:4567", server.Port));
            var evilReq = new HttpRequestMessage(HttpMethod.Get, server.MediaAtlasAssetUrl("pic.png", 128) + $"&ccp_t={server.Token}");
            evilReq.Headers.TryAddWithoutValidation("Origin", "https://evil.example");
            var evilRes = await http.SendAsync(evilReq);
            Assert.False(evilRes.Headers.Contains("Access-Control-Allow-Origin"));

            var evilOpt = new HttpRequestMessage(HttpMethod.Options, server.AssetUrl("pic.png"));
            evilOpt.Headers.TryAddWithoutValidation("Origin", "https://evil.example");
            Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(evilOpt)).StatusCode);

            var goodOpt = new HttpRequestMessage(HttpMethod.Options, server.AssetUrl("pic.png"));
            goodOpt.Headers.TryAddWithoutValidation("Origin", "ccp-race://game");
            var goodOptRes = await http.SendAsync(goodOpt);
            Assert.Equal(HttpStatusCode.NoContent, goodOptRes.StatusCode);
            Assert.Equal("ccp-race://game", Assert.Single(goodOptRes.Headers.GetValues("Access-Control-Allow-Origin")));

            // Internal symlink pointing to .hidden inside assets root is still blocked
            if (OperatingSystem.IsLinux())
            {
                try
                {
                    File.CreateSymbolicLink(Path.Combine(assets, "sneaky.png"), Path.Combine(hiddenInside, "secret.png"));
                    Assert.Equal(HttpStatusCode.NotFound,
                        (await http.GetAsync(server.MediaAtlasAssetUrl("sneaky.png", 128) + $"&ccp_t={server.Token}")).StatusCode);
                }
                catch { }
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    static byte[] MakeTestGifWithDelaysCs(params int[] delaysCs)
    {
        var ms = new MemoryStream();
        void W(params byte[] b) => ms.Write(b, 0, b.Length);
        void W16(ushort v) { ms.WriteByte((byte)(v & 0xFF)); ms.WriteByte((byte)(v >> 8)); }
        W(0x47, 0x49, 0x46, 0x38, 0x39, 0x61);
        W16(2); W16(2);
        W(0x80, 0x00, 0x00);
        W(255, 0, 0, 0, 255, 0);
        W(0x21, 0xFF, 0x0B);
        W(System.Text.Encoding.ASCII.GetBytes("NETSCAPE2.0"));
        W(0x03, 0x01, 0x00, 0x00, 0x00);
        foreach (var cs in delaysCs)
        {
            W(0x21, 0xF9, 0x04, 0x04);
            W16((ushort)cs);
            W(0x00, 0x00);
            W(0x2C); W16(0); W16(0); W16(2); W16(2); W(0x00);
            W(0x02, 0x03, 0x04, 0x00, 0x05, 0x00);
        }
        W(0x3B);
        return ms.ToArray();
    }

    [Fact]
    public async Task MediaAtlas_NormalizesShortGifDelaysAndPreservesSlowFractionalFps()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-atlas-fps-").FullName;
        try
        {
            var web = Directory.CreateDirectory(Path.Combine(dir, "web")).FullName;
            var assets = Directory.CreateDirectory(Path.Combine(dir, "assets")).FullName;
            // 4 frames x 1 cs (10 ms) -> normalized to 100 ms each (total 400 ms -> 10 fps, not 18 fps)
            File.WriteAllBytes(Path.Combine(assets, "short.gif"), MakeTestGifWithDelaysCs(1, 1, 1, 1));
            // 4 frames x 150 cs (1500 ms) -> total 6000 ms -> 4 * 1000 / 6000 = 0.667 fps (< 4 fps floor)
            File.WriteAllBytes(Path.Combine(assets, "slow.gif"), MakeTestGifWithDelaysCs(150, 150, 150, 150));

            using var server = new WebAssetServer(web) { AssetsRoot = () => assets, DisabledAssets = () => null };
            using var http = Client();

            var shortRes = await http.GetAsync(server.MediaAtlasAssetUrl("short.gif", 128) + $"&ccp_t={server.Token}");
            Assert.Equal(HttpStatusCode.OK, shortRes.StatusCode);
            var shortFps = double.Parse(Assert.Single(shortRes.Headers.GetValues("X-Atlas-Fps")), CultureInfo.InvariantCulture);
            Assert.Equal(10.0, shortFps, 2);

            var slowRes = await http.GetAsync(server.MediaAtlasAssetUrl("slow.gif", 128) + $"&ccp_t={server.Token}");
            Assert.Equal(HttpStatusCode.OK, slowRes.StatusCode);
            var slowFps = double.Parse(Assert.Single(slowRes.Headers.GetValues("X-Atlas-Fps")), CultureInfo.InvariantCulture);
            Assert.InRange(slowFps, 0.65, 0.70);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void CapRangeForClient_CapsOnlyOpenEndedVideoRangesForChromiumEngines()
    {
        const long total = 20L * 1024 * 1024;
        const string edgeUa = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0";
        const string webkitUa = "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15";

        var capped = WebAssetServer.CapRangeForClient(0, total - 1, openEnded: true, "video/mp4", edgeUa);
        Assert.True(capped.Capped);
        Assert.Equal(0, capped.From);
        Assert.Equal(WebAssetServer.VideoOpenRangeCapBytes - 1, capped.To);

        var explicitSlice = WebAssetServer.CapRangeForClient(0, 10L * 1024 * 1024 - 1, openEnded: false, "video/mp4", edgeUa);
        Assert.False(explicitSlice.Capped);
        Assert.Equal(10L * 1024 * 1024 - 1, explicitSlice.To);

        var nonVideo = WebAssetServer.CapRangeForClient(0, total - 1, openEnded: true, "application/octet-stream", edgeUa);
        Assert.False(nonVideo.Capped);
        Assert.Equal(total - 1, nonVideo.To);

        var webkit = WebAssetServer.CapRangeForClient(0, total - 1, openEnded: true, "video/mp4", webkitUa);
        Assert.False(webkit.Capped);
        Assert.Equal(total - 1, webkit.To);
    }

    [Fact]
    public async Task VideoOpenEndedRange_CapsToRollingSliceForChromium_AndKeepsFullRangeForWebKit()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-video-range-").FullName;
        try
        {
            var web = Directory.CreateDirectory(Path.Combine(dir, "web")).FullName;
            const int fileLen = 5 * 1024 * 1024;
            var videoPath = Path.Combine(web, "long.mp4");
            using (var fs = File.Create(videoPath)) fs.SetLength(fileLen);

            using var server = new WebAssetServer(web);
            using var http = Client();
            var url = server.Url("long.mp4");

            // Chromium / Windows WebView2 open-ended Range: bytes=0- gets a capped rolling 206 slice.
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 Chrome/131.0.0.0 Edg/131.0.0.0");
                req.Headers.TryAddWithoutValidation("Range", "bytes=0-");
                using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                Assert.Equal(HttpStatusCode.PartialContent, res.StatusCode);
                Assert.Equal(WebAssetServer.VideoOpenRangeCapBytes, res.Content.Headers.ContentLength);
                Assert.Equal($"bytes 0-{WebAssetServer.VideoOpenRangeCapBytes - 1}/{fileLen}", res.Content.Headers.ContentRange!.ToString());
            }

            // Explicit bounded range from Chromium is honoured verbatim.
            using (var req = new HttpRequestMessage(HttpMethod.Head, url))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 Chrome/131.0.0.0 Edg/131.0.0.0");
                req.Headers.TryAddWithoutValidation("Range", "bytes=0-4999999");
                using var res = await http.SendAsync(req);
                Assert.Equal(HttpStatusCode.PartialContent, res.StatusCode);
                Assert.Equal(5_000_000, res.Content.Headers.ContentLength);
            }

            // WebKitGTK / GStreamer open-ended Range: bytes=0- keeps the full remaining Content-Range.
            using (var req = new HttpRequestMessage(HttpMethod.Head, url))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/605.1.15 Version/18.0 Safari/605.1.15");
                req.Headers.TryAddWithoutValidation("Range", "bytes=0-");
                using var res = await http.SendAsync(req);
                Assert.Equal(HttpStatusCode.PartialContent, res.StatusCode);
                Assert.Equal(fileLen, res.Content.Headers.ContentLength);
                Assert.Equal($"bytes 0-{fileLen - 1}/{fileLen}", res.Content.Headers.ContentRange!.ToString());
            }

            // Client disconnecting mid-stream on a paced video stream aborts cleanly without blocking subsequent requests.
            using (var abortClient = Client())
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/605.1.15 Version/18.0 Safari/605.1.15");
                req.Headers.TryAddWithoutValidation("Range", "bytes=0-");
                using var res = await abortClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                Assert.Equal(HttpStatusCode.PartialContent, res.StatusCode);
                await using var stream = await res.Content.ReadAsStreamAsync();
                var buf = new byte[4096];
                Assert.True(await stream.ReadAsync(buf) > 0);
            }

            using (var followUp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
                Assert.Equal(HttpStatusCode.OK, followUp.StatusCode);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void IsClientDisconnect_RecognizesExpectedDisconnectExceptions()
    {
        Assert.True(WebAssetServer.IsClientDisconnect(new HttpListenerException(32)));
        Assert.True(WebAssetServer.IsClientDisconnect(new IOException("broken pipe")));
        Assert.True(WebAssetServer.IsClientDisconnect(new OperationCanceledException()));
        Assert.True(WebAssetServer.IsClientDisconnect(new ObjectDisposedException("stream")));
        Assert.False(WebAssetServer.IsClientDisconnect(new InvalidOperationException("unexpected")));
    }
}
