# Conditioning Control Panel: Repository Context

## Architecture

One shared engine (`CCP.Core`) serves every platform head in this repository: Windows and Linux (`CCP.Avalonia`), VR (`CCP.VR`, Quest 2/3 and Steam Frame), and web/phone minigames (`Assets/web/`). Keep all heads in this repo sharing `CCP.Core` so every platform receives engine fixes in the same release.

```
ConditioningControlPanel.sln
  CCP.Core/                             net10.0          shared engine (no UI toolkit, no Win32)
  CCP.Avalonia/                         net10.0          cross-platform desktop head (Windows + Linux)
  CCP.VR/                               net10.0          VR head (Quest / Steam Frame)
  CCP.LinuxSmoke/                       net10.0          headless Core proof
  Tests/CCP.Core.Tests/                 net10.0          engine test suite
  ConditioningControlPanel/             net10.0-windows  legacy WPF head (retired in the final cutover PR)
  Tests/ConditioningControlPanel.Tests/ net10.0-windows  legacy WPF test suite (retired in the final cutover PR)
Tests/CCP.Avalonia.Tests/               net10.0          Avalonia head test suite (run directly)
```

- **Code placement**: Put business logic, rules, models, math, protocol, and persistence shapes in `CCP.Core`. Put rendering, windows, device access, and OS calls in the head behind a `CCP.Core` interface.
- **Shared assets**: Store art, audio, models, and web minigames under `/Assets` at the repo root. Link files in each head's `.csproj` with `Link=` so every head shares one copy on disk; see `Assets/README.md`.

## Core Invariants

`CCP.Core` targets plain `net10.0`, so platform-only types fail compilation. Preserve these additional invariants:

- Keep `<NoWarn>CA1416</NoWarn>` out of `CCP.Core` so Windows-only APIs fail loudly.
- `RootNamespace` is `ConditioningControlPanel` in both `CCP.Core` and `CCP.Avalonia`; `CCP.Core` exposes `InternalsVisibleTo` for heads and tests.
- Run `bash .github/scripts/core-guards.sh` after Core edits; it catches forbidden APIs (`DllImport`, `pack://`, `Microsoft.Win32`, `ProtectedData`, `Registry`, `GetManifestResourceStream`, `GetExecutingAssembly`, `typeof(X).Assembly`, `Assembly.GetEntryAssembly`, `using System.Windows`) and enforces a strict file:line ratchet.
- Keep embedded resources in the same assembly as the type that loads them, use `CorePaths` and Serilog's static `Log`, and resolve source paths in tests via `SourceRoots`.

## Build, Test, and Hygiene

```bash
bash .github/scripts/core-guards.sh                                             # forbidden-API guard on CCP.Core
dotnet build CCP.Avalonia/CCP.Avalonia.csproj -c Release                        # Linux Avalonia head + Core
dotnet build CCP.Avalonia/CCP.Avalonia.csproj -c Release -r win-x64 --no-self-contained  # Windows cross-build proof
dotnet test Tests/CCP.Core.Tests/CCP.Core.Tests.csproj
dotnet test Tests/CCP.Avalonia.Tests/CCP.Avalonia.Tests.csproj
```

- While `ConditioningControlPanel/` remains in `ConditioningControlPanel.sln` before the final WPF cutover PR, building the full `.sln` on Linux requires `-p:EnableWindowsTargeting=true -p:ValidateExecutableReferencesMatchSelfContained=false`.

- **Behavior runners**:
  - `dotnet run --project CCP.LinuxSmoke/CCP.LinuxSmoke.csproj -c Release` (Core headless proof; verify any new check returns non-zero when broken).
  - `dotnet run --project CCP.Avalonia/CCP.Avalonia.csproj -c Release -- --smoke` (head links + strings).
  - `dotnet run --project CCP.Avalonia/CCP.Avalonia.csproj -c Release -- --nav-check` (local click-through check after editing `MainShellWindow` partials or `NavCheck`).
- **Cloud test fonts**: On Linux cloud images with Skia-incompatible system WOFF2 fonts, wrap runs in `bash .github/scripts/cloud-test-env.sh dotnet test ...`. Run `AppFontsTests.HeadlessSystemFallbackBuildsTextGeometry` in its own testhost before any suite initializes shipped fonts.
- **Desktop isolation (test hygiene)**: Gate every desktop-facing side effect on the `CCP_USERDATA_DIR` sandbox and provide a test seam so tests never reach the user's desktop: `SandboxNet.Active` (notifications, `xdg-open`/browser), `SecretStore.Sandboxed` (keyring), `OsNotifications.Sink`, and `ExternalOpener.Shell`.

## Web Minigames, Single-Pillar Anti-Bloat, and 3D Rendering

