using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Localization;
using Serilog;
using Newtonsoft.Json.Linq;
using Vosk;

namespace ConditioningControlPanel.Services.Speech
{
    /// <summary>
    /// Why the offline speech model is or is not usable. The UI needs "there is no model" and
    /// "there IS a model and it refused to load" to read differently: users who hit the second
    /// case were being told to install a model they had already installed, which sent them off to
    /// download another one and land in the same place.
    /// </summary>
    public enum SpeechModelStatus
    {
        /// <summary>Not probed yet (nothing has asked for speech this run).</summary>
        NotProbed,
        /// <summary>A model loaded; speech can run.</summary>
        Ok,
        /// <summary>Nothing under the model root looks like a Vosk model.</summary>
        NoModelFound,
        /// <summary>A model directory was found, but Vosk refused to load it.</summary>
        LoadFailed,
    }

    /// <summary>Outcome of a single "say this" listen window.</summary>
    public sealed class PhraseResult
    {
        /// <summary>True when the spoken phrase was close enough AND loud enough.</summary>
        public bool Matched { get; init; }
        /// <summary>What Vosk thinks the user said (best effort, may be empty).</summary>
        public string Transcript { get; init; } = "";
        /// <summary>Fuzzy similarity to the target phrase, 0..1.</summary>
        public double Score { get; init; }
        /// <summary>Vosk's own average per-word acoustic confidence, 0..1.</summary>
        public double Confidence { get; init; }
        /// <summary>Peak loudness during the window cleared the gate.</summary>
        public bool LoudEnough { get; init; }
        /// <summary>The listen window expired before a final utterance.</summary>
        public bool TimedOut { get; init; }
        /// <summary>Service unavailable (no model / no mic / not consented) — caller should skip, not fail.</summary>
        public bool Unavailable { get; init; }

        public static PhraseResult NotAvailable => new() { Unavailable = true };
    }

    /// <summary>Per-listen tuning. Null fields fall back to the service defaults / settings.</summary>
    public sealed class RecognizeOptions
    {
        /// <summary>Hard cap on the listen window.</summary>
        public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(8);
        /// <summary>
        /// Optional speech-onset deadline. If set, the listen ends early (as silence) when no speech has
        /// begun by this point — but once the user starts talking, the full <see cref="Timeout"/> applies
        /// so a late-starting utterance isn't clipped. Null => the hard cap is the only limit.
        /// </summary>
        public TimeSpan? OnsetTimeout { get; init; }
        /// <summary>Minimum fuzzy similarity (0..1) to count as a match. Null => settings/default.</summary>
        public double? MatchThreshold { get; init; }
        /// <summary>Minimum peak RMS loudness (0..1) to count as "said out loud". Null => settings/default.</summary>
        public double? LoudnessThreshold { get; init; }
    }

    /// <summary>
    /// The one head seam for speech: a microphone. WPF uses NAudio WaveIn; Linux will use parec;
    /// tests replay a WAV. Audio is 16 kHz mono signed 16-bit little-endian, in ~50 ms chunks.
    /// </summary>
    public interface IMicSource
    {
        /// <summary>Whether the OS reports at least one capture device.</summary>
        bool HasDevice { get; }
        /// <summary>Selectable microphones, OS default first.</summary>
        IReadOnlyList<SpeechInputDevice> ListDevices();
        /// <summary>Open the saved/selected mic and push PCM chunks to <paramref name="onPcm"/>
        /// (buffer, byte count) from any thread. Dispose the handle to stop.</summary>
        IDisposable Start(Action<byte[], int> onPcm);
        /// <summary>The same, and <paramref name="onEnded"/> is called once when the capture ends by itself (the
        /// microphone was unplugged, its driver stalled), never after a Dispose. Row B147: a wake word wait has no
        /// timeout, so without this it waited for ever on a microphone that was gone.</summary>
        IDisposable Start(Action<byte[], int> onPcm, Action onEnded) => Start(onPcm);
    }

    /// <summary>
    /// Offline speech recognition for the Takeover "repeat after me" mechanic.
    ///
    /// Design contract (see memory takeover-rework-design):
    ///  - OFFLINE ONLY. Engine = Vosk (closed-grammar STT) + a head <see cref="IMicSource"/>. No network, ever.
    ///  - "repeat after me" is VERIFICATION, not dictation: we already know the target phrase, so we
    ///    constrain Vosk's grammar to it and fuzzy-score the result. Misses become content, not bugs.
    ///  - Single owner: at most one capture session at a time (re-entrancy guarded).
    ///  - <see cref="IsListening"/> is runtime-only and NEVER persisted.
    ///  - Graceful no-op: no model on disk / no mic / consent not given => <see cref="IsAvailable"/> false
    ///    and every recognize call returns <see cref="PhraseResult.NotAvailable"/>.
    ///  - Privacy: audio buffers stay in memory, are never written to disk or transmitted.
    /// </summary>
    public class SpeechEngine : IDisposable
    {
        private const int SampleRate = 16000; // Vosk small models are 16 kHz mono.

        private readonly IMicSource _mic;
        private readonly IReadOnlyList<string> _modelRoots;

        private readonly object _gate = new();
        private Model? _model;
        private bool _modelLoadAttempted;
        private SpeechModelStatus _modelStatus = SpeechModelStatus.NotProbed;
        private bool _disposed;

        // Only one capture session may run at a time.
        private int _sessionActive; // 0/1 via Interlocked.

