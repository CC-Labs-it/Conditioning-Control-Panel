using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services.Video.Browser;
namespace ConditioningControlPanel.Avalonia.Platform;
internal sealed class BrowserVideoSurface : IDisposable
{
    private static volatile object? _owner;
    internal static bool StoodDown;
    internal static int ProcessFailures;
    // WPF BrowserVideoEngine.cs:317-320,910-925: both video features share two primary failures.
    internal static void RecordProcessFailure() => StoodDown |= ++ProcessFailures >= 2;
    internal static bool SessionActive => _owner != null;
    internal static Func<BrowserVideoSurface?> Create = () => {
        try {
            var surface = new BrowserVideoSurface();
            if (surface.View.HasEngine) return surface;
            surface.Dispose();
        }
        catch { /* Adapter construction is an availability failure: keep the LibVLC path. */ }
        return null;
    };
    internal static void Seed() => BrowserVideoGate.EngineAccepts = (path, key) =>
        !StoodDown && WebHost.IsAvailable && !BrowserUnsafeVideoCache.Contains(path, key) && Map(path) != null;
    internal static string? Map(string path) {
        try {
            var server = WebAssetServer.Shared;
            var root = server.AssetsRoot?.Invoke();
            if (string.IsNullOrEmpty(root)) return null;
            var relative = Path.GetRelativePath(root, Path.GetFullPath(path));
            var assetPath = WebAssetServer.AssetPath(relative);
            if (server.ResolveFile(assetPath) == null) return null;
            return server.Url(assetPath);
        }
        catch { return null; }
    }
    internal static bool TryAcquire(object owner, string path)
    {
        if (StoodDown || _owner != null || !BrowserVideoGate.ShouldUseBrowser(path)) return false;
        _owner = owner; // All acquisition/release is on the UI thread, before creating any surface.
        return true;
    }
    internal static void Release(object owner) { if (ReferenceEquals(_owner, owner)) _owner = null; }
    // WPF BrowserVideoEngine.cs:333-354 and BrowserVideoSurface.cs:105-112: own profile, autoplay without a gesture,
    // no MPO plane over topmost overlays, no occlusion throttling under covering windows, browser chrome off.
    internal const string WindowsArguments = "--autoplay-policy=no-user-gesture-required "
        + "--disable-direct-composition-video-overlays --disable-features=CalculateNativeWinOcclusion "
        + "--disable-backgrounding-occluded-windows";
    internal WebHost View { get; } = new() {
        WindowsBrowserArguments = WindowsArguments,
        WindowsUserDataFolder = Path.Combine(CorePaths.UserData, "browser_data_avalonia_video"),
        ConfigureNative = SpiralWebView2Policy.Attach,
    };
    internal event Action<JsonElement>? Message;
    internal event Action<bool>? Failed;
    internal bool Playing { get; private set; }
    internal bool ProcessFailed { get; private set; }
    internal double Volume { get; private set; }
    private readonly Func<string, Task<string?>> _execute;
    private readonly string _id = Guid.NewGuid().ToString("N");
    private DispatcherTimer? _startup;
    private bool _closed, _loaded, _primary, _paused, _failed;
    private string _url = "";
    internal BrowserVideoSurface(Func<string, Task<string?>>? execute = null) {
        _execute = execute ?? View.InvokeScriptAsync;
        View.AllowNavigation = uri => uri.ToString() == "about:blank";
        View.NavigationCompleted += Navigated;
        View.WebMessage += Receive;
        View.BrowserProcessFailed += OnProcessFailed;
    }
    internal void Start(string url, bool primary, int masterVolume) {
        _url = url;
        _primary = primary;
        Volume = primary ? Math.Clamp(masterVolume / 100.0, 0, 1) : 0;
        _startup = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _startup.Tick += (_, _) => Fail();
        if (!_paused) _startup.Start();
        View.Navigate(new Uri("about:blank"));
    }
    private async void Navigated(Uri uri) {
        if (_closed || _loaded || uri.ToString() != "about:blank") return;
        _loaded = true;
        try {
            var result = await _execute(BuildScript(_url, Volume, _id, _primary, _paused));
            if (_closed) return;
            if (result != "true") { Fail(); return; }
        }
        catch { if (!_closed) Fail(); }
    }
    internal void Receive(string body) {
        if (_closed || _failed || !_loaded) return;
        try {
            using var json = JsonDocument.Parse(body);
            var message = json.RootElement;
            if (message.GetProperty("session").GetString() != _id) return;
            switch (message.GetProperty("type").GetString())
            {
                case "playing": Playing = true; _startup?.Stop(); break;
                case "error":
                    FailWithMessage(message.TryGetProperty("code", out var e) && e.TryGetInt32(out var code) && code is >= 1 and <= 4 or 100 or 101, message); return;
            }
            Message?.Invoke(message);
        }
        catch (JsonException) { }
        catch (InvalidOperationException) { }
        catch (System.Collections.Generic.KeyNotFoundException) { }
    }
    private void OnProcessFailed() { ProcessFailed = true; Fail(); }
    internal string SessionId => _id;
    internal bool StartupArmed => _startup?.IsEnabled == true;
    private void Fail(bool mediaFailure = false) => FailWithMessage(mediaFailure, null);
    private void FailWithMessage(bool mediaFailure, JsonElement? message) {
        if (_closed || _failed) return;
        _failed = true;
        _startup?.Stop();
        if (message is { } error) Message?.Invoke(error);
        Failed?.Invoke(mediaFailure);
    }
    // WPF BrowserVideoEngine.cs:960-971 and player.js doPause/doResume: a host pause before the first frame is
    // remembered for a page not yet loaded and stops the start deadline; resume gives a fresh one.
    internal void Pause()
    {
        _paused = true;
        _startup?.Stop();
        Control("window.ccpVideo?.pause();");
    }
    internal void Resume()
    {
        _paused = false;
        if (!Playing && !_closed && !_failed) _startup?.Start();
        Control("window.ccpVideo?.resume();");
    }
    internal void Seek(long milliseconds) => Control($"window.ccpVideo?.seek({Math.Max(0, milliseconds)});");
    // WPF BrowserVideoEngine.cs:652-669: mirrors always stay muted, including after volume changes.
    internal void SetVolume(int volume)
    {
        if (_closed) return;
        Volume = _primary ? Math.Clamp(volume / 100.0, 0, 1) : 0;
        Control($"window.ccpVideo?.volume({JsonSerializer.Serialize(Volume)});");
    }
    private async void Control(string script)
    {
        if (_closed) return;
        try { await _execute(script); }
        catch { /* A dead script channel must not prevent teardown. */ }
    }
    public void Dispose()
    {
        if (_closed) return;
        // WPF BubbleCountWindow.xaml.cs:1156-1158 and player.js teardown: drop src and load() so the decoder is freed now.
        Control("window.ccpVideo?.stop();");
        _closed = true;
        _startup?.Stop();
        _startup = null;
        View.NavigationCompleted -= Navigated;
        View.WebMessage -= Receive;
        View.BrowserProcessFailed -= OnProcessFailed;
        Message = null;
        Failed = null;
        View.Content = null;
    }
    internal static string BuildScript(string url, double volume, string id, bool primary, bool paused = false) =>
        "(function(c){" + """
        let stopped=false;
        const send=m=>{if(stopped) return; m.session=c.id; const s=JSON.stringify(m);
          if(typeof window.invokeCSharpAction==='function') window.invokeCSharpAction(s);
          else if(window.chrome?.webview) window.chrome.webview.postMessage(s);};
        document.body.style='margin:0;background:black;overflow:hidden';
        const v=document.createElement('video'); v.playsInline=true; v.preload='auto';
        v.style='width:100vw;height:100vh;object-fit:contain';
        v.muted=c.volume===0; v.volume=c.volume; document.body.replaceChildren(v);
        let started=false, hostPaused=!!c.paused, lastTime=0, lastAdvance=performance.now(), startAt=lastAdvance;
        // A host pause cancels a pending play() with AbortError; that is the host's choice, not a failure.
        const play=()=>{if(!hostPaused) v.play().catch(e=>{if(e?.name!=='AbortError') send({type:'error',code:v.error?.code||0});});};
        window.ccpVideo={
          pause:()=>{hostPaused=true; v.pause();},
          // WPF player.js:244-256: silence first, so the pause and error churn of the unload reaches no host.
          stop:()=>{stopped=hostPaused=true; clearInterval(watchdog); v.pause(); v.removeAttribute('src'); v.load();},
          resume:()=>{hostPaused=false; lastAdvance=startAt=performance.now(); play();},
          seek:ms=>{v.currentTime=Math.max(0,ms)/1000;},
          volume:value=>{v.volume=c.primary?Math.max(0,Math.min(1,value)):0; v.muted=v.volume===0;}
        };
        const meta=()=>send({type:'meta',durationMs:Number.isFinite(v.duration)?v.duration*1000:0});
        v.onloadedmetadata=meta; v.ondurationchange=meta;
        v.onplaying=()=>{started=true; lastAdvance=performance.now(); send({type:'playing'});};
        // WPF player.js:445: played ranges exclude seeks and pauses from watch credit.
        v.ontimeupdate=()=>{
          let played=0;
          for(let i=0;i<v.played.length;i++) played+=v.played.end(i)-v.played.start(i);
          send({type:'time',ms:Math.round((v.currentTime||0)*1000),playedMs:Math.round(played*1000),paused:v.paused});
        };
        v.onended=()=>send({type:'ended'});
        v.onerror=()=>send({type:'error',code:v.error?.code||0});
        // WPF player.js:486-493: the start and stall clocks are suspended while the host holds a pause.
        const watchdog=setInterval(()=>{
          if(hostPaused||v.ended) return;
          if(!started){if(performance.now()-startAt>=10000){clearInterval(watchdog); send({type:'error',code:101});} return;}
          if(v.paused) return;
          if(v.currentTime!==lastTime){lastTime=v.currentTime; lastAdvance=performance.now();}
          else if(performance.now()-lastAdvance>=10000){clearInterval(watchdog); send({type:'error',code:100});}
        },1000);
        window.addEventListener('pointerdown',()=>send({type:'click'}),true);
        window.addEventListener('contextmenu',e=>e.preventDefault());
        window.addEventListener('keydown',e=>{e.preventDefault(); if(!e.repeat)
          send({type:'key',key:e.key,alt:e.altKey});},true);
        v.src=c.url; play(); return true;
        """ + "})(" + JsonSerializer.Serialize(new { url, volume, id, primary, paused }) + ");";
}
