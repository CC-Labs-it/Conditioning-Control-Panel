using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace ConditioningControlPanel.Services.Glassroad;

// WPF GlassroadRules.PicturesOn / PicturesFeed: the race's consent gate and pictures wire.
internal static class GlassroadPictures
{
    public const string SettingKey = "media.remoteConsent";
    public const int Rows = 12;
    public const int Step = 6;

    /// <summary>B2 (owner 2026-10-29, handoff-1029/B2-RT-LINUX-DECISIONS.md) held Scrolller back on the Linux race host
    /// until its race view had a request gate of its own; the owner's call of 2026-11-11 (handoff-1114/LINUX-STANDING.md)
    /// wants Scrolller in the Linux race once it has. The page never fetches a picture itself: the host's pool fetches
    /// with the honest client and serves each copy from its own loopback server (device origin, WPF's rule), so the gate is
    /// the race view refusing scrolller.com outright, which both Linux views do (the Electron shell's request filter and
    /// ScrolllerWebKitFilter on the WebKitGTK fallback). A Linux host whose view is not gated still offers none; every
    /// other host follows the WPF rule. The head reads the OS once (GlassroadHostRules.LinuxHost) and passes it here.</summary>
    public static bool HostOffersRemote(bool linuxHost, bool linuxViewGated) => !linuxHost || linuxViewGated;

    /// <summary>WPF GlassroadRules.PicturesOn behind <see cref="HostOffersRemote"/>: a host that offers no remote
    /// pictures is off whatever the settings say, and no caller can leave the rule out.</summary>
    public static bool On(bool? own, string? source, bool consent, bool offline, bool hostOffersRemote)
        => hostOffersRemote && consent && !offline && (own == true || (own == null
            && !string.Equals(source ?? "local", "local", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Host -> page <c>scrolller-feed</c>: a window of the pool, wrapping, with no repeats. Clips take up to half
    /// of it, first; stills fill the rest, so the page always has both when the pool does.</summary>
    public static JObject Feed(IReadOnlyList<string> urls, int offset, IEnumerable<(string Id, string Label)> catalog,
        IReadOnlyList<string>? clips = null)
    {
        var rows = new JArray();
        clips ??= Array.Empty<string>();
        int clipRows = Math.Min(clips.Count, urls.Count == 0 ? Rows : Rows / 2);
        int clipStart = clips.Count == 0 ? 0 : (((offset / 2) % clips.Count) + clips.Count) % clips.Count;   // half the clips stay through a turn
        for (int i = 0; i < clipRows; i++)
            rows.Add(new JObject { ["url"] = clips[(clipStart + i) % clips.Count], ["kind"] = "video" });
        int n = Math.Min(urls.Count, Rows - clipRows), start = urls.Count == 0 ? 0 : ((offset % urls.Count) + urls.Count) % urls.Count;
        for (int i = 0; i < n; i++)
            rows.Add(new JObject { ["url"] = urls[(start + i) % urls.Count], ["kind"] = "image" });
        var list = new JArray();
        foreach (var (id, label) in catalog) list.Add(new JObject { ["id"] = id, ["label"] = label });
        return new JObject { ["type"] = "scrolller-feed", ["v"] = 1, ["rows"] = rows, ["catalog"] = list };
    }
}
