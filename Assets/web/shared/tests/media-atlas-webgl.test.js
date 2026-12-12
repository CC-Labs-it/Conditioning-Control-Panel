import { test } from 'node:test';
import assert from 'node:assert/strict';
import { registerHooks } from 'node:module';

// The WebGL page's importmap: bare 'three' is the WebGL build. (Racing Thoughts' WebGPU side is covered by
// glassroad/tests/media-atlas.test.mjs through its render/mediaAtlas.js door.)
const WEBGL_BUILD = new URL('../../vendor/three/three.module.min.js', import.meta.url).href;
const hooks = registerHooks({
  resolve(specifier, context, next) {
    return specifier === 'three' ? { url: WEBGL_BUILD, shortCircuit: true } : next(specifier, context);
  },
});
const THREE = await import('three');
const { createMediaAtlas, deriveMediaAtlasUrl, deriveRaceAtlasUrl, isScrolllerMediaUrl, MEDIA_ATLAS_ROUTE, RACE_ATLAS_ROUTE, SCROLLLER_CREDIT_MARK } = await import('../mediaAtlas.js');
hooks.deregister();

test('deriveMediaAtlasUrl targets /ccp.media-atlas/ and keeps the Racing Thoughts alias', () => {
  assert.equal(MEDIA_ATLAS_ROUTE, '/ccp.media-atlas/');
  assert.equal(RACE_ATLAS_ROUTE, '/ccp.race-atlas/');
  assert.equal(deriveMediaAtlasUrl('https://ccp.assets/images/a%20b.gif', 512), 'https://ccp.assets/ccp.media-atlas/assets/images/a%20b.gif?px=512');
  assert.equal(deriveMediaAtlasUrl('http://127.0.0.1:8123/ccp.race-folder/4/p.png?ccp_t=x y', 300), 'http://127.0.0.1:8123/ccp.media-atlas/folder/4/p.png?px=256&ccp_t=x%20y');
  assert.equal(deriveMediaAtlasUrl('http://127.0.0.1:8123/ccp.tc-folder/2/p.gif?ccp_t=abc', 256), 'http://127.0.0.1:8123/ccp.media-atlas/tc-folder/2/p.gif?px=256&ccp_t=abc');
  assert.equal(deriveMediaAtlasUrl('https://ccp.assets/ccp.tc-folder/2/p.gif', 512), 'https://ccp.assets/ccp.media-atlas/tc-folder/2/p.gif?px=512');
  assert.equal(deriveMediaAtlasUrl('https://ccp.assets/ccp.race-scrolller/item.jpg', 256), 'https://ccp.assets/ccp.media-atlas/scrolller/item.jpg?px=256');
  assert.equal(deriveMediaAtlasUrl('http://127.0.0.1:8123/ccp.assets/x.mp4', 256, { route: 'ccp.race-atlas' }), 'http://127.0.0.1:8123/ccp.race-atlas/assets/x.mp4?px=256');
  assert.equal(deriveRaceAtlasUrl('https://ccp.assets/x.webp', 128), 'https://ccp.assets/ccp.race-atlas/assets/x.webp?px=128');
  for (const raw of ['blob:https://ccp.game/1', 'data:image/png;base64,AA', 'https://images.scrolller.com/a.jpg', 'https://ccp.assets/', '', null]) {
    assert.equal(deriveMediaAtlasUrl(raw, 256), null, String(raw));
  }
});

test('on the WebGL build the atlas is a WebGL DataArrayTexture: hardware mipmaps on a GPU, none on shm or software', () => {
  const hw = createMediaAtlas({ tier: 'high', document: null });
  assert.ok(hw.texture instanceof THREE.DataArrayTexture, 'the texture class comes from the page build');
  assert.equal(hw.texture.generateMipmaps, true);
  assert.equal(hw.texture.minFilter, THREE.LinearMipmapLinearFilter);
  assert.equal(hw.texture.anisotropy, 4);
  assert.equal(hw.texture.colorSpace, THREE.SRGBColorSpace);
  assert.equal(hw.texture.flipY, false);
  assert.equal(hw.texture.layerUpdates.size, 0, 'the first upload is the whole allocation');
  hw.dispose();
  for (const flags of [{ shmCompositor: true }, { swRender: true }]) {
    const lite = createMediaAtlas({ tier: 'high', document: null, ...flags });
    assert.equal(lite.texture.generateMipmaps, false, JSON.stringify(flags));
    assert.equal(lite.texture.minFilter, THREE.LinearFilter);
    assert.equal(lite.texture.anisotropy, 1);
    lite.dispose();
  }
});