        // The current session's cancellation, exposed so a UI "stop the mic" affordance (the
        // privacy pill) can cut an in-flight capture. Linked to the caller's token; null when idle.
        private CancellationTokenSource? _activeCts;

        /// <summary>Streaming partial hypotheses while a window is open ("I'm hearing ___").</summary>
        public event EventHandler<string>? PartialTranscript;
        /// <summary>Live input loudness, 0..1 RMS, for a level meter.</summary>
        public event EventHandler<double>? LevelChanged;
        /// <summary>Raised when IsListening flips, for UI state.</summary>
        public event EventHandler<bool>? ListeningChanged;

        private bool _isListening;
        /// <summary>True only while a capture window is open. Runtime-only; never persisted.</summary>
        public bool IsListening
        {
            get => _isListening;
            private set
            {
                if (_isListening == value) return;
                _isListening = value;
                try { ListeningChanged?.Invoke(this, value); } catch { /* UI handler hygiene */ }
            }
        }

        /// <summary>
        /// True when speech recognition can actually run: a Vosk model is present on disk and
        /// at least one capture device exists. Does NOT check consent — callers gate on that.
        /// Lazily loads the model on first query and caches the result.
        /// </summary>
        public virtual bool IsAvailable
        {
            get
            {
                if (_disposed) return false;
                if (!_mic.HasDevice) return false;
                EnsureModel();
                return _model != null;
            }
        }

        /// <summary>
        /// Why the model half of <see cref="IsAvailable"/> is where it is. Probes lazily on first
        /// query, exactly as <see cref="IsAvailable"/> does, so asking this costs nothing extra.
        /// Deliberately says nothing about the microphone — callers check
        /// <see cref="IMicSource.HasDevice"/> for that and report the mic first, since a missing mic
        /// makes the model question moot.
        /// </summary>
        public SpeechModelStatus ModelStatus
        {
            get
            {
                if (_disposed) return SpeechModelStatus.NotProbed;
                EnsureModel();
                return _modelStatus;
            }
        }

        /// <summary>
        /// Cancel any in-flight capture session immediately (UI "stop the mic" / privacy pill).
        /// Closes the open mic so <see cref="IsListening"/> flips false. No-op when idle. Continuous
        /// callers (the wake loop, lock-card voice solve) must also be told to stop arming, or they
        /// simply reopen the mic on the next iteration.
        /// </summary>
        public void StopListening()
        {
            try { _activeCts?.Cancel(); } catch { }
        }

        /// <summary>
        /// Where the unpacked model may live, in search order: the install folder (what WPF has always
        /// read), then UserData/Models/vosk for installs whose folder is read-only (AppImage, Flatpak).
        /// There is no download: the user drops the model in, as on WPF.
        /// </summary>
        public static IReadOnlyList<string> DefaultModelRoots => new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Resources", "Models", "vosk"),
            Path.Combine(CorePaths.UserData, "Models", "vosk"),
        };

        /// <summary>
        /// Which mic to open: the saved device NAME first (robust to the OS reshuffling ordinals
        /// when virtual audio devices come and go - the "voice worked yesterday, not today"
        /// failure, #441b), then the saved index if still listed, else null = the OS default.
        /// The -1 "System default" entry is never a match. Shared by both heads' mic sources.
        /// </summary>
        public static SpeechInputDevice? ResolveInputDevice(IReadOnlyList<SpeechInputDevice> devices, int savedIndex, string? savedName)
        {
            var real = devices.Where(d => d.Index >= 0).ToList();
            if (!string.IsNullOrWhiteSpace(savedName))
                foreach (var d in real)
                    if (string.Equals(d.Name, savedName, StringComparison.OrdinalIgnoreCase)) return d;
            foreach (var d in real)
                if (d.Index == savedIndex) return d;
            return null;
        }

        public SpeechEngine(IMicSource mic, IReadOnlyList<string> modelRoots)
        {
            _mic = mic;
            _modelRoots = modelRoots;
            // Silence Vosk's native chatter on stdout; never throw from the ctor.
            try { Vosk.Vosk.SetLogLevel(-1); } catch { /* native lib may be absent in odd builds */ }
        }

        /// <summary>Resolve and load the model directory once. Safe to call repeatedly.</summary>
        private void EnsureModel()
        {
            if (_model != null || _modelLoadAttempted) return;
            lock (_gate)
            {
                if (_model != null || _modelLoadAttempted) return;
                _modelLoadAttempted = true;
                string? dir = null;
                try
                {
                    dir = _modelRoots.Select(ResolveModelDir).FirstOrDefault(d => d != null);
                    if (dir == null)
                    {
                        _modelStatus = SpeechModelStatus.NoModelFound;
                        Log.Information("SpeechService: no Vosk model found under {Root} — speech disabled", string.Join(", ", _modelRoots));
                        return;
                    }
                    _model = new Model(dir);
                    _modelStatus = SpeechModelStatus.Ok;
                    Log.Information("SpeechService: Vosk model loaded from {Dir}", dir);
                }
                catch (Exception ex)
                {
                    // A model IS on disk and Vosk would not take it. Overwhelmingly this is an
                    // unsupported or half-unpacked drop-in (e.g. one of the multi-GB full models),
                    // so name the directory - "install a model" is the one instruction that cannot
                    // help someone who is already looking at one.
                    _modelStatus = SpeechModelStatus.LoadFailed;
                    _model = null;
                    Log.Error(ex, "SpeechService: Vosk refused the model at {Dir} — speech disabled", dir);
                }
            }
        }

