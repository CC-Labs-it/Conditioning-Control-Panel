# Mac review of Linux checks in `CCP.Avalonia/Platform`

## Open risks

- Mac sign-off remains on hold for global panic, Escape ownership, leash release, voice stop and emergency cover removal. Preserve every existing exit, consent check and lock rule while these paths await separate safety tests.
- For a stalled UI, `LockCardDeadManSwitch.cs` lines 247-267 only dispatch emergency removal to HWND and XID backends. Its final process termination path at lines 201-205 gives no evidence that a Mac cover drops independently of the dispatcher. Test that failure path separately.
- A Mac capture, foreground or WKWebView helper can exist while individual callers still lack a route. The tables identify the branch in this folder only. No product behavior, device access, audio, visual result or permission flow was tested in this review.

## Scope and evidence

[Inventory PR #6893](https://github.com/CC-Labs-it/Conditioning-Control-Panel/pull/6893) used `9fcb7eaee4dbb7b09c4932e7ce329c3fa708a1ad`. All line numbers below refer to the [staged Platform folder at `55a26361b9212d06f65a55fe46ba4abb66f05609`](https://github.com/CC-Labs-it/Conditioning-Control-Panel/tree/55a26361b9212d06f65a55fe46ba4abb66f05609/CCP.Avalonia/Platform).

The recursive tree contains 266 C# files, including seven in `Deeper/`. Of those, 236 match the inventory revision by path and blob ID. The scan covered all 18 changed and 12 new C# files, the new Swift source, and each file with a recorded `IsLinux` hit. No subfolder added a hit. Nine files shifted line numbers and the set of 67 matching files stayed the same.

Both revisions have 102 case-sensitive `IsLinux` occurrences. These include 98 direct calls and four other occurrences. `ScreenOcrService.cs` line 30 declares an alias and assigns the method group, and line 37 calls the alias. `SoftwareRender.cs` line 59 contains an XML comment. The repeated 30 in the table counts both occurrences. Rows cite the Linux checks first and mention relevant branches nearby. This review excludes files selected solely by their names or by Windows checks.

## Safety and access checks on hold

File | IsLinux lines | Source finding and remaining check
---|---|---
`LeashHead.cs` | 73 | The Wayland predicate is false, which tells us nothing about a Mac shortcut binding or its key release. Verify both before signing off on leash exits.
`EscapeClaim.cs` | 68 | Focused surfaces still track Escape, but X11 timestamps are unavailable and CcpInFront returns false on Mac at line 195. Check that dismissal never loses a panic press.
`PortalPanicShortcut.cs` | 74 | The desktop portal cannot bind a Mac shortcut. Hold global panic pending proof of registration, conflicts, hold and release, and delivery while another app has focus.
`X11PanicKey.cs` | 188 | The XInput2 listener declines Mac and this revision has no Mac listener in the folder. A focused key event cannot establish global delivery.
`X11Overlay.cs` | 151 | Line 151 only gates KDE blur. Availability still attempts Xlib at lines 123 and 1364. There is no Mac backend here for click-through or stacking. Hold lock covers under the emergency checks below.
`PulseMicSource.cs` | 34 | CreateMic returns null for Mac at lines 39-40, so this path seeds no speech engine. Voice stop needs separate input and panic checks.
`SherpaWakeSpotter.cs` | 24 | Only Linux selects a private Sherpa runtime. Keep Mac wake detection unverified until the Apple silicon library loads alongside OCR and the voice path passes safety checks.
`ScrolllerAwayHost.cs` | 37, 48 | Neither OS hook starts or stops on Mac. Screen lock, sleep and resume need an independent check before relying on away behavior.
`ScrolllerWebHostGate.cs` | 113 | An Apple handle gets ready(false) at lines 80-84 and no document URL here. Keep the existing restriction to the host's own pages until filtering and URL validation are proven.
`ScrolllerWebKitFilter.cs` | 86 | The content filter reports failure outside Linux, and an Apple script injector cannot substitute for a request filter. Keep external navigation subject to its existing gate.

## Input, desktop state and displays still missing a Mac path

File | IsLinux lines | Source finding and remaining check
---|---|---
`KeywordTriggerHead.cs` | 32, 51, 70, 72 | Global keyboard eligibility excludes Mac even though the foreground PID branch at line 171 supports scoped OCR. Preserve the sandbox exclusion and keep keyboard triggers separate.
`PortalCameraHotkey.cs` | 48 | The GlobalShortcuts camera binding returns before it opens a bus. A Mac camera shortcut needs separate registration and conflict checks.
`PortalChatHotkey.cs` | 47 | The chat chord never binds through this portal on Mac. Check foreground and background delivery with the chat window closed and open.
`PortalEmiHotkey.cs` | 50 | The portal subscription is disposed on Mac. A separate EMI shortcut must also release any stale binding on reconfiguration.
`X11SummonChord.cs` | 80 | The X11 grab refuses Mac. Check independent summon, recalibration and camera bindings, including collisions, before claiming shortcut coverage.
`X11Pointer.cs` | 56 | Both public polling paths reach a null sample on Mac. Missing position, button or Escape state must stay unknown.
`SuperPointer.cs` | 34, 45, 59 | Cursor position, combined clicks and left-only clicks lack a Mac source. Check scaling and both mouse buttons across displays.
`RipplePointer.cs` | 36 | The right-click listener cannot start. A replacement must pass unrelated clicks to their original target and stop with the run.
`X11OptionsDismiss.cs` | 71 | The scoped click and Escape observer returns null. Verify outside clicks and dismissal without consuming an unrelated key.
`X11GazeDriftMouseHook.cs` | 40, 54 | The availability check and raw left-press connection both decline Mac. Avoid automatic input monitoring.
`StartupPlacement.cs` | 80, 116 | The X11 post-map workaround correctly stays off. Pointer-based display choice lacks a Mac position and can fall back to the primary display.
`MonitorCentimetres.cs` | 36 | No system measurement is returned. The scale estimate at lines 15-21 needs comparison with a known display before physical gaze calibration.
`NativeViewCut.cs` | 35, 56, 103 | Neither native masking mode nor sibling raising handles an Apple view. Verify video and browser children under sheets and through cutouts.
`X11BrowserCopyThumb.cs` | 70 | The XComposite mirror returns null. A Mac fullscreen copy needs independent proof of a single playing source, audio ownership and focus.
`FirstShowCapture.cs` | 38 | The XID check fails and the worker exits at line 69. Other capture code does not establish that the show windows can be excluded.
`DynamicWallpaperFactory.cs` | 12 | The factory returns null. A separate static wallpaper implementation cannot supply a moving desktop surface.
`ActivityIdleSource.cs` | 21 | Outside Wayland the tracker asks DesktopIdle.FreshReader at line 29. Missing samples count as active here, so idle transitions lack a Mac signal.
`DesktopIdle.cs` | 22, 50 | The direct reader returns null and the asynchronous reader falls back to it. Cached callers can see zero, so distinguish an unavailable sample from real activity.
`WaylandAwarenessInputProbe.cs` | 29 | No compositor idle source is selected. This observer treats an unknown sample differently from the activity tracker, so keep wake behavior conservative.
`X11AwarenessInputProbe.cs` | 117 | No X display is opened. Zero idle seconds or an absent typing burst cannot establish that the user is active.
`Avatar3dLookBaker.cs` | 384 | The battery check falls through to false at line 387. There is no Mac power source reading for deferring expensive work.
`MprisMediaWatcher.cs` | 47 | The session bus watcher declines Mac. Without another source there is no system media activity sample here.
`OsNotifications.cs` | 53 | Neither Linux nor Windows delivers on Mac. Lines 42-43 and 73-81 choose an in-app toast for a visible window and drop when hidden. No native notification was sent.

## Audio, camera and embedded browser gaps

File | IsLinux lines | Source finding and remaining check
---|---|---
`AwarenessMicrophoneProbe.cs` | 41 | The Pulse query returns null. Lines 29-35 conservatively treat unknown microphone use as busy. Keep that behavior on unavailable readings.
`LibVlcAudio.cs` | 54, 225, 245, 263, 324, 363, 588, 1405, 1452 | Lines 203, 229 and 251-254 select MacVlcNative and AUHAL for the shared engine. Linux bundle lookup, logging, duck recovery, ducking, device watching, enumeration and early device routing remain distinct. The live player path at 1472 still needs device-change and restore tests.
`WebcamTracker.cs` | 160 | The camera attempt selects ANY at line 156 and enumeration still defaults to Linux sysfs at lines 88-105. Verify an arm64 backend, stable camera choice and denied access before use.
`JustDropAssetTransport.cs` | 33 | An Apple handle never registers a mapped scheme. Urls returns an empty list without a tracked map at lines 46-51. Keep local file paths private.
`LocalPageContextMenu.cs` | 15 | The GTK context-menu hook returns null. Mac suppression of Back and Reload for local pages remains unproven.
`WebAudioProbe.cs` | 13 | Playing state is unknown without a Windows or Linux engine. Do not equate null with silence.
`WebViewAudio.cs` | 26 | The mute operation returns false at line 30. Browser-level mute, including child frames, is unverified.
`WebFullscreenSignal.cs` | 15 | The native attachment throws for Apple handles. Check enter and exit events plus focus recovery.
`WebKeySignal.cs` | 19 | The GTK key handler cannot attach. A page script cannot establish shortcut delivery from a focused cross-origin frame.
`WebNavigationErrorSignal.cs` | 17 | The Linux error signal rejects Apple handles. Navigation failure and a terminated web process need separate tests.
`WebViewStill.cs` | 40 | The native snapshot paths skip Mac. The page canvas fallback at line 45 needs a real game frame and an unavailable-canvas test.
`WebProcessMemoryGuard.cs` | 58, 234, 283 | Linux process accounting, pidfd handling and pressure signals stay disabled. A process termination callback provides no Mac memory limit or pressure response.

## Mac source paths with runtime checks outstanding

File | IsLinux lines | Source finding and remaining check
---|---|---
`ScreenFrameSource.cs` | 26 | Line 25 selects MacScreenFrames first, with checks for eligibility, settings, foreground scope and paused state in MacScreenFrames.cs at lines 31-48. Still verify refusal, scaling, cancellation and stream disposal.
`ScreenOcrService.cs` | 30, 30, 37, 60 | The Linux alias only controls the Wayland refusal notice. The scanner also accepts Mac, checks model availability at lines 65-68 and 83, and clears frames at 108. Test materialized models and missing or denied inputs.
`X11ActiveWindow.cs` | 113 | Lines 73-92 select MacWindows for foreground identity, PID, samples and fullscreen. Verify missing titles, unavailable reads, multiple displays and system windows.
`WaylandForeground.cs` | 36 | The session probe remains Linux-specific. Win32Windows.cs lines 90-91 select MacWindows first for do-not-disturb sources. Check foreground transitions and missing app metadata.
`X11Windows.cs` | 77 | XCB remains off. The Mac running-app path at Win32Windows.cs line 91 uses MacWindows.Running. Compare hidden and windowless apps before assuming equivalent results.
`WallpaperHead.cs` | 32 | Line 38 tries MacWallpaperPlatform for static wallpaper. Creation requires a desktop and excludes automated or isolated profiles. Per-display restore after interruption remains unverified.
`SecretStore.cs` | 40, 95, 100 | The Linux keyring flag remains Linux-specific while lines 42-43 and 94-101 select a separate Keychain path. MacKeychain.cs lines 25-28 exclude CI and isolated profiles, and this review accessed no live store.
`TrailerBrowserPolicy.cs` | 16 | Line 13 selects MacWebProcessWatch for process failure. Verify delegate restoration and recovery. The Apple call does not receive the unresponsive callback.
`WebViewCarrier.cs` | 29 | The Apple all-frame path at lines 26-27 and the main-frame game entry point at lines 77-79 have different scope. Check frame boundaries, teardown and repeat navigation.
`WebViewZoom.cs` | 82, 100 | Lines 64, 80 and 96 select the Apple handle, absolute zoom and step zoom. Verify their actual scale and completion callbacks.
`RenderFailureReport.cs` | 101, 156 | Mac runtime and memory appear at lines 50-54. DRM adapters and XDG session data are skipped, leaving the adapter list empty on Mac.
`StallFacts.cs` | 75 | Line 55 selects MacPerf.MemoryLine while the Linux reader still uses procfs. Compare reports when memory readings are unavailable.
`SingleInstance.cs` | 335, 348, 413 | Lines 39-45 select Mac pipe names and process identity falls back to MainModule and UTC start ticks. Linux-only old-build termination stays off, so test two profiles and a second launch from a different path.

## Platform-specific guards and remaining performance questions

File | IsLinux lines | Source finding and remaining check
---|---|---
`SoftwareRender.cs` | 59, 74, 118, 167 | Line 59 is documentation, and Linux hardware detection and its lighter-effects tier remain off. Check line 46 against the expected effect of the user setting on Mac before changing defaults.
`UiHangWatchdog.cs` | 70 | Only Linux starts DrawingWatch, while the general UI watchdog still starts. Test a stalled renderer independently of a blocked dispatcher.
`LinuxPerf.cs` | 18 | Leave Linux metrics disabled. MacPerf.cs line 71 exposes a separate opt-in sampler whose activation and measurements are outside this review.
`LinuxThreadFacts.cs` | 31 | Linux thread registration stays off and UiThreadStacks.cs line 46 uses MacThreadFacts.Describe. Verify the UI thread was registered and that a missing sample remains distinguishable.
`MemoryTrim.cs` | 47, 140 | Keep glibc arena tuning and malloc_trim Linux-only. Shared Skia cache and managed collection logic remain available.
`RaceEngineDownload.cs` | 20 | The Linux engine fetcher rejects other platforms. Do not select a Linux binary for Mac, which still needs evidence of a compatible game runtime.
`X11ScreenSettle.cs` | 29 | The XWayland startup wait is skipped. Its temporary 640 x 480 monitor workaround does not apply to a native Mac display.
`WebKitContextPin.cs` | 59, 188 | GTK memory-pressure setup and Linux context retention remain gated. WKWebView lifecycle needs separate observation.
`WebKitGlibWait.cs` | 50 | The GLib pumping workaround targets a WebKitGTK deadlock. Leave it disabled on Mac and test navigation under the native event loop.
