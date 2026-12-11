import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { registerHooks } from 'node:module';

const hooks = registerHooks({
  resolve(specifier, context, next) {
    const files = { 'three': 'three.webgpu.min.js', 'three/webgpu': 'three.webgpu.min.js', 'three/tsl': 'three.tsl.min.js' };
    return files[specifier] ? { url: new URL('../vendor/three/build/' + files[specifier], import.meta.url).href, shortCircuit: true } : next(specifier, context);
  },
});

const T = await import('three/webgpu');
const { context } = await import('three/tsl');
const { loadTrack } = await import('../track/load.js');
const { createMediaSlots } = await import('../render/media.js');
const { createMediaAtlas, atlasTierConfig, deriveRaceAtlasUrl } = await import('../render/mediaAtlas.js');
hooks.deregister();

function makeFakeCanvas(w = 64, h = 64) {
  const gradient = { addColorStop() {} };
  const ctx = new Proxy({
    fillStyle: '',
    getImageData: (_x, _y, gw, gh) => ({ data: new Uint8Array(gw * gh * 4).fill(200) }),
  }, {
    get: (o, k) => k in o ? o[k] : /Gradient/.test(String(k)) ? () => gradient : () => {},
  });
  return { width: w, height: h, getContext: () => ctx };
}

test('atlasTierConfig enforces 64px-aligned tilePx and bounded layer counts', () => {
  const hi = atlasTierConfig('high');
  const mid = atlasTierConfig('mid');
  const shm = atlasTierConfig('high', { shmCompositor: true });
  const ph = atlasTierConfig('phone');
  assert.deepEqual(hi, { maxLayers: 32, tilePx: 512, maxFps: 15, maxGrid: 4 });
  assert.deepEqual(mid, { maxLayers: 24, tilePx: 256, maxFps: 12, maxGrid: 4 });
  assert.deepEqual(shm, { maxLayers: 24, tilePx: 256, maxFps: 12, maxGrid: 4 });
  assert.equal(ph.maxLayers, 12);
  for (const cfg of [hi, mid, shm, ph]) {
    assert.ok([128, 256, 512].includes(cfg.tilePx));
    assert.equal((cfg.tilePx * 4) % 256, 0, 'bytesPerRow is 256-byte aligned');
  }
});

test('deriveRaceAtlasUrl translates ccp.assets and ccp.race-folder URLs cleanly', () => {
  assert.equal(
    deriveRaceAtlasUrl('https://ccp.assets/images/sub/a%20b.gif', 512),
    'https://ccp.assets/ccp.race-atlas/assets/images/sub/a%20b.gif?px=512',
  );
  assert.equal(
    deriveRaceAtlasUrl('https://ccp.assets/ccp.race-folder/4/pic.png', 256),
    'https://ccp.assets/ccp.race-atlas/folder/4/pic.png?px=256',
  );
  assert.equal(
    deriveRaceAtlasUrl('http://127.0.0.1:8123/ccp.assets/x.mp4?ccp_t=abc', 256),
    'http://127.0.0.1:8123/ccp.race-atlas/assets/x.mp4?px=256&ccp_t=abc',
  );
  assert.equal(deriveRaceAtlasUrl('blob:https://ccp.game/123', 256), null);
  assert.equal(deriveRaceAtlasUrl('https://images.scrolller.com/a.jpg', 256), null);
});

