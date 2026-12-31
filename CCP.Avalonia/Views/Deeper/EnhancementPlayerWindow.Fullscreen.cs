// WPF EnhancementPlayerWindow.xaml.cs:1530-1744, 2020-2558, 1333, 1852, 2167-2182, 2659.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Services;
namespace ConditioningControlPanel.Avalonia.Views.Deeper;
public partial class EnhancementPlayerWindow {
    // No "on" message: entry needs the engine's native signal (WebHost.NativeFullscreenEntered), so a
    // page script cannot take the screen Topmost or clone the displays without a user gesture.
    internal const string BrowserFullscreenOffMessage = "ccp_fullscreen_off", BrowserExitFullscreenMessage = "ccp_exit_fullscreen";
    // WPF player:1530-1702, 2782-2999. Capture relays beat page shortcuts; editable inputs keep their keys.
    // Bound once per WebHost, before navigation. Never evaluate this script in a loaded document.
    internal string VideoKeyPrefix { get; } = Guid.NewGuid().ToString("N") + ":";
    internal const string BrowserFullscreenScript = @"(function(secret) {
    'use strict';
    if(window!==window.top)return;
    // Capture the engine itself. Avalonia's WebKit invokeCSharpAction wrapper looks up
    // window.webkit.messageHandlers.<name>.postMessage again on each call.
    var carrier=window.chrome&&window.chrome.webview;
    if(!carrier&&window.webkit&&window.webkit.messageHandlers){
        var source=typeof window.invokeCSharpAction==='function'?Function.prototype.toString.call(window.invokeCSharpAction):'';
        var handler=/messageHandlers\.([a-zA-Z0-9_$]+)\.postMessage/.exec(source);
        carrier=window.webkit.messageHandlers[handler?handler[1]:'invokeCSharpAction'];
    }
    var send=carrier&&carrier.postMessage&&carrier.postMessage.bind(carrier);
    function relay(m){if(send)send(secret+m);}
    var readKey=Function.call.bind(Object.getOwnPropertyDescriptor(KeyboardEvent.prototype,'key').get);
    var readCode=Function.call.bind(Object.getOwnPropertyDescriptor(KeyboardEvent.prototype,'code').get);
    if(window.__ccpFsBound)return; window.__ccpFsBound=true;
    function post(m){var w=window.chrome&&window.chrome.webview;if(w&&w.postMessage)w.postMessage(m);else if(window.invokeCSharpAction)window.invokeCSharpAction(m);}
    function fs(){return document.fullscreenElement||document.webkitFullscreenElement;}
    function any(){return fs()||window._ccpForcedFs;}
    function enter(){var v=null,area=0;document.querySelectorAll('video').forEach(function(x){var r=x.getBoundingClientRect(),a=r.width*r.height;if(a>area){v=x;area=a;}});if(!v)return false;try{var p=v.requestFullscreen?v.requestFullscreen():v.webkitRequestFullscreen();if(p&&p.catch)p.catch(function(){});}catch(_){}return true;}
    function page(){var d=document.documentElement;try{var p=d.requestFullscreen?d.requestFullscreen():d.webkitRequestFullscreen();if(p&&p.catch)p.catch(function(){});return true;}catch(_){return false;}}
    function exit(n){if(!fs()||!n)return;try{var p=document.exitFullscreen?document.exitFullscreen():document.webkitExitFullscreen();if(p&&p.then)p.then(function(){exit(n-1);},function(){setTimeout(function(){exit(n-1);},30);});else setTimeout(function(){exit(n-1);},30);}catch(_){setTimeout(function(){exit(n-1);},30);}}
    function dbl(e){if(any()){e.preventDefault();e.stopImmediatePropagation();exit(5);post('ccp_exit_fullscreen');}else if(enter()){e.preventDefault();e.stopImmediatePropagation();}}
    document.addEventListener('dblclick',dbl,true);document.addEventListener('dblclick',dbl,false);window.addEventListener('dblclick',dbl,true);
    function bind(){document.querySelectorAll('video').forEach(function(v){if(v._ccpBound)return;v._ccpBound=true;v.addEventListener('dblclick',dbl,true);v.addEventListener('dblclick',dbl,false);});}
    document.addEventListener('DOMContentLoaded',bind,{once:true});setInterval(function(){if(any())bind();},1000);
    var last=!!fs();function change(){var f=!!fs();if(f!==last){last=f;if(!f)post('ccp_fullscreen_off');}if(!f&&window._ccpForcedFs)post('ccp_exit_fullscreen');}
    document.addEventListener('fullscreenchange',change);document.addEventListener('webkitfullscreenchange',change);
    function key(e){return readCode(e)==='Space'||readKey(e)===' '?'Space':({__proto__:null,ArrowLeft:'Left',ArrowRight:'Right',ArrowUp:'Up',ArrowDown:'Down',Escape:'Escape',F11:'F11',m:'M',M:'M',f:'F',F:'F'})[readKey(e)];}
    window.addEventListener('keydown',function(e){if(!e.isTrusted)return;var k=key(e);if(e.target&&(e.target.isContentEditable||/^(INPUT|TEXTAREA)$/.test(e.target.tagName))){if((k==='Escape'||k==='F11')&&any())post('ccp_exit_fullscreen');return;}if(!k)return;
        if(k==='F'&&!e.repeat&&!any()&&(enter()||page())){e.preventDefault();return;}
        if(!send)return;relay('ccp_key:'+k+':'+(e.shiftKey?1:0)+':'+(e.repeat?1:0));if(k!=='Escape'&&document.querySelector('video')){e.preventDefault();e.stopImmediatePropagation();}},true);
    window.addEventListener('keyup',function(e){if(e.isTrusted&&key(e)==='Escape')relay('ccp_keyup:Escape');},true);
    window.addEventListener('wheel',function(e){if(!e.ctrlKey)return;e.preventDefault();if(e.deltaY<0)post('ccp_zoom_in');else if(e.deltaY>0)post('ccp_zoom_out');},{capture:true,passive:false});
    window.addEventListener('mousemove',function(){if(window._ccpForcedFs)post('ccp_pointer');},true);
})('__CCP_KEY_PREFIX__');";
    private static readonly HashSet<EnhancementPlayerWindow> FullscreenPlayers = new();
    private Window? _videoFullscreenWindow;
    private DisplayMirror? _videoMirror;
    private bool _videoTransition, _videoClosing, _videoExitPending, _videoHostClosed;
    internal Func<IDisposable?>? VideoMoveOverride;
    internal Action<Window> CloseVideoHost = w => w.Close();
    internal Window? VideoFullscreenWindow => _videoFullscreenWindow;
    private void OnVideoNavigationCompleted(Uri uri) {
        if (_videoClosing) return;
        if (_videoFullscreenWindow != null) { _ = _videoBrowser.InvokeScriptAsync("window._ccpForcedFs = true;"); ArmCursor(); }
    }
    private void OnVideoWebMessage(string message) {
        if (_videoClosing) return;
        message = message.Trim().Trim('"');
        bool trustedKey = message.StartsWith(VideoKeyPrefix, StringComparison.Ordinal);
        if (trustedKey) message = message[VideoKeyPrefix.Length..];
        if (trustedKey && message.StartsWith("ccp_key:", StringComparison.Ordinal)) {
            var p = message.Split(':');
            // A relayed F may leave fullscreen, never enter it: the page's F enters through requestFullscreen, on its
            // largest video or, with none (WPF xaml.cs:1663, 2903-2908 then takes the forced fullscreen), on the page
            // itself, so the engine's native signal still carries the user's gesture into EnterVideoFullscreen.
            if (p.Length == 4 && Enum.TryParse<Key>(p[1], out var key) && (key != Key.F || _videoFullscreenWindow != null)) PlayerKey(key, p[2] == "1", p[3] == "1");
        }
        if (trustedKey && message == "ccp_keyup:Escape") EscapeUp();
        if (message == "ccp_pointer") ArmCursor();
        switch (message) {
            case "ccp_zoom_in": AdjustVideoZoom(0.10); break;
            case "ccp_zoom_out": AdjustVideoZoom(-0.10); break;
            case BrowserFullscreenOffMessage:
                if (!_videoTransition) ExitVideoFullscreen();
                break;
            case BrowserExitFullscreenMessage: ExitVideoFullscreen(); break;
        }
    }
    private void EnterVideoFullscreen() {
        if (_videoClosing || _videoTransition || _videoFullscreenWindow != null) return;
        _videoTransition = true;
        try {
            if (CoreSettings.Current.DualMonitorEnabled && ScreenList.Enumerate(this).Count > 1) {
                var mirror = ScreenMirrorHead.For(this);
                if (mirror?.EnableMirror() == true) _videoMirror = mirror;
            }
            var target = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            var screen = target?.Bounds ?? default;
            var host = new Window {
                WindowDecorations = WindowDecorations.None, CanResize = false, ShowInTaskbar = false,
                Topmost = true, Background = Brushes.Black, WindowStartupLocation = WindowStartupLocation.Manual,
                Position = new global::Avalonia.PixelPoint(screen.X + 100, screen.Y + 100), Width = 400, Height = 300,
            };
            if (OperatingSystem.IsWindows()) PlaceVideoHost(host, target);
            _videoFullscreenWindow = host; _videoHostClosed = false;
            FullscreenPlayers.Add(this);
            host.Closing += OnVideoHostClosing; host.Closed += (_, _) => { _videoHostClosed = true; if (!_videoTransition) ExitVideoFullscreen(false); };
            host.Deactivated += OnVideoHostDeactivated; host.Activated += OnVideoHostActivated;
            host.AddHandler(KeyUpEvent, OnPlayerKeyUp, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
            host.PointerMoved += OnVideoPointerMoved; host.AddHandler(KeyDownEvent, OnVideoHostKeyDown, global::Avalonia.Interactivity.RoutingStrategies.Bubble);
            using var moving = VideoMoveOverride?.Invoke() ?? _videoBrowser.BeginReparenting();
            ((Grid)_videoPane.Child!).Children.Remove(_videoBrowser); host.Content = _videoBrowser;
            host.Show(); host.WindowState = WindowState.FullScreen;
            if (OperatingSystem.IsWindows()) SettleVideoHost(host);
            _ = _videoBrowser.InvokeScriptAsync("window._ccpForcedFs = true;");
            ArmCursor(); ReassertEffects();
        } catch (Exception ex) { Serilog.Log.Warning(ex, "Deeper fullscreen entry failed"); _videoExitPending = true; }
        finally {
            _videoTransition = false;
            if (_videoExitPending) { _videoExitPending = false; ExitVideoFullscreen(); }
        }
    }
    // #1954. Window coordinates are physical pixels, but Avalonia measures the client in DIPs.
    internal static void PlaceVideoHost(Window host, Screen? target) {
        if (target == null || target.Bounds.Width <= 0 || target.Bounds.Height <= 0 || !(target.Scaling > 0)) return;
        host.Position = target.Bounds.Position;
        host.Width = target.Bounds.Width / target.Scaling;
        host.Height = target.Bounds.Height / target.Scaling;
    }

    private void SettleVideoHost(Window host) {
        // Mirroring can replace both displays with a single display at a different resolution.
        // Look up the player's current monitor again after Windows finishes changing topology.
        void Fit() {
            if (_videoClosing || !ReferenceEquals(_videoFullscreenWindow, host) || !host.IsVisible
                || !ReferenceEquals(host.Content, _videoBrowser) || Services.UI.DisplayChangeCoordinator.SpawnsSuppressed) return;
            var target = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (target == null || target.Bounds.Width <= 0 || target.Bounds.Height <= 0) return;
            Win32Overlay.FitVideoScreen(host, target.Bounds, target.Scaling);
            _videoBrowser.ResyncAfterFullscreenMove();
        }
        Fit();
        Dispatcher.UIThread.Post(Fit, DispatcherPriority.Loaded);
        DispatcherTimer.RunOnce(Fit, TimeSpan.FromMilliseconds(150));
        // The display change suppresses native placement for 900 ms.
        DispatcherTimer.RunOnce(Fit, TimeSpan.FromMilliseconds(1050));
    }

    // WPF player:2143-2157, 2782-2999: the host, page and player share transport and the 3 s escape hatch.
    internal Func<DateTimeOffset> InputNow = () => DateTimeOffset.UtcNow;
    private DateTimeOffset? _escapeStart, _cursorDue;
    private DateTimeOffset _lastEscape;
    private bool _escapeConsumed;
    private double? _volumeBeforeMute;
    private bool _muteChanging;
    private readonly HashSet<Key> _pressed = new();
    private bool StrictInput => CoreSettings.Current.StrictLockEnabled || LockdownService.Current?.IsActive == true;
    private void OnVideoHostKeyDown(object? sender, KeyEventArgs e) {
        // WPF binds F11 on the fullscreen host's bubbling KeyDown.
        if (sender == this && (e.Key == Key.F11 || e.Source is TextBox || FocusManager?.GetFocusedElement() is TextBox))
            return;
        e.Handled = PlayerKey(e.Key, e.KeyModifiers.HasFlag(KeyModifiers.Shift), !_pressed.Add(e.Key));
    }
    private void OnPlayerKeyUp(object? sender, KeyEventArgs e) { if ((sender as Window)?.FocusManager?.GetFocusedElement() is TextBox) return; _pressed.Remove(e.Key); if (e.Key == Key.Escape) { EscapeUp(); e.Handled = true; } }
    // WPF EnhancementPlayerWindow.xaml.cs:2976-2980: paused audio and a running engine remain active sessions; a clip
    // that played to its end (WPF HandlePlayerEnded:1223, WaveOut stopped) does not, so an Esc tap closes the idle player.
    private bool IsSessionActive => _videoNavigated || _isPlaying || (_localAudio != null && !_audioEndedIdle) || _deeperHost?.IsRunning == true;
    private void EscapeUp() {
        CancelEscHold(); _pressed.Remove(Key.Escape);
        if (!_escapeConsumed && !StrictInput && !IsSessionActive) Close();
        _escapeConsumed = false;
    }
    /// <summary>Row B234: the page's seek by <paramref name="delta"/> seconds. The number is written with the invariant
    /// culture: a Nordic, Baltic, Persian, Arabic or Hebrew format writes the minus as a sign JavaScript rejects, and
    /// the Left arrow then did nothing.</summary>
    internal static string SeekScript(int delta) =>
        DeeperPreview.Invoke("l.currentTime=Math.max(0,Math.min(isFinite(l.duration)&&l.duration>0?l.duration:Infinity,l.currentTime+("
            + delta.ToString(System.Globalization.CultureInfo.InvariantCulture) + "));");

    internal bool PlayerKey(Key key, bool shift = false, bool repeat = false) {
        switch (key) {
            case Key.Escape:
                _lastEscape = InputNow();
                if (!repeat && _changePopup.IsOpen) { _changePopup.IsOpen = false; _escapeConsumed = true; return true; }
                if (!repeat) { _escapeConsumed = _videoFullscreenWindow != null; ExitVideoFullscreen();
                    if (!StrictInput && IsSessionActive) { _escapeStart = InputNow(); ShowHoldEscHint(0); StartEscHoldBeat(); } }
                return true;
            case Key.F11: ExitVideoFullscreen(); return true;
            case Key.F: if (!repeat) { if (_videoFullscreenWindow != null) ExitVideoFullscreen(); else if (_isVideoMode && _videoNavigated) EnterVideoFullscreen(); } return true;
            case Key.Space: if (!repeat) { OfferWebcamBeforePlay(); BtnPlayPause_Click(); } return true;
            case Key.Left: case Key.Right:
                if (!_isVideoMode) { _currentSec = Math.Clamp(_currentSec + (key == Key.Left ? -1 : 1) * (shift ? 30 : 5), 0, Math.Max(0, _durationSec)); if (_localAudio != null) { _audioHeldAtEnd = false; _localAudio.PositionSeconds = _currentSec; TickDeeper(); } UpdatePlayhead(Fraction()); return true; }
                _ = _videoBrowser.InvokeScriptAsync(SeekScript((key == Key.Left ? -1 : 1) * (shift ? 30 : 5))); return true;
            // WPF player:2811-2889: in both modes the keys move the slider, and the slider drives the
            // page's <video>.volume (SliderVolume_PropertyChanged), so the two never disagree.
            case Key.Up: case Key.Down:
                _volumeBeforeMute = null; _sliderVolume.Value = Math.Clamp(_sliderVolume.Value + (key == Key.Up ? 5 : -5), 0, 100); return true;
            case Key.M:
                if (!repeat) ToggleMute(); return true;
            default: return false;
        }
    }
    // WPF player:2871-2889. A muted 0 is never persisted (SliderVolume_PropertyChanged).
    private void ToggleMute() {
        try {
            _muteChanging = true;
            if (_volumeBeforeMute is double restore) { _volumeBeforeMute = null; _sliderVolume.Value = restore; }
            else { _volumeBeforeMute = _sliderVolume.Value; _sliderVolume.Value = 0; }
        }
        finally { _muteChanging = false; }
    }
    private void ArmCursor() { _cursorDue = InputNow().AddSeconds(2); if (_videoFullscreenWindow != null) _videoFullscreenWindow.Cursor = null; _ = _videoBrowser.InvokeScriptAsync("document.documentElement.style.cursor='';"); }
    private void OnVideoPointerMoved(object? sender, PointerEventArgs e) => ArmCursor();
    private void CancelEscHold() { _escapeStart = null; _escHoldBeat?.Stop(); if (this.FindControl<StackPanel>("HoldEscHint") is { } hint) hint.IsVisible = false; }
    // WPF xaml.cs:2944: the hold runs on its own 50 ms timer while Esc is down, so the bar fills smoothly and the stop
    // lands within 50 ms of the 3 s mark (the player's 100 ms tick still reads it too). On the window's shared beat.
    internal const int EscHoldStepMs = 50;
    private Helpers.BeatLoop? _escHoldBeat;
    internal Helpers.BeatLoop? EscHoldBeat => _escHoldBeat;
    private void StartEscHoldBeat() =>
        (_escHoldBeat ??= new Helpers.BeatLoop(this, _ => TickEscHold(), TimeSpan.FromMilliseconds(EscHoldStepMs), pauseWhenInactive: false)).Start();
    private void ShowHoldEscHint(double fraction) {
        if (this.FindControl<StackPanel>("HoldEscHint") is { } hint && this.FindControl<ProgressBar>("HoldEscProgress") is { } progress) { progress.Value = Math.Clamp(fraction, 0, 1); hint.IsVisible = true; }
    }
    private void TickEscHold() {
        if (_escapeStart == null) { _escHoldBeat?.Stop(); return; }
        var now = InputNow();
        if (StrictInput || (now - _lastEscape).TotalSeconds > 1.5) { CancelEscHold(); return; }
        if (_escapeStart is { } held) ShowHoldEscHint((now - held).TotalSeconds / 3);
        if (_escapeStart is { } start && (now - start).TotalSeconds >= 3) {
            CancelEscHold(); _escapeConsumed = true; ExitVideoFullscreen(); BtnStop_Click();
            _txtStatus.Text = ConditioningControlPanel.Localization.Loc.Get("deeper_player_status_escape_stopped");
        }
    }
    internal void TickPlayerInput() {
        var now = InputNow();
        TickEscHold();
        if (_videoFullscreenWindow != null) { ReassertEffects(); if (_cursorDue <= now) {
            _cursorDue = null; _videoFullscreenWindow.Cursor = new Cursor(StandardCursorType.None);
            _ = _videoBrowser.InvokeScriptAsync("document.documentElement.style.cursor='none';"); } }
    }
    // WPF player:2186,2259,2386,2492; OverlayService:124-163, 3250-3381. Reassert on entry, focus, ticks and exit, without activation.
    internal Func<IEnumerable<Window>> EffectWindows = Overlays.SharedOverlayHost.DefaultEffectWindows;
    internal Action<Window> RaiseEffect = w => X11Overlay.Raise(w);
    private void ReassertEffects() => Overlays.SharedOverlayHost.ReassertEffects(EffectWindows, RaiseEffect);
    private void OnVideoHostDeactivated(object? sender, EventArgs e) { _pressed.Clear(); ((Window)sender!).Topmost = false; }
    private void OnVideoHostActivated(object? sender, EventArgs e) { ((Window)sender!).Topmost = true; ReassertEffects(); }
    private void OnVideoHostClosing(object? sender, System.ComponentModel.CancelEventArgs e) =>
        ExitVideoFullscreen(closeHost: false);
    private void ExitVideoFullscreen(bool closeHost = true) {
        if (_videoTransition) { _videoExitPending = true; return; }
        var host = _videoFullscreenWindow;
        try { _videoMirror?.DisableMirror(); }
        finally { if (_videoMirror?.IsMirroring != true) _videoMirror = null; }
        if (host == null) { if (_videoMirror == null) FullscreenPlayers.Remove(this); return; }
        _videoTransition = true;
        try {
            _cursorDue = null; host.Cursor = null;
            _ = _videoBrowser.InvokeScriptAsync("window._ccpForcedFs = false; document.documentElement.style.cursor=''; try { if(document.fullscreenElement) document.exitFullscreen(); } catch (_) {}");
            try {
                using var moving = VideoMoveOverride?.Invoke() ?? _videoBrowser.BeginReparenting();
                host.Content = null;
                var pane = (Grid)_videoPane.Child!;
                if (!pane.Children.Contains(_videoBrowser)) pane.Children.Insert(0, _videoBrowser);
            } catch (Exception ex) { Serilog.Log.Warning(ex, "Video return failed"); }
            host.Topmost = false;
            try { if (closeHost) CloseVideoHost(host); } catch (Exception ex) { Serilog.Log.Warning(ex, "Video close failed"); }
            if (closeHost && host.IsVisible) host.Hide(); // WPF ForceExitVideoFullscreen:2459-2495.
            if (_videoHostClosed && _videoBrowser.Parent == _videoPane.Child) {
                host.Closing -= OnVideoHostClosing; host.Deactivated -= OnVideoHostDeactivated; host.Activated -= OnVideoHostActivated;
                host.RemoveHandler(KeyDownEvent, OnVideoHostKeyDown); host.RemoveHandler(KeyUpEvent, OnPlayerKeyUp); host.PointerMoved -= OnVideoPointerMoved;
                _videoFullscreenWindow = null;
            }
        } catch (Exception ex) { Serilog.Log.Warning(ex, "Video teardown failed"); try { host.Topmost = false; host.Hide(); } catch { } }
        finally { _videoTransition = false; _videoExitPending = false;
            if (_videoFullscreenWindow == null && _videoMirror == null) FullscreenPlayers.Remove(this); ReassertEffects(); }
    }
    internal static void ForceExitFullscreenAll() {
        foreach (var player in FullscreenPlayers.ToArray()) player.ExitVideoFullscreen();
    }
}
