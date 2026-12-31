using System;

namespace ConditioningControlPanel.Services.Chaos;

/// <summary>
/// WPF Services/Chaos/ChaosBubbleHints.cs (7.4.5), moved to Core under its own name so the WPF head's copy keeps
/// compiling: a small pill under every chaos bubble whose verb the player has not yet performed correctly. The first
/// correct play marks the verb learned in chaos_meta, the pill leaves every bubble at once and never shows again.
/// The texts are WPF's English literals in every language, as WPF shows them.
/// </summary>
public static class ChaosVerbHints
{
    /// <summary>WPF KeyFor: the learned-set key for a spec's archetype, per variant for the regular pool; null = no hint.</summary>
    public static string? KeyFor(EffectBubbleSpec? spec)
    {
        if (spec == null) return null;
        if (spec.IsSweeper) return null;
        if (spec.IsDarter) return "rabbit";
        if (spec.IsFreeze) return "freeze";
        if (spec.IsTease) return "tease";
        if (spec.IsBrittle) return "brittle";
        if (spec.IsEscort || spec.IsChaperoneLive) return "chaperone";
        if (spec.IsEcho) return "echo";
        if (spec.IsBoundHalf) return "bound";
        if (spec.IsGolden) return "golden";
        if (spec.IsHeart) return "heart";
        if (spec.IsDroplet) return "droplet";
        if (spec.IsPrism) return "prism";
        if (spec.PayMult >= 2.0) return "heavy";
        return (spec.IsLive ? "live:" : "treat:") + spec.VariantId;
    }

    /// <summary>WPF TextFor, word for word: WPF writes these as English literals, so every language reads them in
    /// English on both heads. The Chaperone pair shares one learned key but each half teaches its side. Empty = no pill.</summary>
    public static string TextFor(EffectBubbleSpec? spec)
    {
        if (spec == null) return "";
        if (spec.IsChaperoneLive) return "pop my escort first";
        if (spec.IsEscort) return "pop me first";
        string? key = KeyFor(spec);
        if (key == null) return "";
        if (key.StartsWith("live:", StringComparison.Ordinal)) return "hold to snap";
        if (key.StartsWith("treat:", StringComparison.Ordinal)) return "click to pop";
        return key switch
        {
            "rabbit" => "click to catch",
            "freeze" => "click to freeze",
            "tease" => "don't touch. let it leave",
            "brittle" => "glass. dodge it",
            "echo" => "hold fully or it splits",
            "bound" => "hold both. fast",
            "golden" => "pop for gold",
            "heart" => "click. +1 resistance",
            "droplet" => "catch the gold",
            "prism" => "pop. pays 10x",
            "heavy" => "click. pays x3",
            _ => "",
        };
    }

    /// <summary>WPF IsLearned: any meta hiccup fails toward no hint clutter.</summary>
    public static bool IsLearned(string key)
    {
        try { return ChaosMeta.State.BubbleHintsLearned.Contains(key); }
        catch { return true; }
    }

    /// <summary>WPF MarkLearned: persist the verb. The head reads the learned set each frame, so every pill wearing
    /// the key leaves at once (WPF HideChaosHints). Safe with null and repeats.</summary>
    public static void MarkLearned(string? key)
    {
        if (string.IsNullOrEmpty(key)) return;
        try
        {
            if (ChaosMeta.State.BubbleHintsLearned.Add(key)) ChaosMeta.Save();
        }
        catch { /* WPF swallows a meta hiccup here too */ }
    }
}
