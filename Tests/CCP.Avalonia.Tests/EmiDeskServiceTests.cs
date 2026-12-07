using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class EmiDeskServiceTests
{
    [Fact]
    public Task ArcademyLaunchSaysGoodbyeAndDismisses() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        using var state = new EmiTestScope();
        var oldSettings = CoreSettings.ServiceProvider;
        var root = Directory.CreateTempSubdirectory("arcademy-farewell-").FullName;
        var settings = new SettingsService(Path.Combine(root, "settings.json"));
        CoreSettings.ServiceProvider = () => settings;
        CoreSettings.Current.EmiDeskEnabled = true;
        CoreSettings.Current.EmiDeskMuteAvatar = false;
        var oldServer = GameWindow.Server;
        using var server = new WebAssetServer(root);
        GameWindow.Server = () => server;
        GameWindow.Games.TryGetValue("arcademy", out var oldGame);
        GameWindow.Games["arcademy"] = new GameWindow.Game("arcademy", "tab_fyp", "arcademy/index.html");
        var desk = EmiDeskService.Instance;
        var oldEngine = desk.LineEngine;
        desk.LineEngine = EmiLineEngine.FromJson("""{"version":1,"moments":{"arcademyBye":{"priority":3,"pools":["bye"]},"resized":{"priority":3,"pools":["other"]},"panicPressed":{"priority":3,"pools":["bye"],"hold":true,"tailMs":300000}},"pools":{"bye":[{"id":"bye","t":"school goodbye","spice":0}],"other":[{"id":"other","t":"other moment","spice":0}]}}""");
        try
        {
            await desk.Summon();
            var game = GameWindow.Launch("arcademy");
            Assert.NotNull(game);
            Assert.Equal(".", desk.Window!.BubbleText);
            desk.FarewellForArcademy();
            for (int i = 0; i < 3; i++) desk.Window.AdvanceSpeech();
            Assert.Equal("school goodbye", desk.Window.BubbleText);
            desk.Fire("resized");
            Assert.Equal("school goodbye", desk.Window.BubbleText);
            desk.PanicSilence();
            Assert.True(desk.LineEngine.HoldActive);
            for (int t = 0; t < 6000; t += 20)
            {
                await Task.Delay(20);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }
            Assert.False(desk.IsOut);
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            // A failed assert must not leave the farewell timer to dismiss a later test's desk.
            const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
            (typeof(EmiDeskService).GetField("_farewellTimer", Private)!.GetValue(desk) as DispatcherTimer)?.Stop();
            typeof(EmiDeskService).GetField("_farewellTimer", Private)!.SetValue(desk, null);
            typeof(EmiDeskService).GetField("_farewellUntilUtc", Private)!.SetValue(desk, DateTime.MinValue);
            desk.PanicSilence();
            desk.Window?.ShutDown();
            Dispatcher.UIThread.RunJobs();
            desk.LineEngine = oldEngine;
            if (oldGame != null) GameWindow.Games["arcademy"] = oldGame; else GameWindow.Games.Remove("arcademy");
            GameWindow.Server = oldServer;
            CoreSettings.ServiceProvider = oldSettings;
            Directory.Delete(root, true);
        }
    });
}
