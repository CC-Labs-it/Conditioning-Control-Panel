using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using Xunit;

namespace CCP.Avalonia.Tests;

// Runs alone: its EmiTestScope stays installed across Task.Delay awaits, so a test that ran in that gap patted and read the scope's fresh EmiState instead of its own.
[Collection(RunsAloneCollection.Name)]
public class EmiDeskAliveFidgetTests
{
    private static T Field<T>(EmiDeskWindow d, string n) =>
        (T)typeof(EmiDeskWindow).GetField(n, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(d)!;

    private static Task WithDesk(Func<EmiDeskWindow, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        using var scope = new EmiTestScope();
        var (oldSet, oldProbe, oldPick, oldRoll) = (CoreSettings.ServiceProvider, UiMotionPreference.OsProbe, EmiDeskWindow.GlassPick, EmiDeskWindow.GlassRollWrong);
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        UiMotionPreference.OsProbe = () => true; UiMotionPreference.CacheStamp = long.MinValue;
        EmiDeskWindow.GlassPick = _ => "offair"; EmiDeskWindow.GlassRollWrong = () => false;
        (CoreSettings.Current.MotionLevel, CoreSettings.Current.GentleVisuals, CoreSettings.Current.EmiDeskGlass) = (MotionLevel.Full, false, true);
        EmiState.Current.BedtimeUntil = DateTime.MinValue;
        var desk = new EmiDeskWindow { AlivePointer = () => null };
        try { desk.Show(); Dispatcher.UIThread.RunJobs(); await body(desk); }
        finally
        {
            desk.ShutDown(); EmiDeskWindow.GlassPick = oldPick; EmiDeskWindow.GlassRollWrong = oldRoll;
            UiMotionPreference.OsProbe = oldProbe; UiMotionPreference.CacheStamp = long.MinValue; CoreSettings.ServiceProvider = oldSet;
        }
    });

