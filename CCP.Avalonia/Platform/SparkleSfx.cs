using System;
using System.Collections.Generic;
using System.IO;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Prizes;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// The Sparkles flight's sounds (WPF Services/Prizes/SparkleSfx.cs): eight soft bells climbing an A major
    /// pentatonic as the wallet fills, a chord on the last landing, and a breath of air as a flight leaves. Rendered
    /// files under <c>Resources/sounds/sparkles</c>, quiet beside the app's other cues; they follow the launcher sound
    /// switch and the master volume, and stay silent when the output is suppressed. Panic stops every one at once.
    /// </summary>
    internal static class SparkleSfx
    {
        private const float BellScale = 0.16f, ChordScale = 0.16f, AirScale = 0.16f;

        private static readonly List<Action> Live = new();

        public static void Bell(int rung) => Play($"bell_{Math.Clamp(rung, 0, SparkleFlightPlan.Bells - 1):00}.wav", BellScale, "sparkle-bell");

        public static void Chord() => Play("chord.wav", ChordScale, "sparkle-chord");

        public static void Air(bool up) => Play(up ? "air_up.wav" : "air_down.wav", AirScale, "sparkle-air");

        /// <summary>PANIC: every sparkle sound stops now.</summary>
        public static void StopAll()
        {
            Action[] live;
            lock (Live) { live = Live.ToArray(); Live.Clear(); }
            foreach (var stop in live)
            {
                try { stop(); } catch (Exception ex) { Log.Debug("Sparkle sfx stop: {E}", ex.Message); }
            }
        }

        /// <summary>WPF SparkleSfx.cs:48: through ModResourceResolver.ResolveAudioPath, so a mod may replace a flight sound.</summary>
        internal static string PathFor(string file) => SoundPath.Resolve("sparkles/" + file);

        private static void Play(string file, float scale, string tag)
        {
            try
            {
                var s = CoreSettings.Current;
                if (s == null || !s.LauncherSoundEnabled || CoreAudio.IsOutputSuppressed) return;
                var master = Math.Clamp(s.MasterVolume / 100f, 0f, 1f);
                if (master <= 0f) return;
                var path = PathFor(file);
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                Action? stop = null;
                bool finished = false;
                stop = CoreAudio.PlayStoppable(path, Math.Clamp(master * scale, 0f, 1f), tag,
                    onFinished: () => { lock (Live) { finished = true; if (stop != null) Live.Remove(stop); } });
                lock (Live) if (!finished) Live.Add(stop);
            }
            catch (Exception ex) { Log.Debug("Sparkle sfx {Tag}: {E}", tag, ex.Message); }
        }
    }
}
