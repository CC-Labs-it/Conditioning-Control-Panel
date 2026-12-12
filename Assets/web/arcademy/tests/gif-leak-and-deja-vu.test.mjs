import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

import {
  createGifCanvas,
  disposeGifCanvas,
  activeGifCanvasCount,
} from '../../shared/gif-canvas.js';
import { createVetter } from '../provider/vet.js';

const dir = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(dir, '..', rel), 'utf8');

// Minimal valid 2-frame 1x1 GIF89a (20 ms delay per frame).
function twoFrameGifBytes() {
  return new Uint8Array([
    0x47, 0x49, 0x46, 0x38, 0x39, 0x61, // GIF89a
    0x01, 0x00, 0x01, 0x00,             // 1x1
    0x80, 0x00, 0x00,                   // GCT 2 colors
    0xff, 0x00, 0x80, 0x00, 0xff, 0x00, // pink, green
    // Frame 1
    0x21, 0xf9, 0x04, 0x00, 0x02, 0x00, 0x00, 0x00,
    0x2c, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
    0x02, 0x02, 0x44, 0x01, 0x00,
    // Frame 2
    0x21, 0xf9, 0x04, 0x00, 0x02, 0x00, 0x00, 0x00,
    0x2c, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
    0x02, 0x02, 0x4c, 0x01, 0x00,
    0x3b,
  ]);
}

function makeFakeCanvasDoc(gifBytes) {
  const doc = {
    baseURI: 'http://127.0.0.1/arcademy/index.html',
    defaultView: {
      location: { href: 'http://127.0.0.1/arcademy/index.html' },
      fetch: async () => ({
        ok: true,
        arrayBuffer: async () => gifBytes.buffer.slice(gifBytes.byteOffset, gifBytes.byteOffset + gifBytes.byteLength),
      }),
    },
    createElement(tag) {
      if (tag !== 'canvas') return { tagName: tag.toUpperCase(), style: {} };
      const attrs = new Map();
      const listeners = new Map();
      const c = {
        tagName: 'CANVAS',
        width: 0,
        height: 0,
        style: {},
        isConnected: false,
        getAttribute: (k) => attrs.get(k) ?? null,
        setAttribute: (k, v) => attrs.set(k, String(v)),
        removeAttribute: (k) => attrs.delete(k),
        addEventListener: (t, fn) => {
          if (!listeners.has(t)) listeners.set(t, []);
          listeners.get(t).push(fn);
        },
        dispatchEvent: (ev) => {
          for (const fn of listeners.get(ev.type) || []) fn(ev);
          return true;
        },
        remove() { this.isConnected = false; },
        getContext() {
          return {
            createImageData: (w, h) => ({ width: w, height: h, data: new Uint8ClampedArray(w * h * 4) }),
            putImageData() {},
            clearRect() {},
            drawImage() {},
          };
        },
      };
      return c;
    },
  };
  return doc;
}

test('gif-canvas auto-disposes detached canvases on shared tick so removed nodes never leak RAM or tickers', async () => {
  const bytes = twoFrameGifBytes();
  const doc = makeFakeCanvasDoc(bytes);
  const startCount = activeGifCanvasCount();
  const node = createGifCanvas(doc);
  node.isConnected = true;

  try {
    await new Promise((resolve, reject) => {
      node.addEventListener('load', resolve);
      node.addEventListener('error', () => reject(new Error('load failed')));
      node.src = 'http://127.0.0.1/ccp.assets/loop.gif';
    });

    assert.equal(activeGifCanvasCount(), startCount + 1, 'connected animated GIF registers one active ticker');
    assert.ok(node.width > 0 && node.height > 0);

    // Simulate container clearing (e.g. textContent = "") without explicit disposeGifCanvas.
    node.isConnected = false;
    await new Promise((r) => setTimeout(r, 140));

    assert.equal(activeGifCanvasCount(), startCount, 'detached GIF canvas auto-disposes and unregisters ticker');
    assert.equal(node.width, 0, 'display canvas backing store is zeroed on auto-dispose');
    assert.equal(node.height, 0);
  } finally {
    disposeGifCanvas(node);
  }
});

test('all Arcademy games and sustained washes route animated GIFs through gif-canvas instead of raw <img>', () => {
  const files = [
    'games/deja-vu/index.js',
    'games/deja-vu/casino.js',
    'games/anomaly/index.js',
    'games/anomaly/trickster.js',
    'games/composure/index.js',
    'games/echo/index.js',
    'games/lost-and-found/board.js',
    'games/lost-and-found/trickster.js',
    'games/misdirection/index.js',
    'games/sort/index.js',
    'games/sort/wall.js',
    'games/sort/setup.js',
    'games/sort/trickster.js',
    'games/the-deep-end/index.js',
    'games/impulse-control/cameo.js',
    'engine/sustained.js',
  ];
  for (const rel of files) {
    const src = read(rel);
    assert.match(src, /createGifCanvas/, `${rel} uses createGifCanvas for animated images`);
  }
  const dejaVu = read('games/deja-vu/index.js');
  assert.match(dejaVu, /pauseGifCanvas\(node\)/, 'deja-vu pauses hidden face-down gif-canvas cards');
  assert.match(dejaVu, /resumeGifCanvas\(f\)/, 'deja-vu resumes gif-canvas cards when shown');
  assert.match(dejaVu, /disposeGifCanvas\(node\)/, 'deja-vu disposes gif-canvas cards on replace/teardown');

  const provider = read('provider/index.js');
  assert.match(provider, /oldImg\.src = ''/, 'provider warmHeld clears src on eviction');
});

test('provider vetter clears detached Image.src on probe completion to avoid WebKitGTK bitmap retention', async () => {
  const created = [];
  const origImage = globalThis.Image;
  const origDocument = globalThis.document;
  globalThis.document = { createElement: () => ({}) };
  globalThis.Image = class FakeImage {
    constructor() {
      this._src = '';
      this.naturalWidth = 100;
      this.complete = false;
      created.push(this);
    }
    get src() { return this._src; }
    set src(v) {
      this._src = v;
      if (v) {
        this.complete = true;
        queueMicrotask(() => this.onload?.());
      }
    }
  };
  try {
    const vetter = createVetter();
    const res = await vetter.vet([{ url: 'https://cdn.example.test/anim.gif' }]);
    assert.equal(res.ok, 1);
    assert.equal(created.length, 1);
    assert.equal(created[0].src, '', 'probeImage clears src on finish');
  } finally {
    globalThis.Image = origImage;
    globalThis.document = origDocument;
  }
});
