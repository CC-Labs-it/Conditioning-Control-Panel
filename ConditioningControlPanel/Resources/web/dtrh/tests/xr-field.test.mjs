import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* The bubble field in the headset (VR wave 2, lane D): game/xrField.js presents the REAL chaosField's live
 * state on a rig-locked play shell and feeds controller rays back into the field's own press / release /
 * enter verbs through the port seam in game/chaosField.js. Proven here with the vendored three.js (math and
 * scene graph only, no renderer), a fake xr session, a small fake DOM for chaosField and a stub canvas.
 * Nothing here can say how it looks, reads or feels inside a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');

// The page imports a few modules by site-absolute path (engine/settings.js: '/dtrh/assets/bubbles/manifest.js');
// resolve those against the web folder the way the page's server does.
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

const THREE = await import('../vendor/three/three.module.min.js');
const { createChaosField, onChaosField } = await import('../game/chaosField.js');
const { buildPlain, build, VARIANTS, buildBrittle, buildDarter } = await import('../game/variants.js');
const { createXrField, installXrField, FIELD_BUDGET } = await import('../game/xrField.js');
const { SHELL, degPerPx, pxToLocal, localToPx, pxToAngles, raySphere, pxToMetres } = await import('../engine/xr/field/shell.js');
const { topBubbleAt, pressTarget, nearestOnRay } = await import('../engine/xr/field/hit.js');
const { DEPTH, metresForPx, angleOf, hudFloor, behindHud, easeDepth, baseDepth, dirFrom, yawDegOf } = await import('../engine/xr/field/volume.js');
const { HULL, BUBBLE_FRAG, makeBubbleMaterial, makeSharedUniforms } = await import('../engine/xr/field/bubbleMaterial.js');
const { newLook, bubbleLook, exitLook, dimAt } = await import('../engine/xr/field/looks.js');
const { createFieldFx } = await import('../game/fieldFx.js');
const { lifeOf } = await import('../game/bubbleLife.js');
const { popDeg } = await import('../engine/xr/field/floatText.js');

// ---- stub canvas: records how often it was painted ----
function stubCanvas(w, h) {
  const calls = { drawImage: 0, fillText: 0, clearRect: 0, getImageData: 0 };
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, filter: 'none', lineWidth: 1, letterSpacing: '0px',
    globalCompositeOperation: 'source-over', shadowColor: '', shadowBlur: 0, shadowOffsetY: 0, textAlign: 'left', textBaseline: 'top', lineCap: '', lineJoin: '',
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText() { calls.fillText++; }, drawImage() { calls.drawImage++; }, clearRect() { calls.clearRect++; },
    stroke() {}, fill() {}, fillRect() {}, setTransform() {}, setLineDash() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arc() {}, arcTo() {}, closePath() {}, clip() {},
    translate() {}, rotate() {}, quadraticCurveTo() {},
    getImageData() { calls.getImageData++; return { data: [0, 0, 0, 0] }; },
  };
  return { width: w, height: h, calls, getContext: () => ctx };
}

/** A fake of the engine/xr/session.js contract with a real three.js rig. */
function fakeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const targets = [];
  const scene = new THREE.Scene();
  const rig = new THREE.Group();
  const rigLocked = new THREE.Group();
  const headLocked = new THREE.Group();
  rig.add(rigLocked, headLocked);
  scene.add(rig);
  return {
    offered: true, presenting: false, rig, rigLocked, headLocked, scene, head: new THREE.PerspectiveCamera(), speedScale: 0.6, targets,
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); },
    emit(ev, arg) { if (ev === 'start') this.presenting = true; if (ev === 'end') this.presenting = false; for (const f of [...subs[ev]]) f(arg); },
    subs,
    addRayTarget(t) { targets.push(t); return () => { const i = targets.indexOf(t); if (i >= 0) targets.splice(i, 1); }; },
  };
}

/** The real field with a stub fx layer and counting callbacks. */
function makeField({ channel = true } = {}) {
  const hud = new FakeEl('div');
  const calls = { benign: 0, defused: 0, detonated: 0, broken: [], brittle: 0, tease: 0 };
  const fx = {
    setInk() {}, setTethers() {}, draw() {}, clear() {}, inResidue: () => false, vibePoint() {}, setVibe() {}, addBolt() {}, addSparkle() {},
    peek(out = {}) { out.bolts = []; out.residues = []; out.trail = []; out.sparkles = []; out.tethers = []; out.ink = []; out.beams = []; out.ambient = null; out.pal = {}; out.clock = 0; return out; },
    setDomPaint(on) { this.domPaint = on; }, domPaint: true,
  };
  const field = createChaosField({
    hud, fx,
    canChannel: () => channel,
    onBenignPopped: () => { calls.benign++; }, onFreezeCaught() {}, onDefused: () => { calls.defused++; },
    onDetonated: () => { calls.detonated++; }, onTreatExpired() {}, onChannelBroken: (spec, why) => { calls.broken.push(why); },
    onDarterCaught() {}, onTeaseTouched: () => { calls.tease++; }, onTeaseDenied() {}, onBrittleShattered: () => { calls.brittle++; }, onBoundEnraged() {},
  });
  let port = null;
  const off = onChaosField((p) => { port = p; });
  off();
  return { field, port, hud, fx, calls };
}

const treatSpec = () => { const s = buildPlain(0.2); s.spawnAt = { x: 400, y: 300 }; s.motion = 'RoamBounce'; s.speedMult = 0; return s; };
const liveSpec = (x = 800, y = 360) => { const s = build(VARIANTS.find((v) => v.id === 'spiral'), 0.2); s.spawnAt = { x, y }; s.speedMult = 0; return s; };

function makePresenter(port, opts = {}) {
  const xr = fakeXr();
  const lifeMap = new Map();
  const xf = createXrField({
    THREE, xr, port, win: fakeWindow, createCanvas: stubCanvas,
    loadImage: (url, cb) => { const img = { complete: true, naturalWidth: 256, width: 256, height: 256, src: url }; if (cb) cb(true); return img; },
    lifeOf: (body) => lifeMap.get(body) || null, motion: () => 1, planes: false, ...opts,   // plane 0 only unless a test asks (wave 12)
  });
  xf.mount(xr.rigLocked);
  return { xr, xf, lifeMap };
}

/** A world ray from the rig origin through field px (x, y), cast at the presenter's one target. */
function castAt(xr, xf, x, y) {
  xr.scene.updateMatrixWorld(true);
  const p = pxToLocal(x, y, 1280, 720, new THREE.Vector3());
  const rc = new THREE.Raycaster(new THREE.Vector3(0, 0, 0), p.clone().normalize(), 0, 100);
  const hits = rc.intersectObject(xf.target, true);
  return hits[0] || null;
}
const evt = (phase, hit, pointerId = 0) => ({ phase, uv: null, point: hit ? hit.point.clone() : null, distance: hit ? hit.distance : null, pointerId });

