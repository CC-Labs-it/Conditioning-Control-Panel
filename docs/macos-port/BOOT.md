# CCP.Avalonia startup on Apple silicon

**not seen yet**. Mac CI proof is pending for `port/macos` at `9fcb7eaee4dbb7b09c4932e7ce329c3fa708a1ad`.

**Desktop path.** [Program.Run](../../CCP.Avalonia/Program.cs#L327) exits through `HeadlessSmoke`
whenever `--smoke` is present. Its LibVLC check can fail independently of desktop startup.
`--render-view` with `--scale 2` uses headless Skia. Use [`--panel`](../../CCP.Core/Services/Launcher/LauncherBoot.cs#L54)
alone to keep the launcher from hiding `MainShellWindow`. Avalonia detects the platform
and forces X11 only on Linux.

**Conditions.** Build from the repository root in an offline macOS 15+ GUI session
with arm64 .NET 10, cached restore outputs and no inherited `CCP_*` overrides.

```sh
dotnet build CCP.Avalonia/CCP.Avalonia.csproj -c Release -r osx-arm64 --no-restore
```

**Hold visible testing.** The [splash shimmer](../../CCP.Avalonia/Views/Windows/SplashScreen.axaml.cs#L69)
starts before [settings load](../../CCP.Avalonia/App.axaml.cs#L1481), outside GentleVisuals.
[StartPanicKey](../../CCP.Avalonia/Views/Windows/MainShellWindow.PanicKey.cs#L57) calls an
[X11 listener](../../CCP.Avalonia/Platform/X11PanicKey.cs#L188) that returns false on Mac.
Keep sessions off. Once initial effects respect GentleVisuals, use a fresh absolute profile
to activate [SandboxNet](../../CCP.Core/CorePaths.cs#L52)
and avoid a second-instance handoff.

```sh
profile=$(mktemp -d /tmp/ccp-boot.XXXXXXXX) &&
printf '%s\n' '{"OfflineMode":true,"GentleVisuals":true,"MotionLevel":"Off"}' > "$profile/settings.json" &&
CCP_USERDATA_DIR="$profile" CCP.Avalonia/bin/Release/net10.0/osx-arm64/CCP.Avalonia --panel
```

**Evidence for Gate A.** Inspect the smoke task's window-only captures of the `SANDBOX`
shell and first-run wizard after the splash. Tie each to the build SHA and match its window owner PID
to `$profile/logs/video-diag.log`. Compare client pixels to `MainShellWindow first placement`
DIPs times scale in `logs/session-*.log` at 2x Retina and 1x where available. Check for
missing glyphs in the title heart and labels, clipped controls and footer visibility.
Verify Tab moves focus, then press Escape without accepting anything and confirm exit.

Record OS, architecture, .NET version, exit status and any `[FXPERF]` Skia report.
For failures, keep the last `STARTUP` step and first redacted error. Check arm64 native
loading and [AppFonts](../../CCP.Avalonia/Platform/AppFonts.cs#L76) (CCP Sans default,
Fredoka, Inter and Noto Emoji fallback). A ready log alone cannot prove a frame was drawn.
