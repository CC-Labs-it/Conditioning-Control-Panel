using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ConditioningControlPanel.Services.Season;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace ConditioningControlPanel.Services.Radio
{
    /// <summary>
    /// CC Labs Radio (owner 2026-12-01, handoff-1201/WINTER-BRIEF.md): the lo-fi stations + Mix + Winter Holidays, year-round.
    /// NAudio <see cref="MediaFoundationReader"/> on mp3; shipped wave-1 files play from the install, every other song is
    /// fetched once into <c>&lt;user data&gt;/radio/cache</c> (sha256 checked) and played from disk.
    /// RULES: the level is a SAMPLE gain (never <c>WaveOutEvent.Volume</c>, which is the whole app in the Windows mixer;
    /// never LibVLC, process-wide); <see cref="WinterAudio.Muted"/> silences it; it pauses while a session runs and resumes
    /// after; panic stops it; it never starts by itself unless <c>RadioAutoStart</c>. Every member runs on the UI thread.
    /// </summary>
    public sealed class RadioService : ConditioningControlPanel.Services.Audio.IVideoQuietTarget
    {
        private static RadioService? _instance;
        public static RadioService Instance => _instance ??= new RadioService();
        /// <summary>The radio if anything has opened it yet; null otherwise (never creates it).</summary>
        public static RadioService? IfCreated => _instance;

        private static readonly HttpClient Http = CreateHttp();

        private readonly DispatcherTimer _watch;
        private List<RadioTrack> _shipped = new();
        private List<RadioTrack> _all = new();
        private MediaFoundationReader? _reader;
        private WaveOutEvent? _output;
        private VolumeSampleProvider? _gain;
        private int _generation;
        private bool _stopping;
        private bool _pausedForSession;
        /// <summary>The radio was playing (or loading) when a mandatory video paused it; the video's end resumes it.</summary>
        private bool _pausedForVideo;
        private RadioTrack? _resumeTrackAfterVideo;
        /// <summary>1 normally, 0.2 while a mandatory video holds it lowered.</summary>
        private float _videoGain = 1f;
        private bool _started;

        public IReadOnlyList<RadioTrack> All => _all;
        public RadioTrack? Current { get; private set; }
        public bool IsPlaying => _output?.PlaybackState == PlaybackState.Playing;
        /// <summary>A remote song is being fetched before it can play.</summary>
        public bool IsLoading { get; private set; }
        public bool PausedForSession => _pausedForSession;

        /// <summary>Any change the pill should repaint for: track, play state, playlist, catalogue, loading.</summary>
        public event Action? Changed;

        private RadioService()
        {
            _watch = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
            _watch.Tick += (_, _) => CheckSession();
        }

        // ---------------------------------------------------------------- start-up

        /// <summary>Loads the catalogue (shipped list + cached manifest), fetches the live manifest in the background,
        /// wires mute / panic / session. Safe to call more than once.</summary>
        public void EnsureStarted()
        {
            if (_started) return;
            _started = true;
            try
            {
                var audioDir = Path.Combine(AppContext.BaseDirectory, "Resources", "web", "fuzz", "assets", "lofi", "audio");
                var js = Path.Combine(AppContext.BaseDirectory, "Resources", "web", "fuzz", "assets", "lofi", "tracks.js");
                _shipped = RadioCatalog.ParseTracksJs(File.Exists(js) ? File.ReadAllText(js) : null, audioDir);
            }
            catch (Exception ex) { App.Logger?.Debug("Radio: shipped list: {E}", ex.Message); }

            string? cached = null;
            try { if (File.Exists(ManifestCachePath)) cached = File.ReadAllText(ManifestCachePath); }
            catch (Exception ex) { App.Logger?.Debug("Radio: cached manifest: {E}", ex.Message); }
            ApplyManifest(cached);

            WinterAudio.MutedChanged += ApplyGain;
            WinterSeason.Panic += Panic;
            WinterSeason.Changed += () => Changed?.Invoke();
            try { if (App.Mods != null) App.Mods.ModChanged += (_, _) => OnModChanged(); } catch { }
            try { if (Application.Current != null) Application.Current.Exit += (_, _) => DisposeOutput(); } catch { }
            _watch.Start();

            PickStartTrack();
            _ = FetchManifestAsync();

            if (App.Settings?.Current?.RadioAutoStart == true && !App.IsSessionRunning) Play();
        }

        private static string RadioDir => Path.Combine(App.UserDataPath, "radio");
        private static string CacheDir => Path.Combine(RadioDir, "cache");
        private static string ManifestCachePath => Path.Combine(RadioDir, "radio.json");

        private void ApplyManifest(string? json)
        {
            var (remote, winter) = RadioCatalog.ParseManifest(json);
            _all = RadioCatalog.Merge(_shipped, remote);
            if (winter != null)
            {
                try { WinterSeason.SetServer(winter.On, winter.From, winter.To); }
                catch (Exception ex) { App.Logger?.Debug("Radio: season block: {E}", ex.Message); }
            }
            Changed?.Invoke();
        }

        private async Task FetchManifestAsync()
        {
            if (App.Settings?.Current?.OfflineMode == true) return;
            try
            {
                var json = await Http.GetStringAsync(RadioCatalog.ManifestUrl).ConfigureAwait(false);
                if (RadioCatalog.ParseManifest(json).Tracks.Count == 0 && !json.Contains("\"winter\"")) return;
                try { Directory.CreateDirectory(RadioDir); File.WriteAllText(ManifestCachePath, json); }
                catch (Exception ex) { App.Logger?.Debug("Radio: manifest cache write: {E}", ex.Message); }
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    ApplyManifest(json);
                    if (Current == null) PickStartTrack();
                }), DispatcherPriority.Normal);
            }
            catch (Exception ex) { App.Logger?.Debug("Radio: manifest fetch: {E}", ex.Message); }
        }

        // ---------------------------------------------------------------- playlist

        /// <summary>The playlist in force: the player's pick, else the one that fits the active mod.</summary>
        public string Playlist
        {
            get
            {
                var pick = App.Settings?.Current?.RadioPlaylist;
                return RadioCatalog.IsKnownPlaylist(pick) ? pick! : RadioCatalog.AutoFor(App.Settings?.Current?.ActiveModId);
            }
        }

        /// <summary>True while the playlist follows the mod (the player has not picked one).</summary>
        public bool AutoPicked => !RadioCatalog.IsKnownPlaylist(App.Settings?.Current?.RadioPlaylist);

        /// <summary>The playlist that fits the active mod ("your mod" in the list).</summary>
        public string ModPlaylist => RadioCatalog.AutoFor(App.Settings?.Current?.ActiveModId);

        public IReadOnlyList<RadioTrack> TracksOf(string playlist) => RadioCatalog.ListFor(_all, playlist);

        /// <summary>The player picks a playlist: remembered, and the radio moves to it (playing on if it was playing).</summary>
        public void SelectPlaylist(string playlist)
        {
            if (!RadioCatalog.IsKnownPlaylist(playlist)) return;
            var s = App.Settings?.Current;
            if (s != null && s.RadioPlaylist != playlist) { s.RadioPlaylist = playlist; App.Settings?.Save(); }
            var list = TracksOf(playlist);
            if (Current != null && list.Any(t => t.Id == Current.Id)) { Changed?.Invoke(); return; }
            var first = list.Count > 0 ? list[Random.Shared.Next(list.Count)] : null;
            if (IsPlaying || IsLoading) { if (first != null) Play(first); else Changed?.Invoke(); }
            else { if (first != null) Current = first; Changed?.Invoke(); }
        }

        private void OnModChanged()
        {
            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!AutoPicked) { Changed?.Invoke(); return; }
                if (Current != null && Current.Playlist == Playlist) { Changed?.Invoke(); return; }
                if (!IsPlaying && !IsLoading) PickStartTrack();
                else Changed?.Invoke();
            }), DispatcherPriority.Normal);
        }

        private void PickStartTrack()
        {
            var list = TracksOf(Playlist);
            if (list.Count == 0) list = TracksOf(RadioCatalog.Mix);
            Current = list.Count > 0 ? list[Random.Shared.Next(list.Count)] : null;
            Changed?.Invoke();
        }

        // ---------------------------------------------------------------- transport

        /// <summary>Play / resume. With nothing loaded, starts the current (or first) track of the playlist.</summary>
        public void Play()
        {
            EnsureStarted();
            _pausedForSession = false;
            _pausedForVideo = false;
            if (_output != null && _output.PlaybackState == PlaybackState.Paused)
            {
                try { _output.Play(); } catch (Exception ex) { App.Logger?.Debug("Radio: resume: {E}", ex.Message); }
                Changed?.Invoke();
                return;
            }
            if (_output != null && _output.PlaybackState == PlaybackState.Playing) return;
            var t = Current ?? RadioCatalog.NextIn(TracksOf(Playlist), null);
            if (t != null) Play(t);
        }

        public void Pause()
        {
            _pausedForSession = false;
            _pausedForVideo = false;
            PauseCore();
        }

        public void TogglePlay()
        {
            if (IsPlaying || IsLoading) Pause(); else Play();
        }

        /// <summary>The next track of the playlist (the Mix when the playlist is empty, e.g. Winter before any upload).</summary>
        public void Next()
        {
            var list = TracksOf(Playlist);
            if (list.Count == 0) list = TracksOf(RadioCatalog.Mix);
            var t = RadioCatalog.NextIn(list, Current?.Id);
            if (t != null) Play(t);
        }

        /// <summary>Starts <paramref name="track"/> from the top. A remote song is fetched into the cache first.</summary>
        public void Play(RadioTrack track)
        {
            EnsureStarted();
            _pausedForSession = false;
            _pausedForVideo = false;
            var gen = ++_generation;
            DisposeOutput();
            Current = track;
            SeasonCues.RaiseTrackChanged();

            var local = track.LocalPath ?? CachedPath(track);
            if (local != null && File.Exists(local) && (track.LocalPath != null || CacheOk(track, local)))
            {
                IsLoading = false;
                Open(local);
                Changed?.Invoke();
                PrefetchNext();
                return;
            }

            if (track.Url == null || App.Settings?.Current?.OfflineMode == true)
            {
                IsLoading = false;
                Changed?.Invoke();
                return;
            }

            IsLoading = true;
            Changed?.Invoke();
            _ = FetchAsync(track).ContinueWith(task =>
            {
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (gen != _generation) return;   // the player moved on while it loaded
                    IsLoading = false;
                    if (task.Status == TaskStatus.RanToCompletion && task.Result != null && !App.IsSessionRunning) Open(task.Result);
                    else if (task.Status == TaskStatus.RanToCompletion && task.Result != null) { Open(task.Result); PauseCore(); _pausedForSession = true; }
                    Changed?.Invoke();
                    PrefetchNext();
                }), DispatcherPriority.Normal);
            }, TaskScheduler.Default);
        }

        public void Stop()
        {
            _generation++;
            _pausedForSession = false;
            _pausedForVideo = false;
            IsLoading = false;
            DisposeOutput();
            Changed?.Invoke();
        }

        /// <summary>Panic (App.KillAllAudio through WinterSeason.Panic): stop at once, never resume by itself.</summary>
        private void Panic()
        {
            if (Application.Current?.Dispatcher is { } d && !d.CheckAccess()) { d.BeginInvoke(new Action(Panic)); return; }
            try { Stop(); } catch (Exception ex) { App.Logger?.Debug("Radio: panic stop: {E}", ex.Message); }
        }

        private void PauseCore()
        {
            if (IsLoading) { _generation++; IsLoading = false; }
            try { if (_output?.PlaybackState == PlaybackState.Playing) _output.Pause(); }
            catch (Exception ex) { App.Logger?.Debug("Radio: pause: {E}", ex.Message); }
            Changed?.Invoke();
        }

        /// <summary>A session pauses the radio; when it ends, the radio picks up where it was.</summary>
        private void CheckSession()
        {
            bool running = App.IsSessionRunning;
            if (running && IsPlaying) { PauseCore(); _pausedForSession = true; }
            else if (!running && _pausedForSession)
            {
                _pausedForSession = false;
                if (_output?.PlaybackState == PlaybackState.Paused)
                {
                    try { _output.Play(); } catch (Exception ex) { App.Logger?.Debug("Radio: resume after session: {E}", ex.Message); }
                    Changed?.Invoke();
                }
            }
        }

        // ---------------------------------------------------------------- mandatory video (VideoAudioQuiet)

        /// <summary>A mandatory video starts: pause the radio if it plays, or drop it to 20 percent. Any thread.</summary>
        public void QuietForVideo(ConditioningControlPanel.Services.Audio.VideoQuietMode mode)
        {
            if (Application.Current?.Dispatcher is { } d && !d.CheckAccess()) { d.BeginInvoke(new Action(() => QuietForVideo(mode))); return; }
            if (mode == ConditioningControlPanel.Services.Audio.VideoQuietMode.Lower)
            {
                _videoGain = ConditioningControlPanel.Services.Audio.VideoAudioQuiet.LowerGain;
                ApplyGain();
                return;
            }
            if (mode != ConditioningControlPanel.Services.Audio.VideoQuietMode.Pause) return;
            var loadingTrack = IsLoading ? Current : null;
            if (IsPlaying || IsLoading)
            {
                PauseCore();
                _pausedForVideo = true;
                _resumeTrackAfterVideo = loadingTrack;
            }
        }

        /// <summary>The video ended, was skipped or closed: put back what <see cref="QuietForVideo"/> changed, nothing
        /// more. A radio the player paused, stopped or changed during the video is left as the player left it.</summary>
        public void RestoreAfterVideo(bool resume)
        {
            if (Application.Current?.Dispatcher is { } d && !d.CheckAccess()) { d.BeginInvoke(new Action(() => RestoreAfterVideo(resume))); return; }
            _videoGain = 1f;
            ApplyGain();
            if (!_pausedForVideo) return;
            _pausedForVideo = false;
            var track = _resumeTrackAfterVideo;
            _resumeTrackAfterVideo = null;
            if (!resume) { Changed?.Invoke(); return; }
            if (App.IsSessionRunning) { _pausedForSession = true; return; }   // the session's own pause takes over
            if (_output?.PlaybackState == PlaybackState.Paused)
            {
                try { _output.Play(); } catch (Exception ex) { App.Logger?.Debug("Radio: resume after video: {E}", ex.Message); }
                Changed?.Invoke();
            }
            else if (_output == null && track != null && ReferenceEquals(track, Current))
            {
                Play(track);   // it was still fetching when the video paused it
            }
        }

        public void SetVolume(double v01)
        {
            var s = App.Settings?.Current;
            if (s == null) return;
            s.RadioVolume = v01;
            ApplyGain();
        }

        /// <summary>Saves the volume once the player lets go of the slider.</summary>
        public void SaveVolume() => App.Settings?.Save();

        // ---------------------------------------------------------------- audio

        private void Open(string path)
        {
            DisposeOutput();
            try
            {
                _reader = new MediaFoundationReader(path);
                _output = new WaveOutEvent { DesiredLatency = 250 };
                App.Audio?.ApplyPreferredDevice(_output);
                _gain = new VolumeSampleProvider(_reader.ToSampleProvider());
                ApplyGain();
                _output.Init(_gain);
                var output = _output;
                output.PlaybackStopped += (_, e) => OnStopped(output, e);
                _output.Play();
                global::ConditioningControlPanel.Services.Audio.EngineOffAudioLog.Note("radio", path);
            }
            catch (Exception ex)
            {
                App.Logger?.Warning(ex, "Radio: could not play {Path}", path);
                DisposeOutput();
            }
        }

        private void OnStopped(WaveOutEvent output, StoppedEventArgs e)
        {
            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_stopping || !ReferenceEquals(output, _output)) return;
                if (e.Exception != null)
                {
                    App.Logger?.Debug("Radio: device stopped: {E}", e.Exception.Message);
                    DisposeOutput();
                    Changed?.Invoke();
                    return;
                }
                Next();   // the song ended
            }), DispatcherPriority.Normal);
        }

        private void ApplyGain()
        {
            try
            {
                if (_gain == null) return;
                var vol = App.Settings?.Current?.RadioVolume ?? 0.55;
                // Perceived level: a squared curve so the lower half of the slider is usable.
                _gain.Volume = WinterAudio.Muted ? 0f : (float)(vol * vol) * _videoGain;
            }
            catch (Exception ex) { App.Logger?.Debug("Radio: gain: {E}", ex.Message); }
        }

        private void DisposeOutput()
        {
            _stopping = true;
            try { _output?.Stop(); } catch { }
            try { _output?.Dispose(); } catch { }
            try { _reader?.Dispose(); } catch { }
            _output = null; _reader = null; _gain = null;
            _stopping = false;
        }

        // ---------------------------------------------------------------- cache

        private static string? CachedPath(RadioTrack t) =>
            t.Url != null && RadioCatalog.SafeId(t.Id) ? Path.Combine(CacheDir, t.Id + ".mp3") : null;

        private static readonly Dictionary<string, bool> _verified = new();

        private static bool CacheOk(RadioTrack t, string path)
        {
            if (string.IsNullOrEmpty(t.Sha256)) return true;
            var key = path + "|" + t.Sha256;
            lock (_verified) { if (_verified.TryGetValue(key, out var known)) return known; }
            bool ok;
            try { ok = string.Equals(HashFile(path), t.Sha256, StringComparison.OrdinalIgnoreCase); }
            catch { ok = false; }
            lock (_verified) _verified[key] = ok;
            return ok;
        }

        private static string HashFile(string path)
        {
            using var fs = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        }

        private static readonly SemaphoreSlim _fetchGate = new(1, 1);

        /// <summary>Downloads a remote song into the cache (one at a time), checks its sha256, returns the path or null.</summary>
        private static async Task<string?> FetchAsync(RadioTrack t)
        {
            var path = CachedPath(t);
            if (path == null || t.Url == null) return null;
            await _fetchGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (File.Exists(path) && (string.IsNullOrEmpty(t.Sha256) || string.Equals(HashFile(path), t.Sha256, StringComparison.OrdinalIgnoreCase)))
                    return path;
                Directory.CreateDirectory(CacheDir);
                var part = path + ".part";
                using (var resp = await Http.GetAsync(t.Url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    await using var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    await using var dst = File.Create(part);
                    await src.CopyToAsync(dst).ConfigureAwait(false);
                }
                if (!string.IsNullOrEmpty(t.Sha256) && !string.Equals(HashFile(part), t.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    App.Logger?.Warning("Radio: {Id} failed its sha256 check, dropped", t.Id);
                    try { File.Delete(part); } catch { }
                    return null;
                }
                File.Move(part, path, overwrite: true);
                lock (_verified) _verified[path + "|" + t.Sha256] = true;
                return path;
            }
            catch (Exception ex)
            {
                App.Logger?.Debug("Radio: fetch {Id}: {E}", t.Id, ex.Message);
                return null;
            }
            finally { _fetchGate.Release(); }
        }

        private void PrefetchNext()
        {
            if (App.Settings?.Current?.OfflineMode == true) return;
            var list = TracksOf(Playlist);
            var next = RadioCatalog.NextIn(list, Current?.Id);
            if (next?.Url == null) return;
            var path = CachedPath(next);
            if (path == null || File.Exists(path)) return;
            _ = FetchAsync(next);
        }

        private static HttpClient CreateHttp()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("ConditioningControlPanel-Radio/1.0");
            return h;
        }
    }
}
