using System;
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

    [Fact]
    public Task LauncherWindowClosingUnlinksPanelClosed() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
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
            win.Close();
            Assert.False(timer.IsEnabled);
        }
        finally
        {
            timer?.Stop();
            win.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task LayeredAudioWindowClosingStopsSaveDebounceTimer() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        LifecycleTestPump.Setup();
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
            win.Close();
            Assert.False(timer.IsEnabled);
        }
        finally
        {
            timer?.Stop();
            win.Close();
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
        var weak = OpenAndCloseBubbleResultAfterCorrectAnswer();
        await LifecycleTestPump.UntilAsync(() => !weak.IsAlive,
            "BubbleCountResultWindow completion delay timer still roots closed window.",
            collect: true, timeout: TimeSpan.FromMilliseconds(800));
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
