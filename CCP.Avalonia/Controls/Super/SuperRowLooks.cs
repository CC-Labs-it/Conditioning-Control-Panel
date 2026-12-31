using System.Collections.Generic;
using ConditioningControlPanel.Emblems;

namespace ConditioningControlPanel.Avalonia.Controls.Super;

/// <summary>How the emblem of a Many / Most / Often row reads its slider (WPF <c>RowLabel.Value</c> binding).</summary>
public enum SuperRowValue
{
    /// <summary>No value binding: the emblem draws its stock picture.</summary>
    None,
    /// <summary><c>Value="{Binding Value, ElementName=Slider...}"</c>: the slider's raw value.</summary>
    Raw,
    /// <summary><c>RowFraction.Inverse</c> over value, maximum, minimum ("every N seconds": bigger = less often).</summary>
    Inverse,
}

/// <summary>One gold-box row's Readable Rows look: its emblem, the stack's subject, the emblem's value and the unit under the number.</summary>
public readonly record struct SuperRowLook(EmblemKind Emblem, EmblemSubject Subject = EmblemSubject.Image,
    SuperRowValue Value = SuperRowValue.None, string? UnitKey = null);

/// <summary>
/// The emblem every gold-box row wears on WPF 7.4.5, read off the XAML rows of each Super box
/// (FlashFeatureControl DeckRows, PinkFilterFeatureControl SteamRows, SpiralFeatureControl PoolRows,
/// SubliminalFeatureControl AfterglowRows, BouncingTextFeatureControl ScrawlRows, VideoFeatureControl
/// LightsDownRows, BrainDrainFeatureControl UndertowRows, BubblePopFeatureControl FrothRows). Keyed by
/// the row's loc key, so a row built anywhere (the Froth rows live in the BubblePop page) wears the same
/// picture: one meaning, one picture in every box. A key not listed draws a label with no emblem.
/// </summary>
public static class SuperRowLooks
{
    private static readonly Dictionary<string, SuperRowLook> Looks = new()
    {
        // Deck (flash page)
        ["super_deck_fewest"] = new(EmblemKind.Flip),
        ["super_deck_most"] = new(EmblemKind.Flip),
        ["super_deck_reach"] = new(EmblemKind.Reacts),
        // Steam (pink filter page)
        ["super_steam_words"] = new(EmblemKind.Words),
        ["super_steam_creep"] = new(EmblemKind.Fast),
        ["super_steam_reach"] = new(EmblemKind.Fog),
        ["super_steam_size"] = new(EmblemKind.Big),
        ["super_steam_return"] = new(EmblemKind.Fast),
        ["super_steam_drift"] = new(EmblemKind.Motion),
        ["super_creep_cap"] = new(EmblemKind.Most, Value: SuperRowValue.Raw, UnitKey: "row_unit_at_most"),
        // Whirlpool (spiral page)
        ["super_pool_size"] = new(EmblemKind.Big),
        ["super_pool_smallest"] = new(EmblemKind.Big),
        ["super_pool_centred"] = new(EmblemKind.Where),
        ["super_pool_restless"] = new(EmblemKind.Reacts),
        ["super_pool_spiral"] = new(EmblemKind.Spiral),
        ["super_pool_every"] = new(EmblemKind.Often, Value: SuperRowValue.Inverse),
        ["super_moving_pops"] = new(EmblemKind.Reacts),
        ["super_pool_drags"] = new(EmblemKind.Reacts),
        ["super_pool_drags_fog"] = new(EmblemKind.Fog),
        ["super_pool_drags_pictures"] = new(EmblemKind.Many, EmblemSubject.Image),
        ["super_pool_drags_bubbles"] = new(EmblemKind.Many, EmblemSubject.Bubble),
        ["super_pool_drags_words"] = new(EmblemKind.Words),
        // Afterglow (subliminal page)
        ["super_afterglow_also_base"] = new(EmblemKind.Words),
        ["super_afterglow_words"] = new(EmblemKind.Many, EmblemSubject.Word, SuperRowValue.Raw),
        ["super_afterglow_hold"] = new(EmblemKind.Long),
        ["super_afterglow_ghost"] = new(EmblemKind.Clear),
        // Scrawl (bouncing text page)
        ["super_scrawl_life"] = new(EmblemKind.Long),
        ["super_scrawl_cap"] = new(EmblemKind.Most, Value: SuperRowValue.Raw, UnitKey: "row_unit_at_most"),
        ["super_scrawl_size"] = new(EmblemKind.Big),
        ["super_scrawl_slam"] = new(EmblemKind.Stamp),
        // Lights Down (video page)
        ["super_lights_darkness"] = new(EmblemKind.Lamp),
        ["super_lights_dim_speed"] = new(EmblemKind.Fast),
        ["super_lights_return_speed"] = new(EmblemKind.Fast),
        ["super_lights_follow"] = new(EmblemKind.Eye),
        // Undertow (Brain Drain page)
        ["super_undertow_size"] = new(EmblemKind.Big),
        ["super_undertow_shrink"] = new(EmblemKind.Fast),
        ["super_undertow_widen"] = new(EmblemKind.Click),
        // Froth (bubble pop page)
        ["super_froth_size"] = new(EmblemKind.Big),
        ["super_froth_reach"] = new(EmblemKind.Reacts),
        ["super_froth_push"] = new(EmblemKind.Click),
    };

    /// <summary>The look of the row titled <paramref name="key"/>, or null for a row WPF draws without an emblem.</summary>
    public static SuperRowLook? For(string key) => Looks.TryGetValue(key, out var look) ? look : null;

    /// <summary>Every key with a look (tests check each one resolves and each box's rows are all listed).</summary>
    public static IReadOnlyCollection<string> Keys => Looks.Keys;
}
