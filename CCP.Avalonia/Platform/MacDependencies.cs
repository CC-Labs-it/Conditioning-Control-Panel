using System;
using System.Collections.Generic;
using System.IO;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

// Inventory files shipped with the arm64 build. Never dlopen a second copy of
// an engine or change the native resolver, plugin path or device permissions.
internal static class MacDependencies
{
    private static readonly string[] Native =
    {
        "libAvaloniaNative.dylib", "libSkiaSharp.dylib", "libOpenCvSharpExtern.dylib",
        "libonnxruntime.dylib", "libsherpa-onnx-c-api.dylib", "libonnxruntime.1.24.4.dylib", "libvosk.dylib"
    };

    private static readonly string[] Vlc =
    {
        "libvlc.dylib", "libvlccore.dylib", "vlc/plugins/libvmem_plugin.dylib", "vlc/plugins/libauhal_plugin.dylib"
    };

    internal static IReadOnlyList<string> Missing(string app, Func<string, bool> exists)
    {
        var bin = new DirectoryInfo(app);
        var contents = bin.Name == "MacOS" && bin.Parent?.Name == "Contents" ? bin.Parent : null;
        var missing = new List<string>();
        foreach (var name in Native)
        {
            if (exists(Path.Combine(bin.FullName, name))) continue;
            // A plain dotnet build can retain NuGet's RID folders. The app bundle
            // and the RID-specific build put these next to the executable.
            if (contents == null && (exists(Path.Combine(bin.FullName, "runtimes", "osx-arm64", "native", name)) ||
                exists(Path.Combine(bin.FullName, "runtimes", "osx", "native", name)))) continue;
            missing.Add(name);
        }

        var root = contents == null ? bin.FullName : Path.Combine(contents.FullName, "Resources");
        var lib = Path.Combine(root, "libvlc", "osx-arm64", "lib");
        foreach (var relative in Vlc)
            if (!exists(Path.Combine(lib, relative.Replace('/', Path.DirectorySeparatorChar))))
                missing.Add(Path.GetFileName(relative));
        return missing;
    }

    internal static void Check()
    {
        if (!OperatingSystem.IsMacOS()) return;
        try
        {
            Log.Information("[MacPerf] {Runtime}, {Memory}", MacPerf.RuntimeLine(), MacPerf.MemoryLine());
            var missing = Missing(AppContext.BaseDirectory, File.Exists);
            if (missing.Count == 0)
                Log.Information("[MacDependencies] All expected native files present");
            else
                Log.Warning("[MacDependencies] Missing native files: {Files}", string.Join(", ", missing));
        }
        catch (Exception ex) { Log.Debug("[MacDependencies] inventory unavailable ({Type})", ex.GetType().Name); }
    }
}
