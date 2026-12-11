// Lane TONE (round 6): a tone never lights the room more than today's pink. Every end of a pair is held at today's
// accent and every pair's mean at today's pink pair, every role of a tone's palette at the same role of the trance
// palette (the room as it was), the shell's theme sites it paints sum to no more light than trance's, and a role
// read every frame from a crossing (cut.tone between two pairs) keeps its cap too.
import test from 'node:test';
import assert from 'node:assert/strict';
import { PALETTES, PALETTE_ROLES } from '../../core/palette.js';
import { WHEEL, WHEEL_LIN, END_CAP, PAIR_MEAN_CAP, ROLE_CAP, lum, roleOf, tonePalette, wheelPalette, siteLight, toLin, capPair, BIG_SITES, airLight } from '../sync/tone.js';
import { tonesFor } from '../../shell/theme.js';

const hexLum = (hex) => { const n = parseInt(hex.slice(1), 16); return lum({ r: toLin(((n >> 16) & 255) / 255), g: toLin(((n >> 8) & 255) / 255), b: toLin((n & 255) / 255) }); };

test('the caps are today\'s room: the trance palette\'s roles and its pink pair', () => {
  for (const r of PALETTE_ROLES) assert.ok(Math.abs(ROLE_CAP[r] - hexLum(PALETTES.trance[r])) < 1e-9, r);
  assert.equal(END_CAP, ROLE_CAP.accent);
  assert.ok(PAIR_MEAN_CAP <= END_CAP);
  assert.ok(siteLight(PALETTES.trance) > 0.999 && siteLight(PALETTES.trance) < 1.001, 'trance itself is the measure');
});

test('every pair of the wheel: each end no brighter than today\'s accent, the pair\'s mean no brighter than today\'s pink', () => {
  for (let i = 0; i < WHEEL.length; i++) {
    const { a, b } = WHEEL_LIN[i];
    assert.ok(lum(a) <= END_CAP + 1e-9, WHEEL[i].id + ' a');
    assert.ok(lum(b) <= END_CAP + 1e-9, WHEEL[i].id + ' b');
    assert.ok((lum(a) + lum(b)) / 2 <= PAIR_MEAN_CAP + 1e-9, WHEEL[i].id + ' mean');
  }
  // a cap lowers the light and keeps the hue: a bright cyan stays cyan
  const c = capPair({ r: 0, g: 0.8, b: 1 }, { r: 0, g: 0.8, b: 1 });
  assert.ok(lum(c.a) <= END_CAP + 1e-9);
  assert.equal(c.a.r, 0);
  assert.ok(Math.abs(c.a.g / c.a.b - 0.8) < 1e-9);
});

test('every role of every tone\'s palette is no brighter than the trance role, and the theme sites sum to no more than today', () => {
  const rows = [];
  for (let i = 0; i < WHEEL.length; i++) {
    const pal = wheelPalette(i);
    for (const r of PALETTE_ROLES) {
      assert.match(pal[r], /^#[0-9a-f]{6}$/);
      assert.ok(hexLum(pal[r]) <= ROLE_CAP[r] * 1.02 + 2e-3, `${WHEEL[i].id} ${r}: ${hexLum(pal[r]).toFixed(3)} over ${ROLE_CAP[r].toFixed(3)}`);
    }
    const s = siteLight(pal);
    rows.push(WHEEL[i].id + ' ' + s.toFixed(2));
    assert.ok(s <= 1.0, `${WHEEL[i].id}: the shell's sites light ${s.toFixed(3)} of today's`);
  }
  assert.equal(rows.length, WHEEL.length);
});

test('the sites that cover most of the view are each held at their trance light, and the air on the whole too', () => {
  const sLum = (c) => lum({ r: toLin(c[0]), g: toLin(c[1]), b: toLin(c[2]) });
  const trance = tonesFor(PALETTES.trance);
  for (let i = 0; i < WHEEL.length; i++) {
    const pal = wheelPalette(i), t = tonesFor(pal);
    for (const k of BIG_SITES) assert.ok(sLum(t[k]) <= sLum(trance[k]) * 1.01 + 1e-4, `${WHEEL[i].id} ${k}`);
    const air = Object.values(airLight(pal));
    const mean = air.reduce((x, y) => x + y, 0) / air.length;
    assert.ok(mean <= 1.0, `${WHEEL[i].id}: the air's colours light ${mean.toFixed(2)} of today's on average`);
  }
});

test('a role read in the middle of a crossing keeps its cap, and roleOf allocates nothing', () => {
  const out = { r: 0, g: 0, b: 0 };
  for (let i = 0; i < WHEEL.length; i++) {
    for (let j = 0; j < WHEEL.length; j++) {
      for (const k of [0.25, 0.5, 0.75]) {
        const mix = (x, y) => ({ r: x.r + (y.r - x.r) * k, g: x.g + (y.g - x.g) * k, b: x.b + (y.b - x.b) * k });
        const a = mix(WHEEL_LIN[i].a, WHEEL_LIN[j].a), b = mix(WHEEL_LIN[i].b, WHEEL_LIN[j].b);
        for (const r of PALETTE_ROLES) {
          const back = roleOf(r, a, b, out);
          assert.equal(back, out);
          assert.ok(lum(out) <= ROLE_CAP[r] + 1e-9, `${r} between ${WHEEL[i].id} and ${WHEEL[j].id}`);
        }
      }
    }
  }
  // the tonePalette of the stand-in pink pair is a pink room, no brighter than trance
  const pink = tonePalette({ r: 1, g: 0.41, b: 0.71 }, { r: 0.62, g: 0.36, b: 1 });
  assert.ok(siteLight(pink) <= 1.0);
});
