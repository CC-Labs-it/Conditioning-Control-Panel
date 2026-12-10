using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Desk run 1210 item 6 (lane zdesk1): a wheel notch moves a plain ScrollViewer 48 DIP, WPF's
/// ScrollViewer._mouseWheelDelta, where Avalonia's presenter moves 50; whatever else moves a viewer is left alone.</summary>
public sealed class WpfWheelStepTests
{
    private static PointerWheelEventArgs Wheel(Control source, Window root, Vector delta, KeyModifiers mods = KeyModifiers.None) =>
        new(source, new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true), root, default, 0, default, mods, delta);

    private static Task Run(System.Action<Window, ScrollViewer, Border> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        WpfWheelStep.Install();   // App.Initialize installs it; idempotent
        var row = new Border { Height = 40, Width = 2000 };
        var content = new StackPanel { Children = { row, new Border { Height = 960, Width = 10 } } };
        var viewer = new ScrollViewer { Content = content, Height = 200, Width = 300, HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
        var window = new Window { Content = viewer, Width = 400, Height = 300 };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            body(window, viewer, row);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_notch_moves_48_dip_down_and_up_and_stops_at_the_ends() => Run((window, viewer, row) =>
    {
        Assert.Equal(1000, viewer.Extent.Height, 3);
        var down = Wheel(row, window, new Vector(0, -1));
        row.RaiseEvent(down);
        Assert.True(down.Handled);
        Assert.Equal(48, viewer.Offset.Y, 6);
        row.RaiseEvent(Wheel(row, window, new Vector(0, -1)));
        Assert.Equal(96, viewer.Offset.Y, 6);
        row.RaiseEvent(Wheel(row, window, new Vector(0, 1)));
        Assert.Equal(48, viewer.Offset.Y, 6);
        row.RaiseEvent(Wheel(row, window, new Vector(0, 1)));
        row.RaiseEvent(Wheel(row, window, new Vector(0, 1)));
        Assert.Equal(0, viewer.Offset.Y, 6);

        double max = viewer.Extent.Height - viewer.Viewport.Height;
        viewer.Offset = new Vector(0, max - 10);
        row.RaiseEvent(Wheel(row, window, new Vector(0, -1)));
        Assert.Equal(max, viewer.Offset.Y, 6);   // clamped, as WPF's SetVerticalOffset

        // A touchpad's fraction of a notch moves that fraction of the step (WPF moves 48 per message; kept on purpose).
        viewer.Offset = default;
        row.RaiseEvent(Wheel(row, window, new Vector(0, -0.25)));
        Assert.Equal(12, viewer.Offset.Y, 6);
    });

    [Fact]
    public Task Shift_wheel_moves_sideways_48_dip() => Run((window, viewer, row) =>
    {
        Assert.True(viewer.Extent.Width > viewer.Viewport.Width);
        row.RaiseEvent(Wheel(row, window, new Vector(0, -1), KeyModifiers.Shift));
        Assert.Equal(48, viewer.Offset.X, 6);
        Assert.Equal(0, viewer.Offset.Y, 6);
    });

    [Fact]
    public Task A_handler_that_moves_the_viewer_its_own_way_is_left_alone() => Run((window, viewer, row) =>
    {
        // Helpers/ParentWheel, KeywordTriggersPanel and the Deeper timeline move a viewer by 120 a notch on the way
        // down and take the notch: the presenter's own step never runs and the 120 stands.
        void Custom(object? s, PointerWheelEventArgs e) { viewer.Offset = viewer.Offset.WithY(viewer.Offset.Y - e.Delta.Y * 120); e.Handled = true; }
        row.AddHandler(InputElement.PointerWheelChangedEvent, Custom, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        row.RaiseEvent(Wheel(row, window, new Vector(0, -1)));
        Assert.Equal(120, viewer.Offset.Y, 6);
        row.RemoveHandler(InputElement.PointerWheelChangedEvent, Custom);
        row.RaiseEvent(Wheel(row, window, new Vector(0, -1)));
        Assert.Equal(168, viewer.Offset.Y, 6);
    });

    [Fact]
    public void The_step_is_wpfs_constant_and_avalonias_arithmetic()
    {
        Assert.Equal(48, WpfWheelStep.WpfStep);   // dotnet/wpf ScrollViewer._mouseWheelDelta
        var extent = new Size(300, 1000);
        var viewport = new Size(300, 200);
        Assert.Equal(new Vector(0, 48), WpfWheelStep.Step(default, new Vector(0, -1), extent, viewport, 48));
        Assert.Equal(new Vector(0, 800), WpfWheelStep.Step(new Vector(0, 790), new Vector(0, -1), extent, viewport, 48));
        Assert.Equal(new Vector(0, 0), WpfWheelStep.Step(new Vector(0, 10), new Vector(0, 1), extent, viewport, 48));
    }
}
