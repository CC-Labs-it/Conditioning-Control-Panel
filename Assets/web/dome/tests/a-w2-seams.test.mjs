// Lane A, wave 2: no canvas edge anywhere (the tile mask is zero on the whole border of its square in every melt,
// on the watched tile, with the halo and at every noise value), and the dome's slow drift (the watched tile holds
// still, nothing passes the comfort ceiling, a tile let go rejoins its band without a jump).
import test from 'node:test';
import assert from 'node:assert/strict';
import { ROOM } from '../core/state.js';
import { computeLayout } from '../shell/layout.js';
import { tileAlpha, TILE_FRAG, GUARD_IN, GUARD_OUT, MELT_CHOICES, meltCode } from '../shell/tileMaterial.js';
import { createDrift, driftLevel, DRIFT, DRIFT_CHOICES, DRIFT_DEFAULT, DEG } from '../shell/drift.js';

const NOISE = [-0.5, -0.3, 0, 0.25, 0.5];
const LOOKS = [];
for (const melt of [0, 1, 2]) for (const hero of [0, 0.5, 1]) for (const n of NOISE) for (const halo of [0, 1]) for (const cover of [0.3, 1]) LOOKS.push({ melt, hero, n, halo, cover });

function border(steps = 200) {
  const pts = [];
  for (let k = 0; k <= steps; k++) {
    const s = -1 + (2 * k) / steps;
    pts.push([s, -1], [s, 1], [-1, s], [1, s]);
  }
  return pts;
}

test('alpha is zero on the whole border of the square, corners included, in every melt and on the watched tile', () => {
  for (const look of LOOKS) {
    for (const [x, y] of border()) {
      const a = tileAlpha(x, y, look);
      assert.equal(a, 0, `alpha ${a} at (${x}, ${y}) for ${JSON.stringify(look)}`);
    }
  }
});

test('the fade to nothing is round and starts well inside the border, so no straight edge can be read', () => {
  // along any ray from the centre the alpha is already zero at radius GUARD_OUT, which is inside the square
  for (const look of LOOKS) {
    for (let k = 0; k < 64; k++) {
      const th = (k / 64) * 2 * Math.PI;
      assert.equal(tileAlpha(GUARD_OUT * Math.cos(th), GUARD_OUT * Math.sin(th), look), 0);
    }
  }
  // and nothing steps: between neighbouring samples 1/100 of the half-width apart the alpha changes little
  for (const look of LOOKS) {
    for (let k = 0; k < 16; k++) {
      const th = (k / 16) * 2 * Math.PI;
      let prev = tileAlpha(0, 0, look);
      for (let r = 0.01; r <= 1.0001; r += 0.01) {
        const a = tileAlpha(r * Math.cos(th), r * Math.sin(th), look);
        assert.ok(Math.abs(a - prev) < 0.12, `a step of ${Math.abs(a - prev)} at r ${r.toFixed(2)} for ${JSON.stringify(look)}`);
        prev = a;
      }
    }
  }
  assert.ok(GUARD_IN < GUARD_OUT && GUARD_OUT < 1);
});

test('the watched tile keeps a clean readable middle', () => {
  for (const melt of [0, 1, 2]) for (const n of NOISE) {
    assert.equal(tileAlpha(0, 0, { melt, hero: 1, n }), 1);
    assert.ok(tileAlpha(0.45, 0, { melt, hero: 1, n }) > 0.95, `melt ${melt} n ${n}`);
  }
});

test('the shader carries the same guard as the JS mirror, and the depth copy keeps only the solid middle', () => {
  assert.ok(TILE_FRAG.includes(`smoothstep(${GUARD_IN.toFixed(3)}, ${GUARD_OUT.toFixed(3)}, r)`));
  assert.ok(TILE_FRAG.includes('#ifdef DEPTH_ONLY'));
  assert.ok(!/box/.test(TILE_FRAG), 'no square fade is left in the shader');
  assert.deepEqual(MELT_CHOICES.map(meltCode), [0, 1, 2]);
});

