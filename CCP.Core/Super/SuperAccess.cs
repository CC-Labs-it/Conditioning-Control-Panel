using System;
using System.Linq;

namespace ConditioningControlPanel.Services.Super
{
    /// <summary>
    /// The one answer to "may Super X run right now, and has the player switched it on".
    /// Effect lanes call <see cref="IsOn"/> at their spawn points and nothing else; the tier
    /// bar, the weekly free preview and the switch UI all live behind it.
    /// Lives in Core: each head seeds <see cref="TryingProvider"/> and <see cref="TierEventsHook"/>.
    /// </summary>
    public static class SuperAccess
    {
        /// <summary>Raised when a switch flips, the tier changes or the weekly preview starts or ends.</summary>
        public static event Action<SuperEffect>? Changed;

        /// <summary>The effect whose weekly free try is running, or null. The head's preview
        /// service (WPF: SuperPreview.Trying) seeds it; unseeded = no try.</summary>
        public static Func<SuperEffect?> TryingProvider { get; set; } = () => null;

        private static SuperEffect? Trying
        {
            get { try { return TryingProvider(); } catch { return null; } }
        }

        /// <summary>
        /// The head subscribes the given callback to its own tier and account events and answers
        /// true once that is done (false = the tier services are not up yet, ask again later).
        /// </summary>
        public static Func<Action, bool>? TierEventsHook { get; set; }

        /// <summary>
        /// Basic (tier 1) or higher, or this week's free preview while its 10 s try runs
        /// (the head's SuperPreview). DEBUG honours CCP_SUPER_ALL=1 so a lane can run an effect
        /// without an account.
        /// </summary>
        public static bool IsUnlocked(SuperEffect effect)
        {
#if DEBUG
            if (Environment.GetEnvironmentVariable("CCP_SUPER_ALL") == "1") return true;
#endif
            return SuperPreviewRule.IsUnlocked(TierGate.HasPremium, effect, Trying);
        }

        /// <summary>
        /// Unlocked AND switched on AND its base feature is on (<see cref="SuperBase"/>). Cheap
        /// enough to call per spawn. A base switched off reads false here and leaves the player's
        /// own Super switch alone, so the add-on comes back with the base.
        /// </summary>
        public static bool IsOn(SuperEffect effect)
        {
            EnsureHooks();
            if (!IsBaseOn(effect)) return false;
            return IsSelected(effect);
        }

        /// <summary>
        /// Unlocked AND switched on (or this week's try), ignoring the base feature. The switch UI
        /// draws this, so turning the base off never makes the Super switch look flipped.
        /// </summary>
        public static bool IsSelected(SuperEffect effect)
        {
            // Blocked by another setting (the Deck with Clickable off): reads off everywhere.
            if (IsBlocked(effect)) return false;
#if DEBUG
            // Unlocks the gate only: the player's own switch still decides.
            if (Environment.GetEnvironmentVariable("CCP_SUPER_ALL") == "1") return IsSwitchedOn(effect);
#endif
            return SuperPreviewRule.IsOn(TierGate.HasPremium, IsSwitchedOn(effect), effect, Trying);
        }

        /// <summary>Is the V2 stopped by another setting right now (<see cref="SuperBase.BlockerFor"/>).</summary>
        public static bool IsBlocked(SuperEffect effect) => SuperBase.IsBlocked(effect, CoreSettings.Service?.Current);

        /// <summary>What a V2 switch shows: switched on and not blocked. A press flips this.</summary>
        public static bool IsShownOn(SuperEffect effect) => IsSwitchedOn(effect) && !IsBlocked(effect);

        /// <summary>Is the effect's base feature main toggle on right now.</summary>
        public static bool IsBaseOn(SuperEffect effect) => SuperBase.IsBaseOn(effect, CoreSettings.Service?.Current);

        private static readonly object BaseGate = new();
        private static bool _baseHooked;
        private static Models.AppSettings? _baseSettings;

        /// <summary>Both hooks, idempotent and cheap: a reference compare once hooked.</summary>
        private static void EnsureHooks()
        {
            if (!_tierHooked) HookTierEvents();
            HookBaseEvents();
        }

        /// <summary>
        /// Fire <see cref="Changed"/> for an effect when its base toggle flips, so a running add-on
        /// tears down with its base (Creep stops with the pink filter). Follows a settings swap
        /// (cloud restore, reset). Idempotent; <see cref="IsOn"/> calls it, so the first spawn
        /// question wires it even if no panel was ever opened.
        /// </summary>
        public static void HookBaseEvents()
        {
            var svc = CoreSettings.Service;
            if (svc == null) return;
            if (_baseHooked && ReferenceEquals(_baseSettings, svc.Current)) return;
            bool swapped;
            lock (BaseGate)
            {
                if (!_baseHooked)
                {
                    _baseHooked = true;
                    try { svc.CurrentReplaced += OnSettingsReplaced; }
                    catch (Exception ex) { Serilog.Log.Debug("SuperAccess.HookBaseEvents: {E}", ex.Message); }
                }
                swapped = RebindBase();
            }
            if (swapped) RaiseAll();
        }

