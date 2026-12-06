using System;
using System.Collections.Generic;
using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Services.Super
{
    /// <summary>
    /// Super follows its base feature (owner, 2026-10-01): when a feature's main toggle is off,
    /// its Super add-on does not run. The player's own Super switch is never touched, so turning
    /// the base back on brings the add-on back. This class is the map and the rule, with no WPF
    /// and no App: <see cref="SuperAccess.IsOn"/> reads the live settings through it.
    /// </summary>
    public static class SuperBase
    {
        /// <summary>The AppSettings property that is each effect's base feature main toggle.</summary>
        public static string SettingFor(SuperEffect effect) => effect switch
        {
            SuperEffect.FlickerDeck => nameof(AppSettings.FlashEnabled),
            SuperEffect.InnerBloom => nameof(AppSettings.BubblesEnabled),
            SuperEffect.Afterglow => nameof(AppSettings.SubliminalEnabled),
            SuperEffect.Vortex => nameof(AppSettings.SpiralEnabled),
            SuperEffect.Creep => nameof(AppSettings.PinkFilterEnabled),
            SuperEffect.LightsDown => nameof(AppSettings.MandatoryVideosEnabled),
            SuperEffect.Scrawl => nameof(AppSettings.BouncingTextEnabled),
            SuperEffect.Undertow => nameof(AppSettings.BrainDrainEnabled),
            _ => throw new ArgumentOutOfRangeException(nameof(effect), effect, null),
        };

        private static readonly Dictionary<string, SuperEffect> ByProperty = BuildIndex();

        private static Dictionary<string, SuperEffect> BuildIndex()
        {
            var map = new Dictionary<string, SuperEffect>(StringComparer.Ordinal);
            foreach (SuperEffect e in Enum.GetValues(typeof(SuperEffect)))
            {
                map[SettingFor(e)] = e;
                if (BlockerFor(e) is string blocker) map[blocker] = e;
            }
            return map;
        }

        /// <summary>The effect whose base toggle is <paramref name="propertyName"/>, or null.</summary>
        public static SuperEffect? EffectFor(string? propertyName)
            => propertyName != null && ByProperty.TryGetValue(propertyName, out var e) ? e : null;

        /// <summary>
        /// The effect whose V2 a Studio rack row carries (the row keys of StudioTabView), or null
        /// for a row with none. The rack lights its "v2" pill from this.
        /// </summary>
        public static SuperEffect? EffectForRackKey(string? rackKey) => rackKey?.ToLowerInvariant() switch
        {
            "flash" => SuperEffect.FlickerDeck,
            "bubbles" => SuperEffect.InnerBloom,
            "subliminal" => SuperEffect.Afterglow,
            "spiral" => SuperEffect.Vortex,
            "pinkfilter" => SuperEffect.Creep,
            "video" => SuperEffect.LightsDown,
            "bouncingtext" => SuperEffect.Scrawl,
            "braindrain" => SuperEffect.Undertow,
            _ => null,
        };

        /// <summary>
        /// A setting other than the base that stops the V2 from ever running (owner, 2026-12-01:
        /// a V2 switch that reads on while another setting blocks it is unintuitive). The Deck
        /// needs clickable flashes, a card that cannot be clicked never flips. Null = none.
        /// </summary>
        public static string? BlockerFor(SuperEffect effect)
            => effect == SuperEffect.FlickerDeck ? nameof(AppSettings.FlashClickable) : null;

        /// <summary>Is the V2 blocked by its <see cref="BlockerFor"/> setting in <paramref name="s"/>.</summary>
        public static bool IsBlocked(SuperEffect effect, AppSettings? s)
            => s != null && effect == SuperEffect.FlickerDeck && !s.FlashClickable;

        /// <summary>Clear the blocker so the V2 can run (the player switched the V2 on).</summary>
        public static void Unblock(SuperEffect effect, AppSettings? s)
        {
            if (s != null && effect == SuperEffect.FlickerDeck) s.FlashClickable = true;
        }

        /// <summary>Is the base feature switched on in <paramref name="s"/>. No settings = off.</summary>
        public static bool IsBaseOn(SuperEffect effect, AppSettings? s)
        {
            if (s == null) return false;
            return effect switch
            {
                SuperEffect.FlickerDeck => s.FlashEnabled,
                SuperEffect.InnerBloom => s.BubblesEnabled,
                SuperEffect.Afterglow => s.SubliminalEnabled,
                SuperEffect.Vortex => s.SpiralEnabled,
                SuperEffect.Creep => s.PinkFilterEnabled,
                SuperEffect.LightsDown => s.MandatoryVideosEnabled,
                SuperEffect.Scrawl => s.BouncingTextEnabled,
                SuperEffect.Undertow => s.BrainDrainEnabled,
                _ => false,
            };
        }

        /// <summary>
        /// The whole gate: the base is on AND the Super gate says on (tier and switch, or this
        /// week's try). A try follows the base too: with the base off there is nothing to ride.
        /// </summary>
        public static bool IsOn(bool baseOn, bool hasTier, bool switchedOn, SuperEffect effect, SuperEffect? trying)
            => baseOn && SuperPreviewRule.IsOn(hasTier, switchedOn, effect, trying);

        /// <summary>
        /// Undertow on a drain that is running right now (ccp-bugs #1718). A timed drain (the Brain
        /// Drain bubble's pop, a Deeper point) only ever plays while the player's own Brain Drain is
        /// OFF, because a running drain makes the pop pay XP only. Gating it on the base therefore
        /// meant a bubble drain was always V1. A timed drain is its own base: it rides the player's
        /// V2 pick (<paramref name="selected"/> = tier and switch, or this week's try).
        /// </summary>
        public static bool UndertowLit(bool baseOn, bool selected, bool timedDrain)
            => selected && (baseOn || timedDrain);
    }
}
