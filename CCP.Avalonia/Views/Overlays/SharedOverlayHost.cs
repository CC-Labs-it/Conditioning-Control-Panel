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
        var drags = new List<Window>();
        foreach (var w in (windows ?? DefaultEffectWindows)()
            .Where(w => w.IsVisible && (w is not SharedOverlayStageWindow || w.Topmost) // WPF ChaosBubbleHostOverlay.cs:127-146
                && Array.IndexOf(ReassertedEffects, w.GetType()) >= 0)
            .OrderBy(w => Array.IndexOf(ReassertedEffects, w.GetType()))
            .ToArray())
        {
            if (w is FlashOverlayWindow flash && FlashOverlay.DesktopDrags.Contains(flash))
            {
                if (!FlashOverlay.AnchorAboveFlashes) drags.Add(flash);
                continue;
            }
            try { raiseOne(w); }
            catch (Exception ex) { Serilog.Log.Debug(ex, "Effect raise failed"); }
        }
        try { FlashOverlay.SeatDrags(drags, raiseOne); }
        catch (Exception ex) { Serilog.Log.Debug(ex, "Effect raise failed"); }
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
        if (w.Topmost || OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            return X11Overlay.SetOverrideRedirect(w, bounds, topmost: w.Topmost);
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        // Size before Position on a WM-managed window: Position first lets KWin replay a stale default size (X11Overlay.cs:331-339).
        var scale = X11Overlay.BoundsScaling(w, bounds);
        w.Width = bounds.Width / scale;
        w.Height = bounds.Height / scale;
        w.Position = bounds.Position;
        X11Overlay.TrackPhysicalBounds(w, bounds);
        return true;
    }

    // Under the unified host this stage is WPF's compositor host (CompositorEngine), which is always in the topmost
    // band: a Chaos run's bubbles leave it for their own windows, as WPF's go to ChaosBubbleHostOverlay
    // (BubbleOverlay.OnDemandStageAllowed). In legacy solid mode it is WPF's ChaosBubbleHostOverlay itself
    // (solid flashes and cards), which a Free Desktop (pin off) run keeps out of the topmost band, born and on
    // every raise (ChaosWindowZ.cs:41-52, ChaosBubbleHostOverlay.cs:183).
    private static bool Pinned => ConditioningControlPanel.CoreSettings.Current.UnifiedOverlayHost
        || !ConditioningControlPanel.Avalonia.Views.Chaos.ChaosRunHost.IsActive
        || ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop;

    internal static Func<Window, bool> Demote = X11Overlay.Demote;
    internal static Func<Window, bool> Raise = X11Overlay.Raise; // WPF SubliminalService.cs:829
    internal static Func<Window, IReadOnlyList<Window>, bool> StackBelow = X11Overlay.StackBelow;
    internal static Func<IReadOnlyList<Window>> LiveVideos = () => MandatoryVideoOverlay.Instance.Windows;
    /// <summary>A Bubble Count round holding effects (its count windows and answer card) stands in for the video
    /// (WPF OverlayService.cs:3186-3196); a playing video wins.</summary>
    internal static Func<IReadOnlyList<Window>> HeldRound = global::ConditioningControlPanel.Avalonia.Platform.OverlayZOrder.HeldRoundAnchors;
    /// <summary>What the stage and the drain are pinned under: the live videos, else a held round's windows.</summary>
    internal static IReadOnlyList<Window> Anchors()
    {
        var videos = LiveVideos();
        return videos.Count > 0 ? videos : HeldRound();
    }

    // WPF draws tint, spiral and cards on one host, so a raise never lifts the spiral over an "over" tint
    // (OverlayService.RefreshPinkFilterOrder), and ReassertZOrder keeps that host below a playing video
    // (OverlayService.cs:3071,3389, #497). Here they are separate windows, so restore both orders by hand.
    // With a video up, stack the stage under it, then an "over" tint directly under it too: the order is
    // video > tint > stage, so the tint still covers the stage once the video closes.
    private static void Seat(Window stage, bool raise, bool syncTint = true)
    {
        var videos = Anchors();
        if (videos.Count > 0 && !DeeperOverlayBandActive)
        {
            StackBelow(stage, videos);
            if (!CoreSettings.Current.PinkFilterUnderEffects)
                foreach (var tint in PinkFilterOverlay.Shown) StackBelow(tint, videos);
            StagePlaced();
            X11Overlay.LiftKeptOnTop();
            return;
        }
        if (raise) Raise(stage);
        if (syncTint && !CoreSettings.Current.PinkFilterUnderEffects) PinkFilterOverlay.SyncOrder();
        StagePlaced();
        // Preview bug 41 (ccp-bugs #1881): an open lock card stays over the stage after every placement, a fresh stage
        // (which maps on top without a raise) included; X11Overlay.Raise already does the same after each raise.
        X11Overlay.LiftKeptOnTop();
    }

    /// <summary>Runs after every placement of a pinned stage. WPF draws Brain Drain on the compositor's second,
    /// capture-excluded surface (CompositorEngine.cs:19-21, :510; BrainDrainLayer.ExcludeFromCapture), a window of its
    /// own per monitor, so its layer number 55 orders it on that surface alone. ReassertZOrder walks the hosts main
    /// first and excluded last (CompositorEngine.GetVisibleHostHandles :140-147), raising each or pinning each under
    /// the video in turn, and forces that pass every 5 s (OverlayService.cs:950-957), as FlashService.RaiseAllToFront
    /// does too (:366-370): the drain ends over every layer of the host. So the drain window follows the stage here,
    /// and keep-clear still sinks it last (OverlayService.cs:3307).</summary>
    internal static Action StagePlaced = BrainDrainOverlay.FollowStage;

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
        var videos = Anchors();
        if (videos.Count == 0) return;
        var above = DeeperOverlayBandActive;
        // A draggable flash may already span monitors when a video or held round starts.
        foreach (var flash in FlashOverlay.DesktopDrags.ToArray())
            if (flash.IsVisible)
                try { if (above) Raise(flash); else StackBelow(flash, videos); } catch { }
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

    /// <summary>A stage slot above every compositor layer, for what WPF draws in its own topmost window raised over
    /// the host: bouncing text (BouncingTextService.cs:365-372 re-raises HWND_TOPMOST every 0.5 s).</summary>
    internal const int OwnWindowBand = 200;

    /// <summary>WPF CompositorEngine.FindHostAnchorAt: the visible stage covering this desktop px, if any.</summary>
    internal static Window? VisibleStageAt(PixelPoint px)
    {
        foreach (var (bounds, stage) in Stages)
            if (stage.Window.IsVisible && bounds.Contains(px)) return stage.Window;
        return null;
    }

    /// <summary>Every visible stage (Lights Down keeps its dim under them, as WPF's host is re-pinned directly
    /// under the video on every 500 ms reconcile and so always lands between the video and the dim).</summary>
    internal static void AddVisibleStages(List<TopLevel> into)
    {
        foreach (var stage in Stages.Values) if (stage.Window.IsVisible) into.Add(stage.Window);
    }

    // WPF ChaosBubbleHostOverlay.GetActiveHandle: only a visible, pinned stage; a Free Desktop stage is never dragged back up.
    internal static IEnumerable<Window> ActivePinnedStages() =>
        Stages.Values.Select(s => s.Window).Where(w => w.IsVisible && w.Topmost).ToArray();

    internal static IEnumerable<(Window Window, PixelRect TargetPx)> ActiveStagesWithTarget() =>
        Stages.Select(kv => ((Window)kv.Value.Window, kv.Key)).ToArray();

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

    // ---- Stage input (WPF: the host is click-through and global mouse hooks hit-test bubbles,
    // BubbleService.cs:661, and clickable layer flashes, FlashService.cs:2648-2720) ----

    private sealed class StageInput
    {
        internal readonly Dictionary<object, (PixelRect[] Rects, int Count)> ByOwner = new();
        internal readonly Dictionary<object, Func<int, int, bool>> PointTests = new();
        internal readonly Func<int, int, bool> Hit;
        internal StageInput() => Hit = (x, y) =>
        {
            foreach (var test in PointTests.Values) if (test(x, y)) return true;
            return false;
        };
        internal PixelRect[] Union = new PixelRect[64];
        internal int Count;
        internal bool Passive;
    }
    private static readonly Dictionary<Window, StageInput> Inputs = new();

    /// <summary>How the union reaches the platform (tests swap it): an X11 input shape, or on Windows the
    /// cursor-polled click-through toggle (<see cref="X11Overlay.SetInputRects"/>).</summary>
    internal static Func<Window, PixelRect[], int, bool> ApplyInput = (w, rects, n) => X11Overlay.SetInputRects(w, rects, n);

    internal static Func<Window, PixelRect[], int, Func<int, int, bool>, bool> ApplyCursorInput = (stage, rects, count, hit) =>
        OperatingSystem.IsMacOS() ? MacOverlay.SetInputRects(stage, rects, count, hit) :
        stage.TryGetPlatformHandle() is { } handle && X11Overlay.BackendOf(handle) == OverlayBackend.Win32
        && Win32Overlay.SetInputRects(stage, handle.Handle, rects, count, hit);

    /// <summary>The input rects <paramref name="owner"/> wants on <paramref name="stage"/> (stage px; count 0 drops
    /// them). The stage takes the mouse only over the union of every owner's rects: the bubble field's discs
    /// and the clickable flashes, so neither owner can clear the other's. Applied on every call, as the bubble
    /// field always did (Windows polls the cursor with it); buffers are kept, so a per-frame caller allocates
    /// nothing. UI thread only.</summary>
    internal static void SetInputRects(Window stage, object owner, PixelRect[] rects, int count,
        Func<int, int, bool>? pointTest = null)
    {
        if (!Inputs.TryGetValue(stage, out var input))
        {
            if (count == 0 && pointTest == null)
            {
                stage.IsHitTestVisible = false;
                if (stage.IsVisible) ApplyInput(stage, rects, 0);
                return;
            }
            Inputs[stage] = input = new StageInput();
        }
        // Windows evaluates all owners at the current cursor on every update. A moving
        // flash can refresh the stage between bubble steps, even if the pointer moved.
        if (pointTest == null) input.PointTests.Remove(owner);
        else input.PointTests[owner] = pointTest;
        if (count == 0) input.ByOwner.Remove(owner);
        else
        {
            var buf = input.ByOwner.TryGetValue(owner, out var had) && had.Rects.Length >= count ? had.Rects : new PixelRect[Math.Max(count, 16)];
            Array.Copy(rects, buf, count);
            input.ByOwner[owner] = (buf, count);
        }
        var n = 0;
        foreach (var part in input.ByOwner.Values) n += part.Count;
        if (n > input.Union.Length) input.Union = new PixelRect[Math.Max(n, input.Union.Length * 2)];
        n = 0;
        foreach (var part in input.ByOwner.Values) { Array.Copy(part.Rects, 0, input.Union, n, part.Count); n += part.Count; }
        input.Count = n;
        var interactive = n > 0 || input.PointTests.Count > 0;
        stage.IsHitTestVisible = interactive;
        if (interactive && !input.Passive)
        {
            // Windows: keep WS_EX_NOACTIVATE even while the toggle clears WS_EX_TRANSPARENT over a target.
            X11Overlay.SetPassive(stage);
            input.Passive = true;
        }
        if (stage.IsVisible)
        {
            if (input.PointTests.Count > 0) ApplyCursorInput(stage, input.Union, n, input.Hit);
            else ApplyInput(stage, input.Union, n);
        }
        if (!interactive) Inputs.Remove(stage);
    }

    /// <summary>The union the stage takes the mouse over now (tests).</summary>
    internal static PixelRect[] InputOf(Window stage) =>
        Inputs.TryGetValue(stage, out var input) ? input.Union.AsSpan(0, input.Count).ToArray() : Array.Empty<PixelRect>();

    /// <summary>A stage's children in draw order, bottom to top: ZIndex, then insertion (tests, stills).</summary>
    internal static IReadOnlyList<Control> LayerOrder(Grid canvas) =>
        canvas.Children.Select((c, i) => (c, i)).OrderBy(t => t.c.ZIndex).ThenBy(t => t.i).Select(t => t.c).ToArray();

    // Only a StageInputSlot (a clickable flash) takes the pointer inside a stage; every other child is a picture.
    private static void KeepPicturesPassive(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems == null) return;
        foreach (var item in e.NewItems)
            if (item is Control c and not StageInputSlot) c.IsHitTestVisible = false;
    }

    internal static Lease? Acquire(PixelRect bounds, bool syncTint = true)
    {
        if (Stages.TryGetValue(bounds, out var live)) { live.Leases++; return new Lease(live); }
        // Hit-testable so a clickable flash's slot gets its press; KeepPicturesPassive keeps every picture out of it.
        var canvas = new Grid { IsHitTestVisible = true };
        canvas.Children.CollectionChanged += KeepPicturesPassive;
        var window = new SharedOverlayStageWindow
        {
            TargetPx = bounds,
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
            if (OperatingSystem.IsMacOS() && ReferenceEquals(Configure, DefaultConfigure) && !MacOverlay.Passive(window))
            {
                window.Close();
                return null;
            }
        }
        catch { window.Close(); return null; } // caller falls back to classic cards
        var stage = new Stage { Window = window, Canvas = canvas, Leases = 1, WmManaged = !window.Topmost && !OperatingSystem.IsWindows() };
        Stages[bounds] = stage;
        // A panic sweep may close it under live leases: forget it so the next Acquire builds a new one.
        window.Closed += (_, _) =>
        {
            if (Stages.TryGetValue(bounds, out var s) && s == stage) Stages.Remove(bounds);
            Inputs.Remove(window);
            if (Stages.Count == 0) RecoveryTimer.Stop();
        };
        RecoveryTimer.Start();
        Seat(window, raise: false, syncTint: syncTint);   // a fresh stage maps on top: also when a spiral starts mid-video
        return new Lease(stage);
    }
}
internal sealed class SharedOverlayStageWindow : Window
{
    internal PixelRect TargetPx { get; set; }

    public SharedOverlayStageWindow()
    {
        ScalingChanged += (_, _) => TintOverlayWindow.RestoreBoundsAfterScaling(this, TargetPx);
    }
}
