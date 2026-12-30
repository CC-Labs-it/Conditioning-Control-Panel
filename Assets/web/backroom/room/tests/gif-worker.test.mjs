import { test } from 'node:test';
import assert from 'node:assert/strict';
import { GifWriter } from '../../../dtrh/vendor/omggif/omggif.module.js';
import { createGifWorkerRuntime } from '../gif-worker.js';
import { compatibilityDecoder, terminateGifWorkers } from '../image-frames.js';
import { decodedSource } from '../gif-decode.js';
import { MediaLimitError } from '../media-limits.js';

function makeGif(width, height, framesSpec) {
  const palette = [0x000000, 0xff0000, 0x00ff00, 0x0000ff];
  const buf = new Uint8Array(64 * 1024);
  const writer = new GifWriter(buf, width, height, { palette, loop: 0 });
  for (const f of framesSpec) {
    const fw = f.w ?? width, fh = f.h ?? height;
    const pixels = new Uint8Array(fw * fh);
    pixels.fill(f.color ?? 1);
    writer.addFrame(f.x ?? 0, f.y ?? 0, fw, fh, pixels, {
      delay: f.delay ?? 5,
      disposal: f.disposal ?? 0,
      transparent: f.transparent ?? null,
    });
  }
  const len = writer.end();
  return buf.slice(0, len).buffer;
}

function makeCanvasMocks() {
  const bitmaps = [];
  class MockOffscreenCanvas {
    constructor(width, height) {
      this.width = width;
      this.height = height;
      this.pixels = new Uint8ClampedArray(width * height * 4);
      this.drawnFrom = null;
    }
    getContext() {
      const self = this;
      return {
        createImageData(w, h) {
          return { width: w, height: h, data: new Uint8ClampedArray(w * h * 4) };
        },
        putImageData(img) {
          self.pixels = new Uint8ClampedArray(img.data);
        },
        clearRect(x, y, w, h) {
          if (x === 0 && y === 0 && w === self.width && h === self.height) {
            self.pixels.fill(0);
          }
        },
        drawImage(src) {
          self.drawnFrom = src;
          if (src.pixels && src.width === self.width && src.height === self.height) {
            self.pixels = new Uint8ClampedArray(src.pixels);
          } else {
            self.pixels = new Uint8ClampedArray(self.width * self.height * 4);
          }
        },
      };
    }
  }
  async function mockCreateImageBitmap(canvas) {
    const bmp = {
      width: canvas.width,
      height: canvas.height,
      pixels: new Uint8ClampedArray(canvas.pixels),
      closed: false,
      close() { this.closed = true; },
    };
    bitmaps.push(bmp);
    return bmp;
  }
  return { MockOffscreenCanvas, mockCreateImageBitmap, bitmaps };
}