        /// <summary>
        /// A valid Vosk model dir contains both an "am" and a "conf" folder. Accept either the
        /// model root itself or a nested folder (the way the official zips unpack). When more than
        /// one model is present (e.g. the old small model left alongside a freshly-dropped lgraph
        /// one), prefer the more accurate model — lgraph over a generic name over the small model —
        /// so simply dropping the upgrade in picks it up without deleting the old folder first.
        /// NOTE: only the small and "-lgraph" models support the runtime grammar JSON we build in
        /// <see cref="BuildRecognizer"/>; the full (non-lgraph) 0.22 model ignores grammar, so don't
        /// ship that one here.
        /// </summary>
        /// <param name="root">The models folder to search.</param>
        internal static string? ResolveModelDir(string root)
        {
            if (!Directory.Exists(root)) return null;

            // TWO levels deep, not one. Windows' own "Extract All" defaults to a folder named
            // after the zip, so unpacking vosk-model-en-us-0.22-lgraph.zip INTO this folder
            // routinely yields vosk/vosk-model-en-us-0.22-lgraph/vosk-model-en-us-0.22-lgraph/am.
            // A one-level scan reported that as NO MODEL AT ALL - the hint then read "no speech
            // model installed yet" while the user was looking at the model they had just put
            // there, which is the shape of four forty-minute support threads (2026-09-14 and
            // 2026-09-17, both on the ~128 MB model the README recommended). Two levels is the
            // honest depth: it covers the double-unpack and stops well short of walking a tree.
            var candidates = new List<string>();
            if (LooksLikeModel(root)) candidates.Add(root);
            foreach (var sub in SafeDirectories(root))
            {
                if (LooksLikeModel(sub)) { candidates.Add(sub); continue; }
                foreach (var nested in SafeDirectories(sub))
                    if (LooksLikeModel(nested)) candidates.Add(nested);
            }
            if (candidates.Count == 0) return null;
            if (candidates.Count == 1) return candidates[0];

            // Rank: lgraph (best, grammar-capable) > small (grammar-capable) > anything else.
            //
            // This used to rank "anything not small" ABOVE small, which inverted the doc comment
            // above and actively broke installs: a user who followed bad advice and dropped a full
            // model (e.g. vosk-model-en-us-0.42-gigaspeech) next to the bundled small one had the
            // full model PREFERRED, and full non-lgraph models ignore the runtime grammar JSON that
            // BuildRecognizer relies on — so speech got worse, or refused to load at all, purely by
            // adding a file. Grammar-capable models now win; a full model is the last resort and
            // says so in the log.
            static int Rank(string dir)
            {
                var name = Path.GetFileName(dir).ToLowerInvariant();
                if (name.Contains("lgraph")) return 2;
                if (name.Contains("small")) return 1;
                return 0;
            }

            var ranked = candidates.OrderByDescending(Rank).ToList();
            var chosen = ranked[0];
            if (Rank(chosen) == 0)
            {
                Log.Warning(
                    "SpeechService: only non-grammar Vosk models are present ({Candidates}); using {Chosen}. " +
                    "Full models ignore the runtime grammar, so recognition accuracy for lock cards and mantras " +
                    "will be worse than the bundled small model.",
                    string.Join(", ", ranked.Select(Path.GetFileName)), Path.GetFileName(chosen));
            }
            return chosen;
        }

        private static bool LooksLikeModel(string dir) =>
            Directory.Exists(Path.Combine(dir, "am")) && Directory.Exists(Path.Combine(dir, "conf"));

        /// <summary>Subdirectories, or none. A model folder can hold anything a user dropped in
        /// it, including a junction or a path we are not allowed to enumerate.</summary>
        private static IEnumerable<string> SafeDirectories(string dir)
        {
            try { return Directory.EnumerateDirectories(dir); }
            catch (Exception ex)
            {
                Log.Debug("SpeechService: could not list {Dir}: {E}", dir, ex.Message);
                return Array.Empty<string>();
            }
        }

        /// <summary>
        /// Open the mic, ask the user to say <paramref name="target"/>, and score what comes back.
        /// Returns when an utterance finalizes, the user clears the bar, or the window times out.
        /// Never throws — failures degrade to <see cref="PhraseResult.NotAvailable"/> or a timeout.
        /// </summary>
        public virtual Task<PhraseResult> RecognizePhraseAsync(string target, RecognizeOptions? options = null, CancellationToken ct = default)
            => RunGrammarSessionAsync(target, new[] { target }, options, isWakeWord: false, ct);

        /// <summary>
        /// Listen once and return the best-effort transcript constrained to <paramref name="phrases"/>
        /// (a closed command set, e.g. the "Hey Bambi" voice-command grammar). Unlike
        /// <see cref="RecognizePhraseAsync"/> this does not judge against one target — the caller
        /// inspects <see cref="PhraseResult.Transcript"/> (and <see cref="PhraseResult.LoudEnough"/>)
        /// and routes it to an intent itself (e.g. via <see cref="Similarity"/>). Never throws.
        /// </summary>
        public Task<PhraseResult> RecognizeOneOfAsync(IReadOnlyList<string> phrases, RecognizeOptions? options = null, CancellationToken ct = default)
            => RunGrammarSessionAsync(phrases.Count > 0 ? phrases[0] : "", phrases, options, isWakeWord: false, ct);

