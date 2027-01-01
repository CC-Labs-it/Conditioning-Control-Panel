using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using ConditioningControlPanel.Services;

internal static class Program
{
    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [DllImport(CF)] private static extern nint CFBundleGetMainBundle();
    [DllImport(CF)] private static extern nint CFBundleGetIdentifier(nint bundle);
    [DllImport(CF)] private static extern byte CFStringGetCString(nint value, [Out] byte[] buffer,
        nint size, uint encoding);

    private static string? BundleId()
    {
        var bundle = CFBundleGetMainBundle();
        var id = bundle == 0 ? 0 : CFBundleGetIdentifier(bundle);
        var bytes = new byte[128];
        const uint utf8 = 0x08000100;
        return id != 0 && CFStringGetCString(id, bytes, bytes.Length, utf8) != 0
            ? Encoding.UTF8.GetString(bytes, 0, Array.IndexOf(bytes, (byte)0)) : null;
    }

    private static int Main(string[] args)
    {
        // A direct open of the artifact must never fall back to a real profile.
        string? home = Environment.GetEnvironmentVariable("HOME");
        string? dir = Environment.GetEnvironmentVariable("CCP_USERDATA_DIR");
        if (!OperatingSystem.IsMacOSVersionAtLeast(15) || RuntimeInformation.ProcessArchitecture != Architecture.Arm64
            || args.Length != 1 || args[0] is not ("--init" or "--resume")
            || home is null || !Path.IsPathFullyQualified(home) || dir is null
            || dir != Path.Combine(home, "ccp") || !Directory.Exists(dir))
            return 2;

        SandboxNet.Install();
        if (!SandboxNet.Active || SandboxNet.Allows(new Uri("https://offline.invalid/")))
            return 3;

        // Only this two-flag fixture survives between launches. No desktop services are started.
        string file = Path.Combine(dir, "settings.json");
        if (args[0] == "--init")
        {
            using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(stream, new { OfflineMode = true, GentleVisuals = true });
        }
        using var settings = JsonDocument.Parse(File.ReadAllBytes(file));
        if (!settings.RootElement.GetProperty("OfflineMode").GetBoolean()
            || !settings.RootElement.GetProperty("GentleVisuals").GetBoolean())
            return 4;

        var id = BundleId();
        if (id is null) return 5;
        Console.WriteLine($"ready {Environment.ProcessId} {id}");
        Console.Out.Flush();
        if (Console.ReadLine() != "quit") return 6;
        Console.WriteLine("bye");
        return 0;
    }
}
