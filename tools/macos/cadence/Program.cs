using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls.Fx;

internal static class Program
{
    private const int Seconds = 90;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1.0 / 30);

    private static class Native
    {
        [DllImport("CadenceActivity")] internal static extern int make_passive(nint handle);
        [DllImport("CadenceActivity")] internal static extern int visibility(nint handle);
        [DllImport("CadenceActivity")] internal static extern int start_activity();
        [DllImport("CadenceActivity")] internal static extern int stop_activity();
        [DllImport("CadenceActivity")] internal static extern int activity_count();
    }

    private static bool Hosted()
    {
        string? Env(string name) => Environment.GetEnvironmentVariable(name);
        return OperatingSystem.IsMacOSVersionAtLeast(15) &&
            RuntimeInformation.ProcessArchitecture == Architecture.Arm64 &&
            Env("CI") == "true" && Env("GITHUB_ACTIONS") == "true" &&
            Env("GITHUB_REPOSITORY") == "CC-Labs-it/Conditioning-Control-Panel" &&
            Env("RUNNER_OS") == "macOS" && Env("RUNNER_ENVIRONMENT") == "github-hosted" &&
            Env("CCP_CADENCE_TRIAL") == "static-tile" &&
            Env("GITHUB_REF")?.StartsWith("refs/heads/", StringComparison.Ordinal) == true &&
            Env("GITHUB_EVENT_NAME") is "workflow_dispatch" or "push";
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 1 || args[0] is not ("off" or "on") || !Hosted() ||
            Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") is not { Length: > 0 } profile ||
            !Path.IsPathFullyQualified(profile) || Directory.EnumerateFileSystemEntries(profile).Any())
            return 2;

        var lifetime = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        AppBuilder.Configure<Application>().UsePlatformDetect()
            .With(new MacOSPlatformOptions { ShowInDock = false })
            .SetupWithLifetime(lifetime);
        Application.Current!.Styles.Add(new FluentTheme());

        int exit = 2;
        DispatcherTimer.RunOnce(async () =>
        {
            try { exit = await Measure(args[0], profile); }
            catch { exit = 2; }
            finally { lifetime.Shutdown(); }
        }, TimeSpan.FromMilliseconds(100));
        lifetime.Start(Array.Empty<string>());
        return exit;
    }

    private static nint Handle(Window window)
    {
        var handle = window.TryGetPlatformHandle();
        return handle?.HandleDescriptor?.ToUpperInvariant() is "NSWINDOW" or "NSVIEW" ? handle.Handle : 0;
    }

    private static async Task<int> Measure(string mode, string profile)
    {
        var tile = new Border { Background = Brushes.SlateGray, IsHitTestVisible = false };
        var window = new Window
        {
            WindowDecorations = WindowDecorations.None,
            Width = 96, Height = 48, Content = tile,
            ShowActivated = false, CanResize = false, ShowInTaskbar = false,
            IsHitTestVisible = false, Focusable = false
        };
        var clock = new FrameClock(tile) { Interval = Interval };
        var gaps = new List<double>(Seconds * 32);
        var elapsed = new Stopwatch();
        int ticks = 0, inactive = 0, invalid = 0, acquired = 0, released = 0;
        double previous = 0, first = 0, wallMs = 0;
        var expected = mode == "on" ? 1 : 0;

        void Tick(object? sender, EventArgs e)
        {
            tile.InvalidateVisual(); // No change in colour, opacity, position or content.
            if (!elapsed.IsRunning) return;
            double now = elapsed.Elapsed.TotalMilliseconds;
            if (ticks++ == 0) first = now;
            else gaps.Add(now - previous);
            previous = now;
            try
            {
                int state = Native.visibility(Handle(window));
                if (state == 0) inactive++;
                if (state < 0 || Native.activity_count() != expected) invalid++;
            }
            catch { invalid++; }
        }

        try
        {
            if (Native.activity_count() != 0 || Native.make_passive(Handle(window)) != 1) return 2;
            window.Show();
            if (TopLevel.GetTopLevel(tile) != window) return 2;
            clock.Tick += Tick;
            clock.Start();
            await Task.Delay(TimeSpan.FromSeconds(2)); // Warm up outside the sample.
            Dispatcher.UIThread.VerifyAccess();
            if (Native.visibility(Handle(window)) < 0) return 3;
            if (expected == 1 && (acquired = Native.start_activity()) != 1) return 2;

            var wallStart = DateTime.UtcNow;
            elapsed.Start();
            await Task.Delay(TimeSpan.FromSeconds(Seconds));
            elapsed.Stop();
            wallMs = (DateTime.UtcNow - wallStart).TotalMilliseconds;
            Dispatcher.UIThread.VerifyAccess();
            if (Native.visibility(Handle(window)) < 0 || Native.activity_count() != expected) invalid++;
        }
        finally
        {
            elapsed.Stop();
            if (acquired == 1) released = Native.stop_activity();
            clock.Stop();
            clock.Tick -= Tick;
            window.Close();
        }
        if (acquired != released || Native.activity_count() != 0 || clock.IsEnabled) return 2;

        double ms = elapsed.Elapsed.TotalMilliseconds;
        gaps.Sort();
        double? Percentile(double p) => gaps.Count == 0 ? null : gaps[(int)Math.Ceiling(p * gaps.Count) - 1];
        bool timing = ms >= Seconds * 1000 - 100 && Math.Abs(wallMs - ms) <= 1000;
        bool observed = timing && invalid == 0 && ticks >= 2 && inactive >= 0.95 * ticks;
        using var output = new FileStream(Path.Combine(profile, "aggregate.json"), FileMode.CreateNew);
        JsonSerializer.Serialize(output, new
        {
            mode, status = observed ? "sampled" : "inconclusive",
            targetMs = Interval.TotalMilliseconds, elapsedMs = ms, wallDifferenceMs = wallMs - ms,
            ticks, inactive, invalid, acquired, released,
            firstMs = ticks > 0 ? first : (double?)null, tailMs = ms - previous,
            medianMs = Percentile(0.5), p95Ms = Percentile(0.95), maxMs = Percentile(1),
            gapsOver100Ms = gaps.Count(g => g > 100)
        });
        return observed ? 0 : 3;
    }
}
