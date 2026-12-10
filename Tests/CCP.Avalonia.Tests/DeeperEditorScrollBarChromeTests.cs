using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Models.Deeper;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class DeeperEditorScrollBarChromeTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private static ScrollBar Bar(ScrollViewer viewer, string name) =>
        viewer.GetVisualDescendants().OfType<ScrollBar>()
            .Single(b => b.Name == name && b.TemplatedParent == viewer);

    /// <summary>The chrome is merged from the one shared DeeperScrollBarTheme.axaml into the window's
    /// OWN resources (implicit ScrollBar key included), never defined twice.</summary>
    private static void AssertWindowCarriesTheTheme(Window window)
    {
        Assert.True(window.Resources.TryGetResource("DeeperScrollBarRepeat", null, out var repeat));
        Assert.IsType<ControlTheme>(repeat);
        Assert.True(window.Resources.TryGetResource("DeeperScrollBarThumb", null, out var thumb));
        Assert.IsType<ControlTheme>(thumb);
        Assert.True(window.Resources.TryGetResource(typeof(ScrollBar), null, out var bar));
        Assert.IsType<ControlTheme>(bar);
    }

    private static void SaveStill(Window window, string name)
    {
        if (System.Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        System.IO.Directory.CreateDirectory(dir);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(System.IO.Path.Combine(dir, name));
    }

    private static void AssertHoverAndPressOpacity(Window host, Thumb thumb, Border bd, object expectedBrush)
    {
        Assert.Same(expectedBrush, bd.Background);
        Assert.Equal(0.55, bd.Opacity, 3);

        var center = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), host)!.Value;
        host.MouseMove(center);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(expectedBrush, bd.Background);
        Assert.Equal(0.80, bd.Opacity, 3);

        host.MouseDown(center, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(expectedBrush, bd.Background);
        Assert.Equal(1.0, bd.Opacity, 3);

        host.MouseUp(center, MouseButton.Left);
        host.MouseMove(new Point(0, 0));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0.55, bd.Opacity, 3);
    }

    [Fact]
    public Task VerticalAndHorizontalScrollBarsUseDeeperAccentChrome() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var editor = new DeeperEditorWindow(new Enhancement { MediaSource = "*" }, null);
        try
        {
            editor.Show();

            var inspector = editor.FindControl<ScrollViewer>("InspectorScroll")!;
            if (inspector.Content is Panel inspectorPanel)
                inspectorPanel.Children.Add(new Border { Height = 2000 });

            var timelineScroll = editor.FindControl<ScrollViewer>("TimelineScroll")!;
            var timelineCanvas = editor.FindControl<Canvas>("TimelineCanvas")!;
            timelineCanvas.Width = 4000;

            Dispatcher.UIThread.RunJobs();
            editor.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            AssertWindowCarriesTheTheme(editor);
            SaveStill(editor, "deeper-editor-scrollbar.png");

            var accentBrush = editor.FindResource("DeeperAccentBrush")!;
            var trackBrush = editor.FindResource("DeeperLaneSeparatorBrush")!;

            var vBar = Bar(inspector, "PART_VerticalScrollBar");
            vBar.ApplyTemplate();
            Assert.Equal(8, vBar.Bounds.Width);
            Assert.Equal(Brushes.Transparent, vBar.Background);

            var vTrackBg = vBar.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "TrackBg");
            Assert.Same(trackBrush, vTrackBg.Background);
            Assert.Equal(new CornerRadius(4), vTrackBg.CornerRadius);
            Assert.Equal(0.4, vTrackBg.Opacity, 3);
            Assert.Equal(new Thickness(1), vTrackBg.Margin);

            var vTrack = vBar.GetVisualDescendants().OfType<Track>().Single(t => t.Name == "PART_Track");
            Assert.True(vTrack.IsDirectionReversed);

            var vLineUp = vBar.GetVisualDescendants().OfType<RepeatButton>().Single(b => b.Name == "PART_LineUpButton");
            var vLineDown = vBar.GetVisualDescendants().OfType<RepeatButton>().Single(b => b.Name == "PART_LineDownButton");
            Assert.False(vLineUp.Focusable);
            Assert.False(vLineUp.IsTabStop);
            Assert.False(vLineDown.Focusable);
            Assert.False(vLineDown.IsTabStop);

            var vThumb = vBar.GetVisualDescendants().OfType<Thumb>().Single(t => t.Name == "ThumbElement");
            Assert.Equal(6, vThumb.MinWidth);
            Assert.Equal(30, vThumb.MinHeight);
            Assert.Equal("Hand", vThumb.Cursor?.ToString());
            var vBd = vThumb.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Bd");
            Assert.Equal(new CornerRadius(4), vBd.CornerRadius);
            AssertHoverAndPressOpacity(editor, vThumb, vBd, accentBrush);

            vBar.IsEnabled = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0.15, vTrackBg.Opacity, 3);
            vBar.IsEnabled = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0.4, vTrackBg.Opacity, 3);

            var beforeY = inspector.Offset.Y;
            vLineDown.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(beforeY + inspector.SmallChange.Height, inspector.Offset.Y);

            var hBar = Bar(timelineScroll, "PART_HorizontalScrollBar");
            hBar.ApplyTemplate();
            Assert.Equal(8, hBar.Bounds.Height);

            var hTrackBg = hBar.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "TrackBg");
            Assert.Same(trackBrush, hTrackBg.Background);
            Assert.Equal(new CornerRadius(4), hTrackBg.CornerRadius);
            Assert.Equal(0.4, hTrackBg.Opacity, 3);
            Assert.Equal(new Thickness(1), hTrackBg.Margin);

            var hTrack = hBar.GetVisualDescendants().OfType<Track>().Single(t => t.Name == "PART_Track");
            Assert.False(hTrack.IsDirectionReversed);

            var hThumb = hBar.GetVisualDescendants().OfType<Thumb>().Single(t => t.Name == "ThumbElement");
            Assert.Equal(30, hThumb.MinWidth);
            Assert.Equal(6, hThumb.MinHeight);
            Assert.Equal("Hand", hThumb.Cursor?.ToString());
            var hBd = hThumb.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Bd");
            Assert.Equal(new CornerRadius(4), hBd.CornerRadius);
            AssertHoverAndPressOpacity(editor, hThumb, hBd, accentBrush);

            var beforeX = timelineScroll.Offset.X;
            var hLineDown = hBar.GetVisualDescendants().OfType<RepeatButton>().Single(b => b.Name == "PART_LineDownButton");
            hLineDown.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(beforeX + timelineScroll.SmallChange.Width, timelineScroll.Offset.X);
        }
        finally { editor.ForceClose(); }
        return Task.CompletedTask;
    });

    /// <summary>WPF EnhancementPlayerWindow.xaml:62-130 re-skins the player's ScrollBars exactly as the
    /// editor's; this head used to leave the player on the Fluent bar.</summary>
    [Fact]
    public Task PlayerEventLogScrollBarUsesDeeperAccentChrome() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var player = new EnhancementPlayerWindow(null, null);
        try
        {
            player.Show();
            var events = player.FindControl<ScrollViewer>("EventScroll")!;
            for (Visual? v = events; v is not null && v != player; v = v.GetVisualParent())
                if (v is Control c) c.IsVisible = true;
            events.Content = new Border { Height = 2000 };
            Dispatcher.UIThread.RunJobs();
            player.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            AssertWindowCarriesTheTheme(player);
            var accentBrush = player.FindResource("DeeperAccentBrush")!;
            var trackBrush = player.FindResource("DeeperLaneSeparatorBrush")!;

            var vBar = Bar(events, "PART_VerticalScrollBar");
            vBar.ApplyTemplate();
            Assert.Equal(8, vBar.Bounds.Width);
            var trackBg = vBar.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "TrackBg");
            Assert.Same(trackBrush, trackBg.Background);
            Assert.Equal(0.4, trackBg.Opacity, 3);
            Assert.True(vBar.GetVisualDescendants().OfType<Track>().Single(t => t.Name == "PART_Track").IsDirectionReversed);

            var thumb = vBar.GetVisualDescendants().OfType<Thumb>().Single(t => t.Name == "ThumbElement");
            Assert.Equal(6, thumb.MinWidth);
            Assert.Equal(30, thumb.MinHeight);
            var bd = thumb.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "Bd");
            Assert.Equal(new CornerRadius(4), bd.CornerRadius);
            SaveStill(player, "deeper-player-scrollbar.png");
            AssertHoverAndPressOpacity(player, thumb, bd, accentBrush);
        }
        finally { player.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task DeeperScrollBarThemeDoesNotLeakOutsideEditorWindow() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var viewer = new ScrollViewer
        {
            Height = 200,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new Border { Height = 2000 },
        };
        var host = new Window { Width = 300, Height = 250, Content = viewer };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            var bar = Bar(viewer, "PART_VerticalScrollBar");
            var trackBg = bar.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "TrackBg");
            var thumb = bar.GetVisualDescendants().OfType<Thumb>().Single(t => t.Name == "ThumbElement");
            Assert.Same(host.FindResource("PanelAccentBrush"), trackBg.Background);
            Assert.Equal(0.2, trackBg.Opacity, 3);
            Assert.Same(host.FindResource("PanelAccentHoverBrush"), thumb.Background);
        }
        finally { host.Close(); }
        return Task.CompletedTask;
    });
}
