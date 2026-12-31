using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using Xunit;
namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class EmiDeskNudgesTests
{
    private const string NudgeLines = """{"version":1,"moments":{"petNudge":{"priority":2,"pools":["p"],"cooldownMs":0,"odds":1.0},"ringNudge":{"priority":2,"pools":["r"],"cooldownMs":0,"odds":1.0},"pinNudge":{"priority":2,"pools":["n"],"cooldownMs":0,"odds":1.0},"panicPressed":{"priority":5,"hold":true,"holdMs":12000,"pools":["h"]}},"pools":{"p":[{"id":"pet.1","t":"pat test line","face":"^_^","spice":0}],"r":[{"id":"ring.1","t":"ring test line","face":"^_~","spice":0}],"n":[{"id":"pin.1","t":"pin test line","face":"^_^","spice":0}],"h":[{"id":"h.1","t":"","face":"-_-","spice":0}]}}""";
    private const string EmptyLines = """{"version":1,"moments":{"panicPressed":{"priority":5,"hold":true,"holdMs":12000,"pools":["h"]}},"pools":{"h":[{"id":"h.1","t":"","face":"-_-","spice":0}]}}""";
    private static Task WithDesk(Func<EmiDeskService, Action<TimeSpan>, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        using var scope = new EmiTestScope();
        var oldSettings = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var desk = EmiDeskService.Instance;
        var (oldEngine, oldClock, oldAsk, oldDelay, oldQuiet) = (desk.LineEngine, desk.UtcNow, desk.AskMute, desk.PinNudgeDelayMs, EmiNudgeWorld.QuietProbe);
        var now = new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);
        desk.UtcNow = () => now; desk.LineEngine = EmiLineEngine.FromJson(NudgeLines); desk.PinNudgeDelayMs = 120; desk.ResetNudgesForTest();
        try { CoreSettings.Current.EmiDeskEnabled = true; CoreSettings.Current.EmiDeskMuteAvatar = false; await body(desk, dt => now = now.Add(dt)); }
        finally
        {
            desk.PanicSilence(); desk.Window?.ShutDown(); Dispatcher.UIThread.RunJobs();
            desk.ResetNudgesForTest(); desk.LineEngine = oldEngine; desk.UtcNow = oldClock;
            desk.AskMute = oldAsk; desk.PinNudgeDelayMs = oldDelay; EmiNudgeWorld.QuietProbe = oldQuiet;
            desk.ResetMutePrompt(); CoreSettings.ServiceProvider = oldSettings;
        }
    });
    private static async Task SettleQuiet(EmiDeskService desk)
    {
        for (int i = 0; desk.Window is { Transiting: true } && i < 100; i++)
        { await Task.Delay(20); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
        desk.Window?.CancelChain(); Dispatcher.UIThread.RunJobs();
    }
    private static string? DrainSpeech(EmiDeskWindow win) { for (int i = 0; i < 3; i++) win.AdvanceSpeech(); return win.BubbleText; }

    [Fact]
    public Task SummonArmsPollQuietGateAndPetRingFallbackLines() => WithDesk(async (desk, advance) =>
    {
        await desk.Summon(); Assert.True(desk.NudgesArmed);
        await SettleQuiet(desk); Assert.True(new EmiNudgeWorld().Quiet);
        desk.Window!.PlayChain("shock"); Assert.False(desk.NudgeQuiet());
        desk.Window.CancelChain(); Assert.True(desk.NudgeQuiet());
        advance(TimeSpan.FromSeconds(25)); desk.PollNudgesOnce();
        Assert.Equal("pat test line", DrainSpeech(desk.Window));
        Assert.Equal(1, EmiState.Current.NudgeFires[EmiNudgeMachine.PetTrack]);
        EmiState.Current.PetGistGot = true; desk.Window.ShutDown(); Dispatcher.UIThread.RunJobs();
        desk.LineEngine = EmiLineEngine.FromJson(NudgeLines); // clear real-clock 45 s engine floor
        await desk.Summon(); await SettleQuiet(desk);
        advance(TimeSpan.FromSeconds(95)); desk.PollNudgesOnce();
        Assert.Equal("ring test line", DrainSpeech(desk.Window));
        Assert.Equal(1, EmiState.Current.NudgeFires[EmiNudgeMachine.RingTrack]);
        var fb = EmiLineEngine.FromJson(EmptyLines);
        Assert.Equal("pat me. it's allowed.", EmiDeskService.DrawNudge(EmiNudgeMachine.PetTrack, fb)?.Text);
        Assert.Equal("my other side has stuff in it. the other button.", EmiDeskService.DrawNudge(EmiNudgeMachine.RingTrack, fb)?.Text);
        Assert.Equal("like one? squeeze it. the other button. it stays.", EmiDeskService.DrawNudge(EmiNudgeMachine.PinTrack, fb)?.Text);
        fb.Draw("panicPressed"); Assert.Null(EmiDeskService.DrawNudge(EmiNudgeMachine.PetTrack, fb));
    });
    [Fact]
    public Task RingOpenOffersPinNudgeOncePerSummonAndCountsOpen() => WithDesk(async (desk, _) =>
    {
        await desk.Summon(); await SettleQuiet(desk);
        int before = EmiState.Current.RingOpens;
        desk.Window!.ToggleRing();
        Assert.Equal(before + 1, EmiState.Current.RingOpens); Assert.True(desk.PinNudgePending);
        for (int i = 0; desk.PinNudgePending && i < 40; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        Assert.Equal("pin test line", DrainSpeech(desk.Window));
        Assert.Equal(1, EmiState.Current.NudgeFires[EmiNudgeMachine.PinTrack]);
        desk.Window.CancelChain(); desk.Window.ToggleRing(); desk.Window.ToggleRing();
        Assert.False(desk.PinNudgePending);
    });
    [Fact]
    public Task ResetOnboardingRearmsNudgesWhenOut() => WithDesk(async (desk, advance) =>
    {
        await desk.Summon(); await SettleQuiet(desk);
        EmiState.Current.PetGistGot = EmiState.Current.RingGistGot = EmiState.Current.PinGistGot = true;
        advance(TimeSpan.FromMinutes(10)); desk.PollNudgesOnce(); Assert.Empty(EmiState.Current.NudgeFires);
        desk.ResetNudgesForTest(); Assert.True(desk.IsOut); Assert.False(desk.NudgesArmed);
        desk.ResetOnboarding(); Assert.True(desk.NudgesArmed);
        advance(TimeSpan.FromSeconds(25)); desk.PollNudgesOnce();
        Assert.Equal("pat test line", DrainSpeech(desk.Window!));
        Assert.Equal(1, EmiState.Current.NudgeFires[EmiNudgeMachine.PetTrack]);
    });
    [Theory, InlineData("dismiss"), InlineData("panic"), InlineData("close")]
    public Task TeardownStopsPollAndCancelsPendingPinNudge(string route) => WithDesk(async (desk, advance) =>
    {
        await desk.Summon(); await SettleQuiet(desk);
        desk.NoteRingOpened(); Assert.True(desk.NudgesArmed); Assert.True(desk.PinNudgePending);
        if (route == "dismiss") desk.Dismiss();
        else if (route == "panic") PanicSurfaces.All.Single(s => s.Id == "emi-desk-feedback").Stop(null);
        else desk.Window!.ShutDown();
        Dispatcher.UIThread.RunJobs();
        Assert.False(desk.NudgesArmed); Assert.False(desk.PinNudgePending);
        await Task.Delay(180); Dispatcher.UIThread.RunJobs();
        advance(TimeSpan.FromMinutes(5)); desk.PollNudgesOnce(); Assert.Empty(EmiState.Current.NudgeFires);
    });
    [Theory, InlineData(false), InlineData(true)]
    public Task StopWinsOverQueuedSummonStart(bool panic) => WithDesk(async (desk, advance) =>
    {
        var tcs = new TaskCompletionSource<EmiMuteChoice>();
        CoreSettings.Current.EmiDeskMuteAvatar = true; CoreSettings.Current.EmiDeskMuteDontAsk = false; CoreSettings.Current.AiChatEnabled = true;
        desk.ResetMutePrompt(); desk.AskMute = () => tcs.Task;
        var summon = desk.Summon();
        if (panic) PanicSurfaces.All.Single(s => s.Id == "emi-desk-feedback").Stop(null); else desk.Dismiss();
        tcs.SetResult(EmiMuteChoice.Keep); await summon; Dispatcher.UIThread.RunJobs();
        Assert.False(desk.IsOut); Assert.False(desk.NudgesArmed);
        advance(TimeSpan.FromMinutes(5)); desk.PollNudgesOnce(); Assert.Empty(EmiState.Current.NudgeFires);
    });
}
