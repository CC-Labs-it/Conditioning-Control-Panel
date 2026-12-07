using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>WPF ChaosBubbleHostOverlay's passive click-through stage for one screen (its own DPI).
/// Each consumer keeps one lease per screen; the stage closes when its last lease is disposed. UI thread only.</summary>
// ponytail: per-screen legacy stages; existing chaos/tint consumers still need a compositor migration.
internal static class SharedOverlayHost
{
    // WPF OverlayService.cs:124-163, 3250-3381: sweep visible effect windows in z-order, skipping while
    // a mandatory video is playing. Panic, Lockdown, toasts, cards and other interactive windows stay put.
    private static readonly Type[] ReassertedEffects =
    {
        typeof(TintOverlayWindow), typeof(SpiralOverlayWindow), typeof(FlashOverlayWindow),
        typeof(SubliminalOverlayWindow), typeof(BubbleOverlayWindow), typeof(SharedOverlayStageWindow)
    };

    internal static IEnumerable<Window> DefaultEffectWindows() =>
        (Application.Current?.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows
        ?? Array.Empty<Window>();

    internal static void ReassertEffects(Func<IEnumerable<Window>>? windows = null, Action<Window>? raise = null)
    {
        // WPF OverlayService:3050-3120, 3282: keep the mandatory video anchor above ambient effects unless a Deeper band is live.
        if (CoreEngine.Video?.IsPlaying == true && !DeeperOverlayBandActive) return;
        var raiseOne = raise ?? (w => X11Overlay.Raise(w));
        foreach (var w in (windows ?? DefaultEffectWindows)()
            .Where(w => w.IsVisible && (w is not SharedOverlayStageWindow || w.Topmost) // WPF ChaosBubbleHostOverlay.cs:127-146
                && Array.IndexOf(ReassertedEffects, w.GetType()) >= 0)
            .OrderBy(w => Array.IndexOf(ReassertedEffects, w.GetType()))
            .ToArray())
        {
            try { raiseOne(w); }
            catch (Exception ex) { Serilog.Log.Debug(ex, "Effect raise failed"); }
        }
    }
    // No compositor -> no per-pixel transparency: the stage would paint an opaque full-screen block for the
    // whole run. Refuse like PinkFilterOverlay/CornerGifOverlay; the caller falls back to classic cards.
    internal static readonly Func<Window, PixelRect, bool> DefaultConfigure = (w, bounds) =>
        X11Overlay.IsCompositing && X11Overlay.SetClickThrough(w, true) && Place(w, bounds);
    internal static Func<Window, PixelRect, bool> Configure = DefaultConfigure;
    internal static bool CanUseHost => !ReferenceEquals(Configure, DefaultConfigure) || X11Overlay.IsCompositing;

    // Free Desktop on X11: no override-redirect, so the WM may stack other apps above the stage
    // (WPF ChaosWindowZ.cs:47-50 HWND_NOTOPMOST); Windows demotes through SetOverrideRedirect's topmost.
    internal static bool Place(Window w, PixelRect bounds)
    {
        if (w.Topmost || OperatingSystem.IsWindows()) return X11Overlay.SetOverrideRedirect(w, bounds, topmost: w.Topmost);
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        // Size before Position on a WM-managed window: Position first lets KWin replay a stale default size (X11Overlay.cs:331-339).
        var scale = X11Overlay.BoundsScaling(w, bounds);
        w.Width = bounds.Width / scale;
        w.Height = bounds.Height / scale;
        w.Position = bounds.Position;
        return true;
    }

    // WPF ChaosWindowZ.cs:41-52 and ChaosBubbleHostOverlay.cs:183: a Free Desktop (pin off) chaos run
    // keeps the stage out of the topmost band, born and on every raise.
    private static bool Pinned => !ConditioningControlPanel.Avalonia.Views.Chaos.ChaosRunHost.IsActive
        || ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop;

    internal static Func<Window, bool> Demote = X11Overlay.Demote;
    internal static Func<Window, bool> Raise = X11Overlay.Raise; // WPF SubliminalService.cs:829
    internal static Func<Window, IReadOnlyList<Window>, bool> StackBelow = X11Overlay.StackBelow;
    internal static Func<IReadOnlyList<Window>> LiveVideos = () => MandatoryVideoOverlay.Instance.Windows;

    // WPF draws tint, spiral and cards on one host, so a raise never lifts the spiral over an "over" tint
    // (OverlayService.RefreshPinkFilterOrder), and ReassertZOrder keeps that host below a playing video
    // (OverlayService.cs:3071,3389, #497). Here they are separate windows, so restore both orders by hand.
    // With a video up, stack the stage under it, then an "over" tint directly under it too: the order is
    // video > tint > stage, so the tint still covers the stage once the video closes.
    private static void Seat(Window stage, bool raise, bool syncTint = true)
    {
        var videos = LiveVideos();
        if (videos.Count > 0 && !DeeperOverlayBandActive)
        {
            StackBelow(stage, videos);
            if (!CoreSettings.Current.PinkFilterUnderEffects)
                foreach (var tint in PinkFilterOverlay.Shown) StackBelow(tint, videos);
            return;
        }
        if (raise) Raise(stage);
        if (syncTint && !CoreSettings.Current.PinkFilterUnderEffects) PinkFilterOverlay.SyncOrder();
    }

    // WPF OverlayService.cs:64-95: a live Deeper overlay band IS the enhanced video's effect, so while
    // any band is open the overlays sit ABOVE a playing video instead of the #497 below-video pin.
    private static int _deeperOverlayBandDepth;
    internal static bool DeeperOverlayBandActive => System.Threading.Volatile.Read(ref _deeperOverlayBandDepth) > 0;
    internal static void BeginDeeperOverlayBand() { System.Threading.Interlocked.Increment(ref _deeperOverlayBandDepth); ReassertVideoOrder(); }
    internal static void EndDeeperOverlayBand()
    {
        if (System.Threading.Interlocked.Decrement(ref _deeperOverlayBandDepth) < 0)
            System.Threading.Interlocked.Exchange(ref _deeperOverlayBandDepth, 0);
        ReassertVideoOrder();
    }
    /// <summary>Engine stop and panic: a band that never saw its Stop must not strand overlays above later videos.</summary>
    internal static void ResetDeeperOverlayBands() => System.Threading.Interlocked.Exchange(ref _deeperOverlayBandDepth, 0);

    // WPF OverlayService.cs:3282-3328 ReassertZOrder: tint and classic spiral windows, then the hosts,
    // above the video while a band is live, else directly below it. No video: nothing to re-seat. UI thread only.
    internal static void ReassertVideoOrder()
    {
        var videos = LiveVideos();
        if (videos.Count == 0) return;
        var above = DeeperOverlayBandActive;
        IEnumerable<Window> tints = PinkFilterOverlay.Shown, spirals = SpiralOverlay.Shown;
        // Last one placed ends nearest the video: an "over" tint goes last (RefreshPinkFilterOrder).
        var order = CoreSettings.Current.PinkFilterUnderEffects ? tints.Concat(spirals) : spirals.Concat(tints);
        foreach (var w in order.ToArray())
            try { if (above) Raise(w); else StackBelow(w, videos); } catch { }
        foreach (var stage in Stages.Values.ToArray()) if (Pinned) Seat(stage.Window, raise: true);
    }

    // WPF compositor: one host per screen, so consumers' ZIndex orders them (SpiralLayer above SubliminalLayer,
    // passive flashes under the cards): subliminal cards, flashes and spirals share it.
    // WmManaged: born in a Free Desktop run on X11 (Place), so it stays WM-managed even after Lease.Raise re-pins it.
    internal sealed class Stage { internal Window Window = null!; internal Grid Canvas = null!; internal int Leases; internal bool WmManaged; }
    private static readonly Dictionary<PixelRect, Stage> Stages = new();

    // WPF ChaosBubbleHostOverlay.GetActiveHandle: only a visible, pinned stage; a Free Desktop stage is never dragged back up.
    internal static IEnumerable<Window> ActivePinnedStages() =>
        Stages.Values.Select(s => s.Window).Where(w => w.IsVisible && w.Topmost).ToArray();

    // WPF OverlayService.cs:1003-1009, 3342-3381: the attention layer gets a forced re-raise every 5 s, so a
    // topmost fullscreen app cannot bury it for good. Runs only while a stage is live.
    private static readonly DispatcherTimer RecoveryTimer = CreateRecoveryTimer();
    private static DispatcherTimer CreateRecoveryTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        t.Tick += (_, _) => RecoverPinnedStages();
        return t;
    }
    internal static bool IsRecoveryTimerRunning => RecoveryTimer.IsEnabled;
    internal static void RecoverPinnedStages()
    {
        foreach (var w in ActivePinnedStages())
        {
            try { Seat(w, raise: true); }
            catch (Exception ex) { Serilog.Log.Debug(ex, "Stage recovery failed"); }
        }
    }

