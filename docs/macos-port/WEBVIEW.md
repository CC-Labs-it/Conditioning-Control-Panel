# S5 Home WebView before Gate A

not seen yet. Mac build, navigation, script bridge, playback and restart evidence are pending.
The Linux Cloud checkout at `9fcb7ea` passed source selection, loopback isolation and
simulated failure checks. It lacked the .NET SDK.

On Apple silicon macOS 15+ with .NET 10, Python 3 and Xcode tools, run
`bash tools/macos/webview/probe.sh "$RUNNER_TEMP/mac-evidence"` from the root.
The standalone window uses Avalonia 12.2.1 and WebView 12.1.1. It compiles Home's
adapter check, message gate and media reporter from source. One loopback page plays
a generated constant-colour H.264 clip at the GentleVisuals default speed without an audio track.

Read `webview/result.json` for OS, architecture, build SHA and process IDs. Check
`topFrameAck`, reporter events and actual clock advance, pause and resume separately.
Inspect the matching SHA and PID window PNG before judging rendering, since AppKit
can omit native layers. An unanswered call or missing adapter is a finding.
Harness failures exit nonzero and missing measurements remain unknown.

Home sets its dedicated folder through Windows options. The probe checks a localStorage
marker after restart and again with only that folder replaced, holding origin, temporary
home and bundle identity fixed. Check `followedFolder` before relying on profile isolation.

Keep Home integration pending. The current `WebViewZoom.IsReady` switch has no Apple
case. Compare `readyAt15s` with `scriptAt15s` at Home's startup deadline before deciding
whether its watchdog needs a Mac readiness check. The full shell remains untested.
