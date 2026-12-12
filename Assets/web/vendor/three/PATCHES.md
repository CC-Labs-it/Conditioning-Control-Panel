# Shared three.js r186.1

The one three.js copy for every page under `Assets/web` (pages are served with `Assets/web` as the root). Keep the MIT licence and the pinned r186.1 distribution. Reapply and verify the patches below before replacing any file here.

## Layout and provenance

- `three.core.js`, `three.module.min.js`, `three.webgpu.min.js`, `three.tsl.min.js`: jsDelivr's Terser minification of the npm `three@0.186.1` `build/*.js` files (`https://cdn.jsdelivr.net/npm/three@0.186.1/build/three.<name>.min.js`; the npm package itself ships no minified builds). The core keeps the unminified name because both the WebGL build (`three.module.min.js`) and the WebGPU build (`three.webgpu.min.js`) import `./three.core.js`: WebGL and WebGPU pages share one core, unedited specifiers included.
- `addons/`: byte-identical to npm `three@0.186.1` `examples/jsm/`. Add an addon only from that same version.
- Consumers map `three` to `three.module.min.js` (WebGL pages) or `three.webgpu.min.js` (Glassroad, which also maps `three/webgpu`, `three/tsl` and `three/addons/`).

## Local fixes

- `three.core.js`, `yieldToMain`: share an 8 ms work budget across small asynchronous compilation steps. Use the native scheduler, or Firefox's animation-frame fallback, when that budget expires. Start the next budget after the yield resumes. This preserves main-thread turns without waiting a frame for every tiny shader-builder stage.
- `three.webgpu.min.js`, `Renderer.compileAsync`: optional fifth argument selects the intended render context depth; the default is the next direct render depth. `glassroad/render/post.js` supplies the nested scene-pass depth and restores render target/MRT after preparation. The original depth-zero preparation used a different node-builder cache from actual drawing, causing duplicate construction. Recursion counters and distinct nested render contexts remain intact.
- `three.webgpu.min.js`: preparation overlaps at most eight pipeline jobs whose graphs have no before/after hooks, on WebGPU or WebGL2 with `KHR_parallel_shader_compile`. Node construction and binding updates remain serial. Drain the queue before hook-bearing graphs and at completion; preserve completion order and drain started work on failure. WebGL2 without the extension remains serial. Close each WebGPU validation scope immediately after starting its pipeline, then await that pipeline and its own validation result together.
- `three.module.min.js`, `WebXRManager.setSession`: guard the `createProjectionLayer` branch with `void 0!==r.renderState.layers` so runtimes without `renderState.layers` (and `dtrh/engine/xr/start.js` `hideLayers` for PCVR Chrome + SteamVR) fall back cleanly to `XRWebGLLayer` (`dtrh/tests/xr-start.test.mjs`).

Every other file is unpatched upstream.

Behavioral regressions live in `glassroad/tests/compile-scheduling.test.mjs`, `glassroad/tests/compile-depth.test.mjs` and `glassroad/tests/compile-pipeline-queue.test.mjs`. Native loading and first-race checks must cover WebGPU and WebGL2, including Firefox's frame fallback, before shipping a vendor update.
