using System;
using Serilog;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// WPF <c>Services/Tracking/ActivityTracker.cs</c>, head-free: the anti-cheat idle state. Every
    /// <see cref="CheckIntervalSeconds"/> the head calls <see cref="Tick"/>; the player is idle once the
    /// desktop has seen no keyboard or mouse input for <see cref="IdleThresholdSeconds"/>. The input source is
    /// the head's (Windows GetLastInputInfo as WPF, X11 XScreenSaver, Wayland ext-idle-notify or Mutter's
    /// IdleMonitor); a failed or missing reading counts as active, as WPF's failed GetLastInputInfo does.
    /// Readers: <see cref="ProgressionBank"/> (passive XP while idle), the heartbeat's is_active and the
    /// IdleStateChanged bark through <see cref="IdleSignal"/>.
    /// </summary>
    public sealed class ActivityIdleTracker : IIdleSource
    {
        /// <summary>WPF ActivityTracker.IdleThresholdSeconds: 3 minutes.</summary>
        public const int IdleThresholdSeconds = 180;

        /// <summary>WPF ActivityTracker.CheckIntervalSeconds.</summary>
        public const int CheckIntervalSeconds = 10;

        /// <summary>WPF App.ActivityTracker: the one tracker the head started; null before startup, as WPF's.</summary>
        public static ActivityIdleTracker? Current { get; set; }

        private readonly Func<int?> _idleSeconds;

        public ActivityIdleTracker(Func<int?> idleSeconds) => _idleSeconds = idleSeconds;

        /// <summary>No keyboard or mouse input for <see cref="IdleThresholdSeconds"/>, as of the last tick.</summary>
        public bool IsIdle { get; private set; }

        /// <summary>Raised on the ticking thread when <see cref="IsIdle"/> flips; true when the player became idle.</summary>
        public event EventHandler<bool>? IdleStateChanged;

        /// <summary>WPF ActivityTracker.OnTimerTick.</summary>
        public void Tick()
        {
            int idleSeconds;
            try { idleSeconds = _idleSeconds() ?? 0; }
            catch { idleSeconds = 0; }   // If the read fails, assume active (WPF GetIdleSeconds)
            var nowIdle = idleSeconds >= IdleThresholdSeconds;
            if (nowIdle == IsIdle) return;
            IsIdle = nowIdle;
            Log.Debug("ActivityTracker: User is now {State} (idle for {Seconds}s)", nowIdle ? "IDLE" : "ACTIVE", idleSeconds);
            IdleStateChanged?.Invoke(this, nowIdle);
        }

        /// <summary>WPF ProgressionService.AddXP:73: the passive sources the idle gate drops, and only those.</summary>
        public static bool IsPassiveSource(string? source) => source is "Flash" or "Subliminal" or "BouncingText";

        /// <summary>WPF ProgressionService.AddXP:70-78: true when this award is dropped because the player is idle.</summary>
        public static bool SuppressesXp(string? source) => Current?.IsIdle == true && IsPassiveSource(source);
    }
}
