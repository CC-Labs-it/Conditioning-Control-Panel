import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* The field's effects with depth (VR wave 7, lane L): engine/xr/field/fxLayer.js places lightning, bursts,
 * rings, threads, ink, trails, sparkles, residue, emote rain, light pools and ambient weather in the play
 * volume, from the same fieldFx.peek() buffers and port taps the flat overlay read, pinned to the real
 * bubbles game/xrField.js draws. Proven here with the vendored three.js (math and scene graph only, no
 * renderer), the real chaosField with a fake DOM, a fake xr session and a stub fieldFx whose buffers the
 * test fills. Nothing here can say how any of it looks, reads or feels inside a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');
const webRoot = path.join(here, '..', '..');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return next(pathToFileURL(path.join(webRoot, spec)).href, ctx);
    return next(spec, ctx);
  },
});

// ---- a small fake DOM, enough for createChaosField (no webview host: the page is not hosted) ----
class FakeEl {
  constructor(tag) {
    this.tagName = String(tag).toUpperCase(); this.children = []; this.parentNode = null; this.className = ''; this.textContent = '';
    this.dataset = {}; this.listeners = {};
    const cls = new Set();
    this.classList = {
      add: (...c) => c.forEach((x) => cls.add(x)), remove: (...c) => c.forEach((x) => cls.delete(x)),
      contains: (c) => cls.has(c), toggle: (c, f) => { const on = f === undefined ? !cls.has(c) : !!f; if (on) cls.add(c); else cls.delete(c); return on; },
    };
    const style = { setProperty(k, v) { style[k] = String(v); }, getPropertyValue(k) { return style[k] || ''; }, removeProperty(k) { delete style[k]; } };
    this.style = style;
  }
  get firstChild() { return this.children[0] || null; }
  get offsetWidth() { return 0; }
  get isConnected() { return !!this.parentNode; }
  appendChild(c) { c.parentNode = this; this.children.push(c); return c; }
  insertBefore(c) { c.parentNode = this; this.children.unshift(c); return c; }
  remove() { if (this.parentNode) this.parentNode.children = this.parentNode.children.filter((x) => x !== this); this.parentNode = null; }
  addEventListener(t, f) { (this.listeners[t] ||= []).push(f); }
  removeEventListener(t, f) { this.listeners[t] = (this.listeners[t] || []).filter((x) => x !== f); }
  getContext() { return null; }
}
const fakeWindow = new EventTarget();
Object.assign(fakeWindow, { innerWidth: 1280, innerHeight: 720, devicePixelRatio: 1,
  setTimeout: () => 0, clearTimeout: () => {}, setInterval: () => 0, clearInterval: () => {} });
globalThis.window = fakeWindow;
globalThis.document = { createElement: (t) => new FakeEl(t), documentElement: new FakeEl('html'), body: new FakeEl('body'), hidden: false,
  addEventListener() {}, removeEventListener() {}, querySelectorAll: () => [], querySelector: () => null, getElementById: () => null };
globalThis.requestAnimationFrame = () => 0;
globalThis.cancelAnimationFrame = () => {};
try { Object.defineProperty(globalThis, 'localStorage', { value: { getItem: () => null, setItem() {}, removeItem() {} }, configurable: true, writable: true }); } catch (e) { /* ignore */ }

const THREE = await import('../../vendor/three/three.module.min.js');
const { createChaosField, onChaosField } = await import('../game/chaosField.js');
const { buildPlain, buildDarter } = await import('../game/variants.js');
const { createXrField } = await import('../game/xrField.js');
const { pxToLocal } = await import('../engine/xr/field/shell.js');
const { DEPTH } = await import('../engine/xr/field/volume.js');
const { BOLT, newBoltRec, seedBolt, stepBolt, boltLevel, boltDone, buildBolt } = await import('../engine/xr/field/bolt3d.js');
const { createFxLayer, FX3D } = await import('../engine/xr/field/fxLayer.js');
const { createTagger } = await import('../engine/xr/field/fxPool.js');

