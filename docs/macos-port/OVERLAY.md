# S2 overlay windows and Spaces

**not seen yet.** Mac build, window measurements and visual review are pending.
The Linux x86_64 Cloud check exercised the unsupported-host exit, timeout and
error handling. It had no .NET SDK. The product remains unchanged.

Run `bash tools/macos/overlay/probe.sh "$RUNNER_TEMP/mac-evidence"` from the
repo root on an isolated Apple silicon macOS 15+ runner with .NET 10 and
Xcode tools. The managed and native builds have 120 s and 30 s limits.
Each Dock policy gets a fresh process and 25 s. A nonzero exit indicates a
harness failure. A completed run can report unsupported behavior.

## Evidence to review in `overlay/`

- Match `status.txt` (OS, architecture and build SHA) to each policy log and
  NSView PNG by SHA and PID. AppKit caches only the probe's content view.
  A blank layer cache is inconclusive. A cache cannot establish desktop order.
- Compare the passive 112 x 72 Avalonia windows on up to four displays with
  the owned sample on the first. Check NSWindow level at show, after settling,
  after Topmost off/on and after reapplying floating level. Check the mask
  for CanJoinAllSpaces, Stationary, IgnoresCycle and FullScreenAuxiliary.
  Check parent, placement, opacity, active Space, key status and policy.
- Fixed points should return mouse-ignore values 1,0,1 while hidden. Both
  visible hit tests should miss with native input ignored. The static tile
  uses the linked GentleVisuals fade. The four-second hidden timer sample
  includes the inactive count. Any link between delays and App Nap is unconfirmed.

## Recommendation before Gate A

Keep regular policy (0) as the baseline for Dock and app switching. Accessory
(1) trades that visibility for an overlay-only presence. Prefer an unowned
borderless window for further tests. Native full screen can create its own Space.
Do not infer cross-Space visibility from flags. On a physical Mac, verify actual
click delivery, switching Spaces, stacking over separate borderless and native
full-screen apps, mixed scales and displays left of and above the primary.
Longer inactive timing and inspection of a probe-only Mac screenshot tied to
SHA and PID remain pending. The probe never switches Spaces or enters full screen.
