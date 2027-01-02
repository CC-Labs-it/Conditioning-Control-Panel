# Test changes for the Mac integration branch

These Mac fixture changes are independent of [the proposed inherited Windows and Linux repairs](https://github.com/CC-Labs-it/Conditioning-Control-Panel/pull/6901). Each entry applies to the change named below.

## Mac fixture evidence

These entries describe the corresponding Mac changes as they are integrated. The changes do not replace the snapshot references, lower similarity thresholds, remove assertions or add platform skips. Sources include [the initial Mac run](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53200198949), [the follow-up](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53235266710/job/164857626716) and [the focused Mac fixtures](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53236906545/job/164862924272). The last run also exposed a separate concurrent web profile fault.

### Bitmap byte order

The card check expected RGB `7a86ff` and read `ff867a` from the Mac render. Red and blue are in opposite positions. The affected tests read a native pixel buffer as BGRA. Copying pixels preserves the source format. On Mac only, convert declared RGBA8888 to BGRA8888 before reading those channels. BGRA stays byte-identical and any other format fails. Alpha, coordinates, masks, drawn pixels, expected colors and tolerances stay the same. The same reader also serves the following checks, including tests which already passed.

| Test class | Methods using the changed copy or its helper |
| --- | --- |
| `BubbleSkinPaintersTests` | `TheFieldDrawsAChampagneBubbleOnItsGoldTintedSprite` |
| `BillboardCtaTests` | `CtaShineLeavesOpaqueLabelPixelsUnchanged`, `CtaShineStaysInsideTheFacesRoundedCorners` |
| `BubbleBaublesSkinTests` | `TheFieldDrawsTheOrnamentInPlaceOfTheSpriteAtTheBubblesFade` |
| `BubbleNatashaTests` | `A_red_bubble_draws_in_the_field` |
| `BubbleOverlayTests` | `Pop_draws_particles_above_the_sprite_with_screen_scaling`, `Frozen_chaos_bubble_draws_an_aura_that_clears_on_thaw`, `Ripe_froth_draws_a_gold_rim` |
| `AmbientFxSkiaCompositingTests` | `LayerSharesSkiaPlusCompositingWithGlowBreath`, `SharedPlusLayerIsolatesBackgroundGlowCoreAndSheenAngle` |
| `DareLookTests` | `OpenBlankUnderlineIsDashed`, `SlipScallopsAreHolesShowingTheDesk` |
| `FlashBubbleChaosFrothTests` | `A_froth_carrier_draws_the_pictures_it_took_in` |
| `QuestClipboardArtTests` | `GlintHasWpfOffsetDutyCycleSlantAndGradient`, `StampIsDrawnOnlyDuringItsBeatsAndUsesRotation`, `StampWearsWpfsPadInkAndCastsItsShadowOnTheSlip`, `MotionOffKeepsThePlayedFrameAndResumeStartsThere`, `SceneActuallyDrawsItsGlintAndStampAtTheirPhases`, `RaisedAndPressedPlatesReverseLightingAndOnlyRaisedCastsTwoShadows`, `HaloRendersWaitingGoldAtWpfPulseEndpoints` |
| `PossessionReorderDoorsTests` | `CoveredContainerDoorsMoveAndRemainClickable` |
| `PremiumSparkTests` | `TheBasicCardPaintsGold` |
| `VaultMotesTests` | `VaultLayerGuardSkipsDrawWhenFlagCleared`, `VaultMotesAddHaloCoreAndGlintInIsolatedSkiaLayer` |
| `WindowConfirmationParityTests` | `RenderedCardAndRealButtonClicksMatchWpf` |

### Native libraries and operating system diagnostics

- `OnnxRuntimeSplitTests.OcrAndSherpaEachRunASessionOnTheirOwnOnnxRuntimeInOneProcess` ran both sessions but the Windows module-name filter returned an empty set on the Mac. Inspect the loaded Mach-O images through dyld. [The hosted runtime measurement](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53246483600/job/164893615360) found exactly one `libonnxruntime.1.24.4.dylib` and one `libonnxruntime.dylib`. Require that exact list and the actual 1.32 runtime version. Keep both inference calls, the checked VAD fixture and the Windows and Linux checks. Packaged OCR has its own synthetic input test.

### Fake wake calibration callback

`SherpaWakeCaptureTests.CalibrationPicksStrictestThresholdThatCatchesSaysAndClosesMic` failed with a null reference in its buffer loop on [Windows shard 7](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53191736389/job/164868536492) after the two baseline runs. The fake clears its callback on disposal. The fifth utterance completes after 10 silence buffers of 50 ms cross the 480 ms boundary. The fixture still delivers 12 and dereferenced the cleared field again. Capture the typed callback once and deliver every original buffer, including both late ones. Keep the 5 of 5 message, 0.20 threshold and one disposal, and also require that the fake released its callback. No change to production capture.

### Catalogue discovery profiles

`RealCatalogueFailureFallbackTests.RealDesktopFailureKeepsHardcodedFallbackInsteadOfPartialCandidate` already cleans up its own runtime files. Its module initializer also created an empty profile every time the test adapter loaded the assembly without executing that test. Those directories pollute `CatalogueTabViewTests.A_preset_is_added_like_a_dropped_one_shown_and_forgotten_once_deleted`.

[Paired Mac measurement](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53248083443/job/164898742709) in a separate empty temporary directory for each revision found two leftovers after discovery, four after the test and one more after each assembly query. Register cleanup of just the exact empty non-linked directory owned by this process. Discovery, execution and two further queries then each left zero and both original tests passed. No assertion changes or broad directory cleanup.

### Shortcut hint fixture

Both `QuickRecalHotkeyTests.QuickRecalHint_NamesBothChords_OnlyWhileBothAreArmed` variants failed on [the hosted Mac](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53234911587/job/164856475142). The first shell supplies a fake supported platform, but the second supplies only the two inert registration objects. The Mac default returns before it can ever use those objects. Check the current refusal, both unarmed flags and hidden hint first. Then simulate a supported platform for the second shell too. Preserve both original chord labels, platform expectations and cleanup. This cannot demonstrate native shortcut registration or delivery.
