import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

/* The headset's governor (VR wave 9, lane C): engine/xr/census.js counts what three.js draws into
 * window.__dtrhVR.gpu once a second and switches flat transparent double-sided quads to a single pass;
 * engine/xr/comfort.js is the comfort guard other waves route their effects through; shared/quality.js
 * carries the spectacle caps. Proven with a fake renderer, a fake scene and a fake THREE; nothing here can say
 * what the device's frame times are, and the emulator's are meaningless too. */

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8').replace(/\r\n/g, '\n');

const census = await import('../engine/xr/census.js');
const { CENSUS, percentile, twoPass, familyOf, flatMesh, createSinglePass, createCensus, mountCensus } = census;
const comfort = await import('../engine/xr/comfort.js');
const { COMFORT, createComfort } = comfort;
const { XR_BUDGET } = await import('../shared/quality.js');

// ---- a small fake scene graph -------------------------------------------------------------------------------
const DoubleSide = 2, FrontSide = 0;
class Obj {
  constructor(name = '') { this.name = name; this.children = []; this.parent = null; this.visible = true; this.frustumCulled = true; this.layers = { test: () => true }; }
  add(...os) { for (const o of os) { o.parent = this; this.children.push(o); } return this; }
  traverseVisible(fn) { if (!this.visible) return; fn(this); for (const c of this.children) c.traverseVisible(fn); }
}
const mat = (o = {}) => Object.assign({ type: 'MeshBasicMaterial', visible: true, transparent: false, side: FrontSide, forceSinglePass: false }, o);
const geo = (type = 'PlaneGeometry', o = {}) => Object.assign({ type, groups: [], morphAttributes: {} }, o);
function mesh(name, g, m, extra = {}) { const o = new Obj(name); o.isMesh = true; o.geometry = g; o.material = m; return Object.assign(o, extra); }
function makeScene() { const s = new Obj(''); s.isScene = true; s.onAfterRender = function () {}; return s; }
function makeRenderer() { return { info: { render: { calls: 0, triangles: 0, points: 0 }, memory: { textures: 7, geometries: 5 }, programs: [1, 2, 3] } }; }
const arrayCam = () => ({ isArrayCamera: true, cameras: [{}, {}] });
const clock = () => { let t = 0; const f = () => t; f.set = (v) => { t = v; }; f.add = (v) => { t += v; }; return f; };

test('percentile is the nearest rank of a sorted window', () => {
  const s = Float32Array.from([1, 2, 3, 4, 5, 6, 7, 8, 9, 10]);
  assert.equal(percentile(s, 10, 0.5), 5);
  assert.equal(percentile(s, 10, 0.95), 10);
  assert.equal(percentile(s, 10, 0.99), 10);
  assert.equal(percentile(s, 0, 0.5), 0);
  assert.equal(percentile(s, 4, 0.5), 2);
});

test('twoPass follows the r169 rule: transparent, double sided, no forceSinglePass', () => {
  assert.equal(twoPass(mat({ transparent: true, side: DoubleSide })), true);
  assert.equal(twoPass(mat({ transparent: true, side: DoubleSide, forceSinglePass: true })), false);
  assert.equal(twoPass(mat({ transparent: false, side: DoubleSide })), false);
  assert.equal(twoPass(mat({ transparent: true, side: FrontSide })), false);
  assert.equal(twoPass(null), false);
});

test('familyOf books an object under the nearest name, else its geometry and material types', () => {
  const sc = makeScene();
  const fam = new Obj('xr-ribs');
  const inner = new Obj('');
  const m = mesh('', geo('TorusGeometry'), mat());
  sc.add(fam); fam.add(inner); inner.add(m);
  assert.equal(familyOf(m, sc), 'xr-ribs');
  const loose = mesh('', geo('PlaneGeometry'), mat());
  sc.add(loose);
  assert.equal(familyOf(loose, sc), '~PlaneGeometry/MeshBasicMaterial');
  const named = mesh('xr-dust', geo('BufferGeometry'), mat({ type: 'ShaderMaterial' }));
  fam.add(named);
  assert.equal(familyOf(named, sc), 'xr-dust', 'its own name first');
});

