using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace ConditioningControlPanel.Avalonia.Platform;

internal static class MacVlcNative
{
    private static readonly Lazy<string> Runtime = new(Prepare);
    internal static string DirectoryPath => Runtime.Value;

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "setenv", SetLastError = true)]
    private static extern int SetEnv(string name, string value, int overwrite);

    internal static string[] WithOutput(string[] options) =>
        options.Any(o => o.StartsWith("--aout", StringComparison.Ordinal))
            ? options : options.Prepend("--aout=auhal").ToArray();

    internal static string LibraryPath(string app)
    {
        var dir = new DirectoryInfo(app);
        var root = dir.Name == "MacOS" && dir.Parent?.Name == "Contents"
            ? Path.Combine(dir.Parent.FullName, "Resources") : dir.FullName;
        return Path.Combine(root, "libvlc", "osx-arm64", "lib");
    }

    private static string Prepare()
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(15) || RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
            throw new PlatformNotSupportedException();
        var lib = LibraryPath(AppContext.BaseDirectory);
        var plugins = Path.Combine(lib, "vlc", "plugins");
        if (plugins.Contains(':') || !File.Exists(Path.Combine(lib, "libvlc.dylib")) ||
            !File.Exists(Path.Combine(lib, "libvlccore.dylib")) ||
            !File.Exists(Path.Combine(plugins, "libvmem_plugin.dylib")) ||
            !File.Exists(Path.Combine(plugins, "libauhal_plugin.dylib")))
            throw new DllNotFoundException("Incomplete Mac LibVLC runtime");
        // The native loader queries getenv directly. Do this before starting the background engine.
        if (SetEnv("VLC_PLUGIN_PATH", plugins, 1) != 0)
            throw new InvalidOperationException("Unable to select Mac LibVLC plugins");
        Environment.SetEnvironmentVariable("VLC_PLUGIN_PATH", plugins);
        return lib;
    }
}
