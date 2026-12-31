// PORTED from ConditioningControlPanel/MainWindow/MainWindow.Browser.cs:104-108, 1089-1240
// (FrameWebMessageReceived, OnBrowserWebMessageReceived, HandleBrowserMediaMessage) and the always-on
// media reporter of Services/Browser/BrowserService.cs:344-491.
// The session itself is Core BrowserMediaSession. The reporter is installed for all frames at document
// start via WebHost.AllFramesDocumentStartScript, with NavigationFinished as a top-frame fallback; its
// bound flag keeps a second injection harmless.

using System;
using System.Text.Json;
using ConditioningControlPanel.Services.Browser;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        /// <summary>WPF BrowserService.cs:344-462, adapted for top frame and iframes across WebView2, WebKitGTK, WPE and WKWebView.</summary>
        internal const string BrowserMediaReporterScript = """
            (function() {
                if (window.__ccpMediaBound) return;
                window.__ccpMediaBound = true;
                var isTop = true;
                try { isTop = !window.top || window === window.top; } catch (_) { isTop = false; }
                function sendHost(s) {
                    if (typeof window.invokeCSharpAction === 'function') { window.invokeCSharpAction(s); return true; }
                    if (window.chrome && window.chrome.webview && typeof window.chrome.webview.postMessage === 'function') {
                        window.chrome.webview.postMessage(s); return true;
                    }
                    return false;
                }
                function post(o) {
                    if (!isTop) {
                        try {
                            if (window.top && typeof window.top.postMessage === 'function') {
                                window.top.postMessage({ __ccpMediaFrame: true, payload: o }, '*');
                                return;
                            }
                        } catch (_) {}
                    }
                    try { sendHost(JSON.stringify(o)); } catch (_) {}
                }
                if (isTop) {
                    window.addEventListener('message', function(e) {
                        var d = e && e.data;
                        if (e.source !== window && d && d.__ccpMediaFrame === true && d.payload && d.payload.type === 'ccpMedia')
                            post(d.payload);
                    });
                }
                function durOf(m) { var d = m.duration; return (isFinite(d) && d > 0) ? d : 0; }
                function playedOf(m) {
                    var seconds = 0;
                    for (var i = 0; i < m.played.length; i++) seconds += m.played.end(i) - m.played.start(i);
                    return seconds;
                }
                // Muted hover previews are not watching: audible playback in a player-sized element only.
                function isRealPlayback(m) {
                    if (!m || m.muted) return false;
                    if (m.tagName === 'AUDIO') return true;
                    return (m.offsetWidth || 0) >= 200;
                }
                var active = null, beat = null, pauseTimer = null;
                function startBeat() {
                    if (beat) return;
                    beat = setInterval(function() {
                        if (!active || active.paused || active.ended) return;
                        post({ type: 'ccpMedia', state: 'progress', pos: active.currentTime || 0, dur: durOf(active), played: playedOf(active) });
                    }, 1000);
                }
                function cancelPendingStop() { if (pauseTimer) { clearTimeout(pauseTimer); pauseTimer = null; } }
                function report(reason) {
                    cancelPendingStop();
                    active = null;
                    if (beat) { clearInterval(beat); beat = null; }
                    post({ type: 'ccpMedia', state: 'stopped', reason: reason });
                }
                function onPlaying(e) {
                    var m = e.target;
                    if (!isRealPlayback(m)) return;
                    cancelPendingStop();
                    active = m;
                    post({ type: 'ccpMedia', state: 'playing', pos: m.currentTime || 0, dur: durOf(m) });
                    startBeat();
                }
                function onEnded(e) {
                    if (active && e.target !== active) return;
                    report('ended');
                }
                // A pause must last 2 s before it counts: seeks, buffering and ad breaks pause too.
                function onMaybeStop(e) {
                    if (!active || e.target !== active) return;
                    cancelPendingStop();
                    pauseTimer = setTimeout(function() {
                        pauseTimer = null;
                        if (active && active.paused && !active.ended) report('paused');
                    }, 2000);
                }
                function bind(m) {
                    if (!m || m.__ccpMediaHooked) return;
                    m.__ccpMediaHooked = true;
                    m.addEventListener('playing', onPlaying);
                    m.addEventListener('ended', onEnded);
                    m.addEventListener('pause', onMaybeStop);
                    if (!m.paused && !m.ended && m.readyState >= 3) onPlaying({ target: m });
                }
                function scan() {
                    try {
                        var all = document.querySelectorAll('video,audio');
                        for (var i = 0; i < all.length; i++) bind(all[i]);
                    } catch (_) {}
                }
                function init() {
                    scan();
                    try { new MutationObserver(scan).observe(document.documentElement, { childList: true, subtree: true }); } catch (_) {}
                    setInterval(scan, 3000);
                }
                if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init);
                else init();
                window.addEventListener('pagehide', function() { report('navigated'); });
            })();
            """;

        /// <summary>WPF OnBrowserWebMessageReceived's media branches (MainWindow.Browser.cs:1127-1175) and
        /// HandleBrowserMediaMessage (:1207). Other Home messages (remix watch, fullscreen off) have their own handlers.</summary>
        internal void OnBrowserMediaMessage(string body)
        {
            try
            {
                using var outer = JsonDocument.Parse(body);
                using var inner = outer.RootElement.ValueKind == JsonValueKind.String ? JsonDocument.Parse(outer.RootElement.GetString()!) : null;
                var o = (inner ?? outer).RootElement;
                if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty("type", out var type)) return;
                double Num(string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
                string? Str(string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                var media = BrowserMediaSession.Shared;
                switch (type.GetString())
                {
                    case "ccpMedia":
                        switch (Str("state"))
                        {
                            case "playing":
                                _takeoverNavigationPending = false;
                                media.OnMediaPlaying(Num("dur"));
                                break;
                            case "progress": media.OnMediaProgress(Num("pos"), Num("dur"), Num("played")); break;
                            case "stopped":
                            {
                                var reason = Str("reason") ?? "page";
                                // Outgoing-page stop events during a pending takeover navigation cannot end the new claim.
                                if (_takeoverNavigationPending && !media.IsPlaying) break;
                                var held = media.HoldsScreen;
                                media.OnMediaStopped(reason);
                                if (held && !media.HoldsScreen) LockCardWindow.EndWebVideo();
                                break;
                            }
                        }
                        break;
                    case "videoStarted":
                        _takeoverNavigationPending = false;
                        media.OnMediaPlaying(0);
                        break;
                    case "videoEnded":
                        // A stale videoEnded from the outgoing page must not wipe a replacement takeover still loading.
                        if (_takeoverNavigationPending && !media.IsPlaying) break;
                        CancelTakeoverGestureRetry();
                        media.OnMediaStopped("takeover-injection");
                        LockCardWindow.EndWebVideo();
                        _browserFsGate.Clear(); // WPF MainWindow.Browser.cs:1158: real end clears the takeover hold
                        QueueBrowserFullscreenRequest(false);
                        break;
                    case "videoDuration":
                        _takeoverNavigationPending = false;
                        media.OnMediaPlaying(Num("seconds"));
                        break;
                    case "fsAsk":
                    {
                        var live = _browserFsGate.NoteTakeoverAsk(Environment.TickCount64); // WPF MainWindow.Browser.cs:1177
                        if (live) NoteTakeoverFullscreenAsk();
                        // WPF :1179 logs the ask; preview bug 8 had no line for it.
                        Log.Information("Web takeover asks for fullscreen (armed = {Armed}, retry host = {Host})", live, _takeoverRetryHost != null);
                        break;
                    }
                    case "fsDenied":
                    {
                        bool? Flag(string key) => o.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
                        Log.Warning("Web takeover fullscreen refused by the page: {Reason} (activation = {Activation}, visibility = {Visibility}, connected = {Connected}, focus = {Focus})",
                            Str("reason"), Flag("activation"), Str("visibility"), Flag("connected"), Flag("focus"));
                        HandleTakeoverFullscreenDenied(JsonSerializer.Serialize(o));
                        break;
                    }
                    // Ends the takeover only; the page may keep playing for the user.
                    case "fsExit":
                        // WPF :1196-1200: held during a takeover's enter, the user did not leave.
                        if (HoldsTakeoverPageExit()) break;
                        CancelTakeoverGestureRetry();
                        media.OnFullscreenExited();
                        QueueBrowserFullscreenRequest(false);
                        break;
                }
            }
            catch (JsonException) { }
        }
    }
}
