using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Platform.Deeper;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
using AvApp = global::ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;
public class OverlayZOrderTests
{
    [Fact]
    public Task EachEffectPinsBelowItsOwnMonitorAndTimerStops() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var v1 = new Window(); var v2 = new Window();
        var tint = new Window(); var spiral = new Window(); var corner = new Window(); var blur = new Window();
        var monitors = new Dictionary<Window, int> { [v1] = 0, [v2] = 1, [tint] = 0, [spiral] = 1, [corner] = 1, [blur] = 0 };
        var moves = new List<(Window, Window)>();
        OverlayZOrder.Pin(new[] { tint, spiral, corner, blur }, new[] { v1, v2 }, v1,
            w => monitors[w], (w, a) => moves.Add((w, a)));
        Assert.Equal(new[] { (tint, v1), (spiral, v2), (corner, v2), (blur, v1) }, moves);
        moves.Clear();
        OverlayZOrder.Pin(new[] { tint }, System.Array.Empty<Window>(), null, w => monitors[w], (w, a) => moves.Add((w, a)));
        Assert.Empty(moves);
        bool hadAnchor = false;
        OverlayZOrder.Reconcile(new[] { tint, spiral }, System.Array.Empty<Window>(), new[] { v1, v2 }, true, false,
            w => monitors[w], w => w == v1, (w, a) => moves.Add((w, a)), _ => { }, () => { }, ref hadAnchor);
        Assert.Equal(new[] { (tint, v1), (spiral, v2) }, moves);
        moves.Clear();
        OverlayZOrder.Reconcile(new[] { tint }, new[] { v1 }, new[] { v2 }, true, true,
            w => monitors[w], w => w == v1, (w, a) => moves.Add((w, a)), _ => { }, () => { }, ref hadAnchor);
        Assert.Empty(moves);
        OverlayZOrder.Reconcile(new[] { tint }, System.Array.Empty<Window>(), new[] { v1 }, false, false,
            w => monitors[w], w => w == v1, (w, a) => moves.Add((w, a)), _ => { }, () => { }, ref hadAnchor);
        Assert.Empty(moves);
        OverlayZOrder.Start(); Assert.True(OverlayZOrder.Running);
        OverlayZOrder.Stop(); Assert.False(OverlayZOrder.Running);
        return Task.CompletedTask;
    });
    // Review P1: the sweep pins through the root-level StackBelow (WPF ReassertOne), not the chaos
    // tunnel RestackBelow that skips override-redirect effects and sends Above for managed ones.
    // Review P2: corner GIFs come after Brain Drain so the blur never ends above them.
    [Fact]
    public Task SweepPinsThroughStackBelowAndKeepsCornerGifsLast() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var video = new Window(); var tint = new Window(); var spiral = new Window(); var blur = new Window(); var corner = new Window();
        var stacked = new List<(Window, Window)>();
        var previous = X11Overlay.StackBelowRequestedForTests;
        try
        {
            video.Show(); tint.Show();
            X11Overlay.StackBelowRequestedForTests = (w, a) => stacked.Add((w, a));
            OverlayZOrder.Below(tint, video);
            Assert.Equal(new[] { (tint, video) }, stacked);
        }
        finally { X11Overlay.StackBelowRequestedForTests = previous; video.Close(); tint.Close(); }
        Assert.Equal(new[] { tint, spiral, blur, corner },
            OverlayZOrder.Effects(new[] { tint }, new[] { spiral }, new[] { blur }, new[] { corner }));
        return Task.CompletedTask;
    });

    // Review P2: WPF OverlayService.cs:3282 keeps a live Deeper band's tint above the enhanced video
    // (ResolveZOrderAction :3453 PinTopmost); when the band ends the effects pin below it again.
    [Fact]
    public Task LiveDeeperBandRaisesEffectsAboveVideoUntilItEnds() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var video = new Window(); var tint = new Window();
        var moves = new List<(Window, Window)>(); var raises = new List<Window>(); bool hadAnchor = false;
        var dispatcher = new BrowserEnhancementDispatcher();
        using var source = new WebHostVideoTimeSource(new WebHost());
        var ctx = new EnhancementDispatchContext(new Enhancement(), source, 0, null);
        void Send(EffectPhase phase) => dispatcher.DispatchAsync(new TriggerEffectAction
            { EffectType = EffectTypes.Overlay, OverlayKind = OverlayKinds.PinkFilter, Phase = phase, EffectId = "band" }, ctx).GetAwaiter().GetResult();
        void Run() => OverlayZOrder.Reconcile(new[] { tint }, new[] { video }, System.Array.Empty<Window>(), false, false,
            _ => 0, _ => true, (w, a) => moves.Add((w, a)), raises.Add, () => { }, ref hadAnchor);
        try
        {
            Send(EffectPhase.Start);
            Run();
            Assert.Equal(new[] { tint }, raises);
            Assert.Empty(moves);
            Send(EffectPhase.Stop);
            raises.Clear();
            Run();
            Assert.Empty(raises);
            Assert.Equal(new[] { (tint, video) }, moves);
            Send(EffectPhase.Start);
            dispatcher.ResetOverlayBands();
            moves.Clear();
            Run();
            Assert.Empty(raises);
            Assert.Equal(new[] { (tint, video) }, moves);
        }
        finally { dispatcher.ResetOverlayBands(); }
        return Task.CompletedTask;
    });

    // WPF SessionEngine.cs:1762 starts the overlay sweep for a prescribed session too (OverlayService.cs:595).
    [Fact]
    public Task PrescribedSessionStartArmsTheSweepAndEngineStopDisarmsIt() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var previousSessions = AvApp.Sessions;
        var previousStopped = CoreEngine.StoppedHook;
        var runner = AvApp.Sessions = new SessionRunner(new SessionLogService());
        var shell = new MainShellWindow();
        try
        {
            CoreEngine.StoppedHook = shell.OnEngineStopped;
            OverlayZOrder.Stop();
            shell.StartSession(new Session { Id = "zorder", Name = "Z-order", DurationMinutes = 10 });
            Assert.True(CoreEngine.IsRunning);
            Assert.True(OverlayZOrder.Running);
            runner.Stop();
            CoreEngine.Stop();
            Assert.False(OverlayZOrder.Running);
        }
        finally
        {
            runner.Stop();
            CoreEngine.Stop();
            OverlayZOrder.Stop();
            CoreEngine.StoppedHook = previousStopped;
            AvApp.Sessions = previousSessions;
            shell.Close();
        }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ClosedAnchorRaisesEffectsOnceAfterQuiescence(bool bubble) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var anchor = new Window(); var tint = new Window(); var blur = new Window();
        var effects = new[] { tint, blur }; var none = System.Array.Empty<Window>();
        var events = new List<string>(); var raises = new List<Window>(); bool hadAnchor = false;
        void Run(Window[] videos, Window[] bubbles, bool hold, bool quiesced) =>
            OverlayZOrder.Reconcile(effects, videos, bubbles, hold, quiesced, _ => 0, _ => true,
                (w, a) => events.Add("pin"), w => { events.Add("raise"); raises.Add(w); },
                () => events.Add("sink"), ref hadAnchor);
        Run(bubble ? none : new[] { anchor }, bubble ? new[] { anchor } : none, bubble, false);
        Assert.Equal(new[] { "pin", "pin", "sink" }, events); events.Clear();
        Run(none, none, false, true); Assert.Empty(events); Assert.True(hadAnchor);
        Run(none, none, false, false);
        Assert.Equal(new[] { tint, blur }, raises); Assert.Equal(new[] { "raise", "raise", "sink" }, events);
        Assert.False(hadAnchor); events.Clear();
        Run(none, none, false, false); Assert.Equal(new[] { "sink" }, events);
        return Task.CompletedTask;
    });

    [Fact]
    public void Win32LostTopmostDetectsClearedFlagOnVisibleLiveWindowOnly()
    {
        var hwnd = new System.IntPtr(42);
        const uint overlayNoTopmost = Win32Overlay.OverlayBits | Win32Overlay.WsExTransparent | Win32Overlay.WsExNoActivate;
        const uint overlayTopmost = overlayNoTopmost | Win32Overlay.WsExTopmost;

        Assert.True(Win32Overlay.LostTopmost(hwnd, _ => true, _ => true, _ => overlayNoTopmost));
        Assert.False(Win32Overlay.LostTopmost(hwnd, _ => true, _ => true, _ => overlayTopmost));
        Assert.False(Win32Overlay.LostTopmost(hwnd, _ => true, _ => false, _ => overlayNoTopmost));
        Assert.False(Win32Overlay.LostTopmost(hwnd, _ => false, _ => true, _ => overlayNoTopmost));
        Assert.False(Win32Overlay.LostTopmost(System.IntPtr.Zero, _ => true, _ => true, _ => overlayNoTopmost));
    }

    // WPF OverlayService.cs:3541, 3551: an unanchored classic effect that lost WS_EX_TOPMOST re-pins on tick.
    [Fact]
    public Task UnanchoredEffectThatLostTopmostRePinsOnNextTickAndStopsOnPanic() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

        var tint = new Window(); var spiral = new Window(); var video = new Window();
        var effects = new[] { tint, spiral };
        var none = System.Array.Empty<Window>();
        var lost = new HashSet<Window> { tint };
        var events = new List<string>();
        var raised = new List<Window>();
        var pinned = new List<(Window, Window)>();
        bool hadAnchor = false;

        void Run(Window[] videos, bool quiesced) =>
            OverlayZOrder.Reconcile(effects, videos, none, false, quiesced, _ => 0, _ => true,
                (w, a) => { events.Add("pin"); pinned.Add((w, a)); },
                w => { events.Add("raise"); raised.Add(w); lost.Remove(w); },
                () => events.Add("sink"), ref hadAnchor, lost.Contains);

        // Quiesced tick stands down completely.
        Run(none, quiesced: true);
        Assert.Empty(events);
        Assert.Contains(tint, lost);

        // Next unanchored tick re-pins only the effect that lost TOPMOST, then runs keep-clear.
        Run(none, quiesced: false);
        Assert.Equal(new[] { tint }, raised);
        Assert.Equal(new[] { "raise", "sink" }, events);

        // Steady-state next tick does not churn when TOPMOST is intact.
        events.Clear(); raised.Clear();
        Run(none, quiesced: false);
        Assert.Empty(raised);
        Assert.Equal(new[] { "sink" }, events);

        // With an active video anchor, even a lost-topmost effect pins below the video instead of raising above it.
        lost.Add(tint);
        events.Clear(); pinned.Clear();
        Run(new[] { video }, quiesced: false);
        Assert.Empty(raised);
        Assert.Equal(new[] { (tint, video), (spiral, video) }, pinned);

        // End-to-end Tick() through NeedsTopmostPin + RaiseEffect, and panic stops the sweep timer cleanly.
        var prevNeedsPin = OverlayZOrder.NeedsTopmostPin;
        var prevRaise = OverlayZOrder.RaiseEffect;
        var prevConfigure = ConditioningControlPanel.Avalonia.Views.Overlays.PinkFilterOverlay.ConfigureWindowForTests;
        var prevSkip = ConditioningControlPanel.Avalonia.Views.Overlays.PinkFilterOverlay.SkipPlatformChecksForTests;
        var prevUnified = CoreSettings.Current.UnifiedOverlayHost;
        var host = new Window();
        var tickRaised = new List<Window>();
        try
        {
            CoreSettings.Current.UnifiedOverlayHost = false;
            ConditioningControlPanel.Avalonia.Views.Overlays.PinkFilterOverlay.SkipPlatformChecksForTests = true;
            ConditioningControlPanel.Avalonia.Views.Overlays.PinkFilterOverlay.ConfigureWindowForTests = (_, _) => true;
            host.Show();
            ConditioningControlPanel.Avalonia.Views.Overlays.PinkFilterOverlay.SetSustained(host, 0.4);
            Assert.NotEmpty(ConditioningControlPanel.Avalonia.Views.Overlays.PinkFilterOverlay.Shown);

            var lostViaTick = new HashSet<Window>(ConditioningControlPanel.Avalonia.Views.Overlays.PinkFilterOverlay.Shown);
            OverlayZOrder.NeedsTopmostPin = lostViaTick.Contains;
            OverlayZOrder.RaiseEffect = w => { tickRaised.Add(w); lostViaTick.Remove(w); };

            OverlayZOrder.Stop(); // Start these two ordinary ticks outside the periodic forced pass.
            OverlayZOrder.Start();
            Assert.True(OverlayZOrder.Running);
            OverlayZOrder.Tick();
            Assert.Equal(ConditioningControlPanel.Avalonia.Views.Overlays.PinkFilterOverlay.Shown, tickRaised);

            tickRaised.Clear();
            OverlayZOrder.Tick();
            Assert.Empty(tickRaised);

            PanicSurfaces.StopAll("test");
            Assert.False(OverlayZOrder.Running);
            Assert.Empty(ConditioningControlPanel.Avalonia.Views.Overlays.PinkFilterOverlay.Shown);
        }
        finally
        {
            OverlayZOrder.Stop();
            ConditioningControlPanel.Avalonia.Views.Overlays.PinkFilterOverlay.Stop();
            ConditioningControlPanel.Avalonia.Views.Overlays.PinkFilterOverlay.CloseAll();
            OverlayZOrder.NeedsTopmostPin = prevNeedsPin;
            OverlayZOrder.RaiseEffect = prevRaise;
            ConditioningControlPanel.Avalonia.Views.Overlays.PinkFilterOverlay.ConfigureWindowForTests = prevConfigure;
            ConditioningControlPanel.Avalonia.Views.Overlays.PinkFilterOverlay.SkipPlatformChecksForTests = prevSkip;
            CoreSettings.Current.UnifiedOverlayHost = prevUnified;
            host.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ReassertBounds_RestoresDriftedStageAndLeavesAlignedOneUntouched() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();

        var drifted = new SharedOverlayStageWindow { Width = 2576, Height = 1449 };
        var aligned = new SharedOverlayStageWindow { Width = 3328, Height = 1872 };
        var target = new PixelRect(1440, 1404, 3328, 1872);
        var restored = new List<(Window, PixelRect)>();
        try
        {
            drifted.Show();
            aligned.Show();
            int moved = OverlayZOrder.ReassertBounds(
                new[] { ((Window)drifted, target), ((Window)aligned, target) },
                w => ReferenceEquals(w, drifted) ? new PixelRect(1440, 1404, 2576, 1449) : new PixelRect(1440, 1404, 3327, 1872),
                (w, px) => restored.Add((w, px)));
            Assert.Equal(1, moved);
            Assert.Equal(new[] { ((Window)drifted, target) }, restored);
        }
        finally
        {
            drifted.Close();
            aligned.Close();
        }
        return Task.CompletedTask;
    });
}
