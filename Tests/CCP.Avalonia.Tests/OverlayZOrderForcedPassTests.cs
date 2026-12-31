using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF UpdateOverlays (OverlayService.cs:918-959): every 10th 500 ms tick is a forced ReassertZOrder plus
/// ReassertBounds, and 3 s of continuous topmost loss recreates the effect windows, at most 3 times.</summary>
public class OverlayZOrderForcedPassTests
{
    private static void EnsureApp()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    [Fact]
    public Task A_forced_pass_raises_every_effect_but_still_pins_under_a_video() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var tint = new Window(); var spiral = new Window(); var video = new Window();
        var effects = new[] { tint, spiral };
        var none = Array.Empty<Window>();
        var events = new List<string>();
        bool hadAnchor = false;
        bool Run(Window[] videos, bool force, Func<Window, bool>? lost = null) =>
            OverlayZOrder.Reconcile(effects, videos, none, false, false, _ => 0, _ => true,
                (w, a) => events.Add(w == tint ? "pin tint" : "pin spiral"),
                w => events.Add(w == tint ? "raise tint" : "raise spiral"),
                () => events.Add("sink"), ref hadAnchor, lost ?? (_ => false), force);

        Assert.False(Run(none, force: false));
        Assert.Equal(new[] { "sink" }, events);   // steady tick, nothing lost: no churn

        events.Clear();
        Assert.False(Run(none, force: true));     // WPF ResolveZOrderAction: force -> PinTopmost, in pass order
        Assert.Equal(new[] { "raise tint", "raise spiral", "sink" }, events);

        events.Clear();
        Run(new[] { video }, force: true);         // a playing video still wins: pinned under it, never raised
        Assert.Equal(new[] { "pin tint", "pin spiral", "sink" }, events);

        events.Clear(); hadAnchor = false;
        Assert.True(Run(none, force: false, lost: w => w == spiral));   // a lost bit counts as a recovery
        Assert.Equal(new[] { "raise spiral", "sink" }, events);
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_tail_of_a_forced_pass_raises_attention_then_sinks_then_lifts_the_round_and_the_lock_card() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var flash = new Window(); var round = new Window(); var card = new Window();
        var events = new List<string>();
        var (prevAttention, prevProtected) = (OverlayZOrder.RaiseAttentionLayer, OverlayZOrder.ProtectedWindows);
        try
        {
            OverlayZOrder.RaiseAttentionLayer = raise => raise(flash);
            OverlayZOrder.ProtectedWindows = () => new[] { card };
            OverlayZOrder.AfterForcedPass(w => events.Add(w == flash ? "flash" : w == round ? "round" : w == card ? "card" : "?"),
                new[] { round }, () => events.Add("sink"));
            Assert.Equal(new[] { "flash", "sink", "round", "card" }, events);
        }
        finally { (OverlayZOrder.RaiseAttentionLayer, OverlayZOrder.ProtectedWindows) = (prevAttention, prevProtected); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Every_tenth_tick_forces_the_pass_and_the_bounds_and_lasting_loss_recreates_three_times() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var prev = (OverlayZOrder.NeedsTopmostPin, OverlayZOrder.RaiseEffect, OverlayZOrder.RaiseAttentionLayer, OverlayZOrder.ProtectedWindows,
            OverlayZOrder.RecreateEffects, OverlayZOrder.ReassertBoundsNow, PinkFilterOverlay.ConfigureWindowForTests,
            PinkFilterOverlay.SkipPlatformChecksForTests, CoreSettings.Current.UnifiedOverlayHost);
        var host = new Window(); var card = new Window();
        var raised = new List<Window>();
        int attention = 0, bounds = 0, recreated = 0;
        bool losing = false;
        try
        {
            CoreSettings.Current.UnifiedOverlayHost = false;
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            PinkFilterOverlay.ConfigureWindowForTests = (_, _) => true;
            host.Show();
            PinkFilterOverlay.SetSustained(host, 0.4);
            var tint = Assert.Single(PinkFilterOverlay.Shown);

            OverlayZOrder.NeedsTopmostPin = _ => losing;
            OverlayZOrder.RaiseEffect = raised.Add;
            OverlayZOrder.RaiseAttentionLayer = _ => attention++;
            OverlayZOrder.ProtectedWindows = () => new[] { card };
            OverlayZOrder.ReassertBoundsNow = () => bounds++;
            OverlayZOrder.RecreateEffects = () => recreated++;
            OverlayZOrder.Stop();   // counters from other tests start at zero

            for (var i = 0; i < 9; i++) OverlayZOrder.Tick();
            Assert.Empty(raised);
            Assert.Equal((0, 0), (attention, bounds));
            OverlayZOrder.Tick();                                  // the 10th: forced
            Assert.Equal(new Window[] { tint, card }, raised);     // the tint, then the lock card back over it
            Assert.Equal((1, 1), (attention, bounds));

            losing = true;                                         // the tint keeps losing its bit
            for (var i = 0; i < 5; i++) OverlayZOrder.Tick();
            Assert.Equal(0, recreated);
            OverlayZOrder.Tick();                                  // 6 ticks = 3 s
            Assert.Equal(1, recreated);
            for (var i = 0; i < 18; i++) OverlayZOrder.Tick();
            Assert.Equal(3, recreated);                            // the budget: then only forced passes
            Assert.Equal(3, OverlayZOrder.RecreateAttempts);
            losing = false;
            OverlayZOrder.Tick();
            Assert.Equal(0, OverlayZOrder.RecreateAttempts);       // topmost regained: the budget is back
        }
        finally
        {
            OverlayZOrder.Stop();
            PinkFilterOverlay.Stop(); PinkFilterOverlay.CloseAll();
            (OverlayZOrder.NeedsTopmostPin, OverlayZOrder.RaiseEffect, OverlayZOrder.RaiseAttentionLayer, OverlayZOrder.ProtectedWindows,
                OverlayZOrder.RecreateEffects, OverlayZOrder.ReassertBoundsNow, PinkFilterOverlay.ConfigureWindowForTests,
                PinkFilterOverlay.SkipPlatformChecksForTests, CoreSettings.Current.UnifiedOverlayHost) = prev;
            host.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Bounds_put_back_only_a_visible_window_that_drifted() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        var inPlace = new Window(); var drifted = new Window(); var hidden = new Window();
        inPlace.Show(); drifted.Show();
        try
        {
            var px = new PixelRect(0, 0, 1920, 1080);
            var actual = new Dictionary<Window, PixelRect>
            {
                [inPlace] = new PixelRect(0, 0, 1921, 1080),   // a pixel of DIP rounding is in place
                [drifted] = new PixelRect(0, 0, 1280, 720),    // the #457 shrink
                [hidden] = new PixelRect(5, 5, 10, 10),
            };
            var restored = new List<Window>();
            var moved = OverlayZOrder.ReassertBounds(new[] { (inPlace, px), (drifted, px), (hidden, px) },
                w => actual[w], (w, _) => restored.Add(w));
            Assert.Equal(1, moved);
            Assert.Equal(new[] { drifted }, restored);
        }
        finally { inPlace.Close(); drifted.Close(); }
        return Task.CompletedTask;
    });
}
