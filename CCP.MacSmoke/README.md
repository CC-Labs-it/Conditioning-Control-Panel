# Mac window smoke

**Visible launch is on hold at 9fcb7ea.** The desktop entry point enables the
[splash](../CCP.Avalonia/Program.cs#L593), whose [shimmer](../CCP.Avalonia/Views/Windows/SplashScreen.axaml.cs#L69)
starts before [settings load](../CCP.Avalonia/App.axaml.cs#L1481). The runner rejects builds
containing that method before starting the app. A verified gentle desktop path is needed
before this check can be revised.

Run from the checkout root on a fresh GitHub-hosted macOS 15+ arm64 runner with .NET 10,
the Apple SDK and existing screen capture access. Keep the Release build's matching
portable PDB with Source Link beside the app.

```sh
dotnet build CCP.Avalonia/CCP.Avalonia.csproj -c Release -r osx-arm64 --no-restore
dotnet run -c Release --project CCP.MacSmoke/CCP.MacSmoke.csproj -- "$RUNNER_TEMP/mac-evidence"
```

A failure returns nonzero and records the stage in `smoke-window.json` in a fresh evidence
directory. After preflight the runner allows 90 seconds to start the offline panel and
capture its sandbox window. It leaves first-run prompts alone. A successful run adds
`main-window.png`. Match its hash, owner PID, window ID and build SHA to the report
before reviewing the pixels. Automated content checks only reject empty or invalid frames.

For portable checks, run the command in [WindowChecksTest.c](WindowChecksTest.c)
from this directory. The executable stays under `bin/`.
