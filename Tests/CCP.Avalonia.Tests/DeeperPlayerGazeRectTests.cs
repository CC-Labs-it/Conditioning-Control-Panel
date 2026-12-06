using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Services.Deeper;
using Xunit;

namespace CCP.Avalonia.Tests;

// WPF BrowserVideoTimeSource.cs:75,109,206: the player's engine maps the polled video element rect
// through the browser's screen rect, so gaze target/avoid rules have a video to hit.
public class DeeperPlayerGazeRectTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;

    private static IPlaybackTimeSource Source(EnhancementPlayerWindow player)
        => (IPlaybackTimeSource)Activator.CreateInstance(
            typeof(EnhancementPlayerWindow).GetNestedType("PlayerTimeSource", BindingFlags.NonPublic)!,
            Flags, null, new object[] { player }, null)!;

    [Fact]
    public Task VideoPollGivesTheEngineTheVideoScreenRect() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var player = new EnhancementPlayerWindow(null, null);
        try
        {
            player.Show();
            var host = player.FindControl<WebHost>("VideoBrowser")!;
            host.ScriptInvoker = _ => Task.FromResult<string?>("1|42|1|0.25|0.5|0.5|0.25");
            typeof(EnhancementPlayerWindow).GetMethod("LoadLocalVideo", Flags)!
                .Invoke(player, new object[] { Path.Combine(Path.GetTempPath(), "gaze.mp4") });
            player.UpdateLayout();
            Assert.True(host.Bounds.Width > 0 && host.Bounds.Height > 0);
            var source = Source(player);

            await (Task)typeof(EnhancementPlayerWindow).GetMethod("PollVideoTimeAsync", Flags)!.Invoke(player, null)!;

            var rect = source.GetVideoRect();
            Assert.False(rect.IsEmpty);
            var origin = host.PointToScreen(new Point(0, 0));
            var scale = player.RenderScaling;
            Assert.Equal(origin.X / scale + 0.25 * host.Bounds.Width, rect.X, 3);
            Assert.Equal(origin.Y / scale + 0.5 * host.Bounds.Height, rect.Y, 3);
            Assert.Equal(0.5 * host.Bounds.Width, rect.Width, 3);
            Assert.Equal(0.25 * host.Bounds.Height, rect.Height, 3);

            // Audio has no video to look at: gaze rules stay quiet, as WPF's audio source.
            typeof(EnhancementPlayerWindow).GetMethod("ShowMediaPaneFor", Flags)!.Invoke(player, new object[] { "audio" });
            Assert.True(source.GetVideoRect().IsEmpty);
        }
        finally { player.Close(); }
    });
}
