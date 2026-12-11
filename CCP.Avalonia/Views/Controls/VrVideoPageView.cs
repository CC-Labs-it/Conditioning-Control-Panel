// PORTED from WPF Controls/VrVideoPageView.cs (7.4.7, lane zvr). The video's HypnoTube page as a VISIBLE, MUTED panel on the
// VR page, right under the playing card (owner decision 2026-12-10, survey answer "Show it inside the VR page"): the player
// never leaves the VR page, the page's ads load in view, and the bridge reads the video address from this page with the one
// page reader (Core VrPageReader: the largest mp4 source, the page's own player paused). Never hidden, never minimised.
//
// The engine is this head's one web seam, WebHost: WebView2 on Windows, WebKitGTK on Linux (the same host the game windows and
// the Home browser use), so the panel is a real visible in-app browser on both. Navigation is locked to hypnotube.com at the
// top level, a new window is refused, sound is off at the engine (WebView2 IsMuted and --mute-audio; WebKitGTK
// webkit_web_view_set_is_muted) and on the page's own elements (the reader and WebHostMedia's mute script). Its own profile
// folder with one constant argument string. WebHost gates Scrolller and refuses a sandbox run's network itself.
// When the machine has no web engine (a Linux box without webkit2gtk), WebHost shows its own legible fallback in the panel,
// OpenAsync answers false and the bridge's resolve answers null, as WPF does with no WebView2 runtime.

using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using ConditioningControlPanel.Services.Vr;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls
{
    public sealed class VrVideoPageView : Grid
    {
        internal const string UserDataFolderName = "browser_data_vrpage";

        /// <summary>One string for this folder, always (a second string on the same folder fails to start).</summary>
        internal const string BrowserArguments = "--mute-audio --disable-direct-composition-video-overlays";

        /// <summary>WPF ZoomFactor 0.5: the whole page fits the 480 x 270 panel.</summary>
        internal const double PageZoom = 0.5;

        private WebHost? _web;
        private bool _closed;

        /// <summary>Tests: builds the panel's web host (a stand-in with a script invoker). The real one by default.</summary>
        internal static Func<WebHost> HostFactory = () => new WebHost();

        /// <summary>The video the panel shows (set at the open, before the page arrives); null when closed.</summary>
        public string? VideoId { get; private set; }

        public bool IsClosed => _closed;

        /// <summary>The panel's web host, once built (tests and the render proof read it).</summary>
        internal WebHost? Host => _web;

        public VrVideoPageView()
        {
            Background = new ImmutableSolidColorBrush(Color.FromRgb(0x0E, 0x0E, 0x1A));
        }

        /// <summary>UI thread: shows the page for <paramref name="videoId"/>, navigating only when another video is up. False
        /// when the machine has no web engine or the browser could not start.</summary>
        public Task<bool> OpenAsync(string videoId)
        {
            if (_closed || !VrIntent.IsTrackId(videoId)) return Task.FromResult(false);
            VideoId = videoId;
            var web = _web ??= Build();
            if (web == null || !web.HasEngine) return Task.FromResult(false);
            _ = web.SetEngineMutedAsync(true);
            var current = global::ConditioningControlPanel.Helpers.HtUrlHelper.TryExtractHtVideoId(web.CurrentUrl?.AbsoluteUri ?? web.Source?.AbsoluteUri);
            if (current != videoId) web.Navigate(new Uri(VrPageReader.PageUrlFor(videoId)));
            return Task.FromResult(true);
        }

        /// <summary>UI thread: one run of the page reader in this page, as the object's JSON text (null until the browser is
        /// up). The read is stringified in the page, so WebView2's JSON literal and WebKitGTK's raw value read the same.</summary>
        public async Task<string?> ReadAsync()
        {
            var web = _closed ? null : _web;
            if (web == null || !web.HasEngine) return null;
            _ = web.SetEngineMutedAsync(true);
            return VrPageReader.UnwrapAnswer(await web.InvokeScriptAsync(VrPageReader.StringifiedScript).ConfigureAwait(true));
        }

        /// <summary>Ends the page and its browser. The panel is one use: a later send builds a new one.</summary>
        public void Close()
        {
            if (_closed) return;
            _closed = true;
            VideoId = null;
            var web = _web;
            _web = null;
            Children.Clear();   // detaching the host releases its native view
            if (web != null) web.AllowNavigation = _ => false;
        }

        private WebHost? Build()
        {
            try
            {
                var web = HostFactory();
                web.WindowsBrowserArguments = BrowserArguments;
                var folder = Path.Combine(CorePaths.UserData, UserDataFolderName);
                try { Directory.CreateDirectory(folder); } catch (Exception ex) { Log.Debug("[VR page] profile folder: {E}", ex.Message); }
                web.WindowsUserDataFolder = folder;
                web.PersistentUserDataFolder = folder;
                web.SuppressNewWindows = true;
                web.AllowNavigation = AllowsTopLevel;
                web.SetBrowserZoom(PageZoom);
                _ = web.SetEngineMutedAsync(true);
                // The page's own elements too, after every load (WPF: engine IsMuted plus the reader's v.muted).
                web.NavigationFinished += (_, ok) => { if (ok && !_closed) MuteElements(web); };
                web.BrowserProcessFailed += () => Dispatcher.UIThread.Post(() =>
                {
                    Log.Information("[VR page] browser process failed");
                    Close();
                });
                Children.Add(web);
                if (!web.HasEngine) Log.Information("[VR page] no web engine on this machine: {Why}", WebHost.UnavailableReason ?? "start failed");
                return web;
            }
            catch (Exception ex)
            {
                Log.Information("[VR page] browser did not start: {E}", ex.Message);
                return null;
            }
        }

        private static async void MuteElements(WebHost web)
        {
            try { await web.SetMutedAsync(true); }
            catch (Exception ex) { Log.Debug("[VR page] mute: {E}", ex.Message); }
        }

        /// <summary>The page stays on HypnoTube: a top-level navigation anywhere else (an ad's redirect) is cancelled. Ads in
        /// frames load as the page shows them.</summary>
        internal static bool AllowsTopLevel(Uri? uri) => VrPageReader.HypnoTubeUri(uri?.AbsoluteUri) != null;
    }
}
