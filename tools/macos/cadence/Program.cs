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
        [DllImport("CadenceActivity")] internal static extern int yield_launch_activation(nint handle);
        [DllImport("CadenceActivity")] internal static extern int visibility(nint handle);
        [DllImport("CadenceActivity")] internal static extern int start_activity();
        [DllImport("CadenceActivity")] internal static extern int stop_activity();
        [DllImport("CadenceActivity")] internal static extern int activity_count();
    }

    private const string Repository = "CC-Labs-it/Conditioning-Control-Panel";

    private static bool TrustedEvent()
    {
        string? Env(string name) => Environment.GetEnvironmentVariable(name);
        if (Env("GITHUB_EVENT_NAME") is "workflow_dispatch" or "push")
            return Env("GITHUB_REF")?.StartsWith("refs/heads/", StringComparison.Ordinal) == true;
        if (Env("GITHUB_EVENT_NAME") != "pull_request" || Env("GITHUB_REF") != "refs/pull/6899/merge" ||
            Env("GITHUB_HEAD_REF") != "mac/ci-preflight" || Env("GITHUB_BASE_REF") != "port/macos" ||
            Env("GITHUB_EVENT_PATH") is not { Length: > 0 } path || !Path.IsPathFullyQualified(path))
            return false;

        try
        {
            if (new FileInfo(path).LinkTarget != null) return false;
            using var input = File.OpenRead(path);
            using var data = JsonDocument.Parse(input);
            var root = data.RootElement;
            var pr = root.GetProperty("pull_request");
            var head = pr.GetProperty("head");
            var target = pr.GetProperty("base");
            var repo = root.GetProperty("repository");
            long id = repo.GetProperty("id").GetInt64();
            bool Own(JsonElement r) => id > 0 && r.GetProperty("id").GetInt64() == id &&
                r.GetProperty("full_name").GetString() == Repository && !r.GetProperty("fork").GetBoolean();
            return root.GetProperty("number").GetInt32() == 6899 && pr.GetProperty("number").GetInt32() == 6899 &&
                pr.GetProperty("draft").GetBoolean() && pr.GetProperty("state").GetString() == "open" &&
                head.GetProperty("ref").GetString() == "mac/ci-preflight" &&
                target.GetProperty("ref").GetString() == "port/macos" &&
                Own(repo) && Own(head.GetProperty("repo")) && Own(target.GetProperty("repo"));
        }
        catch { return false; }
    }

    private static bool Hosted()
    {
        string? Env(string name) => Environment.GetEnvironmentVariable(name);
        return OperatingSystem.IsMacOSVersionAtLeast(15) &&
            RuntimeInformation.ProcessArchitecture == Architecture.Arm64 &&
            Env("CI") == "true" && Env("GITHUB_ACTIONS") == "true" &&
            Env("GITHUB_REPOSITORY") == Repository &&
            Env("RUNNER_OS") == "macOS" && Env("RUNNER_ENVIRONMENT") == "github-hosted" &&
            Env("RUNNER_ARCH") == "ARM64" && Env("CCP_CADENCE_TRIAL") == "static-tile" && TrustedEvent();
    }

#if !CADENCE_HOSTED_HELPER
    public static int Main(string[] args) => 2;