test('the census averages per eye, books families and second passes, and reads the frame periods', () => {
  const sc = makeScene();
  const r = makeRenderer();
  const now = clock();
  const ribs = new Obj('xr-ribs');
  ribs.add(mesh('', geo('TorusGeometry'), mat()));
  const card = mesh('', geo('PlaneGeometry'), mat({ transparent: true, side: DoubleSide }));
  const hidden = mesh('xr-hidden', geo(), mat()); hidden.visible = false;
  const offMat = mesh('xr-off', geo(), mat({ visible: false }));
  const multi = mesh('xr-multi', geo('BoxGeometry', { groups: [{ materialIndex: 0 }, { materialIndex: 1 }, { materialIndex: 0 }] }), [mat(), mat({ visible: false })]);
  sc.add(ribs, card, hidden, offMat, multi);
  const c = createCensus({ renderer: r, scene: sc, now });
  // 10 frames 11 ms apart, one of 40 ms; each frame draws 60 calls over both eyes
  const cam = arrayCam();
  for (let i = 0; i < 12; i++) {
    r.info.render.calls = 60; r.info.render.triangles = 2000; r.info.render.points = 100;
    c.frame(cam);
    now.add(i === 6 ? 40 : 11);
  }
  const g = c.refresh();
  assert.equal(g.views, 2);
  assert.equal(g.calls, 30, 'per eye');
  assert.equal(g.triangles, 1000);
  assert.equal(g.points, 50);
  assert.equal(g.callsPeak, 30);
  assert.equal(g.frames, 11, 'the first frame only starts the clock');
  assert.equal(g.frameMs.p50, 11);
  assert.equal(g.frameMs.max, 40);
  assert.equal(g.slowFrames, 1);
  assert.equal(g.slowTotal, 1);
  assert.equal(g.frameHist.length, CENSUS.histMs.length + 1);
  assert.equal(g.frameHist.reduce((a, b) => a + b, 0), 11);
  assert.equal(g.frameHist[CENSUS.histMs.length], 1, 'the 40 ms frame sits in the open bucket');
  assert.equal(g.textures, 7); assert.equal(g.geometries, 5); assert.equal(g.programs, 3);
  assert.deepEqual(g.families, { '~PlaneGeometry/MeshBasicMaterial': 2, 'xr-multi': 2, 'xr-ribs': 1 });
  assert.equal(g.familyCalls, 5);
  assert.equal(g.twoPass, 1);
  for (const v of Object.values(g.families)) assert.equal(typeof v, 'number');
  // the next window starts empty
  const g2 = c.refresh();
  assert.equal(g2.frames, 0);
  assert.equal(g2.slowFrames, 0);
  assert.equal(g2.slowTotal, 1);
});

test('the census culls against the camera frustum the way three does', () => {
  const sc = makeScene();
  const inside = mesh('xr-in', geo(), mat());
  const outside = mesh('xr-out', geo(), mat());
  const unculled = mesh('xr-always', geo(), mat()); unculled.frustumCulled = false;
  outside.away = true; unculled.away = true;
  sc.add(inside, outside, unculled);
  const THREE = {
    Matrix4: class { multiplyMatrices() { return this; } },
    Frustum: class { setFromProjectionMatrix() { return this; } intersectsObject(o) { return !o.away; } intersectsSprite(o) { return !o.away; } },
  };
  const cam = Object.assign(arrayCam(), { projectionMatrix: {}, matrixWorldInverse: {} });
  const c = createCensus({ THREE, renderer: makeRenderer(), scene: sc, now: clock() });
  c.frame(cam);
  assert.deepEqual(c.refresh().families, { 'xr-always': 1, 'xr-in': 1 });
});

test('the families list keeps the biggest and folds the rest into (other)', () => {
  const sc = makeScene();
  for (let i = 0; i < CENSUS.maxFamilies + 3; i++) {
    const n = i < 3 ? 5 : 1;
    for (let k = 0; k < n; k++) sc.add(mesh(`xr-f${String(i).padStart(2, '0')}`, geo(), mat()));
  }
  const c = createCensus({ renderer: makeRenderer(), scene: sc, now: clock() });
  const g = c.refresh();
  assert.equal(Object.keys(g.families).length, CENSUS.maxFamilies + 1);
  assert.equal(g.families['xr-f00'], 5);
  assert.equal(g.families['(other)'], 3);
  assert.equal(g.familyCalls, 3 * 5 + CENSUS.maxFamilies);
});

