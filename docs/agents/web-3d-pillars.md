# Web 3D Pillars, Rendering Rules, and Linux Electron Shell

Reference for `Assets/web/`, shared performance pillars, WebGPU/WebGL2 rendering rules, GPU Media Atlas routing, the generalized Linux Electron 3D shell, and Scrolller licence compliance.

## Single-Pillar Registry

Keep every minigame in its own directory under `Assets/web/<game>/` (never merge games into a monolith). Share performance infrastructure through **at most one** canonical implementation per pillar; game directories import directly or expose a thin adapter/re-export.

| Pillar | Canonical path(s) | Responsibility | Tests |
|---|---|---|---|
| Three.js vendor (r186.1) | `Assets/web/vendor/three/` (`three.core.js`, `three.module.min.js`, `three.webgpu.min.js`, `three.tsl.min.js`, `addons/`, `PATCHES.md`) | Single shared Three.js WebGL2 + WebGPU/TSL runtime and addons | `Assets/web/shared/tests/media-atlas-webgl.test.js` |
| Host bridge carrier | `Assets/web/shared/carrier.js` | Unified WebView2 / Electron / WebKitGTK postMessage transport (`desktopHosted`, `carrier`) | `Assets/web/shared/tests/carrier.test.js` |
| GPU Media Atlas and budget | `Assets/web/shared/mediaAtlas.js`, `Assets/web/shared/mediaBudget.js` | Preloaded `DataArrayTexture` media atlas over `/ccp.media-atlas/` (with `/ccp.race-atlas/` alias), hardware mipmaps, and client decode fallback | `Assets/web/shared/tests/media-atlas-webgl.test.js` |
| GIF canvas player | `Assets/web/shared/gif-canvas.js` | Animated GIF decoder/canvas player with pause, evict, resume, dispose, and lighter-pace hook | `Assets/web/shared/tests/pillars.test.js` |
| Scrolller feed, 24h TTL, and mark | `Assets/web/shared/scrolllerFeed.js`, `Assets/web/shared/scrolllerMark.js` | Backoff feed client (`SCROLLLER_TTL_MS` 24h) and attribution overlay (`createScrolllerMark`, `pageMark`) | `Assets/web/shared/tests/pillars.test.js` |
| Device class and quality scaler | `Assets/web/shared/deviceClass.js`, `Assets/web/shared/quality.js` | Hardware tiering, GPU classification (`isSoftwareGpu`, `isDiscreteGpu`, `isIntegratedGpu`), `pickTier`, `createGovernor`, `createDynRes` | `Assets/web/shared/tests/pillars.test.js` |
| Loom field and spiral | `Assets/web/shared/loomField.js`, `Assets/web/shared/loomSpiral.js` | Shared Loom field/spiral renderer with disposal and viewport sizing | `Assets/web/shared/tests/pillars.test.js` |
| Linux Electron 3D shell | `Assets/web/glassroad-shell/main.js`, `Assets/web/glassroad-shell/preload.js` | Hardware-accelerated X11/PRIME Electron host for heavy 3D games on Linux (folder keeps `glassroad-shell` name for packaging/CI compatibility) | `Assets/web/glassroad-shell/tests/shell.test.cjs` |

Keep `Assets/web/fuzz/ui/expo/vendor/three-mesh-bvh.js` as a separate spatial-BVH library (not a Three.js core copy). Reapply and verify the local fixes listed in `Assets/web/vendor/three/PATCHES.md` before updating Three.js.

## WebGPU-First with Fallback and Opaque Canvas Rules

1. **Choose the renderer empirically**:
   - Use **Three.js `WebGPURenderer` + TSL** (`three.webgpu.min.js`, `three.tsl.min.js`) with automatic WebGL2/WebGL fallback for **new** 3D scenes and existing scenes proven **CPU draw-call bound** by profiling (such as `Assets/web/glassroad/`).
   - Keep **`WebGLRenderer` (WebGL2)** (`three.module.min.js`) for scenes requiring **WebXR** (such as `Assets/web/dtrh/engine/scene.js`) or already **GPU-light** with low CPU/draw-call overhead.
2. **Importmap conventions**:
   - WebGL2 pages: `"three": "/vendor/three/three.module.min.js"`, `"three/addons/": "/vendor/three/addons/"`.
   - WebGPU + TSL pages: `"three"` and `"three/webgpu"` mapped to `../vendor/three/three.webgpu.min.js`, `"three/tsl"` to `../vendor/three/three.tsl.min.js`, `"three/addons/"` to `../vendor/three/addons/`.
3. **Opaque canvas (`alpha: false`)**:
   - Render opaque 3D canvases with `alpha: false`. Because Three.js `WebGLRenderer` defaults its internal `getContext('webgl2')` attributes to `alpha: true`, create `canvas.getContext('webgl2', { alpha: false, antialias, powerPreference })` (falling back cleanly if `null`) and pass it as `context` when an opaque WebGL2 swapchain is required.
   - Keep `alpha: true` only where transparent RGBA readback or cutout compositing is required (such as `Assets/web/dressing/viewer/stage/env.js` for `bake.js` cutout thumbnails).
