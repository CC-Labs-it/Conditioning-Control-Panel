// Piece colours (lane COLOUR, avwear-1215): the dye maths (../../viewer/stage/dye.js), the per piece data
// (../../viewer/stage/dyes.js), and the room and bake wiring (read as source, as the other room tests do).
// Run: node --test Assets/web/dressing/room/tests/dye.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dyeTexel, dyeWeight, dyeRule, dyesMaterial, fabricRef, soleWeight, dyeList, LUMA } from '../../viewer/stage/dye.js';
import { DYES } from '../../viewer/stage/dyes.js';

const room = readFileSync(new URL('../room.js', import.meta.url), 'utf8');
const bake = readFileSync(new URL('../../bake/bake.js', import.meta.url), 'utf8');
const parts = readFileSync(new URL('../../viewer/stage/parts.js', import.meta.url), 'utf8');
const addons = readFileSync(new URL('../../viewer/addons/addons.js', import.meta.url), 'utf8');
const dyeSrc = readFileSync(new URL('../../viewer/stage/dye.js', import.meta.url), 'utf8');
const L = (c) => LUMA[0] * c[0] + LUMA[1] * c[1] + LUMA[2] * c[2];
const lin = (hex) => [1, 3, 5].map((i) => { const x = parseInt(hex.slice(i, i + 2), 16) / 255; return x <= 0.04045 ? x / 12.92 : Math.pow((x + 0.055) / 1.055, 2.4); });
const WHITE = lin('#f2eee9'), BLACK = lin('#2a2628'), RED = lin('#b3263a');

test('white on black cloth: the cloth turns light and a fold stays darker than the flat cloth', () => {
  const ref = [0.02, 0.02, 0.02];
  const flat = dyeTexel(ref, ref, WHITE), fold = dyeTexel([0.008, 0.008, 0.008], ref, WHITE), shine = dyeTexel([0.06, 0.06, 0.06], ref, WHITE);
  assert.ok(Math.abs(L(flat) - L(WHITE)) < 0.02, 'the flat cloth is the chosen white');
  assert.ok(L(fold) < L(flat) && L(fold) > L(flat) * 0.4, 'a fold is darker, softened, never black');
  assert.ok(L(shine) >= L(flat), 'a shine stays lighter');
});

test('black on white cloth: the cloth turns dark and keeps its lace and shade', () => {
  const ref = [0.8, 0.8, 0.8];
  const flat = dyeTexel(ref, ref, BLACK), shade = dyeTexel([0.4, 0.4, 0.4], ref, BLACK);
  assert.ok(Math.abs(L(flat) - L(BLACK)) < 0.005);
  assert.ok(L(shade) < L(flat) * 0.6, 'shade keeps its ratio going darker');
});

test('a colour keeps the hue it is given', () => {
  const ref = [0.3, 0.3, 0.3];
  const out = dyeTexel(ref, ref, RED);
  assert.ok(out[0] > out[1] * 5 && out[0] > out[2] * 3);
});

test("mode 'main' keeps a clear second colour and metal", () => {
  const rule = dyeRule('w:santa_dress');
  const red = [0.35, 0.01, 0.02];
  assert.equal(rule.mode, 'main');
  assert.ok(dyeWeight([0.3, 0.012, 0.02], red, rule) > 0.95, 'red velvet takes the colour');
  assert.ok(dyeWeight([0.8, 0.78, 0.75], red, rule) < 0.01, 'white fur keeps its own');
  assert.ok(dyeWeight([0.01, 0.01, 0.01], red, rule) < 0.01, 'the black belt keeps its own');
  const all = dyeRule('outfit_pinup_dress');
  assert.equal(dyeWeight([0.5, 0.5, 0.5], red, all, 0.9), 0, 'metal is kept');
  assert.equal(dyeWeight([0.5, 0.5, 0.5], red, all, 0), 1);
});

test('soles: kept near the lowest point of a shoe and dyed above', () => {
  assert.equal(soleWeight(0.0, 0, 0.012), 1);
  assert.equal(soleWeight(0.05, 0, 0.012), 0);
  assert.equal(soleWeight(0.05, 0, 0), 0, 'no keepBelow keeps nothing');
});

test("the fabric's own colour: the largest group, or the most vivid one when asked", () => {
  const red = [0.35, 0.01, 0.02], fur = [0.8, 0.78, 0.75];
  const samples = [...Array(30).fill(fur), ...Array(20).fill(red)].map((c) => ({ c, m: 0 }));
  const near = (a, b) => a.every((x, i) => Math.abs(x - b[i]) < 1e-6);
  assert.ok(near(fabricRef(samples, { mode: 'main', pick: 'largest' }), fur));
  assert.ok(near(fabricRef(samples, { mode: 'main', pick: 'vivid' }), red));
  const metal = [{ c: [0.9, 0.7, 0.2], m: 1 }, { c: [0.1, 0.1, 0.1], m: 0 }];
  assert.ok(near(fabricRef(metal, { mode: 'all' }), [0.1, 0.1, 0.1]), 'metal texels are left out of the average');
});

