# S2 overlay windows and Spaces

**not seen yet.** The coordinator reviewed combined run [53193116722](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53193116722)
on macOS 15.8.3 arm64 at `d6d560becc373d77c7a0b7aeb8b1d0d0d6364bdf`.
The owned window lost collection flags on show and during Topmost changes.
Reapplying the mask restored them. The regular display 0 view cache (PID 5908)
was blank. Its cause is unconfirmed. A verified window screenshot is pending.

Run `bash tools/macos/overlay/probe.sh "$RUNNER_TEMP/mac-evidence"` from the
repo root on an isolated Apple silicon macOS 15+ runner with .NET 10 and
Xcode tools. The managed and native builds have 120 s and 30 s limits.
Each Dock policy gets a fresh process and 25 s. Capture failures, lost passivity and incorrect hidden input toggles return 3
after both trials. Other harness errors also return nonzero.

## Evidence to review in `overlay/`

- Match `status.txt` (OS, architecture and build SHA) to each policy log and
  PNG by SHA, PID and window ID. After permission preflight, `screencapture`
  has two seconds to capture that single window. The probe verifies ownership
  before and after capture and exports only images with a translucent 56 x 32
  SlateGray center and a transparent surround. Denied access, blank pixels
  and inconclusive images fail without a permission request or desktop fallback.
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
