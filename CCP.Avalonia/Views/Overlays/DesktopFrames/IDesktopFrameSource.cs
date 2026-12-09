using Avalonia;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>
/// Where Brain Drain's desktop frames come from on a head without the Windows GDI shrink: one small, opaque,
/// UNBLURRED BGRA picture of a monitor with this app's own overlays left out (WPF <c>BrainDrainCapturePump</c>'s
/// <c>StretchBlt</c> without <c>CAPTUREBLT</c>). The pump (<see cref="BrainDrainCapturePump"/>) calls
/// <see cref="Capture"/> on its own worker thread and blurs and melts what comes back; nothing here touches the UI.
/// </summary>
internal interface IDesktopFrameSource
{
    /// <summary>A short name for logs ("x11", "portal").</summary>
    string Name { get; }

    /// <summary>The monitor at <paramref name="monitor"/> (virtual-desktop device pixels) shrunk to 1/<paramref name="downscale"/>
    /// (even sizes, at least 2), or null when no frame can be had right now. Worker thread.</summary>
    BrainDrainCapturePump.Frame? Capture(PixelRect monitor, int downscale);
}
