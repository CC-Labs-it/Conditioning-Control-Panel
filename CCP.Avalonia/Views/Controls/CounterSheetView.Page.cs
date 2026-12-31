using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Services.PrizeCounter;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls
{
    /// <summary>The sheet's page bridge (WPF CounterSheetView.cs:238-560): one page per door kept between opens,
    /// handed to an open on <c>ready</c> with its queued frames, reset after a close (CONTRACT.md "Reuse"), frames
    /// taken only from the completed page document, and the wallet star's place in the page's CSS pixels.</summary>
    internal sealed partial class CounterSheetView
    {
        /// <summary>The page in the slot; tests and the render shot swap in a plain control (no web engine).</summary>
        internal static Func<CounterSheetView, Control> PageFactory { get; set; } = DefaultPage;

        /// <summary>Every host -&gt; page frame, as sent (tests read the bridge here).</summary>
        internal event Action<string>? Posted;

        private readonly DispatcherTimer _resetWatch = new() { Interval = TimeSpan.FromMilliseconds(CounterSheetRules.ResetTimeoutMs) };
        private Control? _page;
        private Uri? _pageUrl;
        private bool _pageReady, _fresh, _live, _used, _resetting;
        private int _loadedFor;
        private Action? _onReady;
        private Action<JObject>? _onMessage;
        private readonly List<string> _pending = new();

        partial void WirePage() => _resetWatch.Tick += (_, _) => OnResetTimeout();

        /// <summary>The sheet page's address, the same for the warm-up and every open (settable for tests).</summary>
        internal static Func<Uri> SheetUrl { get; set; } = () => new Uri(GameWindow.Server().Url("prizecounter/sheet.html"));

        private bool HasPage => _page != null;

        /// <summary>WPF <c>_core != null</c>: the page exists and was sent to its document (the warm-up or an open loaded it).</summary>
        private bool PageLoaded => _page != null && _pageUrl != null;
        private int _loads;

        /// <summary>Page loads so far (WPF _loads): a warm page taken by the first open is not loaded again (tests).</summary>
        internal int PageLoads => _loads;

        /// <summary>WPF ScheduleWarm's tick: make the page and load it, hidden, waiting for the first open's init.</summary>
        private void WarmPage()
        {
            EnsurePage();
            if (_page != null && _pageUrl == null) Navigate(SheetUrl());
        }

        /// <summary>The dressing room's idle pre-warm (lane zroomload): make the page and load <paramref name="url"/> now,
        /// hidden, for a later open; its <c>ready</c> waits for that open's init as a warmed counter page does. False when
        /// the sheet already has a page, is open or sliding, or its window is hidden.</summary>
        internal bool WarmPageNow(Uri url)
        {
            if (_disposed || HasPage || _session != 0 || _down || !DoorWindow.IsVisible) return false;
            EnsurePage();
            if (_page == null) return false;
            Navigate(url);
            return true;
        }

        /// <summary>Let the kept page go (its browser process and the memory it holds) while no open holds it, so a room
        /// nobody opened for a while costs nothing; the next open loads it again. False when it cannot.</summary>
        internal bool ReleasePage()
        {
            if (_disposed || _session != 0 || _down || _page == null) return false;
            DropPage();
            return true;
        }

        partial void DropOpen()
        {
            _live = false;
            (_onReady, _onMessage) = (null, null);
            _pending.Clear();
        }

        /// <summary>The sheet is down (or the door was resized while down): the wallet moves (WPF Finish :662, OnResized :781).</summary>
        partial void OnLanded() => PostWalletAt();

        private (int X, int Y)? _walletSent;

        /// <summary>WPF WalletAt: the host's wallet star in the page's CSS pixels, measured against where the page sits
        /// once the sheet is down. Null: this door has no wallet chip on screen.</summary>
        public (int X, int Y)? WalletAt()
        {
            if (_walletChip?.Invoke() is not { IsEffectivelyVisible: true } c || c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), _slot) is not { } p) return null;
            double inset = CounterSheetRules.BorderDip + CounterSheetRules.PaddingDip;
            return SheetHostRules.WalletAt(p.X, p.Y, inset, CounterSheetRules.GapUnderBarDip + inset);
        }

        /// <summary>The door draws Sparkles flights itself (a wallet chip there): the page hands it its stars.</summary>
        public bool HostFlies => _walletChip != null;

        /// <summary>WPF PageOrigin (:803): the page's (0, 0) in <paramref name="to"/>, so the page's star paths can be
        /// drawn in the door's flight layer. Null = not on screen.</summary>
        public Point? PageOrigin(Visual to)
        {
            double inset = CounterSheetRules.BorderDip + CounterSheetRules.PaddingDip;
            return _slot.TranslatePoint(new Point(inset, CounterSheetRules.GapUnderBarDip + inset), to) is { } p
                && double.IsFinite(p.X) && double.IsFinite(p.Y) ? p : null;
        }

        private void PostWalletAt()
        {
            if (!_live || _session == 0 || WalletAt() is not { } at || at == _walletSent) return;
            _walletSent = at;
            Post(_session, new { type = "wallet-at", x = at.X, y = at.Y });
        }


        private static Control DefaultPage(CounterSheetView sheet)
        {
            var web = new WebHost { HostedPageMotion = true, HostedPageSink = true, ConfigureNative = ConfigureNative };
            web.EnvironmentRequested += GameWindow.ConfigureHostedPageMotion;
            web.AllowNavigation = url => sheet._pageUrl != null && GameWindow.SameOrigin(url, sheet._pageUrl);
            web.WebMessage += sheet.OnWebMessage;
            web.NavigationFinished += (_, ok) => sheet.OnNavigationFinished(ok);
            web.BrowserProcessFailed += () => Dispatcher.UIThread.Post(() => sheet.OnPageFailed());
            return web;
        }

        /// <summary>WPF InitCoreAsync's settings (SpiralWebView2Policy), plus the WEBVIEW2 2 s LOAD TRAP fix: the page is
        /// our own files behind a locked navigation, so the SmartScreen reputation check is off (WPF CounterSheetView.cs:288).</summary>
        private static void ConfigureNative(IPlatformHandle? handle)
        {
            Platform.SpiralWebView2Policy.Attach(handle);
            if (OperatingSystem.IsWindows() && handle is IWindowsWebView2PlatformHandle win && win.CoreWebView2 != IntPtr.Zero)
                NoReputationCheck(win.CoreWebView2);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        private static void NoReputationCheck(IntPtr core)
        {
            try { Microsoft.Web.WebView2.Core.CoreWebView2.CreateFromComICoreWebView2(core).Settings.IsReputationCheckingRequired = false; }
            catch (Exception ex) { Log.Debug("PrizeSheet: reputation switch: {E}", ex.Message); }
        }

        partial void EnsurePage()
        {
            if (_page != null || _disposed) return;
            _page = PageFactory(this);
            _pageSlot.Children.Add(_page);
            BuildHidden(_page);
        }

        /// <summary>
        /// The page slot stays hidden until the page says <c>ready</c>, and layout never measures a hidden subtree, so a
        /// templated page (WebHost is a UserControl) never got its template: its content, and with it the NativeWebView,
        /// never reached the visual tree, no browser was ever created, no <c>ready</c> could come and the sheet sat on
        /// its waiting card for good. Build the template and the presenter's content by hand: the native view attaches
        /// (and starts its browser) while hidden, and it stays hidden until the slot shows.
        /// </summary>
        internal static void BuildHidden(Control page)
        {
            try
            {
                if (page is not global::Avalonia.Controls.Primitives.TemplatedControl templated) return;
                templated.ApplyTemplate();
                (templated as ContentControl)?.Presenter?.ApplyTemplate();
            }
            catch (Exception ex) { Log.Warning("PrizeSheet: the page could not be built while hidden: {E}", ex.Message); }
        }

        private void Navigate(Uri url)
        {
            _pageUrl = url;
            _loads++;
            (_pageReady, _live, _used, _resetting, _earlyReady) = (false, false, false, false, false);
            _resetWatch.Stop();
            _fresh = _session == 0;
            if (_page is WebHost web) web.Navigate(url);
        }

        /// <summary>Hand the page to this open: a kept page that has not met an open yet is taken as it stands (its
        /// <c>ready</c> hands it over); anything else loads <paramref name="url"/> again.</summary>
        public void Load(int session, Uri url, Action ready, Action<JObject> message)
        {
            if (session == 0 || session != _session || _disposed) return;
            (_onReady, _onMessage) = (ready, message);
            _pending.Clear();
            _live = false;
            bool first = _loadedFor != session;   // a second Load in one open (a new tab, a sign-in) always loads again
            _loadedFor = session;
            if (first && _pageUrl != null && ConditioningControlPanel.Services.Quiz.IntakeRun.SameDocument(_pageUrl, url))
            {
                if (_fresh)
                {
                    _fresh = false;
                    if (_pageReady) Dispatcher.UIThread.Post(() => HandOver(session));
                    return;
                }
                // WPF :343-344: opened again while the last open was still sliding up: that page starts over now, no load.
                if (CounterSheetRules.NeedsReset(_pageReady, _used)) { SendReset(); return; }
                if (_resetting) return;   // its ready hands it over
            }
            Navigate(url);
        }

        private void HandOver(int session)
        {
            if (session == 0 || session != _session || !_pageReady || _live) return;
            _live = true;
            _used = true;
            _walletSent = WalletAt();   // init carries it
            // WPF :356-359: the frames queued for this open go first, then the ready hook's init (audit e7 item 4). The page
            // makes its own listeners (sheet/main.js onWalletAt, onWorn) only once its init lands, so on WPF a frame queued
            // before the hand-over reaches the page before its mount; the same order here keeps that true for any frame.
            var held = _pending.ToArray();
            _pending.Clear();
            foreach (var json in held) Send(json);
            try { _onReady?.Invoke(); } catch (Exception ex) { Log.Debug("PrizeSheet: ready hook: {E}", ex.Message); }
            // WPF :360-363: a warm page paints its shelves once its first shop answer lands; the reveal waits for that answer
            // plus two frames, never longer than RevealCap (then it slides anyway). A sheet that already slid on the waiting
            // card hands over to the page the same way.
            if (_openOnHandOver || _waiting) HoldReveal(RevealCap);
        }

        public void Post(int session, object msg)
        {
            if (session == 0 || session != _session) return;
            var json = JsonConvert.SerializeObject(msg);
            if (_live) Send(json); else _pending.Add(json);
            if (json.StartsWith("{\"type\":\"reply\"", StringComparison.Ordinal)) OnReplyPosted();
        }

        private void Send(string json)
        {
            Posted?.Invoke(json);
            if (_page is WebHost web) _ = web.PostJsonAsync(json);
        }

        public bool IsPageReady(int session) => session != 0 && session == _session && _live;

        /// <summary>The player is looking at this open sheet: its door is the active window.</summary>
        public bool IsForeground(int session) => session != 0 && session == _session && DoorWindow.IsVisible && DoorWindow.IsActive;

        /// <summary>Times an open asked for the page's keyboard (tests: WPF FocusWeb's moments).</summary>
        internal int FocusAsks { get; private set; }

        public void FocusPage(int session)
        {
            if (session == 0 || session != _session) return;
            FocusAsks++;
            try { if (!DoorWindow.IsActive) DoorWindow.Activate(); (_page as WebHost)?.FocusPage(); }
            catch (Exception ex) { Log.Debug("PrizeSheet: focus: {E}", ex.Message); }
        }

        /// <summary>A frame from the kept page while no open holds it (after a close, during its reset): the dressing
        /// room's last look arrives this way. Null = such frames are dropped, as before.</summary>
        internal Action<JObject>? KeptPageMessage { get; set; }

        private bool _earlyReady;

        /// <summary>NativeWebView gives no message source: take frames only from the completed page document, and hold
        /// a <c>ready</c> that arrives during its own navigation until that navigation lands (GameWindow.OnPageMessage).</summary>
        private void OnWebMessage(string json)
        {
            if (_pageUrl == null || _page is not WebHost web) return;
            if (web.CurrentUrl == null || web.ActiveNavigation != null)
            {
                try
                {
                    if (json.Length <= 1024 && web.ActiveNavigation is { } active
                        && ConditioningControlPanel.Services.Quiz.IntakeRun.SameDocument(active, _pageUrl)
                        && (string?)JObject.Parse(GameWindow.Unwrap(json))["type"] == "ready") _earlyReady = true;
                }
                catch (Exception ex) { Log.Debug("PrizeSheet: early frame: {E}", ex.Message); }
                return;
            }
            if (!ConditioningControlPanel.Services.Quiz.IntakeRun.SameDocument(web.CurrentUrl, _pageUrl)) return;
            HandleMessage(json);
        }

        private void OnNavigationFinished(bool ok)
        {
            if (!ok) { _earlyReady = false; return; }
            if (_earlyReady) { _earlyReady = false; HandleMessage("{\"type\":\"ready\",\"protocol\":1}"); }
        }

        /// <summary>The page's frames once their source is proven (tests call it straight).</summary>
        internal void HandleMessage(string json)
        {
            JObject o;
            try { o = JObject.Parse(GameWindow.Unwrap(json)); }
            catch (Exception ex) { Log.Debug("PrizeSheet: unreadable page message: {E}", ex.Message); return; }
            if (WebHost.HandlePageLog(o, "prizesheet")) return;
            if ((string?)o["type"] == "ready")
            {
                _pageReady = true;
                if (_resetting) { _resetting = false; _resetWatch.Stop(); }
                if (!_fresh) HandOver(_session);
                return;
            }
            if (_live) _onMessage?.Invoke(o);
            else KeptPageMessage?.Invoke(o);
        }

        /// <summary>After a close (CONTRACT "Reuse"): a page that served the open is told to start over; one still
        /// loading, or ready and never handed over, is kept as is. Either way the next open takes it as it stands.</summary>
        partial void KeepPage()
        {
            if (_page == null || _session != 0) return;
            _fresh = true;
            if (CounterSheetRules.NeedsReset(_pageReady, _used)) SendReset();
        }

        private void SendReset()
        {
            if (_page == null) return;
            (_pageReady, _used, _resetting) = (false, false, true);
            Send("{\"type\":\"reset\"}");
            _resetWatch.Stop();
            _resetWatch.Start();
        }

        /// <summary>The page never answered its reset: load it again.</summary>
        internal void OnResetTimeout()
        {
            _resetWatch.Stop();
            if (!_resetting || _pageUrl == null) return;
            Log.Information("PrizeSheet: the {From} page did not answer its reset, loading it again", _from);
            // WPF :483: an open held for its hand-over is never held for a whole load: it slides on the waiting card.
            if (_openOnHandOver) { _openOnHandOver = false; _waiting = true; _pageShown = false; ShowCard(); AnimateTo(1); }
            Navigate(_pageUrl);
        }

        private void OnPageFailed()
        {
            Log.Warning("PrizeSheet: the {From} page's browser failed", _from);
            var ask = _wantsClose;
            DropPage();
            ask?.Invoke(CounterSheetRules.WhyFailed);
        }

        partial void DropPage()
        {
            var page = _page;
            _page = null;
            _pageUrl = null;
            (_pageReady, _fresh, _live, _used, _resetting, _earlyReady) = (false, false, false, false, false, false);
            _resetWatch.Stop();
            PageShownToBrowserNow = null;
            _pageShown = false;
            (_shapeKey, PageShapeNow) = ((-1, -1, -1), null);
            if (page == null) return;
            RefreshPage();
            _pageSlot.Children.Remove(page);
            (page as IDisposable)?.Dispose();
        }
    }
}
