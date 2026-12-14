using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Services.PrizeCounter;
using ConditioningControlPanel.Services.Safety;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Controls
{
    /// <summary>
    /// THE COUNTER SHEET inside a door window (WPF <c>Controls/CounterSheetView.cs</c>; owner 2026-11-17: "a Tab
    /// inside the window that smoothly comes down", then "a bit smaller ... a clear border"). One per window with
    /// a Sparkles wallet bar (the launcher, the panel), laid over that window's root panel: a scrim over everything
    /// from the bar down with a rounded hole round the wallet chip (the chip stays the door, a press on it is the
    /// second press), and the sheet itself inset inside the window (Core <see cref="CounterSheetRules.Frame"/>): night
    /// ground, an ink outline, a gold band, rounded corners and a plum slab down-right (one lamp top-left).
    ///
    /// <para>AIRSPACE, as WPF solves it. The page is a native view, which follows no render transform and no managed
    /// clip. So, exactly as WPF, the page (or the waiting card, while this open has not painted) slides by LAYOUT MARGIN
    /// (a move, never a resize: the page never reflows mid-slide), which moves the native window with it, and a native
    /// SHAPE (Windows: the window region WPF sets; Linux X11 and XWayland: an XShape) rounds its corners to the frame's
    /// inside and cuts whatever of it is still above the bar line (<see cref="NativeViewCut.Shape"/>). The gold edge and
    /// the slab stay out while it slides, fade in once it lands and go out the moment the close starts (WPF draws behind
    /// a moving HWND, so an edge that moved with it would trail it). Where the platform refuses the shape the page shows
    /// only at rest and the waiting card slides in its place. Motion Off cuts, Reduced halves, Gentle never slides and
    /// only fades the scrim (the same Core rules as WPF).</para>
    ///
    /// <para>One page per door, kept between opens (CONTRACT.md "Reuse"): after a close a page that served an open
    /// is sent <c>reset</c> and the next open takes it as it stands; no <c>ready</c> within 400 ms loads it again. A warm
    /// page that waits for its init holds the slide until it is handed over and its first shop answer has painted (at
    /// most 150 ms), so the shelves slide down, not the waiting card (WPF HoldsSlide / Reveal). Opened again while it slides
    /// up, the same page starts over with a <c>reset</c>, no load. The bridge mirrors GameWindow's: navigation locked to the
    /// page's own origin, <c>ready</c> then queued frames, <c>log</c> to the app log, every other frame to the open counter
    /// only. WARMED like WPF (ScheduleWarm): the page is made and loaded <see cref="CounterSheetRules.WarmDelayMs"/> after the
    /// door shows (again when a hidden door shows later), hidden and waiting for its <c>init</c>. A game sheet never warms
    /// (it opens cold).</para>
    /// </summary>
    internal sealed partial class CounterSheetView : Panel
    {
        /// <summary>sheet.css <c>--night</c>, <c>--gold</c>, the ink and <c>--night-3</c> (WPF CounterSheetView.cs:57-67).</summary>
        internal static readonly Color Night = Color.FromRgb(0x2A, 0x17, 0x40), Gold = Color.FromRgb(0xFF, 0xD2, 0x4A),
            Ink = Color.FromRgb(0x1C, 0x0A, 0x22), Slab = Color.FromRgb(0x45, 0x28, 0x6A);

        /// <summary>WPF RevealCap / RevealAfterReply (:70-73): the longest a warm page's reveal waits for its first shop
        /// answer, and the two frames it gets to paint once that answer is posted.</summary>
        internal const int RevealCapMs = 150, RevealAfterReplyMs = 40;   // one-shot holds, never a frame loop
        internal static readonly TimeSpan RevealCap = TimeSpan.FromMilliseconds(RevealCapMs), RevealAfterReply = TimeSpan.FromMilliseconds(RevealAfterReplyMs);

        private readonly Control _bar;
        private readonly string _from;
        private readonly Func<Control?>? _walletChip;
        private readonly Border _scrim, _shadow, _frame, _card;
        private readonly Panel _slot, _pageSlot;
        private readonly ScaleTransform _starPulse = new(1, 1);
        private readonly FrameClock _clock;   // the window's own frames, never a per-view timer (AmbientBeatLoopsTests)
        private readonly Stopwatch _watch = new();
        private readonly DispatcherTimer _reveal = new();
        /// <summary>WPF _cardWatch (:87): a card can still arrive while the sheet is down; a cheap look twice a second.</summary>
        private readonly DispatcherTimer _cardWatch = new() { Interval = TimeSpan.FromMilliseconds(500) };
        private readonly List<Window> _hiddenCards = new();
        private bool _down, _disposed;

        // This open (0 = none) and who hears its close requests.
        private int _session;
        // Numbered across every sheet (the launcher's, the panel's, each game's): the host matches a late close ask by number,
        // so one sheet's stale ask can never close another sheet's open with the same number.
        private static int _sessions;
        private Action<string>? _wantsClose;

        // This open: the page has not painted yet (the waiting card shows), the slide waits for the hand-over, the reveal timer.
        private bool _waiting, _openOnHandOver, _revealHeld;
        private readonly Stopwatch _openWatch = new();
        private long _slideAtMs = -1;
        private string _how = "cold";

        // The slide.
        private double _p, _from0, _to, _scrimP, _scrim0, _settleOff = double.NaN;
        private int _slideMs, _scrimMs;

        public Window DoorWindow { get; }

        /// <summary>The sheet is down or on its way (an open owns it).</summary>
        internal bool IsDown => _down;

        /// <summary>Slide progress, 0 up and 1 down (tests).</summary>
        internal double Progress => _p;

        /// <summary>The scrim, so a game sheet's strip over the window's top edge dims with it (WPF ScrimLayer).</summary>
        internal Border ScrimLayer => _scrim;

        /// <summary>The gold edge (ink outline, gold band, night ground) round the page (tests: out while it slides).</summary>
        internal Border Edge => _frame;

        /// <summary>The waiting card shows (tests).</summary>
        internal bool CardShown => _card.IsVisible;

        /// <summary>Where the page (and the waiting card) sits in the slot now (tests: it travels with the slide).</summary>
        internal Thickness PageMargin => _pageSlot.Margin;

        /// <summary>The slide waits for the page's hand-over (tests).</summary>
        internal bool HoldsForPage => _openOnHandOver;

        /// <summary>The sheet is fully up again (WPF Retracted): a game sheet thaws its game here.</summary>
        internal event Action? Retracted;

        /// <summary>WPF FocusDoorOnClose: a game sheet leaves the keyboard to the game's own close hook.</summary>
        internal bool FocusDoorOnClose { get; set; } = true;

        private CounterSheetView(Window door, Control bar, string from, Func<Control?>? walletChip)
        {
            DoorWindow = door; _bar = bar; _from = from; _walletChip = walletChip;
            IsVisible = false;   // nothing of it takes input or paints while it is up
            _scrim = new Border { Background = new SolidColorBrush(Color.FromArgb(0xB0, 0x07, 0x04, 0x0C)), Opacity = 0 };
            _scrim.PointerPressed += (_, e) => { e.Handled = true; _wantsClose?.Invoke("scrim"); };
            var ink = new SolidColorBrush(Ink);
            _shadow = new Border
            {
                Background = new SolidColorBrush(Slab), BorderBrush = ink, BorderThickness = new Thickness(CounterSheetRules.InkDip),
                CornerRadius = new CornerRadius(CounterSheetRules.CornerRadiusDip), Opacity = 0, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            };
            // WPF :161-176: the edge round the page, OUT while it slides (Opacity 0), IN once it lands.
            _frame = new Border
            {
                Background = new SolidColorBrush(Night), BorderBrush = ink, BorderThickness = new Thickness(CounterSheetRules.InkDip),
                CornerRadius = new CornerRadius(CounterSheetRules.CornerRadiusDip), Margin = new Thickness(0, CounterSheetRules.GapUnderBarDip, 0, 0),
                Opacity = 0, IsHitTestVisible = false,
                Child = new Border
                {
                    BorderBrush = new SolidColorBrush(Gold), BorderThickness = new Thickness(CounterSheetRules.BorderDip - CounterSheetRules.InkDip),
                    CornerRadius = new CornerRadius(CounterSheetRules.CornerRadiusDip - CounterSheetRules.InkDip),
                },
            };
            _card = MakeCard(ink);
            _card.IsVisible = false;
            _pageSlot = new Panel { IsVisible = false };
            // The slot clips the slide at the bar line: nothing managed of it shows above it (the native page is cut by its shape).
            _slot = new Panel { ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            _slot.Children.Add(_frame);
            _slot.Children.Add(_card);
            _slot.Children.Add(_pageSlot);
            Children.Add(_scrim);
            Children.Add(_shadow);
            Children.Add(_slot);
            _clock = new FrameClock(this) { Interval = TimeSpan.FromSeconds(1.0 / 60) };
            _clock.Tick += (_, _) => Step();
            _reveal.Tick += (_, _) => Reveal();
            _cardWatch.Tick += (_, _) => { if (_down) HideCards(); else _cardWatch.Stop(); };
            WirePage();
            SizeChanged += (_, _) => OnResized();
            _pageSlot.SizeChanged += (_, _) => OnPageSlotResized();
            door.PropertyChanged += (_, e) =>
            {
                if (e.Property != Visual.IsVisibleProperty) return;
                if (e.NewValue is false) OnDoorHidden();
                else if (!_down) { RestoreCards(); ScheduleWarm(); }   // WPF OnDoorVisibleChanged: cards held while hidden, warm
            };
            door.Closed += (_, _) => OnDoorClosed();
            AmbientFxCanvas.Env.MotionGateChanged += OnAmbientChanged;
        }

        /// <summary>RenderProof sample (--render-all builds every view): the sheet down over an empty door with its
        /// waiting card showing. Internal, so no production caller can ship it.</summary>
        internal CounterSheetView() : this(new Window(), new Border(), "render", null)
        {
            IsVisible = true;
            _slot.Margin = new Thickness(CounterSheetRules.SideInsetDip, 0, 0, 0);
            (_slot.Width, _slot.Height) = (CounterSheetRules.MinWidthDip, CounterSheetRules.MinHeightDip);
            _p = _scrimP = 1;
            _waiting = true;
            _card.IsVisible = true;
            _frame.Opacity = 1;
            Apply();
        }

        /// <summary>WPF Mount: lay a sheet over <paramref name="host"/> (the window's root panel) under <paramref name="bar"/>,
        /// and warm its page <see cref="CounterSheetRules.WarmDelayMs"/> after the window is up (<paramref name="warm"/> false:
        /// a game sheet, made on a press, opens cold). <paramref name="insertAt"/>: WPF Mount's insertAt, the sheet's place
        /// among the host's children (the launcher's is under its Lockdown veil); -1 = on top. <paramref name="zIndex"/>: WPF
        /// Mount's zIndex, 0 unless the door asks (the panel's is 9990); never raised on its own, or a sheet mounted under the
        /// launcher's Lockdown veil would draw over it (audit c27 item 8).</summary>
        internal static CounterSheetView Mount(Window door, Panel host, Control bar, string from, Func<Control?>? walletChip = null,
            bool warm = true, int insertAt = -1, int zIndex = 0)
        {
            var view = new CounterSheetView(door, bar, from, walletChip) { _warms = warm };
            if (zIndex != 0) view.ZIndex = zIndex;
            if (host is Grid) { Grid.SetRowSpan(view, 99); Grid.SetColumnSpan(view, 99); }
            if (insertAt >= 0 && insertAt <= host.Children.Count) host.Children.Insert(insertAt, view);
            else host.Children.Add(view);
            view.ScheduleWarm();
            return view;
        }

        // ============================== warm ==============================

        private bool _warms, _warmPending;

        /// <summary>A warm-up is waiting on its timer (tests).</summary>
        internal bool WarmPending => _warmPending;

        /// <summary>WPF ScheduleWarm (CounterSheetView.cs:218): make and load the page <see cref="CounterSheetRules.WarmDelayMs"/>
        /// after the door window shows, so the first press finds it ready. A hidden door warms when it shows.</summary>
        private void ScheduleWarm()
        {
            if (!_warms || _warmPending || HasPage || _disposed) return;
            _warmPending = true;
            DispatcherTimer.RunOnce(WarmNow, TimeSpan.FromMilliseconds(CounterSheetRules.WarmDelayMs));
        }

        /// <summary>The warm-up's tick (internal: tests call it without waiting on the clock).</summary>
        internal void WarmNow()
        {
            _warmPending = false;
            if (!_warms || _disposed || HasPage || !DoorWindow.IsVisible) return;   // a hidden door warms when it shows
            var sw = Stopwatch.StartNew();
            WarmPage();
            Log.Information("PrizeSheet: warming the {From} page ({Ms} ms on the UI thread)", _from, sw.ElapsedMilliseconds);
        }

        // ============================== open and close ==============================

        /// <summary>Slide the sheet down. Returns this open's session (0 = cannot open: no room under the bar or the
        /// door is hidden). <paramref name="wantsClose"/> hears the scrim, the door hiding or closing, no room and a dead page.</summary>
        public int Open(Action<string> wantsClose)
        {
            if (_disposed || !DoorWindow.IsVisible) return 0;
            IsVisible = true;
            UpdateLayout();
            if (!PlaceSlot()) { if (!_down) IsVisible = false; return 0; }
            EnsurePage();
            ShowPageToBrowser(true);   // WPF Open: the slot shows again (the waiting card covers the first paint)
            _openWatch.Restart();
            _slideAtMs = -1;
            _session = ++_sessions;
            _wantsClose = wantsClose;
            _down = true;
            _how = !PageLoaded ? "cold" : _fresh ? (_pageReady ? "kept" : _resetting ? "resetting" : "loading") : _pageReady && _used ? "closing" : "loading";
            // WPF :585-590: a warm page waits for its init (Load hands it over a moment later) and the slide waits for it;
            // anything else slides at once on the waiting card until the page has painted.
            _openOnHandOver = CounterSheetRules.HoldsSlide(_fresh, _pageReady, _resetting, PageLoaded, _p);
            _waiting = !_openOnHandOver;
            if (_waiting) { _pageShown = false; ShowCard(); }
            HideAdorners(true);
            HideCards();
            _cardWatch.Start();
            _scrim.IsHitTestVisible = true;
            ShowEdge(false);
            PressChip(true);   // WPF :600
            Apply();
            RaisePage();   // WPF :597
            if (!_openOnHandOver) AnimateTo(1);
            return _session;
        }

        /// <summary>Close this open: slide up (or cut), then keep the page for the next open. The page itself slides up
        /// (WPF :606-623); the edge goes out at once.</summary>
        public void Close(int session, bool animate)
        {
            if (session == 0 || session != _session) return;
            _session = 0;
            _wantsClose = null;
            DropOpen();
            _openOnHandOver = _revealHeld = false;
            _reveal.Stop();
            _scrim.IsHitTestVisible = false;
            ShowEdge(false);
            PressChip(false);   // WPF :620: the chip pops back as the close starts
            if (animate) AnimateTo(0); else Finish(0);
        }

        private void AnimateTo(double to)
        {
            if (to > 0 && _slideAtMs < 0 && _openWatch.IsRunning) _slideAtMs = _openWatch.ElapsedMilliseconds;
            (_from0, _scrim0, _to) = (_p, _scrimP, to);
            var level = AmbientFxCanvas.Env.Level;
            bool gentle = GentleVisuals.On;
            double span = Math.Abs(to - _p);
            _slideMs = (int)Math.Round(CounterSheetRules.SlideDurationMs(level, gentle) * span);
            _scrimMs = (int)Math.Round(CounterSheetRules.ScrimMs(level, gentle) * Math.Max(span, Math.Abs(to - _scrimP)));
            if (_slideMs <= 0 && _scrimMs <= 0) { Finish(to); return; }
            _watch.Restart();
            _clock.Start();
            Step();
        }

        /// <summary>One frame of the slide (internal: tests step it with a stopped clock).</summary>
        internal void Step(double? atMs = null)
        {
            double ms = atMs ?? _watch.Elapsed.TotalMilliseconds;
            _p = _slideMs <= 0 ? _to : _from0 + (_to - _from0) * CounterSheetRules.EaseOut(ms / _slideMs);
            double h = SlotHeight;
            // Opening from closed: a soft overshoot and settle (Full; half at Reduced; none for Gentle or Off).
            _settleOff = _to > 0 && _from0 <= 0 && _slideMs > 0
                ? CounterSheetRules.OpenOffset(ms / _slideMs, h, CounterSheetRules.OvershootDip(AmbientFxCanvas.Env.Level, GentleVisuals.On, h))
                : double.NaN;
            _scrimP = _scrimMs <= 0 ? _to : _scrim0 + (_to - _scrim0) * Math.Clamp(ms / _scrimMs, 0, 1);
            Apply();
            if (ms >= Math.Max(_slideMs, _scrimMs)) Finish(_to);
        }

        private double SlotHeight => _slot.Bounds.Height > 0 ? _slot.Bounds.Height : double.IsFinite(_slot.Height) ? _slot.Height : 0;

        /// <summary>WPF ApplyProgress (:681): paint one moment of the slide. The page and the waiting card come down from under
        /// the bar by layout margin (a move, never a resize: the native page moves with it), the page's shape cuts whatever is
        /// still above the bar line (all of it while this open has not painted), the scrim fades.</summary>
        private void Apply()
        {
            double h = SlotHeight;
            double off = double.IsNaN(_settleOff) ? CounterSheetRules.SlideOffset(_p, h) : _settleOff;
            double inset = CounterSheetRules.BorderDip + CounterSheetRules.PaddingDip;
            double top = CounterSheetRules.GapUnderBarDip + inset - off;
            _scrim.Opacity = _scrimP;
            var margin = new Thickness(inset, top, inset, inset + off);
            if (_pageSlot.Margin != margin) _pageSlot.Margin = margin;
            if (_card.Margin != margin) _card.Margin = margin;
            _atRest = off == 0;
            _cutDip = Math.Max(0, -top);
            RefreshPage();
        }

        private void Finish(double to)
        {
            _clock.Stop();
            _p = _scrimP = to;
            _settleOff = double.NaN;
            Apply();
            if (to > 0) { ShowEdge(true); OnLanded(); return; }
            _down = false;
            _cardWatch.Stop();
            IsVisible = false;
            PressChip(false);   // WPF :669
            HideAdorners(false);
            RestoreCards();
            // The next open finds the same page waiting for its init: no load between opens.
            _waiting = false;
            _pageShown = false;
            HideCard();
            RefreshPage();
            KeepPage();
            ShowPageToBrowser(CounterSheetRulesHead.PageShownToBrowser(down: false, AmbientFxCanvas.Env.PanelQuiet));   // WPF Finish :666
            try { if (FocusDoorOnClose && DoorWindow.IsActive) DoorWindow.Focus(); } catch (Exception ex) { Log.Debug("PrizeSheet: refocus: {E}", ex.Message); }
            try { Retracted?.Invoke(); } catch (Exception ex) { Log.Debug("PrizeSheet: retracted hook: {E}", ex.Message); }
        }

        // ============================== the reveal (WPF :350-409) ==============================

        private void HoldReveal(TimeSpan wait)
        {
            _revealHeld = true;
            _reveal.Stop();
            _reveal.Interval = wait;
            _reveal.Start();
        }

        /// <summary>The page's first answer was posted (WPF Post :495): two frames for it to paint, then the reveal.</summary>
        private void OnReplyPosted()
        {
            if (_revealHeld && _reveal.Interval > RevealAfterReply) HoldReveal(RevealAfterReply);
        }

        /// <summary>The reveal's tick (internal: tests call it without waiting on the timer).</summary>
        internal void Reveal()
        {
            _reveal.Stop();
            if (!_revealHeld) return;
            _revealHeld = false;
            if (_session == 0 || _disposed) return;
            bool held = _openOnHandOver;
            _openOnHandOver = false;
            RevealPage();
            if (held) AnimateTo(1);
            // One line per open (tester logs): press to slide start, press to the page's first content paint.
            if (_openWatch.IsRunning)
            {
                Log.Information("PrizeSheet: open from {From} ({How}, load {Load}): slide +{Slide} ms, content +{Paint} ms",
                    _from, _how, PageLoads, _slideAtMs, _openWatch.ElapsedMilliseconds);
                _openWatch.Reset();
            }
        }

        /// <summary>WPF ShowPage (:395): the page has painted this open's content and shows over the waiting card, which goes
        /// a frame later (the page's ground is the card's ground, so the hand-over never flashes).</summary>
        private void RevealPage()
        {
            _waiting = false;
            _pageShown = true;
            RefreshPage();
            Dispatcher.UIThread.Post(() => { if (!_waiting && PageOnScreen) HideCard(); }, DispatcherPriority.Background);
        }

        /// <summary>Raises the page's native view over every other native view in the door window (tests swap it; the default
        /// is <see cref="ConditioningControlPanel.Avalonia.Platform.NativeViewCut.Raise"/>). A page with no native window has
        /// nothing to raise.</summary>
        internal static Action<CounterSheetView, Control> PageRaiser { get; set; } = (sheet, page) =>
        {
            if (page is WebHost web)
                ConditioningControlPanel.Avalonia.Platform.NativeViewCut.Raise(web.NativeView?.TryGetPlatformHandle(), TopLevel.GetTopLevel(sheet)?.TryGetPlatformHandle());
        };

        /// <summary>WPF RaiseHwnd (CounterSheetView.cs:597, :733-741), on every open: the page goes above any other native view
        /// in the window (the panel's browser, a video), so one made after the page warmed never draws over the sheet. A native
        /// view made later sits above the earlier ones on both Windows and X11 (audit e7 item 3).</summary>
        private void RaisePage()
        {
            if (_page is not { } page) return;
            try { PageRaiser(this, page); }
            catch (Exception ex) { Log.Debug("PrizeSheet: raise failed: {E}", ex.Message); }
        }

        // ============================== the closed page and the browser (WPF OnAmbientChanged :833-840) ==============================

        /// <summary>How the page is shown to its engine (tests swap it; the default tells the WebHost).</summary>
        internal static Action<Control, bool> PageBrowserVisibility { get; set; } =
            (page, shown) => (page as WebHost)?.SetPageShownToBrowser(shown);

        /// <summary>What the page was last told (null: never told, the engine's own default of shown).</summary>
        internal bool? PageShownToBrowserNow { get; private set; }

        private void ShowPageToBrowser(bool shown)
        {
            if (_veiled) shown = false;   // GUARD: never shown under a Lockdown veil
            if (_page is not { } page || PageShownToBrowserNow == shown) return;
            PageShownToBrowserNow = shown;
            try { PageBrowserVisibility(page, shown); }
            catch (Exception ex) { Log.Debug("PrizeSheet: page visibility: {E}", ex.Message); }
        }

        /// <summary>While the engine, a session or a Lockdown runs the closed sheet's page is hidden to its browser, which then
        /// stops painting it (a kept page is a live compositor beside the overlays); it comes back warm when the show ends,
        /// and an open shows it at once.</summary>
        private void OnAmbientChanged()
        {
            if (_disposed || _down || _page == null) return;
            ShowPageToBrowser(CounterSheetRulesHead.PageShownToBrowser(down: false, AmbientFxCanvas.Env.PanelQuiet));
        }

        /// <summary>WPF ShowEdge (:697): the gold edge and the slab, IN once the sheet has landed (a short fade, Gentle's
        /// floor), OUT at once.</summary>
        private void ShowEdge(bool on)
        {
            int ms = on ? CounterSheetRules.EdgeFadeMs(AmbientFxCanvas.Env.Level, GentleVisuals.On) : 0;
            foreach (var part in new Border[] { _frame, _shadow })
            {
                part.Transitions = null;
                if (ms > 0)
                {
                    part.Opacity = 0;
                    part.Transitions = new global::Avalonia.Animation.Transitions
                        { new global::Avalonia.Animation.DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(ms) } };
                }
                part.Opacity = on ? 1 : 0;
            }
        }

        // ============================== the page on screen ==============================

        // The page should show (handed over and painted, or at rest after its reveal), the slide is at rest, the cut above the bar.
        private bool _pageShown, _veiled, _atRest = true;
        private double _cutDip;
        private (int W, int H, int Top) _shapeKey = (-1, -1, -1);

        /// <summary>The door's Lockdown veil is up (tests).</summary>
        internal bool Veiled => _veiled;

        /// <summary>The page's native view is on screen (tests).</summary>
        internal bool PageOnScreen => _pageSlot.IsVisible;

        /// <summary>The page's native shape as last set (tests): device pixels of the page left showing.</summary>
        internal global::Avalonia.PixelRect[]? PageShapeNow { get; private set; }

        /// <summary>Shapes a native page (tests swap it). False = this platform or this page refuses a shape: the page then shows
        /// only at rest and the waiting card slides in its place. A page with no native window needs no shape.</summary>
        internal static Func<Control, global::Avalonia.PixelRect[], bool> PageShaper { get; set; } = (page, rects) =>
            page is not WebHost web || ConditioningControlPanel.Avalonia.Platform.NativeViewCut.Shape(web.NativeView?.TryGetPlatformHandle(), rects, TopLevel.GetTopLevel(web)?.TryGetPlatformHandle());

        /// <summary>Put the page and the card on screen for this moment: the page where it should show and its shape holds
        /// (or it is at rest), the card while this open waits or wherever the page cannot travel.</summary>
        private void RefreshPage()
        {
            bool wanted = _pageShown && !_veiled && _page != null;
            bool shaped = wanted && ShapePage();
            bool show = wanted && (shaped || _atRest);
            if (_pageSlot.IsVisible != show) _pageSlot.IsVisible = show;
            if (_waiting || (_pageShown && !show && !_veiled && _down)) { if (!_card.IsVisible) ShowCard(); }
        }

        /// <summary>WPF ApplyRegion (:710): the page's native window rounded like the frame's inside, minus the top that is
        /// still above the bar line. True when the shape holds (or the page needs none).</summary>
        private bool ShapePage()
        {
            if (_page == null) return false;
            double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            var size = _pageSlot.Bounds.Size;
            double w0 = Math.Max(0, (_slot.Bounds.Width > 0 ? _slot.Bounds.Width : double.IsFinite(_slot.Width) ? _slot.Width : 0)
                - 2 * (CounterSheetRules.BorderDip + CounterSheetRules.PaddingDip));
            double h0 = Math.Max(0, SlotHeight - CounterSheetRules.GapUnderBarDip - 2 * (CounterSheetRules.BorderDip + CounterSheetRules.PaddingDip));
            int w = (int)Math.Ceiling((size.Width > 0 ? size.Width : w0) * scale), h = (int)Math.Ceiling((size.Height > 0 ? size.Height : h0) * scale);
            int top = Math.Min(h, (int)Math.Round(_cutDip * scale));
            var key = (w, h, top);
            if (key == _shapeKey && PageShapeNow != null) return true;
            var rects = CounterSheetRulesHead.PageShape(w, h, top, (int)Math.Round(CounterSheetRules.InnerRadiusDip * scale));
            bool ok;
            try { ok = PageShaper(_page, rects); }
            catch (Exception ex) { Log.Debug("PrizeSheet: shape failed: {E}", ex.Message); ok = false; }
            if (!ok) { _shapeKey = (-1, -1, -1); PageShapeNow = null; return false; }
            _shapeKey = key;
            PageShapeNow = rects;
            return true;
        }

        /// <summary>GUARD (audit c27 item 8): the launcher's Lockdown veil rose or fell. The sheet sits under the veil in the
        /// tree, but its page is a native view that draws over every managed layer, the veil too, and would take keys the veil
        /// swallows: while the veil is up the page is hidden (and hidden to its browser); when the veil falls a landed sheet
        /// shows its page again. Stricter than WPF, whose page HWND stays over the veil.</summary>
        internal void SetVeiled(bool on)
        {
            if (_veiled == on) return;
            _veiled = on;
            RefreshPage();
            if (on) ShowPageToBrowser(false);
            else ShowPageToBrowser(_down || CounterSheetRulesHead.PageShownToBrowser(down: false, AmbientFxCanvas.Env.PanelQuiet));
        }

        // ============================== the frame ==============================

        /// <summary>Place the slot, slab and scrim under the bar for the window as it is now. False = no room.</summary>
        private bool PlaceSlot()
        {
            try
            {
                if (!_bar.IsEffectivelyVisible || _bar.TranslatePoint(default, this) is not { } tl
                    || _bar.TranslatePoint(new Point(_bar.Bounds.Width, _bar.Bounds.Height), this) is not { } br) return false;
                double w = Bounds.Width, h = Bounds.Height;
                if (CounterSheetRules.Frame(new SheetSize(w, h), new SheetRect(tl.X, tl.Y, br.X - tl.X, br.Y - tl.Y),
                        CounterSheetRules.SideInsetDip, CounterSheetRules.BottomInsetDip, CounterSheetRules.MinWidthDip,
                        CounterSheetRules.MinHeightDip) is not { } f) return false;
                _slot.Margin = new Thickness(f.Left, f.Top, 0, 0);
                (_slot.Width, _slot.Height) = (f.Width, f.Height);
                double sd = CounterSheetRules.ShadowDip, gap = CounterSheetRules.GapUnderBarDip;
                _shadow.Margin = new Thickness(f.Left + sd, f.Top + gap + sd, 0, 0);
                (_shadow.Width, _shadow.Height) = (f.Width, Math.Max(0, f.Height - gap));
                // From the bar's top down (the rail and header too), with a hole where the wallet chip is, rounded 10 (WPF
                // PlaceSlot :760-766). A game sheet's strip dims itself, so its scrim starts under it.
                double top = _walletChip == null ? Math.Max(0, f.Top) : Math.Max(0, tl.Y);
                _scrim.Margin = new Thickness(0, top, 0, 0);
                var all = new RectangleGeometry(new Rect(0, 0, Math.Max(0, w), Math.Max(0, h - top)));
                _scrim.Clip = WalletChipRect() is { } chip
                    ? new CombinedGeometry(GeometryCombineMode.Exclude, all,
                        new RectangleGeometry(new Rect(chip.X - 3, chip.Y - top - 3, chip.Width + 6, chip.Height + 6), 10, 10))
                    : null;
                _shapeKey = (-1, -1, -1);
                return true;
            }
            catch (Exception ex) { Log.Debug("PrizeSheet: place failed: {E}", ex.Message); return false; }
        }

        private Rect? WalletChipRect()
        {
            if (_walletChip?.Invoke() is not { IsEffectivelyVisible: true } c || c.TranslatePoint(default, this) is not { } at) return null;
            return new Rect(at, c.Bounds.Size);
        }

        private void OnResized()
        {
            if (!_down) return;
            if (!PlaceSlot()) { _wantsClose?.Invoke("no-room"); return; }
            Apply();
            OnLanded();
        }

        /// <summary>Preview bug 52: the page's native shape is sized from the page slot's bounds, but a resize (or an open
        /// after the window changed size) shapes it before the slot is laid out at its new size, so the shape kept the old
        /// size and the Dressing Room showed only in a rectangle of it after a maximize. Once layout has the slot's new size,
        /// the page is shaped again (the shape's own key skips a size that did not change).</summary>
        private void OnPageSlotResized()
        {
            if (_disposed || _page == null || !_down) return;
            RefreshPage();
        }

        private global::Avalonia.Controls.Primitives.AdornerLayer? _adorners;

        /// <summary>The door's adorner layer draws over its whole tree, the sheet too (the launcher's card sheens sit
        /// there): it goes while the sheet is down and comes back when it is up.</summary>
        private void HideAdorners(bool down)
        {
            if (down) _adorners = global::Avalonia.Controls.Primitives.AdornerLayer.GetAdornerLayer(this);
            if (_adorners != null) _adorners.IsVisible = !down;
            if (!down) _adorners = null;
        }

        /// <summary>Every open window to look at (tests swap it): the door's own and the app's.</summary>
        internal static Func<Window, IEnumerable<Window>> CardCandidates { get; set; } = door =>
        {
            var all = new List<Window>(door.OwnedWindows.OfType<Window>());
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
                foreach (var w in life.Windows) if (!all.Contains(w)) all.Add(w);
            return all;
        };

        /// <summary>The door's floating cards hidden while the sheet is down (tests).</summary>
        internal IReadOnlyList<Window> HiddenCards => _hiddenCards;

        /// <summary>WPF HideCards (:908): the door's floating cards (a passive startup card, "What moved") are separate windows
        /// and would float over the sheet: hidden while it is down, the passive cards nobody owns too (a server announcement
        /// opens unowned), shown again once it is up.</summary>
        private void HideCards()
        {
            try
            {
                foreach (var w in CardCandidates(DoorWindow))
                {
                    bool passive = w is ConditioningControlPanel.Services.Startup.IPassiveStartupSurface;
                    if ((ReferenceEquals(w.Owner, DoorWindow) || (w.Owner == null && passive))
                        && SheetHostRules.HidesWhileDown(w.IsVisible, passive || w is ConditioningControlPanel.Avalonia.Views.Windows.WhatMovedCard) && !_hiddenCards.Contains(w))
                    {
                        w.Hide();
                        _hiddenCards.Add(w);
                    }
                }
            }
            catch (Exception ex) { Log.Debug("PrizeSheet: hide cards: {E}", ex.Message); }
        }

        private void RestoreCards()
        {
            if (_hiddenCards.Count == 0 || !DoorWindow.IsVisible || _down) return;
            var cards = _hiddenCards.ToArray();
            _hiddenCards.Clear();
            foreach (var w in cards)
                try { w.Show(); } catch (InvalidOperationException) { /* closed while hidden */ } catch (Exception ex) { Log.Debug("PrizeSheet: restore card: {E}", ex.Message); }
        }

        // ============================== the page (CounterSheetView.Page.cs) ==============================

        /// <summary>Hooks the page bridge fills in; without it the sheet is the frame alone.</summary>
        partial void WirePage();
        partial void EnsurePage();
        partial void DropOpen();
        partial void OnLanded();
        partial void KeepPage();
        partial void DropPage();

        // ============================== the door ==============================

        private void OnDoorHidden()
        {
            if (!_down) return;
            var ask = _wantsClose;
            Finish(0);   // a hidden window cannot slide: cut
            ask?.Invoke("door-hidden");
        }

        private void OnDoorClosed()
        {
            var ask = _wantsClose;
            _disposed = true;
            AmbientFxCanvas.Env.MotionGateChanged -= OnAmbientChanged;
            _clock.Stop();
            _reveal.Stop();
            _cardWatch.Stop();
            _hiddenCards.Clear();
            HideCard();
            PressChip(false);
            DropPage();
            ask?.Invoke("door-closed");
        }

        // ============================== the waiting card ==============================

        /// <summary>WPF MakePlaceholder: the page's night ground, its title band and a gold star with a slow pulse
        /// (Off and Gentle hold it still). No words: it is there for a moment.</summary>
        private Border MakeCard(IBrush ink)
        {
            var star = new Path
            {
                Data = Geometry.Parse("M 12,0 L 15.4,7.6 23.6,8.4 17.4,13.9 19.2,22 12,17.8 4.8,22 6.6,13.9 0.4,8.4 8.6,7.6 Z"),
                Fill = new SolidColorBrush(Gold), Stroke = ink, StrokeThickness = 1.4, StrokeJoin = PenLineJoin.Round,
                Width = 46, Height = 46, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = RelativePoint.Center, RenderTransform = _starPulse,
            };
            double r = CounterSheetRules.InnerRadiusDip;
            var band = new Border
            {
                Height = 64, VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(Slab), BorderBrush = ink,
                BorderThickness = new Thickness(0, 0, 0, CounterSheetRules.InkDip), CornerRadius = new CornerRadius(r, r, 0, 0),
            };
            var g = new Panel();
            g.Children.Add(band);
            g.Children.Add(star);
            return new Border { Background = new SolidColorBrush(Night), CornerRadius = new CornerRadius(r), Child = g, IsHitTestVisible = false, ClipToBounds = true };
        }

        private void ShowCard()
        {
            _pulseGen++;
            _card.IsVisible = true;
            var (amp, ms) = CounterSheetRules.StarPulse(AmbientFxCanvas.Env.Level, GentleVisuals.On);
            _starPulse.Transitions = null;
            (_starPulse.ScaleX, _starPulse.ScaleY) = (1, 1);
            if (amp <= 0) return;
            // A breathing star on the card's own transitions: one half-period each way while the card shows.
            var t = TimeSpan.FromMilliseconds(ms);
            _starPulse.Transitions = new global::Avalonia.Animation.Transitions
            {
                new global::Avalonia.Animation.DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = t, Easing = new global::Avalonia.Animation.Easings.SineEaseInOut() },
                new global::Avalonia.Animation.DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = t, Easing = new global::Avalonia.Animation.Easings.SineEaseInOut() },
            };
            double grow = 1 + amp;
            int gen = ++_pulseGen;
            void Breathe()
            {
                if (gen != _pulseGen || !_card.IsVisible || _starPulse.Transitions == null) return;
                grow = grow > 1 ? 1 - amp : 1 + amp;
                (_starPulse.ScaleX, _starPulse.ScaleY) = (grow, grow);
                DispatcherTimer.RunOnce(Breathe, t);
            }
            Breathe();
        }

        private int _pulseGen;

        private void HideCard()
        {
            _pulseGen++;
            _starPulse.Transitions = null;
            (_starPulse.ScaleX, _starPulse.ScaleY) = (1, 1);
            _card.IsVisible = false;
        }
    }
}
