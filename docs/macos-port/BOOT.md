# CCP.Avalonia startup on Apple silicon

**not seen yet**. Mac CI proof is pending for `port/macos` at `9fcb7eaee4dbb7b09c4932e7ce329c3fa708a1ad`.

**Required unattended CI run.** Launch the unmodified Release app in an isolated,
offline macOS 15+ GUI session with arm64 .NET 10, cached restore outputs and no
inherited `CCP_*` overrides. Use [`--panel`](../../CCP.Core/Services/Launcher/LauncherBoot.cs#L54)
alone for the desktop shell. [`--smoke`](../../CCP.Avalonia/Program.cs#L327) exits before
desktop startup even with `--panel`, and `--render-view` with `--scale 2` uses headless Skia.

From the repository root, use a fresh absolute profile to activate
[SandboxNet](../../CCP.Core/CorePaths.cs#L52) and avoid a second-instance handoff.

```sh
dotnet build CCP.Avalonia/CCP.Avalonia.csproj -c Release -r osx-arm64 --no-restore &&
profile=$(mktemp -d /tmp/ccp-boot.XXXXXXXX) &&
printf '%s\n' '{"OfflineMode":true,"GentleVisuals":true,"MotionLevel":"Off"}' > "$profile/settings.json" &&
CCP_USERDATA_DIR="$profile" CCP.Avalonia/bin/Release/net10.0/osx-arm64/CCP.Avalonia --panel
```

**Passive monitoring.** Have the smoke launcher track the child PID and exit status
with a timeout. Keep sessions off, leave the first-run wizard untouched and send no
keyboard or pointer input. Under `$profile/logs`, check `video-diag.log` for the
[app PID](../../CCP.Avalonia/Platform/VideoDiag.cs#L84) and last `STARTUP` step.
Read `session-*.log` for `MainShellWindow first placement`, `[FXPERF]` Skia and
`App ready in`. After capture or timeout, request shutdown with one
[SIGTERM](../../CCP.Avalonia/Program.cs#L986) to the still-running child only.
Report timeouts, early exits and the first redacted error.

**Open proof.** Inspect the smoke task's post-splash window captures of the `SANDBOX`
shell and wizard, tied to the build SHA and window owner PID. Record OS, architecture
and .NET version. Compare client pixels with placement DIPs times scale at 2x Retina
and 1x where available. Check for clipped controls and missing glyphs. If startup
fails before a window appears, check arm64 native loading and [AppFonts](../../CCP.Avalonia/Platform/AppFonts.cs#L76)
(CCP Sans, Fredoka, Inter and Noto Emoji fallback). Logs alone cannot prove rendering.

**Human trial risk.** The [desktop path](../../CCP.Avalonia/Program.cs#L593) has no early
splash opt-out. The existing [shimmer](../../CCP.Avalonia/Views/Windows/SplashScreen.axaml.cs#L69)
starts before [GentleVisuals settings load](../../CCP.Avalonia/App.axaml.cs#L1481).
[StartPanicKey](../../CCP.Avalonia/Views/Windows/MainShellWindow.PanicKey.cs#L57) selects
an [X11 listener](../../CCP.Avalonia/Platform/X11PanicKey.cs#L188) that returns false on Mac.