// ---- the shell mapping ----
test('the play shell maps field px to a rig-locked sphere patch and back', () => {
  const w = 1280, h = 720;
  const k = degPerPx(w, h);
  assert.ok(w * k <= SHELL.widthDeg + 1e-9 && h * k <= SHELL.heightDeg + 1e-9, 'the patch fits inside the shell block');
  assert.ok(Math.abs(w * k - SHELL.widthDeg) < 1e-9 || Math.abs(h * k - SHELL.heightDeg) < 1e-9, 'and fills one of its spans');
  const c = pxToLocal(w / 2, h / 2, w, h, {});
  assert.ok(Math.abs(Math.hypot(c.x, c.y, c.z) - SHELL.radiusM) < 1e-9, 'on the shell radius');
  assert.ok(Math.abs(c.x) < 1e-9 && c.z < 0, 'the centre is straight ahead');
  const a = pxToAngles(w / 2, h / 2, w, h, {});
  assert.ok(Math.abs(a.el * 180 / Math.PI - SHELL.centreElevDeg) < 1e-9, 'a little below the horizon');
  const right = pxToLocal(w, h / 2, w, h, {}), top = pxToLocal(w / 2, 0, w, h, {});
  assert.ok(right.x > 0, 'x grows to the right');
  assert.ok(top.y > c.y, 'y = 0 is up');
  for (const [x, y] of [[0, 0], [w, h], [123.4, 567.8], [w / 2, h / 2], [-200, 900]]) {
    const p = pxToLocal(x, y, w, h, {});
    const back = localToPx(p.x * 3, p.y * 3, p.z * 3, w, h, {});   // any distance along the direction
    assert.ok(Math.abs(back.x - x) < 1e-6 && Math.abs(back.y - y) < 1e-6, `round trip ${x},${y}`);
  }
  // one scale both ways: a bubble's px size maps through the same degrees
  const m100 = pxToMetres(100, w, h);
  const p0 = pxToLocal(600, 300, w, h, {}), p1 = pxToLocal(700, 300, w, h, {}), p2 = pxToLocal(600, 400, w, h, {});
  assert.ok(Math.abs(Math.hypot(p1.x - p0.x, p1.y - p0.y, p1.z - p0.z) - m100) < 0.01);
  assert.ok(Math.abs(Math.hypot(p2.x - p0.x, p2.y - p0.y, p2.z - p0.z) - m100) < 0.01);
  // a ray from inside always leaves the sphere once, forward
  assert.ok(Math.abs(raySphere(0, 0, 0, 0, 0, -1) - SHELL.radiusM) < 1e-9);
  assert.ok(raySphere(0.1, 0.2, 0.3, 0, 0, -1) > 0);
});

// ---- the presenter reads the field ----
test('each live bubble is drawn in the direction the field put it, at its own depth, sized by its px', () => {
  const { field, port } = makeField();
  const b = field.spawn(treatSpec());
  const { xr, xf } = makePresenter(port);
  xf.tick(1 / 72);
  const st = xf.stats();
  assert.equal(st.live, 1);
  assert.equal(st.visible, 1);
  const mesh = xf.root.children.find((o) => o.name === 'xr-bubble' && o.visible);
  assert.equal(mesh.geometry.type, 'SphereGeometry', 'a sphere, not a quad');
  const place = xf.placeOf(b);
  const want = pxToLocal(b.x, b.y, 1280, 720, {}, place.drawDepth);
  assert.ok(mesh.position.distanceTo(new THREE.Vector3(want.x, want.y, want.z)) < 1e-9, 'its px give its direction, its depth the distance');
  assert.ok(place.drawDepth >= DEPTH.nearM && place.drawDepth <= DEPTH.farM);
  assert.ok(Math.abs(mesh.scale.x - metresForPx(b.size, 1280, 720, place.drawDepth) * HULL.radius) < 1e-9);
  assert.equal(xf.root.parent, xr.rigLocked, 'rig-locked: rides the fall, never follows the head');
  // the bubble moves in the field; the presenter follows the next frame along the new direction
  b.x += 100; xf.tick(1 / 72);
  const d2 = xf.placeOf(b).drawDepth;
  const want2 = pxToLocal(b.x, b.y, 1280, 720, {}, d2);
  assert.ok(mesh.position.distanceTo(new THREE.Vector3(want2.x, want2.y, want2.z)) < 1e-9);
  xf.unmount();
});

test('while presenting the unseen DOM field stands aside, and comes back on unmount', () => {
  const { port, hud, fx } = makeField();
  const layer = hud.children.find((c) => c.className === 'cf-layer');
  const { xf } = makePresenter(port);
  assert.equal(layer.style.visibility, 'hidden');
  assert.equal(fx.domPaint, false, 'the flat fx canvas stops painting');
  xf.unmount();
  assert.equal(layer.style.visibility, '');
  assert.equal(fx.domPaint, true);
});

// ---- input ----
test('a trigger press on a treat pops it through the field, and is handled (no fall-through double pop)', () => {
  const { field, port, calls } = makeField();
  const b = field.spawn(treatSpec());
  const { xr, xf } = makePresenter(port);
  xf.tick(1 / 72);
  assert.equal(xr.targets.length, 1, 'the whole shell is one ray target');
  const hit = castAt(xr, xf, b.x, b.y);
  assert.ok(hit, 'the ray hits over a bubble');
  assert.equal(xf.onRay(evt('down', hit)), true, 'handled: session.js does not pass the press on to the page');
  assert.equal(calls.benign, 1);
  assert.equal(b.state, 'popped');
  xf.onRay(evt('up', hit));
  assert.equal(calls.benign, 1, 'one pop only');
  // off every bubble the shell is not hit at all, so the game's own routing gets the ray untouched
  assert.equal(castAt(xr, xf, 100, 650), null);
  xf.tick(1 / 72);
  assert.equal(xf.stats().live, 0, 'the popped bubble is on its way out');
  xf.unmount();
});

test('a held trigger on a live bubble channels it; letting go over it ends the channel as pointerup does', () => {
  const { field, port, calls } = makeField();
  const b = field.spawn(liveSpec());
  const { xr, xf } = makePresenter(port);
  xf.tick(1 / 72);
  const hit = castAt(xr, xf, b.x, b.y);
  assert.equal(xf.onRay(evt('down', hit)), true);
  assert.ok(b.channel, 'the HOLD channel began');
  field.update(0.1); xf.tick(0.1);   // a tenth of a second in: past a click, short of the 1 s snap
  xf.onRay(evt('hover', castAt(xr, xf, b.x, b.y)));
  assert.ok(b.channel, 'still held while the ray stays on it');
  xf.onRay(evt('up', castAt(xr, xf, b.x, b.y)));
  assert.equal(b.channel, null);
  assert.deepEqual(calls.broken, ['click'], 'released early: the field\'s own break (a click under 180 ms of hold)');
  assert.equal(calls.detonated, 1);
  xf.unmount();
});

test('a channel ends when the ray leaves the bubble, as pointerleave does; a full hold snaps it', () => {
  const { field, port, calls } = makeField();
  const b = field.spawn(liveSpec(700, 300));
  const { xr, xf } = makePresenter(port);
  xf.tick(1 / 72);
  xf.onRay(evt('down', castAt(xr, xf, b.x, b.y)));
  field.update(0.3); xf.tick(0.3);
  const away = castAt(xr, xf, 100, 100);
  assert.ok(away, 'while a hold is captured the shell answers anywhere, so the hold sees the ray leave');
  xf.onRay(evt('hover', away));
  assert.equal(b.channel, null);
  assert.deepEqual(calls.broken, ['release']);
  xf.onRay(evt('up', away));
  assert.equal(calls.detonated, 1, 'up after a leave does nothing more');
  // a second live held the whole second snaps clean
  const c = field.spawn(liveSpec(900, 500));
  xf.tick(1 / 72);
  xf.onRay(evt('down', castAt(xr, xf, c.x, c.y)));
  for (let i = 0; i < 12; i++) { field.update(0.1); xf.tick(0.1); }
  assert.equal(calls.defused, 1);
  xf.onRay(evt('up', castAt(xr, xf, 900, 500)));
  assert.equal(calls.detonated, 1, 'a completed snap is not broken by the release');
  xf.unmount();
});

