using System;
using System.Collections.Generic;
namespace ConditioningControlPanel.Services;
/// <summary>The Trigger Bubbles effect-type list (AppSettings.BubbleTriggerVariants) holds each id once.
/// ccp-bugs #1793: settings saved with every type twice kept a type on after its untick, because the
/// untick took out one copy only.</summary>
public static class BubbleTriggerVariantList
{
    /// <summary>A copy in the same order with repeats and blanks dropped (null reads as empty).</summary>
    public static List<string> Distinct(IEnumerable<string>? ids)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>();
        if (ids == null) return list;
        foreach (var id in ids)
            if (!string.IsNullOrEmpty(id) && seen.Add(id)) list.Add(id);
        return list;
    }

    /// <summary>The list after a tick (adds the id once) or an untick (takes out every copy).</summary>
    public static List<string> Toggle(IEnumerable<string>? ids, string id, bool on)
    {
        var list = Distinct(ids);
        if (on) { if (!list.Contains(id)) list.Add(id); }
        else list.RemoveAll(x => x == id);
        return list;
    }
}
