using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public class ChaosEStimElectrifiedTests
{
    private static AmbientBubble Bubble(double center, EffectBubbleSpec spec) => new()
    {
        X = center - 10, Y = -10, Size = 20, Clickable = true, Spec = spec
    };

    [Fact]
    public Task Victim_gate_selects_nearest_without_spending_or_chaining_and_end_cancels() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var stateField = typeof(ChaosRunHost).GetField("_state", BindingFlags.NonPublic | BindingFlags.Static)!;
        var zapField = typeof(ChaosRunHost).GetField("_lastBodyBuzzZap", BindingFlags.NonPublic | BindingFlags.Static)!;
        var oldState = stateField.GetValue(null);
        var oldZap = zapField.GetValue(null);
        var canShow = ChaosEStimOverlay.CanShow;
        var checks = ChaosEStimOverlay.SkipPlatformChecksForTests;
        var skia = CoreSettings.Current.ChaosSkiaFxEnabled;
        try
        {
            CoreSettings.Current.ChaosSkiaFxEnabled = false;
            ChaosEStimOverlay.CanShow = () => true;
            ChaosEStimOverlay.SkipPlatformChecksForTests = true;
            BubbleOverlay.BeginChaos(new Border(), _ => { }, _ => { });
            var state = new ChaosRunState(new ChaosRunConfig());
            stateField.SetValue(null, state);
            var live = Bubble(100, new EffectBubbleSpec { IsLive = true });
            var treat = Bubble(300, new EffectBubbleSpec());
            var edge = Bubble(620, new EffectBubbleSpec());
            var fourth = Bubble(615, new EffectBubbleSpec());
            var outside = Bubble(621, new EffectBubbleSpec());
            var darter = Bubble(10, new EffectBubbleSpec { IsDarter = true });
            var freeze = Bubble(20, new EffectBubbleSpec { IsFreeze = true });
            BubbleOverlay.Field.Bubbles.AddRange(new[] { edge, outside, fourth, freeze, treat, darter, live });
            BubbleOverlay.ArmEStim(2, true);
            ChaosRunHost.ElectrifiedVictim(new Point(0, 0));
            Assert.Equal(0, ChaosRunHost.BodyBuzzHopCount);
            Assert.Null(ChaosEStimOverlay.Active);
            Assert.Equal(2, BubbleOverlay.EStimCharges);

            // The third closest eligible target is inside the boundary; the fourth is at 620.
            state.ElectrifiedRabbits = true;
            ChaosRunHost.ElectrifiedVictim(new Point(0, 0));
            Assert.Equal(3, ChaosRunHost.BodyBuzzHopCount);
            Assert.Equal(3, ChaosEStimOverlay.Active!.BoltCount);
            Assert.Equal(2, BubbleOverlay.EStimCharges);
            await Task.Delay(350);
            Assert.True(live.Popping && !live.Deflating);
            Assert.True(treat.Popping);
            Assert.True(fourth.Popping);
            Assert.False(edge.Popping);
            Assert.False(outside.Popping);
            Assert.False(darter.Popping);
            Assert.False(freeze.Popping);
            Assert.Equal(2, BubbleOverlay.EStimCharges);
            Assert.Equal(0, ChaosRunHost.BodyBuzzHopCount);

            // The inclusive 620 px boundary is reachable once nearer targets are gone.
            ChaosRunHost.ElectrifiedVictim(new Point(0, 0));
            Assert.Equal(1, ChaosRunHost.BodyBuzzHopCount);
            Assert.Equal(1, ChaosEStimOverlay.Active!.BoltCount);
            BubbleOverlay.EndChaos();
            Assert.Equal(0, ChaosRunHost.BodyBuzzHopCount);
            await Task.Delay(120);
            Assert.False(edge.Popping);
        }
        finally
        {
            BubbleOverlay.EndChaos();
            BubbleOverlay.Field.Bubbles.Clear();
            ChaosEStimOverlay.CloseActive();
            ChaosEStimOverlay.CanShow = canShow;
            ChaosEStimOverlay.SkipPlatformChecksForTests = checks;
            CoreSettings.Current.ChaosSkiaFxEnabled = skia;
            stateField.SetValue(null, oldState);
            zapField.SetValue(null, oldZap);
        }
    });
    [Fact]
    public Task Panic_cancels_pending_victim_hops() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var canShow = ChaosEStimOverlay.CanShow;
        ChaosEStimOverlay.CanShow = () => false;
        var shell = new MainShellWindow();
        shell.Show();
        try
        {
            ChaosMeta.Init();
            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3 });
            ChaosRunHost.Overlay!.FinishCountdown();
            ChaosRunHost.StopTimerForTests();
            ChaosRunHost.State!.ElectrifiedRabbits = true;
            BubbleOverlay.Field.Bubbles.Clear();
            var target = Bubble(100, new EffectBubbleSpec());
            BubbleOverlay.Field.Bubbles.Add(target);
            ChaosRunHost.ElectrifiedVictim(new Point(0, 0));
            Assert.Equal(1, ChaosRunHost.BodyBuzzHopCount);
            ChaosRunHost.ForceShutdown();
            Assert.Equal(0, ChaosRunHost.BodyBuzzHopCount);
            await Task.Delay(120);
            Assert.False(target.Popping);
        }
        finally
        {
            ChaosRunHost.ForceShutdown();
            shell.Close();
            ChaosEStimOverlay.CanShow = canShow;
        }
    });

    private static Task WithHarness(Func<ChaosRunState, SettingsService, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var stateField = typeof(ChaosRunHost).GetField("_state", BindingFlags.NonPublic | BindingFlags.Static)!;
        var zapField = typeof(ChaosRunHost).GetField("_lastBodyBuzzZap", BindingFlags.NonPublic | BindingFlags.Static)!;
        var oldState = stateField.GetValue(null);
        var oldZap = zapField.GetValue(null);
        var oldProvider = CoreSettings.ServiceProvider;
        var oldCanShow = ChaosEStimOverlay.CanShow;
        var oldEStimSkip = ChaosEStimOverlay.SkipPlatformChecksForTests;
        var oldSkiaSkip = ChaosSkiaFxOverlay.SkipPlatformChecksForTests;
        var oldSkiaComp = ChaosSkiaFxOverlay.Composited;
        var oldAudio = CoreAudio.PlayOneShotProvider;
        var oldClock = BubbleOverlay.Field.Clock;
        var oldFirer = EffectPayload.Firer;
        var incoming = BubbleOverlay.Field.Bubbles.ToArray();
        var settings = new SettingsService();
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            settings.Current.ChaosSkiaFxEnabled = false;
            settings.Current.GentleVisuals = false;
            ChaosEStimOverlay.SkipPlatformChecksForTests = true;
            ChaosEStimOverlay.CanShow = () => true;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = true;
            ChaosSkiaFxOverlay.Composited = () => true;
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };
            EffectPayload.Firer = null;
            BubbleOverlay.EndChaos();
            ChaosEStimOverlay.CloseActive();
            ChaosSkiaFxOverlay.CloseActive();
            BubbleOverlay.Field.Bubbles.Clear();
            var state = new ChaosRunState(new ChaosRunConfig());
            stateField.SetValue(null, state);
            await body(state, settings);
        }
        finally
        {
            ChaosRunHost.ForceShutdown();
            BubbleOverlay.EndChaos();
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Field.Bubbles.AddRange(incoming);
            BubbleOverlay.Field.Clock = oldClock;
            ChaosEStimOverlay.CloseActive();
            ChaosSkiaFxOverlay.CloseActive();
            ChaosEStimOverlay.CanShow = oldCanShow;
            ChaosEStimOverlay.SkipPlatformChecksForTests = oldEStimSkip;
            ChaosSkiaFxOverlay.SkipPlatformChecksForTests = oldSkiaSkip;
            ChaosSkiaFxOverlay.Composited = oldSkiaComp;
            CoreAudio.PlayOneShotProvider = oldAudio;
            EffectPayload.Firer = oldFirer;
            settings.SealForReset();
            CoreSettings.ServiceProvider = oldProvider;
            stateField.SetValue(null, oldState);
            zapField.SetValue(null, oldZap);
        }
    });

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public Task Shared_gentle_visuals_bolt_routing_and_zap_throttle(bool skia, bool gentle, bool expectSkia) => WithHarness((state, settings) =>
    {
        state.ElectrifiedRabbits = true;
        settings.Current.ChaosSkiaFxEnabled = skia;
        settings.Current.GentleVisuals = gentle;
        BubbleOverlay.BeginChaos(new Border(), _ => { });
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        BubbleOverlay.Field.Clock = () => now;
        var zaps = new List<string>();
        CoreAudio.PlayOneShotProvider = (path, _, tag, _, _) =>
        {
            if (tag == "chaos-cue" && Path.GetFileNameWithoutExtension(path) == "estim_zap") zaps.Add(path);
        };

        // Free burst respects GentleVisuals.AllowFlicker and throttles estim_zap to 140 ms on Field.Clock.
        var t1 = Bubble(100, new EffectBubbleSpec());
        BubbleOverlay.Field.Bubbles.Add(t1);
        ChaosRunHost.ElectrifiedVictim(new Point(0, 0));
        ChaosRunHost.ElectrifiedVictim(new Point(0, 0));
        Assert.Single(zaps);
        if (expectSkia) { Assert.True(ChaosSkiaFxOverlay.Active!.Fx.BoltCount > 0); Assert.Null(ChaosEStimOverlay.Active); }
        else { Assert.Equal(1, ChaosEStimOverlay.Active!.BoltCount); Assert.Equal(0, ChaosSkiaFxOverlay.Active?.Fx.BoltCount ?? 0); }

        now = now.AddMilliseconds(100);
        ChaosRunHost.ElectrifiedVictim(new Point(0, 0));
        Assert.Single(zaps);
        now = now.AddMilliseconds(40);
        ChaosRunHost.ElectrifiedVictim(new Point(0, 0));
        Assert.Equal(2, zaps.Count);

        // Aftermath residue shares the same GentleVisuals bolt routing.
        ChaosEStimOverlay.CloseActive();
        ChaosSkiaFxOverlay.CloseActive();
        BubbleOverlay.ClearChaos();
        var anchor = Bubble(0, new EffectBubbleSpec());
        var victim = Bubble(50, new EffectBubbleSpec());
        BubbleOverlay.Field.Bubbles.Add(victim);
        BubbleOverlay.AddChaosResidue(anchor);
        BubbleOverlay.TickChaosResidues();
        Assert.True(victim.Popping);
        if (expectSkia) { Assert.True(ChaosSkiaFxOverlay.Active!.Fx.BoltCount > 0); Assert.Null(ChaosEStimOverlay.Active); }
        else { Assert.Equal(1, ChaosEStimOverlay.Active!.BoltCount); Assert.Equal(0, ChaosSkiaFxOverlay.Active?.Fx.BoltCount ?? 0); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task Hold_wave_clear_and_ambient_trigger_guards_protect_hops() => WithHarness(async (state, _) =>
    {
        state.ElectrifiedRabbits = true;
        BubbleOverlay.BeginChaos(new Border(), _ => { });
        var ambient = new AmbientBubble { X = 40, Y = -10, Size = 20, AmbientTrigger = true, Spec = new EffectBubbleSpec() };
        var target = Bubble(100, new EffectBubbleSpec());
        BubbleOverlay.Field.Bubbles.AddRange(new[] { ambient, target });

        // Held field suppresses new bursts.
        BubbleOverlay.HoldChaos(true);
        ChaosRunHost.ElectrifiedVictim(new Point(0, 0));
        Assert.Equal(0, ChaosRunHost.BodyBuzzHopCount);
        BubbleOverlay.HoldChaos(false);

        // A dashboard trigger bubble conducts like any chainable bubble (WPF EStimBurstAt :461 pools Bubble.IsChainable,
        // :3141, which never excludes an ambient trigger; this head since ce8dd4561b), so both bubbles get a hop. Every
        // pending hop is dropped if the field is held before it lands: neither pops.
        ChaosRunHost.ElectrifiedVictim(new Point(0, 0));
        Assert.Equal(2, ChaosRunHost.BodyBuzzHopCount);
        BubbleOverlay.HoldChaos(true);
        for (var end = DateTime.UtcNow.AddSeconds(5); ChaosRunHost.BodyBuzzHopCount > 0 && DateTime.UtcNow < end;) await Task.Delay(15);
        Assert.False(target.Popping);
        Assert.False(ambient.Popping);
        BubbleOverlay.HoldChaos(false);

        // Wave clear (ClearChaos) cancels both free-burst and charged-pop pending hops immediately.
        var clickSrc = Bubble(0, new EffectBubbleSpec());
        BubbleOverlay.Field.Bubbles.Add(clickSrc);
        BubbleOverlay.ArmEStim(1, false);
        BubbleOverlay.Press(clickSrc, 0, 0);
        ChaosRunHost.ElectrifiedVictim(new Point(0, 0));
        // The charged click arcs to its nearest conductors (WPF Suitable :379, IsChainable again) and the free burst
        // does the same: the trigger bubble and the target, one pending hop each.
        Assert.Equal(2, BubbleOverlay.EStimHopCount);
        Assert.Equal(2, ChaosRunHost.BodyBuzzHopCount);
        BubbleOverlay.ClearChaos();
        Assert.Equal(0, BubbleOverlay.EStimHopCount);
        Assert.Equal(0, ChaosRunHost.BodyBuzzHopCount);
    });
}
