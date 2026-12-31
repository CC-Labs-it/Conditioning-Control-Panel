using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Chaos;

/// <summary>WPF origin/main:ConditioningControlPanel/Services/Chaos/HtLinkPool.cs:15-58:
/// HTTPS video URLs for HtLinkPayload from per-mod overrides and the active mod or builtin pool.</summary>
internal static class HtLinkPool
{
    private static readonly Random Rng = new();

    /// <summary>All currently known HTTPS video URLs (per-mod overrides, then active mod or builtin pool).</summary>
    internal static IReadOnlyList<string> AllUrls()
    {
        var urls = new List<string>();
        bool hasOverride = false;
        try
        {
            var mod = CoreSettings.Current?.ActiveModId;
            var byMod = CoreSettings.Current?.VideoLinksByMod;
            if (!string.IsNullOrEmpty(mod) && byMod != null &&
                byMod.TryGetValue(mod, out var overrides) && overrides != null)
            {
                hasOverride = true;
                foreach (var kv in overrides)
                    if (IsHttps(kv.Value)) urls.Add(kv.Value);
            }
        }
        catch (Exception ex) { Log.Debug("HtLinkPool overrides: {E}", ex.Message); }

        try
        {
            // Respect an explicit emptied per-mod override (WPF origin/main:ConditioningControlPanel/AvatarTube/AvatarTubeWindow.Speech.cs:1338).
            if (!hasOverride || urls.Count > 0)
            {
                var pool = CoreMods.Service?.GetVideoLinks();
                var source = pool is { Count: > 0 }
                    ? pool
                    : hasOverride ? null : CoreModsHooks.KnownVideoLinksProvider?.Invoke() ?? HypnotubeDefaultLinks.KnownVideoTitles;
                if (source != null)
                    foreach (var kv in source)
                        if (IsHttps(kv.Value)) urls.Add(kv.Value);
            }
        }
        catch (Exception ex) { Log.Debug("HtLinkPool builtin: {E}", ex.Message); }

        return urls.Distinct().ToList();
    }

    /// <summary>Pick a random pool URL, or null if the pool is empty.</summary>
    internal static string? PickRandom()
    {
        var urls = AllUrls();
        return urls.Count == 0 ? null : urls[Rng.Next(urls.Count)];
    }

    private static bool IsHttps(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
}
