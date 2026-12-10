// Polish round 2026-12-10, lane DOME: the pink fog pushed out from the pictures, and the watched tile 10 % smaller as
// seen. The owner: "The images on the dome are cut on the edges too much, I can barely tell most of the image couse
// of the pink fog around, we should push the pink fog out a bit, keep it tho - also we could probably have the images
// that come closer when we look be slightly smaller (lets say 10%), atm theyare too close to the pov".
import test from 'node:test';
import assert from 'node:assert/strict';
import { tileAlpha, EDGE, HERO_STEAM_GROW, heroSeenDeg, TILE_FRAG } from '../shell/tileMaterial.js';
import { HERO } from '../shell/tiles.js';
import { STEAM } from '../shell/fog.js';

// the share of a tile's square that reads: alpha at least `at` (the noise at its middle value)
function share(look, at = 0.5, N = 121) {
  let hit = 0;
  for (let i = 0; i < N; i++) for (let j = 0; j < N; j++) {
    if (tileAlpha(-1 + 2 * i / (N - 1), -1 + 2 * j / (N - 1), { melt: 1, cover: 1, halo: 0, ...look }) >= at) hit++;
  }
  return hit / (N * N);
}
const MEDIUM = 0.88;   // the default amount's eased edge level (fog.js FOG_AMOUNTS.medium.edge)
// measured on the base (23cc87ecb7) with the same function: a resting tile at medium read at half alpha over 0.254 of
// its square and at 0.8 over 0.112; the watched tile read 0.70 of its radius and was drawn 60 x 1.308 degrees wide
const BASE = Object.freeze({ rest50: 0.254, rest80: 0.112, heroSeenWide: 60 * (1 + 0.35 * MEDIUM) * 0.7, heroSeenTall: 70 * (1 + 0.35 * MEDIUM) * 0.7 });

test('the steam keeps clear of most of a resting picture: half again as much of it reads at half alpha, twice as much nearly solid', () => {
  const s50 = share({ fog: MEDIUM, near: 0 }), s80 = share({ fog: MEDIUM, near: 0 }, 0.8);
  assert.ok(s50 >= BASE.rest50 * 1.45, `half alpha over ${s50.toFixed(3)} of the square (base ${BASE.rest50})`);
  assert.ok(s80 >= BASE.rest80 * 2, `0.8 alpha over ${s80.toFixed(3)} (base ${BASE.rest80})`);
  // and the fog is kept: the outer band still dissolves into it, the edge is still the steam's at every amount
  assert.ok(share({ fog: MEDIUM, near: 0 }) < share({ fog: 0, near: 0 }) + 0.02, 'the steam still takes the edge, it never shows more than no steam');
  assert.ok(tileAlpha(0.9, 0, { melt: 1, cover: 1, fog: MEDIUM }) < 0.35);
  assert.ok(tileAlpha(0.4, 0, { melt: 1, cover: 1, fog: MEDIUM }) > 0.95);
});

test('the band starts further out and still wanders and tears, so no line can be found', () => {
  assert.ok(EDGE.in0 >= 0.4 && EDGE.out <= 1 && EDGE.out - EDGE.in0 >= 0.45, 'a wide band, not a line');
  const at = (r, n2, n3 = 0) => tileAlpha(r, 0, { melt: 1, n: 0, cover: 1, fog: 1, n2, n3 }, true).pic;
  assert.ok(Math.abs(at(0.72, -0.5) - at(0.72, 0.5)) > 0.2, 'the band moves with the slow noise');
  assert.ok(at(0.8, 0, 0.5) < at(0.8, 0, -0.5), 'and is torn by the fine one');
  // the shader carries the new numbers
  for (const v of [EDGE.in0, EDGE.out, EDGE.heroIn0, EDGE.heroOut, EDGE.tear]) assert.ok(TILE_FRAG.includes(v.toFixed(3)), String(v));
});

test('the watched tile reads 10 % smaller as seen from the seat, wide and tall', () => {
  const wide = heroSeenDeg(HERO.widthDeg, MEDIUM);
  const tall = heroSeenDeg(HERO.maxHDeg, MEDIUM);
  assert.ok(Math.abs(wide / BASE.heroSeenWide - 0.9) < 0.025, `seen ${wide.toFixed(1)} deg wide, base ${BASE.heroSeenWide.toFixed(1)}`);
  assert.ok(Math.abs(tall / BASE.heroSeenTall - 0.9) < 0.025, `seen ${tall.toFixed(1)} deg tall, base ${BASE.heroSeenTall.toFixed(1)}`);
  // with the steam off it is plainly nine tenths of its old spans
  assert.ok(Math.abs(HERO.widthDeg / 60 - 0.9) < 1e-9 && Math.abs(HERO.maxHDeg / 70 - 0.9) < 1e-9 && Math.abs(HERO.minHDeg / 38 - 0.9) < 1e-9);
  // and still drawn a little bigger with the steam, so its clear middle stays large
  assert.ok(HERO_STEAM_GROW > 0 && EDGE.heroIn0 * (1 + HERO_STEAM_GROW) >= 0.65);
});

test('the puffs round the watched tile sit out over its band, not over the middle it shows', () => {
  assert.ok(STEAM.rimK[0] >= 0.7 && STEAM.rimK[1] > STEAM.rimK[0]);
  // the innermost puff's centre lies where the watched picture is already thinning (at medium)
  const a = tileAlpha(STEAM.rimK[0], 0, { melt: 1, hero: 1, n: 0, cover: 1, fog: MEDIUM, near: 1 });
  assert.ok(a < 0.9, `alpha ${a.toFixed(2)} under the innermost rim puff`);
});
