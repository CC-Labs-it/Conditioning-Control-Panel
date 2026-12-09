using System;
using System.Collections.Generic;
using System.Linq;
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
    internal static void Stop() { Timer.Stop(); _hadAnchor = false; }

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

    internal static void Tick()
    {
        var videos = MandatoryVideoOverlay.Instance.Windows;
        var bubbles = BubbleCountWindow.OpenWindows.Cast<Window>().ToArray();
        var effects = Effects(PinkFilterOverlay.Shown, SpiralOverlay.Shown, BrainDrainOverlay.Active,
            CornerGifOverlay.ShownSlots.Select(CornerGifOverlay.WindowFor).OfType<Window>(),
            ConditioningControlPanel.CoreSettings.Current.UnifiedOverlayHost);
        Reconcile(effects, videos, bubbles, BubbleCountHost.Instance.Scheduler.HoldsEffects,
            DisplayChangeCoordinator.RenderQuiesced, Monitor,
            w => w.Screens.ScreenFromWindow(w)?.IsPrimary == true,
            Below, RaiseEffect,
            BrainDrainOverlay.SinkKeepClear, ref _hadAnchor, NeedsTopmostPin);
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

    internal static void Reconcile(IEnumerable<Window> effects, IReadOnlyList<Window> videos,
        IReadOnlyList<Window> bubbles, bool holdsEffects, bool quiesced, Func<Window, int> monitor,
        Func<Window, bool> primary, Action<Window, Window> below, Action<Window> raise,
        Action sinkKeepClear, ref bool hadAnchor, Func<Window, bool>? needsPin = null)
    {
        if (quiesced) return;
        var anchors = videos.Count > 0 ? videos : holdsEffects ? bubbles : Array.Empty<Window>();
        var fallback = anchors.FirstOrDefault(primary) ?? anchors.FirstOrDefault();
        if (anchors.Count > 0 && Deeper.BrowserEnhancementDispatcher.OverlayBandActive)
            foreach (var effect in effects) raise(effect); // WPF :3282, :3453 PinTopmost: a band is the video's own effect.
        else if (anchors.Count > 0)
            Pin(effects, anchors, fallback, monitor, below);
        else if (hadAnchor)
            foreach (var effect in effects) raise(effect); // WPF :3396-3406, after a top window closes.
        else if (needsPin != null)
            foreach (var effect in effects)
                if (needsPin(effect)) raise(effect); // WPF :3541, :3551 PinTopmost: re-pin lost WS_EX_TOPMOST.
        hadAnchor = anchors.Count > 0;
        sinkKeepClear(); // WPF :3199-3201: keep-clear wins after every pin or raise.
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
