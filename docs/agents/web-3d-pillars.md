# Web 3D Pillars, Rendering Rules, and Linux Electron Shell

Reference for `Assets/web/`, shared performance pillars, GPU Media Atlas routing, and the generalized Linux Electron 3D shell.

## Single-Pillar Registry

Keep every minigame in its own directory under `Assets/web/<game>/`. Share performance infrastructure through **at most one** canonical implementation per pillar; game directories import directly or expose a thin adapter/re-export.

| Pillar | Canonical path(s) | Responsibility and key exports | Tests |
|---|---|---|---|
| Three.js vendor (r186.1 minified) | `Assets/web/vendor/three/` (`three.core.js`, `three.module.min.js`, `three.webgpu.min.js`, `three.tsl.min.js`, `addons/`, `PATCHES.md`) | Single r186.1 build shared by WebGL and WebGPU pages (`three.module.min.js` imports `./three.core.js`; local patches documented in `PATCHES.md`) | `Assets/web/glassroad/tests/compile-*.test.mjs` |
| Host bridge carrier | `Assets/web/shared/carrier.js` | Memoized per-global `desktopHosted(g)`, `carrier(g)` over WebView2 `chrome.webview` or Avalonia WebKitGTK `invokeCSharpAction` / `__ccpRnPush` | `Assets/web/shared/tests/carrier.test.js` |
| GPU Media Atlas and budget | `Assets/web/shared/mediaAtlas.js`, `Assets/web/shared/mediaBudget.js` | Renderer-agnostic (bare `'three'`) `DataArrayTexture` atlas (`createMediaAtlas`, `deriveMediaAtlasUrl`, `MEDIA_ATLAS_ROUTE` = `/ccp.media-atlas/`, `RACE_ATLAS_ROUTE` = `/ccp.race-atlas/`) + budget tiers (`createMediaBudget`, `isGifUrl`) | `Assets/web/shared/tests/media-atlas-webgl.test.js`, `Assets/web/shared/tests/pillars.test.js` |
| GIF canvas player | `Assets/web/shared/gif-canvas.js` | Animated GIF decoder/canvas player (`createGifCanvas`, `pauseGifCanvas`, `evictGifCanvas`, `resumeGifCanvas`, `disposeGifCanvas`, `setGifCanvasLighter`) | `Assets/web/shared/tests/pillars.test.js` |
| Scrolller feed, 24h TTL, and mark | `Assets/web/shared/scrolllerFeed.js`, `Assets/web/shared/scrolllerMark.js` | Feed/backoff client with `SCROLLLER_TTL_MS` (24h), `createHostScrolllerFeed`, `createScrolllerFeed`; attribution overlay `createScrolllerMark`, `pageMark` | `Assets/web/shared/tests/pillars.test.js` |
| Device class and quality scaler | `Assets/web/shared/deviceClass.js`, `Assets/web/shared/quality.js` | Hardware tiering (`deviceClass`, `memoryGuard`, `SIM_PROFILES`), GPU classification (`isSoftwareGpu`, `isDiscreteGpu`, `isIntegratedGpu`), `pickTier`, `createGovernor`, `createDynRes` | `Assets/web/shared/tests/pillars.test.js` |
| Loom field and spiral | `Assets/web/shared/loomField.js`, `Assets/web/shared/loomSpiral.js` | Shared Loom field/spiral renderer with `dispose()` and viewport sizing | `Assets/web/shared/tests/pillars.test.js` |
| Linux Electron 3D shell | `Assets/web/glassroad-shell/main.js`, `Assets/web/glassroad-shell/preload.js` | Hardware-accelerated X11/PRIME Electron host for heavy 3D games on Linux (path retained for packaging/CI compatibility) | `Assets/web/glassroad-shell/tests/shell.test.cjs` |

Do not add a second Three.js copy or duplicate any pillar inside a game folder. Keep `Assets/web/fuzz/ui/expo/vendor/three-mesh-bvh.js` as a separate spatial-BVH library (not a Three.js core copy).

## WebGPU-First with Fallback and Opaque Canvas Rules

1. **Choose the renderer empirically**:
   - Use **Three.js `WebGPURenderer` + TSL** with automatic WebGL2/WebGL fallback for **new** 3D scenes and existing scenes proven **CPU draw-call bound** by profiling (e.g. `Assets/web/glassroad/`).
   - Keep **`WebGLRenderer` (WebGL2)** for scenes requiring **WebXR** (e.g. `Assets/web/dtrh/engine/scene.js`) or already **GPU-light** with low CPU/draw-call overhead (verified by RTX 4080 + real-media profiling on `dtrh`, `backroom`, `fuzz/ui/expo`, `piecebypiece`, `prizecounter`, and `dressing`).
2. **Importmap conventions**:
   - WebGL2 pages: `"three": "/vendor/three/three.module.min.js"`, `"three/addons/": "/vendor/three/addons/"`.
   - WebGPU + TSL pages: `"three"` and `"three/webgpu"` mapped to `../vendor/three/three.webgpu.min.js`, `"three/tsl"` to `../vendor/three/three.tsl.min.js`, `"three/addons/"` to `../vendor/three/addons/`.
