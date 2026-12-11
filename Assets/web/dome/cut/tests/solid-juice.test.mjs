// node --test dome/cut/tests/solid-juice.test.mjs   lane CARDS (round 3), lane TARGETS (round 4): the card's size, the
// hit's light and the edge pop (play/cardJuice.js pure curves, play/cardFx.js pools, play/cards.js packing), with
// three.js in node. No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

const webRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });

const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { PLAY, createCut } = await import('../core/contract.js');
const { DECK, deckArrays } = await import('../play/deck.js');
const { PICS } = await import('../play/pictures.js');
const J = await import('../play/cardJuice.js');
const { createCardFx, FX } = await import('../play/cardFx.js');
const { createCards, CARD } = await import('../play/cards.js');
const { linkOf } = await import('../play/solidLink.js');

const V = (x, y, z) => ({ x, y, z });
const tex = () => new THREE.DataArrayTexture(new Uint8Array(4 * 4 * 4 * 2), 4, 4, 2);
const wait = (ms) => new Promise((r) => setTimeout(r, ms));

test('the unit card is the full card at the edge: PLAY.cardHalfH tall, three quarters as wide, thick in proportion', () => {
  assert.equal(DECK.hh, PLAY.cardHalfH);
  assert.ok(Math.abs(DECK.hw - 0.75 * PLAY.cardHalfH) < 1e-12);
  assert.equal(CARD.hw, DECK.hw); assert.equal(CARD.hh, DECK.hh);
  // round 2's block was 18 mm on a 0.112 m half height: the same share now
  assert.ok(Math.abs(DECK.depth.block / DECK.hh - 0.018 / 0.112) < 1e-9);
  // at half size four metres out the card is still a few degrees tall; at the edge it fills about a third of the view
  const deg = (h, d) => 2 * Math.atan(h / d) * 180 / Math.PI;
  assert.ok(deg(DECK.hh * PLAY.cardGrow[0], PLAY.farDist[1]) > 2.5);
  assert.ok(deg(DECK.hh, PLAY.strikeDist[1]) > 27 && deg(DECK.hh, PLAY.strikeDist[0]) < 50);
  // the picture layers keep up with that: at least 0.6 of the Quest's 25 px a degree at the nearest edge
  assert.ok(PICS.h >= 0.6 * 25 * deg(DECK.hh, PLAY.strikeDist[0]) * (1 - 0.1), 'layer height ' + PICS.h);
  assert.equal(PICS.w * 4, PICS.h * 3, 'the 3:4 the card wears');
  // a full deck of the heaviest finish stays inside the triangle budget the deck had
  assert.ok(deckArrays('block').tris * 64 < 35000);
});

test('the cut chord runs across the card and stays inside it; a line that misses gives none', () => {
  const ch = J.chordOf([1, 0, 0.3]);
  assert.ok(Math.abs(ch.x0 - 0.3) < 1e-9 && Math.abs(ch.x1 - 0.3) < 1e-9);
  assert.ok(Math.abs(Math.abs(ch.y1 - ch.y0) - 2) < 1e-9, 'top to bottom');
  const d = J.chordOf([0.6, 0.8, 0.1]);
  for (const [x, y] of [[d.x0, d.y0], [d.x1, d.y1]]) {
    assert.ok(Math.abs(x) <= 1 + 1e-9 && Math.abs(y) <= 1 + 1e-9);
    assert.ok(Math.abs(0.6 * x + 0.8 * y - 0.1) < 1e-9, 'on the line');
  }
  assert.equal(J.chordOf([1, 0, 1.5]), null);
  assert.equal(J.chordOf([0, 0, 0]), null);
});