test('flatMesh accepts one flat plain quad and nothing else', () => {
  const dbl = () => mat({ transparent: true, side: DoubleSide });
  assert.equal(flatMesh(mesh('', geo('PlaneGeometry'), dbl()), dbl()), true);
  for (const t of ['CircleGeometry', 'RingGeometry']) assert.equal(flatMesh(mesh('', geo(t), dbl()), dbl()), true);
  for (const t of ['SphereGeometry', 'TubeGeometry', 'BoxGeometry', 'BufferGeometry']) assert.equal(flatMesh(mesh('', geo(t), dbl()), dbl()), false, t);
  const shader = mat({ type: 'ShaderMaterial', transparent: true, side: DoubleSide });
  assert.equal(flatMesh(mesh('', geo(), shader), shader), false, 'a shader of its own may bend the quad');
  const hooked = dbl(); hooked.onBeforeCompile = () => {};
  assert.equal(flatMesh(mesh('', geo(), hooked), hooked), false);
  const m = dbl();
  assert.equal(flatMesh(mesh('', geo(), m, { isInstancedMesh: true }), m), false, 'instances may overlap each other');
  assert.equal(flatMesh(mesh('', geo('PlaneGeometry', { morphAttributes: { position: [{}] } }), m), m), false);
  assert.equal(flatMesh(mesh('', geo(), mat({ transparent: true })), mat({ transparent: true })), false, 'front side only: one pass already');
});

test('the single-pass governor switches flat quads once and puts back a material it finds on anything else', () => {
  const sp = createSinglePass();
  const flatMat = mat({ transparent: true, side: DoubleSide });
  const quad = mesh('', geo(), flatMat);
  sp.settle(quad, flatMat);
  assert.equal(flatMat.forceSinglePass, true);
  assert.equal(sp.switched, 1);
  sp.settle(quad, flatMat);
  assert.equal(sp.switched, 1, 'once');
  // the same material later seen on a sphere: two passes again, for good
  const ball = mesh('', geo('SphereGeometry'), flatMat);
  sp.settle(ball, flatMat);
  assert.equal(flatMat.forceSinglePass, false);
  assert.equal(sp.switched, 0);
  sp.settle(quad, flatMat);
  assert.equal(flatMat.forceSinglePass, false, 'never switched again');
  // a material first seen on a curved mesh is never switched
  const curved = mat({ transparent: true, side: DoubleSide });
  sp.settle(mesh('', geo('TubeGeometry'), curved), curved);
  sp.settle(mesh('', geo(), curved), curved);
  assert.equal(curved.forceSinglePass, false);
  // opaque or front-side materials are left alone
  const opaque = mat({ side: DoubleSide });
  sp.settle(mesh('', geo(), opaque), opaque);
  assert.equal(opaque.forceSinglePass, false);
});

