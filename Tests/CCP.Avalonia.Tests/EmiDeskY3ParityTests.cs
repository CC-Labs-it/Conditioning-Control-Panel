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

    // WPF EmiDeskWindow.Bubble.cs:40-42, 63-64, 244-258, 652-755: the chips are their own row on the bubble layer,
    // 12 DIP under the bubble, pixel font in pink on the bubble's fill with a pink edge, a 0x33 pink hover tint,
    // a bare button (no theme chrome), and they answer from the pointer and from the keyboard.
    [Fact]
    public Task QuestionChipsSitInTheirOwnRowUnderTheBubbleInTheBubbleLook() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        EnsureApp();
        using var scope = new EmiTestScope();
        var desk = new EmiDeskWindow { AlivePointer = () => null };
        try
        {
            desk.Show(); Dispatcher.UIThread.RunJobs();
            var engine = EmiLineEngine.FromJson(Lines);
            desk.ShowAsk(Ask(), engine);
            for (int i = 0; i < 3; i++) desk.AdvanceAskTimer();
            Dispatcher.UIThread.RunJobs();
            Assert.True(desk.AskLive);

            var row = desk.AskChipRow!;
            Assert.Contains(row, desk.BubbleHost.Children);
            var bubble = desk.BubbleHost.Children.OfType<Border>().Single();
            Assert.IsType<TextBlock>(bubble.Child);   // the bubble holds the words only
            Assert.False(bubble.IsHitTestVisible);
            Assert.True(desk.BubbleHost.IsHitTestVisible);
            Assert.True(row.IsVisible);
            Assert.Equal(2, row.Children.Count);

            double bubbleBottom = Canvas.GetTop(bubble) + Math.Max(bubble.DesiredSize.Height, bubble.Bounds.Height);
            Assert.InRange(Canvas.GetTop(row), Math.Round(bubbleBottom + 12) - 1, Math.Round(bubbleBottom + 12) + 1);
            Assert.InRange(Canvas.GetLeft(row), Canvas.GetLeft(bubble) - 1, Canvas.GetLeft(bubble) + 1);   // unflipped: left-aligned

            double fs = Math.Max(9, Math.Round(9 * desk.BodyWidth / 220.0));
            var labels = new List<string>();
            foreach (var chip in row.Children.Cast<Button>())
            {
                Assert.Equal(new Thickness(0, 0, 5, 0), chip.Margin);
                Assert.NotNull(chip.Cursor);
                var shell = Assert.IsType<Border>(chip.Content);
                Assert.Equal(Color.FromRgb(0x18, 0x18, 0x32), ((ISolidColorBrush)shell.Background!).Color);
                Assert.Equal(Color.FromRgb(0xFF, 0x69, 0xB4), ((ISolidColorBrush)shell.BorderBrush!).Color);
                Assert.Equal(new Thickness(1), shell.BorderThickness);
                var text = Assert.IsType<TextBlock>(shell.Child);
                Assert.Equal(fs, text.FontSize);
                Assert.Contains("Press Start 2P", text.FontFamily.ToString());
                Assert.Equal(new Thickness(7, 4, 7, 4), text.Margin);
                Assert.Equal(Color.FromRgb(0xFF, 0x69, 0xB4), ((ISolidColorBrush)text.Foreground!).Color);
                labels.Add(text.Text!);
            }
            Assert.Equal(new[] { "yes", "no" }, labels);

            // Hover tints the chip and leaving gives the fill back (WPF :717-718).
            var no = (Button)row.Children[1];
            var noShell = (Border)no.Content!;
            var centre = no.TranslatePoint(new Point(no.Bounds.Width / 2, no.Bounds.Height / 2), desk)!.Value;
            desk.MouseMove(centre);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Color.FromArgb(0x33, 0xFF, 0x69, 0xB4), ((ISolidColorBrush)noShell.Background!).Color);
            desk.MouseMove(new Point(1, 1));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Color.FromRgb(0x18, 0x18, 0x32), ((ISolidColorBrush)noShell.Background!).Color);

            // A real click on the chip answers the question and shuts the layer again.
            desk.MouseDown(centre, MouseButton.Left);
            desk.MouseUp(centre, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.False(desk.AskLive);
            Assert.False(row.IsVisible);
            Assert.False(desk.BubbleHost.IsHitTestVisible);

            // The keyboard answers too: Enter on a chip.
            desk.ShowAsk(Ask(), engine);
            for (int i = 0; i < 3; i++) desk.AdvanceAskTimer();
            var yes = (Button)desk.AskChipRow!.Children[0];
            yes.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Assert.False(desk.AskLive);

            // The row moves with the bubble when she is resized: still 12 DIP under it, at the scaled font.
            desk.ApplyBodyWidth(desk.BodyWidth * 1.6);
            desk.ShowAsk(Ask(), engine);
            for (int i = 0; i < 3; i++) desk.AdvanceAskTimer();
            Dispatcher.UIThread.RunJobs();
            bubble = desk.BubbleHost.Children.OfType<Border>().Single();
            row = desk.AskChipRow!;
            bubbleBottom = Canvas.GetTop(bubble) + Math.Max(bubble.DesiredSize.Height, bubble.Bounds.Height);
            Assert.InRange(Canvas.GetTop(row), Math.Round(bubbleBottom + 12) - 1, Math.Round(bubbleBottom + 12) + 1);
            double scaled = Math.Max(9, Math.Round(9 * desk.BodyWidth / 220.0));
            Assert.Equal(scaled, ((TextBlock)((Border)((Button)row.Children[0]).Content!).Child!).FontSize);
            desk.CancelAsk(visual: false);
        }
        finally { desk.ShutDown(); }
        return Task.CompletedTask;
    });

    // WPF EmiDeskService.cs:752-761 -> EmiDeskWindow.Bubble.cs:554-580: a hold moment during a question holds the
    // face and the question stays up; it is not an ignore. Panic still ends the question (AskKillMoments).
    [Fact]
    public Task AHoldDuringAQuestionHoldsTheFaceAndKeepsTheQuestion() => InDesk(async desk =>
    {
        var window = desk.Window!;
        for (int i = 0; window.Transiting && i < 150; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        var ignored = typeof(EmiLineEngine).GetField("_ignoredAsksThisLaunch", BindingFlags.Instance | BindingFlags.NonPublic)!;
        int before = (int)ignored.GetValue(desk.LineEngine)!;
        window.ShowAsk(Ask(), desk.LineEngine);
        for (int i = 0; i < 3; i++) window.AdvanceAskTimer();
        Assert.Equal("question?", window.BubbleText);

        desk.Fire("quietHold");
        Assert.True(window.AskLive);
        Assert.Equal("question?", window.BubbleText);
        Assert.True(window.AskChipRow!.IsVisible);
        Assert.Equal(2, window.AskChipRow.Children.Count);
        Assert.Equal("-_-", window.Face);
        Assert.True(window.HoldPending);
        Assert.Equal(before, (int)ignored.GetValue(desk.LineEngine)!);

        window.ExpireHold();
        Assert.Equal(EmiChains.RestFace, window.Face);
        Assert.True(window.AskLive);
        Assert.Equal("question?", window.BubbleText);

        desk.Fire("panicPressed");
        Assert.False(window.AskLive);
    });

    // WPF EmiDeskWindow.Bubble.cs:525-526: a line spoken over a live channel closes it as a decline.
    [Fact]
    public Task ALineSpokenOverALiveChannelClosesItAsADecline() => Glass(desk =>
    {
        var moments = new List<string>();
        var svc = EmiDeskService.Instance;
        var previous = svc.MomentFired;
        svc.MomentFired = (id, _) => moments.Add(id);
        try
        {
            LandOffAir(desk);
            desk.SpeakLine(new LineDraw("y3line", "test", "hello there", "^_^", null, 3, false, 0), EmiLineEngine.Instance);
            Assert.False(desk.GlassIsLive);
            Assert.Empty(desk.GlassHost.Children);
            Assert.Contains("effectDeclined", moments);
            Assert.Equal(".", desk.BubbleText);   // the line itself still starts on its dots
            Assert.False(desk.HoldPending);        // the decline's hold never lands on the line
        }
        finally { svc.MomentFired = previous; }
    });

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

    // WPF EmiDeskWindow.xaml.cs:1036-1076 (BuildHooks Done, PlayChain): a pat is a chain there, so it stops the idle
    // blink and sway for its run, and running out restarts them; a pat cut by another pat does not.
    [Fact]
    public Task APatPausesTheIdleBeatsAndItsEndRestartsThem() => Glass(desk =>
    {
        var clock = new StepClock();
        desk.PatClock = clock;
        desk.RestartIdleBeats();
        Assert.True(desk.IdleBeatsRunning);
        typeof(EmiDeskWindow).GetMethod("PetFromClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(desk, null);
        Assert.Equal("^_^", desk.Face);
        Assert.False(desk.IdleBeatsRunning);
        clock.Now += TimeSpan.FromMilliseconds(400);
        desk.AdvancePatFeedback();
        Assert.False(desk.IdleBeatsRunning);
        clock.Now += TimeSpan.FromSeconds(5);
        desk.AdvancePatFeedback();
        Assert.Equal(EmiChains.RestFace, desk.Face);
        Assert.True(desk.IdleBeatsRunning);
    });

    // Proof stills for lane y3 (C:/Projects/ccp-p9-proof/y3/ when C:/Projects exists): the chips under a question,
    // the pat, and the rage poke whose chain asks for the storm. WPF's OnChainFxCore has no body, so neither head
    // draws hearts or a storm; these stills show the faces, poses and chips both heads do draw.
    [Fact]
    public Task DeskStillsForTheProofFolder() => Glass(desk =>
    {
        if (!System.IO.Directory.Exists("C:/Projects")) return;
        const string dir = "C:/Projects/ccp-p9-proof/y3";
        System.IO.Directory.CreateDirectory(dir);
        void Shot(string name)
        {
            Dispatcher.UIThread.RunJobs();
            using var frame = desk.CaptureRenderedFrame();
            frame?.Save(System.IO.Path.Combine(dir, name + ".png"));
        }
        desk.ShowAsk(Ask("want a spiral on the glass?"), EmiLineEngine.FromJson(Lines));
        for (int i = 0; i < 3; i++) desk.AdvanceAskTimer();
        Shot("01-chips-under-a-question");
        var chip = (Button)desk.AskChipRow!.Children[0];
        var at = chip.TranslatePoint(new Point(chip.Bounds.Width / 2, chip.Bounds.Height / 2), desk)!.Value;
        desk.MouseMove(at);
        Shot("02-chip-hover");
        desk.MouseMove(new Point(1, 1));
        desk.CancelAsk(visual: false);

        var clock = new StepClock();
        desk.PatClock = clock;
        var pat = typeof(EmiDeskWindow).GetMethod("PetFromClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        pat.Invoke(desk, null);
        Shot("03-pat");
        // Climb the poke ladder (EmiDeskPatFeedbackTests' timings): flick, glee (petStreak, which asks for hearts),
        // annoyed, then the rage rung (the chain that asks for Fx "storm").
        void Step(int ms, bool touch) { clock.Now += TimeSpan.FromMilliseconds(ms); desk.AdvancePatFeedback(); if (touch) pat.Invoke(desk, null); }
        Step(1000, true);
        Step(1000, true);
        Step(300, false);
        Assert.Equal("(≧◡≦)", desk.Face);
        Shot("04-glee-pet-streak");
        Step(1400, true);
        Step(900, true);
        Step(600, false);
        Assert.Equal(">:(", desk.Face);
        Shot("05-rage-poke");
    });

    // Rest-of-desk read: the rain glass's own offer wears the speech bubble's look (WPF routes glassOffer through
    // ShowAsk) and, closing, takes only its own bubble off the layer, so her next line still shows.
    [Fact]
    public Task TheRainOfferWearsTheBubbleLookAndLeavesTheSpeechBubbleBehind() => Glass(desk =>
    {
        desk.SpeakLine(new LineDraw("y3say", "test", "hi", "^_^", null, 3, false, 0), EmiLineEngine.FromJson(Lines));
        var speech = desk.BubbleHost.Children.OfType<Border>().Single();
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(EmiDeskWindow).GetMethod("ShowRainOffer", flags)!.Invoke(desk, new object[] { Ask("rain on you?"), EmiLineEngine.FromJson(Lines) });
        Assert.True(desk.RainAskLive);
        var offer = desk.BubbleHost.Children.OfType<Border>().Single(b => !ReferenceEquals(b, speech));
        Assert.Equal(Color.FromRgb(0x18, 0x18, 0x32), ((ISolidColorBrush)offer.Background!).Color);
        Assert.Equal(Color.FromRgb(0xFF, 0x69, 0xB4), ((ISolidColorBrush)offer.BorderBrush!).Color);
        var panel = Assert.IsType<StackPanel>(offer.Child);
        Assert.Contains("Press Start 2P", Assert.IsType<TextBlock>(panel.Children[0]).FontFamily.ToString());
        var chip = Assert.IsType<Button>(((StackPanel)panel.Children[1]).Children[1]);
        Assert.IsType<Border>(chip.Content);
        typeof(EmiDeskWindow).GetMethod("CancelRainOffer", flags)!.Invoke(desk, null);
        Assert.False(desk.RainAskLive);
        Assert.DoesNotContain(offer, desk.BubbleHost.Children);
        Assert.Contains(speech, desk.BubbleHost.Children);
        Assert.Contains(desk.AskChipRow!, desk.BubbleHost.Children);
        Assert.False(desk.BubbleHost.IsHitTestVisible);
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
