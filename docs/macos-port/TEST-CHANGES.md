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