function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, filter: 'none', lineWidth: 1, letterSpacing: '0px',
    globalCompositeOperation: 'source-over', shadowColor: '', shadowBlur: 0, shadowOffsetY: 0, textAlign: 'left', textBaseline: 'top', lineCap: '', lineJoin: '',
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText() {}, drawImage() {}, clearRect() {}, stroke() {}, fill() {}, fillRect() {}, setTransform() {}, setLineDash() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arc() {}, arcTo() {}, closePath() {}, clip() {},
    translate() {}, rotate() {}, quadraticCurveTo() {}, getImageData() { return { data: [0, 0, 0, 0] }; },
  };
  return { width: w, height: h, getContext: () => ctx };
}

function fakeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const targets = [];
  const scene = new THREE.Scene();
  const rig = new THREE.Group(), rigLocked = new THREE.Group(), headLocked = new THREE.Group();
  rig.add(rigLocked, headLocked);
  scene.add(rig);
  return {
    offered: true, presenting: true, rig, rigLocked, headLocked, scene, head: new THREE.PerspectiveCamera(), speedScale: 0.6, targets,
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); },
    addRayTarget(t) { targets.push(t); return () => { const i = targets.indexOf(t); if (i >= 0) targets.splice(i, 1); }; },
  };
}

/** The real field with a stub fieldFx whose buffers the test fills (the shape fieldFx.peek() hands over). */
function makeField() {
  const hud = new FakeEl('div');
  const lists = { bolts: [], residues: [], trail: [], sparkles: [], tethers: [], ink: [], beams: [], ambient: null, pal: {}, clock: 0 };
  const fx = {
    setInk() {}, setTethers() {}, draw() {}, clear() {}, inResidue: () => false, vibePoint() {}, setVibe() {}, addBolt() {}, addSparkle() {},
    peek(out = {}) { return Object.assign(out, lists); }, setDomPaint() {},
  };
  const field = createChaosField({
    hud, fx, canChannel: () => true,
    onBenignPopped() {}, onFreezeCaught() {}, onDefused() {}, onDetonated() {}, onTreatExpired() {}, onChannelBroken() {},
    onDarterCaught() {}, onTeaseTouched() {}, onTeaseDenied() {}, onBrittleShattered() {}, onBoundEnraged() {},
  });
  let port = null;
  const off = onChaosField((p) => { port = p; });
  off();
  return { field, port, lists };
}
const treat = (x, y) => { const s = buildPlain(0.2); s.spawnAt = { x, y }; s.motion = 'RoamBounce'; s.speedMult = 0; return s; };

function makePresenter(port, motion = 1) {
  const xr = fakeXr();
  const xf = createXrField({
    THREE, xr, port, win: fakeWindow, createCanvas: stubCanvas,
    loadImage: (url, cb) => { if (cb) cb(true); return { complete: true, naturalWidth: 256, width: 256, height: 256, src: url }; },
    lifeOf: () => null, motion: () => motion,
  });
  xf.mount(xr.rigLocked);
  return { xr, xf };
}

/** A seeded random source, so the shapes are the same every run. */
function seeded(s = 1) { return () => { s = (s * 16807) % 2147483647; return (s - 1) / 2147483646; }; }
const near = (p, q, eps = 1e-6) => Math.hypot(p.x - q.x, p.y - q.y, p.z - q.z) < eps;
const ptAt = (arr, i) => ({ x: arr[i * 3], y: arr[i * 3 + 1], z: arr[i * 3 + 2] });