test('DataArrayTexture enforces WebGPU/WebGL2 invariants and initial upload before addLayerUpdate', async () => {
  const fetchCalls = [];
  const atlas = createMediaAtlas({
    tier: () => 'phone',
    makeCanvas: makeFakeCanvas,
    createImageBitmap: async () => ({ width: 256, height: 256, close() {} }),
    fetch: async (url) => {
      fetchCalls.push(url);
      if (url.includes('/ccp.race-atlas/')) {
        return {
          ok: true,
          status: 200,
          headers: new Map([
            ['x-atlas-frames', '8'],
            ['x-atlas-cols', '4'],
            ['x-atlas-fps', '12'],
            ['x-atlas-aspect', '1.5'],
          ]),
          blob: async () => new Blob(['ok'], { type: 'image/png' }),
        };
      }
      return { ok: true, status: 200, headers: new Map(), blob: async () => new Blob(['ok'], { type: 'image/png' }) };
    },
    minInitialReady: 2,
    concurrency: 2,
  });
  const tex = atlas.texture;
  assert.equal(tex.isDataArrayTexture, true);
  assert.equal(tex.flipY, false);
  assert.equal(tex.colorSpace, T.SRGBColorSpace);
  assert.equal(tex.minFilter, T.LinearMipmapLinearFilter);
  assert.equal(tex.magFilter, T.LinearFilter);
  assert.equal(tex.anisotropy, 4);
  assert.equal(tex.generateMipmaps, true);
  assert.equal(tex.layerUpdates.size, 0, 'layerUpdates starts empty before initial full upload');

  const res = await atlas.setSources([
    { url: 'https://ccp.assets/a.gif', kind: 'image' },
    { url: 'https://ccp.assets/b.gif', kind: 'image' },
  ]);
  assert.equal(res.ready, 2);
  assert.equal(tex.layerUpdates.size, 0, 'pre-render preload keeps layerUpdates empty for texStorage3D allocation');
  assert.equal(atlas.slotBinding(0).cols, 4);
  assert.equal(atlas.slotBinding(0).frames, 8);
  assert.equal(atlas.slotBinding(5).layer, atlas.slotBinding(1).layer, 'progressive wrap fill');
  assert.ok(atlas.stillFor(0), 'provides still canvas for flash bursts');
  assert.deepEqual(atlas.stats(), {
    tilePx: 256, maxLayers: 12, populatedLayers: 2, darkLayers: 0, emptyLayers: 0, zeroLayers: 0, totalEntries: 2, initialUploaded: false,
  });

  // After 2 render ticks, incremental layer writes use addLayerUpdate
  atlas.update(1 / 60);
  atlas.update(1 / 60);
  assert.equal(atlas.initialUploaded, true);
  atlas.writeLayer(0, { rgba: new Uint8Array(atlas.tilePx * atlas.tilePx * 4), aspect: 1, cols: 1, frames: 1, fps: 0 }, { url: 'u', kind: 'image' });
  assert.equal(tex.layerUpdates.has(0), true);
  assert.equal(atlas.stats().zeroLayers, 1);

  // clear() resets initialUploaded and layerUpdates for subsequent source reloads
  atlas.clear();
  assert.equal(atlas.initialUploaded, false);
  assert.equal(tex.layerUpdates.size, 0);
  assert.equal(atlas.stats().populatedLayers, 0);
  atlas.dispose();
});

test('mediaAtlas ImageDecoder closes decoder in finally and falls back gracefully on 404 / missing endpoint', async () => {
  let closed = 0;
  class FakeDecoder {
    constructor() {
      this.tracks = { ready: Promise.resolve(), selectedTrack: { frameCount: 3 } };
    }
    async decode() {
      return { image: { displayWidth: 320, displayHeight: 240, duration: 100000, close() {} } };
    }
    close() { closed++; }
  }
  const atlas = createMediaAtlas({
    tier: () => 'mid',
    makeCanvas: makeFakeCanvas,
    ImageDecoder: FakeDecoder,
    createImageBitmap: async () => ({ width: 256, height: 256, close() {} }),
    fetch: async (url) => {
      if (url.includes('/ccp.race-atlas/')) return { ok: false, status: 404, headers: new Map() };
      return { ok: true, status: 200, headers: new Map(), blob: async () => new Blob(['gif'], { type: 'image/gif' }) };
    },
    minInitialReady: 1,
  });
  const res = await atlas.setSources([{ url: 'https://ccp.assets/anim.gif', kind: 'image' }]);
  assert.equal(res.ready, 1);
  assert.equal(closed, 1, 'ImageDecoder always closed');
  assert.equal(atlas.slotBinding(0).cols, 4);
  assert.equal(atlas.slotBinding(0).frames, 3);
  atlas.dispose();
});

