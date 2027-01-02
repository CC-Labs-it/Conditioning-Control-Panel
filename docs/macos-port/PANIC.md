# S3 panic shortcut feasibility

**Safety stop before Gate A.** Keep the product unchanged until a global press works without permission and releases reliably. Apple uses [Ctrl+Cmd+Esc to stop screen recording](https://support.apple.com/en-us/102618), so a collision is possible but unconfirmed.

| Apple silicon | Register, release and rebind | Fresh process | Background press | Secure Input |
| --- | --- | --- | --- | --- |
| macOS 15.8.3 | Status 0 | Status 0 | Synthetic match | Off |
| macOS 26 | Pending | Pending | Pending | Unknown |
| macOS 27 | Pending | Pending | Pending | Unknown |

[Combined run 53193116722](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53193116722) at `d6d560becc373d77c7a0b7aeb8b1d0d0d6364bdf` recorded PID 6776 with AX, listen and post all 1 before and after registration. Both releases returned 0. That run stopped before relaunch.

The [approved single trial](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53198712256/artifacts/18425682994) tested `a09c713` in combined build `fa78f44c76550b1b1981e49a1c729bfaeec75ed6` on macOS 15.8.3 Apple silicon. Registration and relaunch returned status 0 in PIDs 7565 and 7569 respectively. Foreground sender PID 7573 had posting permission and posted Ctrl+Cmd+Esc at `448.443814083`. Background receiver PID 7571 matched Carbon ID `CCPp.1` at `448.449118125`. Receiver AX, listen, post and Secure Input flags were all zero before and after the trial. This confirms synthetic delivery in the isolated probe only.

## Permission boundaries

* Carbon `RegisterEventHotKey` is the candidate for a single chord without Accessibility or Input Monitoring. Both modifiers meet [Sequoia's initial restriction](https://developer.apple.com/forums/thread/763878), but each build needs independent proof.
* A listen-only keyboard `CGEventTap` needs [Input Monitoring](https://developer.apple.com/videos/play/wwdc2019/701/?time=936) in the background. Posting uses separate authority grouped under Accessibility on 15 and 26. [Apple describes a split in 27.3 beta](https://developer.apple.com/forums/thread/857997) involving System & App Protection Override. Permission changes may require relaunch and are outside this test.
* [`CGEventSourceKeyState`](https://developer.apple.com/documentation/coregraphics/cgeventsource/keystate(_:key:)) gives a snapshot with no documented guarantee of permissionless background visibility on these versions. Polling can miss brief presses and [Secure Input](https://developer.apple.com/library/archive/technotes/tn2150/_index.html) can suppress interception. Skip secure sessions and avoid taps and polling.

## Evidence and human check

Run `bash tools/macos/panic/probe.sh "$RUNNER_TEMP/mac-evidence"` on an isolated Mac with .NET 10 and the Apple SDK. Each run signs a fresh native app ad hoc. The .NET driver uses LaunchServices twice with the same bundle ID and checks for distinct PIDs. Read `panic/run.*` for the SHA, identity, access flags and OSStatus values. A grant, active Secure Input or refusal stops the test without changing permissions. Safety stops exit 10 so CI fails when the shortcut cannot be verified. Harness errors also exit nonzero.

Ordinary CI stops after the queue fixture, registration, release, rebind and relaunch. Synthetic delivery is off by default. A third launch requires explicit `CCP_PANIC_SYNTHETIC_OPT_IN=send-ctrl-cmd-esc-once` and a GitHub-hosted macOS workflow dispatch on `CC-Labs-it/Conditioning-Control-Panel` at `refs/heads/mac/ci-gate-a`. The workflow leaves the opt-in unset. This launch omits the fixture. Use a fresh runner without recording. The sender checks existing posting access, Secure Input, known capture indicators and ownership of the focused blank window. It cannot detect every recorder.

Only `synthetic=observed_inactive` counts as synthetic delivery. It requires the registered ID after one fixed chord, a background receiver with zero access flags and successful release. Neither registration nor posting proves delivery. Physical input and product sessions remain untested.

The separate `--human` run omits the fixture. In a clean session without recording or grants, focus a blank window in another app and press the chord once during the eight-second armed interval. Confirm focus independently. Require a matching ID, `foreground_before=0`, `foreground_after=0`, unchanged zero access flags and successful release. These samples cannot establish continuous focus or physical input provenance. Never use a password field or grant access.
