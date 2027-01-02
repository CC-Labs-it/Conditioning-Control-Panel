# First Apple silicon checks

The [combined run](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53200198949/job/164745362742) checked out `ed79714bcbd39dfaf427b4b1a66a3e8884befce8` on macOS 15.8.3, arm64, with .NET 10. This was an internal staging build. None of these probes establishes that the installed product is ready.

| Check | Evidence | Still open |
| --- | --- | --- |
| Startup | The offline harness recorded window 31 belonging to app PID 5830 and [uploaded a window capture](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53200198949/artifacts/18426456362). | Visual review of this exact image is pending. Recheck launch from an extracted bundle. |
| Bundle | The probe failed during signing. The [first evidence archive](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53200198949/artifacts/18425832781) identifies Avalonia.Controls.ColorPicker.dll as the subcomponent in the run handoff. | Sign the nested native files first, seal the managed files as resources and verify the extracted app and foreground splash. |
| Overlay | The probe completed in regular and accessory mode. Window metadata alone cannot establish what appeared over a different full-screen app. | Check passivity after every level change, Spaces, multiple displays and the Dock. |
| Emergency shortcut | The isolated receiver completed its registration and rebind check. | Verify a physical press with no grants, app in background, including Secure Input. The registration check does not exercise the product stop path. |
| Video | The previous report for the [probe evidence](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53200198949/artifacts/18425832781) records an arm64 frame sink run with 298 plugins. | Exercise actual playback in the app, seek and stop. |
| Sound | The runner listed two input and two output devices including both defaults. Offline rendering consumed and returned 4,410 silent frames at 44.1 kHz. | A person must listen. No microphone signal or speaker output was verified. |
| Home | The previous evidence reports playback and bridge success but startup readiness, profile application and folder use all false. | Verify persistence across restart and isolation when changing profiles. A page load alone is insufficient. |

The [first test group](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53200198949/artifacts/18426012891) and [coverage totals](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53200198949/artifacts/18431324535) must be read together. There were 23,891 test executions including both migration modes. Of these, 23,400 passed, 176 were skipped by the existing suite and 315 failed.

| Tests | Failures |
| --- | ---: |
| Shared engine | 40 |
| Snapshots | 2 |
| UI shards 0 through 8 | 25, 6, 20, 2, 4, 19, 21, 35, 141 |
| UI total | 273 of 14,236 |
| All failures | 315 |

The [last shard](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53200198949/artifacts/18432920923) accounts for 141 failures. In 114 cases the first error names OpenCV availability or initialization and six name LibVLC loading. Across the complete run, 32 failures report that the certificate loader cannot use EphemeralKeySet. Six single-instance cases explicitly report a Unix socket path longer than the platform limit. These counts describe the observed errors. Additional causes remain unconfirmed.

## Follow-up runs

The [window-only screenshot and report](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53236906545/artifacts/18440492368) from [job 164862924272](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53236906545/job/164862924272) show the real dashboard at 68e59f4f3d4dc4282d4c238e107ce323f7162073, PID 4379, window 32. The dashboard was inspected. The runner used an isolated profile without driving the UI or starting a session. This covers startup and visible layout only.

The [packaging check](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53234911587/job/164856475142) verified 308 nested signatures, the outer seal and the extracted ZIP with ad hoc signing. Its foreground splash check ran with PID 8660. This test did not use a distribution identity or notarization.

The [WebKit runner](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53233484203/job/164851805329) verified a marker after restart and its absence with a different folder. That establishes profile separation on the local fixture. Revoking a profile's identity does not prove that the system erased the underlying data store.

The [native checks](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53232767829/job/164849477988) passed 56 media and camera-fixture cases, 103 shared loopback cases and 49 instance cases. No microphone, camera, loudspeaker or private account was required. The [path and pixel run](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53235266710/job/164857626716) passed 46 focused engine cases. Two original image snapshots remained different at the unchanged threshold. Focused runs cannot be subtracted from the original failure count.

The [subsequent combined test](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53238546623/job/164868175419) checked out `55a26361b9212d06f65a55fe46ba4abb66f05609`. The [dashboard](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53238546623/artifacts/18442210679) for PID 4793, window 32 was inspected. The [local Home fixture](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53238546623/artifacts/18441896146) passed all 26 programmatic checks, including restart, switching folders, main-frame injection and exclusion of a loaded child frame. The same run passed 16 shared cases and 64 UI cases with nine existing skips. No external page or account was used.

