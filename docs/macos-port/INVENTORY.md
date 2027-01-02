# Mac platform inventory

This static review covers `port/macos` at `9fcb7eaee4dbb7b09c4932e7ce329c3fa708a1ad` for .NET 10 on Apple silicon, macOS 15+. Mac behavior, visuals and audio remain unverified.

## Coverage

C# scope | IsWindows files | IsLinux files | Both | Unique | Direct calls including version checks
---|---:|---:|---:|---:|---:
CCP.Avalonia | 159 | 102 | 56 | 205 | 440
CCP.Core | 19 | 2 | 1 | 20 | 27
Tests | 106 | 56 | 7 | 155 | 260
All | 284 | 160 | 64 | 380 | 727

The expected file counts match case-sensitive `OperatingSystem.IsWindows` and `OperatingSystem.IsLinux` substrings in tracked C#. The 478 Windows and 268 Linux hits include 17 method groups, one XML comment and one test string alongside the calls.

The two active projects have 467 calls, 14 method groups and 12 alias checks. Of these 493 sites, 116 suggest the Linux path, 42 the Windows path, 272 need Mac code and 63 remain unknown.

The broader scan keeps every `IsWindows` or `IsLinux` occurrence in source, even inside longer names. Its 845 hits on 822 lines in 397 files include one shell comment. The tables cover 558 distinct files including 161 without hits. The WPF, VR and Windows OCR product trees have no matches.

With Python 3.9 or later, run `GIT_LFS_SKIP_SMUDGE=1 python3 docs/macos-port/inventory.py` from the repository root with the pinned tree available. It checks the tables against Git by path, line, OS and multiplicity. Use `--write` to regenerate the locations after reviewing the decisions in the script.

## Reading the tables

- Join section, folder and filename, with `.` for the section root and repository-relative folders under Other. The Mac column applies to every location in its row. Repeated filenames split different decisions and repeated tokens preserve multiple hits on one line.
- `w42` and `l42` mean Windows and Linux calls at line 42. Prefixes mark version checks (`v`), method groups (`d`), alias reads (`a`), seam declarations or test wiring (`s`), embedded PowerShell (`p`) and incidental text or path predicates (`r`).
- In active code `@N` marks a Linux-only role at evidence line N (51 files, 45 in Avalonia and 6 in Core) and `+N` highlights a Linux component in a shared file (39 files). A dedicated role includes probes, profiles and Linux-only shipping paths even when the code itself is portable.
- Outside those projects the marks identify Linux-focused suites or artifacts and related shared context. Line 1 can mark the start of a package or fixture and a bare `@` identifies an image by path only. Tests may simulate Linux on any host.

The generator checks 107 paths matching Linux, X11, Wayland, XDG, PipeWire, Flatpak or the packaging tree and scans all 7,784 C# files for native API markers. Routing and file roles come from source review, including unguarded helpers such as `DesktopWallpaper.cs`. The Linux snapshot scope follows `.github/workflows/build.yml` lines 131-133. Naming and API scans alone cannot establish platform exclusivity.

Answer | Evidence and consequence for Mac
---|---
L, Linux path | `unix` uses POSIX paths, modes, shell or managed sockets. `shared` keeps a portable fallback such as bundled fonts. `guard` stays out of Win32, COM, DPAPI or WebView2 code.
W, Windows path | `guard` takes the non-Linux outcome for X11, GTK, glibc, procfs or the Linux game shell. `data` retains the profile asset default in `App.axaml.cs` lines 2429-2467.
M, needs Mac code | `input` needs native keys, pointer or focus handling. `window` covers HWND/XID ownership, geometry, wallpaper and stacking. `capture` requires a Mac display, capture or OCR backend.
M, needs Mac code | `state` covers idle, foreground, power and accessibility signals. `shell` covers desktop integration. `store` lacks a Keychain branch in `SecretStore.cs` lines 91-96.
M, needs Mac code | `web` requires WKWebView handling. `av` covers native devices, libraries and routing. `build` covers platform artifacts, install checks and release selection. `diag` and `probe` need equivalent Mac diagnostics or probes.
?, unknown | `fs` needs volume or profile semantics, `fit` needs display evidence, `ui` needs font or policy review, `lib` needs runtime support, `perf` needs measurements and `policy` needs a platform decision. `test` and `other` record evidence outside the active projects.

Reuse applies only at the cited branch. For example, `Program.cs` lines 1018-1037 already select the platform before the X11 override. Even when a Win32 helper can keep its existing guard, the caller may still need a native implementation.

`M` also flags existing Mac-specific handling. `ExternalOpener.cs` lines 137-138 already select Finder's `open -R`. `WebViewCarrier.cs` lines 26-29 handle Apple all-frame injection while the top-frame path still depends on GTK. Both Mac paths need verification.

`MainShellWindow.PanicKey.cs` lines 47-61 route non-Windows startup to X11, whose listener requires Linux at `X11PanicKey.cs` line 188. The X11 and portal routes also share `PanicRouteGate.cs` line 14. A Mac safety route remains unproven.

## Locations

### CCP.Avalonia

