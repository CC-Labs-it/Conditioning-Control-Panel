using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>The moving wallpaper this platform can draw, or null (Static stands in, as WPF's FallBackToStatic).</summary>
internal static class DynamicWallpaperFactory
{
    internal static IDynamicWallpaper? Create(WallpaperHost host) => null;
}
