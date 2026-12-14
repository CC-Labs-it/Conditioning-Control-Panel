// node --test dome/cut/tests/buff.test.mjs   pass 20, lane BUFF: Rush's shots. The pure rules (play/buff.js: the aim
// widening with the multiplier's step, the grid's steps a Stream fires on, the snap to a quarter of a beat, the Rush
// look's ease and its thinning, the name, the arc), and the play lane mounted in node with the contract's dev knob
// flowdev holding a Rush of each buff: a chain arcs from a destroyed target to the nearest and destroys it by 'chain',
// a pierce takes every target on its line nearest first, a held trigger streams on the grid (never in a hold), and
// with flow off nothing of it happens. No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, makeGrid, MULT, RUSH, PIERCE, STREAM } from '../core/contract.js';
import { createAudio } from '../core/audio.js';
import { aimBall, aimCone } from '../play/rules.js';
import {
  BUFF, BUFF_NAMES, aimWide, gridStep, snapDelay, rushTarget, approach, nameLook, arcAlpha, arcJag, chainNear, pierceAt, createStream,
  CHAIN, chainLife,   // pass 27 (CHAIN): the play lane's chain (the contract's rule, a longer beat between the pops)
} from '../play/buff.js';
import { createArcs } from '../play/buffFx.js';
import { TOKENS } from '../play/text.js';

const DEG = Math.PI / 180;

// ---- the pure rules ---------------------------------------------------------------------------------------------------
test('the aim cone grows with the step: 1 at step 1, 1 + MULT.aimK at the top, linear between', () => {
  assert.equal(aimWide(1), 1);
  assert.equal(aimWide(MULT.top), 1 + MULT.aimK);
  const mid = (1 + MULT.top) / 2;
  assert.ok(Math.abs(aimWide(mid) - (1 + MULT.aimK / 2)) < 1e-9);
  for (let s = 1; s < MULT.top; s++) assert.ok(aimWide(s + 1) > aimWide(s));
  assert.equal(aimWide(0), 1); assert.equal(aimWide(99), 1 + MULT.aimK);
  // a near miss just outside the plain cone is taken by the widened one
  const o = { x: 0, y: 0, z: 0 }, c = { x: 0, y: 0, z: -3 }, R = 0.1;
  const edge = Math.asin(R / 3) / DEG, off = (edge + aimCone(3) * 1.1) * DEG;
  const d = { x: Math.sin(off), y: 0, z: -Math.cos(off) };
  assert.equal(aimBall(o, d, c, R), null);
  assert.ok(aimBall(o, d, c, R, null, aimWide(MULT.top)));
});

test('the grid steps a Stream fires on: one per half beat, even or listed, never backwards', () => {
  const g = makeGrid({ bpm: 120, offset: 0.1 });
  let last = gridStep(g, 0.1), changes = 0;
  for (let t = 0.1; t < 4.1; t += 1 / 240) { const n = gridStep(g, t); assert.ok(n >= last); if (n > last) changes++; last = n; }
  assert.ok(changes >= 15 && changes <= 16, 'two steps a beat over 8 beats: ' + changes);
  const listed = makeGrid({ bpm: 100, beats: [0.5, 1.0, 1.7, 2.2, 3.0] });
  const at = (t) => gridStep(listed, t);
  assert.ok(at(0.74) < at(0.76), 'half way through the first gap');
  assert.ok(at(1.34) < at(1.36), 'half way through the long gap');
  assert.equal(at(1.36), at(1.69));
  assert.ok(at(0.2) < at(0.5));
});

test('snap: the next quarter of a beat, never more than a quarter late, nothing when on one', () => {
  const g = makeGrid({ bpm: 120, offset: 0 });
  const q = 0.5 / 4;
  for (let t = 0; t < 3; t += 0.0173) {
    const d = snapDelay(g, t);
    assert.ok(d >= 0 && d <= q + 1e-9, 'within a quarter: ' + d);
    const at = t + d, k = at / q;
    assert.ok(Math.abs(k - Math.round(k)) < 0.01, 'lands on a quarter: ' + at);
  }
  assert.equal(snapDelay(g, 1.0), 0);
  assert.equal(snapDelay(g, 1.125), 0);
});