Folder | Mac | File and evidence
---|---|---
. | ?.perf | `Program.cs l748 l1026`
. | ?.policy | `Program.cs l584`
. | ?.ui | `App.axaml.cs w1163`
. | L.guard | `App.axaml.cs w1472 w1513 w2121` `Program.cs w317 w749 w1028 w1068` `WebViewCheck.cs w31 w116` `Win32PanicCheck.cs w32`
. | M.av | `App.Awareness.cs w30` `App.axaml.cs w562 w566`
. | M.build | `CCP.Avalonia.csproj +150`
. | M.diag | `MainWindow.axaml.cs +41`
. | M.input | `App.Awareness.cs w29` `App.axaml.cs w1245`
. | M.probe | `AudioProbe.cs +47` `OverlayCheck.cs w58 l139` `PanicCheck.cs @26` `TubeShapeProbe.cs @28` `X11OverlayProbe.cs @40`
. | M.state | `App.Awareness.cs w28 vw31 l31` `App.axaml.cs w416`
. | W.data | `App.axaml.cs l1499 l2449`
. | W.guard | `App.axaml.cs l1212` `HeadlessSmoke.cs l113` `Program.cs +74 l71 l249 l693 l750 l1035`
Controls | ?.perf | `AmbientFxCanvas.cs +1519`
Controls | M.web | `SpiralEmbedView.cs +96`
Controls/Fx | ?.perf | `FrameClock.cs +938`
Platform | ?.fit | `StartupPlacement.cs l80`
Platform | ?.fs | `SessionAutostart.cs w42` `SingleInstance.cs w134 w273` `WebAssetServer.cs w595`
Platform | ?.lib | `DecodedLoopInput.cs dw36 w58` `SingleInstance.cs w266` `VideoTranscodeEngines.cs w30`
Platform | ?.perf | `LibVlcAudio.cs dw383` `SoftwareRender.cs +91 rl59 l74 l118 l167` `UiHangWatchdog.cs l70` `WatchdogClock.cs w17`
Platform | ?.policy | `LeashHead.cs l73`
Platform | ?.ui | `AppFonts.cs w68` `SystemEmojiFontCollection.cs w63`
Platform | L.guard | `AppUpdater.cs w686` `CompanionApiKey.cs w39` `DynamicWallpaperBase.cs w148` `HomeBrowserWebView2Settings.cs w26` `InstallerAssetsPath.cs w53`
Platform | L.guard | `KeywordTriggerHead.cs w58` `LockCardDeadManSwitch.cs w299` `MemoryTrim.cs w93` `ScrolllerHead.cs w69 w81` `SpiralWebView2Policy.cs w27` `SystemSound.cs w40`
Platform | L.guard | `TcLegacySaveReader.cs sw61 dw61 aw83 aw116 w350` `TrailerWebView2Settings.cs w27` `VideoTranscodeEngines.cs w81` `Win32AwarenessForegroundProbe.cs w89`
Platform | L.guard | `Win32AwarenessMicrophoneProbe.cs w22` `Win32BrowserCopyThumb.cs w25` `Win32ChatHotkey.cs w37` `Win32GhostMirror.cs w40 w156 w185` `Win32Input.cs w142`
Platform | L.guard | `Win32OptionsDismiss.cs w24 w60`
Platform | L.guard | `Win32Overlay.cs w59 w71 w94 w171 w243 w267 vw301 w378 w386 w396 w407 w419 w426 w438 w459 w508 w542 w550 w583 w608 w633 w658 w759` `Win32PanicKey.cs w99 w108`
Platform | L.guard | `Win32QuickRecalHotkey.cs w59` `Win32Window.cs w32 w122` `Win32Windows.cs w30 w59` `WinMmMicSource.cs w74` `WindowsCameras.cs w57 w95 vw96 w158 w215`
Platform | L.guard | `WindowsHelperJob.cs w34` `WindowsOcrSource.cs w17`
Platform | L.shared | `AppFonts.cs w38` `ExternalOpener.cs sw29 dw29 aw73` `LocalAiHardwareProbe.cs w15 w32` `ShellVideoThumbnail.cs w16` `SystemSound.cs sw33 dw33 aw54`
Platform | L.shared | `TcExpoVirtualHost.cs w23` `VideoThumbnail.cs sw21 dw21 aw28` `WebcamScreens.cs w28`
Platform | L.unix | `WebcamTracker.Remembered.cs w46`
Platform | M.av | `AwarenessMicrophoneProbe.cs @41 l41` `DuckRecovery.cs +85` `LibVlcAudio.cs +29 l54 w203 l224 l240 w252 l253 w306 l314 l353 w577 l578 w1393 l1395 l1442 w1478`
Platform | M.av | `PulseMicSource.cs +13 l34 w34` `SherpaWakeSpotter.cs +19 l24` `WebcamTracker.cs +88 w93 l160 w160`
Platform | M.build | `AppUpdater.cs w93 w160 w273 w431 w511 w530`
Platform | M.capture | `FirstShowCapture.cs l38 w55 w69 w83` `RapidScreenOcrEngine.cs @31` `ScreenFrameSource.cs +25 w24 l25` `ScreenMirrorHead.cs w12 w25`
Platform | M.capture | `ScreenOcrService.cs +56 sl30 dl30 al37 l60` `X11BrowserCopyThumb.cs @12 l70`
Platform | M.diag | `RenderBudget.cs +204` `RenderFailureReport.cs w93 l96 l151` `StallFacts.cs w67 l73` `UiThreadStacks.cs w46`
Platform | M.input | `EscapeClaim.cs l68 w195` `GazeDriftMouseHook.cs w25 w28 w67 w108` `KeyCapture.cs +37` `KeyboardReclaim.cs w21` `KeywordTriggerHead.cs w32 l32 l51 w70 l70 l72`
Platform | M.input | `PortalCameraHotkey.cs @14 l48` `PortalChatHotkey.cs @14 l47` `PortalEmiHotkey.cs @14 l50` `PortalPanicShortcut.cs @12 l74` `PortalPauseShortcut.cs @14`
Platform | M.input | `PortalQuickRecalHotkey.cs @14` `RipplePointer.cs w28 l36` `StartupPlacement.cs w116 l116` `SuperPointer.cs w33 l34 w44 l45 w58 l59`
Platform | M.input | `X11GazeDriftMouseHook.cs @6 l40 l54` `X11KeywordInput.cs @9` `X11OptionsDismiss.cs @13 l71` `X11PanicKey.cs @10 l188` `X11Pointer.cs +19 w38 w42 l56`
Platform | M.input | `X11SummonChord.cs @12 l80`
Platform | M.shell | `ExternalOpener.cs w128` `LauncherShortcutWriter.cs w48 w87` `OsNotifications.cs l53 w63` `RemoteJoinAttention.cs w24` `SessionAutostart.cs w16 w20 w27 w54`
Platform | M.shell | `TrashBin.cs w63` `XdgAutostart.cs @10`
Platform | M.state | `ActivityIdleSource.cs +20 l21` `Avatar3dLookBaker.cs w383 l384` `BarkHead.cs w497` `DesktopIdle.cs +22 w21 l22 l50` `KeywordTriggerHead.cs w170 w255`
Platform | M.state | `LinuxScreenBlank.cs @30` `MprisMediaWatcher.cs @47 l47` `ScrolllerAwayHost.cs +37 w36 l37 w47 l48` `UiMotionPreference.cs w36`
Platform | M.state | `WaylandAwarenessInputProbe.cs @11 l29` `WaylandForeground.cs @18 l36` `Win32Windows.cs w90 w91` `X11ActiveWindow.cs @11 l112`
Platform | M.state | `X11AwarenessInputProbe.cs @10 l117` `X11Windows.cs @16 l77`
Platform | M.store | `SecretStore.cs l42 w91 l92 w95 l96`
Platform | M.web | `JustDropAssetTransport.cs w28 l33 w48` `LocalPageContextMenu.cs @15 l15` `ScrolllerWebHostGate.cs w70 w112 l113` `ScrolllerWebKitFilter.cs @12 l86`
Platform | M.web | `TrailerBrowserPolicy.cs w13 l15` `WebAudioProbe.cs w11 l13` `WebFullscreenSignal.cs w13 l15` `WebKeySignal.cs w17 l19` `WebNavigationErrorSignal.cs w15 l17`
Platform | M.web | `WebViewAudio.cs w24 l26` `WebViewCarrier.cs +26 l29` `WebViewStill.cs w38 l40` `WebViewZoom.cs w75 l79 w91 l93`
Platform | M.window | `BubbleCountWedgeWatchdog.cs w99` `DesktopWallpaper.cs @22` `DynamicWallpaperFactory.cs w11 l12` `ForegroundGrab.cs w22 w27 w33 w78`
Platform | M.window | `MonitorCentimetres.cs l36 w37` `NativeViewCut.cs w32 l35 w54 l56 w97 l103` `NativeWindowOwner.cs w53 w139` `OverlayZOrder.cs w49` `OwnedStaysAbove.cs w35`
Platform | M.window | `WallpaperHead.cs w31 l32` `X11DynamicWallpaper.cs @15` `X11Overlay.cs +48 w123 w132 l151 w180 w194 w699 w763` `X11ScreenSettle.cs @18 l29`
Platform | W.guard | `FramelessShadow.cs @69 w69` `LinuxPerf.cs @18 l18` `LinuxThreadFacts.cs @17 l31` `MemoryTrim.cs l47 l140` `RaceEngineDownload.cs @20 l20`
Platform | W.guard | `SingleInstance.cs l322 l335 l400` `WebKitContextPin.cs @11 l59 l188` `WebKitGlibWait.cs @47 l50` `WebProcessMemoryGuard.cs @11 l58 l234 l283`
Platform | W.guard | `X11Overlay.cs w560` `fontconfig-no-type1.conf @4`
Properties/PublishProfiles | M.build | `linux-x64.pubxml @6`
Views/AvatarTube | ?.perf | `AvatarTubeWindow.LegacyGif.cs l41 l108`
Views/AvatarTube | M.state | `AvatarTubeWindow.Windowing.cs w658`
Views/AvatarTube | M.window | `AvatarTubeWindow.InputShape.cs w202` `AvatarTubeWindow.Windowing.cs l387 dw720`
Views/BackRoom | ?.fs | `BackRoomFlashBridge.cs w87`
Views/Chaos | M.input | `ChaosCursorGlowOverlay.cs +45`
Views/Chaos | M.window | `ChaosHudWindow.axaml.cs l461 w469` `ChaosOverlayWindow.axaml.cs w316`
Views/Controls | ?.fs | `SeasonRecapWindow.axaml.cs +216`
Views/Controls | ?.ui | `ProfilePlate.cs w146`
Views/Controls | L.guard | `CounterSheetView.Page.cs w134` `WebHost.Bounds.cs w84` `WebHost.axaml.cs w552`
Views/Controls | M.web | `WebHost.PageVisibility.cs w27 l33` `WebHost.Sink.cs sw18 dw18 aw26 aw30 w39 w95 l99 w104`
Views/Controls | M.web | `WebHost.axaml.cs w110 w351 w396 w834 l1100 w1119 l1119 w1124 w1139`
Views/Controls | W.guard | `WebHost.axaml.cs l1325 l1334`
Views/Controls/AppSettings | ?.lib | `AudioSettingsBinder.cs aw234 sw269 w269 w302`
Views/Controls/AppSettings | ?.perf | `PerformanceSettingsSection.axaml.cs +114`
Views/Controls/AppSettings | L.unix | `DataSettingsSection.axaml.cs w439`
Views/Controls/AppSettings | M.input | `DevicesSettingsSection.axaml.cs l48 w977`
Views/Controls/Companion | ?.ui | `KeywordTriggersPanel.axaml.cs w60`
Views/Controls/Leash | M.window | `LeashPunishWindow.cs w307`
Views/Controls/Studio | M.capture | `BrainDrainFeatureControl.axaml.cs w101`
Views/Controls/Studio | M.window | `WallpaperFeatureControl.axaml.cs +205`
Views/Deeper | ?.fit | `EnhancementPlayerWindow.Fullscreen.cs w106 w116`
Views/Deeper | L.guard | `DeeperEditorWindow.axaml.cs w303`
Views/Dialogs | L.shared | `LocalAiSetupWizard.axaml.cs w265` `MessageDialog.axaml.cs aw107`
Views/Dialogs | M.build | `UpdateNotificationDialog.axaml.cs w32 w75`
Views/Games | ?.fit | `GameWindow.cs w558`
Views/Games | ?.lib | `GameWindow.Arcademy.cs w279`
Views/Games | ?.perf | `DressingRoomHost.cs l458 l467` `GameWindow.Glassroad.cs l55`
Views/Games | L.guard | `GameWindow.FypGhost.cs w270` `GameWindow.Tc.Import.cs dw17`
Views/Games | M.web | `GlassroadHostRules.cs l32`
Views/Games | M.window | `GameWindow.FypGhost.cs w38 w53` `GameWindow.JustDropOwner.cs w160`
Views/Games | W.guard | `GameActivity.cs +24 l24 l37` `GameWindow.FirstRace.cs @1 dl17` `GameWindow.GameShell.cs @1 l32 l46` `GameWindow.Glassroad.cs l173`
Views/Games | W.guard | `GameWindow.Tc.Media.cs l51` `GameWindow.Tc.cs l63` `GameWindow.cs l450` `LinuxRaceHost.cs @18 l51 l133 l175 l194`
Views/Overlays | ?.fit | `FlashOverlayWindow.cs w237` `MandatoryVideoOverlay.cs w890`
Views/Overlays | ?.perf | `WinterLayer.cs l188`
Views/Overlays | M.av | `MandatoryVideoOverlay.cs w543`
Views/Overlays | M.capture | `BrainDrainCapturePump.cs w143` `BrainDrainOverlay.cs +77`
Views/Overlays | M.diag | `FlashOverlay.Remix.cs l139 w144`
Views/Overlays | M.input | `ChasterBookedPop.cs w31`
Views/Overlays | M.window | `BouncingTextOverlay.Scrawl.cs w36` `BubblePayloadHost.cs +69` `FloatingVideoFrame.cs w42 w43 l286` `LightsDownOverlay.cs +76`
Views/Overlays | M.window | `SharedOverlayHost.cs w64 w359`
Views/Overlays/DesktopFrames | M.capture | `DesktopFrameRules.cs +21` `DesktopFrames.cs +22 dw20` `PipeWireStream.cs @9` `PortalFrameSource.cs @19` `X11DesktopCapture.cs @9`
Views/Tabs | ?.ui | `BambiTakeoverTabView.axaml.cs w640` `LockdownTabView.axaml.cs w352` `ProgramsTabView.Run.cs w162`
Views/Tabs | L.shared | `AssetsTabView.Wall.cs w463` `AssetsTabView.axaml.cs w452`
Views/Tabs | W.guard | `AwarenessTabView.axaml.cs al139`
Views/Windows | ?.fit | `MainShellWindow.BrowserFullscreen.cs l55` `MainShellWindow.WindowChrome.cs w158` `MainShellWindow.WorkAreaFit.cs l94 w226 w234`
Views/Windows | ?.perf | `MainShellWindow.axaml.cs l131`
Views/Windows | ?.ui | `MainShellWindow.Settings.cs w133`
Views/Windows | L.unix | `ModCreatorWindow.axaml.cs w2205`
Views/Windows | M.build | `MainShellWindow.AccountShell.cs w56`
Views/Windows | M.capture | `MainShellWindow.BrowserFullscreen.cs w48 l48`
Views/Windows | M.input | `MainShellWindow.CameraHotkey.cs l24 w39` `MainShellWindow.ChatHotkey.cs w32 l33` `MainShellWindow.LeashHold.cs w59 w72 w81`
Views/Windows | M.input | `MainShellWindow.PanicKey.cs w47 w462 l528` `MainShellWindow.PauseKey.cs l34` `MainShellWindow.QuickRecal.cs w29 l32 w33 l33 l61`
Views/Windows | M.input | `MainShellWindow.WorkAreaFit.cs w99 l100`
Views/Windows | M.shell | `MainShellWindow.Tray.cs w389 w432 w473 w584`
Views/Windows | M.window | `IntakeHostWindow.Owner.cs w59` `LockCardWindow.axaml.cs l1391 w1397` `MainShellWindow.TakeoverFullscreenRetry.cs w78`
Views/Windows/EmiDesk | M.input | `EmiDeskService.cs l310 sw328 dw328 aw374` `EmiDeskWindow.Alive.cs w22`
Views/Windows/EmiDesk | M.window | `EmiDeskWindow.InputRegion.cs w60 w94` `EmiDeskWindow.Topmost.cs w23` `EmiDeskWindow.axaml.cs w369`
Views/Windows/WelcomeShow | ?.fit | `FirstShowStageWindow.Guide.cs w81 w93`
Views/Windows/WelcomeShow | M.input | `FirstShowStageWindow.cs w185`

