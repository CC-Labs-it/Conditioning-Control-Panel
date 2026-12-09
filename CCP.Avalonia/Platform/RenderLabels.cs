using System;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// WPF Services/Diagnostics/RenderLabels.cs: how the bug report names the render path (ccp-bugs #1808). On
/// this head the unified path is the shared overlay host, taken when <c>AppSettings.UnifiedOverlayHost</c> is
/// on (WPF App.CompositorEnabled; this head has no --overlay-host launch flag and its host always exists).
/// </summary>
internal static class RenderLabels
{
    /// <summary>The tracker keeps 80 characters of the bug report's mod field.</summary>
    internal const int ModFieldMax = 80;

    internal static string Renderer(bool compositorEnabled) => compositorEnabled ? "unified" : "legacy";

    internal static string OnOff(bool on) => on ? "on" : "off";

    /// <summary>The bug report's "Active mod:" header value: the mod id, then the renderer and Auto
    /// performance. The mod id is cut first so the two diagnostics always fit in the field.</summary>
    internal static string ModHeader(string? modId, bool compositorEnabled, bool autoPerformance)
    {
        var tail = " | renderer=" + Renderer(compositorEnabled) + " | autoPerformance=" + OnOff(autoPerformance);
        var mod = string.IsNullOrEmpty(modId) ? "unknown" : modId;
        int room = ModFieldMax - tail.Length;
        if (mod.Length > room) mod = mod.Substring(0, room);
        return mod + tail;
    }

    /// <summary>WPF App.xaml.cs:462-464 with App.RenderFlag (:1143-1147): a flag read never throws.</summary>
    internal static string ActiveModHeader(string mod) => ModHeader(mod,
        Flag(() => CoreSettings.Current.UnifiedOverlayHost, false),
        Flag(() => CoreSettings.Current.AutoPerformanceMode, true));

    private static bool Flag(Func<bool> read, bool fallback)
    {
        try { return read(); }
        catch { return fallback; }
    }
}
