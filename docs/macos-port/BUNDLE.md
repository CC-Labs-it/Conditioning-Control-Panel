# S8 | Owner review of the Avalonia bundle

Mac bundle launch remains unproven. On clean macOS 15+ Apple silicon CI with .NET 10, run from the checkout root.

```bash
dotnet build CCP.Avalonia/CCP.Avalonia.csproj -c Release -r osx-arm64
bash packaging/macos/probe-bundle.sh "$RUNNER_TEMP/mac-evidence"
```

Only the script isolates HOME and denies network access. It launches the extracted Release apphost once with `--panel` and fresh `CCP_USERDATA_DIR` settings for OfflineMode and GentleVisuals, without input, consent or sessions.
The ZIP contains the sole exported app. The exact MIT LICENSE appears at its root and beside ThirdPartyNotices in Contents/Resources. Runtime dependencies and localization remain beside the apphost.

Inspect `mac-evidence/bundle/evidence.json` for commit, assembly hash, signing and launch separately. Require a foreground 400 x 215 point splash owned by the child PID within 30 seconds and exit 0 within 10 seconds of SIGTERM. Window metadata cannot prove appearance or full startup.

| Feature | Potential permission |
| --- | --- |
| Webcam and voice input | Camera and Microphone respectively |
| Screen OCR or system audio capture | Screen & System Audio Recording |
| Global input observation or UI control | Input Monitoring or Accessibility, depending on API |
| Alerts and device discovery | Notifications, Local Network for LAN or Bluetooth for BLE |

Keep ad hoc signing diagnostic only. This temporary ID needs no certificate or entitlements for ordinary launch without hardened runtime or device access. Compare CDHashes and `matches_initial_requirement` after unchanged and version-only re-signs. Privacy grant persistence remains unknown because the probe never requests or reads grants.