- **Separate games, single-pillar shared code**: Keep every minigame separate under `Assets/web/<game>/` (never merge games into a monolith). Maintain **at most one** shared implementation per performance pillar; games import from the shared pillar or keep a thin game-specific adapter:
  - Three.js vendor (r186.1 minified): `Assets/web/vendor/three/` (`three.core.js`, `three.module.min.js`, `three.webgpu.min.js`, `three.tsl.min.js`, `addons/`, `PATCHES.md`).
  - Host bridge carrier: `Assets/web/shared/carrier.js`.
  - GPU Media Atlas and budget: `Assets/web/shared/mediaAtlas.js`, `Assets/web/shared/mediaBudget.js` (served at `/ccp.media-atlas/` with `/ccp.race-atlas/` alias by `CCP.Avalonia/Platform/WebAssetServer.cs`).
  - GIF canvas player: `Assets/web/shared/gif-canvas.js`.
  - Scrolller feed/24h TTL and mark: `Assets/web/shared/scrolllerFeed.js`, `Assets/web/shared/scrolllerMark.js`.
  - Hardware classification and quality scaler: `Assets/web/shared/deviceClass.js`, `Assets/web/shared/quality.js`.
  - Loom field and spiral: `Assets/web/shared/loomField.js`, `Assets/web/shared/loomSpiral.js`.
  - Generalized Linux Electron 3D shell: `Assets/web/glassroad-shell/main.js`, `Assets/web/glassroad-shell/preload.js` (host wiring in `CCP.Core/Services/Race/RaceShellProtocol.cs`, `CCP.Avalonia/Views/Games/LinuxRaceHost.cs`, `CCP.Avalonia/Views/Games/GameWindow.GameShell.cs`, `CCP.Avalonia/Views/Games/DressingRoomHost.cs`, `CCP.Avalonia/Controls/Fx/FrameClock.cs`).
- **WebGPU-first with fallback**: Use Three.js `WebGPURenderer` + TSL (`three.webgpu.min.js`, `three.tsl.min.js`) with automatic WebGL2/WebGL fallback for **new** 3D scenes and existing scenes proven **CPU draw-call bound** by profiling. Keep `WebGLRenderer` (WebGL2 via `three.module.min.js`) for scenes using **WebXR** or already **GPU-light** with low draw/CPU overhead.
- **Opaque canvas + GPU Media Atlas + mipmaps**: Render 3D scenes on an opaque canvas (`alpha: false`, keeping `alpha: true` only when RGBA readback or cutout compositing is required) and sample user/online media from `Assets/web/shared/mediaAtlas.js` (`DataArrayTexture` + hardware mipmaps on capable GPUs, bypassing mipmaps on `shmCompositor` or `swRender`).

## Safety and Style Guardrails

- **Scrolller licence and 24-hour TTL**: Preserve the 24-hour expiry (`SCROLLLER_TTL_MS` in `Assets/web/shared/scrolllerFeed.js`, `CCP.Core/Services/Fyp/Online/ScrolllerDiskCache.cs`) strictly inside the dedicated Scrolller cache directory. Keep Glassroad Scrolller media ephemeral with no persistent on-disk cache (`PurgeAllGlassroadScrolllerCache` in `CCP.Avalonia/Views/Games/GameWindow.GlassroadPictures.cs` cleans any leftover folder and stays guarded by `IsProtectedUserFolder` so user media folders are never modified or deleted).
- **Cross-hardware compatibility**: Keep shared pillars, atlas CORS (`IsAllowedAtlasOrigin`), and builds working across Windows (`CCP.Avalonia` WebView2 D3D12 WebGPU + ANGLE WebGL2), Linux (Electron 3D shell on X11/Wayland with PRIME offload and WebKitGTK fallback), and phones/web (client-side decode fallback when `/ccp.media-atlas/` is absent).
- **ASCII punctuation**: Punctuate with commas, colons, parentheses, or ASCII hyphens (`-`). Never write em dashes (`U+2014`) or en dashes (`U+2013`) in code, comments, docs, or commit messages.

## Disclosed References

Read the matching reference before editing in its area:

- **Web 3D pillars, WebGPU/atlas rules, Electron shell protocol**: Read `docs/agents/web-3d-pillars.md` when adding or editing 3D minigames, `Assets/web/shared/`, `Assets/web/vendor/three/`, `/ccp.media-atlas/` routes, or `Assets/web/glassroad-shell/`.
- **Avalonia UI gotchas, icons, localization, headless renders**: Read `docs/agents/avalonia-ui.md` when editing `CCP.Avalonia/` AXAML views, `ControlTheme` styles, `fx:IconGlyph` icons, `{loc:Str}` bindings, or `MainShellWindow` partials.
- **Issue tracker (`gh`)**: Read `docs/agents/issue-tracker.md` when creating, reading, or closing GitHub issues or wayfinder maps.
- **Triage labels**: Read `docs/agents/triage-labels.md` when applying canonical issue triage labels.
- **Domain docs and ADRs**: Read `docs/agents/domain.md` when reading or updating `CONTEXT.md` or `docs/adr/` records.
