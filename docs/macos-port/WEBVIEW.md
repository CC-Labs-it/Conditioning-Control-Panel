# S5 Home WebView before Gate A

not seen yet. On macOS 15.8.3 arm64, run 53197360530 at `c91697d` (PID 9077) reported
bridge delivery and playback with resume. The bitmap cache PNG was blank. Storage
survived restart but did not follow the Home folder, and the readiness check missed WebKit.

Run `bash tools/macos/webview/probe.sh "$RUNNER_TEMP/mac-evidence"` with .NET 10, Python 3
and Xcode tools. Avalonia 12.2.1 and WebView 12.1.1 run Home scripts on loopback with a static H.264 clip.

Check `webview/result.json` and inspect the matching SHA and PID PNG. Capture requires
existing permission and matching window ownership before and after the command.
The pixel check tests contrast only. Verify readiness and isolation in the shell before integration.
