// PORTED from ConditioningControlPanel/Services/AutonomyService.Voice.cs (the wake loop, push-to-talk
// and the serialized prompt funnel). The command rules, table, chaining and confirmations are Core
// VoiceCommands, shared with WPF; this file is the Linux plumbing and the actions this head can run.
//
// The mic opens only under WPF's conditions: VoiceInputRules.ModesToRun (consent + an armed mode +
// premium or the "voice" free day + an available engine), re-read at every reconcile.
// Intents with no seam here are left out of the grammar.

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Possession;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Speech;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        private static SpeechEngine? VoiceSpeech => Platform.PulseMicSource.Speech;

        private VoiceCommands? _voiceCommands;
        private int _voiceBusyFlag;
        private CancellationTokenSource? _wakeLoopCts;   // ends the whole wake loop
        private CancellationTokenSource? _wakeWaitCts;   // cancels only the current wake wait
        private CancellationTokenSource? _voicePromptCts; // the in-flight command chain (panic cancels it)
        private Task? _wakeLoopTask;
        private volatile bool _pttArmed;
        private volatile bool _userVoiceTurn;   // the prompt in flight is a wake / push-to-talk turn

        internal VoiceCommands VoiceCmds => _voiceCommands ??= new VoiceCommands(new VoiceCommandHost
        {
            Recognize = (grammar, opts) => VoiceSpeech?.RecognizeOneOfAsync(grammar, opts, _voicePromptCts?.Token ?? default)
                                           ?? Task.FromResult(PhraseResult.NotAvailable),
            ActionFor = VoiceAction,
            // The panic applies its own rule (hard rule 6): false = refused, nothing is said.
            RunFor = n => n == "panic" ? RunVoicePanic : null,
            IsBlocked = g => g == VoiceGuard.Lockdown ? LockdownActive : VoiceStopLocked(),
            OnRefused = () => LockdownService.Current?.NotifyEscapeAttempt(EscapeKinds.Stop),
            ShowListening = line => _avatarTubeWindow?.ShowListeningBubble(line),
            HideListening = () => _avatarTubeWindow?.HideListeningBubble(),
            Say = SayVoiceConfirmation,
            PickVoiceLine = id => Platform.BarkHead.Engine?.PickVoiceLine(id),
            WaitQuiet = _ => WaitForVoiceConfirmationAsync(),
            ActiveModId = () => CoreMods.ActiveModId,
            OnUi = a => Dispatcher.UIThread.InvokeAsync(a).GetTask(),
        });

        private Task _voiceConfirmationSpoken = Task.CompletedTask;
        private int _voicePromptGeneration;

        /// <summary>Keep the manifest text paired with its clip and record completion BEFORE posting:
        /// the command chain can ask for quiet before the dispatcher has started the voiced line.</summary>
        private void SayVoiceConfirmation(string text, string? audio)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _voiceConfirmationSpoken = done.Task;
            var generation = Volatile.Read(ref _voicePromptGeneration);
            Dispatcher.UIThread.Post(() =>
            {
                // Panic can run before this queued speech: never resurrect her audio afterward.
                if (generation != Volatile.Read(ref _voicePromptGeneration)) { done.TrySetResult(); return; }
                if (_avatarTubeWindow is not { } tube) { done.TrySetResult(); return; }
                tube.GigglePriority(text, playSound: audio != null, aiGenerated: false,
                    phraseAudioPath: audio, barkVoice: audio != null, onSpoken: () => done.TrySetResult());
            });
        }

        /// <summary>WPF's echo guard: her clip must end before a re-prompt/chained capture opens.
        /// The completion callback also covers muted/missing audio. Bound the wait by WPF's
        /// 800 ms start grace + 5 s speaking cap, then allow its 300 ms speaker-echo tail.</summary>
        private async Task WaitForVoiceConfirmationAsync()
        {
            var ct = _voicePromptCts?.Token ?? default;
            try
            {
                var deadline = DateTime.UtcNow.AddMilliseconds(5800);
                try
                {
                    await _voiceConfirmationSpoken.WaitAsync(TimeSpan.FromMilliseconds(5800), ct).ConfigureAwait(false);
                    // WPF polls IsSpeakingAudio, not just its own line: a bark that cut the confirmation
                    // is still her voice, so follow whatever clip is now in the air, within the same cap.
                    // Read it on the UI thread: the cut completes the old clip mid-GigglePriority, before the
                    // new clip is published, so a pool-thread read could see the stale (finished) clip.
                    while (await Dispatcher.UIThread.InvokeAsync<Task?>(() => _avatarTubeWindow?.SpokenAudioDone)
                               .GetTask().ConfigureAwait(false) is { IsCompleted: false } speaking)
                    {
                        var left = deadline - DateTime.UtcNow;
                        if (left <= TimeSpan.Zero) break;
                        await speaking.WaitAsync(left, ct).ConfigureAwait(false);
                    }
                }
                catch (TimeoutException) { /* WPF's speaking cap: a broken audio backend cannot wedge voice. */ }
                await VoiceEchoTail(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { /* panic/stop: the engine sees the cancelled session and stays shut. */ }
        }

        /// <summary>WPF's 300 ms speaker-echo tail; a test seam so tests need no real sleep (P08).</summary>
        internal Func<CancellationToken, Task> VoiceEchoTail = ct => Task.Delay(300, ct);

        /// <summary>True while the wake-word loop owns (or is waiting to own) the mic.</summary>
        internal bool WakeLoopArmed => _wakeLoopCts != null;
        internal bool PushToTalkArmed => _pttArmed;
        /// <summary>True while a command prompt (listen, confirm, chain) holds the mic.</summary>
        internal bool VoicePromptActive => Volatile.Read(ref _voiceBusyFlag) != 0;
        internal global::ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow? Tube => _avatarTubeWindow;

        // WPF StopLocked (#706): Lockdown, a strict video on screen, or a strict-locked bubble count.
        internal static bool VoiceStopLocked() =>
            LockdownActive
            || (CoreEngine.Video is { IsPlaying: true, IsStrict: true })
            || (CoreEngine.BubbleCount?.IsBusy == true && CoreSettings.Current.BubbleCountStrictLock);

        /// <summary>The intents this head can run (null = not on this head, so not in the grammar).</summary>
        private Action? VoiceAction(string name) => name switch
        {
            "bubbles_on" when CoreBubbles.StartAction != null => CoreBubbles.Start,
            "bubbles_off" when CoreBubbles.StopAction != null => CoreBubbles.Stop,
            "video_on" when CoreEngine.Video != null => () => CoreEngine.Video?.Trigger(),
            "video_off" when CoreEngine.Video != null => () => CoreEngine.Video?.Stop(),
            "video_pause" when CoreEngine.Video == MandatoryVideoOverlay.Instance.Scheduler => MandatoryVideoOverlay.Instance.PausePrimary,
            "video_resume" when CoreEngine.Video == MandatoryVideoOverlay.Instance.Scheduler => MandatoryVideoOverlay.Instance.PlayPrimary,
            "deeper" when CoreEngine.StartBrainDrain != null => () => CoreEngine.StartBrainDrain?.Invoke(),
            "shake_once" => () => Deeper.ScreenShake.Shake(60, 1200),
            "pause" => PauseSessionFromRemote,
            "resume" => ResumeSessionFromRemote,
            "flash_once" when CoreFlash.ShowProvider != null => () => CoreFlash.ShowProvider?.Invoke(),
            "subliminals_on" when CoreSubliminal.ShowProvider != null => CoreSubliminal.Start,
            "subliminals_off" when CoreSubliminal.ShowProvider != null => CoreSubliminal.Stop,
            "bouncing_on" when CoreBouncingText.StartAction != null => CoreBouncingText.Start,
            "bouncing_off" when CoreBouncingText.StopAction != null => CoreBouncingText.Stop,
            // WPF Services/AutonomyService.VoiceCommandHost.cs:84-112: sustained effects, toys and audio.
            "spiral_on" => () => SpiralOverlay.SetVoiceHold(this, true),
            "spiral_off" => () => SpiralOverlay.SetVoiceHold(this, false),
            "pink_on" => () => PinkFilterOverlay.SetVoiceHold(this, true),
            "pink_off" => () => PinkFilterOverlay.SetVoiceHold(this, false),
            "wipe_once" when CoreMindWipe.TriggerOnceProvider != null => CoreMindWipe.TriggerOnce,
            "quiz_once" when CoreEngine.PopQuiz != null => () => CoreEngine.PopQuiz?.Show(),
            "count_once" when CoreEngine.BubbleCount != null => () => CoreEngine.BubbleCount?.Trigger(forceTest: true),
            // WPF AutonomyService.VoiceCommandHost.cs:96 -> KeywordTriggerService.cs:193.
            // Stop the runtime and its clip, leaving the saved Awareness switch alone.
            "keyword_off" => Platform.KeywordTriggerHead.Stop,
            // WPF VoiceCommandHost.cs:95: start the runtime (idempotent, behind awareness access) and give
            // back the key source keyword_off took; the saved Awareness switch never changes. Always in the
            // grammar, as on WPF: without a key listener (Linux with no X11 hook) it still restarts the screen read.
            "keyword_on" => () =>
            {
                Platform.KeywordTriggerHead.Start();
                Platform.KeywordTriggerHead.AttachKeyboard();
                Platform.KeywordTriggerHead.SyncOcr();   // WPF keeps its scanner across Stop; ours stopped it
            },
            "mantra" => () => { }, // Core returns this intent to the existing spoken-mantra funnel.
            "lock_once" when CoreLockCard.ShowHandler != null => () => CoreLockCard.Show(),
            "freeze_once" when CoreSubliminal.BambiFreezeProvider != null => CoreSubliminal.TriggerBambiFreeze,
            "takeover_on" => () => StartAutonomyFromUser(),
            "takeover_off" => () => Autonomy.Stop(),
            "mute" => () => ApplyVoiceMute(true),
            "unmute" => () => ApplyVoiceMute(false),
            "louder" => () => AdjustMasterVolume(15),
            "quieter" => () => AdjustMasterVolume(-15),
            "stop_listening" => StopVoiceInput,
            _ => null,
        };

        // Mute, unmute, louder and quieter run MainShellWindow.Patreon.cs ApplyVoiceMute / AdjustMasterVolume
        // (WPF MainWindow.Patreon.cs:2233 / :2286, Core VoiceAudioState keeps the pre-mute volume and the 70% fallback).

        /// <summary>WPF TriggerPanicFromRemote: the spoken safe word. Hard rule 6 (owner, 2026-10-22, WPF
        /// 769373c28): it reaches exactly as far as the panic key (Core VoicePanicReach). Under Lockdown or
        /// with panic switched off it does nothing, except the leash part while leashed, as the key does
        /// (PanicKeyLeashOnly). Strict Lock alone leaves it whole, as it leaves the key. True = the whole
        /// panic ran; the recogniser speaks its "everything's off" line only then (VoiceCommandHost.RunFor).
        /// Supersedes the 2026-09-30 "voice panic stays unguarded" decision.</summary>
        internal bool RunVoicePanic()
        {
            var reach = VoicePanicReach.Decide(LockdownActive, CoreSettings.Current.PanicKeyEnabled, LeashHoldLeashed);
            if (reach == VoicePanicReach.Reach.LeashOnly)
            {
                Log.Information("Voice panic while the panic key cannot run: leash safety only");
                PanicKeyLeashOnly();
                return false;
            }
            if (reach == VoicePanicReach.Reach.Refused)
            {
                Log.Information("Voice panic refused: the panic key cannot run (Lockdown or panic off)");
                return false;
            }
            Log.Information("Panic triggered by voice");
            App.Achievements?.TrackPanicPressed();
            PanicSurfaces.StopAll("voice", this);
            ShowFromTray();
            return true;
        }

        /// <summary><see cref="RunVoicePanic"/> as an Action (tests and callers that need no answer).</summary>
        internal void VoicePanic() => RunVoicePanic();

        /// <summary>Panic (key, tray, voice): abort the capture and the command chain in flight. The wake
        /// loop and push-to-talk stay armed (decisions "Panic ↔ mic").</summary>
        internal void CancelVoicePrompt()
        {
            Interlocked.Increment(ref _voicePromptGeneration);
            try { _voicePromptCts?.Cancel(); _wakeWaitCts?.Cancel(); } catch { }
            try { VoiceSpeech?.StopListening(); } catch { }
        }

        /// <summary>WPF RefreshVoiceInputModes: reconcile the wake loop and push-to-talk with settings,
        /// consent, entitlement (re-read, so a lapse closes the mic) and the engine.</summary>
        internal void RefreshVoiceInputModes()
        {
            try
            {
                _refreshAfterWakeCal = CalibratingWake; // a borrower returning mid-unwind re-arms once calibration ends
                var entitled = CoreEntitlement.HasPremium || CoreEntitlement.IsFreeToday("voice");
                var (wake, ptt) = _windowClosed || CalibratingWake ? (false, false)
                    : VoiceInputRules.ModesToRun(CoreSettings.Current, entitled, CoreSpeech.IsAvailable);
                // A lapse / disarm mid-command ends a wake/PTT turn; Takeover's own mantra is not that
                // session and keeps running unless consent itself is gone.
                if ((!wake && !ptt && _userVoiceTurn) || !CoreSettings.Current.MicConsentGiven) CancelVoicePrompt();
                if (wake) StartWakeLoop(); else StopWakeLoop();
                _pttArmed = ptt;
                // A refresh posted before Closed must not re-install this dead shell's handler.
                if (_windowClosed) return;
                Platform.X11PanicKey.PushToTalkKey = () => CoreSettings.Current.SpeechPushToTalkKey is { Length: > 0 } k ? k : "F8";
                Platform.X11PanicKey.PushToTalk = OnPushToTalkKey;
            }
            catch (Exception ex) { Log.Warning(ex, "RefreshVoiceInputModes failed"); }
        }

        /// <summary>True while the user has the wake word or push-to-talk armed, or wake calibration holds the
        /// mic: what Graded Intake, a voice lock card and Deeper speak borrow (IntakeMicBorrow, WPF
        /// AutonomyService.UserDrivenVoiceArmed). StopVoiceInput frees it; the borrower re-arms on release.</summary>
        internal bool UserDrivenVoiceArmed => _wakeLoopCts != null || _pttArmed || CalibratingWake;

        /// <summary>WPF StopVoiceInput (privacy pill, "stop listening", a voice lock card taking the mic):
        /// cut any capture and stand both modes down until the next reconcile.</summary>
        internal void StopVoiceInput()
        {
            _pttArmed = false;
            // A command prompt in flight must end too, or its "you called?" retry would reopen the mic.
            CancelVoicePrompt();
            CancelWakeCalibration();
            StopWakeLoop();
        }

        private void OnPushToTalkKey()
        {
            var generation = Volatile.Read(ref _voicePromptGeneration);
            if (!_pttArmed || Volatile.Read(ref _voiceBusyFlag) != 0 || !CoreSpeech.IsAvailable) return;
            Log.Information("Push-to-talk pressed");
            Dispatcher.UIThread.Post(() =>
            {
                if (_pttArmed && !_windowClosed && generation == Volatile.Read(ref _voicePromptGeneration))
                    OnWakeWordHeard(null);
            });
        }

        /// <summary>WPF OnWakeWordHeard: a one-breath command runs at once, else the Tier 0 listen.</summary>
        internal void OnWakeWordHeard(string? heard)
        {
            if (VoiceCmds.TryHandleInlineCommand(heard, VoiceInputRules.WakeWords(CoreSettings.Current.SpeechWakeWords))) return;
            VoiceCmds.PrepareWake();
            _ = RequestVoiceCommandAsync(allowCommands: true);
        }

        /// <summary>WPF RequestVoiceCommand: claim the mic, free the wake loop's hold, run one prompt.
        /// Wake / push-to-talk (<paramref name="allowCommands"/>) try a command first and fall back to a
        /// mantra only with on-demand mantras on; Takeover's surprise mantra always asks one.</summary>
        internal async Task RequestVoiceCommandAsync(bool allowCommands)
        {
            var sp = VoiceSpeech;
            if (sp?.IsAvailable != true || _avatarTubeWindow == null) return;
            if (Interlocked.CompareExchange(ref _voiceBusyFlag, 1, 0) != 0) return;
            // The Takeover orb and readout follow every capture (TakeoverUi.cs); an engine seeded late is picked up here.
            if (Dispatcher.UIThread.CheckAccess()) HookTakeoverVoiceUi(); else Dispatcher.UIThread.Post(HookTakeoverVoiceUi);
            var cts = new CancellationTokenSource();
            _voicePromptCts = cts;
            _userVoiceTurn = allowCommands;
            try
            {
                _wakeWaitCts?.Cancel();
                for (int i = 0; i < 24 && (sp.IsListening || Platform.PulseMicSource.Wake?.IsListening == true); i++) await Task.Delay(25).ConfigureAwait(false);
                if (allowCommands)
                {
                    if (await VoiceCmds.TryHandleVoiceCommandAsync(cts.Token).ConfigureAwait(false)) return;
                    if (!CoreSettings.Current.SpokenMantrasEnabled) return;
                }
                if (cts.IsCancellationRequested) return;
                await SpokenMantra.RunAsync(App.MantraVoice, MantraHost(sp, cts.Token), cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) { Log.Warning(ex, "RequestVoiceCommand failed"); }
            finally
            {
                _voicePromptCts = null;
                _userVoiceTurn = false;
                cts.Dispose();
                Volatile.Write(ref _voiceBusyFlag, 0);
            }
        }

        /// <summary>WPF AutonomyService.TestVoiceCommand (She's Listening and Takeover "Test"): say why
        /// it can't run, ask for mic consent if missing, then ask one spoken mantra.</summary>
        internal async void TestSpokenMantra()
        {
            try
            {
                string? why = null, title = null;
                if (!CoreSpeech.IsAvailable)
                {
                    title = "Voice Test \u2014 Not Available";
                    why = "Speech isn't available.\n\n" + (!CoreSpeech.HasCaptureDevice
                        ? "No microphone was detected. Connect one, then try again."
                        : CoreSpeech.ModelStatus == CoreSpeechModelStatus.LoadFailed
                            ? "The speech model on disk would not load. If you added your own model under Resources/Models/vosk, remove it so the bundled one is used, then restart."
                            : "No speech model was found under Resources/Models/vosk (see the README there).");
                }
                if (why != null) { await Dialogs.MessageDialog.ShowAsync(this, title!, why); return; }
                // Usually the companion was switched off (Dismiss sticks across restarts). Offer to
                // turn it on right here, then carry on (WPF AutonomyService.TestVoiceCommand, 9dfccda39).
                if (_avatarTubeWindow == null && !CoreSettings.Current.AvatarEnabled
                    && await Dialogs.MessageDialog.AskYesNoAsync(this, Loc.Get("voice_test_companion_off_title"),
                                                               Loc.Get("voice_test_companion_off_body")))   // WPF AutonomyService.cs:234 YesNo, no icon
                    SetAvatarEnabled(true);
                if (_avatarTubeWindow == null)
                {
                    // Declined: nothing to say. Switched on and still no tube: the old note.
                    if (CoreSettings.Current.AvatarEnabled)
                        await Dialogs.MessageDialog.ShowAsync(this, "Voice Test \u2014 No Avatar",
                            "The companion avatar needs to be visible for the voice prompt. Show the avatar, then try again.");
                    return;
                }
                if (!App.MantraVoice.HasMantras())
                    (title, why) = ("Voice Test \u2014 No Mantras", "No spoken mantras are available for the active mod.\n\nAdd a mantras.json under the mod's companion_audio folder, then try again.");
                if (why != null) { await Dialogs.MessageDialog.ShowAsync(this, title!, why); return; }
                // Privacy gate: the mic never opens until the consent dialog was accepted.
                if (!CoreSettings.Current.MicConsentGiven)
                {
                    var dlg = new Dialogs.MicConsentDialog();
                    if (await dlg.ShowDialogSafe<bool?>(this) != true || !dlg.ConsentGiven || !CoreSettings.Current.MicConsentGiven)
                    {
                        Log.Information("TestVoiceCommand: mic consent declined, not opening mic");
                        return;
                    }
                }
                Log.Information("TestVoiceCommand invoked manually");
                await RequestVoiceCommandAsync(allowCommands: false);
            }
            catch (Exception ex) { Log.Warning(ex, "TestSpokenMantra failed"); }
        }

        /// <summary>The Avalonia host for Core SpokenMantra. WaitSpoken completes from the tube's clip
        /// onFinished (CoreAudio.PlayOneShot), so the mic opens only after her voiced prompt ended.</summary>
        private SpokenMantraHost MantraHost(SpeechEngine sp, CancellationToken ct)
        {
            Task spoken = Task.CompletedTask;
            return new SpokenMantraHost
            {
                Recognize = (phrase, opts) => sp.RecognizePhraseAsync(phrase, opts, ct),
                Say = (text, audio) =>
                {
                    var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    spoken = done.Task;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_avatarTubeWindow is not { } tube) { done.TrySetResult(); return; }
                        tube.GigglePriority(text, playSound: audio != null, aiGenerated: false, phraseAudioPath: audio,
                            barkVoice: audio != null, onSpoken: () => done.TrySetResult());
                    });
                },
                WaitSpoken = c => spoken.WaitAsync(c),
                IsSpeaking = () => _avatarTubeWindow?.IsSpeaking == true,
                Credit = () => { if (!App.Mantra.TryCompleteMantra()) App.Mantra.CreditExternalMantra(); },
                PromptStarted = phrase => Dispatcher.UIThread.Post(() => ShowVoicePrompt(phrase)),
                PromptFinished = r => Dispatcher.UIThread.Post(() => ShowVoiceVerdict(r)),
                ShowListening = phrase => _avatarTubeWindow?.ShowListeningBubble(phrase),   // RunOnAvatar marshals
                HideListening = () => _avatarTubeWindow?.HideListeningBubble(),
            };
        }

        private void StartWakeLoop()
        {
            if (_wakeLoopCts != null && _wakeLoopTask is { IsCompleted: false }) return;
            var previous = _wakeLoopTask;   // a just-cancelled loop may still be draining its listen
            var cts = new CancellationTokenSource();
            _wakeLoopCts = cts;
            Log.Information("Wake-word loop starting");
            _wakeLoopTask = Task.Run(async () =>
            {
                if (previous != null) { try { await previous.ConfigureAwait(false); } catch { } }
                await WakeLoopAsync(cts.Token).ConfigureAwait(false);
            });
        }

        // A recognized wake can be queued while Stop or window teardown cancels the loop.
        internal void PostWakeWordHeard(string? heard, CancellationToken loopCt) =>
            Dispatcher.UIThread.Post(() =>
            {
                if (!loopCt.IsCancellationRequested && !_windowClosed)
                {
                    if (WakeHeardOverride is { } hook) hook(heard); else OnWakeWordHeard(heard);
                }
            });

        private void StopWakeLoop()
        {
            try { _wakeWaitCts?.Cancel(); _wakeLoopCts?.Cancel(); } catch { }
            _wakeLoopCts = null;
        }

        /// <summary>WPF WakeLoopAsync, Vosk branch: wake variants plus the command grammar, so a
        /// one-breath "hey bambi &lt;command&gt;" is transcribed by this listen.</summary>
        internal SpeechEngine? WakeSpeechOverride;
        internal Func<bool>? WakeSpeechReadyOverride;
        internal Platform.SherpaWakeSpotter? WakeSpotterOverride;
        internal IMicSource? WakeMicOverride;
        internal Func<System.Collections.Generic.IEnumerable<string>, CancellationToken, Task<string?>>? WakeVoskOverride;
        internal Action<string?>? WakeHeardOverride;

        /// <summary>Row B147: how long a wait that ended with no wake word and no stop rests before the microphone is
        /// opened again (gone, refused or busy). It never gives up, since the spoken stop hangs on this loop.</summary>
        internal static readonly int[] WakeRetryMs = { 1000, 3000, 8000, 20000 };
        internal static TimeSpan WakeHealthyListen = TimeSpan.FromSeconds(20);
        internal Func<int, CancellationToken, Task>? WakeRetryDelayOverride;

        internal async Task WakeLoopAsync(CancellationToken loopCt)
        {
            int deaf = 0;
            try
            {
                while (!loopCt.IsCancellationRequested)
                {
                    var sp = WakeSpeechOverride ?? VoiceSpeech;
                    if (Volatile.Read(ref _voiceBusyFlag) != 0 || sp == null || sp.IsListening || !(WakeSpeechReadyOverride?.Invoke() ?? sp.IsAvailable))
                    {
                        await Task.Delay(350, loopCt).ConfigureAwait(false);
                        continue;
                    }
                    var words = VoiceInputRules.WakeWords(CoreSettings.Current.SpeechWakeWords);
                    if (words.Count == 0)
                    {
                        await Task.Delay(500, loopCt).ConfigureAwait(false);
                        continue;
                    }
                    var kws = WakeSpotterOverride ?? Platform.PulseMicSource.Wake;
                    var mic = WakeMicOverride ?? Platform.PulseMicSource.Mic;
                    var settings = CoreSettings.Current;
                    bool useKws = mic != null && kws?.IsAvailable(mic.HasDevice, settings.SpeechWakeThreshold, settings.SpeechWakeBoost) == true;
                    var grammar = VoiceInputRules.ExpandWakeVariants(words);
                    if (!useKws)
                        foreach (var alias in VoiceCmds.Grammar())
                            if (!grammar.Contains(alias, StringComparer.OrdinalIgnoreCase)) grammar.Add(alias);

                    string? heard = null;
                    bool kwsHit = false, stopped = false;
                    var listened = System.Diagnostics.Stopwatch.StartNew();
                    using (var waitCts = CancellationTokenSource.CreateLinkedTokenSource(loopCt))
                    {
                        _wakeWaitCts = waitCts;
                        try
                        {
                            if (useKws) kwsHit = await kws!.WaitForWakeAsync(mic!, settings.SpeechWakeThreshold, settings.SpeechWakeBoost, waitCts.Token, settings.SpeechNoiseSuppression, settings.SpeechNoiseGateFactor).ConfigureAwait(false);
                            else heard = await (WakeVoskOverride?.Invoke(grammar, waitCts.Token) ?? sp.WaitForWakeWordAsync(grammar, waitCts.Token)).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) { }
                        catch (Exception ex)
                        {
                            Log.Warning(ex, "Wake-word wait failed");
                            await Task.Delay(800, loopCt).ConfigureAwait(false);
                        }
                        finally { stopped = waitCts.IsCancellationRequested; _wakeWaitCts = null; }
                    }
                    if (loopCt.IsCancellationRequested) break;
                    if (!kwsHit && string.IsNullOrWhiteSpace(heard))
                    {
                        if (stopped) continue;   // our own pause (a prompt borrows the microphone)
                        if (listened.Elapsed > WakeHealthyListen) deaf = 0;
                        var rest = WakeRetryMs[Math.Min(deaf, WakeRetryMs.Length - 1)];
                        if (deaf++ == 0) Log.Warning("Wake-word listening ended by itself (microphone gone or refused), trying again");
                        await (WakeRetryDelayOverride?.Invoke(rest, loopCt) ?? Task.Delay(rest, loopCt)).ConfigureAwait(false);
                        continue;
                    }
                    deaf = 0;
                    Log.Information("Wake word heard ({Chars} chars of transcript)", heard?.Length ?? 0);
                    PostWakeWordHeard(heard, loopCt);
                    await Task.Delay(400, loopCt).ConfigureAwait(false);   // let the prompt claim the mic
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Warning(ex, "Wake-word loop crashed"); }
            Log.Information("Wake-word loop ended");
        }
    }
}