4. **GPU Media Atlas and mipmaps**:
   - Sample in-scene user/online media from `Assets/web/shared/mediaAtlas.js` (`DataArrayTexture` + `/ccp.media-atlas/`) rather than spawning per-screen DOM `<video>`/`<img>` decoders or CSS3D `preserve-3d` media overlays.
   - Enable hardware mipmaps on capable GPUs; bypass mipmaps when `shmCompositor` or `swRender` is active.
   - Keep client-side decode fallback working when `/ccp.media-atlas/` is absent (browser/phone hosts or non-CORS remote URLs).

## Generalized Linux Electron 3D Shell and `/ccp.media-atlas/` Contract

- **Source of truth for registered Electron 3D games and partitions**: `Assets/web/glassroad-shell/main.js` (isolated `persist:` partition per game route). Check that table directly rather than copying game lists into docs.
- **Host wiring**: `CCP.Core/Services/Race/RaceShellProtocol.cs`, `CCP.Avalonia/Views/Games/LinuxRaceHost.cs`, `CCP.Avalonia/Views/Games/GameWindow.GameShell.cs`, `CCP.Avalonia/Views/Games/DressingRoomHost.cs`, `CCP.Avalonia/Controls/Fx/FrameClock.cs`, and `CCP.Avalonia/Platform/WebAssetServer.cs`.
- **Cross-platform gating and fallback**:
  - `LinuxRaceHost` is strictly Linux-gated (`--ozone-platform=x11`, discrete NVIDIA/AMD PRIME offload excluding integrated APUs, horizontal primary display selection via `pickHorizontalDisplay`).
  - Falls back cleanly to WebKitGTK when Electron is absent, fails, or `CCP_GAME_SHELL=webkit` is set (`--webkit-race` also stays supported for Racing Thoughts).
  - Windows runs all web games on native Avalonia WebView2 (D3D12 WebGPU + ANGLE WebGL2) with zero Electron dependency.
- **Pipe and ambient clock contract**:
  - Stdin/stdout newline-delimited JSON (64 KB max, EOF closes). `RaceShellProtocol.ToShell` rewrites host asset/media routes to `https://ccp.assets/...` and `/backroom/` fallback loops to `ccp-race://game/backroom/...`.
  - `TopLevelFrameSource.EnterExternalGame()` / `ExitExternalGame()` refcounts active external 3D sessions (`LinuxRaceHost.Live`, cleaned up via `KillAll()` / `DisposeAll()` on panic and exit) so Avalonia ambient clocks pause while any external 3D game is open.
- **Media atlas endpoint security and CORS (`WebAssetServer.cs`)**:
  - Serves `/ccp.media-atlas/` (preferred for new callers) and `/ccp.race-atlas/` (alias) over `127.0.0.1:<port>` with loopback `RemoteEndPoint`, `ccp_t` query/cookie token gate, `px` in `{128, 256, 512}`, and sub-routes `assets/<rel>`, `folder/<gen>/<rel>`, `tc-folder/<gen>/<rel>`, `scrolller/<rel>`. Rejects dot-segment traversal, SVGs, and credentials.
  - `IsAllowedAtlasOrigin` allows `ccp-race://game` (Linux Electron), `https://ccp.game` and `https://ccp.assets` (Windows WebView2), and `http(s)://127.0.0.1` / `localhost`, rejecting foreign origins and userinfo.

## Scrolller Licence Contract

1. **24-hour FYP TTL**: Every cached Scrolller file in FYP expires 24 hours after download (`SCROLLLER_TTL_MS` in `Assets/web/shared/scrolllerFeed.js` and `ScrolllerCacheEntry.DownloadedUtc` in `CCP.Core/Services/Fyp/Online/ScrolllerDiskCache.cs`), strictly inside the dedicated Scrolller cache directory.
2. **No Glassroad on-disk cache (licence 3.4)**: Glassroad keeps Scrolller media ephemeral with no persistent disk cache. `PurgeAllGlassroadScrolllerCache` / `SweepExpiredGlassroadScrolllerCache` in `CCP.Avalonia/Views/Games/GameWindow.GlassroadPictures.cs` clean any legacy folder while staying guarded by `IsProtectedUserFolder` so user media folders are never touched.
3. **No-store headers and attribution**: Scrolller media/atlas endpoints return `Cache-Control: no-store, no-cache, must-revalidate` and `Pragma: no-cache`, and Scrolller atlas tiles bake the "via Scrolller" attribution strip.
4. **No silent fallback from local folders**: "My files" stays strictly local; an empty local folder never falls back to Scrolller.

## Completion Criteria

Before finishing web pillar, 3D minigame, or game-host changes, verify:

```bash
node --test Assets/web/shared/tests/*.test.js Assets/web/glassroad-shell/tests/shell.test.cjs
node --test .github/scripts/glassroad-shell-packaging.test.cjs
dotnet test Tests/CCP.Core.Tests/CCP.Core.Tests.csproj --filter "FullyQualifiedName~SharedGuardScansTests"
```

All suites must exit `0` with `0` failures.