### CCP.Core

Folder | Mac | File and evidence
---|---|---
. | ?.fs | `PreviewProfile.cs w90 w102`
. | L.unix | `CoreModArt.cs w170`
Helpers | M.shell | `RevealArguments.cs +38`
Models | L.unix | `CompanionPhrase.cs w97`
Services | L.unix | `CcpmodArchive.cs w19`
Services | W.guard | `LinuxDependencies.cs @17 l146` `LinuxWebKitEnv.cs @17`
Services/AIService | L.unix | `OllamaSetupService.cs w163 w186`
Services/Account | ?.lib | `DiscordRichPresenceService.cs +6`
Services/Account | L.unix | `LoopbackOAuth.cs w39 w238`
Services/Companion | ?.fs | `RainAssetInstaller.cs w156`
Services/Content | ?.fs | `LocalFileSafety.cs w8` `ReleaseContentService.cs w1113`
Services/Content | L.unix | `ReleaseContentService.cs w1073`
Services/Deeper | L.unix | `EnhancementLibrary.cs w75`
Services/Glassroad | M.web | `GlassroadPictures.cs +21`
Services/Launcher | M.shell | `LauncherShortcuts.cs +69`
Services/Race | ?.fs | `RaceEngineFetcher.cs w168`
Services/Race | ?.policy | `IRaceEngineFetch.cs +10`
Services/Race | L.unix | `RaceEngineFetcher.cs w104 w114`
Services/Race | M.build | `RaceEngineFetcher.cs @112 l143`
Services/Race | W.guard | `RaceEngineManifest.cs @18` `RaceShellProtocol.cs @3`
Services/Safety | M.input | `PanicRouteGate.cs @14`
Services/Settings | ?.fs | `CloudSettingsBackup.cs dw265 rw333 rw342 rw646 rw647` `KeptRecord.cs w26` `SettingsService.cs w101`
Services/Settings | L.guard | `SettingsService.cs w1190`
Services/Update | L.guard | `WindowsPrograms.cs w15`
Services/Update | M.build | `ReleaseFeed.cs +59`
Services/Webcam | L.guard | `WebcamDeviceScan.cs w36`
Services/Webcam | L.unix | `GazeMemoryFile.cs w108`
Vr | ?.policy | `VrBridge.cs w130` `VrBridgeCert.cs w80`

