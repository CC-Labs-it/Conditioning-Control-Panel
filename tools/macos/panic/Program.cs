using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

// Launch a fresh instance of the same signed native app each time. The exit code
// from open only describes LaunchServices, so require the app's own result too.
internal static class Program
{
    private static bool Valid(string phase, string[] lines)
    {
        const string clear = "ax_trusted=0 listen_access=0 post_access=0 secure_input=0";
        bool Cycle(string name) => lines.Contains($"{name} register_status=0") &&
                                   lines.Contains($"{name} unregister_status=0");
        if (!lines.Contains($"before {clear}") || !lines.Contains($"after {clear}") || !Cycle(phase))
            return false;
        if (phase is "human" or "synthetic")
            return lines.Contains("armed_seconds=8 foreground_before=0") &&
                   lines.Contains("receive_status=0 matched=1 foreground_after=0") &&
                   lines.Contains("background_trigger=observed_inactive") &&
                   !lines.Any(line => line.StartsWith("local_fixture_status="));

        return lines.Contains("background_trigger=untested") &&
               lines.Contains("local_fixture_status=0 local_fixture_match=1") &&
               (phase != "initial" || (lines.Contains($"before_rebind {clear}") && Cycle("rebind")));
    }

    private static bool Hosted()
    {
        string? Env(string name) => Environment.GetEnvironmentVariable(name);
        return Env("GITHUB_ACTIONS") == "true" && Env("RUNNER_ENVIRONMENT") == "github-hosted" &&
            Env("RUNNER_OS") == "macOS" && Env("GITHUB_REPOSITORY") == "CC-Labs-it/Conditioning-Control-Panel" &&
            Env("GITHUB_REF") == "refs/heads/mac/ci-gate-a" && Env("GITHUB_EVENT_NAME") == "workflow_dispatch" &&
            Env("CCP_PANIC_SYNTHETIC_OPT_IN") == "send-ctrl-cmd-esc-once";
    }

    private static double Stamp(string[] lines, string prefix) =>
        double.Parse(lines.Single(s => s.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..], CultureInfo.InvariantCulture);

    private static int Send(string profile, string bundle, string[] ready, TextWriter report, out double posted)
    {
        posted = 0;
        if (!Hosted() || !ready[0].StartsWith("launch=synthetic pid=") || !ready[0].EndsWith(" identity_verified=1") ||
            !ready.Contains("before ax_trusted=0 listen_access=0 post_access=0 secure_input=0") ||
            !ready.Contains("synthetic register_status=0") || !ready.Contains("armed_seconds=8 foreground_before=0") ||
            ready.Any(s => s.StartsWith("receive_status="))) return 2;
        int receiver = int.Parse(ready[0].Split(' ')[1][4..], CultureInfo.InvariantCulture);
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Sender"))
        {
            UseShellExecute = false, WorkingDirectory = profile, RedirectStandardInput = true
        };
        start.Environment["S3_BUNDLE"] = bundle;
        using var sender = Process.Start(start) ?? throw new InvalidOperationException();
        double armed = Stamp(ready, "armed_at=");
        sender.StandardInput.WriteLine(FormattableString.Invariant($"{Environment.ProcessId} {receiver} {armed:R}"));
        sender.StandardInput.Close();
        if (!sender.WaitForExit(6000)) { sender.Kill(); return 2; }
        string[] log = File.ReadAllLines(Path.Combine(profile, "sender"));
        foreach (string line in log) report.WriteLine(line);
        if (sender.ExitCode != 0) return sender.ExitCode == 10 ? 10 : 2;
        if (sender.Id == receiver || !log.Contains($"sender_pid={sender.Id} receiver_pid={receiver} post_access=1 secure_input=0 capture_risk=0 focused=1 receiver_background=1")) return 2;
        posted = Stamp(log, "posted_at=");
        return posted >= armed && posted - armed <= 5 ? 0 : 2;
    }

