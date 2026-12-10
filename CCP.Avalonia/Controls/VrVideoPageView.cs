using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Vr;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Controls
{
    /// <summary>
    /// WPF Controls/VrVideoPageView.cs (feat/vr-bridge-hook b377ba3db7): the video's HypnoTube page as a VISIBLE, MUTED
    /// panel on the VR page (owner decision 2026-12-10, "Show it inside the VR page"): the page's ads load in view, and the
    /// bridge reads the video address from this page with the one page reader (<see cref="VrPageReader"/>: the largest
    /// mp4 source, the page's own player paused). Built on the house <see cref="WebHost"/>, so the engine is WebView2 on
    /// Windows and WebKitGTK on Linux. Top-level navigation is locked to hypnotube.com (the host gate sees redirects too),
    /// a new window is refused, and the sound is off twice: the engine's own mute (WebView2 IsMuted, WebKitGTK
    /// webkit_web_view_set_is_muted, both through WebHost.SetEngineMutedAsync) and, on Windows, "--mute-audio" on its own
    /// profile folder with one constant argument string. The page itself also mutes and pauses its player on every read.
    /// </summary>
    public sealed class VrVideoPageView : Grid
    {
        internal const string UserDataFolderName = "browser_data_vrpage";

        /// <summary>One string for this folder, always (a second string on the same folder fails to start WebView2).</summary>
        internal const string BrowserArguments = "--mute-audio --disable-direct-composition-video-overlays";

        /// <summary>WPF ZoomFactor 0.5: the whole page fits the 480 x 270 panel.</summary>
        internal const double PageZoom = 0.5;

        private static readonly IBrush PanelBack = new ImmutableSolidColorBrush(Color.FromRgb(0x0E, 0x0E, 0x1A));

        /// <summary>Test seam: builds the host (a headless test hands a WebHost with its invokers set).</summary>
        internal static Func<WebHost>? CreateHost { get; set; }

        private WebHost? _web;
        private bool _closed;

        /// <summary>The video the panel shows (set at the open, before the page arrives); null when closed.</summary>
        public string? VideoId { get; private set; }

        public bool IsClosed => _closed;

        /// <summary>The host, for tests and the render check.</summary>
        internal WebHost? Host => _web;

        public VrVideoPageView()
        {
            Background = PanelBack;
        }

        /// <summary>UI thread: shows the page for <paramref name="videoId"/>, navigating only when another video is up.
        /// False when no web engine can be hosted here, or the browser could not start.</summary>
        public async Task<bool> OpenAsync(string videoId)
        {
            if (_closed || !VrIntent.IsTrackId(videoId)) return false;
            VideoId = videoId;
            var web = _web ??= Build();
            if (web == null || !web.HasEngine)
            {
                Log.Information("[VR page] no web engine: {Reason}", WebHost.UnavailableReason ?? "start failed");
                return false;
            }
            await web.SetEngineMutedAsync(true);
            if (_closed || VideoId != videoId) return false;
            var current = global::ConditioningControlPanel.Helpers.HtUrlHelper.TryExtractHtVideoId(web.CurrentUrl?.AbsoluteUri ?? web.Source?.AbsoluteUri);
            if (current != videoId && !web.Navigate(new Uri(VrPageReader.PageUrlFor(videoId))))
            {
                Log.Information("[VR page] navigation refused");
                return false;
            }
            return true;
        }

        /// <summary>UI thread: one run of the page reader in this page (null until the browser is up). The answer is the
        /// reader's JSON text on both engines: WebView2 quotes a string result, WebKitGTK hands back the raw value.</summary>
        public async Task<string?> ReadAsync()
        {
            var web = _closed ? null : _web;
            if (web == null) return null;
            _ = web.SetEngineMutedAsync(true);
            return VrPageReader.UnwrapScriptText(await web.InvokeScriptAsync(VrPageReader.ScriptAsText));
        }

        /// <summary>Ends the page and its browser. The panel is one use: a later send builds a new one.</summary>
        public void Close()
        {
            if (_closed) return;
            _closed = true;
            VideoId = null;
            var web = _web;
            _web = null;
            if (web == null) return;
            web.BrowserProcessFailed -= OnBrowserProcessFailed;
            try { web.Source = null; }
            catch (Exception ex) { Log.Debug("[VR page] dispose: {E}", ex.Message); }
            finally { Children.Remove(web); }
        }

        private WebHost? Build()
        {
            try
            {
                var web = CreateHost?.Invoke() ?? new WebHost();
                web.Background = PanelBack;
                web.PersistentUserDataFolder = Path.Combine(CorePaths.UserData, UserDataFolderName);
                Directory.CreateDirectory(web.PersistentUserDataFolder);
                web.WindowsBrowserArguments = BrowserArguments;
                web.AllowNavigation = AllowsTopLevel;
                web.SuppressNewWindows = true;
                web.BlockWhenOffline = true;
                web.BrowserProcessFailed += OnBrowserProcessFailed;
                _ = web.SetEngineMutedAsync(true);   // remembered and applied to the engine before its first navigation
                web.SetBrowserZoom(PageZoom);
                Children.Add(web);
                return web;
            }
            catch (Exception ex)
            {
                Log.Information("[VR page] browser did not start: {E}", ex.Message);
                return null;
            }
        }

        private void OnBrowserProcessFailed()
        {
            Log.Information("[VR page] browser process failed");
            Close();
        }

        /// <summary>The page stays on HypnoTube: a top-level navigation anywhere else (an ad's redirect) is refused. Ads
        /// in frames load as the page shows them.</summary>
        internal static bool AllowsTopLevel(Uri uri) => VrPageReader.HypnoTubeUri(uri.AbsoluteUri) != null;
    }
}