// ---- lightning ----
test('a bolt runs from its source bubble to its target bubble, each at its own depth, and follows the target', () => {
  const { field, port, lists } = makeField();
  const a = field.spawn(treat(300, 300));
  const b = field.spawn(treat(800, 360));
  const { xf } = makePresenter(port);
  xf.tick(1 / 72);
  const pa = xf.placeOf(a), pb = xf.placeOf(b);
  assert.ok(Math.abs(pa.drawDepth - pb.drawDepth) > 0.05, 'the two bubbles float at different depths');
  lists.bolts.push({ ax: a.x, ay: a.y, ex: b.x, ey: b.y, life: 0.22, total: 0.22 });
  for (let i = 0; i < 6; i++) xf.tick(1 / 72);
  const rec = xf.fx.bolts.find((r) => r.live);
  assert.ok(rec, 'the bolt is drawn');
  assert.ok(near(ptAt(rec.pts, 0), pa.mesh.position, 1e-5), 'it leaves the source bubble where that bubble floats');
  assert.ok(near(ptAt(rec.pts, rec.npts - 1), pb.mesh.position, 1e-5), 'it lands on the target bubble where that bubble floats');
  assert.ok(Math.abs(Math.hypot(rec.pts[0], rec.pts[1], rec.pts[2]) - pa.drawDepth) < 1e-6);
  const e = rec.npts - 1;
  assert.ok(Math.abs(Math.hypot(rec.pts[e * 3], rec.pts[e * 3 + 1], rec.pts[e * 3 + 2]) - pb.drawDepth) < 1e-6);
  // the target drifts: the bolt's end stays on it
  b.x += 60; b.y -= 20;
  xf.tick(1 / 72);
  assert.ok(near(ptAt(rec.pts, rec.npts - 1), xf.placeOf(b).mesh.position, 1e-5), 'the end follows its bubble');
  assert.ok(xf.stats().fxDraws >= 2 && xf.stats().fxDraws <= 3, 'ribbons and sparks: at most three fx draws');
  xf.unmount();
});

test('a bolt from the sky (nothing drawn at its source) takes its target\'s depth; with neither end pinned it sits on the reference shell', () => {
  const place = { find(x, y, a) { a.ref = null; a.b = null; return false; }, follow: () => false, cursorDepth: () => 2 };
  const fx = createFxLayer({ THREE, place, rand: seeded(3) });
  fx.resize(1280, 720);
  fx.frame(1 / 72, { bolts: [{ ax: 100, ay: 0, ex: 600, ey: 400, life: 0.22, total: 0.22 }], residues: [], trail: [], sparkles: [], tethers: [], ink: [], beams: [] }, 1);
  const rec = fx.bolts.find((r) => r.live);
  assert.ok(Math.abs(Math.hypot(rec.a.x, rec.a.y, rec.a.z) - DEPTH.refM) < 1e-9);
  assert.ok(Math.abs(Math.hypot(rec.b.x, rec.b.y, rec.b.z) - DEPTH.refM) < 1e-9);
  const want = pxToLocal(600, 400, 1280, 720, {}, DEPTH.refM);
  assert.ok(near(rec.b, want, 1e-9));
  fx.dispose();
});

test('a bolt jags in all three axes and keeps its ends exact; forks leave the path', () => {
  const rand = seeded(7);
  let offLine = 0, forked = 0;
  for (let n = 0; n < 40; n++) {
    const rec = newBoltRec();
    Object.assign(rec.a, { x: -0.4, y: -0.2, z: -1.6 });
    Object.assign(rec.b, { x: 0.5, y: 0.1, z: -3.4 });
    seedBolt(rec, rand);
    buildBolt(rec);
    assert.ok(near(ptAt(rec.pts, 0), rec.a, 1e-6) && near(ptAt(rec.pts, rec.npts - 1), rec.b, 1e-6));
    const vx = rec.b.x - rec.a.x, vy = rec.b.y - rec.a.y, vz = rec.b.z - rec.a.z, L = Math.hypot(vx, vy, vz);
    for (let i = 1; i < rec.npts - 1; i++) {
      const p = ptAt(rec.pts, i);
      const t = ((p.x - rec.a.x) * vx + (p.y - rec.a.y) * vy + (p.z - rec.a.z) * vz) / (L * L);
      const d = Math.hypot(p.x - rec.a.x - vx * t, p.y - rec.a.y - vy * t, p.z - rec.a.z - vz * t);
      assert.ok(d <= BOLT.jagMaxM + 1e-9, 'a jag stays within its cap');
      offLine = Math.max(offLine, d);
    }
    if (rec.nForks) {
      forked++;
      const tip = ptAt(rec.forkPts, 4);
      const base = ptAt(rec.forkPts, 0);
      assert.ok(Math.hypot(tip.x - base.x, tip.y - base.y, tip.z - base.z) > 0.05, 'a fork reaches away from its jag');
    }
  }
  assert.ok(offLine > 0.01, 'the path wanders off the straight line');
  assert.ok(forked > 5 && forked < 40, 'some bolts fork, some do not (0 to 2, as on the page)');
});

