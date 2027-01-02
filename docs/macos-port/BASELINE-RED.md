# Windows and Linux test baseline

Two independent runs pin every checkout to `9fcb7eaee4dbb7b09c4932e7ce329c3fa708a1ad`. Each runner checks HEAD before starting. Later test groups still run after earlier failures and every failed step stays red. The temporary workflow is excluded from integration.

| Original revision | Windows | Linux | UI |
| --- | --- | --- | --- |
| [First run](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231006857) | [Application suite failed](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231006857/job/164843827610), later tests running | [In progress](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231006857/job/164843827509) | Pending |
| [Second run](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231067315) | [Application suite failed](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231067315/job/164844020885), later tests running | [In progress](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231067315/job/164844021047) | Pending |

The original app suite failed on both Windows runners. Its final job logs and the remaining groups are still pending. No incomplete job counts as a pass and no classification bypasses a required check.

### Confirmed intermittent cases

Both runs completed the affected shards. The first run's corresponding shards passed. The second run named these failures.

| Test | First run | Second run |
| --- | --- | --- |
| `ExploreGuideTests.TheStreetConnectsHomeStudioAndTheMap` | [Linux 2 passed](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231006857/job/164843827606) | [Failed](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231067315/job/164844021042) |
| `ExclusivesVaultClickTests.PointerClickPressesAndOpensAfterTheWpfDelay` | [Linux 2 passed](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231006857/job/164843827606) | [Failed](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231067315/job/164844021042) |
| `WebAssetServerTests.RaceAtlas_ExtractsVideoPosterWithOpenCvSharp` | [Windows 8 passed](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231006857/job/164843827850) | [Expected OK, received GatewayTimeout](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231067315/job/164844020891) |

The poster request's timeout is measured. Its cause is not confirmed. The expected response remains unchanged.

## Prior evidence, separate from the two pinned runs

These are the named failures from the original 15 PRs against the same starting revision. The count is the number of failed jobs for that case, not a pass rate. Jobs stop early and some PRs already contain test edits. A failure seen only here cannot authorize a merge. In particular, single-shard failures vary between runs and need confirmation on the original revision.

| Case | Job | Observations | First job in PR order |
| --- | --- | ---: | --- |
| `ConditioningControlPanel.Tests.NavStripPolishTests.PlayPillsFollowThePageOrder` | windows | 13 | [164719071806](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191937708/job/164719071806) |
| `ConditioningControlPanel.Tests.SectionTabStripTests.TheActivePillAndTheBreadcrumbFollowTheTab` | windows | 13 | [164719071806](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191937708/job/164719071806) |
| `ConditioningControlPanel.Tests.SectionTabStripTests.EveryPageLightsTheRightPill(tab: "lockdown", pill: "playsessions")` | windows | 13 | [164719071806](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191937708/job/164719071806) |
| `ConditioningControlPanel.Tests.SectionTabStripTests.EveryPageLightsTheRightPill(tab: "gradedintake", pill: "playsessions")` | windows | 13 | [164719071806](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191937708/job/164719071806) |
| `CCP.Avalonia.Snapshot.Tests.VerifiedRowSnapshotTests.VerifiedRowRenderIsLocked(rowId: "release-content-mod-manager-rows")` | core-linux | 13 | [164719071883](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191937708/job/164719071883) |
| `CCP.Avalonia.Tests.AudioOutputBreakerTests.TheSafetyTimerFreesAClipThatNeverReportsItsEnd` | avalonia-linux (0) | 1 | [164717138952](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191322023/job/164717138952) |
| `CCP.Avalonia.Tests.ExclusivesVaultClickTests.PointerClickPressesAndOpensAfterTheWpfDelay` | avalonia-linux (2) | 1 | [164717139013](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191322023/job/164717139013) |
| `CCP.Avalonia.Tests.GlowRenderProofTests.PadlockGlowIsTheGlyphsBakedShadow(height: 900)` | avalonia-linux (5) | 2 | [164717139124](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191322023/job/164717139124) |
| `CCP.Core.Tests.Vr.VrBridgeCutTests.A_page_of_posters_is_one_fetch_each_and_never_a_resolve_and_a_second_look_comes_from_memory` | core-linux | 1 | [164718457243](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191736389/job/164718457243) |
| `CCP.Avalonia.Tests.SingleInstanceTests.ConcurrentLaunchesAllReachABusyPrimaryAndNoneKillsIt` | avalonia-windows (7) | 1 | [164718457510](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191736389/job/164718457510) |
| `CCP.Avalonia.Tests.TubeFloatingTests.LegacyAvatarBobsWithoutReplacingTheReplyBounce` | avalonia-linux (8) | 1 | [164718457579](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191736389/job/164718457579) |
| `CCP.Avalonia.Tests.VoiceCommandsTests.PanicAbortsTheCaptureButTheLoopStaysArmed` | avalonia-linux (8) | 2 | [164736554684](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53197427600/job/164736554684) |
| `ConditioningControlPanel.Tests.BackRoomClipDealTests.WarmPool_RunsSeveralDownloadsAtOnce_AndNeverMoreThanTheLanes_AndNeverPastTheCeiling` | windows | 1 | [164744914567](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53200057634/job/164744914567) |
| `CCP.Avalonia.Tests.LockCardVoiceTests.ADeadMicrophoneFallsBackToTyping` | avalonia-linux (4) | 3 | [164745282420](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53200174938/job/164745282420) |
| `CCP.Avalonia.Tests.TabAmbientRegistryTests.PremiumRoomRegistersOnceAndParksThroughRealNavigation` | avalonia-linux (8) | 2 | [164718983629](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191911134/job/164718983629) |
| `CCP.Avalonia.Tests.TabAmbientRegistryTests.DashboardSkillTreeAndRosterCanvasesRegisterAndParkByTab` | avalonia-linux (8) | 2 | [164718983629](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191911134/job/164718983629) |
| `CCP.Avalonia.Tests.ClickthroughCamVoiceFixesTests.BlinkTrainer_RapidStartStopToggleCancelsBlockedOpenAndRemainsResponsive` | avalonia-windows (1) | 1 | [164739534125](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53198363900/job/164739534125) |
| `CCP.Avalonia.Tests.SingleInstanceProcessTests.RealTakeoverKillsOnlyTheSameBuildAndProfile(exeName: "ConditioningControlPanel")` | avalonia-windows (7) | 1 | [164740576734](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53198685672/job/164740576734) |
| `CCP.Avalonia.Tests.LobbyPageTests.LobbyCardHoverShowsSheenAndPinkRim` | avalonia-linux (4) | 2 | [164736164400](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53197305483/job/164736164400) |
| `CCP.Avalonia.Tests.TabTransitionsTests.HiddenOutgoingTabStillDrawsUntilFadeCleanup` | avalonia-windows (8) | 1 | [164736164518](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53197305483/job/164736164518) |
| `CCP.Avalonia.Tests.GameWindowTests.Classic_PanicSettlesOrTimesOut(responds: False)` | avalonia-linux (5) | 1 | [164742947708](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53199445954/job/164742947708) |

The unnamed Windows errors are additional to the named failures. The [temporary trace](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53231161853/job/164844332851) shows the scheduled settings save entering a null lock. Its named test count still showed zero failures. The [render check](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53197645147/job/164737253020) reached 348 of 367 after the Linux snapshot failure was corrected. See [the changes and evidence](TEST-CHANGES.md).
