using System;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// The winter season gate (owner, 2026-12-01; brief handoff-1201/WINTER-BRIEF.md). One place every winter piece asks.
    /// The season runs inside a date window that is BUILT IN (15 December to 6 January, local time), so it ends even
    /// offline. The radio manifest (release tag "radio", radio.json "winter" block) may switch it off or move the
    /// window through <see cref="SetServer"/>; with no manifest the built-in window stands.
    /// The radio itself is NOT seasonal and never asks this class.
    /// </summary>
    public static class WinterSeason
    {
        private static bool _serverOn = true;
        private static DateTime? _from, _to;

        /// <summary>Head-seeded ambient-motion gate (WPF MotionFx.AllowAmbientLoops; Avalonia Env + show stand-down).
        /// Defaults to true when unseeded (pure Core tests).</summary>
        public static Func<bool>? AllowAmbientLoopsProvider;

        /// <summary>Local clock seam for tests; production reads <see cref="DateTime.Now"/>.</summary>
        internal static Func<DateTime> Clock = () => DateTime.Now;

        /// <summary>Built-in window: 15 Dec through 6 Jan inclusive.</summary>
        public static bool InBuiltInWindow(DateTime local) =>
            (local.Month == 12 && local.Day >= 15) || (local.Month == 1 && local.Day <= 6);

        /// <summary>The window in force: the manifest's dates when it sent them, else the built-in one.</summary>
        public static bool InWindow(DateTime local)
        {
            if (_from.HasValue || _to.HasValue)
            {
                var d = local.Date;
                if (_from.HasValue && d < _from.Value.Date) return false;
                if (_to.HasValue && d > _to.Value.Date) return false;
                return true;
            }
            return InBuiltInWindow(local);
        }

        private static bool Forced
        {
            get
            {
#if DEBUG
                return Environment.GetEnvironmentVariable("CCP_WINTER") == "1";
#else
                return false;
#endif
            }
        }

        /// <summary>The season is running (server allows it and today is inside the window), whatever the player chose.</summary>
        public static bool SeasonActive => Forced || (_serverOn && InWindow(Clock()));

        /// <summary>The winter look is on: season running AND the player's "Winter look" switch.</summary>
        public static bool IsOn => SeasonActive && CoreSettings.Current.WinterLook;

        /// <summary>Falling snow may run: look on, the player's Snowfall switch, ambient loops allowed
        /// (stands down while the engine or a session runs) and Gentle visuals off.</summary>
        public static bool SnowfallOn =>
            IsOn
            && CoreSettings.Current.WinterSnowfall
            && (AllowAmbientLoopsProvider?.Invoke() ?? true)
            && !Safety.GentleVisuals.On;

        /// <summary>Raised when anything above may have changed. Listeners re-read the properties.</summary>
        public static event Action? Changed;
        private static bool? _observed;
        public static void Recheck()
        {
            var active = SeasonActive;
            if (_observed.HasValue && _observed.Value != active) RaiseChanged();
            _observed = active;
        }

        public static void RaiseChanged()
        {
            _observed = SeasonActive;
            // Row B215: each subscriber in its own try. The engine's start and stop hooks and the session's stopped event
            // raise this, so one subscriber that throws never skips the others or the steps after the raise.
            if (Changed is not { } changed) return;
            foreach (var handler in changed.GetInvocationList())
            {
                try { ((Action)handler)(); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Winter: a change subscriber failed"); }
            }
        }

        /// <summary>From the radio manifest: on/off and an optional window. Null dates keep the built-in window.</summary>
        public static void SetServer(bool on, DateTime? from = null, DateTime? to = null)
        {
            if (_serverOn == on && _from == from && _to == to) return;
            _serverOn = on; _from = from; _to = to;
            RaiseChanged();
        }

        /// <summary>Panic / stop-all: raised from App.KillAllAudio. Every winter piece stops or clears at once.</summary>
        public static event Action? Panic;
        public static void RaisePanic() => Panic?.Invoke();
    }
}
