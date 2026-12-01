// tests/sky-phone-size.test.mjs - the Renewal Sky's stars on a phone (owner 2026-12-01: "on the Sky i think the icons
// have to be way bigger"): ui/map-zoom.js skyFloor and the sky's use of it.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { SKY_FLOOR, SKY_FLOOR_PHONE, SKY_HOME_PHONE, skyFloor } from '../ui/map-zoom.js';

// ui/prestige-sky.js drawStar: a big star's icon disc is 34 world px, an ending's 20, at world radius 56 and 32, and the
// art is 1.7 times the disc's radius. These answer the art's width on screen for a floor radius.
const bigArt = (floor) => 34 * (floor / 56) * 1.7;
const endArt = (floor) => 20 * (floor / 32) * 1.7;

test('a desktop keeps its star sizes at every zoom', () => {
  for (const zr of [0.8, 1, 2, 4.5]) {
    assert.equal(skyFloor('small', false, zr), SKY_FLOOR.small);
    assert.equal(skyFloor('big', false, zr), SKY_FLOOR.big);
    assert.equal(skyFloor('end', false, zr), SKY_FLOOR.end);
  }
});

test('on a phone at its opening zoom the icons are twice as big and at least 36 px across', () => {
  const big = skyFloor('big', true, SKY_HOME_PHONE), end = skyFloor('end', true, SKY_HOME_PHONE);
  assert.ok(bigArt(big) >= 2 * bigArt(SKY_FLOOR.big) - 0.5, `big art ${bigArt(big)}`);
  assert.ok(bigArt(big) >= 36);
  assert.ok(endArt(end) >= 36, `ending art ${endArt(end)}`);
  assert.ok(endArt(end) >= 2 * endArt(SKY_FLOOR.end));
  assert.ok(skyFloor('small', true, SKY_HOME_PHONE) >= 2 * SKY_FLOOR.small);
});

test('closer than the opening zoom the phone floor holds; out at the fit it shrinks, never under the desktop', () => {
  for (const k of ['small', 'big', 'end']) {
    assert.equal(skyFloor(k, true, 4), SKY_FLOOR_PHONE[k]);
    const fit = skyFloor(k, true, 1);
    assert.ok(fit < SKY_FLOOR_PHONE[k] && fit >= SKY_FLOOR[k], `${k} at the fit: ${fit}`);
    assert.ok(skyFloor(k, true, 1.5) > fit && skyFloor(k, true, 1.5) < SKY_FLOOR_PHONE[k]);
    assert.equal(skyFloor(k, true, 0.5), fit);
  }
});

test('the sky draws its stars through skyFloor and opens closer on a phone', () => {
  const src = readFileSync(new URL('../ui/prestige-sky.js', import.meta.url), 'utf8');
  assert.match(src, /skyFloor\(n\.big \? 'big' : n\.kind === 'end' \? 'end' : 'small', phone, cam\.z \/ fitZ\)/);
  assert.match(src, /const home = phone \? homeView\(\) : \{ x: 0, y: 0, z: fitZ \}/);
  assert.match(src, /phone = PHONE_SHELL/);
});

// ---- spacing and the star's look (owner 2026-12-01: "The bigger icon overlap, we gotta space this better and reduce
// the star shape around, have a swirling spiral instead, faint, around each one node and get rid of the other stars") ----
const PD = await import('../data/prestige.js');
const L = await import('../ui/sky-layout.js');
const { SKY_MAX_PHONE, skyZoomRange } = await import('../ui/map-zoom.js');
const geo = L.skyGeometry(PD.STEPS, PD.MAX_DEPTH);
const pts = L.roomOf(L.skyPoints(geo, PD.LANES, PD.ENDING_STARS, PD.STEPS), geo.CORE_R);
// a 390 x 844 phone is held by its width: fitZ = half the width over the sky's reach (prestige-sky.js resize)
const phoneFit = 195 / (geo.R_OUT + 230);
const drawn = (pt, zr, phone = true, fit = phoneFit) => L.SKY_RING * pt.R * L.starScale(pt.R, pt.room, skyFloor(pt.kind, phone, zr), fit * zr);

test('every star of the sky is placed, in the sky order, ids unchanged', () => {
  const ids = [...PD.LANES.flatMap((l) => l.stars.map((s) => s.id)), ...PD.ENDING_STARS.map((e) => e.id)];
  assert.deepEqual(pts.map((p) => p.id), ids);
  assert.equal(new Set(pts.map((p) => `${Math.round(p.x)},${Math.round(p.y)}`)).size, pts.length);
  for (const p of pts) assert.ok(Math.hypot(p.x, p.y) <= geo.R_OUT + 1, `${p.id} stays inside the sky's reach`);
});

test('on a 390 x 844 phone no two stars (spiral included) touch, and none reaches the core, at every zoom it allows', () => {
  const { min, max } = skyZoomRange(true);
  for (const zr of [min, 1.25, 1.5, 2, 2.5, SKY_HOME_PHONE, 3.5, 4, max]) {
    const z = phoneFit * zr;
    for (let i = 0; i < pts.length; i++) {
      const a = pts[i], ra = drawn(a, zr);
      assert.ok(Math.hypot(a.x, a.y) * z >= ra + geo.CORE_R * 1.35 * z, `${a.id} into the core at ${zr}x`);
      for (let j = i + 1; j < pts.length; j++) {
        const b = pts[j], d = Math.hypot(a.x - b.x, a.y - b.y) * z;
        assert.ok(d >= ra + drawn(b, zr), `${a.id} and ${b.id} overlap at ${zr}x: ${d.toFixed(1)} px apart`);
      }
    }
  }
});