### Tests

Folder | Mac | File and evidence
---|---|---
CCP.Avalonia.GeneralSettings.Tests | ?.test | `GeneralDisplayStartupTests.cs w143 w156 w179 w205 w218 w240` `GeneralSettingsTestProfile.cs w61`
CCP.Avalonia.Language.Tests | ?.test | `AssemblyInfoDiscoveryTests.cs w25` `LanguageSelectorTests.cs w596`
CCP.Avalonia.Migration.Tests | ?.test | `RealProfileMigrationTests.cs +44 w138`
CCP.Avalonia.Snapshot.Tests | ?.test | `.gitattributes @1` `.gitignore @1` `CCP.Avalonia.Snapshot.Tests.csproj @1` `VerifiedRowSnapshotTests.cs @1`
CCP.Avalonia.Snapshot.Tests/Snapshots | ?.test | `release-content-mod-manager-rows.verified.png @` `release-content-mod-manager-rows.verified.txt @1`
CCP.Avalonia.Snapshot.Tests/Snapshots | ?.test | `win-layered-audio.verified.png @` `win-layered-audio.verified.txt @1`
CCP.Avalonia.Tests | ?.test | `AccountSeedTests.cs l246` `AccountSettingsSectionTests.cs dw281` `AchievementUnlockAnnounceTests.cs sw51 sw57 sw84 sw96 sw102 sw116`
CCP.Avalonia.Tests | ?.test | `AppFontsTests.cs w64 w95 w148 w194` `AppUpdaterTests.cs +45 w76 w484` `AudioOutputBreakerTests.cs l182`
CCP.Avalonia.Tests | ?.test | `AudioSettingsTests.cs sw45 sw46 sw130 sw147 sw153 sw162 sw169` `AvaloniaTestDispatcherTests.cs w33` `AvatarTubeLegacyGifTests.cs l80`
CCP.Avalonia.Tests | ?.test | `AvatarTubeWindowingTests.ClickThrough.cs w52` `AvatarTubeWindowingTests.PaintRegion.cs w103` `AwarenessLinuxProbesTests.cs @7`
CCP.Avalonia.Tests | ?.test | `AwarenessMouthSeedTests.cs w36` `AwarenessPortalNoticeTests.cs @27 sl58 sl66 sl89` `AwarenessWin32NativeTests.cs w31`
CCP.Avalonia.Tests | ?.test | `AwarenessX11ForegroundTests.cs @13 l32` `BackRoomWindowTests.cs l615` `BrainDrainCapturePumpTests.cs w34 w58`
CCP.Avalonia.Tests | ?.test | `BrainDrainIntegrationTests.cs w179 w227` `BrainDrainMeltWiringTests.cs +137` `BrainDrainOledAndWaylandBlurTests.cs @19`
CCP.Avalonia.Tests | ?.test | `BrowserCopyX11Tests.cs @9 w22 l22 w22 l22 l66 l75` `BrowserDocumentCarrierTests.cs +14 l68` `BrowserPopupTests.cs w100 w103`
CCP.Avalonia.Tests | ?.test | `BrowserResetNoticeTests.cs w56` `BubbleCountGameTests.cs l207` `BubbleCountNativeTeardownTests.cs l216` `ChaosFlashOverlayTests.cs l362`
CCP.Avalonia.Tests | ?.test | `ChaosHudGraceTests.cs w92` `ChaosRunLifecycleTests.cs l53` `ChasterBillTests.cs w71 w78 w92` `ChasterBookedPopTests.cs w84`
CCP.Avalonia.Tests | ?.test | `ChatHotkeyLinuxTests.cs @18 l31 l101` `ContentHitTestTests.cs w36` `CoreStandInTests.cs +130` `DesktopFramesTests.cs +147 l476`
CCP.Avalonia.Tests | ?.test | `DevicesPanicKeyCaptureTests.cs w46` `DiscordRichPresenceTests.cs +23 w259` `DuckRecoveryTests.cs w581` `DynamicWallpaperTests.cs +362 w341 l342`
CCP.Avalonia.Tests | ?.test | `EdgeParticlesTests.cs w173` `EmiDeskAppMomentsTests.cs l152` `EmiDeskChordTests.cs sw39 sw41 sw63 sw267 sw273 sw297 l308`
CCP.Avalonia.Tests | ?.test | `EmiDeskSettingsSpeechTests.cs sw496 sw498 sw519` `EmiOptionsX11Tests.cs @15` `EmiPortalHotkeyTests.cs @21 sw42 sw50 sw131 sw187 sw246`
CCP.Avalonia.Tests | ?.test | `ExternalOpenerTests.cs sw92 sw96 sw111 sw118 sw122 sw125 sw142 sw185 sw191 sw200` `FirstShowGuideMonitorTests.cs w174` `FirstShowStageTests.cs l612`
CCP.Avalonia.Tests | ?.test | `FirstShowX11CaptureTests.cs @24 l65 l153 l154` `FrameClockTests.cs l773` `FramelessShadowTests.cs @24` `GameStillTests.cs w59`
CCP.Avalonia.Tests | ?.test | `GameWindowTests.Arcademy.cs w329` `GameWindowTests.FirstRace.cs @19 l87 l113 l275` `GameWindowTests.GameShell.cs @16 l24 l100 l132`
CCP.Avalonia.Tests | ?.test | `GameWindowTests.GentleHosts.cs w53` `GameWindowTests.GlassroadPictures.cs l309 l402` `GameWindowTests.GoonOnline.cs w267`
CCP.Avalonia.Tests | ?.test | `GameWindowTests.LinuxRace.cs @14 l21 l47 l123 l159 l308 l335 l353` `GameWindowTests.LinuxRaceProbe.cs @33 l39 l46 l70 l104 l110`
CCP.Avalonia.Tests | ?.test | `GameWindowTests.Tc.cs +453` `GameWindowTests.TcImport.cs rw137` `GameWindowTests.WebMemoryGuard.cs @10 l95 l99 l103 l137`
CCP.Avalonia.Tests | ?.test | `GoonTransferCacheTests.cs w64` `HelpVideoWindowTests.cs l159` `HomeMarqueeTests.cs l317` `HostedPageSinkTests.cs sw35 sw38 sw67 sw77 sw80 sw95`
CCP.Avalonia.Tests | ?.test | `InstallerAccountMigrationTests.cs w149` `InstallerAssetsPathTests.cs w65` `JustDropWindowTests.cs l413 w587` `KeywordAudioRuntimeTests.cs w132`
CCP.Avalonia.Tests | ?.test | `KeywordVoiceTests.cs w157` `LauncherLinksTests.cs w143` `LayeredAudioLoopTests.cs l37 l78` `LayeredAudioStartupTests.cs @12 l75`
CCP.Avalonia.Tests | ?.test | `LeashAskTests.cs +75` `LeashHoldTests.cs l309 l442 l665` `LeashIncomingAskTests.cs +584 l594 l625 l669` `LeashPunishTests.cs +35`
CCP.Avalonia.Tests | ?.test | `LibVlcNativeTests.cs @10` `LinuxFreezeEvidenceTests.cs @11` `LinuxMediaDefaultTests.cs @9` `LinuxRaceHostSandboxProbeTests.cs @11 l29 l36 l45`
CCP.Avalonia.Tests | ?.test | `LinuxRaceHostTests.cs @22 l119` `LinuxScreenBlankTests.cs @11` `LinuxScreenOcrTests.cs @16 l25` `LinuxSettingsFreezeTests.cs @25 w41 w58`
CCP.Avalonia.Tests | ?.test | `LocalAiSetupWizardTests.cs w175` `LocalProvidersTests.cs w154` `LoginDeviceCodeTests.cs sw363 sw369 sw388`
CCP.Avalonia.Tests | ?.test | `MediaHistoryWindowTests.cs sw418 sw425 sw448` `MessageDialogTests.cs sw128 sw133 sw141 sw148 sw155 sw157 sw159 sw166`
CCP.Avalonia.Tests | ?.test | `ModCreatorPart1LookTests.cs w254` `MonoConsumerSourceTests.cs rw31` `MprisMediaWatcherTests.cs @11` `OfflineModeShellTests.cs w39`
CCP.Avalonia.Tests | ?.test | `OnnxRuntimeSplitTests.cs +16 l28 l57` `OverlayBackendDispatchTests.cs w64` `PanicKeyNameParityTests.cs +59 l51 l70` `PanicKeyPortalRebindTests.cs @19`
CCP.Avalonia.Tests | ?.test | `PanicRouteTests.cs l53` `PortalEffectQueueTests.cs @13` `PortalLeashHoldTests.cs @10` `PortalPauseShortcutTests.cs @18` `ProbeSandboxTests.cs w39`
CCP.Avalonia.Tests | ?.test | `ProgramsRunViewTests.cs w77` `ProgramsWpfParityC36Tests.cs w96` `PulseMicSourceTests.cs @7` `QuickRecalHotkeyTests.cs l514` `QuizDroneTests.cs w110`
CCP.Avalonia.Tests | ?.test | `RaceEngineDownloadTests.cs @15` `RaceTrackPlayerTests.cs l29` `RemoteSessionReviewTests.cs l137` `RenderBudgetTests.cs w149`
CCP.Avalonia.Tests | ?.test | `RoadmapNodeTests.cs sw191 sw198 sw209` `ScrolllerAwayHostTests.cs w81` `ScrolllerLicenceGuardsTests.cs l299` `ScrolllerWebGateTests.cs w98 w146`
CCP.Avalonia.Tests | ?.test | `SecretStoreTests.cs +109 w40 w115 w130 l161 l172` `SectionStripDepthFxShellTests.cs w33`
CCP.Avalonia.Tests | ?.test | `ServerAnnouncementInboxTests.cs w55 sw331 sw331 sw336 sw347 sw347` `SharedOverlayHostTests.cs w123` `ShellAssetsCompletionTests.cs w33`
CCP.Avalonia.Tests | ?.test | `ShellSettingsWiringTests.cs w339` `ShellTrayTests.cs +418 w103 w169 w204` `SingleInstanceProcessTests.cs w22 w59 l184 w208 w209 w221`
CCP.Avalonia.Tests | ?.test | `SingleInstanceTests.cs w363 w373 w376 w409 w763 w1505` `SoftwareRenderTierTests.cs @21` `StartupRepairTests.cs w13` `StudioRackWireTests.cs w135`
CCP.Avalonia.Tests | ?.test | `SuperCornerTileTests.cs w63 w183` `SuperPageRowsTests.cs w246` `TestIsolationTests.cs w434` `UiThreadStackCaptureTests.cs w21 w30 w38 w46`
CCP.Avalonia.Tests | ?.test | `UndertowOverlayTests.cs w105 w106` `UndertowProofTests.cs w73` `UpdateCheckFallbackTests.cs w61 w138` `VideoThumbnailAssetsTests.cs sw19 sw23 sw29`
CCP.Avalonia.Tests | ?.test | `VideoWedgeWatchdogTests.cs w197` `WallpaperEngineTests.cs +339` `WallpaperFeatureControlTests.cs +236` `WallpaperHostTests.cs @12`
CCP.Avalonia.Tests | ?.test | `WasapiSessionsBesideNAudioTests.cs w15` `WaylandAwarenessIdleStartupTests.cs @14` `WaylandCameraHotkeyTests.cs @17 l93 l144 l200 l242`
CCP.Avalonia.Tests | ?.test | `WaylandForegroundTests.cs @6 l106` `WaylandQuickRecalTests.cs @17 l180` `WebAssetServerPortTests.cs l99` `WebAssetServerTests.cs w298 l753 l980`
CCP.Avalonia.Tests | ?.test | `WebHostProbeTests.cs @12` `WebKitContentFilterCompileTests.cs @12 l32` `WebKitContextPinTests.cs @8`
CCP.Avalonia.Tests | ?.test | `WebKitEnvStartupTests.cs @9 l68 l85 l96 l105 l122 l137 l155 l171 l180 l191 l209 l224 l244` `WebKitGlibWaitTests.cs @10` `WebViewCheckTests.cs w46`
CCP.Avalonia.Tests | ?.test | `WebViewZoomTests.cs +11` `WebcamCalibrationTests.Remembered.cs w102` `WebcamCalibrationTests.cs l801 w801` `WebcamDevicePickerTests.cs +107`
CCP.Avalonia.Tests | ?.test | `WebcamProbeFallbackTests.cs w258` `WebcamTrackerTests.cs +118` `WelcomeBackRestoreTests.cs dw131` `Win32AwarenessForegroundProbeTests.cs w40 w57`
CCP.Avalonia.Tests | ?.test | `Win32AwarenessMicrophoneProbeTests.cs w51` `WinAvaloniaParityTests.cs w270` `WindowsAudioSessionTests.cs w47 w93 w100` `WindowsCameraTests.cs w101`
CCP.Avalonia.Tests | ?.test | `WindowsHelperSafetyTests.cs +49 w17` `X11AltTabTests.cs @13 l176` `X11ForegroundProbeTests.cs @8` `X11KeywordInputTests.cs @9`
CCP.Avalonia.Tests | ?.test | `X11OverlayRaiseNativeTests.cs @12 l78 l130` `X11OverlayRestackTests.cs @8` `X11PauseKeyTests.cs @11` `X11VideoEscapePartATests.cs @22`
CCP.Avalonia.Tests | ?.test | `XdgConfigSandboxTests.cs @14 w46`
CCP.Core.Settings.Tests | ?.test | `SettingsPublicationTests.cs w60 w153 w180 w206`
CCP.Core.Tests | ?.test | `CCP.Core.Tests.csproj +73` `CloudSettingsBackupTests.cs dw41` `ContentLocatorNormalizeTests.cs w43` `ContentPackStoreTests.cs w70 w233 w239`
CCP.Core.Tests | ?.test | `CoreModArtResolutionTests.cs w80 w88` `EnhancementLibraryCoreTests.cs l51` `LinuxDependenciesTests.cs @7` `LinuxReleasePickTests.cs @9 rw37`
CCP.Core.Tests | ?.test | `LinuxWebKitEnvTests.cs @7` `ModServiceCoreTests.cs w379 w479` `OllamaSetupServiceTests.cs w26 w40` `PanicRouteGateTests.cs @3`
CCP.Core.Tests | ?.test | `PhraseImportAudioPathTests.cs w21` `PreviewAssetsPathTests.cs w56` `RaceEngineFetcherTests.cs @16 w90 w182 w195 w274` `RaceShellMediaTests.cs @7`
CCP.Core.Tests | ?.test | `RainAssetInstallerTests.cs w99` `RainPackReaderTests.cs w22` `ReleaseEvidenceTests.cs +54 l42 pw123` `ReleaseFeedTests.cs +81 w257`
CCP.Core.Tests | ?.test | `RememberedGazeTests.cs w689` `RevealArgumentsTests.cs +28` `RoadmapServiceAtomicSaveTests.cs w62` `SessionExportLocalPathTests.cs w13`
CCP.Core.Tests | ?.test | `SubliminalWhisperTests.cs w34` `XScreenSaverPackagingTests.cs @10`
CCP.SingleInstance.Probe | ?.test | `Program.cs w23 w28`
ConditioningControlPanel.Tests | ?.test | `BubbleSkinSoundsTests.cs w94`
Shared | ?.test | `AvaloniaTestDispatcher.cs +158 w70`