3. **Opaque canvas (`alpha: false`)**:
   - Pass `alpha: false` on opaque 3D canvases (`dtrh/engine/scene.js`, `dtrh/race/run.js`, `backroom/room/scene.js`, `fuzz/ui/expo/scene.js`, `piecebypiece/board/scene.js`, `prizecounter/scene/index.js`, `prizecounter/preview/stage.js`).
   - Three.js `WebGLRenderer` defaults its internal `getContext('webgl2')` attributes to `alpha: true` unless given a pre-created context; when a true opaque WebGL2 swapchain is needed, create `canvas.getContext('webgl2', { alpha: false, antialias, powerPreference })` (falling back cleanly if null) and pass it as `context`.
   - Keep `alpha: true` only when transparent readback or cutout compositing is required (e.g. `Assets/web/dressing/viewer/stage/env.js` for `bake.js` RGBA readback and cutout thumbnails).
4. **GPU Media Atlas and mipmaps**:
   - Sample in-scene user/online media from `Assets/web/shared/mediaAtlas.js` (`DataArrayTexture` + `/ccp.media-atlas/`), avoiding per-screen DOM `<video>`/`<img>` decoders and CSS3D `preserve-3d` media overlays.
   - Enable hardware mipmaps on capable GPUs; bypass mipmaps when `shmCompositor` or `swRender` is active.
   - Keep graceful client-side decode fallback when `/ccp.media-atlas/` is unavailable (browser/phone hosts or non-CORS remote URLs).

## Generalized Linux Electron 3D Shell and `/ccp.media-atlas/` Contract

- **Host wiring**: `CCP.Core/Services/Race/RaceShellProtocol.cs`, `CCP.Avalonia/Views/Games/LinuxRaceHost.cs`, `CCP.Avalonia/Views/Games/GameWindow.GameShell.cs`, `CCP.Avalonia/Views/Games/DressingRoomHost.cs`, `CCP.Avalonia/Controls/Fx/FrameClock.cs`, and `CCP.Avalonia/Platform/WebAssetServer.cs`.
- **Supported Linux Electron games (7 total, isolated partitions)**:
  - `glassroad` (`/glassroad/index.html`, `persist:glassroad-race`)
  - `dtrh` (`/dtrh/index.html`, `persist:ccp-dtrh`)
  - `backroom` (`/backroom/index.html`, `persist:ccp-backroom`)
  - `dressing` (`/dressing/room/index.html`, `persist:ccp-dressing`)
  - `piecebypiece` (`/piecebypiece/index.html`, `persist:ccp-piecebypiece`)
  - `prizecounter` (`/prizecounter/index.html`, `persist:ccp-prizecounter`)
  - `fuzz` / T&C + Expo (`/fuzz/index.html`, `persist:ccp-fuzz`)
- **Platform gating and fallback**:
  - `LinuxRaceHost` is strictly Linux-gated (launches with `--ozone-platform=x11`, discrete NVIDIA/AMD PRIME offload excluding integrated APUs, and horizontal primary display selection via `pickHorizontalDisplay`).
  - Falls back cleanly to WebKitGTK when Electron is absent, fails, or `CCP_GAME_SHELL=webkit` is set (`--webkit-race` also stays supported for Racing Thoughts).
  - Windows runs all games on native Avalonia WebView2 (D3D12 WebGPU + ANGLE WebGL2) with zero Electron dependency.
- **Pipe and ambient clock contract**:
  - Stdin/stdout newline-delimited JSON (64 KB max, EOF closes). `RaceShellProtocol.ToShell` rewrites `/ccp.assets/`, `/ccp.race-folder/`, `/ccp.race-scrolller/`, `/ccp.race-atlas/`, `/ccp.media-atlas/`, `/ccp.expo/`, and `/ccp.tc-folder/` to `https://ccp.assets/...`, and `/backroom/` fallback loops to `ccp-race://game/backroom/...`.
  - `TopLevelFrameSource.EnterExternalGame()` / `ExitExternalGame()` refcounts active external 3D sessions (`LinuxRaceHost.Live`, cleaned up via `KillAll()` / `DisposeAll()` on panic and exit) so Avalonia ambient clocks pause while any external 3D game is open.
- **Media atlas endpoint security and CORS (`WebAssetServer.cs`)**:
  - Serves `/ccp.media-atlas/` (preferred for new callers) and `/ccp.race-atlas/` (alias) over `127.0.0.1:<port>` with loopback `RemoteEndPoint`, `ccp_t` query/cookie token gate, `px` in `{128, 256, 512}`, and sub-routes `assets/<rel>`, `folder/<gen>/<rel>`, `tc-folder/<gen>/<rel>`, `scrolller/<rel>`. Rejects dot-segment traversal, SVGs, and credentials.
  - `IsAllowedAtlasOrigin` allows `ccp-race://game` (Linux Electron), `https://ccp.game` and `https://ccp.assets` (Windows WebView2), and `http(s)://127.0.0.1` / `localhost`, rejecting foreign origins and userinfo.

## Scrolller Licence and 24-Hour TTL Contract

- Every cached Scrolller file in FYP expires 24 hours after download (`SCROLLLER_TTL_MS = 24 * 60 * 60 * 1000` in `Assets/web/shared/scrolllerFeed.js` and `ScrolllerCacheEntry.DownloadedUtc` in `CCP.Core/Services/Fyp/Online/ScrolllerDiskCache.cs`).
- Glassroad keeps no persistent on-disk Scrolller cache (licence 3.4); Scrolller atlas/media endpoints return `Cache-Control: no-store, no-cache, must-revalidate` and `Pragma: no-cache`, and `SweepExpiredGlassroadScrolllerCache` / `PurgeAllGlassroadScrolllerCache` stay strictly inside the dedicated Scrolller cache directory and guarded by `IsProtectedUserFolder` so user media folders are never touched.