test('gif-worker decodes GIF frames sequentially with disposal 2/3, delays, and maxEdge scaling', async () => {
  const { MockOffscreenCanvas, mockCreateImageBitmap, bitmaps } = makeCanvasMocks();
  const posted = [];
  const runtime = createGifWorkerRuntime({
    postMessage: (msg, transfer) => posted.push({ msg, transfer }),
    OffscreenCanvas: MockOffscreenCanvas,
    createImageBitmap: mockCreateImageBitmap,
  });

  // 4x2 GIF testing disposal 2 (clear) and disposal 3 (restore previous)
  const gifBuf = makeGif(4, 2, [
    { color: 1, delay: 0, disposal: 0 }, // red full frame, delay 0 -> 100ms
    { x: 0, y: 0, w: 2, h: 2, color: 2, delay: 5, disposal: 2 }, // green left half, dispose 2 -> clears left half next
    { x: 2, y: 0, w: 2, h: 2, color: 3, delay: 6, disposal: 3 }, // blue right half, dispose 3 -> restores before frame 2
    { x: 0, y: 0, w: 1, h: 1, color: 1, delay: 4, disposal: 0 }, // should see cleared left half except (0,0) red, and red right half restored
  ]);

  await runtime.onMessage({ type: 'init', id: 1, data: gifBuf, mediaType: 'image/gif', maxEdge: 512 });
  assert.equal(posted[0].msg.ok, true);
  assert.equal(posted[0].msg.frameCount, 4);
  assert.equal(posted[0].msg.outW, 4);
  assert.equal(posted[0].msg.outH, 2);

  await runtime.onMessage({ type: 'decode', id: 1, frameIndex: 0 });
  const f0 = posted[1].msg;
  assert.equal(f0.durationUs, 100_000, 'delay < 20ms normalizes to 100ms');
  assert.deepEqual(Array.from(f0.bitmap.pixels.slice(0, 4)), [255, 0, 0, 255]);
  assert.deepEqual(posted[1].transfer, [f0.bitmap]);

  await runtime.onMessage({ type: 'decode', id: 1, frameIndex: 1 });
  const f1 = posted[2].msg;
  assert.equal(f1.durationUs, 50_000);
  assert.deepEqual(Array.from(f1.bitmap.pixels.slice(0, 4)), [0, 255, 0, 255], 'left pixel is green');
  assert.deepEqual(Array.from(f1.bitmap.pixels.slice(8, 12)), [255, 0, 0, 255], 'right pixel stays red');

  await runtime.onMessage({ type: 'decode', id: 1, frameIndex: 2 });
  const f2 = posted[3].msg;
  assert.deepEqual(Array.from(f2.bitmap.pixels.slice(0, 4)), [0, 0, 0, 0], 'disposal 2 cleared left half');
  assert.deepEqual(Array.from(f2.bitmap.pixels.slice(8, 12)), [0, 0, 255, 255], 'frame 2 drew blue on right half');

  await runtime.onMessage({ type: 'decode', id: 1, frameIndex: 3 });
  const f3 = posted[4].msg;
  assert.deepEqual(Array.from(f3.bitmap.pixels.slice(0, 4)), [255, 0, 0, 255], '(0,0) red');
  assert.deepEqual(Array.from(f3.bitmap.pixels.slice(8, 12)), [255, 0, 0, 255], 'disposal 3 restored red on right half');

  // Non-sequential jump must error
  await runtime.onMessage({ type: 'decode', id: 1, frameIndex: 2 });
  assert.equal(posted[5].msg.type, 'error');

  // Scale down 1000x500 to maxEdge 512 and 384
  const wideGif = makeGif(1000, 500, [{ color: 1, delay: 4 }]);
  await runtime.onMessage({ type: 'init', id: 2, data: wideGif.slice(0), mediaType: 'image/gif', maxEdge: 512 });
  assert.equal(posted[6].msg.outW, 512);
  assert.equal(posted[6].msg.outH, 256);

  await runtime.onMessage({ type: 'init', id: 3, data: wideGif.slice(0), mediaType: 'image/gif', maxEdge: 384 });
  assert.equal(posted[7].msg.outW, 384);
  assert.equal(posted[7].msg.outH, 192);

  runtime.onMessage({ type: 'close', id: 1 });
  runtime.onMessage({ type: 'close', id: 2 });
  runtime.onMessage({ type: 'close', id: 3 });
  assert.equal(runtime.activeJobs, 0);
  assert.equal(bitmaps.length, 4);
});

test('gif-worker enforces pixel budget and rejects oversized frames', async () => {
  const { MockOffscreenCanvas, mockCreateImageBitmap } = makeCanvasMocks();
  const posted = [];
  const runtime = createGifWorkerRuntime({
    postMessage: (msg, transfer) => posted.push({ msg, transfer }),
    OffscreenCanvas: MockOffscreenCanvas,
    createImageBitmap: mockCreateImageBitmap,
  });

  // Valid tiny header bytes patched to 4096x4096
  const badBuf = makeGif(2, 2, [{ color: 1 }]);
  const view = new Uint8Array(badBuf);
  view[6] = 0; view[7] = 16; // 4096
  view[8] = 0; view[9] = 16; // 4096

  await runtime.onMessage({ type: 'init', id: 1, data: badBuf, mediaType: 'image/gif', maxEdge: 512 });
  assert.equal(posted[0].msg.ok, false);
  assert.equal(posted[0].msg.reason, 'budget');
});

