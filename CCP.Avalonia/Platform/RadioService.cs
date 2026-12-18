using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Audio;
using ConditioningControlPanel.Services.Radio;
using ConditioningControlPanel.Services.Tc;
using LibVLCSharp.Shared;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// CC Labs Radio (ported from ConditioningControlPanel/Services/Radio/RadioService.cs): lo-fi stations + Mix +
    /// Winter Holidays on the shared LibVLC engine (<see cref="LibVlcAudio.Shared"/>, cubic volume over WPF's squared
    /// gain curve). Shipped tracks play from install; remote tracks cache under <c>&lt;user data&gt;/radio/cache</c>
    /// with sha256 verification. Pauses during sessions and resumes after; panic stops and never resumes; app exit
    /// disposes before LibVLC shutdown; never starts unasked unless <c>RadioAutoStart</c>. Surfaces <see cref="Winter"/>
    /// and <see cref="WinterChanged"/> for the upcoming <c>s22-winter-core</c> lane.
    /// </summary>
    public sealed class RadioService : ConditioningControlPanel.Services.Audio.IVideoQuietTarget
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
        public static RadioService Instance => _instance ??= WireTcSeason(WireSeason(new RadioService()));

        /// <summary>The app's own radio hands the manifest's season block to the winter gate, as WPF does
        /// (ConditioningControlPanel/Services/Radio/RadioService.cs:103). Without it the head only knows the built-in
        /// 15 December window and shows no snow while the server says the season has started. A block that arrived
        /// before the wiring is replayed. Test instances are not wired: the season gate is shared static state.</summary>
        internal static RadioService WireSeason(RadioService radio, Action<bool, DateTime?, DateTime?>? sink = null)
        {
            sink ??= ApplySeason;
            radio.WinterChanged += w => sink(w.On, w.From, w.To);
            if (radio.Winter is { } seen) sink(seen.On, seen.From, seen.To);
            return radio;
        }

        internal static void ApplySeason(bool on, DateTime? from, DateTime? to)
        {
            try { global::ConditioningControlPanel.Services.Season.WinterSeason.SetServer(on, from, to); }
            catch (Exception ex) { Log.Debug("Radio: season gate: {E}", ex.Message); }
        }
        /// <summary>7.4.10: the manifest's T&amp;C block goes to the game's season gate, apart from the winter gate (the app's
        /// winter look and the game's Christmas switch never move each other). Every applied manifest passes its word on,
        /// unset included, so a block removed on the server hands the dates back to the game. A word that arrived before
        /// the wiring is replayed. Test instances are not wired: the gate is shared static state.</summary>
        internal static RadioService WireTcSeason(RadioService radio, Action<TcChristmas>? sink = null)
        {
            sink ??= ApplyTcSeason;
            radio.TcChristmasChanged += sink;
            if (radio._tcApplied) sink(radio.TcChristmas);
            return radio;
        }

        internal static void ApplyTcSeason(TcChristmas value)
        {
            try { TcSeasonGate.SetServer(value); }
            catch (Exception ex) { Log.Debug("Radio: T&C season gate: {E}", ex.Message); }
        }

        /// <summary>The T&amp;C window's open (7.4.10): the manifest is otherwise read once per run, so an app left open for
        /// days never saw a flip of the server's switches. Asks the same fetch again when the last attempt is at least
        /// <see cref="ManifestRefreshAge"/> old. Only on the radio the title bar already started (never creates one), never in
        /// Offline Mode, never waits: the game's init goes out with what is known and its next ready carries the newer word.</summary>
        internal static void RefreshManifestIfCreated() => _instance?.RefreshManifestIfStale();

        internal static readonly TimeSpan ManifestRefreshAge = TimeSpan.FromMinutes(30);

        internal void RefreshManifestIfStale()
        {
            if (!_started || IsOffline || !_manifestTask.IsCompleted) return;
            if (_lastManifestFetchUtc is { } last && _utcNow() - last < ManifestRefreshAge) return;
            _manifestTask = FetchManifestAsync();
        }

        internal static void StopForPanic() => _instance?.Panic();
        /// <summary>Row B88: the panic fallback's radio step, for a frozen window thread. Only the first line of
        /// <see cref="Panic"/> (the player's own volume to 0, a LibVLC call); the stop itself posts to the window's
        /// thread, so it stays with the panic pass. Never creates the radio.</summary>
        internal static void MuteForPanic() { if (_instance is { } radio) try { radio._player.Mute(); } catch { } }
        /// <summary>The radio if anything has opened it yet; null otherwise (never creates it).</summary>
        internal static RadioService? IfCreated => _instance;
        internal static void ShutdownIfCreated() => _instance?.Shutdown();
        internal static IDisposable UseInstanceForTests(RadioService replacement)
        {
            var prev = _instance;
            _instance = replacement;
            return new Restore(() => _instance = prev);
        }

        private sealed class Restore(Action undo) : IDisposable { public void Dispose() => undo(); }

        private static readonly HttpClient Http = CreateHttp();

        private readonly IRadioPlayer _player;
        private readonly Func<AppSettings?> _settings;
        private readonly Action _saveSettings;
        private readonly Func<bool> _isSessionRunning;
        private readonly Func<string> _userDataPath;
        private readonly string _baseDir;
        private readonly Func<string, Task<string?>> _fetchText;
        private readonly Func<string, Stream, Task<bool>> _downloadTo;
        private readonly Action<Action> _postUi;
        private readonly Func<int, int> _randomNext;
        private readonly Func<DateTime> _utcNow;
        private readonly bool _useTimer;
        private readonly Dictionary<string, bool> _verified = new();
        private readonly SemaphoreSlim _fetchGate = new(1, 1);

        private DispatcherTimer? _watch, _seasonTimer;
        private AppSettings? _hookedSettings;
        private List<RadioTrack> _shipped = new(), _all = new();
        private Task _manifestTask = Task.CompletedTask, _activeFetch = Task.CompletedTask, _prefetchTask = Task.CompletedTask;
        private int _generation, _tcWindows;
        private bool _stopping, _pausedForSession, _started, _tcApplied, _retryTcDownload;
        private DateTime? _lastManifestFetchUtc;
        // WPF main #6819 (VideoAudioQuiet): the radio was playing (or loading) when a mandatory video paused it; the
        // video's end resumes it. Any choice the player makes meanwhile (play, pause, stop, a track) clears it.
        private bool _pausedForVideo;
        private RadioTrack? _resumeTrackAfterVideo;
        /// <summary>1 normally, 0.2 while a mandatory video holds it lowered.</summary>
        private float _videoGain = 1f;

        public IReadOnlyList<RadioTrack> All => _all;
        public RadioTrack? Current { get; private set; }
        public bool IsPlaying => _player.IsPlaying;
        public bool IsLoading { get; private set; }
        public bool PausedForSession => _pausedForSession;
        public RadioWinter? Winter { get; private set; }
        /// <summary>The applied manifest's T&amp;C season word (7.4.10); unset with no block.</summary>
        public TcChristmas TcChristmas { get; private set; }

        public event Action? Changed;
        public event Action<RadioWinter>? WinterChanged;
        public event Action<TcChristmas>? TcChristmasChanged;

        private RadioService() : this(player: null) { }

        internal RadioService(
            IRadioPlayer? player = null,
            Func<AppSettings?>? settings = null,
            Action? saveSettings = null,
            Func<bool>? isSessionRunning = null,
            Func<string>? userDataPath = null,
            string? baseDir = null,
            Func<string, Task<string?>>? fetchText = null,
            Func<string, Stream, Task<bool>>? downloadTo = null,
            Action<Action>? postUi = null,
            Func<int, int>? randomNext = null,
            bool useTimer = true,
            Func<DateTime>? utcNow = null)
        {
            _player = player ?? new VlcRadioPlayer();
            _settings = settings ?? (() => CoreSettings.Service?.Current);
            _saveSettings = saveSettings ?? (() => CoreSettings.Save());
            _isSessionRunning = isSessionRunning ?? (() => CoreSession.IsSessionRunning);
            _userDataPath = userDataPath ?? (() => CorePaths.UserData);
            _baseDir = baseDir ?? AppContext.BaseDirectory;
            _fetchText = fetchText ?? (url => Http.GetStringAsync(url)!);
            _downloadTo = downloadTo ?? DefaultDownloadToAsync;
            _postUi = postUi ?? PostToUi;
            _randomNext = randomNext ?? Random.Shared.Next;
            _useTimer = useTimer;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _player.Ended += () => { if (!_stopping) Next(); };
            _player.Failed += () => { if (!_stopping) { StopPlayer(); Changed?.Invoke(); } };
        }

        private AppSettings? Settings => _settings();
        private bool IsOffline => Settings?.OfflineMode == true;
        private string RadioDir => Path.Combine(_userDataPath(), "radio");
        private string CacheDir => Path.Combine(RadioDir, "cache");
        private string ManifestCachePath => Path.Combine(RadioDir, "radio.json");

        public void EnsureStarted()
        {
            if (_started) return;
            _started = true;
            try
            {
                var lofi = Path.Combine(_baseDir, "Resources", "web", "fuzz", "assets", "lofi");
                var js = Path.Combine(lofi, "tracks.js");
                _shipped = RadioCatalog.ParseTracksJs(File.Exists(js) ? File.ReadAllText(js) : null, Path.Combine(lofi, "audio"));
            }
            catch (Exception ex) { Log.Debug("Radio: shipped list: {E}", ex.Message); }

            string? cached = null;
            try { if (File.Exists(ManifestCachePath)) cached = File.ReadAllText(ManifestCachePath); }
            catch (Exception ex) { Log.Debug("Radio: cached manifest: {E}", ex.Message); }
            ApplyManifest(cached);

            if (Settings is { } s) { _hookedSettings = s; s.PropertyChanged += OnSettingsChanged; }
            CoreMods.ModChanged += OnCoreModChanged;
            // WPF Services/Radio/RadioService.cs:82: the season switching on or off repaints the pill (the Winter chip's place).
            global::ConditioningControlPanel.Services.Season.WinterSeason.Changed += OnSeasonChanged;
            if (_useTimer)
            {
                _watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _watch.Tick += (_, _) => CheckSession();
                _watch.Start();
                global::ConditioningControlPanel.Services.Season.WinterSeason.Recheck();
                _seasonTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
                _seasonTimer.Tick += (_, _) => global::ConditioningControlPanel.Services.Season.WinterSeason.Recheck();
                _seasonTimer.Start();
            }

            PickStartTrack();
            _manifestTask = FetchManifestAsync();
            if (Settings?.RadioAutoStart == true && !_isSessionRunning()) Play();
        }

        internal async Task WaitForPendingWorkAsync()
        {
            await _manifestTask.ConfigureAwait(false);
            await _activeFetch.ConfigureAwait(false);
            await _prefetchTask.ConfigureAwait(false);
        }

        private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AppSettings.WinterSoundsMuted)) _postUi(ApplyGain);
        }

        private void ApplyManifest(string? json)
        {
            var (remote, winter) = RadioCatalog.ParseManifest(json);
            _all = RadioCatalog.Merge(_shipped, remote);
            if (winter != null)
            {
                Winter = winter;
                try { WinterChanged?.Invoke(winter); } catch (Exception ex) { Log.Debug("Radio: season block: {E}", ex.Message); }
            }
            TcChristmas = RadioCatalog.ParseTcChristmas(json);
            _tcApplied = true;
            try { TcChristmasChanged?.Invoke(TcChristmas); } catch (Exception ex) { Log.Debug("Radio: T&C season block: {E}", ex.Message); }
            Changed?.Invoke();
        }

        private async Task FetchManifestAsync()
        {
            if (IsOffline) return;
            _lastManifestFetchUtc = _utcNow();
            try
            {
                var json = await _fetchText(RadioCatalog.ManifestUrl).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(json)) return;
                if (!RadioCatalog.CanReplaceManifest(json)) return;
                try
                {
                    Directory.CreateDirectory(RadioDir);
                    var tmp = ManifestCachePath + ".tmp";
                    File.WriteAllText(tmp, json);
                    File.Move(tmp, ManifestCachePath, overwrite: true);
                }
                catch (Exception ex) { Log.Debug("Radio: manifest cache write: {E}", ex.Message); }
                _postUi(() => { ApplyManifest(json); if (Current == null) PickStartTrack(); });
            }
            catch (Exception ex) { Log.Debug("Radio: manifest fetch: {E}", ex.Message); }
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
            if (IsPlaying || IsLoading) { if (first != null) Play(first); else Changed?.Invoke(); }
            else { if (first != null) Current = first; Changed?.Invoke(); }
        }

        internal void OnModChanged() => _postUi(() =>
        {
            if (!AutoPicked || (Current != null && Current.Playlist == Playlist) || IsPlaying || IsLoading) Changed?.Invoke();
            else PickStartTrack();
        });

        private void PickStartTrack()
        {
            var list = TracksOf(Playlist);
            if (list.Count == 0) list = TracksOf(RadioCatalog.Mix);
            Current = list.Count > 0 ? list[_randomNext(list.Count)] : null;
            Changed?.Invoke();
        }

        // T&C owns music from its opening menu until the last window closes. Resume on the
        // normal session tick only, so panic (which closes games before stopping radio) wins.
        internal IDisposable HoldForTc()
        {
            _tcWindows++;
            try { CheckSession(); }
            catch (Exception ex) { Log.Debug(ex, "Radio: pausing for T&C"); }
            bool released = false;
            return new Restore(() =>
            {
                if (released) return;
                released = true;
                _tcWindows--;
            });
        }

        public void Play()
        {
            EnsureStarted();
            if (_tcWindows > 0) return;
            _pausedForSession = false;
            _pausedForVideo = false;
            if (_player.IsPaused) { _player.Resume(); Changed?.Invoke(); return; }
            if (_player.IsPlaying) return;
            var t = Current ?? RadioCatalog.NextIn(TracksOf(Playlist), null);
            if (t != null) Play(t);
        }

        public void Pause() { _pausedForSession = false; _pausedForVideo = false; PauseCore(); }
        public void TogglePlay() { if (IsPlaying || IsLoading) Pause(); else Play(); }

        public void Next()
        {
            var list = TracksOf(Playlist);
            if (list.Count == 0) list = TracksOf(RadioCatalog.Mix);
            if (RadioCatalog.NextIn(list, Current?.Id) is { } t) Play(t);
        }

        public void Play(RadioTrack track)
        {
            EnsureStarted();
            if (_tcWindows > 0) return;
            _pausedForSession = false;
            _pausedForVideo = false;
            var gen = ++_generation;
            StopPlayer();
            Current = track;
            // WPF RadioService.cs:225: the season's track-change cue, raised as the new track is chosen (it plays no
            // sound on either head: the winter sounds keep a radio track change silent).
            global::ConditioningControlPanel.Services.Season.SeasonCues.RaiseTrackChanged();

            if (TryGetLocalPlayablePath(track) is { } local)
            {
                IsLoading = false;
                Open(local);
                Changed?.Invoke();
                PrefetchNext();
                return;
            }
            if (track.Url == null || IsOffline) { IsLoading = false; Changed?.Invoke(); return; }

            IsLoading = true;
            Changed?.Invoke();
            _activeFetch = FetchAndPlayAsync(track, gen);
        }

        private async Task FetchAndPlayAsync(RadioTrack track, int gen)
        {
            var path = await FetchAsync(track).ConfigureAwait(false);
            _postUi(() =>
            {
                if (gen != _generation) return;
                IsLoading = false;
                if (path != null)
                {
                    Open(path);
                    if (_isSessionRunning()) { _retryTcDownload = false; _pausedForSession = true; PauseCore(); }
                }
                Changed?.Invoke();
                PrefetchNext();
            });
        }

        public void Stop() { _generation++; _pausedForSession = false; _pausedForVideo = false; IsLoading = false; StopPlayer(); Changed?.Invoke(); }

        public void Panic()
        {
            try { _player.Mute(); } catch { }
            _postUi(() => { try { Stop(); } catch (Exception ex) { Log.Debug("Radio: panic stop: {E}", ex.Message); } });
        }

        private void OnCoreModChanged(object? _, ModPackage __) => OnModChanged();

        internal void Shutdown()
        {
            _generation++; _pausedForSession = false; IsLoading = false; _stopping = true;
            try { _watch?.Stop(); _seasonTimer?.Stop(); } catch { }
            CoreMods.ModChanged -= OnCoreModChanged;
            global::ConditioningControlPanel.Services.Season.WinterSeason.Changed -= OnSeasonChanged;
            if (_hookedSettings != null) { _hookedSettings.PropertyChanged -= OnSettingsChanged; _hookedSettings = null; }
            try { _player.Dispose(); } catch (Exception ex) { Log.Debug("Radio: shutdown: {E}", ex.Message); }
            _stopping = false;
        }

        // The season flips from the server answer or its own clock, off the UI thread at times: the repaint goes through the UI post.
        private void OnSeasonChanged() => _postUi(() => Changed?.Invoke());

        private void PauseCore()
        {
            if (IsLoading) { _generation++; IsLoading = false; }
            try { if (_player.IsPlaying) _player.Pause(); } catch (Exception ex) { Log.Debug("Radio: pause: {E}", ex.Message); }
            Changed?.Invoke();
        }

        internal void CheckSession()
        {
            bool running = _tcWindows > 0 || _isSessionRunning();
            // Cancel an in-flight download's playback too. PauseCore invalidates its generation.
            if (running && (IsPlaying || (_tcWindows > 0 && IsLoading)))
            {
                _retryTcDownload = IsLoading;
                _pausedForSession = true;
                PauseCore();
            }
            else if (!running && _pausedForSession)
            {
                _pausedForSession = false;
                if (_player.IsPaused)
                {
                    try { _player.Resume(); } catch (Exception ex) { Log.Debug("Radio: resume after session: {E}", ex.Message); }
                    Changed?.Invoke();
                }
                else if (_retryTcDownload && Current != null) Play(Current); // interrupted download
            }
        }

        // ---------------------------------------------------------------- mandatory video (VideoAudioQuiet)

        /// <summary>A mandatory video starts: pause the radio if it plays or loads, or drop it to 20 percent. Any thread
        /// (posted to the UI thread, where every other member runs).</summary>
        public void QuietForVideo(ConditioningControlPanel.Services.Audio.VideoQuietMode mode) => _postUi(() =>
        {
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
        });

        /// <summary>The video ended, was skipped or closed: put back what <see cref="QuietForVideo"/> changed, nothing
        /// more. A radio the player paused, stopped or changed during the video is left as the player left it.</summary>
        public void RestoreAfterVideo(bool resume) => _postUi(() =>
        {
            _videoGain = 1f;
            ApplyGain();
            if (!_pausedForVideo) return;
            _pausedForVideo = false;
            var track = _resumeTrackAfterVideo;
            _resumeTrackAfterVideo = null;
            if (!resume) { Changed?.Invoke(); return; }
            if (_isSessionRunning()) { _pausedForSession = true; return; }   // the session's own pause takes over
            if (_player.IsPaused)
            {
                try { _player.Resume(); } catch (Exception ex) { Log.Debug("Radio: resume after video: {E}", ex.Message); }
                Changed?.Invoke();
            }
            else if (!_player.IsPlaying && track != null && ReferenceEquals(track, Current))
            {
                Play(track);   // it was still fetching when the video paused it
            }
        });

        public void SetVolume(double v01) { if (Settings is not { } s) return; s.RadioVolume = v01; ApplyGain(); }
        public void SaveVolume() => _saveSettings();

        private float CurrentGain()
        {
            if (Settings?.WinterSoundsMuted == true) return 0f;
            var vol = Settings?.RadioVolume ?? 0.55;
            return (float)(vol * vol) * _videoGain; // WPF squared curve for usable lower slider range
        }

        public void ApplyGain() { try { _player.Gain = CurrentGain(); } catch (Exception ex) { Log.Debug("Radio: gain: {E}", ex.Message); } }

        private void Open(string path)
        {
            StopPlayer();
            try { if (!_player.Open(path, CurrentGain())) StopPlayer(); }
            catch (Exception ex) { Log.Warning(ex, "Radio: could not play {Path}", path); StopPlayer(); }
        }

        private void StopPlayer() { _stopping = true; try { _player.Stop(); } catch { } _stopping = false; }

        private string? CachedPath(RadioTrack t) =>
            t.Url != null && RadioCatalog.SafeId(t.Id) ? Path.Combine(CacheDir, t.Id + ".mp3") : null;

        private string? TryGetLocalPlayablePath(RadioTrack t) =>
            t.LocalPath != null
                ? (File.Exists(t.LocalPath) ? t.LocalPath : null)
                : (CachedPath(t) is { } cp && File.Exists(cp) && CacheOk(t, cp) ? cp : null);

        private bool CacheOk(RadioTrack t, string path)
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

        internal sealed class TrackStream(string path) : FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None)
        {
            private void Check(int count)
            {
                if (Position > 30L * 1024 * 1024 - count) throw new IOException("Radio track exceeds download limit.");
            }
            public override void Write(byte[] buffer, int offset, int count) { Check(count); base.Write(buffer, offset, count); }
            public override void Write(ReadOnlySpan<byte> buffer) { Check(buffer.Length); base.Write(buffer); }
            public override void WriteByte(byte value) { Check(1); base.WriteByte(value); }
            public override Task WriteAsync(byte[] buffer, int offset, int count, System.Threading.CancellationToken cancellationToken)
            {
                Check(count);
                return base.WriteAsync(buffer, offset, count, cancellationToken);
            }
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, System.Threading.CancellationToken cancellationToken = default)
            {
                Check(buffer.Length);
                return base.WriteAsync(buffer, cancellationToken);
            }
        }

        private async Task<string?> FetchAsync(RadioTrack t)
        {
            var path = CachedPath(t);
            if (path == null || t.Url == null) return null;
            await _fetchGate.WaitAsync().ConfigureAwait(false);
            var part = path + ".part";
            try
            {
                if (File.Exists(path) && (string.IsNullOrEmpty(t.Sha256) || string.Equals(HashFile(path), t.Sha256, StringComparison.OrdinalIgnoreCase)))
                    return path;
                Directory.CreateDirectory(CacheDir);
                bool ok;
                await using (var dst = new TrackStream(part))
                    ok = await _downloadTo(t.Url, dst).ConfigureAwait(false);
                if (!ok) { TryDelete(part); return null; }
                if (!string.IsNullOrEmpty(t.Sha256) && !string.Equals(HashFile(part), t.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Warning("Radio: {Id} failed its sha256 check, dropped", t.Id);
                    TryDelete(part);
                    return null;
                }
                File.Move(part, path, overwrite: true);
                lock (_verified) _verified[path + "|" + t.Sha256] = true;
                return path;
            }
            catch (Exception ex) { Log.Debug("Radio: fetch {Id}: {E}", t.Id, ex.Message); TryDelete(part); return null; }
            finally { _fetchGate.Release(); }
        }

        private void PrefetchNext()
        {
            if (IsOffline) return;
            var next = RadioCatalog.NextIn(TracksOf(Playlist), Current?.Id);
            if (next?.Url == null || CachedPath(next) is not { } path || File.Exists(path)) return;
            _prefetchTask = FetchAsync(next);
        }

        private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }

        private static void PostToUi(Action action) { if (Dispatcher.UIThread.CheckAccess()) action(); else Dispatcher.UIThread.Post(action); }

        private static HttpClient CreateHttp()
        {
            var h = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(3) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("ConditioningControlPanel-Radio/1.0");
            return h;
        }

        private static async Task<bool> DefaultDownloadToAsync(string url, Stream dst)
        {
            using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;
            await using var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            await src.CopyToAsync(dst).ConfigureAwait(false);
            return true;
        }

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
