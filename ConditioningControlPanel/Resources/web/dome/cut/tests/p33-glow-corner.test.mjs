// node --test dome/cut/tests/p33-glow-corner.test.mjs   pass 33 (lane GLOW): the corner glow is the moment of ready (the
// owner: "the ready burst is not even visible, lets make that a glow that comes from the bottom right/left color coded,
// till the power up is used and while is used"). It comes up out of the view's lower corner and reaches inward over at
// least 0.3 s, holds while ready, stays lit (a little stronger, a slow breath) while the power-up runs, and fades out
// over at least 0.3 s when the power-up ends. No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { CORNERS, coverOf, breathAt, createCornerState, cornerInUse, glowAt, cornerKnobs } from '../hud/corners.js';

const cutOf = () => ({ phase: 'play', flowOn: true, theater: false, recording: false,
  still: { ready: false, on: false, catching: false }, laser: { ready: false, on: false } });
const run = (s, cut, secs, low = false, dt = 1 / 72, each = null) => { for (let i = 0; i < Math.round(secs / dt); i++) { s.step(dt, cut, true, low); if (each) each(i); } };

test('the rise comes out of the corner: the light reaches inward as it brightens, over at least 0.3 s, never a jump', () => {
  assert.ok(CORNERS.riseS >= 0.3);
  const s = createCornerState();
  const cut = cutOf();
  cut.laser.ready = true;
  const covers = [], reaches = [];
  run(s, cut, 1.2, false, 1 / 72, () => { covers.push(s.cover(1)); reaches.push(s.reach(1)); });
  const first = covers.findIndex((c) => c > 0);
  assert.ok(first >= 0);
  // full only after riseS from its first frame
  const full = covers.findIndex((c) => c >= CORNERS.base - 1e-6);
  assert.ok((full - first) / 72 >= 0.3, 'rises over at least 0.3 s: ' + ((full - first) / 72).toFixed(2));
  let maxStep = 0;
  for (let i = 1; i < covers.length; i++) maxStep = Math.max(maxStep, Math.abs(covers[i] - covers[i - 1]));
  assert.ok(maxStep < 0.06, 'no jump between frames: ' + maxStep.toFixed(3));
  // the reach grows with it: early in the rise, pass 25's place (24, -20) is far dimmer than at the corner itself
  const early = reaches[first + 7];
  assert.ok(early > 0 && early < 0.4, 'early reach: ' + early);
  const atCorner = glowAt(1, 36, -30, early).hue, inward = glowAt(1, 18, -14, early).hue;
  assert.ok(atCorner > 0.99 && inward < 0.1, 'early on the light sits in the corner: ' + inward.toFixed(3));
  assert.ok(glowAt(1, 20, -16, 1).hue > 0.4, 'and reaches inward once risen');
  assert.equal(reaches.at(-1), 1);
});

test('ready: steady; in use: the same corner, a little stronger, breathing no faster than once a second; then out over 0.5 s', () => {
  const s = createCornerState();
  const cut = cutOf();
  cut.still.ready = true;
  run(s, cut, 1.5);
  const ready = new Set();
  run(s, cut, 3, false, 1 / 72, () => ready.add(s.cover(0).toFixed(5)));
  assert.equal(ready.size, 1, 'steady while ready');
  assert.ok(Math.abs(s.cover(0) - CORNERS.base) < 1e-9);
  // the slow-mo runs (hold): stronger; then its catch-up still counts as in use
  cut.still.ready = false; cut.still.on = true;
  assert.equal(cornerInUse(0, cut), true);
  const use = [];
  run(s, cut, 4, false, 1 / 72, () => use.push(s.cover(0)));
  const tail = use.slice(Math.round(0.5 * 72));
  const hi = Math.max(...tail), lo = Math.min(...tail);
  assert.ok(lo > CORNERS.base, 'stronger than ready all through the use: ' + lo.toFixed(3));
  assert.ok(hi - lo > 0.05 && hi - lo < 0.2, 'a slow breath, small: ' + (hi - lo).toFixed(3));
  // the breath's period: count the troughs over 4 s: no more than one a second
  let troughs = 0;
  for (let i = 1; i < tail.length - 1; i++) if (tail[i] < tail[i - 1] && tail[i] <= tail[i + 1]) troughs++;
  assert.ok(troughs <= 3.5 * 1, 'no faster than once a second: ' + troughs + ' troughs in 3.5 s');
  assert.ok(CORNERS.breathS >= 1);
  let maxStep = 0;
  for (let i = 1; i < use.length; i++) maxStep = Math.max(maxStep, Math.abs(use[i] - use[i - 1]));
  assert.ok(maxStep < 0.02, 'nothing twitches: ' + maxStep.toFixed(4));
  cut.still.on = false; cut.still.catching = true;
  run(s, cut, 1);
  assert.ok(s.cover(0) > CORNERS.base, 'the catch-up is still the slow-mo in use');
  // ended: out over fallS (at least 0.3 s), with no jump
  cut.still.catching = false;
  const out = [];
  run(s, cut, 1, false, 1 / 72, () => out.push(s.cover(0)));
  const gone = out.findIndex((c) => c === 0);
  assert.ok(gone / 72 >= 0.3, 'fades over at least 0.3 s: ' + (gone / 72).toFixed(2));
  assert.equal(out.at(-1), 0);
  // the Laser out: the right corner, same rules
  cut.laser.on = true;
  assert.equal(cornerInUse(1, cut), true);
  run(s, cut, 1);
  assert.ok(s.cover(1) > CORNERS.base && s.cover(0) === 0);
});

