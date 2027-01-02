# Test changes for the Mac integration branch

The starting point is `9fcb7eaee4`. No case is removed or skipped. The changes below are limited to test setup, test data and the render harness. Timing explanations that have not been independently reproduced are marked as such.

## Navigation

[Windows job 164719071806](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191937708/job/164719071806) reports four failed cases. The shipped NavSections.cs lines 93 to 105 put Games last and exclude Sessions. NavStripTable.cs lines 69 to 93 route Graded Intake and Lockdown to Eyes. The Avalonia NavSectionRailTests and SectionTabStripShellTests independently assert these routes.

- `NavStripPolishTests.PlayPillsFollowThePageOrder` now compares the complete ordered list of three items, including Games, without truncation.
- `SectionTabStripTests.TheActivePillAndTheBreadcrumbFollowTheTab` expects the Eyes pill for Graded Intake.
- `SectionTabStripTests.EveryPageLightsTheRightPill` expects Eyes for both Graded Intake and Lockdown. All other cases are unchanged.

## Snapshot and poster accounting

- `VerifiedRowSnapshotTests.VerifiedRowRenderIsLocked("release-content-mod-manager-rows")` in [Linux job 164719071883](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191937708/job/164719071883) received the named controls and hidden LookPanel declared in CompanionPickerCard.axaml lines 65 to 97. The reviewed 1,869 lines match the received tree. The PNG was equal at the original 0.995 SSIM threshold. Only the text fixture changes.
- `VrBridgeCutTests.A_page_of_posters_is_one_fetch_each_and_never_a_resolve_and_a_second_look_comes_from_memory` in [job 164718457243](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191736389/job/164718457243) observed 71,000 of 72,000 bytes. VrBridge.Poster.cs increments accounting after flushing the response. Read and verify all 72 bodies of 1,000 bytes, wait at most 300 ten-millisecond intervals for the final count and require the exact original count. No network retries.

## UI fixtures

All original behavior assertions remain. These changes establish the scenario that each test names. The exact scheduling of individual failures is not confirmed.

| Test | Evidence and correction |
| --- | --- |
| `AudioOutputBreakerTests.TheSafetyTimerFreesAClipThatNeverReportsItsEnd` | Job 164717138952 failed the breaker count. LibVlcAudio clears the failure streak on Playing. Await the start callback before firing the synthetic timer. Keep the 10-second budget shared, both timer checks, pause and failure count. LengthChanged can also signal start for this tag. |
| `ClickthroughCamVoiceFixesTests.BlinkTrainer_RapidStartStopToggleCancelsBlockedOpenAndRemainsResponsive` | Job 164739534125 failed on the stop UI. BlinkTrainerTabView resets the button after awaiting StopAsync. Pump the dispatcher for both completion and the button within the same 200 iterations. Require closing to have finished too. |
| `ExclusivesVaultClickTests.PointerClickPressesAndOpensAfterTheWpfDelay` | Job 164717139013 recorded no click delay. Step the existing entrance clock by its last stagger plus duration, assert opacity and hit target, then measure the same 140 ms behavior. |
| `TabAmbientRegistryTests.PremiumRoomRegistersOnceAndParksThroughRealNavigation` and `TabAmbientRegistryTests.DashboardSkillTreeAndRosterCanvasesRegisterAndParkByTab` | Job 164718983629 failed ticking assertions. AmbientFxCanvas consults AutoPerformanceMode even with PerformanceMode off. Set both for full motion, then restore both. |
| `ExploreGuideTests.TheStreetConnectsHomeStudioAndTheMap` | Job 164719900626 failed bubble respawn. MainShellWindow.ExploreTargets samples the preview gate during navigation. Establish the still preview before the click and retain the six-second check. |
| `TubeFloatingTests.LegacyAvatarBobsWithoutReplacingTheReplyBounce` | Job 164718457579 had no legacy loop. AvatarTubeWindow.Floating intentionally omits that loop for Rain. Choose the legacy fixture, assert no Rain folder and restore providers. |
| `SingleInstanceTests.ConcurrentLaunchesAllReachABusyPrimaryAndNoneKillsIt` | Job 164718457510 lost a payload. Claim queues the listener asynchronously. Require a completed bare handshake before the ten concurrent handoffs and keep all payload and zero-kill assertions under one 60-second limit. Cold startup has its own test. |

## Full view render

