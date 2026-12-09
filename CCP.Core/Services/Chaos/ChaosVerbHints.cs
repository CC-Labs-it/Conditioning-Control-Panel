using System;

namespace ConditioningControlPanel.Services.Chaos;

/// <summary>
/// WPF Services/Chaos/ChaosBubbleHints.cs (7.4.5), moved to Core under its own name so the WPF head's copy keeps
/// compiling: a small pill under every chaos bubble whose verb the player has not yet performed correctly. The first
/// correct play marks the verb learned in chaos_meta, the pill leaves every bubble at once and never shows again.
/// The texts are loc keys (WPF writes the English inline; the en values are WPF's words).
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

    /// <summary>WPF TextFor as a loc key; the Chaperone pair shares one learned key but each half teaches its side.</summary>
    public static string? TextKeyFor(EffectBubbleSpec? spec)
    {
        if (spec == null) return null;
        if (spec.IsChaperoneLive) return "chaos_hint_chaperone_live";
        if (spec.IsEscort) return "chaos_hint_escort";
        string? key = KeyFor(spec);
        if (key == null) return null;
        if (key.StartsWith("live:", StringComparison.Ordinal)) return "chaos_hint_live";
        if (key.StartsWith("treat:", StringComparison.Ordinal)) return "chaos_hint_treat";
        return key switch
        {
            "rabbit" => "chaos_hint_rabbit",
            "freeze" => "chaos_hint_freeze",
            "tease" => "chaos_hint_tease",
            "brittle" => "chaos_hint_brittle",
            "echo" => "chaos_hint_echo",
            "bound" => "chaos_hint_bound",
            "golden" => "chaos_hint_golden",
            "heart" => "chaos_hint_heart",
            "droplet" => "chaos_hint_droplet",
            "prism" => "chaos_hint_prism",
            "heavy" => "chaos_hint_heavy",
            _ => null,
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