test('a bolt eases in and out over at least 120 ms each way and never steps', () => {
  const rec = newBoltRec();
  Object.assign(rec.b, { x: 0, y: 0, z: -2 });
  Object.assign(rec.a, { x: 0.5, y: 0, z: -2 });
  seedBolt(rec, seeded(2));
  assert.ok(BOLT.inS >= 0.12 && BOLT.outS >= 0.12);
  const dt = 0.001;
  let full = -1, prev = boltLevel(rec), maxStep = 0;
  for (let i = 0; i < 400; i++) {
    stepBolt(rec, dt, 1, seeded(i + 1));
    const lv = boltLevel(rec);
    maxStep = Math.max(maxStep, Math.abs(lv - prev)); prev = lv;
    if (full < 0 && lv >= 0.999) full = rec.age;
    if (i === 200) rec.dyingAt = rec.age;
  }
  assert.ok(full >= 0.12, `full brightness only after ${full}s`);
  assert.ok(boltDone(rec));
  // fading out from full takes at least the floor too
  const rec2 = newBoltRec();
  seedBolt(rec2, seeded(5));
  rec2.age = 1; rec2.dyingAt = 1;
  let zero = -1;
  for (let i = 0; i < 400 && zero < 0; i++) { rec2.age += dt; if (boltLevel(rec2) <= 0.001) zero = rec2.age - 1; }
  assert.ok(zero >= 0.12, `dark only after ${zero}s`);
  assert.ok(maxStep <= 1.5 * dt / 0.12 + 1e-9, 'no step faster than a 120 ms ease allows (smoothstep slope)');
  // through the layer: the flat bolt lives 0.22 s, the headset one eases in and out round it
  const fx = createFxLayer({ THREE, rand: seeded(9) });
  fx.resize(1280, 720);
  const src = { ax: 100, ay: 100, ex: 400, ey: 300, life: 0.22, total: 0.22 };
  const pk = { bolts: [src], residues: [], trail: [], sparkles: [], tethers: [], ink: [], beams: [] };
  let last = 0, steepest = 0, lit = 0;
  for (let i = 0; i < 90; i++) {
    src.life -= 1 / 90;
    if (src.life <= 0) pk.bolts = [];
    fx.frame(1 / 90, pk, 1, { x: 0, y: 0, z: 0 });
    const r = fx.bolts.find((q) => q.live);
    const lv = r ? boltLevel(r) : 0;
    steepest = Math.max(steepest, Math.abs(lv - last)); last = lv;
    if (lv > 0.01) lit++;
  }
  assert.ok(steepest <= 1.5 * (1 / 90) / 0.12 + 1e-9, 'eased frame to frame');
  assert.ok(lit / 90 >= 0.24, 'visible for at least the two eases');
  assert.equal(fx.counts.bolts, 0, 'and gone once faded');
  fx.dispose();
});