test('the Rush look eases in and out over at least 0.3 s and thins through its last two bars', () => {
  assert.equal(rushTarget(false, 1), 0);
  assert.equal(rushTarget(true, 1), 1);
  assert.equal(rushTarget(true, BUFF.thinBars / RUSH.bars), 1);
  assert.ok(Math.abs(rushTarget(true, 0) - BUFF.thinTo) < 1e-9);
  assert.ok(rushTarget(true, 1 / RUSH.bars) < 1 && rushTarget(true, 1 / RUSH.bars) > BUFF.thinTo);
  let k = 0, t = 0;
  while (k < 1) { k = approach(k, 1, 1 / 90); t += 1 / 90; }
  assert.ok(t >= 0.3, 'in over ' + t);
  t = 0;
  while (k > 0) { k = approach(k, 0, 1 / 90); t += 1 / 90; }
  assert.ok(t >= 0.3, 'out over ' + t);
});

test('the name shows about 1.5 s, eased in and out; the three words are in the text atlas', () => {
  const L = { alpha: 0, rise: 0, done: false };
  assert.equal(nameLook(0, L).alpha, 0);
  assert.ok(nameLook(BUFF.nameS / 2, L).alpha > 0.99);
  assert.equal(nameLook(BUFF.nameS, L).done, true);
  assert.ok(Math.abs(BUFF.nameS - 1.5) < 0.3);
  for (const k of RUSH.buffs) { assert.ok(BUFF_NAMES[k]); assert.ok(TOKENS.includes(BUFF_NAMES[k])); }
  assert.deepEqual(Object.values(BUFF_NAMES), ['chain', 'pierce', 'stream', 'laser']);   // pass 32 (SHOW): lowercase; pass 22 (BLADE): the laser's name shows the same way
});

test('an arc rises, is gone in about a quarter of a second (slower when gentle), twitches under 3 Hz', () => {
  assert.equal(arcAlpha(0), 0);
  assert.ok(arcAlpha(BUFF.arcInS) > 0.95);
  assert.equal(arcAlpha(BUFF.arcS), 0);
  assert.ok(BUFF.arcS <= 0.3 && BUFF.twitchHz < 3 && BUFF.breathHz < 3);
  assert.ok(arcAlpha(BUFF.arcS + 0.05, true) > 0, 'gentle lasts longer');
  for (let i = 0; i < 50; i++) { const v = arcJag(7, i); assert.ok(v >= 0 && v < 1); assert.equal(v, arcJag(7, i)); }
  assert.equal(chainNear({ x: 0, y: 0, z: 0 }, { x: CHAIN.reachM - 0.01, y: 0, z: 0 }) < Infinity, true);
  assert.equal(chainNear({ x: 0, y: 0, z: 0 }, { x: CHAIN.reachM + 0.01, y: 0, z: 0 }), Infinity);
  assert.equal(pierceAt(4, 4, 1.5), 1);
  assert.ok(pierceAt(1, 4, 1.5) > 0.25 && pierceAt(1, 4, 1.5) < 1, 'eased out of the hand: later than a quarter of the flight');
  const arcs = createArcs({});
  arcs.fire({ x: 0, y: 0, z: -2 }, { x: 1, y: 0, z: -2.5 }, 3);
  assert.equal(arcs.step(0.01, { x: 0, y: 0, z: 0 }), 1);
  // pass 27 (CHAIN): an arc with no shape of its own is a chain's, and that one stays to be read (chainLife)
  for (let i = 0; i < 40; i++) arcs.step(1 / 60, { x: 0, y: 0, z: 0 });
  assert.equal(arcs.live(), 1, 'a chain arc still reads after two thirds of a second');
  for (let i = 0; i < Math.ceil(chainLife() * 60); i++) arcs.step(1 / 60, { x: 0, y: 0, z: 0 });
  assert.equal(arcs.live(), 0, 'gone');
  // an arc with a shape of its own (the Stillness ready's) keeps its own short life
  arcs.fire({ x: 0, y: 0, z: -2 }, { x: 1, y: 0, z: -2.5 }, 3, false, { inS: 0.05, lifeS: 0.3 });
  for (let i = 0; i < 30; i++) arcs.step(1 / 60, { x: 0, y: 0, z: 0 });
  assert.equal(arcs.live(), 0, 'a shaped arc is gone in its own time');
});

