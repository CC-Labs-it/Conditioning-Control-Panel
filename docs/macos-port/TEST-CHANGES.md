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
