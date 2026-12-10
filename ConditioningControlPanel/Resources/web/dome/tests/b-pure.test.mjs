import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* Lane B (the air), the pure parts: the curves every family follows, the bubble field's rules, the dust's
 * placement, the hands' haptic rules and the payload strength cap. No three.js and no headset here: nothing in
 * this file can say how any of it looks or feels inside one. */

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});

// effects.js reaches the DtRH payload layer, whose settings and bridge read window and document at load
if (!globalThis.window) { const w = new EventTarget(); Object.assign(w, { innerWidth: 1280, innerHeight: 720 }); globalThis.window = w; }
if (!globalThis.document) {
  const el = () => ({ style: { setProperty() {}, removeProperty() {} }, classList: { add() {}, remove() {}, toggle() {}, contains: () => false },
    appendChild(c) { return c; }, setAttribute() {}, addEventListener() {}, removeEventListener() {}, querySelector: () => null });
  globalThis.document = { createElement: el, documentElement: el(), body: el(), addEventListener() {}, querySelectorAll: () => [] };
}

const C = await import('../air/curves.js');
const { DEPTH_START, ROOM } = await import('../core/state.js');
const { createBubbleField, bubbleShaderSource, SLOTS } = await import('../air/bubbles.js');
const { BUBBLE_FRAG } = await import('../../dtrh/engine/xr/field/bubbleMaterial.js');
const { dustAt } = await import('../air/dust.js');
const { hapticFor, trailAlpha, HAPTIC } = await import('../air/hands.js');
const { haloAt } = await import('../air/breath.js');
const { makeSource } = await import('../air/effects.js');

function seeded(seed = 7) { let s = seed >>> 0; return () => { s = (s * 1664525 + 1013904223) >>> 0; return s / 4294967296; }; }

test('every family grows with depth and dims by its own factor, never to black', () => {
  assert.ok(C.bubbleTarget(DEPTH_START) === 12 && C.bubbleTarget(1) === 40);
  assert.ok(C.popInterval(DEPTH_START) === 9 && C.popInterval(1) === 3);
  assert.ok(C.dustDensity(1) > C.dustDensity(DEPTH_START) && C.dustWarmth(1) > C.dustWarmth(DEPTH_START));
  assert.ok(C.armStrength(1) > C.armStrength(DEPTH_START));
  assert.ok(C.wellRadius('well', 1) > C.wellRadius('well', DEPTH_START));
  for (const k of Object.keys(C.DIM_K)) {
    assert.equal(C.dimFactor(C.DIM_K[k], 0), 1);
    const d = C.dimFactor(C.DIM_K[k], 0.64);
    assert.ok(d > 0.6 && d < 1, k + ' dims gently at 0.64');
  }
  const h0 = haloAt(0, 0, DEPTH_START), h5 = haloAt(5, 0, DEPTH_START), hd = haloAt(5, 0, 1);
  assert.ok(h0.glow > 0 && h5.glow > h0.glow && hd.glow > h5.glow, 'the halos never go dark and swell with breath and depth');
  assert.ok(Math.abs(C.breathAt(10) - C.breathAt(0)) < 1e-9, 'six breaths a minute');
});

test('the payload pick keeps one wash at a time and the focus cap is half strength', () => {
  const r = seeded(3);
  for (let i = 0; i < 400; i++) assert.ok(!C.isWash(C.pickPayload(1, r, true)), 'no second wash while one runs');
  const seen = new Set();
  for (let i = 0; i < 2000; i++) seen.add(C.pickPayload(1, r, false));
  for (const p of C.PAYLOADS) assert.ok(seen.has(p), p + ' is reachable at depth');
  for (const p of C.PAYLOADS) assert.ok(C.payloadMs(p, 0.5) >= 300, p + ' lasts past the comfort floor');
  // the payload layer multiplies every opacity by 1 - 0.85 * drain
  const mul = (m) => 1 - 0.85 * makeSource({ pickImage: () => null, mul: () => m }).surfacing({}).drain;
  assert.ok(Math.abs(mul(C.FOCUS_CAP) - 0.5) < 1e-9);
  assert.ok(Math.abs(mul(1) - 1) < 1e-9);
  assert.ok(Math.abs(mul(0) - 0.15) < 1e-9, 'the layer floor: 0.15 is the most the door can take away');
});

test('the DtRH bubble shader takes per-instance values through four defines and nothing else changes', () => {
  const s = bubbleShaderSource();
  for (const v of ['vOpacity', 'vTint', 'vUnit', 'vPhase']) assert.ok(s.includes('varying') && s.includes(v), v);
  assert.ok(!/uniform float uHasMap, uFace, uGrad, uPx, uOpacity;/.test(s));
  assert.equal(s.length - BUBBLE_FRAG.length > 0, true);
  assert.throws(() => bubbleShaderSource(BUBBLE_FRAG.replace('uniform vec3 uTint, uFilmCol;', 'uniform vec3 uFilmCol, uTint;')));
});

