using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public class EmiDeskSummonBeatsTests
{
    [Theory]
    [InlineData(0, 0, false, false)]
    [InlineData(1, 0, false, true)]
    [InlineData(1, 1, false, false)]
    [InlineData(1, 0, true, false)]
    public Task SummonBookOfferHonoursFirstOpenAndSpentGates(int priorSummons, int opens, bool spent, bool expected) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        using var state = new EmiTestScope();
        var oldSettings = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        var oldFire = EmiBookOffer.Fire;
        var oldContent = EmiBookOffer.HasContent;
        var oldOpen = EmiBookOffer.IsOpen;
        var oldOpens = EmiBookOffer.Opens;
        var oldDelay = EmiBookOffer.DelayMs;
        var desk = new EmiDeskService();
        var delivered = new List<object?>();
        try
        {
            EmiBookOffer.Stop();
            CoreSettings.ServiceProvider = () => settings;
            CoreSettings.Current.EmiDeskEnabled = true;
            CoreSettings.Current.EmiDeskMuteAvatar = false;
            EmiState.Current.SummonCount = priorSummons;
            EmiState.Current.CodexOpens = opens;
            if (spent) EmiState.Current.Limits["bookOffer|ever"] = 1;
            EmiBookOffer.HasContent = () => true;
            EmiBookOffer.IsOpen = () => false;
            EmiBookOffer.Opens = () => 0; // observe the summon gate separately from the tick brake
            EmiBookOffer.DelayMs = 20;
            EmiBookOffer.Fire = (id, ctx) => { if (id == "bookOffer") delivered.Add(ctx); };
            await desk.Summon();
            Assert.True(desk.IsOut);
            await Task.Delay(1000);
            if (expected)
            {
                var ctx = Assert.Single(delivered);
                Assert.Equal("newuser", ctx!.GetType().GetProperty("why")!.GetValue(ctx));
            }
            else Assert.Empty(delivered);
        }
        finally
        {
            EmiBookOffer.Stop();
            desk.Window?.ShutDown();
            Dispatcher.UIThread.RunJobs();
            EmiBookOffer.Fire = oldFire; EmiBookOffer.HasContent = oldContent;
            EmiBookOffer.IsOpen = oldOpen; EmiBookOffer.Opens = oldOpens; EmiBookOffer.DelayMs = oldDelay;
            CoreSettings.ServiceProvider = oldSettings;
        }
    });

    private const string BeatLines = """{"version":1,"moments":{"backSoon":{"priority":3,"pools":["backSoon"]},"weekend":{"priority":3,"pools":["weekend"]},"bedtimeBroken":{"priority":3,"pools":["bedtimeBroken"]},"dismissed":{"priority":3,"pools":["dismissed"],"limit":{"per":"ever","max":1},"askOdds":1}},"pools":{"backSoon":[{"id":"bs","t":"back {minutes}","spice":0}],"weekend":[{"id":"wk","t":"weekend","spice":0}],"bedtimeBroken":[{"id":"bb","t":"bedtime {n}","spice":0}],"dismissed":[{"id":"dm","t":"bye {minutes}","spice":0}]},"asks":[{"id":"ask.dm","moment":"dismissed","q":"stay?","face":"0_0","chips":["yes","no"],"yes":{"t":"ok","face":"^_^"},"no":{"t":"bye","face":"._."},"effect":"none"}]}""";

    private static Task WithBeatsDesk(Func<EmiDeskService, Func<DateTime>, Action<DateTime>, Task> run) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        using var state = new EmiTestScope();
        var oldSettings = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        var desk = new EmiDeskService();
        var utc = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            CoreSettings.Current.EmiDeskEnabled = true;
            CoreSettings.Current.EmiDeskMuteAvatar = false;
            CoreSettings.Current.EmiDeskOffers = true;
            EmiState.Current.BedtimeUntil = DateTime.MinValue;
            desk.UtcNow = () => utc;
            desk.ClockLocal = () => new DateTime(2026, 11, 30, 12, 0, 0); // Monday default
            desk.LineEngine = EmiLineEngine.FromJson(BeatLines);
            await run(desk, () => utc, t => utc = t);
        }
        finally
        {
            desk.Window?.ShutDown();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = oldSettings;
        }
    });

    private static async Task DismissAndWait(EmiDeskService desk)
    {
        desk.Dismiss();
        for (int i = 0; desk.IsOut && i < 200; i++)
        {
            await Task.Delay(20);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
        Assert.False(desk.IsOut);
    }

    private static string? SpeakText(EmiDeskService desk)
    {
        if (desk.Window?.BubbleText == null) return null;
        for (int i = 0; i < 3; i++) desk.Window.AdvanceSpeech();
        return desk.Window.BubbleText;
    }

    [Fact]
    public Task BackSoonFiresWithElapsedMinutesOnlyWithinFiveMinutesOfDismiss() => WithBeatsDesk(async (desk, getUtc, setUtc) =>
    {
        await desk.Summon();
        Assert.Null(SpeakText(desk));

        setUtc(getUtc().AddMinutes(10));
        await DismissAndWait(desk);

        setUtc(getUtc().AddMinutes(3).AddSeconds(40));
        await desk.Summon();
        Assert.Equal("back 3", SpeakText(desk));

        await DismissAndWait(desk);
        setUtc(getUtc().AddMinutes(5));
        await desk.Summon();
        Assert.Equal("back 5", SpeakText(desk));

        await DismissAndWait(desk);
        setUtc(getUtc().AddMinutes(5).AddSeconds(1));
        await desk.Summon();
        Assert.Null(SpeakText(desk));
    });

    [Theory]
    [InlineData(2026, 11, 27, false)] // Friday
    [InlineData(2026, 11, 28, true)]  // Saturday
    [InlineData(2026, 11, 29, true)]  // Sunday
    [InlineData(2026, 11, 30, false)] // Monday
    public Task WeekendFiresOnlyOnSaturdayAndSunday(int y, int m, int d, bool expected) => WithBeatsDesk(async (desk, _, _) =>
    {
        desk.ClockLocal = () => new DateTime(y, m, d, 12, 0, 0);
        await desk.Summon();
        Assert.Equal(expected ? "weekend" : null, SpeakText(desk));
    });

    [Fact]
    public Task BedtimeBrokenCountsConsecutiveSkipsAndResetsWhenCleared() => WithBeatsDesk(async (desk, getUtc, setUtc) =>
    {
        await desk.Summon();
        Assert.Null(SpeakText(desk));
        await DismissAndWait(desk);

        EmiState.Current.BedtimeUntil = DateTime.UtcNow.AddHours(2);
        setUtc(getUtc().AddMinutes(10));
        await desk.Summon();
        Assert.Equal("bedtime 1", SpeakText(desk));
        await DismissAndWait(desk);

        setUtc(getUtc().AddMinutes(10));
        await desk.Summon();
        Assert.Equal("bedtime 2", SpeakText(desk));
        await DismissAndWait(desk);

        EmiState.Current.BedtimeUntil = DateTime.MinValue;
        setUtc(getUtc().AddMinutes(10));
        await desk.Summon();
        Assert.Null(SpeakText(desk));
        await DismissAndWait(desk);

        EmiState.Current.BedtimeUntil = DateTime.UtcNow.AddHours(2);
        setUtc(getUtc().AddMinutes(10));
        await desk.Summon();
        Assert.Equal("bedtime 1", SpeakText(desk));
    });

    [Fact]
    public Task DismissFiresSilentDismissedWithMinutesAndStampsLastDismiss() => WithBeatsDesk(async (desk, getUtc, setUtc) =>
    {
        var fired = new List<(string Id, object? Ctx)>();
        desk.MomentFired = (id, ctx) => fired.Add((id, ctx));

        desk.Dismiss(); // no-op while away: must not fire or stamp
        Assert.Empty(fired);

        await desk.Summon();
        setUtc(getUtc().AddMinutes(7).AddSeconds(45));
        await DismissAndWait(desk);

        var hit = Assert.Single(fired, x => x.Id == "dismissed");
        Assert.Equal(7, hit.Ctx!.GetType().GetProperty("minutes")!.GetValue(hit.Ctx));
        Assert.True(desk.LineEngine.EverSpent("dismissed"));
        Assert.Null(desk.Window!.BubbleText);
        Assert.False(desk.Window.AskLive);

        // Stamped _lastDismissUtc drives backSoon on a quick re-summon.
        setUtc(getUtc().AddMinutes(2));
        await desk.Summon();
        Assert.Equal("back 2", SpeakText(desk));
    });
}
