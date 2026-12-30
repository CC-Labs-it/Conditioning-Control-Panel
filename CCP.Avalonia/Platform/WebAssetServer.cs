using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Helpers;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Quiz;
using ConditioningControlPanel.Services.PieceByPiece;
using ConditioningControlPanel.Services;
using Serilog;
using SkiaSharp;

using ConditioningControlPanel;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// Serves Resources/web to this head's web views, standing in for WPF's WebView2
/// SetVirtualHostNameToFolderMapping("ccp.game", Resources\web). Avalonia.Controls.WebView 12.1 cannot
/// answer a custom scheme on WebKitGTK and file:// breaks module/fetch loads, so: plain HTTP on 127.0.0.1
/// only, a remembered port when available, and a per-run token. The first URL carries ?ccp_t=token; the answer sets an
/// HttpOnly SameSite=Strict cookie so the page's own relative and root-relative loads keep working.
/// Anything without the token, with a foreign Host header (DNS rebinding), or resolving outside the
/// root is refused.
/// </summary>
public sealed class WebAssetServer : IDisposable
{
    static readonly object _sharedLock = new();
    static WebAssetServer? _shared;

    /// <summary>The app-wide server over Resources/web, started on first use; a failed start is retried next time.</summary>
    public static WebAssetServer Shared
    {
        get
        {
            lock (_sharedLock)
            {
                if (_shared != null) return _shared;
                _shared = new WebAssetServer(Path.Combine(AppContext.BaseDirectory, "Resources", "web"),
                    Path.Combine(CorePaths.UserData, "web-asset-port.txt"))
                    { AssetsRoot = () => CorePaths.EffectiveAssets, ContentRoot = () => ContentLocator.ContentWebRoot,
                      Avatar3dRoot = ConditioningControlPanel.Services.Companion.DressingRoom.FilesFolder,
                      Avatar3dPackSource = () => ConditioningControlPanel.Avalonia.Helpers.Avatar3dShipped.Pack };
                // Every host's frames point Scrolller media at this server's relay origin (Core ScrolllerRelay.RewriteJson).
                ScrolllerRelay.Relay = (_shared.RelayOrigin, _shared.Token);
                return _shared;
            }
        }
    }

    // Do not start a server merely because a browser asks about its current page.
    internal static bool SuppressSharedContextMenu(Uri? uri, bool homeBrowser)
    {
        lock (_sharedLock) return _shared != null && LocalPagePolicy.SuppressContextMenu(uri, _shared, homeBrowser);
    }

    // The sink-label microphone probe, for this server's own pages only (WPF ChaosWebViewHost.cs:1380-1384).
    internal static bool AllowsSharedMicrophone(string? uri)
    {
        lock (_sharedLock) return _shared != null && LocalPagePolicy.AllowsMicrophone(uri, _shared);
    }

    // The local page origin, without starting a server (WebHost's banked-deny repair).
    internal static string? SharedOrigin { get { lock (_sharedLock) return _shared == null ? null : $"http://127.0.0.1:{_shared.Port}"; } }

    readonly SemaphoreSlim _inFlight = new(32);

    /// <summary>Open-ended video range cap for Chromium/WebView2: keeps each 206 slice to a small rolling window
    /// so keep-alive connections return to the 6-socket HTTP/1.1 pool instead of starving concurrent tiles.</summary>
    internal const long VideoOpenRangeCapBytes = 4L * 1024 * 1024;
    /// <summary>Initial full-speed burst for paced non-Chromium video streams (instant moov, seek and first frames).</summary>
    internal const long VideoPaceBurstBytes = 4L * 1024 * 1024;
    /// <summary>Sustained stream rate after the initial burst (~32 Mbps, well above 1440p/4K bitrates): prevents
    /// loopback from flooding WebKitGTK/GStreamer downloadbuffer with hundreds of MB ahead of playback.</summary>
    internal const long VideoPaceBytesPerSec = 4L * 1024 * 1024;

