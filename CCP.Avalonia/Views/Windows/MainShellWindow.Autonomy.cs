// PORTED-IN-PART from ConditioningControlPanel/MainWindow/MainWindow.Autonomy.cs (728 lines) plus
// the head half of Services/AutonomyService.cs. The decisions (entitlement, cooldown, cadence,
// mood/intensity pick, announce delay, stop generation) are Core's AutonomyScheduler; this file
// seeds it with what this head can actually do and wires start/stop, panic and the state hero.
//
// Performed here (AutonomyService.PerformAction :935): Flash, Subliminal, LockCard, Video
// (mandatory), Bubbles and Bouncing Text as 30 s pulses, Pink Filter as a 30 s pulse (X11 only -
// only where the compositor can show the tint), Bubble Count (forced game), Comment (AI when chat is on
// and available, else a preset phrase through the tube), Mind Wipe (only once CoreMindWipe is
// seeded), Web Video (browser media slot, non-repeat rotation and fullscreen takeover). Never picked
// here (CanPerform false, exactly as WPF skips an unavailable action): Spiral/Brain Drain pulses are
// not WPF candidates. Local wallpaper uses WallpaperHost. Spoken Mantra uses the voice funnel.
// Banner, countdown, event audio and diagnostic Test are wired. Force Start is a collapsed WPF
// debug control. Voice/PTT/wake word: MainShellWindow.VoiceCommands.cs.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ConditioningControlPanel.Services.Autonomy;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Companion;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    public partial class MainShellWindow
    {
        /// <summary>This window's Takeover. Per window so a test's shell never shares one.</summary>
        internal readonly AutonomyScheduler Autonomy = new();
        private int _autonomyStoppedForPanic;
        internal bool AutonomyStoppedForPanic => Volatile.Read(ref _autonomyStoppedForPanic) != 0;

        // A failed user start does not lift the panic hold.
        private bool StartAutonomyFromUser()
        {
            if (!Autonomy.Start()) return false;
            Volatile.Write(ref _autonomyStoppedForPanic, 0);
            return true;
        }

        private bool _bubblesPulse, _bouncingPulse, _pinkPulse;
        private bool _pinkWasEnabled, _pinkPulseStartedOverlay;
        private int _pinkBaseOpacity, _pinkAppliedOpacity;
        private int _pulseGen;
        private readonly HashSet<string> _shownWebVideos = new(StringComparer.OrdinalIgnoreCase);
        private bool _autonomyWebVideoActive;
        private int _autonomyWebVideoClaim;
        internal Func<IReadOnlyDictionary<string, string>?>? AutonomyVideoLinks;

        private bool _autonomyHooked;

        // WPF AchievementService.TrackTimeBasedProgress, the Takeover half (ccp-bugs #1327): quest
        // minutes measured on a monotonic clock between 1 s ticks, so a throttled or late tick still
        // counts in full and a sleep-sized gap counts nothing (Core RunningTimeCredit).
        private readonly RunningTimeCredit _takeoverCredit = new();
        private readonly System.Diagnostics.Stopwatch _takeoverWatch = System.Diagnostics.Stopwatch.StartNew();
        private DispatcherTimer? _takeoverQuestTick;
        /// <summary>Monotonic clock for the Takeover quest credit; a test steps it.</summary>
        internal Func<TimeSpan>? TakeoverClock;
        internal bool TakeoverQuestTickRunning => _takeoverQuestTick?.IsEnabled == true;

        /// <summary>One tracking tick: credit the interval since the last tick while Takeover runs.</summary>
        internal void CreditTakeoverTime()
        {
            var minutes = _takeoverCredit.Sample(Autonomy.IsEnabled, TakeoverClock?.Invoke() ?? _takeoverWatch.Elapsed);
            if (minutes > 0) App.Quests?.TrackAutonomyMinutes(minutes);
        }

        /// <summary>The tick runs only while Takeover does (WPF's ticks while off only reset the stamp).</summary>
        private void FollowTakeoverQuestTick(bool on)
        {
            CreditTakeoverTime();   // opens the stamp on start, closes it on stop
            if (!on) { _takeoverQuestTick?.Stop(); return; }
            _takeoverQuestTick ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background,
                (_, _) => CreditTakeoverTime());
            _takeoverQuestTick.Start();
        }

        /// <summary>Seeds the scheduler once (constructor). Nothing starts here.</summary>
        private void HookAutonomy()
        {
            if (_autonomyHooked) return;
            _autonomyHooked = true;
            RemoteCommands.AutonomyCommand = RemoteAutonomyCommand;
            RemoteCommands.CancelAutonomyPulses = CancelAutonomyPulses;
            RemoteCommands.AutonomyRunning = AutonomyRunning;
            RemoteCommands.AutonomyPanicStop = RemotePanicStopsAutonomy;
            Autonomy.CanPerform = CanPerformAutonomy;
            Autonomy.IsBusy = IsAutonomyBusy;
            var closed = false;
            Autonomy.Perform = (a, announced) => Dispatcher.UIThread.Post(() =>
            {
                if (closed || _windowClosed) return;
                PerformAutonomy(a, announced);
            });
            Autonomy.EnabledChanged += (_, on) =>
            {
                if (!on && Dispatcher.UIThread.CheckAccess()) EndAutonomyWebVideoTakeover("autonomy-stop");
                Dispatcher.UIThread.Post(() =>
                {
                    if (closed || _windowClosed) return;
                    if (!on && !Autonomy.IsEnabled) CancelAutonomyPulses();
                    else if (on && Autonomy.IsEnabled) RefreshVoiceInputModes();
                    FollowTakeoverQuestTick(on);
                    SetTakeoverActiveUi(on);
                    UpdateAutonomyButtonState(on);
                });
            };
            // WPF AnnounceAction: matching mod event audio, otherwise text-only.
            Autonomy.AnnouncementMade += (_, phrase) => Dispatcher.UIThread.Post(() =>
            {
                if (closed || _windowClosed || !Autonomy.IsEnabled) return;
                var audio = CompanionEventAudio.Resolve(phrase);
                _avatarTubeWindow?.GigglePriority(phrase, audio != null, aiGenerated: false, phraseAudioPath: audio);
            });
            // WPF UiUpdates.cs:252-259,278: repaint after the palette handler on a mod switch. The button follows the
            // running scheduler here, as EnabledChanged above does (after panic it reads Start; see BtnAutonomyStartStop_Click).
            void OnModChanged(object? _, ConditioningControlPanel.Models.ModPackage __) =>
                Dispatcher.UIThread.Post(() => { if (!closed) UpdateAutonomyButtonState(Autonomy.IsEnabled); }, DispatcherPriority.Background);
            CoreMods.ModChanged += OnModChanged;
            Closed += (_, _) => { closed = true; CoreMods.ModChanged -= OnModChanged;
                if (RemoteCommands.AutonomyCommand == RemoteAutonomyCommand) RemoteCommands.AutonomyCommand = null;
                if (RemoteCommands.CancelAutonomyPulses == CancelAutonomyPulses) RemoteCommands.CancelAutonomyPulses = null;
                if (RemoteCommands.AutonomyRunning == AutonomyRunning) RemoteCommands.AutonomyRunning = null;
                if (RemoteCommands.AutonomyPanicStop == RemotePanicStopsAutonomy) RemoteCommands.AutonomyPanicStop = null;
                Autonomy.Stop(); _takeoverQuestTick?.Stop(); CancelAutonomyPulses(); TakeoverAnnouncerOverlay.CloseActive(); StopVoiceInput(); };
            OnceOpened(ResumeAutonomyOnStartup);
            // WPF App.xaml.cs:3396-3416: at ApplicationIdle, load Vosk off the UI thread, then arm on it.
            Opened += (_, _) => Dispatcher.UIThread.Post(() => Task.Run(() => _ = CoreSpeech.IsAvailable)
                .ContinueWith(_ => Dispatcher.UIThread.Post(RefreshVoiceInputModes)), DispatcherPriority.ApplicationIdle);
        }

        /// <summary>A controller's trigger_panic: Takeover ends as after the panic key (owner 2026-12-02,
        /// "panic ends Takeover"), where WPF RemoteControlService.cs:979-984 re-arms it on the saved switch.
        /// Off the UI thread the runtime stops at once and the rest follows on it.</summary>
        private void RemotePanicStopsAutonomy()
        {
            if (Dispatcher.UIThread.CheckAccess()) { StopAutonomyForPanic(); return; }
            Autonomy.Stop();
            Dispatcher.UIThread.Post(StopAutonomyForPanic);
        }

        // WPF RemoteControlService.cs:1476: start/stop the runtime, not the saved switch.
        private bool RemoteAutonomyCommand(bool start)
        {
            // Row B46 (owner call "panic ends Takeover"): after a panic only the member's own start brings her back,
            // as every local start already asks; a controller's start is refused until then.
            if (start) return !AutonomyStoppedForPanic && Autonomy.Start();
            Autonomy.Stop();
            CancelAutonomyPulses();
            return true;
        }

        private bool AutonomyRunning() => Autonomy.IsEnabled;

        /// <summary>The Takeover video start (a plain mandatory video); tests count it.</summary>
        internal Action TriggerTakeoverVideo = static () => CoreEngine.Video?.Trigger();

        /// <summary>WPF CanTakeAction (AutonomyService.cs:855-872): never during browser playback
        /// (ShouldDeferInterruptions) and never over a fullscreen interaction that holds the screen or
        /// waits for it (InteractionQueue.IsBusy: a queued card, the mandatory video's verdict and
        /// messages screen). The direct reads stay as this head's extra guard.</summary>
        internal static bool IsAutonomyBusy()
        {
            var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
            return media.ShouldDeferInterruptions || LockCardWindow.InteractionBusy
                   || CoreEngine.Video?.IsPlaying == true || LockCardWindow.IsAnyOpen()
                   || CoreEngine.BubbleCount?.IsBusy == true || PopQuizWindow.IsAnyOpen()
                   || media.HoldsScreen;
        }

        private bool CanPerformAutonomy(AutonomyActionType a) => a switch
        {
            AutonomyActionType.PinkFilterPulse => PinkFilterOverlay.CanShowTint(this),
            AutonomyActionType.BubbleCount => CoreEngine.BubbleCount != null,
            AutonomyActionType.Comment => _avatarTubeWindow != null,
            AutonomyActionType.MindWipe => CoreMindWipe.TriggerOnceProvider != null,
            AutonomyActionType.Flash => CoreFlash.ShowProvider != null,
            AutonomyActionType.Subliminal => CoreSubliminal.ShowProvider != null,
            AutonomyActionType.LockCard => CoreLockCard.ShowHandler != null,
            AutonomyActionType.Video => CoreEngine.Video != null,
            AutonomyActionType.WebVideo => CanPerformWebVideo(),
            AutonomyActionType.WallpaperShuffle => Platform.WallpaperHead.Service != null,
            AutonomyActionType.StartBubbles => CoreBubbles.StartAction != null,
            AutonomyActionType.BouncingText => CoreBouncingText.StartAction != null,
            // WPF SelectAction's mantraOk: engine up and idle, no prompt in flight, the tube shown and the
            // active mod ships mantras. Consent and "no wake word / PTT" are Core Candidates' half.
            AutonomyActionType.SpokenMantra => VoiceSpeech is { IsAvailable: true, IsListening: false }
                                               && !VoicePromptActive && _avatarTubeWindow != null
                                               && App.MantraVoice.HasMantras(),
            _ => false,
        };

        /// <summary>WPF PerformAction for the actions this head has. UI thread.</summary>
        internal void PerformAutonomy(AutonomyActionType a, bool announced = false)
        {
            if (!Autonomy.IsEnabled) return;   // stopped while the post was queued
            // Skip the selected action here so the scheduler cannot substitute a different effect.
            if ((a == AutonomyActionType.Flash && ConditioningControlPanel.Services.UI.DndGuard.ShouldSuppressFlashes())
                || (a == AutonomyActionType.Video && ConditioningControlPanel.Services.UI.DndGuard.ShouldSuppressVideos()))
            {
                ConditioningControlPanel.Services.UI.DndGuard.LogSuppressionThrottled($"Takeover {a}");
                return;
            }
            var previousAutonomy = CompanionCore.AutonomyActionInProgress;
            CompanionCore.AutonomyActionInProgress = () => Autonomy.IsEnabled;
            try
            {
                // WPF :961: the HUD cue, every effect but Comment, only on the announce roll (#534: 0% = silent).
                if (announced) TakeoverAnnouncerOverlay.Announce(AutonomyScheduler.TakeoverEffectLabel(a));
                switch (a)
                {
                    case AutonomyActionType.WallpaperShuffle: _ = TriggerWallpaperChangeAsync(); break;
                    case AutonomyActionType.Flash: CoreFlash.ShowProvider?.Invoke(); break;
                    // WPF AutonomyService.cs:1040 FlashSubliminal(): the card always shows, even under Afterglow alone.
                    case AutonomyActionType.Subliminal: SubliminalWhisperShow.FlashOneShot(); break;
                    case AutonomyActionType.LockCard: CoreLockCard.Show(); break;
                    // No strict override: a Takeover video follows the global StrictLockEnabled (WPF TriggerVideoSafely).
                    // WPF :1216: skipped while browser media plays, checked again when it runs (after the 2 s announce).
                    case AutonomyActionType.Video:
                        if (ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared.ShouldDeferInterruptions) break;
                        TriggerTakeoverVideo();
                        break;
                    case AutonomyActionType.WebVideo: TriggerAutonomyWebVideo(); break;
                    case AutonomyActionType.StartBubbles:
                        if (_bubblesPulse || BubbleOverlay.IsRunning) break;
                        _bubblesPulse = true;
                        CoreBubbles.Start();
                        EndPulseAfter30s(() => { if (_bubblesPulse) { _bubblesPulse = false; CoreBubbles.Stop(); } });
                        break;
                    case AutonomyActionType.BouncingText:
                        if (_bouncingPulse || BouncingTextOverlay.IsRunning) break;
                        _bouncingPulse = true;
                        CoreBouncingText.Start();
                        EndPulseAfter30s(() => { if (_bouncingPulse) { _bouncingPulse = false; CoreBouncingText.Stop(); } });
                        break;
                    case AutonomyActionType.PinkFilterPulse: PulsePinkFilter(); break;
                    // WPF: TriggerGame(forceTest: true) - runs with the engine stopped and the card off.
                    case AutonomyActionType.BubbleCount: CoreEngine.BubbleCount?.Trigger(forceTest: true); break;
                    case AutonomyActionType.Comment: _ = MakeAutonomyCommentAsync(); break;
                    // WPF #1458's "switched off during the announcement" recheck is AutonomyScheduler.Run's.
                    case AutonomyActionType.MindWipe: CoreMindWipe.TriggerOnce(); break;
                    case AutonomyActionType.SpokenMantra: _ = RequestVoiceCommandAsync(allowCommands: false); break;
                }
            }
            finally { CompanionCore.AutonomyActionInProgress = previousAutonomy; }
        }

        private bool WebVideoBlockedByHost() =>
            Games.GameWindow.IsAnyOpen()
            || Games.LinuxRaceHost.InFrontWindow != null
            || Chaos.ChaosRunHost.IsActive
            || ScreenOwningWebHostName() != null
            || Named<Border>("RemoteControlOverlay")?.IsVisible == true;

        private bool CanPerformWebVideo()
        {
            if (_windowClosed || _exitRequested) return false;
            if (CoreSettings.Current.OfflineMode || !HasBrowserEngine) return false;
            var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
            if (media.ShouldDeferNewVideo || media.IsPlaying || media.HoldsScreen) return false;
            if (CoreEngine.Video?.IsPlaying == true || WebVideoBlockedByHost()) return false;
            if (LockCardWindow.InteractionBusy) return false;
            return ResolveAutonomyWebVideoLinks().Count > 0;
        }

        /// <summary>WPF AvatarTubeWindow.ReloadVideoLinks (ccp-bugs #1754): active mod or per-mod user
        /// pool (keeping an explicit empty override empty), HTTPS-only, else the built-in title pool.</summary>
        private IReadOnlyDictionary<string, string> ResolveAutonomyWebVideoLinks()
        {
            if (AutonomyVideoLinks != null)
                return FilterHttpsVideoLinks(AutonomyVideoLinks());

            var modLinks = CoreMods.Service?.GetVideoLinks();
            if (modLinks != null && (modLinks.Count > 0 || CoreMods.Service?.UserEmptiedVideoLinks() == true))
                return FilterHttpsVideoLinks(modLinks);

            if (CoreMods.Service == null
                && CoreSettings.Current is { ActiveModId: { Length: > 0 } mod, VideoLinksByMod: { } byMod }
                && byMod.TryGetValue(mod, out var userLinks) && userLinks != null)
                return FilterHttpsVideoLinks(userLinks);

            return FilterHttpsVideoLinks(CoreModsHooks.KnownVideoLinksProvider?.Invoke() ?? HypnotubeDefaultLinks.KnownVideoTitles);
        }

        private static Dictionary<string, string> FilterHttpsVideoLinks(IReadOnlyDictionary<string, string>? source)
        {
            var filtered = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (source == null) return filtered;
            foreach (var kv in source)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key)
                    && Uri.TryCreate(kv.Value, UriKind.Absolute, out var uri)
                    && uri.Scheme == Uri.UriSchemeHttps)
                    filtered[kv.Key] = kv.Value;
            }
            return filtered;
        }

        /// <summary>WPF AutonomyService.TriggerWebVideoFullscreen (:1581-1671): reserve the fullscreen
        /// slot atomically before picking and navigating, rotate without repeats until exhausted, and
        /// release the claim on failure.</summary>
        private void TriggerAutonomyWebVideo()
        {
            if (_windowClosed || _exitRequested) return;
            if (!CoreSettings.Current.AutonomyCanTriggerWebVideo) return;
            if (CoreSettings.Current.OfflineMode)
            {
                Log.Debug("AutonomyService: Offline mode active, skipping web video");
                return;
            }
            if (!HasBrowserEngine)
            {
                Log.Warning("AutonomyService: Browser engine unavailable, skipping web video");
                return;
            }
            var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
            if (media.ShouldDeferNewVideo)
            {
                Log.Information("AutonomyService: Browser media active (or in cool-off), skipping web video");
                return;
            }
            if (CoreEngine.Video?.IsPlaying == true)
            {
                Log.Information("AutonomyService: Mandatory video playing, skipping web video to avoid stacked playback");
                return;
            }
            if (WebVideoBlockedByHost())
            {
                Log.Information("AutonomyService: Screen owned by another host, skipping web video");
                return;
            }
            if (!media.BeginTakeover(
                    ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Autonomy,
                    () => LockCardWindow.InteractionBusy))
                return;

            var claim = ++_browserMediaClaimGeneration;
            _autonomyWebVideoClaim = claim;
            _autonomyWebVideoActive = true;

            void ReleaseClaim(string reason)
            {
                if (_autonomyWebVideoClaim == claim) _autonomyWebVideoActive = false;
                if (_browserMediaClaimGeneration == claim)
                {
                    LockCardWindow.CancelWebVideoTakeover();
                    if (media.Owner == ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Autonomy)
                        media.OnMediaStopped(reason);
                }
            }

            var links = ResolveAutonomyWebVideoLinks();
            if (links.Count == 0)
            {
                Log.Warning("AutonomyService: No known video links available");
                ReleaseClaim("no-links");
                return;
            }

            var videoList = links.ToList();
            var available = videoList.Where(v => !_shownWebVideos.Contains(v.Key)).ToList();
            if (available.Count == 0)
            {
                Log.Information("AutonomyService: All {Count} web videos have been shown, resetting list", videoList.Count);
                _shownWebVideos.Clear();
                available = videoList;
            }

            var picked = available[Autonomy.Rng.Next(available.Count)];
            var videoName = picked.Key;
            var videoUrl = picked.Value;

            bool opened = false;
            try
            {
                opened = NavigateToUrlInBrowser(videoUrl, autoPlayFullscreen: true, userInitiated: false);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "AutonomyService: Web video navigation threw");
            }

            if (opened)
            {
                _shownWebVideos.Add(videoName);
                Log.Information("AutonomyService: Web video navigation initiated ({Shown}/{Total}) on {Host}",
                    _shownWebVideos.Count, videoList.Count, ConditioningControlPanel.Services.Logging.UrlLog.Host(videoUrl));
                LogCompanionWebVideo(videoUrl, videoName);
            }
            else
            {
                ReleaseClaim("navigation-failed");
                Log.Warning("AutonomyService: Failed to navigate to web video - browser not available");
            }
        }

        private void EndAutonomyWebVideoTakeover(string reason)
        {
            if (!_autonomyWebVideoActive) return;
            _autonomyWebVideoActive = false;
            var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
            if (_autonomyWebVideoClaim != _browserMediaClaimGeneration
                || media.Owner != ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Autonomy
                || (!media.IsTakeover && media.IsPlaying))
                return;
            try { EndWebVideoTakeover(); }
            catch (Exception ex) { Log.Debug("Autonomy: EndWebVideoTakeover: {E}", ex.Message); }
            finally { media.OnMediaStopped(reason); }
        }

        private int _wallpaperGen, _wallpaperStopGen;
        /// <summary>WPF Services/AutonomyService.cs:1158-1165 + WallpaperService.cs:130: one local shuffle, reverted
        /// after the pulse unless Keep is on; a newer pulse or a stop cancels the older revert.</summary>
        internal async System.Threading.Tasks.Task TriggerWallpaperChangeAsync()
        {
            var host = Platform.WallpaperHead.Service;
            if (host == null) return;
            var stopGen = _wallpaperStopGen;
            if (!await host.ShuffleAsync() || stopGen != _wallpaperStopGen) return;
            var gen = ++_wallpaperGen;
            if (CoreSettings.Current.WallpaperEnabled) return;
            PulseTimer(() =>
            {
                if (gen == _wallpaperGen && !CoreSettings.Current.WallpaperEnabled)
                    _ = host.DeactivateAsync();
            }, TimeSpan.FromSeconds(CoreSettings.Current.WallpaperPulseSeconds));
        }

        /// <summary>WPF PulsePinkFilter: boost the tint for 30 s, then hand it back. Skipped while a
        /// session runs (it owns the overlays). <see cref="PinkFilterOverlay.PulseHold"/> keeps the
        /// tint visible until the pulse ends; service ownership is captured before the pulse starts.</summary>
        private void PulsePinkFilter()
        {
            if (App.Sessions?.IsRunning == true || _pinkPulse) return;
            var s = CoreSettings.Current;
            _pinkPulseStartedOverlay = !App.OverlayRunningWithoutPulse; // WPF AutonomyService.cs:1519-1521
            _pinkPulse = true;
            _pinkWasEnabled = s.PinkFilterEnabled;
            _pinkBaseOpacity = s.PinkFilterOpacity;
            s.PinkFilterEnabled = true;
            s.PinkFilterOpacity = Math.Max(30, _pinkBaseOpacity + 15);
            _pinkAppliedOpacity = s.PinkFilterOpacity;   // the setter clamps; restore only if untouched (#441a)
            PinkFilterOverlay.PulseHold = true;
            PinkFilterOverlay.Refresh(this);
            EndPulseAfter30s(() => EndPinkPulse(cancelled: false));
        }

        private void EndPinkPulse(bool cancelled)
        {
            if (!_pinkPulse) return;
            _pinkPulse = false;
            var startedOverlay = _pinkPulseStartedOverlay;
            _pinkPulseStartedOverlay = false;
            var s = CoreSettings.Current;
            s.PinkFilterEnabled = _pinkWasEnabled;
            // WPF CancelActivePulses restores unconditionally; the natural end respects a slider move.
            if (cancelled || s.PinkFilterOpacity == _pinkAppliedOpacity)
                s.PinkFilterOpacity = _pinkBaseOpacity;
            PinkFilterOverlay.PulseHold = false;
            // WPF AutonomyService.cs:574,1604: give an idle pulse's overlay service back.
            if (startedOverlay && !CoreEngine.IsRunning) { SpiralOverlay.Stop(); PinkFilterOverlay.Stop(); }
            else PinkFilterOverlay.Refresh(this);
        }

        private static readonly string[] CommentPhrases =
        {
            "*giggles* I love being with you~", "You're doing so well~", "Such a good {petname}~",
            "Teehee~", "I'm always watching~", "*bounces* Pay attention to me~",
        };

        /// <summary>WPF MakeComment / MakeAICommentAsync: AI through GigglePriority, a preset through
        /// the low-priority Giggle (dropped under an AI request or bubble).</summary>
        internal async Task MakeAutonomyCommentAsync()
        {
            var tube = _avatarTubeWindow;
            if (tube == null) return;
            if (CoreSettings.Current.AiChatEnabled && App.Ai?.IsAvailable == true)
            {
                try
                {
                    if (ConditioningControlPanel.Services.AIService.BrainAdapter.ShouldRouteAmbient(App.Brain,
                        ConditioningControlPanel.Services.Companion.Brain.CompanionBrain.IsEnabled, App.Ai.IsAvailable, null))
                    {
                        var line = await ConditioningControlPanel.Services.AIService.BrainAdapter.ReactAsync(App.Brain!,
                            ConditioningControlPanel.Services.AIService.FrameFormatter.TakeoverCommentEvent());
                        ShowAutonomyComment(line, true);
                        return;
                    }
                    var r = await App.Ai.GetBambiReplyExAsync(TakeoverComment.Prompt);
                    // Refusals are dropped silently on this surface (WPF R2-NEW-H-1).
                    if (r.Refusal == null) ShowAutonomyComment(r.Text, r.IsAiGenerated);
                }
                catch (Exception ex) { Log.Warning("Autonomy: AI comment failed: {Error}", ex.Message); }
                return;
            }
            var phrase = CommentPhrases[Random.Shared.Next(CommentPhrases.Length)];
            tube.Giggle(ConditioningControlPanel.Localization.VocabTokens.Apply(phrase));
        }

        private string? _lastAICommentLine;
        private void ShowAutonomyComment(string? text, bool aiGenerated)
        {
            if (!Autonomy.IsEnabled || string.IsNullOrWhiteSpace(text)
                || TakeoverComment.IsRepeat(_lastAICommentLine, text)) return;
            _lastAICommentLine = text;
            _avatarTubeWindow?.GigglePriority(text, false, aiGenerated: aiGenerated);
        }

        /// <summary>The 30 s pulse clock; tests step it by hand.</summary>
        internal Action<Action, TimeSpan> PulseTimer = (a, t) => DispatcherTimer.RunOnce(a, t);

        private void EndPulseAfter30s(Action end)
        {
            var gen = _pulseGen;
            PulseTimer(() => { if (gen == _pulseGen) end(); }, TimeSpan.FromSeconds(30));
        }

        /// <summary>WPF AutonomyService.SettleSettingPulses (main 8fe2a80a0): a session is about to snapshot
        /// the settings, so a running pink pulse hands its boosted values back first, or the session's
        /// restore made them the user's for good. Only the settings-writing pulse; bubbles and bouncing
        /// text write nothing.</summary>
        internal void SettleAutonomyPulses() => EndPinkPulse(cancelled: true);

        /// <summary>WPF CancelActivePulses: stop only what a Takeover pulse started.</summary>
        internal void CancelAutonomyPulses()
        {
            _pulseGen++;
            _wallpaperGen++;
            _wallpaperStopGen++;
            if (!CoreSettings.Current.WallpaperEnabled) _ = Platform.WallpaperHead.Service?.DeactivateAsync();
            if (_bubblesPulse) { _bubblesPulse = false; CoreBubbles.Stop(); }
            if (_bouncingPulse) { _bouncingPulse = false; CoreBouncingText.Stop(); }
            EndPinkPulse(cancelled: true);
            EndAutonomyWebVideoTakeover("autonomy-stop");
        }

        /// <summary>
        /// The master switch (checkbox or Start/Stop button) after consent. WPF ChkAutonomyEnabled_Changed:
        /// a RUNNING Takeover cannot be stopped under Lockdown (#514); without premium / the free day
        /// the setting saves but nothing starts. Returns the state the switch should show.
        /// </summary>
        internal bool SetAutonomyEnabled(bool on)
        {
            var s = CoreSettings.Current;
            // WPF MainWindow.Autonomy.cs:43-51: the message only - no Stop tripwire for Takeover.
            if (!on && Autonomy.IsEnabled && LockdownActive)
            {
                Log.Information("Lockdown: Takeover stop refused");
                _ = MessageDialog.ShowAsync(this, ConditioningControlPanel.Localization.Loc.Get("title_lockdown"),
                    ConditioningControlPanel.Localization.Loc.Get("msg_you_are_in_lockdown_mode_nyou_cannot_stop_dur"), Dialogs.MessageIcon.Error);   // WPF MessageBoxImage.Stop
                return true;
            }

            s.AutonomyModeEnabled = on;
            CoreSettings.Save();
            if (!on) { Autonomy.Stop(); CancelAutonomyPulses(); UpdateAutonomyButtonState(false); return false; }

            if (!AutonomyScheduler.HasEntitlement)
            {
                Log.Warning("Autonomy Mode enabled but Patreon access missing - service will not start");
                _ = MessageDialog.ShowAsync(this, "Patreon Required",
                    "Autonomy Mode requires Patreon access.\n\n" +
                    "The setting has been saved, but the feature will not activate until you have Patreon access.", Dialogs.MessageIcon.Information);
                Autonomy.Stop();
                UpdateAutonomyButtonState(false);
                return true;
            }
            var started = StartAutonomyFromUser();
            UpdateAutonomyButtonState(started);
            return true;
        }

        private MessageDialog? _autonomyTestDialog;
        private int _autonomyTestGeneration;

        /// <summary>WPF TestTrigger: show diagnostics before the manual action, bypassing cooldown.</summary>
        internal async Task TestAutonomy()
        {
            if (_autonomyTestDialog != null) return;
            var status = Autonomy.GetDiagnosticStatus();
            Log.Information("AutonomyService Diagnostic Status:\n{Status}", status);
            var running = Autonomy.IsEnabled;
            var reason = !AutonomyScheduler.HasEntitlement
                ? "Bambi Takeover requires Patreon access."
                : "Click the green \"Start\" button to enable it, then press Test again.";
            var dialog = _autonomyTestDialog = new MessageDialog(
                running ? "Autonomy Test" : "Autonomy Not Running",
                running ? $"Triggering test action...\n\nCurrent Status:\n{status}"
                    : $"Autonomy Mode isn't running yet.\n\n{reason}\n\nDiagnostic Status:\n{status}",
                showCancel: false);
            var generation = _autonomyTestGeneration;
            try
            {
                await dialog.ShowDialogSafe<bool?>(this);
                if (running && generation == _autonomyTestGeneration) Autonomy.TestTrigger();
            }
            finally { if (ReferenceEquals(_autonomyTestDialog, dialog)) _autonomyTestDialog = null; }
        }

        /// <summary>Panic (key or tray): Takeover stops with everything else and its queued
        /// action is dropped. The saved switch stays on; the user restarts her. Lockdown has
        /// already refused the panic before this is reached.</summary>
        internal void StopAutonomyForPanic()
        {
            Volatile.Write(ref _autonomyStoppedForPanic, 1);
            Interlocked.Increment(ref _profileLoadGeneration);
            _autonomyTestGeneration++;
            _autonomyTestDialog?.Close();   // registered through PanicSurfaces' takeover entry
            Autonomy.Stop();
            CancelAutonomyPulses();
            TakeoverAnnouncerOverlay.CloseActive();   // the queued cues go with the action
            CancelVoicePrompt();   // decisions "Panic ↔ mic": the capture in flight ends, the loop stays armed
        }

        /// <summary>WPF App.xaml.cs:4284: re-arm only on the resume-on-startup opt-in; otherwise the
        /// stale enabled flag is cleared so the switch reads OFF on a fresh launch.</summary>
        private void ResumeAutonomyOnStartup()
        {
            if (AutonomyStoppedForPanic) return;
            var s = CoreSettings.Current;
            if (s.AutonomyResumeOnStartup && s.AutonomyModeEnabled && s.AutonomyConsentGiven)
            {
                if (Autonomy.Start()) Log.Information("Re-armed Takeover on startup (AutonomyResumeOnStartup opt-in)");
            }
            else if (s.AutonomyModeEnabled)
            {
                s.AutonomyModeEnabled = false;
                Autonomy.Stop();
                CoreSettings.Save();
                NamedIfCreated<Tabs.BambiTakeoverTabView>("BambiTakeoverTab")?.SyncFromSettings();
            }
        }

        /// <summary>WPF UpdateAutonomyButtonState: Stop in the mod accent, Start in light green.</summary>
        private void UpdateAutonomyButtonState(bool on)
        {
            var btn = NamedIfCreated<Control>("BambiTakeoverTab")?.FindControl<Button>("BtnAutonomyStartStop");
            if (btn == null) return;
            // A bound TextBlock, not a string: survives a language change and Avalonia's access keys.
            if (btn.Content is TextBlock tb)
                tb.Bind(TextBlock.TextProperty,
                    (global::Avalonia.Data.Binding)new global::ConditioningControlPanel.Avalonia.Localization.StrExtension(on ? "btn_stop_2" : "btn_start_2").ProvideValue(null!));
            btn.Foreground = new SolidColorBrush(on
                ? (Color.TryParse(CoreMods.AccentColorHex, out var c) ? c : Color.Parse("#FF69B4"))
                : Color.FromRgb(144, 238, 144));
        }
    }
}