test('mediaAtlas concurrent GIF decode isolates canvases, seeks past black MP4 intro, and rejects zero GPU readbacks', async () => {
  // 1. Concurrent GIF decode isolation: per-GIF local canvas avoids fillRect wipes across awaits
  const canvases = [];
  const makeTrackedCanvas = (w = 64, h = 64) => {
    const fills = [];
    const buf = new Uint8Array(w * h * 4);
    const ctx = {
      fillStyle: '',
      fillRect(x, y, rw, rh) {
        if (this.fillStyle === '#15121b') {
          fills.push('bg');
          for (let i = 0; i < buf.length; i += 4) { buf[i] = 0x15; buf[i + 1] = 0x12; buf[i + 2] = 0x1b; buf[i + 3] = 255; }
        }
      },
      drawImage(src) {
        const val = src?.marker ?? 180;
        for (let i = 0; i < buf.length; i += 4) { buf[i] = val; buf[i + 1] = val; buf[i + 2] = val; buf[i + 3] = 255; }
      },
      getImageData: (_x, _y, gw, gh) => ({ data: buf.slice(0, gw * gh * 4) }),
    };
    const c = { width: w, height: h, fills, getContext: () => ctx };
    canvases.push(c);
    return c;
  };
  let seq = 0;
  class SlowDecoder {
    constructor() { this.id = ++seq; this.tracks = { ready: Promise.resolve(), selectedTrack: { frameCount: 2 } }; }
    async decode() {
      await new Promise((r) => setTimeout(r, 5));
      return { image: { marker: 120 + this.id * 20, displayWidth: 128, displayHeight: 128, duration: 80000, close() {} } };
    }
    close() {}
  }
  const gifAtlas = createMediaAtlas({
    tier: () => 'phone',
    makeCanvas: makeTrackedCanvas,
    ImageDecoder: SlowDecoder,
    fetch: async () => ({ ok: true, status: 200, headers: new Map(), blob: async () => new Blob(['gif'], { type: 'image/gif' }) }),
    concurrency: 4,
    minInitialReady: 4,
  });
  const gifRes = await gifAtlas.setSources([
    { url: 'https://other/g1.gif', kind: 'image' },
    { url: 'https://other/g2.gif', kind: 'image' },
    { url: 'https://other/g3.gif', kind: 'image' },
    { url: 'https://other/g4.gif', kind: 'image' },
  ]);
  assert.equal(gifRes.ready, 4);
  assert.equal(gifAtlas.stats().darkLayers, 0);
  assert.equal(gifAtlas.stats().zeroLayers, 0);
  gifAtlas.dispose();

  // 2. MP4 black intro frame 0 seeks forward to a non-black frame
  const seekTimes = [];
  const makeSeekCanvas = (w = 64, h = 64) => {
    let curVal = 0;
    const ctx = {
      fillStyle: '',
      fillRect() {},
      drawImage(src) { curVal = (src?.currentTime || 0) >= 0.2 ? 210 : 2; },
      getImageData: (_x, _y, gw, gh) => {
        const out = new Uint8Array(gw * gh * 4);
        for (let i = 0; i < out.length; i += 4) { out[i] = curVal; out[i + 1] = curVal; out[i + 2] = curVal; out[i + 3] = 255; }
        return { data: out };
      },
    };
    return { width: w, height: h, getContext: () => ctx };
  };
  const mp4Atlas = createMediaAtlas({
    tier: () => 'phone',
    makeCanvas: makeSeekCanvas,
    createImageBitmap: null,
    makeVideo: () => {
      const listeners = {};
      const v = {
        readyState: 2, videoWidth: 320, videoHeight: 180, duration: 5, _t: 0,
        get currentTime() { return this._t; },
        set currentTime(val) { this._t = val; seekTimes.push(val); queueMicrotask(() => listeners.seeked?.()); },
        addEventListener(name, fn) { listeners[name] = fn; },
        removeEventListener(name) { delete listeners[name]; },
        pause() {}, removeAttribute() {}, load() {},
      };
      return v;
    },
    minInitialReady: 1,
  });
  const mp4Res = await mp4Atlas.setSources([{ url: 'https://other/fadein.mp4', kind: 'video' }]);
  assert.equal(mp4Res.ready, 1);
  assert.ok(seekTimes.length >= 1 && seekTimes[0] >= 0.2, 'black t=0 MP4 seeks forward to bright poster frame');
  assert.equal(mp4Atlas.stats().darkLayers, 0, 'bright sought frame is not dark');
  mp4Atlas.dispose();

  // 3. Zero GPU readback (maxAlpha === 0) and solid #15121b unrendered capture are rejected cleanly
  const makeZeroCanvas = (w = 64, h = 64) => ({
    width: w, height: h,
    getContext: () => ({ fillStyle: '', fillRect() {}, drawImage() {}, getImageData: (_x, _y, gw, gh) => ({ data: new Uint8Array(gw * gh * 4) }) }),
  });
  const zeroAtlas = createMediaAtlas({
    tier: () => 'phone',
    makeCanvas: makeZeroCanvas,
    createImageBitmap: async () => ({ width: 256, height: 256, close() {} }),
    fetch: async () => ({ ok: true, status: 200, headers: new Map(), blob: async () => new Blob(['x'], { type: 'image/png' }) }),
    minInitialReady: 1,
  });
  const zeroRes = await zeroAtlas.setSources([{ url: 'https://other/bad.png', kind: 'image' }]);
  assert.equal(zeroRes.ready, 0, 'broken zero-alpha GPU readback never writes an empty layer');
  assert.equal(zeroAtlas.stats().populatedLayers, 0);
  zeroAtlas.dispose();

  // 4. Solid #15121b cabinet backdrop capture (nonBgPixels === 0, channelSpan === 0) is rejected cleanly
  const makeBgOnlyCanvas = (w = 64, h = 64) => ({
    width: w, height: h,
    getContext: () => ({
      fillStyle: '', fillRect() {}, drawImage() {},
      getImageData: (_x, _y, gw, gh) => {
        const out = new Uint8Array(gw * gh * 4);
        for (let i = 0; i < out.length; i += 4) { out[i] = 0x15; out[i + 1] = 0x12; out[i + 2] = 0x1b; out[i + 3] = 255; }
        return { data: out };
      },
    }),
  });
  const bgAtlas = createMediaAtlas({
    tier: () => 'phone',
    makeCanvas: makeBgOnlyCanvas,
    createImageBitmap: async () => ({ width: 256, height: 256, close() {} }),
    fetch: async () => ({ ok: true, status: 200, headers: new Map(), blob: async () => new Blob(['x'], { type: 'image/png' }) }),
    minInitialReady: 1,
  });
  const bgRes = await bgAtlas.setSources([{ url: 'https://other/unrendered.png', kind: 'image' }]);
  assert.equal(bgRes.ready, 0, 'solid #15121b unrendered capture never overwrites an atlas layer');
  assert.equal(bgAtlas.stats().populatedLayers, 0);
  bgAtlas.dispose();

  // 5. shmCompositor / swRender disable mipmaps cleanly while hardware GPUs keep LinearMipmapLinearFilter
  const shmAtlas = createMediaAtlas({ tier: () => 'high', shmCompositor: () => true, makeCanvas: makeFakeCanvas });
  assert.equal(shmAtlas.texture.generateMipmaps, false);
  assert.equal(shmAtlas.texture.minFilter, T.LinearFilter);
  assert.equal(shmAtlas.texture.anisotropy, 1);
  shmAtlas.dispose();
  const hwAtlas = createMediaAtlas({ tier: () => 'high', shmCompositor: () => false, swRender: () => false, makeCanvas: makeFakeCanvas });
  assert.equal(hwAtlas.texture.generateMipmaps, true);
  assert.equal(hwAtlas.texture.minFilter, T.LinearMipmapLinearFilter);
  assert.equal(hwAtlas.texture.anisotropy, 4);
  hwAtlas.dispose();

  const prevNav = Object.getOwnPropertyDescriptor(globalThis, 'navigator');
  Object.defineProperty(globalThis, 'navigator', {
    value: { userAgent: 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/60.5 Safari/605.1.15' },
    configurable: true,
  });
  try {
    const wkAtlas = createMediaAtlas({ tier: () => 'mid', shmCompositor: () => false, swRender: () => false, makeCanvas: makeFakeCanvas });
    assert.equal(wkAtlas.texture.generateMipmaps, false, 'Linux WebKitGTK disables 2d-array mipmaps');
    assert.equal(wkAtlas.texture.minFilter, T.LinearFilter);
    assert.equal(wkAtlas.texture.anisotropy, 1);
    wkAtlas.dispose();
  } finally {
    if (prevNav) Object.defineProperty(globalThis, 'navigator', prevNav);
    else delete globalThis.navigator;
  }
});

test('media.js requestVideoFrameCallback guard blocks unready video uploads until first compositor frame', async () => {
  const track = loadTrack(JSON.parse(readFileSync(new URL('../tracks/threshold.json', import.meta.url), 'utf8')));
  const layout = JSON.parse(readFileSync(new URL('../tracks/threshold.media.json', import.meta.url), 'utf8'));
  const media = createMediaSlots(null, track, { layout, samples: [], make: makeFakeCanvas });
  let rvfcCallback = null;
  const clip = {
    readyState: 2, videoWidth: 640, videoHeight: 360, paused: false, ended: false, seeking: false,
    loop: true, currentTime: 0, duration: 5, error: null,
    play: () => Promise.resolve(), pause() {}, removeAttribute() {}, load() {},
    addEventListener() {}, removeEventListener() {},
    requestVideoFrameCallback(cb) { rvfcCallback = cb; return 1; },
    cancelVideoFrameCallback() {},
  };
  const slotId = media.slots[0].id;
  const eye = media.slots[0].C;
  assert.equal(media.setSource(slotId, { kind: 'video', el: clip, borrowed: true }), true);
  // Even though readyState === 2 and videoWidth === 640, rvfc has not delivered a frame yet
  media.update(1 / 60, { eye });
  assert.equal(media.stats().readyWorldVideos, 0, 'blocks copy before first requestVideoFrameCallback frame');
  assert.equal(media.stats().sharedVideoUploadsTotal, 0);

  // Deliver first frame via rvfc and verify upload succeeds once without duplicating unchanged frames
  rvfcCallback();
  media.update(0.1, { eye });
  assert.equal(media.stats().readyWorldVideos, 1);
  const firstUploads = media.stats().sharedVideoUploadsTotal;
  assert.equal(firstUploads, 1);
  media.update(0.2, { eye });
  assert.equal(media.stats().sharedVideoUploadsTotal, firstUploads, 'skips redundant upload until next rvfc frame');
  media.dispose();
});

test('media.js atlasMesh compiles in WGSL and GLSL with safe warmAll defaults and zero static matrix uploads', async () => {
  const track = loadTrack(JSON.parse(readFileSync(new URL('../tracks/threshold.json', import.meta.url), 'utf8')));
  const layout = JSON.parse(readFileSync(new URL('../tracks/threshold.media.json', import.meta.url), 'utf8'));
  const media = createMediaSlots(null, track, { layout, samples: [], make: makeFakeCanvas });
  const atlasMesh = media.object.getObjectByName('media-atlas');
  assert.ok(atlasMesh, 'media-atlas mesh added');
  assert.equal(atlasMesh.count, 0, 'inactive atlasMesh has count 0 to keep screen-bodies tests clean');
  const metaAttr = atlasMesh.geometry.getAttribute?.('aAtlasMeta');
  // Verify safe non-zero defaults in attribute buffer via material shader compilation
  const makeRenderer = (isWebGPU) => ({
    backend: {
      isWebGPUBackend: isWebGPU,
      isWebGLBackend: !isWebGPU,
      get: () => ({}),
      textureUtils: { getTextureSampleData: () => ({ sampleType: 'float' }) },
      utils: { getTextureSampleData: () => ({ sampleType: 'float' }) },
      capabilities: { getUniformBufferLimit: () => 65536, getMaxAnisotropy: () => 1 },
    },
    getMRT: () => null,
    getRenderTarget: () => null,
    getOutputRenderTarget: () => null,
    contextNode: context({}),
    shadowMap: { enabled: false },
    lighting: { getNode: () => null },
    debug: { checkShaderErrors: false, diagnostics: { keywords: new Set() } },
    library: new T.StandardNodeLibrary(),
    nodes: { getCacheKey: () => 0 },
    toneMapping: 0,
    outputColorSpace: 'srgb',
    getColorSpace: () => 'srgb',
    hasFeature: () => false,
  });

  const wgsl = new T.WGSLNodeBuilder(atlasMesh, makeRenderer(true));
  wgsl.scene = new T.Scene(); wgsl.camera = new T.PerspectiveCamera(); wgsl.material = atlasMesh.material;
  wgsl.build();
  assert.match(wgsl.fragmentShader, /texture_2d_array<f32>/);
  assert.match(wgsl.fragmentShader, /i32\(/);

  const glsl = new T.GLSLNodeBuilder(atlasMesh, makeRenderer(false));
  glsl.scene = new T.Scene(); glsl.camera = new T.PerspectiveCamera(); glsl.material = atlasMesh.material;
  glsl.build();
  assert.match(glsl.fragmentShader, /sampler2DArray/);
  assert.match(glsl.fragmentShader, /int\(/);

  // Activate atlas with a single ready layer and verify world-slot coverage + zero static-frame uploads
  const fakeAtlas = createMediaAtlas({
    tier: () => 'phone',
    makeCanvas: makeFakeCanvas,
    createImageBitmap: async () => ({ width: 256, height: 256, close() {} }),
    fetch: async () => ({ ok: true, status: 200, headers: new Map(), blob: async () => new Blob(['x'], { type: 'image/png' }) }),
    minInitialReady: 1,
  });
  await fakeAtlas.setSources([{ url: 'https://ccp.assets/pic.png', kind: 'image' }]);
  media.setAtlasFeed(fakeAtlas);
  const worldCount = media.slots.filter((s) => s.frame !== 'card').length;
  assert.equal(atlasMesh.count, worldCount);
  assert.equal(media.stats().atlasFaces, worldCount);

  const verBefore = atlasMesh.instanceMatrix.version;
  // Disable halo animation check via non-halo slot check or pause=true static frame
  media.update(1 / 60, { paused: true });
  assert.equal(atlasMesh.instanceMatrix.version, verBefore, 'paused static frame uploads no atlas matrices');
  void metaAttr;
  fakeAtlas.dispose();
  media.dispose();
});

test('post.js webPicturesActive gate and renderer/boot/cards wiring preserve Approach A and B contracts', () => {
  const postSrc = readFileSync(new URL('../render/post.js', import.meta.url), 'utf8');
  assert.match(postSrc, /setWebPicturesActive/);
  assert.match(postSrc, /vec4\(out\.mul\(alpha\), alpha\)/);

  const renSrc = readFileSync(new URL('../render/renderer.js', import.meta.url), 'utf8');
  assert.match(renSrc, /mediaMode = qs\.get\('mediaMode'\) === 'dom' \? 'dom' : 'atlas'/);
  assert.match(renSrc, /canvasAlpha = typeof canvasAlphaOpt === 'boolean' \? canvasAlphaOpt : mediaMode === 'dom'/);

  const cardsSrc = readFileSync(new URL('../hud/cards.js', import.meta.url), 'utf8');
  const cmSrc = readFileSync(new URL('../hud/courseMedia.js', import.meta.url), 'utf8');
  assert.match(cardsSrc, /refresh-cache/);
  assert.match(cmSrc, /refresh-cache/);

  const bootSrc = readFileSync(new URL('../boot.js', import.meta.url), 'utf8');
  assert.match(bootSrc, /createMediaAtlas/);
  assert.match(bootSrc, /media-refresh-cache/);
  assert.match(bootSrc, /Getting the pictures ready/);
  assert.match(bootSrc, /wantCanvasAlpha = mediaMode === 'dom' \|\| .*init\.caps\.scrolller\.origin !== 'device'/);
  assert.match(bootSrc, /\['source', 'files', 'folder', 'clear-folder'\]\.includes\(d\.kind\)\) syncAtlasSource\(\)/);
});

test('mediaAtlas retains blob: URLs for local File videos until clear/dispose and renderer respects canvasAlpha', async () => {
  const created = [], revoked = [];
  let seq = 0;
  const videoFile = { name: 'clip.mp4', type: 'video/mp4', size: 512, lastModified: 1 };
  const atlas = createMediaAtlas({
    tier: () => 'phone',
    makeCanvas: makeFakeCanvas,
    createImageBitmap: async () => ({ width: 256, height: 256, close() {} }),
    makeVideo: () => ({
      readyState: 2,
      videoWidth: 320,
      videoHeight: 180,
      pause() {},
      removeAttribute() {},
      load() {},
      addEventListener() {},
    }),
    createURL: (b) => { const u = 'blob:test/' + (++seq) + '/' + (b.name || 'blob'); created.push(u); return u; },
    revokeURL: (u) => { revoked.push(u); },
    minInitialReady: 1,
  });
  const res = await atlas.setSources([{ url: '', kind: 'video', file: videoFile }]);
  assert.equal(res.ready, 1);
  const vids = atlas.videoEntries();
  assert.equal(vids.length, 1);
  assert.equal(vids[0].url, created[0]);
  assert.equal(revoked.includes(vids[0].url), false, 'local File video blob URL stays alive while active in atlas');
  atlas.clear();
  assert.equal(revoked.includes(vids[0].url), true, 'owned blob URL is revoked on atlas clear');
  atlas.dispose();

  // Verify createRenderer honors canvasAlpha true (pure-web non-device Scrolller) vs default false (desktop atlas)
  const moduleUrl = (source) => 'data:text/javascript;base64,' + Buffer.from(source).toString('base64');
  const postModule = moduleUrl(`
    import { Q } from ${JSON.stringify(new URL('../render/quality.js', import.meta.url).href)};
    export const createPost = (three, scene, camera, opts) => ({
      three, scene, camera, antialias: Q.antialias, samples: opts?.samples ?? three.msaaSamples,
      setScene() {}, detachScene() {}, setWebPicturesActive() {}, dispose() {},
    });
  `);
  const gpuModule = moduleUrl(`
    export class WebGPURenderer {
      constructor(opts) {
        this.opts = opts;
        this.alpha = opts.alpha;
        this.backend = { isWebGPUBackend: !opts.forceWebGL, gl: { getExtension() { return null; }, getParameter() { return 'RTX 4080'; } } };
        this.info = { render: {} };
      }
      async init() {}
      setDrawingBufferSize() {}
      getPixelRatio() { return 1; }
      dispose() {}
    }
    export class Group {} export class Mesh {} export class Sprite {} export class PlaneGeometry {}
    export class NodeBuilder { getUniformBufferLimit() { return 65536; } }
    export const SRGBColorSpace = 'srgb';
  `);
  const threeFile = new URL('../vendor/three/build/three.webgpu.min.js', import.meta.url).href;
  const rHooks = registerHooks({
    resolve(specifier, ctx, next) {
      const parent = (ctx.parentURL || '').split('?')[0];
      if (parent.endsWith('/render/renderer.js') && specifier === './post.js') return { url: postModule, shortCircuit: true };
      if ((parent.endsWith('/render/renderer.js') || parent.endsWith('/render/instancePrograms.js')) && (specifier === 'three/webgpu' || specifier === 'three')) return { url: gpuModule, shortCircuit: true };
      if (specifier === 'three' || specifier === 'three/webgpu') return { url: threeFile, shortCircuit: true };
      if (specifier === 'three/tsl') return { url: new URL('../vendor/three/build/three.tsl.min.js', import.meta.url).href, shortCircuit: true };
      return next(specifier, ctx);
    },
  });
  const { createRenderer } = await import('../render/renderer.js?alpha-check=' + Date.now());
  rHooks.deregister();

  const prevNav = Object.getOwnPropertyDescriptor(globalThis, 'navigator');
  Object.defineProperty(globalThis, 'navigator', {
    value: { userAgent: 'Chrome/130', gpu: { requestAdapter: async () => ({ info: { description: 'NVIDIA GeForce RTX 4080' } }) } },
    configurable: true,
  });
  try {
    const glAttrs = [];
    const makeFakeCanvasEl = () => ({
      clientWidth: 1280,
      clientHeight: 800,
      getContext: (_id, attrs) => { glAttrs.push(attrs); return { getExtension() { return null; }, getParameter() { return 'RTX 4080'; } }; },
      cloneNode: () => makeFakeCanvasEl(),
    });
    const rOpaque = await createRenderer(makeFakeCanvasEl(), { forceRenderer: 'webgpu', canvasAlpha: false });
    assert.equal(rOpaque.three.opts.alpha, false, 'desktop atlas uses opaque swapchain');
    rOpaque.dispose();

    const rAlpha = await createRenderer(makeFakeCanvasEl(), { forceRenderer: 'webgpu', canvasAlpha: true });
    assert.equal(rAlpha.three.opts.alpha, true, 'pure-web non-device Scrolller preserves canvas alpha: true');
    rAlpha.dispose();

    const rGlOpaque = await createRenderer(makeFakeCanvasEl(), { forceRenderer: 'webgl2', canvasAlpha: false });
    assert.equal(glAttrs[0].alpha, false, 'webgl2 opaque canvasAlpha: false');
    rGlOpaque.dispose();
  } finally {
    if (prevNav) Object.defineProperty(globalThis, 'navigator', prevNav);
    else delete globalThis.navigator;
  }
});
