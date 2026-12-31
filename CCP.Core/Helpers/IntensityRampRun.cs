using System;
using System.Collections.Generic;
using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Helpers
{
    /// <summary>
    /// The Intensity Ramp runtime: WPF MainWindow.StartStop.cs StartRampTimer (:619), StopRampTimer
    /// (:648) and RampTimer_Tick (:709), minus the timer. The head ticks it every 2 s while the
    /// engine runs; the arithmetic, the caps and the session rule are WPF's exactly.
    /// Start captures the base values; every tick writes base x factor (clamped to the feature's own
    /// cap); Stop writes the base values back. The visual links sit still while a preset session runs
    /// (sessions ramp themselves), and the ramp never ends the engine under a session (#444).
    /// </summary>
    public sealed class IntensityRampRun
    {
        /// <summary>WPF DispatcherTimer interval: "Update every 2 seconds".</summary>
        public static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(2);

        private readonly Dictionary<string, double> _base = new();
        private readonly Dictionary<string, double> _restore = new();
        private Func<Services.Remote.RemoteHeld, int, int>? _own;
        private DateTime _startTime;

        /// <summary>The values the ramp multiplies (what stood when it started, a remote controller's included).</summary>
        public IReadOnlyDictionary<string, double> Bases => _base;

        /// <summary>The values the ramp puts back when no controller holds them any more: the bases, with a field a
        /// remote controller wrote taken as the wearer's own (row B66). The crash journal keeps these.</summary>
        public IReadOnlyDictionary<string, double> RestoreValues => _restore;

        public bool IsActive => _base.Count > 0;

        /// <param name="own">The wearer's own value for a field a remote controller may hold
        /// (<c>RemoteWearer.OwnValue</c>), as <c>SessionSettingsSnapshot.Capture</c> takes it; null takes every value
        /// as it stands.</param>
        public void Start(AppSettings settings, DateTime now, Func<Services.Remote.RemoteHeld, int, int>? own = null)
        {
            _base["FlashOpacity"] = settings.FlashOpacity;
            _base["SpiralOpacity"] = settings.SpiralOpacity;
            _base["PinkFilterOpacity"] = settings.PinkFilterOpacity;
            _base["MasterVolume"] = settings.MasterVolume;
            _base["SubAudioVolume"] = settings.SubAudioVolume;
            _base["BrainDrainBlurStrength"] = settings.BrainDrainBlurStrength;
            _own = own;
            _restore.Clear();
            foreach (var kv in _base) _restore[kv.Key] = kv.Value;
            if (own != null)
                foreach (var (key, field) in Held)
                    _restore[key] = own(field, (int)_base[key]);
            _startTime = now;
        }

        // The ramped fields a remote controller can write (RemoteHoldings.Read): spiral and pink filter opacity.
        private static readonly (string Key, Services.Remote.RemoteHeld Field)[] Held =
        {
            ("SpiralOpacity", Services.Remote.RemoteHeld.SpiralOpacity),
            ("PinkFilterOpacity", Services.Remote.RemoteHeld.PinkOpacity),
        };

        /// <summary>Restores the base values (WPF StopRampTimer). Safe to call when never started.
        /// Row B66: a field a remote controller had written when the ramp started goes back to the controller's value
        /// only while the controller still holds it (the hand-back puts the wearer's own back later); once the
        /// controller has gone it goes back to the wearer's own value, never the controller's.</summary>
        public void Stop(AppSettings settings)
        {
            if (_base.Count == 0) return;
            if (_restore.TryGetValue("FlashOpacity", out var flashOp)) settings.FlashOpacity = (int)flashOp;
            if (_restore.TryGetValue("SpiralOpacity", out var spiralOp)) settings.SpiralOpacity = (int)StillHeldOr("SpiralOpacity", spiralOp);
            if (_restore.TryGetValue("PinkFilterOpacity", out var pinkOp)) settings.PinkFilterOpacity = (int)StillHeldOr("PinkFilterOpacity", pinkOp);
            if (_restore.TryGetValue("MasterVolume", out var masterVol)) settings.MasterVolume = (int)masterVol;
            if (_restore.TryGetValue("SubAudioVolume", out var subVol)) settings.SubAudioVolume = (int)subVol;
            if (_restore.TryGetValue("BrainDrainBlurStrength", out var bdBlur)) settings.BrainDrainBlurStrength = (int)bdBlur;
            _base.Clear();
            _restore.Clear();
            _own = null;
        }

        // The controller still holds a field when the wearer's own value read for its base differs from that base
        // (RemoteHoldings.OwnFor: still written, and the base is still the controller's last value).
        private double StillHeldOr(string key, double restore)
        {
            if (_own == null || !_base.TryGetValue(key, out var b)) return restore;
            var field = Array.Find(Held, h => h.Key == key).Field;
            return _own(field, (int)b) != (int)b ? b : restore;
        }

        /// <summary>One WPF RampTimer_Tick. Returns true when the ramp is complete and the engine
        /// should stop (EndSessionOnRampComplete, never while a session runs).</summary>
        public bool Tick(AppSettings settings, DateTime now, bool sessionActive)
        {
            if (_base.Count == 0) return false;
            var elapsed = (now - _startTime).TotalMinutes;
            var duration = settings.RampDurationMinutes;
            var progress = Math.Min(elapsed / duration, 1.0);
            var mult = RampMath.ResolveFactor(settings, progress);

            if (!sessionActive && settings.RampLinkFlashOpacity && _base.TryGetValue("FlashOpacity", out var flashBase))
                settings.FlashOpacity = (int)Math.Clamp(flashBase * mult, 0, 100);
            if (!sessionActive && settings.RampLinkSpiralOpacity && _base.TryGetValue("SpiralOpacity", out var spiralBase))
                settings.SpiralOpacity = (int)Math.Clamp(spiralBase * mult, 0, 100);
            if (!sessionActive && settings.RampLinkPinkFilterOpacity && _base.TryGetValue("PinkFilterOpacity", out var pinkBase))
                settings.PinkFilterOpacity = (int)Math.Clamp(pinkBase * mult, 0, 50);
            if (settings.RampLinkMasterAudio && _base.TryGetValue("MasterVolume", out var masterBase))
                settings.MasterVolume = (int)Math.Clamp(masterBase * mult, 0, 100);
            if (settings.RampLinkSubliminalAudio && _base.TryGetValue("SubAudioVolume", out var subBase))
                settings.SubAudioVolume = (int)Math.Clamp(subBase * mult, 0, 100);
            if (!sessionActive && settings.RampLinkBrainDrain && _base.TryGetValue("BrainDrainBlurStrength", out var bdBase))
                settings.BrainDrainBlurStrength = (int)Math.Clamp(bdBase * mult, 0, 100);

            return progress >= 1.0 && settings.EndSessionOnRampComplete && !sessionActive;
        }
    }
}