[Linux job 164737253020](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53197645147/job/164737253020) reached 348 of 367 views. Eighteen required constructor arguments and FeatureButton lacked a feature key. RenderProof supplies in-memory samples, keeping discovery, fallback constructor errors, binding checks and the failure exit intact.

The [focused rerun](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231788344/job/164846340540) at `2051837c05` rendered 367 of 367 on Linux. That count is separate from visual inspection.

## Windows scheduled saves

[The diagnostic trace](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231161853/job/164844332851) records ten catastrophic null-argument errors even though all named cases passed or were skipped. The observed throw goes through Monitor.Enter in SettingsService.RunScheduledSave. Its first lock is the scheduled-save gate. The fixtures below constructed the service without field initializers, populated the two older locks and left this gate null. A timer can outlive its test, so the trace alone does not identify a particular initiating method.

Use the existing test-only constructor with a fresh temporary settings path. It disables migration, initializes all three locks and uses the normal debounce. Keep each in-memory settings model and disarm the private timer during teardown before restoring shared state. Assertions and product persistence stay unchanged. These are fixture-wide changes covering the following tests.

### PersonaWireFidelityTests

- `StrictDommeWire_CarriesTheDommePersona_AndTheHistoryOverride`
- `SwitchingToStrictDomme_TakesPreSwitchAssistantVoiceOffTheWire`
- `PersonaFence_KeepsUserTurnsAndBarkEchoes_DropsOnlyStaleAssistantVoice`
- `PersonaFence_WithNoFenceSet_LeavesTheWindowUntouched`
- `ContextFitShed_DropsOldestHistoryFirst_NeverTheSystemOrNewestMessage`
- `ContextFitShed_LeavesAFittingRequestByteIdentical`
- `StrictDommeWire_TotalRequestFitsThe4kModelWithMarginToSpare`
- `MediaLinkExamples_CarryNoHouseVoiceTilde`

### PersonalityPromptMuxTests

- `NoAvatarSetReplacesThePersonalityWithAFixedVoice`
- `PickingAPreset_TakesAnActiveCommunityPromptOffTheWire`
- `PickingAPreset_ClearsBothHalvesOfTheOverride`
- `PickingAPreset_RebuildsThePrefixInsteadOfServingTheCachedCustomOne`
- `PickingAPreset_StampsThePersonaVoiceFence`
- `PickingAPresetThatDoesNotExist_LeavesTheCustomPromptAlone`
- `AHandEditedPrompt_ReachesTheWireWithoutACommunityId`
- `AnOrphanedCommunityId_DoesNotPutAnythingOnTheWireOnItsOwn`
- `DisablingTheCustomPrompt_LeavesTheSettingsFullyConsistent`
- `DisablingTheCustomPrompt_KeepsTheEditedTextForWhenItIsTurnedBackOn`
- `ClearingAnAlreadyClearOverride_ReportsNoChange`
- `Fingerprint_ChangesWhenTheMuxOutcomeChanges`
- `Fingerprint_ChangesForAHandEditedPromptWithNoCommunityId`

### PromptCharBudgetTests

- `EveryBuiltInPreset_BuildsAPrefixUnderTheSoftCeiling`
- `BambiWithSlutModeAndAQuizResult_StaysUnderTheProxyHardRejectCap`
- `BambiWithTheSwitchOnAnyPreset_StaysUnderTheProxyHardRejectCap`
- `BambiMediaBlock_StaysUnderItsOwnBudget`
- `TheTitleSample_IsWiderThanTheAntiRepeatWindow`
- `TheStockBambiPrompt_NamesMediaOnRequest_NotAsAStandingOrder`
- `GenericModBranch_IsUnchanged`

## Isolation of the remaining baseline cases

No assertion, timeout, media, test input or product path changes in these three classes. The exact scheduler order during the failures is not confirmed.

### LockCardVoiceTests

The dead-mic case timed out in [run 1](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231006857/job/164843827817) and [run 2](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231067315/job/164844020904) at line 58. The card and speech engine are shared while the test yields. Other fixtures can close all cards during the three listens. Use the existing non-parallel collection for this class.

Tests in this fixture include `SpeakingThePhraseCompletesTheCard`, `AWrongPhraseKeepsTheCardOpen`, `SixUnavailableAttemptsFallBackToTyping`, `ADeadMicrophoneFallsBackToTyping`, `APhraseTheModelNeverHearsFallsBackToTyping`, `FiveMissesInARowFallBack`, `FourMissesThenAMatchDoNotFallBack`, `SilenceAndLouderNeitherCountNorResetAMissRun`, `ADeadMicFallsBackAfterTheThirdSilentListen`, `AQuietRealMicNeverFallsBack`, `AnythingHeardResetsTheCount`, `ClosingMidListenClosesTheMic`, `WithoutConsentTheMicNeverOpens`, `NoModelHintNamesTheLinuxFolder`, `VoiceHintsUseSentences`, `VoiceHintsTranslateEveryStateAndFormatModelPaths`.

