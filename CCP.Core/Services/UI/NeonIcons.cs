using System;
using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Services.UI;

/// <summary>Which face the Home tiles wear: the neon signs or the pictures (owner, 2026-12-24). CCP Default opens on
/// the neon signs. Every other mod opens on its own pictures; switching the signs on there lasts until the mod changes.</summary>
public static class NeonIcons
{
    /// <summary>The switch moved, the mod changed or the settings were replaced. May be raised off the UI thread.</summary>
    public static event Action? Changed;

    static NeonIcons() => CoreMods.ModChanged += (_, _) => Changed?.Invoke();

    /// <summary>Reads the mod actually worn: settings learn about a switch a moment later.</summary>
    public static bool IsOn => IsOnFor(CoreSettings.Current, CoreMods.ActiveModId);

    public static bool IsOnFor(AppSettings s, string modId) => IsDefault(modId)
        ? s.NeonIconsOnDefault
        : string.Equals(s.NeonIconsMod, modId, StringComparison.OrdinalIgnoreCase);

    public static void Set(bool on)
    {
        if (IsOn == on) return;
        var modId = CoreMods.ActiveModId;
        if (IsDefault(modId)) CoreSettings.Current.NeonIconsOnDefault = on;
        else CoreSettings.Current.NeonIconsMod = on ? modId : "";
        CoreSettings.Save();
        Changed?.Invoke();
    }

    /// <summary>Another settings object took over (a cloud restore, a reset): the tiles and the switch read it again.</summary>
    public static void Refresh() => Changed?.Invoke();

    private static bool IsDefault(string modId) =>
        string.Equals(modId, BuiltInMods.CCPDefaultId, StringComparison.OrdinalIgnoreCase);
}