test('the jaggedness re-seeds at most 12 times a second, whatever the frame rate, and never with motion off', () => {
  const rec = newBoltRec();
  Object.assign(rec.b, { x: 0, y: 0, z: -2 });
  seedBolt(rec, seeded(4));
  const r = seeded(11);
  let t = 0, n = 0;
  while (t < 5) {
    const dt = r() < 0.05 ? 0.1 : 1 / 120 + r() * (1 / 30 - 1 / 120);
    n += stepBolt(rec, dt, 1, r);
    t += dt;
  }
  assert.ok(n / t <= 12, `${(n / t).toFixed(2)} re-seeds a second`);
  assert.ok(n / t >= 8, 'and it does crackle');
  const before = rec.reseeds;
  for (let i = 0; i < 200; i++) stepBolt(rec, 1 / 72, 0, r);
  assert.equal(rec.reseeds, before, 'motion off holds the shape');
  // the morph: between two re-seeds the path moves continuously
  const rec2 = newBoltRec();
  Object.assign(rec2.b, { x: 1, y: 0, z: -2 });
  seedBolt(rec2, seeded(6));
  buildBolt(rec2);
  let prevMid = ptAt(rec2.pts, 2), worst = 0;
  for (let i = 0; i < 300; i++) {
    stepBolt(rec2, 1 / 300, 1, r);
    buildBolt(rec2);
    const p = ptAt(rec2.pts, 2);
    worst = Math.max(worst, Math.hypot(p.x - prevMid.x, p.y - prevMid.y, p.z - prevMid.z));
    prevMid = p;
  }
  assert.ok(worst < BOLT.jagMaxM * 0.5, `a jag point moves at most ${worst.toFixed(4)} m in a 3 ms step: it morphs, it does not snap`);
});

test('the brightness is capped: no bolt strand adds more than BOLT.coreA of its colour, sparks under BOLT.sparkA', () => {
  const fx = createFxLayer({ THREE, rand: seeded(12) });
  fx.resize(1280, 720);
  const pk = { bolts: [], residues: [], trail: [], sparkles: [], tethers: [], ink: [], beams: [] };
  for (let i = 0; i < 6; i++) pk.bolts.push({ ax: 100 + i * 50, ay: 100, ex: 600, ey: 400, life: 0.22, total: 0.22 });
  let maxRib = 0, maxSpr = 0;
  for (let f = 0; f < 60; f++) {
    fx.frame(1 / 72, pk, 1, { x: 0, y: 0, z: 0 });
    const col = fx.families.ribbons.mesh.geometry.getAttribute('aCol').array;
    for (let i = 3; i < fx.families.ribbons.verts * 4; i += 4) maxRib = Math.max(maxRib, col[i]);
    const sc = fx.families.play.mesh.geometry.getAttribute('aCol').array;
    for (let i = 3; i < fx.families.play.count * 4; i += 4) maxSpr = Math.max(maxSpr, sc[i]);
  }
  assert.ok(maxRib > 0.3, 'bolts drew');
  assert.ok(maxRib <= BOLT.coreA + 1e-6, `ribbon alpha ${maxRib}`);
  assert.ok(maxSpr <= Math.max(BOLT.sparkA, BOLT.strikeA) + 1e-6, `sprite alpha ${maxSpr}`);
  fx.dispose();
});

// ---- the rest, each at its depth ----
test('bursts, hold rings and ripples sit at their bubble\'s depth; sparks never fly toward the player', () => {
  const { field, port } = makeField();
  const a = field.spawn(treat(400, 300));
  const { xf } = makePresenter(port);
  xf.tick(1 / 72);
  const d = xf.placeOf(a).drawDepth;
  const before = xf.fx.pool.spawned;
  field.sparkleBurst(a.x, a.y, 'golden', 120);
  field.castRipple(a.x, a.y, 260, 520);
  xf.tick(1 / 72);
  const placed = xf.fx.pool.parts.filter((p) => p.live);
  assert.ok(xf.fx.pool.spawned - before >= FX3D.burstSparks, 'the pop threw its sparks');
  for (const p of placed) {
    const out = p.x * p.vx + p.y * p.vy + p.z * p.vz;   // the head sits at the rig origin in this fake
    assert.ok(out >= -1e-9, 'every spark leaves away from the player');
  }
  assert.ok(xf.fx.counts.bursts === 1 && xf.fx.counts.rings >= 2, 'a bloom, its variant ring and the ripple');
  // the ripple and the burst were pinned to the bubble's own distance
  const play = xf.fx.families.play.mesh.geometry.getAttribute('aPos').array;
  let atDepth = 0;
  for (let i = 0; i < xf.fx.families.play.count; i++) {
    if (Math.abs(Math.hypot(play[i * 3], play[i * 3 + 1], play[i * 3 + 2]) - d) < 1e-6) atDepth++;
  }
  assert.ok(atDepth >= 2, 'bloom and rings drawn at the bubble\'s depth');
  // with nothing to pin to, a ripple sits at the ray's depth
  xf.fx.ripple(1100, 650, 200, 500, false);
  xf.tick(1 / 72);
  assert.ok(xf.stats().fxDraws >= 1);
  xf.unmount();
});