test('createMediaAtlas fetches pre-decoded tiles on its atlasRoute and falls back to client decode on a 404', async () => {
  const asked = [];
  const atlas = createMediaAtlas({
    tier: 'mid', document: null, timeoutMs: 50,
    fetch: async (url) => { asked.push(String(url)); return { ok: false, status: 404, headers: new Map(), blob: async () => new Blob([]) }; },
    createImageBitmap: async () => { throw new Error('no decoder in node'); },
    ImageDecoder: undefined,
  });
  await atlas.setSources([{ url: 'https://ccp.assets/pics/a.png', kind: 'image' }]).catch(() => {});
  assert.ok(asked.some(u => u.startsWith('https://ccp.assets/ccp.media-atlas/assets/pics/a.png?px=')), asked.join(' '));
  assert.ok(asked.includes('https://ccp.assets/pics/a.png'), 'the raw url is the fallback');
  atlas.dispose();
});

function fakeCanvasFactory(w = 256, h = 256) {
  const rgba = new Uint8ClampedArray(w * h * 4);
  for (let i = 0; i < rgba.length; i += 4) {
    rgba[i] = 240; rgba[i + 1] = 20; rgba[i + 2] = 60; rgba[i + 3] = 255;
  }
  return (cw = w, ch = h) => ({
    width: cw,
    height: ch,
    getContext: () => ({
      fillStyle: '',
      fillRect() {},
      drawImage() {},
      getImageData: (_x, _y, gw, gh) => ({ data: gw === w && gh === h ? rgba : new Uint8ClampedArray(gw * gh * 4).fill(200) }),
    }),
  });
}

