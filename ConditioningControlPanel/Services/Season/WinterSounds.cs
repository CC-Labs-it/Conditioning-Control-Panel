using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using NAudio.Wave;
using Serilog;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// The winter sounds (brief handoff-1201/WINTER-BRIEF.md, lane 3): a soft brush when snow is knocked off,
    /// a wind bed that swells with the gusts, a quiet fireplace bed, a chime on a bauble pop and a radio track
    /// change, a short jingle when the day's gift opens. Files rendered ahead of time in Resources/sounds/winter
    /// (Scripts/winter/render-winter.mjs renders them); nothing is made live.
    ///
    /// <para>One output, one mix (<see cref="WinterSoundsMixer"/>), sample gains only. Every level sits under
    /// the launcher's hover note (about -29 dBFS peak at full master volume). Obeys <see cref="WinterAudio.Muted"/>
    /// (the one winter mute, also the launcher speaker button), the master volume, Gentle visuals (quieter)
    /// and <see cref="WinterSeason.IsOn"/>. The beds play only while a panel or launcher window is on screen
    /// and no show runs; the wind only while snow falls. <see cref="WinterSeason.Panic"/> stops everything at once.</para>
    /// </summary>
    public static class WinterSounds
    {
        // ---- levels: target PEAK in dBFS at master 100 %. Files peak at -1 dBFS. ------------------------
        /// <summary>The launcher hover note's peak at full master (hover.wav -3.1 dBFS x 0.05). Everything sits under it.</summary>
        public const double HoverPeakDb = -29.0;
        public const double BrushQuietDb = -46.0;   // a small knock
        public const double BrushLoudDb = -33.0;    // a whole ledge
        public const double BaubleChimeDb = -35.0;
        public const double TrackChimeDb = -38.0;
        public const double JingleDb = -32.0;
        public const double WindBaseDb = -50.0;     // snow falling, no gust
        public const double WindGustDb = -40.0;     // a full gust
        public const double FireDb = -45.0;         // crackle peaks; the rumble sits far below
        public const double FilePeakDb = -1.0;
        /// <summary>Gentle visuals: the same set, a little further back.</summary>
        public const double GentleDb = -3.0;
        /// <summary>Knocks smaller than this are silent (a hover grazing a thin cap).</summary>
        public const double BrushFloor = 0.03;

        public static float Gain(double targetPeakDb) => (float)Math.Pow(10, (targetPeakDb - FilePeakDb) / 20);

        /// <summary>A knock of <paramref name="amount01"/> as a peak level: louder for more snow, never past <see cref="BrushLoudDb"/>.</summary>
        public static double BrushDb(double amount01) =>
            BrushQuietDb + (BrushLoudDb - BrushQuietDb) * Math.Sqrt(Math.Clamp(amount01, 0, 1));

        private const string Dir = "winter/";
        private static readonly string[] Brushes = { "brush_1.wav", "brush_2.wav", "brush_3.wav" };
        private static readonly string[] Chimes = { "chime_1.wav", "chime_2.wav", "chime_3.wav" };

        private static readonly object Gate = new();
        private static readonly Dictionary<string, WinterClip?> Clips = new(StringComparer.OrdinalIgnoreCase);
        private static readonly WinterSoundsMixer Mix = new();
        private static readonly Random Rng = new();
        private static WaveOutEvent? _out;
        private static bool _opening;
        private static DateTime _retryAfter = DateTime.MinValue;
        private static DateTime _quietSince = DateTime.MaxValue;
        private static DateTime _lastBrush = DateTime.MinValue;
        private static DateTime _panicUntil = DateTime.MinValue;
        private static int _lastBrushIx = -1, _lastChimeIx = -1;
        private static DispatcherTimer? _tick;
        private static bool _started;
        private static bool _audible;

        /// <summary>Hook the cues and the gates. Idempotent. Call once from App startup on the UI thread.</summary>
        public static void Start()
        {
            if (_started) return;
            _started = true;
            SeasonCues.SnowKnocked += OnSnowKnocked;
            SeasonCues.Gust += OnGust;
            SeasonCues.BaublePopped += OnBaublePopped;
            SeasonCues.TrackChanged += OnTrackChanged;
            SeasonCues.GiftOpened += OnGiftOpened;
            WinterSeason.Changed += Reevaluate;
            WinterSeason.Panic += Panic;
            WinterAudio.MutedChanged += OnMutedChanged;

            // Window visibility and the show have no single event: look every two seconds. A few property reads.
            try
            {
                _tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
                _tick.Tick += (_, _) => Reevaluate();
                _tick.Start();
            }
            catch (Exception ex) { Log.Debug(ex, "[Winter] sound tick not started"); }
            Reevaluate();
        }

        // ---- cues ------------------------------------------------------------------------------------------

        private static void OnSnowKnocked(double amount01, double xNorm)
        {
            if (amount01 < BrushFloor) return;
            var now = DateTime.UtcNow;
            if ((now - _lastBrush).TotalMilliseconds < 70) return;   // a sweep along a row is one rustle, not a drum roll
            _lastBrush = now;
            Cue(PickNew(Brushes, ref _lastBrushIx), BrushDb(amount01), xNorm * 2 - 1, jitter: true);
        }

        private static void OnGust(double strength01)
        {
            Mix.Gust(strength01);
        }

        private static void OnBaublePopped(double xNorm) => Cue(PickNew(Chimes, ref _lastChimeIx), BaubleChimeDb, xNorm * 2 - 1);

        private static void OnTrackChanged() => Cue(PickNew(Chimes, ref _lastChimeIx), TrackChimeDb, 0);

        private static void OnGiftOpened() => Cue("jingle.wav", JingleDb, 0);

        private static void OnMutedChanged()
        {
            _panicUntil = DateTime.MinValue;   // the player touched the sound switch: a panic hold ends
            Reevaluate();
        }

        private static void Cue(string file, double peakDb, double pan, bool jitter = false)
        {
            try
            {
                // Any winter interaction ends the hold a panic left on the beds.
                _panicUntil = DateTime.MinValue;
                Reevaluate();
                if (!_audible) return;
                var clip = Load(file);
                if (clip == null) return;
                var gain = Gain(peakDb) * (jitter ? (float)(0.85 + Rng.NextDouble() * 0.3) : 1f);
                Mix.Play(clip, gain, pan);
                EnsureOutput();
            }
            catch (Exception ex) { Log.Debug(ex, "[Winter] cue {File} failed", file); }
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
                _audible = audio != null
                    && WinterSeason.IsOn
                    && !WinterAudio.Muted
                    && !audio.IsOutputSuppressed
                    && master > 0;

                double gentle = Safety.GentleVisuals.On ? Math.Pow(10, GentleDb / 20) : 1;
                Mix.MasterTarget = _audible ? (float)(Math.Clamp(master / 100.0, 0, 1) * gentle) : 0f;

                bool beds = _audible
                    && DateTime.UtcNow >= _panicUntil
                    && !MotionFx.ShowRunning
                    && AWindowIsOnScreen();
                Mix.WindOn = beds && WinterSeason.SnowfallOn;
                Mix.WindBase = Gain(WindBaseDb);
                Mix.WindSwell = Gain(WindGustDb) - Gain(WindBaseDb);
                Mix.FireTarget = beds ? Gain(FireDb) : 0f;

                if (beds) EnsureOutput();
                else if (_out != null) CloseWhenQuiet();
            }
            catch (Exception ex) { Log.Debug(ex, "[Winter] sound gates not read"); }
        }

        /// <summary>A panel or launcher window shown and not minimised.</summary>
        private static bool AWindowIsOnScreen()
        {
            var app = Application.Current;
            if (app == null) return false;
            foreach (Window w in app.Windows)
            {
                if (!(w is global::ConditioningControlPanel.MainWindow || w is global::ConditioningControlPanel.Launcher.LauncherWindow)) continue;
                if (w.IsVisible && w.WindowState != WindowState.Minimized) return true;
            }
            return false;
        }

        private static void CloseWhenQuiet()
        {
            if (Mix.IsSounding) { _quietSince = DateTime.MaxValue; return; }
            var now = DateTime.UtcNow;
            if (_quietSince == DateTime.MaxValue) { _quietSince = now; return; }
            if ((now - _quietSince).TotalSeconds < 6) return;   // let a last chime ring out, keep the device for a quick next cue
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
            // Opening a device and decoding the beds stay off the UI thread.
            Task.Run(() =>
            {
                WaveOutEvent? w = null;
                try
                {
                    Mix.SetBeds(Load("wind_bed.wav"), Load("fire_bed.wav"));
                    foreach (var f in Brushes.Concat(Chimes)) Load(f);
                    Load("jingle.wav");

                    w = App.Audio?.CreateWaveOut();
                    if (w == null) { lock (Gate) _retryAfter = DateTime.UtcNow.AddSeconds(30); return; }
                    w.DesiredLatency = 200;
                    w.Init(Mix);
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
            if (w == null) return;
            try { w.PlaybackStopped -= OnStopped; } catch { }
            WaveOutTeardown.Release(w, (IDisposable?)null, tag);
        }

        /// <summary>Panic or stop-all: silent now, device released, beds held until the player touches a winter
        /// thing again or a minute passes.</summary>
        public static void Panic()
        {
            try
            {
                _panicUntil = DateTime.UtcNow.AddMinutes(1);
                Mix.Silence();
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
                    // Cap: a mod's 10-minute file must not sit in memory as a "brush".
                    if (all.Count > 0 && all.Count <= fmt.SampleRate * fmt.Channels * 60)
                        clip = WinterClip.FromInterleaved(all.ToArray(), fmt.Channels, fmt.SampleRate);
                }
            }
            catch (Exception ex) { Log.Debug(ex, "[Winter] {File} not loaded", file); }

            lock (Clips) Clips[file] = clip;
            return clip;
        }
    }
}