    [Fact]
    public Task FidgetWheelGatesKindsRetriesAndNullCursor() => WithDesk(async desk =>
    {
        var now = DateTime.UtcNow;
        var picks = new Queue<EmiFidget>();
        void Run(params EmiFidget[] q) { desk.FidgetDue = now; foreach (var f in q) picks.Enqueue(f); desk.PollGaze(); }
        desk.AliveUtcNow = () => now; desk.StretchDue = DateTime.MaxValue; desk.FidgetPickOverride = picks.Dequeue;

        // CanPerk HoldActive waits; Twitch fires on null cursor (Wayland outside window), dips _moveShift.X.
        EmiLineEngine.Instance.Draw("intakeRunning"); Run(EmiFidget.Twitch);
        Assert.False(desk.ChainLive); Assert.Single(picks); EmiLineEngine.Instance.ResetForTests();
        desk.PollGaze();
        Assert.Equal("fidgetTwitch", desk.ChainPlayer.Current?.Id); Assert.NotEqual(0, Field<TranslateTransform>(desk, "_moveShift").X);
        Assert.InRange((desk.FidgetDue - now).TotalMilliseconds, EmiAlive.FidgetMinMs, EmiAlive.FidgetMaxMs); desk.CancelChain();

        // WeightShift tilts _wobbleRotate and resets on Hide/StopGaze.
        Run(EmiFidget.WeightShift);
        var wobble = Field<RotateTransform>(desk, "_wobbleRotate");
        for (int i = 0; i < 20 && Math.Abs(wobble.Angle) < .05; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        Assert.True(Math.Abs(wobble.Angle) >= .05);
        desk.Hide(); Dispatcher.UIThread.RunJobs(); Assert.Equal(0, wobble.Angle);
        desk.Show(); Dispatcher.UIThread.RunJobs(); desk.StretchDue = DateTime.MaxValue;

        // Glance nudges gaze and eases home on expiry; Prop retries on decline and nudges (1, 1) on success.
        Run(EmiFidget.Glance); Assert.Equal("glance", desk.ChainPlayer.Current?.Id);
        desk.CancelChain(); now = now.AddMilliseconds(100); desk.PollGaze(); double nudged = Math.Abs(desk.AliveGazeX); Assert.True(nudged > 0);
        now = now.AddMilliseconds(900); desk.PollGaze(); Assert.True(Math.Abs(desk.AliveGazeX) < nudged);
        desk.PropBeatOverride = () => false; Run(EmiFidget.Prop, EmiFidget.Glance); Assert.Equal("glance", desk.ChainPlayer.Current?.Id); desk.CancelChain();
        desk.PropBeatOverride = () => true; Run(EmiFidget.Prop);
        now = now.AddMilliseconds(100); desk.PollGaze(); Assert.True(desk.AliveGazeX > 0 && desk.AliveGazeY > 0);

        // MotionLevel.Off declines Twitch and WeightShift with one-retry fallback.
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        Run(EmiFidget.Twitch, EmiFidget.Glance); Assert.Equal("glance", desk.ChainPlayer.Current?.Id); desk.CancelChain();
        Run(EmiFidget.WeightShift, EmiFidget.Twitch); Assert.False(desk.ChainLive); CoreSettings.Current.MotionLevel = MotionLevel.Full;

        // Screen beat requires 10 s rest and GlassMayFlip (HoldActive, AskLive), retrying once on decline.
        desk.NoteGlassActivity(); now = DateTime.UtcNow.AddMilliseconds(5_000); Assert.False(desk.GlassRestedFor(EmiAlive.ScreenBeatRestMs, now));
        Run(EmiFidget.Screen, EmiFidget.Glance); Assert.False(desk.GlassIsLive); Assert.Equal("glance", desk.ChainPlayer.Current?.Id); desk.CancelChain();
        now = DateTime.UtcNow.AddMilliseconds(EmiAlive.ScreenBeatRestMs + 1_000); Assert.True(desk.GlassRestedFor(EmiAlive.ScreenBeatRestMs, now));
        EmiLineEngine.Instance.Draw("intakeRunning"); Assert.False(desk.TryFlipGlassNow(now)); EmiLineEngine.Instance.ResetForTests();
        var r = new LineDraw("r", "p", "", "^_^", null, 1, false, 0);
        desk.ShowAsk(new AskDraw("a", "m", "q?", "^_^", new[] { "y", "n" }, r, r, "", null), EmiLineEngine.Instance);
        Assert.False(desk.TryFlipGlassNow(now)); desk.CancelAsk(visual: false); EmiLineEngine.Instance.ResetForTests();
        now = DateTime.UtcNow.AddMilliseconds(EmiAlive.ScreenBeatRestMs + 1_000); Run(EmiFidget.Screen);
        // The channel opens after the background media scan completes.
        for (int i = 0; i < 250 && !desk.GlassIsLive; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        Assert.True(desk.GlassIsLive);
    });

    [Fact]
    public Task PanicAndCloseStopWeightShiftStretchAndFidgetWheel() => WithDesk(async desk =>
    {
        var (now, crt) = (DateTime.UtcNow, Field<ScaleTransform>(desk, "_crtScale"));
        var wobble = Field<RotateTransform>(desk, "_wobbleRotate");
        desk.AliveUtcNow = () => now; desk.FidgetPickOverride = () => EmiFidget.WeightShift;
        desk.StretchDue = DateTime.MaxValue; desk.FidgetDue = now; desk.PollGaze();
        for (int i = 0; i < 20 && Math.Abs(wobble.Angle) < .05; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        desk.StretchDue = now; desk.PollGaze();
        for (int i = 0; i < 20 && crt.ScaleX <= 1.005; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        Assert.True(Math.Abs(wobble.Angle) >= .05 && crt.ScaleX > 1.005);

        desk.StopChainForPanic();
        await Task.Delay(60); Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, wobble.Angle); Assert.Equal(1.0, crt.ScaleX);
        Assert.Equal(DateTime.MaxValue, desk.FidgetDue); Assert.Equal(DateTime.MaxValue, desk.StretchDue);
        now = now.AddHours(2); desk.PollGaze(); Assert.False(desk.ChainLive);

        // Close: a weight shift in flight is cancelled by ShutDown.
        desk.FidgetDue = now; desk.PollGaze();
        for (int i = 0; i < 20 && Math.Abs(wobble.Angle) < .05; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        desk.ShutDown(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, wobble.Angle); Assert.Equal(DateTime.MaxValue, desk.FidgetDue);
    });

    [Fact]
    public Task RareStretchPlaysChainScalesOnlyInFullMotionAndReschedulesTimers() => WithDesk(async desk =>
    {
        var (now, crt) = (DateTime.UtcNow, Field<ScaleTransform>(desk, "_crtScale"));
        desk.AliveUtcNow = () => now; CoreSettings.Current.MotionLevel = MotionLevel.Off;
        desk.FidgetDue = desk.StretchDue = now; desk.PollGaze();
        Assert.Equal("stretch", desk.ChainPlayer.Current?.Id); Assert.Equal(EmiAlive.StretchFace, desk.Face);
        Assert.InRange((desk.StretchDue - now).TotalMilliseconds, EmiAlive.StretchMinMs, EmiAlive.StretchMaxMs);
        Assert.InRange((desk.FidgetDue - now).TotalMilliseconds, EmiAlive.FidgetMinMs, EmiAlive.FidgetMaxMs);
        await Task.Delay(40); Dispatcher.UIThread.RunJobs(); Assert.Equal(1.0, crt.ScaleX); Assert.Equal(1.0, crt.ScaleY); desk.CancelChain();
        CoreSettings.Current.MotionLevel = MotionLevel.Full; now = now.AddMilliseconds(1000); desk.StretchDue = now; desk.PollGaze();
        Assert.Equal("stretch", desk.ChainPlayer.Current?.Id);
        for (int i = 0; i < 20 && crt.ScaleX <= 1.005; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        Assert.True(crt.ScaleX > 1.005 && crt.ScaleY > 1.005);
    });
}
