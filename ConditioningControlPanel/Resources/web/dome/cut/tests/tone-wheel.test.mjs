// Lane TONE (round 6): the tone each section takes (sync/tone.js toneSequence). A drastic shift every time (never the
// same pair running, never a neighbour on the wheel), calm sections cool and deep, intense ones hot and bright, and the
// same level gives the same tones on every run.
import test from 'node:test';
import assert from 'node:assert/strict';
import { WHEEL, WHEEL_LIN, nearOnWheel, toneSequence, seedOf, wantOf, linHex } from '../sync/tone.js';

const hueOf = (hex) => {
  const n = parseInt(hex.slice(1), 16), r = ((n >> 16) & 255) / 255, g = ((n >> 8) & 255) / 255, b = (n & 255) / 255;
  const mx = Math.max(r, g, b), mn = Math.min(r, g, b), d = mx - mn;
  if (d < 1e-9) return 0;
  let h = mx === r ? (g - b) / d + (g < b ? 6 : 0) : mx === g ? (b - r) / d + 2 : (r - g) / d + 4;
  return h * 60;
};
const hueGap = (x, y) => { const d = Math.abs(x - y) % 360; return d > 180 ? 360 - d : d; };
const secs = (list) => list.map(([kind, energy], i) => ({ t: i * 15, kind, energy }));
const SONG = secs([['intro', 0.5], ['build', 0.85], ['drop', 0.95], ['break', 0.7], ['build', 0.84], ['drop', 0.95], ['break', 0.78],
  ['drop', 0.96], ['build', 0.76], ['drop', 0.9], ['break', 0.36], ['float', 0.37], ['outro', 0.11]]);

test('the wheel: strong pairs in hue order round the circle, each end a vivid colour, neighbours only next to each other', () => {
  assert.ok(WHEEL.length >= 6, 'a small wheel, enough that four pairs are always allowed');
  const hues = WHEEL.map((w) => hueOf(w.a));
  for (let i = 1; i < hues.length; i++) assert.ok(hues[i] > hues[i - 1], `${WHEEL[i].id} lies after ${WHEEL[i - 1].id} on the circle`);
  for (let i = 0; i < WHEEL.length; i++) {
    for (let j = 0; j < WHEEL.length; j++) {
      const d = Math.min(Math.abs(i - j), WHEEL.length - Math.abs(i - j));
      assert.equal(nearOnWheel(i, j), d <= 1, `${i} ${j}`);
    }
    // a pair that is not a neighbour sits far round the circle: a plainly different room
    for (let j = 0; j < WHEEL.length; j++) if (!nearOnWheel(i, j)) assert.ok(hueGap(hues[i], hues[j]) >= 45, `${WHEEL[i].id} and ${WHEEL[j].id} differ in hue`);
    assert.notEqual(linHex(WHEEL_LIN[i].a), linHex(WHEEL_LIN[i].b), 'the two ends differ');
  }
  assert.ok(WHEEL.some((w) => w.heat <= 0.15) && WHEEL.some((w) => w.heat >= 0.85), 'cool and deep pairs and hot and bright ones');
});

test('a sequence never repeats a pair and never picks a neighbour of the last one', () => {
  for (let seed = 0; seed < 200; seed++) {
    const seq = toneSequence(SONG, seed * 7919);
    assert.equal(seq.length, SONG.length);
    for (let i = 0; i < seq.length; i++) {
      assert.ok(seq[i] >= 0 && seq[i] < WHEEL.length);
      if (i) assert.equal(nearOnWheel(seq[i], seq[i - 1]), false, `seed ${seed} section ${i}: ${WHEEL[seq[i - 1]].id} then ${WHEEL[seq[i]].id}`);
    }
  }
});

test('the same sections and seed give the same tones on every run, and another level may differ', () => {
  const s = seedOf('113466:track');
  assert.equal(seedOf('113466:track'), s);
  assert.deepEqual(toneSequence(SONG, s), toneSequence(SONG, s));
  assert.deepEqual(toneSequence(SONG.map((x) => ({ ...x })), s), toneSequence(SONG, s), 'a copy of the sections, the same tones');
  let differs = 0;
  for (let k = 0; k < 20; k++) if (toneSequence(SONG, seedOf('video' + k)).join() !== toneSequence(SONG, s).join()) differs++;
  assert.ok(differs > 10, 'the seed matters');
  assert.deepEqual(toneSequence([], s), []);
  assert.deepEqual(toneSequence(null, s), []);
});

test('calm sections lean to the cool and deep pairs, intense ones to the hot and bright', () => {
  // the first section, with nothing before it to avoid
  for (let seed = 0; seed < 100; seed++) {
    const calm = toneSequence([{ t: 0, kind: 'break', energy: 0.15 }], seed)[0];
    const hot = toneSequence([{ t: 0, kind: 'drop', energy: 0.95 }], seed)[0];
    assert.ok(WHEEL[calm].heat <= 0.3, `seed ${seed}: a calm first section is cool (${WHEEL[calm].id})`);
    assert.ok(WHEEL[hot].heat >= 0.7, `seed ${seed}: an intense first section is hot (${WHEEL[hot].id})`);
  }
  // over a song that swings between calm and intense: the heat of the picks follows the want
  const swing = secs(Array.from({ length: 24 }, (_, i) => (i % 2 ? ['drop', 0.95] : ['break', 0.15])));
  let calmHeat = 0, hotHeat = 0, n = 0;
  for (let seed = 0; seed < 60; seed++) {
    const seq = toneSequence(swing, seed);
    seq.forEach((w, i) => { if (i % 2) hotHeat += WHEEL[w].heat; else calmHeat += WHEEL[w].heat; });
    n += 12;
  }
  assert.ok(hotHeat / n - calmHeat / n > 0.4, `intense ${(hotHeat / n).toFixed(2)} against calm ${(calmHeat / n).toFixed(2)}`);
  assert.ok(wantOf({ kind: 'drop', energy: 0.8 }) > wantOf({ kind: 'break', energy: 0.8 }), 'the kind leans the want');
  assert.equal(wantOf(null), 0.5);
});
