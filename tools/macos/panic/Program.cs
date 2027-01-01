using System.Diagnostics;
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
        if (phase == "human")
            return lines.Contains("armed_seconds=8 foreground_before=0") &&
                   lines.Contains("receive_status=0 matched=1 foreground_after=0") &&
                   lines.Contains("background_trigger=observed_inactive") &&
                   !lines.Any(line => line.StartsWith("local_fixture_status="));

        return lines.Contains("background_trigger=untested") &&
               lines.Contains("local_fixture_status=0 local_fixture_match=1") &&
               (phase != "initial" || (lines.Contains($"before_rebind {clear}") && Cycle("rebind")));
    }

    public static int Main(string[] args)
    {
        if (args.Length != 4 || args[3] is not ("ci" or "human") ||
            !OperatingSystem.IsMacOSVersionAtLeast(15) ||
            RuntimeInformation.ProcessArchitecture != Architecture.Arm64 ||
            Environment.GetEnvironmentVariable("CCP_USERDATA_DIR") is not { Length: > 0 } profile)
            return 2;

        using var report = new StreamWriter(args[0], append: true) { AutoFlush = true };
        string[] phases = args[3] == "human" ? ["human"] : ["initial", "relaunch"];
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
            while (!client.WaitForExit(100))
            {
                if (timer.Elapsed.TotalSeconds > 22)
                {
                    client.Kill();
                    report.WriteLine($"launch_timeout={phase}");
                    return 2;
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

            if (lines[^1] == $"completed={phase} exit=10") return 10;
            if (lines[^1] != $"completed={phase} exit=0" || !Valid(phase, lines)) return 2;
        }
        report.WriteLine(args[3] == "ci" ? "clean_registration_repeat=observed" : "human_check=observed_inactive");
        return 0;
    }
}
