// Lane A, wave 2: the picture inside a padded clip. Synthetic grey images only: a tall picture with black bars or
// blurred sides is found, a letterbox is found, and a whole picture, a one-sided dark area or a soft vignette is left
// alone. The window folds into the cover fit.
import test from 'node:test';
import assert from 'node:assert/strict';
import { findInner, innerUv, cropUv } from '../feed/bars.js';
import { coverFit } from '../shell/tileMaterial.js';

const W = 160, H = 90;
let seed = 7;
const rnd = () => { seed = (seed * 1103515245 + 12345) & 0x7fffffff; return seed / 0x7fffffff; };
function image(fn) {
  const lum = new Uint8Array(W * H);
  for (let y = 0; y < H; y++) for (let x = 0; x < W; x++) lum[y * W + x] = Math.max(0, Math.min(255, Math.round(fn(x, y))));
  return lum;
}
const detail = (x, y) => 128 + 70 * Math.sin(x * 0.9 + y * 0.4) * Math.cos(y * 0.7 - x * 0.2) + 30 * (rnd() - 0.5);

test('a tall picture with black bars each side is found', () => {
  const r = findInner(image((x, y) => (x >= 55 && x < 105 ? detail(x, y) : 4)), W, H);
  assert.ok(r, 'found');
  assert.ok(Math.abs(r.x0 - 55) <= 2 && Math.abs(r.x1 - 105) <= 2, JSON.stringify(r));
  assert.deepEqual([r.y0, r.y1], [0, H]);
});

test('a tall picture padded with a blurred copy of itself is found', () => {
  const r = findInner(image((x, y) => (x >= 50 && x < 110 ? detail(x, y) : 90 + 25 * Math.sin(x * 0.05) + 15 * Math.cos(y * 0.04))), W, H);
  assert.ok(r, 'found');
  assert.ok(Math.abs(r.x0 - 50) <= 2 && Math.abs(r.x1 - 110) <= 2, JSON.stringify(r));
});

test('a letterbox is found', () => {
  const r = findInner(image((x, y) => (y >= 15 && y < 75 ? detail(x, y) : 2)), W, H);
  assert.ok(r);
  assert.ok(Math.abs(r.y0 - 15) <= 2 && Math.abs(r.y1 - 75) <= 2, JSON.stringify(r));
  assert.deepEqual([r.x0, r.x1], [0, W]);
});

test('a whole picture, a dark area on one side only, a soft vignette and a flat frame are left alone', () => {
  assert.equal(findInner(image(detail), W, H), null);
  assert.equal(findInner(image((x, y) => (x < 40 ? 6 : detail(x, y))), W, H), null, 'one side only');
  assert.equal(findInner(image((x, y) => detail(x, y) * Math.min(1, Math.sin((Math.PI * x) / W) * 1.6)), W, H), null, 'vignette');
  assert.equal(findInner(image(() => 40), W, H), null, 'flat');
  assert.equal(findInner(null, W, H), null);
});

test('a busy blurred pad is found by its two straight mirrored edges; a picture with one straight edge is not', () => {
  // a soft picture framed by a dark blurred pad that still carries the grain of the encoding, so its detail is not
  // far under the picture's: only the straight lines give it away
  const soft = (x, y) => 128 + 25 * Math.sin(x * 0.9 + y * 0.4) * Math.cos(y * 0.7 - x * 0.2);
  const pad = (x, y) => 60 + 20 * Math.sin(x * 0.07) * Math.cos(y * 0.05) + 10 * (rnd() - 0.5);
  const r = findInner(image((x, y) => (x >= 48 && x < 112 ? soft(x, y) : pad(x, y))), W, H);
  assert.ok(r, 'found');
  assert.ok(Math.abs(r.x0 - 48) <= 2 && Math.abs(r.x1 - 112) <= 2, JSON.stringify(r));
  // a door frame down one side of an ordinary picture
  assert.equal(findInner(image((x, y) => (x >= 30 && x < 34 ? 250 : detail(x, y))), W, H), null);
});

test('the window folds into the cover fit, one pixel inside the edge', () => {
  const u = innerUv({ x0: 40, x1: 120, y0: 0, y1: 90 }, W, H);
  assert.ok(Math.abs(u.crop[0] - 41 / W) < 1e-9 && Math.abs(u.crop[2] - 78 / W) < 1e-9);
  assert.deepEqual([u.crop[1], u.crop[3]], [0, 1]);
  assert.ok(Math.abs(u.aspectScale - 78 / W) < 1e-9);
  const fit = cropUv(coverFit(1, 1), u.crop);
  // the fitted uv corners land inside the window
  for (const [s, t] of [[0, 0], [1, 1]]) {
    const tu = s * fit[0] + fit[2], tv = t * fit[1] + fit[3];
    assert.ok(tu >= u.crop[0] - 1e-9 && tu <= u.crop[0] + u.crop[2] + 1e-9);
    assert.ok(tv >= u.crop[1] - 1e-9 && tv <= u.crop[1] + u.crop[3] + 1e-9);
  }
  assert.equal(innerUv(null, W, H), null);
  assert.deepEqual(cropUv([1, 1, 0, 0], null), [1, 1, 0, 0]);
});