const run = (drift, seconds, level, holdOf, dt = 1 / 90, each = null) => {
  for (let t = 0; t < seconds; t += dt) { drift.step(dt, level, holdOf); if (each) each(t); }
};

test('the bands turn slowly, neighbours the other way, and nothing passes the comfort ceiling', () => {
  assert.deepEqual(DRIFT_CHOICES, ['off', 'slow', 'more']);
  assert.equal(DRIFT_DEFAULT, 'slow');
  for (const d of ['18', '24', '32']) {
    const L = computeLayout(d, ROOM);
    for (const choice of DRIFT_CHOICES) {
      const dr = createDrift(L);
      let peak = 0;
      run(dr, 20, driftLevel(choice), () => 0, 1 / 90, () => { for (let i = 0; i < L.length; i++) peak = Math.max(peak, Math.abs(dr.speed(i))); });
      assert.ok(peak <= DRIFT.maxDegS * DEG + 1e-9, `${choice} at ${d}: ${peak / DEG} deg/s`);
      if (choice === 'off') assert.equal(peak, 0);
      else assert.ok(peak > 0.2 * DEG, `${choice} moves`);
    }
  }
  const dr = createDrift(computeLayout('24', ROOM));
  run(dr, 5, driftLevel('slow'), () => 0);
  assert.ok(Math.sign(dr.bandOff(0)) !== Math.sign(dr.bandOff(1)), 'neighbouring bands turn against each other');
});

test('a held tile does not move at all, and once let go it rejoins its band smoothly', () => {
  const L = computeLayout('24', ROOM);
  const dr = createDrift(L);
  const level = driftLevel('more');
  let hold = 0;
  run(dr, 3, level, () => 0);
  // ease in over 0.9 s (the hero's ease), then hold for 30 s
  const i = 3;
  for (let t = 0; t < 0.9; t += 1 / 90) { hold = Math.min(1, t / 0.9); dr.step(1 / 90, level, (k) => (k === i ? hold * hold * (3 - 2 * hold) : 0)); }
  hold = 1;
  const at = dr.azOff(i);
  run(dr, 30, level, (k) => (k === i ? 1 : 0));
  assert.equal(dr.azOff(i), at, 'perfectly still while held');
  assert.ok(Math.abs(dr.lag(i)) > 10 * DEG, 'its band moved on');
  // let go over 0.6 s, then follow it: no frame jumps, it never outruns the ceiling, and it catches up
  let prev = dr.speed(i), worstJump = 0;
  for (let t = 0; t < 60; t += 1 / 90) {
    const h = Math.max(0, 1 - t / 0.6);
    dr.step(1 / 90, level, (k) => (k === i ? h * h * (3 - 2 * h) : 0));
    worstJump = Math.max(worstJump, Math.abs(dr.speed(i) - prev));
    prev = dr.speed(i);
    assert.ok(Math.abs(dr.speed(i)) <= DRIFT.maxDegS * DEG + 1e-9);
  }
  assert.ok(worstJump < 0.05 * DEG, `speed changes by at most ${worstJump / DEG} deg/s in a frame`);
  assert.ok(Math.abs(dr.lag(i)) < 0.5 * DEG, `caught up to within ${dr.lag(i) / DEG} deg`);
});

test('the bob is a degree or so, and none while held', () => {
  const L = computeLayout('24', ROOM);
  const dr = createDrift(L);
  let peak = 0;
  for (let t = 0; t < 60; t += 0.1) for (let i = 0; i < L.length; i++) peak = Math.max(peak, Math.abs(dr.elOff(i, t, driftLevel('slow'), 0)));
  assert.ok(peak > 0.5 * DEG && peak <= DRIFT.bobDeg * DEG + 1e-9);
  assert.equal(Math.abs(dr.elOff(2, 7.3, driftLevel('more'), 1)), 0);
  assert.equal(Math.abs(dr.elOff(2, 7.3, driftLevel('off'), 0)), 0);
});
