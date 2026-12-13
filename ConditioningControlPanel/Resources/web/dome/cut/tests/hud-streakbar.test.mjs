// node --test dome/cut/tests/hud-streakbar.test.mjs   pass 27 (lane STREAK): the streak bar (hud/streakBar.js), pure:
// where it hangs under a portrait and a landscape picture, what it holds, the punch, the tremble, the loss, the
// digits, its colours. The rule itself is in hud-board.test.mjs and flow-rules.test.mjs. No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { faceDeg } from '../sync/heart.js';
import { RUSH } from '../core/contract.js';
import { toLin } from '../sync/tone.js';
import { CUE_RGB } from '../hud/cueColours.js';
import { SBAR, PUNCH_S, barPlace, waveSinkDeg, barLevel, punchAt, trembleAt, lossAt, fallAt, digitsOf, barColour, hueGap, CUE_CLEAR, BAR_GOLD } from '../hud/streakBar.js';

test('the bar hangs under the picture\'s foot on both shapes, its digits never over the video', () => {
  for (const aspect of [9 / 16, 16 / 9, 1]) {
    const f = faceDeg(aspect);
    const p = barPlace(f, null, null, {});
    assert.equal(p.foot, f.lo);
    assert.ok(p.top < f.lo, 'the digits\' top is under the foot (aspect ' + aspect + ')');
    assert.ok(Math.abs(f.lo - p.top - SBAR.gapDeg) < 1e-9);
    assert.ok(p.digitEl < p.top && p.barEl < p.digitEl && p.bottom < p.barEl);
    assert.ok(Math.abs(p.top - p.bottom - (SBAR.digitDeg + SBAR.digitGap + SBAR.hDeg)) < 1e-9);
    assert.equal(p.dist, SBAR.dist);
  }
  assert.ok(SBAR.wDeg >= 22 && SBAR.wDeg <= 26, 'about 24 degrees wide');
  assert.ok(SBAR.digitDeg >= 2 * 1.6, 'the digits are at least twice the old tile\'s');
});

test('where the floor hides the picture\'s foot the bar hangs under the floor\'s line, and never under the floor itself', () => {
  const f = faceDeg(9 / 16), seated = { ...f, lo: f.lo - 8, hi: f.hi - 8, el: f.el - 8 };
  const p = barPlace(seated, -13.5, -28.6, {});
  assert.equal(p.foot, -13.5, 'the visible foot is the floor\'s line at the picture\'s distance');
  assert.ok(p.bottom > -28.6 + SBAR.floorClearDeg - 1e-9);
  assert.equal(p.lifted, 0);
  const deep = barPlace({ lo: -26 }, -40, -28.6, {});
  assert.ok(deep.lifted > 0 && Math.abs(deep.bottom - (-28.6 + SBAR.floorClearDeg)) < 1e-9, 'lifted clear of the floor at its own distance');
  assert.ok(Number.isFinite(barPlace(null, null, null, {}).barEl), 'no face yet');
});

test('the waveform sinks under the bar, never under the floor', () => {
  assert.equal(waveSinkDeg(-19, -22, -30, null), 0, 'already under the bar');
  assert.ok(Math.abs(waveSinkDeg(-19, -17, -25, null) - (2 + SBAR.waveGap)) < 1e-9);
  assert.ok(Math.abs(waveSinkDeg(-19, -17, -27, -28.6) - (1.6 - SBAR.floorClearDeg)) < 1e-9, 'held where its song line meets the floor');
});

test('the bar fills a cell a hit toward the Rush and is full while a Rush runs', () => {
  assert.equal(SBAR.cells, RUSH.hits);
  assert.deepEqual(barLevel({ buff: { on: false, count: 0 } }), { fill: 0, full: false });
  assert.ok(Math.abs(barLevel({ buff: { on: false, count: 5 } }).fill - 5 / RUSH.hits) < 1e-9);
  assert.deepEqual(barLevel({ buff: { on: true, count: 0 } }), { fill: 1, full: true });
  assert.deepEqual(barLevel(null), { fill: 0, full: false });
});

test('a hit punches the number up and back, with an in and an out', () => {
  assert.equal(punchAt(0), 0);
  assert.ok(Math.abs(punchAt(SBAR.punchUpS) - 1) < 1e-9);
  assert.equal(punchAt(PUNCH_S), 0);
  assert.equal(punchAt(-1), 0);
  let last = 0;
  for (let a = 0; a <= SBAR.punchUpS; a += 0.005) { const v = punchAt(a); assert.ok(v >= last - 1e-9); last = v; }
  for (let a = SBAR.punchUpS; a < PUNCH_S; a += 0.01) { const v = punchAt(a); assert.ok(v <= last + 1e-9); last = v; }
});