test('the Bound\'s thread hangs between its two bubbles in 3D; ink and trail keep the depth they were laid at', () => {
  const { field, port, lists } = makeField();
  const a = field.spawn(treat(300, 300));
  const b = field.spawn(treat(900, 300));
  const { xf } = makePresenter(port);
  xf.tick(1 / 72);
  lists.tethers = [{ ax: a.x, ay: a.y, bx: b.x, by: b.y, fraying: false }];
  xf.tick(1 / 72);
  const pos = xf.fx.families.ribbons.mesh.geometry.getAttribute('position').array;
  const pa = xf.placeOf(a).mesh.position, pb = xf.placeOf(b).mesh.position;
  const firstMid = { x: (pos[0] + pos[3]) / 2, y: (pos[1] + pos[4]) / 2, z: (pos[2] + pos[5]) / 2 };
  const lastV = (FX3D.tetherPts - 1) * 2;
  const lastMid = { x: (pos[lastV * 3] + pos[lastV * 3 + 3]) / 2, y: (pos[lastV * 3 + 1] + pos[lastV * 3 + 4]) / 2, z: (pos[lastV * 3 + 2] + pos[lastV * 3 + 5]) / 2 };
  assert.ok(near(firstMid, pa, 1e-5) && near(lastMid, pb, 1e-5), 'the thread is tied to both bubbles where they float');
  lists.tethers = [];
  // the tagger: a point keeps the depth it was laid at, whatever the depth later
  const tag = createTagger(8);
  const list = [{ x: 1 }, { x: 2 }];
  let depth = 1.5;
  tag.sync(list, () => depth);
  depth = 3.5;
  list.push({ x: 3 });
  list.shift();
  tag.sync(list, () => depth);
  assert.equal(tag.dep(0), 1.5, 'an old point keeps its depth');
  assert.equal(tag.dep(1), 3.5, 'a new one takes the depth of its moment');
  assert.equal(tag.n, 2);
  xf.unmount();
});

test('ambient weather spreads through the volume at fixed depths, all beyond the HUD keep-out', () => {
  const fx = createFxLayer({ THREE, rand: seeded(5) });
  fx.resize(1280, 720);
  const parts = [];
  for (let i = 0; i < 24; i++) parts.push({ x: 50 + i * 50, y: 100 + (i % 5) * 100, size: 3, life: 0, total: 1, phase: i, col: [255, 255, 255] });
  const pk = { bolts: [], residues: [], trail: [], sparkles: [], tethers: [], ink: [], beams: [], ambient: { def: { alpha: 0.4, shape: 'dot' }, parts } };
  fx.frame(1 / 72, pk, 1);
  const p0 = Float32Array.from(fx.families.weather.mesh.geometry.getAttribute('aPos').array.slice(0, 24 * 3));
  const depths = new Set();
  for (let i = 0; i < 24; i++) {
    const d = Math.hypot(p0[i * 3], p0[i * 3 + 1], p0[i * 3 + 2]);
    assert.ok(d >= FX3D.ambientNearM - 1e-6 && d <= FX3D.ambientFarM + 1e-6);
    assert.ok(d > DEPTH.hudClearM);
    depths.add(d.toFixed(2));
  }
  assert.ok(depths.size >= 18, 'spread, not one sheet');
  fx.frame(1 / 72, pk, 1);
  const p1 = fx.families.weather.mesh.geometry.getAttribute('aPos').array;
  for (let i = 0; i < 24 * 3; i++) assert.ok(Math.abs(p1[i] - p0[i]) < 1e-6, 'a mote keeps its depth frame to frame');
  fx.dispose();
});

