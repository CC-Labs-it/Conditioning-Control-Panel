using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Content;
using ConditioningControlPanel.Services.Quiz;
using ConditioningControlPanel.Services.Quiz.Microphone;
using ConditioningControlPanel.Services.Speech;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    /// <summary>
    /// The intake page's file, media and mic requests (WPF IntakeHostService.cs OnLoomSave /
    /// OnSaveSpiralImage / ServeRemoteBatch / RequestAudioPack and IntakeHostService.Speech.cs).
    /// Every rule is Core: <see cref="DtrhLoomStore"/> (slug whitelist, cap, GIF magic),
    /// <see cref="IntakeRun.SaveSpiralImage"/> (PNG magic, name built host-side),
    /// <see cref="IntakeRun.RemoteStills"/> and <see cref="IntakeSpeechPolicy"/>.
    /// </summary>
    internal sealed partial class IntakeHostWindow
    {
        /// <summary>WPF SpiralImageFolder: beside the user data, not the Loom rack's Spirals folder.</summary>
        internal string SpiralImageFolder { get; init; } = Path.Combine(CorePaths.UserData, "intake_spirals");

        /// <summary>The engine the say-it beat listens through (the head's Vosk engine; tests swap it).</summary>
        internal Func<SpeechEngine?> Speech { get; init; } = () => Platform.PulseMicSource.Speech;

        // ---------------- loom-save / intake-save-image ----------------

        private void OnLoomSave(JObject o)
        {
            try
            {
                var (ok, slug, error) = DtrhLoomStore.Save(
                    (string?)o["name"], (string?)o["gifBase64"], o["params"], (bool?)o["overwrite"] ?? false);
                Post(new { type = "loom-result", op = "save", ok, slug, error });
                if (ok) Log.Information("IntakeHostService: recap spiral kept as {Slug}", slug);
            }
            catch (Exception ex)
            {
                Log.Warning("IntakeHostService.OnLoomSave: {E}", ex.Message);
                Post(new { type = "loom-result", op = "save", ok = false, slug = (string?)null, error = "io-failed" });
            }
        }

        internal static object SaveSpiralImage(JObject o, string folder)
        {
            var (path, error) = IntakeRun.SaveSpiralImage(o, folder, DateTime.Now);
            return new { type = "intake-save-image-result", ok = error == null, path, error };
        }

        // ---------------- need-remote ----------------

        private int _remoteFetchInFlight;   // single-flight; the page re-asks after every reply

        /// <summary>Test seam: the batch source (WPF FypOnlineCoordinator "intake" tenant, stills only).</summary>
        internal Func<Task<(System.Collections.Generic.List<Services.Fyp.FypAssetManifest.Entry> Entries, string? Error)>> FetchRemote { get; init; }
            = () => IntakeRun.RemoteCoordinator().FetchBatchAsync(CancellationToken.None);

        internal async Task ServeRemoteBatchAsync()
        {
            if (!IntakeRun.RemoteMediaEnabled(CoreSettings.Current)) return;
            if (Interlocked.CompareExchange(ref _remoteFetchInFlight, 1, 0) != 0) return;
            try
            {
                var (entries, error) = await FetchRemote().ConfigureAwait(false);
                var urls = IntakeRun.RemoteStills(entries);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_closed) return;   // intake closed while fetching
                    if (urls.Count > 0) Post(new { type = "assets-append", images = urls });
                    // Sent either way: it clears the page's in-flight latch.
                    Post(new { type = "online-status", ok = error == null, error, added = urls.Count });
                });
                if (urls.Count > 0) Log.Information("IntakeHost: appended {N} remote stills", urls.Count);
            }
            catch (Exception ex) { Log.Warning("IntakeHost: remote batch failed: {E}", ex.Message); }
            finally { Interlocked.Exchange(ref _remoteFetchInFlight, 0); }
        }

        private bool _closed;

        // ---------------- audio-web pack ----------------

        /// <summary>WPF RequestAudioPack: kicked on open, never awaited, the outcome logged (bug #1032).</summary>
        internal static void RequestAudioPack(ReleaseContentService? svc)
        {
            try
            {
                if (svc == null) return;
                var task = svc.RequestPackAsync(ReleaseContentService.PackAudioWeb);
                if (task.IsCompletedSuccessfully && task.Result) return;
                _ = task.ContinueWith(t =>
                {
                    if (t.IsCompletedSuccessfully && t.Result) { Log.Information("IntakeHost: audio-web pack ready"); return; }
                    var reason = t.IsFaulted ? (t.Exception?.GetBaseException().Message ?? "faulted")
                        : t.IsCanceled ? "cancelled"
                        : CoreSettings.Current.OfflineMode ? "offline mode is on"
                        : "download or manifest fetch failed (see the ReleaseContentService lines above)";
                    if (svc.IsInstalled(ReleaseContentService.PackAudioWeb))
                        Log.Information("IntakeHost: audio-web refresh failed ({Reason}) - the installed clips still play", reason);
                    else
                        Log.Warning("IntakeHost: audio-web pack unavailable ({Reason}) - this run has no recorded VO or music and "
                            + "falls back to the in-page synth sfx", reason);
                }, TaskScheduler.Default);
            }
            catch (Exception ex) { Log.Debug("IntakeHost: audio-web request failed: {E}", ex.Message); }
        }

        // ---------------- panic (WPF GameSurfaces 'intake' -> CloseActive -> DisposeAll) ----------------

        private static readonly System.Collections.Generic.List<IntakeHostWindow> OpenWindows = new();

        internal static IntakeHostWindow[] Snapshot() { lock (OpenWindows) return OpenWindows.ToArray(); }

        /// <summary>PanicSurfaces 'intake' screen probe (WPF AnyGameSurfaceOwnsTheScreen).</summary>
        internal static bool IsAnyOpen() { lock (OpenWindows) return OpenWindows.Count > 0; }

        /// <summary>WPF IntakeHostService.IsInFront: the open intake that is the active window, else null.</summary>
        internal static IntakeHostWindow? InFront() { lock (OpenWindows) return OpenWindows.FirstOrDefault(w => w.IsActive); }

        /// <summary>WPF IntakeHostService.IsReady: the page said ready and is not on its way out. A booting
        /// page never keeps an Escape (PanicPolicy frontGameReady, main 251b60807).</summary>
        internal bool KeptEscapeReady => _pageReady && !Run.Exiting && !_closed;

        /// <summary>WPF IntakeHostService.PostKeptEscape: the Escape the panel kept as the intake's pause
        /// (owner 2026-10-12; the page plays it once through intake's host-escape.js) and the keyboard back.</summary>
        internal void PostKeptEscape()
        {
            try
            {
                Post(new { type = "kept-escape" });   // WPF CaucusHostService.KeptEscapeType
                FocusIntakePage();
            }
            catch (Exception ex) { Log.Debug("IntakeHost: kept Escape post failed: {E}", ex.Message); }
        }

        /// <summary>WPF ChaosWebViewHost.FocusWeb (cs:881-889): activate the window, then the native page takes the
        /// keyboard (the WebHost UserControl itself is not focusable). WPF calls it on the kept Escape, on the page's
        /// ready (IntakeHostService.cs:340) and after ducking the panel (:283).</summary>
        private void FocusIntakePage()
        {
            Activate();
            if (FocusPageForTests != null) FocusPageForTests(Web); else Web.FocusPage();
        }

        /// <summary>Test seam: observes the page-focus hand-back (headless has no native page to focus).</summary>
        internal static Action<WebHost>? FocusPageForTests;

        /// <summary>The panic key's first step, before anything aborts the capture: cancel each say-it loop so
        /// an aborted listen is never read as silence and the mic never reopens. The page is told "stopped",
        /// because a rung that keeps the intake open (palette Escape, lock-card dismiss) would leave it
        /// showing "listening".</summary>
        internal static void StopMicsForPanic()
        {
            foreach (var w in Snapshot()) w.ReleaseSpeechMic("panic", notifyPage: true);
        }

        /// <summary>Panic closes the intake like WPF's GameSurfaces close pass. True when one was up
        /// (the panic key then skips the exit ladder, as WPF does while a game owns the screen).</summary>
        internal static bool CloseAllForPanic()
        {
            var open = Snapshot();
            foreach (var w in open)
            {
                w.ReleaseSpeechMic("panic", notifyPage: false);
                try { w.Close(); } catch (Exception ex) { Log.Warning("PANIC: closing intake failed: {E}", ex.Message); }
            }
            return open.Length > 0;
        }

        // ---------------- speech bridge (WPF IntakeHostService.Speech.cs) ----------------

        private readonly object _speechGate = new();
        private CancellationTokenSource? _speechCts;
        private int _speechId;

        private object SpeechCaps()
        {
            var reason = SpeechUnavailability(countMicHeld: MainShellWindow.Current?.UserDrivenVoiceArmed != true);
            return new { bridge = true, available = reason == null, reason };
        }

        internal IntakeMicBorrow MicBorrow { get; init; } = new(
            () => MainShellWindow.Current?.UserDrivenVoiceArmed == true,
            () => Dispatcher.UIThread.Post(() => MainShellWindow.Current?.StopVoiceInput()),
            () => Dispatcher.UIThread.Post(() => MainShellWindow.Current?.RefreshVoiceInputModes()));

        private async Task WaitForBorrowedMicAsync(CancellationToken ct)
        {
            // Drain the posted stand-down before waiting for the capture to release.
            await Dispatcher.UIThread.InvokeAsync(() => { });
            for (int waited = 0; waited < 600 && Speech()?.IsListening == true; waited += 25)
                await Task.Delay(25, ct).ConfigureAwait(false);
        }

        private void ReleaseSpeechMic(string why, bool notifyPage = false)
        {
            StopSpeechBridge(why, notifyPage);
            MicBorrow.ReturnAll();
        }

        private string? SpeechUnavailability(bool countMicHeld = true)
        {
            try
            {
                var speech = Speech();
                var model = speech == null ? SpeechModelStatus.NoModelFound
                          : (speech.IsAvailable ? SpeechModelStatus.Ok : speech.ModelStatus);
                return IntakeSpeechPolicy.Unavailability(CoreSettings.Current.MicConsentGiven,
                    CoreSpeech.HasCaptureDevice, model, countMicHeld && speech?.IsListening == true);
            }
            catch (Exception ex)
            {
                Log.Debug("IntakeHostService.speech: availability probe failed: {E}", ex.Message);
                return IntakeSpeechPolicy.ReasonError;
            }
        }

        private void OnSpeechStart(JObject o)
        {
            int id = (int?)o["id"] ?? 0;
            var phrase = ((string?)o["phrase"] ?? "").Trim();
            if (id <= 0 || phrase.Length == 0) { PostSpeechEvent(id, "unavailable", new { reason = IntakeSpeechPolicy.ReasonError }); return; }

            StopSpeechBridge("superseded", notifyPage: false);   // at most one loop ever touches the mic
            var reason = SpeechUnavailability(countMicHeld: false);
            if (reason != null)
            {
                Log.Information("IntakeHostService: speech-start #{Id} refused ({Reason})", id, reason);
                PostSpeechEvent(id, "unavailable", new { reason });
                return;
            }
            MicBorrow.Take(id);
            var cts = new CancellationTokenSource();
            lock (_speechGate) { _speechCts = cts; _speechId = id; }
            Log.Information("IntakeHostService: speech-start #{Id} ({Chars}-char target)", id, phrase.Length);
            _ = Task.Run(() => RunSpeechLoopAsync(id, phrase, cts.Token));
        }

        private void OnSpeechStop(JObject o)
        {
            int id = (int?)o["id"] ?? 0;
            lock (_speechGate) { if (id != 0 && id != _speechId) return; }   // a stale beat's cleanup
            StopSpeechBridge("page", notifyPage: true);
        }

        /// <summary>Cancel the listen loop, if any; idempotent. Closing the window calls it.</summary>
        internal void StopSpeechBridge(string why, bool notifyPage)
        {
            CancellationTokenSource? cts;
            int id;
            lock (_speechGate) { cts = _speechCts; id = _speechId; _speechCts = null; _speechId = 0; }
            if (cts == null) return;
            try { cts.Cancel(); } catch { }
            Log.Debug("IntakeHostService: speech #{Id} stopped ({Why})", id, why);
            if (notifyPage) PostSpeechEvent(id, "stopped", null);
        }

        private async Task RunSpeechLoopAsync(int id, string phrase, CancellationToken ct)
        {
            var speech = Speech();
            if (speech == null) { MicBorrow.Return(id); PostSpeechEvent(id, "unavailable", new { reason = IntakeSpeechPolicy.ReasonNoModel }); return; }

            string lastPartial = "";
            void OnPartial(object? _, string text)
            {
                if (string.IsNullOrWhiteSpace(text) || text == lastPartial) return;   // Vosk re-emits every buffer
                lastPartial = text;
                PostSpeechEvent(id, "partial", new { transcript = text });
            }

            int silent = 0, misses = 0, busyTries = 0;
            speech.PartialTranscript += OnPartial;
            try
            {
                var options = new RecognizeOptions { Timeout = TimeSpan.FromSeconds(10) };
                bool announced = false;
                while (!ct.IsCancellationRequested)
                {
                    if (MicBorrow.Take(id) || MicBorrow.IsOwed)
                        await WaitForBorrowedMicAsync(ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested) return;
                    var reason = SpeechUnavailability();
                    // A busy mic is usually the wake loop still closing its session: ask again,
                    // re-borrowing at the top of the loop, before telling the page (WPF e1075f389c).
                    if (IntakeSpeechPolicy.RetryBusy(reason, busyTries))
                    {
                        busyTries++;
                        try { await Task.Delay(IntakeSpeechPolicy.BusyRetryMs, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                        continue;
                    }
                    if (reason != null)
                    {
                        if (reason == IntakeSpeechPolicy.ReasonBusy)
                            Log.Information("IntakeHostService: speech #{Id} mic still busy after {N} tries", id, busyTries);
                        PostSpeechEvent(id, "unavailable", new { reason });
                        return;
                    }
                    if (!announced) { announced = true; PostSpeechEvent(id, "listening", null); }
                    lastPartial = "";

                    PhraseResult res;
                    try { res = await speech.RecognizePhraseAsync(phrase, options, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    if (ct.IsCancellationRequested) return;
                    if (res.Unavailable)
                    {
                        // The session guard refused us; usually the wake loop has not released it yet.
                        if (IntakeSpeechPolicy.RetryBusy(IntakeSpeechPolicy.ReasonBusy, busyTries))
                        {
                            busyTries++;
                            try { await Task.Delay(IntakeSpeechPolicy.BusyRetryMs, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                            continue;
                        }
                        Log.Information("IntakeHostService: speech #{Id} mic still busy after {N} tries", id, busyTries);
                        PostSpeechEvent(id, "unavailable", new { reason = IntakeSpeechPolicy.ReasonBusy });
                        return;
                    }
                    busyTries = 0;
                    Log.Information("IntakeHostService: speech #{Id} result matched={Matched} score={Score:0.00} loud={Loud} timedOut={TimedOut} chars={Chars}",
                        id, res.Matched, res.Score, res.LoudEnough, res.TimedOut, res.Transcript?.Length ?? 0);
                    if (res.Matched)
                    {
                        PostSpeechEvent(id, "final", new { matched = true, transcript = res.Transcript, score = res.Score, loudEnough = res.LoudEnough });
                        return;
                    }
                    if (res.TimedOut && string.IsNullOrWhiteSpace(res.Transcript))
                    {
                        silent++; misses = 0;
                        PostSpeechEvent(id, "silence", null);
                    }
                    else
                    {
                        misses++; silent = 0;
                        PostSpeechEvent(id, "final", new { matched = false, transcript = res.Transcript, score = res.Score, loudEnough = res.LoudEnough });
                        try { await Task.Delay(350, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                    }
                    if (IntakeSpeechPolicy.ShouldGoIdle(silent, misses)) { PostSpeechEvent(id, "idle", null); return; }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("IntakeHostService: speech #{Id} loop failed: {E}", id, ex.Message);
                PostSpeechEvent(id, "unavailable", new { reason = IntakeSpeechPolicy.ReasonError });
            }
            finally
            {
                speech.PartialTranscript -= OnPartial;
                MicBorrow.Return(id);
                CancellationTokenSource? mine = null;
                lock (_speechGate) { if (_speechId == id) { mine = _speechCts; _speechCts = null; _speechId = 0; } }
                try { mine?.Dispose(); } catch { }
            }
        }

        /// <summary>One <c>speech-event</c>, marshalled to the UI thread; dropped once the window is gone.</summary>
        private void PostSpeechEvent(int id, string kind, object? extra)
        {
            void Send()
            {
                if (_closed) return;
                var frame = new JObject { ["type"] = "speech-event", ["id"] = id, ["kind"] = kind };
                if (extra != null) frame.Merge(JObject.FromObject(extra));
                Post(frame);
            }
            if (Dispatcher.UIThread.CheckAccess()) Send();
            else Dispatcher.UIThread.Post(Send);
        }
    }
}
