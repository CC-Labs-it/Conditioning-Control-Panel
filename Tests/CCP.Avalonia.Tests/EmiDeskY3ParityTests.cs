using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using Newtonsoft.Json;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane y3 (9 Dec): EMI's desk against WPF 7.4.5 - the question chips, a hold during a question, a line
/// over a live channel, the wrong channel on the untouched expiry, and the rest face when the glass closes.</summary>
public sealed class EmiDeskY3ParityTests
{
    private const string Lines = """{"version":1,"moments":{"desktopFirstBoot":{"priority":3,"pools":["boot"]},"quietHold":{"hold":true,"holdMs":1400,"pools":["quiet"]},"panicPressed":{"hold":true,"holdMs":6000,"pools":["quiet"]}},"pools":{"boot":[{"id":"boot","t":"desktop hello","spice":0}],"quiet":[{"id":"quiet","t":"","spice":0}]}}""";

    private static void EnsureApp()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static AskDraw Ask(string question = "question?") =>
        new("y3", "test", question, "^_^", new[] { "yes", "no" },
            new LineDraw("reply", "test", "ok", "^_^", null, 3, false, 0),
            new LineDraw("reply", "test", "ok", "^_^", null, 3, false, 0), "none", null);

    // WPF EmiDeskWindow.Glass.cs:411-412, 466-490: the untouched 10 s expiry is a channel exit like any other, so
    // the once-a-session wrong channel can ride it, behind the effectDeclined hold.
    [Fact]
    public Task TheUntouchedExpiryCanCarryTheWrongChannel() => Glass(desk =>
    {
        EmiDeskWindow.GlassRollWrong = () => true;
        var flip = LandOffAir(desk);
        desk.AdvanceGlass(flip.AddMilliseconds(10_220));
        Assert.True(EmiLineEngine.Instance.HoldActive);   // effectDeclined armed first
        Assert.True(desk.GlassIsLive);
        Assert.Equal("wrong", desk.GlassChannel);
    });

    // WPF EmiDeskWindow.Glass.cs:466-471: a live, non-silent close puts her rest face back; a silent one (panic,
    // tear-down) leaves the face to whoever closed it.
    [Fact]
    public Task ClosingTheGlassPutsHerRestFaceBack() => Glass(desk =>
    {
        LandOffAir(desk);
        desk.DrawFace("^_~");
        desk.NoteGlassActivity();
        Assert.False(desk.GlassIsLive);
        Assert.Equal(EmiChains.RestFace, desk.Face);

        LandOffAir(desk);
        desk.DrawFace("^_~");
        desk.CloseGlassForPanic();
        Assert.False(desk.GlassIsLive);
        Assert.Equal("^_~", desk.Face);
    });

    private sealed class StepClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static DateTime LandOffAir(EmiDeskWindow desk)
    {
        var flip = DateTime.UtcNow.AddSeconds(61);
        desk.PollGlass(flip);
        desk.AdvanceGlass(flip.AddMilliseconds(220));
        Assert.True(desk.GlassHasLanded);
        Assert.Equal("offair", desk.GlassChannel);
        return flip;
    }

    private static Task Glass(Action<EmiDeskWindow> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        AmbientBeatLoopsTests.Setup();
        var old = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var bedtime = EmiState.Current.BedtimeUntil;
        var oldRoll = EmiDeskWindow.GlassRollWrong;
        EmiDeskWindow.GlassRollWrong = () => false;
        EmiLineEngine.Instance.ResetForTests();
        var desk = new EmiDeskWindow { GlassChannelOverride = "offair", AlivePointer = () => null };
        try
        {
            EmiState.Current.BedtimeUntil = DateTime.MinValue;
            CoreSettings.Current.EmiDeskGlass = true;
            CoreSettings.Current.MotionLevel = MotionLevel.Full;
            CoreSettings.Current.GentleVisuals = false;
            desk.Show(); Dispatcher.UIThread.RunJobs();
            body(desk);
        }
        finally
        {
            desk.ShutDown(); EmiDeskWindow.GlassRollWrong = oldRoll; EmiLineEngine.Instance.ResetForTests();
            EmiState.Current.BedtimeUntil = bedtime; CoreSettings.ServiceProvider = old;
        }
        return Task.CompletedTask;
    });

    private static async Task DrainEmiSave()
    {
        var timerField = typeof(EmiState).GetField("_saveTimer", BindingFlags.Static | BindingFlags.NonPublic)!;
        var timer = (Timer?)timerField.GetValue(null);
        timerField.SetValue(null, null);
        if (timer != null) await timer.DisposeAsync();
        Dispatcher.UIThread.RunJobs();
    }

    // The EmiDeskSettingsSpeechTests desk: the shared service summoned on a private line file.
    private static Task InDesk(Func<EmiDeskService, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureApp();
        await DrainEmiSave();
        var state = EmiState.Current;
        var stateJson = JsonConvert.SerializeObject(state);
        var previous = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        var desk = EmiDeskService.Instance;
        var previousEngine = desk.LineEngine;
        CoreSettings.ServiceProvider = () => settings;
        desk.LineEngine = EmiLineEngine.FromJson(Lines);
        try
        {
            CoreSettings.Current.EmiDeskEnabled = true;
            CoreSettings.Current.EmiDeskMuteAvatar = false;
            await desk.Summon();
            await body(desk);
        }
        finally
        {
            desk.PanicSilence();
            desk.Window?.ShutDown();
            Dispatcher.UIThread.RunJobs();
            desk.LineEngine = previousEngine;
            await DrainEmiSave();
            JsonConvert.PopulateObject(stateJson, state, new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace });
            EmiState.SaveNow();
            settings.SaveImmediate();
            CoreSettings.ServiceProvider = previous;
        }
    });
}