    internal sealed class Lease : IDisposable
    {
        private Stage? _stage;
        internal Grid Canvas { get; }
        internal bool WmManaged { get; }
        internal Lease(Stage stage) => (_stage, Canvas, WmManaged) = (stage, stage.Canvas, stage.WmManaged);
        internal void Raise(bool syncTint = true)
        {
            if (_stage == null) return;
            if (!Pinned) { _stage.Window.Topmost = false; Demote(_stage.Window); return; }
            // A stage born in Free Desktop is WM-managed: re-pin it (WPF ChaosWindowZ.RaiseTopmost HWND_TOPMOST).
            _stage.Window.Topmost = true;
            Seat(_stage.Window, raise: true, syncTint: syncTint);
        }
        public void Dispose()
        {
            var s = _stage; _stage = null;
            if (s != null && --s.Leases == 0) s.Window.Close(); // the last consumer closes the stage
        }
    }

    internal static void RaiseLive()
    {
        if (!Pinned) return;
        // Only the stages: this runs over a playing video, and WPF keeps the tint below it (OverlayService.cs:3250-3297).
        foreach (var stage in Stages.Values) Raise(stage.Window);
    }

    internal static Lease? Acquire(PixelRect bounds, bool syncTint = true)
    {
        if (Stages.TryGetValue(bounds, out var live)) { live.Leases++; return new Lease(live); }
        var canvas = new Grid { IsHitTestVisible = false };
        var window = new SharedOverlayStageWindow
        {
            WindowDecorations = WindowDecorations.None,
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent },
            Background = Brushes.Transparent, Topmost = Pinned, ShowInTaskbar = false,
            ShowActivated = false, CanResize = false, Focusable = false,
            IsHitTestVisible = false, Content = canvas,
        };
        try
        {
            if (!Configure(window, bounds)) { window.Close(); return null; }
            window.Show();
        }
        catch { window.Close(); return null; } // caller falls back to classic cards
        var stage = new Stage { Window = window, Canvas = canvas, Leases = 1, WmManaged = !window.Topmost && !OperatingSystem.IsWindows() };
        Stages[bounds] = stage;
        // A panic sweep may close it under live leases: forget it so the next Acquire builds a new one.
        window.Closed += (_, _) =>
        {
            if (Stages.TryGetValue(bounds, out var s) && s == stage) Stages.Remove(bounds);
            if (Stages.Count == 0) RecoveryTimer.Stop();
        };
        RecoveryTimer.Start();
        Seat(window, raise: false, syncTint: syncTint);   // a fresh stage maps on top: also when a spiral starts mid-video
        return new Lease(stage);
    }
}
internal sealed class SharedOverlayStageWindow : Window { }
