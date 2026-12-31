// Lane A, wave 3: the steam (CCP's Steam carried into the headset as a volume of puffs) and the steam edge that
// dissolves every tile into it. The billow, the amounts and their creep, the strength by distance to the watched
// tile, the momentum of the fog round it, the fade near the eye, and that a tile's edge cannot be found.
import test from 'node:test';
import assert from 'node:assert/strict';
import { tileAlpha, steamEdge, edgeAmount, EDGE, GUARD_OUT, TILE_FRAG, HERO_STEAM_GROW, DEPTH_ALPHA_STEAM } from '../shell/tileMaterial.js';
import { STEAM, MODES, FOG_CHOICES, FOG_DEFAULT, FOG_AMOUNTS, amountOf, LEVEL_KEYS, billow, fogNear, stepLevel, stepLevels,
  puffWeight, puffsDrawn, eyeFade, rimCreep, follow, puffHomes } from '../shell/fog.js';

const DEG = Math.PI / 180;

test('the fog option is an amount of the one steam look, light to thick, and off', () => {
  assert.deepEqual([...FOG_CHOICES], ['light', 'medium', 'thick', 'off']);
  assert.equal(FOG_DEFAULT, 'medium');
  assert.equal(amountOf('nonsense'), FOG_AMOUNTS.medium);
  for (const k of LEVEL_KEYS) {
    assert.equal(FOG_AMOUNTS.off[k], 0, k);
    assert.ok(FOG_AMOUNTS.light[k] > 0 && FOG_AMOUNTS.light[k] < FOG_AMOUNTS.medium[k] && FOG_AMOUNTS.medium[k] < FOG_AMOUNTS.thick[k], k);
  }
  assert.equal(MODES.length, 5, 'Steam\'s five standing swirls');
});

test('the billow never squeezes the fog, never takes it out of the band, and stays slow', () => {
  const v = { daz: 0, dy: 0 }, h = 1e-4;
  let max = 0;
  for (const t of [0, 7.3, 40, 123.4]) {
    for (let az = 0; az < 2 * Math.PI; az += 0.37) {
      for (let y = Math.sin(STEAM.elLo) + 0.02; y < Math.sin(STEAM.elHi) - 0.02; y += 0.09) {
        const at = (a, yy) => billow(a, Math.asin(yy), t, { daz: 0, dy: 0 });
        // divergence in (az, sin el), the sphere's own area measure
        const div = (at(az + h, y).daz - at(az - h, y).daz) / (2 * h) + (at(az, y + h).dy - at(az, y - h).dy) / (2 * h);
        assert.ok(Math.abs(div) < 1e-5, `divergence ${div}`);
        billow(az, Math.asin(y), t, v);
        const el = Math.asin(y);
        const speedDeg = Math.hypot(v.daz * Math.cos(el), v.dy / Math.cos(el)) / DEG;
        max = Math.max(max, speedDeg);
      }
      // on the band's edges nothing crosses
      assert.ok(Math.abs(billow(az, STEAM.elLo, t, v).dy) < 1e-12);
      assert.ok(Math.abs(billow(az, STEAM.elHi, t, v).dy) < 1e-9);
    }
  }
  assert.ok(max > 0.2 && max < 6, `the fastest the steam travels: ${max.toFixed(2)} degrees a second`);
});

test('the steam is thickest at the watched tile and thins with the angle from it', () => {
  assert.equal(fogNear(0, 1), 1);
  assert.equal(fogNear(0, 0), 0, 'nothing watched, nothing gathered');
  let prev = 1;
  for (let deg = 5; deg <= 120; deg += 5) {
    const v = fogNear(deg * DEG, 1);
    assert.ok(v < prev, `not thinner at ${deg} degrees`);
    prev = v;
  }
  assert.ok(fogNear(90 * DEG, 1) < 0.01);
  assert.ok(Math.abs(fogNear(10 * DEG, 0.5) - 0.5 * fogNear(10 * DEG, 1)) < 1e-12, 'it follows the tile as it eases forward');
  assert.ok(edgeAmount(1, 1) > edgeAmount(1, 0) && edgeAmount(0, 1) === 0 && edgeAmount(1, 1) <= 1);
});

