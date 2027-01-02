using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ConditioningControlPanel.Services.Safety;

internal static class Program
{
    private sealed record Sample(string Id, Window Window, Window? Parent, Border Tile,
        PixelRect Display, PixelPoint Target);

    private static readonly Rect Region = new(28, 20, 56, 32);
    private static TextWriter log = TextWriter.Null;
    private static int expectedPolicy;
    private static int verified, expected;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 3 || args[0] is not ("regular" or "accessory") ||
            !Path.IsPathFullyQualified(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") ?? "") ||
            !OperatingSystem.IsMacOSVersionAtLeast(15) || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
            return 2;

        var prefix = Path.Combine(args[1], $"{args[0]}-{args[2]}-{Environment.ProcessId}");
        using var output = new StreamWriter(prefix + ".txt") { AutoFlush = true };
        log = output;
        expectedPolicy = args[0] == "regular" ? 0 : 1;
        log.WriteLine($"sha={args[2]} pid={Environment.ProcessId} requested={args[0]} arch=arm64");
        var lifetime = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        AppBuilder.Configure<Application>().UsePlatformDetect()
            .With(new MacOSPlatformOptions { ShowInDock = expectedPolicy == 0 })
            .SetupWithLifetime(lifetime);
        Application.Current!.Styles.Add(new FluentTheme());

        int exit = 1;
        DispatcherTimer.RunOnce(async () =>
        {
            try
            {
                await Run(prefix);
                bool complete = expected > 0 && verified == expected;
                log.WriteLine($"verified={verified} expected={expected}");
                log.WriteLine(complete ? "run=complete" : "run=capture-failed");
                exit = complete ? 0 : 3;
            }
            catch (Exception ex) { log.WriteLine($"harness-error={ex.GetType().Name}"); }
            finally { lifetime.Shutdown(); }
        }, TimeSpan.FromMilliseconds(100));
        lifetime.Start(Array.Empty<string>());
        return exit;
    }

    private static PixelPoint Target(PixelRect area, double scale, bool owned) =>
        new(area.X + (int)Math.Round((owned ? 144 : 16) * scale), area.Y + (int)Math.Round(16 * scale));

    private static async Task Run(string prefix)
    {
        if (Target(new PixelRect(-1920, -1080, 1920, 1080), 2, false) != new PixelPoint(-1888, -1048))
            throw new InvalidOperationException("Signed origin fixture");
        log.WriteLine("synthetic-negative-origin=pass");
        var host = new Window();
        var screens = host.Screens.All.ToArray();
        host.Close();
        log.WriteLine($"screens={screens.Length} limit=4");
        var samples = new List<Sample>();
        try
        {
            for (int i = 0; i < Math.Min(4, screens.Length); i++)
            {
                var screen = screens[i];
                var area = screen.WorkingArea;
                log.WriteLine($"screen={i} negativeX={area.X < 0} negativeY={area.Y < 0}");
                if (area.Width < 272 * screen.Scaling || area.Height < 104 * screen.Scaling)
                {
                    log.WriteLine("unsupported=small-work-area");
                    continue;
                }
                var parent = Open(samples, $"display{i}", screen, null);
                if (parent == null) return;
                if (i == 0 && Open(samples, "owned", screen, parent) == null) return;
            }
            if (samples.Count == 0)
            {
                log.WriteLine("unsupported=no-passive-window");
                return;
            }

            await Fade(samples, true);
            await Task.Delay(250); // Allow the final opacity to reach the compositor.
            foreach (var sample in samples)
            {
                if (!Observe(sample, "settled")) return;
                CheckPoints(sample);
                if (await Capture(sample, prefix)) verified++;
            }

            foreach (bool topmost in new[] { false, true })
            {
                foreach (var sample in samples)
                {
                    sample.Window.Topmost = topmost;
                    if (!Observe(sample, topmost ? "set-on" : "set-off")) return;
                }
                await Task.Delay(250);
                foreach (var sample in samples)
                    if (!Observe(sample, topmost ? "reset-on" : "reset-off")) return;
            }

            foreach (var sample in samples)
            {
                if (Native.configure(Native.Handle(sample.Window)) != 1)
                    throw new InvalidOperationException("Lost handle");
                if (!Observe(sample, "reapplied")) return;
            }
            await Fade(samples, false);
            // Count a run only after all post-capture passivity checks finish.
            expected = samples.Count;
        }
        finally
        {
            foreach (var sample in samples.AsEnumerable().Reverse()) sample.Window.Close();
        }

        // Short no-window baseline only. No process activity assertions or power setting changes.
        var timer = Stopwatch.StartNew();
        long last = 0, maxGap = 0;
        int inactive = 0;
        for (int tick = 0; tick < 16; tick++)
        {
            await Task.Delay(250);
            long now = timer.ElapsedMilliseconds;
            maxGap = Math.Max(maxGap, now - last);
            last = now;
            if (Native.active() == 0) inactive++;
        }
        log.WriteLine($"hidden ticks=16 inactive={inactive} intervalMs=250 maxGapMs={maxGap} elapsedMs={last}");
    }

