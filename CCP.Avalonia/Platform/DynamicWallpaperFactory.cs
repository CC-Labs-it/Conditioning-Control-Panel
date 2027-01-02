using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>The moving wallpaper this platform draws: WPF's DirectComposition visual behind the icons on Windows, a
/// desktop-type X11 window on Linux and passive pictures below the desktop icons on Mac.</summary>
internal static class DynamicWallpaperFactory
{
    internal static IDynamicWallpaper? Create(WallpaperHost host)
    {
        if (System.OperatingSystem.IsWindows()) return new WindowsDynamicWallpaper(host);
        if (System.OperatingSystem.IsLinux()) return new X11DynamicWallpaper(host);
        if (System.OperatingSystem.IsMacOS() && MacWallpaperPlatform.Allowed && MacWallpaperOutput.Packaged)
            return new MacDynamicWallpaper(host);
        return null;
    }
}