test('the ray moves the field\'s cursor to where it meets the shell, over bubbles and off them; the Brittle shatters on hover', () => {
  const { field, port, calls } = makeField();
  const { xr, xf } = makePresenter(port);
  xf.tick(1 / 72);
  // off the bubbles session.js plays the ray into the page as a mouse: the field reads its ray, not its screen point
  const dir = pxToLocal(300, 200, 1280, 720, new THREE.Vector3()).normalize();
  const e = new Event('pointermove');
  e.clientX = 5; e.clientY = 5;
  e.dtrhXr = { ray: new THREE.Ray(new THREE.Vector3(0, 0, 0), dir), pointerId: 0 };
  fakeWindow.dispatchEvent(e);
  const c = field.cursor();
  assert.ok(Math.abs(c.x - 300) < 1e-6 && Math.abs(c.y - 200) < 1e-6);
  // a plain mouse event (no ray) still reads clientX/Y
  const m = new Event('pointermove'); m.clientX = 11; m.clientY = 12;
  fakeWindow.dispatchEvent(m);
  assert.deepEqual(field.cursor(), { x: 11, y: 12 });
  // hover over a brittle (armed): the DOM's pointerenter verb
  const spec = buildBrittle(0.3); spec.spawnAt = { x: 640, y: 360 }; spec.armMs = 0; spec.speedMult = 0;
  const br = field.spawn(spec);
  xf.tick(1 / 72);
  xf.onRay(evt('hover', castAt(xr, xf, br.x, br.y)));
  assert.equal(calls.brittle, 1);
  assert.ok(Math.abs(field.cursor().x - br.x) < 1e-6, 'over a bubble the hover point is the cursor');
  xf.unmount();
  fakeWindow.dispatchEvent(e);
  assert.deepEqual(field.cursor(), { x: 5, y: 5 }, 'after the session the ray seam is gone');
});

test('hit rules follow the DOM: newest on top, a held bubble raised, Silk Touch reach only on a miss', () => {
  const a = { x: 100, y: 100, size: 100, state: 'live', spec: { kind: 'treat' }, channel: null, ring: null };
  const b = { x: 130, y: 100, size: 100, state: 'live', spec: { kind: 'treat' }, channel: null, ring: null };
  const live = new Set([a, b]);
  assert.equal(topBubbleAt(live, 115, 100), b, 'the later sibling is on top');
  a.channel = { elapsed: 0 };
  assert.equal(topBubbleAt(live, 115, 100), a, 'a held bubble is raised (z-index 30)');
  a.channel = null;
  assert.equal(pressTarget(live, 300, 100, { hitboxScale: 1, magnet: false }), null);
  const near = pressTarget(live, 195, 100, { hitboxScale: 1.4, magnet: false });
  assert.ok(near && !near.direct && near.b === b, 'Silk Touch: a near miss still counts');
  assert.equal(pressTarget(live, 195, 100, { hitboxScale: 1.4 }, { held: true }), null, 'not while the field is held');
});

// ---- budget ----
test('pooling under churn: 500 bubbles spawned and popped keep the object count bounded', () => {
  const { field, port } = makeField();
  const { xf } = makePresenter(port);
  xf.tick(1 / 72);
  const kids0 = xf.root.children.length;
  let maxSlots = 0;
  for (let i = 0; i < 500; i++) {
    const s = treatSpec(); s.spawnAt = { x: 100 + (i % 10) * 100, y: 100 + ((i / 10) % 5) * 100 };
    const b = field.spawn(s);
    xf.tick(1 / 72);
    port.press(b, b.x, b.y);   // pops through the field's own verb
    xf.tick(1 / 72);
    maxSlots = Math.max(maxSlots, xf.stats().slots);
  }
  for (let i = 0; i < 100; i++) xf.tick(1 / 72);   // let every exit finish
  const st = xf.stats();
  assert.equal(st.active, 0);
  assert.ok(maxSlots <= 40, `slots stay bounded (${maxSlots})`);
  assert.ok(st.slots <= FIELD_BUDGET.maxSlots);
  assert.ok(xf.root.children.length - kids0 <= 40, 'no mesh is made per bubble');
  xf.unmount();
});

test('a living canvas is uploaded only when it redrew, and never more than the per-frame budget', () => {
  const { field, port } = makeField();
  const { xf, lifeMap } = makePresenter(port);
  const bs = [];
  for (let i = 0; i < 12; i++) { const s = treatSpec(); s.spawnAt = { x: 100 + i * 80, y: 300 }; bs.push(field.spawn(s)); }
  for (const b of bs) lifeMap.set(b.body, { canvas: stubCanvas(256, 256), rev: 1, halo: false });
  xf.tick(1 / 72);
  const first = xf.stats().lifeUploads;
  assert.ok(first <= FIELD_BUDGET.lifeUploadsPerFrame);
  for (let i = 0; i < 4; i++) xf.tick(1 / 72);
  const total = xf.stats().lifeUploadsTotal;
  assert.equal(total, 12, 'each canvas once, spread over frames');
  for (let i = 0; i < 4; i++) xf.tick(1 / 72);
  assert.equal(xf.stats().lifeUploadsTotal, 12, 'no redraw, no upload');
  lifeMap.get(bs[3].body).rev++;
  xf.tick(1 / 72); xf.tick(1 / 72);
  assert.equal(xf.stats().lifeUploadsTotal, 13);
  assert.equal(xf.stats().lifeTextures, 12);
  xf.unmount();
});

// ---- lifecycle ----
test('detach frees everything: meshes, materials, textures, the ray target and the field seams', () => {
  const { field, port, calls } = makeField();
  for (let i = 0; i < 5; i++) field.spawn(liveSpec(200 + i * 150, 300));
  field.launchDvd({ durationSec: 5 });
  const { xr, xf } = makePresenter(port);
  const disposed = [];
  const spy = (o) => { const d = o.dispose.bind(o); o.dispose = () => { disposed.push(o); d(); }; };
  xf.tick(1 / 72);
  port.listen(() => {})();   // the presenter's own tap is the only one left after this
  xf.root.traverse((o) => { if (o.material) spy(o.material); if (o.material && o.material.map) spy(o.material.map); });
  const meshes = []; xf.root.traverse((o) => { if (o.isMesh) meshes.push(o); });
  assert.ok(xf.stats().drawCalls >= 6, 'five bubbles and a logo draw');
  xf.unmount();
  assert.equal(xf.root.parent, null);
  assert.equal(xr.targets.length, 0, 'the ray target is removed');
  for (const m of meshes) assert.ok(disposed.includes(m.material), `material of ${m.name} disposed`);
  assert.equal(xf.stats().slots, 0);
  assert.equal(xf.stats().spriteTextures, 0);
  assert.equal(xf.stats().disposed, true);
  // the field keeps running on the flat page, untouched
  field.update(0.1);
  assert.equal(field.count() + calls.defused, 5, 'every live is still there or was mowed by the logo, by the field itself');
});