// Wave 9 integration: slab cards (engine/xr/cards/slab.js, lane O) showed black picture faces with the governor
// on. Whatever the cause, no part of a slab card is switched, and a card that becomes a slab card after its
// picture was switched gets its two passes back with a program rebuild. Real three.js objects, the spawner's own
// picture material (map, rounded alphaMap, transparent, alphaTest 0.5, double sided) and slab.js's own names.
test('the governor leaves every part of a slab card on two passes, and puts back a card that becomes one', async () => {
  const T = await import(new URL('../../vendor/three/three.module.min.js', import.meta.url).href);
  const slabSrc = read('engine/xr/cards/slab.js');
  assert.match(slabSrc, /body\.name = 'xr-slab';/, 'slab.js still names its body xr-slab');
  assert.match(slabSrc, /gloss\.name = 'xr-slab-gloss';/, 'and its glass band xr-slab-gloss');
  assert.deepEqual([...census.SLAB_PARTS], ['xr-slab', 'xr-slab-gloss']);
  const tex = new T.Texture(), mask = new T.Texture();
  const picture = () => new T.MeshBasicMaterial({ map: tex, alphaMap: mask, transparent: true, alphaTest: 0.5, side: T.DoubleSide });
  const quad = (m) => new T.Mesh(new T.PlaneGeometry(1, 1), m);
  const card = () => {
    const g = new T.Group();
    const glow = quad(new T.MeshBasicMaterial({ map: tex, transparent: true, depthWrite: false, side: T.DoubleSide }));
    const frame = quad(new T.MeshBasicMaterial({ transparent: true, side: T.DoubleSide })); frame.visible = false;
    g.add(glow, frame, quad(picture()));
    return g;
  };
  const dress = (g) => {   // what slab.js makeSlab adds to the card's group
    const bm = new T.MeshBasicMaterial({ vertexColors: true }); bm.onBeforeCompile = () => {};
    const body = new T.Mesh(new T.BufferGeometry(), bm); body.name = 'xr-slab';
    const gm = new T.MeshBasicMaterial({ map: tex, transparent: true, depthWrite: false, blending: T.AdditiveBlending }); gm.onBeforeCompile = () => {};
    const gloss = new T.Mesh(new T.BufferGeometry(), gm); gloss.name = 'xr-slab-gloss';
    g.add(body, gloss);
  };
  const sc = new T.Scene();
  const slabCard = card(); dress(slabCard);
  const later = card();                       // a card the walk meets before its slab lands
  const plain = quad(picture());              // a flat quad on no card: still switched
  sc.add(slabCard, later, plain);
  const sp = createSinglePass();
  const c = createCensus({ THREE: T, renderer: makeRenderer(), scene: sc, now: clock(), singlePass: sp });
  c.refresh();
  for (const o of slabCard.children) assert.equal(o.material.forceSinglePass, false, `slab card part ${o.name || 'quad'} keeps two passes`);
  assert.equal(census.onSlabCard(slabCard.children[2]), true);
  assert.equal(census.onSlabCard(plain), false);
  assert.equal(plain.material.forceSinglePass, true);
  assert.equal(later.children[2].material.forceSinglePass, true, 'not a slab card yet');
  const pic = later.children[2].material, v0 = pic.version;
  dress(later);
  c.refresh();
  assert.equal(pic.forceSinglePass, false, 'its slab landed: two passes again');
  assert.ok(pic.version > v0, 'needsUpdate on the way back, so three rebuilds its program state at once');
  c.refresh();
  assert.equal(pic.forceSinglePass, false, 'never switched again');
  assert.equal(later.children[0].material.forceSinglePass, false, 'the later card\'s glow went back with it');
  assert.equal(sp.switched, 1, 'only the quad on no card stays switched');
});

test('the census walk runs the governor and books a switched quad as one call', () => {
  const sc = makeScene();
  const a = mat({ transparent: true, side: DoubleSide }), b = mat({ transparent: true, side: DoubleSide });
  sc.add(mesh('xr-card', geo(), a), mesh('xr-card', geo('CircleGeometry'), b), mesh('xr-veil', geo('SphereGeometry'), mat({ transparent: true, side: DoubleSide })));
  const sp = createSinglePass();
  const c = createCensus({ renderer: makeRenderer(), scene: sc, now: clock(), singlePass: sp });
  const g = c.refresh();
  assert.equal(a.forceSinglePass, true);
  assert.equal(b.forceSinglePass, true);
  assert.deepEqual(g.families, { 'xr-card': 2, 'xr-veil': 2 });
  assert.equal(g.twoPass, 1);
  assert.equal(g.singlePassed, 2);
});

test('mountCensus chains onAfterRender, publishes once a second and leaves no trace on dispose', () => {
  const sc = makeScene();
  let prevCalls = 0;
  const prev = function () { prevCalls++; };
  sc.onAfterRender = prev;
  const flat = mat({ transparent: true, side: DoubleSide });
  sc.add(mesh('xr-card', geo(), flat));
  const r = makeRenderer();
  const timers = [];
  const win = { __dtrhVR: { fps: 90 }, setInterval: (fn, ms) => { timers.push({ fn, ms }); return timers.length; }, clearInterval: (id) => { timers[id - 1].cleared = true; } };
  const m = mountCensus({ renderer: r, scene: sc, win, familyOff: () => false });
  assert.ok(m);
  assert.equal(timers.length, 1);
  assert.equal(timers[0].ms, 1000);
  r.info.render.calls = 8;
  sc.onAfterRender(r, sc, arrayCam());
  sc.onAfterRender(r, sc, arrayCam());
  assert.equal(prevCalls, 2, 'whatever hooked the scene before still runs');
  timers[0].fn();
  assert.equal(win.__dtrhVR.gpu.calls, 4);
  assert.equal(win.__dtrhVR.fps, 90, 'the rest of the debug object is untouched');
  assert.equal(flat.forceSinglePass, true);
  m.dispose();
  assert.equal(sc.onAfterRender, prev);
  assert.equal(timers[0].cleared, true);
  assert.equal('gpu' in win.__dtrhVR, false);
});

