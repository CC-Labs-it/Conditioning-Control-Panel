using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct State
    {
        public int Level, Floating, Collection, FlagsMatch, Ignores, Opaque, Visible, Key;
        public int Titled, FullScreen, ActiveSpace, HasParent, ParentMatches, Policy, Active;
    }

    [DllImport("OverlayWindow")] internal static extern int configure(nint handle);
    [DllImport("OverlayWindow")] internal static extern int trial(nint handle, int inside);
    [DllImport("OverlayWindow")] internal static extern int observe(nint handle, nint owner, out State state);
    [DllImport("OverlayWindow")] internal static extern int active();
    [DllImport("OverlayWindow")] internal static extern int captureId(nint handle);
    [DllImport("OverlayWindow")] internal static extern int validatePng(string path);

    internal static nint Handle(Window? window)
    {
        var handle = window?.TryGetPlatformHandle();
        return handle?.HandleDescriptor?.ToUpperInvariant() is "NSWINDOW" or "NSVIEW" ? handle.Handle : 0;
    }
}

// Supply only the read-only settings used by the linked GentleVisuals source.
namespace ConditioningControlPanel
{
    internal sealed record CoreSettings(bool GentleVisuals, double GentleFadeSeconds, double GentleSpeed)
    {
        public static CoreSettings Service { get; } = new(true, 0.75, 0.5);
        public CoreSettings Current => this;
    }
}
