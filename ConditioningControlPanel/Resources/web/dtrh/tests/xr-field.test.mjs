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
const { buildPlain, build, VARIANTS, buildBrittle } = await import('../game/variants.js');
const { createXrField, installXrField, FIELD_BUDGET } = await import('../game/xrField.js');
const { SHELL, degPerPx, pxToLocal, localToPx, pxToAngles, raySphere, pxToMetres } = await import('../engine/xr/field/shell.js');
const { topBubbleAt, pressTarget } = await import('../engine/xr/field/hit.js');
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
    lifeOf: (body) => lifeMap.get(body) || null, motion: () => 1, ...opts,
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
test('each live bubble is drawn where the field put it, facing the rig origin, sized by its px', () => {
  const { field, port } = makeField();
  const b = field.spawn(treatSpec());
  const { xr, xf } = makePresenter(port);
  xf.tick(1 / 72);
  const st = xf.stats();
  assert.equal(st.live, 1);
  assert.equal(st.visible, 1);
  const mesh = xf.root.children.find((o) => o.name === 'xr-bubble' && o.visible);
  const want = pxToLocal(b.x, b.y, 1280, 720, {});
  assert.ok(mesh.position.distanceTo(new THREE.Vector3(want.x, want.y, want.z)) < 1e-9);
  const n = new THREE.Vector3(0, 0, 1).applyEuler(mesh.rotation);
  const toOrigin = mesh.position.clone().negate().normalize();
  assert.ok(n.dot(toOrigin) > 0.9999, 'the quad faces the rig origin');
  assert.ok(Math.abs(mesh.scale.x - pxToMetres(b.size * 1.6, 1280, 720)) < 1e-9);
  assert.equal(xf.root.parent, xr.rigLocked, 'rig-locked: rides the fall, never follows the head');
  // the bubble moves in the field; the presenter follows the next frame
  b.x += 100; xf.tick(1 / 72);
  const want2 = pxToLocal(b.x, b.y, 1280, 720, {});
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