test('at the phone opening zoom the stars keep their full size (the spread makes the room, not a shrink)', () => {
  let full = 0;
  for (const p of pts) { const fl = skyFloor(p.kind, true, SKY_HOME_PHONE), want = L.SKY_RING * p.R * Math.max(phoneFit * SKY_HOME_PHONE, fl / p.R);
    if (drawn(p, SKY_HOME_PHONE) >= want - 0.01) full++; else assert.ok(drawn(p, SKY_HOME_PHONE) >= want * 0.9, `${p.id} shrinks too much`); }
  assert.ok(full >= pts.length * 0.9, `${full} of ${pts.length} at full size`);
  assert.ok(SKY_HOME_PHONE < SKY_MAX_PHONE);
});

test('a desktop view still fits the whole sky and its stars are never held smaller', () => {
  const fit = Math.min(1400 / 2 / (geo.R_OUT + 230), (900 - 160) / 2 / (geo.R_OUT + 150));
  for (const zr of [0.8, 1, 2, 4.5]) for (const p of pts) {
    const fl = skyFloor(p.kind, false, zr);
    assert.equal(L.starScale(p.R, p.room, fl, fit * zr), Math.max(fit * zr, fl / p.R), `${p.id} at ${zr}x`);
  }
});

test('a star is a faint turning spiral round its icon: no pointed star outline, no background star field', () => {
  const src = readFileSync(new URL('../ui/prestige-sky.js', import.meta.url), 'utf8');
  const body = src.slice(src.indexOf('function drawStar('), src.indexOf('function drawCore('));
  assert.doesNotMatch(body, /take\.(star|cut|hatch)|n\.shape/, 'no crayon star outline around a node');
  assert.match(body, /swirl\(/);
  assert.match(body, /cx\.rotate\(n\.spin \+ \(still \? 0 :/, 'the spiral holds still in Gentle visuals and reduced motion');
  assert.match(body, /starScale\(n\.R, n\.room,/);
  assert.match(src, /SWIRL\.set\(col, c\)/, 'one cached sprite per colour, never a per-frame path');
  assert.doesNotMatch(src, /const BG = |for \(const b of BG\)/, 'the background star field is gone');
  assert.doesNotMatch(src, /shape: makeShape\(/, 'nodes carry no star shapes');
  assert.match(src, /drawNames\(\)/, 'names are drawn only where they cover nothing');
});

test('the fog\'s Depth tag never sits under the HUD chips', () => {
  const src = readFileSync(new URL('../ui/prestige-sky.js', import.meta.url), 'utf8');
  assert.match(src, /function fogTagAt\(ox, oy, R, tw\) \{\s+const Y = topH \+ 16/);
  assert.match(src, /const tag = viewDepth < MAX_DEPTH && R > 40 \? fogTagAt\(ox, oy, R, tw\) : null;/);
});

// ---- level of detail (owner 2026-12-01, after the spread, from his iPhone: "still too cluttered, depending on the zoom") ----
const MZ = await import('../ui/map-zoom.js');
const SRC = readFileSync(new URL('../ui/prestige-sky.js', import.meta.url), 'utf8');

test('the phone sky opens at a middle zoom, between the fit and the full-size floors, on the next star', () => {
  assert.ok(MZ.SKY_OPEN_PHONE > 1 && MZ.SKY_OPEN_PHONE <= MZ.SKY_HOME_PHONE);
  assert.match(SRC, /z: fitZ \* SKY_OPEN_PHONE \}/);
});

test('the level of detail comes in step by step as the phone zooms in', () => {
  const L = MZ.SKY_LOD;
  assert.ok(L.FAR > 1 && L.ICONS >= L.FAR && L.OPEN_ICONS >= L.ICONS && L.NEAR >= L.OPEN_ICONS && L.NAMES >= L.ICONS);
  assert.ok(L.FOG > L.NEAR && L.FOG < MZ.SKY_MAX_PHONE, 'stars behind the fog show their icons only close in');
  assert.ok(L.NAMES > MZ.SKY_OPEN_PHONE, 'no names at the opening zoom: only icons and spirals');
});

test('a phone star asks lodOf: far out only the stars that matter keep a spiral, the rest are dots', () => {
  const lod = SRC.slice(SRC.indexOf('function lodOf('), SRC.indexOf('/* The HUD shows the next run'));
  assert.match(lod, /if \(!phone\) return LOD_FULL;/, 'a desktop always draws the whole star');
  assert.match(lod, /if \(owned\(n\) \|\| isNext\(n\)\) return \{ spiral: true,/, 'owned and next stars keep their spiral at every zoom');
  assert.match(lod, /return \{ tiny: true,/);
  const body = SRC.slice(SRC.indexOf('function drawStar('), SRC.indexOf('function drawCore('));
  assert.match(body, /lod = lodOf\(n, zr\)/);
  assert.match(body, /if \(lod\.tiny\) \{/);
  assert.match(body, /if \(lod\.spiral\) \{/);
  assert.match(body, /const icon = n\.icon && lod\.icon \? n\.icon : null;/);
});

test('a phone sky draws no ghost icons, no bubbles and no lane tags over its stars; names keep off tags and the HUD', () => {
  assert.match(SRC, /if \(!phone\) for \(const f of FLOATERS\)/);
  assert.match(SRC, /if \(ok\(bi\) && !phone\) for \(const b of BUBBLES\)/);
  assert.match(SRC, /if \(phone\) \{ LABELS\[a\] = null; return; \}/);
  assert.match(SRC, /if \(LABELS\.some\(/);
  assert.match(SRC, /if \(y < topH \|\| y \+ h > H - botH\) continue;/);
});
