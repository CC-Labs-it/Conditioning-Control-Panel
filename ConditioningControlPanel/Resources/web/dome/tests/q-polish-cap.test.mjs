// Polish round 2026-12-10, lane DOME (the owner's tearing, "mostly on movement of the camera"): a live clip on a
// resting tile reached its texture at the clip's own size (1964 x 1080 seen in the emulator), with no mipmaps, on a
// tile its stills fill with about 400 x 300 texels; it is now copied small at its upload, and the watched tile's clip
// stays whole.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { capSize, capUpload, LIVE_CAP } from '../feed/media.js';
import { SIZE } from '../feed/dealer.js';

function fakeVideo(w, h) { return { tagName: 'VIDEO', videoWidth: w, videoHeight: h }; }
function fakeCanvas() {
  const draws = [];
  return { width: 0, height: 0, draws, getContext: () => ({ drawImage: (v, x, y, w, h) => draws.push([w, h]) }) };
}

test('the cap keeps the long side within the limit and leaves a small frame whole', () => {
  assert.deepEqual(capSize(1964, 1080, 512), [512, 282]);
  assert.deepEqual(capSize(608, 1080, 512), [288, 512]);
  assert.equal(capSize(270, 480, 512), null, 'already small: through whole');
  assert.equal(capSize(1964, 1080, 0), null, 'no cap: through whole');
  assert.equal(capSize(0, 0, 512), null, 'no frame yet');
  // the resting cap is near the stills' own size on a tile (at most SIZE.stillMaxLong), never above it
  assert.ok(LIVE_CAP.rest <= SIZE.stillMaxLong && LIVE_CAP.rest >= SIZE.posterMaxLong);
});

test('a capped clip goes up through its own small canvas, and goes up whole again once the cap is lifted', () => {
  const v = fakeVideo(1964, 1080);
  const tex = { image: v, userData: {} };
  const caps = new WeakMap([[v, { maxDim: LIVE_CAP.rest, canvas: null, ctx: null }]]);
  const counts = { copies: 0, direct: 0, failed: 0 };
  let made = 0;
  const mk = () => { made++; return fakeCanvas(); };
  assert.equal(capUpload(tex, caps, counts, mk), true);
  assert.equal(tex.image.width, 512);
  assert.equal(tex.image.height, 282);
  assert.deepEqual(tex.image.draws, [[512, 282]]);
  // the next frame reuses the same canvas
  capUpload(tex, caps, counts, mk);
  assert.equal(made, 1);
  assert.equal(counts.copies, 2);
  // the tile is watched: the cap is lifted, the element itself goes up, at its own size
  caps.get(v).maxDim = 0;
  assert.equal(capUpload(tex, caps, counts, mk), false);
  assert.equal(tex.image, v);
  assert.equal(counts.direct, 1);
  // and capped again when it rests
  caps.get(v).maxDim = LIVE_CAP.rest;
  capUpload(tex, caps, counts, mk);
  assert.equal(tex.image.width, 512);
});

test('a clip with no cap, a poster and a copy that fails are left as they are', () => {
  const counts = { copies: 0, direct: 0, failed: 0 };
  const v = fakeVideo(1964, 1080);
  const tex = { image: v, userData: {} };
  assert.equal(capUpload(tex, new WeakMap(), counts, fakeCanvas), false);
  assert.equal(tex.image, v, 'no cap set: whole, as before the polish round');
  const poster = { image: { tagName: 'CANVAS', width: 256, height: 141 }, userData: {} };
  assert.equal(capUpload(poster, new WeakMap(), counts, fakeCanvas), false);
  const broken = () => ({ width: 0, height: 0, getContext: () => ({ drawImage() { throw new Error('tainted'); } }) });
  const caps = new WeakMap([[v, { maxDim: 512, canvas: null, ctx: null }]]);
  capUpload(tex, caps, counts, broken);
  assert.equal(tex.image, v, 'a copy that throws falls back to the whole frame');
  assert.equal(counts.failed, 1);
});

test('the dealer caps a resting tile\'s clip and lets the watched and the warm tile\'s clip through whole', () => {
  const src = readFileSync(new URL('../feed/dealer.js', import.meta.url), 'utf8');
  assert.ok(/c\.live\.cap\(i === focused \|\| i === warm \? 0 : LIVE_CAP\.rest\)/.test(src));
});
