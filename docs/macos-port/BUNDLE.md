# S8 | Owner review of the Avalonia bundle

The [hosted Mac check](https://github.com/CC-Labs-it/Conditioning-Control-Panel/actions/runs/53234911587/job/164856475142) at 6d6dc195 passed 13 tests, verified 308 nested signatures and the extracted ZIP, and detected the foreground splash of PID 8660 before SIGTERM. This does not verify a usable session. Native app libraries are signed once under MacOS and linked from Resources. The private VLC tree stays together under Resources. On clean macOS 15+ Apple silicon CI with .NET 10, run from the checkout root.
```bash
dotnet build CCP.Avalonia/CCP.Avalonia.csproj -c Release -r osx-arm64
bash packaging/macos/probe-bundle.sh "$RUNNER_TEMP/mac-evidence"
```

Only the script isolates HOME and denies network access. It launches the extracted Release apphost once with `--panel` and fresh `CCP_USERDATA_DIR` settings for OfflineMode and GentleVisuals, without input, consent or sessions. The ZIP contains the sole exported app. The exact MIT LICENSE appears at its root and beside ThirdPartyNotices in Contents/Resources. The staged app keeps the executable and individually signed native libraries in Contents/MacOS. Managed assemblies, JSON and localization live in Contents/Resources, with manifest-derived relative links beside the apphost verified again after extraction. See [Apple TN2206 on nested code](https://developer.apple.com/library/archive/technotes/tn2206/_index.html).

Inspect `mac-evidence/bundle/evidence.json` for commit, assembly hash, signing and launch separately. Require a foreground 400 x 215 point splash owned by the child PID within 30 seconds and exit 0 within 10 seconds of SIGTERM. Window metadata cannot prove appearance or full startup.

Potential permissions include Camera for webcam, Microphone for voice, Screen & System Audio Recording for OCR or audio capture, Input Monitoring or Accessibility for global observation or control, Notifications for alerts, and Local Network or Bluetooth for discovery.

Keep ad hoc signing diagnostic only. This temporary ID needs no certificate or entitlements for ordinary launch without hardened runtime or device access. Compare CDHashes and `matches_initial_requirement` after unchanged and version-only re-signs. Privacy grant persistence remains unknown because the probe never requests or reads grants.

## Minimum Mac version

The restored framework-dependent bundle and the signed self-contained app each require a 15.0 minimum in the property list. The mounted native files also have to match the inspected copy byte for byte. The offline check uses the Apple tools on each physical apphost, optional crash helper and native library, including the private VLC plugins. It checks the arm64 deployment target, independent of the SDK or Intel slice. Unidentified, ambiguous, non-macOS or newer targets fail the check. Reports contain only the count and highest required system version.

This checks the libraries' declared requirements. Launch on macOS 15.0 and exercise optional features before claiming compatibility with that system.