test('used before its moment (inside the grace): the corner still lights while in use, with no chime moment', () => {
  const s = createCornerState();
  const cut = cutOf();
  cut.laser.on = true;
  let m = 0;
  for (let i = 0; i < 72; i++) m |= s.step(1 / 72, cut, true, false);
  assert.equal(m, 0);
  assert.ok(s.cover(1) > CORNERS.base);
});

test('low motion: the rise is a plain fade (full reach at once), and no breath in use', () => {
  const s = createCornerState();
  const cut = cutOf();
  cut.laser.ready = true;
  s.step(1 / 72, cut, true, true); s.step(1 / 72, cut, true, true); s.step(1 / 72, cut, true, true);
  assert.equal(s.reach(1), 1, 'no growing reach');
  run(s, cut, 1, true);
  cut.laser.ready = false; cut.laser.on = true;
  run(s, cut, 1, true);
  const seen = new Set();
  run(s, cut, 3, true, 1 / 72, () => seen.add(s.cover(1).toFixed(5)));
  assert.equal(seen.size, 1, 'steady in use');
  assert.ok(Math.abs(s.cover(1) - CORNERS.use) < 1e-9);
  assert.equal(coverOf(1, 1, 1, true), coverOf(1, 1, 0, true));
  assert.equal(breathAt(0), 0); assert.ok(Math.abs(breathAt(CORNERS.breathS / 2) - 1) < 1e-9);
});

test('the corner\'s place: anchored at the lower corner, pass 25\'s place keeps most of its light, the knobs move it', () => {
  const p25 = glowAt(1, 24, -20).hue;
  // how bright pass 25's place is against today's glow there (pass 25: hue 1 at 0.75 cover)
  assert.ok(p25 >= 0.85, 'hue at (24, -20): ' + p25.toFixed(3));
  assert.ok(p25 * CORNERS.base >= 0.6, 'ready cover there: ' + (p25 * CORNERS.base).toFixed(3) + ' (pass 25: 0.75)');
  assert.ok(p25 * CORNERS.use >= 0.75, 'in use it is at least as bright as pass 25\'s ready glow');
  // light only increases toward the corner along the diagonal from the middle
  let prev = -1;
  for (let k = 8; k <= 44; k += 2) { const h = glowAt(-1, -k, -k * 0.8).hue; if (k <= 38) { assert.ok(h >= prev - 1e-9, 'brighter toward the corner at ' + k); prev = h; } }
  // cornerdeg= and cornergain= still work, now on the corner
  const q = cornerKnobs('cornerdeg=26,22&cornergain=1.4');
  assert.deepEqual(q, { azDeg: 26, elDeg: -22, gain: 1.4 });
  assert.ok(glowAt(-1, -26, -22, 1, q).hue > 0.99 && glowAt(-1, -30, -26, 1, q).hue > 0.99);
  assert.ok(glowAt(-1, -20, -16, 1, q).hue > glowAt(-1, -20, -16, 1).hue, 'moved in: more light inward');
});
