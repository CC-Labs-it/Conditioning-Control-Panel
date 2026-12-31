import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* Steady frames in the headset (VR wave 10, lane F): the frame rate the session is asked for and the framebuffer
 * scale, the simulation stepped on the XR frame's own clock, cards that stand in the world instead of copying the
 * head's rotation, flash tiles in a fixed draw order, the veil plane's near fade, the slab's fixed materials and
 * depth gap, and the calmer default fall speed with the rule for a saved value. Proven with the vendored three.js
 * (maths and scene graph only), a fake renderer and a fake XR session; nothing here can say how any of it looks,
 * how steady it runs or how it feels inside a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');
const webRoot = path.join(here, '..', '..');
const threeUrl = pathToFileURL(path.join(here, '..', '..', 'vendor', 'three', 'three.module.min.js')).href;
registerHooks({
  resolve(spec, ctx, next) {
    if (spec === 'three') return next(threeUrl, ctx);
    if (spec.startsWith('/dtrh/')) return next(pathToFileURL(path.join(webRoot, spec)).href, ctx);
    return next(spec, ctx);
  },
});

class FakeEl {
  constructor(tag) {
    this.tagName = String(tag).toUpperCase(); this.children = []; this.parentNode = null; this.className = ''; this.textContent = '';
    this.dataset = {}; this.listeners = {};
    const style = { setProperty(k, v) { style[k] = String(v); }, getPropertyValue(k) { return style[k] || ''; }, removeProperty(k) { delete style[k]; } };
    this.style = style;
    this.classList = { add() {}, remove() {}, contains: () => false, toggle: () => false };
  }
  appendChild(c) { c.parentNode = this; this.children.push(c); return c; }
  remove() { if (this.parentNode) this.parentNode.children = this.parentNode.children.filter((x) => x !== this); this.parentNode = null; }
  addEventListener(t, f) { (this.listeners[t] ||= []).push(f); }
  removeEventListener(t, f) { this.listeners[t] = (this.listeners[t] || []).filter((x) => x !== f); }
  blur() {}
  getContext() { return { clearRect() {}, drawImage() {}, fillRect() {}, fillText() {}, strokeRect() {} }; }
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

const THREE = await import('three');
const switches = await import('../engine/xr/switches.js');
const S = await import('../engine/xr/session.js');
const stand = await import('../engine/xr/cards/stand.js');
const tiles = await import('../engine/xr/fx/tiles.js');
const { veilNearFade, VEIL_NEAR } = await import('../engine/xr/cards/wallCards.js');
const slabM = await import('../engine/xr/cards/slab.js');
const { ORDER } = await import('../game/xrPayload.js');

const near = (a, b, eps = 1e-6) => Math.abs(a - b) < eps;

// ---- 1. the frame rate and the framebuffer scale ----------------------------------------------------

test('the rate asked for: the wanted one when offered, else the highest under it, else the lowest; nothing when none is listed', () => {
  assert.equal(S.chooseFrameRate([72, 80, 90, 120], 72), 72);
  assert.equal(S.chooseFrameRate(new Float32Array([72, 80, 90, 120]), 90), 90);
  assert.equal(S.chooseFrameRate([60, 80, 90], 72), 60, 'steady beats fast: under the wish, never over it');
  assert.equal(S.chooseFrameRate([80, 90], 72), 80, 'nothing under it: the lowest the device has');
  assert.equal(S.chooseFrameRate([71.99, 90], 72), 71.99, 'a float rate is the same rate');
  assert.equal(S.chooseFrameRate(null, 72), null);
  assert.equal(S.chooseFrameRate([], 72), null);
  assert.equal(S.chooseFrameRate([72, 90], 'x'), null);
  assert.deepEqual([...S.RATE_CHOICES], ['72', '90']);
  assert.equal(S.RATE_FALLBACK, '72');
});

test('applyFrameRate asks a fake session for the chosen rate and reports { supported, asked, got }; off asks nothing', async () => {
  const asked = [];
  const session = { supportedFrameRates: new Float32Array([72, 80, 90, 120]), frameRate: 90,
    updateTargetFrameRate(r) { asked.push(r); this.frameRate = r; return Promise.resolve(); } };
  assert.deepEqual(await S.applyFrameRate(session, { want: 72 }), { supported: [72, 80, 90, 120], asked: 72, got: 72 });
  assert.deepEqual(asked, [72]);
  const off = { supportedFrameRates: [72, 90], frameRate: 90, updateTargetFrameRate() { throw new Error('must not be called'); } };
  assert.deepEqual(await S.applyFrameRate(off, { want: 72, off: true }), { supported: [72, 90], asked: null, got: 90 }, '?off=rate: the device default');
  const bare = { };   // no supportedFrameRates (an older runtime, the emulator)
  assert.deepEqual(await S.applyFrameRate(bare, { want: 72 }), { supported: null, asked: null, got: null });
  const refuses = { supportedFrameRates: [72, 90], frameRate: 90, updateTargetFrameRate: () => Promise.reject(new Error('no')) };
  const r = await S.applyFrameRate(refuses, { want: 72 });
  assert.equal(r.asked, 72); assert.equal(r.got, 90); assert.match(r.error, /no/);
  assert.deepEqual(await S.applyFrameRate(null), { supported: null, asked: null, got: null });
});

test('the framebuffer scale per choice: full 1, soft 0.85, softer 0.72; the fallback soft', () => {
  assert.equal(S.sharpScale('full'), 1);
  assert.equal(S.sharpScale('soft'), 0.85);
  assert.equal(S.sharpScale('softer'), 0.72);
  assert.equal(S.sharpScale('nonsense'), 0.85);
  assert.equal(S.SHARP_FALLBACK, 'soft');
});

// ---- 2. the frame clock ---------------------------------------------------------------------------

test('the simulation steps by the XR frame times while presenting, by the wall clock otherwise or with off', () => {
  let wall = 5000;
  const c = S.createFrameClock({ wall: () => wall });
  assert.equal(c.tick(123, 0.02, false), 0.02, 'flat page: the wall clock');
  assert.equal(c.tick(1000, 0.03, true), 0.03, 'the first session frame has no XR delta yet');
  assert.ok(near(c.tick(1011.1, 0.025, true), 0.0111), 'a late callback (25 ms of wall time) still steps one 11.1 ms frame');
  assert.ok(near(c.tick(1022.2, 0.004, true), 0.0111), 'an early one too');
  assert.ok(near(c.tick(1044.4, 0.0111, true), 0.0222), 'a dropped frame steps two');
  assert.equal(c.tick(1040, 0.01, true), 0.01, 'time going backwards falls back to the wall clock');
  const off = S.createFrameClock({ off: true, wall: () => wall });
  off.tick(1000, 0.01, true);
  assert.equal(off.tick(1011.1, 0.025, true), 0.025, '?off=xrclock: the wall clock as before');
});

test('xr.now follows the frame times while presenting, anchored to the wall clock, and never runs backwards', () => {
  let wall = 5000;
  const c = S.createFrameClock({ wall: () => wall });
  assert.equal(c.now(), 5000, 'off a session: the wall clock');
  wall = 5003;
  c.tick(900000, 0.011, true);                  // a runtime whose times are on another epoch
  wall = 5009;
  assert.equal(c.now(), 5003, 'anchored to the wall clock at the first frame, and still there between frames');
  wall = 5030;                                 // the callback runs late: the frame clock does not jump with it
  c.tick(900011.1, 0.011, true);
  assert.ok(near(c.now(), 5003 + 11.1));
  c.reset();
  wall = 5010;
  assert.ok(c.now() >= 5014.1 - 1e-9, 'after the session it never steps back');
  wall = 5100;
  assert.equal(c.now(), 5100);
});

// ---- 3. cards that stand in the world --------------------------------------------------------------

test('a standing card faces the head position with the player\'s up kept: no roll, no copy of the head\'s turn', () => {
  const q = new THREE.Quaternion(), m4 = new THREE.Matrix4();
  const up = new THREE.Vector3(0, 1, 0);
  const card = new THREE.Vector3(1, 0.5, -6), head = new THREE.Vector3(0, 0, 0);
  stand.standQuat(THREE, q, card, head, up, m4);
  const front = new THREE.Vector3(0, 0, 1).applyQuaternion(q);
  const toHead = head.clone().sub(card).normalize();
  assert.ok(front.distanceTo(toHead) < 1e-6, 'the face points at the head');
  const side = new THREE.Vector3(1, 0, 0).applyQuaternion(q);
  assert.ok(Math.abs(side.dot(up)) < 1e-6, 'its side stays level with the player\'s floor: no roll');
  assert.ok(new THREE.Vector3(0, 1, 0).applyQuaternion(q).dot(up) > 0.9, 'and its top up');
  // a tilted rig (the fall turns the rig): the card keeps the RIG's up
  const tilted = new THREE.Vector3(0.3, 1, 0.1).normalize();
  stand.standQuat(THREE, q, card, head, tilted, m4);
  assert.ok(Math.abs(new THREE.Vector3(1, 0, 0).applyQuaternion(q).dot(tilted)) < 1e-6);
  // the head's rotation is not an input at all: only its position moves the card
  const st = stand.createStand(THREE);
  const g = new THREE.Group(); g.position.copy(card);
  const a = st.face(g, head, up, 0.011).clone();
  const b = st.face(g, head, up, 0.011).clone();
  assert.ok(Math.abs(a.dot(b)) > 1 - 1e-9, 'the same head position, the same facing, whatever the head looks at');
});

test('the facing eases: a fresh card starts facing the head, a move of the head turns it over a few tenths of a second', () => {
  const st = stand.createStand(THREE);
  const up = new THREE.Vector3(0, 1, 0);
  const g = new THREE.Group(); g.position.set(0, 0, -5);
  const q0 = st.face(g, new THREE.Vector3(0, 0, 0), up, 0.011).clone();
  assert.ok(new THREE.Vector3(0, 0, 1).applyQuaternion(q0).distanceTo(new THREE.Vector3(0, 0, 1)) < 1e-6, 'fresh: faces the head at once');
  const target = new THREE.Quaternion();
  const head2 = new THREE.Vector3(1.2, 0, 0);
  stand.standQuat(THREE, target, g.position, head2, up, new THREE.Matrix4());
  const full = q0.angleTo(target);
  const q1 = st.face(g, head2, up, 0.011).clone();
  assert.ok(q1.angleTo(target) > full * 0.9, 'one frame later it has barely begun: no snap');
  let q = q1;
  for (let i = 0; i < 90; i++) q = st.face(g, head2, up, 0.011);
  assert.ok(q.angleTo(target) < full * 0.01, 'a second later it has arrived');
  // a card that already wears a turn (a seated card promoted to the stage) eases on from it
  const g2 = new THREE.Group(); g2.position.set(0, 0, -5); g2.quaternion.setFromAxisAngle(up, 0.6);
  const first = st.face(g2, new THREE.Vector3(0, 0, 0), up, 0.011);
  assert.ok(first.angleTo(g2.quaternion) < 0.1, 'eases from where it was');
});

test('rigUp reads the rig\'s +Y, and the standing cards obey ?off=billboard', () => {
  const rig = new THREE.Group();
  rig.quaternion.setFromAxisAngle(new THREE.Vector3(1, 0, 0), 0.4);
  rig.updateMatrixWorld(true);
  const up = stand.rigUp(rig, new THREE.Vector3());
  assert.ok(up.distanceTo(new THREE.Vector3(0, 1, 0).applyQuaternion(rig.quaternion)) < 1e-6);
  assert.deepEqual(stand.rigUp(null, new THREE.Vector3()).toArray(), [0, 1, 0]);
  switches._reset('');
  assert.equal(stand.standOn(), true);
  switches._reset('?off=billboard');
  assert.equal(stand.standOn(), false);
  switches._reset('');
});

test('the seams: power-up cards, pickups and the spotlight stand only in a headset, the held and seated cards keep their own pose', () => {
  const pd = read('engine/powerupDrops.js');
  assert.match(pd, /const stood = vr \? standFacing\(group, dt\) : null;\s*\/\/[^\n]*\n\s*group\.quaternion\.copy\(stood \|\| camQuat\)\.multiply\(_q\);/);
  assert.match(pd, /if \(xrLink == null && !isHosted\) \{\s*Promise\.all\(\[import\('\.\/xr\/session\.js'\), import\('\.\/xr\/depth\/cardDepth\.js'\), import\('\.\/xr\/cards\/stand\.js'\)\]\)/);
  const sp = read('engine/spawner.js');
  const standing = sp.match(/xon && typeof xc\.stand === 'function' && xc\.stand\(rec\.group, camera, dt\)/g) || [];
  assert.equal(standing.length, 2, 'the spotlight and the unseated billboard');
  assert.match(sp, /if \(rec\.xrSeat && xon && !rec\.isGrabbed\) \{ xc\.turn\(rec, camera\); xc\.tick\(rec, dt\); \}\s*else if \(!\(xon && xc\.isHeld\(rec\)\)\) \{/, 'seated and held cards untouched');
  // the desktop app: stand.js is only reached through headset-only modules
  const files = [];
  const walk = (dir) => { for (const e of fs.readdirSync(path.join(here, '..', dir), { withFileTypes: true })) {
    const rel = `${dir}/${e.name}`;
    if (e.isDirectory()) walk(rel); else if (e.name.endsWith('.js')) files.push(rel);
  } };
  for (const r of ['engine', 'game', 'shared', 'webhost']) walk(r);
  const importers = files.filter((f) => /cards\/stand\.js'|'\.\/stand\.js'/.test(read(f)));
  assert.deepEqual(importers.sort(), ['engine/powerupDrops.js', 'engine/xr/cards/wallCards.js']);
});

// ---- 4. flashes that do not fight ---------------------------------------------------------------------

test('stepped tiles: every slot a later draw and a nearer step, the veil above every payload slot, all under the blackout', () => {
  let prev = null;
  for (let s = 0; s < 16; s++) {
    const l = tiles.tileLayer(s, 0, ORDER.tile, true);
    if (prev) { assert.ok(l.order > prev.order, 'drawn after the slot before'); assert.ok(l.near > prev.near, 'and nearer'); }
    assert.ok(l.order < ORDER.blackout && l.order >= ORDER.tile);
    prev = l;
  }
  const v0 = tiles.tileLayer(0, 1, ORDER.tile, true), v3 = tiles.tileLayer(3, 1, ORDER.tile, true);
  assert.ok(v0.order > prev.order && v0.near > prev.near, 'the veil\'s first clip sits above the payload\'s last tile');
  assert.ok(v3.order < ORDER.blackout && v3.near < 0.12, 'and the whole stack is a few centimetres');
  assert.deepEqual(tiles.tileLayer(5, 1, ORDER.tile, false), { order: ORDER.tile, near: 0 }, '?off=flashfix: the old single layer');
});

test('a stepped pool gives its tiles their layer, and keep() holds their size in view', () => {
  const canvas = () => ({ width: 512, height: 512, getContext: () => ({ clearRect() {}, drawImage() {} }) });
  const pool = tiles.createTilePool({ THREE, max: 4, createCanvas: canvas, renderOrder: 12, layer: 0, stepped: true });
  const a = pool.acquire(), b = pool.acquire(), c = pool.acquire();
  assert.deepEqual([a.slot, b.slot, c.slot], [0, 1, 2]);
  assert.ok(a.mesh.renderOrder < b.mesh.renderOrder && b.mesh.renderOrder < c.mesh.renderOrder);
  assert.ok(near(c.near, 2 * tiles.TILE_LAYER.distM));
  assert.ok(near((2 - c.near) / 2, c.keep(2)), 'nearer by near, smaller by the same ratio');
  pool.release(b);
  assert.equal(pool.acquire(), b, 'a reused slot keeps its layer');
  const flat = tiles.createTilePool({ THREE, max: 2, createCanvas: canvas, renderOrder: 12, stepped: false });
  const f1 = flat.acquire(), f2 = flat.acquire();
  assert.equal(f1.mesh.renderOrder, 12); assert.equal(f2.mesh.renderOrder, 12); assert.equal(f2.near, 0); assert.equal(f2.keep(2), 1);
  pool.dispose(); flat.dispose(); pool.disposeGeometry(); flat.disposeGeometry();
});

test('a veil plane fades out over its last metre and a half before the eye, gone before the near plane', () => {
  assert.equal(veilNearFade(3), 1);
  assert.equal(veilNearFade(VEIL_NEAR.startM), 1);
  assert.ok(veilNearFade(1) > 0.5 && veilNearFade(1) < 0.8, `1 m: ${veilNearFade(1)}`);
  assert.ok(veilNearFade(0.3) < 0.05, `0.3 m: ${veilNearFade(0.3)}`);
  assert.equal(veilNearFade(0.1), 0, 'at the near plane: nothing left to cut');
  assert.ok(VEIL_NEAR.endM > 0.1);
  let last = 0;
  for (let d = 0; d <= 2; d += 0.05) { const k = veilNearFade(d); assert.ok(k >= last - 1e-12); last = k; }
  assert.match(read('engine/spawner.js'), /rec\.veilMat\.opacity = veilOpacity\(rec\.veilKind\) \* \(xon && typeof xc\.veilFade === 'function' \? xc\.veilFade\(rec\.group, camera\) : 1\);/,
    'the spawner asks only in a headset');
});

test('the slab wears a fixed pair of materials (no mid-frame flip) and sits a few depth steps back; both have their switch', () => {
  const mk = (search) => {
    switches._reset(search);
    const group = new THREE.Group();
    const follow = new THREE.MeshBasicMaterial({ transparent: true });
    const s = slabM.makeSlab(THREE, { group, mode: 'window', w: 1, h: 1, follow });
    return { s, follow };
  };
  let { s, follow } = mk('');
  const solid = s.body.material;
  assert.equal(solid.transparent, false);
  assert.equal(solid.polygonOffset, true);
  assert.equal(solid.polygonOffsetUnits, slabM.SLAB_GAP.units);
  const v0 = solid.version;
  follow.opacity = 0.5; s.body.onBeforeRender();
  const blended = s.body.material;
  assert.notEqual(blended, solid, 'a fade wears the blended twin');
  assert.equal(blended.transparent, true); assert.equal(blended.depthWrite, false); assert.equal(blended.opacity, 0.5);
  assert.equal(blended.polygonOffset, true);
  assert.equal(solid.transparent, false, 'the opaque one is never flipped');
  assert.equal(solid.version, v0, 'and never marked for a new program');
  follow.opacity = 1; s.body.onBeforeRender();
  assert.equal(s.body.material, solid, 'whole again: back on the opaque one');
  s.dispose();
  ({ s, follow } = mk('?off=flashfix,slabgap'));
  const one = s.body.material;
  follow.opacity = 0.5; s.body.onBeforeRender();
  assert.equal(s.body.material, one, '?off=flashfix: the old flip on one material');
  assert.equal(one.transparent, true);
  assert.equal(one.polygonOffset, false, '?off=slabgap: the bare 4 mm');
  s.dispose();
  switches._reset('');
});

// ---- 5 and 6, the session wiring: speed, rate, sharpness, the clock --------------------------------------

function fakeRig(store) {
  const rl = {};
  let session = null;
  const scale = [];
  const renderer = { xr: {
    enabled: false, getController: () => new THREE.Group(), getControllerGrip: () => { const g = new THREE.Group(); g.visible = false; return g; },
    getSession: () => session, setReferenceSpaceType() {}, async setSession(s) { session = s; rl.sessionstart(); }, updateCamera() {},
    setFoveation() {}, setFramebufferScaleFactor(v) { scale.push(v); },
    addEventListener(t, f) { rl[t] = f; }, removeEventListener(t) { delete rl[t]; },
  } };
  return { rl, renderer, scale, setSession: (s) => { session = s; }, store };
}

test('a session asks for 72, publishes { supported, asked, got }, follows a live pick of 90, and sets the scale before it starts', async () => {
  const store = new Map();
  const hadLs = Object.getOwnPropertyDescriptor(globalThis, 'localStorage');
  const hadNav = Object.getOwnPropertyDescriptor(globalThis, 'navigator');
  Object.defineProperty(globalThis, 'localStorage', { configurable: true, writable: true, value: {
    getItem: (k) => (store.has(k) ? store.get(k) : null), setItem: (k, v) => { store.set(k, String(v)); }, removeItem: (k) => { store.delete(k); } } });
  switches._reset('', { reload: true });
  fakeWindow.requestAnimationFrame = () => 1;
  fakeWindow.cancelAnimationFrame = () => {};
  const asked = [];
  const session = { inputSources: [], supportedFrameRates: new Float32Array([72, 80, 90, 120]), frameRate: 90,
    updateTargetFrameRate(r) { asked.push(r); this.frameRate = r; return Promise.resolve(); },
    addEventListener() {}, end: async () => {} };
  Object.defineProperty(globalThis, 'navigator', { configurable: true, writable: true, value: { xr: { requestSession: async () => session } } });
  const knobs = S.readKnobs('');
  const dbg = S.installDebug(knobs);
  clearInterval(dbg._timer);
  const R = fakeRig(store);
  const nav = { mount() {} };
  const core = S.installXR({ renderer: R.renderer, scene: new THREE.Scene(), camera: new THREE.PerspectiveCamera(), nav,
    canvas: new FakeEl('canvas'), dbg, knobs });
  try {
    // the picker lists both with their labels; the sharpness label says when it takes effect
    const opts = switches.listOptions();
    const rate = opts.find((o) => o.name === 'rate'), sharp = opts.find((o) => o.name === 'sharp');
    assert.deepEqual(rate, { name: 'rate', choices: ['72', '90'], value: '72', label: 'frame rate' });
    assert.deepEqual(sharp, { name: 'sharp', choices: ['full', 'soft', 'softer'], value: 'soft', label: 'sharpness, next session' });
    // Enter VR: the scale is set before the session's layer exists, then the rate is asked
    const btn = document.body.children.find((c) => c.id === 'enter-vr');
    btn.listeners.click[0]({ stopPropagation() {} });
    for (let i = 0; i < 5; i++) await Promise.resolve();
    await new Promise((r) => setImmediate(r));
    assert.deepEqual(R.scale, [0.85], 'soft, before setSession');
    assert.deepEqual(dbg.sharp, { choice: 'soft', scale: 0.85 });
    assert.deepEqual(asked, [72]);
    assert.deepEqual({ ...dbg.rate }, { supported: [72, 80, 90, 120], asked: 72, got: 72 });
    // a live pick of 90: asked at once
    switches.setOption('rate', '90');
    await new Promise((r) => setImmediate(r));
    assert.deepEqual(asked, [72, 90]);
    assert.equal(dbg.rate.got, 90);
    // a sharpness pick during a session waits for the next one
    switches.setOption('sharp', 'full');
    assert.deepEqual(R.scale, [0.85]);
    // the clock: the session steps by its own frame times
    assert.ok(near(core.frameDelta(2000, 0.02), 0.02));
    assert.ok(near(core.frameDelta(2011.1, 0.03), 0.0111), 'a late callback steps one display frame');
    R.rl.sessionend();
    assert.equal(core.frameDelta(3000, 0.016), 0.016, 'off the session: the wall clock');
  } finally {
    core.dispose();
    delete fakeWindow.requestAnimationFrame; delete fakeWindow.cancelAnimationFrame;
    if (hadLs) Object.defineProperty(globalThis, 'localStorage', hadLs); else delete globalThis.localStorage;
    if (hadNav) Object.defineProperty(globalThis, 'navigator', hadNav); else delete globalThis.navigator;
    switches._reset('');
  }
});

test('?off=rate and ?off=sharp: the device\'s own rate and scale 1.0, and no picker row for either', async () => {
  const hadNav = Object.getOwnPropertyDescriptor(globalThis, 'navigator');
  switches._reset('?off=rate,sharp');
  fakeWindow.requestAnimationFrame = () => 1;
  fakeWindow.cancelAnimationFrame = () => {};
  const session = { inputSources: [], supportedFrameRates: [72, 90], frameRate: 90,
    updateTargetFrameRate() { throw new Error('must not be asked'); }, addEventListener() {}, end: async () => {} };
  Object.defineProperty(globalThis, 'navigator', { configurable: true, writable: true, value: { xr: { requestSession: async () => session } } });
  const dbg = S.installDebug(S.readKnobs(''));
  clearInterval(dbg._timer);
  const R = fakeRig(new Map());
  const core = S.installXR({ renderer: R.renderer, scene: new THREE.Scene(), camera: new THREE.PerspectiveCamera(), nav: { mount() {} },
    canvas: new FakeEl('canvas'), dbg, knobs: S.readKnobs('') });
  try {
    assert.equal(switches.listOptions().some((o) => o.name === 'rate' || o.name === 'sharp'), false);
    const btn = document.body.children.find((c) => c.id === 'enter-vr');
    btn.listeners.click[0]({ stopPropagation() {} });
    await new Promise((r) => setImmediate(r));
    await new Promise((r) => setImmediate(r));
    assert.deepEqual(R.scale, [1]);
    assert.deepEqual({ ...dbg.rate }, { supported: [72, 90], asked: null, got: 90 });
    R.rl.sessionend();
  } finally {
    core.dispose();
    delete fakeWindow.requestAnimationFrame; delete fakeWindow.cancelAnimationFrame;
    if (hadNav) Object.defineProperty(globalThis, 'navigator', hadNav); else delete globalThis.navigator;
    switches._reset('');
  }
});

test('the fall speed: 1.5 for a player who never moved the slider (nothing writes it for them), a chosen value stays', () => {
  assert.equal(S.SPEED.fallback, 1.5);
  const store = new Map();
  const hadLs = Object.getOwnPropertyDescriptor(globalThis, 'localStorage');
  Object.defineProperty(globalThis, 'localStorage', { configurable: true, writable: true, value: {
    getItem: (k) => (store.has(k) ? store.get(k) : null), setItem: (k, v) => { store.set(k, String(v)); }, removeItem: (k) => { store.delete(k); } } });
  try {
    switches._reset('', { reload: true });
    assert.equal(S.readKnobs('').speed, 1.5, 'never touched');
    const dbg = S.installDebug(S.readKnobs('?speed=3'));
    clearInterval(dbg._timer);
    assert.equal(store.has('dtrh.xr.ranges.v1'), false, 'page load and the ?speed= knob write nothing, so no device holds a default it did not choose');
    switches._reset('', { reload: true });
    assert.equal(S.readKnobs('').speed, 1.5, 'the next visit is on the new default');
    store.set('dtrh.xr.ranges.v1', JSON.stringify({ speed: 2 }));
    switches._reset('', { reload: true });
    assert.equal(S.readKnobs('').speed, 2, 'a value the player chose (2 is only ever saved by a step of the slider or the stick) stays');
    assert.match(read('engine/xr/session.js'), /setRange\(SPEED_RANGE, s, \{ save: false \}\)/, 'the knob path never saves');
  } finally {
    if (hadLs) Object.defineProperty(globalThis, 'localStorage', hadLs); else delete globalThis.localStorage;
    switches._reset('');
  }
});

test('the frame clock reaches the payload and veil layers, and the scene steps by it only while presenting', () => {
  for (const f of ['game/xrPayload.js', 'game/xrVeil.js']) {
    assert.match(read(f), /if \(typeof now !== 'function'\) now = \(xr && typeof xr\.now === 'function'\) \? \(\) => xr\.now\(\) : defaultNow;/, f);
  }
  assert.equal(typeof S.xr.now(), 'number');
  const scene = read('engine/scene.js');
  assert.match(scene, /const wallDt = clock\.getDelta\(\);\s*const rawDt = presenting \? xrCore\.frameDelta\(time, wallDt\) : wallDt;/);
});
