import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { registerHooks } from 'node:module';
import vm from 'node:vm';

const WEBGL_BUILD = new URL('../../vendor/three/three.module.min.js', import.meta.url).href;
const OMGGIF_BUILD = new URL('../vendor/omggif/omggif.module.js', import.meta.url).href;
const hooks = registerHooks({
  resolve(specifier, context, next) {
    if (specifier === 'three') return { url: WEBGL_BUILD, shortCircuit: true };
    if (specifier === '/dtrh/vendor/omggif/omggif.module.js') return { url: OMGGIF_BUILD, shortCircuit: true };
    return next(specifier, context);
  },
});

const THREE = await import('three');
const { createPixelizer, CRISP_LAYER } = await import('../race/pixel.js');
hooks.deregister();

function makeTestGifBytes(delaysCs) {
  const bytes = [];
  const push = (...vals) => bytes.push(...vals);
  const push16 = (v) => push(v & 0xff, (v >> 8) & 0xff);
  push(0x47, 0x49, 0x46, 0x38, 0x39, 0x61);
  push16(2); push16(2);
  push(0x80, 0x00, 0x00);
  push(255, 0, 0, 0, 255, 0);
  push(0x21, 0xff, 0x0b);
  for (const c of 'NETSCAPE2.0') push(c.charCodeAt(0));
  push(0x03, 0x01, 0x00, 0x00, 0x00);
  for (const cs of delaysCs) {
    push(0x21, 0xf9, 0x04, 0x04);
    push16(cs);
    push(0x00, 0x00);
    push(0x2c); push16(0); push16(0); push16(2); push16(2); push(0x00);
    push(0x02, 0x03, 0x04, 0x00, 0x05, 0x00);
  }
  push(0x3b);
  return new Uint8Array(bytes).buffer;
}

test('gifWorker normalizes <= 1 cs delays to 100 ms and preserves total duration across strided frames', async () => {
  const posted = [];
  const prevSelf = Object.getOwnPropertyDescriptor(globalThis, 'self');
  const prevOffscreen = globalThis.OffscreenCanvas;
  const prevImageData = globalThis.ImageData;
  const prevCreateBitmap = globalThis.createImageBitmap;
  const prevNav = Object.getOwnPropertyDescriptor(globalThis, 'navigator');

  const doneFor = new Map();
  const fakeSelf = {
    postMessage(msg) {
      posted.push(msg);
      if (msg && (msg.done || msg.error)) doneFor.get(msg.id)?.();
    },
  };
  const runJob = (data) => new Promise((resolve) => {
    doneFor.set(data.id, resolve);
    fakeSelf.onmessage({ data });
  });
  Object.defineProperty(globalThis, 'self', { configurable: true, value: fakeSelf });
  globalThis.OffscreenCanvas = class {
    constructor(w, h) { this.width = w; this.height = h; }
    getContext() { return { putImageData() {}, clearRect() {}, drawImage() {} }; }
  };
  globalThis.ImageData = class { constructor(data, w, h) { this.data = data; this.width = w; this.height = h; } };
  globalThis.createImageBitmap = async () => ({ close() {} });

  const workerHook = registerHooks({
    resolve(specifier, context, next) {
      if (specifier === '/dtrh/vendor/omggif/omggif.module.js') return { url: OMGGIF_BUILD, shortCircuit: true };
      return next(specifier, context);
    },
  });
  try {
    await import('../engine/gifWorker.js');
    // 4 frames: [1 cs (10 ms -> 100 ms), 5 cs (50 ms), 1 cs (100 ms), 5 cs (50 ms)] = 300 ms total, strided to maxFrames=2
    await runJob({ id: 7, buf: makeTestGifBytes([1, 5, 1, 5]), maxDim: 64, maxFrames: 2 });
    const frames = posted.filter((m) => m.id === 7 && m.frame).map((m) => m.frame);
    assert.equal(frames.length, 2);
    assert.deepEqual(frames.map((f) => f.durMs), [150, 150]);
    assert.equal(frames.reduce((s, f) => s + f.durMs, 0), 300);
    assert.ok(posted.some((m) => m.id === 7 && m.done));

    // Trailing long-hold frame after last sampled index must be folded into the last frame (2500 ms total)
    await runJob({ id: 8, buf: makeTestGifBytes([10, 10, 10, 10, 10, 200]), maxDim: 64, maxFrames: 3 });
    const longFrames = posted.filter((m) => m.id === 8 && m.frame).map((m) => m.frame);
    assert.equal(longFrames.length, 3);
    assert.deepEqual(longFrames.map((f) => f.durMs), [200, 200, 2100]);
    assert.equal(longFrames.reduce((s, f) => s + f.durMs, 0), 2500);
    assert.ok(posted.some((m) => m.id === 8 && m.done));
  } finally {
    workerHook.deregister();
    if (prevSelf) Object.defineProperty(globalThis, 'self', prevSelf);
    else delete globalThis.self;
    if (prevOffscreen === undefined) delete globalThis.OffscreenCanvas; else globalThis.OffscreenCanvas = prevOffscreen;
    if (prevImageData === undefined) delete globalThis.ImageData; else globalThis.ImageData = prevImageData;
    if (prevCreateBitmap === undefined) delete globalThis.createImageBitmap; else globalThis.createImageBitmap = prevCreateBitmap;
    if (prevNav) Object.defineProperty(globalThis, 'navigator', prevNav);
  }
});

