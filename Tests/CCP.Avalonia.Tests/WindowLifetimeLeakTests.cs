using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class WindowLifetimeLeakTests
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private static int ClosedSubscriberCount(TopLevel window) =>
        ((Delegate?)typeof(TopLevel).GetField("Closed", NonPublicInstance)!.GetValue(window))?.GetInvocationList().Length ?? 0;

    private static T? PrivateField<T>(object target, string name) where T : class =>
        (T?)target.GetType().GetField(name, NonPublicInstance)!.GetValue(target);

    // Each test writes only its own settings file, never the shared settings.json.
    private static SettingsService UsePrivateSettings()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ccp-window-leak-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        var settings = new SettingsService(Path.Combine(dir, "settings.json"));
        CoreSettings.ServiceProvider = () => settings;
        return settings;
    }

    [Fact]
    public Task LauncherWindowClosingUnlinksPanelClosed() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
        var oldSettings = CoreSettings.ServiceProvider;
        UsePrivateSettings();
        CoreSettings.Current.Welcomed = true;
        CoreSettings.Current.HasAcceptedAgeVerification = true;
        CoreSettings.Current.AvatarEnabled = false;
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            var before = ClosedSubscriberCount(shell);
            var launcher = LauncherWindow.OpenFor(shell);
            Assert.Equal(before + 1, ClosedSubscriberCount(shell));
            launcher.Close();
            Assert.Equal(before, ClosedSubscriberCount(shell));
        }
        finally
        {
            LauncherWindow.Instance?.Close();
            shell.Close();
            CoreSettings.ServiceProvider = oldSettings;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task EmiDeskServiceHookShellDetachesWhenDeskCloses() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
        var main = new Window();
        var desk = new EmiDeskWindow();
        try
        {
            main.Show();
            desk.Show();
            var before = ClosedSubscriberCount(main);
            EmiDeskService.HookShell(main, desk);
            Assert.Equal(before + 1, ClosedSubscriberCount(main));
            desk.Close();
            Assert.Equal(before, ClosedSubscriberCount(main));
        }
        finally
        {
            desk.Close();
            main.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task EmiDeskWindowClosingStopsFxSweepTimer() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
        var desk = new EmiDeskWindow();
        DispatcherTimer? timer = null;
        try
        {
            desk.RunSummon();
            timer = PrivateField<DispatcherTimer>(desk, "_fxSweepTimer");
            Assert.NotNull(timer);
            Assert.True(timer!.IsEnabled);
            desk.Close();
            Assert.False(timer.IsEnabled);
            Assert.Null(PrivateField<DispatcherTimer>(desk, "_fxSweepTimer"));
        }
        finally
        {
            timer?.Stop();
            desk.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task CornerGifWindowClosingStopsApplyDebounceTimer() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
        var oldSettings = CoreSettings.ServiceProvider;
        var oldRefresh = CoreCornerGif.RefreshHandler;
        UsePrivateSettings();
        var refreshed = new List<int>();
        CoreCornerGif.RefreshHandler = refreshed.Add;
        var win = new CornerGifWindow();
        DispatcherTimer? timer = null;
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            var slider = win.GetVisualDescendants().OfType<Slider>().First();
            slider.Value = slider.Value == 200 ? 250 : 200;
            timer = PrivateField<DispatcherTimer>(win, "_applyDebounce");
            Assert.NotNull(timer);
            Assert.True(timer!.IsEnabled);
            Assert.Empty(refreshed);
            win.Close();
            Assert.False(timer.IsEnabled);
            // WPF's debounce still fired after close: the last drag is applied, not dropped.
            Assert.Equal(new[] { 0 }, refreshed);
        }
        finally
        {
            timer?.Stop();
            win.Close();
            CoreCornerGif.RefreshHandler = oldRefresh;
            CoreSettings.ServiceProvider = oldSettings;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task LayeredAudioWindowClosingStopsSaveDebounceTimer() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
        var oldSettings = CoreSettings.ServiceProvider;
        var settings = UsePrivateSettings();
        var win = new LayeredAudioWindow();
        DispatcherTimer? timer = null;
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            var slider = win.FindControl<Slider>("SliderMaster")!;
            slider.Value = slider.Value == 50 ? 60 : 50;
            timer = PrivateField<DispatcherTimer>(win, "_saveDebounce");
            Assert.NotNull(timer);
            Assert.True(timer!.IsEnabled);
            Assert.False(settings.HasPendingSave);
            win.Close();
            Assert.False(timer.IsEnabled);
            // The pending debounced save is handed to the settings service, not dropped.
            Assert.True(settings.HasPendingSave);
        }
        finally
        {
            timer?.Stop();
            win.Close();
            CoreSettings.ServiceProvider = oldSettings;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task WebcamLoadingSplashClosingReleasesErrorHoldTimer() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        LifecycleTestPump.Setup();
        var weak = OpenAndCloseSplashWithError();
        await LifecycleTestPump.UntilAsync(() => !weak.IsAlive,
            "WebcamLoadingSplash error hold timer still roots closed window.",
            collect: true, timeout: TimeSpan.FromMilliseconds(800));
    });

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenAndCloseSplashWithError()
    {
        var splash = new WebcamLoadingSplash();
        splash.Show();
        splash.ShowErrorAndClose("camera error");
        splash.Close();
        return new WeakReference(splash);
    }

    [Fact]
    public Task BubbleCountResultWindowClosingReleasesCompletionTimer() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        LifecycleTestPump.Setup();
        var oldSettings = CoreSettings.ServiceProvider;
        UsePrivateSettings();
        try
        {
            var weak = OpenAndCloseBubbleResultAfterCorrectAnswer();
            await LifecycleTestPump.UntilAsync(() => !weak.IsAlive,
                "BubbleCountResultWindow completion delay timer still roots closed window.",
                collect: true, timeout: TimeSpan.FromMilliseconds(800));
        }
        finally { CoreSettings.ServiceProvider = oldSettings; }
    });

    [Fact]
    public Task BubbleCountResultForceCloseAllCancelsPendingSuccess() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
        var oldSettings = CoreSettings.ServiceProvider;
        UsePrivateSettings();
        var results = new List<bool>();
        var win = new BubbleCountResultWindow(42, false, results.Add);
        DispatcherTimer? timer = null;
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            win.FindControl<TextBox>("TxtAnswer")!.Text = "42";
            win.FindControl<Button>("BtnSubmit")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            timer = PrivateField<DispatcherTimer>(win, "_completeDelayTimer");
            Assert.True(timer!.IsEnabled);
            // Panic inside the 2 s success delay must not report the game done afterwards.
            BubbleCountResultWindow.ForceCloseAll();
            Assert.False(timer.IsEnabled);
            Assert.Empty(results);
        }
        finally
        {
            timer?.Stop();
            win.Close();
            CoreSettings.ServiceProvider = oldSettings;
        }
        return Task.CompletedTask;
    });

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenAndCloseBubbleResultAfterCorrectAnswer()
    {
        var win = new BubbleCountResultWindow(42, false, _ => { });
        win.Show();
        Dispatcher.UIThread.RunJobs();
        win.FindControl<TextBox>("TxtAnswer")!.Text = "42";
        win.FindControl<Button>("BtnSubmit")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        win.Close();
        return new WeakReference(win);
    }
}