test('an amount creeps in and clears out (no pop), and the puffs come in by rank', () => {
  const inQ = stepLevel(0, 1, 0.25), outQ = 1 - stepLevel(1, 0, 0.25);
  assert.ok(inQ > 0.05 && inQ < 0.2, `in ${inQ}`);
  assert.ok(outQ > inQ, 'the clearing is a little quicker than the creep');
  const lv = {};
  let maxStep = 0, last = 0;
  for (let k = 0; k < 1500; k++) { stepLevels(lv, 'thick', 1 / 90); maxStep = Math.max(maxStep, lv.alpha - last); last = lv.alpha; }
  for (const key of LEVEL_KEYS) assert.ok(Math.abs(lv[key] - FOG_AMOUNTS.thick[key]) < 1e-3, key);
  assert.ok(maxStep < 0.01, 'never more than a sliver a frame');
  for (let k = 0; k < 1500; k++) stepLevels(lv, 'off', 1 / 90);
  for (const key of LEVEL_KEYS) assert.equal(lv[key], 0, key);
  // by rank: the first puffs first, each one in softly, and the ones not yet due are not drawn at all
  assert.equal(puffWeight(0.9, 0.5), 0);
  assert.ok(puffWeight(0.1, 0.5) === 1 && puffWeight(0.45, 0.5) > 0 && puffWeight(0.45, 0.5) < 1);
  for (let c = 0; c <= 1; c += 0.05) {
    const n = 300, drawn = puffsDrawn(n, c);
    for (let i = drawn; i < n; i++) assert.equal(puffWeight(i / n, c), 0, `puff ${i} would show undrawn at ${c}`);
  }
  assert.equal(puffsDrawn(300, 1), 300);
  assert.equal(puffsDrawn(300, 0), 0);
});

test('round a newly watched tile the outer puffs come first, and the fog follows the tile with momentum', () => {
  assert.ok(rimCreep(1, 0.3) > 0.5 && rimCreep(0, 0.3) === 0, 'the outer first');
  assert.equal(rimCreep(0, 1), 1);
  assert.equal(rimCreep(1, 1), 1);
  // the follow: no jump, no overshoot from rest, near the target after a few momentum times
  let x = 0, v = 0, maxStep = 0;
  const out = [0, 0];
  for (let k = 0; k < 90 * 8; k++) {
    follow(x, v, 1, 1 / 90, STEAM.momentumS, out);
    maxStep = Math.max(maxStep, Math.abs(out[0] - x));
    assert.ok(out[0] <= 1 + 1e-9, 'never past the target');
    x = out[0]; v = out[1];
  }
  assert.ok(x > 0.98, `after 8 s ${x}`);
  assert.ok(maxStep < 0.02, 'a metre takes its time');
  follow(0, 0, 1, 0.9, STEAM.momentumS, out);
  assert.ok(out[0] > 0.1 && out[0] < 0.5, `after half a momentum time ${out[0]}`);
});

test('the puffs fill the band behind, among and in front of the tiles, the same every run, none near the eye', () => {
  const a = puffHomes(), b = puffHomes();
  assert.deepEqual(a, b);
  assert.equal(a.back.length, STEAM.back);
  assert.equal(a.front.length, STEAM.front);
  assert.equal(a.rim.length, STEAM.rim);
  for (const p of [...a.back, ...a.front]) {
    assert.ok(p.y >= Math.sin(STEAM.elLo) && p.y <= Math.sin(STEAM.elHi));
    assert.ok(p.r >= STEAM.rFront[0] && p.r <= STEAM.rBack[1]);
  }
  assert.ok(a.back.every((p) => p.r >= 6.5), 'behind the nearer tiles');
  assert.ok(a.front.some((p) => p.r < 5.5) && a.front.some((p) => p.r > 5.8), 'in front of and among the tiles');
  for (const p of a.rim) { assert.ok(p.k >= STEAM.rimK[0] && p.k <= STEAM.rimK[1] && p.depth <= STEAM.rimDepth[1]); }
  // ranks rise with the index (the first puffs are the ones a low amount shows)
  for (const L of [a.back, a.front, a.rim]) for (let i = 1; i < L.length; i++) assert.ok(L[i].rank > L[i - 1].rank);
  // the fade by the eye: gone before the near plane, whole a metre and a half out
  assert.equal(eyeFade(STEAM.eyeIn), 0);
  assert.equal(eyeFade(0.2), 0);
  assert.equal(eyeFade(STEAM.eyeFull), 1);
  assert.ok(eyeFade(1.2) > 0 && eyeFade(1.2) < 1);
  // a few hundred puffs, two triangles each
  assert.ok(2 * (STEAM.back + STEAM.front + STEAM.rim) < 2000);
});

