// Lane BOLT: where lightning runs on the collage (show/boltPath.js): the round edges of the pictures, never the grid.
import test from 'node:test';
import assert from 'node:assert/strict';
import { computeLayout, bandsOf, BAND_COUNTS, DENSITY_CHOICES } from '../../shell/layout.js';
import { tileAlpha } from '../../shell/tileMaterial.js';
import { ROOM } from '../../core/state.js';
import { seamGraph, createWalker, patchOf, pointOn, deepest, EDGE } from '../show/boltPath.js';

const DEG = Math.PI / 180;
const graphOf = (density) => seamGraph(computeLayout(density, ROOM), bandsOf(density));
function rng(seed) {
  let s = seed >>> 0;
  return () => { s = (s + 0x6d2b79f5) >>> 0; let t = s; t = Math.imul(t ^ (t >>> 15), t | 1); t ^= t + Math.imul(t ^ (t >>> 7), t | 61); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
}
/** A start on a tile's edge ring that lies in the seam band, as the field picks one. */
function startOn(g, tile, rnd) {
  const D = { r: 0, i: -1 };
  for (let a = 0; a < 16; a++) {
    const th = rnd() * Math.PI * 2;
    const A = pointOn(g.tiles[tile], th, EDGE.r);
    deepest(g, A.az, A.el, undefined, D, tile);
    if (D.i >= 0 && D.r < EDGE.jump) continue;
    deepest(g, A.az, A.el, undefined, D);
    if (D.r < EDGE.bandLo || D.r > EDGE.bandHi || A.el < -12 * DEG || A.el > 72 * DEG) continue;
    return { tile, th, dir: rnd() < 0.5 ? 1 : -1 };
  }
  return null;
}
/** Many walks over a density: calls fn(W) for each. */
function walks(density, count, seed, fn, pieceDeg = 0.6) {
  const g = graphOf(density);
  const W = createWalker(256);
  const rnd = rng(seed);
  let made = 0;
  for (let w = 0; w < count * 3 && made < count; w++) {
    const tile = Math.floor(rnd() * g.tiles.length);
    if (g.tiles[tile].band > 3) continue;
    const st = startOn(g, tile, rnd);
    if (!st) continue;
    const n = W.walk(g, undefined, st, 25 + rnd() * 55, rnd, 0, pieceDeg);
    if (n < 3) continue;
    made++;
    fn(W, g);
  }
  return made;
}
const flat = (W, k) => ({ x: Math.atan2(Math.sin(W.az[k] - W.az[k - 1]), Math.cos(W.az[k] - W.az[k - 1])) * Math.cos(W.el[k - 1]), y: W.el[k] - W.el[k - 1] });

test('the seam geometry is every tile\'s round edge, from the dome\'s own layout, at every density', () => {
  for (const d of DENSITY_CHOICES) {
    const layout = computeLayout(d, ROOM);
    const g = seamGraph(layout, bandsOf(d));
    assert.equal(g.tiles.length, BAND_COUNTS[d].reduce((a, b) => a + b, 0), d);
    assert.equal(g.bands, BAND_COUNTS[d].length, d);
    g.tiles.forEach((t, k) => {
      assert.ok(Math.abs(t.a - (layout[k].w * EDGE.scale) / 2) < 1e-12 && Math.abs(t.b - (layout[k].h * EDGE.scale) / 2) < 1e-12);
    });
  }
});

test('a point on a tile\'s ring reads back at that radius, and the ring is where its picture melts', () => {
  const g = graphOf('56');
  for (const t of g.tiles.slice(0, 12)) {
    for (let th = 0; th < 6.28; th += 0.7) {
      const A = pointOn(t, th, EDGE.r);
      const pp = { px: 0, py: 0 };
      assert.ok(Math.abs(patchOf(t, A.az, A.el, undefined, pp) - EDGE.r) < 1e-9);
      assert.ok(Math.abs(Math.atan2(pp.py, pp.px) - Math.atan2(Math.sin(th), Math.cos(th))) < 1e-9);
    }
  }
  // the ring sits in the picture's soft edge (tileMaterial's own mask): well under its solid middle, above nothing
  const inner = tileAlpha(0.3, 0, { melt: 0 }), ring = tileAlpha(EDGE.r, 0, { melt: 0 });
  assert.ok(ring < 0.6 * inner && ring > 0.05, 'ring alpha ' + ring);
});

test('a bolt keeps to the seam band: never inside a picture\'s solid middle, never out in empty sky', () => {
  for (const d of ['40', '56', '72']) {
    let pts = 0;
    const D = { r: 0, i: -1 };
    walks(d, 120, 11, (W, g) => {
      for (let k = 0; k < W.n; k++) {
        deepest(g, W.az[k], W.el[k], undefined, D);
        assert.ok(D.r >= EDGE.bandLo - 1e-9, d + ': a vertex inside a picture (r ' + D.r.toFixed(3) + ')');
        assert.ok(D.r <= EDGE.bandHi + 1e-9, d + ': a vertex in empty sky (r ' + D.r.toFixed(3) + ')');
        pts++;
      }
    });
    assert.ok(pts > 5000, d + ' walked ' + pts);
  }
});

test('a bolt bends round a tile\'s rounded corner, close along its ring', () => {
  let bent = 0, total = 0;
  walks('56', 120, 23, (W, g) => {
    total++;
    // the longest stretch that follows one tile: how far round its ring it goes, and how much the path turns
    let best = 0;
    for (let a = 0; a < W.n;) {
      let b = a;
      while (b + 1 < W.n && W.tile[b + 1] === W.tile[a]) b++;
      if (b - a >= 8) {
        const t = g.tiles[W.tile[a]];
        const pp = { px: 0, py: 0 };
        let near = 0;
        const th = [];
        for (let k = a; k <= b; k++) { const r = patchOf(t, W.az[k], W.el[k], undefined, pp); if (Math.abs(r - EDGE.r) < 0.25) near++; th.push(Math.atan2(pp.py, pp.px)); }
        let sweep = 0;
        for (let k = 1; k < th.length; k++) sweep += Math.atan2(Math.sin(th[k] - th[k - 1]), Math.cos(th[k] - th[k - 1]));
        // the chord's heading at each end of the stretch
        const q = Math.max(2, Math.floor((b - a) / 4));
        const h0 = Math.atan2(W.el[a + q] - W.el[a], Math.atan2(Math.sin(W.az[a + q] - W.az[a]), Math.cos(W.az[a + q] - W.az[a])) * Math.cos(W.el[a]));
        const h1 = Math.atan2(W.el[b] - W.el[b - q], Math.atan2(Math.sin(W.az[b] - W.az[b - q]), Math.cos(W.az[b] - W.az[b - q])) * Math.cos(W.el[b - q]));
        const turn = Math.abs(Math.atan2(Math.sin(h1 - h0), Math.cos(h1 - h0)));
        if (near / th.length > 0.9 && Math.abs(sweep) > 35 * DEG && turn > 25 * DEG) best = 1;
      }
      a = b + 1;
    }
    bent += best;
  });
  assert.ok(total >= 100);
  assert.ok(bent / total > 0.6, 'bolts that curl round a corner: ' + bent + ' of ' + total);
});

test('a bolt fractures: no straight run longer than a short piece, and its pieces do not line up with a grid', () => {
  let maxRun = 0, axis = 0, segs = 0;
  walks('56', 150, 5, (W) => {
    let run = 0;
    for (let k = 1; k < W.n; k++) {
      const v = flat(W, k), L = Math.hypot(v.x, v.y) / DEG;
      segs++;
      const h = (Math.atan2(v.y, v.x) / DEG + 360) % 90;
      if (h < 5 || h > 85) axis++;
      if (k >= 2) {
        const u = flat(W, k - 1);
        const turn = Math.abs(Math.atan2(u.x * v.y - u.y * v.x, u.x * v.x + u.y * v.y)) / DEG;
        run = turn < 4 ? run + L : L;
      } else run = L;
      if (run > maxRun) maxRun = run;
    }
  });
  assert.ok(maxRun < 3.2, 'longest straight run ' + maxRun.toFixed(2) + ' degrees');
  // pieces within 5 degrees of level or plumb: what random headings give (about 11 percent), not a grid's all
  assert.ok(axis / segs < 0.2, 'share along the grid ' + (axis / segs).toFixed(3));
});

test('two strikes on the same seam never take the same path; the same seed gives the same path', () => {
  const g = graphOf('56');
  const st = startOn(g, 3, rng(1)) || startOn(g, 4, rng(1));
  assert.ok(st);
  const run = (seed) => { const W = createWalker(256); const n = W.walk(g, undefined, { ...st }, 40, rng(seed), 0, 0.6); return { n, az: Array.from(W.az.slice(0, n)), el: Array.from(W.el.slice(0, n)) }; };
  const a = run(101), b = run(101), c = run(102);
  assert.deepEqual(a, b, 'the same seed, the same bolt');
  assert.ok(a.n > 10 && c.n > 10);
  // the second strike from the very same start wanders off another way: its points are far from the first's
  let far = 0;
  const m = Math.min(a.n, c.n);
  for (let k = Math.floor(m / 3); k < m; k++) if (Math.hypot(a.az[k] - c.az[k], a.el[k] - c.el[k]) > 0.5 * DEG) far++;
  assert.ok(far > (m - Math.floor(m / 3)) / 2, 'paths differ: ' + far + ' of ' + (m - Math.floor(m / 3)));
});

test('a walk crosses to the next picture where its ring passes under it', () => {
  let crossings = 0, n = 0;
  walks('56', 80, 9, (W) => { crossings += W.crossings; n++; });
  assert.ok(crossings / n > 0.8, 'crossings per bolt ' + (crossings / n).toFixed(2));
});