    public static int Main(string[] args)
    {
        if (args.Length != 4 || args[3] is not ("ci" or "human") ||
            !OperatingSystem.IsMacOSVersionAtLeast(15) ||
            RuntimeInformation.ProcessArchitecture != Architecture.Arm64 ||
            Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") is not { Length: > 0 } profile)
            return 2;

        using var report = new StreamWriter(args[0], append: true) { AutoFlush = true };
        bool trial = args[3] == "ci" && Hosted();
        if (trial && (Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "profile")) != profile ||
            Directory.EnumerateFileSystemEntries(profile).Any() ||
            !File.Exists(Path.Combine(AppContext.BaseDirectory, "Sender")))) return 2;
        if (args[3] == "ci" && !trial) report.WriteLine("synthetic=refused_environment");
        string[] phases = args[3] == "human" ? ["human"] :
            trial ? ["initial", "relaunch", "synthetic"] : ["initial", "relaunch"];
        var pids = new HashSet<int>();
        foreach (string phase in phases)
        {
            string path = Path.Combine(profile, phase);
            if (File.Exists(path)) return 2;
            var launch = new ProcessStartInfo("/usr/bin/open")
            {
                UseShellExecute = false,
                ArgumentList = { "-n", "-g", "-W", args[1], "--args", phase, args[2], profile }
            };
            using var client = Process.Start(launch) ?? throw new InvalidOperationException();
            var timer = Stopwatch.StartNew();
            bool announced = false;
            int? sent = null;
            double posted = 0;
            while (!client.WaitForExit(100))
            {
                if (timer.Elapsed.TotalSeconds > 22)
                {
                    client.Kill();
                    report.WriteLine($"launch_timeout={phase}");
                    return 2;
                }
                if (phase == "synthetic" && sent == null && File.Exists(path))
                {
                    var ready = File.ReadAllLines(path);
                    if (ready.Any(line => line.StartsWith("armed_at=")) && !ready.Any(line => line.StartsWith("receive_status=")))
                        sent = Send(profile, args[2], ready, report, out posted);
                }
                if (phase == "human" && !announced && File.Exists(path) &&
                    File.ReadAllText(path).Contains("armed_seconds=8"))
                {
                    Console.WriteLine("Fixed shortcut armed for eight seconds.");
                    announced = true;
                }
            }

            report.WriteLine($"open_phase={phase} open_exit={client.ExitCode}");
            if (!File.Exists(path)) return 2;
            string[] lines = File.ReadAllLines(path);
            foreach (string line in lines) report.WriteLine(line);
            if (client.ExitCode != 0 || lines.Length < 2) return 2;
            string[] header = lines[0].Split(' ');
            if (header.Length != 3 || header[0] != $"launch={phase}" ||
                !header[1].StartsWith("pid=") || !int.TryParse(header[1].AsSpan(4), out int pid) ||
                pid <= 0 || !pids.Add(pid) || header[2] != "identity_verified=1") return 2;

            if (sent == 2) return 2;
            if (lines[^1] == $"completed={phase} exit=10")
            {
                if (phase == "synthetic") report.WriteLine(sent == 0 ? "synthetic=unconfirmed" : "synthetic=refused_or_incomplete");
                return 10;
            }
            if (lines[^1] != $"completed={phase} exit=0" || !Valid(phase, lines)) return 2;
            if (phase == "relaunch") report.WriteLine("clean_registration_repeat=observed");
            if (phase == "human") report.WriteLine("human_check=observed_inactive");
            if (phase == "synthetic")
            {
                double observed = Stamp(lines, "matched_id=CCPp.1 event_at=");
                if (sent != 0 || observed < posted || observed - posted > 3)
                {
                    report.WriteLine("synthetic=unconfirmed");
                    return 10;
                }
                report.WriteLine("synthetic=observed_inactive");
            }
        }
        return 0;
    }
}