test('compatibilityDecoder uses worker, keeps caller buffer intact, attaches VideoFrame props, and cleans up on pagehide', async (t) => {
  const { MockOffscreenCanvas, mockCreateImageBitmap, bitmaps } = makeCanvasMocks();
  const createdWorkers = [];
  const listeners = new Map();
  const prior = Object.fromEntries(
    ['Worker', 'OffscreenCanvas', 'createImageBitmap', 'ImageDecoder', 'fetch', 'location', 'document', 'addEventListener']
      .map((k) => [k, Object.getOwnPropertyDescriptor(globalThis, k)])
  );

  class MockWorker {
    constructor() {
      this.terminated = false;
      this.onmessage = null;
      this.onerror = null;
      this.runtime = createGifWorkerRuntime({
        postMessage: (msg, transfer) => {
          queueMicrotask(() => {
            if (!this.terminated) this.onmessage?.({ data: msg });
            else if (msg.type === 'frame') msg.bitmap?.close?.();
          });
        },
        OffscreenCanvas: MockOffscreenCanvas,
        createImageBitmap: mockCreateImageBitmap,
      });
      createdWorkers.push(this);
    }
    postMessage(msg) {
      if (this.terminated) return;
      queueMicrotask(() => { void this.runtime.onMessage(msg); });
    }
    terminate() {
      this.terminated = true;
      this.runtime.dispose();
    }
  }

  globalThis.Worker = MockWorker;
  globalThis.OffscreenCanvas = MockOffscreenCanvas;
  globalThis.createImageBitmap = mockCreateImageBitmap;
  globalThis.ImageDecoder = undefined;
  globalThis.location = { href: 'https://ccp.game/' };
  globalThis.addEventListener = (type, fn) => {
    if (!listeners.has(type)) listeners.set(type, new Set());
    listeners.get(type).add(fn);
  };
  globalThis.document = {
    createElement: () => ({
      width: 0,
      height: 0,
      getContext: () => ({ drawImage() {}, clearRect() {} }),
    }),
  };

  t.after(() => {
    terminateGifWorkers();
    for (const [k, d] of Object.entries(prior)) {
      if (d) Object.defineProperty(globalThis, k, d);
      else delete globalThis[k];
    }
  });

  const gifBuf = makeGif(800, 400, [
    { color: 1, delay: 4 },
    { color: 2, delay: 5 },
  ]);
  const copyBefore = gifBuf.byteLength;
  globalThis.fetch = async () => new Response(gifBuf, { headers: { 'content-type': 'image/gif' } });

  const dec = await compatibilityDecoder(gifBuf, 'image/gif', { maxEdge: 512 });
  assert.equal(gifBuf.byteLength, copyBefore, 'caller ArrayBuffer must not be detached by worker transfer');
  assert.equal(createdWorkers.length, 1);

  const f0 = await dec.decode({ frameIndex: 0 });
  assert.equal(f0.image.displayWidth, 512);
  assert.equal(f0.image.displayHeight, 256);
  assert.equal(f0.image.duration, 40_000);
  f0.image.close();
  dec.close();

  // Trigger pagehide and verify worker terminates immediately
  for (const fn of listeners.get('pagehide') || []) fn();
  assert.equal(createdWorkers[0].terminated, true);

  // Calling terminateGifWorkers directly (as screens.dispose does) leaves pagehide hook intact for subsequent workers
  terminateGifWorkers();
  const decReopen = await compatibilityDecoder(gifBuf, 'image/gif', { maxEdge: 512 });
  assert.equal(createdWorkers.length, 2);
  for (const fn of listeners.get('pagehide') || []) fn();
  assert.equal(createdWorkers[1].terminated, true);
  decReopen.close();

  // Full decodedSource integration over worker path
  const src = await decodedSource('/anim.gif', { maxEdge: 384 });
  assert.equal(src.canvas.width, 384);
  assert.equal(src.canvas.height, 192);
  assert.equal(src.animated, true);
  src.tick(0, false);
  await new Promise((r) => setTimeout(r, 20));
  assert.equal(src.index, 1);
  src.dispose();
  assert.ok(bitmaps.every((b) => b.closed), 'every transferred ImageBitmap is closed after draw');
});