test('her skin is never coloured, and only / skip name the materials of a piece', () => {
  const r = dyeRule('w:naomi_jeans');
  assert.equal(dyesMaterial(r, 'M_Wear_naomi_jeans_MI_Jeans', 'cloth', 'MI_Jeans'), true);
  assert.equal(dyesMaterial(r, 'M_Wear_naomi_jeans_MI_Belt', 'cloth', 'MI_Belt'), false, 'the piece name in the material name never counts');
  assert.equal(dyesMaterial(r, 'M_Wear_naomi_jeans_MI_Belt', 'cloth'), false, 'nor without the extras');
  assert.equal(dyesMaterial(dyeRule('w:kiera_skirt'), 'M_Wear_kiera_skirt_MI_Bikini', 'cloth'), false);
  assert.equal(dyesMaterial(dyeRule('w:kiera_jumper'), 'SKIN_BODY', 'cloth'), false);
  assert.equal(dyesMaterial(dyeRule('w:kiera_jumper'), 'M_Any', 'skin'), false);
});

test('the data: room ids the record accepts, the left out pieces say why, the plain underwear is still in', () => {
  const key = /^[A-Za-z0-9_.:-]{1,64}$/;
  for (const id of Object.keys(DYES)) assert.match(id, key, id);
  for (const d of dyeList()) if (!d.on) assert.ok(d.why && d.why.length > 10, d.id + ' says why it is left out');
  assert.equal(dyeRule('w:earrings_riley'), null);
  assert.equal(dyeRule('w:nothing_here'), null);
  assert.ok(dyeRule('underwear_bra') && dyeRule('underwear_briefs'));
  assert.ok(!/seller|\.fbx|\.blend/i.test(readFileSync(new URL('../../viewer/stage/dyes.js', import.meta.url), 'utf8')));
});

test('a piece never coloured is left exactly as it is (an old record looks as today)', () => {
  assert.match(dyeSrc, /if \(!hex && !mat\.userData\.dye\) return;/);
  assert.match(dyeSrc, /if \(!hex && !ready\) return m;\s+\/\/ as made on a material never coloured/);
  // the room readies the colour shaders ahead (switched off), the bake never does: it passes no prepare
  assert.match(addons, /else if \(kind === 'wear' && ctx\.prepare\) readyDye\(/);
  assert.ok(!/readyDye|readyColours/.test(bake));
});

test('room: the record keeps worn pieces only, takes w: keys back, and every worn piece gets a colour row', () => {
  assert.match(room, /if \(v && wornIn\(l, k\)\) tints\[k\] = String\(v\)\.toLowerCase\(\)/);
  assert.match(room, /cat\.get\(k\)\?\.kind === 'piece' && cat\.get\(k\)\.tint && hex\(v\)\) l\.tints\[k\] = hex\(v\)/);
  assert.match(room, /tint: !!st\.addons\.tintable\?\.\(w\.id\)/);
  assert.match(room, /st\.addons\.setTint\(it\.wid, look\.tints\[it\.id\] \|\| null\)/);
  assert.match(room, /for \(const row of colourRows\(list\)\) sec\.append\(\.\.\.row\)/);
  assert.match(room, /mk\(null, 'As made'\), \.\.\.TINTS\.map\(\(t\) => mk\(t\.hex, t\.label\)\), wheel\(key, cur, TINTS/);
  // hair, eyes and makeup keys are not pieces: wornIn must let them through
  assert.match(room, /const MK_KEYS/);
});

test('bake and add-ons: a bought piece takes its colour in the tube clips too', () => {
  assert.match(bake, /addons\.setTint\?\.\(w, hex\(t\['w:' \+ w\]\)\)/);
  assert.match(addons, /if \(kind === 'wear' && tints\.get\(id\)\) dyePiece\(THREE, group, 'w:' \+ id, tints\.get\(id\)\)/);
  assert.match(parts, /dyePiece\(THREE, p\.obj, id, hex \|\| null\)/);
});

test('round 2: the Santa hat colours by its painted mask, loaded with the piece, and the seven later pieces take a colour', () => {
  assert.equal(dyeRule('w:santa_hat').mask, 'tex/santa_hat_dye.png');
  assert.equal(dyeRule('w:santa_dress').mask, null, 'no mask unless the data names one');
  assert.equal(dyeRule('w:leather_catsuit').mask, 'tex/leather_catsuit_dye.png', 'the catsuit keeps its piping by a mask');
  assert.equal(dyeRule('w:leather_catsuit').keepMetal, false, 'its metal map is the sheen of the leather');
  assert.match(dyeSrc, /if \( dyeMaskOn > 0\.5 \) dW = texture2D\( dyeMask, vMapUv \)\.r;/);
  assert.match(dyeSrc, /t\.flipY = false;/);
  assert.match(addons, /if \(dmask\) await loadDyeMask\(THREE, dmask, new URL\('wear\/', BUILD\)\)/);
  for (const id of ['maid_dress', 'nurse_dress', 'stockings_heels', 'zip_bustier', 'micro_skirt', 'collar_top', 'bunny_ears']) assert.ok(dyeRule('w:' + id), id);
});

test('round 2: a colour row named by its piece puts the name over its swatches', () => {
  assert.match(room, /el\('div', 'swrow' \+ \(name === 'Colour' \? '' : ' named'\)/);
  assert.match(readFileSync(new URL('../room.css', import.meta.url), 'utf8'), /\.swrow\.named \.swlabel \{ flex-basis: 100%/);
});
