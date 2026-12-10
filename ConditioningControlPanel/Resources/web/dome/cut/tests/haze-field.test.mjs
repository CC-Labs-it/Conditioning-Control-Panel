// Lane HAZE: where the steam stands (haze/field.js), its thinning and its overlap cap, no browser.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { puffHomes, puffAt, guardAt, densityAt, overlapAt, puffsDrawn, angRadius, ellipseQ, amountOf,
  FIELD, CORE, NEAR_CORE, CAP, AMOUNTS, STEAM_CHOICES, STEAM_DEFAULT } from '../haze/field.js';
import { PLAY } from '../core/contract.js';
import { SCREENS, FLOOR_EL_DEG } from '../sync/heart.js';

const D = Math.PI / 180;
const homes = puffHomes();

test('the options: three amounts, lush the middle and the default, thin the cheaper shader', () => {
  assert.deepEqual([...STEAM_CHOICES], ['thin', 'lush', 'dense']);
  assert.equal(STEAM_DEFAULT, 'lush');
  assert.ok(AMOUNTS.thin.count < AMOUNTS.lush.count && AMOUNTS.lush.count < AMOUNTS.dense.count);
  assert.equal(AMOUNTS.thin.cheap, 1);
  assert.equal(AMOUNTS.lush.cheap, 0);
  assert.equal(amountOf('nonsense'), AMOUNTS.lush);
  assert.ok(puffsDrawn(homes.length, 'thin') < puffsDrawn(homes.length, 'lush'));
  assert.equal(puffsDrawn(homes.length, 'dense'), homes.length);
});

test('the layout is seeded, full and in rank order, between arm\'s length and the wall, above the floor', () => {
  assert.equal(homes.length, FIELD.n);
  assert.deepEqual(puffHomes().slice(0, 5), homes.slice(0, 5));
  let near = 0, far = 0;
  homes.forEach((p, i) => {
    assert.ok(p.r >= FIELD.r[0] - 1e-9 && p.r <= FIELD.r[1] + 1e-9, 'r ' + p.r);
    assert.ok(p.r * Math.sin(p.el) >= FIELD.floorY - 1e-9, 'under the floor');
    assert.ok(Math.abs(p.rank - i / homes.length) < 1e-9);
    assert.ok(p.size > 0.1 && p.size < 1.7);
    if (p.r < 1.3) near++;
    if (p.r > 3) far++;
  });
  // depth in both directions, so near puffs slide against far ones
  assert.ok(near > 50, 'near ' + near);
  assert.ok(far > 150, 'far ' + far);
  // the field stays inside the light shell (5.3 m) and in front of the far picture (5 m); in the picture's own
  // direction nothing stands at all (the clear window), so the near picture (4.4 m) is never covered from behind
  assert.ok(FIELD.r[1] + FIELD.bobR < SCREENS.far.r);
});

test('the clear window: nothing in the middle of the picture, nothing near in the cards\' flight, full at the sides', () => {
  for (let el = -8; el <= 44; el += 4) for (let az = -14; az <= 14; az += 4) {
    for (const r of [0.8, 1.2, 1.6, 4.0, 4.5]) assert.equal(guardAt(az * D, el * D, r, 0), 0, `az ${az} el ${el} r ${r}`);
  }
  // the thin veil: at most CORE.veil at mid depth in the middle
  assert.ok(guardAt(0, 18 * D, 2.5, 0) <= CORE.veil + 1e-9);
  // near puffs keep out of the strike zone and the cards' flight (the contract's PLAY window)
  for (let az = -PLAY.strikeAzDeg; az <= PLAY.strikeAzDeg; az += 4) for (let el = PLAY.strikeElDeg[0]; el <= PLAY.strikeElDeg[1]; el += 4) {
    assert.equal(guardAt(az * D, el * D, 0.9, 0), 0, `strike az ${az} el ${el}`);
  }
  // full far out to the sides, overhead and toward the floor
  assert.ok(guardAt(80 * D, 10 * D, 1.0, 0) > 0.99);
  assert.ok(guardAt(0, 75 * D, 2.0, 0) > 0.99);
  assert.ok(densityAt(90 * D, 0, 3) > densityAt(55 * D, 10 * D, 3));
  assert.ok(densityAt(0, -40 * D, 1.4) >= 0.5 * densityAt(90 * D, -40 * D, 1.4));
  // a puff's own size widens the window: its edge stays out, not only its centre
  const q = (1 + CORE.feather * 0.5);
  const az = CORE.az * q;
  assert.ok(guardAt(az, CORE.el, 3, angRadius(0.9, 3)) < guardAt(az, CORE.el, 3, 0));
  assert.ok(ellipseQ(CORE.az, CORE.el, CORE) > 0.999 && ellipseQ(CORE.az, CORE.el, CORE) < 1.001);
  assert.ok(NEAR_CORE.az * 180 / Math.PI >= PLAY.strikeAzDeg + 10);
  assert.ok(CORE.el - CORE.elHalf <= FLOOR_EL_DEG * D + 1e-9);
});

