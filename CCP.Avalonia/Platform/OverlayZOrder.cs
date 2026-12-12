using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.UI;

namespace ConditioningControlPanel.Avalonia.Platform;

// WPF OverlayService.cs:3047-3107, 3295-3328: keep session effects below video.
internal static class OverlayZOrder
{
    private static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private static bool _hadAnchor;
    internal static bool Running => Timer.IsEnabled;
    static OverlayZOrder() => Timer.Tick += (_, _) => Tick();
    internal static void Start() => Timer.Start();
    internal static void Stop() { Timer.Stop(); _hadAnchor = false; _kickTicks = _lossTicks = _recreateAttempts = 0; }

    // WPF UpdateOverlays (OverlayService.cs:918-959): every 10th tick is a forced pass plus ReassertBounds, and 6 ticks of
    // continuous topmost loss (3 s) recreate the effect windows, at most 3 times before it only forces the pass.
    internal const int ForcedEveryTicks = 10, LossTicksBeforeRecreate = 6, MaxRecreateAttempts = 3;
    private static int _kickTicks, _lossTicks, _recreateAttempts;
    internal static int RecreateAttempts => _recreateAttempts;
    internal static Action RecreateEffects = DefaultRecreate;
    internal static Action ReassertBoundsNow = DefaultReassertBounds;
    internal static Action<Action<Window>> RaiseAttentionLayer = DefaultRaiseAttention;
    /// <summary>Surfaces a forced pass must never leave covered: every open lock card (stricter than WPF, whose forced
    /// HWND_TOPMOST on the tint and spiral could cover a card until it was next activated).</summary>
    internal static Func<IEnumerable<Window>> ProtectedWindows = () => LockCardWindow.OpenCards.Where(w => w.IsVisible);

    private static int Monitor(Window w)
    {
        var screen = w.Screens.ScreenFromWindow(w);
        if (screen == null) return -1;
        var all = w.Screens.All;
        for (var i = 0; i < all.Count; i++) if (all[i].Bounds == screen.Bounds) return i;
        return -1;
    }

    // WPF OverlayService.cs:3540-3541: Windows effect windows that lost WS_EX_TOPMOST re-pin on tick.
    internal static Func<Window, bool> NeedsTopmostPin = DefaultNeedsTopmostPin;
    internal static Action<Window> RaiseEffect = w => X11Overlay.Raise(w);

    private static bool DefaultNeedsTopmostPin(Window window) =>
        OperatingSystem.IsWindows() && window.PlatformImpl != null && window.IsVisible && Win32Overlay.LostTopmost(window);

    // WPF BubbleCountService.EffectsHoldWindowHandles (:86-108): while a round holds effects ("pause effects during
    // a round", #1418) its fullscreen windows, the count windows AND the answer card, stand in as the video anchors
    // that ReassertZOrder pins every overlay and the compositor hosts under (OverlayService.cs:3186-3196).
    internal static Func<bool> RoundHoldsEffects = () => BubbleCountHost.Instance.Scheduler.HoldsEffects;
    internal static Func<IEnumerable<Window>> RoundCountWindows = () => BubbleCountWindow.OpenWindows;
    internal static Func<IEnumerable<Window>> RoundAnswerCards = () => BubbleCountResultWindow.OpenWindows;
    internal static IReadOnlyList<Window> RoundWindows() =>
        RoundCountWindows().Concat(RoundAnswerCards()).Where(w => w.IsVisible).ToArray();
    /// <summary>The held round's windows as anchors, empty when no round holds effects.</summary>
    internal static IReadOnlyList<Window> HeldRoundAnchors() => RoundHoldsEffects() ? RoundWindows() : Array.Empty<Window>();

    internal static void Tick()
    {
        var force = ++_kickTicks >= ForcedEveryTicks;
        if (force) _kickTicks = 0;
        var lost = Pass(force);
        if (lost)
        {
            if (++_lossTicks >= LossTicksBeforeRecreate)
            {
                _lossTicks = 0;
                // A display change settling loses topmost for a moment: force the pass, keep the recreate budget (:924-931).
                if (DisplayChangeCoordinator.SpawnsSuppressed || _recreateAttempts >= MaxRecreateAttempts) Pass(force: true);
                else
                {
                    _recreateAttempts++;
                    Serilog.Log.Warning("Overlay topmost loss persisted for 3 s: recreating the effect windows (try {Try})", _recreateAttempts);
                    RecreateEffects();
                }
            }
        }
        else { _lossTicks = 0; _recreateAttempts = 0; }
        if (force) ReassertBoundsNow();   // heal mixed-DPI size drift too (#457)
    }

