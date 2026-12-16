using System;
using System.ComponentModel;
using System.Linq;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Super;
using Xunit;

namespace ConditioningControlPanel.Tests;

/// <summary>
/// Super follows its base feature (owner, 2026-10-01): base main toggle off = the add-on does not
/// run, and the player's own Super switch is left alone so it comes back with the base.
/// </summary>
public class SuperBaseTests
{
    [Theory]
    [InlineData(SuperEffect.FlickerDeck, nameof(AppSettings.FlashEnabled))]
    [InlineData(SuperEffect.InnerBloom, nameof(AppSettings.BubblesEnabled))]
    [InlineData(SuperEffect.Afterglow, nameof(AppSettings.SubliminalEnabled))]
    [InlineData(SuperEffect.Vortex, nameof(AppSettings.SpiralEnabled))]
    [InlineData(SuperEffect.Creep, nameof(AppSettings.PinkFilterEnabled))]
    [InlineData(SuperEffect.LightsDown, nameof(AppSettings.MandatoryVideosEnabled))]
    [InlineData(SuperEffect.Scrawl, nameof(AppSettings.BouncingTextEnabled))]
    [InlineData(SuperEffect.Undertow, nameof(AppSettings.BrainDrainEnabled))]
    public void Each_effect_rides_its_base_toggle(SuperEffect effect, string setting)
    {
        Assert.Equal(setting, SuperBase.SettingFor(effect));
        Assert.Equal(effect, SuperBase.EffectFor(setting));
    }

    [Fact]
    public void The_Deck_is_blocked_by_Clickable_off_and_switching_it_on_clears_the_block()
    {
        // Owner 2026-12-01: a V2 switch that reads on while Clickable off keeps the Deck idle is unintuitive.
        var s = new AppSettings { FlashClickable = false };
        Assert.Equal(nameof(AppSettings.FlashClickable), SuperBase.BlockerFor(SuperEffect.FlickerDeck));
        Assert.Equal(SuperEffect.FlickerDeck, SuperBase.EffectFor(nameof(AppSettings.FlashClickable)));
        Assert.True(SuperBase.IsBlocked(SuperEffect.FlickerDeck, s));
        Assert.False(SuperBase.IsBlocked(SuperEffect.InnerBloom, s));
        SuperBase.Unblock(SuperEffect.FlickerDeck, s);
        Assert.True(s.FlashClickable);
        Assert.False(SuperBase.IsBlocked(SuperEffect.FlickerDeck, s));
        foreach (var e in Enum.GetValues<SuperEffect>())
            if (e != SuperEffect.FlickerDeck) Assert.Null(SuperBase.BlockerFor(e));
    }

    [Fact]
    public void Every_effect_has_its_own_base_and_unrelated_settings_map_to_none()
    {
        var all = Enum.GetValues<SuperEffect>();
        Assert.Equal(all.Length, all.Select(SuperBase.SettingFor).Distinct().Count());
        Assert.Null(SuperBase.EffectFor(nameof(AppSettings.SuperEffectsOn)));
        Assert.Null(SuperBase.EffectFor(null));
        Assert.Null(SuperBase.EffectFor("NoSuchSetting"));
    }

    [Fact]
    public void The_map_reads_the_named_property_and_nothing_else()
    {
        foreach (var effect in Enum.GetValues<SuperEffect>())
        {
            var prop = typeof(AppSettings).GetProperty(SuperBase.SettingFor(effect))!;
            Assert.Equal(typeof(bool), prop.PropertyType);
            var s = new AppSettings();
            prop.SetValue(s, false);
            Assert.False(SuperBase.IsBaseOn(effect, s));
            prop.SetValue(s, true);
            Assert.True(SuperBase.IsBaseOn(effect, s));
        }
    }

    // ccp-bugs #1718: the Brain Drain bubble only plays with the base off, so a base-only gate
    // made every bubble drain V1. A timed drain rides the V2 pick on its own.
    [Theory]
    [InlineData(true, true, false, true)]    // own drain, V2 picked
    [InlineData(false, true, true, true)]    // bubble drain, base off, V2 picked: lit
    [InlineData(false, false, true, false)]  // bubble drain, V2 not picked
    [InlineData(false, true, false, false)]  // nothing running on a timed hold, base off
    [InlineData(true, false, false, false)]
    public void Undertow_lights_a_timed_drain_on_the_V2_pick(bool baseOn, bool selected, bool timed, bool lit)
        => Assert.Equal(lit, SuperBase.UndertowLit(baseOn, selected, timed));

    [Fact]
    public void A_bubble_drain_reads_the_switch_in_the_layer()
    {
        var root = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !System.IO.Directory.Exists(System.IO.Path.Combine(root.FullName, "ConditioningControlPanel", "Resources"))) root = root.Parent;
        Assert.NotNull(root);
        var src = System.IO.File.ReadAllText(System.IO.Path.Combine(
            root!.FullName, "ConditioningControlPanel", "Services", "Compositor", "BrainDrainLayer.cs"));
        Assert.Contains("SuperBase.UndertowLit(", src);
        Assert.Contains("LentBrainDrainActive", src);
    }

    [Fact]
    public void No_settings_means_no_base()
    {
        foreach (var effect in Enum.GetValues<SuperEffect>())
            Assert.False(SuperBase.IsBaseOn(effect, null));
    }

    [Fact]
    public void Base_off_turns_the_add_on_off_whatever_the_switch_or_tier()
    {
        foreach (var e in Enum.GetValues<SuperEffect>())
        {
            Assert.False(SuperBase.IsOn(baseOn: false, hasTier: true, switchedOn: true, e, trying: null));
            // A running weekly try has nothing to ride either.
            Assert.False(SuperBase.IsOn(baseOn: false, hasTier: false, switchedOn: false, e, trying: e));
        }
    }

    [Fact]
    public void Base_on_leaves_the_tier_and_switch_rule_unchanged()
    {
        foreach (var e in Enum.GetValues<SuperEffect>())
        foreach (var tier in new[] { false, true })
        foreach (var sw in new[] { false, true })
        foreach (var trying in new SuperEffect?[] { null, e, (SuperEffect)(((int)e + 1) % 8) })
            Assert.Equal(SuperPreviewRule.IsOn(tier, sw, e, trying), SuperBase.IsOn(true, tier, sw, e, trying));
    }

    [Fact]
    public void Base_toggles_raise_property_changed_with_the_mapped_name()
    {
        // SuperAccess raises Changed off these notifications, so each base setter must notify.
        foreach (var effect in Enum.GetValues<SuperEffect>())
        {
            var s = new AppSettings();
            var prop = typeof(AppSettings).GetProperty(SuperBase.SettingFor(effect))!;
            bool before = (bool)prop.GetValue(s)!;
            string? seen = null;
            ((INotifyPropertyChanged)s).PropertyChanged += (_, a) => { if (a.PropertyName == prop.Name) seen = a.PropertyName; };
            prop.SetValue(s, !before);
            Assert.Equal(effect, SuperBase.EffectFor(seen));
        }
    }
}