test('spawner fallback decoder uses <= 1 -> 100 ms normalization and folds trailing frames into last durMs', async () => {
  const spawner = readFileSync(new URL('../engine/spawner.js', import.meta.url), 'utf8');
  assert.match(spawner, /info\.delay <= 1 \? 100 : info\.delay \* 10/);
  assert.match(spawner, /anim\.frames\[anim\.frames\.length - 1\]\.durMs \+= frameDur/);

  // Execute the real spawner prefetchGifJS loop on [10, 10, 10, 10, 10, 200] cs with maxFrames = 3
  const start = spawner.indexOf('  async function prefetchGifJS(buf) {');
  const end = spawner.indexOf('\n  // Pick the gif decode strategy:', start);
  assert.ok(start > 0 && end > start, 'expected prefetchGifJS in spawner.js');

  const { GifReader } = await import(OMGGIF_BUILD);
  const ctx = {
    B: { gifMaxFrames: 3, gifMaxDim: 64 },
    THREE: {
      CanvasTexture: class { constructor(c) { this.image = c; } dispose() {} },
      SRGBColorSpace: 'srgb',
      LinearFilter: 1006,
    },
    loadGifReader: async () => GifReader,
    preUpload() {},
    createImageBitmap: async () => ({ close() {} }),
    ImageData: class { constructor(data, w, h) { this.data = data; this.width = w; this.height = h; } },
    document: {
      createElement() {
        return {
          width: 0, height: 0,
          getContext: () => ({ putImageData() {}, clearRect() {}, drawImage() {} }),
        };
      },
    },
    performance,
    setTimeout,
  };
  const item = await vm.runInNewContext(spawner.slice(start, end) + '\nprefetchGifJS(buf);', {
    ...ctx,
    buf: makeTestGifBytes([10, 10, 10, 10, 10, 200]),
  });
  assert.ok(item && item.anim);
  while (!item.anim.complete) await new Promise((r) => setTimeout(r, 5));
  assert.deepEqual(Array.from(item.anim.frames, (f) => f.durMs), [200, 200, 2100]);
  assert.equal(item.anim.frames.reduce((s, f) => s + f.durMs, 0), 2500);
  item.dispose();
});

test('pixelizer uses LinearSRGBColorSpace RT and skips DataArrayTexture, uAtlas, uMirrorTex and CRISP_MASK', () => {
  const prevWin = globalThis.window;
  globalThis.window = { devicePixelRatio: 1, matchMedia: () => ({ matches: false }) };
  let lastRt = null;
  const renderer = {
    capabilities: { isWebGL2: true },
    extensions: { has: () => true },
    info: { render: { calls: 0, triangles: 0 } },
    setPixelRatio() {},
    setSize() {},
    setRenderTarget(rt) { if (rt) lastRt = rt; },
    render() {},
    getPixelRatio: () => 1,
  };
  try {
    const px = createPixelizer({ renderer, canvas: null, block: 4 });
    px.resize(320, 240);
    const scene = new THREE.Scene();
    const worldTex = new THREE.DataTexture(new Uint8Array([255, 0, 0, 255]), 1, 1);
    worldTex.minFilter = THREE.LinearFilter;
    worldTex.magFilter = THREE.LinearFilter;
    const atlasTex = new THREE.DataArrayTexture(new Uint8Array(16), 2, 2, 1);
    atlasTex.minFilter = THREE.LinearFilter;
    atlasTex.magFilter = THREE.LinearFilter;
    const mirrorTex = new THREE.DataTexture(new Uint8Array([0, 255, 0, 255]), 1, 1);
    mirrorTex.minFilter = THREE.LinearFilter;
    mirrorTex.magFilter = THREE.LinearFilter;
    const worldMat = new THREE.ShaderMaterial({
      uniforms: { uMap: { value: worldTex }, uAtlas: { value: atlasTex }, uMirrorTex: { value: mirrorTex } },
    });
    const worldMesh = new THREE.Mesh(new THREE.BoxGeometry(1, 1, 1), worldMat);
    worldMesh.layers.set(0);
    const crispTex = new THREE.DataTexture(new Uint8Array([0, 0, 255, 255]), 1, 1);
    crispTex.minFilter = THREE.LinearFilter;
    crispTex.magFilter = THREE.LinearFilter;
    const crispMesh = new THREE.Mesh(new THREE.PlaneGeometry(1, 1), new THREE.MeshBasicMaterial({ map: crispTex }));
    crispMesh.layers.set(CRISP_LAYER);
    scene.add(worldMesh, crispMesh);

    px.render(scene, new THREE.PerspectiveCamera());
    assert.ok(lastRt, 'render target allocated');
    assert.equal(lastRt.texture.colorSpace, THREE.LinearSRGBColorSpace);

    px.retexture(scene);
    assert.equal(worldMat.uniforms.uMap.value.minFilter, THREE.NearestFilter);
    assert.equal(worldMat.uniforms.uAtlas.value.minFilter, THREE.LinearFilter);
    assert.equal(worldMat.uniforms.uMirrorTex.value.minFilter, THREE.LinearFilter);
    assert.equal(crispTex.minFilter, THREE.LinearFilter);
    px.dispose();
  } finally {
    if (prevWin === undefined) delete globalThis.window; else globalThis.window = prevWin;
  }
});

test('wallPosters bypasses GLSL3 DataArrayTexture atlas on Linux WebKitGTK', () => {
  const src = readFileSync(new URL('../engine/wallPosters.js', import.meta.url), 'utf8');
  assert.match(src, /const canAtlas = !isLinuxWebKit &&/);
});
