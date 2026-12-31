using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Animation;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Features;   // ScreenList
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Compositor;       // CompositorLayers
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.UI;               // MonitorTarget
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// Owns the Pink Filter tint: one <see cref="TintOverlayWindow"/> per targeted monitor, kept
    /// in step with <see cref="Models.AppSettings"/>. The Avalonia counterpart of
    /// <c>OverlayService</c>'s Pink region (StartPinkFilter / StopPinkFilter /
    /// UpdatePinkFilterOpacity / RefreshFilterColor), minus everything that belongs to the session
    /// engine - the timed and sustained holds, the Deeper ramp override and the 500ms poll all
    /// live in <c>OverlayService</c> and have nothing on this head to drive them.
    ///
    /// <para><b>Static, and not a service, deliberately.</b> There is exactly one desktop and one
    /// tint on it; an instance would need an owner, and the only candidate owner is the shell
    /// window this thing has to outlive between tab switches.</para>
    ///
    /// <para><b>Two refusals, and both matter more than showing the tint:</b> a full-screen
    /// topmost window that is not click-through locks the user out of their own desktop, and a
    /// window whose transparency request was denied paints an opaque screen-sized block instead of
    /// a wash. Either one is caught in <see cref="Accept"/> and the window is closed rather than
    /// left up. That is why this feature does NOT work through the Avalonia head on Windows or
    /// under a native Wayland backend: <see cref="X11Overlay"/> is X11-only and answers false
    /// there, so no tint is shown at all rather than an un-dismissable one.</para>
    /// </summary>
    internal static class PinkFilterOverlay
    {
        /// <summary>A Takeover pulse holds the tint up with the engine off (WPF: the pulse starts
        /// OverlayService, #1180). MainShellWindow.Autonomy.cs sets and releases it.</summary>
        private static bool _pulseHold;
        internal static bool PulseHold
        {
            get => _pulseHold;
            set
            {
                if (!_pulseHold && value) App.NoteBrainDrainPulseStart();
                if (_pulseHold && !value) App.ResetBrainDrainQuestSampleAfterPulse();
                _pulseHold = value;
            }
        }

        // WPF App.AiEffects.cs:139-149 starts the overlay service for AI commands.
        internal static bool AiHold { get; set; }
        internal static int AiStopGeneration { get; private set; }

        // WPF voice "go pink": a 40% floor, without dimming a stronger configured tint.
        internal static double? VoiceOpacity { get; private set; }
        internal static void SetVoiceHold(Visual host, bool on)
        {
            VoiceOpacity = on ? Math.Clamp(Math.Max(0.4, CoreSettings.Current.PinkFilterOpacity / 100.0), 0, 1) : null;
            Refresh(host);
        }
        // WPF Session/SessionEngine.cs:799,814: a later session tick overwrites the
        // sustained opacity, while its visibility hold remains owned by the voice action.
        internal static bool ApplySessionOpacity(double? percent)
        {
            if (VoiceOpacity == null || percent == null) return false;
            var next = Math.Clamp(percent.Value / 100.0, 0, 1);
            var changed = VoiceOpacity != next;
            VoiceOpacity = next;
            return changed;
        }
        internal static void Stop()
        {
            AiStopGeneration++;
            // Stop the shared AI overlay immediately, including a gentle-fading spiral.
            if (AiHold) { SpiralOverlay.Stop(); SpiralOverlay.CloseAll(); }
            AiHold = false; VoiceOpacity = null; CloseAll();
        }
        // WPF OverlayService.cs:1129,1189: a Deeper band shares the sustained hold at its own opacity.
        internal static void SetSustained(Visual host, double? opacity) { VoiceOpacity = opacity is { } o ? Math.Clamp(o, 0, 1) : null; Refresh(host); }

        /// <summary>Super Steam rides these windows (<see cref="SteamOverlay"/>): tell the shared
        /// stage whenever they come, go or change. Never throws into a tint refresh.</summary>
        private static void SyncSuper()
        {
            try { ConditioningControlPanel.Services.Super.SuperStageHost.Sync(); }
            catch (Exception ex) { Log.Debug("Pink filter: Super sync failed: {E}", ex.Message); }
        }

        private static bool _refused;
        internal static bool SkipPlatformChecksForTests;
        internal static Func<TintOverlayWindow, PixelRect, bool>? ConfigureWindowForTests;
        internal static IReadOnlyList<TintOverlayWindow> Shown => Windows;
        private static double? _pulseWeight;
        private static double _pulseBase, _pulsePeak;

        /// <summary>THE one place this head paints the pink tint's strength (WPF PinkTintLayer.Render and
        /// OverlayService.PinkAlpha): the Accessibility limit (<see cref="PinkComfortLimit"/>) clips here,
        /// so no slider, preset, session, mod, ramp, pulse, voice hold or Deeper band upstream can paint
        /// past it. Other TintOverlayWindow users (bubble payload wash, Pink Rush) are not the filter.</summary>
        internal static void Paint(TintOverlayWindow w, byte r, byte g, byte b, double opacity)
        {
            _lastPaint = (r, g, b, opacity);
            // The Accessibility limit, then the Steam step-aside veil (WPF PinkTintLayer.Render :147:
            // PinkComfortLimit.Apply(_opacity) * SuperStepAside.Ease(_veil)); the veil only ever lowers it.
            w.SetTint(r, g, b, PinkComfortLimit.Apply(opacity) * VeilEase);
        }

        /// <summary>The strength the flat wash paints at (the hosted tint's path; the windows go through <see cref="Paint"/>).</summary>
        private static double Veiled(double opacity) => PinkComfortLimit.Apply(opacity) * VeilEase;

        /// <summary>The veil through its smoothstep, 0..1.</summary>
        internal static double VeilEase => ConditioningControlPanel.Services.Super.SuperStepAside.Ease(Veil);

        // The colour and steady strength last painted, so a veil step repaints without re-deciding the holds.
        private static (byte R, byte G, byte B, double Opacity) _lastPaint = (255, 105, 180, 0);

        /// <summary>The colour the filter was last told to show (WPF <c>PinkTintLayer.LastLook</c>, set in SetTint): hot pink
        /// until the tint first shows, then the last shown colour even after the filter goes off. Afterglow's glow wears it.</summary>
        internal static (byte R, byte G, byte B) LastColor { get { var l = _lastPaint; return (l.R, l.G, l.B); } }

        /// <summary>WPF <c>PinkTintLayer</c>'s step-aside veil: 1 = the flat tint fully drawn, 0 = stepped aside for
        /// Steam (Super only). WPF fades it over <see cref="ConditioningControlPanel.Services.Super.SuperStepAside.FadeSecondsFor"/>
        /// (0.45 s, 0.9 s at Reduced, 0.12 s at Motion Off) and draws it through its smoothstep.</summary>
        internal static double Veil { get; private set; } = 1;
        private static bool _stepAside;
        internal static bool VeilSettled => Veil == (_stepAside ? 0 : 1);

        /// <summary>WPF <c>OverlayService.PushStepAside</c> (OverlayService.cs:295-306): the flat tint steps aside
        /// while Steam really replaces it (<c>SuperAccess.ReplacesBase(Creep)</c>: the star on, a real unlock, never a
        /// weekly try) and nobody else holds the overlay: a timed pop, a voice / remote / Deeper sustained hold or a
        /// session ramp keep it drawn. Only the compositor's tint steps aside on WPF (no Steam without it), so with the
        /// "Unified overlay renderer" switch off the tint never does here either. A tint not on screen snaps, so a fresh
        /// show under Super only starts hidden and never flashes. UI thread, cheap, idempotent.</summary>
        internal static void PushStepAside()
        {
            bool held = VoiceOpacity.HasValue || HasTimedPayload || App.Sessions?.PinkOpacity != null;
            bool replaces = false;
            try
            {
                replaces = UnifiedRenderer.On && ConditioningControlPanel.Services.Super.SuperAccess.ReplacesBase(
                    ConditioningControlPanel.Services.Super.SuperEffect.Creep);
            }
            catch (Exception ex) { Log.Debug("Pink filter: step-aside read failed: {E}", ex.Message); }
            _stepAside = ConditioningControlPanel.Services.Super.SuperStepAside.Hides(replaces, held);
            if (!IsShowing) { Veil = _stepAside ? 0 : 1; return; }
            if (!VeilSettled) SteamOverlay.WakeVeil();
        }

        /// <summary>One tick of the veil (WPF PinkTintLayer.Update on the engine tick), on Steam's clock.</summary>
        internal static void StepVeil(double dt)
        {
            if (VeilSettled) return;
            Veil = ConditioningControlPanel.Services.Super.SuperStepAside.Step(Veil, _stepAside, dt,
                ConditioningControlPanel.Services.Super.SuperStepAside.FadeSecondsFor(
                    ConditioningControlPanel.Services.Super.SuperStepAside.LevelProvider()));
            RepaintVeil();
        }

        /// <summary>Panic or the engine stop took Steam down with the tint: no fade back, the veil is simply up again.</summary>
        internal static void SnapVeil()
        {
            _stepAside = false;
            if (Veil == 1) return;
            Veil = 1;
            RepaintVeil();
        }

        private static void RepaintVeil()
        {
            var (r, g, b, o) = _lastPaint;
            foreach (var w in Windows) Paint(w, r, g, b, o);
            PaintHosted(r, g, b, o);
        }

        // The voice hold (WPF "go pink" 40% floor) is the steady level while it lasts; a Takeover pulse
        // still interpolates from its captured endpoints.
        internal static double PaintedOpacity
        {
            get
            {
                var s = CoreSettings.Current;
                var steady = VoiceOpacity ?? (App.Sessions?.PinkOpacity ?? s.PinkFilterOpacity) / 100.0;
                return Math.Clamp(_pulseWeight is { } k ? _pulseBase + (_pulsePeak - _pulseBase) * k : steady, 0, 1);
            }
        }

        internal static void SetPulse(double? weight)
        {
            // WPF OverlayService.cs:657-660 captures endpoints before the gentle timer starts.
            if (_pulseWeight == null && weight != null)
            {
                // WPF StartGentlePulse (:741): base = _rampPinkOpacity ?? setting, and the ramp value is parked by a
                // voice or sustained hold (:1246), a session ramp (:1333) and a timed payload's raise (:1058).
                _pulseBase = VoiceOpacity ?? (App.Sessions?.PinkOpacity ?? CoreSettings.Current.PinkFilterOpacity) / 100.0;
                if (HasTimedPayload) _pulseBase = Math.Max(_pulseBase, PayloadHold.Opacity);
                _pulsePeak = Math.Min(CoreSettings.Current.PinkFilterOpacity * 2, 100) / 100.0;
            }
            _pulseWeight = weight;
            var (r, g, b) = EffectiveColor();
            var op = PaintedOpacity;
            foreach (var w in Windows) Paint(w, r, g, b, op);
            PaintHosted(r, g, b, op);
        }

        /// <summary>Whether a tint can actually reach the screen: X11 with click-through, a
        /// compositing manager, and no earlier refusal by <see cref="Accept"/>. Takeover picks its
        /// pink pulse only on this (WPF never picks an action that would do nothing). <paramref name="host"/>
        /// proves the windows this process opens are native ones: a reachable DISPLAY says nothing
        /// about a headless or native-Wayland backend, whose tint <see cref="Accept"/> would refuse.</summary>
        internal static bool CanShowTint(TopLevel host) =>
            !_refused && X11Overlay.BackendOf(host.TryGetPlatformHandle()) != OverlayBackend.None
            && X11Overlay.IsAvailable && X11Overlay.IsCompositing;

        internal sealed class HostedTint
        {
            internal readonly SharedOverlayHost.Lease Lease;
            internal readonly Grid Root;
            internal readonly Border Flat;
            internal readonly SolidColorBrush Fill;
            internal readonly PixelRect Bounds;
            internal readonly double Scale;
            internal SteamCanvas? Steam;

            internal HostedTint(SharedOverlayHost.Lease lease, Grid root, Border flat, SolidColorBrush fill, PixelRect bounds, double scale)
                => (Lease, Root, Flat, Fill, Bounds, Scale) = (lease, root, flat, fill, bounds, scale);

            /// <summary>The fog draws over the flat wash, which stays (WPF: SteamLayer and PinkTintLayer are two layers in
            /// the same slot); the wash steps aside behind its veil only while Steam replaces it (<see cref="PushStepAside"/>).</summary>
            internal void SetSteam(bool on)
            {
                if (on == (Steam != null)) return;
                if (on)
                {
                    Steam = new SteamCanvas(Bounds, Scale);
                    Root.Children.Add(Steam);
                }
                else
                {
                    Root.Children.Remove(Steam!);
                    Steam = null;
                }
            }

            internal void InvalidateSteam() => Steam?.InvalidateVisual();
        }

        private static readonly List<TintOverlayWindow> Windows = new();
        private static readonly List<TintOverlayWindow> FadingWindows = new();
        private static readonly List<HostedTint> Hosted = new();
        private static IDisposable? _hostedFade;
        private static bool _hostMode;
        internal static IReadOnlyList<HostedTint> HostedShown => Hosted;
        // Test seam for the fade close deadline; production schedules on the UI dispatcher.
        internal static Action<Action, TimeSpan> ScheduleFadeClose = (action, delay) => DispatcherTimer.RunOnce(action, delay);

        // WPF's per-screen tint window always fades in under Gentle Visuals (OverlayService.cs CreatePinkFilterForScreen),
        // the window used as a fallback while the shared renderer is on included.
        private static bool GentleWindows => GentleVisuals.On;
        private static Transitions FadeTransition(double seconds) => new()
        {
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromSeconds(seconds) }
        };

        /// <summary>WPF AchievementService:226-238 - achievement and quest minutes while the tint is on screen.</summary>
        internal static readonly OverlayQuestMinutes QuestMinutes = new(
            m => { App.Achievements?.TrackPinkFilterMinutes(m); App.Quests?.TrackPinkFilterMinutes(m); });

        /// <summary>The tint is on screen now.</summary>
        internal static bool IsShowing => Windows.Count > 0 || Hosted.Count > 0;
        private static (int Index, PixelRect Bounds, double Scaling)[] _shownOn = Array.Empty<(int, PixelRect, double)>();

        private static void PaintHosted(byte r, byte g, byte b, double opacity)
        {
            _lastPaint = (r, g, b, opacity);
            var c = Color.FromArgb((byte)(Math.Clamp(Veiled(opacity), 0, 1) * 255), r, g, b);
            for (var i = 0; i < Hosted.Count; i++)
            {
                Hosted[i].Fill.Color = c;
                (Hosted[i].Flat.Child as PinkTintTwoTone)?.Repaint();
            }
        }

        private static int HostedZIndex() => CoreSettings.Current.PinkFilterUnderEffects
            ? CompositorLayers.PinkTintUnder : CompositorLayers.PinkTint;

        internal static void SetHostedSteam(bool on)
        {
            for (var i = 0; i < Hosted.Count; i++) Hosted[i].SetSteam(on);
        }

        internal static void InvalidateHostedSteam()
        {
            for (var i = 0; i < Hosted.Count; i++) Hosted[i].InvalidateSteam();
        }
        private static Window? _hookedOwner;
        private static SettingsService? _hookedSettingsService;
        private static int _ownerGeneration;

        /// <summary>The colour the tint renders: the user's pick if set, else the active mod's
        /// filter colour, which unseeded is the built-in default manifest's. Same order as
        /// <c>OverlayService.GetFilterRgb</c>.</summary>
        internal static (byte R, byte G, byte B) EffectiveColor() =>
            CoreMods.TryParseHexColor(CoreSettings.Current.PinkFilterColor, out var rgb)
                ? rgb
                : CoreMods.GetFilterColorRgb();

        internal static readonly TimedOverlayHold PayloadHold = new();
        internal static bool HasTimedPayload => PayloadHold.IsActive;
        internal static void ShowTimed(Visual host, int ms, double opacity)
        {
            var release = PayloadHold.Acquire(opacity);
            Refresh(host);
            global::Avalonia.Threading.DispatcherTimer.RunOnce(() =>
            {
                if (release()) Refresh(host);
            }, TimeSpan.FromMilliseconds(Math.Max(50, ms)));
        }

        /// <summary>
        /// Bring the tint in line with the current settings: show it, hide it, move it or repaint
        /// it as those say. Idempotent, so every card handler can just call this.
        /// </summary>
        /// <param name="host">Any attached visual - it is only used to reach <c>Screens</c> and
        /// the owning window. A detached one enumerates no screens and hides the tint.</param>
        public static void Refresh(Visual host)
        {
            if (RemoteCommands.OverlaysStopped && AiHold) Stop();
            var s = CoreSettings.Current;
            if (VoiceOpacity == null && !HasTimedPayload && (!s.PinkFilterEnabled || !ShouldShow()))
            {
                HideAll();
                // WPF OverlayService.cs:181 listens for a replacement while the tint is off too, so a restore can show it.
                HookOwner(TopLevel.GetTopLevel(host) as Window);
                SyncSuper();
                return;
            }

            var screens = ScreenList.Enumerate(host);
            var primary = -1;
            for (var i = 0; i < screens.Count; i++) if (screens[i].IsPrimary) { primary = i; break; }

            var want = ResolveScreenIndices(s.PinkFilterTargetMonitor, s.GlobalTargetMonitor, s.DualMonitorEnabled, screens.Count, primary);
            var layout = want.Select(i => (i, screens[i].Bounds, screens[i].Scaling)).ToArray();
            var (r, g, b) = EffectiveColor();
            var opacity = PaintedOpacity;   // a session ramps it without writing it (#471)
            // WPF ResolveAdHocOverlayOpacity: an effect raises a live tint, never lowers it.
            if (HasTimedPayload)
                opacity = VoiceOpacity != null || (s.PinkFilterEnabled && ShouldShow()) ? Math.Max(opacity, PayloadHold.Opacity) : PayloadHold.Opacity;

            // Same monitors as last time: repaint the brushes and leave the windows alone. This is
            // the whole reason the slider does not tear down a full-screen window per tick.
            // WPF PinkTintLayer rides the compositor host whenever it is on (OverlayService.cs:253), a Chaos run too: the
            // run's bubbles have their own windows (BubbleOverlay.OnDemandStageAllowed), so lifting them never lifts the tint.
            var wantHosted = s.UnifiedOverlayHost && ConfigureWindowForTests == null;
            if (IsShowing && _hostMode == wantHosted && layout.SequenceEqual(_shownOn))
            {
                PushStepAside();   // WPF ApplyPinkOpacityDirect :1409: a hold that took or moved the tint shows it even under Super only
                foreach (var w in Windows) Paint(w, r, g, b, opacity);
                PaintHosted(r, g, b, opacity);
                if (_hostedFade != null)
                {
                    _hostedFade.Dispose();
                    _hostedFade = null;
                    foreach (var h in Hosted) h.Root.Opacity = 1;
                    QuestMinutes.Follow(true);
                }
                SyncSuper();
                return;
            }

            CloseWindows();
            // WPF GetPinkLayer :254: a first show under Super only starts hidden (nothing is on screen yet, so the veil snaps).
            PushStepAside();

            // Checked BEFORE anything is created, not only inside Accept: without this, a slider
            // drag on a platform that cannot do click-through flashes a topmost full-screen window
            // once per tick and logs a warning each time. Accept still runs - IsAvailable being
            // true does not promise THIS window is an X11 one, nor that the compositor granted
            // transparency.
            if (!SkipPlatformChecksForTests && !X11Overlay.IsAvailable)
            {
                Log.Debug("Pink filter: no X11 display, so no tint on this platform");
                return;
            }

            HookOwner(TopLevel.GetTopLevel(host) as Window);
            _hostMode = wantHosted;

            foreach (var i in want)
            {
                var sc = screens[i];
                if (wantHosted && TryShowHosted(sc, r, g, b, opacity)) continue;
                // WPF wears the shop Two-tone only on the compositor PinkTintLayer (OverlayService.cs:252); its per-screen
                // windows (compositor off) paint a flat Border (:1533-1597). A window standing in for a refused stage wears it.
                var w = new TintOverlayWindow { WearsLooks = wantHosted };
                Paint(w, r, g, b, opacity);
                if (GentleWindows) w.Opacity = 0;
                // A refusal is about the platform, not about this monitor, so drop the whole set
                // rather than tinting some screens and not others.
                // A refusal is not a stop: the payload timer still ends its hold.
                // Click-through and override redirect before Show, as WPF OverlayService.cs:1629: never map a click-eating sheet.
                if (!(ConfigureWindowForTests?.Invoke(w, sc.Bounds)
                    ?? (SkipPlatformChecksForTests || (X11Overlay.SetClickThrough(w, true) && X11Overlay.SetOverrideRedirect(w, sc.Bounds)))))
                {
                    Log.Warning("Pink filter: cannot configure a click-through tint, so it is not shown");
                    _refused = true;
                    Close(w); CloseWindows(); return;
                }
                w.PlaceOn(sc);   // after override-redirect: geometry set while managed is replayed stale by KWin (X11Overlay.SetOverrideRedirect)
                w.Show();
                X11Overlay.ReconcilePhysicalBounds(w);
                if (!SkipPlatformChecksForTests && !Accept(w)) { CloseWindows(); return; }
                Windows.Add(w);
                if (GentleWindows)
                {
                    w.Transitions = FadeTransition(GentleVisuals.FadeSeconds);
                    Dispatcher.UIThread.Post(() => { if (Windows.Contains(w)) w.Opacity = 1; });
                }
            }
            _shownOn = layout;
            QuestMinutes.Follow(IsShowing);
            if (Windows.Count > 0 && s.PinkFilterUnderEffects) SyncOrder();   // a fresh tint maps on top: put the effects back over it
            SyncSuper();
            Log.Debug("Pink filter showing on {Count} screen(s) at {Opacity}%", Windows.Count + Hosted.Count, s.PinkFilterOpacity);
        }

        private static bool TryShowHosted(Screen sc, byte r, byte g, byte b, double opacity)
        {
            var lease = SharedOverlayHost.Acquire(sc.Bounds, syncTint: false);
            if (lease == null) return false;
            _lastPaint = (r, g, b, opacity);
            var fill = new SolidColorBrush(Color.FromArgb((byte)(Math.Clamp(Veiled(opacity), 0, 1) * 255), r, g, b));
            var flat = new Border { Background = fill, IsHitTestVisible = false };
            flat.Child = new PinkTintTwoTone(flat, fill);   // the filter wears the shop Two-tone (WPF PinkTintLayer.WearsLooks)
            var root = new Grid { IsHitTestVisible = false, ZIndex = HostedZIndex(), Children = { flat } };
            if (GentleVisuals.On)
            {
                root.Opacity = 0;
                root.Transitions = FadeTransition(GentleVisuals.FadeSeconds);
            }
            lease.Canvas.Children.Add(root);
            var entry = new HostedTint(lease, root, flat, fill, sc.Bounds, sc.Scaling > 0 ? sc.Scaling : 1);
            if (SteamOverlay.On) entry.SetSteam(true);
            Hosted.Add(entry);
            root.Opacity = 1;
            return true;
        }

        /// <summary>The effect windows the tint goes under when <see cref="Models.AppSettings.PinkFilterUnderEffects"/>
        /// is on (#1546): spirals, subliminals, bubbles and bouncing text, the layers WPF's
        /// <c>CompositorLayers.PinkTintUnder</c> slot sits beneath.</summary>
        internal static Func<IEnumerable<Window>> EffectWindows = () =>
            ((global::Avalonia.Application.Current?.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows
                ?? (IReadOnlyList<Window>)Array.Empty<Window>())
            .Where(w => w.IsVisible && w is SpiralOverlayWindow or SubliminalOverlayWindow or SharedOverlayStageWindow
                                              or BubbleOverlayWindow or BouncingTextOverlayWindow);

        internal static Func<Window, bool> RaiseWindow = w => X11Overlay.Raise(w);

        /// <summary>WPF <c>OverlayService.RefreshPinkFilterOrder</c> (#1546). WPF re-sorts its
        /// compositor layers; this head has one window per effect, so the order is the X stacking
        /// order: under raises the effect windows over the tint, over raises the tint back on top.
        /// No tint on screen: nothing to sort, the next show applies the setting.</summary>
        internal static void SyncOrder()
        {
            if (Hosted.Count > 0)
            {
                var z = HostedZIndex();
                for (var i = 0; i < Hosted.Count; i++) Hosted[i].Root.ZIndex = z;
            }
            if (Windows.Count == 0) return;
            var raise = CoreSettings.Current.PinkFilterUnderEffects ? EffectWindows().ToArray() : Windows.ToArray<Window>();
            foreach (var w in raise)
            {
                try { RaiseWindow(w); }
                catch (Exception ex) { Log.Debug("Pink filter: re-sort raise failed: {E}", ex.Message); }
            }
            WhirlpoolOverlay.RaisePool();   // the Whirlpool reads through the fog in either order (WPF 72 over 70)
        }

        private static void HideAll()
        {
            if (Hosted.Count > 0 && Windows.Count == 0 && GentleVisuals.On)
            {
                if (_hostedFade != null) return;
                QuestMinutes.Follow(false);   // WPF BaseLayer.SetActive: a fading-out tint is already hidden for the services
                var fade = TimeSpan.FromSeconds(GentleVisuals.FadeSeconds);
                foreach (var h in Hosted)
                {
                    h.Root.Transitions = FadeTransition(fade.TotalSeconds);
                    h.Root.Opacity = 0;
                }
                _hostedFade = DispatcherTimer.RunOnce(() => { _hostedFade = null; CloseAll(); }, fade);
                return;
            }
            if (Windows.Count == 0 && Hosted.Count == 0) return;
            if (!GentleWindows || Hosted.Count > 0) { CloseAll(); return; }
            _pulseWeight = null;
            var fading = Windows.ToArray();
            Windows.Clear();
            _shownOn = Array.Empty<(int, PixelRect, double)>();
            QuestMinutes.Follow(false);
            var duration = TimeSpan.FromSeconds(GentleVisuals.FadeSeconds);
            foreach (var w in fading)
            {
                FadingWindows.Add(w);
                var opacity = w.Opacity;
                w.Transitions = null;
                w.Opacity = opacity;
                w.Transitions = FadeTransition(duration.TotalSeconds);
                w.Opacity = 0;
                ScheduleFadeClose(() => { FadingWindows.Remove(w); Close(w); }, duration);
            }
        }

        /// <summary>WPF RecreateOverlays (OverlayService.cs:3519-3546) for the tint: its own windows are closed and built
        /// again with every hold kept. A tint on the shared stage is left to the stage.</summary>
        internal static void RecreateWindows()
        {
            if (Windows.Count == 0 || _hookedOwner is not { } owner) return;
            CloseWindows();
            Refresh(owner);
        }

        public static void CloseAll()
        {
            PayloadHold.Clear();
            CloseWindows();
        }

        /// <summary><see cref="CloseAll"/> without dropping a bubble payload's timed hold.</summary>
        private static void CloseWindows()
        {
            _pulseWeight = null;
            _hostedFade?.Dispose();
            _hostedFade = null;
            foreach (var h in Hosted)
            {
                h.SetSteam(false);
                h.Lease.Canvas.Children.Remove(h.Root);
                h.Lease.Dispose();
            }
            Hosted.Clear();
            foreach (var w in FadingWindows.ToArray()) Close(w);
            FadingWindows.Clear();
            foreach (var w in Windows)
            {
                try { w.Close(); }
                catch (Exception ex) { Log.Debug("Pink filter: failed to close a tint window: {E}", ex.Message); }
            }
            Windows.Clear();
            _shownOn = Array.Empty<(int, PixelRect, double)>();
            QuestMinutes.Follow(false);
            SyncSuper();
            if (_hookedOwner is not null) { _hookedOwner.Closed -= OnOwnerClosed; _hookedOwner.Screens.Changed -= OnScreensChanged; _hookedOwner = null; }
            if (_hookedSettingsService is not null) _hookedSettingsService.CurrentReplaced -= OnSettingsReplaced;
            _hookedSettingsService = null;
            _ownerGeneration++;
        }

        /// <summary>
        /// Which entries of the screen list an effect targets, ported case for case from
        /// <c>App.ResolveScreens</c> (ConditioningControlPanel/App.ScreenResolver.cs). The sentinel
        /// numbers are PERSISTED, so this has to agree with the WPF head exactly:
        /// <see cref="MonitorTarget.All"/> is every monitor, <see cref="MonitorTarget.FollowGlobal"/>
        /// follows the global "Show content on" pick (<c>GlobalTargetMonitor</c>, WPF ResolveFollowGlobal,
        /// App.ScreenResolver.cs:93-123), and 0..N is that one index. An index that no longer exists
        /// (unplugged monitor) falls back WITHOUT rewriting the setting, so the target survives a
        /// reconnect: an effect's own pick to FollowGlobal, the global pick to the primary.
        /// </summary>
        internal static int[] ResolveScreenIndices(int target, int globalTarget, bool dualMonitorEnabled, int screenCount, int primaryIndex)
        {
            if (screenCount <= 0) return Array.Empty<int>();
            if (primaryIndex < 0 || primaryIndex >= screenCount) primaryIndex = 0;

            if (target == MonitorTarget.All) return Enumerable.Range(0, screenCount).ToArray();
            if (target >= 0 && target < screenCount) return new[] { target };
            if (globalTarget == MonitorTarget.All) return Enumerable.Range(0, screenCount).ToArray();
            if (globalTarget >= 0) return new[] { globalTarget < screenCount ? globalTarget : primaryIndex };
            return dualMonitorEnabled ? Enumerable.Range(0, screenCount).ToArray() : new[] { primaryIndex };
        }

        /// <summary>
        /// WPF gates the persistent tint on the session engine: <c>RefreshOverlays</c> returns
        /// early when <c>!_isRunning</c>, so the checkbox there arms the effect and
        /// <c>OverlayService.Start()</c> is what puts it on screen.
        ///
        /// <para>Mirrored here: the desktop path seeds <see cref="CoreSession"/> from
        /// <see cref="CoreEngine"/>, and Start/Stop refresh the tint. Unseeded (renders, tests)
        /// means no engine at all, and the card owns the tint.</para>
        /// </summary>
        /// <para>A session counts as running (WPF ResumeSession's App.Overlay.Start() after a panic) and a
        /// paused one hides the tint (PauseSession's App.Overlay.Stop()).</para>
        private static bool ShouldShow()
            => PulseHold || (!RemoteCommands.OverlaysStopped && (AiHold || RemoteCommands.OverlayRunning || App.Sessions?.IsPaused != true
               && (CoreSession.IsEngineRunningProvider is null || CoreSession.IsEngineRunning || App.Sessions?.IsRunning == true)));

        // Start (MainShellWindow.StartEngine) is what restores a tint left enabled - WPF OverlayService.Start().

        /// <summary>Refuses an opaque window. False means the window has already been closed.</summary>
        private static bool Accept(TintOverlayWindow w)
        {
            if (w.ActualTransparencyLevel == WindowTransparencyLevel.None)
            {
                Log.Warning("Pink filter: the window manager refused per-pixel transparency (no compositor), so the tint is not shown - it would paint an opaque block, not a wash");
                _refused = true;
                Close(w);
                return false;
            }

            return true;
        }

        private static void Close(Window w)
        {
            try { w.Close(); } catch (Exception ex) { Log.Debug("Pink filter: close failed: {E}", ex.Message); }
        }

        /// <summary>
        /// Avalonia's default <c>ShutdownMode</c> is <c>OnLastWindowClose</c>, and these windows
        /// are windows. Without this, closing the shell while the tint is up leaves a live process
        /// behind a pink sheet with no UI to turn it off.
        /// </summary>
        private static void HookOwner(Window? owner)
        {
            if (owner is null || ReferenceEquals(owner, _hookedOwner)) return;
            if (_hookedOwner is not null) { _hookedOwner.Closed -= OnOwnerClosed; _hookedOwner.Screens.Changed -= OnScreensChanged; }
            if (_hookedSettingsService is not null) _hookedSettingsService.CurrentReplaced -= OnSettingsReplaced;
            _ownerGeneration++;
            _hookedOwner = owner;
            _hookedSettingsService = CoreSettings.Service;
            if (_hookedSettingsService is not null) _hookedSettingsService.CurrentReplaced += OnSettingsReplaced;
            owner.Closed += OnOwnerClosed;
            owner.Screens.Changed += OnScreensChanged;
        }

        private static void OnSettingsReplaced()
        {
            var generation = _ownerGeneration;
            Dispatcher.UIThread.Post(() =>
            {
                if (generation == _ownerGeneration && _hookedOwner is { } owner) Refresh(owner);
            });
        }

        /// <summary>A Chaos run started or ended: move a live tint between the shared stage and its own window.</summary>
        internal static void RefreshForChaosRun()
        {
            // Called from run cleanup (panic too): a failed move must not stop the rest of it.
            try { if (IsShowing && _hookedOwner is { } owner) Refresh(owner); }
            catch (Exception ex) { Log.Warning(ex, "Pink filter: Chaos run refresh failed"); }
        }

        private static void OnScreensChanged(object? sender, EventArgs e)
        {
            if (_hookedOwner is { } owner) Refresh(owner);
        }

        private static void OnOwnerClosed(object? sender, EventArgs e) => CloseAll();
    }
}
