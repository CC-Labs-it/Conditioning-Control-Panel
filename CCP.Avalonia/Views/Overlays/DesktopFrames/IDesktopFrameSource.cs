using Avalonia;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>What the first-frame watchdog knows about one requested display.</summary>
internal enum FrameStart { Waiting, Granted, Unshared, Failed }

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

    /// <summary>False once the desktop refused frames for this session (a cancelled portal dialog): the drain then
    /// falls back as if there were no source.</summary>
    bool Usable => true;

    /// <summary>True while frames are on their way but not here yet (the portal's share dialog is open): the drain's
    /// first-frame watchdog waits instead of telling the player capture failed.</summary>
    bool Pending => false;

    /// <summary>A frame from another display cannot satisfy this monitor's startup check.</summary>
    FrameStart Startup(PixelRect monitor) => Pending ? FrameStart.Waiting : FrameStart.Granted;

    /// <summary>An explicit retry after a failed capture may need a different set of shared screens.</summary>
    void RetryCapture(bool chooseScreens) { }

    /// <summary>Withdraw a pending request and stop sharing when the effect is no longer wanted.</summary>
    void StopCapture() { }

    /// <summary>The blurred frame the drain host now shows on <paramref name="monitor"/> (the pump's output). A source
    /// whose frames include our own host (the Wayland stream) takes it back out; X11 never sees the host.</summary>
    void Shown(PixelRect monitor, BrainDrainCapturePump.Frame blurred) { }
}
