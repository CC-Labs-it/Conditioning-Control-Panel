using System;
using System.Collections.Generic;
using Serilog;

namespace ConditioningControlPanel.Services.Audio
{
    /// <summary>What "Quiet other audio during mandatory videos" does to the app's own background audio.</summary>
    public enum VideoQuietMode
    {
        /// <summary>The switch is off: nothing changes.</summary>
        None,
        /// <summary>Brain drain and the radio pause, the layered audio bed goes silent.</summary>
        Pause,
        /// <summary>Everything keeps playing at <see cref="VideoAudioQuiet.LowerGain"/> of its level.</summary>
        Lower,
    }

    /// <summary>
    /// One piece of in-app background audio the switch reaches (brain drain, the radio, the layered audio bed).
    /// <see cref="QuietForVideo"/> remembers what it changed; <see cref="RestoreAfterVideo"/> puts back exactly that
    /// and nothing else, so audio the player stopped or paused during the video stays stopped.
    /// </summary>
    public interface IVideoQuietTarget
    {
        void QuietForVideo(VideoQuietMode mode);
        /// <param name="resume">False after a panic or forced cleanup: levels come back, paused audio stays paused.</param>
        void RestoreAfterVideo(bool resume);
    }

    /// <summary>
    /// Port of WPF main PR #6819 (ConditioningControlPanel/Services/Audio/VideoAudioQuiet.cs). Members' ask (forum,
    /// 16 Dec 2026, and the lofi radio note of 2 Dec): a mandatory video quiets the app's OWN background audio while it
    /// plays. The duck (<c>CoreAudio.AcquireDuck</c>) reaches other programs, not brain drain or the radio, which played
    /// on at full level under the video. Other programs are never touched here.
    /// <para>Taken beside the video's duck lease in the overlay's playback prologue and released in its CloseAll, so
    /// every way a video ends (natural end, skip, close) restores; the scheduler's ForceCleanup (panic, stuck video)
    /// releases first with resume false. Begin/End are idempotent: a second Begin while held is ignored, End without a
    /// Begin is a no-op. The mode is the one read at Begin, so a setting change mid-video still restores what was done.</para>
    /// </summary>
    public sealed class VideoAudioQuiet
    {
        /// <summary>"Lower to 20 percent".</summary>
        public const float LowerGain = 0.2f;

        public const string ModePause = "pause";
        public const string ModeLower = "lower";

        private readonly Func<IEnumerable<IVideoQuietTarget?>> _targets;
        private readonly object _lock = new();
        private List<IVideoQuietTarget>? _held;

        public VideoAudioQuiet(Func<IEnumerable<IVideoQuietTarget?>> targets) => _targets = targets;

        /// <summary>The mode the saved settings ask for. Unknown text reads as pause (the default).</summary>
        public static VideoQuietMode ModeFor(bool enabled, string? mode)
        {
            if (!enabled) return VideoQuietMode.None;
            return string.Equals(mode?.Trim(), ModeLower, StringComparison.OrdinalIgnoreCase)
                ? VideoQuietMode.Lower
                : VideoQuietMode.Pause;
        }

        /// <summary>The gain a lowered or silenced source plays at.</summary>
        public static float GainFor(VideoQuietMode mode) => mode switch
        {
            VideoQuietMode.Lower => LowerGain,
            VideoQuietMode.Pause => 0f,
            _ => 1f,
        };

        public bool IsHeld { get { lock (_lock) return _held != null; } }

        /// <summary>Quiet every target. Returns true when this call took the hold (the caller then owes one End).</summary>
        public bool Begin(VideoQuietMode mode)
        {
            if (mode == VideoQuietMode.None) return false;
            List<IVideoQuietTarget> taken;
            lock (_lock)
            {
                if (_held != null) return false;
                taken = new List<IVideoQuietTarget>();
                _held = taken;
            }
            IEnumerable<IVideoQuietTarget?> all;
            try { all = _targets() ?? Array.Empty<IVideoQuietTarget?>(); }
            catch (Exception ex) { Log.Debug("VideoAudioQuiet: targets: {E}", ex.Message); all = Array.Empty<IVideoQuietTarget?>(); }
            foreach (var t in all)
            {
                if (t == null) continue;
                lock (_lock) { if (!ReferenceEquals(_held, taken)) return true; }   // ended while we were quieting
                try { t.QuietForVideo(mode); lock (_lock) taken.Add(t); }
                catch (Exception ex) { Log.Debug("VideoAudioQuiet: quiet {T}: {E}", t.GetType().Name, ex.Message); }
            }
            return true;
        }

        /// <summary>Restore exactly what Begin changed. Safe to call when nothing is held. <paramref name="resume"/> false
        /// (panic, forced cleanup) puts levels back but never restarts paused audio: panic is never undone by a restore.</summary>
        public void End(bool resume = true)
        {
            List<IVideoQuietTarget>? held;
            lock (_lock) { held = _held; _held = null; }
            if (held == null) return;
            foreach (var t in held)
            {
                try { t.RestoreAfterVideo(resume); }
                catch (Exception ex) { Log.Debug("VideoAudioQuiet: restore {T}: {E}", t.GetType().Name, ex.Message); }
            }
        }
    }
}
