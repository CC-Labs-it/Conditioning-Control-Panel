using System;
using System.ComponentModel;
using System.IO;
using System.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// The Avalonia head's mind-wipe service: WPF <c>Services/LockCard/MindWipeService.cs</c> over
    /// <see cref="CoreMindWipe"/>. The deciding half (tick interval, per-tick probability, clip
    /// discovery) is <see cref="MindWipeSchedule"/> in Core; this is the playing half.
    ///
    /// <para>The loop is WPF's two-player 120 ms crossfade (MindWipeService.cs:54-66, 284-345): the play
    /// seam's loop voice is <see cref="OverlapLoop"/>, which starts the next copy of the clip, a LibVLC player
    /// of its own, 120 ms before the current one ends, both at the loop's gain through the overlap.</para>
    /// </summary>
    internal sealed class MindWipePlayer
    {
        /// <summary>One playing clip; volume is 0..1 and can change while it plays.</summary>
        internal interface IVoice : IDisposable { double Volume { set; } }

        private readonly Func<string, double, bool, Action, IVoice?> _play;
        private readonly Func<string, Action, LibVlcAudio.IPreparedVoice?> _prepare;
        private readonly TimeProvider _time;
        private readonly Func<double> _roll;
        private readonly Random _random = new();
        private readonly object _lock = new();
        private string[] _clips = Array.Empty<string>();
        private ITimer? _tick;
        private long _loopStarted;
        private bool _cleanSlatePaid;
        private IVoice? _oneShot, _loop;
        private bool _running, _sessionMode;
        private int _sessionBase;
        private long _generation, _loopGeneration;
        private DateTime _sessionStart;
        private double _frequency = 6, _volume = 0.5;

        /// <summary>A loop voice that says when its next copy starts (WPF MindWipeService.CrossfadeTimer_Tick).</summary>
        internal interface ILoopVoice : IVoice { Action? Boundary { set; } }

        /// <summary>WPF Clean Slate (MindWipeService.cs:350-362): raised once per loop with its length in seconds, at
        /// the first clip boundary 60 s or more in, while the service runs.</summary>
        internal Action<double>? CleanSlate;

        /// <summary>WPF MindWipeService.MindWipeTriggered: raised on interval and TriggerOnce playback, never on loop.</summary>
        internal static event Action? Triggered;

        /// <param name="play">Starts a clip (path, 0..1 volume, loop, called once when it ends or errors)
        /// or returns null when it cannot.</param>
        internal MindWipePlayer(Func<string, double, bool, Action, IVoice?> play, Func<string, Action, LibVlcAudio.IPreparedVoice?> prepare, TimeProvider? time = null, Func<double>? roll = null)
        {
            _play = play;
            _prepare = prepare;
            _time = time ?? TimeProvider.System;
            _roll = roll ?? _random.NextDouble;
            ReloadClips();
        }

        internal bool IsRunning { get { lock (_lock) return _running; } }
        internal bool IsLooping { get { lock (_lock) return _loop != null; } }
        internal int ClipCount { get { lock (_lock) return _clips.Length; } }

        /// <summary>Seeds every <see cref="CoreMindWipe"/> provider with this instance.</summary>
        internal void Seed()
        {
            CoreMindWipe.StartProvider = Start;
            CoreMindWipe.StartSessionProvider = StartSession;
            CoreMindWipe.StopProvider = Stop;
            CoreMindWipe.IsRunningProvider = () => IsRunning;
            CoreMindWipe.TriggerOnceProvider = TriggerOnce;
            CoreMindWipe.StartLoopProvider = StartLoop;
            CoreMindWipe.StopLoopProvider = StopLoop;
            CoreMindWipe.IsLoopingProvider = () => IsLooping;
            CoreMindWipe.UpdateSettingsProvider = UpdateSettings;
            CoreMindWipe.ReloadClipsProvider = ReloadClips;
            CoreMindWipe.ClipCountProvider = () => ClipCount;
            WatchMaster();
        }

        // WPF MindWipeService.cs:136-160,173-174: whatever is sounding follows the master dial live, whoever moves it.
        private AppSettings? _masterSettings;
        private SettingsService? _masterService;

        internal void WatchMaster()
        {
            UnwatchMaster();
            lock (_lock)
            {
                _masterSettings = CoreSettings.Current;
                _masterSettings.PropertyChanged += OnSettingChanged;
                _masterService = CoreSettings.Service;
                if (_masterService != null) _masterService.CurrentReplaced += OnSettingsReplaced;
            }
        }

        internal void UnwatchMaster()
        {
            lock (_lock)
            {
                if (_masterSettings != null) _masterSettings.PropertyChanged -= OnSettingChanged;
                if (_masterService != null) _masterService.CurrentReplaced -= OnSettingsReplaced;
                _masterSettings = null;
                _masterService = null;
            }
        }

        private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(AppSettings.MasterVolume))
                lock (_lock) ApplyGain();
        }

        // A cloud restore or reset swaps the settings object: follow it, and its level.
        private void OnSettingsReplaced()
        {
            lock (_lock)
            {
                if (_masterSettings == null) return;
                _masterSettings.PropertyChanged -= OnSettingChanged;
                _masterSettings = CoreSettings.Current;
                _masterSettings.PropertyChanged += OnSettingChanged;
                ApplyGain();
            }
        }

        /// <summary>The level heard: the feature's own beneath the master (WPF CurrentGain, MindWipeService.cs:136).</summary>
        internal double CurrentGain => MindWipeSchedule.EffectiveVolume(CoreSettings.Current.MasterVolume, _volume);

        // Under _lock. A disposed voice must not keep the other one from following the dial.
        private void ApplyGain()
        {
            var gain = CurrentGain;
            try { if (_oneShot != null) _oneShot.Volume = gain; } catch (Exception ex) { Log.Debug(ex, "MindWipe: one-shot gain"); }
            try { if (_loop != null) _loop.Volume = gain; } catch (Exception ex) { Log.Debug(ex, "MindWipe: loop gain"); }
        }

        /// <summary>Clip discovery; tests swap it (the test host ships the legacy clips).</summary>
        internal static Func<string?, string[]> DiscoverClips = MindWipeSchedule.DiscoverClips;

        internal void ReloadClips()
        {
            var clips = DiscoverClips(CoreSettings.Current.MindWipeAudioPath);
            lock (_lock) _clips = clips;
        }

        internal void Start(double frequencyPerHour, double volume)
        {
            bool started = false;
            lock (_lock)
            {
                if (!_running)
                {
                    _running = started = true;
                    _sessionMode = false;
                    var every = MindWipeSchedule.TickInterval;
                    _tick = _time.CreateTimer(_ => Tick(), null, every, every);
                }
            }
            UpdateSettings(frequencyPerHour, volume);
            if (started) App.DiscordRpc?.SetMindWipeActivity();   // WPF MindWipeService.cs:179
            Log.Information("MindWipe: Started (frequency: {Freq}/hour, volume: {Vol}%, files: {Count})",
                frequencyPerHour, volume * 100, ClipCount);
        }

        /// <summary>WPF StartSession (MindWipeService.cs:232-248): escalating per five-minute block from now.
        /// The session sets the volume first (SessionEngine.cs:218); a running service ignores it all.</summary>
        internal void StartSession(int baseMultiplier, double volume)
        {
            lock (_lock)
            {
                if (_running) return;
                _running = _sessionMode = true;
                _sessionBase = baseMultiplier;
                _sessionStart = _time.GetLocalNow().DateTime;
                _volume = MindWipeSchedule.ClampVolume(volume);
                var every = MindWipeSchedule.TickInterval;
                _tick = _time.CreateTimer(_ => Tick(), null, every, every);
            }
            App.DiscordRpc?.SetMindWipeActivity();   // WPF MindWipeService.cs:245
            Log.Information("MindWipe: Started in session mode (base multiplier: {Base})", baseMultiplier);
        }

        /// <summary>Everything off, running or not: panic reaches a test clip played with the service stopped.</summary>
        internal void Stop()
        {
            IVoice? oneShot;
            ITimer? tick;
            bool wasRunning;
            lock (_lock)
            {
                wasRunning = _running;
                _running = false;
                ++_generation;
                oneShot = _oneShot; _oneShot = null;
                tick = _tick; _tick = null;
            }
            tick?.Dispose();
            oneShot?.Dispose();
            StopLoop();
            if (wasRunning) App.DiscordRpc?.SetIdleActivity();   // WPF MindWipeService.cs:230, after the audio teardown
        }

        internal void UpdateSettings(double frequencyPerHour, double volume)
        {
            lock (_lock)
            {
                _frequency = MindWipeSchedule.ClampFrequency(frequencyPerHour);
                _volume = MindWipeSchedule.ClampVolume(volume);
                ApplyGain();
            }
        }

        /// <summary>WPF Timer_Tick: no random clips over a loop.</summary>
        private void Tick()
        {
            long generation;
            lock (_lock)
            {
                if (!_running || _loop != null || _clips.Length == 0) return;
                // WPF MindWipeService.cs:238,717: local wall time, including backward/DST jumps.
                var probability = _sessionMode
                    ? MindWipeSchedule.SessionProbability(_sessionBase, _time.GetLocalNow().DateTime - _sessionStart)
                    : MindWipeSchedule.Probability(_frequency);
                if (_roll() >= probability) return;
                generation = ++_generation;
            }
            PlayOnce(generation);
        }

        /// <summary>WPF TriggerOnce: plays at the saved volume, with the service stopped too.</summary>
        internal void TriggerOnce()
        {
            long generation;
            lock (_lock)
            {
                // WPF MindWipeService.cs:870-881: no clips is a warning box for every caller (Takeover, the voice
                // command, the gaze reward; the card checks first itself), and the saved volume is left alone.
                if (_clips.Length == 0) generation = -1;
                else
                {
                    _volume = MindWipeSchedule.ClampVolume(CoreSettings.Current.MindWipeVolume / 100.0);
                    generation = ++_generation;
                }
            }
            if (generation < 0)
            {
                Log.Warning("MindWipe: No audio files available in assets/mindwipe/");
                try { NoClipsWarning(); } catch (Exception ex) { Log.Debug(ex, "MindWipe: no-clips warning"); }
                return;
            }
            PlayOnce(generation);
        }

        /// <summary>WPF's <c>MessageBox.Show(mindwipe_no_audio_files, mindwipe_title)</c>, on the UI thread over the
        /// panel. Stricter, kept: never in the post-panic quiet, and one box at a time. Tests swap it.</summary>
        internal static Action NoClipsWarning = () => global::Avalonia.Threading.Dispatcher.UIThread.Post(ShowNoClipsBox);
        private static bool _noClipsBoxOpen;

        private static async void ShowNoClipsBox()
        {
            if (_noClipsBoxOpen || ConditioningControlPanel.Services.Safety.PanicAftermath.TriggersSilenced()) return;
            _noClipsBoxOpen = true;
            try
            {
                var lifetime = global::Avalonia.Application.Current?.ApplicationLifetime
                    as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
                await BuildNoClipsBox().ShowDialogSafe(lifetime?.MainWindow);
            }
            catch (Exception ex) { Log.Debug(ex, "MindWipe: no-clips box"); }
            finally { _noClipsBoxOpen = false; }
        }

        /// <summary>The box itself: WPF MindWipeService.cs:875-879, title mindwipe_title, text
        /// mindwipe_no_audio_files, OK only, MessageBoxImage.Warning.</summary>
        internal static Views.Dialogs.MessageDialog BuildNoClipsBox() =>
            new(ConditioningControlPanel.Localization.Loc.Get("mindwipe_title"),
                ConditioningControlPanel.Localization.Loc.Get("mindwipe_no_audio_files"), showCancel: false,
                icon: Views.Dialogs.MessageIcon.Warning);

        private void PlayOnce(long generation)
        {
            // WPF MindWipeService.cs:803: endpoint down, stay quiet instead of opening a device.
            if (CoreAudio.IsOutputSuppressed) return;
            string clip;
            lock (_lock)
            {
                if (generation != _generation || _clips.Length == 0) return;
                clip = _clips[_random.Next(_clips.Length)];
            }
            LibVlcAudio.IPreparedVoice? voice = null;
            voice = _prepare(clip, () => { lock (_lock) if (ReferenceEquals(_oneShot, voice)) _oneShot = null; });
            IVoice? displaced = null;
            bool started = false;
            double volume = 0;
            lock (_lock)
            {
                // A Stop or a newer one-shot while this one prepared wins; the gain is read now, so a
                // volume change during preparation is heard from the first sample.
                if (generation == _generation && voice != null)
                {
                    volume = CurrentGain;
                    voice.Volume = volume;
                    if (voice.Play() && generation == _generation)
                    {
                        displaced = _oneShot; _oneShot = voice; started = true;
                    }
                }
            }
            displaced?.Dispose();
            if (!started) { voice?.Dispose(); return; }
            // WPF App.xaml.cs:750-752: a played one-shot feeds the memory favourite.
            App.NoteFeatureUsed(Services.Companion.Brain.MemorySignalWriter.FeatureMindWipe);
            // WPF MindWipeService.cs:827: notify avatar/UI listeners after one-shot playback starts.
            try { Triggered?.Invoke(); } catch (Exception ex) { Log.Debug("MindWipe triggered handler: {E}", ex.Message); }
            // The bug report's recent sounds (WPF MindWipeService.cs:918, via EngineOffAudioLog).
            ConditioningControlPanel.Services.Audio.RecentSounds.Shared.Note("mindwipe", clip, CoreEngine.IsRunning || ConditioningControlPanel.CoreSession.IsSessionRunning, false, DateTime.Now);
            Log.Debug("MindWipe: Playing {File} at {Heard}% after master", Path.GetFileName(clip), Math.Round(volume * 100));
        }

        internal void StartLoop(double volume)
        {
            StopLoop();
            string clip;
            long generation;
            lock (_lock)
            {
                if (_clips.Length == 0) { Log.Warning("MindWipe: No audio files available for loop"); return; }
                clip = _clips[_random.Next(_clips.Length)];
                _volume = MindWipeSchedule.ClampVolume(volume);
                generation = _loopGeneration;   // StopLoop above advanced it
            }
            // WPF MindWipeService.cs:477: endpoint down, no loop device is opened.
            if (CoreAudio.IsOutputSuppressed) return;
            IVoice? voice = null;
            // A loop that dies (decode error, device gone) is no longer looping: IsLooping says so.
            var started = _time.GetTimestamp();   // WPF _loopStartTime, taken before the first player is built
            voice = _play(clip, CurrentGain, true, () =>
            {
                lock (_lock) if (ReferenceEquals(_loop, voice)) _loop = null;
            });
            if (voice == null) return;
            bool stale;
            lock (_lock)
            {
                // Restack b178 (#4375): a Stop (panic) or a newer StartLoop while this one built its
                // voice wins. WPF MindWipeService.cs:553-563 arbitrates the same way under its lock.
                stale = generation != _loopGeneration;
                if (!stale)
                {
                    _loop = voice;
                    _loopStarted = started;
                    _cleanSlatePaid = false;
                }
            }
            if (!stale && voice is ILoopVoice seams) seams.Boundary = () => LoopBoundary(voice);
            if (stale)
            {
                voice.Dispose();
                Log.Debug("MindWipe: a stop beat the loop start, voice discarded");
                return;
            }
            ConditioningControlPanel.Services.Audio.RecentSounds.Shared.Note("mindwipe-loop", clip, CoreEngine.IsRunning || ConditioningControlPanel.CoreSession.IsSessionRunning, false, DateTime.Now);   // WPF MindWipeService.cs:485
            Log.Information("MindWipe: Loop started with {File} at {Vol}% volume, {Heard}% after master", Path.GetFileName(clip), volume * 100, Math.Round(CurrentGain * 100));
        }

        // WPF CrossfadeTimer_Tick (:350-362): Clean Slate is checked only at a clip boundary of a live loop on a
        // running service, so a loop stopped before its first boundary past 60 s pays nothing.
        private void LoopBoundary(IVoice voice)
        {
            double seconds;
            lock (_lock)
            {
                if (!ReferenceEquals(_loop, voice) || !_running || _cleanSlatePaid) return;
                seconds = _time.GetElapsedTime(_loopStarted).TotalSeconds;
                if (seconds < 60) return;
                _cleanSlatePaid = true;
            }
            Log.Information("MindWipe: Clean Slate achievement triggered at {Elapsed:F0}s", seconds);
            CleanSlate?.Invoke(seconds);
        }

        internal void StopLoop()
        {
            IVoice? loop;
            lock (_lock) { ++_loopGeneration; loop = _loop; _loop = null; }
            loop?.Dispose();
        }
    }
}
