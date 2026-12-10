using System;
using System.Linq;
using System.IO;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using Xunit;
namespace CCP.Avalonia.Tests;
// Runs alone: InDesk holds an EmiState snapshot across awaits and writes it back into the shared state at the end, which rewrote another test's pat count.
[Collection(RunsAloneCollection.Name)]
public sealed class EmiDeskSettingsSpeechTests
{
    private const string Lines = """{"version":1,"moments":{"firstContact":{"priority":3,"pools":["greeting"],"limit":{"per":"ever","max":1}},"desktopFirstBoot":{"priority":3,"pools":["boot"]},"resized":{"priority":3,"pools":["spicy"]},"panicPressed":{"hold":true,"holdMs":6000,"pools":["quiet"]},"dismissed":{"hold":true,"holdMs":6000,"pools":["sulk"]},"wordless":{"priority":3,"pools":["face"]}},"pools":{"greeting":[{"id":"hello","t":"hello","spice":0}],"boot":[{"id":"boot","t":"desktop hello","spice":0}],"spicy":[{"id":"spicy","t":"high spice","spice":2,"face":"^_~"}],"quiet":[{"id":"quiet","t":"","spice":0}],"sulk":[{"id":"sulk","t":"","spice":0,"face":"T_T"}],"face":[{"id":"face","t":"","spice":0,"face":"o_o"}]}}""";
    private static async Task DrainEmiSave()
    {
        var timerField = typeof(EmiState).GetField("_saveTimer", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var timer = (Timer?)timerField.GetValue(null);
        timerField.SetValue(null, null);
        if (timer != null) await timer.DisposeAsync();
        Dispatcher.UIThread.RunJobs();
    }
    private static Task InDesk(Func<EmiDeskService, Task> body, bool isolated = false) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        await DrainEmiSave();
        var state = EmiState.Current;
        var stateJson = JsonConvert.SerializeObject(state);
        var previous = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        var desk = isolated ? new EmiDeskService() : EmiDeskService.Instance;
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
    [Fact]
    public Task FypOpen_DrawsRealAskAndPinsOnlyOnYes() => InDesk(async desk =>
    {
        var oldPremium = CoreEntitlement.HasPremiumProvider;
        var state = EmiState.Current;
        var pins = state.Pins.ToList();
        var bedtime = state.BedtimeUntil;
        try
        {
            state.Pins.Clear();
            state.BedtimeUntil = DateTime.MinValue;
            CoreEntitlement.HasPremiumProvider = () => true;
            CoreSettings.Current.EmiDeskOffers = true;
            CoreSettings.Current.EmiDeskSpice = 2;
            var lines = JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Resources", "emi", "desk-lines.json")));
            var moment = (JObject)lines["moments"]!["fypOpened"]!;
            moment["priority"] = 3; moment["scripted"] = true; moment["askOdds"] = 1;
            moment.Remove("limit");
            desk.LineEngine = EmiLineEngine.FromJson(lines.ToString());
            var window = desk.Window!;
            for (int i = 0; window.Transiting && i < 150; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
            Assert.False(window.Transiting);
            desk.Fire("fypOpened");
            Assert.True(window.AskLive);
            Assert.Equal(".", window.BubbleText);
            window.AdvanceAskTimer(); window.AdvanceAskTimer(); window.AdvanceAskTimer();
            Assert.Equal("put the feed up top?", window.BubbleText);
            var chips = window.AskChipRow!;
            Assert.Contains(chips, window.BubbleHost.Children);   // WPF Bubble.cs:252: its own row on the bubble layer
            Assert.Equal(2, chips.Children.Count);
            Assert.Empty(state.Pins);
            Assert.IsType<Button>(chips.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(window.AskLive);
            Assert.Empty(state.Pins);
            desk.LineEngine = EmiLineEngine.FromJson(lines.ToString());
            desk.Fire("fypOpened");
            Assert.True(window.AskLive);
            window.AdvanceAskTimer(); window.AdvanceAskTimer(); window.AdvanceAskTimer();
            Assert.IsType<Button>(chips.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(window.AskLive);
            Assert.Equal("fyp", state.Pins[0]);
            Assert.False(EmiLineEngine.EffectFeasibleProbe!("pinTop:fyp"));
            state.Pins.Clear();
            desk.LineEngine = EmiLineEngine.FromJson(lines.ToString());
            desk.Fire("fypOpened");
            Assert.True(window.AskLive);
            desk.PanicSilence();
            Assert.False(window.AskLive);
            Assert.Empty(state.Pins);
        }
        finally
        {
            state.Pins.Clear(); state.Pins.AddRange(pins); state.BedtimeUntil = bedtime;
            CoreEntitlement.HasPremiumProvider = oldPremium;
        }
    });

    private sealed class AskBarkClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public Task StartingAskHoldsTheAvatarBarkGap() => InDesk(desk =>
    {
        var oldBark = ConditioningControlPanel.Avalonia.Platform.BarkHead.Engine;
        var settings = CoreSettings.Current;
        var oldSettings = (settings.AvatarEnabled, settings.MasterVolume, settings.BarkChatSuppressionMs);
        var clock = new AskBarkClock();
        var rule = new ConditioningControlPanel.Services.Bark.BarkRule
        {
            Id = "ask-gap-test", Trigger = "AskGapTest",
            VariantPool = new() { new ConditioningControlPanel.Services.Bark.BarkVariant("hello") }
        };
        var bark = new ConditioningControlPanel.Services.Bark.BarkEngine(
            () => new ConditioningControlPanel.Services.Bark.BarkRuleSet(new[] { rule }))
            { Clock = clock, Speak = _ => { } };
        try
        {
            (settings.AvatarEnabled, settings.MasterVolume, settings.BarkChatSuppressionMs) = (true, 50, 0);
            bark.Start();
            ConditioningControlPanel.Avalonia.Platform.BarkHead.Engine = bark;
            Assert.True(bark.Raise("AskGapTest"));
            clock.Now = clock.Now.AddMinutes(2);
            var reply = new LineDraw("reply", "", "yes", "^_^", null, 1, false, 0);
            var ask = new AskDraw("gap", "test", "hello?", "^_^", new[] { "yes", "no" }, reply, reply, "", null);
            desk.Window!.ShowAsk(ask, EmiLineEngine.FromJson(Lines));
            Assert.Equal(".", desk.Window.BubbleText);
            Assert.False(bark.Raise("AskGapTest"));
            clock.Now = clock.Now.AddMilliseconds(60000);
            Assert.True(bark.Raise("AskGapTest"));
            desk.Window.CancelAsk();
        }
        finally
        {
            ConditioningControlPanel.Avalonia.Platform.BarkHead.Engine = oldBark;
            settings.BarkVariantRotation.Remove(rule.Id);
            (settings.AvatarEnabled, settings.MasterVolume, settings.BarkChatSuppressionMs) = oldSettings;
        }
        return Task.CompletedTask;
    });

    private sealed class AskVoice : IEmiVox
    {
        public int Ticks, Stops, Disposals;
        public string? Line, Mood;
        public bool Speaking;
        public bool Tick() { Ticks++; return true; }
        public bool Speak(string? text, string? mood) { Line = text; Mood = mood; Speaking = true; return true; }
        public void Stop() { Stops++; Speaking = false; }
        public void Dispose() => Disposals++;
    }

    [Fact]
    public Task AskCadenceTicksLandsAndCancels() => InDesk(desk =>
    {
        var window = desk.Window!;
        window.CancelChain();
        window._vox?.Dispose();
        var voice = new AskVoice();
        window._vox = voice;
        var reply = new LineDraw("reply", "", "yes", "^_^", null, 1, false, 0);
        var ask = new AskDraw("cadence", "test", "hello?", ">_<", new[] { "yes", "no" }, reply, reply, "", null);
        var engine = EmiLineEngine.FromJson(Lines);
        window.ShowAsk(ask, engine);
        var chips = window.AskChipRow!;
        Assert.Contains(chips, window.BubbleHost.Children);   // WPF Bubble.cs:252: its own row on the bubble layer
        Assert.True(window.AskLive);
        Assert.Equal(".", window.BubbleText);
        Assert.Equal(TimeSpan.FromMilliseconds(420), window.AskPendingHold);
        Assert.Equal(1, voice.Ticks);
        Assert.Null(voice.Line);
        Assert.False(chips.IsVisible);
        window.CancelChain(); // A chain clear must not erase an active question.
        Assert.Equal(".", window.BubbleText);
        window.AdvanceAsk();
        Assert.Equal("..", window.BubbleText);
        Assert.Equal(TimeSpan.FromMilliseconds(420), window.AskPendingHold);
        Assert.Equal(2, voice.Ticks);
        window.AdvanceAsk();
        Assert.Equal("...", window.BubbleText);
        Assert.Equal(TimeSpan.FromMilliseconds(520), window.AskPendingHold);
        Assert.Equal(3, voice.Ticks);
        Assert.Null(voice.Line);
        window.AdvanceAsk();
        Assert.Null(window.AskPendingHold);
        Assert.Equal("hello?", window.BubbleText);
        Assert.Equal("hello?", voice.Line);
        Assert.Equal(EmiChains.FrameForFace(">_<"), voice.Mood);
        Assert.True(chips.IsVisible);
        Assert.Equal(2, chips.Children.Count);
        int stops = voice.Stops;
        window.CancelAsk();
        Assert.Null(window.BubbleText);
        Assert.True(voice.Stops > stops);
        window.ShowAsk(ask, engine);
        window.AdvanceAsk();
        var ticks = voice.Ticks;
        window.CancelAsk();
        window.AdvanceAsk();
        Assert.Null(window.AskPendingHold);
        Assert.Null(window.BubbleText);
        Assert.Equal(ticks, voice.Ticks);
        window.ShowAsk(ask, engine);
        window.ShutDown();
        window.AdvanceAsk();
        Assert.Null(window.AskPendingHold);
        Assert.False(window.AskLive);
        Assert.Equal(1, voice.Disposals);

        var closed = new EmiDeskWindow();
        var closeVoice = new AskVoice();
        closed._vox = closeVoice;
        closed.Show();
        var closeEngine = EmiLineEngine.FromJson(Lines);
        closeEngine.NoteAskIgnored();
        closeEngine.NoteAskIgnored();
        closed.ShowAsk(ask, closeEngine);
        Assert.NotNull(closed.AskPendingHold);
        Assert.False(closeEngine.AsksExhausted);
        closed.Close();
        closed.AdvanceAsk();
        Assert.Null(closed.AskPendingHold);
        Assert.False(closed.AskLive);
        Assert.True(closeEngine.AsksExhausted);
        Assert.Equal(1, closeVoice.Disposals);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PresentationCancelsQuestionAndVoice(bool landed) => InDesk(desk =>
    {
        var window = desk.Window!;
        window.CancelChain();
        window._vox?.Dispose();
        var voice = new AskVoice();
        window._vox = voice;
        var reply = new LineDraw("reply", "", "yes", "^_^", null, 1, false, 0);
        var ask = new AskDraw("presentation", "test", "hello?", ">_<", new[] { "yes", "no" }, reply, reply, "", null);
        var engine = EmiLineEngine.FromJson(Lines);
        engine.NoteAskIgnored();
        engine.NoteAskIgnored();
        window.ShowAsk(ask, engine);
        if (landed) for (int i = 0; i < 3; i++) window.AdvanceAsk();
        Assert.True(window.AskLive);
        Assert.Equal(landed ? "hello?" : ".", window.BubbleText);
        Assert.Equal(landed, voice.Speaking);
        if (!landed) Assert.NotNull(window.AskPendingHold);
        var ticks = voice.Ticks;
        var stops = voice.Stops;
        window.BeginPresentation(() => { });
        Assert.True(window.PresentationActive);
        Assert.False(window.AskLive);
        Assert.Null(window.AskPendingHold);
        Assert.Null(window.BubbleText);
        Assert.True(voice.Stops > stops);
        Assert.False(voice.Speaking);
        Assert.True(engine.AsksExhausted);
        window.AdvanceAsk();
        Assert.Equal(ticks, voice.Ticks);
        Assert.Null(window.BubbleText);
        window.EndPresentation();
        window.ShowAsk(ask, EmiLineEngine.FromJson(Lines));
        Assert.True(window.AskLive);
        Assert.Equal(".", window.BubbleText);
        window.CancelAsk();
        return Task.CompletedTask;
    });

    [Fact]
    public Task NoChipRunsItsOwnEffect() => InDesk(async desk =>
    {
        var window = desk.Window!;
        for (int i = 0; window.Transiting && i < 150; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        var reply = new LineDraw("reply", "test", "ok", "^_^", null, 3, false, 0);
        var ask = new AskDraw("test", "test", "question", "^_^", new[] { "yes", "no" }, reply, reply, "none", "bedtime");
        EmiState.Current.BedtimeUntil = DateTime.MinValue;
        window.ShowAsk(ask, desk.LineEngine);
        window.AdvanceAskTimer(); window.AdvanceAskTimer(); window.AdvanceAskTimer();
        window.AnswerAsk(1);
        Assert.True(EmiLineEngine.BedtimeSet);
    });

    [Fact]
    public Task AskCadenceAndEscapeReactionCleanUp() => InDesk(async desk =>
    {
        var window = desk.Window!;
        for (int i = 0; window.Transiting && i < 150; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        var reply = new LineDraw("reply", "test", "ok", "^_^", null, 3, false, 0);
        var ask = new AskDraw("test", "test", "question", "^_~", new[] { "yes", "no" }, reply, reply, "none", null);
        window.ShowAsk(ask, desk.LineEngine);
        var chips = window.AskChipRow!;
        Assert.Contains(chips, window.BubbleHost.Children);   // WPF Bubble.cs:252: its own row on the bubble layer
        Assert.Equal(".", window.BubbleText); Assert.Equal(420, window.AskDelayMs); Assert.Empty(chips.Children);
        for (int i = 0; window.BubbleText == "." && i < 100; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        Assert.Equal("..", window.BubbleText); Assert.Equal(420, window.AskDelayMs); Assert.Empty(chips.Children);
        window.AdvanceAskTimer();
        Assert.Equal("...", window.BubbleText); Assert.Equal(520, window.AskDelayMs); Assert.Empty(chips.Children);
        window.AdvanceAskTimer();
        Assert.Equal("question", window.BubbleText); Assert.Equal("^_~", window.Face);
        Assert.Equal(2, chips.Children.Count); Assert.Equal(0, window.AskDelayMs);
        window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Assert.False(window.AskLive); Assert.Empty(chips.Children); Assert.Null(window.BubbleText);
        Assert.Equal("-_-", window.Face); Assert.Equal(1400, window.AskDelayMs);
        window.AdvanceAskTimer();
        Assert.Equal("...", window.BubbleText); Assert.Equal(700, window.AskDelayMs);
        window.AdvanceAskTimer();
        Assert.Null(window.BubbleText); Assert.Equal(EmiChains.RestFace, window.Face); Assert.Equal(0, window.AskDelayMs);
        window.ShowAsk(ask, desk.LineEngine);
        window.BeginPresentation(() => { });
        Assert.False(window.AskLive); Assert.Equal(0, window.AskDelayMs); Assert.Null(window.BubbleText);
        window.AdvanceAskTimer(); Assert.Null(window.BubbleText);
    });

    [Fact]
    public Task AskKeepsQuestionAndChipsDuringChains() => InDesk(async desk =>
    {
        var window = desk.Window!;
        for (int i = 0; window.Transiting && i < 150; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        var reply = new LineDraw("reply", "test", "ok", "^_^", null, 3, false, 0);
        var ask = new AskDraw("test", "test", "question", "^_^", new[] { "yes", "no" }, reply, reply, "none", null);
        window.ShowAsk(ask, desk.LineEngine);
        window.AdvanceAskTimer(); window.AdvanceAskTimer(); window.AdvanceAskTimer();
        var chips = window.AskChipRow!;
        Assert.Contains(chips, window.BubbleHost.Children);   // WPF Bubble.cs:252: its own row on the bubble layer
        Assert.Equal("question", window.BubbleText);
        window.PlayChain("dizzy");
        Assert.True(window.AskLive); Assert.Equal("question", window.BubbleText);
        Assert.True(chips.IsVisible); Assert.Equal(2, chips.Children.Count);
        window.Say("other line");
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal("question", window.BubbleText);
            window.AdvanceSpeech();
        }
        window.CancelChain();
        Assert.Equal("question", window.BubbleText);
        Assert.IsType<Button>(chips.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(window.AskLive); Assert.Equal(".", window.BubbleText);
    });

    // WPF EmiDeskWindow.Bubble.cs:518-523,796,857-864: a line drawn while a question waits parks (one slot,
    // newest wins) and is said 900 ms after the answer; panic drops it; AskKillMoments (:77-81) end the question.
    [Fact]
    public Task ALineBehindAnOpenQuestionParksAndSpeaksAfterTheAnswer() => InDesk(async desk =>
    {
        var window = desk.Window!;
        for (int i = 0; window.Transiting && i < 150; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        var reply = new LineDraw("reply", "test", "ok", "^_^", null, 3, false, 0);
        var ask = new AskDraw("test", "test", "question", "^_~", new[] { "yes", "no" }, reply, reply, "none", null);
        window.ShowAsk(ask, desk.LineEngine);
        window.AdvanceAskTimer(); window.AdvanceAskTimer(); window.AdvanceAskTimer();
        desk.Fire("desktopFirstBoot");
        Assert.Equal("boot", window.ParkedLine?.Id);
        Assert.Equal("question", window.BubbleText);
        desk.Fire("wordless");
        Assert.Equal("face", window.ParkedLine?.Id);   // newest wins
        window.AnswerAsk(0);
        Assert.Null(window.ParkedLine);
        Assert.True(window.ParkReleasePending);
        window.AdvanceParkRelease();
        Assert.False(window.ParkReleasePending);
        Assert.Equal("o_o", window.Face);

        window.ShowAsk(ask, desk.LineEngine);
        window.AdvanceAskTimer(); window.AdvanceAskTimer(); window.AdvanceAskTimer();
        desk.Fire("desktopFirstBoot");
        Assert.NotNull(window.ParkedLine);
        desk.Fire("videoRunning");   // a kill moment ends the question
        Assert.False(window.AskLive);
        window.ShowAsk(ask, desk.LineEngine);
        window.AdvanceAskTimer(); window.AdvanceAskTimer(); window.AdvanceAskTimer();
        desk.PanicSilence();
        Assert.Null(window.ParkedLine);
        Assert.False(window.ParkReleasePending);
    });

    [Fact]
    public Task DismissStopsIgnoredReaction() => InDesk(async desk =>
    {
        var window = desk.Window!;
        for (int i = 0; window.Transiting && i < 150; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        var reply = new LineDraw("reply", "test", "ok", "^_^", null, 3, false, 0);
        window.ShowAsk(new AskDraw("test", "test", "question", "^_^", new[] { "yes", "no" }, reply, reply, "none", null), desk.LineEngine);
        window.CancelAsk();
        Assert.Equal(1400, window.AskDelayMs);
        window.CancelAsk(visual: false);
        Assert.Equal(0, window.AskDelayMs);
        window.ShowAsk(new AskDraw("test", "test", "question", "^_^", new[] { "yes", "no" }, reply, reply, "none", null), desk.LineEngine);
        window.CancelAsk();
        window.RunDismiss();
        Assert.Equal(0, window.AskDelayMs);
        window.AdvanceAskTimer(); Assert.Null(window.BubbleText);
    });

    [Fact]
    public async Task DeskHelperRestoresEmiStateAndItsPendingSave()
    {
        string before = "";
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            before = JsonConvert.SerializeObject(EmiState.Current);
            return Task.CompletedTask;
        });
        await InDesk(desk =>
        {
            Assert.NotEqual(before, JsonConvert.SerializeObject(EmiState.Current));
            EmiState.SaveSoon(); // keep a fresh debounce armed at helper teardown
            return Task.CompletedTask;
        });
        int count = 0;
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            Assert.True(JToken.DeepEquals(JToken.Parse(before), JToken.Parse(JsonConvert.SerializeObject(EmiState.Current))));
            count = EmiState.Current.SummonCount;
            EmiState.Current.SummonCount = count + 100; // the next test changes memory without requesting a save
            return Task.CompletedTask;
        });
        try
        {
            await Task.Delay(800); // an undrained debounce would write the next test's value
            await AvaloniaTestDispatcher.RunAsync(() =>
            {
                Assert.True(JToken.DeepEquals(JToken.Parse(before), JToken.Parse(System.IO.File.ReadAllText(EmiState.FilePath))));
                return Task.CompletedTask;
            });
        }
        finally
        {
            await AvaloniaTestDispatcher.RunAsync(() => { EmiState.Current.SummonCount = count; return Task.CompletedTask; });
        }
    }
    [Theory]
    [InlineData("hotkey", "hotkey 3 False")]
    [InlineData("tour", "rail 3 True")]
    [InlineData("rail", "rail 3 False")]
    public Task SummonGreetingCarriesRouteAndElapsedMinutes(string why, string expected) => InDesk(async desk =>
    {
        desk.Window!.ShutDown();
        var oldClock = desk.UtcNow;
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        desk.UtcNow = () => now;
        desk.LineEngine = EmiLineEngine.FromJson("""{"version":1,"moments":{"firstContact":{"priority":3,"pools":["g"]}},"pools":{"g":[{"id":"g","t":"{via} {minutes} {touring}","spice":0}]}}""");
        try
        {
            await desk.Summon(why);
            now = now.AddMinutes(3);
            desk.GreetingDue();
            for (int i = 0; i < 3; i++) desk.Window!.AdvanceSpeech();
            Assert.Equal(expected, desk.Window!.BubbleText);
        }
        finally { desk.UtcNow = oldClock; }
    });

    [Fact]
    public Task RegisteredHotkeySummonsWithHotkeyContext() => InDesk(async desk =>
    {
        desk.Window!.ShutDown();
        var shared = EmiDeskService.Instance;
        bool sharedArmed = shared.HotkeyArmed;
        Assert.NotSame(shared, desk);
        var oldRegister = desk.RegisterChord;
        var oldWindows = desk.IsWindows;
        var oldPortalRoute = desk.UsesPortal;
        desk.IsWindows = () => false;
        desk.UsesPortal = () => false;
        Action? press = null;
        desk.RegisterChord = (_, _, callback) => { press = callback; return true; };
        desk.LineEngine = EmiLineEngine.FromJson("""{"version":1,"moments":{"firstContact":{"priority":3,"pools":["g"]}},"pools":{"g":[{"id":"g","t":"{via}","spice":0}]}}""");
        try
        {
            desk.ApplyHotkey();
            Assert.True(desk.HotkeyArmed);
            Assert.Equal(sharedArmed, shared.HotkeyArmed);
            Assert.NotNull(press);
            press!();
            Dispatcher.UIThread.RunJobs();
            await Task.Yield();
            desk.GreetingDue();
            for (int i = 0; i < 3; i++) desk.Window!.AdvanceSpeech();
            Assert.Equal("hotkey", desk.Window!.BubbleText);
        }
        finally
        {
            desk.RegisterChord = oldRegister;
            desk.IsWindows = oldWindows;
            desk.UsesPortal = oldPortalRoute;
        }
    }, isolated: true);

    [Fact]
    public Task SpicePickerChangesWhichLinesReachTheWidget() => InDesk(desk =>
    {
        var section = new EmiDeskSettingsSection();
        var picker = section.FindControl<ComboBox>("CmbSpice")!;
        picker.SelectedIndex = 0;
        desk.Fire("resized");
        Assert.Null(desk.Window!.BubbleText);
        picker.SelectedIndex = 2;
        Assert.Equal(2, CoreSettings.Current.EmiDeskSpice);
        desk.Fire("resized");
        Assert.Equal(".", desk.Window.BubbleText);
        for (int i = 0; i < 3; i++) desk.Window.AdvanceSpeech();
        Assert.Equal("high spice", desk.Window.BubbleText); Assert.Equal("^_~", desk.Window.Face);
        return Task.CompletedTask;
    });
    [Fact]
    public Task SayTypesThenLandsAndCompletesAfterRest() => InDesk(desk =>
    {
        bool done = false;
        var window = desk.Window!;
        window.Say("test line", "^_~", () => done = true);
        Assert.False(done);
        var player = window.ChainPlayer; // Say runs WPF's MakeSay chain on the shared chain player
        Assert.Equal(TimeSpan.FromMilliseconds(420), player.PendingHold); Assert.Equal(".", window.BubbleText); Assert.Equal("0_0", window.Face);
        window.AdvanceSpeech();
        Assert.Equal("..", window.BubbleText);
        window.AdvanceSpeech();
        Assert.Equal("...", window.BubbleText); Assert.Equal(TimeSpan.FromMilliseconds(520), player.PendingHold);
        window.AdvanceSpeech();
        Assert.Equal("test line", window.BubbleText); Assert.Equal(TimeSpan.FromMilliseconds(EmiChains.SayHoldMs("test line")), player.PendingHold); Assert.Equal("^_~", window.Face); Assert.False(done);
        window.AdvanceSpeech();
        Assert.Null(window.BubbleText); Assert.Equal("0_0", window.Face);
        window.AdvanceSpeech();
        Assert.True(done);
        return Task.CompletedTask;
    });
    [Fact]
    public Task GreetingIsReachableOnSummonAndPanicCutsIt() => InDesk(desk =>
    {
        desk.GreetingDue();
        Assert.Equal(".", desk.Window!.BubbleText); Assert.True(desk.LineEngine.EverSpent("firstContact"));
        desk.GreetNow();
        for (int i = 0; i < 3; i++) desk.Window.AdvanceSpeech();
        Assert.Equal("desktop hello", desk.Window.BubbleText);
        PanicSurfaces.All.Single(x => x.Id == "emi-desk-feedback").Stop(null);
        Assert.True(desk.Window.HoldPending); Assert.Null(desk.Window.BubbleText);
        desk.Window.AdvanceSpeech();
        desk.Fire("resized");
        Assert.Null(desk.Window.BubbleText);
        return Task.CompletedTask;
    });
    [Fact]
    public Task HoldShowsQuietFaceThenRevertsToRest() => InDesk(desk =>
    {
        var window = desk.Window!;
        desk.Fire("panicPressed");
        Assert.Equal("-_-", window.Face);
        Assert.Null(window.BubbleText);
        window.ExpireHold();
        Assert.Equal("0_0", window.Face);
        return Task.CompletedTask;
    });
    [Fact]
    public Task CancelNeverCallsSpeechContinuation() => InDesk(desk =>
    {
        bool done = false;
        desk.Window!.Say("test", done: () => done = true);
        desk.Window.CancelChain();
        for (int i = 0; i < 6; i++) desk.Window.AdvanceSpeech();
        Assert.False(done);
        Assert.Null(desk.Window.BubbleText);
        return Task.CompletedTask;
    });
    [Fact]
    public Task WordlessRowDrawsItsFaceWithoutAHold() => InDesk(desk =>
    {
        desk.Fire("wordless");
        Assert.Equal("o_o", desk.Window!.Face);
        Assert.Null(desk.Window.BubbleText);
        Assert.False(desk.Window.HoldPending);
        return Task.CompletedTask;
    });
    [Fact]
    public Task HoldPlaysOnDismissedAndDismissCancelsIt() => InDesk(desk =>
    {
        // WPF EmiDeskService.cs:765: a hold plays even on a locked-silent moment.
        var window = desk.Window!;
        desk.Fire("dismissed");
        Assert.Equal("T_T", window.Face);
        Assert.True(window.HoldPending);
        window.RunDismiss();
        Assert.False(window.HoldPending);
        return Task.CompletedTask;
    });
    [Fact]
    public Task PanicWhileAwaySilencesTheNextSummon() => InDesk(async desk =>
    {
        desk.Window!.ShutDown();
        Assert.False(desk.IsOut);
        desk.PanicSilence();
        await desk.Summon();
        desk.GreetingDue();
        desk.Fire("resized");
        Assert.Null(desk.Window!.BubbleText);
    });
    [Fact]
    public void ShippedCatalogueLoadsOutsideTheSourceTree()
    {
        var output = AppContext.BaseDirectory;
        var temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString());
        var target = System.IO.Path.Combine(temp, "Resources", "emi", "desk-lines.json");
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            System.IO.File.Copy(System.IO.Path.Combine(output, "Resources", "emi", "desk-lines.json"), target);
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", temp);
            Assert.Equal(temp, AppContext.BaseDirectory);
            var engine = (EmiLineEngine)Activator.CreateInstance(typeof(EmiLineEngine), nonPublic: true)!;
            Assert.True(engine.Ready);
            Assert.Contains("firstContact", engine.MomentIds);
            Assert.True(engine.IsHoldMoment("panicPressed"));
        }
        finally { AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", output); System.IO.Directory.Delete(temp, true); }
    }
    [Fact]
    public Task DirectSayCannotInterruptPresentation() => InDesk(desk =>
    {
        var window = desk.Window!;
        window.BeginPresentation(() => { });
        var face = window.Face;
        bool done = false;
        window.Say("friends notification", "^_~", () => done = true);
        Assert.Null(window.BubbleText);
        Assert.False(window.ChainLive);
        for (int i = 0; i < 6; i++) window.AdvanceSpeech();
        Assert.Equal(face, window.Face);
        Assert.False(done);
        return Task.CompletedTask;
    });
    [Theory]
    [InlineData("panicPressed", "-_-"), InlineData("dismissed", "T_T")]
    public Task RightClickDuringHoldStillReturnsToRest(string moment, string face) => InDesk(async desk =>
    {
        var window = desk.Window!;
        for (int i = 0; window.Transiting && i < 100; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        Assert.False(window.Transiting);
        desk.Fire(moment);
        Assert.Equal(face, window.Face);
        var body = window.FindControl<Control>("BodyRoot")!;
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        body.RaiseEvent(new PointerReleasedEventArgs(body, pointer, window, default, 0,
            new PointerPointProperties(0, PointerUpdateKind.RightButtonReleased), 0, MouseButton.Right));
        Assert.True(window.RingOpen);
        Assert.True(window.HoldPending);
        Assert.Equal(face, window.Face);
        window.ExpireHold();
        Assert.Equal(EmiChains.RestFace, window.Face);
        Assert.False(window.HoldPending);
    });
    [Fact]
    public Task LockCardPanicSilencesSpeechAndThePendingGreeting() => InDesk(desk =>
    {
        var settings = CoreSettings.Current; settings.EmiDeskSpice = 2; settings.PanicKeyEnabled = true; settings.PanicKey = "F8";
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            LockCardWindow.ShowOnAllMonitors("test", 1, strictMode: false, isTest: true);
            Assert.True(LockCardWindow.IsAnyOpen());
            shell.HandlePanicKeyPress(DateTime.UtcNow);
            Assert.False(LockCardWindow.IsAnyOpen());
            desk.Fire("resized"); Assert.Null(desk.Window!.BubbleText);
            desk.GreetingDue(); Assert.Null(desk.Window.BubbleText);
        }
        finally { LockCardWindow.ForceCloseAll(); shell.Close(); }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(true), InlineData(false)]
    public Task TubeOrIntakeOwnsSpeechAndGreeting(bool avatar) => InDesk(desk =>
    {
        var previous = desk.TubeBubbleLive;
        Window? host = null;
        try
        {
            host = avatar ? new global::ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow() : new IntakeHostWindow();
            CoreSettings.Current.EmiDeskSpice = 2;
            host.Show();
            if (host is global::ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow tube) { desk.TubeBubbleLive = () => tube.IsVisible && tube.HasBubbleUp; tube.GigglePriority("test", playSound: false, aiGenerated: false); }
            Assert.True(avatar ? desk.TubeBubbleLive() : IntakeHostWindow.IsAnyOpen());
            desk.GreetingDue(); desk.Fire("resized");
            Assert.Null(desk.Window!.BubbleText); Assert.False(desk.LineEngine.EverSpent("firstContact"));
            host.Close(); desk.Fire("resized"); Assert.Equal(".", desk.Window.BubbleText);
        }
        finally { host?.Close(); desk.TubeBubbleLive = previous; }
        return Task.CompletedTask;
    });

}