test('the full bar trembles a little, the bar alone, and not at all at amplitude 0', () => {
  const still = trembleAt(1.234, 0);
  assert.ok(Math.abs(still.x) === 0 && Math.abs(still.y) === 0);
  let max = 0, moved = 0, prev = null;
  for (let t = 0; t < 2; t += 1 / 72) {
    const v = trembleAt(t, SBAR.trembleDeg);
    max = Math.max(max, Math.abs(v.x), Math.abs(v.y));
    if (prev != null && Math.abs(v.x - prev) > 1e-4) moved++;
    prev = v.x;
  }
  assert.ok(max <= SBAR.trembleDeg + 1e-9 && max > SBAR.trembleDeg * 0.6, 'within its amplitude: ' + max);
  assert.ok(SBAR.trembleDeg <= 0.2, 'small');
  assert.ok(moved > 100, 'it moves every frame');
});

test('the loss: the cracks show, the pieces slip, the fill turns to ash, and everything closes again', () => {
  assert.equal(lossAt(-1).on, false);
  assert.equal(lossAt(SBAR.lostS).on, false);
  const mid = lossAt(SBAR.slipS + 0.1);
  assert.ok(mid.on && mid.crack === 1 && mid.slip > 0.9 && mid.ash === 1);
  const end = lossAt(SBAR.lostS - 0.01);
  assert.ok(end.crack < 0.05 && end.slip < 0.05 && end.ash < 0.05, 'closed at the end (an out)');
  assert.ok(lossAt(0.01).crack < 0.2, 'and an in');
  assert.equal(lossAt(0.6, true).slip, 0, 'low motion: no slipping pieces');
  assert.ok(lossAt(0.6, true).crack > 0.9, 'the cracks still show');
});

test('the dropped digits tip and fall away, each its own way; in low motion they only fade', () => {
  const a = fallAt(0.5, 0), b = fallAt(0.5, 1);
  assert.ok(a.y < -1 && b.y < -1, 'they fall');
  assert.ok(a.roll > 0 && b.roll < 0, 'tipping opposite ways');
  assert.equal(fallAt(SBAR.fallS, 0).a, 0);
  assert.equal(fallAt(0.1, 0).a, 1);
  const low = fallAt(0.5, 0, true);
  assert.ok(low.y === 0 && low.roll === 0 && low.a > 0 && low.a < 1);
});

test('the digits of a streak, most significant first; none at 0; 999 at most', () => {
  const out = [0, 0, 0];
  assert.equal(digitsOf(0, out), 0);
  assert.equal(digitsOf(7, out), 1); assert.equal(out[0], 7);
  assert.equal(digitsOf(42, out), 2); assert.deepEqual(out.slice(0, 2), [4, 2]);
  assert.equal(digitsOf(127, out), 3); assert.deepEqual(out, [1, 2, 7]);
  assert.equal(digitsOf(5000, out), 3); assert.deepEqual(out, [9, 9, 9]);
  assert.ok(SBAR.atlas <= 256, 'no texture over 256 px');
});

test('the fill is the room\'s tone warming to gold, never the blue or the orange of the two power-ups', () => {
  const cue = (k) => ({ r: toLin(CUE_RGB[k][0] / 255), g: toLin(CUE_RGB[k][1] / 255), b: toLin(CUE_RGB[k][2] / 255) });
  const blue = cue('slow'), orange = cue('laser');
  for (const tone of [blue, orange, { r: 1, g: 0.14, b: 0.46 }, { r: 0.3, g: 0.1, b: 0.9 }, { r: 0.1, g: 0.8, b: 0.6 }, null]) {
    for (const k of [0, 0.3, 0.6, 1]) {
      const c = barColour(tone, k);
      assert.ok(hueGap(c, blue) >= CUE_CLEAR - 1e-6, 'clear of the slow-mo\'s blue at ' + k + ': ' + hueGap(c, blue));
      assert.ok(hueGap(c, orange) >= CUE_CLEAR - 1e-6 || k === 1, 'clear of the Laser\'s orange at ' + k + ': ' + hueGap(c, orange));
    }
    const full = barColour(tone, 1);
    assert.ok(hueGap(full, BAR_GOLD) < 0.02, 'gold when full');
  }
  assert.ok(hueGap(BAR_GOLD, orange) > 0.15 && hueGap(BAR_GOLD, blue) > 0.4, 'gold itself is neither');
  const pink = barColour({ r: 1, g: 0.14, b: 0.46 }, 0);
  assert.ok(hueGap(pink, { r: 1, g: 0.14, b: 0.46 }) < 0.02, 'a tone clear of both is kept as the room has it');
});
