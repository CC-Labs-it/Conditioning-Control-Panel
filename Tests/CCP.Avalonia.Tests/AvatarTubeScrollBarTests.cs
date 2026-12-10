using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// WPF AvatarTubeWindow.xaml:31-80 (TinyPinkScrollBar / TinyPinkScrollViewer, used at :137 and :231): the speech
/// bubble and the chat log scroll with a 6 px bar on the panel colour and a pink thumb of radius 3, beside the text
/// with a 4 px gap, shown only while the text overflows and with no hover look. Stills go to CCP_TEST_EVIDENCE_DIR.
/// </summary>
public sealed class AvatarTubeScrollBarTests
{
    private const string Long = "I'm right here, sweetie. Just say the word and I will keep talking, because a long line is "
        + "exactly what this bubble has to scroll through, slowly, softly, one sentence after another until the end. ";

    [Fact]
    public Task The_speech_bubble_scrolls_on_the_tiny_pink_bar() => Run((main, tube) =>
    {
        Say(tube, string.Concat(Enumerable.Repeat(Long, 6)));
        var bubble = tube.BubbleWindow!;
        var scroller = tube.FindControl<ScrollViewer>("SpeechScroller")!;
        Layout(bubble);
        var bar = VerticalBar(scroller);
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height);
        Save(bubble, "tube-speech-scrollbar.png");
        Assert.True(bar.IsVisible);
        AssertTinyPink(scroller, bar);

        // scrolled to the end the thumb sits at the bottom of its 6 px track
        scroller.Offset = new Vector(0, scroller.Extent.Height);
        Layout(bubble);
        var thumb = bar.GetVisualDescendants().OfType<Thumb>().Single();
        var bottom = thumb.TranslatePoint(new Point(0, thumb.Bounds.Height), bar)!.Value.Y;
        Assert.InRange(bottom, bar.Bounds.Height - 1.5, bar.Bounds.Height + 1.5);   // within layout rounding

        Say(tube, "Hi.");
        Layout(bubble);
        Assert.False(bar.IsVisible);                         // short line: no bar (WPF Auto)
    });

    /// <summary>A priority line, typed out to its end by hand (the typing tick is the test's to step).</summary>
    private static void Say(AvatarTubeWindow tube, string text)
    {
        tube.GigglePriority(text, playSound: false, aiGenerated: false);
        Dispatcher.UIThread.RunJobs();
        for (int i = 0; i < 100_000 && tube.TypewriterFrame is { } step; i++) step();
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public Task The_chat_log_scrolls_on_the_same_bar() => Run((main, tube) =>
    {
        tube.ChatHistory.Clear();
        for (int i = 0; i < 24; i++)
            tube.ChatHistory.Add(new ChatMessage { Text = i % 2 == 0 ? "are you there?" : Long, IsUser = i % 2 == 0 });
        tube.ShowChatHistory();
        Dispatcher.UIThread.RunJobs();
        var bubble = tube.BubbleWindow!;
        Layout(bubble);
        var scroller = tube.FindControl<ScrollViewer>("ChatHistoryScroller")!;
        Save(bubble, "tube-chat-scrollbar.png");
        var bar = VerticalBar(scroller);
        Assert.True(bar.IsVisible);
        AssertTinyPink(scroller, bar);
    });

    private static void AssertTinyPink(ScrollViewer scroller, ScrollBar bar)
    {
        var app = Application.Current!;
        Assert.Equal(6, bar.Bounds.Width, 1);
        Assert.True(app.TryGetResource("PanelBgBrush", null, out var panel));
        Assert.True(app.TryGetResource("PinkBrush", null, out var pink));
        Assert.Equal(((ISolidColorBrush)panel!).Color, ((ISolidColorBrush)bar.Background!).Color);
        var thumb = bar.GetVisualDescendants().OfType<Thumb>().Single();
        var face = thumb.GetVisualDescendants().OfType<Border>().First();
        Assert.Equal(((ISolidColorBrush)pink!).Color, ((ISolidColorBrush)face.Background!).Color);
        Assert.Equal(new CornerRadius(3), face.CornerRadius);
        Assert.True(thumb.Bounds.Height < bar.Bounds.Height);    // a thumb, not a full-height fill
        // no line buttons, no hover or press look (WPF's template has no triggers)
        Assert.Empty(bar.GetVisualDescendants().OfType<RepeatButton>());
        ((IPseudoClasses)thumb.Classes).Set(":pointerover", true);
        ((IPseudoClasses)thumb.Classes).Set(":pressed", true);
        ((IPseudoClasses)bar.Classes).Set(":pointerover", true);
        Assert.Equal(((ISolidColorBrush)pink).Color, ((ISolidColorBrush)face.Background!).Color);
        Assert.Equal(6, bar.Width);
        // the bar sits beside the text, never over it: content column ends 4 px before the bar
        var presenter = scroller.GetVisualDescendants().OfType<ScrollContentPresenter>().Single();
        var presenterRight = presenter.TranslatePoint(new Point(presenter.Bounds.Width, 0), scroller)!.Value.X;
        var barLeft = bar.TranslatePoint(new Point(0, 0), scroller)!.Value.X;
        Assert.Equal(4, barLeft - presenterRight, 1);
    }

    private static ScrollBar VerticalBar(ScrollViewer scroller) =>
        scroller.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Name == "PART_VerticalScrollBar");

    private static void Layout(Window w)
    {
        for (int i = 0; i < 3; i++) { w.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }

    private static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        HeadlessRendering.RenderLiveTree(window);
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name));
    }

    private static Task Run(Action<Window, AvatarTubeWindow> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var settingsDir = Path.Combine(Path.GetTempPath(), "ccp-tube-scrollbar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(settingsDir);
        var service = new SettingsService(Path.Combine(settingsDir, "settings.json"));
        CoreSettings.ServiceProvider = () => service;
        CoreSettings.Current.AvatarTubeDetached = false;
        var main = new Window { Width = 1000, Height = 700, Position = new PixelPoint(2000, 200) };
        AvatarTubeWindow? tube = null;
        try
        {
            main.Show();
            tube = new AvatarTubeWindow(main);
            tube.Show();
            Dispatcher.UIThread.RunJobs();
            body(main, tube);
        }
        finally
        {
            tube?.Close();
            main.Close();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = null;
            try { Directory.Delete(settingsDir, recursive: true); } catch { }
        }
        return Task.CompletedTask;
    });
}
