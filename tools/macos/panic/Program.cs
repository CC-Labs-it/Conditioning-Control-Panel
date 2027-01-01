using System.Runtime.InteropServices;

internal static class Program
{
    private const string Library = "libPanicProbe.dylib";
    private const int Finding = 10;
    private const int ParameterError = -50;

    [DllImport(Library)] private static extern void ReadAccessFlags(out int ax, out int listen, out int post, out int secure);
    [DllImport(Library)] private static extern int RegisterShortcut(out nint binding);
    [DllImport(Library)] private static extern int UnregisterShortcut(nint binding);
    [DllImport(Library)] private static extern int TestQueue(out int matched);
    [DllImport(Library)] private static extern int WaitForShortcut(out int matched, out int background);

    private readonly record struct Access(int Ax, int Listen, int Post, int Secure)
    {
        public static Access Read(TextWriter log, string phase)
        {
            ReadAccessFlags(out int ax, out int listen, out int post, out int secure);
            log.WriteLine($"{phase} ax_trusted={ax} listen_access={listen} post_access={post} secure_input={secure}");
            return new Access(ax, listen, post, secure);
        }
    }

    private static void Require(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException(step);
    }

    private static bool Cycle(TextWriter log, string phase, bool human)
    {
        int status = RegisterShortcut(out nint binding);
        if (status != 0)
        {
            log.WriteLine($"{phase} register_status={status} unregister=not_applicable");
            Require(status != ParameterError, "registration_parameters");
            if (human) log.WriteLine("background_trigger=untested");
            return false;
        }
        Require(binding != 0, "missing_binding");
        try
        {
            log.WriteLine($"{phase} register_status=0");
            if (!human) return true;

            Console.WriteLine("Fixed shortcut armed for eight seconds.");
            status = WaitForShortcut(out int matched, out int background);
            log.WriteLine($"receive_status={status}");
            Require(status == 0, "receive");
            string result = matched == 0 ? "not_observed" :
                background == 1 ? "observed_inactive" : "focus_unconfirmed";
            log.WriteLine($"background_trigger={result}");
            return matched == 1 && background == 1;
        }
        finally
        {
            int release = UnregisterShortcut(binding);
            log.WriteLine($"{phase} unregister_status={release}");
            Require(release == 0, "unregister");
        }
    }

    public static int Main(string[] args)
    {
        if (args.Length != 2 || args[1] is not ("initial" or "relaunch" or "human") ||
            !OperatingSystem.IsMacOSVersionAtLeast(15) || RuntimeInformation.ProcessArchitecture != Architecture.Arm64 ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CCP_USERDATA_DIR")))
            return 2;

        using var log = new StreamWriter(args[0], append: true) { AutoFlush = true };
        try
        {
            string phase = args[1];
            bool human = phase == "human";
            int Finish(int code)
            {
                log.WriteLine($"completed={phase} exit={code}");
                return code;
            }

            log.WriteLine($"launch={phase} pid={Environment.ProcessId}");
            Access before = Access.Read(log, "before");
            if (before.Secure != 0 || (human && before != default))
            {
                log.WriteLine("registration=skipped background_trigger=untested reason=unsuitable_session");
                return Finish(Finding);
            }
            if (!human) log.WriteLine("background_trigger=untested");
            int status = TestQueue(out int matched);
            log.WriteLine($"local_fixture_status={status} local_fixture_match={matched}");
            Require(status == 0 && matched == 1, "local_fixture");

            bool ok = Cycle(log, phase, human);
            if (ok && phase == "initial") ok = Cycle(log, "rebind", false);
            Access after = Access.Read(log, "after");
            if (after != before) log.WriteLine("condition_changed=true");
            if (before != default) log.WriteLine("permissionless_evidence=unavailable");
            return Finish(ok && before == default && after == default ? 0 : Finding);
        }
        catch (InvalidOperationException failure)
        {
            Console.Error.WriteLine($"Panic probe failed at {failure.Message}");
            return 2;
        }
    }
}