    static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".htm"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8", [".mjs"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8", [".json"] = "application/json; charset=utf-8",
        [".txt"] = "text/plain; charset=utf-8", [".svg"] = "image/svg+xml", [".png"] = "image/png",
        [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".webp"] = "image/webp",
        [".ico"] = "image/x-icon", [".mp3"] = "audio/mpeg", [".ogg"] = "audio/ogg", [".wav"] = "audio/wav",
        [".m4v"] = "video/mp4", [".m4a"] = "audio/mp4", [".mp4"] = "video/mp4", [".webm"] = "video/webm", [".woff"] = "font/woff",
        [".woff2"] = "font/woff2", [".ttf"] = "font/ttf", [".wasm"] = "application/wasm",
        [".glb"] = "model/gltf-binary", [".ktx2"] = "image/ktx2",
    };

    HttpListener _listener = new(), _relayListener = new();
    readonly string _root;

    public int Port { get; }

    /// <summary>True when a race can use the same origin again on a later launch.</summary>
    internal bool HasStableOrigin { get; private set; }

    /// <summary>The saved port stayed taken through the retries, so this run saved a new port as the origin.</summary>
    internal bool SavedPortTaken { get; }

    /// <summary>The port file could not be written, so the next start gets a new origin.</summary>
    internal bool PortUnsaved { get; }

    /// <summary>Set once the user has been told that page storage moved with the origin.</summary>
    internal bool OriginNoticeShown { get; set; }

    /// <summary>
    /// The Scrolller relay's OWN port. A web engine caps HTTP/1.1 connections per scheme+host+port (Chromium and libsoup:
    /// 6), every web view shares one profile, and a relay request holds its socket until the whole fetch lands; on the
    /// page's origin six uncached relays would starve every page's scripts, styles and media. On their own origin they
    /// only ever queue behind each other. The token rides in the path (<c>/scrolller-media/~token/...</c>): a
    /// cross-origin <c>crossOrigin="anonymous"</c> load or fetch carries no cookie.
    /// </summary>
    public int RelayPort { get; }

    /// <summary>The relay's origin, what <see cref="ScrolllerRelay.RewriteJson"/> points media at.</summary>
    public string RelayOrigin => $"http://127.0.0.1:{RelayPort}";

    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    public WebAssetServer(string root, string? portFile = null)
    {
        _root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        int preferred = 0;
        bool preferenceReadable = true;
        if (portFile != null)
        {
            try { int.TryParse(File.ReadAllText(portFile), out preferred); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (IOException) { preferenceReadable = false; }
            catch (UnauthorizedAccessException) { preferenceReadable = false; }
        }
        Port = Bind(ref _listener, preferred);
        SavedPortTaken = portFile != null && preferenceReadable && preferred is > 0 and <= 65535 && Port != preferred;
        HasStableOrigin = portFile == null || (preferenceReadable && preferred is > 0 and <= 65535 && Port == preferred);
        // Owner #5842: a saved port still taken after the retries is replaced, never a restart dead end.
        if (portFile != null && preferenceReadable && Port != preferred)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(portFile))!);
                File.WriteAllText(portFile, Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
                HasStableOrigin = true;
            }
            catch (IOException) { PortUnsaved = true; }
            catch (UnauthorizedAccessException) { PortUnsaved = true; }
        }
        RelayPort = Bind(ref _relayListener);
        _ = Task.Run(() => Loop(_listener, relay: false));
        _ = Task.Run(() => Loop(_relayListener, relay: true));
    }

    /// <summary>How many fresh ports the fallback tries before it gives up (row B71).</summary>
    internal const int FallbackAttempts = 5;

    /// <param name="probe">Test seam: names a free port (default: the loopback probe below).</param>
    internal static int Bind(ref HttpListener listener, int preferred = 0, Func<int>? probe = null)
    {
        if (preferred is > 0 and <= 65535)
        {
            // A just-closed earlier run can hold the saved port for a moment, so retry before falling back.
            for (int attempt = 1; ; attempt++)
            {
                listener.Prefixes.Add($"http://127.0.0.1:{preferred}/");
                try { listener.Start(); return preferred; }
                catch (HttpListenerException) { listener.Close(); listener = new HttpListener(); }
                if (attempt == 4) break;
                System.Threading.Thread.Sleep(250);
            }
        }
        // Row B71 (E5): probe-then-bind can lose the port to another process in between, and then every local page was
        // dead for the run. A fresh probe and bind is tried up to five times; the last failure still throws, as before.
        // Which port is preferred is unchanged: the saved one above first, a fresh one only after it.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                var port = (probe ?? ProbeFreePort)();
                listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                listener.Start();
                return port;
            }
            catch (Exception ex) when (attempt < FallbackAttempts && ex is HttpListenerException or SocketException)
            {
                Log.Warning("Local page server: a fresh port could not be bound ({Error}); trying another", ex.Message);
                listener.Close();
                listener = new HttpListener();
            }
        }
    }

    static int ProbeFreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        try { return ((IPEndPoint)probe.LocalEndpoint).Port; }
        finally { probe.Stop(); }
    }

    /// <summary>The relay url for one Scrolller media url (what a host frame carries after the rewrite), or null.</summary>
    internal string? RelayUrl(string scrolllerUrl) =>
        ScrolllerRelay.ToRelayPath(scrolllerUrl) is { } path ? RelayOrigin + ScrolllerRelay.WithToken(path, Token) : null;

    /// <summary>The URL a web view navigates to for a page under the root, e.g. "intake/index.html".</summary>
    public string Url(string relativePath, string? query = null) =>
        $"http://127.0.0.1:{Port}/{relativePath.TrimStart('/')}?ccp_t={Token}" + (string.IsNullOrEmpty(query) ? "" : "&" + query);

    /// <summary>The URL a page loads a library file by (WPF DtrhAssetManifest.AssetUrl's https://ccp.assets/&lt;rel&gt;):
    /// same origin as the page, so the token cookie covers it; each path segment escaped.</summary>
    public string AssetUrl(string rel) => $"http://127.0.0.1:{Port}" + AssetPath(rel);

    /// <summary><see cref="AssetUrl"/> without the origin ("/ccp.assets/images/a.png"): what DtRH's hostMedia.js
    /// counts as local (its LOCAL_URL_RE knows https://ccp.*/ and root-relative urls, not 127.0.0.1), so the
    /// page's WebGL layer may draw it.</summary>
    public static string AssetPath(string rel) =>
        "/" + AssetsPrefix + string.Join('/', rel.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString));

    /// <summary>WPF's whisper virtual hosts, served behind the same token/cookie as the board.</summary>
    // ponytail: WPF maps only the install folder (AppContext.BaseDirectory, PieceByPieceHostService.cs:773);
    // ContentLocator also falls back to the downloaded-content folder when the install copy is missing. Harmless, kept.
    public Func<string?> SubAudioRoot { get; init; } = () => ContentLocator.ResolveDirectory("Resources/sub_audio");
    public Func<string?> WordsRoot { get; init; } = () => SubliminalWhisper.WordsRoot();

    /// <summary>WPF ArcademyHostService.cs:296-301 maps the active mod's whisper clips as <c>https://ccp.modaudio/</c>
    /// (resources/sounds/flashes_audio), so a mod's clip for a phrase beats the bundled one. Same rule as the two above.</summary>
    public const string ModAudioHost = "ccp.modaudio";
    public Func<string?> ModAudioRoot { get; init; } = () => Views.Games.GameWindow.ArcademyModAudioRoot();

    /// <summary>Translate the shared whisper selector's virtual URL into this server's origin.</summary>
    internal string WhisperUrl(string url)
    {
        var uri = new Uri(url);
        return $"http://127.0.0.1:{Port}/{uri.Host}{uri.AbsolutePath}";
    }

    /// <summary>Per-port so two runs on 127.0.0.1 (cookies ignore the port) never overwrite each other.</summary>
    string CookieName => $"ccp_t_{Port}";

    bool IsToken(string? candidate) =>
        candidate != null && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(candidate), Encoding.UTF8.GetBytes(Token));

    async Task Loop(HttpListener listener, bool relay)
    {
        while (listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception) { return; } // listener stopped
            // The slot is taken INSIDE the task, so nothing a request waits on ever stalls this accept loop.
            _ = Task.Run(() => HandleAsync(ctx, relay));
        }
    }

    /// <summary>How long a page file waits for a free slot before it is answered 503 + Retry-After. A relay request
    /// never waits: with every relay slot busy it is answered 503 at once (the page treats it like the 403 of a spent
    /// share: the element errors and the page moves on).</summary>
    internal TimeSpan SlotWait { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Cancelled by <see cref="Dispose"/>: every queued request and every relay fetch stops with the server.</summary>
    readonly CancellationTokenSource _closing = new();

    async Task HandleAsync(HttpListenerContext ctx, bool relay)
    {
        if (!relay && IsRaceAtlasRequest(ctx.Request.Url))
        {
            try { await ServeRaceAtlasAsync(ctx).ConfigureAwait(false); }
            catch (Exception ex) { Log.Debug(ex, "WebAssetServer: atlas request failed"); }
            finally { try { ctx.Response.Close(); } catch { } }
            return;
        }
        var slots = relay ? _relayInFlight : _inFlight;
        bool held = false;
        bool aborted = false;
        try
        {
            string? relayPath = null;
            if (relay)
            {
                relayPath = AdmitRelay(ctx);
                if (relayPath == null) return;
                AddRelayCors(ctx.Response);
            }
            else if (ctx.Request.HttpMethod == "OPTIONS")
            {
                await ServeAsync(ctx).ConfigureAwait(false);
                return;
            }
            else if (!Admit(ctx, out _)) return;
            held = relay ? slots.Wait(0) : await slots.WaitAsync(SlotWait, _closing.Token).ConfigureAwait(false);
            if (!held)
            {
                ctx.Response.StatusCode = 503;
                ctx.Response.Headers.Add("Retry-After", "2");
                return;
            }
            if (relay) await ServeRelayAsync(ctx, relayPath!).ConfigureAwait(false); else await ServeAsync(ctx).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsClientDisconnect(ex))
        {
            aborted = true;
            try { ctx.Response.Abort(); } catch { }
        }
        catch (Exception ex) { Log.Debug(ex, "WebAssetServer: request failed"); }
        finally
        {
            if (!aborted) { try { ctx.Response.Close(); } catch { } }
            if (held) slots.Release();
        }
    }

    /// <summary>The host, token, loopback and method rule every answer passes; false = refused (status set).</summary>
    bool Admit(HttpListenerContext ctx, out bool queryToken)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        queryToken = IsToken(req.QueryString["ccp_t"]);
        bool cookieToken = IsToken(req.Cookies[CookieName]?.Value);
        // A foreign Host header (DNS rebinding): the managed (Linux) listener 404s it against the
        // 127.0.0.1 prefix, but Windows' http.sys routes it here (CI answered 200), so refuse it alike.
        if (!string.Equals(req.UserHostName, $"127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase))
        {
            res.StatusCode = 404;
            return false;
        }
        if (!IPAddress.IsLoopback(req.RemoteEndPoint.Address)
            || !(queryToken || cookieToken)
            || (req.HttpMethod != "GET" && req.HttpMethod != "HEAD"))
        {
            res.StatusCode = 403;
            return false;
        }
        if (queryToken)
            res.Headers.Add("Set-Cookie", $"{CookieName}={Token}; Path=/; HttpOnly; SameSite=Strict");
        return true;
    }

    static bool IsCorsMediaPath(string requestPath) =>
        requestPath.StartsWith(AssetsPrefix, StringComparison.Ordinal)
        || requestPath.StartsWith(ExpoPrefix, StringComparison.Ordinal)
        || requestPath.StartsWith(TcFolderPrefix, StringComparison.Ordinal)
        || requestPath.StartsWith(GlassroadFolderPrefix, StringComparison.Ordinal)
        || requestPath.StartsWith(GlassroadScrolllerPrefix, StringComparison.Ordinal);

    async Task ServeAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        string rawRequestPath;
        try { rawRequestPath = Uri.UnescapeDataString(req.Url!.AbsolutePath).TrimStart('/'); }
        catch { res.StatusCode = 400; return; }
        if (IsCorsMediaPath(rawRequestPath))
        {
            var origin = req.Headers["Origin"];
            bool allowedOrigin = !string.IsNullOrEmpty(origin) && IsAllowedAtlasOrigin(origin, Port);
            if (req.HttpMethod == "OPTIONS")
            {
                if (!string.Equals(req.UserHostName, $"127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase))
                {
                    res.StatusCode = 404;
                    return;
                }
                if (!IPAddress.IsLoopback(req.RemoteEndPoint.Address) || !allowedOrigin)
                {
                    res.StatusCode = 403;
                    return;
                }
                res.Headers.Add("Access-Control-Allow-Origin", origin!);
                res.Headers.Add("Vary", "Origin");
                res.Headers.Add("Access-Control-Allow-Methods", "GET, HEAD, OPTIONS");
                res.Headers.Add("Access-Control-Allow-Headers", "Range, Content-Type");
                res.Headers.Add("Access-Control-Expose-Headers", "Content-Length, Content-Range, Accept-Ranges");
                res.StatusCode = 204;
                return;
            }
            if (allowedOrigin)
            {
                res.Headers.Add("Access-Control-Allow-Origin", origin!);
                res.Headers.Add("Vary", "Origin");
                res.Headers.Add("Access-Control-Expose-Headers", "Content-Length, Content-Range, Accept-Ranges");
            }
        }
        if (req.HttpMethod == "OPTIONS") { res.StatusCode = 403; return; }
        if (TryServeAvatar3d(ctx)) return;
        var path = ResolveFile(req.Url!.AbsolutePath, req.QueryString[PresetQuery]);
        if (path == null) { res.StatusCode = 404; return; }
        // A Scrolller copy (DtRH/Glassroad .temp/ccp_temp_remote_* or /ccp.race-scrolller/) is strictly non-cacheable
        // so browser/engine caches never keep a second copy that outlives the copy's lifetime or off switch (licence 3.4).
        var requestPath = rawRequestPath;
        bool isScrolllerFile = requestPath.StartsWith(GlassroadScrolllerPrefix, StringComparison.Ordinal)
            || DtrhRemoteMedia.IsCopyFile(path);
        if (isScrolllerFile && !ScrolllerPolicy.Enabled)
        {
            res.StatusCode = 403;
            res.Headers.Add("Cache-Control", ScrolllerNoStoreCacheControl);
            res.Headers.Add("Pragma", "no-cache");
            return;
        }
        string cacheControl = isScrolllerFile
            ? ScrolllerNoStoreCacheControl
            : requestPath.StartsWith("__goon_recv__/", StringComparison.Ordinal)
              || requestPath.StartsWith("ccp.packs/", StringComparison.Ordinal)
                ? "no-store"
                : requestPath.StartsWith(TcFolderPrefix, StringComparison.Ordinal)
                  || requestPath.StartsWith(GlassroadFolderPrefix, StringComparison.Ordinal)
                    ? "private, max-age=300"
                    : CacheControlFor(path);
        await SendFileAsync(ctx, path, Types.GetValueOrDefault(Path.GetExtension(path), "application/octet-stream"),
            cacheControl, noCachePragma: isScrolllerFile).ConfigureAwait(false);
    }

    /// <summary>The relay port's rule: its own Host, loopback only, GET / HEAD (and an OPTIONS preflight, answered 204),
    /// and the token in the path. Returns the relay path with the token taken out, or null (status set).</summary>
    string? AdmitRelay(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        if (!string.Equals(req.UserHostName, $"127.0.0.1:{RelayPort}", StringComparison.OrdinalIgnoreCase)) { res.StatusCode = 404; return null; }
        if (!IPAddress.IsLoopback(req.RemoteEndPoint.Address)) { res.StatusCode = 403; return null; }
        var path = ScrolllerRelay.TakeToken(req.RawUrl, out var token);
        if (path == null || !IsToken(token)) { res.StatusCode = 403; return null; }
        if (req.HttpMethod == "OPTIONS")
        {
            AddRelayCors(res);
            res.StatusCode = 204;
            res.Headers.Add("Access-Control-Allow-Methods", "GET, HEAD");
            res.Headers.Add("Access-Control-Allow-Headers", "Range");
            return null;
        }
        if (req.HttpMethod != "GET" && req.HttpMethod != "HEAD") { res.StatusCode = 403; return null; }
        return path;
    }

    /// <summary>Pages load relay media cross-origin (another port): any origin may read it, as from the CDN, and the
    /// range headers a player reads are exposed. The token is in the url, so no credential is involved.</summary>
    static void AddRelayCors(HttpListenerResponse res)
    {
        res.Headers.Add("Access-Control-Allow-Origin", "*");
        res.Headers.Add("Access-Control-Expose-Headers", "Content-Length, Content-Range, Accept-Ranges");
    }

    /// <summary>Slots for relayed Scrolller requests (a fresh fetch holds one until the download lands).</summary>
    readonly SemaphoreSlim _relayInFlight = new(6);

    /// <summary>Test seams for the relay: the cached copy, the share rule, and the device cache's read-or-fetch
    /// (honest user-agent, charged as bytes arrive, born at download for the 24 h sweep).</summary>
    internal Func<string, string?> ScrolllerCached { get; init; } = ScrolllerDiskCache.TryGetPath;
    internal Func<string, bool> ScrolllerMayFetchFresh { get; init; } = ScrolllerPolicyService.MayFetchFresh;
    internal Func<string, CancellationToken, Task<string?>> ScrolllerFetch { get; init; } =
        // For You has its own source picker, which works with the Library on "local". Every other page follows the Library.
        (url, ct) => ScrolllerDiskCache.GetOrFetchForOwnChoiceAsync(url, ScrolllerItemIndex.MetaFor(url), ScrolllerDiskCache.MaxEntryBytes,
            () => ScrolllerDiskCache.RemoteConsent() || Services.Fyp.FypRules.RemoteAllowed(CoreSettings.Current), null, ct);

    static readonly TimeSpan RelayFetchBudget = TimeSpan.FromMinutes(3);

    /// <summary>
    /// <c>/scrolller-media/&lt;sub&gt;/&lt;path&gt;</c>: the page gate for Scrolller media (docs/avalonia-decisions.html
    /// "scrolller-web-gate", Core <see cref="ScrolllerRelay"/>). Same admission as every page file; 404 for anything that
    /// is not Scrolller media (never an open proxy); 403 while the switch is off or when nothing is cached and no fresh
    /// fetch is allowed; otherwise the device cache's copy, with Range, always no-store.
    /// </summary>
    async Task ServeRelayAsync(HttpListenerContext ctx, string relayPath)
    {
        var res = ctx.Response;
        var url = ScrolllerRelay.FromRelayPath(relayPath);
        var cached = url == null || !ScrolllerPolicy.Enabled ? null : ScrolllerCached(url);
        // HEAD: headers of a cached copy only; an uncached url is a 404, never a fetch (and never a charge).
        bool head = ctx.Request.HttpMethod == "HEAD";
        var route = ScrolllerRelay.Decide(url, ScrolllerPolicy.Enabled, cached != null,
            url != null && !head && ScrolllerMayFetchFresh(url), head);
        string? path = cached;
        switch (route)
        {
            case ScrolllerRelayRoute.NotFound: res.StatusCode = 404; return;
            case ScrolllerRelayRoute.Block:
            case ScrolllerRelayRoute.Refuse: res.StatusCode = 403; return;
            case ScrolllerRelayRoute.FetchThenServe:
                // Bounded by the budget and by the server's life. HttpListener gives no signal for a client that leaves
                // before the first byte is written, so a page that goes away mid-fetch is noticed at the write below
                // (it throws, the answer ends); the fetch itself lands in the device cache like WPF's whole fetch.
                using (var budget = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token))
                {
                    budget.CancelAfter(RelayFetchBudget);
                    try { path = await ScrolllerFetch(url!, budget.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { path = null; }
                }
                if (_closing.IsCancellationRequested) { res.Abort(); return; }
                break;
        }
        if (path == null || !File.Exists(path)) { res.StatusCode = 502; return; }
        await SendFileAsync(ctx, path, ScrolllerRelay.ContentTypeFor(url!), ScrolllerNoStoreCacheControl, noCachePragma: true).ConfigureAwait(false);
    }

    internal static bool IsClientDisconnect(Exception ex) =>
        ex is HttpListenerException or IOException or OperationCanceledException or ObjectDisposedException;

    internal static bool IsChromiumUserAgent(string? userAgent) =>
        !string.IsNullOrEmpty(userAgent)
        && (userAgent.Contains("Chrome/", StringComparison.OrdinalIgnoreCase)
            || userAgent.Contains("Chromium/", StringComparison.OrdinalIgnoreCase)
            || userAgent.Contains("Edg/", StringComparison.OrdinalIgnoreCase));

    internal static bool IsVideoContentType(string? contentType) =>
        !string.IsNullOrEmpty(contentType)
        && contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Applies the Chromium/WebView2 open-ended range slice cap for large video streams while leaving
    /// explicit slices, non-video files, and WebKitGTK/GStreamer open-ended ranges untouched.</summary>
    internal static (long From, long To, bool Capped) CapRangeForClient(
        long from, long to, bool openEnded, string? contentType, string? userAgent,
        long capBytes = VideoOpenRangeCapBytes)
    {
        if (openEnded && capBytes > 0 && IsVideoContentType(contentType) && IsChromiumUserAgent(userAgent)
            && to - from + 1 > capBytes)
            return (from, from + capBytes - 1, true);
        return (from, to, false);
    }

    /// <summary>Streams one file (or the one byte range asked for) with the house headers.</summary>
    async Task SendFileAsync(HttpListenerContext ctx, string path, string contentType, string cacheControl, bool noCachePragma = false)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        res.ContentType = contentType;
        res.Headers.Add("Cache-Control", cacheControl);
        if (noCachePragma) res.Headers.Add("Pragma", "no-cache");
        res.Headers.Add("X-Content-Type-Options", "nosniff");
        res.Headers.Add("Referrer-Policy", "no-referrer");
        res.Headers.Add("Accept-Ranges", "bytes");
        if (RainAssetsRoot != null && path == Path.Combine(_root, "rain-wardrobe", "host-bridge.js"))
        {
            var bytes = Encoding.UTF8.GetBytes(RainWardrobeHost.CarrierPrelude + File.ReadAllText(path).Replace("https://ccp.rain-assets/", "/ccp.rain-assets/", StringComparison.Ordinal));
            res.ContentLength64 = bytes.Length;
            if (req.HttpMethod == "GET") await res.OutputStream.WriteAsync(bytes, _closing.Token).ConfigureAwait(false);
            return;
        }
        if (RewriteArcademySpiralScript(path) is { } rewritten)
        {
            var bytes = Encoding.UTF8.GetBytes(rewritten);
            res.ContentLength64 = bytes.Length;
            if (req.HttpMethod == "GET") await res.OutputStream.WriteAsync(bytes, _closing.Token).ConfigureAwait(false);
            return;
        }
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 81920, useAsync: true);
        long from = 0, to = file.Length - 1;
        bool cappedForChromium = false;
        // One bytes=a-b / a- / -n range (what a media element asks for to seek, as WebView2's virtual host
        // answers it): 206 with just that slice, 416 when it lies past the end; anything else gets the whole file.
        if (ParseRange(req.Headers["Range"], file.Length, out bool openEnded) is { } r)
        {
            if (r.From < 0) { res.StatusCode = 416; res.Headers.Add("Content-Range", $"bytes */{file.Length}"); return; }
            (from, to, cappedForChromium) = CapRangeForClient(r.From, r.To, openEnded, contentType, req.UserAgent);
            res.StatusCode = 206;
            res.Headers.Add("Content-Range", $"bytes {from}-{to}/{file.Length}");
        }
        long total = to - from + 1;
        res.ContentLength64 = total;
        if (req.HttpMethod != "GET") return;
        file.Position = from;
        bool paceVideo = !cappedForChromium && IsVideoContentType(contentType) && total > VideoPaceBurstBytes;
        var sw = paceVideo ? System.Diagnostics.Stopwatch.StartNew() : null;
        var buf = new byte[81920];
        long sent = 0;
        for (long left = total; left > 0;)
        {
            int n = await file.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, left)), _closing.Token).ConfigureAwait(false);
            if (n <= 0) break;
            await res.OutputStream.WriteAsync(buf.AsMemory(0, n), _closing.Token).ConfigureAwait(false);
            left -= n;
            sent += n;
            if (sw != null && sent > VideoPaceBurstBytes)
            {
                double targetMs = (sent - VideoPaceBurstBytes) * 1000.0 / VideoPaceBytesPerSec;
                int delayMs = (int)(targetMs - sw.Elapsed.TotalMilliseconds);
                if (delayMs >= 10)
                    await Task.Delay(Math.Min(delayMs, 50), _closing.Token).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The dressing room's <c>../build/</c> from her encrypted pack (Core <see cref="Avatar3dPack"/>), when no private
    /// folder is set (that dev override wins and <see cref="ResolveFile"/> serves it). Only what
    /// <see cref="DressingRoom.Serves"/> lists; each file is decrypted as it streams (never whole, never to disk) and
    /// sent no-store, so the engine's disk cache never keeps a clear copy of her model or textures.
    /// False when the URL is not hers (the caller goes on); true once answered, a 404 included.
    /// </summary>
    bool TryServeAvatar3d(HttpListenerContext ctx)
    {
        var rel = Uri.UnescapeDataString(ctx.Request.Url!.AbsolutePath).TrimStart('/');
        if (!rel.StartsWith(DressingFilesPrefix, StringComparison.Ordinal)) return false;
        if (Avatar3dRoot?.Invoke() is { Length: > 0 }) return false;
        rel = rel[DressingFilesPrefix.Length..];
        var path = Avatar3dPack.RoomPrefix + rel;
        if (!DressingRoom.Serves(rel) || Avatar3dPackSource?.Invoke() is not { } pack || !pack.Has(path))
        {
            ctx.Response.StatusCode = 404;
            return true;
        }
        var req = ctx.Request;
        var res = ctx.Response;
        long length = pack.LengthOf(path);
        res.ContentType = Types.GetValueOrDefault(Path.GetExtension(rel), "application/octet-stream");
        res.Headers.Add("Cache-Control", "no-store");
        res.Headers.Add("X-Content-Type-Options", "nosniff");
        res.Headers.Add("Referrer-Policy", "no-referrer");
        res.Headers.Add("Accept-Ranges", "bytes");
        long from = 0, to = length - 1;
        if (ParseRange(req.Headers["Range"], length) is { } r)
        {
            if (r.From < 0) { res.StatusCode = 416; res.Headers.Add("Content-Range", $"bytes */{length}"); return true; }
            (from, to) = r;
            res.StatusCode = 206;
            res.Headers.Add("Content-Range", $"bytes {from}-{to}/{length}");
        }
        res.ContentLength64 = Math.Max(0, to - from + 1);
        if (req.HttpMethod != "GET" || length == 0) return true;
        using var plain = pack.OpenRead(path);
        var buf = new byte[81920];
        for (long skip = from; skip > 0;)   // CBC streams forward: a range start is read past
        {
            int n = plain.Read(buf, 0, (int)Math.Min(buf.Length, skip));
            if (n <= 0) return true;
            skip -= n;
        }
        for (long left = to - from + 1; left > 0;)
        {
            int n = plain.Read(buf, 0, (int)Math.Min(buf.Length, left));
            if (n <= 0) break;
            res.OutputStream.Write(buf, 0, n);
            left -= n;
        }
        return true;
    }

    /// <summary>WPF maps <c>https://ccp.spirals/</c> as a virtual host; Avalonia serves saved Loom GIFs at
    /// <c>/__spirals__/</c> on this server, so rewrite Arcademy's spiral URL checks without touching vendored web files.</summary>
    string? RewriteArcademySpiralScript(string path)
    {
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(path, Path.Combine(_root, "arcademy", "shell", "shell.js"), cmp))
            return File.ReadAllText(path)
                .Replace("!/^https:\\/\\/ccp\\.spirals\\//.test(u)", "!/^\\/__spirals__\\/loom_[a-z0-9_-]{1,24}\\.gif$/.test(u)", StringComparison.Ordinal)
                .Replace("if (/^https:\\/\\//.test(file)) return file;", "if (/^(?:https:\\/\\/|\\/__spirals__\\/)/.test(file)) return file;", StringComparison.Ordinal);
        if (string.Equals(path, Path.Combine(_root, "arcademy", "games", "instant-recall", "spirals.js"), cmp))
            return File.ReadAllText(path)
                .Replace("const LOOM_RE = /^https:\\/\\/ccp\\.spirals\\/loom_/;", "const LOOM_RE = /^\\/__spirals__\\/loom_/;", StringComparison.Ordinal);
        return null;
    }

    /// <summary>The Cache-Control a served file gets: no-store for a remote copy, else no-cache.</summary>
    internal static string CacheControlFor(string path) => DtrhRemoteMedia.IsCopyFile(path) ? "no-store" : "no-cache";

    /// <summary>A single byte range, clamped to the file; (-1,-1) = unsatisfiable; null = absent or not one range.</summary>
    internal static (long From, long To)? ParseRange(string? header, long length) =>
        ParseRange(header, length, out _);

    internal static (long From, long To)? ParseRange(string? header, long length, out bool openEnded)
    {
        openEnded = false;
        if (header == null || !header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return null;
        var spec = header[6..].Trim();
        int dash = spec.IndexOf('-');
        if (dash < 0 || spec.Contains(',')) return null;
        string a = spec[..dash].Trim(), b = spec[(dash + 1)..].Trim();
        if (a.Length == 0)
        {
            if (!long.TryParse(b, out var tail) || tail < 0) return null;
            return length == 0 || tail == 0 ? (-1, -1) : (Math.Max(0, length - tail), length - 1);
        }
        if (!long.TryParse(a, out var from) || from < 0) return null;
        long to = length - 1;
        if (b.Length > 0)
        {
            if (!long.TryParse(b, out to) || to < from) return null;
        }
        else
        {
            openEnded = true;
        }
        if (from >= length) return (-1, -1);
        return (from, Math.Min(to, length - 1));
    }

    /// <summary>URL prefix for the user's asset library, WPF's second virtual host <c>https://ccp.assets/</c>
    /// (IntakeHostService maps it over App.EffectiveAssetsPath): same server, same token rule.</summary>
    public const string AssetsPrefix = "ccp.assets/";

    /// <summary>URL prefix for the active creator mod's DtRH folder, WPF's <c>https://ccp.mod/</c>.</summary>
    public const string ModPrefix = "__mod__/";

    /// <summary>Root behind <see cref="AssetsPrefix"/>, read per request (the user can move the library);
    /// null = the prefix is not served.</summary>
    public Func<string?>? AssetsRoot { get; init; }

    /// <summary>WPF's <c>https://ccp.expo/</c> (TcHostService.Expo.cs:335): the ready Llama Expo the T&amp;C window
    /// serves (GameWindow.Tc.Expo.cs), read-only, same token rule. <see cref="ExpoFolder"/> null = not served.</summary>
    public const string ExpoPrefix = "ccp.expo/";
    internal static volatile string? ExpoFolder;
    public string ExpoBase => $"http://127.0.0.1:{Port}/{ExpoPrefix}";

    /// <summary>Player-picked folder for T&amp;C "Pick a whole folder" (WebKitGTK lacks webkitdirectory).
    /// Each pick bumps <see cref="_tcFolderGen"/> so cached local URLs stay deduplicated within a pick without
    /// ever serving stale files after the player picks a different folder.</summary>
    public const string TcFolderPrefix = "ccp.tc-folder/";
    internal volatile string? TcFolder;
    private int _tcFolderGen;

    internal void SetTcFolder(string? folder)
    {
        Interlocked.Increment(ref _tcFolderGen);
        TcFolder = folder;
    }

    public string TcFolderUrl(string rel) =>
        $"http://127.0.0.1:{Port}/" + TcFolderPrefix + Volatile.Read(ref _tcFolderGen) + "/"
        + string.Join('/', rel.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString));

    /// <summary>Player-picked folder for Racing Thoughts "My files" (GlassroadMediaFolder).
    /// Each pick bumps <see cref="_glassroadFolderGen"/> so cached local URLs stay scoped to the active pick.</summary>
    public const string GlassroadFolderPrefix = "ccp.race-folder/";
    internal volatile string? GlassroadFolder;
    private int _glassroadFolderGen;

    private static readonly HashSet<string> GlassroadAudioExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".ogg", ".flac", ".m4a", ".aac" };

    internal static bool IsGlassroadFolderMediaExtension(string? ext) =>
        !string.IsNullOrEmpty(ext) && MediaTypeSniffer.MediaExtensions.Contains(ext) && !GlassroadAudioExtensions.Contains(ext);

    internal void SetGlassroadFolder(string? folder)
    {
        Interlocked.Increment(ref _glassroadFolderGen);
        GlassroadFolder = string.IsNullOrWhiteSpace(folder) ? null : folder;
    }

    public string GlassroadFolderUrl(string rel) =>
        $"http://127.0.0.1:{Port}/" + GlassroadFolderPrefix + Volatile.Read(ref _glassroadFolderGen) + "/"
        + string.Join('/', rel.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString));

    /// <summary>Strict non-cacheable Cache-Control header for every Scrolller-backed response (licence 3.4).</summary>
    internal const string ScrolllerNoStoreCacheControl = "no-store, no-cache, must-revalidate";

    /// <summary>Legacy route prefix for Scrolller atlas/media serving (strictly non-cacheable, never persisted by Glassroad).</summary>
    public const string GlassroadScrolllerPrefix = "ccp.race-scrolller/";
    internal volatile string? GlassroadScrolllerFolder;

    internal void SetGlassroadScrolllerFolder(string? folder)
    {
        GlassroadScrolllerFolder = string.IsNullOrWhiteSpace(folder) ? null : folder;
        if (GlassroadScrolllerFolder == null) ClearScrolllerAtlasCache();
    }

    public string GlassroadScrolllerUrl(string rel) =>
        $"http://127.0.0.1:{Port}/" + GlassroadScrolllerPrefix
        + string.Join('/', rel.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString));

    /// <summary>Host-side pre-decoded WebP sprite-sheet / poster atlas endpoint for Approach B GPU billboards.</summary>
    public const string RaceAtlasPrefix = "ccp.race-atlas/";
    /// <summary>The same atlas endpoint for every heavy 3D game (shared/mediaAtlas.js); ccp.race-atlas/ stays Racing Thoughts' alias.</summary>
    public const string MediaAtlasPrefix = "ccp.media-atlas/";
    /// <summary>The atlas sub-path after either prefix ("assets/...", "folder/...", "scrolller/..."), or null for any other path.</summary>
    internal static string? AtlasSubPath(string rel) =>
        rel.StartsWith(RaceAtlasPrefix, StringComparison.Ordinal) ? rel[RaceAtlasPrefix.Length..]
        : rel.StartsWith(MediaAtlasPrefix, StringComparison.Ordinal) ? rel[MediaAtlasPrefix.Length..] : null;
    public string RaceAtlasAssetUrl(string rel, int px = 512) =>
        $"http://127.0.0.1:{Port}/" + RaceAtlasPrefix + "assets/"
        + string.Join('/', rel.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString)) + $"?px={px}";
    public string RaceAtlasFolderUrl(string rel, int px = 512) =>
        $"http://127.0.0.1:{Port}/" + RaceAtlasPrefix + "folder/" + Volatile.Read(ref _glassroadFolderGen) + "/"
        + string.Join('/', rel.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString)) + $"?px={px}";
    public string RaceAtlasScrolllerUrl(string rel, int px = 512) =>
        $"http://127.0.0.1:{Port}/" + RaceAtlasPrefix + "scrolller/"
        + string.Join('/', rel.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString)) + $"?px={px}";
    public string MediaAtlasAssetUrl(string rel, int px = 512) =>
        $"http://127.0.0.1:{Port}/" + MediaAtlasPrefix + "assets/"
        + string.Join('/', rel.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString)) + $"?px={px}";
    public string MediaAtlasFolderUrl(string rel, int px = 512) =>
        $"http://127.0.0.1:{Port}/" + MediaAtlasPrefix + "folder/" + Volatile.Read(ref _glassroadFolderGen) + "/"
        + string.Join('/', rel.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString)) + $"?px={px}";
    public string MediaAtlasTcFolderUrl(string rel, int px = 512) =>
        $"http://127.0.0.1:{Port}/" + MediaAtlasPrefix + "tc-folder/" + Volatile.Read(ref _tcFolderGen) + "/"
        + string.Join('/', rel.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString)) + $"?px={px}";
    public string MediaAtlasScrolllerUrl(string rel, int px = 512) =>
        $"http://127.0.0.1:{Port}/" + MediaAtlasPrefix + "scrolller/"
        + string.Join('/', rel.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString)) + $"?px={px}";

    private static readonly SKColor AtlasCabinetBackground = new(0x15, 0x12, 0x1B, 0xFF);
    private static readonly HashSet<string> RaceAtlasImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".gif" };
    private static readonly HashSet<string> RaceAtlasVideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".webm", ".mov", ".m4v" };

    internal static bool IsRaceAtlasMediaExtension(string? ext, out bool isVideo)
    {
        if (!string.IsNullOrEmpty(ext))
        {
            if (RaceAtlasImageExtensions.Contains(ext)) { isVideo = false; return true; }
            if (RaceAtlasVideoExtensions.Contains(ext)) { isVideo = true; return true; }
        }
        isVideo = false;
        return false;
    }

    internal sealed record RaceAtlasEntry(
        byte[] Bytes,
        string ContentType,
        int Frames,
        int Cols,
        double Fps,
        string Aspect,
        int TilePx);

    readonly record struct AtlasCacheKey(string RealPath, long MtimeUtcTicks, long ByteLength, int TilePx, bool IsScrolller);

    const int AtlasCacheCapacity = 96;
    readonly SemaphoreSlim _atlasInFlight = new(3);
    readonly object _atlasCacheLock = new();
    readonly Dictionary<AtlasCacheKey, LinkedListNode<(AtlasCacheKey Key, RaceAtlasEntry Entry)>> _atlasCacheMap = new();
    readonly LinkedList<(AtlasCacheKey Key, RaceAtlasEntry Entry)> _atlasCacheLru = new();

    internal void ClearScrolllerAtlasCache()
    {
        lock (_atlasCacheLock)
        {
            var node = _atlasCacheLru.First;
            while (node != null)
            {
                var next = node.Next;
                if (node.Value.Key.IsScrolller)
                {
                    _atlasCacheMap.Remove(node.Value.Key);
                    _atlasCacheLru.Remove(node);
                }
                node = next;
            }
        }
    }

    internal static void ClearSharedScrolllerAtlasCache()
    {
        WebAssetServer? server;
        lock (_sharedLock) server = _shared;
        server?.ClearScrolllerAtlasCache();
    }

    internal TimeSpan AtlasDecodeTimeout { get; init; } = TimeSpan.FromMilliseconds(3000);
    internal Func<string, int, bool, CancellationToken, RaceAtlasEntry?>? AtlasDecodeOverride { get; init; }

    static bool IsRaceAtlasRequest(Uri? url)
    {
        if (url == null) return false;
        try { return AtlasSubPath(Uri.UnescapeDataString(url.AbsolutePath).TrimStart('/')) != null; }
        catch { return false; }
    }

    internal static bool IsAllowedAtlasOrigin(string origin, int port)
    {
        if (string.Equals(origin, "ccp-race://game", StringComparison.OrdinalIgnoreCase)
            || string.Equals(origin, "https://ccp.game", StringComparison.OrdinalIgnoreCase)
            || string.Equals(origin, "https://ccp.assets", StringComparison.OrdinalIgnoreCase))
            return true;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var u) || !string.IsNullOrEmpty(u.UserInfo)) return false;
        return (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps)
            && (string.Equals(u.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(u.Host, "localhost", StringComparison.OrdinalIgnoreCase));
    }

    static void AddRaceAtlasCors(HttpListenerRequest req, HttpListenerResponse res, int port)
    {
        var origin = req.Headers["Origin"];
        if (string.IsNullOrEmpty(origin))
        {
            res.Headers.Add("Access-Control-Allow-Origin", "*");
        }
        else if (IsAllowedAtlasOrigin(origin, port))
        {
            res.Headers.Add("Access-Control-Allow-Origin", origin);
            res.Headers.Add("Vary", "Origin");
        }
        res.Headers.Add("Access-Control-Expose-Headers", "X-Atlas-Frames, X-Atlas-Cols, X-Atlas-Fps, X-Atlas-Aspect, X-Atlas-TilePx, X-Atlas-Credit");
    }

    bool TryGetAtlasCache(AtlasCacheKey key, out RaceAtlasEntry entry)
    {
        lock (_atlasCacheLock)
        {
            if (_atlasCacheMap.TryGetValue(key, out var node))
            {
                _atlasCacheLru.Remove(node);
                _atlasCacheLru.AddFirst(node);
                entry = node.Value.Entry;
                return true;
            }
        }
        entry = default!;
        return false;
    }

    void SetAtlasCache(AtlasCacheKey key, RaceAtlasEntry entry)
    {
        lock (_atlasCacheLock)
        {
            if (_atlasCacheMap.TryGetValue(key, out var existing))
            {
                _atlasCacheLru.Remove(existing);
                existing.Value = (key, entry);
                _atlasCacheLru.AddFirst(existing);
                return;
            }
            var node = new LinkedListNode<(AtlasCacheKey Key, RaceAtlasEntry Entry)>((key, entry));
            _atlasCacheLru.AddFirst(node);
            _atlasCacheMap[key] = node;
            while (_atlasCacheLru.Count > AtlasCacheCapacity && _atlasCacheLru.Last is { } last)
            {
                _atlasCacheMap.Remove(last.Value.Key);
                _atlasCacheLru.RemoveLast();
            }
        }
    }

    string? ResolveRaceAtlasFile(string urlPath, string? presetId, out string? realPath, out bool isVideo, out bool isScrolller)
    {
        realPath = null;
        isVideo = false;
        isScrolller = false;
        string rel;
        try { rel = Uri.UnescapeDataString(urlPath).TrimStart('/'); }
        catch { return null; }
        if (AtlasSubPath(rel) is not { } sub || rel.Contains('\0') || rel.Contains('\\')) return null;

        string root;
        string fileRel;
        bool isAssets = false, isTcFolder = false, isGlassroadFolder = false;
        if (sub.StartsWith("assets/", StringComparison.Ordinal))
        {
            if (AssetsRoot?.Invoke() is not { Length: > 0 } assets) return null;
            root = Path.GetFullPath(assets).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            fileRel = sub["assets/".Length..];
            isAssets = true;
            isScrolller = IsRemoteCopy(fileRel);
        }
        else if (sub.StartsWith("folder/", StringComparison.Ordinal))
        {
            if (GlassroadFolder is not { Length: > 0 } picked) return null;
            root = Path.GetFullPath(picked).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            isGlassroadFolder = true;
            var rest = sub["folder/".Length..];
            int genSlash = rest.IndexOf('/');
            if (genSlash <= 0 || !int.TryParse(rest[..genSlash], out int gen) || gen != Volatile.Read(ref _glassroadFolderGen))
                return null;
            fileRel = rest[(genSlash + 1)..];
        }
        else if (sub.StartsWith("tc-folder/", StringComparison.Ordinal))
        {
            if (TcFolder is not { Length: > 0 } tcPicked) return null;
            root = Path.GetFullPath(tcPicked).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            isTcFolder = true;
            var rest = sub["tc-folder/".Length..];
            int genSlash = rest.IndexOf('/');
            if (genSlash <= 0 || !int.TryParse(rest[..genSlash], out int gen) || gen != Volatile.Read(ref _tcFolderGen))
                return null;
            fileRel = rest[(genSlash + 1)..];
        }
        else if (sub.StartsWith("scrolller/", StringComparison.Ordinal))
        {
            if (GlassroadScrolllerFolder is not { Length: > 0 } scrolllerDir) return null;
            root = Path.GetFullPath(scrolllerDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            fileRel = sub["scrolller/".Length..];
            isScrolller = true;
        }
        else
        {
            return null;
        }

        if (fileRel.Length == 0 || fileRel.EndsWith('/') || HoldsUserData(root)) return null;
        var segs = fileRel.Split('/');
        bool remoteTempCopy = isAssets && IsRemoteCopy(fileRel);
        if (segs.Any(seg => string.IsNullOrEmpty(seg) || seg.StartsWith('.')) && !remoteTempCopy) return null;
        if (!IsRaceAtlasMediaExtension(Path.GetExtension(fileRel), out isVideo)) return null;

        var full = Path.GetFullPath(Path.Combine(root, fileRel));
        if (!Inside(full, root) || !File.Exists(full)) return null;

        bool inside = LinksStayInside(full, root);
        if (!inside && !((isAssets || isTcFolder || isGlassroadFolder) && LinkedMediaAllowed(full, root))) return null;

        try { realPath = RealPath(full); }
        catch { return null; }
        if (!File.Exists(realPath) || !IsRaceAtlasMediaExtension(Path.GetExtension(realPath), out isVideo)) return null;
        if (inside)
        {
            // Check dot-segments relative to the resolved root so ~/.local/share/... on Linux stays allowed
            // while any .hidden folder or file inside the root (including via internal symlink) is refused,
            // except ephemeral Scrolller temp copies (.temp/ccp_temp_remote_*).
            string realRoot;
            try { realRoot = RealPath(root.TrimEnd(Path.DirectorySeparatorChar)); }
            catch { return null; }
            var relReal = Path.GetRelativePath(realRoot, realPath);
            if (relReal.Split('/', '\\').Any(seg => seg.StartsWith('.')) && !(isAssets && IsRemoteCopy(relReal))) return null;
        }

        if (DtrhRemoteMedia.IsCopyFile(realPath) || ScrolllerCreditRules.IsScrolllerMedia(realPath))
            isScrolller = true;

        if (isAssets && !isScrolller)
        {
            var preset = string.IsNullOrEmpty(presetId) ? null : CoreSettings.Current.AssetPresets?.FirstOrDefault(p => p != null && p.Id == presetId);
            if (!IntakeRun.IsAssetActive(IntakeRun.DisabledAssetSet(preset != null ? preset.DisabledAssetPaths : DisabledAssets()), root, full))
                return null;
        }
        return full;
    }

    async Task ServeRaceAtlasAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        if (!string.Equals(req.UserHostName, $"127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase))
        {
            res.StatusCode = 404;
            return;
        }
        if (!IPAddress.IsLoopback(req.RemoteEndPoint.Address))
        {
            res.StatusCode = 403;
            return;
        }
        if (req.HttpMethod != "OPTIONS" && !Admit(ctx, out _)) return;
        AddRaceAtlasCors(req, res, Port);
        if (req.HttpMethod == "OPTIONS")
        {
            res.Headers.Add("Access-Control-Allow-Methods", "GET, HEAD, OPTIONS");
            res.Headers.Add("Access-Control-Allow-Headers", "Range, Content-Type");
            res.StatusCode = 204;
            return;
        }

        var pxRaw = req.QueryString["px"];
        int tilePx;
        if (string.IsNullOrEmpty(pxRaw)) tilePx = 512;
        else if (pxRaw == "128") tilePx = 128;
        else if (pxRaw == "256") tilePx = 256;
        else if (pxRaw == "512") tilePx = 512;
        else
        {
            res.StatusCode = 400;
            return;
        }

        if (ResolveRaceAtlasFile(req.Url!.AbsolutePath, req.QueryString[PresetQuery], out var realPath, out bool isVideo, out bool isScrolller) == null
            || realPath == null)
        {
            res.StatusCode = 404;
            return;
        }

        if (isScrolller && !ScrolllerPolicy.Enabled)
        {
            res.StatusCode = 403;
            res.Headers.Add("Cache-Control", ScrolllerNoStoreCacheControl);
            res.Headers.Add("Pragma", "no-cache");
            return;
        }

        FileInfo info;
        try { info = new FileInfo(realPath); }
        catch { res.StatusCode = 404; return; }
        if (!info.Exists) { res.StatusCode = 404; return; }

        var key = new AtlasCacheKey(realPath, info.LastWriteTimeUtc.Ticks, info.Length, tilePx, isScrolller);
        if (!TryGetAtlasCache(key, out var entry))
        {
            bool held = false;
            try
            {
                held = await _atlasInFlight.WaitAsync(SlotWait, _closing.Token).ConfigureAwait(false);
                if (!held)
                {
                    res.StatusCode = 503;
                    res.Headers.Add("Retry-After", "2");
                    return;
                }
                if (!TryGetAtlasCache(key, out entry))
                {
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
                    timeoutCts.CancelAfter(AtlasDecodeTimeout);
                    try
                    {
                        var token = timeoutCts.Token;
                        entry = await Task.Run(() => DecodeRaceAtlas(realPath, tilePx, isVideo, isScrolller, token), token)
                            .WaitAsync(token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        if (_closing.IsCancellationRequested) { res.Abort(); return; }
                        res.StatusCode = 504;
                        return;
                    }
                    catch (Exception ex)
                    {
                        Log.Debug("WebAssetServer: atlas decode failed for {Path}: {Err}", realPath, ex.Message);
                        res.StatusCode = 422;
                        return;
                    }
                    if (entry == null)
                    {
                        res.StatusCode = 422;
                        return;
                    }
                    SetAtlasCache(key, entry);
                }
            }
            finally
            {
                if (held) _atlasInFlight.Release();
            }
        }

        res.StatusCode = 200;
        res.ContentType = entry.ContentType;
        if (isScrolller)
        {
            // Scrolller atlas copies are strictly non-cacheable and carry the baked "via Scrolller" credit (licence 3.2 + 3.4).
            res.Headers.Add("Cache-Control", ScrolllerNoStoreCacheControl);
            res.Headers.Add("Pragma", "no-cache");
            res.Headers.Add("X-Atlas-Credit", ScrolllerCreditRules.Mark);
        }
        else
        {
            res.Headers.Add("Cache-Control", "private, max-age=300");
        }
        res.Headers.Add("X-Content-Type-Options", "nosniff");
        res.Headers.Add("Referrer-Policy", "no-referrer");
        res.Headers.Add("X-Atlas-Frames", entry.Frames.ToString(CultureInfo.InvariantCulture));
        res.Headers.Add("X-Atlas-Cols", entry.Cols.ToString(CultureInfo.InvariantCulture));
        res.Headers.Add("X-Atlas-Fps", entry.Fps > 0 ? entry.Fps.ToString("0.###", CultureInfo.InvariantCulture) : "0");
        res.Headers.Add("X-Atlas-Aspect", entry.Aspect);
        res.Headers.Add("X-Atlas-TilePx", entry.TilePx.ToString(CultureInfo.InvariantCulture));
        res.ContentLength64 = entry.Bytes.Length;
        if (req.HttpMethod == "GET" && entry.Bytes.Length > 0)
            await res.OutputStream.WriteAsync(entry.Bytes, _closing.Token).ConfigureAwait(false);
    }

    RaceAtlasEntry? DecodeRaceAtlas(string realPath, int tilePx, bool isVideo, bool isScrolller, CancellationToken ct)
    {
        if (AtlasDecodeOverride != null) return AtlasDecodeOverride(realPath, tilePx, isVideo, ct);
        ct.ThrowIfCancellationRequested();
        return isVideo ? DecodeVideoAtlas(realPath, tilePx, isScrolller, ct) : DecodeImageOrGifAtlas(realPath, tilePx, isScrolller, ct);
    }

    /// <summary>Bakes a readable semi-transparent dark bottom strip with "via Scrolller" directly onto
    /// Scrolller-sourced atlas tiles (licence 3.2 + 3.4), covering every 3D game on WebGL2 and WebGPU.</summary>
    internal static void DrawScrolllerCreditStrip(SKCanvas canvas, SKRect cellRect)
    {
        float w = cellRect.Width;
        float h = cellRect.Height;
        if (w < 8f || h < 8f) return;
        float stripH = Math.Clamp(MathF.Round(h * 0.12f), 8f, 44f);
        var stripRect = new SKRect(cellRect.Left, cellRect.Bottom - stripH, cellRect.Right, cellRect.Bottom);

        using var barPaint = new SKPaint
        {
            Color = new SKColor(0x10, 0x10, 0x14, 0xBD),
            Style = SKPaintStyle.Fill,
            IsAntialias = false,
        };
        canvas.DrawRect(stripRect, barPaint);

        float fontSize = Math.Max(5f, stripH * 0.62f);
        using var font = new SKFont(SKTypeface.Default, fontSize)
        {
            Subpixel = true,
            Edging = SKFontEdging.Antialias,
        };
        float maxTextW = Math.Max(4f, w * 0.88f);
        float measured = font.MeasureText(ScrolllerCreditRules.Mark);
        if (measured > maxTextW && measured > 0.1f)
        {
            font.Size = Math.Max(4.5f, fontSize * (maxTextW / measured));
        }

        using var textPaint = new SKPaint
        {
            Color = new SKColor(0xFF, 0xFF, 0xFF, 0xF0),
            IsAntialias = true,
        };
        var metrics = font.Metrics;
        float baselineY = stripRect.MidY - (metrics.Ascent + metrics.Descent) * 0.5f;
        canvas.DrawText(ScrolllerCreditRules.Mark, stripRect.MidX, baselineY, SKTextAlign.Center, font, textPaint);
    }

    static RaceAtlasEntry? EncodeAtlasBitmap(SKBitmap bmp, int frames, int cols, double fps, string aspect, int tilePx)
    {
        using var img = SKImage.FromBitmap(bmp);
        using var webp = img.Encode(SKEncodedImageFormat.Webp, 85);
        if (webp != null)
            return new RaceAtlasEntry(webp.ToArray(), "image/webp", frames, cols, fps, aspect, tilePx);
        using var png = img.Encode(SKEncodedImageFormat.Png, 100);
        if (png != null)
            return new RaceAtlasEntry(png.ToArray(), "image/png", frames, cols, fps, aspect, tilePx);
        return null;
    }

    static RaceAtlasEntry? DecodeImageOrGifAtlas(string realPath, int tilePx, bool isScrolller, CancellationToken ct)
    {
        using var stream = File.OpenRead(realPath);
        using var codec = SKCodec.Create(stream);
        if (codec == null) return null;
        int srcW = codec.Info.Width, srcH = codec.Info.Height;
        if (srcW <= 0 || srcH <= 0) return null;

        var origin = codec.EncodedOrigin;
        bool swapsAxes = ImageOrientation.SwapsAxes(origin);
        int natW = swapsAxes ? srcH : srcW;
        int natH = swapsAxes ? srcW : srcH;
        string aspect = ((double)natW / natH).ToString("0.####", CultureInfo.InvariantCulture);

        int totalFrames = codec.FrameCount;
        if (totalFrames > 1)
            return DecodeAnimatedAtlas(codec, srcW, srcH, aspect, tilePx, totalFrames, isScrolller, ct);

        using var decoded = new SKBitmap(new SKImageInfo(srcW, srcH, SKColorType.Bgra8888, SKAlphaType.Premul));
        var result = codec.GetPixels(decoded.Info, decoded.GetPixels());
        if (result != SKCodecResult.Success && result != SKCodecResult.IncompleteInput) return null;
        ct.ThrowIfCancellationRequested();

        using var tile = new SKBitmap(new SKImageInfo(tilePx, tilePx, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(tile))
        {
            canvas.Clear(AtlasCabinetBackground);
            canvas.Save();
            ImageOrientation.ApplyTransform(canvas, origin, tilePx, tilePx);
            using var img = SKImage.FromBitmap(decoded);
            var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
            canvas.DrawImage(img, SKRect.Create(0, 0, tilePx, tilePx), sampling);
            canvas.Restore();
            if (isScrolller)
                DrawScrolllerCreditStrip(canvas, SKRect.Create(0, 0, tilePx, tilePx));
        }
        return EncodeAtlasBitmap(tile, frames: 1, cols: 1, fps: 0, aspect: aspect, tilePx: tilePx);
    }

    static RaceAtlasEntry? DecodeAnimatedAtlas(SKCodec codec, int srcW, int srcH, string aspect, int tilePx, int totalFrames, bool isScrolller, CancellationToken ct)
    {
        var frameInfos = codec.FrameInfo;
        int count = Math.Min(totalFrames, frameInfos.Length);
        if (count <= 1) return null;

        int sampleCount = Math.Min(16, count);
        var sampleSlots = new Dictionary<int, int>(sampleCount);
        for (int s = 0; s < sampleCount; s++)
        {
            int idx = sampleCount == count ? s : (int)Math.Floor((double)s * count / sampleCount);
            sampleSlots[idx] = s;
        }

        int cellPx = tilePx / 4;
        var info = new SKImageInfo(srcW, srcH, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var compositor = new SKBitmap(info);
        using var backup = new SKBitmap(info);
        using (var c = new SKCanvas(compositor)) c.Clear(SKColors.Transparent);

        using var sheet = new SKBitmap(new SKImageInfo(tilePx, tilePx, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var sheetCanvas = new SKCanvas(sheet);
        sheetCanvas.Clear(AtlasCabinetBackground);
        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);

        int compositorStateFrame = -1;
        int backupStateFrame = -1;
        int totalDurationMs = 0;
        int lastSampled = 0;

        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var fi = frameInfos[i];
            int dur = fi.Duration <= 10 ? 100 : fi.Duration;
            totalDurationMs += dur;

            int req = fi.RequiredFrame;
            bool willRestorePrev = fi.DisposalMethod == SKCodecAnimationDisposalMethod.RestorePrevious;
            if (willRestorePrev)
            {
                using var bc = new SKCanvas(backup);
                bc.Clear(SKColors.Transparent);
                bc.DrawBitmap(compositor, 0, 0);
                backupStateFrame = compositorStateFrame;
            }

            if (req == -1)
            {
                using var cc = new SKCanvas(compositor);
                cc.Clear(SKColors.Transparent);
                compositorStateFrame = -1;
            }

            int priorArg = compositorStateFrame == req ? req : -1;
            var res = codec.GetPixels(info, compositor.GetPixels(), new SKCodecOptions(i, priorArg));
            if (res != SKCodecResult.Success && res != SKCodecResult.IncompleteInput)
            {
                if (i == 0) return null;
                break;
            }
            compositorStateFrame = i;

            if (sampleSlots.TryGetValue(i, out int slot))
            {
                int col = slot % 4;
                int row = slot / 4;
                var cellRect = SKRect.Create(col * cellPx, row * cellPx, cellPx, cellPx);
                using var frameImg = SKImage.FromBitmap(compositor);
                sheetCanvas.DrawImage(frameImg, cellRect, sampling);
                if (isScrolller)
                    DrawScrolllerCreditStrip(sheetCanvas, cellRect);
                lastSampled = slot + 1;
            }

            if (willRestorePrev)
            {
                using var cc = new SKCanvas(compositor);
                cc.Clear(SKColors.Transparent);
                cc.DrawBitmap(backup, 0, 0);
                compositorStateFrame = backupStateFrame;
            }
            else if (fi.DisposalMethod == SKCodecAnimationDisposalMethod.RestoreBackgroundColor)
            {
                var nextReq = i + 1 < count ? frameInfos[i + 1].RequiredFrame : -1;
                if (nextReq == -1)
                {
                    using var cc = new SKCanvas(compositor);
                    cc.Clear(SKColors.Transparent);
                    compositorStateFrame = -1;
                }
                else
                {
                    using var cc = new SKCanvas(compositor);
                    cc.Save();
                    cc.ClipRect(fi.FrameRect);
                    cc.Clear(SKColors.Transparent);
                    cc.Restore();
                    compositorStateFrame = i;
                }
            }
        }

        if (lastSampled <= 0) return null;
        double fps = totalDurationMs > 0
            ? Math.Clamp(Math.Round((double)lastSampled * 1000.0 / totalDurationMs, 3), 0.5, 18.0)
            : 10.0;
        int cols = lastSampled > 1 ? 4 : 1;
        return EncodeAtlasBitmap(sheet, frames: lastSampled, cols: cols, fps: lastSampled > 1 ? fps : 0, aspect: aspect, tilePx: tilePx);
    }

    const int VideoAtlasMaxFrames = 16;
    const double VideoAtlasMaxWindowSeconds = 6.0;
    const int VideoAtlasMaxDecodeFrames = 240;

    static void BlitMatToBitmap(
        OpenCvSharp.Mat src,
        OpenCvSharp.Mat resized,
        OpenCvSharp.Mat bgra,
        SKBitmap dst,
        int destX,
        int destY,
        int width,
        int height,
        ref byte[] rowBuf)
    {
        if (width <= 0 || height <= 0) return;
        OpenCvSharp.Cv2.Resize(src, resized, new OpenCvSharp.Size(width, height), 0, 0, OpenCvSharp.InterpolationFlags.Linear);
        if (resized.Channels() == 4) resized.CopyTo(bgra);
        else if (resized.Channels() == 1) OpenCvSharp.Cv2.CvtColor(resized, bgra, OpenCvSharp.ColorConversionCodes.GRAY2BGRA);
        else OpenCvSharp.Cv2.CvtColor(resized, bgra, OpenCvSharp.ColorConversionCodes.BGR2BGRA);

        IntPtr dstPtr = dst.GetPixels();
        int dstStride = dst.RowBytes;
        int srcStride = (int)bgra.Step();
        int copyBytes = Math.Min(width * 4, srcStride);
        int copyRows = Math.Min(height, bgra.Rows);
        if (rowBuf.Length < copyBytes) rowBuf = new byte[copyBytes];
        IntPtr srcPtr = bgra.Data;
        int dstXBytes = destX * 4;
        for (int y = 0; y < copyRows; y++)
        {
            Marshal.Copy(IntPtr.Add(srcPtr, y * srcStride), rowBuf, 0, copyBytes);
            Marshal.Copy(rowBuf, 0, IntPtr.Add(dstPtr, (destY + y) * dstStride + dstXBytes), copyBytes);
        }
    }

    static bool TryReadVideoFrameAt(
        OpenCvSharp.VideoCapture cap,
        ref int nextFrameIdx,
        int targetIdx,
        OpenCvSharp.Mat dst,
        CancellationToken ct)
    {
        if (targetIdx < nextFrameIdx) return false;
        int skip = targetIdx - nextFrameIdx;
        if (skip > 64)
        {
            ct.ThrowIfCancellationRequested();
            if (!cap.Set(OpenCvSharp.VideoCaptureProperties.PosFrames, targetIdx)) return false;
            nextFrameIdx = targetIdx;
            skip = 0;
        }
        for (int i = 0; i < skip; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (!cap.Grab()) return false;
            nextFrameIdx++;
        }
        ct.ThrowIfCancellationRequested();
        if (!cap.Read(dst) || dst.Empty()) return false;
        nextFrameIdx++;
        return true;
    }

    static RaceAtlasEntry? EncodeSingleVideoFrame(
        OpenCvSharp.Mat frame,
        OpenCvSharp.Mat resized,
        OpenCvSharp.Mat bgra,
        int tilePx,
        string aspect,
        bool isScrolller)
    {
        using var bmp = new SKBitmap(new SKImageInfo(tilePx, tilePx, SKColorType.Bgra8888, SKAlphaType.Opaque));
        var rowBuf = new byte[tilePx * 4];
        BlitMatToBitmap(frame, resized, bgra, bmp, 0, 0, tilePx, tilePx, ref rowBuf);
        bmp.NotifyPixelsChanged();
        if (isScrolller)
        {
            using var canvas = new SKCanvas(bmp);
            DrawScrolllerCreditStrip(canvas, SKRect.Create(0, 0, tilePx, tilePx));
        }
        return EncodeAtlasBitmap(bmp, frames: 1, cols: 1, fps: 0, aspect: aspect, tilePx: tilePx);
    }

    internal static RaceAtlasEntry? DecodeVideoAtlas(string realPath, int tilePx, bool isScrolller, CancellationToken ct)
    {
        using var cap = new OpenCvSharp.VideoCapture(realPath);
        if (!cap.IsOpened()) return null;
        ct.ThrowIfCancellationRequested();

        using var frame0 = new OpenCvSharp.Mat();
        if (!cap.Read(frame0) || frame0.Empty()) return null;
        ct.ThrowIfCancellationRequested();

        int srcW = frame0.Width, srcH = frame0.Height;
        if (srcW <= 0 || srcH <= 0) return null;
        string aspect = ((double)srcW / srcH).ToString("0.####", CultureInfo.InvariantCulture);

        double rawFps = cap.Fps;
        double effectiveFps = double.IsFinite(rawFps) && rawFps > 0.1 && rawFps <= 240.0 ? rawFps : 24.0;
        double rawFrameCount = cap.FrameCount;
        int knownFrameCount = double.IsFinite(rawFrameCount) && rawFrameCount >= 1.0 && rawFrameCount < 10_000_000.0
            ? (int)Math.Round(rawFrameCount)
            : 0;

        using var workMat = new OpenCvSharp.Mat();
        int startFrame = 0;
        int nextFrameIdx = 1;
        var mean = OpenCvSharp.Cv2.Mean(frame0);
        double luma = (mean.Val0 + mean.Val1 + mean.Val2) / 3.0;
        if (luma < 12.0 && knownFrameCount > 10)
        {
            int targetFrame = Math.Min(Math.Max(1, Math.Min((int)(knownFrameCount * 0.1), 120)), knownFrameCount - 1);
            if (cap.Set(OpenCvSharp.VideoCaptureProperties.PosFrames, targetFrame))
            {
                if (cap.Read(workMat) && !workMat.Empty())
                {
                    var altMean = OpenCvSharp.Cv2.Mean(workMat);
                    double altLuma = (altMean.Val0 + altMean.Val1 + altMean.Val2) / 3.0;
                    if (altLuma > luma)
                    {
                        workMat.CopyTo(frame0);
                        startFrame = targetFrame;
                        nextFrameIdx = targetFrame + 1;
                    }
                    else if (!cap.Set(OpenCvSharp.VideoCaptureProperties.PosFrames, 1))
                    {
                        nextFrameIdx = -1;
                    }
                }
                else if (!cap.Set(OpenCvSharp.VideoCaptureProperties.PosFrames, 1))
                {
                    nextFrameIdx = -1;
                }
            }
        }
        ct.ThrowIfCancellationRequested();

        using var resized = new OpenCvSharp.Mat();
        using var bgra = new OpenCvSharp.Mat();

        bool canSampleMulti = nextFrameIdx >= 1 && knownFrameCount != 1;
        int windowFrames = 0;
        int targetSamples = 1;
        int unknownStride = 1;
        if (canSampleMulti)
        {
            int maxWindowFrames = Math.Min(
                VideoAtlasMaxDecodeFrames,
                Math.Max(2, (int)Math.Round(effectiveFps * VideoAtlasMaxWindowSeconds)));
            if (knownFrameCount > 1)
            {
                int remaining = knownFrameCount - startFrame;
                if (remaining > 1)
                {
                    windowFrames = Math.Min(remaining, maxWindowFrames);
                    targetSamples = Math.Min(VideoAtlasMaxFrames, windowFrames);
                }
            }
            else
            {
                unknownStride = Math.Max(1, (int)Math.Round(effectiveFps / 6.0));
                targetSamples = Math.Max(2, Math.Min(VideoAtlasMaxFrames, 1 + (maxWindowFrames / unknownStride)));
            }
        }

        if (targetSamples <= 1)
            return EncodeSingleVideoFrame(frame0, resized, bgra, tilePx, aspect, isScrolller);

        int TargetIdx(int slot) => windowFrames > 0
            ? startFrame + (targetSamples == windowFrames ? slot : (int)Math.Floor((double)slot * windowFrames / targetSamples))
            : startFrame + slot * unknownStride;

        int firstSampleIdx = TargetIdx(1);
        if (!TryReadVideoFrameAt(cap, ref nextFrameIdx, firstSampleIdx, workMat, ct))
            return EncodeSingleVideoFrame(frame0, resized, bgra, tilePx, aspect, isScrolller);

        int cellPx = tilePx / 4;
        using var sheet = new SKBitmap(new SKImageInfo(tilePx, tilePx, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var clearCanvas = new SKCanvas(sheet))
            clearCanvas.Clear(AtlasCabinetBackground);

        var rowBuf = new byte[cellPx * 4];
        BlitMatToBitmap(frame0, resized, bgra, sheet, 0, 0, cellPx, cellPx, ref rowBuf);
        BlitMatToBitmap(workMat, resized, bgra, sheet, cellPx, 0, cellPx, cellPx, ref rowBuf);
        int lastSampled = 2;
        int lastFrameIdx = firstSampleIdx;

        for (int slot = 2; slot < targetSamples; slot++)
        {
            int targetIdx = TargetIdx(slot);
            if (!TryReadVideoFrameAt(cap, ref nextFrameIdx, targetIdx, workMat, ct))
                break;
            int col = slot % 4;
            int row = slot / 4;
            BlitMatToBitmap(workMat, resized, bgra, sheet, col * cellPx, row * cellPx, cellPx, cellPx, ref rowBuf);
            lastSampled = slot + 1;
            lastFrameIdx = targetIdx;
        }
        sheet.NotifyPixelsChanged();

        if (isScrolller)
        {
            using var creditCanvas = new SKCanvas(sheet);
            for (int slot = 0; slot < lastSampled; slot++)
            {
                int col = slot % 4;
                int row = slot / 4;
                DrawScrolllerCreditStrip(creditCanvas, SKRect.Create(col * cellPx, row * cellPx, cellPx, cellPx));
            }
        }
        ct.ThrowIfCancellationRequested();

        double durationSec = windowFrames > 0 && lastSampled == targetSamples
            ? windowFrames / effectiveFps
            : ((double)(lastFrameIdx - startFrame) * lastSampled / (lastSampled - 1)) / effectiveFps;
        double fps = durationSec > 0
            ? Math.Clamp(Math.Round(lastSampled / durationSec, 3), 0.5, 18.0)
            : 10.0;
        return EncodeAtlasBitmap(sheet, frames: lastSampled, cols: 4, fps: fps, aspect: aspect, tilePx: tilePx);
    }

    /// <summary>Downloaded audio-web mirror; read on every request so a pack installed during a run is available.</summary>
    public string? RainAssetsRoot { get; init; }

    /// <summary>Her files for the dressing room (DressingRoom.FilesFolder), read per request; null = not served.</summary>
    public Func<string?>? Avatar3dRoot { get; init; }

    /// <summary>Her shipped encrypted pack (Helpers.Avatar3dShipped.Pack); its <c>room/</c> serves the dressing room when
    /// <see cref="Avatar3dRoot"/> names no folder. Null = not served.</summary>
    public Func<Avatar3dPack?>? Avatar3dPackSource { get; init; }

    /// <summary>URL prefix of the dressing room's files (DressingRoom.FilesPrefix).</summary>
    public const string DressingFilesPrefix = ConditioningControlPanel.Services.Companion.DressingRoom.FilesPrefix;
    public Func<string?>? ContentRoot { get; init; }

    /// <summary>Creator mod dtrh root behind <c>ccp.mod/</c>, captured when the race page opens (WPF CaucusHostService.cs:177-179
    /// maps it once per page), so a mid-race mod switch keeps serving the manifest it built.</summary>
    internal string? RaceModRoot { get; set; }

    /// <summary>A flat &lt;sha256&gt;.&lt;media ext&gt; name, the only shape the Goon cache and inbox expose.</summary>
    private static bool IsGoonMediaName(string name)
    {
        var dot = name.IndexOf('.');
        return dot == 64 && name[..dot].All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))
            && name[(dot + 1)..] is "png" or "jpg" or "gif" or "webp" or "mp4" or "webm";
    }

    /// <summary>Goon's transfer cache (WPF's https://ccp.cache/ art and preview folders); a seam for tests.</summary>
    internal Func<string> GoonCacheRoot { get; init; } = () => ConditioningControlPanel.Services.Transfer.TransferCacheStore.Instance.Root;

    /// <summary>The file a URL path names, or null if it is missing or lies outside its root, symlinks followed.</summary>
    internal string? ResolveFile(string urlPath, string? presetId = null)
    {
        var rel = Uri.UnescapeDataString(urlPath).TrimStart('/');
        var root = _root;
        if (AtlasSubPath(rel) != null) return null;
        // Pack decrypts use a flat generated name, even when the media temp directory is system temp.
        if (rel.StartsWith("ccp.packs/", StringComparison.Ordinal))
        {
            var name = rel["ccp.packs/".Length..];
            var ext = Path.GetExtension(name);
            var stem = Path.GetFileNameWithoutExtension(name);
            if (name.Contains('/') || name.Contains('\\') || !stem.StartsWith("ccp_temp_", StringComparison.Ordinal)
                || !Guid.TryParseExact(stem[9..], "N", out _)
                || !MediaTypeSniffer.MediaExtensions.Contains(ext)) return null;
            var folder = CorePaths.MediaTemp();
            var file = Path.Combine(folder, name);
            return File.Exists(file) && LinksStayInside(file, folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar)
                ? file : null;
        }
        // WPF maps ccp.cache art and preview folders (#5743). Only flat content-addressed files, under the same
        // loopback/token gate as the page: never the cache index, temporary files or symlinks.
        if (rel.StartsWith("__goon_cache__/", StringComparison.Ordinal))
        {
            var parts = rel["__goon_cache__/".Length..].Split('/');
            if (parts.Length != 2 || parts[0] is not ("art" or "prv") || !IsGoonMediaName(parts[1])) return null;
            var cache = GoonCacheRoot();
            var folder = Path.Combine(cache, parts[0]);
            var file = Path.Combine(folder, parts[1]);
            return Directory.Exists(cache) && new DirectoryInfo(cache).LinkTarget == null
                && Directory.Exists(folder) && new DirectoryInfo(folder).LinkTarget == null
                && File.Exists(file) && new FileInfo(file).LinkTarget == null ? file : null;
        }
        // WPF maps ccp.cache/recv to the ephemeral inbox. Only flat hash-named media is exposed,
        // under the same loopback/token gate as the page, never the profile or index.
        if (rel.StartsWith("__goon_recv__/", StringComparison.Ordinal))
        {
            var name = rel["__goon_recv__/".Length..];
            if (!IsGoonMediaName(name)) return null;
            var folder = TransferInboxStore.Instance.RecvDir;
            var file = Path.Combine(folder, name);
            return Directory.Exists(folder) && new DirectoryInfo(folder).LinkTarget == null
                && File.Exists(file) && new FileInfo(file).LinkTarget == null ? file : null;
        }
        // WPF ccp.spirals mapping: only store-owned, flat GIF names; never sidecars or profile files.
        if (rel.StartsWith("__spirals__/", StringComparison.Ordinal))
        {
            var name = rel["__spirals__/".Length..];
            if (!name.StartsWith("loom_", StringComparison.Ordinal) || !name.EndsWith(".gif", StringComparison.Ordinal)) return null;
            var file = ConditioningControlPanel.Services.Chaos.DtrhLoomStore.GifPathFor(name[5..^4]);
            return file != null && new DirectoryInfo(ConditioningControlPanel.Services.Chaos.DtrhLoomStore.SpiralsFolder).LinkTarget == null
                && new FileInfo(file).LinkTarget == null ? file : null;
        }
        if (rel.StartsWith("ccp.rain-assets/", StringComparison.Ordinal))
        {
            rel = rel["ccp.rain-assets/".Length..];
            if (RainAssetsRoot == null || rel is not ("avatar.glb" or "pelvis-data.js")) return null;
            root = Path.GetFullPath(RainAssetsRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (HoldsUserData(root)) return null;
        }
        // The dressing room's ../build/: her files from the private folder DressingRoom names, read-only, and only the
        // files DressingRoom.Serves lists (no listing, no tube renders, no work files). Not set: never served.
        if (rel.StartsWith(DressingFilesPrefix, StringComparison.Ordinal))
        {
            rel = rel[DressingFilesPrefix.Length..];
            if (Avatar3dRoot?.Invoke() is not { Length: > 0 } files || !ConditioningControlPanel.Services.Companion.DressingRoom.Serves(rel)) return null;
            root = Path.GetFullPath(files).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (HoldsUserData(root)) return null;
            var file = Path.GetFullPath(Path.Combine(root, rel));
            return Inside(file, root) && File.Exists(file) && LinksStayInside(file, root) ? file : null;
        }
        bool raceMod = rel.StartsWith("ccp.mod/", StringComparison.Ordinal);
        if (raceMod)
        {
            var modRoot = RaceModRoot;
            if (modRoot == null) return null;
            root = Path.GetFullPath(modRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            rel = rel["ccp.mod/".Length..];
            var parts = rel.Split('/');
            if (parts.Length != 2 || parts[0] is not ("images" or "videos") || parts[1].Contains('\\')
                || !MediaTypeSniffer.MediaExtensions.Contains(Path.GetExtension(rel)) || HoldsUserData(root)) return null;
        }
        bool art = rel.StartsWith("__art__/", StringComparison.Ordinal);
        if (art)
        {
            root = Path.Combine(AppContext.BaseDirectory, "assets", "Chaos") + Path.DirectorySeparatorChar;
            rel = rel["__art__/".Length..];
        }
        // WPF ccp.mod mapping (DtrhHostService.cs:191-193): only the active mod's resources/dtrh folder.
        if (rel.StartsWith(ModPrefix, StringComparison.Ordinal))
        {
            if (GameModDtrhContent.ModDtrhRoot(CoreMods.ActiveModPackage?.InstalledPath) is not { } modRoot) return null;
            root = Path.GetFullPath(modRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            rel = rel[ModPrefix.Length..];
            art = true;   // same confinement as bundled art: no index.html default, no content-pack fallback
        }
        bool asset = rel.StartsWith(AssetsPrefix, StringComparison.Ordinal) && !art;
        bool whisper = rel.StartsWith(PbpWhisperClips.SubAudioHost + "/", StringComparison.Ordinal)
            || rel.StartsWith(PbpWhisperClips.WordsHost + "/", StringComparison.Ordinal)
            || rel.StartsWith(ModAudioHost + "/", StringComparison.Ordinal);
        if (whisper && !art)
        {
            int slash = rel.IndexOf('/');
            string? folder = rel[..slash] switch
            {
                PbpWhisperClips.SubAudioHost => SubAudioRoot(),
                ModAudioHost => ModAudioRoot(),
                _ => WordsRoot(),
            };
            if (string.IsNullOrEmpty(folder)) return null;
            root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            rel = rel[(slash + 1)..];
            // Only the bare audio files selected by PbpWhisperClips, never a manifest or another tree.
            if (rel.Contains('/') || rel.Contains('\\') || rel.StartsWith('.') || !PbpWhisperClips.IsClip(rel)
                || HoldsUserData(root)) return null;
        }
        if (asset)
        {
            if (AssetsRoot?.Invoke() is not { Length: > 0 } assets) return null;
            root = Path.GetFullPath(assets).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            rel = rel[AssetsPrefix.Length..];
            // Media only, never the app's own dot-folders (.temp, .packs), never the profile itself.
            if (!MediaTypeSniffer.MediaExtensions.Contains(Path.GetExtension(rel))
                || (rel.Split('/', '\\').Any(seg => seg.StartsWith('.')) && !IsRemoteCopy(rel))
                || HoldsUserData(root)) return null;
        }
        bool expo = !art && rel.StartsWith(ExpoPrefix, StringComparison.Ordinal);
        if (expo)
        {
            if (ExpoFolder is not { Length: > 0 } pack) return null;
            root = Path.GetFullPath(pack).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            rel = rel[ExpoPrefix.Length..];
            if (rel.Split('/', '\\').Any(seg => seg.StartsWith('.'))) return null;
        }
        bool tcFolder = !art && rel.StartsWith(TcFolderPrefix, StringComparison.Ordinal);
        if (tcFolder)
        {
            if (TcFolder is not { Length: > 0 } picked) return null;
            root = Path.GetFullPath(picked).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            rel = rel[TcFolderPrefix.Length..];
            int genSlash = rel.IndexOf('/');
            if (genSlash <= 0 || !int.TryParse(rel[..genSlash], out int gen) || gen != Volatile.Read(ref _tcFolderGen))
                return null;
            rel = rel[(genSlash + 1)..];
            if (!MediaTypeSniffer.MediaExtensions.Contains(Path.GetExtension(rel))
                || rel.Split('/', '\\').Any(seg => seg.StartsWith('.'))
                || HoldsUserData(root)) return null;
        }
        bool glassroadFolder = !art && rel.StartsWith(GlassroadFolderPrefix, StringComparison.Ordinal);
        if (glassroadFolder)
        {
            if (GlassroadFolder is not { Length: > 0 } picked) return null;
            root = Path.GetFullPath(picked).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            rel = rel[GlassroadFolderPrefix.Length..];
            int genSlash = rel.IndexOf('/');
            if (genSlash <= 0 || !int.TryParse(rel[..genSlash], out int gen) || gen != Volatile.Read(ref _glassroadFolderGen))
                return null;
            rel = rel[(genSlash + 1)..];
            if (rel.Length == 0 || rel.EndsWith('/')
                || !IsGlassroadFolderMediaExtension(Path.GetExtension(rel))
                || rel.Split('/', '\\').Any(seg => seg.StartsWith('.'))
                || HoldsUserData(root)) return null;
        }
        bool glassroadScrolller = !art && rel.StartsWith(GlassroadScrolllerPrefix, StringComparison.Ordinal);
        if (glassroadScrolller)
        {
            if (GlassroadScrolllerFolder is not { Length: > 0 } scrolllerDir) return null;
            root = Path.GetFullPath(scrolllerDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            rel = rel[GlassroadScrolllerPrefix.Length..];
            if (rel.Length == 0 || rel.EndsWith('/')
                || !IsRaceAtlasMediaExtension(Path.GetExtension(rel), out _)
                || rel.Split('/', '\\').Any(seg => seg.StartsWith('.'))
                || HoldsUserData(root)) return null;
        }
        if (rel.Length == 0 || rel.EndsWith('/')) rel += "index.html";
        if (rel.Contains('\0')) return null;
        var full = Path.GetFullPath(Path.Combine(root, rel));
        if (!Inside(full, root)) return null;
        if (!File.Exists(full))
        {
            if (art || asset || whisper || expo || tcFolder || glassroadFolder || glassroadScrolller || raceMod || !ContentLocator.IsIntakeWebAudio(rel) || ContentRoot?.Invoke() is not { Length: > 0 } content)
                return null;
            root = Path.GetFullPath(content).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (HoldsUserData(root)) return null;
            // ponytail: the page's first audio URL uses its own origin; resolve the pack mirror here
            // so the same cookie and range handling serve recorded clips, with install-dir priority.
            full = Path.GetFullPath(Path.Combine(root, rel));
            if (!Inside(full, root) || !File.Exists(full)) return null;
        }
        bool inside = LinksStayInside(full, root);
        if (!inside && !((asset || tcFolder || glassroadFolder) && LinkedMediaAllowed(full, root))) return null;
        if (glassroadFolder)
        {
            try
            {
                var realPath = RealPath(full);
                if (!File.Exists(realPath) || !IsGlassroadFolderMediaExtension(Path.GetExtension(realPath))) return null;
                if (inside)
                {
                    var realRoot = RealPath(root.TrimEnd(Path.DirectorySeparatorChar));
                    var relReal = Path.GetRelativePath(realRoot, realPath);
                    if (relReal.Split('/', '\\').Any(seg => seg.StartsWith('.'))) return null;
                }
            }
            catch { return null; }
        }
        // Brain-drain whisper clips pass this too; GameWindow.PbpWhispers leaves unchecked ones out of the offer.
        // An Arcademy preset sample (?ccp_preset=) is held to that preset's selection; WPF's ccp.assets serves the whole folder.
        var preset = string.IsNullOrEmpty(presetId) ? null : CoreSettings.Current.AssetPresets?.FirstOrDefault(p => p != null && p.Id == presetId);
        if (asset && !IntakeRun.IsAssetActive(IntakeRun.DisabledAssetSet(preset != null ? preset.DisabledAssetPaths : DisabledAssets()), root, full)) return null;
        return full;
    }

    /// <summary>The one dot-folder file served: DtRH's copy of an online entry, <c>.temp/ccp_temp_remote_*</c>
    /// (Core DtrhRemoteMedia; WPF's ccp.assets maps the whole folder). Pack decrypts there stay unserved.</summary>
    static bool IsRemoteCopy(string rel)
    {
        var seg = rel.Split('/', '\\');
        return seg.Length == 2 && seg[0] == ".temp" && DtrhRemoteMedia.IsCopyFile(seg[1]);
    }

    /// <summary>Query naming the asset preset whose selection serves a library file (GameWindow.ArcademyBridge).</summary>
    public const string PresetQuery = "ccp_preset";

    /// <summary>The user's unchecked assets (Settings DisabledAssetPaths), never served.</summary>
    public Func<IEnumerable<string>?> DisabledAssets { get; init; } = () => CoreSettings.Current.DisabledAssetPaths;

    int _userDataWarned;

    /// <summary>An assets root that is, or contains, the profile folder would expose settings and secrets.</summary>
    bool HoldsUserData(string root)
    {
        var data = Path.GetFullPath(CorePaths.UserData).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!data.StartsWith(root, StringComparison.Ordinal)) return false;
        if (Interlocked.Exchange(ref _userDataWarned, 1) == 0)
            Log.Warning("WebAssetServer: refusing to serve assets from {Root}: it holds the profile folder", root);
        return true;
    }

    static bool Inside(string full, string root) => full.StartsWith(root, StringComparison.Ordinal);

    /// <summary>The file, every link on the way resolved, must land inside the root (itself resolved).</summary>
    static bool LinksStayInside(string full, string root)
    {
        try { return Inside(RealPath(full), RealPath(root.TrimEnd(Path.DirectorySeparatorChar)) + Path.DirectorySeparatorChar); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _linkRefusals = new();

    /// <summary>ccp-bugs#1703: a library file reached through a link that leaves the player's media folder, as WPF's WebView2
    /// mapping follows (FypHostService.cs:96). Served only if its real file is media and not in the profile (its default
    /// library excepted). The place the player's own link names may be hidden (~/.media/gifs), but nothing past it may
    /// enter a dot-folder.</summary>
    bool LinkedMediaAllowed(string full, string root)
    {
        string? why;
        string real = full, chosen = full;
        var data = Path.GetFullPath(CorePaths.UserData).TrimEnd(Path.DirectorySeparatorChar);
        try { real = RealPath(full); chosen = FirstTargetOutside(full, root); data = RealPath(data); why = null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { why = "unresolvable link"; }
        data += Path.DirectorySeparatorChar;
        static bool Hidden(string path) => path.Split('/', '\\').Any(seg => seg.StartsWith('.'));
        var library = data + "assets" + Path.DirectorySeparatorChar;
        var past = real == chosen ? "" : Inside(real, chosen + Path.DirectorySeparatorChar) ? real[(chosen.Length + 1)..] : real;
        why ??= !File.Exists(real) ? "not a file"
            : !MediaTypeSniffer.MediaExtensions.Contains(Path.GetExtension(real)) ? "not media"
            : Inside(real, data) && !(Inside(real, library) && !Hidden(real[library.Length..])) ? "profile folder"
            : Hidden(past) ? "dot-folder" : null;
        if (why != null && _linkRefusals.TryAdd(why, 0))
            Log.Warning("WebAssetServer: refusing linked asset {Path}: {Why}", full, why);
        return why == null;
    }

    /// <summary>Where the first link on the way to <paramref name="full"/> that leaves <paramref name="root"/> really leads.
    /// That link sits in the player's own folder, so its target is the player's choice.</summary>
    static string FirstTargetOutside(string full, string root)
    {
        var realRoot = RealPath(root.TrimEnd(Path.DirectorySeparatorChar));
        var cur = realRoot;
        foreach (var seg in full[root.Length..].Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
        {
            cur = RealPath(Path.Combine(cur, seg));
            if (!Inside(cur, realRoot + Path.DirectorySeparatorChar)) return cur;
        }
        return cur;
    }

    /// <summary>The path with every link resolved as the OS does (no realpath in .NET): a link target is read raw and
    /// walked segment by segment, so a <c>..</c> after a folder link climbs from where that link really led.</summary>
    static string RealPath(string path, int depth = 0)
    {
        if (depth > 64) throw new IOException("link loop");
        var cur = Path.GetPathRoot(path) ?? "";
        foreach (var seg in path[cur.Length..].Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == ".") continue;
            if (seg == "..") { cur = Path.GetDirectoryName(cur) ?? cur; continue; }
            var next = Path.Combine(cur, seg);
            FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
            cur = info.LinkTarget is { } target ? RealPath(Path.Combine(cur, target), depth + 1) : next;
        }
        return cur;
    }

    public void Dispose()
    {
        try { _closing.Cancel(); } catch (ObjectDisposedException) { }
        _listener.Close();
        _relayListener.Close();
    }
}
