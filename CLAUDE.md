# Conditioning Control Panel

Conditioning Control Panel is a cross-platform desktop, VR, and web-minigame application where one shared `CCP.Core` engine serves every head in this repository (`CCP.Avalonia` for Windows and Linux, `CCP.VR`, web minigames under `Assets/web/`, and the legacy `ConditioningControlPanel/` WPF head until cutover).

## Architecture and Code Placement

Keep all heads in this repository sharing `CCP.Core` so every platform receives fixes in the same release. Do not propose a separate fork.

- **`CCP.Core/` (`net10.0`)**: Business logic, rules, models, math, protocol, persistence shapes, and platform interfaces. No UI toolkit, no WinForms, no Win32.
- **Platform heads (`CCP.Avalonia/`, `CCP.VR/`, `ConditioningControlPanel/`)**: Rendering, windows, device access, and OS calls behind `CCP.Core` interfaces.
- **`Assets/`**: Shared art, audio, models, and web minigames at the repo root, linked into each head's `.csproj` with `Link=` so every head reads one copy on disk (see `Assets/README.md`).
- **`Assets/web/<game>/`**: Keep each minigame separate (no monolith) and reuse the single shared implementation per performance pillar under `Assets/web/shared/` and `Assets/web/vendor/three/`.

## Essential Commands

```bash
# Static architecture guard on CCP.Core and XAML clr-namespace bindings
bash .github/scripts/core-guards.sh

# Build Avalonia head + Core (Linux native and Windows cross-build proof)
dotnet build CCP.Avalonia/CCP.Avalonia.csproj -c Release
dotnet build CCP.Avalonia/CCP.Avalonia.csproj -c Release -r win-x64 --no-self-contained

# Run Core, Avalonia, and web shared-pillar test suites
dotnet test Tests/CCP.Core.Tests/CCP.Core.Tests.csproj
dotnet test Tests/CCP.Avalonia.Tests/CCP.Avalonia.Tests.csproj
node --test Assets/web/shared/tests/*.test.js Assets/web/glassroad-shell/tests/shell.test.cjs
```

- When running `.NET 10` apps or tests on a machine with a newer host SDK (such as `.NET 11`), prefix commands with `DOTNET_ROLL_FORWARD=Major`.
- Building the full `ConditioningControlPanel.sln` on Linux requires `-p:EnableWindowsTargeting=true -p:ValidateExecutableReferencesMatchSelfContained=false` while the legacy WPF head remains in the solution.

## Always-On Guardrails

- **Desktop isolation in tests**: Gate every desktop-facing side effect (notifications, browser/`xdg-open`, keyring) on the `CCP_USERDATA_DIR` sandbox and provide a test seam so automated tests never touch the user's desktop.
- **No synthetic speech**: Shipped client code (C# and web) never calls OS or browser speech synthesis APIs (enforced by `Tests/CCP.Core.Tests/SharedGuardScansTests.cs`).
- **Scrolller licence**: Keep FYP Scrolller cache to a 24-hour TTL inside its dedicated cache folder, keep Glassroad Scrolller media off disk with `Cache-Control: no-store`, bake the "via Scrolller" attribution strip on Scrolller atlas tiles, and keep local "My files" mode strictly local with no Scrolller fallback.
- **Single-pillar anti-bloat**: Reuse the canonical shared pillar in `Assets/web/shared/` or `Assets/web/vendor/three/` instead of adding a second copy inside a minigame folder.
- **ASCII punctuation**: Punctuate with commas, colons, parentheses, or ASCII hyphens (`-`). Keep em dashes (`U+2014`) and en dashes (`U+2013`) out of code, comments, docs, and commit messages.

## Task Guides (Read Before Editing)

Read the matching guide before working in its area:

| When you are... | Read |
|---|---|
| Editing `CCP.Core/`, moving files between a head and Core, debugging build flags, or stacking PRs | `docs/agents/core-architecture.md` |
| Editing `CCP.Avalonia/` views, AXAML, `ControlTheme` styles, icons, localization, or `MainShellWindow` | `docs/agents/avalonia-ui.md` |
| Editing `Assets/web/`, 3D minigames, WebGPU/WebGL renderers, `/ccp.media-atlas/`, or the Linux Electron shell | `docs/agents/web-3d-pillars.md` |
| Editing the legacy Windows WPF head (`ConditioningControlPanel/`) | `ConditioningControlPanel/CLAUDE.md` |
| Creating, reading, triaging, or closing GitHub issues or wayfinder maps | `docs/agents/issue-tracker.md` |
| Applying canonical issue triage labels | `docs/agents/triage-labels.md` |
| Checking or updating domain glossaries (`CONTEXT.md`) or ADRs (`docs/adr/`) | `docs/agents/domain.md` |