// ---- budget ----
test('the pools stay bounded under churn and nothing grows', () => {
  const rand = seeded(21);
  const place = { find(x, y, a) { a.ref = null; a.b = null; return false; }, follow: () => false, cursorDepth: () => 2.2 };
  const fx = createFxLayer({ THREE, place, rand });
  fx.resize(1280, 720);
  const pk = { bolts: [], residues: [], trail: [], sparkles: [], tethers: [], ink: [], beams: [], ambient: null, clock: 0 };
  const rib = fx.families.ribbons.mesh.geometry, spr = fx.families.play.mesh.geometry;
  const sizes = [rib.getAttribute('position').array.length, spr.getAttribute('aPos').array.length];
  for (let f = 0; f < 600; f++) {
    for (let k = 0; k < 4; k++) pk.bolts.push({ ax: rand() * 1280, ay: rand() * 720, ex: rand() * 1280, ey: rand() * 720, life: 0.22, total: 0.22 });
    if (pk.bolts.length > 40) pk.bolts.splice(0, 8);
    pk.sparkles.push({ x: rand() * 1280, y: rand() * 720, life: 0.5 });
    pk.ink.push({ x: (f * 7) % 1280, y: 300, lifeMs: 4000 });
    if (pk.ink.length > 280) pk.ink.splice(0, pk.ink.length - 280);
    pk.trail.push({ x: rand() * 1280, y: rand() * 720, life: 0.45 });
    if (pk.trail.length > 200) pk.trail.splice(0, 50);
    if (f % 30 === 0) pk.residues.push({ x: rand() * 1280, y: rand() * 720, r: 170, life: 2, total: 2 });
    pk.tethers = [{ ax: 100, ay: 100, bx: 400, by: 200, fraying: f % 2 === 0 }];
    for (let k = 0; k < 3; k++) fx.burst(rand() * 1280, rand() * 720, 'golden', 110);
    fx.ripple(rand() * 1280, rand() * 720, 200, 600, f % 2 === 0);
    fx.holdRing(rand() * 1280, rand() * 720, 120, 'defused', 1);
    fx.emotes(rand() * 1280, rand() * 720, 12);
    for (const s of pk.sparkles) s.life -= 1 / 60;
    pk.sparkles = pk.sparkles.filter((s) => s.life > 0);
    fx.frame(1 / 60, pk, 1, { x: 0, y: 0, z: 0 });
    const c = fx.counts;
    assert.ok(c.motes <= FX3D.particles && c.bolts <= BOLT.cap && c.bursts <= FX3D.burstCap && c.rings <= FX3D.ringCap);
    assert.ok(fx.families.play.count <= FX3D.playSprites && fx.families.weather.count <= FX3D.weatherSprites);
    assert.ok(fx.families.ribbons.verts <= FX3D.ribbonVerts);
  }
  assert.equal(fx.pool.parts.length, FX3D.particles, 'the pool never grows');
  assert.equal(fx.bolts.length, BOLT.cap);
  assert.equal(rib.getAttribute('position').array.length, sizes[0], 'the ribbon buffer is the one made at the start');
  assert.equal(spr.getAttribute('aPos').array.length, sizes[1], 'and so is the sprite buffer');
  for (const a of [rib.getAttribute('position').array, spr.getAttribute('aPos').array]) {
    for (let i = 0; i < a.length; i++) assert.ok(Number.isFinite(a[i]), 'no NaN reaches the GPU');
  }
  assert.ok(fx.draws <= 3, 'three draws at the busiest');
  // quiet again: nothing is drawn
  for (const k of ['bolts', 'sparkles', 'ink', 'trail', 'residues', 'tethers']) pk[k] = [];
  for (let f = 0; f < 150; f++) fx.frame(1 / 60, pk, 1);
  assert.equal(fx.draws, 0, 'idle costs no draw');
  fx.dispose();
});