### Other

Folder | Mac | File and evidence
---|---|---
.github/scripts | ?.other | `cloud-test-env.sh @22` `core-guards.sh rl60` `glassroad-shell-packaging.test.cjs @10`
.github/workflows | ?.other | `build.yml +131` `distro-check.yml @3` `snapshot-lock.yml @4`
Assets/web/backroom/room | ?.other | `render-budget.js +5` `screen-animation-budget.js +4`
Assets/web/backroom/room/tests | ?.other | `linux-render.test.mjs @24` `screen-animation-budget.test.mjs @4`
Assets/web/glassroad-shell | W.guard | `README.md @1` `main.js @3` `preload.js @2`
Assets/web/glassroad-shell/tests | W.guard | `shell.test.cjs @45`
Assets/web/glassroad/tests | ?.other | `linux-pictures.test.mjs @8`
Assets/web/shared | ?.other | `carrier.js +2`
Assets/web/shared | W.guard | `linux-render.js @6`
CCP.LinuxSmoke | ?.other | `CCP.LinuxSmoke.csproj @4` `Program.cs @491`
docs | ?.other | `avalonia-linux-install.html @1` `linux-beta1-gaps.html @1`
packaging/aur | ?.other | `PKGBUILD @1` `test-local.sh @1` `test-notice.sh @1`
packaging/flatpak | ?.other | `io.github.CodeBambi.ConditioningControlPanel.yml @1`
packaging/linux | ?.other | `.gitignore @1` `RT-ENGINE-NOTICES.txt @1` `THIRD-PARTY-NOTICES.txt @1` `VLC-NOTICES.txt @1` `build-tarball.sh @1` `conditioning-control-panel.sh @1`
packaging/linux | ?.other | `install.sh @1` `rt-engine-check.sh @1` `smoke-tarball.sh @1` `test-launcher.py @1` `test-open-with.sh @1` `test-rt-engine.py @1` `test-rt-spike.mjs @1`
packaging/linux/distro-check | ?.other | `all.sh @1` `inner.sh @1` `run.sh @1`
packaging/linux/rt-spike | ?.other | `README.md @1` `bench-server.mjs @1` `electron-main.js @1` `make-report.mjs @1` `report-template.md @1` `run-windows.ps1 +1` `run.sh @1`
packaging/linux/rt-spike | ?.other | `spike.js @1` `wk-bench.py @1`
packaging/linux/share/applications | ?.other | `io.github.CodeBambi.ConditioningControlPanel.Editor.desktop @1` `io.github.CodeBambi.ConditioningControlPanel.Player.desktop @1`
packaging/linux/share/applications | ?.other | `io.github.CodeBambi.ConditioningControlPanel.desktop @1`
packaging/linux/share/icons/hicolor/128x128/apps | ?.other | `io.github.CodeBambi.ConditioningControlPanel.png @`
packaging/linux/share/icons/hicolor/256x256/apps | ?.other | `io.github.CodeBambi.ConditioningControlPanel.png @`
packaging/linux/share/metainfo | ?.other | `io.github.CodeBambi.ConditioningControlPanel.metainfo.xml @1`
packaging/linux/vlc | ?.other | `.gitignore @1` `build-inner.sh @1` `build.sh @1` `check.sh @1` `plugins.allow @1` `probe.py @1` `versions.env @1`
scripts | ?.other | `panic-check.sh @2` `secrets-roundtrip.sh @2` `speech-capture-check.sh @2` `x11-overlay-probe.sh @2`
scripts/secrets-roundtrip | ?.other | `Dockerfile @1`