test('a session that starts mid-run picks the field up; a run that ends while presenting clears it', () => {
  const { field, port } = makeField();
  field.spawn(treatSpec());
  const xr = fakeXr();
  let feed = null;
  const inst = installXrField({ THREE, xr, onField: (fn) => { feed = fn; fn(port); return () => {}; },
    win: fakeWindow, createCanvas: stubCanvas, loadImage: (u, cb) => { if (cb) cb(true); return { complete: true, naturalWidth: 8, width: 8 }; },
    lifeOf: () => null, motion: () => 1 });
  assert.equal(inst.field(), null, 'nothing is built before the session starts');
  xr.emit('start');
  const xf = inst.field();
  assert.ok(xf && xf.mounted);
  xr.emit('frame', 1 / 72);
  assert.equal(xf.stats().live, 1, 'the bubble already in the field shows on the first frame');
  feed(null);                                   // the run's field is disposed
  xr.emit('frame', 1 / 72);
  assert.equal(xf.stats().active, 0);
  feed(port);                                   // a new run starts while presenting
  xr.emit('frame', 1 / 72);
  assert.equal(xf.stats().live, 1);
  xr.emit('end');
  assert.equal(inst.field(), null, 'the presenter is gone with the session');
  xr.emit('start');
  assert.ok(inst.field() && inst.field() !== xf, 'a fresh one next session');
  inst.dispose();
  assert.equal(xr.subs.frame.size, 0);
});

// ---- effects ----
test('the field\'s effect calls reach the world calm: words at the legibility floor, bursts and rings on the shell layer', () => {
  const { field, port } = makeField();
  const { xf } = makePresenter(port);
  xf.tick(1 / 72);
  field.floatText('+12', 300, 300, 'cf-pop--gold');
  field.sparkleBurst(300, 300, 'golden', 120);
  field.castRipple(500, 300, 260, 520);
  xf.tick(1 / 72);
  const st = xf.stats();
  assert.equal(st.wordUploads, 1, 'a word is drawn once');
  assert.ok(st.fxUploads >= 1);
  assert.ok(popDeg('cf-pop--score', 1280, 720) >= 1.1, 'nothing under 1.1 degrees');
  for (let i = 0; i < 120; i++) xf.tick(1 / 72);
  const after = xf.stats();
  assert.ok(after.drawCalls === 0, 'once the effects end nothing is drawn');
  xf.unmount();
});

test('a detonation subtracts: the bubble deflates, greys and fades, and the field dims then comes back', () => {
  const b = { spec: { kind: 'live', label: '◎' }, wrap: { style: {} }, ring: {}, fuseLeft: 4000, fuseTotal: 5000, channel: null, size: 150, ringPhase: 'burn' };
  const look = newLook();
  bubbleLook(b, { t: 1, m: 1, frozen: false, held: false, breathDur: 4, breathDelay: 0 }, look);
  assert.ok(look.fuseFrac > 0.79 && look.fuseFrac < 0.81);
  const base = { ...look };
  const ex = { ...base };
  exitLook('detonate', 300, 1, ex);
  assert.ok(ex.bx < 1 && ex.by < 1, 'deflates');
  assert.ok(ex.sat < base.sat && ex.bright <= base.bright, 'drains');
  assert.ok(ex.opacity < base.opacity, 'fades');
  // the flash phase of the fuse breathes smoothly instead of stepping
  b.fuseLeft = 2000;
  const seen = new Set();
  for (let i = 0; i < 40; i++) { bubbleLook(b, { t: i / 40, m: 1, breathDur: 4, breathDelay: 0 }, look); seen.add(look.fuseA.toFixed(3)); assert.ok(look.fuseA >= 0.5 - 1e-9 && look.fuseA <= 0.9 + 1e-9); }
  assert.ok(seen.size > 10, 'many values, no two-step strobe');
  const lv = { sat: 0.35, bright: 0.72, ms: 2600 };
  const d = dimAt(500, lv, {});
  assert.ok(Math.abs(d.sat - 0.35) < 1e-9 && Math.abs(d.bright - 0.72) < 1e-9);
  const back = dimAt(2599, lv, {});
  assert.ok(back.sat > 0.99 && back.bright > 0.99);
});

// ---- the seams ----
test('fieldFx: peek() hands its live buffers; setDomPaint(false) stops the flat canvas painting', () => {
  const hud = new FakeEl('div');
  const realCreate = document.createElement;
  let canvas = null;
  document.createElement = (t) => { if (t === 'canvas') { canvas = stubCanvas(10, 10); canvas.style = {}; return canvas; } return realCreate(t); };
  hud.insertBefore = (c) => c;
  fakeWindow.addEventListener = EventTarget.prototype.addEventListener.bind(fakeWindow);
  const ffx = createFieldFx(hud);
  document.createElement = realCreate;
  ffx.addBolt(0, 0, 100, 100);
  const pk = ffx.peek({});
  assert.equal(pk.bolts.length, 1);
  ffx.setDomPaint(false);
  const before = canvas.calls.drawImage;
  ffx.addResidue(10, 10);
  ffx.draw(0.016);
  assert.equal(canvas.calls.drawImage, before, 'nothing painted while a headset presents');
  assert.equal(ffx.peek({}).residues.length, 1, 'but the buffers still step');
  ffx.setDomPaint(true);
});

test('bubbleLife: lifeOf() finds a living canvas by its body; unknown bodies give null', () => {
  assert.equal(lifeOf(new FakeEl('div')), null);
  assert.equal(lifeOf(null), null);
  const src = read('game/bubbleLife.js');
  assert.ok(/e\.rev\+\+/.test(src), 'the clock counts each drawn frame');
});

test('rule zero: the headset field is loaded only off the desktop app, lazily, by one guarded import', () => {
  const src = read('game/chaosField.js');
  assert.ok(/if \(isHosted \|\| headsetFieldLoad\) return;/.test(src));
  assert.equal((src.match(/import\('\.\/xrField\.js'\)/g) || []).length, 1);
  for (const f of fs.readdirSync(path.join(here, '..', 'game'))) {
    if (!f.endsWith('.js') || f === 'xrField.js') continue;
    assert.ok(!/from '\.\/xrField\.js'/.test(read(`game/${f}`)), `${f} does not import the presenter statically`);
  }
  for (const f of fs.readdirSync(path.join(here, '..', 'engine', 'xr', 'field'))) {
    assert.ok(!/from 'three'/.test(read(`engine/xr/field/${f}`)), `${f} takes THREE by injection`);
  }
});

// ---- the play volume (VR wave 6, lane J) ----
const D2R = Math.PI / 180;
const W = 1280, H = 720;
const kRad = degPerPx(W, H) * D2R;
const spec = (build0, x, y) => { const s = build0(); s.spawnAt = { x, y }; s.speedMult = 0; return s; };