test('with the steam on, the tile is still zero on its whole border and past its round guard, and never steps', () => {
  for (const fog of [0, 0.5, 1]) for (const near of [0, 1]) for (const hero of [0, 1]) for (const n2 of [-0.5, 0, 0.5]) for (const n3 of [-0.5, 0.5]) for (const melt of [0, 1, 2]) {
    const look = { melt, hero, n: 0.3, n2, n3, cover: 1, halo: 1, fog, near };
    for (let k = 0; k < 48; k++) {
      const th = (k / 48) * 2 * Math.PI;
      assert.equal(tileAlpha(GUARD_OUT * Math.cos(th), GUARD_OUT * Math.sin(th), look), 0);
      assert.equal(tileAlpha(Math.cos(th) > 0 ? 1 : -1, Math.sin(th), look), 0);
      let prev = tileAlpha(0, 0, look);
      for (let r = 0.01; r <= 1.0001; r += 0.01) {
        const a = tileAlpha(r * Math.cos(th), r * Math.sin(th), look);
        assert.ok(Math.abs(a - prev) < 0.12, `a step at r ${r.toFixed(2)} for ${JSON.stringify(look)}`);
        prev = a;
      }
    }
  }
});

test('no rim and no ring: with the steam on, the alpha only ever falls from the middle out', () => {
  for (const fog of [0.7, 0.88, 1]) for (const hero of [0, 1]) for (const n2 of [-0.5, 0, 0.5]) for (const n3 of [-0.5, 0, 0.5]) {
    let prev = 2;
    for (let r = 0; r <= 1.0001; r += 0.01) {
      const a = tileAlpha(r, 0, { melt: 1, hero, n: 0, n2, n3, cover: 1, halo: 1, fog, near: 1 });
      assert.ok(a <= prev + 1e-9, `the alpha rises again at r ${r.toFixed(2)} (a ring) for fog ${fog} hero ${hero}`);
      prev = a;
    }
  }
});

test('the edge is wide and uneven: a resting tile thins from near its middle, differently by its noise', () => {
  const at = (r, o) => tileAlpha(r, 0, { melt: 1, n: 0, cover: 1, ...o }, true).pic;
  // a resting tile at full steam: the picture is thinning by two thirds of its radius and nearly gone before the
  // guard (polish round 2026-12-10: the owner asked the pink fog pushed out, so the band starts at 0.45, not 0.16)
  assert.ok(at(0.4, { fog: 1, n2: 0 }) > 0.95);
  assert.ok(at(0.7, { fog: 1, n2: 0 }) < 0.75 && at(0.7, { fog: 1, n2: 0 }) > 0.2);
  assert.ok(at(0.92, { fog: 1, n2: 0 }) < 0.2);
  // the band is somewhere else on each tile and each moment (n2), so no line is ever in the same place
  assert.ok(Math.abs(at(0.7, { fog: 1, n2: -0.5 }) - at(0.7, { fog: 1, n2: 0.5 })) > 0.2);
  // the band is torn deeper in (n3) but never reaches back to the solid middle
  assert.ok(steamEdge(0.6, 0, 0.5) < steamEdge(0.6, 0, -0.5));
  assert.equal(steamEdge(0.6 * EDGE.in0, 0, 0.5), 1);
  // the watched tile keeps a clear middle to watch
  for (const n2 of [-0.5, 0, 0.5]) for (const n3 of [-0.5, 0.5]) {
    assert.equal(tileAlpha(0, 0, { hero: 1, fog: 1, near: 1, n2, n3 }, true).pic, 1);
    assert.ok(tileAlpha(0.3, 0, { hero: 1, fog: 1, near: 1, n2, n3 }, true).pic > 0.97, `n2 ${n2} n3 ${n3}`);
  }
  // the watched tile is drawn bigger with the steam on, so its clear middle is as large as the wave 2 one (the
  // feather kept the picture whole to about 0.55 of its radius) and its band reaches past where its edge was
  assert.ok(EDGE.heroIn0 * (1 + HERO_STEAM_GROW) >= 0.55);
  // (polish round: 0.97 x 1.18 = 1.14, was 1.31 before the owner asked the watched tile 10 % smaller)
  assert.ok(GUARD_OUT * (1 + HERO_STEAM_GROW) > 1.1);
  // its depth copy cuts what lies behind only where the picture is all but opaque, so no dark oval can show
  assert.ok(DEPTH_ALPHA_STEAM >= 0.98 && TILE_FRAG.includes(DEPTH_ALPHA_STEAM.toFixed(3)));
  // off is the wave 2 edge, unchanged
  assert.equal(at(0.6, { fog: 0, n2: 0.5, n3: 0.5 }), at(0.6, { fog: 0, n2: -0.5, n3: -0.5 }));
  // the shader carries the same constants and skips past the guard
  assert.ok(TILE_FRAG.includes(EDGE.warp.toFixed(3)) && TILE_FRAG.includes('discard'));
});