test('a held trigger: one shot per new step of the grid, none once let go', () => {
  const g = makeGrid({ bpm: 120, offset: 0 });
  const s = createStream();
  s.press('right', 0.3, g);
  let n = 0;
  for (let t = 0.3; t < 2.3; t += 1 / 72) if (s.due('right', t, g)) n++;
  assert.equal(n, 8, 'four beats, two a beat');
  s.release('right');
  for (let t = 2.3; t < 3.3; t += 1 / 72) assert.equal(s.due('right', t, g), false);
  assert.equal(s.due('left', 3, g), false);
});

// ---- the play lane mounted ----------------------------------------------------------------------------------------------
class Ctx2D {
  constructor(c) { this.canvas = c; this.font = ''; }
  measureText(s) { return { width: String(s).length * 40 }; }
  getImageData(x, y, w, h) { return { data: new Uint8ClampedArray(w * h * 4).fill(128) }; }
}
for (const m of ['clearRect', 'fillRect', 'fillText', 'strokeText', 'drawImage', 'save', 'restore', 'beginPath', 'closePath', 'moveTo', 'lineTo', 'arc', 'arcTo', 'quadraticCurveTo', 'fill', 'stroke', 'scale', 'translate', 'rotate', 'setTransform', 'putImageData', 'rect', 'clip']) Ctx2D.prototype[m] = function () {};
Ctx2D.prototype.createLinearGradient = () => ({ addColorStop() {} });
Ctx2D.prototype.createRadialGradient = () => ({ addColorStop() {} });
globalThis.OffscreenCanvas = class { constructor(w, h) { this.width = w; this.height = h; } getContext() { return new Ctx2D(this); } };
globalThis.fetch = async () => ({ ok: true, status: 200, blob: async () => ({}), arrayBuffer: async () => new ArrayBuffer(8), headers: { get: () => 'image/jpeg' } });
globalThis.createImageBitmap = async () => ({ width: 800, height: 1000, close() {} });
const webRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const switches = await import('../../../dtrh/engine/xr/switches.js');
const { mount } = await import('../play/index.js');

async function stage(fd = null) {
  const cut = createCut();
  cut.audio = createAudio({ AudioContextCtor: null });
  const scene = new THREE.Scene();
  const xr = { presenting: false, on: () => () => {}, addRayTarget: () => () => {}, head: new THREE.PerspectiveCamera(), rig: new THREE.Group(), hands: {}, haptic: () => 1 };
  const renderer = { xr: { getController: () => null }, domElement: null, info: { render: { calls: 0 } }, initTexture() {} };
  const field = new THREE.Group(); scene.add(field);
  const camera = new THREE.PerspectiveCamera(75, 16 / 9, 0.05, 60); scene.add(camera);
  const media = { items: [{ id: 'x' }], pick: async () => [{ id: 'p', url: '/still', remote: true }], release: () => {} };
  const ev = { shot: [], pop: [], cut: [], chain: [], buff: [] };
  for (const k of Object.keys(ev)) cut.on(k, (e) => ev[k].push({ ...e, now: cut.time() }));
  if (fd) cut.flowDev(fd);
  const h = await mount({ THREE, renderer, scene, world: new THREE.Group(), field, xr, dome: { preset: null, on: () => () => {} }, media, cut,
    boot: { camera, motion: { level: 'full' } }, params: new URLSearchParams('') });
  cut.setPhase('play');
  const run = async (seconds, before = null, dt = 1 / 60) => {
    const n = Math.round(seconds / dt);
    for (let i = 0; i < n; i++) { cut.tick(dt); if (before) before(cut.time(), i); h.frame(dt); if (i % 30 === 0) await new Promise((r) => setImmediate(r)); }
  };
  return { cut, h, ev, field, run };
}
const targetsOf = (h) => { const T = h.api.targets(); return T.bubbles.map((b) => ({ ...b, type: 'bubble' })).concat(T.cards.map((c) => ({ ...c, type: 'card' }))).filter((x) => !x.claimed); };
const destroyed = (s) => s.ev.pop.concat(s.ev.cut);