test('depth: a bubble keeps the flat game\'s angular size at every distance in the volume', () => {
  for (const size of [58, 120, 244]) {
    for (const d of [DEPTH.nearM, 1.6, 2.2, 3.3, DEPTH.farM]) {
      const unit = metresForPx(size, W, H, d);
      assert.ok(Math.abs(angleOf(unit, d) - size * kRad) < 1e-9, `size ${size} at ${d} m`);
      // the film's silhouette (the shader's sphere, shrunk so its tangent cone matches) spans the flat body's angle
      const rp = HULL.filmR * unit, r = rp / Math.sqrt(1 + (rp / d) ** 2);
      const film = 2 * Math.asin(r / d);
      assert.ok(Math.abs(film - 2 * Math.atan(rp / d)) < 1e-9);
      assert.ok(Math.abs(film / (2 * HULL.filmR * size * kRad) - 1) < 0.01, `film ${size} px at ${d} m`);
    }
  }
  // in the presenter: bubbles of many sizes at many depths, each subtending exactly its px
  const { field, port } = makeField();
  const { xf } = makePresenter(port);
  const bs = [];
  for (let i = 0; i < 9; i++) { const s = spec(treatSpec, 160 + i * 120, 150 + (i % 3) * 200); s.sizePx = 70 + i * 22; bs.push(field.spawn(s)); }
  xf.tick(1 / 72);
  const depths = new Set();
  for (const b of bs) {
    const pl = xf.placeOf(b);
    depths.add(pl.drawDepth.toFixed(2));
    assert.ok(Math.abs(angleOf(pl.unit, pl.drawDepth) - b.size * kRad) < 1e-9);
    assert.ok(Math.abs(pl.mesh.scale.x - pl.unit * HULL.radius) < 1e-12);
  }
  assert.ok(depths.size >= 6, `they spread through the volume (${[...depths].join(' ')})`);
  xf.unmount();
});

test('depth means something: giants at the back, a bubble born over another in front of it, a held one lifts', () => {
  const { field, port } = makeField();
  const { xr, xf } = makePresenter(port);
  const giant = field.spawn(spec(() => build(VARIANTS.find((v) => v.id === 'video'), 0.6), 640, 300));
  const smalls = [];
  for (let i = 0; i < 6; i++) smalls.push(field.spawn(spec(treatSpec, 150 + i * 190, 560)));
  xf.tick(1 / 72);
  const gb = xf.placeOf(giant).base;
  assert.ok(gb >= DEPTH.nearM + (DEPTH.farM - DEPTH.nearM) * DEPTH.giantBand[0] - 1e-9, `the giant sits at the back (${gb})`);
  for (const s of smalls) assert.ok(xf.placeOf(s).base < gb, 'every ordinary bubble in front of it');
  // a newcomer born over the giant comes in front of it, as the DOM puts the newer sibling on top
  const over = field.spawn(spec(treatSpec, 660, 310));
  xf.tick(1 / 72);
  assert.ok(xf.placeOf(over).base <= xf.placeOf(giant).drawDepth - DEPTH.stackGapM + 1e-9);
  // a held live lifts toward the player while the hold runs, eased
  const lv = field.spawn(liveSpec(200, 60));
  xf.tick(1 / 72);
  const before = xf.placeOf(lv).drawDepth;
  xf.onRay(evt('down', castAt(xr, xf, lv.x, lv.y)));
  assert.ok(lv.channel, 'held');
  for (let i = 0; i < 40; i++) { field.update(1 / 72); xf.tick(1 / 72); }
  const lifted = xf.placeOf(lv).drawDepth;
  assert.ok(lifted < before - 0.12, `it came nearer (${before.toFixed(3)} -> ${lifted.toFixed(3)})`);
  xf.unmount();
});

test('depth: a press along a direction pops the nearest bubble on it and only that one', () => {
  // the rule itself: nearest along the ray wins whatever the DOM order, a held one stays raised
  const a = { x: 100, y: 100, size: 100, state: 'live', spec: { kind: 'treat' }, channel: null, ring: null };
  const b = { x: 110, y: 100, size: 100, state: 'live', spec: { kind: 'treat' }, channel: null, ring: null };
  const dist = new Map([[a, 1.5], [b, 3.0]]);
  const pxAt = (q, out) => { out.x = 105; out.y = 100; out.t = dist.get(q); return true; };
  const out = {}, sc = {};
  assert.equal(nearestOnRay(new Set([a, b]), pxAt, out, sc), a, 'the older one in front takes it');
  assert.equal(out.t, 1.5);
  dist.set(a, 3.5);
  assert.equal(nearestOnRay(new Set([a, b]), pxAt, out, sc), b);
  b.channel = null; a.channel = { elapsed: 0 };
  assert.equal(nearestOnRay(new Set([a, b]), pxAt, out, sc), a, 'a held bubble stays raised');
  // in the world: two treats on one direction at two depths
  const { field, port, calls } = makeField();
  const { xr, xf } = makePresenter(port);
  const far = field.spawn(spec(() => build(VARIANTS.find((v) => v.id === 'video'), 0.6), 640, 200));
  xf.tick(1 / 72);
  const near = field.spawn(spec(treatSpec, 640, 200));
  xf.tick(1 / 72);
  const dn = xf.placeOf(near).drawDepth, df = xf.placeOf(far).drawDepth;
  assert.ok(dn < df - 0.2, `two depths on one direction (${dn.toFixed(2)} and ${df.toFixed(2)})`);
  const hit = castAt(xr, xf, 640, 200);
  assert.ok(Math.abs(hit.distance - dn) < 1e-6, 'the ray answers at the near bubble\'s distance');
  assert.equal(xf.onRay(evt('down', hit)), true);
  assert.equal(near.state, 'popped');
  assert.equal(far.state, 'live', 'the one behind it is untouched');
  assert.equal(calls.benign, 1);
  xf.onRay(evt('up', hit));
  // a controller ray from beside the head, aimed at the far bubble where it now shows, takes the far one
  xf.tick(1 / 72);
  xr.scene.updateMatrixWorld(true);
  const from = new THREE.Vector3(0.25, -0.3, -0.05);
  const at = xf.placeOf(far).mesh.getWorldPosition(new THREE.Vector3());
  const rc = new THREE.Raycaster(from, at.clone().sub(from).normalize(), 0, 100);
  const h2 = rc.intersectObject(xf.target, true)[0];
  assert.ok(h2, 'the offset ray meets the far bubble at its own depth');
  assert.equal(xf.onRay(evt('down', h2, 1)), true);
  assert.ok(far.channel, 'the live behind took the press (its HOLD began)');
  xf.onRay(evt('up', h2, 1));
  xf.unmount();
});

