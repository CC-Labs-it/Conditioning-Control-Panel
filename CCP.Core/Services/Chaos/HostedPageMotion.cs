using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Services.Chaos;

internal static class HostedPageMotion
{
    /// <summary>The motion level a hosted page's MESSAGE carries (init and settings frames): the member's own
    /// Motion setting, taken down from Full to Reduced while Gentle Visuals is on; Reduced and Off stay as they are.
    /// The Windows animation flag stays out on purpose (ccp-bugs #980). This never feeds <see cref="Argument"/>,
    /// so no browser argument or profile folder changes (B30/B31, review G1/G2, 2026-12-17).</summary>
    internal static MotionLevel ForPage(MotionLevel setting, bool gentleVisuals)
        => gentleVisuals && setting != MotionLevel.Off ? MotionLevel.Reduced : setting;

    /// <summary>"Reduced motion" for a page with two states: anything below Full after <see cref="ForPage"/>.</summary>
    internal static bool Reduced(MotionLevel setting, bool gentleVisuals) => ForPage(setting, gentleVisuals) != MotionLevel.Full;

    internal static string Argument(MotionLevel level) => level == MotionLevel.Off
        ? "--force-prefers-reduced-motion" : "--force-prefers-no-reduced-motion";

    internal static string Merge(string? arguments, MotionLevel level)
    {
        var switches = new Dictionary<string, string>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var token in (arguments ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = token.IndexOf('=');
            var name = eq < 0 ? token : token[..eq];
            if (name is "--force-prefers-reduced-motion" or "--force-prefers-no-reduced-motion") continue;
            if (!switches.ContainsKey(name)) order.Add(name);
            if ((name is "--enable-features" or "--disable-features") && eq >= 0 && switches.TryGetValue(name, out var prior))
            {
                var values = (prior[(prior.IndexOf('=') + 1)..] + "," + token[(eq + 1)..]).Split(',', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal);
                switches[name] = name + "=" + string.Join(',', values);
            }
            else switches[name] = token;
        }
        order.Add(Argument(level));
        switches[Argument(level)] = Argument(level);
        return string.Join(' ', order.Select(name => switches[name]));
    }
}