### VoiceCommandsTests

The [panic case](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231006857/job/164843827992) failed in cleanup at line 519 while waiting for the engine to stop. The shell can post a startup refresh that reads the still-enabled input modes. Disarm both modes in the fixture after the body and explicit stop, keep the full five-second check and restore everything in a finally block.

Tests in this fixture include `TheDroneModHasSpokenMantras`, `QueuedPushToTalkCannotStartAfterVoiceStop`, `DeviceReopenCancelsWakeWaitAndRespectsRevokedConsent`, `TheWakePhraseInTheWavOpensTheCommandListen`, `WithoutEntitlementOrConsentTheMicNeverOpens`, `StopRevokeAndLapseEachCloseTheMic`, `RevokingMidCommandClosesTheMicForGood`, `HelpSpeaksTheAuthoredLineAndTheTabNamesOnlyRunnableCommands`, `PanicAbortsTheCaptureButTheLoopStaysArmed`, `InlineCommandFixtureDoesNotProduceBackgroundStops`, `TheSpokenSafeWordReachesAsFarAsThePanicKeyUnderLockdown`, `TakeoverSpokenMantraHeardInTheWavCreditsXp`, `PanicBeforeTheMantraListenKeepsTheMicShut`, `AVoicedPromptHoldsTheMicUntilHerClipEnds`, `AWakeTurnWithNoCommandFallsBackToAMantraOnlyWhenOn`, `RevokeOrPanicDuringTheMantraListenClosesTheMic`.

### WebAssetServerTests

The [atlas request](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231067315/job/164844020891) hit the real decode deadline and returned 504. WebAssetServer queues the work inside its fixed three-second budget while unrelated tests can force collections. Run this class alone, including the cold decoder and timeout tests. HTTP 200 and the original pixel checks are still required.

Tests in this fixture include `M4v_is_served_as_video_for_the_browser_gate`, `ServesOneByteRange_AsWebView2DoesForSeekingMedia`, `ServesWithToken_AndCookieCarriesLaterLoads`, `RefusesWithoutToken_WrongToken_AndForeignHost`, `NeverResolvesOutsideRoot`, `RefusesSymlinksThatLeaveTheRoot`, `AssetsServeMediaThroughALinkedFolderOutsideTheRoot_ButNotSecrets`, `AssetsServeALinkIntoAHiddenFolderOrTheDefaultLibrary_ButNothingHiddenPastIt`, `ThePickedTcFolderServesLinkedMedia_ButNotOtherFilesOrTheProfile`, `AssetLinkWithDotDotAfterAFolderLink_DoesNotEscapeTheRoot`, `WhisperHosts_ServeOnlyAudioWithToken_AndRefuseTraversalAndLinks`, `ArtPrefix_ServesShippedImagesWithCookie_AndConfinesPaths`, `SharedServer_ServesTheShippedIntakePage`, `ArcademySpiralScripts_RewriteOnServe_ForGetAndHead_AndServeSavedLoomGif`, `DressingRoomFilesComeOnlyFromHerFolder`, `RaceAtlas_DecodesStillPngWithCabinetBackgroundAndCorsHeaders`, `RaceAtlas_DecodesDeltaAnimatedGifHonoringKeepAndRestorePrevious`, `RaceAtlas_ExtractsVideoPosterWithOpenCvSharp`, `RaceAtlas_EnforcesPxWhitelistSecurityAndScrolllerEndpoint`, `RaceAtlas_IsolatesDecodeSemaphoreFromPageServingAndTimesOutSlowDecodes`, `RaceAtlas_AppliesExifLeftTopAndRightBottomInsideTileBounds`, `MediaAtlas_AliasServesAssetsFoldersTcFolderScrolllerAndWindowsWebView2Origins`, `MediaAtlas_NormalizesShortGifDelaysAndPreservesSlowFractionalFps`.

### GlowRenderProofTests.PadlockGlowIsTheGlyphsBakedShadow