test('depth: nothing sits nearer than 1.6 m in the solid angle behind a HUD panel, whichever way the head turns', () => {
  const { field, port } = makeField();
  const { xr, xf } = makePresenter(port);
  const bs = [];
  for (let gy = 0; gy < 6; gy++) for (let gx = 0; gx < 8; gx++) {
    const s = spec(treatSpec, 80 + gx * 160, 60 + gy * 120);
    s.sizePx = 90 + ((gx * 7 + gy * 3) % 5) * 25;
    bs.push(field.spawn(s));
  }
  // piles born on top of each other push nearer and nearer (the stacking rule): the worst case for the floor,
  // one under the bottom panels and one in the clear high on the left
  for (let i = 0; i < 6; i++) bs.push(field.spawn(spec(treatSpec, 640, 620)));
  for (let i = 0; i < 4; i++) bs.push(field.spawn(spec(treatSpec, 200, 60)));
  const dir = {};
  let checked = 0, behind = 0, nearSeen = 0;
  for (const yawDeg of [0, 25, -40, 90]) {
    xr.headLocked.quaternion.setFromAxisAngle(new THREE.Vector3(0, 1, 0), -yawDeg * D2R);   // a yaw to the right is negative about +Y
    assert.ok(Math.abs(yawDegOf(xr.headLocked.quaternion) - yawDeg) < 1e-9);
    for (let i = 0; i < 90; i++) xf.tick(1 / 72);
    for (const b of bs) {
      const pl = xf.placeOf(b);
      if (!pl) continue;
      const p = pl.mesh.position;
      dirFrom(p.x, p.y, p.z, 0, 0, 0, dir);
      const radDeg = b.size * 0.54 * degPerPx(W, H);
      checked++;
      if (pl.drawDepth < DEPTH.hudClearM) nearSeen++;
      if (behindHud(dir.az, dir.el, radDeg, yawDeg)) { behind++; assert.ok(pl.drawDepth >= DEPTH.hudClearM - 1e-9, `behind the HUD at ${pl.drawDepth}`); }
    }
  }
  assert.ok(behind > 20 && nearSeen > 0, `the check bites (${behind} behind a panel, ${nearSeen} nearer than 1.6 m elsewhere, of ${checked})`);
  // the floor is continuous: ramping in over the margin, never a step
  let prev = hudFloor(0, 15, 5), maxStep = 0;
  for (let el = 15; el >= -30; el -= 0.05) { const f = Math.max(DEPTH.nearM, hudFloor(0, el, 5)); maxStep = Math.max(maxStep, Math.abs(f - Math.max(DEPTH.nearM, prev))); prev = f; }
  assert.ok(maxStep < 0.3 * 1.5 / DEPTH.hudMarginDeg * 0.05 + 1e-9, `no step (${maxStep})`);
  xf.unmount();
});

test('depth: every change of depth is eased, never faster than the cap', () => {
  assert.equal(easeDepth(2, 4, 0), 2);
  assert.ok(easeDepth(2, 4, 1 / 72) - 2 <= DEPTH.maxSpeedMps / 72 + 1e-12);
  assert.ok(Math.abs(easeDepth(2, 2.001, 1 / 72) - 2.001) < 0.001, 'small moves settle smoothly');
  const { field, port } = makeField();
  const { xr, xf } = makePresenter(port);
  // a live with a running fuse (drifts in), a held one (lifts), a darter (weaves), all clear of the HUD
  const lv = field.spawn(liveSpec(560, 120));
  const held = field.spawn(liveSpec(760, 150));
  const ds = buildDarter(0.4, { atX: 640, atY: 100 }); ds.telegraphMs = 0;
  const dart = field.spawn(ds);
  xf.tick(1 / 72);
  const last = new Map();
  let worst = 0;
  const dt = 1 / 72;
  for (let i = 0; i < 72 * 4; i++) {
    if (i === 30) xf.onRay(evt('down', castAt(xr, xf, held.x, held.y), 2));
    field.update(dt); xf.tick(dt);
    for (const b of [lv, held, dart]) {
      const pl = xf.placeOf(b);
      if (!pl || b.state !== 'live') { last.delete(b); continue; }
      if (last.has(b)) worst = Math.max(worst, Math.abs(pl.depth - last.get(b)) / dt);
      last.set(b, pl.depth);
    }
  }
  assert.ok(worst > 0.01, 'they did move');
  assert.ok(worst <= DEPTH.maxSpeedMps + 1e-9, `eased: at most ${DEPTH.maxSpeedMps} m/s (saw ${worst.toFixed(3)})`);
  xf.unmount();
});

test('depth: pops let go into droplets (a detonation makes none), words start nearer than their bubble and come closer', () => {
  const { field, port } = makeField();
  const { xr, xf } = makePresenter(port);
  const b = field.spawn(spec(treatSpec, 200, 60));   // high on the left, clear of every HUD panel
  xf.tick(1 / 72);
  const bd = xf.placeOf(b).drawDepth;
  xf.onRay(evt('down', castAt(xr, xf, b.x, b.y)));
  field.floatText('+5', b.x, b.y, 'cf-pop--gold');
  xf.tick(1 / 72);
  assert.ok(xf.stats().droplets >= 3, 'the film lets go into a few droplets');
  const w = xf.words.group.children.find((m) => m.visible);
  assert.ok(w, 'the word shows');
  {
    const r0 = w.position.length();
    assert.ok(r0 < bd, 'the word starts nearer than its bubble');
    for (let i = 0; i < 30; i++) xf.tick(1 / 72);
    assert.ok(w.position.length() < r0, 'and comes toward the player as it fades');
  }
  for (let i = 0; i < 100; i++) xf.tick(1 / 72);
  assert.equal(xf.stats().droplets, 0, 'and they are gone');
  const emitted = xf.stats().dropletsEmitted;
  // a live that is let go too early detonates: it only subtracts
  const lv = field.spawn(liveSpec(200, 60));
  xf.tick(1 / 72);
  xf.onRay(evt('down', castAt(xr, xf, lv.x, lv.y)));
  field.update(0.05); xf.tick(0.05);
  xf.onRay(evt('up', castAt(xr, xf, lv.x, lv.y)));
  for (let i = 0; i < 4; i++) xf.tick(1 / 72);
  assert.equal(xf.stats().dropletsEmitted, emitted, 'no droplets from a detonation');
  xf.unmount();
});

test('depth: sprite things are layered pictures, soap bubbles are films; one shader, one hull, one draw each', () => {
  const { field, port } = makeField();
  const { xf } = makePresenter(port);
  const ds = buildDarter(0.4, { atX: 300, atY: 200 });
  const dart = field.spawn(ds);
  const plain = field.spawn(spec(treatSpec, 700, 200));
  field.launchDvd({ durationSec: 5 });
  xf.tick(1 / 72);
  assert.equal(xf.placeOf(dart).mode, 1, 'the rabbit: a layered sprite');
  assert.equal(xf.placeOf(plain).mode, 0, 'a treat: a soap bubble');
  const logo = xf.root.children.find((o) => (o.name === 'xr-logo' || o.name === 'xr-text3d') && o.visible);
  assert.ok(logo && (logo.name === 'xr-text3d' || logo.material.uniforms.uMode.value === 1), 'the logo: a layered sprite, or its text3d body (lane T)');
  const programs = new Set();
  xf.root.traverse((o) => { if (o.name === 'xr-bubble' || o.name === 'xr-logo') { programs.add(o.material.fragmentShader); assert.equal(o.geometry.type, 'SphereGeometry'); } });
  assert.equal(programs.size, 1, 'one shader source for all of them');
  assert.equal(xf.stats().drawCalls, 3, 'two bubbles and a logo: three draws');
  // every uniform the shader reads is one the material carries
  const mat = makeBubbleMaterial(THREE, makeSharedUniforms(THREE));
  for (const m of BUBBLE_FRAG.matchAll(/uniform\s+(?:float|vec2|vec3|vec4|sampler2D)\s+([^;]+);/g)) {
    for (const name of m[1].split(',').map((s) => s.trim())) assert.ok(name in mat.uniforms, `uniform ${name}`);
  }
  assert.equal((BUBBLE_FRAG.match(/\{/g) || []).length, (BUBBLE_FRAG.match(/\}/g) || []).length, 'balanced braces');
  mat.dispose();
  xf.unmount();
});

