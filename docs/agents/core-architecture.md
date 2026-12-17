# Core Architecture, Build Flags, and Stacked PRs

Reference for `CCP.Core/` invariants, compile-clean runtime traps, moving files from a head into Core, test hygiene seams, and stacked PR workflow.

## Core Invariants

`CCP.Core` targets plain `net10.0`, so platform-only types fail compilation. Preserve these invariants:

- **No `global using System.Windows;`**: The WPF head has it, so bare `Point`, `Rect`, `Color`, `Visibility`, or `Thickness` compile in WPF and fail in Core.
- **No `<NoWarn>CA1416</NoWarn>` in Core**: Keep Windows-only API warnings loud in `CCP.Core` (only the Windows head suppresses `CA1416`).
- **Shared namespace and internals**: `RootNamespace` is `ConditioningControlPanel` in both `CCP.Core` and the heads, and `CCP.Core` declares `InternalsVisibleTo` for heads and test projects, so moving a type preserves namespaces and `internal` access.
- **Static guard ratchet**: Run `bash .github/scripts/core-guards.sh` after Core or XAML edits. It checks forbidden APIs in `CCP.Core/` (`DllImport`, `pack://`, `Microsoft.Win32`, `ProtectedData`, `Registry`, `GetManifestResourceStream`, `GetExecutingAssembly`, `typeof(X).Assembly`, `Assembly.GetEntryAssembly`, `using System.Windows`) and XAML `clr-namespace:` mismatches. Baseline entries in `core-guards.sh` use exact `file:line` ratchets that fail if a listed line disappears or shifts.

## Traps That Compile Clean and Fail at Runtime

1. **A `partial` class cannot span two assemblies**: If any partial touches `App.` or a UI head, the entire class stays pinned to that head.
2. **Embedded resource assembly lookup**: `typeof(X).Assembly` and `GetManifestResourceStream` resolve against the type's own assembly. Move embedded resources in the same PR as the class that reads them, or reads silently return `null`.
3. **XAML `clr-namespace:` without `;assembly=`**: Assembly-less `clr-namespace:` resolves only in the local assembly. Moving a XAML-referenced type to `CCP.Core` without adding `;assembly=CCP.Core` compiles clean and throws `XamlParseException` at runtime.
4. **Source-scanning tests**: Resolve product files through `SourceRoots` in the test project rather than hardcoding `ConditioningControlPanel/...`, so scans keep covering code after it moves to `CCP.Core`.
5. **Static `App.` service locator**: Use `CorePaths` and Serilog's static `Log` instead of `App.UserDataPath`, `App.EffectiveAssetsPath`, or `App.Logger`.

## Moving a File Into `CCP.Core`

1. **Dry-run first**: Copy the candidate file into `CCP.Core/`, build `CCP.Core/CCP.Core.csproj`, read the compiler errors, and delete the copy before committing to a layer. `core-guards.sh` scans `CCP.Core/` only for forbidden APIs and cannot predict head-only type coupling.
2. **Preserve history**: Perform a pure `git mv` with zero content edits when possible, verify `git diff -M --stat` shows 100% rename similarity, then build both `CCP.Core` and the affected heads. Leaving a coupled file in the head and recording the blocker is a valid outcome.

## Build Flags, Runners, and Test Hygiene

- **Full solution build on Linux**:
  ```bash
  dotnet build ConditioningControlPanel.sln -c Release \
      -p:EnableWindowsTargeting=true \
      -p:ValidateExecutableReferencesMatchSelfContained=false
  ```
  `EnableWindowsTargeting` enables `-windows` TFMs off-Windows. `ValidateExecutableReferencesMatchSelfContained=false` avoids `NETSDK1151` from `ConditioningControlPanel.Tests` referencing the self-contained WPF head without editing `.csproj` shipping properties. Avoid passing `-p:SelfContained=true` at solution scope (it hits `Tests/CCP.Core.Tests`, which has no `RuntimeIdentifier`, causing `NETSDK1191`).
- **Behavior runners**:
  ```bash
  dotnet run --project CCP.LinuxSmoke/CCP.LinuxSmoke.csproj -c Release
  dotnet run --project CCP.Avalonia/CCP.Avalonia.csproj -c Release -- --smoke
  dotnet run --project CCP.Avalonia/CCP.Avalonia.csproj -c Release -- --nav-check
  ```
  Verify any new assertion added to a runner fails with a non-zero exit code when the check is broken ("a proof that cannot fail is not a proof"). Run `--nav-check` locally after editing `MainShellWindow` partials or `NavCheck`.
- **Cloud image fonts**: On Linux containers with Skia-incompatible system WOFF2 fonts, wrap tests with `bash .github/scripts/cloud-test-env.sh dotnet test ...`. Run `AppFontsTests.HeadlessSystemFallbackBuildsTextGeometry` in a fresh testhost before any suite loads shipped fonts.
- **Desktop isolation seams**: Gate every desktop-facing side effect on `CCP_USERDATA_DIR`: notifications and `xdg-open`/browser via `SandboxNet.Active`, keyring via `SecretStore.Sandboxed`, with test seams `OsNotifications.Sink` and `ExternalOpener.Shell`. Only an explicit live probe (such as `--notify-check`) opts out.
- **Windows-only suite**: `Tests/ConditioningControlPanel.Tests` compiles on Linux with `EnableWindowsTargeting=true` and executes on `windows-latest` CI.

## Stacked PRs

Land changes through stacked PRs rather than direct pushes to `main`. Keep each layer to one concern and roughly `<= 1,000` changed lines (rename-aware) that builds and tests on its own.

```bash
# One-time clone setup
gh extension install github/gh-stack
git config rerere.enabled true

# Non-interactive operations
gh stack view --json
gh stack submit --auto
gh stack merge <pr> --yes
```

## Completion Criteria

Before finishing a Core or cross-head change, verify:
1. `bash .github/scripts/core-guards.sh` exits `0`.
2. `dotnet build CCP.Avalonia/CCP.Avalonia.csproj -c Release` and `dotnet build CCP.Avalonia/CCP.Avalonia.csproj -c Release -r win-x64 --no-self-contained` both succeed with `0` errors.
3. `dotnet test Tests/CCP.Core.Tests/CCP.Core.Tests.csproj` (including `SharedGuardScansTests`) passes with `0` failures.
