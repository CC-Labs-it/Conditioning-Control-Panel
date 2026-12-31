// The Expo's picture panes draw from the shared GPU media atlas (shared/mediaAtlas.js). On desktop a Scrolller
// row is byte-cached, so the pane's lease is a blob: URL and the atlas cannot tell from the URL alone that the
// picture is Scrolller's. The Scrolller deal says every Scrolller picture a player sees carries "via Scrolller":
// the row's own credit has to travel with the atlas entry and be baked into the layer. A player's own file never
// gets the strip. No browser: three's WebGL build loads in node and the canvas, image and fetch are fakes.
import test from 'node:test';
import assert from 'node:assert/strict';
import { registerHooks } from 'node:module';

// The page's importmap points bare 'three' at the WebGL build, the same file media-panes.js imports by path.
const WEBGL_BUILD = new URL('../../vendor/three/three.module.min.js', import.meta.url).href;
const hooks = registerHooks({
  resolve(specifier, context, next) {
    return specifier === 'three' ? { url: WEBGL_BUILD, shortCircuit: true } : next(specifier, context);
  },
});
const THREE = await import(WEBGL_BUILD);
const { createExpoMedia } = await import('../ui/expo/media-panes.js');
const { createMediaAtlas } = await import('../../shared/mediaAtlas.js');
hooks.deregister();

const PAGE = 'https://ccp.game/fuzz/index.html';

/** A 2D canvas whose readback is a solid, non-background picture, and that records every text it draws. */
function makeFakeCanvas(texts) {
  return (w = 256, h = 256) => {
    const canvas = {
      width: w,
      height: h,
      getContext: () => ({
        fillStyle: '', font: '', textAlign: '', textBaseline: '',
        fillRect() {},
        drawImage() {},
        fillText(text) { texts.push(String(text)); },
        getImageData: (_x, _y, gw, gh) => {
          const data = new Uint8ClampedArray(gw * gh * 4);
          for (let i = 0; i < data.length; i += 4) { data[i] = 230; data[i + 1] = 40; data[i + 2] = 90; data[i + 3] = 255; }
          return { data };
        },
      }),
    };
    return canvas;
  };
}

class FakeImage {
  constructor() { this.naturalWidth = 256; this.naturalHeight = 256; this.complete = false; }
  set src(_) { queueMicrotask(() => { this.complete = true; this.onload?.(); }); }
  removeAttribute() {}
}

/** Installs the browser globals the atlas defaults read, runs `fn`, then puts everything back. */
async function withBrowserFakes(texts, fn) {
  const makeCanvas = makeFakeCanvas(texts);
  const doc = {
    baseURI: PAGE,
    hidden: false,
    createElement: (tag) => (tag === 'canvas' ? makeCanvas() : null),
  };
  const saved = {};
  const set = (name, value) => {
    saved[name] = Object.getOwnPropertyDescriptor(globalThis, name);
    Object.defineProperty(globalThis, name, { configurable: true, writable: true, value });
  };
  set('document', doc);
  set('Image', FakeImage);
  set('createImageBitmap', async () => ({ width: 256, height: 256, close() {} }));
  set('fetch', async () => ({
    ok: true, status: 200, headers: new Map(),
    blob: async () => new Blob([new Uint8Array([1, 2, 3])], { type: 'image/png' }),
  }));
  try {
    return await fn(doc);
  } finally {
    for (const [name, desc] of Object.entries(saved)) {
      if (desc) Object.defineProperty(globalThis, name, desc);
      else delete globalThis[name];
    }
  }
}