test('depth: the painter\'s order follows distance from the head, nearer drawn later, all under the HUD', () => {
  const { field, port } = makeField();
  const { xf } = makePresenter(port);
  const giant = field.spawn(spec(() => build(VARIANTS.find((v) => v.id === 'video'), 0.6), 640, 150));
  xf.tick(1 / 72);
  const over = field.spawn(spec(treatSpec, 640, 150));
  xf.tick(1 / 72);
  const g = xf.placeOf(giant).mesh, o = xf.placeOf(over).mesh;
  assert.ok(o.renderOrder > g.renderOrder, 'the nearer one paints over the farther one');
  for (const m of [g, o]) assert.ok(m.renderOrder > FIELD_BUDGET.renderOrder && m.renderOrder < 20);
  assert.equal(g.material.depthTest, false);
  xf.unmount();
});

// ---- wave 12: the depth planes (an admin: "at least like 5/6 different planes", today's the closest) ----
test('planes: today\'s volume plus five far planes, each a smaller screen inside the tube, pressable and ordered', async () => {
  const { PLANES, pickPlane, planeDepth, planeSizeK, farPlane, orderFor } = await import('../engine/xr/field/volume.js');
  assert.equal(PLANES.far.length, 5, 'six planes in all');
  assert.ok(Math.abs(PLANES.share.reduce((a, b) => a + b, 0) - 1) < 1e-9);
  let lastD = DEPTH.farM, lastK = 1;
  for (let i = 1; i <= 5; i++) {
    const P = farPlane(i);
    assert.ok(P.d > lastD && P.k < lastK, `plane ${i} is further and smaller than the one before`);
    lastD = P.d; lastK = P.k;
    const dMax = P.d * (1 + PLANES.jitter);
    const az = SHELL.widthDeg / 2 * P.k * D2R;
    assert.ok(dMax * Math.sin(az) <= PLANES.wallM + 1e-9, `plane ${i} stays clear of the tube wall`);
    for (const seq of [1, 7, 33]) { const d = planeDepth(i, seq); assert.ok(d >= P.d * (1 - PLANES.jitter) - 1e-9 && d <= dMax + 1e-9); }
    assert.ok(orderFor(10, dMax) > 10.02, 'the painter\'s order still runs past the farthest plane');
    assert.ok(orderFor(10, P.d) < orderFor(10, DEPTH.farM), 'a far plane paints under the volume');
  }
  // the size factor is the plane's, held to the least a ray can take
  assert.equal(planeSizeK(0.5, 20), 0.5);
  assert.ok(Math.abs(planeSizeK(0.34, 6) * 6 - PLANES.minDeg) < 1e-9);
  assert.equal(planeSizeK(1, 6), 1);
  // the pick: every plane used over a run of births; giants, goldens, hearts and drops stay on plane 0
  const counts = [0, 0, 0, 0, 0, 0];
  const plain = { spec: { kind: 'treat' }, size: 100 };
  for (let seq = 1; seq <= 600; seq++) counts[pickPlane(plain, seq)]++;
  for (let i = 0; i < 6; i++) assert.ok(Math.abs(counts[i] / 600 - PLANES.share[i]) < 0.04, `plane ${i}: ${counts[i]}`);
  for (const kind of ['golden', 'heart', 'droplet', 'material', 'darter']) {
    for (let seq = 1; seq < 40; seq++) assert.equal(pickPlane({ spec: { kind }, size: 100 }, seq), 0, kind);
  }
  for (let seq = 1; seq < 40; seq++) assert.equal(pickPlane({ spec: { kind: 'live', variantId: 'video' }, size: 260 }, seq), 0, 'a giant');
  assert.equal(pickPlane(plain, 3, 4), 4, 'an inherited plane wins');
  let farLook = 0;
  for (let seq = 1; seq <= 60; seq++) if (pickPlane({ spec: { kind: 'treat' }, size: 100, look: { plain: true } }, seq) > 0) farLook++;
  assert.ok(farLook > 25, 'an Incognito run (every bubble disguised) still spreads over the planes');
});

test('planes: a far bubble is drawn where its plane puts it, at its plane\'s size, and a ray at what is seen pops it', () => {
  const { field, port, calls } = makeField();
  const { xr, xf } = makePresenter(port, { planes: true });
  const bs = [];
  for (let i = 0; i < 24; i++) bs.push(field.spawn(spec(treatSpec, 140 + (i % 8) * 140, 140 + Math.floor(i / 8) * 200)));
  xf.tick(1 / 72);
  const planes = new Set(bs.map((b) => xf.placeOf(b).plane));
  assert.ok(planes.size >= 4, `the births spread over the planes (${[...planes].join(' ')})`);
  const far = bs.filter((b) => xf.placeOf(b).plane > 0);
  assert.ok(far.length >= 8);
  for (const b of far) {
    const pl = xf.placeOf(b);
    assert.ok(pl.drawDepth > DEPTH.farM, 'behind the volume');
    // its direction: the flat angle times the plane's k; its size: its px times kS, never under the floor
    const a = pxToAngles(b.x, b.y, W, H, {});
    const want = new THREE.Vector3();
    const ce = Math.cos(a.el * pl.k);
    want.set(pl.drawDepth * ce * Math.sin(a.az * pl.k), pl.drawDepth * Math.sin(a.el * pl.k), -pl.drawDepth * ce * Math.cos(a.az * pl.k));
    assert.ok(pl.mesh.position.distanceTo(want) < 1e-6, 'drawn on its plane');
    assert.ok(Math.abs(angleOf(pl.unit, pl.drawDepth) - b.size * kRad * pl.kS) < 1e-9);
    assert.ok(b.size * kRad * pl.kS >= Math.min(b.size * kRad, 4.2 * D2R) - 1e-9, 'never smaller than a ray can take');
  }
  // a ray from beside the head at a far bubble's drawn centre pops it (the field's own pop) and nothing else
  xr.scene.updateMatrixWorld(true);
  const target = far.sort((p, q) => xf.placeOf(q).drawDepth - xf.placeOf(p).drawDepth)[0];
  const from = new THREE.Vector3(0.2, -0.25, -0.05);
  const at = xf.placeOf(target).mesh.getWorldPosition(new THREE.Vector3());
  const rc = new THREE.Raycaster(from, at.clone().sub(from).normalize(), 0, 100);
  const hit = rc.intersectObject(xf.target, true)[0];
  assert.ok(hit, 'the ray meets it at its own depth');
  assert.equal(xf.onRay(evt('down', hit, 2)), true);
  assert.equal(target.state, 'popped');
  assert.equal(calls.benign, 1, 'one pop');
  xf.onRay(evt('up', hit, 2));
  // and a ray at where its px WOULD be on plane 0 (off its drawn place) does not pop it
  const other = far.find((b) => b !== target && b.state === 'live' && xf.placeOf(b).k < 0.6);
  if (other) {
    xf.tick(1 / 72); xr.scene.updateMatrixWorld(true);
    const h0 = castAt(xr, xf, other.x, other.y);
    if (h0) xf.onRay(evt('down', h0, 3));
    assert.equal(other.state, 'live', 'the flat game\'s direction is not where a far bubble is');
  }
  xf.unmount();
});

