// Lane TONE (round 6): every lane that lights the room takes its colour from cut.tone, through the two functions of
// sync/tone.js they call: tonePalette (the shell's theme: the collage's halos, film and steam edges, the backdrop; the
// air: the floor spiral, mist, dust, breath; the hud's glow, waveform and rim) and toneRole (every frame: the light
// shell's hot end, the steam's cool and hot). Each follows the pair's hues, follows the crossing, and two sections in a
// row paint two plainly different rooms.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createCut } from '../core/contract.js';
import { tonesFor } from '../../shell/theme.js';
import { WHEEL, WHEEL_LIN, nearOnWheel, toneRole, tonePalette, wheelPalette, createToneRoom, toSrgb } from '../sync/tone.js';

const hueRgb = (r, g, b) => {
  const mx = Math.max(r, g, b), mn = Math.min(r, g, b), d = mx - mn;
  if (d < 1e-9) return null;
  const h = mx === r ? (g - b) / d + (g < b ? 6 : 0) : mx === g ? (b - r) / d + 2 : (r - g) / d + 4;
  return h * 60;
};
const hueLin = (c) => hueRgb(toSrgb(c.r), toSrgb(c.g), toSrgb(c.b));
const hueHex = (hex) => { const n = parseInt(hex.slice(1), 16); return hueRgb(((n >> 16) & 255) / 255, ((n >> 8) & 255) / 255, (n & 255) / 255); };
const gap = (x, y) => { const d = Math.abs(x - y) % 360; return d > 180 ? 360 - d : d; };

test('toneRole (the light shell\'s hot, the steam\'s cool and hot) takes the hue of the tone in force', () => {
  const cut = createCut();
  const out = { r: 0, g: 0, b: 0 };
  for (let i = 0; i < WHEEL.length; i++) {
    Object.assign(cut.tone.a, WHEEL_LIN[i].a); Object.assign(cut.tone.b, WHEEL_LIN[i].b);
    toneRole('hot', cut.tone, out);
    assert.ok(gap(hueLin(out), hueLin(cut.tone.a)) < 3, `${WHEEL[i].id}: hot is a's hue`);
    toneRole('soft', cut.tone, out);
    assert.ok(gap(hueLin(out), hueLin(cut.tone.b)) < 3, `${WHEEL[i].id}: soft is b's hue`);
  }
});

test('tonePalette (the shell, the air, the hud) is the pair: accent a, second b, and the theme sites follow', () => {
  for (let i = 0; i < WHEEL.length; i++) {
    const { a, b } = WHEEL_LIN[i];
    const pal = tonePalette(a, b);
    assert.ok(gap(hueHex(pal.accent), hueLin(a)) < 4, `${WHEEL[i].id} accent`);
    assert.ok(gap(hueHex(pal.second), hueLin(b)) < 4, `${WHEEL[i].id} second`);
    for (const r of ['hot', 'deep']) assert.ok(gap(hueHex(pal[r]), hueLin(a)) < 6, `${WHEEL[i].id} ${r}`);
    for (const r of ['soft', 'ground', 'ink']) assert.ok(gap(hueHex(pal[r]), hueLin(b)) < 8, `${WHEEL[i].id} ${r}`);
    // the shell's theme: the collage's halo (accent) and the steam on the tiles take a's hue, the film runs between the
    // pair's own tones (no trance rainbow)
    const t = tonesFor(pal);
    assert.ok(gap(hueRgb(...t.accent), hueLin(a)) < 6, `${WHEEL[i].id}: the tiles' halo`);
    assert.ok(gap(hueRgb(...t.steam), hueLin(a)) < 8, `${WHEEL[i].id}: the steam`);
    assert.equal(t.iri, 0);
  }
});

test('two sections in a row paint two plainly different rooms', () => {
  for (let i = 0; i < WHEEL.length; i++) {
    for (let j = 0; j < WHEEL.length; j++) {
      if (nearOnWheel(i, j)) continue;
      const p = wheelPalette(i), q = wheelPalette(j);
      assert.ok(gap(hueHex(p.accent), hueHex(q.accent)) >= 40, `${WHEEL[i].id} then ${WHEEL[j].id}: accents ${p.accent} ${q.accent}`);
      assert.ok(gap(hueRgb(...tonesFor(p).steam), hueRgb(...tonesFor(q).steam)) >= 40, `${WHEEL[i].id} then ${WHEEL[j].id}: the steam`);
    }
  }
});

test('through a crossing, a lane reading toneRole every frame moves from the old tone to the new without a jump', () => {
  const cut = createCut();
  const room = createToneRoom(cut.tone);
  const sections = [{ t: 0, kind: 'drop', energy: 0.95 }, { t: 4, kind: 'break', energy: 0.1 }];
  room.setSections(sections, 11);
  for (let t = 0; t < 2; t += 1 / 60) room.step(0, t, 0.5);
  const first = tonePalette(WHEEL_LIN[room.seq[0]].a, WHEEL_LIN[room.seq[0]].b);
  const hot = { r: 0, g: 0, b: 0 }, prev = { r: 0, g: 0, b: 0 };
  toneRole('hot', cut.tone, prev);
  let biggest = 0;
  for (let t = 4; t < 5.5; t += 1 / 72) {
    room.step(1, t, 0.5);
    toneRole('hot', cut.tone, hot);
    biggest = Math.max(biggest, Math.abs(hot.r - prev.r) + Math.abs(hot.g - prev.g) + Math.abs(hot.b - prev.b));
    Object.assign(prev, hot);
  }
  assert.ok(biggest < 0.08, `the largest step in a frame ${biggest.toFixed(3)}`);
  const end = { r: 0, g: 0, b: 0 };
  toneRole('hot', { a: WHEEL_LIN[room.seq[1]].a, b: WHEEL_LIN[room.seq[1]].b }, end);
  assert.ok(Math.abs(hot.r - end.r) + Math.abs(hot.g - end.g) + Math.abs(hot.b - end.b) < 1e-9, 'it lands on the new tone');
  assert.notEqual(first.accent, tonePalette(WHEEL_LIN[room.seq[1]].a, WHEEL_LIN[room.seq[1]].b).accent);
});
