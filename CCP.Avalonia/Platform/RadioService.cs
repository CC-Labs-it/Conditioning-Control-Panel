using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Audio;
using ConditioningControlPanel.Services.Radio;
using LibVLCSharp.Shared;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// CC Labs Radio (ported from ConditioningControlPanel/Services/Radio/RadioService.cs): lo-fi stations + Mix on the
    /// shared LibVLC engine (<see cref="LibVlcAudio.Shared"/>, cubic volume over WPF's squared gain curve). Shipped
    /// tracks play from install. Pauses during sessions and resumes after; panic stops and never resumes; app exit
    /// disposes before LibVLC shutdown; never starts unasked unless <c>RadioAutoStart</c>.
    /// </summary>
    public sealed class RadioService
    {
        internal interface IRadioPlayer : IDisposable
        {
            bool IsPlaying { get; }
            bool IsPaused { get; }
            float Gain { set; }
            bool Open(string path, float gain);
            void Pause();
            void Resume();
            void Mute();
            void Stop(bool releaseNow = false);
            event Action? Ended;
            event Action? Failed;
        }

        private static RadioService? _instance;
        public static RadioService Instance => _instance ??= new RadioService();
        internal static void StopForPanic() => _instance?.Panic();
        internal static void ShutdownIfCreated() => _instance?.Shutdown();
        internal static IDisposable UseInstanceForTests(RadioService replacement)
        {
            var prev = _instance;
            _instance = replacement;
            return new Restore(() => _instance = prev);
        }

        private sealed class Restore(Action undo) : IDisposable { public void Dispose() => undo(); }

        private readonly IRadioPlayer _player;
        private readonly Func<AppSettings?> _settings;
        private readonly Action _saveSettings;
        private readonly Func<bool> _isSessionRunning;
        private readonly string _baseDir;
        private readonly Action<Action> _postUi;
        private readonly Func<int, int> _randomNext;
        private readonly bool _useTimer;

        private DispatcherTimer? _watch;
        private AppSettings? _hookedSettings;
        private List<RadioTrack> _all = new();
        private bool _stopping, _pausedForSession, _started;

        public IReadOnlyList<RadioTrack> All => _all;
        public RadioTrack? Current { get; private set; }
        public bool IsPlaying => _player.IsPlaying;
        public bool PausedForSession => _pausedForSession;

        public event Action? Changed;

        private RadioService() : this(player: null) { }

        internal RadioService(
            IRadioPlayer? player = null,
            Func<AppSettings?>? settings = null,
            Action? saveSettings = null,
            Func<bool>? isSessionRunning = null,
            string? baseDir = null,
            Action<Action>? postUi = null,
            Func<int, int>? randomNext = null,
            bool useTimer = true)
        {
            _player = player ?? new VlcRadioPlayer();
            _settings = settings ?? (() => CoreSettings.Service?.Current);
            _saveSettings = saveSettings ?? (() => CoreSettings.Save());
            _isSessionRunning = isSessionRunning ?? (() => CoreSession.IsSessionRunning);
            _baseDir = baseDir ?? AppContext.BaseDirectory;
            _postUi = postUi ?? PostToUi;
            _randomNext = randomNext ?? Random.Shared.Next;
            _useTimer = useTimer;
            _player.Ended += () => { if (!_stopping) Next(); };
            _player.Failed += () => { if (!_stopping) { StopPlayer(); Changed?.Invoke(); } };
        }

        private AppSettings? Settings => _settings();

        public void EnsureStarted()
        {
            if (_started) return;
            _started = true;
            try
            {
                var lofi = Path.Combine(_baseDir, "Resources", "web", "fuzz", "assets", "lofi");
                var js = Path.Combine(lofi, "tracks.js");
                _all = RadioCatalog.ParseTracksJs(File.Exists(js) ? File.ReadAllText(js) : null, Path.Combine(lofi, "audio"));
            }
            catch (Exception ex) { Log.Debug("Radio: shipped list: {E}", ex.Message); }

            if (Settings is { } s) { _hookedSettings = s; s.PropertyChanged += OnSettingsChanged; }
            CoreMods.ModChanged += OnCoreModChanged;
            if (_useTimer)
            {
                _watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _watch.Tick += (_, _) => CheckSession();
                _watch.Start();
            }

            PickStartTrack();
            if (Settings?.RadioAutoStart == true && !_isSessionRunning()) Play();
        }

        private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AppSettings.WinterSoundsMuted)) _postUi(ApplyGain);
        }

        public string Playlist => RadioCatalog.IsKnownPlaylist(Settings?.RadioPlaylist) ? Settings!.RadioPlaylist! : RadioCatalog.AutoFor(Settings?.ActiveModId);
        public bool AutoPicked => !RadioCatalog.IsKnownPlaylist(Settings?.RadioPlaylist);
        public string ModPlaylist => RadioCatalog.AutoFor(Settings?.ActiveModId);
        public IReadOnlyList<RadioTrack> TracksOf(string playlist) => RadioCatalog.ListFor(_all, playlist);

        public void SelectPlaylist(string playlist)
        {
            if (!RadioCatalog.IsKnownPlaylist(playlist)) return;
            if (Settings is { } s && s.RadioPlaylist != playlist) { s.RadioPlaylist = playlist; _saveSettings(); }
            var list = TracksOf(playlist);
            if (Current != null && list.Any(t => t.Id == Current.Id)) { Changed?.Invoke(); return; }
            var first = list.Count > 0 ? list[_randomNext(list.Count)] : null;
            if (IsPlaying) { if (first != null) Play(first); else Changed?.Invoke(); }
            else { if (first != null) Current = first; Changed?.Invoke(); }
        }

        internal void OnModChanged() => _postUi(() =>
        {
            if (!AutoPicked || (Current != null && Current.Playlist == Playlist) || IsPlaying) Changed?.Invoke();
            else PickStartTrack();
        });

        private void PickStartTrack()
        {
            var list = TracksOf(Playlist);
            if (list.Count == 0) list = TracksOf(RadioCatalog.Mix);
            Current = list.Count > 0 ? list[_randomNext(list.Count)] : null;
            Changed?.Invoke();
        }

        public void Play()
        {
            EnsureStarted();
            _pausedForSession = false;
            if (_player.IsPaused) { _player.Resume(); Changed?.Invoke(); return; }
            if (_player.IsPlaying) return;
            if ((Current ?? RadioCatalog.NextIn(TracksOf(Playlist), null)) is { } t) Play(t);
        }

        public void Pause() { _pausedForSession = false; PauseCore(); }
        public void TogglePlay() { if (IsPlaying) Pause(); else Play(); }

        public void Next()
        {
            var list = TracksOf(Playlist);
            if (list.Count == 0) list = TracksOf(RadioCatalog.Mix);
            if (RadioCatalog.NextIn(list, Current?.Id) is { } t) Play(t);
        }

        public void Play(RadioTrack track)
        {
            EnsureStarted();
            _pausedForSession = false;
            StopPlayer();
            Current = track;
            if (track.LocalPath != null && File.Exists(track.LocalPath)) Open(track.LocalPath);
            Changed?.Invoke();
        }

        public void Stop() { _pausedForSession = false; StopPlayer(); Changed?.Invoke(); }

        public void Panic()
        {
            try { _player.Mute(); } catch { }
            _postUi(() => { try { Stop(); } catch (Exception ex) { Log.Debug("Radio: panic stop: {E}", ex.Message); } });
        }

        private void OnCoreModChanged(object? _, ModPackage __) => OnModChanged();

        internal void Shutdown()
        {
            _pausedForSession = false; _stopping = true;
            try { _watch?.Stop(); } catch { }
            CoreMods.ModChanged -= OnCoreModChanged;
            if (_hookedSettings != null) { _hookedSettings.PropertyChanged -= OnSettingsChanged; _hookedSettings = null; }
            try { _player.Dispose(); } catch (Exception ex) { Log.Debug("Radio: shutdown: {E}", ex.Message); }
            _stopping = false;
        }

        private void PauseCore()
        {
            try { if (_player.IsPlaying) _player.Pause(); } catch (Exception ex) { Log.Debug("Radio: pause: {E}", ex.Message); }
            Changed?.Invoke();
        }

        internal void CheckSession()
        {
            bool running = _isSessionRunning();
            if (running && IsPlaying) { PauseCore(); _pausedForSession = true; }
            else if (!running && _pausedForSession)
            {
                _pausedForSession = false;
                if (_player.IsPaused)
                {
                    try { _player.Resume(); } catch (Exception ex) { Log.Debug("Radio: resume after session: {E}", ex.Message); }
                    Changed?.Invoke();
                }
            }
        }

        public void SetVolume(double v01) { if (Settings is not { } s) return; s.RadioVolume = v01; ApplyGain(); }
        public void SaveVolume() => _saveSettings();

        private float CurrentGain()
        {
            if (Settings?.WinterSoundsMuted == true) return 0f;
            var vol = Settings?.RadioVolume ?? 0.55;
            return (float)(vol * vol); // WPF squared curve for usable lower slider range
        }

        public void ApplyGain() { try { _player.Gain = CurrentGain(); } catch (Exception ex) { Log.Debug("Radio: gain: {E}", ex.Message); } }

        private void Open(string path)
        {
            StopPlayer();
            try { if (!_player.Open(path, CurrentGain())) StopPlayer(); }
            catch (Exception ex) { Log.Warning(ex, "Radio: could not play {Path}", path); StopPlayer(); }
        }

        private void StopPlayer() { _stopping = true; try { _player.Stop(); } catch { } _stopping = false; }

        private static void PostToUi(Action action) { if (Dispatcher.UIThread.CheckAccess()) action(); else Dispatcher.UIThread.Post(action); }

        private sealed class VlcRadioPlayer : IRadioPlayer
        {
            private volatile MediaPlayer? _mp;
            private Media? _media;
            private volatile float _gain = 0.55f * 0.55f;
            private bool _playing, _disposed;
            private volatile bool _paused;

            public bool IsPlaying => _playing;
            public bool IsPaused => _paused;
            public float Gain
            {
                set
                {
                    _gain = Math.Clamp(value, 0f, 1f);
                    try { if (_mp is { } mp) mp.Volume = LibVlcAudio.VlcVolume(_gain); } catch (Exception ex) { Log.Debug("Radio: volume: {E}", ex.Message); }
                }
            }

            public event Action? Ended;
            public event Action? Failed;

            public bool Open(string path, float gain)
            {
                if (_disposed || LibVlcAudio.Shared is not { } vlc || string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                Stop();
                _gain = Math.Clamp(gain, 0f, 1f);
                try
                {
                    var media = new Media(vlc, path, FromType.FromPath);
                    _media = media;
                    media.AddOption(LibVlcAudio.NoVideo);
                    var mp = new MediaPlayer(media) { Volume = LibVlcAudio.VlcVolume(_gain) };
                    mp.Playing += (_, _) => ThreadPool.QueueUserWorkItem(_ => OnVlcPlaying(mp));
                    mp.EndReached += (_, _) => ThreadPool.QueueUserWorkItem(_ => Dispatcher.UIThread.Post(() => { if (!ReferenceEquals(mp, _mp)) return; _playing = _paused = false; Ended?.Invoke(); }));
                    mp.EncounteredError += (_, _) => ThreadPool.QueueUserWorkItem(_ => Dispatcher.UIThread.Post(() => { if (!ReferenceEquals(mp, _mp)) return; _playing = _paused = false; Failed?.Invoke(); }));
                    _mp = mp;
                    if (!mp.Play()) { Stop(); return false; }
                    _playing = true; _paused = false;
                    RecentSounds.Shared.Note("radio", path, CoreEngine.IsRunning || CoreSession.IsSessionRunning, false, DateTime.Now);
                    return true;
                }
                catch (Exception ex) { Log.Warning(ex, "Radio: LibVLC open failed for {Path}", path); Stop(); return false; }
            }

            private void OnVlcPlaying(MediaPlayer mp)
            {
                lock (mp)
                {
                    if (!ReferenceEquals(mp, _mp)) return;
                    try { LibVlcAudio.ApplyPreferredDevice(mp); mp.Volume = LibVlcAudio.VlcVolume(_gain); if (_paused) mp.SetPause(true); }
                    catch (Exception ex) { Log.Debug("Radio: playing hook: {E}", ex.Message); }
                }
            }

            public void Pause() { if (!_playing || _mp is not { } mp) return; _playing = false; _paused = true; try { mp.SetPause(true); } catch { } }
            public void Resume() { if (!_paused || _mp is not { } mp) return; _paused = false; _playing = true; try { mp.SetPause(false); } catch { } }
            public void Mute() { try { if (_mp is { } mp) mp.Volume = 0; } catch { } }

            public void Stop(bool releaseNow = false)
            {
                var (mp, media) = (_mp, _media);
                _mp = null; _media = null; _playing = _paused = false;
                if (mp == null) { try { media?.Dispose(); } catch { } return; }
                try { mp.Volume = 0; } catch { }
                void Release() { try { lock (mp) { mp.Stop(); mp.Dispose(); } media?.Dispose(); } catch (Exception ex) { Log.Debug("Radio: release: {E}", ex.Message); } }
                if (releaseNow) Release(); else ThreadPool.QueueUserWorkItem(_ => Release());
            }

            public void Dispose() { if (_disposed) return; _disposed = true; Stop(releaseNow: true); }
        }
    }
}