        /// <summary>
        /// Listen until one of <paramref name="wakeWords"/> is heard or the token cancels.
        /// Intended for the opt-in always-on "Hey Bambi" path. Returns the matched phrase, or null.
        /// </summary>
        public async Task<string?> WaitForWakeWordAsync(IEnumerable<string> wakeWords, CancellationToken ct = default)
        {
            var words = wakeWords?.Where(w => !string.IsNullOrWhiteSpace(w)).Select(Normalize).Distinct().ToList()
                        ?? new List<string>();
            if (words.Count == 0) return null;
            var res = await RunGrammarSessionAsync(words[0], words, new RecognizeOptions { Timeout = Timeout.InfiniteTimeSpan, MatchThreshold = SettingDouble("SpeechWakeMatchThreshold", 0.6) }, isWakeWord: true, ct)
                .ConfigureAwait(false);
            return res.Matched ? (string.IsNullOrEmpty(res.Transcript) ? words[0] : res.Transcript) : null;
        }

        private async Task<PhraseResult> RunGrammarSessionAsync(
            string target, IReadOnlyList<string> grammarPhrases, RecognizeOptions? options, bool isWakeWord, CancellationToken ct)
        {
            options ??= new RecognizeOptions();
            if (!IsAvailable) return PhraseResult.NotAvailable;

            // Re-entrancy guard: refuse a second concurrent session rather than corrupt the recognizer.
            if (Interlocked.CompareExchange(ref _sessionActive, 1, 0) != 0)
            {
                Log.Warning("SpeechService: recognize requested while a session is already active — skipping");
                return PhraseResult.NotAvailable;
            }

            // The guard is now held. Wrap the whole session in an outer try/finally so it is ALWAYS
            // released — a throw during setup (before the inner try) would otherwise leave the flag at
            // 1 and brick the mic for the rest of the run (every later recognize returns NotAvailable).
            try
            {
                var matchThreshold = options.MatchThreshold ?? SettingDouble("SpeechMatchThreshold", 0.62);
                var loudnessThreshold = options.LoudnessThreshold ?? SettingDouble("SpeechLoudnessThreshold", 0.015);
                var normalizedTarget = Normalize(target);
                var singlePhrase = !isWakeWord && grammarPhrases.Count == 1 && !string.IsNullOrEmpty(normalizedTarget);
                var targetWords = normalizedTarget.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var wakeTargets = isWakeWord && !string.IsNullOrEmpty(normalizedTarget)
                    ? VoiceInputRules.ExpandWakeVariants(new[] { normalizedTarget })
                        .Select(Normalize).Where(w => w.Length > 0).Distinct().ToList()
                    : null;

                // Mic noise front-end (opt-out via settings): high-pass out AC/fan/hum rumble and gate
                // onset on an adaptive noise floor instead of the fixed loudness threshold alone, so a hot
                // day's AC hum self-raises the trigger point rather than tripping it. One instance per
                // session (they hold filter + floor state); both closures below capture them.
                var nsEnabled = CoreSettings.Current.SpeechNoiseSuppression;
                var gateFactor = CoreSettings.Current.SpeechNoiseGateFactor;
                var hpf = nsEnabled ? new HighPassFilter(SampleRate) : null;
                // Keep the initial floor below loudnessThreshold / gateFactor so a quiet studio mic
                // does not start with an EnterGate above the user's configured sensitivity.
                var initialFloor = Math.Min(0.006, loudnessThreshold / Math.Max(1.5, gateFactor));
                var gate = nsEnabled ? new NoiseGate(gateFactor, initialFloor: initialFloor) : null;

                var tcs = new TaskCompletionSource<PhraseResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                IDisposable? mic = null;
                VoskRecognizer? rec = null;
                // VoskRecognizer is NOT thread-safe. The capture thread (DataAvailable) and the timeout
                // timer thread both call into it, and the awaiting thread disposes it at teardown.
                // _recLock serializes EVERY native recognizer call AND its disposal so we can never touch
                // a freed handle (which throws an uncatchable native AccessViolation).
                var recLock = new object();
                double peakRms = 0;
                var done = 0;
                var speechStarted = 0; // flips to 1 on the first above-threshold frame (speech onset)
                string lastMatchedPartial = "";
                int matchedPartialSameFrames = 0;
                int matchedPartialQuietFrames = 0;
                CancellationTokenSource? timeoutCts = null;
                CancellationTokenSource? onsetCts = null;

                void Finish(PhraseResult r)
                {
                    if (Interlocked.Exchange(ref done, 1) != 0) return;
                    tcs.TrySetResult(r);
                }

                PhraseResult Evaluate(string transcript, double confidence, bool timedOut)
                {
                    var heard = Normalize(transcript);
                    var score = ScoreTranscript(normalizedTarget, targetWords, wakeTargets, singlePhrase, heard);
                    // With the adaptive gate on, a phrase must clear the fixed floor AND either have
                    // triggered adaptive speech onset during the session or clear the current EnterGate.
                    var loudGate = gate != null ? Math.Max(loudnessThreshold, gate.EnterGate) : loudnessThreshold;
                    var loud = peakRms >= loudnessThreshold
                               && (gate == null || Volatile.Read(ref speechStarted) != 0 || peakRms >= loudGate);
                    return new PhraseResult
                    {
                        Transcript = transcript?.Trim() ?? "",
                        Score = score,
                        Confidence = confidence,
                        LoudEnough = loud,
                        Matched = !timedOut && score >= matchThreshold && loud,
                        TimedOut = timedOut
                    };
                }

                try
                {
                    rec = BuildRecognizer(grammarPhrases);
                    rec.SetWords(true);

                    void OnPcm(byte[] buffer, int bytes)
                    {
                        if (Volatile.Read(ref done) != 0) return;
                        try
                        {
                            // Strip low-frequency rumble in place BEFORE measuring RMS and before Vosk sees
                            // it, so AC/fan hum neither inflates the level nor smears the acoustic features.
                            hpf?.ProcessPcm16(buffer, bytes);

                            double rms = Rms(buffer, bytes);
                            peakRms = Math.Max(peakRms, rms);
                            RaiseLevel(rms);

                            // Speech onset: once we hear an above-threshold frame, cancel the onset deadline
                            // so a late-starting utterance gets the full window instead of being cut off.
                            // The adaptive gate tracks the room floor; falls back to the fixed threshold.
                            bool voiced = gate != null ? gate.Update(rms) : rms >= loudnessThreshold;
                            if (voiced) Volatile.Write(ref speechStarted, 1);

                            // Serialize recognizer access with teardown: never call into a disposed handle.
                            lock (recLock)
                            {
                                if (Volatile.Read(ref done) != 0 || rec == null) return;
                                if (rec.AcceptWaveform(buffer, bytes))
                                {
                                    lastMatchedPartial = "";
                                    matchedPartialSameFrames = 0;
                                    matchedPartialQuietFrames = 0;
                                    var (text, conf) = ParseResult(rec.Result());
                                    if (!string.IsNullOrWhiteSpace(text))
                                    {
                                        var result = Evaluate(text, conf, timedOut: false);
                                        // For a discrete phrase we accept the first finalized utterance; for
                                        // wake-word spotting we keep listening until we actually match.
                                        if (!isWakeWord || result.Matched)
                                            Finish(result);
                                        else
                                        {
                                            peakRms = 0;
                                            Volatile.Write(ref speechStarted, 0);
                                        }
                                    }
                                }
                                else
                                {
                                    var partial = ParsePartial(rec.PartialResult());
                                    if (!string.IsNullOrWhiteSpace(partial))
                                    {
                                        RaisePartial(partial);
                                        // Single-phrase verification: when ambient noise or speaker bleed keeps
                                        // Vosk's silence endpointer from firing, settle once a matching partial
                                        // stabilizes so the user does not sit until the 10 s timeout.
                                        if (singlePhrase)
                                        {
                                            var partialEval = Evaluate(partial, 1.0, timedOut: false);
                                            if (partialEval.Matched)
                                            {
                                                var normPartial = Normalize(partial);
                                                matchedPartialSameFrames = normPartial == lastMatchedPartial ? matchedPartialSameFrames + 1 : 1;
                                                lastMatchedPartial = normPartial;
                                                matchedPartialQuietFrames = !voiced ? matchedPartialQuietFrames + 1 : 0;
                                                bool completeMatch = partialEval.Score >= 0.99 && matchedPartialSameFrames >= 4;
                                                bool settledMatch = matchedPartialSameFrames >= 10 || matchedPartialQuietFrames >= 4;
                                                if (completeMatch || settledMatch)
                                                {
                                                    var (finalText, finalConf) = ParseResult(rec.FinalResult());
                                                    var finalEval = !string.IsNullOrWhiteSpace(finalText)
                                                        ? Evaluate(finalText, finalConf, timedOut: false)
                                                        : partialEval;
                                                    Finish(finalEval.Matched ? finalEval : partialEval);
                                                }
                                            }
                                            else
                                            {
                                                lastMatchedPartial = "";
                                                matchedPartialSameFrames = 0;
                                                matchedPartialQuietFrames = 0;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Log.Error(ex, "SpeechService: capture callback failed");
                            Finish(Evaluate("", 0, timedOut: true));
                        }
                    }

                    // Link the caller's token with a session-scoped source so the UI can stop us
                    // mid-capture (StopListening) no matter what token the caller passed.
                    _activeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    using var ctReg = _activeCts.Token.Register(() => Finish(Evaluate("", 0, timedOut: true)));

                    if (options.Timeout != Timeout.InfiniteTimeSpan)
                    {
                        timeoutCts = new CancellationTokenSource(options.Timeout);
                        timeoutCts.Token.Register(() =>
                        {
                            // On timeout, flush whatever Vosk has buffered as a last chance to match —
                            // but only under the recognizer lock and while the handle is still alive.
                            try
                            {
                                lock (recLock)
                                {
                                    if (Volatile.Read(ref done) != 0 || rec == null) { Finish(Evaluate("", 0, timedOut: true)); return; }
                                    var (text, conf) = ParseResult(rec.FinalResult());
                                    Finish(Evaluate(text, conf, timedOut: string.IsNullOrWhiteSpace(text)));
                                }
                            }
                            catch { Finish(Evaluate("", 0, timedOut: true)); }
                        });
                    }

                    // Onset deadline: if no speech has begun by then, end early as silence. Once a frame
                    // crosses the loudness threshold (speechStarted), this is a no-op and the hard cap rules.
                    if (options.OnsetTimeout is { } onset && onset != Timeout.InfiniteTimeSpan)
                    {
                        onsetCts = new CancellationTokenSource(onset);
                        onsetCts.Token.Register(() =>
                        {
                            if (Volatile.Read(ref speechStarted) != 0) return; // they began talking — let it run
                            Finish(Evaluate("", 0, timedOut: true));
                        });
                    }

                    // Already cancelled (a Stop/panic raced the setup): the registration above has
                    // finished the session, so never open the mic for it.
                    if (_activeCts.IsCancellationRequested) return await tcs.Task.ConfigureAwait(false);

                    IsListening = true;
                    // A phrase has its own timeouts; only the endless wake wait needs to hear that the mic is gone.
                    mic = isWakeWord ? _mic.Start(OnPcm, () => Finish(PhraseResult.NotAvailable)) : _mic.Start(OnPcm);

                    return await tcs.Task.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "SpeechService: session setup failed");
                    return PhraseResult.NotAvailable;
                }
                finally
                {
                    // IsListening flips false in the outer finally, together with the session guard:
                    // a caller waiting for "not listening" (the Graded Intake borrowing the mic from the
                    // wake word) used to open its own session in the gap and be refused as busy.
                    // Mark done so no in-flight/late callback enters the recognizer, stop the mic (ends
                    // DataAvailable delivery), THEN dispose the recognizer under the same lock its callers
                    // take — guaranteeing no native call races the free.
                    Interlocked.Exchange(ref done, 1);
                    try { mic?.Dispose(); } catch { }
                    lock (recLock)
                    {
                        try { rec?.Dispose(); } catch { }
                        rec = null;
                    }
                    try { timeoutCts?.Dispose(); } catch { }
                    try { onsetCts?.Dispose(); } catch { }
                    try { _activeCts?.Dispose(); } catch { }
                    _activeCts = null;
                    RaiseLevel(0);
                }
            }
            finally
            {
                IsListening = false;
                Interlocked.Exchange(ref _sessionActive, 0);
            }
        }

        internal static double ScoreTranscript(
            string normalizedTarget, string[] targetWords, IReadOnlyList<string>? wakeTargets, bool singlePhrase, string heard)
        {
            var score = Similarity(normalizedTarget, heard);
            if (string.IsNullOrEmpty(heard)) return score;
            var hh = heard.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (wakeTargets != null)
            {
                // Wake spotting: match against phonetic variants of the wake word (ExpandWakeVariants)
                // and their leading tokens so one-breath "hey bambi <command>" clears the wake gate.
                foreach (var wt in wakeTargets)
                {
                    score = Math.Max(score, Similarity(wt, heard));
                    var tn = wt.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                    if (hh.Length > tn)
                        score = Math.Max(score, Similarity(wt, string.Join(' ', hh.Take(tn))));
                }
            }
            else if (singlePhrase && targetWords.Length >= 2 && hh.Length > targetWords.Length)
            {
                // Single-phrase verification: repeating the phrase or trailing filler/unk tokens
                // inside one window must not drag an already-spoken phrase below threshold.
                int n = targetWords.Length;
                for (int i = 0; i <= hh.Length - n; i++)
                    score = Math.Max(score, Similarity(normalizedTarget, string.Join(' ', hh.Skip(i).Take(n))));
            }
            return score;
        }

        /// <summary>
        /// Fallback wake-word calibration using the active Vosk engine when optional sherpa-kws
        /// ONNX weights are not installed: records utterances of the wake phrase, verifies Vosk
        /// recognition against expanded wake variants, and tunes <c>SpeechLoudnessThreshold</c>
        /// from the user's real voice level vs room floor.
        /// </summary>
        public async Task<(double? LoudnessThreshold, int Caught, int Total, string Message)> CalibrateWakeWithVoskAsync(
            IEnumerable<string> wakeWords, bool highPass, IProgress<(bool Analyze, int Captured)>? progress,
            CancellationToken ct, int target = 5)
        {
            if (_disposed) return (null, 0, 0, Loc.Get("she_wake_cal_no_model"));
            if (!_mic.HasDevice) return (null, 0, 0, Loc.Get("she_wake_cal_no_mic"));
            EnsureModel();
            if (_model == null) return (null, 0, 0, Loc.Get("she_wake_cal_no_model"));
            if (Interlocked.CompareExchange(ref _sessionActive, 1, 0) != 0)
                return (null, 0, 0, Loc.Get("she_wake_cal_busy"));

            try
            {
                var rawWords = wakeWords?.Where(w => !string.IsNullOrWhiteSpace(w)).Select(Normalize).Where(w => w.Length > 0).Distinct().ToList()
                    ?? new List<string>();
                if (rawWords.Count == 0) rawWords.Add("hey bambi");
                var expanded = VoiceInputRules.ExpandWakeVariants(rawWords).Select(Normalize).Where(w => w.Length > 0).Distinct().ToList();
                var primaryTarget = rawWords[0];
                var targetWords = primaryTarget.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var matchThreshold = SettingDouble("SpeechWakeMatchThreshold", 0.6);

                var says = new List<(byte[] Pcm, double PeakRms)>();
                var cur = new List<byte>();
                var preRoll = new Queue<byte[]>();
                int preRollBytes = 0;
                const int maxPreRollBytes = SampleRate * 2 * 4 / 5; // 0.8 s
                var hpf = highPass ? new HighPassFilter(SampleRate) : null;
                double floor = double.MaxValue, curPeak = 0;
                int seeded = 0, silentMs = 0, heldBytes = 0;
                bool speaking = false;
                var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var cap = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cap.CancelAfter(TimeSpan.FromSeconds(40));
                _activeCts = cap;
                IDisposable? capture = null;
                var starting = new object();

                void ReleaseMic()
                {
                    try { Interlocked.Exchange(ref capture, null)?.Dispose(); } catch { }
                    IsListening = false;
                }

                using var reg = cap.Token.Register(() => { lock (starting) { done.TrySetResult(false); ReleaseMic(); } });
                try
                {
                    lock (starting)
                    {
                        if (!done.Task.IsCompleted)
                        {
                            capture = _mic.Start((buffer, count) =>
                            {
                                lock (says)
                                {
                                    if (done.Task.IsCompleted || count < 2) return;
                                    var chunk = new byte[count];
                                    Buffer.BlockCopy(buffer, 0, chunk, 0, count);
                                    hpf?.ProcessPcm16(chunk, count);
                                    double rms = Rms(chunk, count);
                                    int samples = count / 2;
                                    if (seeded < 4800)
                                    {
                                        floor = Math.Min(floor, rms);
                                        seeded += samples;
                                        preRoll.Enqueue(chunk);
                                        preRollBytes += count;
                                        while (preRollBytes > maxPreRollBytes && preRoll.Count > 1) preRollBytes -= preRoll.Dequeue().Length;
                                        if (seeded >= 4800) floor = Math.Clamp(floor, 0.0005, 0.05);
                                        return;
                                    }
                                    if (!speaking) floor = Math.Min(floor * 1.02 + 1e-5, Math.Max(floor, rms));
                                    if (rms < floor * 1.5) floor = 0.9 * floor + 0.1 * rms;
                                    double onset = Math.Clamp(floor * 4, 0.006, 0.08);
                                    if (!speaking)
                                    {
                                        if (rms < onset)
                                        {
                                            preRoll.Enqueue(chunk);
                                            preRollBytes += count;
                                            while (preRollBytes > maxPreRollBytes && preRoll.Count > 1) preRollBytes -= preRoll.Dequeue().Length;
                                            return;
                                        }
                                        speaking = true;
                                        silentMs = 0;
                                        curPeak = rms;
                                        cur.Clear();
                                        while (preRoll.Count > 0) cur.AddRange(preRoll.Dequeue());
                                        preRollBytes = 0;
                                        heldBytes = cur.Count;
                                    }
                                    curPeak = Math.Max(curPeak, rms);
                                    cur.AddRange(chunk);
                                    silentMs = rms < onset * 0.6 ? silentMs + samples / 16 : 0;
                                    int spokenMs = (cur.Count - heldBytes) / 32;
                                    if (silentMs < 480 && spokenMs < 2500) return;
                                    speaking = false;
                                    if (spokenMs - silentMs >= 250)
                                    {
                                        says.Add((cur.ToArray(), curPeak));
                                        progress?.Report((false, says.Count));
                                    }
                                    if (says.Count >= target) done.TrySetResult(true);
                                }
                            });
                            if (capture != null) IsListening = true;
                        }
                    }

                    await done.Task.ConfigureAwait(false);
                    ReleaseMic();
                    lock (says) done.TrySetResult(false);
                    if (ct.IsCancellationRequested) return (null, 0, says.Count, Loc.Get("she_wake_cal_cancelled"));
                    if (says.Count < 2) return (null, 0, says.Count, Loc.GetF("she_wake_cal_few_heard", says.Count));

                    progress?.Report((true, says.Count));
                    int caught = 0;
                    var caughtPeaks = new List<double>();
                    await Task.Run(() =>
                    {
                        var tailSilence = new byte[SampleRate]; // 0.5 s trailing silence to flush Vosk
                        foreach (var (pcm, peak) in says)
                        {
                            if (ct.IsCancellationRequested) break;
                            using var rec = BuildRecognizer(expanded);
                            rec.SetWords(true);
                            bool matched = false;
                            for (int off = 0; off < pcm.Length; off += 1600)
                            {
                                int n = Math.Min(1600, pcm.Length - off);
                                var slice = new byte[n];
                                Buffer.BlockCopy(pcm, off, slice, 0, n);
                                if (rec.AcceptWaveform(slice, n))
                                {
                                    var (text, _) = ParseResult(rec.Result());
                                    if (!string.IsNullOrWhiteSpace(text)
                                        && ScoreTranscript(primaryTarget, targetWords, expanded, false, Normalize(text)) >= matchThreshold)
                                    { matched = true; break; }
                                }
                            }
                            if (!matched)
                            {
                                rec.AcceptWaveform(tailSilence, tailSilence.Length);
                                var (text, _) = ParseResult(rec.FinalResult());
                                if (!string.IsNullOrWhiteSpace(text)
                                    && ScoreTranscript(primaryTarget, targetWords, expanded, false, Normalize(text)) >= matchThreshold)
                                    matched = true;
                            }
                            if (matched) { caught++; caughtPeaks.Add(peak); }
                        }
                    }).ConfigureAwait(false);

                    if (ct.IsCancellationRequested) return (null, caught, says.Count, Loc.Get("she_wake_cal_cancelled"));
                    if (caught < 2) return (null, caught, says.Count, Loc.GetF("she_wake_cal_few_caught", caught, says.Count));

                    double quietFloor = floor < double.MaxValue ? floor : 0.004;
                    double minSpoken = caughtPeaks.Min();
                    double recommended = Math.Clamp(Math.Max(quietFloor * 2.5, minSpoken * 0.35), 0.004, 0.045);
                    int sensPct = (int)Math.Round(VoiceInputRules.ThresholdToSens(recommended));
                    return (recommended, caught, says.Count,
                        Loc.GetF("she_wake_cal_done_builtin", caught, says.Count, sensPct));
                }
                finally
                {
                    ReleaseMic();
                    _activeCts = null;
                }
            }
            finally
            {
                IsListening = false;
                Interlocked.Exchange(ref _sessionActive, 0);
            }
        }

        /// <summary>
        /// Build a grammar-constrained recognizer where possible. Out-of-vocabulary words make the
        /// grammar ctor throw, so fall back to a free recognizer and lean on fuzzy scoring.
        /// </summary>
        private VoskRecognizer BuildRecognizer(IReadOnlyList<string> phrases)
        {
            var cleaned = phrases.Select(Normalize).Where(p => p.Length > 0).Distinct().ToList();
            if (cleaned.Count > 0)
            {
                try
                {
                    var grammar = new JArray();
                    foreach (var p in cleaned) grammar.Add(p);
                    grammar.Add("[unk]"); // lets Vosk emit "unknown" instead of forcing a wrong match
                    return new VoskRecognizer(_model, SampleRate, grammar.ToString(Newtonsoft.Json.Formatting.None));
                }
                catch (Exception ex)
                {
                    Log.Information(ex, "SpeechService: grammar recognizer failed, using free recognizer");
                }
            }
            return new VoskRecognizer(_model, SampleRate);
        }

        private void RaisePartial(string text)
        {
            try { PartialTranscript?.Invoke(this, text); } catch { }
        }

        private void RaiseLevel(double level)
        {
            try { LevelChanged?.Invoke(this, Math.Clamp(level, 0, 1)); } catch { }
        }

        // --- result parsing -------------------------------------------------

        internal static (string text, double conf) ParseResult(string json)
        {
            try
            {
                var o = JObject.Parse(json);
                var text = (string?)o["text"] ?? "";
                double conf = 0;
                if (o["result"] is JArray words && words.Count > 0)
                {
                    double sum = 0; int n = 0;
                    foreach (var w in words)
                    {
                        var c = (double?)w["conf"];
                        if (c.HasValue) { sum += c.Value; n++; }
                    }
                    if (n > 0) conf = sum / n;
                }
                return (text, conf);
            }
            catch { return ("", 0); }
        }

        private static string ParsePartial(string json)
        {
            try { return (string?)JObject.Parse(json)["partial"] ?? ""; }
            catch { return ""; }
        }

        // --- scoring --------------------------------------------------------

        /// <summary>Lowercase, strip punctuation, collapse whitespace — so scoring compares words, not noise.</summary>
        public static string Normalize(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (var ch in s.Trim().ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(ch)) sb.Append(ch);
                else if (char.IsWhiteSpace(ch) || ch == '-' || ch == '\'') sb.Append(' ');
            }
            return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }

        /// <summary>
        /// Word-level normalized similarity (0..1): 1 minus word edit distance over the longer phrase.
        /// Robust to a dropped/extra word, which is exactly how "repeat after me" misses look.
        /// </summary>
        public static double Similarity(string target, string heard)
        {
            if (target.Length == 0) return heard.Length == 0 ? 1 : 0;
            if (heard.Length == 0) return 0;
            var a = target.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var b = heard.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (a.Length == 0) return b.Length == 0 ? 1 : 0;
            // Costs are scaled x2 so an "[unk]" substitution can cost half a word (see
            // WordEditDistance). Denominator scales to match, keeping the ratio identical
            // to the old integer distance for phrases with no unknown words.
            int dist = WordEditDistance(a, b);
            double wordSim = 1.0 - (double)dist / (2.0 * Math.Max(a.Length, b.Length));
            return Math.Clamp(wordSim, 0, 1);
        }

        private static int WordEditDistance(string[] a, string[] b)
        {
            // All costs scaled x2: match=0, real substitution/indel=2. A heard "[unk]"
            // token (Vosk's out-of-vocabulary marker, normalized to "unk") substitutes for
            // any target word at HALF cost (1). This forgives kink/OOV words like "cockslut"
            // or "gooning" that the small model can't recognize, without letting a fully
            // mumbled all-"unk" transcript pass the match threshold (#505).
            var prev = new int[b.Length + 1];
            var cur = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) prev[j] = j * 2;
            for (int i = 1; i <= a.Length; i++)
            {
                cur[0] = i * 2;
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost;
                    if (a[i - 1] == b[j - 1]) cost = 0;
                    else if (b[j - 1] == "unk") cost = 1;   // out-of-vocab word heard: half penalty
                    else cost = 2;
                    cur[j] = Math.Min(Math.Min(prev[j] + 2, cur[j - 1] + 2), prev[j - 1] + cost);
                }
                (prev, cur) = (cur, prev);
            }
            return prev[b.Length];
        }

        internal static double Rms(byte[] buffer, int bytes)
        {
            if (bytes < 2) return 0;
            long samples = bytes / 2;
            double sumSq = 0;
            for (int i = 0; i + 1 < bytes; i += 2)
            {
                short s = (short)(buffer[i] | (buffer[i + 1] << 8));
                double v = s / 32768.0;
                sumSq += v * v;
            }
            return Math.Sqrt(sumSq / samples);
        }

        // --- settings access (kept defensive; settings may add these keys later) ---

        private static double SettingDouble(string name, double fallback)
        {
            try
            {
                var p = CoreSettings.Current.GetType().GetProperty(name);
                if (p?.GetValue(CoreSettings.Current) is double d && d > 0) return d;
            }
            catch { }
            return fallback;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _model?.Dispose(); } catch { }
            _model = null;
        }
    }
}