test('?off=census keeps the census out; ?off=singlepass keeps the census and today\'s two passes', () => {
  const sc = makeScene();
  const win = { __dtrhVR: {}, setInterval: () => 1, clearInterval() {} };
  assert.equal(mountCensus({ renderer: makeRenderer(), scene: sc, win, familyOff: (n) => n === 'census' }), null);
  const flat = mat({ transparent: true, side: DoubleSide });
  sc.add(mesh('', geo(), flat));
  let tick = null;
  const win2 = { __dtrhVR: {}, setInterval: (fn) => { tick = fn; return 1; }, clearInterval() {} };
  const m = mountCensus({ renderer: makeRenderer(), scene: sc, win: win2, familyOff: (n) => n === 'singlepass' });
  tick();
  assert.equal(flat.forceSinglePass, false);
  assert.equal(win2.__dtrhVR.gpu.twoPass, 1);
  assert.equal(win2.__dtrhVR.gpu.singlePassed, 0);
  m.dispose();
});

// ---- the comfort guard ---------------------------------------------------------------------------------------
test('allowFlash refuses a fourth large-area change inside any one second', () => {
  const c = createComfort();
  assert.equal(c.allowFlash(0.1, 0), true, 'small changes are always allowed');
  assert.equal(c.allowFlash(COMFORT.largeArea, 1), true, 'exactly the threshold is not large');
  assert.equal(c.allowFlash(0.5, 100), true);
  assert.equal(c.allowFlash(0.5, 200), true);
  assert.equal(c.allowFlash(0.9, 300), true);
  assert.equal(c.allowFlash(0.9, 400), false, 'the fourth inside a second');
  assert.equal(c.allowFlash(0.05, 450), true, 'small ones still pass');
  assert.equal(c.allowFlash(0.9, 1099), false, 'a sliding window: 200 and 300 are still inside');
  assert.equal(c.allowFlash(0.9, 1100), true, 'the change at 100 has left the window');
  assert.equal(c.allowFlash(0.9, 1150), false, 'a refused change was never counted, but 200, 300 and 1100 are');
  assert.equal(c.allowFlash(0.9, 1200), true);
});

test('easeMs floors every in and out at 300 ms', () => {
  const c = createComfort();
  assert.equal(c.easeMs(120), COMFORT.minEaseMs);
  assert.equal(c.easeMs(300), 300);
  assert.equal(c.easeMs(900), 900);
  assert.equal(c.easeMs(NaN), COMFORT.minEaseMs);
  assert.equal(c.easeMs(undefined), COMFORT.minEaseMs);
  assert.equal(c.easeMs(-5), COMFORT.minEaseMs);
  assert.equal(COMFORT.minEaseMs, 300);
});

test('spectacle rests at 1, dips to 0.4 for eight seconds after a detonation, and never jumps', () => {
  const c = createComfort();
  assert.equal(c.spectacle(0), 1);
  assert.equal(c.spectacle(5000), 1);
  c.noteDetonation(10000);
  let prev = c.spectacle(10000), maxStep = 0;
  assert.equal(prev, 1, 'the detonation itself moves nothing yet');
  const at = {};
  for (let t = 10010; t <= 30000; t += 10) {
    const v = c.spectacle(t);
    maxStep = Math.max(maxStep, Math.abs(v - prev));
    assert.ok(v >= COMFORT.dipLevel - 1e-9 && v <= 1 + 1e-9);
    prev = v;
    if (t % 1000 === 0) at[t] = v;
  }
  assert.ok(maxStep < 0.012, `largest step in 10 ms ${maxStep}`);
  assert.ok(at[13000] < 0.45, 'down near 0.4 within three seconds');
  assert.ok(at[17000] < 0.41, 'held through the dip');
  assert.ok(at[18000] < 0.41, 'until eight seconds after it');
  assert.ok(at[20000] > 0.6 && at[20000] < 0.95, 'easing back up');
  assert.ok(at[30000] > 0.99, 'home');
  assert.equal(COMFORT.dipLevel, 0.4);
});

