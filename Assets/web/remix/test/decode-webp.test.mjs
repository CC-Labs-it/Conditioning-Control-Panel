import test from 'node:test';
import assert from 'node:assert/strict';
import { decodeMedia, redecode, kindForFile } from '../engine/decode.js';

function makeWebpBytes(animated) {
  const buf = new Uint8Array(24);
  buf.set([0x52, 0x49, 0x46, 0x46], 0); // RIFF
  buf.set([0x57, 0x45, 0x42, 0x50], 8); // WEBP
  buf.set([0x56, 0x50, 0x38, 0x58], 12); // VP8X
  buf[20] = animated ? 0x02 : 0x00;
  return buf.buffer;
}

function makeFakeFile(name, type, buf) {
  return {
    name,
    type,
    async arrayBuffer() { return buf; },
  };
}

function withDomStubs(ImageDecoderImpl, fn) {
  const prevDoc = globalThis.document;
  const prevBitmap = globalThis.createImageBitmap;
  const prevDecoder = globalThis.ImageDecoder;

  globalThis.document = {
    createElement(tag) {
      assert.equal(tag, 'canvas');
      const ctx = {
        imageSmoothingQuality: 'high',
        fillStyle: '#000',
        fillRect() {},
        drawImage() {},
        getImageData() { return { data: new Uint8ClampedArray(16) }; },
      };
      return {
        width: 0,
        height: 0,
        getContext() { return ctx; },
      };
    },
  };
  globalThis.createImageBitmap = async () => ({ width: 32, height: 18, close() {} });
  if (ImageDecoderImpl === undefined) delete globalThis.ImageDecoder;
  else globalThis.ImageDecoder = ImageDecoderImpl;

  return Promise.resolve().then(fn).finally(() => {
    if (prevDoc === undefined) delete globalThis.document; else globalThis.document = prevDoc;
    if (prevBitmap === undefined) delete globalThis.createImageBitmap; else globalThis.createImageBitmap = prevBitmap;
    if (prevDecoder === undefined) delete globalThis.ImageDecoder; else globalThis.ImageDecoder = prevDecoder;
  });
}

test('decodeMedia decodes animated webp via ImageDecoder into multi-frame strip and redecodes cleanly', async () => {
  let closedDecoders = 0;
  let closedFrames = 0;
  const frameDurationsUs = [16_000, 10_000, 0]; // 16 ms, 10 ms kept; 0 us -> 100 ms

  class FakeImageDecoder {
    constructor(opts) {
      assert.equal(opts.type, 'image/webp');
      this.tracks = {
        ready: Promise.resolve(),
        selectedTrack: { frameCount: frameDurationsUs.length },
      };
    }
    static async isTypeSupported(type) { return type === 'image/webp'; }
    async decode({ frameIndex }) {
      return {
        image: {
          displayWidth: 320,
          displayHeight: 180,
          duration: frameDurationsUs[frameIndex],
          close() { closedFrames++; },
        },
      };
    }
    close() { closedDecoders++; }
  }

  await withDomStubs(FakeImageDecoder, async () => {
    const file = makeFakeFile('loop.webp', 'image/webp', makeWebpBytes(true));
    assert.equal(kindForFile(file), 'image');
    const media = await decodeMedia(file, { size: { w: 480, h: 270 }, frames: 75, fps: 15 });
    assert.equal(media.kind, 'gif');
    assert.equal(media.srcFrames, 3);
    assert.equal(media.srcDurMs, 16 + 10 + 100);
    assert.equal(media.srcW, 320);
    assert.equal(media.srcH, 180);
    assert.ok(media.strip.length > 1);
    assert.equal(closedDecoders, 1);
    assert.ok(closedFrames >= 3);

    // redecode carries kind='gif' and must route animated webp back through decodeWebp, not omggif
    const again = await redecode(media, { size: { w: 270, h: 480 }, frames: 75, fps: 15 });
    assert.equal(again.kind, 'gif');
    assert.equal(again.srcFrames, 3);
    assert.ok(again.strip.length > 1);
    assert.equal(closedDecoders, 2);
  });
});

test('decodeMedia keeps static webp as single-frame image and falls back cleanly without ImageDecoder', async () => {
  await withDomStubs(undefined, async () => {
    const still = makeFakeFile('still.webp', 'image/webp', makeWebpBytes(false));
    const stillOut = await decodeMedia(still, { size: { w: 480, h: 270 } });
    assert.equal(stillOut.kind, 'image');
    assert.equal(stillOut.srcFrames, 1);
    assert.equal(stillOut.srcDurMs, 0);
    assert.equal(stillOut.strip.length, 1);

    const animNoDecoder = makeFakeFile('loop.webp', 'image/webp', makeWebpBytes(true));
    const fallbackOut = await decodeMedia(animNoDecoder, { size: { w: 480, h: 270 } });
    assert.equal(fallbackOut.kind, 'image');
    assert.equal(fallbackOut.srcFrames, 1);
    assert.equal(fallbackOut.strip.length, 1);
  });
});