#else
    [DllImport("CadenceActivity")] private static extern int foreground_square();

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length != 1 || args[0] is not ("off" or "on" or "foreground") || !Hosted() ||
            Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") is not { Length: > 0 } profile ||
            !Path.IsPathFullyQualified(profile) || Directory.EnumerateFileSystemEntries(profile).Any())
            return 2;

        if (args[0] == "foreground")
        {
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected ||
                Path.GetFileName(profile) != "foreground" ||
                Path.GetFileName(Path.GetDirectoryName(profile)) is not ("off" or "on")) return 2;
            return foreground_square();
        }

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

    private sealed class Foreground : IAsyncDisposable
    {
        private Process? child;
        internal bool Running => child is { HasExited: false };
        internal async Task<bool> StartAsync(string profile, Window tile)
        {
            if (child != null || Environment.ProcessPath is not { } self || Path.GetFileName(self) != "VisibleCadence")
                throw new InvalidOperationException();
            var info = new ProcessStartInfo(self)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = new System.Text.UTF8Encoding(false)
            };
            info.ArgumentList.Add("foreground");
            info.Environment.Clear();
            foreach (var name in ("CI GITHUB_ACTIONS GITHUB_REPOSITORY GITHUB_EVENT_NAME GITHUB_EVENT_PATH " +
                "GITHUB_REF GITHUB_HEAD_REF GITHUB_BASE_REF RUNNER_OS RUNNER_ENVIRONMENT RUNNER_ARCH RUNNER_TRACKING_ID " +
                "CCP_CADENCE_TRIAL HOME TMPDIR DOTNET_ROOT DOTNET_ROOT_ARM64 DOTNET_EnableDiagnostics").Split(' '))
                if (Environment.GetEnvironmentVariable(name) is { } value) info.Environment[name] = value;
            info.Environment["CCP_USERDATA_DIR"] = Directory.CreateDirectory(Path.Combine(profile, "foreground")).FullName;
            child = Process.Start(info) ?? throw new InvalidOperationException();
            child.StandardInput.Write('s');
            child.StandardInput.Flush();
            if (await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)) != "shown")
                throw new InvalidOperationException();
            Dispatcher.UIThread.VerifyAccess();
            if (Native.yield_launch_activation(Handle(tile)) != 1) return false;
            child.StandardInput.Write('a');
            child.StandardInput.Flush();
            var reply = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3));
            if (!Running || reply is not ("ready" or "unfit")) throw new InvalidOperationException();
            return reply == "ready";
        }

        public async ValueTask DisposeAsync()
        {
            if (child == null) return;
            using (child)
            {
                child.StandardInput.Close();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
                if (child.ExitCode != 0) throw new InvalidOperationException();
            }
        }
    }

    private static nint Handle(Window window)
    {
        var handle = window.TryGetPlatformHandle();
        return handle?.HandleDescriptor?.ToUpperInvariant() is "NSWINDOW" or "NSVIEW" ? handle.Handle : 0;
    }

    // Sample all sources on the same monotonic time scale. Retain only counts and
    // gap statistics. No input, window title or device sample is involved.
    private sealed class Series
    {
        private readonly object _gate = new();
        private readonly List<double> _gaps = new(Seconds * 60);
        private double? _last;

        public void Add()
        {
            lock (_gate)
            {
                double now = (double)Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;
                if (_last is { } before) _gaps.Add(now - before);
                _last = now;
            }
        }

        public (int Count, double Median, double P95, double Worst) Read()
        {
            lock (_gate)
            {
                if (_gaps.Count == 0) return default;
                _gaps.Sort();
                return (_gaps.Count + 1, _gaps[(_gaps.Count - 1) / 2],
                    _gaps[(int)Math.Ceiling(0.95 * _gaps.Count) - 1], _gaps[^1]);
            }
        }
    }

    private static async Task<int> Measure(string mode, string profile)
    {
        await using var foreground = new Foreground();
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
        var frames = new Series();
        var scheduled = new Series();
        var worker = new Series();
        var timer = new DispatcherTimer { Interval = Interval };
        void OnTick(object? sender, EventArgs e)
        {
            if (elapsed.IsRunning) scheduled.Add();
        }
        void Frame(TimeSpan _)
        {
            if (!elapsed.IsRunning) return;
            frames.Add();
            window.RequestAnimationFrame(Frame);
        }
        var sample = new System.Threading.Timer(_ => worker.Add());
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
            await Task.Delay(500);
            if (!await foreground.StartAsync(profile, window)) return 3;
            await Task.Delay(1500); // Complete the warmup after yielding launch activation.
            Dispatcher.UIThread.VerifyAccess();
            if (Native.visibility(Handle(window)) < 0) return 3;
            if (expected == 1 && (acquired = Native.start_activity()) != 1) return 2;

            var wallStart = DateTime.UtcNow;
            timer.Tick += OnTick;
            elapsed.Start();
            window.RequestAnimationFrame(Frame);
            sample.Change(Interval, Interval);
            timer.Start();
            await Task.Delay(TimeSpan.FromSeconds(Seconds));
            elapsed.Stop();
            sample.Change(Timeout.Infinite, Timeout.Infinite);
            wallMs = (DateTime.UtcNow - wallStart).TotalMilliseconds;
            Dispatcher.UIThread.VerifyAccess();
            if (Native.visibility(Handle(window)) < 0 || Native.activity_count() != expected) invalid++;
        }
        finally
        {
            elapsed.Stop();
            timer.Stop();
            timer.Tick -= OnTick;
            if (acquired == 1) released = Native.stop_activity();
            clock.Stop();
            clock.Tick -= Tick;
            window.Close();
            await sample.DisposeAsync();
        }
        if (acquired != released || Native.activity_count() != 0 || clock.IsEnabled) return 2;
        if (!foreground.Running) return 2;

        double ms = elapsed.Elapsed.TotalMilliseconds;
        gaps.Sort();
        double? Percentile(double p) => gaps.Count == 0 ? null : gaps[(int)Math.Ceiling(p * gaps.Count) - 1];
        bool timing = ms >= Seconds * 1000 - 100 && Math.Abs(wallMs - ms) <= 1000;
        var raw = frames.Read();
        var ui = scheduled.Read();
        var bg = worker.Read();
        bool observed = raw.Count > 1 && ui.Count > 1 && bg.Count > 1 && timing && invalid == 0 && ticks >= 2 && inactive >= 0.95 * ticks;
        using var output = new FileStream(Path.Combine(profile, "aggregate.json"), FileMode.CreateNew);
        JsonSerializer.Serialize(output, new
        {
            mode, status = observed ? "sampled" : "inconclusive",
            targetMs = Interval.TotalMilliseconds, elapsedMs = ms, wallDifferenceMs = wallMs - ms,
            ticks, inactive, invalid, acquired, released,
            rawCount = raw.Count, rawMedianMs = raw.Median, rawP95Ms = raw.P95, rawMaxMs = raw.Worst,
            uiCount = ui.Count, uiMedianMs = ui.Median, uiP95Ms = ui.P95, uiMaxMs = ui.Worst,
            workerCount = bg.Count, workerMedianMs = bg.Median, workerP95Ms = bg.P95, workerMaxMs = bg.Worst,
            firstMs = ticks > 0 ? first : (double?)null, tailMs = ms - previous,
            medianMs = Percentile(0.5), p95Ms = Percentile(0.95), maxMs = Percentile(1),
            gapsOver100Ms = gaps.Count(g => g > 100)
        });
        return observed ? 0 : 3;
    }
#endif
}
