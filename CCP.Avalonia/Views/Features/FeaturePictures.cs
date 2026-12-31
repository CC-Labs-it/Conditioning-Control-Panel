using System;
using System.Collections.Generic;
using Avalonia.Media.Imaging;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Services.UI;

namespace ConditioningControlPanel.Avalonia.Views.Features;

/// <summary>
/// The pictures a feature wore before the neon signs, the active mod's own first. The one switch (<see cref="NeonIcons"/>)
/// decides for Home, the side rail and Studio together: a mod keeps the look it always had until its wearer asks for neon.
/// </summary>
internal static class FeaturePictures
{
    // Studio keys and the matching sign keys. Null: that page never had a picture and wears its plain icon.
    private static readonly Dictionary<string, string?> Files = new(StringComparer.Ordinal)
    {
        ["flash"] = "flash.png", ["video"] = "mandatory_videos.png", ["spiral"] = "spiral_overlay.png",
        ["subliminal"] = "subliminal.png", ["sub"] = "subliminal.png",
        ["pinkfilter"] = "Pink_filter.png", ["pink"] = "Pink_filter.png",
        ["bubbles"] = "Bubble_pop.png", ["pop"] = "Bubble_pop.png",
        ["bubblecount"] = "Bubble_count.png", ["count"] = "Bubble_count.png",
        ["lockcard"] = "Phrase_Lock.png", ["lock"] = "Phrase_Lock.png",
        ["bouncingtext"] = "bouncing_text.png", ["bounce"] = "bouncing_text.png",
        ["mindwipe"] = "Mind_Wipers.png", ["wipe"] = "Mind_Wipers.png",
        ["braindrain"] = "brain_drain.png", ["drain"] = "brain_drain.png",
        ["wallpaper"] = "wallpaper.png", ["haptics"] = "vibe.png",
        ["visuals"] = null, ["scheduler"] = null, ["ramp"] = null, ["session"] = "deeper_editor.png",
    };

    private static readonly Dictionary<string, Bitmap?> Loaded = new(StringComparer.Ordinal);

    static FeaturePictures() => CoreMods.ModChanged += (_, _) => { lock (Loaded) Loaded.Clear(); };

    /// <summary>True when this feature shows its old face now.</summary>
    internal static bool Wears(string key) => Files.ContainsKey(key) && !NeonIcons.IsOn;

    /// <summary>The picture, or null for a page that never had one (or whose file will not load).</summary>
    internal static Bitmap? For(string key)
    {
        if (!Files.TryGetValue(key, out var file) || file == null) return null;
        lock (Loaded)
        {
            if (Loaded.TryGetValue(file, out var known)) return known;
            return Loaded[file] = ModArt.TryLoad("features/" + file, 640);
        }
    }

    internal static IconKind Glyph(string key) => key switch
    {
        "scheduler" => IconKind.Calendar,
        "ramp" => IconKind.ArrowTrending,
        _ => IconKind.Eye,
    };

    /// <summary>The middle part of the picture that fills a box of this shape.</summary>
    internal static global::Avalonia.Rect Crop(Bitmap picture, global::Avalonia.Size box)
    {
        double w = picture.Size.Width, h = picture.Size.Height, k = Math.Max(box.Width / w, box.Height / h);
        double cw = box.Width / k, ch = box.Height / k;
        return new global::Avalonia.Rect((w - cw) / 2, (h - ch) / 2, cw, ch);
    }
}
