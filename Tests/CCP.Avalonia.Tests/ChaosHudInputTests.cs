using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class ChaosHudInputTests
{
    // Side switches persist ChaosHudOnRight, so each test writes to its own settings file.
    private static void WithPrivateSettings(Action body)
    {
        var root = Directory.CreateTempSubdirectory("ccp-hud-input");
        var provider = CoreSettings.ServiceProvider;
        var service = new SettingsService(Path.Combine(root.FullName, "settings.json"));
        try
        {
            CoreSettings.ServiceProvider = () => service;
            CoreSettings.Current.ChaosHudOnRight = false;
            body();
        }
        finally
        {
            CoreSettings.ServiceProvider = provider;
            try { root.Delete(true); } catch (IOException) { }
        }
    }
    private static Point CenterInWindow(Control target, Window window)
    {
        window.UpdateLayout();
        HeadlessInput.RenderLiveTree(window);
        var center = new Point(target.Bounds.Width / 2, target.Bounds.Height / 2);
        return target.TranslatePoint(center, window)!.Value;
    }

    private static bool MousePress(Window window, Control target, MouseButton button)
    {
        var at = CenterInWindow(target, window);
        var handledStates = new List<bool>();
        void Observe(object? sender, PointerPressedEventArgs e) => handledStates.Add(e.Handled);
        window.AddHandler(InputElement.PointerPressedEvent, Observe, RoutingStrategies.Bubble, handledEventsToo: true);
        try
        {
            window.MouseDown(at, button);
            window.MouseUp(at, button);
            Dispatcher.UIThread.RunJobs();
            return Assert.Single(handledStates);
        }
        finally
        {
            window.RemoveHandler(InputElement.PointerPressedEvent, (EventHandler<PointerPressedEventArgs>)Observe);
        }
    }

    private static bool ChordedNonLeftPress(Window window, Control target, RawInputModifiers modifiers, PointerUpdateKind kind)
    {
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var args = new PointerPressedEventArgs(
            target,
            pointer,
            window,
            new Point(target.Bounds.Width / 2, target.Bounds.Height / 2),
            0,
            new PointerPointProperties(modifiers, kind),
            KeyModifiers.None);
        target.RaiseEvent(args);
        return args.Handled;
    }

    [Fact]
    public Task PocketTileIgnoresChordedNonLeftPresses() => ChaosLoadoutSidebarTests.InPreview((_, hud, id) =>
    {
        hud.UpdateLayout();
        var tile = hud.GetVisualDescendants().OfType<Grid>().First(g =>
            g.DataContext is ChaosSidebarBoon && Equals(g.Tag, id) && g.Width == 57);

        Assert.False(ChordedNonLeftPress(hud, tile,
            RawInputModifiers.LeftMouseButton | RawInputModifiers.RightMouseButton,
            PointerUpdateKind.RightButtonPressed));
        Assert.True(ChaosMeta.IsBoonActive(id));
        Assert.False(ChordedNonLeftPress(hud, tile,
            RawInputModifiers.LeftMouseButton | RawInputModifiers.MiddleMouseButton,
            PointerUpdateKind.MiddleButtonPressed));
        Assert.True(ChaosMeta.IsBoonActive(id));
    });

    [Fact]
    public Task StripExpandsOnlyOnLeftMouseButtonAndLeavesEventUnhandled() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        WithPrivateSettings(() =>
        {
            var hud = new ChaosHudWindow(new ChaosRunState(new ChaosRunConfig()));
            try
            {
                hud.Show();
                var strip = hud.FindControl<Border>("Strip")!;
                var panel = hud.FindControl<Border>("Panel")!;
                var score = hud.FindControl<TextBlock>("TxtStripScore")!;

                Assert.True(strip.IsVisible);
                Assert.False(panel.IsVisible);

                Assert.False(MousePress(hud, score, MouseButton.Right));
                Assert.False(panel.IsVisible);
                Assert.True(strip.IsVisible);

                Assert.False(MousePress(hud, score, MouseButton.Middle));
                Assert.False(panel.IsVisible);
                Assert.True(strip.IsVisible);

                Assert.False(ChordedNonLeftPress(hud, strip,
                    RawInputModifiers.LeftMouseButton | RawInputModifiers.RightMouseButton,
                    PointerUpdateKind.RightButtonPressed));
                Assert.False(panel.IsVisible);
                Assert.True(strip.IsVisible);

                Assert.False(ChordedNonLeftPress(hud, strip,
                    RawInputModifiers.LeftMouseButton | RawInputModifiers.MiddleMouseButton,
                    PointerUpdateKind.MiddleButtonPressed));
                Assert.False(panel.IsVisible);
                Assert.True(strip.IsVisible);

                // WPF Strip_Click expands without setting e.Handled.
                Assert.False(MousePress(hud, score, MouseButton.Left));
                Assert.True(panel.IsVisible);
                Assert.False(strip.IsVisible);
            }
            finally { hud.Close(); }
        });
        return Task.CompletedTask;
    });

    [Fact]
    public Task StripSideSwitchRespondsOnlyToLeftButtonWithWpfHandledSemantics() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        WithPrivateSettings(() =>
        {
            var hud = new ChaosHudWindow(new ChaosRunState(new ChaosRunConfig()));
            try
            {
                hud.Show();
                var strip = hud.FindControl<Border>("Strip")!;
                var panel = hud.FindControl<Border>("Panel")!;
                var sideLeft = hud.FindControl<Border>("SideLeftBtn")!;
                var sideRight = hud.FindControl<Border>("SideRightBtn")!;

                // Non-left presses on SideRightBtn must neither switch, expand, nor set Handled.
                Assert.False(MousePress(hud, sideRight, MouseButton.Right));
                Assert.False(MousePress(hud, sideRight, MouseButton.Middle));
                Assert.False(ChordedNonLeftPress(hud, sideRight,
                    RawInputModifiers.LeftMouseButton | RawInputModifiers.RightMouseButton,
                    PointerUpdateKind.RightButtonPressed));
                Assert.Equal(HorizontalAlignment.Left, strip.HorizontalAlignment);
                Assert.False(CoreSettings.Current.ChaosHudOnRight);
                Assert.False(panel.IsVisible);

                // Left press on the already-active side still sets Handled so Strip_Click does not expand.
                Assert.True(MousePress(hud, sideLeft, MouseButton.Left));
                Assert.Equal(HorizontalAlignment.Left, strip.HorizontalAlignment);
                Assert.False(panel.IsVisible);

                // Left press on SideRightBtn switches right, persists, handles the event, and keeps strip collapsed.
                Assert.True(MousePress(hud, sideRight, MouseButton.Left));
                Assert.Equal(HorizontalAlignment.Right, strip.HorizontalAlignment);
                Assert.Equal(HorizontalAlignment.Right, panel.HorizontalAlignment);
                Assert.True(CoreSettings.Current.ChaosHudOnRight);
                Assert.False(panel.IsVisible);

                // Non-left presses on SideLeftBtn must neither switch back, expand, nor set Handled.
                Assert.False(MousePress(hud, sideLeft, MouseButton.Right));
                Assert.False(MousePress(hud, sideLeft, MouseButton.Middle));
                Assert.False(ChordedNonLeftPress(hud, sideLeft,
                    RawInputModifiers.LeftMouseButton | RawInputModifiers.MiddleMouseButton,
                    PointerUpdateKind.MiddleButtonPressed));
                Assert.Equal(HorizontalAlignment.Right, strip.HorizontalAlignment);
                Assert.True(CoreSettings.Current.ChaosHudOnRight);
                Assert.False(panel.IsVisible);

                // Left press on SideLeftBtn switches back left and keeps strip collapsed.
                Assert.True(MousePress(hud, sideLeft, MouseButton.Left));
                Assert.Equal(HorizontalAlignment.Left, strip.HorizontalAlignment);
                Assert.Equal(HorizontalAlignment.Left, panel.HorizontalAlignment);
                Assert.False(CoreSettings.Current.ChaosHudOnRight);
                Assert.False(panel.IsVisible);
            }
            finally { hud.Close(); }
        });
        return Task.CompletedTask;
    });

    [Fact]
    public Task ExpandedPanelSideSwitchRespondsOnlyToLeftButtonWithWpfHandledSemantics() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        WithPrivateSettings(() =>
        {
            var hud = new ChaosHudWindow();
            try
            {
                hud.Show();
                var panel = hud.FindControl<Border>("Panel")!;
                var sideLeft2 = hud.FindControl<Border>("SideLeftBtn2")!;
                var sideRight2 = hud.FindControl<Border>("SideRightBtn2")!;

                Assert.True(panel.IsVisible);

                // Non-left presses on SideRightBtn2 must neither switch nor set Handled.
                Assert.False(MousePress(hud, sideRight2, MouseButton.Right));
                Assert.False(MousePress(hud, sideRight2, MouseButton.Middle));
                Assert.False(ChordedNonLeftPress(hud, sideRight2,
                    RawInputModifiers.LeftMouseButton | RawInputModifiers.RightMouseButton,
                    PointerUpdateKind.RightButtonPressed));
                Assert.Equal(HorizontalAlignment.Left, panel.HorizontalAlignment);
                Assert.False(CoreSettings.Current.ChaosHudOnRight);

                // Left press on already-active SideLeftBtn2 still marks Handled.
                Assert.True(MousePress(hud, sideLeft2, MouseButton.Left));
                Assert.Equal(HorizontalAlignment.Left, panel.HorizontalAlignment);

                // Left press on SideRightBtn2 switches right and marks Handled.
                Assert.True(MousePress(hud, sideRight2, MouseButton.Left));
                Assert.Equal(HorizontalAlignment.Right, panel.HorizontalAlignment);
                Assert.True(CoreSettings.Current.ChaosHudOnRight);

                // Non-left presses on SideLeftBtn2 must neither switch back nor set Handled.
                Assert.False(MousePress(hud, sideLeft2, MouseButton.Right));
                Assert.False(MousePress(hud, sideLeft2, MouseButton.Middle));
                Assert.Equal(HorizontalAlignment.Right, panel.HorizontalAlignment);
                Assert.True(CoreSettings.Current.ChaosHudOnRight);

                // Left press on SideLeftBtn2 switches back left and marks Handled.
                Assert.True(MousePress(hud, sideLeft2, MouseButton.Left));
                Assert.Equal(HorizontalAlignment.Left, panel.HorizontalAlignment);
                Assert.False(CoreSettings.Current.ChaosHudOnRight);
            }
            finally { hud.Close(); }
        });
        return Task.CompletedTask;
    });
}