    /// <summary>One WPF ReassertZOrder pass: the effects (pinned under a video or a held round, else raised when forced
    /// or when their topmost bit is lost), the stages, then on a forced pass the attention layer, keep-clear last and
    /// the protected surfaces over all of it. True when an effect had lost its topmost bit.</summary>
    internal static bool Pass(bool force)
    {
        var videos = MandatoryVideoOverlay.Instance.Windows;
        var bubbles = RoundWindows();
        var holds = RoundHoldsEffects();
        var effects = Effects(PinkFilterOverlay.Shown, SpiralOverlay.Shown, BrainDrainOverlay.Active,
            CornerGifOverlay.ShownSlots.Select(CornerGifOverlay.WindowFor).OfType<Window>(),
            ConditioningControlPanel.CoreSettings.Current.UnifiedOverlayHost);
        var hadAnchor = _hadAnchor;
        var quiesced = DisplayChangeCoordinator.RenderQuiesced;
        var lost = Reconcile(effects, videos, bubbles, holds,
            quiesced, Monitor,
            w => w.Screens.ScreenFromWindow(w)?.IsPrimary == true,
            Below, RaiseEffect,
            BrainDrainOverlay.SinkKeepClear, ref _hadAnchor, NeedsTopmostPin, force);
        if (quiesced) return lost;
        // The stage is WPF's compositor host, pinned under the round's windows on the same pass (it follows a video
        // through SharedOverlayHost's own placements), and raised back once the round's last window closes; a forced
        // pass raises it after the classic effects, as WPF's host sweep follows the legacy windows (:3241-3251).
        if (videos.Count == 0)
        {
            if (holds && bubbles.Count > 0) SharedOverlayHost.ReassertVideoOrder();
            else if (hadAnchor || force) SharedOverlayHost.RecoverPinnedStages();
        }
        if (!force) return lost;
        AfterForcedPass(RaiseEffect, videos.Count == 0 && holds ? bubbles : Array.Empty<Window>(), BrainDrainOverlay.SinkKeepClear);
        return lost;
    }

    /// <summary>The tail of a forced pass: the attention layer (WPF ReassertAttentionOne, :3265-3304, never pinned under a
    /// video), keep-clear last among our effects (:3307), then a held round's windows and every open lock card raised back
    /// so no forced raise leaves them covered.</summary>
    internal static void AfterForcedPass(Action<Window> raise, IReadOnlyList<Window> heldRound, Action sinkKeepClear)
    {
        var stages = new HashSet<Window>(SharedOverlayHost.ActivePinnedStages());
        try { RaiseAttentionLayer(w => { if (!stages.Contains(w)) raise(w); }); }   // stages keep their own video rules
        catch (Exception ex) { Serilog.Log.Debug("Forced pass (attention layer) failed: {E}", ex.Message); }
        sinkKeepClear();
        foreach (var w in heldRound) raise(w);
        foreach (var w in ProtectedWindows().ToArray()) raise(w);
    }

    private static void DefaultRaiseAttention(Action<Window> raise)
    {
        FlashOverlay.RaiseAll(raise);
        foreach (var w in SubliminalOverlay.ClassicWindows.ToArray()) if (w.IsVisible) raise(w);
        BubbleOverlay.RaiseAll(raise);
    }

    // WPF RecreateOverlays (OverlayService.cs:3519-3546): the tint, spiral and drain windows are closed and built again.
    private static void DefaultRecreate()
    {
        PinkFilterOverlay.RecreateWindows();
        SpiralOverlay.RecreateWindows();
        BrainDrainOverlay.RecreateHosts();
    }

    // WPF ReassertBounds (:3069-3084): the tint, spiral and drain windows put back on their monitor rect after a drift.
    private static void DefaultReassertBounds()
    {
        if (DisplayChangeCoordinator.SpawnsSuppressed) return;
        var targets = PinkFilterOverlay.Shown.Select(w => ((Window)w, w.TargetPx))
            .Concat(SpiralOverlay.Shown.Select(w => ((Window)w, w.TargetPx)))
            .Concat(BrainDrainOverlay.Active.Select(w => (w, w.Tag is global::Avalonia.Platform.Screen s ? s.Bounds : default(PixelRect))))
            .Concat(SharedOverlayHost.ActiveStagesWithTarget());
        ReassertBounds(targets, ActualPx, TintOverlayWindow.RestoreBoundsAfterScaling);
    }

