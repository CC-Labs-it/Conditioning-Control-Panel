# S3 panic shortcut feasibility

**Safety stop before Gate A.** Keep the product unchanged until a global press works without permission and releases reliably. Apple uses [Ctrl+Cmd+Esc to stop screen recording](https://support.apple.com/en-us/102618), so a collision is possible but unconfirmed.

| Apple silicon | Register, release and rebind | Fresh process | Background press | Secure Input |
| --- | --- | --- | --- | --- |
| macOS 15.8.3 | Status 0 with grants | Pending | Untested | Off |
| macOS 26 | Pending | Pending | Pending | Unknown |
| macOS 27 | Pending | Pending | Pending | Unknown |

[Combined run 53193116722](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53193116722) at `d6d560becc373d77c7a0b7aeb8b1d0d0d6364bdf` recorded PID 6776 with AX, listen and post all 1 before and after registration. Both releases returned 0. The CLI stopped before relaunch, so clean registration remains unproven.

## Permission boundaries

* Carbon `RegisterEventHotKey` is the candidate for a single chord without Accessibility or Input Monitoring. Both modifiers meet [Sequoia's initial restriction](https://developer.apple.com/forums/thread/763878), but each build needs independent proof.
* A listen-only keyboard `CGEventTap` needs [Input Monitoring](https://developer.apple.com/videos/play/wwdc2019/701/?time=936) in the background. Posting uses separate authority grouped under Accessibility on 15 and 26. [Apple describes a split in 27.3 beta](https://developer.apple.com/forums/thread/857997) involving System & App Protection Override. Permission changes may require relaunch and are outside this test.
* [`CGEventSourceKeyState`](https://developer.apple.com/documentation/coregraphics/cgeventsource/keystate(_:key:)) gives a snapshot with no documented guarantee of permissionless background visibility on these versions. Polling can miss brief presses and [Secure Input](https://developer.apple.com/library/archive/technotes/tn2150/_index.html) can suppress interception. Skip secure sessions and avoid taps, polling and injection.

## Evidence and human check

Run `bash tools/macos/panic/probe.sh "$RUNNER_TEMP/mac-evidence"` on an isolated Mac with .NET 10 and the Apple SDK. Each run signs a fresh native app ad hoc. The .NET driver uses LaunchServices twice with the same bundle ID and checks for distinct PIDs. Read `panic/run.*` for the SHA, identity, access flags and OSStatus values. A grant, active Secure Input or refusal stops the test without changing permissions. Harness errors exit nonzero.

CI exercises only a local queue fixture and registration, release, rebind and relaunch. The separate `--human` run omits the fixture. In a clean session without recording or grants, focus a blank window in another app and press the chord once during the eight-second armed interval. Confirm focus independently. Require a matching ID, `foreground_before=0`, `foreground_after=0`, unchanged zero access flags and successful release. These samples cannot establish continuous focus or physical input provenance. Never use a password field or grant access.
