# S8 | Owner review of the Avalonia bundle

**Mac launch unproven.** Signing, re-sign behavior and the foreground window check
need a clean macOS 15+ Apple silicon CI runner. After the same checkout's .NET 10
`dotnet build CCP.Avalonia/CCP.Avalonia.csproj -c Release -r osx-arm64`, run this command from the root.

```bash
bash packaging/macos/probe-bundle.sh "$RUNNER_TEMP/mac-evidence"
```

The foreground app uses the Release apphost, managed runtime dependencies, arm64
libraries, language files and notices. Loose media stays out. The script signs staged
native libraries before the bundle. This temporary ID needs no certificate or
entitlements for an ordinary desktop launch without hardened runtime or device access.

**Use only the script.** Opening the app directly omits the network denial and isolated
home. The script runs the extracted apphost once with `--panel` and a fresh
`CCP_USERDATA_DIR` containing only `OfflineMode` and `GentleVisuals` set true.
It sends no input, accepts no consent and starts no session.

The ZIP contains the only exported app copy. The repository's MIT `LICENSE` appears
verbatim at the ZIP root and in `Contents/MacOS` beside `ThirdPartyNotices`.

**Evidence.** Inspect `mac-evidence/bundle/bundle.zip` and `evidence.json` for the
commit, assembly SHA-256, seals and launch result. A signed archive can accompany a
failed launch. Require the active bundle and an on-screen window matching the
400 x 215 point splash owned by the launched PID within 30 seconds, then exit 0
within 10 seconds of SIGTERM. This checks window metadata only. Appearance, full
initialization and onboarding remain unverified.

| Feature | Potential permission |
| --- | --- |
| Webcam and voice input | Camera and Microphone respectively |
| Screen OCR or system audio capture | Screen & System Audio Recording |
| Global input observation or UI control | Input Monitoring or Accessibility, depending on API |
| Alerts and device discovery | Notifications, Local Network for LAN or Bluetooth for BLE |

**Recommendation.** Keep ad hoc signing diagnostic only. Compare CDHashes and
`matches_initial_requirement` after an unchanged re-sign and a build number change.
Rejection indicates loss of signing continuity. The probe never requests or reads
privacy grants, so their persistence across builds remains unknown.