test('a card hit: a PERFECT is gold, richer, with a second ring and brighter cracks; a run escalates gently and is capped; low motion has fewer', () => {
  const off = J.hitPlan(false, 0, 1), on = J.hitPlan(true, 0, 1);
  assert.ok(on.gold && !off.gold);
  assert.ok(on.sparks > off.sparks && on.rings === 2 && off.rings === 1 && on.ringR > off.ringR && on.crackW > off.crackW);
  const runs = [0, 3, 6, 12, 40].map((s) => J.hitPlan(true, s, 1).sparks);
  for (let i = 1; i < runs.length; i++) assert.ok(runs[i] >= runs[i - 1]);
  assert.equal(runs[3], runs[4], 'capped at the streak');
  assert.ok(runs[4] <= J.JUICE.sparks.cap && runs[4] <= 1.5 * J.JUICE.sparks.on + 1);
  assert.ok(J.hitPlan(true, 12, 0.5).sparks <= Math.ceil(runs[3] / 2));
  assert.equal(J.hitPlan(true, 12, 0).sparks, 0);
  // the cracks of light open at once and are gone in a few frames
  assert.ok(J.seamGlow(0.016) > 0.5 && J.seamGlow(J.JUICE.seamS) === 0);
});

test('a far cut throws bigger light than a near one, but less than in proportion, and never runs away', () => {
  assert.equal(J.viewScale(0.5), 1);
  assert.ok(J.viewScale(4) > 2.5 && J.viewScale(4) < 4 / 0.7);
  assert.ok(J.viewScale(2) < J.viewScale(4));
  assert.equal(J.viewScale(100), 4);
});

test('the picture colour for the light is its most vivid cell, lifted; a grey picture keeps its own grey', () => {
  const px = new Uint8ClampedArray(64);
  for (let i = 0; i < 16; i++) px.set([90, 80, 85, 255], i * 4);
  px.set([200, 30, 120, 255], 20);
  const c = J.dominantOf(px);
  assert.ok(c[0] > 0.99 && c[0] > c[2] && c[2] > c[1], 'pink: ' + c.map((v) => v.toFixed(2)));
  const grey = new Uint8ClampedArray(64).fill(120);
  const g = J.dominantOf(grey);
  assert.ok(Math.abs(g[0] - g[1]) < 1e-9 && Math.abs(g[1] - g[2]) < 1e-9 && g[0] > 0.99);
});

test('the edge pop swells toward the eye and dissolves from the middle; its glow rises over at least 0.3 s and is gone at the end', () => {
  const o = { swell: 1, toward: 0, front: 0, glow: 0, motes: 0 };
  assert.equal(J.edgePopLook(0, 1, o).front, 0);
  const s = [0.1, 0.3, 0.6, 0.9].map((u) => ({ ...J.edgePopLook(u, 1, o) }));
  for (let i = 1; i < s.length; i++) { assert.ok(s[i].swell > s[i - 1].swell); assert.ok(s[i].front > s[i - 1].front); }
  assert.ok(J.edgePopLook(1, 1, o).front > Math.SQRT2, 'all gone by the end');
  assert.equal(J.edgePopLook(1, 1, o).glow, 0);
  // the glow climbs without a step for JUICE.popRise of JUICE.popS (>= 0.3 s)
  assert.ok(J.JUICE.popRise * J.JUICE.popS >= 0.3 - 1e-9);
  let prev = 0;
  for (let k = 1; k <= 60; k++) {
    const u = (k / 60) * J.JUICE.popRise;
    const g = J.edgePopLook(u, 1, o).glow;
    assert.ok(g >= prev - 1e-12 && g - prev < 0.08, 'no step: ' + g);
    prev = g;
  }
  assert.ok(J.edgePopLook(0.9, 0.5, o).swell < J.edgePopLook(0.9, 1, { ...o }).swell, 'about half in low motion');
});

