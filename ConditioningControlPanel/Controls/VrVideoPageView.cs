using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using ConditioningControlPanel.Services.Vr;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ConditioningControlPanel.Controls
{
    /// <summary>
    /// The video's HypnoTube page as a VISIBLE, MUTED panel on the VR page, right under the send card (owner
    /// decision 2026-12-10, survey answer "Show it inside the VR page"): the player never leaves the VR page,
    /// the page's ads load in view, and the bridge reads the video address from this page with the one page
    /// reader (<see cref="VrPageReader"/>: the largest mp4 source, the page's own player paused). Navigation is
    /// locked to hypnotube.com at the top level, a new window is refused, and the browser process runs with its
    /// sound off as well as <c>IsMuted</c>. Its own profile folder with one constant argument string.
    ///
    /// AIRSPACE: the browser is a native child window and the VR page scrolls, so the window is cut to the part of
    /// the panel the page's scroller shows (<see cref="ClipToScroller"/>), or it would draw over the section header.
    /// </summary>
    public sealed class VrVideoPageView : Grid
    {
        internal const string UserDataFolderName = "browser_data_vrpage";

        /// <summary>One string for this folder, always (a second string on the same folder fails to start).</summary>
        internal const string BrowserArguments = "--mute-audio --disable-direct-composition-video-overlays";

        private static Task<CoreWebView2Environment>? s_env;
        private WebView2? _web;
        private Task<bool>? _init;
        private ScrollViewer? _scroller;
        private bool _closed;

        /// <summary>The video the panel shows (set at the open, before the page arrives); null when closed.</summary>
        public string? VideoId { get; private set; }

        public VrVideoPageView()
        {
            Background = new SolidColorBrush(Color.FromRgb(0x0E, 0x0E, 0x1A));
            Loaded += (_, _) => HookScroller();
            Unloaded += (_, _) => UnhookScroller();
        }

        /// <summary>UI thread: shows the page for <paramref name="videoId"/>, navigating only when another video is
        /// up. False when the WebView2 runtime is missing or the browser could not start.</summary>
        public async Task<bool> OpenAsync(string videoId)
        {
            if (_closed || !VrIntent.IsTrackId(videoId)) return false;
            VideoId = videoId;
            _init ??= InitAsync();
            if (!await _init.ConfigureAwait(true) || _closed || VideoId != videoId) return false;
            var core = _web?.CoreWebView2;
            if (core == null) return false;
            core.IsMuted = true;
            if (Helpers.HtUrlHelper.TryExtractHtVideoId(core.Source) != videoId)
                core.Navigate(VrPageReader.PageUrlFor(videoId));
            return true;
        }

        /// <summary>UI thread: one run of the page reader in this page (null until the browser is up).</summary>
        public async Task<string?> ReadAsync()
        {
            var core = _closed ? null : _web?.CoreWebView2;
            if (core == null) return null;
            core.IsMuted = true;
            return await core.ExecuteScriptAsync(VrPageReader.Script).ConfigureAwait(true);
        }

        /// <summary>Ends the page and its browser process. The panel is one use: a later send builds a new one.</summary>
        public void Close()
        {
            if (_closed) return;
            _closed = true;
            VideoId = null;
            UnhookScroller();
            var web = _web;
            _web = null;
            Children.Clear();
            try { web?.Dispose(); }
            catch (Exception ex) { App.Logger?.Debug("[VR page] dispose: {E}", ex.Message); }
        }

        public bool IsClosed => _closed;

        private async Task<bool> InitAsync()
        {
            try
            {
                string? version = null;
                try { version = CoreWebView2Environment.GetAvailableBrowserVersionString(); }
                catch (Exception ex) { App.Logger?.Information("[VR page] no WebView2 runtime: {E}", ex.Message); }
                if (string.IsNullOrEmpty(version) || _closed) return false;

                _web = new WebView2
                {
                    DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x0E, 0x0E, 0x1A),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                };
                Children.Add(_web);
                _web.SizeChanged += (_, _) => ClipToScroller();

                var env = await (s_env ??= CreateEnvironmentAsync()).ConfigureAwait(true);
                if (_closed || _web == null) return false;
                await _web.EnsureCoreWebView2Async(env).ConfigureAwait(true);
                var core = _web?.CoreWebView2;
                if (core == null || _closed) return false;

                global::ConditioningControlPanel.Services.Fyp.Online.ScrolllerWebGate.Attach(core);
                core.IsMuted = true;
                var s = core.Settings;
                s.AreDevToolsEnabled = false;
                s.AreDefaultContextMenusEnabled = false;
                s.IsStatusBarEnabled = false;
                s.AreBrowserAcceleratorKeysEnabled = false;
                s.IsWebMessageEnabled = false;
                _web.ZoomFactor = 0.5;
                core.NavigationStarting += (_, e) => { if (!AllowsTopLevel(e.Uri)) e.Cancel = true; };
                core.NewWindowRequested += (_, e) => e.Handled = true;
                core.ProcessFailed += (_, e) =>
                {
                    App.Logger?.Information("[VR page] browser process failed: {Kind}", e.ProcessFailedKind);
                    Close();
                };
                ClipToScroller();
                return true;
            }
            catch (Exception ex)
            {
                App.Logger?.Information("[VR page] browser did not start: {E}", ex.Message);
                s_env = null;
                return false;
            }
        }

        private static Task<CoreWebView2Environment> CreateEnvironmentAsync()
        {
            var folder = Path.Combine(App.UserDataPath, UserDataFolderName);
            Directory.CreateDirectory(folder);
            return CoreWebView2Environment.CreateAsync(null, folder,
                new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = BrowserArguments });
        }

        /// <summary>The page stays on HypnoTube: a top-level navigation anywhere else (an ad's redirect) is cancelled.
        /// Ads in frames load as the page shows them.</summary>
        internal static bool AllowsTopLevel(string? uri) => VrPageReader.HypnoTubeUri(uri) != null;

        // ---- airspace ----

        private void HookScroller()
        {
            UnhookScroller();
            DependencyObject? p = this;
            while (p != null && p is not ScrollViewer) p = VisualTreeHelper.GetParent(p);
            _scroller = p as ScrollViewer;
            if (_scroller != null)
            {
                _scroller.ScrollChanged += OnScrollChanged;
                _scroller.SizeChanged += OnScrollerSize;
            }
            ClipToScroller();
        }

        private void UnhookScroller()
        {
            if (_scroller == null) return;
            _scroller.ScrollChanged -= OnScrollChanged;
            _scroller.SizeChanged -= OnScrollerSize;
            _scroller = null;
        }

        private void OnScrollChanged(object? sender, ScrollChangedEventArgs e) => ClipToScroller();
        private void OnScrollerSize(object? sender, SizeChangedEventArgs e) => ClipToScroller();

        /// <summary>Cuts the browser's window to the part of the panel inside the scroller's view.</summary>
        private void ClipToScroller()
        {
            var web = _web;
            if (web == null || _scroller == null || !web.IsLoaded) return;
            var hwnd = ((HwndHost)web).Handle;
            if (hwnd == IntPtr.Zero) return;
            try
            {
                var shown = VisibleRect(_scroller.TransformToVisual(web).TransformBounds(new Rect(_scroller.RenderSize)),
                    web.RenderSize);
                var dpi = VisualTreeHelper.GetDpi(web);
                var rgn = CreateRectRgn((int)Math.Floor(shown.Left * dpi.DpiScaleX), (int)Math.Floor(shown.Top * dpi.DpiScaleY),
                    (int)Math.Ceiling(shown.Right * dpi.DpiScaleX), (int)Math.Ceiling(shown.Bottom * dpi.DpiScaleY));
                if (rgn != IntPtr.Zero && SetWindowRgn(hwnd, rgn, true) == 0) DeleteObject(rgn);
            }
            catch (InvalidOperationException) { /* not in one tree yet */ }
        }

        /// <summary>The part of a panel of <paramref name="panel"/> size that the view rectangle (in the panel's
        /// coordinates) covers; an empty rectangle at the origin when none of it shows.</summary>
        internal static Rect VisibleRect(Rect view, Size panel)
        {
            var r = Rect.Intersect(view, new Rect(panel));
            return r.IsEmpty ? new Rect(0, 0, 0, 0) : r;
        }

        [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
        [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr rgn, bool redraw);
    }
}
