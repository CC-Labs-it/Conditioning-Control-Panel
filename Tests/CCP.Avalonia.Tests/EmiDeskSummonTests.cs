using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using Xunit;
using AvApp = global::ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>WPF EmiDock.OnChipClick -> EmiDeskService.Toggle: the dock chip summons her, the chip
/// again sends her away through the outro, and a switched-off feature never summons.</summary>
// Runs alone: it asserts the pat count on the process-wide EmiState.Current across headless clicks and awaits, while other EMI classes swap or restore that state.
[Collection(RunsAloneCollection.Name)]
public sealed class EmiDeskSummonTests
{
    [Fact]
    public Task DockChipTogglesHerThroughTheService() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var oldSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var prevNotifications = AvApp.Notifications;
        var toastHost = new StackPanel();
        AvApp.Notifications = new NotificationService { RemoveLater = (a, _) => a() };
        AvApp.Notifications.AttachHost(toastHost);
        var svc = EmiDeskService.Instance;
        try
        {
            CoreSettings.Current.EmiDeskMuteAvatar = false;   // no modal on the way out
            var dock = new EmiDock();
            var host = new Window { Width = 200, Height = 200, Content = dock };
            host.Show();
            Dispatcher.UIThread.RunJobs();
            var chip = dock.FindControl<Button>("BtnChip")!;
            void Click() { chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs(); }
            async Task Pump(int ms)
            {
                for (int t = 0; t < ms; t += 20)
                {
                    await Task.Delay(20);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    Dispatcher.UIThread.RunJobs();
                }
            }

            CoreSettings.Current.EmiDeskEnabled = false;
            Click();
            Assert.False(svc.IsOut);
            Assert.Null(svc.Window);

            CoreSettings.Current.EmiDeskEnabled = true;
            bool? heard = null;
            EventHandler<bool> onOut = (_, o) => heard = o;
            svc.OutChanged += onOut;
            Click();
            await Pump(100);
            Assert.True(svc.IsOut);
            Assert.True(svc.Window!.IsVisible);
            Assert.True(heard);

            Click();
            Assert.True(svc.Window!.ChainLive); // the wink precedes the CRT collapse
            await Pump(3000); // WPF wink + CRT off + burst sweep
            Assert.False(svc.IsOut);
            Assert.False(svc.Window!.IsVisible);
            Assert.False(heard);
            svc.OutChanged -= onOut;
            host.Close();
        }
        finally
        {
            svc.Window?.ShutDown();
            AvApp.Notifications = prevNotifications;
            service.SaveImmediate(); CoreSettings.ServiceProvider = oldSettings;
        }
    });

    /// <summary>Headless app + fresh settings with a talking feature on and the mute setting on,
    /// so the prompt is asked; the prompt itself is <paramref name="ask"/>.</summary>
    private static Task Muted(Func<Task<EmiMuteChoice>> ask, Func<EmiDeskService, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var oldSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var svc = EmiDeskService.Instance;
        var oldAsk = svc.AskMute;
        try
        {
            var s = CoreSettings.Current;
            s.EmiDeskEnabled = true;
            s.EmiDeskMuteAvatar = true;
            s.EmiDeskMuteDontAsk = false;
            s.AiChatEnabled = true;
            svc.ResetMutePrompt();
            svc.AskMute = ask;
            await body(svc);
        }
        finally
        {
            svc.AskMute = oldAsk;
            svc.ResetMutePrompt();
            svc.Window?.ShutDown();
            Dispatcher.UIThread.RunJobs();
            service.SaveImmediate(); CoreSettings.ServiceProvider = oldSettings;
        }
    });

    private static async Task Pump(int ms)
    {
        for (int t = 0; t < ms; t += 20)
        {
            await Task.Delay(20);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>WPF ShowGiggle (Speech.cs:461): with EMI out and the mute accepted, the tube does not speak.</summary>
    [Fact]
    public Task MuteAnswerSilencesTheTube() => Muted(() => Task.FromResult(EmiMuteChoice.Mute), async svc =>
    {
        var main = new Window { Width = 800, Height = 600 };
        main.Show();
        CoreSettings.Current.AvatarEnabled = true;
        var tube = new AvatarTubeWindow(main);
        try
        {
            tube.Show();
            tube.GigglePriority("before", playSound: false);
            Assert.True(tube.IsSpeaking);   // control: she speaks while EMI is away

            await svc.Summon();
            Assert.True(svc.AvatarMuted);
            tube.GigglePriority("during", playSound: false);
            Assert.False(tube.IsSpeaking);
        }
        finally { tube.Close(); main.Close(); }
    });

    /// <summary>WPF :295 re-entry trap: a second summon while the prompt is up does not ask twice,
    /// a dismiss during it abandons the summon, and the prompt is asked once per session.</summary>
    [Fact]
    public Task MutePromptReentryIsGuarded() => AskedOnce(async (svc, asks, answer) =>
    {
        var first = svc.Summon();
        Assert.Equal(1, asks());
        await svc.Summon();          // chip again while the prompt is up
        Assert.Equal(1, asks());
        svc.Dismiss();               // the x while the prompt is up
        answer(EmiMuteChoice.Mute);
        await first;
        await Pump(3000);
        Assert.False(svc.Window!.IsVisible);
        Assert.False(svc.IsOut);

        await svc.Summon();          // same session: not asked again
        Assert.Equal(1, asks());
        Assert.True(svc.Window!.IsVisible);
    });

    private static Task AskedOnce(Func<EmiDeskService, Func<int>, Action<EmiMuteChoice>, Task> body)
    {
        int n = 0;
        var tcs = new TaskCompletionSource<EmiMuteChoice>();
        return Muted(() => { n++; return tcs.Task; }, svc => body(svc, () => n, c => tcs.TrySetResult(c)));
    }

    /// <summary>WPF EmiDeskSettings :123: switching the feature off sends her away.</summary>
    [Fact]
    public Task SettingsSwitchOffDismissesHer() => Muted(() => Task.FromResult(EmiMuteChoice.Keep), async svc =>
    {
        var section = new EmiDeskSettingsSection();
        var host = new Window { Width = 600, Height = 600, Content = section };
        host.Show();
        section.SyncFromSettings();
        Dispatcher.UIThread.RunJobs();
        try
        {
            await svc.Summon();
            Assert.True(svc.IsOut);
            section.FindControl<CheckBox>("ChkEnabled")!.IsChecked = false;
            await Pump(3000);
            Assert.False(svc.IsOut);
            Assert.False(svc.Window!.IsVisible);
        }
        finally { host.Close(); }
    });

    [Fact]
    public Task DismissBeforeSmokeEndsCannotRestartWake() => Muted(() => Task.FromResult(EmiMuteChoice.Keep), async _ =>
    {
        var win = new EmiDeskWindow();
        try
        {
            win.Show();
            win.RunSummon();
            win.RunDismiss();
            await Pump(800);
            Assert.False((bool)typeof(EmiDeskWindow).GetField("_summonChainLive",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(win)!);
        }
        finally { win.ShutDown(); }
    });

    // WPF Fx.cs:143-202 completes dismissal; MainWindow.xaml.cs:1934-2013 leaves it running.
    [Theory]
    [InlineData(0)]
    [InlineData(1000)] // mid-wink (the base wink is 1280 ms); 1500 raced the base CRT-off step
    public Task PanicCompletesDismissalExactlyOnce(int delay) => Muted(() => Task.FromResult(EmiMuteChoice.Keep), async svc =>
    {
        await svc.Summon();
        var win = svc.Window!;
        int dismissed = 0;
        EventHandler<bool> changed = (_, isOut) => { if (!isOut) dismissed++; };
        svc.OutChanged += changed;
        try
        {
            svc.Dismiss();
            await Pump(delay);
            Assert.True(win.InputLocked);
            var entry = Assert.Single(ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All, s => s.Id == "emi-desk-feedback");
            entry.Stop(null);
            Assert.False(win.ChainLive);
            Assert.False(win.IsVisible);
            Assert.False(win.InputLocked);
            Assert.False(svc.IsOut);
            entry.Stop(null);
            await Pump(3000); // deferred FX and duplicate panic cannot complete it twice
            Assert.Equal(1, dismissed);
        }
        finally { svc.OutChanged -= changed; }
    });

    // WPF React.cs:132-138 cuts wake, completes summon, then processes this same click as a pat.
    [Fact]
    public Task LeftClickDuringWakeCompletesSummonAndPats() => Muted(() => Task.FromResult(EmiMuteChoice.Keep), async _ =>
    {
        var win = new EmiDeskWindow();
        int completed = 0;
        int pets = ConditioningControlPanel.Services.EmiDesk.EmiState.Current.PetsTotal;
        try
        {
            win.RunSummon(() => completed++);
            await Pump(700);
            Assert.True(win.ChainLive);
            Assert.False(win.InputLocked);
            var body = (Control)typeof(EmiDeskWindow).GetField("_bodyRoot",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(win)!;
            var point = body.TranslatePoint(new Point(body.Bounds.Width / 2, body.Bounds.Height / 2), win)!.Value;
            win.MouseDown(point, global::Avalonia.Input.MouseButton.Left);
            win.MouseUp(point, global::Avalonia.Input.MouseButton.Left);
            Assert.Equal(1, completed);
            Assert.Equal("^_^", win.Face);
            Assert.Equal(pets + 1, ConditioningControlPanel.Services.EmiDesk.EmiState.Current.PetsTotal);
            await Pump(2000);
            Assert.Equal(1, completed);
            Assert.Equal("0_0", win.Face); // cancelled wake cannot replace the pat
        }
        finally { win.ShutDown(); }
    });

    [Fact]
    public Task SayDuringDismissalCannotCancelTheOutro() => Muted(() => Task.FromResult(EmiMuteChoice.Keep), async svc =>
    {
        await svc.Summon();
        var win = svc.Window!;
        svc.Dismiss();
        win.Say("x");
        win.PlayChain("shock");
        await Pump(3000);
        Assert.False(win.IsVisible);
        Assert.False(win.InputLocked);
        Assert.False(svc.IsOut);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task InterruptedWakeFinishesOnceAndLaterLinesEatPats(bool panic) => Muted(() => Task.FromResult(EmiMuteChoice.Keep), async _ =>
    {
        var win = new EmiDeskWindow();
        int completed = 0;
        try
        {
            win.RunSummon(() => completed++);
            await Pump(700);
            Assert.True(win.ChainLive);
            if (panic) win.StopChainForPanic(); else win.Say("x");
            Assert.Equal(1, completed);
            // Keep the actual shock sequence, but step its holds ourselves. The first real hold is
            // only 160 ms and may elapse while a loaded runner is delivering the click.
            var shock = ConditioningControlPanel.Services.EmiDesk.EmiChains.Get("shock")!;
            var controlledShock = shock with { Seq = shock.Seq.Select(frame => frame with { Ms = 600_000 }).ToArray() };
            win.PlayChain(controlledShock);
            var pets = ConditioningControlPanel.Services.EmiDesk.EmiState.Current.PetsTotal;
            Assert.Equal("o_o", win.Face);
            var body = (Control)typeof(EmiDeskWindow).GetField("_bodyRoot",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(win)!;
            var point = body.TranslatePoint(new Point(body.Bounds.Width / 2, body.Bounds.Height / 2), win)!.Value;
            win.MouseDown(point, global::Avalonia.Input.MouseButton.Left);
            win.MouseUp(point, global::Avalonia.Input.MouseButton.Left);
            Assert.Equal("o_o", win.Face);
            Assert.True(win.ChainLive);
            Assert.Same(controlledShock, win.ChainPlayer.Current);
            Assert.Equal(pets, ConditioningControlPanel.Services.EmiDesk.EmiState.Current.PetsTotal);
            await Pump(2000);
            Assert.Equal(1, completed);
            win.ChainPlayer.ElapsePendingHold();
            Assert.Equal("0_0", win.Face);
            win.ChainPlayer.ElapsePendingHold();
            Assert.Equal("(◉_◉)", win.Face);
            win.ChainPlayer.ElapsePendingHold();
            Assert.False(win.ChainLive);
            Assert.Equal("0_0", win.Face);
        }
        finally { win.ShutDown(); }
    });

    [Theory]
    [InlineData(0)]
    [InlineData(1500)]
    public Task PresentationAbandonsDismissalAndLeavesHerUsable(int delay) => Muted(() => Task.FromResult(EmiMuteChoice.Keep), async svc =>
    {
        CoreSettings.Current.MotionLevel = ConditioningControlPanel.Models.MotionLevel.Full;
        await svc.Summon();
        var win = svc.Window!;
        svc.Dismiss();
        await Pump(delay);
        win.BeginPresentation(() => { });
        win.RunPresentationEntrance();
        await Pump(3000);
        Assert.True(win.IsVisible);
        Assert.False(win.PresentationArriving);
        win.EndPresentation();
        win.PlayChain("shock");
        Assert.True(win.ChainLive);
        svc.Dismiss();
        await Pump(3000);
        Assert.False(win.IsVisible);
        Assert.False(win.InputLocked);
        Assert.False(svc.IsOut);
    });

    /// <summary>P06: the panic registry's emi-desk-feedback entry kills a running chain.</summary>
    [Fact]
    public Task PanicEntryCancelsHerChain() => Muted(() => Task.FromResult(EmiMuteChoice.Keep), async svc =>
    {
        CoreSettings.Current.EmiDeskMuteAvatar = false;
        await svc.Summon();
        var win = svc.Window!;
        win.PlayChain("shock");
        Assert.True(win.ChainLive);
        var entry = Assert.Single(ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All, s => s.Id == "emi-desk-feedback");
        entry.Stop(null);
        Assert.False(win.ChainLive);
        svc.Dismiss();
        await Pump(3000);
    });

    /// <summary>WPF EmiDeskService.Summon :313/:325: a summon counts in EmiState and puts her back
    /// where SavePlacement left her, not at the default park.</summary>
    [Fact]
    public Task SummonCountsAndRestoresHerSavedPlace() => Muted(() => Task.FromResult(EmiMuteChoice.Keep), async svc =>
    {
        CoreSettings.Current.EmiDeskMuteAvatar = false;
        int before = ConditioningControlPanel.Services.EmiDesk.EmiState.Current.SummonCount;
        await svc.Summon();
        Assert.Equal(before + 1, ConditioningControlPanel.Services.EmiDesk.EmiState.Current.SummonCount);
        var win = svc.Window!;
        // Summon restores whatever place an earlier test saved in the shared EmiState, so park
        // her first: the round trip below is what this test pins.
        win.ParkBottomRightOfMain();
        var parked = win.Position;
        var moved = new PixelPoint(parked.X - 137, parked.Y - 91);
        win.Position = moved;
        win.SavePlacement();
        win.ParkBottomRightOfMain();
        Assert.Equal(parked, win.Position);
        win.RestorePlacement();
        Assert.Equal(moved, win.Position);
        svc.Dismiss();
        await Pump(3000);
    });

    /// <summary>WPF EmiDock.Refresh :150-163: while she is out the chip's mini face mirrors the
    /// widget's face frame by frame; when she leaves it rests and stops listening.</summary>
    [Fact]
    public Task DockMiniFaceMirrorsHerWhileOut() => Muted(() => Task.FromResult(EmiMuteChoice.Keep), async svc =>
    {
        CoreSettings.Current.EmiDeskMuteAvatar = false;
        var dock = new EmiDock();
        var host = new Window { Width = 200, Height = 200, Content = dock };
        host.Show();
        Dispatcher.UIThread.RunJobs();
        var mini = dock.FindControl<EmiFace>("MiniFace")!;
        try
        {
            dock.FindControl<Button>("BtnChip")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Pump(100);
            Assert.True(svc.IsOut);
            svc.Window!.DrawFace(">_<");
            Assert.Equal(">_<", mini.Face);
            // WPF binds Small/Flat too (EmiDock.xaml.cs:150-156), and the glass is an EmiFace.
            svc.Window!.DrawFace(":)", small: true, flat: true);
            var glass = svc.Window!.FindControl<EmiFace>("FaceView")!;
            Assert.True(glass.Small);
            Assert.True(glass.Flat);
            Assert.Equal(":)", mini.Face);
            Assert.True(mini.Small);
            Assert.True(mini.Flat);
            svc.Window!.DrawFace(":)");
            Assert.False(mini.Small);
            Assert.False(mini.Flat);
            svc.Window!.DrawFace("...", small: true);

            svc.Dismiss();
            await Pump(3000);
            Assert.False(svc.IsOut);
            Assert.Equal("0_0", mini.Face);
            Assert.False(mini.Small); // resting clears the mirrored flags
            svc.Window!.DrawFace("^_^");
            Assert.Equal("0_0", mini.Face);
        }
        finally { host.Close(); }
    });

    /// <summary>WPF App.OnExit closed her; here she goes with the main window.</summary>
    [Fact]
    public Task ClosingTheShellClosesHer() => Muted(() => Task.FromResult(EmiMuteChoice.Keep), svc =>
    {
        var main = new Window { Width = 400, Height = 300 };
        main.Show();
        var win = new EmiDeskWindow();
        bool closed = false;
        win.Closed += (_, _) => closed = true;
        EmiDeskService.HookShell(main, win);
        win.Show();
        main.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.True(closed);
        return Task.CompletedTask;
    });

    [Fact]
    public Task DisabledChipClickShowsToastAndActionNavigatesToEmiDeskSettings() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var root = Directory.CreateTempSubdirectory("ccp-emi-disabled-").FullName;
        var oldSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService(Path.Combine(root, "settings.json"));
        CoreSettings.ServiceProvider = () => service;
        var prevNotifications = AvApp.Notifications;
        var toastHost = new StackPanel();
        AvApp.Notifications = new NotificationService { RemoveLater = (a, _) => a() };
        AvApp.Notifications.AttachHost(toastHost);
        var svc = EmiDeskService.Instance;
        MainShellWindow? shell = null;
        try
        {
            CoreSettings.Current.Welcomed = true;
            CoreSettings.Current.HasAcceptedAgeVerification = true;
            CoreSettings.Current.EmiDeskEnabled = false;
            shell = new MainShellWindow();
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            var dock = shell.Named<EmiDock>("EmiDockChip")!;
            var chip = dock.FindControl<Button>("BtnChip")!;
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.False(svc.IsOut);
            Assert.Null(svc.Window);
            Assert.Contains(AvApp.Notifications.History.Snapshot(),
                item => item.Text == Loc.Get("emi_desk_disabled_toast"));

            var actionBtn = global::Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(toastHost)
                .OfType<Button>()
                .Single(b => b.Name == "ToastAction");
            Assert.Equal(Loc.Get("emi_desk_disabled_action"), ((TextBlock)actionBtn.Content!).Text);

            shell.WindowState = WindowState.Minimized;
            actionBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.True(shell.IsVisible);
            Assert.Equal(WindowState.Normal, shell.WindowState);
            var settingsTab = shell.Named<AppSettingsTabView>("AppSettingsTab")!;
            Assert.True(settingsTab.IsVisible);
            Assert.Equal("emidesk", settingsTab.CheckedSectionKey);
        }
        finally
        {
            shell?.Close();
            svc.Window?.ShutDown();
            Dispatcher.UIThread.RunJobs();
            AvApp.Notifications = prevNotifications;
            service.TrySaveImmediate(suppressCloudBackup: true);
            CoreSettings.ServiceProvider = oldSettings;
            Directory.Delete(root, true);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task SummonRecoversFromStaleIsOutAndFailedShow() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        using var scope = new EmiTestScope();
        var root = Directory.CreateTempSubdirectory("ccp-emi-stale-").FullName;
        var oldSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService(Path.Combine(root, "settings.json"));
        CoreSettings.ServiceProvider = () => service;
        var svc = EmiDeskService.Instance;
        var oldAsk = svc.AskMute;
        var oldTakeover = svc.TakeoverTalking;
        var events = new List<bool>();
        EventHandler<bool> onOut = (_, v) => events.Add(v);
        svc.OutChanged += onOut;
        try
        {
            CoreSettings.Current.EmiDeskEnabled = true;
            CoreSettings.Current.EmiDeskMuteAvatar = false;
            CoreSettings.Current.EmiDeskMuteDontAsk = false;
            svc.ResetMutePrompt();
            svc.AskMute = () => Task.FromResult(EmiMuteChoice.Keep);

            // Force stale IsOut=true while no window is visible and no mute prompt is awaiting.
            typeof(EmiDeskService).GetProperty(nameof(EmiDeskService.IsOut))!.SetValue(svc, true);
            svc.Toggle();
            await Pump(100);
            Assert.True(svc.IsOut);
            Assert.True(svc.Window!.IsVisible);
            Assert.Contains(true, events);

            svc.Dismiss();
            await Pump(3000);
            Assert.False(svc.IsOut);
            events.Clear();

            // Simulate a show failure mid-Summon: closing the window while AskMute awaits causes Show() to throw.
            CoreSettings.Current.EmiDeskMuteAvatar = true;
            svc.TakeoverTalking = () => true;
            svc.AskMute = () =>
            {
                svc.Window?.Close();
                return Task.FromResult(EmiMuteChoice.Keep);
            };
            await svc.Summon();
            Assert.False(svc.IsOut);
            Assert.Contains(false, events);

            // Subsequent summon recovers cleanly.
            svc.ResetMutePrompt();
            CoreSettings.Current.EmiDeskMuteAvatar = false;
            svc.TakeoverTalking = () => false;
            svc.AskMute = () => Task.FromResult(EmiMuteChoice.Keep);
            await svc.Summon();
            await Pump(100);
            Assert.True(svc.IsOut);
            Assert.True(svc.Window!.IsVisible);
        }
        finally
        {
            svc.OutChanged -= onOut;
            svc.AskMute = oldAsk;
            svc.TakeoverTalking = oldTakeover;
            svc.ResetMutePrompt();
            svc.Window?.ShutDown();
            Dispatcher.UIThread.RunJobs();
            service.TrySaveImmediate(suppressCloudBackup: true);
            CoreSettings.ServiceProvider = oldSettings;
            Directory.Delete(root, true);
        }
    });

    [Fact]
    public Task SummonWithMinimizedOrHiddenOwnerDoesNotHangMutePrompt() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        using var scope = new EmiTestScope();
        var root = Directory.CreateTempSubdirectory("ccp-emi-owner-").FullName;
        var oldSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService(Path.Combine(root, "settings.json"));
        CoreSettings.ServiceProvider = () => service;

        var app = Application.Current!;
        var oldLifetime = app.ApplicationLifetime;
        var lifetimeField = typeof(Application).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(f => typeof(IApplicationLifetime).IsAssignableFrom(f.FieldType));
        using var desktop = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var main = new Window { Width = 300, Height = 200 };
        var svc = EmiDeskService.Instance;
        var oldAsk = svc.AskMute;
        var oldTakeover = svc.TakeoverTalking;
        try
        {
            lifetimeField.SetValue(app, desktop);
            desktop.MainWindow = main;
            main.Show();
            if (!desktop.Windows.Contains(main))
            {
                var list = typeof(ClassicDesktopStyleApplicationLifetime).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                    .Select(f => f.GetValue(desktop)).OfType<IList<Window>>().First();
                list.Add(main);
            }

            CoreSettings.Current.EmiDeskEnabled = true;
            CoreSettings.Current.EmiDeskMuteAvatar = true;
            CoreSettings.Current.EmiDeskMuteDontAsk = false;
            svc.ResetMutePrompt();
            svc.AskMute = EmiMutePromptWindow.Ask;
            svc.TakeoverTalking = () => true;

            main.WindowState = WindowState.Minimized;
            await svc.Summon().WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(svc.IsOut);
            Assert.True(svc.Window!.IsVisible);
            Assert.False(svc.AvatarMuted);

            svc.Dismiss();
            await Pump(3000);
            svc.ResetMutePrompt();

            main.WindowState = WindowState.Normal;
            main.Hide();
            await svc.Summon().WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(svc.IsOut);
            Assert.True(svc.Window!.IsVisible);
            Assert.False(svc.AvatarMuted);
        }
        finally
        {
            svc.AskMute = oldAsk;
            svc.TakeoverTalking = oldTakeover;
            svc.ResetMutePrompt();
            svc.Window?.ShutDown();
            main.Close();
            lifetimeField.SetValue(app, oldLifetime);
            Dispatcher.UIThread.RunJobs();
            service.TrySaveImmediate(suppressCloudBackup: true);
            CoreSettings.ServiceProvider = oldSettings;
            Directory.Delete(root, true);
        }
    });

    [Fact]
    public Task TransparentPaddingAllowsBodyNearWorkAreaEdgesWithoutClampingBodyInward() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        using var scope = new EmiTestScope();
        var root = Directory.CreateTempSubdirectory("ccp-emi-pad-").FullName;
        var oldSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService(Path.Combine(root, "settings.json"));
        CoreSettings.ServiceProvider = () => service;
        EmiDeskWindow? desk = null;
        try
        {
            CoreSettings.Current.EmiDeskWidth = EmiDeskWindow.DefaultBodyWidth;
            desk = new EmiDeskWindow();

            var impl = Activator.CreateInstance(typeof(AvaloniaHeadlessPlatformOptions).Assembly.GetType("HeadlessScreensStub")!, true)!;
            var screens = (Screens)Activator.CreateInstance(typeof(Screens), BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { impl }, null)!;
            var work = new PixelRect(0, 0, 3840, 2080);
            foreach (var (name, value) in new (string, object)[]
            {
                ("Bounds", new PixelRect(0, 0, 3840, 2160)),
                ("WorkingArea", work),
                ("Scaling", 2.0),
                ("IsPrimary", true),
                ("DisplayName", "TEST-2X"),
            })
                typeof(Screen).GetProperty(name)!.SetValue(screens.Primary!, value);
            typeof(TopLevel).GetField("_screens", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(desk, screens);

            var st = EmiState.Current;
            st.Monitor = "TEST-2X";
            st.WinLeftPx = 0;
            st.WinTopPx = 0;

            // Pre-show RestorePlacement uses target screen's 2.0x scaling, placing transparent padding at negative coordinates.
            desk.RestorePlacement();
            Assert.Equal(-(int)Math.Round(EmiDeskWindow.OverlayPadX * 2.0), desk.Position.X);
            Assert.Equal(-(int)Math.Round(EmiDeskWindow.OverlayPad * 2.0), desk.Position.Y);

            PixelPoint? reasserted = null;
            desk.PlacementReassertedForTests = p => reasserted = p;
            desk.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(reasserted);

            var scaleChanged = (Action<double>)typeof(ITopLevelImpl)
                .GetProperty("ScalingChanged", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(desk.PlatformImpl)!;
            scaleChanged(2.0);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(0.0, desk.BodyScreenRect.X, 1);
            Assert.Equal(0.0, desk.BodyScreenRect.Y, 1);
            Assert.True(desk.Position.X < 0);
            Assert.True(desk.Position.Y < 0);

            // Near bottom-right edge: BodyScreenRect stays inside work area while transparent pad extends past work.Right/Bottom.
            double bwPx = desk.BodyWidth * 2.0;
            double bhPx = desk.BodyWidth * EmiDeskWindow.BodyAspect * 2.0;
            st.WinLeftPx = work.Right - bwPx;
            st.WinTopPx = work.Bottom - bhPx;
            desk.RestorePlacement();
            desk.ClampIntoWorkArea(2.0);
            desk.ReassertPlacementAfterShow();

            Assert.InRange(desk.BodyScreenRect.Right, work.Right - 1.5, work.Right + 0.5);
            Assert.InRange(desk.BodyScreenRect.Bottom, work.Bottom - 1.5, work.Bottom + 0.5);
            Assert.True(desk.Position.X + desk.Width * 2.0 > work.Right);
            Assert.True(desk.Position.Y + desk.Height * 2.0 > work.Bottom);
        }
        finally
        {
            desk?.ShutDown();
            Dispatcher.UIThread.RunJobs();
            service.TrySaveImmediate(suppressCloudBackup: true);
            CoreSettings.ServiceProvider = oldSettings;
            Directory.Delete(root, true);
        }
        return Task.CompletedTask;
    });
}
