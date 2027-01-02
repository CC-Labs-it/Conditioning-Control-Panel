# Mac review of Linux checks in tests

The 56 test files inventoried in #6893 contain 107 `OperatingSystem.IsLinux` calls on 106 lines at both `9fcb7eaee4dbb7b09c4932e7ce329c3fa708a1ad` and `55a26361b9212d06f65a55fe46ba4abb66f05609`. Only `AudioOutputBreakerTests.cs`, `OnnxRuntimeSplitTests.cs` and `WebAssetServerTests.cs` changed in this set.

This source review uses line numbers from the second revision and makes no test changes or runtime claims. A Linux guard can return before the assertion, explicitly skip the case or select a different expectation on Mac.

## Tests/CCP.Avalonia.Tests

| Area | Files | Mac coverage and follow-up |
| --- | --- | --- |
| Quick recalibration | `QuickRecalHotkeyTests.cs` | The first fake shell opts into shortcut support. The second keeps the unsupported Mac default but expects a visible hint at line 514. Check both cases after integration and preserve both chord assertions. |
| OCR | `LinuxScreenOcrTests.cs`, `OnnxRuntimeSplitTests.cs` | The Linux model tests skip, while Mac checks a face model, Sherpa and loaded dylibs. Verify the bundled reader against a synthetic text card and expected word boxes. |
| Media links | `GameWindowTests.GlassroadPictures.cs`, `ScrolllerLicenceGuardsTests.cs`, `WebAssetServerTests.cs` | Mac misses the symlink paths. ScrolllerLicenceGuards at line 299 and WebAssetServer at lines 756 and 992 also catch assertion failures on Linux. Keep assertions outside setup error handling and check file and directory escapes in temporary folders. |
| VLC | `BubbleCountGameTests.cs`, `BubbleCountNativeTeardownTests.cs`, `HelpVideoWindowTests.cs`, `LayeredAudioLoopTests.cs`, `RaceTrackPlayerTests.cs` | Missing native playback fails Linux CI but can skip these checks on Mac. Confirm which cases actually ran and verify packaged playback and cleanup separately. |
| Output | `AudioOutputBreakerTests.cs`, `LayeredAudioStartupTests.cs` | Mac omits the unreadable clip and ALSA null device checks. Verify error recovery and muted startup separately. |
| File handling | `ChaosFlashOverlayTests.cs`, `WebAssetServerPortTests.cs` | Mac misses a URL shaped like a relative path and an unreadable saved port. Check refusal and preservation with disposable files. |
| Second launch | `SingleInstanceProcessTests.cs` | The newer-build takeover case returns early. Same-profile activation and isolation from other profiles need independent bundle evidence. |
| Saved sign-in | `AccountSeedTests.cs`, `SecretStoreTests.cs` | Keep the Linux keyring flag assertions because Mac Keychain selection is separate. MacKeychainTests cover a fake provider and sandbox denial. |
| Web process | `BackRoomWindowTests.cs`, `GameWindowTests.WebMemoryGuard.cs` | A stopped Linux memory timer is expected on Mac. This says nothing about WKWebView termination callbacks or their cleanup. |
| Web hosts | `BrowserCopyX11Tests.cs`, `BrowserDocumentCarrierTests.cs`, `JustDropWindowTests.cs` | The thumbnail test expects no provider outside Windows and Linux. The motion case covers a non-game host, and MacGameWebViewTests exercise the local game script with a fake installer. Check document hooks on WKWebView. |
| Desktop frames | `DesktopFramesTests.cs`, `FirstShowStageTests.cs`, `FirstShowX11CaptureTests.cs` | X11 and first-show checks leave Mac window exclusion and monitor selection open. MacDesktopFrameSourceTests use fake frames. |
| Desktop and camera | `DynamicWallpaperTests.cs`, `WebcamCalibrationTests.cs` | An idle or absent moving wallpaper backend passes, while MacWallpaperPlatformTests cover simulated static restoration. Camera progress uses a closed fake and derives the expected count from the same attempt list. |
| Animation | `AvatarTubeLegacyGifTests.cs`, `FrameClockTests.cs`, `HomeMarqueeTests.cs` | Ordinary animation assertions still run, but Linux pressure and game throttling are conditional. Mac idle behavior needs separate observation. |
| Exit instructions | `LeashIncomingAskTests.cs` | The non-Linux text branch checks only a label. Keep physical verification of the advertised exit separate. |
| Key routing | `LeashHoldTests.cs`, `PanicKeyNameParityTests.cs`, `PanicRouteTests.cs` | Linux-only X11, portal and race shell checks leave Mac registration, availability and hold behavior unverified. |
| Portal and shortcuts | `ChaosRunLifecycleTests.cs`, `ChatHotkeyLinuxTests.cs`, `EmiDeskChordTests.cs`, `RemoteSessionReviewTests.cs`, `WaylandCameraHotkeyTests.cs`, `WaylandQuickRecalTests.cs` | These cases target Linux bindings and queued callbacks. An early return can count as a pass without exercising Mac registration. |
| Desktop probes | `AwarenessX11ForegroundTests.cs`, `EmiDeskAppMomentsTests.cs`, `WaylandForegroundTests.cs`, `X11AltTabTests.cs`, `X11OverlayRaiseNativeTests.cs` | Linux-only window, idle, focus, keymap and restacking probes should stay isolated. Check Mac equivalents independently. |
| Game helper | `GameWindowTests.FirstRace.cs`, `GameWindowTests.GameShell.cs`, `GameWindowTests.LinuxRace.cs`, `GameWindowTests.LinuxRaceProbe.cs`, `LinuxRaceHostSandboxProbeTests.cs`, `LinuxRaceHostTests.cs` | Keep Linux process, sandbox and helper checks on Linux. Verify Mac game launch, failure and shutdown through the actual Mac host. |
| GTK environment | `WebKitContentFilterCompileTests.cs`, `WebKitEnvStartupTests.cs` | The content-filter compiler and Linux environment setup do not cover the Apple WebKit runtime. |

## Tests/CCP.Core.Tests

| Area | Files | Mac coverage and follow-up |
| --- | --- | --- |
| Core library | `EnhancementLibraryCoreTests.cs` | A writable directory that cannot be listed is Linux-only in this fixture. Mac file-mode behavior needs separate evidence. |
| Core packaging | `ReleaseEvidenceTests.cs` | The Linux tarball check explicitly skips. Check model resolution from the actual Mac bundle. |
