# Linux checks in the Mac views and Core

This source review compares `9fcb7eaee4dbb7b09c4932e7ce329c3fa708a1ad` with `55a26361b9212d06f65a55fe46ba4abb66f05609` for macOS 15 on Apple silicon. The file list and original line numbers come from [PR #6893](https://github.com/CC-Labs-it/Conditioning-Control-Panel/pull/6893). Native behavior still needs a Mac run.

## Gaps to check first

1. **Hidden pages.** `CounterSheetView.cs` calls `WebHost.SetPageShownToBrowser`. On Mac this caches the requested state but sends nothing to WKWebView. Check the real page's visibility and animation callbacks before hiding, while hidden and after showing it again. Keep the existing rules for when a page may be shown.
2. **Web audio and fullscreen.** When a local page has a selected output label, `WebHost.Sink.cs` calls `WebViewCarrier.InstallAsync` without the all-frame flag. That overload returns false on Mac, so the routing script never installs. Test whether the selected output is supported before wiring it up. The same file provides neither a Mac fullscreen retry nor a fallback. Check native entry and exit without simulating a gesture or changing permissions.
3. **Request filtering.** At the comparison revision, `ScrolllerWebHostGate.OnAdapter` reports false for an Apple handle. Home requests ad blocking in `SettingsTabView.axaml` but permits navigation after a failed filter, so the requested filter is missing. Other guarded hosts still refuse external navigation. Verify an Apple filter with a local fixture before claiming parity. Keep the existing restrictions. A successful local game or Home playback probe cannot demonstrate filtering.

## Views

Paths are relative to `CCP.Avalonia/Views/`. The 15 files contain 23 direct calls, one method group and one alias read. Only `WebHost.axaml.cs` and `GameWindow.cs` changed among these files. The added `Games/MacGameWebView.cs` has no Linux check. All 25 references remain.

| File | Base lines | Comparison lines | Mac decision |
|---|---|---|---|
| `Controls/WebHost.PageVisibility.cs` | 33 | 33 | Keep GTK widget calls on Linux. Verify WKWebView visibility separately as described above. |
| `Controls/WebHost.Sink.cs` | 99 | 99 | The fullscreen fallback accepts GTK or WPE handles only. Check native fullscreen and the separate audio route above. |
| `Controls/WebHost.axaml.cs` | 1100, 1119, 1325, 1334 | 1110, 1129, 1335, 1344 | Local Mac games now get the motion script at document start. Keep the separate Windows script gate for legacy imports. The adapter choice and GStreamer audio probe correctly skip Linux setup on Mac. |
| `Controls/AppSettings/DevicesSettingsSection.axaml.cs` | 48 | 48 | Keep the Wayland hint conditional on a Linux Wayland session. |
| `Games/DressingRoomHost.cs` | 458, 467 | 458, 467 | Mac warms the hidden room and keeps it for ten minutes. Measure idle CPU and memory before adopting the Linux cold start and one-minute release. |
| `Games/GameActivity.cs` | 24, 37 | 24, 37 | Keep the initial and subsequent Linux ambient effect updates scoped to Linux. Shared window handlers already sit outside both guards. |
| `Games/GameWindow.cs` | 450 | 450 | Early initialization feeds the Linux ambient effect updates. The new Mac setup at line 603 prepares the local page before navigation. |
| `Games/GameWindow.FirstRace.cs` | 17 | 17 | Keep the Linux download card off on Mac. The method group routes Mac races to the in-process game view. |
| `Games/GameWindow.GameShell.cs` | 32, 46 | 32, 46 | Keep the external Linux shell and its WebKitGTK fallback log together. Mac uses the in-process view. |
| `Games/GameWindow.Glassroad.cs` | 55, 173 | 55, 173 | Keep Linux DRM refresh detection and shared-memory compositor detection separate. Mac accepts the explicit refresh override and otherwise reports no measured rate. |
| `Games/GlassroadHostRules.cs` | 32 | 32 | Mac follows the existing non-Linux picture rule. Keep consent and offline checks intact. The Linux gate flag provides no evidence of filtering on Mac. |
| `Games/GameWindow.Tc.Media.cs` | 51 | 51 | Leave the GStreamer Ogg probe Linux-only. Its null result on Mac says nothing about actual codec support. Verify playback in WKWebView. |
| `Games/GameWindow.Tc.cs` | 63 | 63 | Keep the shared-memory compositor workaround on WebKitGTK. Mac correctly reports no Linux compositor override. |
| `Games/LinuxRaceHost.cs` | 51, 133, 175, 194 | 51, 133, 175, 194 | Keep all four guards. The engine check, Electron launch, helper command and helper launch assume Linux binaries and process handling. |
| `Tabs/AwarenessTabView.axaml.cs` | 139 | 139 | Keep the portal refusal notice on the Linux platform alias. It describes the Wayland portal and cannot report a Mac screen grant. |

## Core

Both files were byte-identical across the two revisions. None of the 13 changed or added files under `CCP.Core/` contains `IsLinux`.

| File under `CCP.Core/` | Line in both revisions | Mac decision |
|---|---|---|
| `Services/LinuxDependencies.cs` | 146 | Keep the early return before reading `/etc/os-release` or probing distro libraries. |
| `Services/Race/RaceEngineFetcher.cs` | 143 | Keep the Linux-only `statx` check for licence files. `RaceEngineManifest.For(Arm64)` selects `linux-arm64`, so Mac must stay out of this download path. |