/** Builds one Expo picture pane fed by `rows`, each leased to a blob: URL as the desktop media cache does. */
async function seedExpo(doc, { source, rows }) {
  const queue = rows.slice();
  let leases = 0;
  const pictures = {
    source,
    next: async () => queue.shift() || null,
    dealStill: () => null,
    acquire: async () => ({ url: `blob:https://ccp.game/lease-${++leases}`, release() {} }),
  };
  const ctx = { pictures, gentle: false, reduced: false, paused: false, css() {} };
  const pane = { object: new THREE.Object3D(), width: 1.6, height: 1, offset: 0.01, round: false, twoSided: false, opacity: 1 };
  const dome = { picturePanes: [pane], mediaOccluders: [], inside: true, depth: 1 };
  const expo = createExpoMedia(ctx, { ownerDocument: doc }, new THREE.PerspectiveCamera(), dome, {});
  expo.draw();
  // The seed runs in the background; wait until the pane's atlas mesh is up (or give up after a second).
  for (let i = 0; i < 200 && !pane.object.children.length; i++) await new Promise((r) => setTimeout(r, 5));
  assert.ok(pane.object.children.length > 0, 'the pane built its atlas mesh');
  expo.draw();
  return { expo, pane };
}

test('a blob-leased Scrolller row in the Expo bakes "via Scrolller" into its atlas layer', async () => {
  const texts = [];
  await withBrowserFakes(texts, async (doc) => {
    const { expo, pane } = await seedExpo(doc, {
      source: 'scrolller',
      rows: [{ url: 'https://ccp.game/scrolller-media/~tok/images/a.jpg', credit: 'via Scrolller', kind: 'picture' }],
    });
    assert.equal(pane.object.children[0].visible, true, 'the pane shows its atlas picture');
    assert.ok(texts.includes('via Scrolller'), `the layer carries the credit strip (drew: ${JSON.stringify(texts)})`);
    expo.dispose();
  });
});

test("a player's own file in the Expo gets no Scrolller strip", async () => {
  const texts = [];
  await withBrowserFakes(texts, async (doc) => {
    const { expo } = await seedExpo(doc, {
      source: 'own',
      rows: [{ url: 'blob:https://ccp.game/own-1', credit: null, kind: 'picture' }],
    });
    assert.deepEqual(texts, [], 'no credit on a picture of the player');
    expo.dispose();
  });
});

test('the atlas keeps an entry credit through the still, video poster and layer paths, and never invents one', async () => {
  const texts = [];
  const makeCanvas = makeFakeCanvas(texts);
  const video = () => ({
    readyState: 2, videoWidth: 320, videoHeight: 180, duration: 4,
    pause() {}, load() {}, removeAttribute() {}, addEventListener() {}, removeEventListener() {},
  });
  const atlas = createMediaAtlas({
    tier: 'mid',
    document: null,
    makeCanvas,
    makeVideo: video,
    makeImage: () => new FakeImage(),
    createURL: () => 'blob:test/probe',
    revokeURL: () => {},
    createImageBitmap: async () => ({ width: 256, height: 256, close() {} }),
    fetch: async () => ({
      ok: true, status: 200, headers: new Map(),
      blob: async () => new Blob([new Uint8Array([1, 2, 3])], { type: 'image/png' }),
    }),
    minInitialReady: 4,
    concurrency: 1,
  });
  const res = await atlas.setSources([
    { url: 'blob:https://ccp.game/still', kind: 'image', credit: 'via Scrolller' },
    { url: 'blob:https://ccp.game/clip', kind: 'video', credit: 'via Scrolller' },
    { url: 'blob:https://ccp.game/mine', kind: 'image' },
    { url: 'blob:https://ccp.game/my-clip', kind: 'video', credit: '' },
  ]);
  assert.equal(res.ready, 4);
  assert.equal(texts.filter((t) => t === 'via Scrolller').length, 2, 'one strip for each credited entry, none for the others');
  const videos = atlas.videoEntries();
  assert.equal(videos.find((v) => v.url === 'blob:https://ccp.game/clip')?.credit, 'scrolller', 'a credited clip keeps its live-video credit');
  assert.equal(videos.find((v) => v.url === 'blob:https://ccp.game/my-clip')?.credit, '', 'a clip of the player stays uncredited');
  atlas.dispose();
});
