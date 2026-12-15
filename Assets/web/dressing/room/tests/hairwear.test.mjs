// Long hair rests on what she wears (../../viewer/addons/hairwear.js, lane HAIRCLIP). Run: node --test Assets/web/dressing/room/tests/
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { clothField, pushOf, hairOffsets, HAIR_WEAR } from '../../viewer/addons/hairwear.js';

// A flat cloth patch facing +z at z = 0.10 (like the back of a collar seen from behind), 4 mm mesh, chest at the origin.
function patch({ z = 0.1, y0 = 1.3, y1 = 1.5, x0 = -0.1, x1 = 0.1, step = 0.004 } = {}) {
  const pts = [];
  const nx = Math.round((x1 - x0) / step) + 1, ny = Math.round((y1 - y0) / step) + 1;
  for (let j = 0; j < ny; j++) for (let i = 0; i < nx; i++) pts.push(x0 + i * step, y0 + j * step, z);
  const idx = [];
  for (let j = 0; j < ny - 1; j++) for (let i = 0; i < nx - 1; i++) {
    const a = j * nx + i, b = a + 1, c = a + nx, d = c + 1;
    idx.push(a, b, d, a, d, c);
  }
  return { p: Float32Array.from(pts), index: { count: idx.length, getX: (k) => idx[k] } };
}
const chest = { x: 0, y: 1.25, z: 0 };

test('a point behind the cloth is pushed out to the margin in front of it, a point in front is left alone', () => {
  const F = clothField([patch()], chest);
  assert.ok(F.count > 1000);
  const o = new Float32Array(3);
  const n = pushOf(F, 0.001, 1.4, 0.09, o, 0);
  assert.ok(Math.abs(n - (0.01 + HAIR_WEAR.margin)) < 1e-4, `push ${n}`);
  assert.ok(o[2] > 0 && Math.abs(o[0]) < 1e-6 && Math.abs(o[1]) < 1e-6, 'along the outward normal (away from her chest)');
  assert.equal(pushOf(F, 0, 1.4, 0.105, o, 0), 0, 'in front: clear');
  assert.equal(pushOf(F, 0, 1.4, 0.0995, o, 0), 0, 'a hair under the trigger depth is not moved');
  assert.equal(pushOf(F, 0, 1.4, 0.1 - HAIR_WEAR.reach - 0.005, o, 0), 0, 'deeper than reach: another surface, not this one');
  assert.equal(pushOf(F, 0.2, 1.4, 0.09, o, 0), 0, 'beside the cloth, not behind it');
});

test('nothing worn that crosses the hair leaves every point exactly as built', () => {
  const F = clothField([patch()], chest);
  const pts = new Float32Array(300);
  for (let i = 0; i < 100; i++) { pts[i * 3] = -0.05 + i * 0.001; pts[i * 3 + 1] = 1.35 + i * 0.001; pts[i * 3 + 2] = 0.12; }
  const r = hairOffsets(F, pts);
  assert.equal(r.moved, 0);
  assert.ok(r.off.every((x) => x === 0));
  const none = hairOffsets(clothField([], chest), pts);
  assert.equal(none.moved, 0);
});

test('a lock behind the cloth comes out in front of it, neighbours move together, nothing moves too far', () => {
  const F = clothField([patch()], chest);
  // a lock 2 cm wide hanging through the cloth: points from 1 cm in front to 2 cm behind it
  const pts = [];
  for (let i = 0; i < 11; i++) for (let j = 0; j < 30; j++) for (const dz of [0.01, -0.005, -0.02]) pts.push(-0.01 + i * 0.002, 1.34 + j * 0.004, 0.1 + dz);
  const P = Float32Array.from(pts);
  const r = hairOffsets(F, P);
  assert.ok(r.inside > 0 && r.moved > 0);
  let worst = 0, far = 0;
  const o = new Float32Array(3);
  for (let i = 0; i < P.length / 3; i++) {
    const x = P[i * 3] + r.off[i * 3], y = P[i * 3 + 1] + r.off[i * 3 + 1], z = P[i * 3 + 2] + r.off[i * 3 + 2];
    pushOf(F, x, y, z, o, 0);
    worst = Math.max(worst, 0.1 - z);
    far = Math.max(far, Math.hypot(r.off[i * 3], r.off[i * 3 + 1], r.off[i * 3 + 2]));
  }
  assert.ok(worst <= HAIR_WEAR.trigger + 1e-6, `deepest point left behind the cloth: ${(worst * 1000).toFixed(1)} mm`);
  assert.ok(far <= HAIR_WEAR.maxPush + 1e-6);
  // the points in front of the cloth move out with the lock (no gap between the layers), so the order of the layers stays
  for (let i = 0; i < P.length / 9; i++) {
    const zf = P[i * 9 + 2] + r.off[i * 9 + 2], zm = P[i * 9 + 5] + r.off[i * 9 + 5], zb = P[i * 9 + 8] + r.off[i * 9 + 8];
    assert.ok(zf >= zm - 1e-4 && zm >= zb - 1e-4, 'layers keep their order');
  }
});

test('the same input gives the same offsets (the tube bake needs it)', () => {
  const F = clothField([patch()], chest);
  const pts = Float32Array.from({ length: 900 }, (_, i) => (i % 3 === 0 ? -0.02 + (i % 7) * 0.003 : i % 3 === 1 ? 1.35 + (i % 11) * 0.004 : 0.085 + (i % 5) * 0.006));
  const a = hairOffsets(F, pts), b = hairOffsets(clothField([patch()], chest), pts);
  assert.deepEqual([...a.off], [...b.off]);
});

test('the dressing room and the tube bake both reach it through addons.js, and the pink dress and head pieces never push', () => {
  const src = readFileSync(new URL('../../viewer/addons/addons.js', import.meta.url), 'utf8');
  assert.match(src, /import \{ applyHairWear \} from '\.\/hairwear\.js'/);
  assert.match(src, /NO_PUSH = new Set\(\['outfit_pinup_dress'\]\)/);
  assert.match(src, /slot !== 'head'/);
  assert.match(src, /opts\.hairWear === true \|\| .*get\('hairwear'\) === '1'/, 'off unless asked for: every look stays as built today');
  const bake = readFileSync(new URL('../../bake/bake.js', import.meta.url), 'utf8');
  assert.match(bake, /import\('\.\.\/viewer\/addons\/addons\.js'\)/, 'the bake imports the shared addons (no copy to keep in step)');
});