test('compatibilityDecoder falls back cleanly to main thread when Worker/OffscreenCanvas are absent or fail', async (t) => {
  const prior = Object.fromEntries(
    ['Worker', 'OffscreenCanvas', 'createImageBitmap', 'document']
      .map((k) => [k, Object.getOwnPropertyDescriptor(globalThis, k)])
  );
  const canvasDrawCalls = [];
  globalThis.document = {
    createElement: () => ({
      width: 0,
      height: 0,
      getContext: () => ({
        clearRect() {},
        getImageData: (x, y, w, h) => ({ data: new Uint8ClampedArray(w * h * 4) }),
        putImageData(img) { canvasDrawCalls.push(img.data.length); },
      }),
    }),
  };

  t.after(() => {
    terminateGifWorkers();
    for (const [k, d] of Object.entries(prior)) {
      if (d) Object.defineProperty(globalThis, k, d);
      else delete globalThis[k];
    }
  });

  // 1. Missing Worker / OffscreenCanvas
  globalThis.Worker = undefined;
  globalThis.OffscreenCanvas = undefined;
  globalThis.createImageBitmap = undefined;

  const gifBuf = makeGif(4, 4, [{ color: 1, delay: 4 }, { color: 2, delay: 4 }]);
  const dec1 = await compatibilityDecoder(gifBuf, 'image/gif', { maxEdge: 512 });
  const res1 = await dec1.decode({ frameIndex: 0 });
  assert.equal(res1.image.displayWidth, 4);
  assert.equal(res1.image.displayHeight, 4);
  assert.ok(canvasDrawCalls.length > 0);
  dec1.close();

  // 2. Worker constructor throws -> falls back seamlessly
  globalThis.OffscreenCanvas = class {};
  globalThis.createImageBitmap = async () => ({});
  globalThis.Worker = class { constructor() { throw new Error('CSP blocked module worker'); } };

  const dec2 = await compatibilityDecoder(gifBuf, 'image/gif', { maxEdge: 512 });
  const res2 = await dec2.decode({ frameIndex: 0 });
  assert.equal(res2.image.displayWidth, 4);
  dec2.close();

  // 3. Worker onerror during init -> falls back seamlessly and marks ctor broken
  let attempts = 0;
  globalThis.Worker = class {
    constructor() { attempts++; }
    postMessage() { queueMicrotask(() => this.onerror?.(new Error('load failed'))); }
    terminate() {}
  };
  const dec3 = await compatibilityDecoder(gifBuf, 'image/gif', { maxEdge: 512 });
  const res3 = await dec3.decode({ frameIndex: 0 });
  assert.equal(res3.image.displayWidth, 4);
  dec3.close();
  const dec4 = await compatibilityDecoder(gifBuf, 'image/gif', { maxEdge: 512 });
  dec4.close();
  assert.equal(attempts, 1, 'broken Worker script is not retried');

  // 4. Budget refusal propagates MediaLimitError (never swallowed into fallback)
  const overBuf = makeGif(2, 2, [{ color: 1 }]);
  new Uint8Array(overBuf)[6] = 0; new Uint8Array(overBuf)[7] = 16;
  new Uint8Array(overBuf)[8] = 0; new Uint8Array(overBuf)[9] = 16;
  await assert.rejects(compatibilityDecoder(overBuf, 'image/gif'), MediaLimitError);
});

test('closing active job mid-decode closes late bitmap and idle pool terminates at zero jobs', async (t) => {
  const { MockOffscreenCanvas, mockCreateImageBitmap, bitmaps } = makeCanvasMocks();
  const createdWorkers = [];
  let releaseBitmap = null;
  const prior = Object.fromEntries(
    ['Worker', 'OffscreenCanvas', 'createImageBitmap']
      .map((k) => [k, Object.getOwnPropertyDescriptor(globalThis, k)])
  );

  class SlowBitmapWorker {
    constructor() {
      this.terminated = false;
      this.onmessage = null;
      this.runtime = createGifWorkerRuntime({
        postMessage: (msg) => {
          if (msg.type === 'frame') {
            releaseBitmap = () => this.onmessage?.({ data: msg });
            return;
          }
          queueMicrotask(() => {
            if (!this.terminated) this.onmessage?.({ data: msg });
          });
        },
        OffscreenCanvas: MockOffscreenCanvas,
        createImageBitmap: mockCreateImageBitmap,
      });
      createdWorkers.push(this);
    }
    postMessage(msg) {
      if (this.terminated) return;
      queueMicrotask(() => { void this.runtime.onMessage(msg); });
    }
    terminate() {
      this.terminated = true;
      this.runtime.dispose();
    }
  }

  globalThis.Worker = SlowBitmapWorker;
  globalThis.OffscreenCanvas = MockOffscreenCanvas;
  globalThis.createImageBitmap = mockCreateImageBitmap;

  t.after(() => {
    terminateGifWorkers();
    for (const [k, d] of Object.entries(prior)) {
      if (d) Object.defineProperty(globalThis, k, d);
      else delete globalThis[k];
    }
  });

  const gifBuf = makeGif(4, 4, [{ color: 1 }, { color: 2 }]);
  const dec = await compatibilityDecoder(gifBuf, 'image/gif', { maxEdge: 512 });
  const pendingDecode = dec.decode({ frameIndex: 0 });
  await new Promise((r) => setTimeout(r, 15));
  dec.close();
  await assert.rejects(pendingDecode, /Closed/);
  releaseBitmap?.();
  assert.equal(bitmaps.length, 1);
  assert.equal(bitmaps[0].closed, true, 'late-arriving ImageBitmap after close is closed immediately');

  // Idle timer terminates worker after activeJobs drops to 0
  await new Promise((r) => setTimeout(r, 300));
  assert.equal(createdWorkers[0].terminated, true);
});