test('spectacle is the same whenever it is asked: a closed form, not a per-call step', () => {
  const fine = createComfort(), coarse = createComfort();
  for (const k of [fine, coarse]) { k.spectacle(0); k.noteDetonation(1000); k.noteDetonation(6000); }
  for (let t = 1000; t <= 20000; t += 5) fine.spectacle(t);
  const probe = [9000, 14500, 20000];
  const f2 = createComfort(); f2.spectacle(0); f2.noteDetonation(1000); f2.noteDetonation(6000);
  for (let t = 1000; t <= 20000; t += 5) { const v = f2.spectacle(t); if (probe.includes(t)) assert.ok(Math.abs(v - coarse.spectacle(t)) < 2e-4, `t=${t}`); }
  // a second detonation extends the dip to eight seconds after IT
  const k = createComfort(); k.spectacle(0); k.noteDetonation(1000); k.noteDetonation(6000);
  for (let t = 1000; t < 13900; t += 50) k.spectacle(t);
  assert.ok(k.spectacle(13900) < 0.41);
  assert.equal(fine.spectacle(1e7), 1);
});

test('attachFeel hears the game\'s detonations once and detaches cleanly', () => {
  const c = createComfort();
  const target = new EventTarget();
  const off = c.attachFeel(target);
  assert.equal(c.attachFeel(target), off, 'idempotent');
  const ev = (detail) => { const e = new Event('dtrh:feel'); e.detail = detail; return e; };
  target.dispatchEvent(ev({ kind: 'pop' }));
  assert.equal(c.spectacle(performance.now()), 1, 'a pop is not a detonation');
  target.dispatchEvent(ev({ kind: 'detonate', x: 1, y: 2 }));
  assert.ok(c.spectacle(performance.now() + 3000) < 0.5);
  off();
  assert.equal(c.attachFeel(null)(), undefined, 'no target: a harmless detach');
  // the page-wide instance exposes the same contract
  for (const k of ['allowFlash', 'easeMs', 'spectacle', 'noteDetonation', 'attachFeel']) assert.equal(typeof comfort[k], 'function');
});

// ---- the spectacle caps ----------------------------------------------------------------------------------------
test('XR_BUDGET.spectacle carries the named caps, numbers only and frozen', () => {
  const s = XR_BUDGET.spectacle;
  assert.deepEqual({ ...s }, { dustMotes: 1500, ribsInSight: 14, liveSlabs: 8, fxPool: 384, panners: 8 });
  assert.ok(Object.isFrozen(s));
  for (const v of Object.values(s)) assert.equal(typeof v, 'number');
});