    private static Window? Open(List<Sample> samples, string id, Screen screen, Window? parent)
    {
        var tile = new Border
        {
            Width = Region.Width, Height = Region.Height, Background = Brushes.SlateGray, Opacity = 0,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        var target = Target(screen.WorkingArea, screen.Scaling, parent != null);
        // Match SharedOverlayHost.Acquire's passive stage without starting the product.
        var window = new Window
        {
            WindowDecorations = WindowDecorations.None,
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent },
            Background = Brushes.Transparent, Topmost = true, ShowInTaskbar = false,
            ShowActivated = false, CanResize = false, Focusable = false, IsHitTestVisible = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Width = 112, Height = 72, Position = target, Content = tile
        };
        var sample = new Sample(id, window, parent, tile, screen.Bounds, target);
        var handle = Native.Handle(window);
        if (handle == 0 || Native.configure(handle) == 0 || !CheckHidden(sample, handle))
        {
            log.WriteLine($"{id} unsupported=pre-show-handle-or-input");
            window.Close();
            return null;
        }
        if (parent == null) window.Show();
        else window.Show(parent);
        if (!Observe(sample, "shown"))
        {
            window.Close();
            return null;
        }
        samples.Add(sample);
        return window;
    }

    private static bool CheckHidden(Sample sample, nint handle)
    {
        int IgnoredAt(int x, int y) => Native.trial(handle, Region.Contains(new Point(x, y)) ? 1 : 0);
        int outside = IgnoredAt(4, 4), inside = IgnoredAt(56, 36), left = IgnoredAt(27, 36);
        log.WriteLine($"{sample.Id} hiddenIgnores={outside},{inside},{left} expected=1,0,1");
        return outside == 1 && inside == 0 && left == 1 && Observe(sample, "configured");
    }

    private static bool Observe(Sample sample, string phase)
    {
        Dispatcher.UIThread.VerifyAccess();
        var w = sample.Window;
        if (Native.observe(Native.Handle(w), Native.Handle(sample.Parent), out var s) == 0)
            throw new InvalidOperationException("Native readback");
        log.WriteLine($"{sample.Id} {phase} topmost={w.Topmost} level={s.Level} floating={s.Floating} " +
            $"collection=0x{s.Collection:X} flagsMatch={s.FlagsMatch} ignoresMouse={s.Ignores} " +
            $"opaque={s.Opaque} visible={s.Visible} key={s.Key} titled={s.Titled} fullScreen={s.FullScreen} " +
            $"activeSpace={s.ActiveSpace} hasParent={s.HasParent} parentMatches={s.ParentMatches} " +
            $"policy={s.Policy} policyMatches={s.Policy == expectedPolicy} active={s.Active} " +
            $"positionMatches={w.Position == sample.Target} displayMatches={w.Screens.ScreenFromWindow(w)?.Bounds == sample.Display}");
        if (s.Ignores != 0 && s.Key == 0)
        {
            if (phase != "configured" && s.Opaque != 0)
            {
                log.WriteLine($"{sample.Id} unsupported=opaque-window");
                return false;
            }
            return true;
        }
        log.WriteLine($"{sample.Id} unsupported=passivity-lost");
        return false;
    }

    private static void CheckPoints(Sample sample)
    {
        var w = sample.Window;
        var origin = sample.Tile.TranslatePoint(default, w);
        if (origin == null || sample.Tile.Bounds.Width <= 0 || sample.Tile.Bounds.Height <= 0)
            throw new InvalidOperationException("No layout");
        var tile = new Rect(origin.Value, sample.Tile.Bounds.Size);
        var center = new Point(w.Bounds.Width / 2, w.Bounds.Height / 2);
        var edge = new Point(4, 4);
        log.WriteLine($"{sample.Id} tileCenter={tile.Contains(center)} " +
            $"tileEdge={tile.Contains(edge)} centerHit={w.InputHitTest(center) != null} " +
            $"edgeHit={w.InputHitTest(edge) != null}");
    }

    private static async Task<bool> Capture(Sample sample, string prefix)
    {
        int id = Native.captureId(Native.Handle(sample.Window));
        bool Fail(string reason)
        {
            log.WriteLine($"{sample.Id} window={id} capture-failed={reason}");
            return false;
        }
        if (id <= 0) return Fail(id < 0 ? "preflight-denied" : "owner-check");
        string path = Path.Combine(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR")!,
            $"{sample.Id}-{id}.png");
        var start = new ProcessStartInfo("/usr/sbin/screencapture")
        {
            UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardError = true, RedirectStandardOutput = true,
            ArgumentList = { "-x", "-o", $"-l{id}", "-t", "png", path }
        };
        using var child = Process.Start(start) ?? throw new IOException("screencapture");
        child.StandardInput.Close();
        _ = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
        _ = child.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await child.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            if (!child.HasExited) child.Kill();
            if (!child.WaitForExit(500)) throw new TimeoutException();
            return Fail("timeout");
        }
        if (child.ExitCode != 0) return Fail($"exit-{child.ExitCode}");
        Dispatcher.UIThread.VerifyAccess();
        if (Native.captureId(Native.Handle(sample.Window)) != id) return Fail("owner-changed");
        if (!File.Exists(path) || Native.validatePng(path) != 1) return Fail("invalid-pixels");
        File.Move(path, $"{prefix}-{sample.Id}-{id}.png");
        log.WriteLine($"{sample.Id} window={id} capture=verified-tile");
        return true;
    }

    private static async Task Fade(List<Sample> samples, bool entering)
    {
        double seconds = GentleVisuals.Fade(0);
        if (!GentleVisuals.On || seconds <= 0) throw new InvalidOperationException("Gentle fixture");
        for (int step = 1; step <= 20; step++)
        {
            await Task.Delay((int)Math.Ceiling(seconds * 1000 / 20));
            foreach (var sample in samples)
                sample.Tile.Opacity = 0.35 * (entering ? step : 20 - step) / 20;
        }
    }
}