    private static PixelRect ActualPx(Window w) =>
        new(w.Position, PixelSize.FromSize(w.ClientSize, w.DesktopScaling > 0 ? w.DesktopScaling : 1));

    /// <summary>WPF ReassertBoundsFor (:3103-3131): a visible window off its monitor rect is placed back; one pixel of
    /// slack covers DIP rounding, so a window in place is never touched. Returns how many moved.</summary>
    internal static int ReassertBounds(IEnumerable<(Window W, PixelRect Px)> targets, Func<Window, PixelRect> actual,
        Action<Window, PixelRect> restore)
    {
        var moved = 0;
        foreach (var (w, px) in targets.ToArray())
        {
            if (px.Width <= 0 || px.Height <= 0 || !w.IsVisible) continue;
            var a = actual(w);
            if (Math.Abs(a.X - px.X) <= 1 && Math.Abs(a.Y - px.Y) <= 1 && Math.Abs(a.Width - px.Width) <= 1 && Math.Abs(a.Height - px.Height) <= 1) continue;
            restore(w, px);
            moved++;
        }
        return moved;
    }

    // WPF ReassertZOrder (OverlayService.cs:3213-3244): the legacy pink, spiral and Brain Drain windows first, then
    // corner GIFs, then the compositor hosts with the capture-excluded Brain Drain surface last. So under the unified
    // host the drain is placed after the corner GIFs and ends over them; with the host off its legacy windows go
    // before them and the corner GIFs stay crisp.
    internal static IEnumerable<Window> Effects(IEnumerable<Window> pink, IEnumerable<Window> spiral,
        IEnumerable<Window> brainDrain, IEnumerable<Window> cornerGifs, bool unifiedHost = false) =>
        unifiedHost ? pink.Concat(spiral).Concat(cornerGifs).Concat(brainDrain)
            : pink.Concat(spiral).Concat(brainDrain).Concat(cornerGifs);

    // WPF OverlayService.cs:3221 ReassertOne: directly below the anchor, override-redirect or managed
    // (root-level configure on X11, SetWindowPos on Windows).
    internal static readonly Action<Window, Window> Below = (w, a) => X11Overlay.StackBelow(w, new[] { a });

    internal static bool Reconcile(IEnumerable<Window> effects, IReadOnlyList<Window> videos,
        IReadOnlyList<Window> bubbles, bool holdsEffects, bool quiesced, Func<Window, int> monitor,
        Func<Window, bool> primary, Action<Window, Window> below, Action<Window> raise,
        Action sinkKeepClear, ref bool hadAnchor, Func<Window, bool>? needsPin = null, bool force = false)
    {
        if (quiesced) return false;
        var list = effects.ToArray();
        effects = list;
        // WPF ReassertOne: a window whose topmost bit was lost counts as a recovery whichever way it is placed (:3472-3485).
        var lost = needsPin != null && list.Any(needsPin);
        var anchors = videos.Count > 0 ? videos : holdsEffects ? bubbles : Array.Empty<Window>();
        var fallback = anchors.FirstOrDefault(primary) ?? anchors.FirstOrDefault();
        if (anchors.Count > 0 && Deeper.BrowserEnhancementDispatcher.OverlayBandActive)
            foreach (var effect in effects) raise(effect); // WPF :3282, :3453 PinTopmost: a band is the video's own effect.
        else if (anchors.Count > 0)
            Pin(effects, anchors, fallback, monitor, below);
        else if (hadAnchor || force)
            foreach (var effect in effects) raise(effect); // WPF :3396-3406 after a top window closes; force -> PinTopmost (:3386-3391).
        else if (needsPin != null)
            foreach (var effect in effects)
                if (needsPin(effect)) raise(effect); // WPF :3541, :3551 PinTopmost: re-pin lost WS_EX_TOPMOST.
        hadAnchor = anchors.Count > 0;
        sinkKeepClear(); // WPF :3199-3201: keep-clear wins after every pin or raise.
        return lost;
    }

    // Seams for headless tests; the production path supplies the real windows and native call.
    internal static void Pin(IEnumerable<Window> effects, IReadOnlyList<Window> anchors, Window? fallback,
        Func<Window, int> monitor, Action<Window, Window> below)
    {
        var mapped = anchors.Select(w => (Window: w, Monitor: monitor(w))).ToArray();
        foreach (var effect in effects)
        {
            var anchor = OverlayZOrderPolicy.ResolveVideoAnchor(mapped, effect, monitor(effect), fallback);
            if (anchor != null) below(effect, anchor);
        }
    }
}