test('mediaAtlas preserves sub-4 fractional X-Atlas-Fps, normalizes 10ms ImageDecoder frames, and honors Linux WebKit UA', async () => {
  const makeCanvas = fakeCanvasFactory(256, 256);
  const atlas = createMediaAtlas({
    tier: 'mid',
    document: null,
    makeCanvas,
    createImageBitmap: async () => ({ width: 256, height: 256, close() {} }),
    fetch: async () => ({
      ok: true,
      status: 200,
      headers: new Map([
        ['x-atlas-frames', '4'],
        ['x-atlas-cols', '4'],
        ['x-atlas-fps', '0.667'],
        ['x-atlas-aspect', '1'],
      ]),
      blob: async () => new Blob([new Uint8Array([1, 2, 3])]),
    }),
  });
  await atlas.setSources([{ url: 'https://ccp.assets/pics/slow.gif', kind: 'image' }]);
  assert.equal(atlas.ready, true);
  assert.equal(atlas.slotBinding(0).fps, 0.667);
  atlas.dispose();

  // ImageDecoder path: <= 10 ms (10000 us) frames normalize to 100 ms (10 fps), not 15 fps
  class FakeImageDecoder {
    constructor() { this.tracks = { ready: Promise.resolve(), selectedTrack: { frameCount: 2 } }; }
    async decode() { return { image: { displayWidth: 64, displayHeight: 64, duration: 10000, close() {} } }; }
    close() {}
  }
  const gifAtlas = createMediaAtlas({
    tier: 'mid',
    document: null,
    makeCanvas,
    ImageDecoder: FakeImageDecoder,
    fetch: async (url) => String(url).includes('/ccp.media-atlas/')
      ? { ok: false, status: 404, headers: new Map(), blob: async () => new Blob([]) }
      : { ok: true, status: 200, headers: new Map(), blob: async () => new Blob([new Uint8Array([1, 2, 3])], { type: 'image/gif' }) },
  });
  await gifAtlas.setSources([{ url: 'https://ccp.assets/pics/fast.gif', kind: 'image' }]);
  assert.equal(gifAtlas.ready, true);
  assert.equal(gifAtlas.slotBinding(0).fps, 10);
  gifAtlas.dispose();

  // Linux WebKitGTK UA triggers shmCompositor mipmap bypass even when shmCompositor option is omitted
  const prevNav = Object.getOwnPropertyDescriptor(globalThis, 'navigator');
  Object.defineProperty(globalThis, 'navigator', {
    configurable: true,
    value: { userAgent: 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/605.1.15 (KHTML, like Gecko)' },
  });
  try {
    const wk = createMediaAtlas({ tier: 'high', document: null });
    assert.equal(wk.texture.generateMipmaps, false);
    assert.equal(wk.texture.minFilter, THREE.LinearFilter);
    assert.equal(wk.tilePx, 256);
    wk.dispose();
  } finally {
    if (prevNav) Object.defineProperty(globalThis, 'navigator', prevNav);
    else delete globalThis.navigator;
  }
});

test('isScrolllerMediaUrl identifies Scrolller sources and fallback decode bakes via Scrolller strip only on Scrolller tiles', async () => {
  assert.equal(SCROLLLER_CREDIT_MARK, 'via Scrolller');
  for (const url of [
    'https://images.scrolller.com/abc/pic.jpg',
    'http://127.0.0.1:8123/scrolller-media/~tok/images/a.jpg',
    'http://127.0.0.1:8123/ccp.assets/.temp/ccp_temp_remote_1234.jpg',
    'http://127.0.0.1:8123/ccp.race-scrolller/item.jpg',
    'http://127.0.0.1:8123/ccp.media-atlas/scrolller/item.jpg?px=256',
  ]) {
    assert.equal(isScrolllerMediaUrl(url), true, url);
  }
  for (const url of [
    'http://127.0.0.1:8123/ccp.assets/images/mine.jpg',
    'http://127.0.0.1:8123/ccp.race-folder/1/mine.png',
    'http://127.0.0.1:8123/ccp.tc-folder/1/mine.gif',
    'blob:https://ccp.game/123',
    '',
  ]) {
    assert.equal(isScrolllerMediaUrl(url), false, url);
  }

  const drawnTexts = [];
  const baseFactory = fakeCanvasFactory(256, 256);
  const makeTrackedCanvas = (w = 256, h = 256) => {
    const c = baseFactory(w, h);
    const origCtx = c.getContext();
    const ctx = {
      ...origCtx,
      fillText(text) { drawnTexts.push(text); },
    };
    return { ...c, getContext: () => ctx };
  };
  const atlas = createMediaAtlas({
    tier: 'mid',
    document: null,
    makeCanvas: makeTrackedCanvas,
    makeImage: () => ({
      naturalWidth: 256,
      naturalHeight: 256,
      set src(_) { queueMicrotask(() => this.onload?.()); },
      removeAttribute() {},
    }),
    createURL: () => 'blob:test/scrolller',
    revokeURL: () => {},
    createImageBitmap: async () => ({ width: 256, height: 256, close() {} }),
    fetch: async (url) => String(url).includes('/ccp.media-atlas/')
      ? { ok: false, status: 404, headers: new Map(), blob: async () => new Blob([]) }
      : { ok: true, status: 200, headers: new Map(), blob: async () => new Blob([new Uint8Array([1, 2, 3])], { type: 'image/png' }) },
    minInitialReady: 2,
  });
  const res = await atlas.setSources([
    { url: 'http://127.0.0.1:8123/ccp.assets/images/local.png', kind: 'image' },
    { url: 'http://127.0.0.1:8123/ccp.assets/.temp/ccp_temp_remote_1.png', kind: 'image' },
  ]);
  assert.equal(res.ready, 2);
  assert.deepEqual(drawnTexts, ['via Scrolller']);
  atlas.dispose();
});