// ---- rule zero ---------------------------------------------------------------------------------------------------
test('nothing of the census or the comfort guard is imported when the page is hosted', () => {
  const posters = read('engine/wallPosters.js');
  // the only door: dynamic imports behind the headset tier, not hosted, web mode
  assert.match(posters, /import \{ isHosted, hostMode \} from '\.\.\/bridge\.js';/);
  assert.match(posters, /if \(XP && !isHosted && hostMode === 'web' && renderer\) \{\n\s+Promise\.all\(\[import\('\.\/xr\/census\.js'\), import\('\.\/xr\/switches\.js'\)\]\)/);
  assert.match(posters, /import\('\.\/xr\/comfort\.js'\)/);
  const gateIdx = posters.indexOf("if (XP && !isHosted && hostMode === 'web' && renderer) {");
  const close = posters.indexOf('\n  }\n', gateIdx);
  for (const spec of ["import('./xr/census.js')", "import('./xr/comfort.js')"]) {
    const i = posters.indexOf(spec);
    assert.ok(i > gateIdx && i < close, `${spec} sits inside the headset gate`);
  }
  // the headset-only touches on the posters themselves wait for the same tier (XP is null off the headset)
  assert.match(posters, /const XP = Q\.xr \? XR_BUDGET\.posters : null;/);
  assert.match(posters, /if \(XP\) mat\.forceSinglePass = true;/);
  assert.match(posters, /if \(XP\) group\.name = 'wall-posters';/);
  // no file imports either module statically
  const walk = (dir) => fs.readdirSync(dir, { withFileTypes: true }).flatMap((d) => {
    const p = path.join(dir, d.name);
    if (d.isDirectory()) return ['vendor', 'tests', 'node_modules'].includes(d.name) ? [] : walk(p);
    return p.endsWith('.js') || p.endsWith('.html') ? [p] : [];
  });
  for (const f of walk(path.join(here, '..'))) {
    const src = fs.readFileSync(f, 'utf8');
    assert.doesNotMatch(src, /^\s*import\s[^;]*['"][^'"]*xr\/(census|comfort)\.js['"]/m, f);
  }
  // both modules are pure: no static import of their own
  assert.doesNotMatch(read('engine/xr/census.js'), /^\s*import\s/m);
  assert.doesNotMatch(read('engine/xr/comfort.js'), /^\s*import\s/m);
});

// ---- wave 9b: the game's own tags, the zero-alpha skip, the proof switches, the render() clock ---------------
const { zeroAlphaCandidate, createZeroAlpha } = census;
const T3 = await import(new URL('../../vendor/three/three.module.min.js', import.meta.url).href);

test('familyOf books an unnamed spawner card, pickup or tagged group under the game\'s own tag', () => {
  const sc = makeScene();
  const card = new Obj(''); card.userData = { rec: { kind: 'video' } };
  const cm = mesh('', geo(), mat()); card.add(cm);
  const pick = new Obj(''); pick.userData = { rec: { kind: 'pickup', pickup: true } };
  const pm = mesh('', geo(), mat()); pick.add(pm);
  const door = new Obj(''); door.userData = { type: 'booncard', index: 1 };
  const dm = mesh('', geo(), mat()); door.add(dm);
  const plain = mesh('', geo('CircleGeometry'), mat());
  sc.add(card, pick, door, plain);
  assert.equal(familyOf(cm, sc), 'card-video');
  assert.equal(familyOf(pm, sc), 'pickup');
  assert.equal(familyOf(dm, sc), 'booncard');
  assert.equal(familyOf(plain, sc), '~CircleGeometry/MeshBasicMaterial');
  const named = new Obj('junction-door'); named.userData = { type: 'veinmouth' };
  const nm = mesh('', geo(), mat()); named.add(nm); sc.add(named);
  assert.equal(familyOf(nm, sc), 'junction-door', 'a name still wins over a tag');
});

test('the burst families carry their names in the game files', () => {
  const j = read('engine/junctions.js');
  for (const n of ['junction-door', 'junction-vein', 'junction-seal', 'junction-end', 'junction-room', 'junction-title', 'junction-biomes', 'junction-shatter']) {
    assert.ok(j.includes(`.name = '${n}'`), `${n} is named in junctions.js`);
  }
  const s = read('engine/scene.js');
  assert.match(s, /tunnel\.mesh\.name = 'tunnel';/);
  assert.match(s, /fog\.mesh\.name = 'fog';/);
  const fx = read('engine/fx.js');
  for (const n of ['ribbons', 'sparkles', 'lightning']) assert.ok(fx.includes(`.name = '${n}'`), `${n} is named in fx.js`);
});

test('zeroAlphaCandidate takes only plain blended materials that write no depth and run no hook', () => {
  const o = new T3.Mesh(new T3.PlaneGeometry(1, 1));
  const ok = new T3.MeshBasicMaterial({ transparent: true, depthWrite: false });
  assert.equal(zeroAlphaCandidate(o, ok), true);
  assert.equal(zeroAlphaCandidate(o, new T3.MeshBasicMaterial({ transparent: true, depthWrite: false, blending: T3.AdditiveBlending })), true);
  assert.equal(zeroAlphaCandidate(o, new T3.PointsMaterial({ transparent: true, depthWrite: false })), true);
  assert.equal(zeroAlphaCandidate(o, new T3.MeshBasicMaterial({ transparent: true })), false, 'writes depth');
  assert.equal(zeroAlphaCandidate(o, new T3.MeshBasicMaterial({ depthWrite: false })), false, 'not blended');
  assert.equal(zeroAlphaCandidate(o, new T3.MeshBasicMaterial({ transparent: true, depthWrite: false, blending: T3.MultiplyBlending, premultipliedAlpha: true })), false);
  assert.equal(zeroAlphaCandidate(o, new T3.MeshBasicMaterial({ transparent: true, depthWrite: false, premultipliedAlpha: true })), false);
  assert.equal(zeroAlphaCandidate(o, new T3.ShaderMaterial({ transparent: true, depthWrite: false })), false, 'its own shader');
  const hooked = new T3.MeshBasicMaterial({ transparent: true, depthWrite: false });
  hooked.onBeforeCompile = () => {};
  assert.equal(zeroAlphaCandidate(o, hooked), false);
  const slabBody = new T3.Mesh(new T3.PlaneGeometry(1, 1));
  slabBody.onBeforeRender = () => {};
  assert.equal(zeroAlphaCandidate(slabBody, ok), false, 'an object hook may be what raises the opacity');
});

test('the zero-alpha skip hides a material only while its opacity is 0 and lets go of what it stops seeing', () => {
  const za = createZeroAlpha();
  const o = new T3.Mesh(new T3.PlaneGeometry(1, 1));
  const m = new T3.MeshBasicMaterial({ transparent: true, depthWrite: false, opacity: 0 });
  za.consider(o, m); za.settle(); za.apply();
  assert.equal(m.visible, false);
  assert.equal(za.hidden, 1);
  m.opacity = 0.01; za.apply();
  assert.equal(m.visible, true, 'shown the frame its opacity rises');
  m.opacity = 0; za.apply();
  assert.equal(m.visible, false);
  za.settle();   // a walk that no longer saw it
  assert.equal(m.visible, true);
  assert.equal(za.held, 0);
  // a material shared with an object that does not qualify is never taken
  const shared = new T3.MeshBasicMaterial({ transparent: true, depthWrite: false, opacity: 0 });
  const hooked = new T3.Mesh(new T3.PlaneGeometry(1, 1)); hooked.onBeforeRender = () => {};
  za.consider(o, shared); za.consider(hooked, shared); za.settle(); za.apply();
  assert.equal(shared.visible, true);
  assert.equal(za.held, 0);
  za.consider(o, m); za.settle(); za.apply();
  za.release();
  assert.equal(m.visible, true);
});

test('the census runs the skip before each render, books what is hidden, and times render()', () => {
  const sc = new T3.Scene();
  const faded = new T3.Mesh(new T3.PlaneGeometry(1, 1), new T3.MeshBasicMaterial({ transparent: true, depthWrite: false, opacity: 0 }));
  const shown = new T3.Mesh(new T3.PlaneGeometry(1, 1), new T3.MeshBasicMaterial({ transparent: true, depthWrite: false, opacity: 0.5 }));
  faded.name = 'a'; shown.name = 'b';
  sc.add(faded, shown);
  const now = clock();
  const c = createCensus({ renderer: makeRenderer(), scene: sc, now, zeroAlpha: createZeroAlpha() });
  c.refresh();                      // first walk: both offered
  now.set(10); c.before();
  assert.equal(faded.material.visible, false);
  assert.equal(shown.material.visible, true);
  now.set(13); c.frame(null);
  const g = c.refresh();
  assert.equal(g.zeroAlpha, 1);
  assert.equal(g.families.a, undefined, 'a hidden material is not booked as a draw');
  assert.equal(g.families.b, 1);
  assert.equal(g.renderMs.p50, 3);
  c.dispose();
  assert.equal(faded.material.visible, true, 'dispose gives every material back');
});

test('?off=<family> moves that family to a layer no camera draws, and only that family', () => {
  const sc = new T3.Scene();
  const tun = new T3.Mesh(new T3.PlaneGeometry(1, 1), new T3.MeshBasicMaterial()); tun.name = 'tunnel';
  const rib = new T3.Mesh(new T3.PlaneGeometry(1, 1), new T3.MeshBasicMaterial()); rib.name = 'ribbons';
  sc.add(tun, rib);
  const c = createCensus({ renderer: makeRenderer(), scene: sc, now: clock(), hideFamily: (n) => n === 'tunnel' });
  const g = c.refresh();
  const cam = new T3.PerspectiveCamera();
  assert.equal(tun.layers.test(cam.layers), false);
  assert.equal(rib.layers.test(cam.layers), true);
  assert.deepEqual(g.hiddenFamilies, ['tunnel']);
  assert.equal(g.families.tunnel, undefined);
});

test('mountCensus chains scene.onBeforeRender and puts it back; ?off=zeroalpha keeps every material drawn', () => {
  const sc = makeScene();
  let before = 0;
  const prev = function () { before++; };
  sc.onBeforeRender = prev;
  const m0 = new T3.MeshBasicMaterial({ transparent: true, depthWrite: false, opacity: 0 });
  sc.add(mesh('x', geo(), m0));
  let tick = null;
  const win = { __dtrhVR: {}, setInterval: (fn) => { tick = fn; return 1; }, clearInterval() {} };
  const m = mountCensus({ renderer: makeRenderer(), scene: sc, win, familyOff: () => false });
  tick();
  sc.onBeforeRender();
  assert.equal(before, 1);
  assert.equal(m0.visible, false);
  m.dispose();
  assert.equal(sc.onBeforeRender, prev);
  assert.equal(m0.visible, true);
  const m2 = mountCensus({ renderer: makeRenderer(), scene: sc, win, familyOff: (n) => n === 'zeroalpha' });
  tick(); sc.onBeforeRender();
  assert.equal(m0.visible, true);
  m2.dispose();
});
