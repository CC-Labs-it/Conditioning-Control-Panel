using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;
namespace CCP.Avalonia.Tests;

/// <summary>WPF 87b3f3bde2 (ccp-bugs #1808): the floating video's WH_MOUSE_LL hook runs on its own
/// thread and its callback only posts, so a UI stall never holds every click on the PC. The hook is
/// Windows only; Linux CI drives the posting seam from a worker thread and reads the source.</summary>
public sealed class FloatingVideoHookThreadTests
{
    private static void Setup()
    {
        if (Application.Current == null)
            AppBuilder.Configure<AvApp>().UseSkia().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    [Fact]
    public async Task HookThreadEventsWaitForTheUiThreadAndKeepTheirOrder()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            Setup();
            double now = 0;
            var pointer = (new PixelPoint(110, 110), true);
            var window = new Window { Width = 200, Height = 120, Position = new PixelPoint(100, 100) };
            window.Show();
            var settings = CoreSettings.Current; var savedMotion = settings.MotionLevel;
            settings.MotionLevel = MotionLevel.Full;
            try
            {
                var frame = new FloatingVideoFrame(window, () => now, nativePointer: () => pointer);
                frame.StartDrag(pointer.Item1);
                // Blocking wait: the UI thread runs nothing until RunJobs, like a stalled UI thread.
                Task.Run(() =>
                {
                    frame.PostNativeMouse(0x0200, false, new PixelPoint(310, 110), 90);
                    frame.PostNativeMouse(0x0200, false, new PixelPoint(210, 110), 110);
                    frame.PostNativeMouse(0x0202, false, new PixelPoint(190, 110), 120);
                }).Wait();
                Assert.Equal(new PixelPoint(100, 100), window.Position);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(new PixelPoint(180, 100), window.Position);
                var released = window.Position;
                Task.Run(() => frame.PostNativeMouse(0x0200, false, new PixelPoint(700, 110), 150)).Wait();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(released, window.Position);
            }
            finally { window.Close(); settings.MotionLevel = savedMotion; }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void TheHookIsInstalledOnItsOwnThreadAndItsCallbackOnlyPosts()
    {
        var src = File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "Views", "Overlays", "FloatingVideoFrame.cs"));
        var thread = Body(src, "private static void HookThread(", "private IntPtr OnNativeMouse(");
        Assert.Contains("SetWindowsHookEx(14", thread);
        Assert.Contains("GetMessage(", thread);
        Assert.Equal(src.IndexOf("SetWindowsHookEx(14", StringComparison.Ordinal), src.LastIndexOf("SetWindowsHookEx(14", StringComparison.Ordinal));
        Assert.Contains("new Thread(", Body(src, "private void StartMouseHook()", "private static void HookThread("));
        var callback = Body(src, "private IntPtr OnNativeMouse(", "internal void PostNativeMouse(");
        Assert.Contains("PostNativeMouse(", callback);
        foreach (var uiOnly in new[] { "HandleNative", "_motion", "_window", "Place(", "Refresh(" })
            Assert.DoesNotContain(uiOnly, callback);
        Assert.Contains("PostThreadMessage(", Body(src, "private void StopMouseHook()", "[StructLayout"));
    }

    private static string Body(string src, string from, string to)
    {
        int a = src.IndexOf(from, StringComparison.Ordinal);
        Assert.True(a >= 0, from);
        int b = src.IndexOf(to, a + from.Length, StringComparison.Ordinal);
        Assert.True(b > a, to);
        return src.Substring(a, b - a);
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