        private static void OnSettingsReplaced()
        {
            bool swapped;
            lock (BaseGate) swapped = RebindBase();
            if (swapped) RaiseAll();
        }

        /// <summary>Under <see cref="BaseGate"/>: point the hook at the live settings object.
        /// True when it moved from one object to another (every base may have changed).</summary>
        private static bool RebindBase()
        {
            var current = CoreSettings.Service?.Current;
            if (ReferenceEquals(_baseSettings, current)) return false;
            bool hadOne = _baseSettings != null;
            if (_baseSettings != null) _baseSettings.PropertyChanged -= OnBasePropertyChanged;
            _baseSettings = current;
            if (current != null) current.PropertyChanged += OnBasePropertyChanged;
            return hadOne;
        }

        private static void OnBasePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (SuperBase.EffectFor(e.PropertyName) is SuperEffect effect) Changed?.Invoke(effect);
            // The whole map was replaced from outside SetMode (a preset or the Remember slot):
            // any switch may have moved, so every box, corner and running add-on re-reads.
            else if (e.PropertyName == nameof(Models.AppSettings.SuperModes) && !_inSetMode) RaiseAll();
        }

        [ThreadStatic] private static bool _inSetMode;

        /// <summary>The player's own pick, ignoring the gate (the box draws it). Both when nothing is stored.</summary>
        public static SuperMode GetMode(SuperEffect effect)
            => SuperModeRule.Resolve(effect, CoreSettings.Service?.Current?.SuperModes);

        /// <summary>Super runs in the player's pick (Both or Super only), ignoring the gate and the base.</summary>
        public static bool IsSwitchedOn(SuperEffect effect) => SuperModeRule.RunsSuper(GetMode(effect));

        /// <summary>
        /// Should the classic effect hide its own look right now: Super is running, the player picked
        /// Super only, and it is a real unlock (never a weekly try or the DEBUG override alone).
        /// Base layers ask this where they draw.
        /// </summary>
        public static bool ReplacesBase(SuperEffect effect)
            => SuperModeRule.HidesBase(effect, GetMode(effect), IsOn(effect), Trying == effect);

        /// <summary>For the head's SuperPreview: a try started or ended.</summary>
        public static void RaiseChanged(SuperEffect effect) => Changed?.Invoke(effect);

        private static bool _tierHooked;
        // The head restores this with its subscriptions when its account sources are replaced.
        internal static bool TierEventsHooked { get => _tierHooked; set => _tierHooked = value; }

        /// <summary>
        /// Fire <see cref="Changed"/> for every effect when the tier or the account changes, so a
        /// lapse tears every Super effect down. Idempotent; the switch calls it when it loads.
        /// </summary>
        public static void HookTierEvents()
        {
            if (_tierHooked) return;
            // Latch only once the head says its tier services exist: a switch loaded before the
            // app wires them must not leave the lapse teardown unhooked for the whole session.
            var hook = TierEventsHook;
            if (hook == null) return;
            try { _tierHooked = hook(RaiseAll); }
            catch (Exception ex) { Serilog.Log.Debug("SuperAccess.HookTierEvents: {E}", ex.Message); }
        }

        private static void RaiseAll()
        {
            foreach (SuperEffect e in Enum.GetValues(typeof(SuperEffect))) Changed?.Invoke(e);
        }

        /// <summary>The player's pick. Does not check the gate; the box refuses before calling this.</summary>
        public static void SetMode(SuperEffect effect, SuperMode mode)
        {
            var s = CoreSettings.Service?.Current;
            if (s == null) return;
            // Switching a blocked V2 on clears its blocker (the Deck turns Clickable back on), so the
            // switch never reads on while the effect cannot run. Before the same-mode return: a
            // blocked switch can already hold the running mode.
            if (SuperModeRule.RunsSuper(mode) && SuperBase.IsBlocked(effect, s))
            {
                SuperBase.Unblock(effect, s);
                CoreSettings.Save();
            }
            var next = SuperModeRule.With(s.SuperModes, effect, mode);
            if (s.SuperModes.TryGetValue(effect.ToString(), out var old) && old == next[effect.ToString()]) return;
            // SetMode raises for its one effect itself; the settings hook stays quiet meanwhile.
            _inSetMode = true;
            try { s.SuperModes = next; }
            finally { _inSetMode = false; }
            Changed?.Invoke(effect);
        }

        /// <summary>Compatibility: on = Both (keeps Super only if already picked), off = Classic.</summary>
        public static void Set(SuperEffect effect, bool on)
            => SetMode(effect, on ? SuperModeRule.StarOn(effect) : SuperMode.Classic);
    }
}
