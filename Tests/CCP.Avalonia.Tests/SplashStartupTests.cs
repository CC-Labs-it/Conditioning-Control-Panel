using System;
using System.Collections.Generic;
using System.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;
using ConditioningControlPanel.Avalonia.Platform;

namespace CCP.Avalonia.Tests;

/// <summary>WPF App.xaml.cs:1949-3867 + Windows/SplashScreen.xaml.cs: the splash comes up first, each
/// startup step paints its status before the next runs, then the shell shows and the splash fades.</summary>
// Shared dispatcher/settings snapshots must remain exclusive across async lifecycle turns.
[Collection(RunsAloneCollection.Name)]
public sealed class SplashStartupTests
{
    private static void Setup() => LifecycleTestPump.Setup();

    private static double Bar(SplashScreen s) =>
        ((ScaleTransform)s.FindControl<Border>("ProgressFill")!.RenderTransform!).ScaleX;

    private static string Status(SplashScreen s) => s.FindControl<TextBlock>("TxtStatus")!.Text!;

    [Fact]
    public Task EachStepPaintsBeforeTheNextThenTheShellTakesOver() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var splash = SplashScreen.ShowOnOwnThread()!;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        splash.Closed += (_, _) => closed.TrySetResult();
        var shell = new Window();
        var ran = new List<string>();
        try
        {
            var start = App.StartBehindSplash(splash, async step =>
            {
                ran.Add("settings");
                await step(0.2, "Loading settings...");
                Assert.Equal("Loading settings...", Status(splash));
                Assert.False(shell.IsVisible);
                ran.Add("audio");
                var audioFrame = step(0.6, "Initializing audio...");
                Assert.Equal(0.6, Bar(splash), 3); // before the live creep timer can advance it
                await audioFrame;
                Assert.Equal("Initializing audio...", Status(splash));
                Assert.False(shell.IsVisible);
                ran.Add("shell built");
            }, () => shell);

            // The first step waits for a frame: nothing after it has run, its status is up.
            Assert.Equal(new[] { "settings" }, ran);
            Assert.Equal("Loading settings...", Status(splash));
            Assert.Equal(0.2, Bar(splash), 3);   // jumped to WPF's value, not left creeping
            Assert.False(shell.IsVisible);

            await LifecycleTestPump.UntilAsync(() => start.IsCompleted, "Startup did not complete.");
            await start;
            Assert.Equal(new[] { "settings", "audio", "shell built" }, ran);
            Assert.True(shell.IsVisible);
            Assert.Equal("Ready!", Status(splash));
            Assert.False(splash.Topmost);   // dropped first so the shell is not hidden under the fade

            await LifecycleTestPump.UntilAsync(() => !splash.IsVisible, "The splash fade did not close its window.");
            Assert.False(splash.IsVisible);
        }
        finally { splash.CloseImmediate(); shell.Close(); Dispatcher.UIThread.RunJobs(); }
    });

    // WPF App.xaml.cs:2182,4069: intermediate dispatcher pumps do not end startup protection.
    [Fact]
    public Task StartupThatPumpsThenBlocksStillAcknowledgesRelaunches() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var savedAck = SingleInstance.ShowAckTimeoutMs;
        var savedWait = SingleInstance.StaleTakeoverWait;
        var savedKill = SingleInstance.KillStale;
        var (savedKillUnowned, savedClose) = (SingleInstance.KillUnowned, SingleInstance.CloseOlder);
        using var blocked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var suffix = "_test_" + Guid.NewGuid().ToString("N");
        int shows = 0;   // the primary's show runs on the UI thread, like App's real handoff
        using var primary = SingleInstance.Claim(suffix,
            _ => Dispatcher.UIThread.InvokeAsync(() => { Interlocked.Increment(ref shows); }).GetTask());
        Task<bool>? relaunch = null;
        try
        {
            int kills = 0, showsWhenAcked = -1;
            // No wall-clock race: the UI thread stays blocked until this launch's Claim has returned
            // (release is only set after it), so an ack that needed the UI thread can never arrive and
            // the deadline is only a hang guard for that regression. The product's own timeout
            // (WPF App.xaml.cs:68) keeps a healthy listener that a busy runner schedules late from
            // reading as wedged, which a 100 ms deadline did.
            SingleInstance.ShowAckTimeoutMs = 10000;
            SingleInstance.StaleTakeoverWait = TimeSpan.FromMilliseconds(10);
            SingleInstance.KillStale = () => { Interlocked.Increment(ref kills); return 0; };
            SingleInstance.KillUnowned = () => 0;   // row C89: stand-ins, nothing real is ended
            SingleInstance.CloseOlder = () => 0;
            bool pumped = false, completed = false;
            Dispatcher.UIThread.Post(() => pumped = true);
            var launchResult = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            relaunch = launchResult.Task;
            // Claim blocks while the pipe listener uses the thread pool. A separate thread models
            // the second process without starving that listener on a loaded test runner.
            var launch = new Thread(() =>
            {
                bool exited = false;
                Exception? failure = null;
                try
                {
                    Assert.True(blocked.Wait(TimeSpan.FromSeconds(10)));
                    using var second = SingleInstance.Claim(suffix, _ => Task.CompletedTask);
                    // The UI thread is still blocked here, so the show cannot have run yet: the ack
                    // was given without the dispatcher, which is what startup protection means.
                    showsWhenAcked = Volatile.Read(ref shows);
                    exited = second is null;
                }
                catch (Exception ex) { failure = ex; }
                finally { release.Set(); }
                if (failure is null) launchResult.TrySetResult(exited);
                else launchResult.TrySetException(failure);
            }) { IsBackground = true };
            launch.Start();
            var start = App.StartBehindSplash(null, async step =>
            {
                await step(0.2, "Loading settings...");
                await Dispatcher.Yield(DispatcherPriority.Background); // Model a splash frame without creating fonts.
                Assert.True(pumped);
                blocked.Set();
                // Hang guard only; longer than the ack timeout so a missing ack reports as a takeover.
                Assert.True(release.Wait(TimeSpan.FromSeconds(30)));
            }, () => null, () => { completed = true; primary!.EndStartupPhase(); });
            Dispatcher.UIThread.RunJobs();
            await start;
            Assert.True(await relaunch, $"Second launch did not exit; stale takeover attempted {Volatile.Read(ref kills)} times.");
            Assert.Equal(0, showsWhenAcked);   // acknowledged while startup held the UI thread
            Assert.True(completed);
            Assert.Equal(0, Volatile.Read(ref kills));
            // The acknowledged relaunch is still delivered once the dispatcher pumps again.
            await LifecycleTestPump.UntilAsync(() => Volatile.Read(ref shows) == 1, "The acknowledged relaunch was never shown.");
        }
        finally
        {
            release.Set();
            try { if (relaunch != null) await relaunch; }
            finally
            {
                SingleInstance.ShowAckTimeoutMs = savedAck;
                SingleInstance.StaleTakeoverWait = savedWait;
                SingleInstance.KillStale = savedKill;
                (SingleInstance.KillUnowned, SingleInstance.CloseOlder) = (savedKillUnowned, savedClose);
                Dispatcher.UIThread.RunJobs();
            }
        }
    });

    // WPF App.xaml.cs:4287-4310: the panel is brought forward (Topmost pulse) before and after the fade; a boot that
    // routed to the launcher leaves the hidden panel alone and brings the launcher forward once the splash is gone.
    [Theory, InlineData(false), InlineData(true)]
    public Task TheBootSurfaceIsBroughtForwardAroundTheFade(bool launcherBoot) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var (front, boot) = (App.BringToFront, App.BootLauncher);
        var splash = SplashScreen.ShowOnOwnThread()!;
        var shell = new Window();
        var launcher = new Window();
        var raised = new List<Window>();
        try
        {
            App.BringToFront = raised.Add;
            App.BootLauncher = () => launcher;
            if (launcherBoot) shell.Opened += (_, _) => { shell.Hide(); launcher.Show(); };   // PrepareLauncherBoot's routing
            var start = App.StartBehindSplash(splash, async step => await step(0.5, "x"), () => shell);
            await LifecycleTestPump.UntilAsync(() => start.IsCompleted, "Startup did not complete.");
            await start;
            Assert.Equal(launcherBoot ? Array.Empty<Window>() : new[] { shell }, raised);
            await LifecycleTestPump.UntilAsync(() => !splash.IsVisible, "The splash fade did not close its window.");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(launcherBoot ? new[] { launcher } : new[] { shell, shell }, raised);
        }
        finally
        {
            (App.BringToFront, App.BootLauncher) = (front, boot);
            splash.CloseImmediate(); shell.Close(); launcher.Close(); Dispatcher.UIThread.RunJobs();
        }
    });

    // ccp-bugs #1932/#1933: a 9 s freeze at the first start had no start-up marks in the trace, so nobody could say which
    // step held the window. Each splash step now marks the UI thread and writes "STARTUP: <status> after <N> ms".
    [Fact]
    public Task EachStepMarksTheUiThreadAndWritesOneTraceLine() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var trace = App.StartupTrace;
        var lines = new List<string>();
        var marks = new List<string>();
        var splash = SplashScreen.ShowOnOwnThread()!;
        var shell = new Window();
        try
        {
            App.StartupTrace = (tag, message) => lines.Add(tag + ": " + message);
            var start = App.StartBehindSplash(splash, async step =>
            {
                await step(0.2, "Loading settings...");
                marks.Add(VideoDiag.UiMarkDescription);
                await step(0.5, "Initializing video service...");
                marks.Add(VideoDiag.UiMarkDescription);
            }, () => shell);
            await LifecycleTestPump.UntilAsync(() => start.IsCompleted, "Startup did not complete.");
            await start;
            Assert.StartsWith("Startup.Loading settings... (entered ", marks[0]);
            Assert.StartsWith("Startup.Initializing video service... (entered ", marks[1]);
            Assert.Collection(lines,
                l => Assert.Matches(@"^STARTUP: Loading settings\.\.\. after \d+ ms$", l),
                l => Assert.Matches(@"^STARTUP: Initializing video service\.\.\. after \d+ ms$", l),
                l => Assert.Matches(@"^STARTUP: Showing the shell after \d+ ms$", l),
                l => Assert.Matches(@"^STARTUP: Ready! after \d+ ms$", l));
            Assert.StartsWith("(idle)", VideoDiag.UiMarkDescription);   // a later hang report never blames start-up
        }
        finally
        {
            App.StartupTrace = trace;
            splash.CloseImmediate(); shell.Close(); Dispatcher.UIThread.RunJobs();
        }
    });

    // WPF App.xaml.cs:2203-3836: the splash lines and bar values a player reads, in order, with the bar never running back.
    [Fact]
    public void TheSplashStepsReadAsWpfs()
    {
        var root = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Here())!, "..", ".."));
        static List<string> Steps(string source, string call, string from, string to)
        {
            var start = source.IndexOf(from, StringComparison.Ordinal);
            var end = source.IndexOf(to, start, StringComparison.Ordinal);
            var found = new List<string>();
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                         source[start..end], System.Text.RegularExpressions.Regex.Escape(call) + @"\(([0-9.]+), ""([^""]+)""\)"))
                found.Add(m.Groups[1].Value + " " + m.Groups[2].Value);
            return found;
        }
        var wpf = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "ConditioningControlPanel", "App.xaml.cs"));
        var here = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "CCP.Avalonia", "App.axaml.cs"));
        var expected = Steps(wpf, "splash?.SetProgress", "splash?.SetProgress(0.0, \"Starting...\")", "\"Opening main window...\")");
        expected.Add("0.95 Opening main window...");
        var actual = Steps(here, "await step", "private async Task StartDesktop(", "\"Opening main window...\")");
        actual.Add("0.95 Opening main window...");
        Assert.Equal(12, expected.Count);
        Assert.Equal(expected, actual);
    }

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    [Fact]
    public Task ForceWindowToFrontRestoresAndLeavesTopmostAsItWas() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var window = new Window();
        try
        {
            window.Show();
            window.WindowState = WindowState.Minimized;
            App.ForceWindowToFront(window);
            Assert.Equal(WindowState.Normal, window.WindowState);
            Assert.False(window.Topmost);
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task WithoutASplashStartupRunsInline() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        bool done = false, completed = false;
        var start = App.StartBehindSplash(null, async step => { await step(0.2, "x"); done = true; }, () => null, () => completed = true);
        Assert.True(start.IsCompletedSuccessfully);   // tests and checks still get a synchronous start
        Assert.True(done);
        Assert.True(completed);
        return Task.CompletedTask;
    });

    [Fact]
    public Task FailedStartupNeverSignalsCompletion() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        bool completed = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => App.StartBehindSplash(null,
            _ => Task.FromException(new InvalidOperationException("boom")), () => null, () => completed = true));
        Assert.False(completed);
    });

    [Fact]
    public Task AFailedStartupClosesTheSplash() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var splash = SplashScreen.ShowOnOwnThread()!;
        bool completed = false;
        var start = App.StartBehindSplash(splash, async step =>
        {
            await step(0.2, "Loading settings...");
            throw new InvalidOperationException("boom");
        }, () => null, () => completed = true);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => start);
            Assert.False(splash.IsVisible);
            Assert.False(completed);
            // Recorded for Program.Main to rethrow once the loop ends (closing the splash ends it with 0).
            Assert.Equal("boom", Assert.Throws<InvalidOperationException>(() => App.StartupFailure!.Throw()).Message);
        }
        finally { App.StartupFailure = null; }
    });

    /// <summary>Owner WSLg run: "the splash screen doesn't move". The sweep is a render-thread composition
    /// animation, so a startup step holding the UI thread cannot freeze it.</summary>
    [Fact]
    public Task TheShimmerSweepsOnTheRenderThread() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var splash = SplashScreen.ShowOnOwnThread()!;
        try
        {
            Assert.True(splash.ShimmerStarted);
            // No UI-thread transform is left driving it (the old Style.Animations sweep froze with startup).
            Assert.Null(splash.FindControl<Border>("Shimmer")!.RenderTransform);
        }
        finally { splash.CloseImmediate(); Dispatcher.UIThread.RunJobs(); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task AStalledStepCreepsAndTheHintReassures() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var splash = SplashScreen.ShowOnOwnThread()!;
        try
        {
            splash.SetProgress(0.4, "Initializing flash service...");
            for (int i = 0; i < 400; i++) splash.CreepTick();   // 120 ms ticks, stepped
            Assert.Equal(0.45, splash.DisplayedProgress, 3);   // caught up, then 5% past the stalled target
            Assert.Equal(0.45, ((ScaleTransform)splash.FindControl<Border>("ProgressFill")!.RenderTransform!).ScaleX, 3);

            var hint = splash.FindControl<TextBlock>("TxtHint")!;
            splash.ReassureTick();   // 8 s
            Assert.Equal("Still loading... the app is fine and will open on its own.", hint.Text);
            splash.ReassureTick();   // 16 s
            Assert.Equal("Almost there. Large libraries can take a minute to warm up.", hint.Text);
        }
        finally { splash.CloseImmediate(); Dispatcher.UIThread.RunJobs(); }
        return Task.CompletedTask;
    });
}