[Linux shard 5](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231067315/job/164844020963) saw zero changed pixels at height 900 despite all four baked shadow bounds passing. The outgoing view is removed on a composition update in MainShellWindow.TabTransitions. Draining dispatcher jobs alone does not publish that update. Use the existing HeadlessFrame.Publish after the tab transition and scroll, sample the lit strip while it is visible and assert its coordinates did not move between frames. The original pixel count, contrast and bake bounds stay in force. Whether a stale frame explains that particular failure is not confirmed.

### Unchanged game deadline

`GameWindowTests.Classic_PanicSettlesOrTimesOut(responds: False)` measured 3,297 ms against a maximum of 2,999 ms. The timer includes both the close and the dispatcher returning. The record cannot distinguish late cleanup from a real overrun. Keep the existing game test and production code intact.

### Clocks and worker availability

- `EmiDeskSummonTests` assumed every delayed turn took 20 ms, even when the headless renderer consumed substantial time inside it. The initial Mac run missed the wake state in four cases. Use a monotonic clock on Mac, also counting time spent rendering, while keeping the original target intervals, state transitions and assertions. The shared pump is used by `MutePromptReentryIsGuarded`, `SettingsSwitchOffDismissesHer`, `DismissBeforeSmokeEndsCannotRestartWake`, `PanicCompletesDismissalExactlyOnce`, `LeftClickDuringWakeCompletesSummonAndPats`, `SayDuringDismissalCannotCancelTheOutro`, `InterruptedWakeFinishesOnceAndLaterLinesEatPats`, `PresentationAbandonsDismissalAndLeavesHerUsable`, `PanicEntryCancelsHerChain`, `SummonCountsAndRestoresHerSavedPlace`, `DockMiniFaceMirrorsHerWhileOut`.
- `EmiBookOfferTests.RearmBrakesAndStop` received both scheduled offers in two Mac runs. The first timer could run before the second call when the test released the dispatcher for 40 ms. Use a 40 ms Mac dispatcher timer alongside the real 80 ms offer. Leave the dispatcher free and assert that no event preceded rearming. The following wait, brakes, reason and single-offer expectation remain in place.
- `WebAssetServerTests.RaceAtlas_IsolatesDecodeSemaphoreFromPageServingAndTimesOutSlowDecodes` returned a 504 for two of three deliberately blocked requests in the follow-up. The fixture blocks three decoders and needs concurrent server handlers and a page request. On Mac raise the thread pool minimum to 12 when needed and restore it in finally. Retain the 250 ms budget, page assertion, decode semaphore and mandatory timeout for the stuck decoder. The precise contribution of worker startup to the original run is not confirmed.

### Mac animation sampling

[Original tests with sample times](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53259115540/job/164933808278) reproduced four failures in 13 cases on the hosted Mac. These adjustments are confined to Mac fixtures. The live animation, playback and interruption paths still use the same curves, timers and handlers.

- `FavoritesRailParityTests.DrawerReversesFromCurrentWidth` took 231 ms for five nominal 10 ms render steps. Width was 91.187 at 181 ms and the full 92 at the sample. Step Avalonia's actual 200 ms transition at 0 and 50 ms with the existing test clock, then require the original intermediate range and exact reversal continuity.
- `EmiDeskMoveTests.ChainMovesTheBodyAndPresentationKeepsOffsets` sampled bounce at 44 and 185 ms and thud at 42 and 168 ms. Both missed the 40 percent keyframe. The latter sampled X/Y at 1.074/0.911 and 1.032/0.961. `ReplacingPulseStartsAtTheCurrentScale` also [missed the thud](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53240914340/job/164875730214) but sampled 1.100/0.880 at 110 ms in the trace. Drive a per-window elapsed clock at 10 and 40 percent. Keep the real dispatcher, cancellation, curve, existing poll limits, continuity, scale checks and 420 ms completion check. Also require the exact second peak.
- `EmiDeskSummonTests.InterruptedWakeFinishesOnceAndLaterLinesEatPats` still had input locked and no wake chain at 725 ms. The other parameter had the live chain at 715 ms. The test needs two nested callbacks due at 380 and 620 ms before its 700 ms observation. Use the existing per-window scheduler to run those callbacks in deadline order. Keep the elapsed pumps, original interrupt and all later checks, and assert the live interruption point has released input without completing. Lay out and render the visible body before the headless click and require exactly one press and release there, including handled events.
- `SectionTabStripShellTests.ChangedCrumbFadesAndAnUnchangedCrumbKeepsItsAnimation` completed all three modes in this trace. The earlier failed completion remains unexplained. No change.
