# Linux checks in the remaining Avalonia files

## Checks on hold

- **Global panic and leash release.** At the comparison revision, `App.axaml.cs` line 2244 starts the panic listener without checking its return value. The shell selects X11 outside Windows. Its Wayland startup wait does not apply on Mac, so a call to start an effect provides no evidence that a global exit is listening. Keep sign-off on hold pending independent verification of registration failure, background delivery, key conflicts and hold/release behavior. Preserve all existing exits and panic precedence.
- **Lock covers.** Registration with the watchdog at `Views/Windows/LockCardWindow.axaml.cs` line 1342 does not establish emergency removal on Mac. Keep sign-off on hold pending proof of escape when no listener is available, mixed-scale coverage and independent removal during a dispatcher stall.
- **Test coverage.** The current overlay diagnostic can enter Xlib on Mac, and the headless smoke test skips its OCR branch. Neither is evidence for native overlays or Mac OCR. No app, device or permission checks were run for this source review.

## Scope

The [inventory in PR #6893](https://github.com/CC-Labs-it/Conditioning-Control-Panel/pull/6893) used `9fcb7eaee4dbb7b09c4932e7ce329c3fa708a1ad`. The [comparison tree](https://github.com/CC-Labs-it/Conditioning-Control-Panel/tree/55a26361b9212d06f65a55fe46ba4abb66f05609/CCP.Avalonia) is `55a26361b9212d06f65a55fe46ba4abb66f05609`. Paths are relative to `CCP.Avalonia/`, and notes refer to comparison lines.

This review covers all remaining C# files after excluding `Platform/`, `Views/Controls/`, `Views/Games/` and `Views/Tabs/` recursively. Of 922 files, 915 match the original blob at the same path, six changed and one was added. Only `Program.cs` changed among the 21 files with 35 direct calls. The new `Views/Overlays/DesktopFrames/MacDesktopFrameSource.cs` has no Linux check.

The three Avalonia tables cover 67 Platform files, 15 files in the [views review](https://github.com/CC-Labs-it/Conditioning-Control-Panel/blob/7ab06bc4988f2ec1cec5af8c8fabb5a9d599a893/docs/macos-port/SWEEP-VIEWS.md) and 21 here, for 103 distinct files and 162 occurrences of `IsLinux`. The inventory counts 102 files containing `OperatingSystem.IsLinux` because `Views/Tabs/AwarenessTabView.axaml.cs` only reads an alias. Core is counted separately.

## Keyboard routing and lock covers

| File | Base lines | Comparison lines | Mac decision |
|---|---|---|---|
| `Views/Windows/MainShellWindow.PanicKey.cs` | 528 | 528 | Lines 47-62 select the Windows hook or X11 listener. With no pending queue or test override, Mac can start directly at lines 523-531. Keep the Wayland condition specific to the portal and verify a separate Mac route. |
| `Views/Windows/MainShellWindow.PauseKey.cs` | 34 | 34 | The optional video pause binding is Wayland-only. Preserve panic priority, leash handling, Lockdown and key-capture exclusions at lines 109-124. |
| `Views/Windows/LockCardWindow.axaml.cs` | 1391 | 1391 | Mac gets initial placement but neither X11 physical tracking nor Windows resettling at lines 1383-1400. Preserve the live-listener checks at lines 724-735. |
| `Views/Windows/MainShellWindow.QuickRecal.cs` | 32, 33, 61 | 32, 33, 61 | The platform check returns before registering recalibration or the camera shortcut at lines 52-55. The later camera hint is conditional on actual registration. |
| `Views/Windows/MainShellWindow.CameraHotkey.cs` | 24 | 24 | The Wayland predicate is false. If called independently, registration at lines 38-40 falls back to X11. Check conflicts and reconfiguration without starting the camera. |
| `Views/Windows/MainShellWindow.ChatHotkey.cs` | 33 | 33 | Registration returns null before selecting X11 or the portal. Opening a chat window does not demonstrate a global shortcut. |
| `Views/Windows/EmiDesk/EmiDeskService.cs` | 310 | 310 | Portal selection is false and the remaining non-Windows path uses the X11 chord at lines 333 and 394. Verify EMI summon registration and release separately. |

## Startup, assets and diagnostics

| File | Base lines | Comparison lines | Mac decision |
|---|---|---|---|
| `Program.cs` | 71, 249, 584, 693, 748, 750, 1026, 1035 | 71, 249, 589, 698, 753, 755, 1031, 1040 | Keep graphics device discovery, GTK setup, the GTK race key callback and both X11 overrides on Linux. Both builders use the shared GPU budget on Mac. SIGTERM is shared at lines 586-587, while terminal interrupt, quit and hangup handlers are Linux-only. Check memory use and shutdown separately. |
| `App.axaml.cs` | 1212, 1499, 2449 | 1212, 1499, 2449 | The Linux race fetch is not selected. Mac launch migration uses the profile assets default even when a valid custom path is selected later at lines 2430-2446. Check a custom library across migration and restart. |
| `App.Awareness.cs` | 31 | 31 | The factory at lines 76-80 returns no media watcher on Mac. Input also falls through to the X11 probe at lines 84-87. Missing samples cannot establish activity or silence. |
| `HeadlessSmoke.cs` | 113 | 113 | If execution reaches this branch, Mac takes the face detector path at lines 126-132. Add independent synthetic OCR coverage for recognition and model availability before relying on the result. |
| `OverlayCheck.cs` | 139 | 139 | The wave timer check explicitly requires 64-bit X11. The ordinary overlay check calls XOpenDisplay after the Windows return at lines 58-60. Keep these diagnostics off a native Mac. |

## Window placement, overlays and motion

| File | Base lines | Comparison lines | Mac decision |
|---|---|---|---|
| `Views/Windows/MainShellWindow.BrowserFullscreen.cs` | 48, 55 | 48, 55 | The thumbnail factory returns null and the fullscreen window is non-resizable. Check fullscreen transitions separately from the missing second-display mirror. |
| `Views/Windows/MainShellWindow.WorkAreaFit.cs` | 94, 100 | 94, 100 | Initial sizing skips Linux adjustments and provides no pointer location. Movement can trigger a refit at lines 198 and 226. Check screen choice, scaling and the usable area around the Dock. |
| `Views/Windows/MainShellWindow.axaml.cs` | 131 | 131 | Mac skips WatchIdlePressure while the shared background easing handler still attaches at line 133. Measure idle and foreground frame rates before changing pacing. |
| `Views/AvatarTube/AvatarTubeWindow.LegacyGif.cs` | 41, 108 | 41, 108 | The motion-gate subscription and removal stay Linux-only, while visibility and window-state listeners remain shared. Check attached, minimized and detached animation states. |
| `Views/AvatarTube/AvatarTubeWindow.Windowing.cs` | 387 | 387 | Mac takes BeginMoveDrag at line 398. Verify that only painted areas start a drag and that the grip stays aligned across mixed-scale screens. |
| `Views/Chaos/ChaosHudWindow.axaml.cs` | 461 | 461 | The Wayland stale-pointer test is off and the desktop read still selects X11 at line 470. Check hover, dwell and delayed collapse when no desktop position is available. |
| `Views/Overlays/FloatingVideoFrame.cs` | 286 | 286 | Mac skips the Linux compositor drag and uses pointer capture plus explicit positioning at lines 91-93 and 287-291. Check drag completion across screens. |
| `Views/Overlays/FlashOverlay.Remix.cs` | 139 | 139 | The free-memory reader returns zero at line 151, so the director receives the conservative fallback. Verify remix eligibility under memory pressure before changing the limit. |
| `Views/Overlays/WinterLayer.cs` | 188 | 188 | The adaptive snowfall rate and density step stays on Linux. Measure idle load while preserving the shared motion, gentle visuals and panic checks. |
