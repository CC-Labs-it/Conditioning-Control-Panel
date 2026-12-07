using System;
using System.Collections.Generic;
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
    private bool _closed, _loaded, _ready, _primary, _paused, _failed;
    private readonly List<string> _queued = new();
    private string _url = "";
    private double _rate = 1.0;
    private int _fadeMs;
    private string? _sinkLabel;
    internal BrowserVideoSurface(Func<string, Task<string?>>? execute = null) {
        _execute = execute ?? View.InvokeScriptAsync;
        View.AllowNavigation = IsPage;
        View.HandleVideoPermissions = true;
        View.NavigationCompleted += Navigated;
        View.WebMessage += Receive;
        View.BrowserProcessFailed += OnProcessFailed;
    }
    internal void Start(string url, bool primary, int masterVolume, double playbackRate = 1.0, int fadeInMs = 0) {
        _url = url;
        _primary = primary;
        _rate = playbackRate;
        _fadeMs = fadeInMs;
        _sinkLabel = BrowserSinkLabel.Resolve();
        Volume = primary ? Math.Clamp(masterVolume / 100.0, 0, 1) : 0;
        _startup = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _startup.Tick += (_, _) => Fail();
        if (!_paused) _startup.Start();
        View.Navigate(Page);
    }
    // WPF BrowserVideoSurface.cs:223-228 grants the sink-label mic probe to the player's own origin; about:blank has
    // an opaque one, so the page lives on the asset server, which WebAssetServer.AllowsSharedMicrophone already covers.
    internal static Uri Page => new(WebAssetServer.Shared.Url("player/surface.html"));
    private static bool IsPage(Uri uri) => uri.GetLeftPart(UriPartial.Path) == Page.GetLeftPart(UriPartial.Path);
    private async void Navigated(Uri uri) {
        if (_closed || _loaded || !IsPage(uri)) return;
        _loaded = true;
        try {
            var result = await _execute(BuildScript(_url, Volume, _id, _primary, _paused, _rate, _fadeMs, _sinkLabel));
            if (_closed) return;
            if (result != "true") { Fail(); return; }
            _ready = true;
            foreach (var script in _queued) Control(script);
            _queued.Clear();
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
    // WPF BrowserVideoWindow.Post: a target spawned during a cold start is queued until the page script runs.
    internal void Attention(string call, object payload)
    {
        var script = $"window.ccpVideo?.{call}?.({JsonSerializer.Serialize(payload)});";
        if (_ready) Control(script); else if (!_closed) _queued.Add(script);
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
        Pause();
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
    internal static string BuildScript(string url, double volume, string id, bool primary, bool paused = false, double rate = 1.0, int fadeMs = 0, string? sinkLabel = null) =>
        "(function(c){" + """
        const send=m=>{m.session=c.id; const s=JSON.stringify(m);
          if(typeof window.invokeCSharpAction==='function') window.invokeCSharpAction(s);
          else if(window.chrome?.webview) window.chrome.webview.postMessage(s);};
        document.body.style='margin:0;background:black;overflow:hidden';
        const v=document.createElement('video'); v.playsInline=true; v.preload='auto';
        v.style='width:100vw;height:100vh;object-fit:contain';
        v.muted=c.volume===0; v.volume=c.volume;
        const stage=document.createElement('div'); stage.id='stage'; stage.append(v); document.body.replaceChildren(stage);
        // WPF player.js:419,954-976: gentle visuals set rate before v.src and fade #stage in from black on first frame.
        const rate=Number.isFinite(c.rate)&&c.rate>0&&c.rate<1?c.rate:1;
        v.defaultPlaybackRate=rate; v.playbackRate=rate;
        const fadeMs=Number.isFinite(c.fadeMs)&&c.fadeMs>0?c.fadeMs:0;
        stage.style.transition=''; stage.style.opacity=fadeMs>0?'0':'';
        let faded=false;
        const reveal=()=>{if(faded||fadeMs<=0) return; faded=true; stage.style.transition='opacity '+fadeMs+'ms linear'; stage.style.opacity='1';};
        if(fadeMs>0) setTimeout(reveal,3000);
        // WPF player.js:279-361: route asynchronously and leave playback on the default on failure.
        const wanted=(c.sinkLabel||'').trim();
        const reportSink=(ok,detail)=>send({type:'sink',ok,label:wanted,detail:detail||''});
        if(wanted){
          const md=navigator.mediaDevices;
          if(!md||typeof md.enumerateDevices!=='function'||typeof v.setSinkId!=='function') reportSink(false,'setSinkId unsupported');
          else Promise.resolve().then(()=>md.enumerateDevices()).then(devices=>{
            if(devices.some(d=>d.kind==='audiooutput'&&d.label)) return devices;
            return md.getUserMedia({audio:true}).then(stream=>{
              stream.getTracks().forEach(t=>{try{t.stop();}catch(e){}});
              return md.enumerateDevices();
            });
          }).then(devices=>{
            const norm=s=>(s||'').trim().toLowerCase(), w=norm(wanted);
            const outs=devices.filter(d=>d.kind==='audiooutput'&&d.deviceId&&d.deviceId!=='default'&&d.deviceId!=='communications');
            let hit=outs.find(d=>norm(d.label)===w);
            const open=w.indexOf('('), close=w.lastIndexOf(')');
            const driver=open>=0&&close>open?w.substring(open+1,close).trim():w;
            if(!hit) hit=outs.find(d=>{const l=norm(d.label); return !!l&&(l.startsWith(driver)||driver.startsWith(l)||l.includes(driver)||w.includes(l));});
            if(!hit){reportSink(false,'no audiooutput label matched'); return;}
            return v.setSinkId(hit.deviceId).then(()=>reportSink(true,hit.label));
          }).catch(e=>reportSink(false,(e&&(e.name||e.message))||'error'));
        }
        let started=false, hostPaused=!!c.paused, lastTime=0, lastAdvance=performance.now(), startAt=lastAdvance;
        // A host pause cancels a pending play() with AbortError; that is the host's choice, not a failure.
        const play=()=>{if(!hostPaused) v.play().catch(e=>{if(e?.name!=='AbortError') send({type:'error',code:v.error?.code||0});});};
        window.ccpVideo={
          pause:()=>{hostPaused=true; v.pause();},
          resume:()=>{hostPaused=false; lastAdvance=startAt=performance.now(); play();},
          seek:ms=>{v.currentTime=Math.max(0,ms)/1000;},
          volume:value=>{v.volume=c.primary?Math.max(0,Math.min(1,value)):0; v.muted=v.volume===0;}
        };
        const meta=()=>send({type:'meta',durationMs:Number.isFinite(v.duration)?v.duration*1000:0,width:v.videoWidth,height:v.videoHeight});
        v.onloadedmetadata=meta; v.ondurationchange=meta;
        v.onplaying=()=>{started=true; lastAdvance=performance.now(); reveal(); send({type:'playing'});};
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
        window.addEventListener('pointerdown',e=>{if(e?.target?.closest?.('.attn')) return; send({type:'click'});},true); // a press on an attention target is that target's alone (WPF player.js:1034-1041)
        window.addEventListener('contextmenu',e=>e.preventDefault());
        window.addEventListener('keydown',e=>{e.preventDefault(); if(!e.repeat)
          send({type:'key',key:e.key,alt:e.altKey});},true);
        // WPF player.js:719-907 and player.css:70-144: attention targets. The host decides text, style, lifetime
        // and scoring; the page paints and bounces them, reports a click once and waits for attentionHide.
        const css=document.createElement('style'); css.textContent='#stage{position:fixed;inset:0;background:#000;overflow:hidden}'
          +'#attn{position:fixed;inset:0;overflow:hidden;pointer-events:none}'
          +'.attn{position:absolute;left:0;top:0;min-width:150px;min-height:60px;display:flex;align-items:center;justify-content:center;pointer-events:auto;cursor:pointer;will-change:transform,opacity;transition:opacity .3s linear}'
          +'.attn.attn-hit,body.attn-paused .attn,.attn.gone{pointer-events:none}.attn.gone{opacity:0}'
          +'.attn-box{padding:10px 20px;border-radius:20px;border:0 solid transparent;box-shadow:0 5px 15px rgba(0,0,0,.6)}'
          +'.attn-floating .attn-box{padding:0;border-radius:0;border-width:0;background:none;box-shadow:none}'
          +'.attn-text span{display:block;white-space:pre-line;text-align:center;font-weight:700;line-height:.95;paint-order:stroke fill;-webkit-text-stroke:7.5px #000}';
        const layer=document.createElement('div'); layer.id='attn'; document.body.append(css,layer);
        const attn=new Map(); let raf=0, lastTs=0, lastReport=0, attnPaused=false;
        const pump=()=>{if(!raf&&!attnPaused&&attn.size) raf=window.requestAnimationFrame(frame);};
        const place=t=>{t.el.style.transform='translate3d('+t.x+'px,'+t.y+'px,0)';};
        function frame(ts){
          raf=0;
          if(attnPaused||!attn.size){lastTs=0; return;}
          // A dropped frame nudges a target, never teleports it.
          const dt=lastTs?Math.min(0.25,Math.max(0,(ts-lastTs)/1000)):1/60; lastTs=ts;
          const report=ts-lastReport>=100; if(report) lastReport=ts;
          const vw=window.innerWidth||1, vh=window.innerHeight||1;
          attn.forEach(t=>{
            t.x+=t.vx*dt; t.y+=t.vy*dt;
            if(t.x<t.minX){t.x=t.minX; t.vx=Math.abs(t.vx);}
            if(t.x+t.w>t.maxX){t.x=t.maxX-t.w; t.vx=-Math.abs(t.vx);}
            if(t.y<t.minY){t.y=t.minY; t.vy=Math.abs(t.vy);}
            if(t.y+t.h>t.maxY){t.y=t.maxY-t.h; t.vy=-Math.abs(t.vy);}
            place(t);
            // Gaze hit-testing is host-side; moves are only posted when the host asked for them.
            if(report&&t.report&&!t.hit) send({type:'attentionMove',id:t.id,xPct:t.x/vw,yPct:t.y/vh,wPct:t.w/vw,hPct:t.h/vh});
          });
          pump();
        }
        const hide=d=>{
          const t=attn.get(d&&d.id!=null?String(d.id):''); if(!t) return;
          attn.delete(t.id); if(!attn.size) lastTs=0;
          if(d.fade){t.el.classList.add('gone'); setTimeout(()=>t.el.remove(),400);} else t.el.remove();
        };
        const show=d=>{
          const id=d&&d.id!=null?String(d.id):''; if(!id) return;
          hide({id}); // a repeated id replaces, never stacks
          const el=document.createElement('div'); el.className='attn'+(d.floating?' attn-floating':''); el.dataset.id=id;
          const box=document.createElement('div'); box.className='attn-box';
          if(!d.floating){
            box.style.background='linear-gradient(180deg,'+(d.color1||'#FF1493')+','+(d.color2||'#FF69B4')+')';
            if(d.showBorder){box.style.borderWidth='3px'; box.style.borderColor=d.borderColor||'#FF1493';}
          }
          const text=document.createElement('div'); text.className='attn-text';
          text.style.fontSize=(Number(d.size)>0?Number(d.size):40)+'px';
          text.style.fontFamily='"'+String(d.font||'Segoe UI')+'","Segoe UI",Arial,sans-serif';
          const fill=document.createElement('span');
          fill.textContent=typeof d.text==='string'?d.text:''; // never innerHTML: the trigger is user data
          fill.style.color=d.textColor||'#FF1493';
          text.append(fill); box.append(text); el.append(box); layer.append(el);
          // Only the page knows the measured size, so it resolves the host's 0..1 spawn position.
          const r=el.getBoundingClientRect(), w=r.width||150, h=r.height||60;
          const vw=window.innerWidth||w, vh=window.innerHeight||h;
          const minX=Math.min(150,vw*0.08), minY=Math.min(100,vh*0.08);
          const maxX=Math.max(minX+w,vw-minX), maxY=Math.max(minY+h,vh-minY);
          const unit=p=>Number.isFinite(p)?Math.min(1,Math.max(0,p)):Math.random();
          const t={id,el,w,h,minX,minY,maxX,maxY,
            x:minX+unit(d.xPct)*Math.max(0,maxX-w-minX), y:minY+unit(d.yPct)*Math.max(0,maxY-h-minY),
            vx:Number.isFinite(d.vx)?d.vx:130, vy:Number.isFinite(d.vy)?d.vy:130, report:!!d.reportMotion, hit:false};
          place(t); attn.set(id,t); pump();
        };
        // WPF player.js:883-893 (#735): targets freeze with the host pause, even before playback starts.
        const freeze=p=>{
          attnPaused=p; document.body.classList.toggle('attn-paused',p);
          if(p){if(raf){window.cancelAnimationFrame(raf); raf=0;} lastTs=0;} else pump();
        };
        const {pause,resume}=window.ccpVideo;
        Object.assign(window.ccpVideo,{attentionShow:show,attentionHide:hide,
          pause:()=>{freeze(true); pause();}, resume:()=>{freeze(false); resume();}});
        if(hostPaused) freeze(true);
        // WPF player.js:1034-1041: a press on a target is that target's alone; a hit reports once.
        window.addEventListener('pointerdown',e=>{
          const t=attn.get(e.target?.closest?.('.attn')?.dataset.id); if(!t) return;
          e.preventDefault(); e.stopPropagation();
          if(t.hit) return;
          t.hit=true; t.el.classList.add('attn-hit'); send({type:'attentionClick',id:t.id});
        },true);
        v.src=c.url; play(); return true;
        """ + "})(" + JsonSerializer.Serialize(new { url, volume, id, primary, paused, rate, fadeMs, sinkLabel = BrowserSinkLabel.ForWindow(primary, sinkLabel) }) + ");";
}