test('motion off: no sparks, no thrown motes, rings hold their middle size, bolts hold their shape', () => {
  const fx = createFxLayer({ THREE, rand: seeded(8) });
  fx.resize(1280, 720);
  const pk = { bolts: [{ ax: 100, ay: 100, ex: 500, ey: 400, life: 0.22, total: 0.22 }], residues: [{ x: 300, y: 300, r: 170, life: 2, total: 2 }], trail: [], sparkles: [], tethers: [], ink: [], beams: [] };
  fx.frame(1 / 72, pk, 0);
  fx.burst(300, 300, 'plain', 110);
  fx.emotes(300, 300, 12);
  for (let i = 0; i < 40; i++) fx.frame(1 / 72, pk, 0);
  assert.equal(fx.pool.spawned, 0, 'nothing thrown');
  assert.equal(fx.boltStats.reseeds, 0, 'no re-seed');
  fx.dispose();
});

// ---- lifecycle and rule zero ----
test('detach frees everything the effects made', () => {
  const { field, port, lists } = makeField();
  const a = field.spawn(treat(300, 300));
  const { xf } = makePresenter(port);
  xf.tick(1 / 72);
  lists.bolts.push({ ax: 100, ay: 100, ex: a.x, ey: a.y, life: 0.22, total: 0.22 });
  lists.ambient = { def: { alpha: 0.4, shape: 'ring' }, parts: [{ x: 10, y: 10, size: 3, life: 0, total: 1, col: [255, 255, 255] }] };
  field.sparkleBurst(a.x, a.y, 'plain', 110);
  for (let i = 0; i < 12; i++) xf.tick(1 / 72);
  assert.equal(xf.stats().fxDraws, 3, 'weather, ribbons and sparks all draw');
  const fxMeshes = [];
  xf.fx.group.traverse((o) => { if (o.isMesh) fxMeshes.push(o); });
  assert.equal(fxMeshes.length, 3, 'three meshes, one per family');
  const disposed = [];
  for (const m of fxMeshes) for (const o of [m.material, m.geometry]) { const d = o.dispose.bind(o); o.dispose = () => { disposed.push(o); d(); }; }
  xf.unmount();
  for (const m of fxMeshes) {
    assert.ok(disposed.includes(m.material), `${m.name} material freed`);
    assert.ok(disposed.includes(m.geometry), `${m.name} geometry freed`);
  }
  assert.equal(xf.fx.group.parent, null);
  assert.equal(xf.fx.draws, 0);
  assert.equal(xf.fx.counts.bolts, 0);
  assert.equal(xf.fx.pool.live, 0);
});

test('rule zero and no second simulation: the effects layer reads fieldFx, never writes it, and touches no DOM', () => {
  for (const f of ['engine/xr/field/fxLayer.js', 'engine/xr/field/bolt3d.js', 'engine/xr/field/fxPool.js', 'engine/xr/field/fxSprites.js', 'engine/xr/field/fxRibbons.js']) {
    const src = read(f);
    assert.ok(!/document\.|window\./.test(src), `${f} touches no DOM`);
    assert.ok(!/\.(addBolt|addResidue|addSparkle|setTethers|setInk|setBeams|setAmbient|vibePoint)\(/.test(src), `${f} never feeds fieldFx`);
  }
  const fieldFx = read('game/fieldFx.js');
  assert.ok(/peek\(out = \{\}\)/.test(fieldFx), 'the flat layer keeps its read-only seam');
  const lfx = read('engine/xr/field/fxLayer.js');
  assert.ok(!/getContext|CanvasTexture/.test(lfx), 'no overlay canvas any more');
});

test('a darter\'s sparkles gather round the rabbit at its depth', () => {
  const { field, port, lists } = makeField();
  const ds = buildDarter(0.4, { atX: 500, atY: 300 });
  const dart = field.spawn(ds);
  const { xf } = makePresenter(port);
  xf.tick(1 / 72);
  const d = xf.placeOf(dart).drawDepth;
  lists.sparkles = [{ x: dart.x, y: dart.y, life: 0.5 }];
  xf.tick(1 / 72);
  const p = xf.fx.families.play.mesh.geometry.getAttribute('aPos').array;
  let close = 0;
  for (let i = 0; i < xf.fx.families.play.count; i++) if (Math.abs(Math.hypot(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]) - d) < 0.1) close++;
  assert.ok(close >= 2, 'the sparkle and its core sit within 10 cm of the rabbit\'s depth');
  xf.unmount();
});