test('planes: a bubble born over a far one shares its plane in front of it; ?off=planes keeps the one plane', async () => {
  const { PLANES } = await import('../engine/xr/field/volume.js');
  const { field, port } = makeField();
  const { xf } = makePresenter(port, { planes: true });
  let host = null;
  for (let i = 0; i < 20 && !host; i++) {
    const b = field.spawn(spec(treatSpec, 200 + i * 45, 300));
    xf.tick(1 / 72);
    if (xf.placeOf(b).plane > 0) host = b;
  }
  assert.ok(host, 'a far bubble came');
  const over = field.spawn(spec(treatSpec, host.x + 5, host.y + 5));
  xf.tick(1 / 72);
  assert.equal(xf.placeOf(over).plane, xf.placeOf(host).plane, 'the same plane');
  assert.ok(xf.placeOf(over).base <= xf.placeOf(host).drawDepth - PLANES.stackGapM + 1e-9, 'in front of it');
  xf.unmount();
  // switched off (the page's ?off=planes): every bubble on today's plane, as before wave 12
  const m2 = makeField();
  const { xf: x2 } = makePresenter(m2.port, { planes: false });
  const all = [];
  for (let i = 0; i < 24; i++) all.push(m2.field.spawn(spec(treatSpec, 140 + (i % 8) * 140, 140 + Math.floor(i / 8) * 200)));
  x2.tick(1 / 72);
  for (const b of all) { const pl = x2.placeOf(b); assert.equal(pl.plane, 0); assert.ok(pl.drawDepth <= DEPTH.farM + 1e-9); }
  x2.unmount();
});

test('a pooled living-canvas texture is uploaded as soon as a new bubble takes it, never showing the face of the bubble before', () => {
  const { field, port } = makeField();
  const { xf, lifeMap } = makePresenter(port);
  // forty living bubbles redrawing every frame keep the upload budget spent, as a busy field does
  const busy = [];
  for (let i = 0; i < 40; i++) {
    const o = field.spawn(spec(treatSpec, 60 + (i % 10) * 120, 80 + Math.floor(i / 10) * 150));
    lifeMap.set(o.body, { canvas: stubCanvas(128, 128), rev: 1, halo: false });
    busy.push(o);
  }
  const frame = () => { for (const o of busy) lifeMap.get(o.body).rev++; xf.tick(1 / 72); };
  frame();
  let reused = 0;
  for (let trial = 0; trial < 8; trial++) {
    const a = field.spawn(spec(treatSpec, 640, 660));
    const canvasA = stubCanvas(256, 256);
    lifeMap.set(a.body, { canvas: canvasA, rev: 1, halo: false });
    for (let i = 0; i < 3; i++) frame();
    const texA = xf.placeOf(a).mesh.material.uniforms.uMap.value;
    port.press(a, a.x, a.y);   // popped: its slot leaves and gives the texture back to the pool
    for (let i = 0; i < 40 + trial; i++) frame();
    // a newcomer with a canvas of the same size takes the pooled texture
    const b = field.spawn(spec(treatSpec, 640, 660));
    const canvasB = stubCanvas(256, 256);
    lifeMap.set(b.body, { canvas: canvasB, rev: 1, halo: false });
    const v0 = texA.version;
    frame();
    const texB = xf.placeOf(b).mesh.material.uniforms.uMap.value;
    if (texB === texA) reused++;
    assert.equal(texB.image, canvasB);
    assert.ok(texB.version > v0, `trial ${trial}: uploaded on the frame it is taken, whatever the upload budget`);
    port.press(b, b.x, b.y);
    for (let i = 0; i < 40; i++) frame();
  }
  assert.ok(reused >= 6, `the pooled texture is reused (${reused} of 8)`);
  xf.unmount();
});

// ---- lane DESCENT (2026-12-11): the ripple hits by angle from the head across the depth planes (a Quest 2 tester: the
// ripple "feels flat", it missed pops at other depths). rippleReachPx is the pure rule; the field asks the lent reach.
const { rippleReachPx } = await import('../game/xrField.js');
const { PLANES } = await import('../engine/xr/field/volume.js');
const { anglesToLocal } = await import('../engine/xr/field/shell.js');
const RW = 1280, RH = 720;
const rRpp = degPerPx(RW, RH) * Math.PI / 180;
const rHead = { x: 0, y: 0, z: 0 };
const rAt = (x, y, d, k = 1) => { const a = pxToAngles(x, y, RW, RH, {}); return anglesToLocal(a.az * k, a.el * k, d, {}); };

test('a bubble drawn where the ring is reaches it on every depth plane, though its field px is far away', () => {
  const centre = rAt(300, 200, SHELL.radiusM);
  for (const P of PLANES.far) {
    // the far-plane bubble whose drawn direction is the ripple centre's: its field px is that direction over k
    const a = pxToAngles(300, 200, RW, RH, {});
    const bx = RW / 2 + (a.az / P.k) / rRpp, by = RH / 2 - ((a.el / P.k) - SHELL.centreElevDeg * Math.PI / 180) / rRpp;
    const flat = Math.hypot(bx - 300, by - 200);
    const drawn = rAt(bx, by, P.d, P.k);
    const reach = rippleReachPx(centre, drawn, rHead, rRpp, 60, 60 * P.k);
    assert.ok(flat > 100, `plane d ${P.d}: the flat distance misses (${flat.toFixed(0)} px)`);
    assert.ok(reach < 1 + 30, `plane d ${P.d}: the angle reaches it (${reach.toFixed(1)} px)`);
  }
});

test('on plane 0 the reach is the flat distance (same direction scale), and depth along one direction changes nothing', () => {
  const centre = rAt(640, 360, SHELL.radiusM);
  const near = rippleReachPx(centre, rAt(700, 360, 1.3), rHead, rRpp, 40, 40);
  const far = rippleReachPx(centre, rAt(700, 360, 4.5), rHead, rRpp, 40, 40);
  assert.ok(Math.abs(near - far) < 1e-6, 'a sphere of directions: depth does not matter');
  assert.ok(Math.abs(near - 60) < 1.5, `about the flat 60 px (${near.toFixed(2)})`);
  assert.equal(rippleReachPx(centre, rHead, rHead, rRpp, 40, 40), null, 'a bubble at the head is not placed');
});

test('the field asks the lent reach in the ripple, its trigger check and the sonar, and the headset lends and takes it back', () => {
  const field = read('game/chaosField.js');
  assert.match(field, /setRippleReach\(fn\)/);
  for (const fn of ['function nearAny', 'function castRipple', 'function sonarAt']) {
    const body = field.slice(field.indexOf(fn), field.indexOf(fn) + 1600);
    assert.match(body, /reachOf\(b, x, y\)/, `${fn} uses the reach`);
  }
  const xf = read('game/xrField.js');
  assert.match(xf, /port\.setRippleReach\(rippleReachOf\)/);
  assert.match(xf, /port\.setRippleReach\(null\)/);
});
