using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using Newtonsoft.Json;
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

    [Fact]
    public Task EmptyLibraryTestLeavesSharedGreetingsAndStateUntouched() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        using var scope = new EmiTestScope();
        var engine = EmiLineEngine.Instance;
        Assert.True(engine.Ready);
        Assert.False(engine.EverSpent("firstContact"));
        Assert.False(engine.EverSpent("desktopFirstBoot"));
        var state = EmiState.Current;
        EmiState.SaveNow();
        var before = JsonConvert.SerializeObject(state);
        var file = File.ReadAllBytes(EmiState.FilePath);

        EmptyLibraryIsRecheckedAndDismissCancels();

        Assert.Same(state, EmiState.Current);
        Assert.False(engine.EverSpent("firstContact"));
        Assert.False(engine.EverSpent("desktopFirstBoot"));
        Assert.Equal(before, JsonConvert.SerializeObject(state));
        await Task.Delay(750); // The state save is debounced by 500 ms.
        Assert.Equal(file, File.ReadAllBytes(EmiState.FilePath));
    });

    [Fact]
    public void EmptyLibraryTestRestoresSpeechProbes() => AvaloniaTestDispatcher.Run(() =>
    {
        _ = EmiDeskService.Instance; // Its initialization installs the production probes.
        var oldAsk = EmiLineEngine.AskSituationProbe;
        var oldEffect = EmiLineEngine.EffectFeasibleProbe;
        Func<bool> ask = () => true;
        Func<string?, bool> effect = _ => true;
        try
        {
            EmiLineEngine.AskSituationProbe = ask;
            EmiLineEngine.EffectFeasibleProbe = effect;
            EmptyLibraryIsRecheckedAndDismissCancels();
            Assert.Multiple(
                () => Assert.Same(ask, EmiLineEngine.AskSituationProbe),
                () => Assert.Same(effect, EmiLineEngine.EffectFeasibleProbe));
        }
        finally
        {
            EmiLineEngine.AskSituationProbe = oldAsk;
            EmiLineEngine.EffectFeasibleProbe = oldEffect;
        }
    });

    [Fact]
    public void EmptyLibraryIsRecheckedAndDismissCancels() => AvaloniaTestDispatcher.Run(() =>
    {
        var root = Directory.CreateTempSubdirectory("ccp-emi-empty-").FullName;
        var previous = CorePaths.EffectiveAssetsProvider;
        var source = CoreSettings.Current.MediaSource;
        var consent = (CoreSettings.Current.RemoteMediaConsented, CoreSettings.Current.FypOnlineConsented);
        _ = EmiDeskService.Instance;
        var oldAsk = EmiLineEngine.AskSituationProbe;
        var oldEffect = EmiLineEngine.EffectFeasibleProbe;
        EmiDeskService? desk = null;
        try
        {
            desk = new EmiDeskService();
            var engine = EmiLineEngine.FromJson("""
                {"version":1,"moments":{
                  "firstContact":{"priority":3,"limit":{"per":"ever","max":1},"pools":["g"]},
                  "desktopFirstBoot":{"priority":3,"limit":{"per":"ever","max":1},"pools":["g"]}
                },"pools":{"g":[{"id":"g","t":"Hello","spice":0}]}}
                """);
            desk.LineEngine = engine;
            var seen = new List<string>();
            desk.EmptyLibraryMoment = seen.Add;
            typeof(EmiDeskService).GetProperty(nameof(EmiDeskService.IsOut))!.SetValue(desk, true);
            CorePaths.EffectiveAssetsProvider = () => root;
            CoreSettings.Current.MediaSource = "local";
            desk.GreetNow();
            Assert.True(engine.EverSpent("firstContact"));
            var timer = (DispatcherTimer)typeof(EmiDeskService).GetField("_emptyLibraryTimer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(desk)!;
            Assert.Equal(TimeSpan.FromSeconds(7), timer.Interval);
            desk.EmptyLibraryDue(); desk.EmptyLibraryDue();
            Assert.Equal(new[] { "noMediaYet" }, seen);
            seen.Clear();
            desk.GreetNow();
            Assert.True(engine.EverSpent("desktopFirstBoot"));
            Directory.CreateDirectory(Path.Combine(root, "images"));
            File.WriteAllText(Path.Combine(root, "images", "new.png"), "x");
            desk.EmptyLibraryDue();
            Assert.Empty(seen);
            File.Delete(Path.Combine(root, "images", "new.png"));
            // WPF EmiOffers.cs:354 stays quiet only when remote media is consented: without it only local files draw.
            (CoreSettings.Current.RemoteMediaConsented, CoreSettings.Current.FypOnlineConsented) = (false, false);
            CoreSettings.Current.MediaSource = "mixed";
            desk.GreetNow(); desk.EmptyLibraryDue();
            Assert.Equal(new[] { "noMediaYet" }, seen);
            seen.Clear();
            CoreSettings.Current.MediaSource = "online";
            CoreSettings.Current.RemoteMediaConsented = true;
            desk.GreetNow(); desk.EmptyLibraryDue();
            Assert.Empty(seen);
            CoreSettings.Current.MediaSource = "local";
            desk.GreetNow(); desk.Dismiss(); desk.EmptyLibraryDue();
            Assert.Empty(seen);
            Directory.CreateDirectory(Path.Combine(root, "videos"));
            File.WriteAllText(Path.Combine(root, "videos", "new.mp4"), "x");
            Assert.False(EmiOffers.LibraryIsEmpty());
        }
        finally
        {
            desk?.Dismiss();
            EmiLineEngine.AskSituationProbe = oldAsk;
            EmiLineEngine.EffectFeasibleProbe = oldEffect;
            CorePaths.EffectiveAssetsProvider = previous;
            CoreSettings.Current.MediaSource = source;
            (CoreSettings.Current.RemoteMediaConsented, CoreSettings.Current.FypOnlineConsented) = consent;
            Directory.Delete(root, true);
        }
    });
}
