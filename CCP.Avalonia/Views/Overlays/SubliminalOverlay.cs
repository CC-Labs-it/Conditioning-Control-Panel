using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;   // SubliminalCard
using ConditioningControlPanel.Avalonia.Views.Features;   // ScreenList
using Serilog;
using ConditioningControlPanel.Services.Safety;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// The head half of WPF <c>SubliminalService.ShowSubliminalVisuals</c>
    /// (ConditioningControlPanel/Services/Subliminal/SubliminalService.cs:666): one card per
    /// targeted screen, full-screen, click-through, override-redirect, faded 50 ms in, held
    /// SubliminalDuration x 17 ms (min 100), faded 50 ms out, to SubliminalOpacity. Core
    /// <see cref="CoreSubliminal"/> decides when and which phrase and calls <see cref="Show"/>.
    ///
    /// <para>A new card replaces the one on screen (WPF reuses one keep-alive window per screen,
    /// and SubliminalLayer draws the most recent card only).</para>
    ///
    /// <para>Whisper audio, ducking, XP and the Bambi Freeze/Reset pair: <see cref="SubliminalWhisperShow"/>.
    /// SubliminalStealsFocus opts into activation after a passive show, still click-through.
    /// Solid mode, or any card with UnifiedOverlayHost on, uses the shared passive host; focus requests
    /// and a live video stay on classic cards. Under the unified host a worn word style other than
    /// Classic draws through Core's own <c>SubliminalLayer</c> on that host (SubliminalOverlay.Styled.cs).</para>
    /// </summary>
    internal static partial class SubliminalOverlay
    {
        private static readonly List<SubliminalOverlayWindow> Active = new();
        internal static int ActiveCardCount => Active.Count + HostedCards.Count + StyledCards.Count;
        /// <summary>The card windows of their own (WPF GetSubliminalWindowHandles), for the attention layer's forced raise.</summary>
        internal static IReadOnlyList<Window> ClassicWindows => Active;
        private static object? _drawingOwner, _visibleOwner;
        internal static void WithOwner(object owner, Action draw)
        {
            var previous = _drawingOwner;
            try { _drawingOwner = owner; draw(); } finally { _drawingOwner = previous; }
        }
        // A retired one-shot only blanks the cards (WPF BlankCards); the Afterglow line stays.
        internal static void CloseOwned(object owner) { if (ReferenceEquals(_visibleOwner, owner)) { ClearCards(); ReleaseHosts(); } }
        // WPF SubliminalService.cs:609-629: notify only after the delayed show is admitted.
        internal static event Action? Displayed;
        private static bool _warnedUnavailable;
        private static readonly Dictionary<PixelRect, (SharedOverlayHost.Lease Lease, int Cards)> Hosts = new();
        private static readonly List<Action> RetireHosted = new();
        private static readonly List<Grid> HostedCards = new();
        // Test seams for the native checks Show makes.
        internal static Func<bool> IsAvailable = () => X11Overlay.IsAvailable;
        internal static Func<int> VideoWindowCount = () => MandatoryVideoOverlay.Instance.Windows.Count;
        internal static Func<Window, PixelRect, bool> ConfigureClassic = (w, bounds) =>
            X11Overlay.SetClickThrough(w, true) && X11Overlay.SetOpacity(w, 0) && X11Overlay.SetOverrideRedirect(w, bounds);

        /// <summary>Solid mode goes to the shared stage unless focus is requested or a mandatory video owns the screen.</summary>
        internal static bool UseSolidHost(bool solidMode, bool stealsFocus, int liveVideoWindows) =>
            solidMode && !stealsFocus && liveVideoWindows == 0;

        internal static bool ShowHosted(PixelRect bounds, string text, double alpha, TimeSpan hold,
            Action<Action, TimeSpan>? schedule = null, TimeSpan? fadeIn = null, TimeSpan? fadeOut = null)
        {
            var retired = false;
            var timers = new List<IDisposable>();
            Action<Action, TimeSpan> sched = schedule ?? ((action, delay) =>
            {
                if (!retired) timers.Add(DispatcherTimer.RunOnce(action, delay));
            });
            SharedOverlayHost.Lease lease;
            if (Hosts.TryGetValue(bounds, out var entry))
            {
                lease = entry.Lease;
                Hosts[bounds] = (lease, entry.Cards + 1);
            }
            else
            {
                var acquired = SharedOverlayHost.Acquire(bounds, syncTint: false);
                if (acquired == null) return false;
                lease = acquired;
                Hosts.Add(bounds, (lease, 1));
            }
            var card = SubliminalOverlayWindow.Build(text, CoreSettings.Current);
            card.Opacity = 0;
            // WPF SubliminalService.cs:820-821: legacy solid cards sit above hosted flashes (1000).
            card.ZIndex = CoreSettings.Current.UnifiedOverlayHost ? Services.Compositor.CompositorLayers.Subliminal : 1200;
            lease.Canvas.Children.Add(card);
            HostedCards.Add(card);
            RestackStages();
            Action retire = () =>
            {
                if (retired) return;
                retired = true;
                foreach (var t in timers) t.Dispose();
                timers.Clear();
                lease.Canvas.Children.Remove(card);
                HostedCards.Remove(card);
                if (Hosts.TryGetValue(bounds, out var cur))
                    Hosts[bounds] = (cur.Lease, Math.Max(0, cur.Cards - 1));
            };
            RetireHosted.Add(retire);
            void Finish()
            {
                if (retired) return;
                retire();
                RetireHosted.Remove(retire);
                // Free this monitor's stage lease as soon as its last card finishes instead of holding
                // full-screen surfaces open during idle gaps between subliminal flashes.
                ReleaseEmptyHost(bounds);
            }
            // Gentle Visuals scales the fade here as on the classic path (FadeDuration/Ramp) and WPF
            // SubliminalService.cs:636-637, which scales it before choosing host or classic.
            var fade = fadeIn ?? SubliminalOverlayWindow.FadeDuration;
            var fadeOutSpan = fadeOut ?? SubliminalOverlayWindow.FadeDuration;
            var started = false;
            // As on the classic card, the envelope starts at the stage's first frame; one that never comes retires the card.
            sched(() => { if (!started) Finish(); }, TimeSpan.FromSeconds(3));
            try
            {
                SubliminalOverlayWindow.RequestFrame(TopLevel.GetTopLevel(lease.Canvas)!, _ =>
                {
                    if (retired || started) return;
                    started = true;
                    void Step(double value, TimeSpan at) => sched(() =>
                    {
                        if (!retired) card.Opacity = Math.Clamp(value, 0, 1);
                    }, at);
                    var steps = SubliminalOverlayWindow.FadeSteps(fade);
                    for (var i = 1; i <= steps; i++) Step(alpha * i / steps, fade * i / steps);
                    var outSteps = SubliminalOverlayWindow.FadeSteps(fadeOutSpan);
                    for (var i = 1; i <= outSteps; i++) Step(alpha * (1 - (double)i / outSteps), fade + hold + fadeOutSpan * i / outSteps);
                    sched(Finish, fade + hold + fadeOutSpan);
                });
            }
            catch { Finish(); return false; }
            return true;
        }

        /// <summary>WPF draws every effect family on one compositor in <see cref="global::ConditioningControlPanel.Services.Compositor.CompositorLayers"/>
        /// order (Flash 30 &lt; Subliminal 40 &lt; Bubbles 45 &lt; BouncingText 50 &lt; Spiral 60 &lt; PinkTint 70). Here each family
        /// may own separate topmost windows: raise the stage, then
        /// re-raise every later family in that order. Flashes call this after they map (they sit under the card).</summary>
        internal static void RestackStages()
        {
            // WPF OverlayService.ReassertZOrder (#497, SubliminalOverVideo.cs:9-12) pins the compositor, spiral and tint
            // below a playing video: with one up, raising anything here would bury the clip.
            if (HostedCards.Count + StyledCards.Count == 0 || VideoWindowCount() > 0) return;
            // PinkFilterUnderEffects puts the tint at PinkTintUnder (35): over a flash (30), under the stage (40).
            if (CoreSettings.Current.PinkFilterUnderEffects) RaiseAll(PinkFilterOverlay.Shown);
            foreach (var entry in Hosts.Values) entry.Lease.Raise(syncTint: false);
            IEnumerable<Window> above = PinkFilterOverlay.EffectWindows()
                .Where(w => w is BubbleOverlayWindow or BouncingTextOverlayWindow or SpiralOverlayWindow)
                .OrderBy(w => w is BubbleOverlayWindow ? 0 : w is BouncingTextOverlayWindow ? 1 : 2);
            if (!CoreSettings.Current.PinkFilterUnderEffects) above = above.Concat(PinkFilterOverlay.Shown);
            RaiseAll(above);
        }

        private static void RaiseAll(IEnumerable<Window> windows)
        {
            foreach (var w in windows.ToArray())
            {
                try { PinkFilterOverlay.RaiseWindow(w); }
                catch (Exception ex) { Log.Debug("Subliminal: compositor-order raise failed: {E}", ex.Message); }
            }
        }

        private static void ClearCards()
        {
            foreach (var retire in RetireHosted) retire();
            RetireHosted.Clear();
            _visibleOwner = null;
            foreach (var w in Active.ToList()) w.Close();
        }

        private static void ReleaseEmptyHost(PixelRect bounds)
        {
            if (Hosts.TryGetValue(bounds, out var cur) && cur.Cards <= 0)
            {
                Hosts.Remove(bounds);
                cur.Lease.Dispose();
            }
        }

        private static void ReleaseEmptyHosts()
        {
            foreach (var bounds in Hosts.Where(kv => kv.Value.Cards <= 0).Select(kv => kv.Key).ToArray())
                ReleaseEmptyHost(bounds);
        }

        private static void ReleaseHosts()
        {
            foreach (var entry in Hosts.Values) entry.Lease.Dispose();
            Hosts.Clear();
        }

        // WPF SubliminalService.cs:1088: exclude the text, not its full-screen host. Both paths count while
        // they are visibly flashing: a classic card window and a card on the shared solid-mode stage.
        internal static IReadOnlyList<System.Drawing.Rectangle> ActiveTextRects()
        {
            var rects = new List<System.Drawing.Rectangle>();
            foreach (var w in Active)
                if (w.IsVisible && w.IsFlashing && w.Content is Grid grid) AddText(rects, grid);
            foreach (var card in HostedCards)
                if (card.Opacity > 0.01) AddText(rects, card);
            // A styled card is Core's layer: its own padded text rects, as WPF's (SubliminalLayer.GetActiveTextRectsPx).
            foreach (var card in StyledCards) rects.AddRange(card.Layer.GetActiveTextRectsPx());
            rects.AddRange(AfterglowLineOverlay.ActiveTextRects());   // the Afterglow line is drawn text too
            return rects;
        }

        // The card's own text is its last TextBlock (Build: outline copies first). Physical pixels, padded 40 DIP.
        private static void AddText(List<System.Drawing.Rectangle> rects, Grid grid)
        {
            if (TopLevel.GetTopLevel(grid) is not Window w || !w.IsVisible) return;
            if (grid.Children.OfType<TextBlock>().LastOrDefault() is not { } text) return;
            if (string.IsNullOrEmpty(text.Text) || text.Bounds.Width <= 0 || text.Bounds.Height <= 0) return;
            if (text.TranslatePoint(new Point(0, 0), w) is not { } pos) return;
            var k = w.RenderScaling;
            const double pad = 40;
            var left = w.Position.X + (int)Math.Floor((pos.X - pad) * k);
            var top = w.Position.Y + (int)Math.Floor((pos.Y - pad) * k);
            var right = w.Position.X + (int)Math.Ceiling((pos.X + text.Bounds.Width + pad) * k);
            var bottom = w.Position.Y + (int)Math.Ceiling((pos.Y + text.Bounds.Height + pad) * k);
            rects.Add(new System.Drawing.Rectangle(left, top, right - left, bottom - top));
        }

        /// <summary>Draw one card for <paramref name="text"/> on every targeted screen; <paramref name="opacity"/>
        /// (percent) overrides the setting, as WPF FlashSubliminalCustom's does, and so do
        /// <paramref name="fadeInMs"/> and <paramref name="fadeOutMs"/> (WPF SubliminalService.cs:634-637).</summary>
        public static void Show(Visual host, string text, int? opacity = null, int? durationMs = null,
            int? fadeInMs = null, int? fadeOutMs = null)
        {
            if (!IsAvailable())
            {
                if (!_warnedUnavailable) Log.Warning("Subliminal: this platform cannot show click-through overlays, so subliminals are skipped");
                _warnedUnavailable = true;
                return;
            }
            var screens = ScreenList.Enumerate(host);
            if (screens.Count == 0) return;

            ClearCards();
            _visibleOwner = _drawingOwner;
            var s = CoreSettings.Current;
            var primary = Math.Max(0, screens.ToList().FindIndex(x => x.IsPrimary));
            var hold = Hold(s.SubliminalDuration, durationMs);
            var alpha = SubliminalCard.Alpha(opacity ?? s.SubliminalOpacity);
            var (fadeIn, fadeOut) = (SubliminalOverlayWindow.Fade(fadeInMs), SubliminalOverlayWindow.Fade(fadeOutMs));
            // WPF SubliminalService.cs:768-769: the worn word style and its motion, read for every card.
            var (style, motion) = Look();
            bool barkRaised = false;
            foreach (var i in PinkFilterOverlay.ResolveScreenIndices(Services.UI.MonitorTarget.FollowGlobal, s.GlobalTargetMonitor, s.DualMonitorEnabled, screens.Count, primary))
            {
                // WPF SubliminalService.cs:651-659 (SubliminalOverVideo.cs:29): the unified host takes ordinary cards too.
                if (UseSolidHost(s.SubliminalSolidMode || s.UnifiedOverlayHost, s.SubliminalStealsFocus, VideoWindowCount()) &&
                    (WearsStyle(s.UnifiedOverlayHost, style)
                        ? ShowStyled(screens[i].Bounds, screens[i].Scaling, text, alpha, hold, fadeIn, fadeOut, style, motion)
                        : ShowHosted(screens[i].Bounds, text, alpha, hold, null, fadeIn, fadeOut)))
                {
                    // WPF raises the bark and Displayed on every path; Present (which does it) is skipped here.
                    if (!barkRaised)
                    {
                        Platform.BarkHead.Engine?.Raise("SubliminalDisplayed");
                        Displayed?.Invoke();
                        ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Word();
                    }
                    barkRaised = true;
                    continue;
                }
                var w = new SubliminalOverlayWindow(text);
                if (!ConfigureClassic(w, screens[i].Bounds))
                {
                    if (!_warnedUnavailable) Log.Warning("Subliminal: the platform refused a click-through topmost overlay window; skipped");
                    _warnedUnavailable = true;
                    w.Close();
                    break;
                }
                Present(w, raiseBark: !barkRaised);
                barkRaised = true;
                w.Run(alpha, hold, fadeIn, fadeOut);
            }
            // Release any monitor whose previous card was cleared without a replacement on this Show().
            ReleaseEmptyHosts();
        }

        internal static TimeSpan Hold(int frames, int? durationMs) => TimeSpan.FromMilliseconds(SubliminalCard.HoldMs(frames, durationMs));

        /// <summary>Native focus request; tests substitute it without touching a desktop.</summary>
        internal static Action<Window> ActivateCard = w => RequestFocus(w, NativeFocus);

        /// <summary>The native request itself; a test seam for the retry below.</summary>
        internal static Func<Window, bool> NativeFocus = X11Overlay.ActivateClickThrough;
        private static bool _warnedFocus;

        /// <summary>X11: the request travels on our own connection and can beat Avalonia's XMapWindow
        /// (BadMatch on an unmapped window). Retry once after the dispatcher has run Avalonia's queue;
        /// only a second refusal is reported, once, at Warning. The card shows either way.</summary>
        internal static void RequestFocus(Window w, Func<Window, bool> focus)
        {
            if (focus(w)) return;
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!w.IsVisible) return;
                if (focus(w)) { StackOverVideo(w); return; }
                if (_warnedFocus) return;
                _warnedFocus = true;
                Log.Warning("Subliminal: the platform refused the focus request; cards show without focus");
            }, global::Avalonia.Threading.DispatcherPriority.Background);
        }

        /// <summary>WPF ShowSubliminalVisuals: show passively, then activate when SubliminalStealsFocus
        /// is on (SubliminalService.cs:661-662). A refused focus request never prevents the card's
        /// visual envelope or its Stop lifecycle.</summary>
        internal static void Present(Window card, bool raiseBark = true)
        {
            _visibleOwner = _drawingOwner;
            var stealsFocus = CoreSettings.Current.SubliminalStealsFocus;
            if (card is SubliminalOverlayWindow overlay)
            {
                overlay.Closed += (_, _) => Active.Remove(overlay);
                Active.Add(overlay);
            }
            card.Show();
            // One bark and one Displayed per subliminal, however many screens carry it.
            if (raiseBark)
            {
                Platform.BarkHead.Engine?.Raise("SubliminalDisplayed");
                Displayed?.Invoke();
                ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Word();
            }
            if (stealsFocus)
            {
                try { ActivateCard(card); }
                catch (Exception ex) { Log.Debug("Subliminal: focus steal refused: {E}", ex.Message); }
            }
            StackOverVideo(card);
        }

        // WPF SubliminalService.cs:1045-1062 (ccp-bugs #1422): directly above the clip, under everything
        // already above it (lock cards, the Lockdown veil, panic UI).
        // Separate per-screen windows are already used here, so no compositor routing is needed.
        internal static Action<Window> StackOverVideo = card =>
            X11Overlay.SlotAboveVideo(card, MandatoryVideoOverlay.Instance.Windows);

        /// <summary>Take every card off screen now (WPF <c>TearDownSurfaces</c> on Stop); every Afterglow ghost goes with them.</summary>
        public static void CloseAll()
        {
            ClearCards();
            ReleaseHosts();
            AfterglowLineOverlay.StopAll();
        }

        /// <summary>WPF ShowSubliminalVisuals with restCard: Afterglow runs alone and the word is up as its
        /// ghost, so no card is drawn; the show still counts (bark, Displayed, the remote screen feed).</summary>
        internal static void Rested()
        {
            Platform.BarkHead.Engine?.Raise("SubliminalDisplayed");
            Displayed?.Invoke();
            ConditioningControlPanel.Services.Remote.RemoteScreenFeed.Word();
        }
    }

    /// <summary>
    /// One subliminal card: WPF <c>BuildSubliminalContent</c> + <c>CreateTextBlock</c>
    /// (SubliminalService.cs:1028, :1335). Optional full-screen SubBackgroundColor, then 8 copies
    /// of the text in SubBorderColor at the WPF offsets, then the text in SubTextColor - bold,
    /// 120 DIP, SubliminalFont (Arial fallback), centred on the screen.
    /// </summary>
    internal sealed class SubliminalOverlayWindow : Window
    {
        /// <summary>--render-all only: a sample card at the user's settings.</summary>
        internal SubliminalOverlayWindow() : this("GOOD GIRL")
        {
            Width = 1280;
            Height = 720;
        }

        public SubliminalOverlayWindow(string text)
        {
            WindowDecorations = WindowDecorations.None;
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            CanResize = false;
            Focusable = false;
            IsHitTestVisible = false;
            Content = Build(text, CoreSettings.Current);
        }

        /// <summary>The card's visual tree, split out so a test can check it against WPF.</summary>
        internal static Grid Build(string text, Models.AppSettings s)
        {
            var grid = new Grid { IsHitTestVisible = false };
            if (!s.SubBackgroundTransparent && !s.GentleVisuals)
                grid.Children.Add(new Rectangle { Fill = new SolidColorBrush(Parse(s.SubBackgroundColor, Colors.Black)) });

            var family = new FontFamily(s.SubliminalFont == "Fredoka (bundled)" ? Platform.AppFonts.Fredoka :
                string.IsNullOrWhiteSpace(s.SubliminalFont) || !Platform.FontLetters.HasLetters(s.SubliminalFont) ? "Arial" : s.SubliminalFont + ", Arial");
            TextBlock Text(Color c, double x, double y) => new()
            {
                Text = text,
                FontSize = SubliminalCard.FontDip,
                FontWeight = FontWeight.Bold,
                FontFamily = family,
                Foreground = new SolidColorBrush(c),
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = new TranslateTransform(x, y),
            };
            var border = Parse(s.SubBorderColor, Colors.White);
            foreach (var (x, y) in SubliminalCard.OutlineOffsets) grid.Children.Add(Text(border, x, y));
            grid.Children.Add(Text(Parse(s.SubTextColor, Color.FromRgb(255, 0, 255)), 0, 0));
            return grid;
        }

        private static Color Parse(string? hex, Color fallback) => Color.TryParse(hex, out var c) ? c : fallback;

        /// <summary>WPF AnimateSubliminal: 0 -> alpha over 50 ms, hold, alpha -> 0 over 50 ms, then
        /// close. Compositor-side alpha (<see cref="X11Overlay.SetOpacity"/>), so the card renders once.</summary>
        internal bool IsFlashing { get; set; }

        public void Run(double alpha, TimeSpan hold, TimeSpan? fadeIn = null, TimeSpan? fadeOut = null)
        {
            var fade = fadeIn ?? FadeDuration;
            var fadeOutSpan = fadeOut ?? FadeDuration;
            var closed = false;
            var timers = new List<IDisposable>();
            Closed += (_, _) =>
            {
                closed = true;
                foreach (var t in timers) t.Dispose();
                timers.Clear();
            };   // a newer card may have closed this one already
            // The envelope starts at the card's first frame, not at Show(): mapping and the first
            // full-screen paint take time a 100 ms hold cannot spare. A backstop from Show() caps the
            // lifetime anyway, so a late first frame shortens the card instead of stranding it.
            timers.Add(DispatcherTimer.RunOnce(() => { if (!closed) Close(); }, MaxLifetime(hold, fade + fadeOutSpan)));
            RequestFrame(this, _ =>
            {
                if (closed) return;
                // Mapping on X11 can overtake our separate native connection. Reapply the
                // video slot after the first frame, while the card is still transparent.
                SubliminalOverlay.StackOverVideo(this);
                Ramp(0, alpha, TimeSpan.Zero, fade, () => closed, timers);
                Ramp(alpha, 0, fade + hold, fadeOutSpan, () => closed, timers);
                timers.Add(DispatcherTimer.RunOnce(() => { if (!closed) Close(); }, fade + hold + fadeOutSpan + TimeSpan.FromMilliseconds(1)));
            });
        }

        /// <summary>Test seam: a test swaps in a first frame that never comes.</summary>
        internal static Action<TopLevel, Action<TimeSpan>> RequestFrame = (t, a) => t.RequestAnimationFrame(a);

        /// <summary>Show() to forced close: the whole envelope plus 100 ms of first-frame slack.</summary>
        internal static TimeSpan FadeDuration => Fade(null);

        /// <summary>A card's fade: the caller's own, else 50 ms, then Gentle Visuals (WPF SubliminalService.cs:634-637).</summary>
        internal static TimeSpan Fade(int? ms) => TimeSpan.FromMilliseconds(GentleVisuals.FadeMs(SubliminalCard.FadeMs(ms)));
        internal static int FadeSteps(TimeSpan fade) => Math.Max(3, (int)Math.Ceiling(fade.TotalMilliseconds / 17));

        internal static TimeSpan MaxLifetime(TimeSpan hold) => MaxLifetime(hold, FadeDuration * 2);
        private static TimeSpan MaxLifetime(TimeSpan hold, TimeSpan fades) => hold + fades + TimeSpan.FromMilliseconds(100);

        private void Ramp(double from, double to, TimeSpan start, TimeSpan span, Func<bool> closed, List<IDisposable> timers)
        {
            var steps = FadeSteps(span);
            for (var i = 1; i <= steps; i++)
            {
                var v = from + (to - from) * i / steps;
                timers.Add(DispatcherTimer.RunOnce(() => { if (!closed()) { IsFlashing = v > 0.01; X11Overlay.SetOpacity(this, v); } }, start + span * i / steps));
            }
        }
    }
}