test('the homes sit clear of the window at their largest, and the bob keeps them near home', () => {
  for (const p of homes) {
    const rho = angRadius(p.size * (1 + FIELD.breath), p.r);
    const g = guardAt(p.az, p.el, p.r, rho);
    assert.ok(g > 0, 'a home in the clear window');
  }
  const at = { az: 0, el: 0, r: 0 };
  for (const p of homes.slice(0, 60)) for (const t of [0, 7, 33, 120]) {
    puffAt(p, t, 1, at);
    assert.ok(Math.abs(at.az - p.az) <= FIELD.bobAz + 1e-9 && Math.abs(at.el - p.el) <= FIELD.bobEl + 1e-9 && Math.abs(at.r - p.r) <= FIELD.bobR + 1e-9);
    puffAt(p, t, 0.5, at);
    assert.ok(Math.abs(at.az - p.az) <= FIELD.bobAz * 0.5 + 1e-9, 'low motion halves the drift');
  }
});

test('the cap: the middle of the view holds at most CAP.mid layers, anywhere at most CAP.any, over a minute of drift', () => {
  for (const am of STEAM_CHOICES) {
    const n = puffsDrawn(homes.length, am), s = AMOUNTS[am].size;
    let mid = 0, any = 0;
    for (const t of [0, 21, 47]) {
      for (let az = -180; az < 180; az += 5) for (let el = -60; el <= 85; el += 5) {
        const o = overlapAt(homes, n, az * D, el * D, t, s);
        if (Math.abs(az) <= 20 && el >= -10 && el <= 44) mid = Math.max(mid, o);
        any = Math.max(any, o);
      }
    }
    assert.ok(mid <= CAP.mid, `${am}: middle ${mid}`);
    assert.ok(any <= CAP.any, `${am}: anywhere ${any}`);
  }
});

test('the shader mirrors the window (the same numbers) and the lane makes no sound of its own', () => {
  const steam = readFileSync(new URL('../haze/steam.js', import.meta.url), 'utf8');
  for (const name of ['CORE.az', 'CORE.feather', 'CORE.veil', 'NEAR_CORE.r', 'NEAR_CORE.feather', 'FIELD.bobAz', 'FIELD.eyeIn']) {
    assert.ok(steam.includes(name), 'steam.js reads ' + name);
  }
  assert.match(steam, /depthWrite: false/);
  for (const f of ['index.js', 'field.js', 'light.js', 'steam.js', 'shafts.js', 'bus.js']) {
    const src = readFileSync(new URL('../haze/' + f, import.meta.url), 'utf8');
    assert.ok(!/createOscillator|speechSynthesis|SpeechSynthesisUtterance|createBuffer\(|AudioContext|createAnalyser/.test(src), f + ' makes or reads sound of its own');
    assert.ok(!/performance\.now|Date\.now/.test(src), f + ' times on a clock of its own');
  }
});
