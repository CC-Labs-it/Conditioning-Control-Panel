using System;
using System.IO;
using System.Runtime.InteropServices;

namespace ConditioningControlPanel.Avalonia.Platform;

// The IOKit query is in the same arm64 library as the desktop presenter.
// Both the compositor and the background look baker call it on the UI thread.
// A missing library, an unavailable reading and backup power all defer work.
internal static class MacExternalPower
{
    internal static bool Connected => OperatingSystem.IsMacOSVersionAtLeast(15)
        && RuntimeInformation.ProcessArchitecture == Architecture.Arm64
        && Confirmed(ccp_wallpaper_external_power);

    internal static bool Confirmed(Func<int> read)
    {
        try { return read() == 1; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException
            or BadImageFormatException or IOException) { return false; }
    }

    [DllImport("libCCPWallpaper.dylib")]
    private static extern int ccp_wallpaper_external_power();
}
