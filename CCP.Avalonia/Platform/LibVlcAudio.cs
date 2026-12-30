using ConditioningControlPanel.Services.Audio;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using LibVLCSharp.Shared;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// Distro-check F3: LibVLCSharp P/Invokes "libvlc"/"libvlccore", which .NET probes only as
    /// libvlc.so; Debian/Ubuntu/Fedora runtime packages ship just the soname (libvlc.so.5,
    /// libvlccore.so.9; the bare .so is in -dev). Resolve to the unversioned name, then the soname.
    /// The Linux tarball bundles a pinned libVLC 3.0.24 (packaging/linux/vlc) under &lt;app&gt;/lib, which
    /// wins unless CCP_VLC=system. Loaded in-process only: an LD_LIBRARY_PATH would leak into the browser,
    /// pactl and the RT engine.
    /// </summary>
    internal static class LibVlcNative
    {
        private static readonly Dictionary<string, string[]> Candidates = new()
        {
            ["libvlc"] = new[] { "libvlc.so", "libvlc.so.5" },
            ["libvlccore"] = new[] { "libvlccore.so", "libvlccore.so.9" },
        };
        private static int _installed;
        private static string? _bundle;

        /// <summary>The libvlc file that loaded: an absolute path for the bundle, the soname for the system.</summary>
        internal static string? Loaded { get; set; }

        /// <summary>The bundled runtime's dir (holds libvlc.so.5, libvlccore.so.9 and vlc/plugins),
        /// or null for the distro libvlc: not Linux, no bundle, or CCP_VLC=system.</summary>
        internal static string? BundleDir(string baseDir, string? ccpVlc, bool linux, Func<string, bool> exists)
        {
            var dir = Path.Combine(baseDir, "lib");
            return linux && !string.Equals(ccpVlc?.Trim(), "system", StringComparison.OrdinalIgnoreCase)
                && exists(Path.Combine(dir, "libvlc.so.5")) ? dir : null;
        }

        [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
        private static extern int setenv(string name, string value, int overwrite);

        public static void Install()
        {
            if (Interlocked.Exchange(ref _installed, 1) == 1) return;   // one resolver per assembly
            var ccpVlc = Environment.GetEnvironmentVariable("CCP_VLC");
            _bundle = BundleDir(AppContext.BaseDirectory, ccpVlc, OperatingSystem.IsLinux(), File.Exists);
            if (_bundle != null)
            {
                // Only our plugins: a user's VLC_PLUGIN_PATH could add the distro's (Fedora's pipewire aout, #4441).
                // Environment.SetEnvironmentVariable alone never reaches libvlc's getenv on Unix.
                var plugins = Path.Combine(_bundle, "vlc", "plugins");
                Environment.SetEnvironmentVariable("VLC_PLUGIN_PATH", plugins);
                if (setenv("VLC_PLUGIN_PATH", plugins, 1) != 0) Log.Warning("[Audio] setenv VLC_PLUGIN_PATH failed");
            }
            Log.Information("[Audio] libVLC source: {Source}", _bundle != null ? "bundled " + _bundle
                : string.Equals(ccpVlc?.Trim(), "system", StringComparison.OrdinalIgnoreCase) ? "system (CCP_VLC=system)" : "system (no bundle)");
            System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(typeof(Core).Assembly, (name, _, _) =>
                Resolve(name, f => System.Runtime.InteropServices.NativeLibrary.TryLoad(f, out var h) ? h : IntPtr.Zero, _bundle));
        }

        /// <summary>First candidate <paramref name="tryLoad"/> opens; Zero = let .NET probe as usual.
        /// With a bundle only the bundle's files are tried, so bundled and system libs never mix: a bundle
        /// that does not load throws, since Zero would let .NET load the distro libvlc against the bundle's
        /// VLC_PLUGIN_PATH. CCP_VLC=system is the way to the distro libvlc.</summary>
        internal static IntPtr Resolve(string name, Func<string, IntPtr> tryLoad, string? bundleDir = null)
        {
            if (!Candidates.TryGetValue(name, out var files)) return IntPtr.Zero;
            if (bundleDir != null) files = new[] { Path.Combine(bundleDir, files[1]) };
            foreach (var f in files)
            {
                var h = tryLoad(f);
                if (h == IntPtr.Zero) continue;
                if (name == "libvlc") Loaded = f;
                return h;
            }
            if (bundleDir != null)
                throw new DllNotFoundException($"bundled {name} did not load from {bundleDir} (CCP_VLC=system uses the distro libVLC)");
            return IntPtr.Zero;
        }
    }

    /// <summary>
    /// The Avalonia head's answer to <see cref="CoreAudio"/>: one shared LibVLC, one
    /// MediaPlayer per one-shot, disposed when the clip ends. Ducking lowers OTHER apps'
    /// PulseAudio/PipeWire sink-inputs through <c>pactl</c> on Linux and restores them on
    /// Unduck, with WPF's ref count and generation rules.
    /// </summary>
    internal sealed class LibVlcAudio
    {
        private LibVLC _vlc => AcquireShared();
        private readonly Func<string, string> _pactl = Pactl;
        private readonly TimeProvider _duckClock = TimeProvider.System;

        /// <summary>The seeded instance, so App can restore ducked apps on exit.</summary>
        internal static LibVlcAudio? Instance { get; set; }

        /// <summary>The process's one LibVLC, shared with video (MiniPlayerWindow), as WPF shares
        /// VideoService.SharedLibVLC. Null when libvlc did not load.</summary>
        private static LibVLC? _shared;
        // A retired shared engine owes a replacement until one is built; a failed build stays owed.
        private static bool _rebuildPending;
        private static int _rebuilding;
        internal static bool IsRebuildPending { get { lock (_engineGate) return _shared == null && _rebuildPending; } }
        internal static LibVLC? Shared
        {
            get { LibVLC? s; bool kick; lock (_engineGate) { s = _shared; kick = s == null && _rebuildPending; } if (kick) RebuildInBackground(); return s; }
            set { lock (_engineGate) { _shared = value; _rebuildPending = false; } }
        }
        private static readonly object _engineGate = new(), _rebuildGate = new();
        private static readonly List<LibVLC> _retired = new();
        internal static bool IsRetired(LibVLC? engine) { lock (_engineGate) return engine != null && _retired.Any(item => ReferenceEquals(item, engine)); }
        /// <summary>Test seam: empties the retired list; the returned scope restores it.</summary>
        internal static IDisposable IsolateRetiredForTests()
        {
            LibVLC[] saved;
            lock (_engineGate) { saved = _retired.ToArray(); _retired.Clear(); }
            return new RetiredRestore(saved);
        }
        private sealed class RetiredRestore(LibVLC[] saved) : IDisposable
        { public void Dispose() { lock (_engineGate) { _retired.Clear(); _retired.AddRange(saved); } } }
        // WPF VideoService.cs:1139-1163, 7769-7779: never dispose a retired instance; rebuild off-thread.
        internal static bool Retire(LibVLC? engine)
        {
            if (engine == null) return true;
            lock (_engineGate)
            {
                if (IsRetired(engine)) return true;
                if (_retired.Count >= VideoWedgeLadder.MaxRetiresPerSession)
                {
                    Log.Warning("LibVLC retire cap reached; keeping the current engine");
                    return false;
                }
                _retired.Add(engine);
                if (!ReferenceEquals(_shared, engine)) return true;
                (_shared, _rebuildPending) = (null, true);
            }
            RebuildInBackground();
            return true;
        }
        private static void RebuildInBackground()
        {
            if (Interlocked.Exchange(ref _rebuilding, 1) == 0) _ = Task.Run(() =>
            {
                try { AcquireShared(); } catch (Exception ex) { Log.Warning(ex, "LibVLC shared engine replacement failed"); }
                finally { Volatile.Write(ref _rebuilding, 0); }
            });
        }
        /// <summary>The shared engine; waits for, or retries, the replacement of a retired one.</summary>
        internal static LibVLC AcquireShared()
        {
            lock (_rebuildGate)
            {
                lock (_engineGate) if (_shared != null || !_rebuildPending) return _shared ?? throw new InvalidOperationException("LibVLC is unavailable");
                var fresh = CreateIsolatedVideo();
                if (IsRetired(fresh)) throw new InvalidOperationException("Retired LibVLC returned by factory");
                lock (_engineGate) { if (_shared == null) (_shared, _rebuildPending) = (fresh, false); return _shared; }
            }
        }
        private static string[] _sharedOptions = Array.Empty<string>();
        // WPF VideoService.cs:1139-1163 retires a poisoned engine. Bubble Count instead
        // owns an isolated engine, so a wedged game cannot poison shared audio or video.
        internal static Func<string[], LibVLC> VideoFactory = options => CreateVideoEngine(options, o => new LibVLC(o), (v, name, agent) => v.SetUserAgent(name, agent));
        internal static LibVLC CreateVideoEngine(string[] options, Func<string[], LibVLC> create, Action<LibVLC, string, string> setAgent)
        { var engine = create(options); setAgent(engine, "Conditioning Control Panel", "CCP"); return engine; }
        internal static LibVLC CreateIsolatedVideo() => VideoFactory(_sharedOptions);
        /// <summary>The options the shared engine was opened with, which every isolated video engine reuses.</summary>
        internal static string[] SharedOptions => _sharedOptions;

        /// <summary>The shared engine's options. WPF opens its one video engine with <c>--no-video-title-show</c>
        /// (VideoService.cs:940-945, DualMonitorVideoService.cs:345-346), so no player writes the clip's file name
        /// over the picture; here every player (Spiral, Flash clip, inline loops, Bubble Count, Help, Mini player,
        /// Media history, Blink trainer, clip art) runs on this engine or an isolated one built from these options.</summary>
        internal static string[] EngineOptions(string[] options, bool windows)
        {
            var effective = WithOutput(options, windows).Append("--quiet");
            if (!options.Contains("--no-video-title-show")) effective = effective.Append("--no-video-title-show");
            return effective.ToArray();
        }

        /// <summary>Throws when libvlc is not installed; the caller then leaves CoreAudio unseeded.</summary>
        public LibVlcAudio(params string[] options) : this(CreateNative(options, null)) { }

        /// <summary>The expensive native half of the shared engine: <see cref="InitializeNative"/> and the LibVLC
        /// (which loads every plugin DLL; about 9 s on one player's first start under an antivirus scan, ccp-bugs
        /// #1932). <see cref="Error"/> holds what today's constructor would have thrown.</summary>
        internal sealed record NativeEngine(LibVLC? Engine, string[] Options, System.Runtime.ExceptionServices.ExceptionDispatchInfo? Error, long ElapsedMs);

        /// <summary>Builds the native half; never throws (a failure is carried in <see cref="NativeEngine.Error"/>).</summary>
        internal static NativeEngine CreateNative(string[] options, Func<string[], LibVLC>? create)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                // No global --no-video: video shares this instance. Audio media opt out per item instead.
                var effectiveOptions = EngineOptions(options, OperatingSystem.IsWindows());
                var vlc = create != null ? create(effectiveOptions) : CreateRealNative(effectiveOptions);
                return new NativeEngine(vlc, effectiveOptions, null, clock.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                return new NativeEngine(null, Array.Empty<string>(), System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex), clock.ElapsedMilliseconds);
            }
        }

        private static LibVLC CreateRealNative(string[] effectiveOptions)
        {
            InitializeNative();
            return new LibVLC(effectiveOptions);
        }

        /// <summary>App start-up: the native half on a background task, so the window's thread never waits on the
        /// plugin load. Linux sets VLC_PLUGIN_PATH (a native setenv) and the library resolver here, on the calling
        /// thread, because setenv beside another thread's getenv is unsafe; only the load itself moves.</summary>
        internal static Task<NativeEngine> StartNative(string[] options, Func<string[], LibVLC>? create = null)
        {
            if (create == null && OperatingSystem.IsLinux())
            {
                try { LibVlcNative.Install(); }
                catch (Exception ex) { return Task.FromResult(new NativeEngine(null, Array.Empty<string>(), System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex), 0)); }
            }
            return Task.Run(() => CreateNative(options, create));
        }

        /// <summary>The cheap half, on the UI thread in today's order: publishes the shared engine and its options.
        /// Throws what the native half threw, so the caller's "audio disabled" path is unchanged.</summary>
        internal LibVlcAudio(NativeEngine native)
        {
            native.Error?.Throw();
            var vlc = native.Engine ?? throw new InvalidOperationException("LibVLC is unavailable");
            var effectiveOptions = native.Options;
            if (Shared == null) { _sharedOptions = effectiveOptions; Shared = vlc; }
            if (OperatingSystem.IsLinux()) Log.Information("[Audio] libVLC {Version} loaded from {File}", vlc.Version, LibVlcNative.Loaded ?? "default probing");
            vlc.SetUserAgent("Conditioning Control Panel", "CCP"); // the name pactl shows for our streams
        }

        internal static void InitializeNative()
        {
            // Windows ships libvlc beside the exe; a single-file publish has no
            // assembly location for LibVLCSharp to probe from, so point it there as WPF's VideoService does. Linux: system libvlc.
            // publish\libvlc (CopyLibVLCAfterPublish), else the build output's libvlc\win-x64.
            var bundled = new[] { "", Environment.Is64BitProcess ? "win-x64" : "win-x86" }
                .Select(sub => System.IO.Path.Combine(AppContext.BaseDirectory, "libvlc", sub))
                .FirstOrDefault(d => System.IO.File.Exists(System.IO.Path.Combine(d, "libvlc.dll")));
            if (OperatingSystem.IsWindows() && bundled != null) Core.Initialize(bundled);
            else { if (OperatingSystem.IsLinux()) LibVlcNative.Install(); Core.Initialize(); }
        }

        /// <summary>This instance's LibVLC (the Windows session test plays through the real output).</summary>
        internal LibVLC Vlc => _vlc;

        /// <summary>
        /// Windows: LibVLC's default output (mmdevice) sets Player.Volume and Mute on the PROCESS's one
        /// WASAPI session, which every player shares and Windows remembers (measured with silent WAVs:
        /// players at 100 and 30 shared ONE session, it went to 0.027 and both read 30). Through DirectSound
        /// each player's Volume/Mute is its own buffer's: measured 100 / 30 / 0 / 5 / mute on two players with
        /// the session at 1.000 throughout, each player reading its own value. 0 is DirectSound's floor
        /// (silence) and LibVLC's cubic scale is kept, so the linear gain mapping (<see cref="VlcVolume"/>)
        /// still lands WPF's sample-gain levels. ",any" falls back to the default output if DirectSound
        /// cannot open. A caller's own --aout (tests: dummy) wins. Linux names its outputs: "any" can land on vlc-plugin-pipewire
        /// (3-7.fc44), which dereferences an uninitialized stream when volume is set before the output starts.
        /// </summary>
        internal static string[] WithOutput(string[] options, bool windows) =>
            options.Any(o => o.StartsWith("--aout", StringComparison.Ordinal)) ? options
                : options.Prepend(windows ? "--aout=directsound,any" : "--aout=pulse,alsa,jack,none").ToArray();

        /// <summary>WPF's linear sample gain (0-1) as LibVLC's cubic 0-100 volume: 0.5 lands at about -6 dB.</summary>
        internal static int VlcVolume(float gain) => (int)Math.Round(Math.Cbrt(Math.Clamp(gain, 0f, 1f)) * 100);

        /// <summary><see cref="VlcVolume"/> for a 0-100 level (the video players' master x video product, WPF's linear scale).</summary>
        internal static int VlcVolumeFromPercent(int percent) => VlcVolume(percent / 100f);

        /// <summary>Media.Parse, resumed on the thread pool. LibVLCSharp completes the parse inside libvlc's
        /// ParsedChanged callback, on libvlc's own thread while it still walks the media's listeners. A caller
        /// with no synchronization context then runs its continuation right there, and disposing the media in
        /// it frees the event manager under libvlc (native heap corruption: the 0xC0000005 at ntdll+0x1A12D,
        /// restack fixw4c). Every awaited parse goes through here; never touch the media inside a libvlc event.</summary>
        internal static async Task<MediaParsedStatus> ParseAsync(Media media, MediaParseOptions options, int timeoutMs)
        {
            var status = await media.Parse(options, timeoutMs).ConfigureAwait(false);
            await Task.Yield();   // leave libvlc's callback thread before the caller disposes or drives the media
            return status;
        }

        /// <summary>Ducking only, with pactl stubbed: for the state-machine test.</summary>
        internal LibVlcAudio(Func<string, string> pactl, string? duckJournal = null) { _pactl = pactl; _journal = duckJournal; }

        /// <summary>Ducking only, pactl stubbed and the rescan timer on <paramref name="clock"/> (AudioDuckRescanTests).</summary>
        internal LibVlcAudio(Func<string, string> pactl, TimeProvider clock, string? duckJournal = null)
            : this(pactl, duckJournal) { _duckClock = clock; }

        /// <summary>
        /// App start-up only (never the probes or tests, which must not touch a real profile): restore
        /// what a run that died while ducked left quiet, then journal every duck to <paramref name="path"/>
        /// (WPF AudioService RecoverFromCrash / SaveDuckingState). Linux only: this head ducks nothing on Windows.
        /// </summary>
        internal void StartDuckJournal(string path)
        {
            if (OperatingSystem.IsWindows())
            {
                // Windows: WPF's WASAPI ducker, journalling WPF's ducking_recovery.json beside the pulse
                // journal's path (UserData); it queues behind DuckRecovery's launch restore.
                _win = WindowsDucker.ForApp(Path.GetDirectoryName(path)!);
                CoreAudio.SetDuckBackend(_win.Duck, _win.Unduck, ForceUnduck, () => _win.Generation, _win.AcquireDuck);
                return;
            }
            if (!OperatingSystem.IsLinux()) return;
            _journal = path;
            RecoverDucks();
        }

        /// <summary>The Windows ducker, once App start-up made it (never in probes or tests).</summary>
        private WindowsDucker? _win;

        /// <summary>On the pactl queue, so it lands before any new duck sweep journals.</summary>
        internal void RecoverDucks()
        {
            if (_journal is not { } path) return;
            Enqueue(() =>
            {
                DuckRecovery.RecoverPulse(path, _pactl, Environment.ProcessId);
                var remaining = DuckRecovery.LoadPulse(path);
                if (remaining.Count == 0) return;
                lock (_duckLock)
                {
                    foreach (var (index, stream) in remaining)
                        ParkWithUniqueKeyLocked(index, stream);
                    // Preview bug 6: an app that was not playing at launch gets its volume back when it
                    // starts within the retry window, not only at the next duck.
                    ArmRetryLocked();
                }
            });
        }

        public void Seed()
        {
            Instance = this;
            // WPF LayeredAudioService.LoopingSampleProvider: each layer rewinds its decoded track with no gap (gapless).
            LayeredAudio.Instance = new LayeredAudio((path, volume) => new LayeredAudio.VlcLayerPlayer(AcquireShared, path, initialVolume: volume, gapless: true));
            CoreAudio.PlayOneShotProvider = (path, volume, tag, started, finished) => PlayOneShot(path, volume, tag, started, finished);
            CoreAudio.PlayStoppableProvider = PlayOneShot;
            CoreAudio.PlayStoppableBytesProvider = PlayOneShotBytes;
            CoreAudio.IsOutputSuppressedProvider = () => IsOutputSuppressed;
            // Windows ducking is seeded by StartDuckJournal (App start-up only): a probe or test must never
            // lower the desk's real apps.
            if (!OperatingSystem.IsLinux()) return;
            CoreAudio.SetDuckBackend(Duck, Unduck, ForceUnduck, () => DuckGeneration, AcquireDuck);
        }

        /// <summary>The recent-sounds name WPF writes for a clip this head plays through the one-shot path.
        /// WPF plays the flash voice (FlashService.cs:5087) and keyword-trigger audio (KeywordTriggerService.cs:1952,
        /// its Test button with asked = true, :1905) on players of their own and notes them by name; every
        /// other tag is WPF AudioService.PlayOneShot's "oneshot:" + tag (AudioService.Playback.cs:303).</summary>
        internal static (string Player, bool Asked) RecentSoundName(string tag) => tag switch
        {
            "flash-voice" => ("flash-voice", false),
            "keyword-trigger" => ("keyword-trigger", false),
            "keyword-preview" => ("keyword-trigger", true),
            _ => ("oneshot:" + tag, false),
        };

        /// <summary>Same contract as WPF's AudioService.PlayOneShot: onStarted gets the clip length
        /// once playing (flash may report zero, then its known length); onFinished fires exactly once - off the UI thread when the clip ends or
        /// errors, synchronously on the caller's thread when it is refused (muted, missing file).
        /// Returns the clip's stop (WPF handle.Stop): it ends the clip early, and onFinished still fires once.</summary>
        public Action PlayOneShot(string path, float volume, string tag, Action<TimeSpan>? onStarted, Action? onFinished)
        {
            if ((volume <= 0f && !(volume == 0f && tag == "flash-voice")) || string.IsNullOrWhiteSpace(path) || !File.Exists(path)) { Fire(onFinished); return static () => { }; }
            if (TailOneShots() && TailedClipInput.TryOpen(path) is { } clip)
                return PlayOneShotMedia(() => new Media(_vlc, clip, clip.MediaOptions()), clip, path, volume, tag, onStarted, onFinished, clip.ClipLength);
            return PlayOneShotMedia(() => { var m = new Media(_vlc, path, FromType.FromPath); m.AddOption(NoVideo); return m; }, null, path, volume, tag, onStarted, onFinished);
        }

        /// <summary>Windows (the DirectSound output, whose end-of-file drain does not wait): one-shots go through
        /// <see cref="TailedClipInput"/> so a clip is heard to its end. Linux's pulse output drains for real. Test seam.</summary>
        internal static Func<bool> TailOneShots = OperatingSystem.IsWindows;

        /// <summary>Test seam: runs on every one-shot player before it plays (a test routes it to a silent amem output).</summary>
        internal static Action<MediaPlayer>? ConfigureOneShot;

        /// <summary><see cref="PlayOneShot"/> for a sound held in memory (her pack's files are decrypted into memory and
        /// never written to disk): the same player, limits, safety timer, pause and stop. <paramref name="name"/> is what
        /// the recent-sounds log shows.</summary>
        public Action PlayOneShotBytes(byte[] data, string name, float volume, string tag, Action<TimeSpan>? onStarted, Action? onFinished)
        {
            if (volume <= 0f || data == null || data.Length == 0) { Fire(onFinished); return static () => { }; }
            if (TailOneShots() && TailedClipInput.TryOpen(data, name) is { } clip)
                return PlayOneShotMedia(() => new Media(_vlc, clip, clip.MediaOptions()), clip, "memory:" + name, volume, tag, onStarted, onFinished, clip.ClipLength);
            var input = new StreamMediaInput(new MemoryStream(data, writable: false));
            return PlayOneShotMedia(() => new Media(_vlc, input, NoVideo), input, "memory:" + name, volume, tag, onStarted, onFinished);
        }

        // The one-shot player behind both: makeMedia builds the clip's media, owned (its input) is disposed with it.
        // clipLength: the length when the input knows it and LibVLC cannot (raw samples report none).
        private Action PlayOneShotMedia(Func<Media> makeMedia, IDisposable? owned, string path, float volume, string tag, Action<TimeSpan>? onStarted, Action? onFinished,
            TimeSpan clipLength = default)
        {
            if (IsOutputSuppressed) { owned?.Dispose(); Fire(onFinished); return static () => { }; }
            // WPF AudioService.Playback.cs:215-220: more than ten open clips is a dead endpoint, not a mix.
            if (Interlocked.Increment(ref _oneShotsInFlight) > MaxConcurrentOneShots)
            {
                Interlocked.Decrement(ref _oneShotsInFlight);
                owned?.Dispose();
                NoteOutputFailure(tag);
                Fire(onFinished);
                return static () => { };
            }

            Media media;
            MediaPlayer player;
            try { media = makeMedia(); }
            catch { Interlocked.Decrement(ref _oneShotsInFlight); owned?.Dispose(); throw; }
            try { player = new MediaPlayer(media); }
            catch { Interlocked.Decrement(ref _oneShotsInFlight); media.Dispose(); owned?.Dispose(); throw; }
            ConfigureOneShot?.Invoke(player);
            // WPF's zero voice level keeps the clip's clock but cannot leak its samples.
            if (volume == 0f && !player.SetAudioOutput("dummy"))
            { Interlocked.Decrement(ref _oneShotsInFlight); player.Dispose(); media.Dispose(); owned?.Dispose(); Fire(onFinished); return static () => { }; }
            // WPF's volume is linear sample gain; LibVLC's is cubic, so 0.5 must land at ~-6 dB, not -18.
            var vol = VlcVolume(volume);
            var done = 0;
            int wantPaused = 0;
            var safetyMs = SafetyFloorMs;
            ITimer? safety = null;
            bool Finish()
            {
                if (Interlocked.Exchange(ref done, 1) != 0) return false;
                safety?.Dispose();
                Interlocked.Decrement(ref _oneShotsInFlight);
                // Never dispose a player from inside its own libvlc event: that deadlocks.
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { lock (player) player.Dispose(); media.Dispose(); owned?.Dispose(); } catch (Exception ex) { Log.Debug(ex, "[Audio] {Tag} dispose", tag); }
                    Fire(onFinished);
                });
                return true;
            }
            // WPF AudioService.Playback.cs:268-285: a clip that never reports its end still frees its slot.
            // A paused clip (world freeze) gets another window instead.
            safety = _duckClock.CreateTimer(_ =>
            {
                if (Volatile.Read(ref wantPaused) != 0) { try { safety?.Change(TimeSpan.FromMilliseconds(Volatile.Read(ref safetyMs)), Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { } return; }
                if (Finish()) NoteOutputFailure(tag);
            }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            long knownLength = (long)clipLength.TotalMilliseconds;
            int playing = 0;
            if (tag == "flash-voice" && onStarted != null)
                player.LengthChanged += (_, e) =>
                {
                    if (e.Length > 0) Interlocked.Exchange(ref knownLength, e.Length);
                    if (e.Length > 0 && Volatile.Read(ref playing) != 0) Fire(() => onStarted(TimeSpan.FromMilliseconds(e.Length)));
                };
            player.Playing += (_, _) =>
            {
                if (Volatile.Read(ref done) != 0) return;   // the safety timer already counted this clip as failed
                Volatile.Write(ref playing, 1);
                NoteOutputSuccess();
                // WPF clamps length + 5 s to 10 s - 20 min; an unknown length gets the ceiling, never a cut.
                var len = player.Length;
                if (len <= 0) len = Interlocked.Read(ref knownLength);
                var ms = len > 0 ? (int)Math.Clamp(len + 5_000, SafetyFloorMs, SafetyCeilingMs) : SafetyCeilingMs;
                Volatile.Write(ref safetyMs, ms);
                try { safety?.Change(TimeSpan.FromMilliseconds(ms), Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
                // The bug report's last section (#4076): every sound, engine on or off, under WPF's player name.
                var (noteAs, asked) = RecentSoundName(tag);
                ConditioningControlPanel.Services.Audio.RecentSounds.Shared.Note(noteAs, path, CoreEngine.IsRunning || ConditioningControlPanel.CoreSession.IsSessionRunning, asked, DateTime.Now);
                // Setting volume before Play, or inside this libvlc event, is lost: the pulse
                // output only takes it once it exists, from a thread that is not libvlc's own.
                ThreadPool.QueueUserWorkItem(_ => { lock (player) if (done == 0) { if (volume != 0f) ApplyPreferredDevice(player); player.Volume = vol; } });
                if (onStarted is null) return;
                try { onStarted(TimeSpan.FromMilliseconds(Math.Max(0, Math.Max(player.Length, Interlocked.Read(ref knownLength))))); }
                catch (Exception ex) { Log.Debug(ex, "[Audio] {Tag}: onStarted threw", tag); }
            };
            player.EndReached += (_, _) => Finish();
            // Counted once: a clip the safety timer already released and counted must not count again.
            player.EncounteredError += (_, _) => { if (Finish()) NoteOutputFailure(tag); };
            player.Stopped += (_, _) => Finish();
            // Pause/resume work items can run out of order, so each applies the latest request, not its own.
            void ApplyPause() => ThreadPool.QueueUserWorkItem(_ =>
            {
                try { lock (player) if (done == 0) player.SetPause(Volatile.Read(ref wantPaused) != 0); }
                catch (Exception ex) { Log.Debug(ex, "[Audio] {Tag} pause", tag); }
            });
            // A rapid resume can precede completion of LibVLC's asynchronous pause (as Voice below).
            player.Paused += (_, _) => { if (Volatile.Read(ref wantPaused) == 0) ApplyPause(); };
            // Armed before Play: a clip that never starts is released after the floor.
            safety.Change(TimeSpan.FromMilliseconds(SafetyFloorMs), Timeout.InfiniteTimeSpan);
            if (!player.Play() && Finish()) NoteOutputFailure(tag);
            // Off the caller's thread: libvlc's Stop must never run inside one of its own events.
            Action stop = () => ThreadPool.QueueUserWorkItem(_ => { lock (player) if (done == 0) player.Stop(); });
            Pausers.AddOrUpdate(stop, paused => { Volatile.Write(ref wantPaused, paused ? 1 : 0); ApplyPause(); });
            return stop;
        }

        // WPF AudioService.Playback.cs:103-106,142-159,357-394: five failed one-shots in a row
        // silence new ones for 30 s, so a dead endpoint goes quiet instead of spinning.
        private const int OutputFailuresToTrip = 5;
        private static readonly TimeSpan OutputCooldown = TimeSpan.FromSeconds(30);
        private int _outputFailStreak;
        private long _outputSuppressedUntil;   // _duckClock UTC ticks; 0 = healthy
        private const int MaxConcurrentOneShots = 10, SafetyFloorMs = 10_000, SafetyCeilingMs = 20 * 60_000;
        private int _oneShotsInFlight;
        internal int OneShotsInFlight => Volatile.Read(ref _oneShotsInFlight);

        internal bool IsOutputSuppressed
        {
            get
            {
                var until = Interlocked.Read(ref _outputSuppressedUntil);
                if (until == 0) return false;
                if (_duckClock.GetUtcNow().UtcTicks < until) return true;
                if (Interlocked.CompareExchange(ref _outputSuppressedUntil, 0, until) == until)
                {
                    Interlocked.Exchange(ref _outputFailStreak, 0);
                    Log.Information("[Audio] output cooldown expired, retrying playback");
                }
                return false;
            }
        }

        internal void NoteOutputSuccess()
        {
            Interlocked.Exchange(ref _outputFailStreak, 0);
            Interlocked.Exchange(ref _outputSuppressedUntil, 0);
        }

        internal void NoteOutputFailure(string tag)
        {
            var streak = Interlocked.Increment(ref _outputFailStreak);
            if (streak < OutputFailuresToTrip) return;
            var now = _duckClock.GetUtcNow().UtcTicks;
            var previous = Interlocked.Exchange(ref _outputSuppressedUntil, now + OutputCooldown.Ticks);
            if (previous == 0 || previous < now)
                Log.Warning("[Audio] output failed {Streak}x in a row (last: {Tag}); suppressing playback for {Seconds}s", streak, tag, (int)OutputCooldown.TotalSeconds);
        }

        // WPF AudioService.Playback.cs:466-546: endpoint churn re-arms a tripped breaker at once
        // instead of after the cooldown. LibVLC resolves devices per player, so there is no device cache to drop.
        private long _lastEndpointLog;
        private readonly object _watchGate = new();
        private bool _watchStopped;
        private Process? _watchProcess;
        private IDisposable? _winWatch;

        internal void OnEndpointChanged(string reason)
        {
            Interlocked.Exchange(ref _outputFailStreak, 0);
            Interlocked.Exchange(ref _outputSuppressedUntil, 0);
            // Endpoint events come in bursts: at most one log line every 2 s.
            var now = _duckClock.GetUtcNow().UtcTicks;
            var last = Interlocked.Read(ref _lastEndpointLog);
            if (now - last > TimeSpan.TicksPerSecond * 2 && Interlocked.CompareExchange(ref _lastEndpointLog, now, last) == last)
                Log.Information("[Audio] audio endpoint change ({Reason}), playback re-enabled", reason);
        }

        /// <summary>A <c>pactl subscribe</c> line WPF's IMMNotificationClient would also report:
        /// a sink added or removed, or a server change (the default sink moved).</summary>
        internal static bool IsEndpointEvent(string line) =>
            line.Contains("'new' on sink #", StringComparison.Ordinal) || line.Contains("'remove' on sink #", StringComparison.Ordinal)
            || line.Contains("'change' on server", StringComparison.Ordinal);

        /// <summary>pactl translates its event lines; <see cref="IsEndpointEvent"/> matches the untranslated text.</summary>
        internal static ProcessStartInfo PulseSubscribeStartInfo() =>
            new("pactl", "subscribe") { RedirectStandardOutput = true, UseShellExecute = false, Environment = { ["LC_ALL"] = "C" } };

        /// <summary>App start-up only, beside <see cref="StartDuckJournal"/>; <see cref="Shutdown"/> stops it.</summary>
        internal void StartEndpointWatcher()
        {
            if (OperatingSystem.IsWindows()) { StartWindowsWatch(RegisterWindowsWatch); return; }
            if (OperatingSystem.IsLinux() && PactlInstalled)
                new Thread(WatchPulse) { IsBackground = true, Name = "AudioEndpointWatcher" }.Start();
        }

        /// <summary>WPF registers on its playback worker thread (AudioService.Playback.cs:449-454), never on the
        /// startup path: a hung Windows audio service must not stall launch. A watch that lands after
        /// <see cref="Shutdown"/> is released at once.</summary>
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        private IDisposable? RegisterWindowsWatch() => WindowsAudioDevices.WatchEndpoints(OnEndpointChanged);

        internal Task StartWindowsWatch(Func<IDisposable?> register) => Task.Run(() =>
        {
            var watch = register();
            lock (_watchGate) { if (!_watchStopped) { _winWatch = watch; return; } }
            watch?.Dispose();
        });

        private void WatchPulse()
        {
            while (true)
            {
                var started = Stopwatch.StartNew();
                try
                {
                    using var p = Process.Start(PulseSubscribeStartInfo())!;
                    lock (_watchGate) { if (_watchStopped) { p.Kill(); return; } _watchProcess = p; }
                    while (p.StandardOutput.ReadLine() is { } line)
                        if (IsEndpointEvent(line)) OnEndpointChanged(line.Trim());
                }
                catch (Exception ex) { Log.Debug("[Audio] pactl subscribe: {Error}", ex.Message); }
                lock (_watchGate) { _watchProcess = null; if (_watchStopped) return; }
                // A subscription that ran and then dropped is a sound server restart; one that fails at
                // once is no server, and must not keep re-arming the breaker.
                if (started.Elapsed > TimeSpan.FromSeconds(5)) { OnEndpointChanged("sound server restarted"); Thread.Sleep(5_000); }
                else Thread.Sleep(60_000);   // no sound server: retry slowly instead of a pactl process every 5 s
            }
        }

        private void StopEndpointWatcher()
        {
            IDisposable? winWatch;
            lock (_watchGate)
            {
                _watchStopped = true;
                try { _watchProcess?.Kill(); } catch (Exception ex) { Log.Debug("[Audio] pactl subscribe stop: {Error}", ex.Message); }
                winWatch = _winWatch;
                _winWatch = null;
            }
            try { winWatch?.Dispose(); } catch (Exception ex) { Log.Debug("[Audio] endpoint watcher stop: {Error}", ex.Message); }
        }

        /// <summary>WPF AudioPlaybackHandle.Pause/Resume for a one-shot, keyed by the stop it handed back.</summary>
        internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Action, Action<bool>> Pausers = new();

        /// <summary>Pauses or resumes the clip behind <paramref name="stop"/>; a no-op for any other stop.</summary>
        internal static void SetPaused(Action stop, bool paused)
        {
            if (Pausers.TryGetValue(stop, out var pause)) pause(paused);
        }

        /// <summary>A clip the caller can re-volume and stop (mind wipe). A loop is WPF's overlap
        /// (MindWipeService.cs:55): the next copy starts 120 ms before the current one ends, because
        /// LibVLC's own <c>:input-repeat</c> reopens the input and left a measured 64 ms of silence
        /// at every restart.</summary>
        internal MindWipePlayer.IVoice? PlayVoice(string path, double volume, bool loop, Action onEnded) =>
            PlayVoice(path, volume, loop, onEnded, mindWipe: false);

        internal MindWipePlayer.IVoice? PlayMindWipeVoice(string path, double volume, bool loop, Action onEnded) =>
            PlayVoice(path, volume, loop, onEnded, mindWipe: true);

        private MindWipePlayer.IVoice? PlayVoice(string path, double volume, bool loop, Action onEnded, bool mindWipe)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            if (loop)
            {
                var l = new OverlapLoop(ended => NewVoice(path, ended, loop: true, mindWipe: mindWipe), onEnded) { Volume = volume };
                return l.Start() ? l : null;
            }
            var voice = NewVoice(path, onEnded);
            voice.Volume = volume;
            return voice.Play() ? voice : null;
        }

        // WPF QuizWindow.xaml.cs:1191-1227, using its sequential decoded loop (:41-54).
        internal static Action<MediaPlayer>? ConfigureQuizDrone;
        internal MindWipePlayer.IVoice? PlayQuizDrone(string path, double volume, Action onEnded)
        {
            var input = new QuizDroneInput(path);
            Media? media = null;
            var owned = false;
            try
            {
                media = new Media(_vlc, input, NoVideo, ":demux=rawaud", ":rawaud-fourcc=f32l",
                    $":rawaud-samplerate={input.SampleRate}", $":rawaud-channels={input.Channels}");
                var player = new MediaPlayer(media);
                var voice = new Voice(player, media, () => { input.Dispose(); onEnded(); });
                owned = true;
                try { ConfigureQuizDrone?.Invoke(player); voice.Volume = volume; return voice.Play() ? voice : null; }
                catch { voice.Dispose(); throw; }
            }
            catch { if (!owned) { media?.Dispose(); input.Dispose(); } throw; }
        }

        // Preparation never starts playback. Brain Drain arbitrates Play with Stop under its gate,
        // as WPF Services/LockCard/BrainDrainService.cs:377-388 does after decoder creation.
        internal interface IPausableVoice : MindWipePlayer.IVoice { void SetPaused(bool paused); }
        internal interface IPreparedVoice : MindWipePlayer.IVoice
        {
            bool Play();
            /// <summary>Raised once with the clip length in ms (0 when unknown) when it starts playing.</summary>
            Action<long>? Started { set { } }
        }
        internal IPreparedVoice? PrepareVoice(string path, Action onEnded) =>
            string.IsNullOrWhiteSpace(path) || !File.Exists(path) ? null : NewVoice(path, onEnded);
        // WPF AudioService.PlaySound: unlike a one-shot cue, a muted sound remains live for unmute.
        internal MindWipePlayer.IVoice? PlaySound(string path, float volume,
            Action<TimeSpan> started, Action finished)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            var voice = NewVoice(path, finished);
            voice.UsePreferredDevice = true;
            voice.Started = ms => started(TimeSpan.FromMilliseconds(ms));
            voice.Volume = volume;
            return voice.Play() ? voice : null;
        }

        internal static Action<MediaPlayer>? ConfigureLoopVoice;
        /// <summary>Test seam: runs on every non-looping voice before it plays.</summary>
        internal static Action<MediaPlayer>? ConfigureVoice;
        internal static Action? BeforeLoopPlay;

        // The Windows DirectSound flush can lose ~1.1 s of a file, well beyond the 120 ms Mind Wipe overlap.
        // Leave the other loops on their existing decoder. TryOpen also limits the header scan to 8 MB.
        internal static TailedClipInput? OpenWindowsVoiceClip(string path, bool loop, bool mindWipe)
        {
            if (loop && !mindWipe) return null;
            var clip = TailedClipInput.TryOpen(path);
            if (!loop || clip == null) return clip;
            // Keep at most two copies in the overlap. For very short custom clips a third copy would
            // start before even the first copy's padding finishes, so keep the original file decoder.
            if (clip.ClipLength.TotalMilliseconds >= TailedClipInput.TailMs + 2 * OverlapLoop.OverlapMs) return clip;
            clip.Dispose();
            return null;
        }

        // Raw audio can report zero or a length including the silent tail. Only the clip sets the next seam.
        internal static long VoiceLengthMs(TimeSpan clipLength, long playerLength) =>
            clipLength > TimeSpan.Zero ? (long)clipLength.TotalMilliseconds : Math.Max(0, playerLength);

        private Voice NewVoice(string path, Action onEnded, bool loop = false, bool mindWipe = false)
        {
            var clip = TailOneShots() ? OpenWindowsVoiceClip(path, loop, mindWipe) : null;
            Media? media = null;
            MediaPlayer? player = null;
            try
            {
                if (clip != null) media = new Media(_vlc, clip, clip.MediaOptions());
                else { media = new Media(_vlc, path, FromType.FromPath); media.AddOption(NoVideo); }
                player = new MediaPlayer(media);
                if (loop) ConfigureLoopVoice?.Invoke(player); else ConfigureVoice?.Invoke(player);
                return new Voice(player, media, onEnded, clip, clip?.ClipLength ?? default);
            }
            catch
            {
                player?.Dispose();
                media?.Dispose();
                clip?.Dispose();
                throw;
            }
        }

        internal static Action<MediaPlayer> RouteVoice = ApplyPreferredDevice;

        // owned: the clip's input, disposed after its player. clipLength: its length when LibVLC cannot tell (raw samples).
        private sealed class Voice(MediaPlayer player, Media media, Action onEnded, IDisposable? owned = null, TimeSpan clipLength = default) : IPreparedVoice, ILoopCopy
        {
            Action<long>? ILoopCopy.Started { set => Started = value; }
            Action<long>? IPreparedVoice.Started { set => Started = value; }
            bool ILoopCopy.Failed => Failed;
            void ILoopCopy.SetPaused(bool paused) => SetPaused(paused);
            private int _vol, _done;
            private bool _pauseRequested;
            /// <summary>Raised once with the clip length in ms (0 when unknown) when it starts playing.</summary>
            internal Action<long>? Started;
            internal volatile bool Failed;
            internal bool UsePreferredDevice;
            public double Volume
            {
                // Cubic like PlayOneShot; applied off libvlc's thread once the output exists.
                set { _vol = (int)Math.Round(Math.Cbrt(Math.Clamp(value, 0, 1)) * 100); Apply(); }
            }
            private void Apply() => ThreadPool.QueueUserWorkItem(_ => { lock (player) if (_done == 0 && player.IsPlaying) { RouteVoice(player); player.Volume = _vol; } });
            public bool Play()
            {
                var started = 0;
                player.Playing += (_, _) =>
                {
                    Apply();
                    bool first = Interlocked.Exchange(ref started, 1) == 0;
                    // Never call back into libvlc from its Playing event thread.
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        long length = 0;
                        try
                        {
                            lock (player)
                            {
                                if (_done != 0) return;
                                if (first) length = VoiceLengthMs(clipLength, player.Length);
                                if (_pauseRequested && player.IsPlaying) player.SetPause(true);
                            }
                            if (first) Fire(() => Started?.Invoke(length));
                        }
                        catch (Exception ex) { Log.Debug(ex, "[Audio] voice started"); }
                    });
                };
                player.Paused += (_, _) => ThreadPool.QueueUserWorkItem(_ =>
                {
                    // A rapid resume can precede completion of LibVLC's asynchronous pause.
                    try { lock (player) if (_done == 0 && !_pauseRequested && player.State == VLCState.Paused) player.SetPause(false); }
                    catch (Exception ex) { Log.Debug(ex, "[Audio] pending resume"); }
                });
                player.EndReached += (_, _) => Dispose();
                player.EncounteredError += (_, _) => { Failed = true; Dispose(); };
                if (player.Play()) return true;
                Failed = true;
                Dispose();
                return false;
            }
            internal void SetPaused(bool paused)
            {
                try
                {
                    lock (player)
                    {
                        if (_done != 0) return;
                        _pauseRequested = paused;
                        // SetPause can be ignored while opening. Playing applies the pending request.
                        if (player.IsPlaying || player.State == VLCState.Paused) player.SetPause(paused);
                    }
                }
                catch (Exception ex) { Log.Debug(ex, "[Audio] voice pause"); }
            }
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _done, 1) != 0) return;
                // Never dispose a player from inside its own libvlc event: that deadlocks.
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { lock (player) { player.Stop(); player.Dispose(); } media.Dispose(); owned?.Dispose(); }
                    catch (Exception ex) { Log.Debug(ex, "[Audio] mindwipe dispose"); }
                    Fire(onEnded);
                });
            }
        }

        /// <summary>Media option for audio players: skip any video track (an mp3's cover art would open a window).</summary>
        internal const string NoVideo = ":no-video";

        private static void Fire(Action? a) { try { a?.Invoke(); } catch { } }

        // ---- ducking (Linux, pactl) ----

        internal interface IDuckWatcher : IDisposable
        {
            bool IsAlive { get; }
            void StopCleanly();
        }

        internal const int WatchdogMs = 300_000;
        private readonly object _duckLock = new();
        private readonly DuckLeaseTable _duckLeases = new();
        private readonly Dictionary<int, DuckRecovery.PulseStream> _originalVolumes = new(); // sink-input index -> owner + raw channel volumes
        private readonly Dictionary<int, DuckRecovery.PulseStream> _parked = new(); // restores that could not land (stream gone)
        private string? _journal; // ducking crash journal; null = none (tests, probes)
        private Task _duckWork = Task.CompletedTask; // chained so a duck and its unduck run in order
        private bool _pactlWarned;
        private Timer? _duckWatchdog; // WPF's safety net for a leaked duck ref: force-unduck after 5 min
        private ITimer? _duckRescan;
        private IDuckWatcher? _duckWatcher;
        private double _duckKeep = 1.0;
        private long _duckEpoch; // a disposed timer's queued callback cannot enter the next duck window
        private long _appliedEpoch;
        private double _appliedKeep = 1.0;

        /// <summary>Test seam: overrides child watcher creation when non-null.</summary>
        internal Func<string, int, IDuckWatcher?>? WatcherFactory { get; set; }

        internal long DuckGeneration { get { lock (_duckLock) return _duckLeases.Generation; } }
        internal int EffectiveDuckStrength { get { lock (_duckLock) return _duckLeases.EffectiveStrength; } }

        public IDisposable AcquireDuck(int strength, Func<bool>? isAlive = null)
        {
            if (CoreSettings.Current?.MasterVolume == 0) return NoopLease.Instance; // as WPF: nothing of ours will play
            var caller = CoreAudio.CurrentDuckCaller;
            DuckLeaseChange change;
            lock (_duckLock)
            {
                change = _duckLeases.Acquire(strength, caller, _duckClock.GetUtcNow(), isAlive, isLegacy: false);
                ApplyDuckChangeLocked(change);
            }
            if (change.StartedDucking) NoteDuckRecentSound(caller);
            return change.LeaseId > 0 ? new LeaseHandle(this, change.LeaseId) : NoopLease.Instance;
        }

        public void Duck(int strength)
        {
            if (CoreSettings.Current?.MasterVolume == 0) return; // as WPF: nothing of ours will play
            var caller = CoreAudio.CurrentDuckCaller;
            DuckLeaseChange change;
            lock (_duckLock)
            {
                change = _duckLeases.Acquire(strength, caller, _duckClock.GetUtcNow(), isAlive: null, isLegacy: true);
                ApplyDuckChangeLocked(change);
            }
            if (change.StartedDucking) NoteDuckRecentSound(caller);
        }

        public void Unduck(long generation)
        {
            lock (_duckLock)
            {
                var change = _duckLeases.ReleaseLegacy(generation);
                ApplyDuckChangeLocked(change);
            }
        }

        private void ReleaseLease(long leaseId)
        {
            lock (_duckLock)
            {
                var change = _duckLeases.Release(leaseId);
                ApplyDuckChangeLocked(change);
            }
        }

        private void ApplyDuckChangeLocked(DuckLeaseChange change)
        {
            if (!change.StrengthChanged) return;

            if (change.StartedDucking)
            {
                var epoch = ++_duckEpoch;
                var keep = 1.0 - change.EffectiveStrength / 100.0;
                _duckKeep = keep;
                _duckWatchdog?.Dispose();
                _duckWatchdog = new Timer(_ => WatchdogTick(epoch), null, WatchdogMs, WatchdogMs);
                var interval = TimeSpan.FromMilliseconds(CoreAudio.DuckRescanIntervalMs);
                _duckRescan?.Dispose();
                _duckRescan = _duckClock.CreateTimer(_ => RescanForNewSessions(epoch), null, interval, interval);
                EnsureDuckWatcherLocked();
                // As WPF: our own layers are in-process, so the sweep skips them - duck them directly.
                try { LayeredAudio.Instance?.ApplyDuck((float)(1.0 - keep)); } catch { }
                Enqueue(() => DuckSweep(epoch, rescan: false, reapplyExisting: false));
                return;
            }

            if (change.StoppedDucking)
            {
                _duckKeep = 1.0;
                _duckWatchdog?.Dispose();
                _duckWatchdog = null;
                _duckRescan?.Dispose();
                _duckRescan = null;
                try { LayeredAudio.Instance?.ReleaseDuck(); } catch { }
                Enqueue(Restore);
                return;
            }

            // Effective strength changed while staying ducked (stepped up or stepped back down).
            var activeEpoch = _duckEpoch;
            var updatedKeep = 1.0 - change.EffectiveStrength / 100.0;
            _duckKeep = updatedKeep;
            try { LayeredAudio.Instance?.ApplyDuck((float)(1.0 - updatedKeep)); } catch { }
            if (change.EffectiveStrength > change.PreviousStrength)
                Enqueue(() => DuckSweep(activeEpoch, rescan: false, reapplyExisting: true));
            else
                Enqueue(() => ReapplyDuckVolumes(activeEpoch));
        }

        private static void NoteDuckRecentSound(string caller)
        {
            // WPF AudioService.cs:976,1013: record every duck that really lowers other apps with its caller.
            try { RecentSounds.Shared.Note("duck", caller, CoreEngine.IsRunning || CoreSession.IsSessionRunning, false, DateTime.Now); }
            catch (Exception ex) { Log.Debug("[Audio] recent-sounds duck note failed: {E}", ex.Message); }
        }

        private sealed class NoopLease : IDisposable
        {
            public static readonly NoopLease Instance = new();
            public void Dispose() { }
        }

        private sealed class LeaseHandle(LibVlcAudio owner, long leaseId) : IDisposable
        {
            private int _released;
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _released, 1) != 0) return;
                owner.ReleaseLease(leaseId);
            }
        }

        internal Func<bool> DuckOwnerAlive { get; set; } = () => Views.Overlays.MandatoryVideoOverlay.Instance.HoldsAudioDuck;

        private bool OwnerAlive()
        {
            try { return DuckOwnerAlive(); }
            catch (Exception ex) { Log.Debug("[Ducking] Owner check failed: {E}", ex.Message); return false; }
        }

        internal void WatchdogTick()
        {
            long epoch;
            lock (_duckLock) epoch = _duckEpoch;
            WatchdogTick(epoch);
        }

        private void WatchdogTick(long epoch)
        {
            lock (_duckLock)
            {
                if (epoch != _duckEpoch) return;
                var result = _duckLeases.PruneWatchdog(_duckClock.GetUtcNow(), TimeSpan.FromMilliseconds(WatchdogMs), OwnerAlive);
                if (result.Step == DuckWatchdogStep.Retire)
                {
                    _duckWatchdog?.Dispose();
                    _duckWatchdog = null;
                    return;
                }
                if (result.Step == DuckWatchdogStep.ForceRestore)
                {
                    Log.Warning("[Ducking] Watchdog fired after {Ms}ms: force-unducking {Count} leaked lease(s)", WatchdogMs, result.PrunedCount);
                    ApplyDuckChangeLocked(result.Change);
                    return;
                }
                if (result.PrunedCount > 0)
                {
                    Log.Warning("[Ducking] Watchdog pruned {Count} leaked lease(s); effective strength {Prev}% -> {Now}%",
                        result.PrunedCount, result.Change.PreviousStrength, result.Change.EffectiveStrength);
                    ApplyDuckChangeLocked(result.Change);
                }
            }
        }

        /// <summary>As WPF: advancing the generation turns every pending Unduck into a stale no-op.</summary>
        internal void ForceUnduck()
        {
            if (_win != null) { _win.ForceUnduck(); return; }
            lock (_duckLock)
            {
                var change = _duckLeases.ForceReleaseAll();
                ApplyDuckChangeLocked(change);
            }
        }

        /// <summary>
        /// App exit: immediately unduck and restore other apps' audio volumes (without tearing down
        /// LibVLC or endpoint watchers) before wallpaper, video, playlist, or radio disposal can stall.
        /// </summary>
        internal void RestoreDucksOnExit()
        {
            if (_win != null) { _win.Shutdown(); return; }
            lock (_duckLock) { if (_duckLeases.IsDucked) ForceUnduck(); }
            Drain(2000);
        }

        /// <summary>App exit: never leave other apps ducked behind us.</summary>
        internal void Shutdown()
        {
            StopEndpointWatcher();
            RestoreDucksOnExit();
            IDuckWatcher? watcher;
            lock (_duckLock)
            {
                _retry?.Dispose();
                _retry = null;
                watcher = _duckWatcher;
                _duckWatcher = null;
            }
            StopDuckWatcherCleanly(watcher);
        }

        /// <summary>
        /// Bounded emergency audio restore for the exit backstop: waits briefly for any in-flight
        /// duck queue work, then directly restores any remaining owed streams via <see cref="DuckRecovery.RestorePulse"/>
        /// within <paramref name="budgetMs"/> so a wedged queue or slow teardown cannot leave apps ducked.
        /// </summary>
        internal void RestoreDucksForBackstop(int budgetMs = 1500)
        {
            if (budgetMs <= 0) return;
            if (_win != null)
            {
                try { Task.Run(() => _win.Shutdown()).Wait(budgetMs); } catch { }
                return;
            }
            StopEndpointWatcher();
            var clock = Stopwatch.StartNew();
            Task pending;
            lock (_duckLock)
            {
                if (_duckLeases.IsDucked) ForceUnduck();
                pending = _duckWork;
                _retry?.Dispose();
                _retry = null;
            }
            var waitMs = Math.Min(budgetMs / 3, 500);
            if (waitMs > 0)
            {
                try { pending.Wait(waitMs); } catch { }
            }
            Dictionary<int, DuckRecovery.PulseStream> owed;
            lock (_duckLock)
            {
                owed = DuckRecoveryRule.ToPersistUnique(_originalVolumes, _parked);
                if (owed.Count == 0 && _journal is { } jPath) owed = DuckRecovery.LoadPulse(jPath);
            }
            if (owed.Count > 0 && budgetMs - (int)clock.ElapsedMilliseconds > 50)
            {
                Func<string, string> pactl = ReferenceEquals(_pactl, (Func<string, string>)Pactl)
                    ? args =>
                    {
                        var left = budgetMs - (int)clock.ElapsedMilliseconds;
                        if (left <= 20) throw new TimeoutException("exit backstop audio restore budget exhausted");
                        return PactlBounded(args, left);
                    }
                    : _pactl;
                try
                {
                    var task = Task.Run(() => DuckRecovery.RestorePulse(owed, pactl, Environment.ProcessId));
                    if (task.Wait(Math.Max(1, budgetMs - (int)clock.ElapsedMilliseconds)))
                    {
                        var landed = task.Result;
                        lock (_duckLock)
                        {
                            foreach (var k in landed)
                            {
                                _originalVolumes.Remove(k);
                                _parked.Remove(k);
                            }
                        }
                        if (_journal is { } path)
                        {
                            var remaining = new Dictionary<int, DuckRecovery.PulseStream>();
                            foreach (var (k, v) in owed)
                                if (!landed.Contains(k)) remaining[k] = v;
                            DuckRecovery.SavePulse(path, remaining);
                        }
                    }
                }
                catch { }
            }
            IDuckWatcher? watcher;
            lock (_duckLock)
            {
                watcher = _duckWatcher;
                _duckWatcher = null;
            }
            StopDuckWatcherCleanly(watcher);
        }

        private void ParkWithUniqueKeyLocked(int preferredKey, DuckRecovery.PulseStream stream)
        {
            if (!_parked.ContainsKey(preferredKey) && !_originalVolumes.ContainsKey(preferredKey))
            {
                _parked[preferredKey] = stream;
                return;
            }
            var nextAlt = -1;
            while (_parked.ContainsKey(nextAlt) || _originalVolumes.ContainsKey(nextAlt)) nextAlt--;
            _parked[nextAlt] = stream;
        }

        // A completion barrier by default; shutdown supplies its bounded exit budget.
        internal void Drain(int ms = Timeout.Infinite) => _duckWork.Wait(ms);

        internal bool IsDucked { get { lock (_duckLock) return _duckLeases.IsDucked; } }

        private void Enqueue(Action work) => _duckWork = _duckWork.ContinueWith(_ =>
        {
            try { work(); }
            catch (Exception ex)
            {
                if (_pactlWarned) return;
                _pactlWarned = true;
                Log.Warning("[Audio] ducking via pactl unavailable: {E}", ex.Message);
            }
        }, TaskScheduler.Default);

        /// <summary>Test seam: one rescan tick of the current duck, now.</summary>
        internal void RescanForTests() { long epoch; lock (_duckLock) epoch = _duckEpoch; RescanForNewSessions(epoch); }

        /// <summary>WPF RescanForNewSessions: a slow endpoint must not grow a backlog past unduck.</summary>
        private void RescanForNewSessions(long epoch)
        {
            lock (_duckLock)
            {
                if (!_duckLeases.IsDucked || epoch != _duckEpoch || !_duckWork.IsCompleted) return;
                Enqueue(() => DuckSweep(epoch, rescan: true, reapplyExisting: false));
            }
        }

        private void DuckSweep(long epoch, bool rescan = false, bool reapplyExisting = false)
        {
            double keep;
            double priorKeep;
            lock (_duckLock)
            {
                if (!_duckLeases.IsDucked || epoch != _duckEpoch) return;
                keep = _duckKeep;
                priorKeep = _appliedEpoch == epoch ? _appliedKeep : keep;
                if (!rescan && reapplyExisting && _appliedEpoch == epoch && _appliedKeep == keep) return;
            }
            try
            {
                foreach (var si in DuckRecovery.ParseSinkInputs(_pactl("-f json list sink-inputs")))
                {
                    if (si.Pid == Environment.ProcessId) continue;
                    // WPF AudioService.cs:1021-1041. WebKit audio runs in a child process; a browser video
                    // session is the app's own audio, so it is never swept (WPF :1030-1031).
                    if (((CoreSettings.Current?.ExcludeBambiCloudFromDucking ?? true) || BrowserVideoSurface.SessionActive)
                        && (si.Name.StartsWith("WebKit", StringComparison.Ordinal)
                            || si.Name.Contains("webview2", StringComparison.OrdinalIgnoreCase))) continue;
                    var index = si.Index;
                    // PulseAudio volume units: 65536 is unity. WPF AudioService.cs:1575 skips <=0.001 on rescans
                    // so an already-silent/recycled session is not captured as its original volume, unless a
                    // restore is parked (that silent stream may be the parked app, still at our old duck).
                    var silent = si.Volumes.All(v => CoreAudio.IsSilentForDuckRescan(v / 65536f));
                    DuckRecovery.PulseStream original;
                    bool existing;
                    lock (_duckLock)
                    {
                        if (!_duckLeases.IsDucked || epoch != _duckEpoch) return;
                        keep = _duckKeep;
                        if (_originalVolumes.TryGetValue(index, out var savedOriginal))
                        {
                            if (!reapplyExisting) continue;
                            original = savedOriginal;
                            existing = true;
                        }
                        else
                        {
                            existing = false;
                            if (rescan && silent && _parked.Count == 0) continue;
                            // Preview bug 6: a new stream of an app this duck already lowered may start at our
                            // own ducked level (stream-restore); its true original is the sibling's.
                            var echoed = DuckRecovery.EchoOfOwnDuck(si, _originalVolumes.Values, keep)
                                ?? (priorKeep != keep ? DuckRecovery.EchoOfOwnDuck(si, _originalVolumes.Values, priorKeep) : null);
                            if (echoed is not null)
                                original = _originalVolumes[index] = new DuckRecovery.PulseStream(si.Pid, si.Name, echoed);
                            else
                            {
                                // WPF AudioService.cs:1071, :1586 (DuckRecoveryRule.ClaimOriginal): a parked restore still owes
                                // this app its TRUE original, by the same stream or, for an app that reopened its stream or
                                // restarted (a new sink-input index), the same name; never the live (still ducked) level.
                                var parkedNames = _parked.ToDictionary(p => p.Key, p => p.Value.Name);
                                var live = new DuckRecovery.PulseStream(si.Pid, si.Name, si.Volumes.Select(v => v.ToString()).ToArray());
                                if (!global::ConditioningControlPanel.Services.Audio.DuckRecoveryRule.ClaimOriginal(index, si.Name, live,
                                        _ => silent, _originalVolumes, _parked, parkedNames, skipSilent: rescan, out original)) continue;
                                // The entry now names this stream; its volumes are the owed originals.
                                if (!ReferenceEquals(original, live)) original = _originalVolumes[index] = live with { Volumes = original.Volumes };
                            }
                        }
                    }
                    // Journal BEFORE lowering any newly captured original: a crash between the two must still find it.
                    if (!existing) Journal();
                    try
                    {
                        var ducked = original.Volumes.Select(v => ((int)(int.Parse(v) * keep)).ToString()).ToArray();
                        _pactl($"set-sink-input-volume {index} {DuckRecovery.VolumeArgs(ducked, si.Volumes.Length)}");
                    }
                    catch
                    {
                        if (!existing) lock (_duckLock) _originalVolumes.Remove(index); // the stream ended mid-sweep
                    }
                }
                lock (_duckLock)
                {
                    if (_duckLeases.IsDucked && epoch == _duckEpoch)
                    {
                        _appliedEpoch = epoch;
                        _appliedKeep = keep;
                    }
                }
            }
            finally { Journal(); }
        }

        private void ReapplyDuckVolumes(long epoch)
        {
            double keep;
            KeyValuePair<int, DuckRecovery.PulseStream>[] saved;
            lock (_duckLock)
            {
                if (!_duckLeases.IsDucked || epoch != _duckEpoch) return;
                keep = _duckKeep;
                if (_appliedEpoch == epoch && _appliedKeep == keep) return;
                saved = _originalVolumes.ToArray();
            }
            foreach (var (index, stream) in saved)
            {
                lock (_duckLock)
                {
                    if (!_duckLeases.IsDucked || epoch != _duckEpoch) return;
                    keep = _duckKeep;
                }
                try
                {
                    var ducked = stream.Volumes.Select(v => ((int)(int.Parse(v) * keep)).ToString()).ToArray();
                    _pactl($"set-sink-input-volume {index} {string.Join(' ', ducked)}");
                }
                catch { /* stream may have ended; keep in _originalVolumes so Restore parks it */ }
            }
            lock (_duckLock)
            {
                if (_duckLeases.IsDucked && epoch == _duckEpoch)
                {
                    _appliedEpoch = epoch;
                    _appliedKeep = keep;
                }
            }
        }

        private void Restore()
        {
            KeyValuePair<int, DuckRecovery.PulseStream>[] saved;
            lock (_duckLock) { saved = _originalVolumes.ToArray(); }
            foreach (var (index, stream) in saved)
            {
                var ok = false;
                try { _pactl($"set-sink-input-volume {index} {string.Join(' ', stream.Volumes)}"); ok = true; }
                catch { } // the stream ended while ducked: pulse may remember the ducked level for that app
                lock (_duckLock)
                {
                    _originalVolumes.Remove(index);
                    // WPF parks what it could not hand back; the journal keeps it for the next launch.
                    // Relocate any carried-over entry occupying this reused sink-input index first.
                    if (!ok)
                    {
                        if (_parked.TryGetValue(index, out var carried))
                        {
                            _parked.Remove(index);
                            ParkWithUniqueKeyLocked(-1, carried);
                        }
                        _parked[index] = stream;
                    }
                }
            }
            lock (_duckLock) ArmRetryLocked();
            Journal();
            StopDuckWatcherIfIdle();
        }

        /// <summary>WPF RestoreRetryTick: retry every 5 s for 3 min, as the app's stream comes back.</summary>
        private void ArmRetryLocked()
        {
            if (_parked.Count == 0) return;
            _retryDeadline = DateTime.UtcNow + RetryWindow;
            _retry?.Dispose();
            _retry = new Timer(_ => RetryTick(), null, RetryMs, RetryMs);
        }

        internal const int RetryMs = 5_000;
        private static readonly TimeSpan RetryWindow = TimeSpan.FromMinutes(3);
        private Timer? _retry;
        private DateTime _retryDeadline;

        internal bool RetryArmed { get { lock (_duckLock) return _retry != null; } }

        private void RetryTick()
        {
            lock (_duckLock)
            {
                if (_parked.Count == 0 || DateTime.UtcNow > _retryDeadline)
                {
                    // Stop retrying; what is left stays in the journal for the next launch.
                    _retry?.Dispose();
                    _retry = null;
                    return;
                }
            }
            Enqueue(RetryParked);
        }

        /// <summary>WPF RestoreRetrySweep: the parked restores on the live streams, same PID else same app by
        /// name, never a stream this run holds ducked right now.</summary>
        internal void RetryParked()
        {
            Dictionary<int, DuckRecovery.PulseStream> parked;
            HashSet<int> busy;
            lock (_duckLock)
            {
                if (_parked.Count == 0) return;
                parked = new(_parked);
                busy = new(_originalVolumes.Keys);
            }
            var landed = DuckRecovery.RestorePulse(parked, _pactl, Environment.ProcessId, busy);
            lock (_duckLock)
            {
                foreach (var index in landed) _parked.Remove(index);
                if (_parked.Count == 0) { _retry?.Dispose(); _retry = null; }
            }
            if (landed.Count > 0) Journal();
            StopDuckWatcherIfIdle();
        }

        // ---- parent-death duck watcher (Linux SIGKILL recovery, ccp-bugs #1879) ----

        private static bool InTestHost
        {
            get
            {
                var entry = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? "";
                return entry.StartsWith("testhost", StringComparison.OrdinalIgnoreCase)
                    || entry.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase);
            }
        }

        internal static (string FileName, string[] Args)? ResolveDuckWatcherCommand(string journalPath, int parentPid)
        {
            if (!OperatingSystem.IsLinux() || InTestHost) return null;
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return null;
            var pidArg = parentPid.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                var dll = Path.Combine(AppContext.BaseDirectory, "CCP.Avalonia.dll");
                if (!File.Exists(dll)) return null;
                return (exe, new[] { dll, "--duck-watcher", journalPath, pidArg });
            }
            return (exe, new[] { "--duck-watcher", journalPath, pidArg });
        }

        private void EnsureDuckWatcherLocked()
        {
            if (_journal is not { } path) return;
            if (_duckWatcher is { IsAlive: true }) return;
            if (_duckWatcher is { } stale)
            {
                _duckWatcher = null;
                ThreadPool.QueueUserWorkItem(_ => { try { stale.Dispose(); } catch { } });
            }
            if (WatcherFactory is { } factory)
            {
                _duckWatcher = factory(path, Environment.ProcessId);
                return;
            }
            if (!OperatingSystem.IsLinux() || InTestHost || !ReferenceEquals(_pactl, (Func<string, string>)Pactl))
                return;
            _duckWatcher = StartProcessDuckWatcher(path, Environment.ProcessId);
        }

        private void StopDuckWatcherIfIdle()
        {
            IDuckWatcher? watcher = null;
            lock (_duckLock)
            {
                if (_duckLeases.IsDucked || _originalVolumes.Count > 0 || _parked.Count > 0)
                    return;
                watcher = _duckWatcher;
                _duckWatcher = null;
            }
            StopDuckWatcherCleanly(watcher);
        }

        private static void StopDuckWatcherCleanly(IDuckWatcher? watcher)
        {
            if (watcher == null) return;
            try { watcher.StopCleanly(); }
            catch (Exception ex) { Log.Debug(ex, "[Ducking] failed to stop duck watcher cleanly"); }
        }

        private static IDuckWatcher? StartProcessDuckWatcher(string journalPath, int parentPid)
        {
            if (ResolveDuckWatcherCommand(journalPath, parentPid) is not { } spec) return null;
            try
            {
                var psi = new ProcessStartInfo(spec.FileName)
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = false,
                    RedirectStandardError = false,
                    CreateNoWindow = true,
                };
                foreach (var a in spec.Args) psi.ArgumentList.Add(a);
                var process = Process.Start(psi);
                if (process == null) return null;
                return new ProcessDuckWatcher(process);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "[Ducking] failed to start parent-death duck watcher");
                return null;
            }
        }

        private sealed class ProcessDuckWatcher(Process process) : IDuckWatcher
        {
            private int _stopped;

            public bool IsAlive
            {
                get
                {
                    try { return Volatile.Read(ref _stopped) == 0 && !process.HasExited; }
                    catch { return false; }
                }
            }

            public void StopCleanly()
            {
                if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
                try
                {
                    process.StandardInput.WriteLine("clean");
                    process.StandardInput.Flush();
                    process.StandardInput.Close();
                }
                catch { }
                try
                {
                    if (!process.WaitForExit(500))
                        process.Kill(entireProcessTree: true);
                }
                catch { }
                try { process.Dispose(); } catch { }
            }

            public void Dispose() => StopCleanly();
        }

        /// <summary>Early CLI entrypoint for <c>--duck-watcher &lt;journalPath&gt; &lt;parentPid&gt;</c>.</summary>
        internal static int RunDuckWatcherEntry(string[] args)
        {
            if (args.Length < 3
                || string.IsNullOrWhiteSpace(args[1])
                || !int.TryParse(args[2], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parentPid)
                || parentPid <= 0)
                return 2;
            const int WatcherBudgetMs = 5000;
            Stopwatch? clock = null;
            string BoundedPactl(string pactlArgs)
            {
                clock ??= Stopwatch.StartNew();
                var left = WatcherBudgetMs - (int)clock.ElapsedMilliseconds;
                if (left <= 20) throw new TimeoutException("duck watcher audio restore budget exhausted");
                return PactlBounded(pactlArgs, Math.Min(DefaultPactlTimeoutMs, left));
            }
            return RunDuckWatcher(Console.In, args[1], BoundedPactl, parentPid);
        }

        /// <summary>Blocks on <paramref name="input"/> at 0% idle CPU. Exits 0 silently on <c>"clean"</c>;
        /// on abrupt EOF (parent died, e.g. SIGKILL), recovers volumes from <paramref name="journalPath"/>.</summary>
        internal static int RunDuckWatcher(TextReader input, string journalPath, Func<string, string> pactl, int parentPid)
        {
            try
            {
                string? line;
                try { line = input.ReadLine(); }
                catch { line = null; }

                if (string.Equals(line?.Trim(), "clean", StringComparison.Ordinal))
                    return 0;

                if (File.Exists(journalPath))
                    DuckRecovery.RecoverPulse(journalPath, pactl, parentPid);
                return 0;
            }
            catch
            {
                return 1;
            }
        }

        /// <summary>Every original not yet handed back (WPF SaveDuckingState via DuckRecoveryRule.ToPersistUnique).</summary>
        private void Journal()
        {
            if (_journal is not { } path) return;
            Dictionary<int, DuckRecovery.PulseStream> owed;
            lock (_duckLock) owed = global::ConditioningControlPanel.Services.Audio.DuckRecoveryRule.ToPersistUnique(_originalVolumes, _parked);
            DuckRecovery.SavePulse(path, owed);
        }

        // ---- output device (WPF AudioService.EnumerateOutputDevices / ApplyPreferredDevice) ----

        /// <summary>One picker entry. Id is the PulseAudio sink name, which is also what LibVLC's
        /// pulse output takes in SetOutputDevice; empty Id is the system default.</summary>
        internal sealed record OutputDevice(string Id, string Name)
        {
            public override string ToString() => Name;
        }

        /// <summary>As WPF: the first entry is always the synthetic system default.</summary>
        internal static List<OutputDevice> EnumerateOutputDevices(Func<string, string>? pactl = null)
        {
            var list = new List<OutputDevice> { new("", Loc.Get("set2_mic_system_default")) };
            if (pactl is null && OperatingSystem.IsWindows())
                return WindowsAudioDevices.Enumerate(list);
            if (pactl is null && !OperatingSystem.IsLinux()) return list;
            try
            {
                using var doc = JsonDocument.Parse((pactl ?? Pactl)("-f json list sinks"));
                foreach (var sink in doc.RootElement.EnumerateArray())
                {
                    var id = sink.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (id.Length == 0) continue;
                    var name = sink.TryGetProperty("description", out var d) ? d.GetString() : null;
                    list.Add(new(id, string.IsNullOrWhiteSpace(name) ? id : name));
                }
            }
            catch (Exception ex) { Log.Information("EnumerateOutputDevices: no pactl device list ({Error})", ex.Message); }
            return list;
        }

        private static string? _missingDevice;
        private static string? DeviceResult(string? id, string? missing = null)
        {
            if (System.Threading.Interlocked.Exchange(ref _missingDevice, missing) != missing && missing != null)
                Log.Information("Saved audio output unavailable. Keeping the current or default output");
            return id;
        }

        /// <summary>WPF's ApplyPreferredDevice rule: the saved device, only when the live player
        /// lists it (a stale id routes audio to nowhere), and not again when already there.</summary>
        internal static string? PreferredDevice(string? saved, string? current, IEnumerable<string> available)
        {
            if (string.IsNullOrEmpty(saved) || saved == current) return DeviceResult(null);
            var live = available.ToArray();
            if (live.Contains(saved)) return DeviceResult(saved);
            // WPF AudioService.cs:216-269 validates the live output. This head uses DirectSound
            // for per-player gain: its device GUID is the suffix of the saved WASAPI endpoint ID.
            if (saved.StartsWith("{0.0.0.", StringComparison.Ordinal)
                && saved.LastIndexOf('{') is var start && start > 0
                && Guid.TryParse(saved.AsSpan(start), out var endpoint))
            {
                var id = live.FirstOrDefault(d => Guid.TryParse(d, out var guid) && guid == endpoint);
                if (id != null) return DeviceResult(id == current ? null : id);
            }
            return DeviceResult(null, saved);
        }

        // Pulse accepts a module-specific device before playback, unlike its live device list.
        // This lets a silent preview switch to the chosen output before audio starts.
        internal static void PreparePreferredDevice(MediaPlayer player)
        {
            if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(CoreSettings.Current.AudioOutputDeviceId)) return;
            try
            {
                PreparePreferredDevice(CoreSettings.Current.AudioOutputDeviceId,
                    EnumerateOutputDevices().Select(d => d.Id), player.SetAudioOutput,
                    (id, module) => player.SetOutputDevice(id, module));
            }
            catch (Exception ex) { Log.Debug("PreparePreferredDevice: {Error}", ex.Message); }
        }

        internal static void PreparePreferredDevice(string? saved, IEnumerable<string> available,
            Func<string, bool> selectOutput, Action<string, string> setDevice)
        {
            var id = PreferredDevice(saved, null, available);
            if (id != null && selectOutput("pulse")) setDevice(id, "pulse");
        }

        /// <summary>Call once the player is live (its Playing event): like WPF's mmdevice, an output's device
        /// list is only meaningful once it exists. DirectSound, this head's Windows output, exists with the player
        /// and lists its devices before Play, so there an early call spares a restart mid-sound (#1964).</summary>
        internal static void ApplyPreferredDevice(MediaPlayer player)
        {
            try
            {
                var id = PreferredDevice(CoreSettings.Current.AudioOutputDeviceId, player.OutputDevice,
                    player.AudioOutputDeviceEnum.Select(d => d.DeviceIdentifier));
                if (id != null) player.SetOutputDevice(id);
            }
            catch (Exception ex) { Log.Debug("ApplyPreferredDevice: {Error}", ex.Message); }
        }

        /// <summary>pactl is on PATH (pulseaudio-utils / libpulse). Checked once.</summary>
        internal static bool PactlInstalled => _pactlInstalled.Value;
        private static readonly Lazy<bool> _pactlInstalled = new(() => OnPath("pactl", Environment.GetEnvironmentVariable("PATH")));

        internal static bool OnPath(string exe, string? path) =>
            (path ?? "").Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Any(d => File.Exists(System.IO.Path.Combine(d, exe)));

        internal const int DefaultPactlTimeoutMs = 2000;

        internal static string Pactl(string args) => PactlBounded(args, DefaultPactlTimeoutMs);

        internal static string PactlBounded(string args, int timeoutMs)
        {
            if (!PactlInstalled) throw new InvalidOperationException("pactl is not installed");
            return RunBoundedProcess(new ProcessStartInfo("pactl", args)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            }, timeoutMs, $"pactl {args}");
        }

        internal static string RunBoundedProcess(ProcessStartInfo psi, int timeoutMs, string label)
        {
            using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{label}: process did not start");
            // Drain both pipes asynchronously before WaitForExit so a full stderr buffer cannot deadlock the child.
            var stdoutTask = p.StandardOutput.ReadToEndAsync();
            var stderrTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(Math.Max(1, timeoutMs)))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                _ = stdoutTask.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                _ = stderrTask.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                throw new TimeoutException($"{label} timed out");
            }
            // Bounded drain in case a grandchild inherited stdout/stderr and kept a pipe open.
            try { Task.WhenAll(stdoutTask, stderrTask).Wait(500); } catch { }
            var output = stdoutTask.IsCompletedSuccessfully ? stdoutTask.Result : "";
            if (p.ExitCode != 0)
            {
                var err = stderrTask.IsCompletedSuccessfully ? stderrTask.Result.Trim() : "";
                throw new InvalidOperationException($"{label}: {err}");
            }
            return output;
        }
    }
}
