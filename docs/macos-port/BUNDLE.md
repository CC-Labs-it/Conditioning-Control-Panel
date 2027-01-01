# S8 | Owner review of the diagnostic bundle

**Pending on Apple silicon.** Signing, startup and persistence have no Mac result yet.
On a clean macOS 15+ runner with the native .NET 10 SDK, Python 3, Apple command line
tools and `sandbox-exec`, run this once from the checkout root.

```bash
bash packaging/macos/probe-bundle.sh "$RUNNER_TEMP/mac-evidence"
```

The framework-dependent background app links this checkout's `SandboxNet.cs`. Build and
launch deny network access. The temporary identifier and ad hoc signature need no
certificate or entitlements because the probe uses neither hardened runtime nor protected
devices. It starts no desktop head, account services or effects.

**Evidence.** Review `mac-evidence/bundle/bundle.zip` for `evidence.json` and, on success,
`BundleProbe.app`. Check the commit, OS and SDK. Each run must pass strict signature
verification, report its own PID and Core Foundation bundle ID within 15 seconds and
acknowledge quit with exit 0 within 5 seconds. The final launch uses the extracted zip.
Direct execution leaves Finder launch and product startup untested.

| Potential feature | Access to assess separately |
| --- | --- |
| Webcam tracking, voice input | Camera and Microphone respectively. Apple speech recognition adds Speech Recognition. |
| Screen OCR or system audio capture | Screen & System Audio Recording, scoped to the capture API |
| Global key observation or controlling other apps | Input Monitoring or Accessibility as applicable. Assess registered shortcuts separately. |
| Notifications, device discovery | Notification authorization, Local Network for LAN discovery or Bluetooth for direct BLE |

**Recommendation.** Keep ad hoc signing limited to diagnostics. Compare each CDHash and
`matches_initial_requirement` after re-signing unchanged code and after changing only
the bundle build number. A mismatch means the original signing requirement rejected
the new build. The repeat launches test whether the synthetic `OfflineMode` and
`GentleVisuals` flags survive in a temporary `CCP_USERDATA_DIR`. Since the probe never
requests or reads macOS privacy grants, their persistence remains unknown. Treat any
rebuild as potentially requiring fresh authorization.
