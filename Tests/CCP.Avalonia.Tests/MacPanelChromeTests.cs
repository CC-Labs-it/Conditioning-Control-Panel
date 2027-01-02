using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class MacPanelChromeTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    [Fact]
    public Task AReplacedOrMissingDockMenuIsNotARouteBack() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var installed = new NativeMenu();
        Assert.True(MacPanelChrome.OwnsMenu(installed, installed));
        Assert.False(MacPanelChrome.OwnsMenu(installed, new NativeMenu()));
        Assert.False(MacPanelChrome.OwnsMenu(installed, null));
        Assert.False(MacPanelChrome.OwnsMenu(null, null));
        return Task.CompletedTask;
    });

    [Fact]
    public Task MovesOnlyTheOriginalWindowButtonsAndKeepsTheTitle() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var left = new StackPanel();
        var right = new StackPanel();
        var title = new TextBlock();
        var report = new Button();
        var close = new Button();
        var minimize = new Button();
        var maximize = new Button();
        left.Children.Add(title);
        right.Children.Add(report);
        right.Children.Add(minimize);
        right.Children.Add(maximize);
        right.Children.Add(close);
        Assert.True(MacPanelChrome.Arrange(left, right, close, minimize, maximize));
        Assert.Same(close, left.Children[0]);
        Assert.Same(minimize, left.Children[1]);
        Assert.Same(maximize, left.Children[2]);
        Assert.Same(title, left.Children[3]);
        Assert.Same(report, Assert.Single(right.Children));
        Assert.False(MacPanelChrome.Arrange(left, right, close, minimize, maximize));
        Assert.Equal(4, left.Children.Count);
        return Task.CompletedTask;
    });

    [Fact]
    public Task NativeCommandsArePanelLocalAndDoNotFireForDetachedButtons() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        int calls = 0;
        var target = new Button();
        target.Click += (_, _) => calls++;
        var close = MacPanelChrome.ActionItem("titlebar_close_tip", target, Key.W);
        var minimize = MacPanelChrome.ActionItem("titlebar_minimize_tip", target, Key.M);
        Assert.Equal(Key.W, close.Gesture!.Key);
        Assert.Equal(Key.M, minimize.Gesture!.Key);
        Assert.Equal(KeyModifiers.Meta, close.Gesture.KeyModifiers);
        Assert.Equal(KeyModifiers.Meta, minimize.Gesture.KeyModifiers);
        Assert.False(MacPanelChrome.CanUse(target));
        close.Command!.Execute(null);
        minimize.Command!.Execute(null);
        Assert.Equal(0, calls);
        return Task.CompletedTask;
    });
}