test('chain: a destroyed target arcs to the nearest within reach, which goes by chain after hopS, two jumps at most', async () => {
  const s = await stage({ buff: 'chain' });
  await s.run(1);
  assert.equal(s.cut.buff.on, true); assert.equal(s.cut.buff.kind, 'chain');
  await s.run(30, (t, i) => { if (i % 20 === 0) { const T = targetsOf(s.h); if (T.length >= 2) s.h.api.fireAt(T[0], 'right'); } });
  const ch = s.ev.chain;
  assert.ok(ch.length >= 2, 'arcs: ' + ch.length);
  for (const c of ch) {
    assert.ok(c.hop >= 1 && c.hop <= CHAIN.hops);
    assert.ok(Math.hypot(c.to.x - c.from.x, c.to.y - c.from.y, c.to.z - c.from.z) <= CHAIN.reachM + 1e-6);
    const d = destroyed(s).find((e) => e.id === c.id && e.by === 'chain');
    if (d) assert.ok(d.now - c.now >= CHAIN.hopS - 1e-6 && d.now - c.now < CHAIN.hopS + 0.1, 'after hopS: ' + (d.now - c.now));
  }
  const byChain = destroyed(s).filter((e) => e.by === 'chain');
  assert.ok(byChain.length >= 1 && byChain.length <= ch.length);
  assert.ok(s.h.api.buff().arcs.fired === ch.length);
  // pass 33 (ARC): every arc that lands sheds its few sparks at the strike point (motion full)
  const B = s.h.api.buff();
  assert.ok(B.arcs.landed >= 1 && B.sparks === 4 * B.arcs.landed, 'sparks: ' + B.sparks + ' for ' + B.arcs.landed + ' landings');
  s.h.dispose();
});

test('pierce: one shot takes every target on its line, nearest first, the first by shot and the rest by pierce', async () => {
  const s = await stage({ buff: 'pierce' });
  await s.run(1);
  let fired = null;
  await s.run(30, () => {
    if (fired) return;
    const T = targetsOf(s.h).filter((x) => x.type === 'bubble');
    if (T.length < 2) return;
    T.sort((a, b) => a.dist - b.dist);
    const A = T[0], B = T[T.length - 1];
    const dx = B.x - A.x, dy = B.y - A.y, dz = B.z - A.z, L = Math.hypot(dx, dy, dz);
    if (L < 0.4) return;
    const o = { x: A.x - dx / L * 0.6, y: A.y - dy / L * 0.6, z: A.z - dz / L * 0.6 };
    s.h.api.fire('right', o, { x: dx, y: dy, z: dz });
    fired = { a: A.id, b: B.id };
  });
  assert.ok(fired, 'two bubbles were in the air');
  const pa = s.ev.pop.find((e) => e.id === fired.a), pb = s.ev.pop.find((e) => e.id === fired.b);
  assert.ok(pa && pb, 'both popped: ' + JSON.stringify(s.ev.pop.map((e) => [e.id, e.by])));
  assert.equal(pa.by, 'shot'); assert.equal(pb.by, 'pierce');
  assert.ok(pa.now <= pb.now, 'nearest first');
  const st = s.h.api.buff();
  assert.ok(st.pierces >= 1 && st.pierced >= 2 && st.pierced <= PIERCE.max * st.pierces);
  s.h.dispose();
});

