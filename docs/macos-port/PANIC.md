# S3 panic shortcut feasibility

**Safety stop before Gate A.** Keep the product unchanged until a global press works without permission and releases reliably. Apple uses [Ctrl+Cmd+Esc to stop screen recording](https://support.apple.com/en-us/102618), so a collision is possible but unconfirmed.

| Apple silicon | Register, release and rebind | Fresh process | Background press | Secure Input |
| --- | --- | --- | --- | --- |
| macOS 15 | Pending | Pending | Pending | Unknown |
| macOS 26 | Pending | Pending | Pending | Unknown |
| macOS 27 | Pending | Pending | Pending | Unknown |

## Permission boundaries

* Carbon `RegisterEventHotKey` is the candidate for a single chord without Accessibility or Input Monitoring. Both modifiers meet [Sequoia's initial restriction](https://developer.apple.com/forums/thread/763878), but each build needs independent proof.
* A listen-only keyboard `CGEventTap` needs [Input Monitoring](https://developer.apple.com/videos/play/wwdc2019/701/?time=936) in the background. Posting uses separate authority grouped under Accessibility on 15 and 26. [Apple describes a split in 27.3 beta](https://developer.apple.com/forums/thread/857997) involving System & App Protection Override. Permission changes may require relaunch and are outside this test.
* [`CGEventSourceKeyState`](https://developer.apple.com/documentation/coregraphics/cgeventsource/keystate(_:key:)) gives a snapshot with no documented guarantee of permissionless background visibility on these versions. Polling can miss brief presses and [Secure Input](https://developer.apple.com/library/archive/technotes/tn2150/_index.html) can suppress interception. Skip secure sessions and avoid taps, polling and injection.

## Evidence and human check

Run `bash tools/macos/panic/probe.sh "$RUNNER_TEMP/mac-evidence"` on an isolated Mac with .NET 10 and the Apple SDK. Read `panic/run.*` for the build, SHA, PIDs, access checks and OSStatus values. CI tests the process queue with a local fixture before registering, releasing, rebinding and launching a fresh process. A refusal or existing grant records a safety stop with exit zero, while build, fixture and teardown failures exit nonzero.

For delivery, append `--human` in a clean session without recording or grants. When armed, focus a blank window in another app and press the chord once within eight seconds. Confirm focus independently and repeat after relaunch, requiring `observed_inactive`, unchanged zero access checks and successful release. Never use a password field or grant access.
