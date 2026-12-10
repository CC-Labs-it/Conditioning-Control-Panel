using System;
using System.Collections.Generic;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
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
    /// a Sparkles wallet bar (the launcher, the panel), laid over that window's root panel: a scrim over
    /// everything from the bar down with a hole round the wallet chip (the chip stays the door, a press on it is
    /// the second press), and the sheet itself inset inside the window (Core <see cref="CounterSheetRules.Frame"/>):
    /// night ground, an ink outline, a gold band, rounded corners and a plum slab down-right (one lamp top-left).
    ///
    /// <para>AIRSPACE, decided differently from WPF. WPF cut the page's HWND with a window region every frame of
    /// the slide; the Avalonia web view is a native child too, and NativeControlHost follows neither transforms nor
    /// rounded clips. So here the managed frame slides with the waiting card in it (night ground, title band, a
    /// gold star) and the page shows only once the sheet is down, and hides the moment the close starts. Motion Off
    /// cuts, Reduced halves, Gentle never slides and only fades the scrim (the same Core rules as WPF).</para>
    ///
    /// <para>One page per door, kept between opens (CONTRACT.md "Reuse"): after a close a page that served an open
    /// is sent <c>reset</c> and the next open takes it as it stands; no <c>ready</c> within 400 ms loads it again.
    /// The bridge mirrors GameWindow's: navigation locked to the page's own origin, <c>ready</c> then queued frames,
    /// <c>log</c> to the app log, every other frame to the open counter only. WARMED like WPF (ScheduleWarm): the page
    /// is made and loaded <see cref="CounterSheetRules.WarmDelayMs"/> after the door shows (again when a hidden door shows
    /// later), hidden and waiting for its <c>init</c>, so the first press does not wait on a cold page. A game sheet never
    /// warms (it opens cold).</para>
    /// </summary>
    internal sealed partial class CounterSheetView : Panel
    {
        /// <summary>sheet.css <c>--night</c>, <c>--gold</c>, the ink and <c>--night-3</c> (WPF CounterSheetView.cs:57-67).</summary>
        internal static readonly Color Night = Color.FromRgb(0x2A, 0x17, 0x40), Gold = Color.FromRgb(0xFF, 0xD2, 0x4A),
            Ink = Color.FromRgb(0x1C, 0x0A, 0x22), Slab = Color.FromRgb(0x45, 0x28, 0x6A);

        private readonly Control _bar;
        private readonly string _from;
        private readonly Func<Control?>? _walletChip;
        private readonly Border _scrim, _shadow, _frame, _card;
        private readonly Panel _slot, _pageSlot;
        private readonly TranslateTransform _slide = new();
        private readonly ScaleTransform _starPulse = new(1, 1);
        private readonly FrameClock _clock;   // the window's own frames, never a per-view timer (AmbientBeatLoopsTests)
        private readonly Stopwatch _watch = new();
        private bool _down, _disposed;

        // This open (0 = none) and who hears its close requests.
        private int _session;
        // Numbered across every sheet (the launcher's, the panel's, each game's): the host matches a late close ask by number,
        // so one sheet's stale ask can never close another sheet's open with the same number.
        private static int _sessions;
        private Action<string>? _wantsClose;

        // The slide.
        private double _p, _from0, _to, _scrimP, _scrim0;
        private int _slideMs, _scrimMs;

        public Window DoorWindow { get; }

        /// <summary>The sheet is down or on its way (an open owns it).</summary>
        internal bool IsDown => _down;

        /// <summary>Slide progress, 0 up and 1 down (tests).</summary>
        internal double Progress => _p;

        /// <summary>The scrim, so a game sheet's strip over the window's top edge dims with it (WPF ScrimLayer).</summary>
        internal Border ScrimLayer => _scrim;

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
            _pageSlot = new Panel { IsVisible = false };
            _card = MakeCard(ink);
            var inner = new Panel();
            inner.Children.Add(_card);
            inner.Children.Add(_pageSlot);
            _frame = new Border
            {
                Background = new SolidColorBrush(Night), BorderBrush = ink, BorderThickness = new Thickness(CounterSheetRules.InkDip),
                CornerRadius = new CornerRadius(CounterSheetRules.CornerRadiusDip), Margin = new Thickness(0, CounterSheetRules.GapUnderBarDip, 0, 0),
                RenderTransform = _slide,
                Child = new Border
                {
                    BorderBrush = new SolidColorBrush(Gold), BorderThickness = new Thickness(CounterSheetRules.BorderDip - CounterSheetRules.InkDip),
                    CornerRadius = new CornerRadius(CounterSheetRules.CornerRadiusDip - CounterSheetRules.InkDip),
                    Padding = new Thickness(CounterSheetRules.PaddingDip), ClipToBounds = true, Child = inner,
                },
            };
            // The slot clips the slide at the bar line: nothing of the frame shows above it.
            _slot = new Panel { ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            _slot.Children.Add(_frame);
            Children.Add(_scrim);
            Children.Add(_shadow);
            Children.Add(_slot);
            _clock = new FrameClock(this) { Interval = TimeSpan.FromSeconds(1.0 / 60) };
            _clock.Tick += (_, _) => Step();
            WirePage();
            SizeChanged += (_, _) => OnResized();
            door.PropertyChanged += (_, e) =>
            {
                if (e.Property != Visual.IsVisibleProperty) return;
                if (e.NewValue is false) OnDoorHidden();
                else if (!_down) ScheduleWarm();   // WPF OnDoorVisibleChanged: a hidden door warms when it shows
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
            Apply(0);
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
            _session = ++_sessions;
            _wantsClose = wantsClose;
            _down = true;
            HideAdorners(true);
            _scrim.IsHitTestVisible = true;
            ShowCard();
            ShowPage(false);
            PressChip(true);   // WPF :600
            AnimateTo(1);
            return _session;
        }

        /// <summary>Close this open: slide up (or cut), then keep the page for the next open.</summary>
        public void Close(int session, bool animate)
        {
            if (session == 0 || session != _session) return;
            _session = 0;
            _wantsClose = null;
            DropOpen();
            _scrim.IsHitTestVisible = false;
            ShowPage(false);
            ShowCard();
            PressChip(false);   // WPF :620: the chip pops back as the close starts
            if (animate) AnimateTo(0); else Finish(0);
        }

        private void AnimateTo(double to)
        {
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
            double h = _slot.Bounds.Height;
            double off = _to > 0 && _from0 <= 0 && _slideMs > 0
                ? CounterSheetRules.OpenOffset(ms / _slideMs, h, CounterSheetRules.OvershootDip(AmbientFxCanvas.Env.Level, GentleVisuals.On, h))
                : CounterSheetRules.SlideOffset(_p, h);
            _scrimP = _scrimMs <= 0 ? _to : _scrim0 + (_to - _scrim0) * Math.Clamp(ms / _scrimMs, 0, 1);
            Apply(off);
            if (ms >= Math.Max(_slideMs, _scrimMs)) Finish(_to);
        }

        private void Apply(double offset)
        {
            _slide.Y = -offset;
            _scrim.Opacity = _scrimP;
        }

        private void Finish(double to)
        {
            _clock.Stop();
            _p = _scrimP = to;
            Apply(CounterSheetRules.SlideOffset(to, _slot.Bounds.Height));
            if (to > 0) { ShowEdge(true); OnLanded(); return; }
            ShowEdge(false);
            _down = false;
            IsVisible = false;
            PressChip(false);   // WPF :669
            HideAdorners(false);
            KeepPage();
            ShowPageToBrowser(CounterSheetRulesHead.PageShownToBrowser(down: false, AmbientFxCanvas.Env.PanelQuiet));   // WPF Finish :666
            try { if (FocusDoorOnClose && DoorWindow.IsActive) DoorWindow.Focus(); } catch (Exception ex) { Log.Debug("PrizeSheet: refocus: {E}", ex.Message); }
            try { Retracted?.Invoke(); } catch (Exception ex) { Log.Debug("PrizeSheet: retracted hook: {E}", ex.Message); }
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

        /// <summary>The slab down-right: IN once the sheet has landed (a short fade, Gentle's floor), OUT at once.</summary>
        private void ShowEdge(bool on)
        {
            _shadow.Transitions = null;
            int ms = on ? CounterSheetRules.EdgeFadeMs(AmbientFxCanvas.Env.Level, GentleVisuals.On) : 0;
            if (ms > 0)
                _shadow.Transitions = new global::Avalonia.Animation.Transitions
                    { new global::Avalonia.Animation.DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(ms) } };
            _shadow.Opacity = on ? 1 : 0;
        }

        /// <summary>The live page only at rest (the native view never slides); the waiting card otherwise.</summary>
        private void ShowPage(bool on)
        {
            _pageShown = on;
            _pageSlot.IsVisible = on && !_veiled;
            if (on) HideCard();
        }

        private bool _pageShown, _veiled;

        /// <summary>The door's Lockdown veil is up (tests).</summary>
        internal bool Veiled => _veiled;

        /// <summary>The page's native view is on screen (tests: it is hidden while a veil is up).</summary>
        internal bool PageOnScreen => _pageSlot.IsVisible;

        /// <summary>GUARD (audit c27 item 8): the launcher's Lockdown veil rose or fell. The sheet sits under the veil in the
        /// tree, but its page is a native view that draws over every managed layer, the veil too, and would take keys the veil
        /// swallows: while the veil is up the page is hidden (and hidden to its browser); when the veil falls a landed sheet
        /// shows its page again. Stricter than WPF, whose page HWND stays over the veil.</summary>
        internal void SetVeiled(bool on)
        {
            if (_veiled == on) return;
            _veiled = on;
            _pageSlot.IsVisible = _pageShown && !on;
            if (on) ShowPageToBrowser(false);
            else if (_down) ShowPageToBrowser(true);
            else ShowPageToBrowser(CounterSheetRulesHead.PageShownToBrowser(down: false, AmbientFxCanvas.Env.PanelQuiet));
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
                // From the bar's top down (the rail and header too), with a hole where the wallet chip is. A game sheet's
                // strip dims itself, so its scrim starts under it (WPF PlaceSlot :760).
                double top = _walletChip == null ? Math.Max(0, f.Top) : Math.Max(0, tl.Y);
                _scrim.Margin = new Thickness(0, top, 0, 0);
                var all = new RectangleGeometry(new Rect(0, 0, Math.Max(0, w), Math.Max(0, h - top)));
                _scrim.Clip = WalletChipRect() is { } chip
                    ? new CombinedGeometry(GeometryCombineMode.Exclude, all,
                        new RectangleGeometry(new Rect(chip.X - 3, chip.Y - top - 3, chip.Width + 6, chip.Height + 6)))
                    : null;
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
            Apply(CounterSheetRules.SlideOffset(_p, _slot.Bounds.Height));
            OnLanded();
        }

        private global::Avalonia.Controls.Primitives.AdornerLayer? _adorners;

        /// <summary>The door's adorner layer draws over its whole tree, the sheet too (the launcher's card sheens sit
        /// there): it goes while the sheet is down and comes back when it is up (WPF hid the door's floating cards).</summary>
        private void HideAdorners(bool down)
        {
            if (down) _adorners = global::Avalonia.Controls.Primitives.AdornerLayer.GetAdornerLayer(this);
            if (_adorners != null) _adorners.IsVisible = !down;
            if (!down) _adorners = null;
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
            return new Border { Background = new SolidColorBrush(Night), CornerRadius = new CornerRadius(r), Child = g, IsHitTestVisible = false };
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