test('stream: a held trigger fires by itself on every half beat, auto shots, and never in a hold', async () => {
  const s = await stage({ buff: 'stream', charge: true });
  await s.run(0.5);
  s.h.api.hold(true, { x: 0, y: 0.4, z: -6 });
  const t0 = s.cut.time();
  await s.run(3);
  const auto = s.ev.shot.filter((e) => e.auto);
  const bs = 60 / s.cut.grid.bpm;
  assert.ok(Math.abs(auto.length - 3 / (bs * STREAM.stepBeats)) <= 1.5, 'one a half beat: ' + auto.length);
  assert.equal(s.ev.shot.filter((e) => !e.auto).length, 1, 'the press itself');
  assert.equal(s.cut.mult.step >= 1, true);
  // a hold: no shot by itself
  assert.equal(s.cut.stillStart('right'), true);
  const before = s.ev.shot.filter((e) => e.auto).length;
  await s.run(0.5);
  assert.equal(s.ev.shot.filter((e) => e.auto).length, before, 'none in the hold');
  s.h.api.hold(false);
  void t0;
  s.h.dispose();
});

test('the look: white gold eases in, the name is up, arcs draw nothing at rest; the step widens the aim', async () => {
  const s = await stage({ buff: 'chain', step: MULT.top });
  const arcs = s.field.children.find((c) => c.name === 'cut-buff-arcs');
  assert.ok(arcs && arcs.visible, 'in the scene for warmScene');
  assert.equal(arcs.geometry.drawRange.count, 0, 'no arc, no draw');
  arcs.onAfterRender();
  await s.run(1 / 60);
  assert.equal(arcs.visible, false, 'once compiled it hides while no arc lives: no draw call at rest');
  await s.run(0.1);
  assert.ok(s.h.api.buff().look > 0 && s.h.api.buff().look < 1, 'easing in: ' + s.h.api.buff().look);
  assert.equal(s.h.api.buff().name, 'chain');
  await s.run(1);
  assert.equal(s.h.api.buff().look, 1);
  assert.equal(s.h.api.buff().name, 'chain');
  await s.run(1);
  assert.equal(s.h.api.buff().name, null, 'the name is gone after about 1.5 s');
  assert.equal(s.ev.buff.filter((e) => e.on).length, 1);
  // the multiplier's step is held during a Rush; the aim follows the step
  assert.equal(s.h.api.buff().wide, Math.round(aimWide(s.cut.mult.step) * 1000) / 1000);
  s.h.dispose();
});

test('flow off: no Rush, no buff, no look, the plain aim, snap off by default and on with the option', async () => {
  const s = await stage({ buff: 'chain', step: MULT.top });
  s.cut.setFlow(false);
  await s.run(2, (t, i) => { if (i % 15 === 0) { const T = targetsOf(s.h); if (T.length) s.h.api.fireAt(T[0], 'right'); } });
  const b = s.h.api.buff();
  assert.equal(b.on, false); assert.equal(b.look, 0); assert.equal(b.wide, 1); assert.equal(s.ev.chain.length, 0);
  assert.equal(b.snap, 'off'); assert.equal(b.snapped, 0);
  switches.setOption('snap', 'on');
  await s.run(2, (t, i) => { if (i % 15 === 0) { const T = targetsOf(s.h); if (T.length) s.h.api.fireAt(T[0], 'right'); } });
  assert.equal(s.h.api.buff().snap, 'on');
  assert.ok(s.h.api.buff().snapped > 0, 'sounds were moved onto the grid');
  switches.setOption('snap', 'off');
  s.h.dispose();
});
