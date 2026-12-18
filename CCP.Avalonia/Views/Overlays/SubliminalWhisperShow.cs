using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// The head half of WPF <c>SubliminalService.FlashPhrase</c> (:237), <c>TriggerBambiFreeze</c> (:329)
    /// and <c>PlayBambiReset</c> (:428): whisper (with ducking) first, the card
    /// <see cref="SubliminalWhisper.HapticLeadMs"/> + <see cref="SubliminalWhisper.VisualAfterHapticMs"/>
    /// later, and a Reset after a Freeze. Which clip, how loud and when come from Core
    /// <see cref="SubliminalWhisper"/>; this class only plays and draws.
    ///
    /// <para>Haptics through <see cref="CoreHaptics"/> as WPF: HapticLeadMs after the whisper, or
    /// straight away and the card after <c>SubliminalAnticipationMs</c> when nothing is whispered
    /// (TriggerSubliminalWithHapticPattern :563).</para>
    /// <para>A new whisper cuts the previous one, and <see cref="StopAll"/> (Stop, tray Stop everything)
    /// silences one mid-play and drops a card still waiting behind it (WPF StopAudio + the
    /// ShowSubliminalVisuals arrival guard). An audible whisper holds the bark floor for its length
    /// (WPF SubliminalService :543 MarkWhisperAudio). Video Freeze defers Reset until playback ends.</para>
    /// </summary>
    internal static class SubliminalWhisperShow
    {
        private static readonly Random Rng = new();
        private static Action? _stopWhisper;
        private static bool _deferredReset;
        private static int _gen;   // bumped by StopAll: anything scheduled before it is stale
        // WPF SubliminalService.cs:78,196,623: a custom (AI command / enhancement) card carries the owner it was
        // dispatched under; StopOneShots retires that owner without stopping ambient playback, the rule Speak uses.
        private static object _oneShotOwner = new();
        private static readonly object OneShotGate = new();
        // Bubble AudioPayload one-shot whisper (WPF EffectPayload.cs:296-308): owns its audio, pending timers and
        // cards under its own token so BubblePayloadHost.Stop() or panic tears them down without touching ambient playback.
        private static object _bubbleWhisperOwner = new();
        private static int _bubbleWhisperGen;
        private static Action? _stopBubbleWhisper;
        private static readonly object ClipGate = new();

        /// <summary>WPF <c>_audioPath</c>: BaseDirectory/Resources/sub_audio.</summary>
        internal static bool HasRecordedVoice(string text) => FindRecordedVoice(text) != null;

        private static string? FindRecordedVoice(string text) => SubliminalWhisper.FindLinkedAudio(text,
            SubliminalWhisper.ModAudioDir(App.Mods?.ActiveMod?.InstalledPath), SubAudioDir, App.Mods?.ActiveModId);

        internal static string SubAudioDir => Path.Combine(AppContext.BaseDirectory, "Resources", "sub_audio");

        /// <summary>Test seams: the card, and the clock every delay runs on.</summary>
        private static readonly Action<string> DefaultDrawNow = text => Present(text, null);
        private static readonly Action<string> DefaultDraw = text =>
        {
            var gen = Volatile.Read(ref _gen);
            Dispatcher.UIThread.Post(() => { if (Volatile.Read(ref _gen) == gen) DrawNow(text); });
        };
        private static readonly Action<string> DefaultDrawRested = _ =>
        {
            var gen = Volatile.Read(ref _gen);
            Dispatcher.UIThread.Post(() => { if (Volatile.Read(ref _gen) == gen) SubliminalOverlay.Rested(); });
        };
        internal static Action<string> DrawNow = DefaultDrawNow;
        internal static Action<string> Draw = DefaultDraw;
        /// <summary>The card's rested twin (Afterglow runs alone): no card, the show still counts.</summary>
        internal static Action<string> DrawRested = DefaultDrawRested;
        /// <summary>The AI command's card (WPF FlashSubliminalCustom) may carry its own opacity.</summary>
        internal static Action<string, int?> DrawWithOpacity = (text, opacity) =>
            PostOneShot(() => { if (opacity == null) DrawNow(text); else Present(text, opacity); });

        // WPF SubliminalService.cs:612-620: Stop, or retiring the owner, drops arrivals waiting on the UI queue too.
        private static void PostOneShot(Action draw)
        {
            var gen = Volatile.Read(ref _gen);
            var owner = Volatile.Read(ref _oneShotOwner);
            Dispatcher.UIThread.Post(() =>
            {
                if (Volatile.Read(ref _gen) != gen || !ReferenceEquals(owner, Volatile.Read(ref _oneShotOwner))) return;
                SubliminalOverlay.WithOwner(owner, draw);
            });
        }

        // Speak uses the one-shot generation, independently of ambient subliminals.
        private static object _speakOwner = new();
        internal static void DrawSpeak(string text)
        {
            var owner = Volatile.Read(ref _speakOwner);
            var gen = Volatile.Read(ref _gen);
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(owner, Volatile.Read(ref _speakOwner)) || gen != Volatile.Read(ref _gen)) return;
                SubliminalOverlay.WithOwner(owner, () => DrawNow(text));
            });
        }
        internal static void StopSpeak()
        {
            var owner = Interlocked.Exchange(ref _speakOwner, new object());
            if (Dispatcher.UIThread.CheckAccess()) SubliminalOverlay.CloseOwned(owner);
            else Dispatcher.UIThread.Post(() => SubliminalOverlay.CloseOwned(owner));
        }

        internal static Action<string, int?, int?> DrawWithDuration = (text, opacity, duration) =>
            PostOneShot(() => Present(text, opacity, duration));

        /// <summary>WPF FlashSubliminalCustom fadeInMs/fadeOutMs (SubliminalService.cs:311): a card with its own fades.</summary>
        internal static Action<string, int?, int?, int?, int?> DrawWithFades = (text, opacity, duration, fadeIn, fadeOut) =>
            PostOneShot(() => Present(text, opacity, duration, fadeIn, fadeOut));

        private static void Present(string text, int? opacity, int? duration = null, int? fadeIn = null, int? fadeOut = null)
        {
            if ((global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is { } host)
                SubliminalOverlay.Show(host, text, opacity, duration, fadeIn, fadeOut);
        }

        internal static Action<int, Action> After = (ms, then) => _ = Task.Delay(ms).ContinueWith(_ =>
        {
            try { then(); }
            catch (Exception ex) { Log.Debug("Subliminal: delayed step failed: {E}", ex.Message); }
        }, TaskScheduler.Default);
        internal static Func<double> Roll = () => { lock (Rng) return Rng.NextDouble(); };

        /// <summary>EMI Desk moments; a test swaps it.</summary>
        internal static Action<string> EmiMoment = moment => Windows.EmiDesk.EmiDeskService.Instance.Fire(moment, null);

        /// <summary>Core's run-state hook (WPF SubliminalService.OnRunStateChanged :134): starting fires the
        /// EMI Desk moment (MOMENTS 4.B, :138); stopping tears down every card and the whisper.</summary>
        internal static void RunStateChanged(bool running)
        {
            if (running)
            {
                try { EmiMoment("subliminalsStarted"); } catch (Exception ex) { Log.Debug("Subliminal: EMI moment failed: {E}", ex.Message); }
                return;
            }
            StopAll();
            Dispatcher.UIThread.Post(SubliminalOverlay.CloseAll);
        }

        /// <summary>WPF TearDownSurfaces: silence the whisper and retire every pending card/Reset.</summary>
        internal static void StopAll()
        {
            object bubbleOwner;
            Action? stopWhisper;
            lock (ClipGate)
            {
                _deferredReset = false;
                Interlocked.Increment(ref _gen);
                Interlocked.Increment(ref _bubbleWhisperGen);
                bubbleOwner = Interlocked.Exchange(ref _bubbleWhisperOwner, new object());
                Interlocked.Exchange(ref _stopBubbleWhisper, null);
                stopWhisper = Interlocked.Exchange(ref _stopWhisper, null);
            }
            stopWhisper?.Invoke();
            if (Dispatcher.UIThread.CheckAccess()) SubliminalOverlay.CloseOwned(bubbleOwner);
            else Dispatcher.UIThread.Post(() => SubliminalOverlay.CloseOwned(bubbleOwner));
        }

        /// <summary>Row B88: the panic fallback's whisper step, for a frozen window thread: the audio half of
        /// <see cref="StopAll"/> (retire pending whispers, stop the playing clip), never a window. The card close and the
        /// bubble owner swap stay with the panic pass, which runs StopAll when the window's thread is back.</summary>
        internal static void StopWhisperAudioForPanic()
        {
            Action? stopWhisper, stopBubble;
            lock (ClipGate)
            {
                Interlocked.Increment(ref _gen);
                Interlocked.Increment(ref _bubbleWhisperGen);
                stopBubble = Interlocked.Exchange(ref _stopBubbleWhisper, null);
                stopWhisper = Interlocked.Exchange(ref _stopWhisper, null);
            }
            stopWhisper?.Invoke();
            if (stopBubble != null && !ReferenceEquals(stopBubble, stopWhisper)) stopBubble();
        }

        /// <summary>Bubble AudioPayload one-shot whisper (WPF EffectPayload.cs:296-308): reuses the subliminal
        /// whisper+card flow under its own owner so <see cref="StopBubbleWhisper"/> tears down only this one-shot.</summary>
        internal static void BubbleWhisper(string text, Visual? host = null)
        {
            var owner = Volatile.Read(ref _bubbleWhisperOwner);
            var gen = Volatile.Read(ref _gen);
            var bubbleGen = Volatile.Read(ref _bubbleWhisperGen);
            bool Alive() => Volatile.Read(ref _gen) == gen
                && Volatile.Read(ref _bubbleWhisperGen) == bubbleGen
                && ReferenceEquals(owner, Volatile.Read(ref _bubbleWhisperOwner));
            void LaterOwned(int ms, Action then) => After(ms, () =>
            {
                void Run()
                {
                    try { if (Alive()) then(); }
                    catch (Exception ex) { Log.Debug("Subliminal: bubble whisper step failed: {E}", ex.Message); }
                }
                if (Dispatcher.UIThread.CheckAccess()) Run();
                else Dispatcher.UIThread.Post(Run);
            });
            void DrawOwned(string phrase, bool restCard)
            {
                if (!Alive() || host is TopLevel { PlatformImpl: null }) return;
                if (restCard)
                {
                    if (!ReferenceEquals(DrawRested, DefaultDrawRested)) { DrawRested(phrase); return; }
                    Dispatcher.UIThread.Post(() => { if (Alive()) SubliminalOverlay.Rested(); });
                    return;
                }
                if (!ReferenceEquals(Draw, DefaultDraw)) { Draw(phrase); return; }
                Dispatcher.UIThread.Post(() =>
                {
                    if (!Alive() || host is TopLevel { PlatformImpl: null }) return;
                    SubliminalOverlay.WithOwner(owner, () =>
                    {
                        if (!ReferenceEquals(DrawNow, DefaultDrawNow) || host == null) DrawNow(phrase);
                        else SubliminalOverlay.Show(host, phrase);
                    });
                });
            }
            void HapticThenDrawOwned(string phrase, bool restCard)
            {
                if (!Alive()) return;
                var haptics = CoreHaptics.Service;
                _ = haptics?.TriggerSubliminalPatternAsync(phrase);
                var anticipationMs = haptics?.SubliminalAnticipationMs ?? 0;
                if (anticipationMs > 0) LaterOwned(anticipationMs, () => DrawOwned(phrase, restCard));
                else DrawOwned(phrase, restCard);
            }

            // WPF EffectPayloadFiring.cs:166 Audio() is FlashSubliminal() (restCard false): the card always
            // shows, even while Super Afterglow runs alone; the word still leaves its ghost.
            const bool rest = false;
            AfterglowLineOverlay.WordShown(text);
            if (PlayLinkedClip(text, bubbleOwned: true, alive: Alive))
            {
                LaterOwned(SubliminalWhisper.HapticLeadMs, () =>
                {
                    _ = CoreHaptics.Service?.TriggerSubliminalPatternAsync(text);
                    LaterOwned(SubliminalWhisper.VisualAfterHapticMs, () => DrawOwned(text, rest));
                });
                if (Alive() && SubliminalWhisper.IsFreezePhrase(text) && SubliminalWhisper.ResetFollows(Roll()))
                {
                    int delay;
                    lock (Rng) delay = SubliminalWhisper.ResetDelayMs(Rng);
                    LaterOwned(delay, () =>
                    {
                        var resetText = App.Mods?.GetResetTriggerText() ?? "Reset";
                        if (PlayLinkedClip(resetText, bubbleOwned: true, alive: Alive))
                        {
                            LaterOwned(SubliminalWhisper.HapticLeadMs, () =>
                            {
                                _ = CoreHaptics.Service?.TriggerSubliminalPatternAsync(resetText);
                                LaterOwned(SubliminalWhisper.VisualAfterHapticMs, () => DrawOwned(resetText, false));
                            });
                        }
                        else if (Alive()) HapticThenDrawOwned(resetText, false);
                        Log.Debug("Bambi Reset triggered after bubble whisper Freeze");
                    });
                }
                CoreProgression.AddXP(20, "Subliminal");
            }
            else if (Alive())
            {
                HapticThenDrawOwned(text, rest);
                CoreProgression.AddXP(10, "Subliminal");
            }
        }

        /// <summary>Retire any active bubble whisper clip, pending timers and cards without stopping ambient playback.</summary>
        internal static void StopBubbleWhisper()
        {
            object owner;
            Action? stop;
            lock (ClipGate)
            {
                Interlocked.Increment(ref _bubbleWhisperGen);
                owner = Interlocked.Exchange(ref _bubbleWhisperOwner, new object());
                stop = Interlocked.Exchange(ref _stopBubbleWhisper, null);
                if (stop != null) Interlocked.CompareExchange(ref _stopWhisper, null, stop);
            }
            stop?.Invoke();
            if (Dispatcher.UIThread.CheckAccess()) SubliminalOverlay.CloseOwned(owner);
            else Dispatcher.UIThread.Post(() => SubliminalOverlay.CloseOwned(owner));
        }

        // WPF SubliminalService.cs:196: retire custom arrivals without stopping ambient playback.
        internal static void StopOneShots()
        {
            object owner;
            lock (OneShotGate) owner = Interlocked.Exchange(ref _oneShotOwner, new object());
            if (Dispatcher.UIThread.CheckAccess()) SubliminalOverlay.CloseOwned(owner);
            else Dispatcher.UIThread.Post(() => SubliminalOverlay.CloseOwned(owner));
        }

        /// <summary><see cref="After"/>, dropped when a Stop lands in between.</summary>
        private static void Later(int ms, Action then, int? since = null)
        {
            var gen = since ?? Volatile.Read(ref _gen);
            After(ms, () => { if (Volatile.Read(ref _gen) == gen) then(); });
        }

        /// <summary>WPF FlashPhrase: Core's ambient scheduler calls this for every show.</summary>
        public static void Phrase(string text) => Phrase(text, mayRest: true);

        /// <summary>WPF <c>SubliminalService.FlashSubliminal()</c> (restCard false): one pool phrase whose card
        /// always shows, even while Super Afterglow runs alone. The chaos and bubble Subliminal payloads
        /// (WPF EffectPayloadFiring.cs:46, 166) and the Takeover Subliminal action (AutonomyService.cs:1040)
        /// call it; nothing fires before the head has wired Core's subliminal show.</summary>
        internal static void FlashOneShot()
        {
            if (CoreSubliminal.ShowProvider == null) return;
            if (CoreSubliminal.PickPhrase() is { } phrase) OneShot(phrase);
        }

        /// <summary>The draw step of <see cref="FlashOneShot"/>; test seam.</summary>
        internal static Action<string> OneShot = text => Phrase(text, mayRest: false);

        /// <summary>WPF FlashPhrase with its restCard flag: <paramref name="mayRest"/> false is WPF
        /// <c>FlashSubliminal()</c> (the quiz roll), whose card always shows.</summary>
        internal static void Phrase(string text, bool mayRest)
        {
            // Super Afterglow: the word leaves a ghost, and while Afterglow runs alone the card rests
            // (WPF FlashAmbient -> FlashPhrase); the whisper, the haptic and the XP still follow the word.
            bool rest = mayRest && AfterglowLineOverlay.RestsCard();
            AfterglowLineOverlay.WordShown(text);
            if (Whisper(text, rest))
            {
                if (SubliminalWhisper.IsFreezePhrase(text)) ScheduleReset();
                CoreProgression.AddXP(20, "Subliminal");
            }
            else
            {
                HapticThenDraw(text, rest ? () => DrawRested(text) : null);
                CoreProgression.AddXP(10, "Subliminal");
            }
        }

        /// <summary>WPF FlashSubliminalCustom for the AI command: trim, cap, remove tags, then
        /// haptic anticipation and a silent card (10 XP), even when the ambient scheduler is off.</summary>
        internal static void Custom(string text, int? opacity = null, int? durationMs = null, bool suppressHaptic = false,
            int? fadeInMs = null, int? fadeOutMs = null)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            text = text.Trim();
            if (text.Length > 200) text = text[..200];
            text = System.Text.RegularExpressions.Regex.Replace(text, "<[^>]*>", "");
            var phrase = text;
            // Captured at dispatch: an owner retired during the haptic lead-in never draws.
            var owner = Volatile.Read(ref _oneShotOwner);
            Action draw = () =>
            {
                lock (OneShotGate)
                {
                    if (!ReferenceEquals(owner, Volatile.Read(ref _oneShotOwner))) return;
                    if (fadeInMs.HasValue || fadeOutMs.HasValue) DrawWithFades(phrase, opacity, durationMs, fadeInMs, fadeOutMs);
                    else if (durationMs.HasValue) DrawWithDuration(phrase, opacity, durationMs); else DrawWithOpacity(phrase, opacity);
                }
            };
            if (suppressHaptic) draw(); else HapticThenDraw(phrase, draw);
            CoreProgression.AddXP(10, "Subliminal");
        }

        /// <summary>WPF TriggerBambiFreeze(deferReset: false): the mod's Freeze text, even with subliminals off.</summary>
        public static void Freeze() => Freeze(false);
        internal static void FreezeForVideo() => Freeze(true);
        private static void Freeze(bool deferReset)
        {
            var text = App.Mods?.GetFreezeTriggerText() ?? "Freeze";
            if (Whisper(text))
            {
                if (deferReset) _deferredReset = true; else ScheduleReset();
                Log.Information("Bambi Freeze triggered with audio");
            }
            else
            {
                HapticThenDraw(text);
                Log.Information("Bambi Freeze triggered (no audio file, or whispers muted)");
            }
        }

        // WPF SubliminalService.cs:388-406; cancellation also retires pending audio/cards.
        internal static void FinishVideoFreeze(bool cancelled)
        {
            if (cancelled) { StopAll(); return; }
            if (!_deferredReset) return;
            _deferredReset = false;
            ScheduleReset(deferred: true);
        }

        private static void ScheduleReset(bool deferred = false)
        {
            if (!SubliminalWhisper.ResetFollows(Roll()))
            {
                Log.Debug("Bambi Reset skipped (10% chance roll)");
                return;
            }
            int delay;
            lock (Rng) delay = deferred ? SubliminalWhisper.DeferredResetDelayMs(Rng) : SubliminalWhisper.ResetDelayMs(Rng);
            Later(delay, () =>
            {
                var text = App.Mods?.GetResetTriggerText() ?? "Reset";
                if (!Whisper(text)) HapticThenDraw(text);
                Log.Debug("Bambi Reset triggered after Bambi Freeze");
            });
        }

        /// <summary>Duck, play the phrase's linked clip, then draw the card. False (nothing played) when
        /// there is no clip or whispers are muted: the caller then draws the card straight away.</summary>
        internal static bool Whisper(string text, bool restCard = false)
        {
            var entry = Volatile.Read(ref _gen);   // a Stop after this drops this whisper and its card
            if (!PlayLinkedClip(text)) return false;
            Later(SubliminalWhisper.HapticLeadMs, () =>
            {
                _ = CoreHaptics.Service?.TriggerSubliminalPatternAsync(text);
                Later(SubliminalWhisper.VisualAfterHapticMs, () => { if (restCard) DrawRested(text); else Draw(text); }, entry);
            }, entry);
            return true;
        }

        /// <summary>WPF SubliminalService.PlayTriggerAudio (:461): the tube's trigger mode voices its
        /// word with the same ducked whisper, without a card or a haptic of its own.</summary>
        internal static void PlayTriggerAudio(string trigger) => PlayLinkedClip(trigger);

        /// <summary>Duck and play the phrase's linked clip; false when there is none or whispers are muted.</summary>
        private static bool PlayLinkedClip(string text, bool bubbleOwned = false, Func<bool>? alive = null)
        {
            var s = CoreSettings.Current;
            var path = FindRecordedVoice(text);
            if (path == null || !s.SubAudioAudible) return false;

            Action? retiredStop = null;
            lock (ClipGate)
            {
                if (alive != null && !alive()) return false;
                var entry = Volatile.Read(ref _gen);
                var bubbleEntry = Volatile.Read(ref _bubbleWhisperGen);
                // Preview bug 6: only a whisper that ducked releases a duck. With ducking off, its release
                // used to end another owner's duck early (the shared count), as KeywordTriggerHead notes.
                var finished = 0;
                var duckLease = s.AudioDuckingEnabled
                    ? CoreAudio.AcquireDuck(s.DuckingLevel, isAlive: () => Volatile.Read(ref finished) == 0)
                    : null;
                Interlocked.Exchange(ref _stopBubbleWhisper, null);
                Interlocked.Exchange(ref _stopWhisper, null)?.Invoke();   // WPF PlayWhisperAudio: StopAudio first
                Action? stop = null;
                var startedStop = CoreAudio.PlayStoppable(path, SubliminalWhisper.Volume(s.MasterVolume, s.SubAudioVolume), "whisper",
                    onStarted: duration => Platform.BarkHead.Engine?.MarkWhisperAudio(duration.TotalSeconds),
                    onFinished: () =>
                    {
                        Interlocked.Exchange(ref finished, 1);
                        var currentStop = Volatile.Read(ref stop);
                        if (currentStop != null)
                        {
                            if (bubbleOwned) Interlocked.CompareExchange(ref _stopBubbleWhisper, null, currentStop);
                            Interlocked.CompareExchange(ref _stopWhisper, null, currentStop);
                        }
                        if (duckLease != null) After(SubliminalWhisper.UnduckDelayMs, duckLease.Dispose);
                    });
                Volatile.Write(ref stop, startedStop);
                if (Volatile.Read(ref _gen) != entry
                    || (bubbleOwned && Volatile.Read(ref _bubbleWhisperGen) != bubbleEntry)
                    || (alive != null && !alive()))
                {
                    retiredStop = startedStop;
                }
                else
                {
                    Interlocked.Exchange(ref _stopWhisper, startedStop);
                    if (bubbleOwned) Interlocked.Exchange(ref _stopBubbleWhisper, startedStop);
                    if (Volatile.Read(ref finished) != 0)
                    {
                        if (bubbleOwned) Interlocked.CompareExchange(ref _stopBubbleWhisper, null, startedStop);
                        Interlocked.CompareExchange(ref _stopWhisper, null, startedStop);
                    }
                }
            }
            if (retiredStop != null)
            {
                retiredStop();
                return alive == null;
            }
            Log.Debug("Playing subliminal audio: {Path}", Path.GetFileName(path));
            return true;
        }

        /// <summary>WPF TriggerSubliminalWithHapticPattern: haptic first, the card after the provider's
        /// spin-up head start (0 with no toy connected).</summary>
        internal static void HapticThenDraw(string text, Action? draw = null)
        {
            var haptics = CoreHaptics.Service;
            _ = haptics?.TriggerSubliminalPatternAsync(text);
            var anticipationMs = haptics?.SubliminalAnticipationMs ?? 0;
            draw ??= () => Draw(text);
            if (anticipationMs > 0) Later(anticipationMs, draw);
            else draw();
        }
    }
}
