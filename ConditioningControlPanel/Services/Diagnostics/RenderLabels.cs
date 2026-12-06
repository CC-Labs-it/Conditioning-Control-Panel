namespace ConditioningControlPanel.Services;

/// <summary>
/// How a hang report and a bug report name the render path (ccp-bugs #1808: "compositor=on" only meant
/// the engine object existed, so a player on the legacy per-window renderer read as unified). Pure, so
/// the wording has a test.
/// </summary>
internal static class RenderLabels
{
    /// <summary>The tracker keeps 80 characters of the bug report's mod field.</summary>
    internal const int ModFieldMax = 80;

    /// <summary>"unified" when effects go to the overlay compositor (App.CompositorEnabled), else "legacy".</summary>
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
}