A separate [mounted disk check](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53237655643/artifacts/18441851061) at `2d65090515` verified 323 nested signatures. It saw the foreground splash and a successful exit on SIGTERM, with a generic permission-denied diagnostic whose origin is not confirmed. All 39 large-file placeholders remained placeholders. The ad hoc test retained only the small diagnostic.

## Failed methods

Each row counts individual failed cases, including theory rows. Test arguments, profile paths and raw output are omitted. This inventory does not authorize skips or change the Windows or Linux baseline.

| Cases | Method |
| ---: | --- |
| 2 | `CCP.Avalonia.Snapshot.Tests.VerifiedRowSnapshotTests.VerifiedRowRenderIsLocked` |
| 1 | `CCP.Avalonia.Tests.AmbientFxSkiaCompositingTests.SharedPlusLayerIsolatesBackgroundGlowCoreAndSheenAngle` |
| 1 | `CCP.Avalonia.Tests.AudioOutputBreakerTests.TheEleventhConcurrentOneShotIsRefused` |
| 1 | `CCP.Avalonia.Tests.AudioOutputBreakerTests.TheSafetyTimerFreesAClipThatNeverReportsItsEnd` |
| 1 | `CCP.Avalonia.Tests.BillboardCtaTests.CtaShineLeavesOpaqueLabelPixelsUnchanged` |
| 1 | `CCP.Avalonia.Tests.BlinkStopTests.TheCameraPillShowsAndStopsTheCamera` |
| 2 | `CCP.Avalonia.Tests.BlinkTrainerSessionTests.AnimatedAsset_LoopsOnTheOverlay_AndStopDropsTheLoop` |
| 1 | `CCP.Avalonia.Tests.BlinkTrainerSessionTests.Duration_AutoStops` |
| 1 | `CCP.Avalonia.Tests.BlinkTrainerSessionTests.FypPanicLadder_StopsTrainerAndCamera` |
| 1 | `CCP.Avalonia.Tests.BlinkTrainerSessionTests.MixMode_WarmsEveryAspect_AndSamplesTheBucketWithoutReplacement` |
| 1 | `CCP.Avalonia.Tests.BlinkTrainerSessionTests.Overlay_ReassertsTopmostEvery500ms_NeverOverAProtectedSurface` |
| 1 | `CCP.Avalonia.Tests.BlinkTrainerSessionTests.OwnerCloseCancelledToTheTray_StillStopsTheSession` |
| 1 | `CCP.Avalonia.Tests.BlinkTrainerSessionTests.Panic_StopsTheCamera_KeepsConsent_AndAnInFlightStartCannotReopenIt` |
| 1 | `CCP.Avalonia.Tests.BlinkTrainerSessionTests.RunningSession_DotBreathes_AndTheCountdownFollowsVisibility` |
| 1 | `CCP.Avalonia.Tests.BlinkTrainerSessionTests.SafeWord_StopsTheCamera` |
| 1 | `CCP.Avalonia.Tests.BlinkTrainerSessionTests.Session_RefusesInWpfOrder_TilesSwapsAndStops_AndThePageFollows` |
| 1 | `CCP.Avalonia.Tests.BlinkTrainerSessionTests.SessionStart_CreditsTheBlinkDayLogEvent` |
| 1 | `CCP.Avalonia.Tests.BlinkTrainerSessionTests.StartSession_AStopDuringTheTrackerStart_CancelsTheSession` |
| 1 | `CCP.Avalonia.Tests.BlinkTrainerSessionTests.StopDuringDecode_DropsLateFrames_AndDoesNotRestartTheLoop` |
| 1 | `CCP.Avalonia.Tests.BlinkTrainerSessionTests.TrayStopEverything_StopsTheCameraAndTheSession` |
| 1 | `CCP.Avalonia.Tests.BubbleBaublesSkinTests.TheFieldDrawsTheOrnamentInPlaceOfTheSpriteAtTheBubblesFade` |
| 1 | `CCP.Avalonia.Tests.BubbleNatashaTests.A_red_bubble_draws_in_the_field` |
| 1 | `CCP.Avalonia.Tests.BubbleOverlayTests.Pop_draws_particles_above_the_sprite_with_screen_scaling` |
| 1 | `CCP.Avalonia.Tests.BubbleOverlayTests.Ripe_froth_draws_a_gold_rim` |
| 1 | `CCP.Avalonia.Tests.BubbleSkinPaintersTests.TheFieldDrawsAChampagneBubbleOnItsGoldTintedSprite` |
| 1 | `CCP.Avalonia.Tests.CatalogueTabViewTests.A_preset_is_added_like_a_dropped_one_shown_and_forgotten_once_deleted` |
| 1 | `CCP.Avalonia.Tests.ChaosMenuLoopVoiceTests.Loop_pauses_position_and_overlap_timer_and_resumes_same_player` |
| 1 | `CCP.Avalonia.Tests.ChaosMenuLoopVoiceTests.Loop_preserves_an_existing_shared_instance` |
| 1 | `CCP.Avalonia.Tests.ChaosMenuLoopVoiceTests.Panic_waits_for_loop_restart_playback_startup` |
| 1 | `CCP.Avalonia.Tests.ClickthroughCamVoiceFixesTests.BlinkTrainer_RapidStartStopToggleCancelsBlockedOpenAndRemainsResponsive` |
| 1 | `CCP.Avalonia.Tests.ClickthroughCamVoiceFixesTests.WebcamTracker_StopCancelsBlockedCameraOpenPromptlyWithoutHanging` |
| 1 | `CCP.Avalonia.Tests.DareLookTests.SlipScallopsAreHolesShowingTheDesk` |
| 1 | `CCP.Avalonia.Tests.DeeperPlayerWebcamTests.AcceptedStartUpdatesLabelAndCloseRespectsOwnership` |
| 1 | `CCP.Avalonia.Tests.DeeperPlayerWebcamTests.BannerOwnershipSurvivesButtonStopAndRestart` |
| 1 | `CCP.Avalonia.Tests.DeeperPlayerWebcamTests.BlinkRuleStillHearsTheCameraAfterTheEyeButtonRestartsIt` |
| 4 | `CCP.Avalonia.Tests.DeeperPlayerWebcamTests.CameraStoppedAfterTheOfferOffersTheBannerAgain` |
| 2 | `CCP.Avalonia.Tests.DeeperPlayerWebcamTests.CloseDuringStartReleasesEitherOwnedCamera` |
| 1 | `CCP.Avalonia.Tests.DeeperPlayerWebcamTests.FailedStartReportsError` |
| 1 | `CCP.Avalonia.Tests.DeeperPlayerWebcamTests.PlayerStopButtonOutlivesALateCameraOnEvent` |
| 1 | `CCP.Avalonia.Tests.DeeperPlayerWebcamTests.PlayerTestsRestoreWebcamProvider` |
| 1 | `CCP.Avalonia.Tests.DevicesDiagnosticsTests.MouthCountsResetAndSubscriptionsEndWithTheSection` |
| 1 | `CCP.Avalonia.Tests.DevicesDiagnosticsTests.MouthDiagnosticsRestoresConsent` |
| 1 | `CCP.Avalonia.Tests.EmiBookOfferTests.RearmBrakesAndStop` |
| 2 | `CCP.Avalonia.Tests.EmiDeskSummonTests.InterruptedWakeFinishesOnceAndLaterLinesEatPats` |
| 1 | `CCP.Avalonia.Tests.EmiDeskSummonTests.LeftClickDuringWakeCompletesSummonAndPats` |
| 1 | `CCP.Avalonia.Tests.EmiDeskSummonTests.PanicCompletesDismissalExactlyOnce` |
| 1 | `CCP.Avalonia.Tests.FlashBubbleChaosFrothTests.A_froth_carrier_draws_the_pictures_it_took_in` |
| 1 | `CCP.Avalonia.Tests.FlashVoiceTests.Zero_gain_flash_reaches_the_real_backend_and_retains_its_duration` |
| 2 | `CCP.Avalonia.Tests.GameWindowTests.Breakout_PanicLadder_ClosesOnSecondPressOrResumes` |
| 2 | `CCP.Avalonia.Tests.GameWindowTests.Dtrh_PanicHandoffStopsCamera` |
| 3 | `CCP.Avalonia.Tests.GazeMinigameTests.Correct_round_fires_configured_reward` |
| 5 | `CCP.Avalonia.Tests.GazeMinigameTests.CorrectRound_ResolvesLiveModPraise_WithNeutralFallback` |
| 1 | `CCP.Avalonia.Tests.GazeMinigameTests.OverlayPulseReward_DoublesBothActiveHeadOverlays_RestoresLiveValues_AndPanicCancels` |
| 2 | `CCP.Avalonia.Tests.GazeMinigameTests.PackDrag_WaitsForMovement_AndRequiresAHeldLeftPress` |
| 4 | `CCP.Avalonia.Tests.GazeMinigameTests.Start_RunsOnTheTracker_GazeScoresTheRound_PanicClosesTheGame` |
| 1 | `CCP.Avalonia.Tests.LibVlcEngineTitleTests.The_shared_engine_and_every_isolated_engine_open_untitled` |
| 1 | `CCP.Avalonia.Tests.LibVlcOneShotPauseTests.OneShot_from_memory_plays_to_its_end` |
| 1 | `CCP.Avalonia.Tests.LibVlcOneShotPauseTests.OneShot_pause_holds_and_rapid_pause_resume_ends_playing` |
| 1 | `CCP.Avalonia.Tests.LibVlcStartupOffUiThreadTests.The_real_engine_built_in_the_background_seeds_the_shared_engine` |
| 4 | `CCP.Avalonia.Tests.OneShotTailTests.A_clip_is_presented_whole_before_the_output_is_flushed` |
| 1 | `CCP.Avalonia.Tests.OnnxRuntimeSplitTests.OcrAndSherpaEachRunASessionOnTheirOwnOnnxRuntimeInOneProcess` |
| 2 | `CCP.Avalonia.Tests.PossessionReorderDoorsTests.CoveredContainerDoorsMoveAndRemainClickable` |
| 1 | `CCP.Avalonia.Tests.PremiumSparkTests.TheBasicCardPaintsGold` |
| 2 | `CCP.Avalonia.Tests.QuestClipboardArtTests.HaloRendersWaitingGoldAtWpfPulseEndpoints` |
| 1 | `CCP.Avalonia.Tests.QuickRecalHotkeyTests.CameraHotkey_ClosingAfterEnable_DoesNotStartUntilDialogFinished` |
| 1 | `CCP.Avalonia.Tests.QuickRecalHotkeyTests.CameraHotkey_TogglesTheTracker_AndAStaleConsentAsksFirst` |
| 1 | `CCP.Avalonia.Tests.QuickRecalHotkeyTests.Invocation_PreservesRunningTracker_AndRefusesASecondDialog` |
| 1 | `CCP.Avalonia.Tests.QuickRecalHotkeyTests.Invocation_StopsItsOwnTrackerEvenWhenTheDialogFails` |
| 1 | `CCP.Avalonia.Tests.QuickRecalHotkeyTests.MinimizedShell_DoesNotOwnTheDialog_ShownShellDoes` |
| 2 | `CCP.Avalonia.Tests.QuickRecalHotkeyTests.QuickRecalHint_NamesBothChords_OnlyWhileBothAreArmed` |
| 3 | `CCP.Avalonia.Tests.QuizDroneBoundaryTests.ProductionQuizPlayerRepeatsDecodedSamplesSequentiallyAcrossThreeBoundaries` |
| 1 | `CCP.Avalonia.Tests.QuizDroneTests.SharedVoiceRoutesWhenPlaybackStartsAndWhenGainChanges` |
| 1 | `CCP.Avalonia.Tests.ScrolllerLicenceGuardsTests.ScrolllerAtlasTiles_BakeViaScrolllerStripOnStillsGifsAndVideos_AndNeverOnLocalTiles` |
| 1 | `CCP.Avalonia.Tests.SectionTabStripShellTests.ChangedCrumbFadesAndAnUnchangedCrumbKeepsItsAnimation` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceProcessTests.ACopyWithoutTheMutexFromAnotherFolderIsNeverEnded` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceProcessTests.AHungCopyWithoutTheMutexIsEndedByTheNextRelaunch` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceProcessTests.AnEndedCopyWithoutTheMutexLetsTheNextRelaunchRun` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceProcessTests.RealTakeoverKillsOnlyTheSameBuildAndProfile` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceProcessTests.RelaunchesBesideAHungCopyThatCannotBeEndedLeaveOneCopy` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.AcknowledgedSenderKeepsItsGateUntilThePipeCloses` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.AcknowledgementIsKeptUntilClientConfirmsReceipt` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.AClosingCopyWithoutTheMutexIsNeverEnded` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.AHungCopyWithoutTheMutexIsEndedAndReplaced` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.AProofReleaseThatThrowsStillCancelsAndThenLetsTheMarkerGo` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.ARelaunchBesideTheCopyWithoutTheMutexIsHandedToIt` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.ARelaunchWaitingOnAClosingCopyFindsItsProofGone` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.ASecondStepDownAfterAFailedOneCannotThrow` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.AThrowingKillOnTheGatePathStillReleasesTheSendGate` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.AThrowOutOfTheTakeoverStillReleasesTheSendGate` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.AWedgedPrimaryIsKilledAndAHealthyOneIsNot` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.ConcurrentLaunchesAllReachABusyPrimaryAndNoneKillsIt` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.ImmediateShowsDoNotLoseSuccessiveHandoffs` |
| 2 | `CCP.Avalonia.Tests.SingleInstanceTests.LegacyClientCanCloseAfterAckAndNextLaunchStillReachesPrimary` |
| 3 | `CCP.Avalonia.Tests.SingleInstanceTests.MediaPayloadsSurviveThePipeLengthBoundary` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.SecondLaunchHandsItsSurfaceToThePrimary` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.SecondLaunchRaisesThePrimaryAndExits` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.SenderKeepsTheQueueUntilThePrimaryDropsItsConnection` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.StartupHandoffsReachTheQueueInArrivalOrder` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.TakeoverAcquiresTheReleasedMutexAndAnswersRelaunches` |
| 1 | `CCP.Avalonia.Tests.SingleInstanceTests.TheCopyWithoutTheMutexCarriesOnlyItsOwnProof` |
| 2 | `CCP.Avalonia.Tests.SpiralFinishTests.Native_video_applies_gentle_rate_after_start_and_loop` |
| 1 | `CCP.Avalonia.Tests.SpiralFinishTests.Native_video_keeps_delivering_frames_after_the_clip_duration` |
| 1 | `CCP.Avalonia.Tests.SplashStartupTests.StartupThatPumpsThenBlocksStillAcknowledgesRelaunches` |
| 1 | `CCP.Avalonia.Tests.UiThreadStackCaptureTests.LinuxNamesWhyThereIsNoStack` |
| 1 | `CCP.Avalonia.Tests.VaultMotesTests.VaultMotesAddHaloCoreAndGlintInIsolatedSkiaLayer` |
| 2 | `CCP.Avalonia.Tests.VideoThumbnailTests.FailureAndExpiredDeadlineFreeTheNativePlayerAndBuffer` |
| 1 | `CCP.Avalonia.Tests.VideoThumbnailTests.RealAudioClipProducesASilentSmallFrameAndFreesTheDecoder` |
| 1 | `CCP.Avalonia.Tests.VlcAudioRangeReaderTests.MidFileRangeIsNotSilent` |
| 1 | `CCP.Avalonia.Tests.VlcAudioRangeReaderTests.ReadsMidFileRangeAsMonoSamples` |
| 1 | `CCP.Avalonia.Tests.VoiceRemainingCommandsTests.VideoCommandsPauseWithoutHealingResumeAndRespectStrictAndGraceHolds` |
| 1 | `CCP.Avalonia.Tests.WaylandQuickRecalTests.AcceptedPortalPressOpensTheExistingQuickRecalFlow` |
| 1 | `CCP.Avalonia.Tests.WebAssetServerTests.RaceAtlas_ExtractsVideoPosterWithOpenCvSharp` |
| 2 | `CCP.Avalonia.Tests.WebcamCalibrationTests.ABlinkOnEveryBubble_CostsNoLook` |
| 5 | `CCP.Avalonia.Tests.WebcamCalibrationTests.ABubblePoppedByLooking_TeachesWhereItWas` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.ABubbleTheEyesNeverCameTo_IsLearnedByNeitherWay` |
| 6 | `CCP.Avalonia.Tests.WebcamCalibrationTests.ACalibrationThatMakesNoSense_IsAskedAbout_AndSpoilsNothing` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.ACancelledCalibration_TeachesNothing` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.AClick_CorrectsTheOldWay_ButNotTheDotThatRemembers` |
| 2 | `CCP.Avalonia.Tests.WebcamCalibrationTests.AFinishedCalibration_IsRemembered_InALockedFile_UntilTheConsentGoes` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.AnOutdatedConsentThatIsRefusedForgetsTheEyes` |
| 3 | `CCP.Avalonia.Tests.WebcamCalibrationTests.AQuestionThatIsClosedByPanic_IsNoAnswer` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.ASlowCameraStepsTheSplashBetweenWpfsCameraMarks` |
| 4 | `CCP.Avalonia.Tests.WebcamCalibrationTests.AWholeCalibration_TakesLessThanTwentySeconds` |
| 2 | `CCP.Avalonia.Tests.WebcamCalibrationTests.AWindowMovedOrShrunkWhenItOpens_IsPutBackOnce` |
| 2 | `CCP.Avalonia.Tests.WebcamCalibrationTests.Cancel_SavesNothing_AndLeavesTheOldCalibrationAlone` |
| 2 | `CCP.Avalonia.Tests.WebcamCalibrationTests.ClosedWhileItsWordsAreUp_NothingComesAfterThem` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.EscapeOnTheLastPage_IsNoCancel` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.EveryText_StaysLongEnoughToReadIt` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.EyesThatAreNotSeen_EndTheCalibration_WithAReason` |
| 3 | `CCP.Avalonia.Tests.WebcamCalibrationTests.EyesThatComeLateToABubble_AreWaitedFor` |
| 3 | `CCP.Avalonia.Tests.WebcamCalibrationTests.Fit_LearnsFromTheBubblesToo` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.Fit_MapsEveryDotBackOntoItself` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.FullRun_SavesTheWpfProfileFile_AndGoesLive` |
| 2 | `CCP.Avalonia.Tests.WebcamCalibrationTests.PanicDuringStart_ClosesTheSplash_WithoutAnError` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.QuickRecal_AfterTheDotThatRemembersFailed_CorrectsTheCalibratedWay` |
| 16 | `CCP.Avalonia.Tests.WebcamCalibrationTests.QuickRecal_WithTheDotThatRemembers_TeachesIt_AndKeepsTheOldOffset` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.RevokeDuringCalibration_IsNotUndoneByTheClose` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.SavingCalibrationDismissesTheLegacyNotice` |
| 2 | `CCP.Avalonia.Tests.WebcamCalibrationTests.SomeBubblesMissed_BySomebodyKnown_TheOthersCount` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.StartingTracking_ShowsTheLoadingSplash_ThenClosesItAtReady` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.TheDotThatRemembers_IsHeldOnItsTarget_AndLeftAloneBesideIt` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.TheGazeDot_HidesFromTheBubbles_AndIsLiveOnTheLastPage` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.TheLastPage_ABubbleNobodyLooksAt_Goes_AndChangesNothing` |
| 2 | `CCP.Avalonia.Tests.WebcamCalibrationTests.TheLastPage_BubblesComeUpBesideTheWords_OnASmallScreen` |
| 2 | `CCP.Avalonia.Tests.WebcamCalibrationTests.TheLastPage_BubblesPopByLooking_AndPutTheCalibratedWayRight` |
| 4 | `CCP.Avalonia.Tests.WebcamCalibrationTests.TheLastPage_EyesOnAButton_PopNothing` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.TheLastPage_PanicClosesTheWindow_AndClearsTheAttractor` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.TheLastPage_TeachesTheDotThatRemembers_AndLeavesTheOldTrimAlone` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.Tracker_LiveCaptureDeliversMouthEventAndStopDropsQueuedDelivery` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.WhenOnlyTheCalibratedWayFails_NobodyIsAsked` |
| 1 | `CCP.Avalonia.Tests.WebcamCalibrationTests.WhichDotIsShown` |
| 1 | `CCP.Avalonia.Tests.WebcamGazeTests.HeadPose_TracksAYawTurn` |
| 1 | `CCP.Avalonia.Tests.WebcamGazeTests.QuickRecal_WithNoGaze_SaysSo_AndKeepsTheOldOffset` |
| 1 | `CCP.Avalonia.Tests.WebcamGestureTests.DegenerateMouthIsNotOpen` |
| 1 | `CCP.Avalonia.Tests.WebcamGestureTests.DevicesStatusFollowsTheLanguageWhileTracking` |
| 1 | `CCP.Avalonia.Tests.WebcamGestureTests.PanicDuringCameraOpenReadsAsStoppedNotNoCamera` |
| 1 | `CCP.Avalonia.Tests.WebcamGestureTests.PinkPixelsOutsideTheLipPolygonDoNotCount` |
| 1 | `CCP.Avalonia.Tests.WebcamGestureTests.RealPixelPathFiresMouthThenTongueOnceAndFaceLossCancelsHold` |
| 4 | `CCP.Avalonia.Tests.WebcamGestureTests.TongueClassifiesOnlyUsefulPixelsInsideLipPolygon` |
| 1 | `CCP.Avalonia.Tests.WebcamGestureTests.TongueDeliveryRequiresTheSameLiveRun` |
| 1 | `CCP.Avalonia.Tests.WebcamProbeFallbackTests.LinuxV4l2_FlatFirstFrames_RejectsDefaultAndFallsBackToMjpg` |
| 3 | `CCP.Avalonia.Tests.WebcamProbeFallbackTests.LinuxV4l2_ProbeWarmupAndExhaustedFlatFeedMatchSpec` |
| 1 | `CCP.Avalonia.Tests.WebcamProbeFallbackTests.LinuxV4l2_StopDuringWarmup_ReleasesDeviceAndSkipsMjpgRetry` |
| 1 | `CCP.Avalonia.Tests.WebcamProbeFallbackTests.ShutdownDuringWarmup_ReleasesDeviceSkipsRetryAndBlocksRestart` |
| 1 | `CCP.Avalonia.Tests.WebcamProbeFallbackTests.StopDuringDriverCreate_SkipsConfigurationProbeAndMjpgRetry` |
| 1 | `CCP.Avalonia.Tests.WebcamProbeFallbackTests.StopWinsOverQueuedOrRacingStartAndReleasesDeviceCleanly` |
| 1 | `CCP.Avalonia.Tests.WebcamTrackerTests.CameraReadException_ReportsErrorAndReleasesSource` |
| 1 | `CCP.Avalonia.Tests.WebcamTrackerTests.Consented_FramesFlowThroughTheModels_AndStopReleasesTheSource` |
| 1 | `CCP.Avalonia.Tests.WebcamTrackerTests.Detectors_RunOnASyntheticFrame_WithoutThrowing` |
| 1 | `CCP.Avalonia.Tests.WebcamTrackerTests.DriftHookTracksConsentCalibrationAndAppliesClicksUntilStopped` |
| 1 | `CCP.Avalonia.Tests.WebcamTrackerTests.EtwModelLoadFailure_LatchesAndLaterStartsRefuse` |
| 1 | `CCP.Avalonia.Tests.WebcamTrackerTests.LiveCapture_LightsThePlayEyeCards` |
| 1 | `CCP.Avalonia.Tests.WebcamTrackerTests.MissingCamera_FailsCleanlyWithAMessage` |
| 1 | `CCP.Avalonia.Tests.WebcamTrackerTests.RealStartStopAndFailedOpen_DriveTheTrackingState` |
| 1 | `CCP.Avalonia.Tests.WebcamTrackerTests.RevokingConsent_WhileRunning_ClosesTheCamera` |
| 1 | `CCP.Avalonia.Tests.WebcamTrackerTests.ShutdownDoesNotWaitForBlockedOpenAndDiscardsLateSuccess` |
| 2 | `CCP.Avalonia.Tests.WebcamTrackerTests.StopDuringOpenRetainsStoppedAndReleasesTheUnpublishedSource` |
| 1 | `CCP.Avalonia.Tests.WebcamTrackerTests.WedgedOpen_TimesOutAsInUseAndHoldsTheNextStartUntilTheDriverReturns` |
| 1 | `CCP.Avalonia.Tests.WebcamTrackerTests.WedgedStop_AbandonsTheLoop_RefusesStart_UntilItReleasesTheCamera` |
| 1 | `CCP.Avalonia.Tests.WindowConfirmationParityTests.RenderedCardAndRealButtonClicksMatchWpf` |
| 1 | `CCP.Avalonia.Tests.WindowsCaptureTests.AbandonedOpenDisposesTheCandidateAndDoesNotRetry` |
| 1 | `CCP.Avalonia.Tests.WindowsCaptureTests.EachOpenStartsAFreshInUseReading` |
| 2 | `CCP.Avalonia.Tests.WindowsCaptureTests.ExhaustedLadderTellsDeniedFromUnusableFeed` |
| 3 | `CCP.Avalonia.Tests.WindowsCaptureTests.ProbeAcceptsTemporalChangeButExhaustsTheWarmupForFrozenFeeds` |
| 5 | `CCP.Avalonia.Tests.WindowsCaptureTests.RejectedCapturesFallThroughAllOrderedAttemptsAndAreDisposed` |
| 1 | `CCP.Core.Tests.CoreModArtResolutionTests.Linux_ProbesCaseInsensitively` |
| 5 | `CCP.Core.Tests.SubliminalWhisperTests.FindLinkedAudio_every_mod_plays_a_custom_clip_from_the_shared_folder` |
| 1 | `CCP.Core.Tests.SubliminalWhisperTests.FindLinkedAudio_mod_then_shared_else_neutral` |
| 1 | `CCP.Core.Tests.ToyTimingTests.AnAudioSyncLevelFallsToZeroWhenTheUpdatesStop` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeCutTests.A_bad_thumbnail_address_or_a_redirect_off_its_host_is_never_fetched` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeCutTests.A_host_answer_off_hypnotube_or_none_is_a_failed_resolve` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeCutTests.A_host_that_does_not_answer_the_poster_lookup_has_no_posters_and_opens_no_page` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeCutTests.A_page_of_posters_is_one_fetch_each_and_never_a_resolve_and_a_second_look_comes_from_memory` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeCutTests.A_poster_is_the_catalogue_thumbnail_and_never_opens_a_page` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeCutTests.A_redirect_off_hypnotube_is_never_followed` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeCutTests.A_resolve_made_ahead_at_send_time_answers_the_headsets_first_resolve_without_a_second_page_read` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeCutTests.An_expired_link_resolves_the_page_once_more` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeCutTests.Media_never_resolved_opens_the_page_first` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeCutTests.Media_passes_through_with_range_no_referrer_and_the_apps_user_agent` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeCutTests.No_thumbnail_is_a_404_without_a_page_or_a_fetch` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeCutTests.Posters_in_memory_stay_under_the_cap` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeCutTests.Resolve_answers_serve_cuts_shape_with_the_bridges_own_paths` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeCutTests.The_playing_videos_poster_may_come_from_its_held_page_read_without_a_second_read` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.A_file_unticked_after_the_manifest_is_no_longer_served` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.A_missing_or_wrong_token_gets_401_with_no_body_and_the_query_token_works` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.A_preflight_is_204_without_a_token_and_names_the_page_headers` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.A_public_or_any_address_is_refused_as_the_listening_address` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.A_return_address_cannot_break_out_of_the_accept_pages_script` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.A_taken_port_moves_to_the_next_and_a_stopped_bridge_no_longer_listens` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.Another_sites_origin_is_refused_and_gets_no_cors` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.Hello_answers_the_app_and_its_routes_over_https_with_cors_for_the_site` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.Hello_is_counted_for_the_pcs_checklist` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.Other_methods_and_unknown_routes_are_refused` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.Phrases_and_fyp_stats_are_answered_as_the_dome_kit_does` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.Plain_http_never_gets_an_answer` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.Requests_share_one_kept_alive_connection` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.The_accept_page_goes_back_by_itself_with_the_bridgeok_marker_under_its_own_nonce` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.The_accept_page_says_connected_and_links_back_only_to_the_site` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.The_certificate_names_the_address_is_kept_in_the_data_folder_and_reused` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeLoopbackTests.The_manifest_lists_own_files_by_id_and_each_is_served_with_range` |
| 1 | `CCP.Core.Tests.Vr.VrBridgeRulesTests.A_new_certificate_names_every_lan_address_and_holds_its_key` |