test('the light layer keeps its pools: sparks, motes, rings and cracks never grow, two meshes only', () => {
  const fx = createCardFx({ THREE });
  assert.equal(fx.meshes.length, 2);
  fx.setPalette({ accent: '#ff3399', pale: '#ffe0ee' });
  const angles = [0, 1, 2, 3, 4, 5, 6, 0.5];
  const kinds = ['subliminal', 'spiral', 'glitch', 'flash'];
  for (let i = 0; i < 80; i++) {
    fx.begin(1 / 72);
    fx.hit({ c: V(0, 0, -0.6), r: V(1, 0, 0), u: V(0, 1, 0), f: V(0, 0, 1), hw: DECK.hw, hh: DECK.hh, hx: 0.2, hy: -0.3, colour: [1, 0.4, 0.7], onBeat: i % 2 === 0, streak: i, m: 1, view: 1, angles, n: 8 });
    fx.burst({ x: 0.5, y: 0.4, z: -4, R: 0.3, px: 0.5, py: 0.4, pz: -3.7, kind: kinds[i % 4], tint: [0.7, 0.5, 1], onBeat: i % 3 === 0, m: 1, eye: V(0, 0, 0) });
    fx.puff(0.5, 0.4, -4, 0.25, [1, 0.6, 0.8], 1);
    fx.flourish(0, 0.3, -4, 0.1, [1, 0.6, 0.8], 1);
    fx.putAura(V(0, 0, -1), V(1, 0, 0), V(0, 1, 0), 0.1, 0.13, 0.04, fx.C.accent, 0.5);
    fx.end();
  }
  assert.equal(fx.parts.parts.length, FX.parts);
  assert.ok(fx.stats().sprites <= FX.sprites);
  assert.ok(fx.stats().auraNow <= FX.aura);
  assert.equal(fx.stats().hits, 80);
  assert.equal(fx.stats().bursts, 80);
  assert.deepEqual(fx.stats().kinds, { subliminal: 20, spiral: 20, glitch: 20, flash: 20 });
  fx.dispose();
});

test('a card hit lights up where it was hit: the cracks start at the hit point and its sparks never fly at the face', () => {
  const fx = createCardFx({ THREE });
  fx.begin(1 / 72);
  const c = V(0.1, 0.2, -0.7), hw = DECK.hw, hh = DECK.hh;
  fx.hit({ c, r: V(1, 0, 0), u: V(0, 1, 0), f: V(0, 0, 1), hw, hh, hx: 0.5, hy: -0.4, colour: [0.2, 0.9, 0.4], onBeat: true, streak: 0, m: 1, view: 1, angles: [0, 2, 4], n: 3 });
  const px = c.x + 0.5 * hw, py = c.y - 0.4 * hh;
  let sparks = 0;
  for (const p of fx.parts.parts) {
    if (!p.live) continue;
    assert.ok(Math.hypot(p.x - px, p.y - py) < 1e-6, 'born at the hit point');
    assert.ok(p.vz <= 1e-9, 'never toward the eye (+z here)');
    sparks++;
  }
  assert.ok(sparks >= J.hitPlan(true, 0, 1).sparks);
  fx.end();
  fx.dispose();
});

test('cards: an edge pop swells the card toward the eye and writes its front and glow; no pop writes none', () => {
  const cards = createCards({ THREE, texture: tex() });
  const g = cards.mesh.geometry;
  cards.begin();
  cards.put(V(0, 0, -0.7), V(1, 0, 0), V(0, 1, 0), V(0, 0, 1), 1, 2, 1, 0, 0.5, null);
  cards.put(V(0, 0, -0.7), V(1, 0, 0), V(0, 1, 0), V(0, 0, 1), 1, 6, 1, 0, 0.5, null, 0.5);
  cards.end();
  const c = g.getAttribute('aC'), fxa = g.getAttribute('aFx');
  assert.equal(fxa.getX(0), 0); assert.equal(fxa.getY(0), 0);
  assert.ok(c.getW(1) > c.getW(0) * 1.1, 'swollen: ' + c.getW(1));
  assert.ok(c.getZ(1) > c.getZ(0), 'toward the eye (+z here)');
  assert.ok(fxa.getX(1) > 0.5 && fxa.getY(1) > 0, 'front and glow');
  cards.dispose();
});