test('the bubble field: 12 at the start, about 40 deep, pops on its own at the pace, by ray and by touch', () => {
  const f = createBubbleField({ rand: seeded(11) });
  const s = { depth: DEPTH_START, head: { x: 0, y: ROOM.centreY, z: 0 }, gaze: { x: 0, y: 0, z: -1 } };
  const pops = [];
  const onPop = (b, by, hand) => pops.push({ by, hand });
  for (let i = 0; i < 60 * 30; i++) f.step(1 / 60, s, onPop);
  const st = f.stats();
  assert.ok(st.live >= 11 && st.live <= 12, 'about 12 shallow, got ' + st.live);
  const selfShallow = pops.filter((p) => p.by === 'self').length;
  assert.ok(selfShallow >= 2 && selfShallow <= 5, 'about one every 9 s, got ' + selfShallow + ' in 30 s');
  for (const b of f.list) {
    if (b.state === 'dead') continue;
    const d = Math.hypot(b.x - 0, b.y - ROOM.centreY, b.z);
    assert.ok(d >= ROOM.bubbleNear - 0.15 && d <= ROOM.bubbleFar + 0.15, 'between bubbleNear and bubbleFar: ' + d.toFixed(2));
  }
  s.depth = 1;
  pops.length = 0;
  for (let i = 0; i < 60 * 30; i++) f.step(1 / 60, s, onPop);
  assert.ok(f.stats().live >= 34 && f.stats().live <= 40, 'about 40 deep, got ' + f.stats().live);
  const selfDeep = pops.filter((p) => p.by === 'self').length;
  assert.ok(selfDeep >= 7 && selfDeep <= 13, 'about one every 3 s deep, got ' + selfDeep);
  assert.ok(f.list.length === SLOTS);
  // a ray straight through a live bubble finds it first
  const live = f.list.find((b) => b.state === 'live');
  const o = { x: 0, y: ROOM.centreY, z: 0 };
  const L = Math.hypot(live.x - o.x, live.y - o.y, live.z - o.z);
  const hit = f.nearestToRay(o, { x: (live.x - o.x) / L, y: (live.y - o.y) / L, z: (live.z - o.z) / L });
  assert.ok(hit && hit.t > 0 && hit.t < L);
  const before = f.stats().pops;
  f.popAt(hit.bubble.i, 'ray', 'right', onPop);
  assert.equal(f.stats().pops, before + 1);
  assert.deepEqual(pops.at(-1), { by: 'ray', hand: 'right' });
  // a hand inside a live bubble touches it
  const other = f.list.find((b) => b.state === 'live');
  assert.equal(f.touching({ x: other.x, y: other.y, z: other.z }).i, other.i);
  // the surfacing: nothing new and nothing pops on its own
  const quiet = { ...s, quiet: true };
  pops.length = 0;
  for (let i = 0; i < 60 * 12; i++) f.step(1 / 60, quiet, onPop);
  assert.equal(pops.length, 0);
});

test('the floor writes the Loom radius curves in its shader exactly as loomStyleT draws them', async () => {
  const { styleGlsl, FIELD, TUNNEL } = await import('../air/floor.js');
  const { loomStyleT, LOOM_STYLES } = await import('../../dtrh/shared/loomField.js');
  for (const style of [...LOOM_STYLES, FIELD.layer.style, TUNNEL.layer.style]) {
    const js = styleGlsl(style).replace(/\b(pow|sin|asin|log)\(/g, 'Math.$1(');
    const f = new Function('x', 'return ' + js + ';');
    for (let i = 0; i <= 20; i++) assert.ok(Math.abs(f(i / 20) - loomStyleT(i / 20, style)) < 1e-5, style + ' at ' + i / 20);
  }
});

test('the dust never comes nearer than nearClear and thins evenly by rank', () => {
  const head = { x: 0, y: 1.2, z: 0 };
  for (let i = 0; i < 200; i++) {
    const seed = [i / 200, i * 0.7, (i * 37 % 100) / 100, (i * 53 % 100) / 100];
    const p = dustAt(seed, { swirl: i * 0.1, head, near: ROOM.nearClear });
    assert.ok(Math.hypot(p.x - head.x, p.y - head.y, p.z - head.z) >= ROOM.nearClear - 1e-6);
  }
  const thin = dustAt([0.5, 0, 0.5, 0.9], { head, density: 0.55 });
  const kept = dustAt([0.5, 0, 0.5, 0.3], { head, density: 0.55 });
  assert.equal(thin.alpha, 0);
  assert.ok(kept.alpha > 0.9);
});

test('the hands: a tick in the popping hand, a softer one for swap and page, a beat only past 0.6', () => {
  assert.deepEqual(hapticFor('pop', { hand: 'left' }, 0.2), { hand: 'left', ...HAPTIC.pop });
  assert.equal(hapticFor('pop', { hand: null }, 0.2), null, 'a pop on its own ticks nothing');
  const sw = hapticFor('swap', { hand: 'right' }, 0.2);
  assert.ok(sw.hand === 'right' && sw.intensity < HAPTIC.pop.intensity);
  assert.equal(hapticFor('page', {}, 0.2).hand, 'both');
  assert.equal(hapticFor('beat', { strength: 1 }, 0.6), null);
  const beat = hapticFor('beat', { strength: 1 }, 0.7);
  assert.ok(beat.hand === 'both' && beat.intensity <= 0.2);
  assert.ok(trailAlpha(0, 2) > trailAlpha(0, 0) && trailAlpha(0.7, 2) === 0);
});
