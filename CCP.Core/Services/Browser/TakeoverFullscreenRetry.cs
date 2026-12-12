using System.Text.Json;

namespace ConditioningControlPanel.Services.Browser
{
    /// <summary>
    /// When a takeover's fullscreen request was refused for want of a user gesture, the host asks
    /// once more through the DevTools protocol (BUG-HG326JRX2V). Pure rules, so they are testable.
    /// </summary>
    internal static class TakeoverFullscreenRetry
    {
        /// <summary>
        /// Retry only the takeover's own first refusal, only when the page said it had no user
        /// activation, and never a refusal of the re-check itself (its reason starts "recheck").
        /// </summary>
        public static bool ShouldRetryWithGesture(string? message, bool alreadyRetried)
        {
            if (alreadyRetried || string.IsNullOrEmpty(message)) return false;
            if (!message.Contains("\"type\":\"fsDenied\"")) return false;
            if (message.Contains("recheck")) return false;
            return message.Contains("\"activation\":false");
        }

        /// <summary>The <c>Runtime.evaluate</c> parameters: the script, run as if the player clicked.</summary>
        public static string EvaluateParams(string script)
            => JsonSerializer.Serialize(new { expression = script, userGesture = true });

        /// <summary>
        /// ccp-bugs #1699 #1710: Chromium refuses HTML fullscreen from a view without keyboard focus,
        /// gesture or not. The retry raises the panel only when it is on screen, not minimised and
        /// not already the active window; a minimised or hidden panel stays where it is.
        /// </summary>
        public static bool ShouldRaiseHost(bool visible, bool minimized, bool active)
            => visible && !minimized && !active;

        /// <summary>How long the retry waits for focus to reach the browser before the gesture.</summary>
        public const int FocusSettleMs = 150;

        /// <summary>What a takeover does with a page's fullscreen refusal (preview bug 8). Only
        /// <see cref="DenyStep.GestureRetry"/> asks again; every other value names why it does not, so the
        /// session log says which branch ran instead of going silent.</summary>
        public enum DenyStep { GestureRetry, NotAsked, AskExpired, NoTakeoverHost, AlreadyRetried, RecheckRefused, PageHadActivation, NotADenial }

        /// <summary>The same decision as the host's refusal handler made before (ask seen, inside its five
        /// seconds, a takeover host armed, then <see cref="ShouldRetryWithGesture"/>), split by reason.</summary>
        public static DenyStep Decide(string? message, bool asked, bool askExpired, bool hasTakeoverHost, bool alreadyRetried)
        {
            if (!asked) return DenyStep.NotAsked;
            if (askExpired) return DenyStep.AskExpired;
            if (!hasTakeoverHost) return DenyStep.NoTakeoverHost;
            if (string.IsNullOrEmpty(message) || !message.Contains("\"type\":\"fsDenied\"")) return DenyStep.NotADenial;
            // Before AlreadyRetried: the re-check's own refusal always arrives after the retry, and it is the
            // signal for the host fallback (option A, preview bug 8).
            if (message.Contains("recheck")) return DenyStep.RecheckRefused;
            if (alreadyRetried) return DenyStep.AlreadyRetried;
            if (!message.Contains("\"activation\":false")) return DenyStep.PageHadActivation;
            return DenyStep.GestureRetry;
        }

        /// <summary>
        /// Preview bug 8, owner's option A: on an engine with the gesture retry (WebView2 on Windows), when the
        /// gesture did not land (the re-check was refused, or the final-state probe finds neither the host window
        /// nor the page fullscreen), the host takes the screen with the same fallback WebKit uses at once: the
        /// video stretched by the page script in a fullscreen host window. Never when either is already
        /// fullscreen, never after the takeover stopped, and once per takeover. Engines without the gesture
        /// retry (Linux) keep their own immediate fallback, so this answers false there.
        /// </summary>
        public static bool ShouldTakeHostFallback(bool gestureEngine, bool alreadyTried, bool hostFullscreen,
            bool pageFullscreen, bool takeoverStopped)
            => gestureEngine && !alreadyTried && !hostFullscreen && !pageFullscreen && !takeoverStopped;

        /// <summary>Read-only probe run in the takeover page after a refusal: page fullscreen, the first video's
        /// size against the page's window, focus and activation. Returns JSON; no address leaves the page.</summary>
        public const string StateProbeScript =
            "(function(){var v=document.querySelector('video');var r=v?v.getBoundingClientRect():null;" +
            "return JSON.stringify({fs:!!(document.fullscreenElement||document.webkitFullscreenElement)," +
            "vw:r?Math.round(r.width):0,vh:r?Math.round(r.height):0,ww:window.innerWidth||0,wh:window.innerHeight||0," +
            "focus:document.hasFocus(),act:!!(navigator.userActivation&&navigator.userActivation.isActive)," +
            "stopped:window._ccpTakeoverStopped===true});})();";

        /// <summary>What <see cref="StateProbeScript"/> found.</summary>
        public readonly record struct PageState(bool PageFullscreen, int VideoWidth, int VideoHeight,
            int WindowWidth, int WindowHeight, bool Focus, bool Activation, bool Stopped)
        {
            /// <summary>The video covers the page's window in at least one direction (letterboxing allowed).</summary>
            public bool VideoFillsWindow => WindowWidth > 0 && WindowHeight > 0 && VideoWidth > 0 && VideoHeight > 0 &&
                (VideoWidth >= WindowWidth * 0.95 || VideoHeight >= WindowHeight * 0.95);
        }

        /// <summary>Parses the probe's answer: WebView2 hands back the JSON quoted, WebKitGTK raw. Null on anything else.</summary>
        public static PageState? ReadPageState(string? result)
        {
            if (string.IsNullOrWhiteSpace(result)) return null;
            try
            {
                using var outer = JsonDocument.Parse(result);
                var json = outer.RootElement.ValueKind == JsonValueKind.String ? outer.RootElement.GetString() : result;
                if (string.IsNullOrEmpty(json)) return null;
                using var doc = JsonDocument.Parse(json);
                var o = doc.RootElement;
                if (o.ValueKind != JsonValueKind.Object) return null;
                bool B(string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
                int N(string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)
                    && double.IsFinite(d) ? (int)System.Math.Clamp(d, 0, 100_000) : 0;
                return new PageState(B("fs"), N("vw"), N("vh"), N("ww"), N("wh"), B("focus"), B("act"), B("stopped"));
            }
            catch (JsonException) { return null; }
        }
    }
}
