using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using NAudio.Wave;
using Serilog;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// The winter sounds, second design (handoff-1201/WINTER-SFX-DESIGN.md, owner-approved 2026-12-01). Only the
    /// player's hand makes a sound: a CLICK that knocks snow off (puff or slump by the amount), a bauble bubble
    /// popped, the day's present opened, and one quiet tink when the mute is switched off. Hover knocks, falling
    /// snow, gusts, frost, lights and a radio track change are silent, and there is no bed. Twelve files in
    /// Resources/sounds/winter, made by Scripts/winter/render-winter-sfx.mjs from recordings and pre-rendered
    /// ElevenLabs takes (CREDITS.txt there); nothing is made live.
    ///
    /// <para>One output, one mix (<see cref="WinterSoundsMixer"/>), sample gains only. Obeys
    /// <see cref="WinterAudio.Muted"/> at once (the mixer drops every voice on the next buffer), the master
    /// volume, Gentle visuals (4 dB lower, slumps become puffs, half the snow budget) and
    /// <see cref="WinterSeason.IsOn"/>. <see cref="WinterSeason.Panic"/> stops everything at once.</para>
    /// </summary>
    public static class WinterSounds
    {
        // ---- levels: target PEAK in dBFS at master 100 %. Files peak at -1 dBFS (baubles: see BaubleLevel). ----
        /// <summary>The launcher hover note's peak at full master (hover.wav -3.1 dBFS x 0.05).</summary>
        public const double HoverPeakDb = -29.0;
        public const double PuffDb = -32.0;     // 3 dB under the hover note
        public const double SlumpDb = -28.0;    // about level with it
        public const double TinkDb = -32.0;     // the unmute answer
        public const double GiftDb = -22.0;     // once a day, the one sound above the hover note
        public const double FilePeakDb = -1.0;
        /// <summary>Gentle visuals: the same set, further back.</summary>
        public const double GentleDb = -4.0;

        /// <summary>Snow: under this share of a ledge plays nothing, under <see cref="SlumpFrom"/> a puff, above a slump.</summary>
        public const double SnowFloor = 0.05, SlumpFrom = 0.35;
        /// <summary>Snow rate limits (both kinds together): gap between starts, voices at once, budget and refill.</summary>
        public const int SnowGapMs = 140, SnowVoices = 2, SnowBudget = 5, SnowRefillMs = 700;
        /// <summary>Bauble rate limits and the combo window in which pops climb the chord 1, 2, 3.</summary>
        public const int BaubleGapMs = 60, BaubleVoices = 3, BaubleComboMs = 450;
        /// <summary>Pan by the pointer's x, never further than this either side.</summary>
        public const double MaxPan = 0.3;

        public static float Gain(double targetPeakDb) => (float)Math.Pow(10, (targetPeakDb - FilePeakDb) / 20);

        private const int GSnow = 1, GBauble = 2, GOther = 3;
        private const string Dir = "winter/";
        private static readonly string[] Puffs = { "snow_puff_1.wav", "snow_puff_2.wav", "snow_puff_3.wav", "snow_puff_4.wav" };
        private static readonly string[] Slumps = { "snow_slump_1.wav", "snow_slump_2.wav", "snow_slump_3.wav" };
        private static readonly string[] Baubles = { "bauble_pop_1.wav", "bauble_pop_2.wav", "bauble_pop_3.wav" };
        private const string GiftFile = "gift_open.wav", TinkFile = "tink.wav";

        private static readonly object Gate = new();
        private static readonly Dictionary<string, WinterClip?> Clips = new(StringComparer.OrdinalIgnoreCase);
        private static readonly WinterSoundsMixer Mix = new();
        private sealed class MixProvider : ISampleProvider
        {
            public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(WinterSoundsMixer.Rate, 2);
            public int Read(float[] buffer, int offset, int count) => Mix.Read(buffer, offset, count);
        }
        private static readonly Random Rng = new();
        private static WaveOutEvent? _out;
        private static bool _opening;
        private static DateTime _retryAfter = DateTime.MinValue;
        private static DateTime _quietSince = DateTime.MaxValue;
        private static DateTime _panicUntil = DateTime.MinValue;
        private static DispatcherTimer? _tick;
        private static bool _started;
        private static bool _audible;

        // snow gate
        private static DateTime _lastSnow = DateTime.MinValue, _refillAt = DateTime.MinValue;   // _refillAt: last budget update
        private static double _snowTokens = SnowBudget;
        private static int _lastPuff = -1, _lastSlump = -1;
        // bauble combo
        private static DateTime _lastBauble = DateTime.MinValue;
        private static int _baubleStep;

        /// <summary>True once <see cref="Start"/> ran: the winter sounds play the Baubles pop themselves
        /// (BubbleService then plays no pop of its own for that skin, so the pop is never doubled).</summary>
        public static bool PlaysBaublePops => _started;

        /// <summary>Is a mouse button down right now? A knock raised inside a mouse-down handler is a click;
        /// one raised by a mouse move is a hover and stays silent (SeasonCues carries no source flag).</summary>
        internal static Func<bool> IsClick = () =>
            Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed;

        /// <summary>Hook the cues and the gates. Idempotent. Call once from App startup on the UI thread.</summary>
        public static void Start()
        {
            if (_started) return;
            _started = true;
            SeasonCues.SnowKnocked += OnSnowKnocked;
            SeasonCues.BaublePopped += OnBaublePopped;
            SeasonCues.GiftOpened += OnGiftOpened;
            WinterSeason.Changed += Reevaluate;
            WinterSeason.Panic += Panic;
            WinterAudio.MutedChanged += OnMutedChanged;
            Mix.Muted = WinterAudio.Muted;

            // No device is held while idle: the first cue opens it, and a one-second tick closes it after
            // QuietCloseSeconds of silence. The twelve files are decoded now, off the UI thread, so the first
            // click waits only for the device to open.
            try
            {
                _tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
                _tick.Tick += (_, _) => Reevaluate();
            }
            catch (Exception ex) { Log.Debug(ex, "[Winter] sound tick not made"); }
            Task.Run(Preload);
            Reevaluate();
        }

        /// <summary>Seconds of silence after which the output device is closed again.</summary>
        public const double QuietCloseSeconds = 3;

        private static void Preload()
        {
            foreach (var f in Puffs) Load(f);
            foreach (var f in Slumps) Load(f);
            foreach (var f in Baubles) Load(f);
            Load(GiftFile); Load(TinkFile);
        }

        // ---- cues ------------------------------------------------------------------------------------------

        private static double Pan(double xNorm) => Math.Clamp(xNorm * 2 - 1, -1, 1) * MaxPan;
        private static double Semis(double range) => Math.Pow(2, (Rng.NextDouble() * 2 - 1) * range / 12);
        private static float Jitter(double db) => (float)Math.Pow(10, (Rng.NextDouble() * 2 - 1) * db / 20);

        /// <summary>Snow knocked off by a click is SILENT (owner 2026-12-01: "its the sound of snow falling when i
        /// click smth - its a t-t-t-t-t-tt- sound, remove it"). The snow still falls off; only the sound is gone.
        /// Flip to bring the puffs and slumps back.</summary>
        internal static bool SnowSounds = false;

        private static void OnSnowKnocked(double amount01, double xNorm)
        {
            if (!SnowSounds) return;
            if (amount01 < SnowFloor || !IsClick()) return;   // hover knocks are silent everywhere (owner pick)
            var now = DateTime.UtcNow;
            bool gentle = Safety.GentleVisuals.On;

            // Budget: 5 (Gentle 2), one back every 700 ms; a gap of 140 ms between starts; 2 voices at once.
            int budget = gentle ? SnowBudget / 2 : SnowBudget;
            if (_refillAt != DateTime.MinValue)
                _snowTokens += (now - _refillAt).TotalMilliseconds / SnowRefillMs;
            _refillAt = now;
            _snowTokens = Math.Min(_snowTokens, budget);
            if (_snowTokens < 1 || (now - _lastSnow).TotalMilliseconds < SnowGapMs || Mix.Voices(GSnow) >= SnowVoices) return;
            _snowTokens--;
            _lastSnow = now;

            bool slump = amount01 >= SlumpFrom && !gentle;
            if (slump) Cue(PickNew(Slumps, ref _lastSlump), Gain(SlumpDb) * Jitter(2), Pan(xNorm), Semis(1), GSnow, SnowVoices);
            else Cue(PickNew(Puffs, ref _lastPuff), Gain(PuffDb) * Jitter(2), Pan(xNorm), Semis(1.5), GSnow, SnowVoices);
        }

        private static void OnBaublePopped(double xNorm)
        {
            if (App.Settings?.Current?.BubbleClassicPop == true) return;   // the opt-out: BubbleService plays the plain pop
            var now = DateTime.UtcNow;
            double since = (now - _lastBauble).TotalMilliseconds;
            if (since < BaubleGapMs) return;
            // Pops close together climb A6, C#7, E7 and stay on the top note; a lone pop is 1 or 2.
            _baubleStep = since <= BaubleComboMs ? Math.Min(3, _baubleStep + 1) : 1 + Rng.Next(2);
            _lastBauble = now;
            Cue(Baubles[_baubleStep - 1], BaubleLevel(), Pan(xNorm), 1, GBauble, BaubleVoices, masterInGain: true);
        }

        /// <summary>The level a plain bubble pop plays at (BubbleService: (master x bubbles)^1.5). The bauble files
        /// are levelled under Pop.mp3 like every skin pop, so a bauble is never louder than a plain bubble.</summary>
        private static float BaubleLevel()
        {
            var s = App.Settings?.Current;
            if (s == null) return 0f;
            return (float)Math.Pow(Math.Clamp(s.MasterVolume / 100.0, 0, 1) * Math.Clamp(s.BubblesVolume / 100.0, 0, 1), 1.5);
        }

        private static void OnGiftOpened() => Cue(GiftFile, Gain(GiftDb), 0, 1, GOther, 2);

        private static void OnMutedChanged()
        {
            bool muted = WinterAudio.Muted;
            Mix.Muted = muted;                 // at once: the next buffer is silent, ringing voices dropped
            _panicUntil = DateTime.MinValue;   // the player touched the sound switch: a panic hold ends
            Reevaluate();
            if (!muted) Cue(TinkFile, Gain(TinkDb), 0, 1, GOther, 2);   // unmuting answers with one quiet tink
        }

        /// <summary>Gain without master is scaled by the master volume here; the bauble's gain already holds it.</summary>
        private static void Cue(string file, float gain, double pan, double rate, int group, int cap, bool masterInGain = false)
        {
            try
            {
                _panicUntil = DateTime.MinValue;   // any winter interaction ends a panic hold
                Reevaluate();
                if (!_audible) return;
                var clip = Load(file);
                if (clip == null) return;
                if (!masterInGain) gain *= (float)Math.Clamp((App.Settings?.Current?.MasterVolume ?? 0) / 100.0, 0, 1);
                PlayShot(file, gain);
            }
            catch (Exception ex) { Log.Debug(ex, "[Winter] cue {File} failed", file); }
        }

        /// <summary>THE STUTTER (owner 2026-12-02, speaker recording of a gift claim): this class's own output device
        /// (60 ms over three 20 ms buffers) replayed its buffer ring, a 60 ms chunk about 14 times in a row, heard as
        /// t-t-t-t. Every cue now plays through <c>App.Audio.PlayOneShot</c>, the path the pops and the star bells use,
        /// with a sample gain; pan and pitch shift are given up for it. The device code below is no longer reached.</summary>
        private static readonly List<AudioPlaybackHandle> Live = new();

        private static void PlayShot(string file, float gain)
        {
            var audio = App.Audio;
            if (audio == null) return;
            var path = ModResourceResolver.ResolveAudioPath(Dir + file);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            if (Safety.GentleVisuals.On) gain *= (float)Math.Pow(10, GentleDb / 20);
            if (audio.PlayOneShot(path, Math.Clamp(gain, 0f, 1f), "winter") is not { } handle) return;
            lock (Live) { Live.RemoveAll(h => h.IsFinished); Live.Add(handle); }
        }

        /// <summary>Mute, panic or a closed gate: every winter sound still ringing stops now.</summary>
        private static void StopShots()
        {
            AudioPlaybackHandle[] live;
            lock (Live) { live = Live.ToArray(); Live.Clear(); }
            foreach (var h in live) { try { h.Stop(); } catch (Exception ex) { Log.Debug(ex, "[Winter] sound stop failed"); } }
        }

        private static string PickNew(string[] set, ref int last)
        {
            int i = Rng.Next(set.Length);
            if (set.Length > 1 && i == last) i = (i + 1) % set.Length;
            last = i;
            return set[i];
        }

        // ---- gates -----------------------------------------------------------------------------------------

        /// <summary>Re-read every gate and set the mix. UI thread (cues, Changed, the tick).</summary>
        private static void Reevaluate()
        {
            try
            {
                var audio = App.Audio;
                int master = App.Settings?.Current?.MasterVolume ?? 0;
                bool muted = WinterAudio.Muted;
                Mix.Muted = muted;
                _audible = audio != null
                    && WinterSeason.IsOn
                    && !muted
                    && !audio.IsOutputSuppressed
                    && master > 0;

                double gentle = Safety.GentleVisuals.On ? Math.Pow(10, GentleDb / 20) : 1;
                Mix.MasterTarget = _audible ? (float)gentle : 0f;
                if (!_audible || DateTime.UtcNow < _panicUntil) StopShots();

                // Close the device when nothing may sound, or after a few quiet seconds. It is opened only by a cue.
                if (_out != null)
                {
                    if (!_audible || DateTime.UtcNow < _panicUntil || MotionFx.ShowRunning) { Mix.Silence(); ReleaseOutput("winter-sounds gated"); }
                    else CloseWhenQuiet();
                }
            }
            catch (Exception ex) { Log.Debug(ex, "[Winter] sound gates not read"); }
        }

        private static void CloseWhenQuiet()
        {
            if (Mix.IsSounding) { _quietSince = DateTime.MaxValue; return; }
            var now = DateTime.UtcNow;
            if (_quietSince == DateTime.MaxValue) { _quietSince = now; return; }
            if ((now - _quietSince).TotalSeconds < QuietCloseSeconds) return;
            _quietSince = DateTime.MaxValue;
            ReleaseOutput("winter-sounds idle");
        }

        // ---- output ----------------------------------------------------------------------------------------

        private static void EnsureOutput()
        {
            _quietSince = DateTime.MaxValue;
            lock (Gate)
            {
                if (_out != null || _opening || DateTime.UtcNow < _retryAfter) return;
                _opening = true;
            }
            try { _tick?.Start(); } catch { }   // closes the device again after QuietCloseSeconds of silence
            // Opening a device stays off the UI thread; the cue's voice is already in the mix and plays once it runs.
            Task.Run(() =>
            {
                WaveOutEvent? w = null;
                try
                {
                    w = App.Audio?.CreateWaveOut();
                    if (w == null) { lock (Gate) _retryAfter = DateTime.UtcNow.AddSeconds(30); return; }
                    w.DesiredLatency = 60;   // click to sound within about 60 ms (design section 9)
                    w.NumberOfBuffers = 3;
                    w.Init(new MixProvider());
                    w.PlaybackStopped += OnStopped;
                    w.Play();
                    lock (Gate) { _out = w; w = null; }
                }
                catch (Exception ex)
                {
                    Log.Debug(ex, "[Winter] sound output not opened");
                    lock (Gate) _retryAfter = DateTime.UtcNow.AddSeconds(30);
                }
                finally
                {
                    if (w != null) WaveOutTeardown.Release(w, (IDisposable?)null, "winter-sounds open failed");
                    lock (Gate) _opening = false;
                }
            });
        }

        private static void OnStopped(object? sender, StoppedEventArgs e)
        {
            // A lost device: drop it, try again later. A Stop we asked for lands here too and finds _out cleared.
            lock (Gate)
            {
                if (!ReferenceEquals(sender, _out)) return;
                _out = null;
                _retryAfter = DateTime.UtcNow.AddSeconds(10);
            }
            if (e.Exception != null) Log.Debug(e.Exception, "[Winter] sound output stopped");
            WaveOutTeardown.Release(sender as IWavePlayer, (IDisposable?)null, "winter-sounds lost");
        }

        private static void ReleaseOutput(string tag)
        {
            WaveOutEvent? w;
            lock (Gate) { w = _out; _out = null; }
            try { _tick?.Stop(); } catch { }
            if (w == null) return;
            try { w.PlaybackStopped -= OnStopped; } catch { }
            WaveOutTeardown.Release(w, (IDisposable?)null, tag);
        }

        /// <summary>Panic or stop-all: silent now and the device released; it is not held open again until the
        /// player touches a winter thing or a minute passes.</summary>
        public static void Panic()
        {
            try
            {
                _panicUntil = DateTime.UtcNow.AddMinutes(1);
                Mix.Silence();
                StopShots();
                ReleaseOutput("winter-sounds panic");
            }
            catch (Exception ex) { Log.Debug(ex, "[Winter] sound panic failed"); }
        }

        // ---- clips -----------------------------------------------------------------------------------------

        private static WinterClip? Load(string file)
        {
            lock (Clips)
                if (Clips.TryGetValue(file, out var hit)) return hit;

            WinterClip? clip = null;
            try
            {
                var path = ModResourceResolver.ResolveAudioPath(Dir + file);
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    using var r = new AudioFileReader(path);
                    var fmt = r.WaveFormat;
                    var all = new List<float>((int)Math.Min(int.MaxValue / 2, r.Length / 4 + 16));
                    var buf = new float[fmt.SampleRate * fmt.Channels];
                    int n;
                    while ((n = r.Read(buf, 0, buf.Length)) > 0)
                        for (int i = 0; i < n; i++) all.Add(buf[i]);
                    // Cap: a mod's long file must not sit in memory as a "puff".
                    if (all.Count > 0 && all.Count <= fmt.SampleRate * fmt.Channels * 10)
                        clip = WinterClip.FromInterleaved(all.ToArray(), fmt.Channels, fmt.SampleRate);
                }
            }
            catch (Exception ex) { Log.Debug(ex, "[Winter] {File} not loaded", file); }

            lock (Clips) Clips[file] = clip;
            return clip;
        }
    }
}
