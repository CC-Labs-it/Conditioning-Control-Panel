# Mac window smoke

The unattended CI probe starts the unmodified Release app with `--panel`. It seeds
`OfflineMode=true`, `GentleVisuals=true` and `MotionLevel=Off` in a fresh `CCP_USERDATA_DIR`.
It sends no input, accepts no prompts and starts no session. The existing splash
appears before the app loads its settings. Keep this probe on unattended runners.

Run from the checkout root on a fresh GitHub-hosted macOS 15+ arm64 runner with .NET 10
and the Apple SDK. Keep the Release build's matching
portable PDB with Source Link beside the app.

```sh
dotnet build CCP.Avalonia/CCP.Avalonia.csproj -c Release -r osx-arm64 --no-restore
dotnet run -c Release --project CCP.MacSmoke/CCP.MacSmoke.csproj -- "$RUNNER_TEMP/mac-evidence"
```

A failure returns nonzero and records the stage in `smoke-window.json` in a fresh evidence
directory. After preflight the runner allows 90 seconds to start the offline panel and
capture its sandbox window. If macOS denies capture, the runner requests no permission
and fails the screenshot step. The report retains the build SHA, PID, readiness marker,
elapsed time and capture exit code without including app logs. A successful run adds
`main-window.png`. Match its hash, owner PID, window ID and build SHA to the report
before reviewing the pixels. Automated content checks only reject empty or invalid frames.

For portable checks, run the command in [WindowChecksTest.c](WindowChecksTest.c)
from this directory. The executable stays under `bin/`.
