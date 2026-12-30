// PORTED from ConditioningControlPanel/Services/Safety/GameSurfaces.cs and MainWindow.xaml.cs
// PanicStopEverySurface (:1934): one list of everything a panic stops, so a new surface is one line here
// instead of a call remembered in each route (P06). The panic key, the tray's Stop everything and the
// spoken safe word all call StopAll; Lockdown refusal, the lock-card/palette/grace-pause rungs, the
// window restore and the double-press exit ladder stay in the routes. Guarded by PanicSurfacesTests.

using System;
using Avalonia.Controls;
using System.Collections.Generic;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows
{
    internal static class PanicSurfaces
    {
        /// <summary>A thing a panic must stop. <paramref name="OwnsTheScreen"/> marks a game-like host:
        /// a press that ends it does not advance the double-press exit ladder (P30, WPF
        /// AnyGameSurfaceOwnsTheScreen). <paramref name="Stop"/> gets the shell the route ran on
        /// (null off the desktop path) and must be idempotent and safe when idle. <paramref name="After"/>
        /// names the surfaces that must stop before this one (a contract, cite WPF or the decision next to it);
        /// PanicSurfacesTests enforces it.</summary>
        internal sealed record Surface(string Id, Action<MainShellWindow?> Stop, Func<bool>? OwnsTheScreen = null, string[]? After = null);

        /// <summary>In stop order; order matters where an entry names <c>After</c>. Add a surface with one
        /// line (and its id to PanicSurfacesTests.SafetyCritical). WPF refs are
        /// ConditioningControlPanel/MainWindow/MainWindow.xaml.cs unless named otherwise. Tests swap it.</summary>
        internal static IReadOnlyList<Surface> All { get; set; } = new Surface[]
        {
            // Mic first (decisions "Panic ↔ mic"): the capture and command chain in flight end before
            // anything can react to them; the wake loop and push-to-talk stay armed.
            // The intake's say-it loops end before the capture abort below reads as silence; WPF GameSurfaces
            // 'intake' -> CloseActive. A game surface: closing it never arms the exit ladder.
            new("intake", _ => IntakeHostWindow.CloseAllForPanic(), IntakeHostWindow.IsAnyOpen),
            new("emergency-exit", _ => EmergencyExitWindow.Current?.Close(), () => EmergencyExitWindow.Current != null),
            // WPF HandlePanicKeyPress / TriggerPanicFromRemote (main 7e14c2870): Circe's Tab opens its ten-minute
            // safety hold on EVERY panic (key, tray, voice, leash gate); the way out is never priced.
            // The Dares cards close (a consent walk ends with them) before "dares" cancels a start on the wire.
            // The slip goes with them, at once: stricter than WPF, whose slip stays up through a panic.
            new("dares-cards", _ => { Dialogs.Dares.DareDebtCard.CloseForPanic(); Dialogs.Dares.DareOfferCard.CloseForPanic(); Dialogs.Dares.DareSlipWindow.CloseForPanic(); }),
            new("dares", _ => Platform.DareHead.StopForSafety()),
            new("chaster-hold", _ => ConditioningControlPanel.Services.Safety.PanicChasterHold.Open("panic")),
            // WPF LeashOnPanicPress, the first thing a panic press does: the leash task parks (kept pending), its
            // video window closes, the gate stands back ten minutes.
            // Row B219: each call in its own try, so a throw never skips the task's own park.
            new("leash-task", sh => { Each("leash-task", () => Platform.LeashSound.StopRefusal(), () => Controls.FriendLeashOffer.StopForPanic(), () => Platform.LeashTaskHost.OnPanicPress(sh)); }),
            // Stricter than WPF: panic must not leave this modal or its delete confirmation open.
            new("personality-studio", _ => Dialogs.PersonalityStudio.CloseForPanic()),
            new("deeper-editor-error", _ => MainShellWindow.CloseDeeperEditorErrors()),
            new("deeper-tutorial", _ => Deeper.DeeperEditorWindow.StopTutorialContinuationForPanic()),
            new("lights-down", _ => Overlays.LightsDownOverlay.CloseAll()), // WPF LightsDownService.cs:89
            // WPF App.xaml.cs KillAllAudio (f4b6705ea6): snow layers clear, radio and winter sounds stop.
            new("winter", _ => Platform.WinterSounds.StopAllForPanic()),
            new("help-video", _ => HelpVideoWindow.CloseCurrent(forPanic: true)), // Stricter than WPF MainWindow.xaml.cs:2017: include tutorial media in stop-all.
            new("emi-ring", _ => EmiDesk.EmiDeskService.Instance.Window?.CloseRing()), // stricter safety: fold on every panic route
            // Stricter than WPF MainWindow.Patreon.cs:1544: panic discards pending trigger edits.
            new("workshop-trigger-editor", _ => Controls.Companion.WorkshopAccordion.CloseTriggerEditorForPanic()),
            new("awareness-observer", _ => App.StopAwarenessObserverForPanic()),   // stricter than WPF: the v2 poll stops
            new("awareness-companion", sh => sh?.NamedIfCreated<Tabs.AwarenessTabView>("AwarenessTab")?.StopCompanionPrivacyForPanic()), // hosted card clocks and armed wipe
            new("tour", _ => Tours.TutorialHead.OnPanic()),                // a guided tour ends by the abandon route (never latched as walked)
            new("nav-window-confirm", sh => { sh?.PageStrip?.CloseConfirm(); sh?.PageStrip?.StopNoteForPanic(); }),
            // WPF GameSurfaces.cs:53-55 backroom/breakout: every web game window (Views/Games/GameWindow).
            new("rain-wardrobe", _ => Platform.RainWardrobeHost.Active?.Dispose(), () => Platform.RainWardrobeHost.Active != null),
            new("sparkle-flight", _ => Games.SparkleFlightDirector.Stop()),   // WPF MainWindow.xaml.cs:1683: stars and bells stop now, nothing stays owed
            // Row B219: each call in its own try, so the prize sheet's close never keeps a game window (a Descent, Goon) open.
            new("games", _ => { Each("games", () => Platform.RaceEngineDownload.Cancel(), () => Games.PrizeSheetHost.CloseForPanic(), () => Games.GameWindow.CloseAllForPanic()); },
                () => Games.GameWindow.IsAnyOpen() || Games.PrizeSheetHost.IsOpen),   // the counter sheet too (WPF GameSurfaces.cs:66)
            // WPF GameSurfaces.cs "vr" (7.4.7): the player's headset. Up while its heartbeat says it is inside a session; the stop
            // tells it to leave (POST /api/vr/stop, reason panic) on a worker, so a panic press never waits on the network, and the
            // home bridge closes until the player acts on this PC again. The headset's own exit stays local.
            new("vr", _ => App.Vr?.StopFor(ConditioningControlPanel.Services.Vr.VrWire.StopPanic), () => App.Vr?.HeadsetInside == true),
            // WPF KillAllAudio App.xaml.cs:1310. "games" refuses later cues too; the remote and blink stops leave the window open.
            new("goon-toys", _ => ConditioningControlPanel.Services.GoonGame.GoonToyCues.Stop()),
            // The 3D companion's dressing room (a try-on page in the panel's counter sheet): cut, like the counter sheet.
            new("dressing-room", _ => Games.DressingRoomHost.CloseForPanic(), () => Games.DressingRoomHost.IsOpen),
            // Her look bake (a hidden page rendering her tube clips): dropped now, nothing bakes for ten minutes.
            new("look-bake", _ => Platform.Avatar3dLookBaker.StopForPanic(), () => Platform.Avatar3dLookBaker.Baking != null),
            new("upgrade-intro", MainShellWindow.StopUpgradeIntroForPanic),
            new("deeper-nudge", MainShellWindow.StopVideoEnhanceNudgeForPanic),
            new("arrow-cards", sh => sh?.CloseArrowCardsForPanic()),   // stricter than WPF: they never hold the keyboard, so Escape does not reach them
            new("online-licence", MainShellWindow.CloseOnlineLicenceCardForPanic),   // stricter, as upgrade-intro: closes unseen, owed next launch
            new("home-profile-notice", _ => { Platform.StartupLadder.CancelModal("home-profile-notice"); Platform.AppUpdater.HomeProfileDialog?.Close(); }),   // stricter than WPF; a queued one stays owed
            new("ollama-notice", _ => { Platform.StartupLadder.CancelModal("ollama-notice"); Platform.OllamaNotice.Dialog?.Close(); }),   // a queued one stays owed
            new("first-show", _ => WelcomeShow.FirstShowService.Stop()),   // WPF MainWindow.xaml.cs:1553, before CancelPendingAi
            new("super-preview", _ => global::ConditioningControlPanel.Avalonia.Controls.Super.SuperPreview.End(panic: true)),   // WPF MainWindow.xaml.cs:1635: the weekly try is cut
            // WPF KillAllAudio App.xaml.cs:1847 stops Flash; stamp dismissal is stricter.
            new("quest-stamps", sh => sh?.StopQuestStampsForPanic()),   // #3235 HideStampPopup, then the stamped pop (flash, scale) resets
            new("quest-voice", _ => ConditioningControlPanel.Services.Flash.FlashCelebrationVoice.Stop()),
            new("voice-capture", sh => sh?.CancelVoicePrompt(), After: ["intake"]),   // intake loops end before the mic abort
            new("wake-calibration", sh => sh?.CancelWakeCalibration()),   // stricter than WPF, which never cancelled it: the mic closes now
            // decisions "Panic <-> mic": capture and the command chain end first; WPF :1553 FirstShowService.Stop() before CancelPendingAi.
            // WPF ConversationPage.xaml.cs:42 cancels on unload; keep the old lane's stricter explicit panic stop.
            new("companion-conversation", sh => sh?.NamedIfCreated<Tabs.CompanionTabView>("CompanionTab")
                ?.FindControl<Controls.Companion.V2.ConversationPage>("Conversation")?.StopForPanic()),
            new("ai-followups", _ => MainShellWindow.CancelPendingAi(), After: ["voice-capture", "first-show"]),
            new("local-ai", _ => Platform.LocalAiHead.Manager.Panic()),   // the engine and any download; stays off until the user acts
            // The line above cancels the test, so that no next step follows this one's stop.
            new("local-ai-stress", _ => Platform.LocalStressLoad.StopCurrent(), After: ["local-ai"]),
            // WPF MainWindow.xaml.cs:1732: standalone Lab minigames first; the engine stop never reaches them.
            new("blink-trainer", _ => Overlays.BlinkTrainerSession.Stop()),
            new("gaze-minigame", _ => Lab.GazeMinigame.GazeMinigameWindow.CloseAllForPanic(), Lab.GazeMinigame.GazeMinigameWindow.IsAnyRunning),   // ends before the camera stop below
            new("quiz", _ => QuizWindow.ForceCloseAll()), // WPF MainWindow.xaml.cs:2080
            new("announcement", _ =>
            {
                try { Platform.StartupLadder.CancelDeferred(); }
                finally { AnnouncementPopup.CloseForPanic(); }
            }),
            new("promo-card", _ => PromoCardWindow.CloseForPanic()), // tray and voice; the key closes it first (PanicKey.cs), a controller trigger_panic in App.RemoteQuests.cs
            // WPF MainWindow/MainWindow.xaml.cs:2104 KillAllAudio: stop level-up audio, plus interaction flashes.
            new("shell-hero", sh => sh?.StopHeroForPanic()),   // also the companion milestone sound: one WPF PlayLevelUpSound handle
            new("mantra-chant", _ => Platform.MantraChantHost.StopForPanic()), // WPF App.xaml.cs:1880: stop and clear opt-in
            // WPF KillAllAudio (App.xaml.cs:1853) stops the audio player with a playlist first, and the panic tail
            // repeats it on its own (MainWindow.xaml.cs:2121). The list stays.
            new("audio-playlist", _ => App.StopAudioPlaylist()),
            // WPF RadioService: WinterSeason.Panic -> Stop(); WinterSeason is not on this head yet, so PanicSurfaces stops it directly.
            new("radio", _ => Platform.RadioService.StopForPanic()),
            new("companion-audio", _ => CompanionEffects.StopAudio()),     // WPF b1a39bc77 KillAllAudio -> Audio.StopSound
            new("mantra", _ => MantraWindow.StopForPanic()),                // WPF KillAllAudio -> Mantra?.Dispose()
            new("chaos", _ => Chaos.ChaosRunHost.ForceShutdown(), () => Chaos.ChaosRunHost.IsDescending),
            new("chaos-hub-music", _ => Chaos.ChaosHubWindow.StopMenuMusicForPanic()),
            new("chaos-flash", _ => Overlays.ChaosFlashOverlay.CloseActive()),   // WPF ForceShutdown :3175; a run-less glitch wash too
            new("backroom-overlays", _ => BackRoom.RoomOverlays.StopAll()),   // the room's wash, gif-from, Loom spiral and tunnel, gone at once
            // WPF ChaosModeService.ForceShutdown (:3176) closes the rain; it also runs outside a run (trigger bubble, Emi, BackRoom).
            new("gif-cascade", _ => Chaos.ChaosGifCascadeOverlay.CloseActive()),
            // WPF ForceShutdown :3177 ChaosAnnouncerOverlay.CloseActive: queue dropped, window closed, run or not.
            new("chaos-announcer", _ => Chaos.ChaosAnnouncerOverlay.CloseActive()),
            new("chaos-dvd", _ => Chaos.ChaosDvdOverlay.CloseActive()),   // WPF ForceShutdown -> ChaosDvdOverlay.CloseActive (:3179)
            new("chaos-cursor-glow", _ => Chaos.ChaosCursorGlowOverlay.CloseActive()),   // WPF ForceShutdown :3183 closes the halo
            new("chaos-vibe-trail", _ => Chaos.ChaosVibeTrailOverlay.CloseActive()),   // WPF ForceShutdown :3184; also when no run owns it
            new("chaos-estim", _ => Chaos.ChaosEStimOverlay.CloseActive()),   // lightning + cursor halo (WPF ChaosModeService.cs:3185)
            new("chaos-field-fx", _ => Overlays.ChaosFieldFxOverlay.CloseActive()),   // WPF ChaosModeService teardown CloseActive
            new("chaos-skia-fx", _ => Chaos.ChaosSkiaFxOverlay.CloseActive()),   // WPF ForceShutdown -> ChaosSkiaFxOverlay.CloseActive; also outside a run
            new("chaos-intro", _ => Chaos.ChaosIntroWindow.CloseForPanic()),   // the modal first-run card (WPF left it up)
            // WPF :2000: non-Escape panic closes the palette without consuming its Escape rung.
            // WPF MainWindow.xaml.cs:2042-2055 stops media; retained previews are also cleared here.
            new("scrolller-web", _ => Controls.WebHost.StopScrolllerForPanic()),
            new("browser-discovery", sh => sh?.Named<Tabs.SettingsTabView>("SettingsTab")?.StopBrowserDiscoveryForPanic()),
            new("help-popover", _ => global::ConditioningControlPanel.Avalonia.Controls.HelpPopover.CloseActive()), // WPF MainWindow.xaml.cs:2169
            new("notification-history", sh => sh?.CloseNotificationHistoryPopup()),
            new("settings-palette", _ => SettingsPaletteWindow.CloseIfOpen()),
            new("perfect-week-bonus", _ => App.StopPerfectWeekBonus()), // WPF SkillTreeService.cs:535-563; close every new popup on panic.
            // WPF PanicStopEverySurface (:2003): the toys go to zero, bypassing throttles and gates.
            new("keyword-highlights", _ => Overlays.KeywordHighlightOverlay.CloseAll()),
            new("keyword-comments", _ => Platform.KeywordAvatarComment.CancelPending()),
            // Owner call 2026-10-10: panic switches keyword triggers off (master, saved screen read) and stops
            // their sources; the Awareness tab repaints if it is up. Stricter than WPF main (clip + quiet only).
            new("keyword-triggers", sh =>
            {
                if (!Platform.KeywordTriggerHead.SwitchOffForPanic()) return;
                var tab = sh?.NamedIfCreated<Tabs.AwarenessTabView>("AwarenessTab");
                tab?.SyncAwarenessTabUi();
                tab?.KeywordPanel?.SyncFromSettings();
            }),
            // EMI's tutorial street: the map closes, and its notes and chimes stop.
            new("tutorial-street", _ => Street.StreetSfx.Panic()),
            // Cancel pending browser audio work before zeroing toys (WPF AudioSyncService.cs:331;
            // MainWindow.xaml.cs:2066,2112). Otherwise decoding may finish after panic and resume haptics.
            new("audio-sync", _ => Platform.AudioSyncHost.Service?.StopSync()),
            // The funscript first: its RenderTick writes positions through SetPositionAsync, which the
            // 400 ms panic mute does not cover, and it would otherwise run until "engine" closes the video.
            new("haptics", _ => { try { CoreHaptics.Service?.FunScript.OnVideoStopped(); } finally { CoreHaptics.Service?.PanicStop(); } }, After: ["audio-sync"]),
            new("remote-haptics", _ => RemoteCommands.StopHaptics()),   // decisions 2026-10-08
            new("takeover", sh => sh?.StopAutonomyForPanic()),           // WPF KillAllAudio -> Autonomy.Stop
            // WPF App.xaml.cs:2023 KillAllAudio: Studio > Wallpaper's collage first (Run with CCP or not), then the Takeover picture.
            new("wallpaper", _ => Platform.WallpaperHead.PanicStop(), After: ["takeover"]),
            // WPF RunPanicStopTail StopEngine/StopAdHocEffects: pauses a running session; OnEngineStopped
            // then ends Takeover pulses, desktop overlays (subliminal/whisper, mind wipe, spiral, video,
            // bubbles, pink filter), pop quizzes and open lock cards.
            // programs 3a (P06, docs/avalonia-decisions.html): today's program session ENDS, not pauses, so
            // a panic never leaves a program run holding the screen; foreign sessions stay paused below.
            new("program-moments", sh => sh?.NamedIfCreated<Tabs.ProgramsTabView>("ProgramsTab")?.StopProgramMomentsForPanic()),
            new("program-session", sh => { if (sh != null) sh.EndProgramSessionQuietly("panic"); else App.Programs?.StopProgramSessionIfRunning("panic"); }),
            new("programs-fx", sh => sh?.NamedIfCreated<Tabs.ProgramsTabView>("ProgramsTab")?.StopProgramFxForPanic()),
            // WPF MainWindow.xaml.cs:2121 Step("video", ForceCleanup): ends the run outright (a looping short clip
            // included), first in the media block and before the tail's StopEngine.
            new("mandatory-video", _ => Overlays.MandatoryVideoOverlay.Instance.Scheduler.ForceCleanup()),
            // WPF b9368d963 (MainWindow.xaml.cs PanicStopEverySurface "web video" / "Deeper player"): page video and the
            // Deeper player kept playing after a panic. WPF :2045-2046 media block, before the tail's StopEngine.
            new("browser-media", sh =>
            {
                // WPF PanicEndBrowserMedia -> BrowserMedia.ForceEndCore("panic"): the session and its tick end too.
                try { (sh ?? MainShellWindow.Current)?.PanicPauseBrowserMedia(); }
                finally { ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared.OnMediaStopped("panic"); }
            }),
            new("deeper-player", _ => Deeper.EnhancementPlayerWindow.PanicPauseAll()), // WPF MainWindow.xaml.cs:2067
            // WPF :1554 CancelPendingAi (right after FirstShowService.Stop :1553) runs long before StopEngine (:1838); :1721-1732 game
            // surfaces and Lab minigames (GameSurfaces.cs:50 'chaos') close before RunPanicStopTail (:1733); :1819 KillAllAudio
            // (App.xaml.cs:1780 Mantra.Dispose), :1797 remote haptics, :2003 haptics PanicStop and :1822 Autonomy.CancelActivePulses
            // all precede StopEngine. WPF MainWindow.Leash.cs LeashOnPanicPress is the first thing a panic press does,
            // so the leash task parks before StopEngine and before its lock card closes.
            // WPF MainWindow.xaml.cs:1900-1902: panic is a manual stop for this schedule.
            new("scheduler", sh => sh?.Scheduler.NotePanic(CoreSettings.Current, sh.SchedulerNow())),
            new("event-fx", sh => sh?.StopEventFx()), // release transient celebration surfaces
            new("engine", _ => MainShellWindow.StopEngine(),
                After: ["lights-down", "companion-audio", "audio-playlist", "radio", "ai-followups", "blink-trainer", "gaze-minigame", "chaos", "mantra", "haptics", "remote-haptics", "takeover", "leash-task", "browser-media", "deeper-player", "mandatory-video", "scheduler"]),
            new("super-stage", _ => global::ConditioningControlPanel.Services.Super.SuperStageHost.Stop(), After: ["engine"]),
            new("undertow", _ => Overlays.UndertowOverlay.Stop()), // WPF BrainDrainLayer.ReleaseCaptures -> StopUndertow
            new("brain-drain", _ => Overlays.BrainDrainOverlay.CloseAll()), // WPF StartStop.cs:531
            new("bouncing-text", _ => Overlays.BouncingTextOverlay.Stop()), // WPF BouncingTextService.cs:169-171; also standalone runs
            new("bank-fx", sh => sh?.StopBankFx()), // WPF BankFx.cs:635 abort contract; P06
            new("bubble-host", _ => { Overlays.BubblePayloadHost.Stop(); Overlays.BubbleOverlay.EndChaos(); Overlays.BubbleOverlay.Stop();
                Overlays.PinkFilterOverlay.CloseAll(); Overlays.SpiralOverlay.CloseAll(); }),
            new("chaster-trailer", _ => Tabs.ChasterTabView.StopTrailersForPanic()),
            new("voice-overlays", _ => { Overlays.SpiralOverlay.Stop(); Overlays.SpiralOverlay.CloseAll(); Overlays.PinkFilterOverlay.Stop(); Platform.OverlayZOrder.Stop(); }, After: ["engine"]),
            new("flash", _ => { Overlays.FlashOverlay.CloseAll(final: false); ConditioningControlPanel.Services.Flash.RemoteFlashSource.CleanupCache(); }), // Includes standalone pops and mid-Shatter exits.
            new("brain-drain-audio", _ => Platform.BrainDrainPlayer.Instance?.Stop()),
            // WPF StopEngine -> MainWindow.StartStop.cs:505 App.SkillTree?.Stop(): the 3x ends with/after the engine.
            new("enhancement-purchase", _ => Tabs.EnhancementsTabView.ClosePurchaseDialogsForPanic()),
            new("pink-rush", _ => PinkRushHost.Stop(), After: ["engine"]),                 // WPF StopEngine -> SkillTree.Stop: the 3x ends
            // WPF :1978 "corner GIFs": the standalone Spiral-card slots close (settings untouched) and queued ones cancel;
            // :1974-1978 the engine-owned session GIF goes first, these standalone slots after it.
            new("corner-gif", _ => Overlays.CornerGifOverlay.StopAll(), After: ["engine"]),
            // P06 (base): stop an intro that has not reached its wake chain; WPF EmiDeskService.cs:677-689 (PR #3319)
            // then arms panic quiet even while she is away.
            new("emi-desk-feedback", _ => { EmiDesk.EmiDeskService.Instance.Window?.StopDeskEquipment(); EmiDesk.EmiDeskWindow.StopClosedDeskEquipment(); EmiDesk.EmiDeskService.Instance.Window?.StopChainForPanic(); EmiDesk.EmiDeskService.Instance.PanicSilence(); }),
            // WPF :1981-1982 "tube speech"/"avatar voice": cut her line, drop the queue/animations and the bubble.
            // WPF :1978-1981: after the corner GIFs.
            new("tube-speech", sh => (sh?.Tube ?? AvatarTube.AvatarTubeWindow.Live)?.PanicSilence(), After: ["corner-gif"]),
            // WPF LockCardService.Stop(dismissOpenCards: true); :2041 StopAdHocEffects closes lock cards after the engine/media stop.
            new("foreground-grab", _ => Platform.ForegroundGrab.CancelPending()),
            new("lock-cards", _ => MainShellWindow.StopLockCards(), After: ["engine", "leash-task"]),
            // The "via Scrolller" chip goes at once on panic, never by its release fade (WPF closes every surface that
            // held it in the same pass); after the picture surfaces so nothing re-holds it.
            new("scrolller-credit", _ => global::ConditioningControlPanel.Avalonia.Controls.ScrolllerCreditChip.CloseForPanic(), After: ["bubble-host", "flash"]),
            new("speak-cue", _ => Overlays.SpeakCueOverlay.CloseActive()),   // WPF: Deeper stop -> SpeakPromptSession.StopCue -> HideCue
            // P06: also dismiss the knowledge-link modal added to the Links page.
            new("companion-knowledge-editor", _ => Dialogs.KnowledgeLinkEditorDialog.CloseForPanic()),
            new("discord-share-prompt", sh => sh?.CloseAchievementSharingForPanic()),
            new("companion-community", _ => Controls.Companion.Runtime.WorkshopCommunityCell.StopForPanic()), // P06: old lane also closed these modals.
            new("roster-personality", _ => Controls.Companion.WorkshopAccordion.CloseRosterMessagesForPanic()),
            new("companion-transcript", _ => Controls.Companion.CompanionTranscriptWindow.CloseForPanic()),   // P06; WPF left the History modal up
            new("screen-shake", _ => Deeper.ScreenShake.Stop()),
            new("possession", _ => { Possession.PossessionAvaloniaHead.Warden?.Stop(); App.Possession?.UndoAll(); Possession.PossessionRuntime.UndoAllLive(); Possession.WhereYouAreScene.UndoAllLive(); Possession.XpDrainEffect.UndoAllLive(); Possession.RailSweepScene.UndoAllLive(); Possession.TheCountScene.UndoAllLive(); }),   // every touched control gets its own transform back now (WPF PossessionDirector.UndoAll)
            // WPF Features/VideoFeatureControl.xaml.cs:533 error box; also close it on panic.
            new("video-test-error", _ => Features.VideoFeatureControl.CloseTestErrorsForPanic()),
            new("chaster-booked-pop", _ => Overlays.ChasterBookedPop.CloseAll()),
            new("attention-test", _ => Overlays.AttentionTestTarget.CloseAll()),   // the style editor's Test target (P06; WPF left it up)
            new("inbox-notice", _ => Dialogs.InboxNoticeCard.CloseForPanic()),   // dismiss without running its actions; WPF ConditioningControlPanel/Dialogs/InboxNoticeCard.cs:35 closes it action-free on Escape
            // WPF MainWindow.xaml.cs:2101 "audio unduck": other apps come back up. That pass runs before WPF's StopEngine;
            // After: engine mirrors StopEngineCore's unduck (StartStop.cs:547). Panic only: the plain Stop does not unduck here yet.
            new("audio-duck", _ => Platform.LibVlcAudio.Instance?.ForceUnduck(), After: ["engine"]),
            new("descent-fuse", _ => DescentFuseWindow.ForceCloseAll()), // WPF StartStop.cs:525
            new("deeper-player-fullscreen", _ => Deeper.EnhancementPlayerWindow.ForceExitFullscreenAll()), // WPF player:2500-2511
            new("deeper-editor-audio", _ => Deeper.DeeperEditorWindow.PauseAllForPanic()),   // P06; WPF left it playing
            new("friend-notices", _ => Overlays.FriendNotices.CloseAll(fold: true)), // P06, same fold as knock cards; WPF FriendsLanding.cs:66
            new("knock-cards", _ => Overlays.KnockCard.FoldAll()),   // P06; WPF left them up. Folded as Later: they wait in the Inbox
            new("gaze-debug-cursor", _ => Overlays.GazeDebugCursor.CloseActive()),
            new("gaze-refine", _ => { Platform.GazeFocus.Instance.Stop(); Platform.GazeFocus.CloseRefineForPanic(); }), // stricter than WPF: the camera stop is last and fire-and-forget
            new("quick-recal", _ => WebcamQuickRecalWindow.CloseAllForPanic()),
            new("mod-creator-preview", _ => ModCreatorWindow.StopPreviewsForPanic()), // Creator-owned audio, like close/reset; stricter than WPF.
            new("asset-preview", _ => MiniPlayerWindow.CloseAllForPanic()),  // Library local and encrypted-pack previews (P06; WPF left the preview open)
            new("input-popups", _ => global::ConditioningControlPanel.Avalonia.Controls.InputPopupFx.CloseAllForPanic()),
            new("help-tooltips", _ => global::ConditioningControlPanel.Avalonia.Controls.ToolTipLifetime.CloseAll()), // WPF help lifetime :750; stricter panic cleanup
            new("launcher-update-press", _ => LauncherWindow.StopUpdateChipPressForPanic()),
            new("launcher-wordmark-sheen", _ => LauncherWindow.StopWordmarkSheenForPanic()),
            new("launcher-running-dot", _ => LauncherWindow.StopRunningDotForPanic(), After: ["engine"]),
            new("launcher-notes", _ => LauncherWindow.CloseNotesForPanic()),
            new("launcher-friends", _ => LauncherWindow.CloseFriendsForPanic()),
            // Stricter than WPF (lane y46): the rail drawer's worded results and a Remove / Block question now outlive
            // a fold as WPF's do, so a panic folds the rail drawer and forgets them, as the launcher's does.
            new("shell-friends", sh => sh?.FindControl<global::ConditioningControlPanel.Avalonia.Views.Controls.FriendsRailChip>("FriendsChip")?.CloseDrawerForPanic()),
            new("launcher-lobby-claim", _ => LauncherWindow.CancelLobbyClaimForPanic()),
            // A help card or menu caught in its 150 ms fade-out (FadePopup, WPF PopupAnimation Fade) closes now, never half-faded.
            new("popup-fades", _ => global::ConditioningControlPanel.Avalonia.Controls.FadePopup.SettleAll()),
            // Stricter than WPF MainWindow.xaml.cs:1934-2013: retire calibration before camera teardown.
            new("webcam-calibration", _ => WebcamCalibrationWindow.CloseAllForPanic()),
            // Safety-adjacent: panic stops Dares counting and releases any camera check opened by the meter.
            new("dare-meter", _ => Platform.DareMeterHead.StopForPanic(), After: ["engine"]),
            // WPF MainWindow.xaml.cs:2178 Step("interaction queue", ForceReset), the last step of the pass (only the fire-and-forget camera teardown, decision C, comes after it): every queued
            // card, quiz, video or game is dropped and the web-video slot freed, whatever the steps above completed.
            new("interaction-queue", _ => LockCardWindow.ForceResetQueue(), After: ["engine", "lock-cards", "browser-media", "mandatory-video"]),
            new("camera", _ => MainShellWindow.StopCameraForPanic(), After: ["gaze-minigame", "webcam-calibration"]),   // decision C: last, fire-and-forget; gaze reads it
        };

        /// <summary>The rows whose only job is to stop a toy (review Y4, Y5; rows B23, B24). The six-blink stop runs
        /// them (hard rule 6: never more permissive than the panic key). A new row that only stops a toy goes here
        /// too (BlinkStopTests).</summary>
        internal static readonly string[] ToyStopIds = { "goon-toys", "audio-sync", "haptics", "remote-haptics" };

        /// <summary>Row C47: the mixer's immediate stop (the "haptics" row's own <c>PanicStop</c>: every layer zeroed
        /// under the mixer's lock, a 400 ms mute, the providers' all-stop started and left to run on its own), called
        /// FIRST by <see cref="StopAll"/>, the six-blink stop and the Haptics page's PANIC STOP, so the toys go quiet
        /// before the window-thread rows and the audio-sync row's wait of up to 1 s. It never waits on this thread.
        /// The registry's toy rows still run afterwards and send the stop again. Tests swap it.</summary>
        internal static Action ToysOffFirst { get; set; } = () => CoreHaptics.Service?.PanicStop();

        /// <summary>Row B219: the calls of one row, each in its own try with a warning, so one that throws never skips
        /// the next call of the same row.</summary>
        private static void Each(string row, params Action[] calls)
        {
            foreach (var call in calls)
            {
                try { call(); }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "Panic: a step of the {Id} row failed", row);
                    // Row C66: the trace line the pass wrote for a failing row before B219 guarded its calls.
                    try { Platform.VideoDiag.Log("PANIC", $"stop-all step '{row}' failed: {ex.Message}"); } catch { }
                }
            }
        }

        /// <summary>Runs <see cref="ToysOffFirst"/>. Never throws.</summary>
        internal static void StopToysFirst()
        {
            try { ToysOffFirst(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Toy stop first failed"); }
        }

        /// <summary>The toy rows of the registry, in registry order, and nothing else (row B24, the Haptics page's
        /// PANIC STOP): no quiet aftermath, no Chaster hold, no video, session or engine stop. A toy stop, not a
        /// panic. One failing row never skips the rest. Never throws.</summary>
        internal static void StopToys(MainShellWindow? shell = null)
        {
            foreach (var s in All)
            {
                if (Array.IndexOf(ToyStopIds, s.Id) < 0) continue;
                try { s.Stop(shell); }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Toy stop: {Id} failed", s.Id); }
            }
        }

        /// <summary>WPF AnyGameSurfaceOwnsTheScreen. Sample BEFORE <see cref="StopAll"/>.</summary>
        internal static bool AnyOwnsTheScreen()
        {
            foreach (var s in All)
            {
                try { if (s.OwnsTheScreen?.Invoke() == true) return true; }
                catch (Exception ex) { Serilog.Log.Warning(ex, "Panic: {Id} screen probe failed", s.Id); }
            }
            return false;
        }

        /// <summary>The ids of the surfaces that own the screen now (WPF MainWindow.xaml.cs:1866's trace line).</summary>
        internal static List<string> OwningIds()
        {
            var ids = new List<string>();
            foreach (var s in All)
            {
                try { if (s.OwnsTheScreen?.Invoke() == true) ids.Add(s.Id); }
                catch { }
            }
            return ids;
        }

        /// <summary>Stops every surface in order. One failing stop never skips the rest. Never throws.</summary>
        internal static void StopAll(string reason, MainShellWindow? shell = null, bool aftermathArmed = false)
        {
            StopToysFirst();   // row C47: the toys before every other row; the "haptics" row stops them again below
            // WPF MainWindow.xaml.cs:1670: quiet precedes teardown. The key already armed it.
            if (!aftermathArmed) ConditioningControlPanel.Services.Safety.PanicAftermath.ArmQuiet();
            Serilog.Log.Information("Panic: stopping every surface ({Reason})", reason);
            shell ??= MainShellWindow.Current;
            // WPF MainWindow.xaml.cs:2088-2097, 2179-2181: the pass is timed step by step, a failed step and the
            // end of the pass go to the video/panic trace a bug report attaches.
            var trace = Platform.StopTrace.Begin("panic stop-all");
            foreach (var s in All)
            {
                try { s.Stop(shell); }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "Panic: {Id} stop failed", s.Id);
                    Platform.VideoDiag.Log("PANIC", $"stop-all step '{s.Id}' failed: {ex.Message}");
                }
                trace.Mark(s.Id);
            }
            Platform.MemoryTrim.Trim("panic", compactLoh: true);
            trace.Finish();
            Platform.VideoDiag.Log("PANIC", "stop-all pass complete");
        }
    }
}
