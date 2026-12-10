// Lane A: the dome's layout, the tile shader's pure helpers, the tilt placement and the dip to dark.
import test from 'node:test';
import assert from 'node:assert/strict';
import { ROOM } from '../core/state.js';
import { computeLayout, dirOf, anglesOf, tileAt, angleBetween, BAND_COUNTS, DEG, DENSITY_DEFAULT } from '../shell/layout.js';
import { bambiFeather, coverFit, meltCode, MELT_CHOICES } from '../shell/tileMaterial.js';
import { worldPlacement, createDip, DIP, SURFACE_S } from '../core/dip.js';

test('each density gives its count of tiles, thinning toward the top', () => {
  for (const d of ['18', '24', '32']) {
    const L = computeLayout(d, ROOM);
    assert.equal(L.length, Number(d));
    const counts = BAND_COUNTS[d];
    assert.ok(counts[0] > counts[1] && counts[1] > counts[2], 'fewer tiles per band going up');
  }
  assert.equal(computeLayout('nonsense', ROOM).length, Number(DENSITY_DEFAULT), 'anything else is the default (wave 4: 56)');
});

test('the bands run from about 10 degrees under the horizon to about 70 above, and neighbours overlap', () => {
  const L = computeLayout('24', ROOM);
  const low = Math.min(...L.map((t) => (t.el - t.h / 2) / DEG));
  const high = Math.max(...L.map((t) => (t.el + t.h / 2) / DEG));
  assert.ok(low < -8 && low > -16, `lowest edge ${low}`);
  assert.ok(high > 60 && high < 75, `highest edge ${high}`);
  for (const t of L) {
    const band = L.filter((u) => u.band === t.band);
    assert.ok(t.w * band.length > 2 * Math.PI * 1.2, 'each band covers more than its circle: tiles overlap');
  }
});

test('radii sit between tileNear and tileFar and two neighbours in a band never share one', () => {
  const L = computeLayout('24', ROOM);
  for (const t of L) assert.ok(t.r >= ROOM.tileNear && t.r <= ROOM.tileFar);
  for (const t of L) {
    const band = L.filter((u) => u.band === t.band);
    const next = band[(t.lane + 1) % band.length];
    assert.ok(Math.abs(next.r - t.r) > 0.1, `lane ${t.lane} of band ${t.band}`);
  }
});

test('directions and angles agree, and az 0 is straight ahead', () => {
  const d = dirOf(0, 0);
  assert.ok(Math.abs(d.z + 1) < 1e-9 && Math.abs(d.x) < 1e-9);
  for (const [az, el] of [[0.3, 0.2], [-2.5, 0.9], [3.0, -0.1]]) {
    const v = dirOf(az, el), a = anglesOf(v.x * 4, v.y * 4, v.z * 4);
    assert.ok(Math.abs(a.az - az) < 1e-9 && Math.abs(a.el - el) < 1e-9);
  }
  assert.ok(Math.abs(angleBetween(0, 0, Math.PI, 0) - Math.PI) < 1e-9);
});

test('tileAt finds the nearest tile under the gaze and keeps the preferred one while it still holds the gaze', () => {
  const tiles = [
    { az: 0, el: 0, w: 0.6, h: 0.6, r: 6.5 },
    { az: 0.1, el: 0, w: 0.6, h: 0.6, r: 5.6 },
    { az: 2, el: 0, w: 0.4, h: 0.4, r: 6 },
  ];
  assert.equal(tileAt(tiles, 0.05, 0), 1, 'the nearer of two overlapping tiles');
  assert.equal(tileAt(tiles, 0.05, 0, { prefer: 0 }), 0, 'the focused one keeps the gaze');
  assert.equal(tileAt(tiles, -1.2, 0), -1);
  assert.equal(tileAt(tiles, 0.27, 0, { inner: 0.8 }), 1, 'only the middle 80 percent counts');
  assert.equal(tileAt(tiles, -0.27, 0, { inner: 0.8 }), -1);
});

test('the feather is the Bambi curve and the cover fit crops, never letterboxes', () => {
  assert.equal(bambiFeather(0), 1);
  assert.equal(bambiFeather(0.44), 1);
  assert.ok(Math.abs(bambiFeather(0.59) - 0.86) < 1e-9);
  assert.ok(Math.abs(bambiFeather(0.81) - 0.37) < 1e-9);
  assert.equal(bambiFeather(1), 0);
  const wide = coverFit(2, 1), tall = coverFit(0.5, 1);
  assert.deepEqual(wide.slice(0, 2), [0.5, 1]);
  assert.ok(Math.abs(wide[2] - 0.25) < 1e-9);
  assert.deepEqual(tall.slice(0, 2), [1, 0.5]);
  assert.deepEqual(MELT_CHOICES, ['feather', 'liquid', 'film']);
  assert.equal(meltCode('liquid'), 1);
  assert.equal(meltCode('???'), 0);
});

test('the tilt turns the world about the head, which stays at the dome centre', () => {
  for (const rad of [0, 0.5, 1.2]) {
    const p = worldPlacement(rad);
    // the centre (0, centreY, 0) rotated about X by rad, then moved by the placement, lands on the origin
    const y = ROOM.centreY * Math.cos(rad) + p.y, z = ROOM.centreY * Math.sin(rad) + p.z;
    assert.ok(Math.abs(y) < 1e-9 && Math.abs(z) < 1e-9);
  }
});

test('the dip goes dark, turns the world once at full dark, and comes back; surfacing stays dark', () => {
  const dip = createDip();
  let applied = 0;
  dip.start(() => applied++);
  let t = 0;
  while (dip.phase !== 'hold' && t < 5) { dip.step(1 / 90); t += 1 / 90; }
  assert.equal(applied, 1);
  assert.ok(t >= DIP.inS - 0.02 && t <= DIP.inS + 0.03, 'no faster than its ease in');
  for (let k = 0; k < 200; k++) dip.step(1 / 90);
  assert.equal(dip.phase, 'idle');
  assert.equal(dip.level, 0);
  assert.equal(applied, 1);
  dip.surface();
  for (let k = 0; k < Math.ceil(SURFACE_S * 90) + 5; k++) dip.step(1 / 90);
  assert.equal(dip.level, 1);
  dip.start(() => applied++);
  dip.step(1);
  assert.equal(dip.phase, 'surface', 'a tilt during the surfacing never lifts the dark');
});
