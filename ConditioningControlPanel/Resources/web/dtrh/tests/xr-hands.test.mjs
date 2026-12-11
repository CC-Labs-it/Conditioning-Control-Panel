import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* The hands in the headset (VR wave 9, lane H): the buttons as edge events, the rate-limited haptics, the
 * Ripple on the grip and the lower face button through the right-click entry, the tick / thrum / thud that
 * follow the field's own reports, placeOf() for the sound and effects lanes, and the option picker stepping
 * engine/xr/switches.js. Proven with the vendored three.js (math and scene graph only), the real bubble field
 * over a small fake DOM, fake gamepads and a stub canvas. Nothing here can say how a button, a buzz or the
 * picker feels or reads inside a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');
const webRoot = path.join(here, '..', '..');
const threeUrl = pathToFileURL(path.join(here, '..', 'vendor', 'three', 'three.module.min.js')).href;
registerHooks({
  resolve(spec, ctx, next) {
    if (spec === 'three') return next(threeUrl, ctx);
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

const THREE = await import('three');
const { createChaosField, onChaosField } = await import('../game/chaosField.js');
const { buildPlain, build, VARIANTS } = await import('../game/variants.js');
const { createXrField, installXrField, placeOf, bubbleIdOf } = await import('../game/xrField.js');
const { pxToLocal } = await import('../engine/xr/field/shell.js');
const { BUTTON_INDEX, BUTTON_NAMES, STICK_AXES, createButtonEdges, stickOf, createStepper } = await import('../engine/xr/hands/input.js');
const { createHaptics, actuatorOf, HAPTIC_LIMIT } = await import('../engine/xr/hands/haptics.js');
const { createHandFeel, tickStrength, thrumStrength, FEEL_HAPTICS } = await import('../engine/xr/hands/handFeel.js');
const { createPicker } = await import('../engine/xr/hands/picker.js');
const { createHands } = await import('../engine/xr/hands/index.js');
const { sendRipple } = await import('../engine/xr/hands/ripple.js');
const kit = await import('../engine/xr/ui/index.js');
const switches = await import('../engine/xr/switches.js');

function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, filter: 'none', lineWidth: 1, letterSpacing: '0px',
    globalCompositeOperation: 'source-over', shadowColor: '', shadowBlur: 0, shadowOffsetY: 0, textAlign: 'left', textBaseline: 'top', lineCap: '', lineJoin: '',
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText() {}, drawImage() {}, clearRect() {}, stroke() {}, fill() {}, fillRect() {}, strokeRect() {}, setTransform() {}, setLineDash() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arc() {}, arcTo() {}, closePath() {}, clip() {},
    translate() {}, rotate() {}, quadraticCurveTo() {}, getImageData() { return { data: [0, 0, 0, 0] }; },
  };
  return { width: w, height: h, getContext: () => ctx };
}

/** A fake of the session contract with the wave 9 members: 'button', haptic (recorded) and hands. */
function fakeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set(), button: new Set() };
  const targets = [];
  const scene = new THREE.Scene();
  const rig = new THREE.Group();
  const rigLocked = new THREE.Group();
  const headLocked = new THREE.Group();
  const hands = { left: new THREE.Group(), right: new THREE.Group() };
  for (const h of Object.values(hands)) { h.visible = false; h.userData = { speed: 0, tracked: false, ray: null }; }
  rig.add(rigLocked, headLocked, hands.left, hands.right);
  scene.add(rig);
  const buzz = [];
  return {
    offered: true, presenting: false, rig, rigLocked, headLocked, scene, head: new THREE.PerspectiveCamera(), speedScale: 1, targets,
    hands, buzz,
    haptic(hand, v, ms) { buzz.push({ hand, v, ms }); return 1; },
    on(ev, fn) { const s = subs[ev]; if (!s) return () => {}; s.add(fn); return () => s.delete(fn); },
    emit(ev, arg) { if (ev === 'start') this.presenting = true; if (ev === 'end') this.presenting = false; for (const f of [...subs[ev]]) f(arg); },
    subs,
    addRayTarget(t) { targets.push(t); return () => { const i = targets.indexOf(t); if (i >= 0) targets.splice(i, 1); }; },
  };
}

function makeField(cb = {}) {
  const hud = new FakeEl('div');
  const fx = {
    setInk() {}, setTethers() {}, draw() {}, clear() {}, inResidue: () => false, vibePoint() {}, setVibe() {}, addBolt() {}, addSparkle() {},
    peek(out = {}) { out.bolts = []; out.residues = []; out.trail = []; out.sparkles = []; out.tethers = []; out.ink = []; out.beams = []; out.ambient = null; out.pal = {}; out.clock = 0; return out; },
    setDomPaint() {},
  };
  const field = createChaosField({
    hud, fx, canChannel: () => true,
    onBenignPopped: (...a) => { if (cb.benign) cb.benign(...a); }, onFreezeCaught() {}, onDefused() {},
    onDetonated() {}, onTreatExpired() {}, onChannelBroken() {},
    onDarterCaught() {}, onTeaseTouched() {}, onTeaseDenied() {}, onBrittleShattered() {}, onBoundEnraged() {},
  });
  let port = null;
  const off = onChaosField((p) => { port = p; });
  off();
  return { field, port };
}
const treatAt = (x, y) => { const s = buildPlain(0.2); s.spawnAt = { x, y }; s.motion = 'RoamBounce'; s.speedMult = 0; return s; };
const liveAt = (x, y) => { const s = build(VARIANTS.find((v) => v.id === 'spiral'), 0.2); s.spawnAt = { x, y }; s.speedMult = 0; return s; };

function makePresenter(port, xr = fakeXr()) {
  const xf = createXrField({
    THREE, xr, port, win: fakeWindow, createCanvas: stubCanvas,
    loadImage: (url, cb) => { const img = { complete: true, naturalWidth: 256, width: 256, height: 256, src: url }; if (cb) cb(true); return img; },
    lifeOf: () => null, motion: () => 1, planes: false,   // plane 0: these rays are cast through the flat mapping (wave 12)
  });
  xf.mount(xr.rigLocked);
  return { xr, xf };
}
/** A world ray from the rig origin through field px (x, y). */
function rayAt(xr, x, y) {
  xr.scene.updateMatrixWorld(true);
  const p = pxToLocal(x, y, 1280, 720, new THREE.Vector3());
  const o = new THREE.Vector3().setFromMatrixPosition(xr.rig.matrixWorld);
  const d = p.clone().normalize().transformDirection(xr.rig.matrixWorld);
  return new THREE.Ray(o, d);
}
function castAt(xr, xf, x, y) {
  const r = rayAt(xr, x, y);
  const rc = new THREE.Raycaster(r.origin, r.direction, 0, 100);
  return rc.intersectObject(xf.target, true)[0] || null;
}
const evt = (phase, hit, pointerId = 0, hand = null) => ({ phase, uv: null, point: hit ? hit.point.clone() : null, distance: hit ? hit.distance : null, pointerId, hand });

function gamepadLike(hand) {
  // the Quest Touch Plus layout from the WebXR input profiles registry (meta-quest-touch-plus.json)
  const ids = hand === 'left'
    ? ['xr-standard-trigger', 'xr-standard-squeeze', null, 'xr-standard-thumbstick', 'x-button', 'y-button', 'thumbrest', 'menu']
    : ['xr-standard-trigger', 'xr-standard-squeeze', null, 'xr-standard-thumbstick', 'a-button', 'b-button', 'thumbrest'];
  const pulses = [];
  return {
    ids, pulses, mapping: 'xr-standard',
    buttons: ids.map(() => ({ pressed: false, touched: false, value: 0 })),
    axes: [0, 0, 0, 0],
    hapticActuators: [{ pulse(v, ms) { pulses.push({ v, ms }); return Promise.resolve(true); } }],
    press(id, on) { this.buttons[ids.indexOf(id)].pressed = on; },
  };
}

// ---- 1. the mapping and the edges ----
test('the button names sit at the Quest Touch Plus xr-standard indices, X / Y reporting as a / b', () => {
  assert.deepEqual({ ...BUTTON_INDEX }, { grip: 1, stick: 3, a: 4, b: 5 });
  assert.deepEqual([...BUTTON_NAMES], ['grip', 'a', 'b', 'stick']);
  assert.deepEqual({ ...STICK_AXES }, { x: 2, y: 3 });
  const L = gamepadLike('left'), R = gamepadLike('right');
  assert.equal(L.ids[BUTTON_INDEX.grip], 'xr-standard-squeeze');
  assert.equal(L.ids[BUTTON_INDEX.stick], 'xr-standard-thumbstick');
  assert.equal(L.ids[BUTTON_INDEX.a], 'x-button');
  assert.equal(L.ids[BUTTON_INDEX.b], 'y-button');
  assert.equal(R.ids[BUTTON_INDEX.a], 'a-button');
  assert.equal(R.ids[BUTTON_INDEX.b], 'b-button');
  assert.ok(!BUTTON_NAMES.includes('trigger'), 'the trigger stays the select ray');
  R.axes = [0, 0, 0.5, -0.7];
  assert.deepEqual(stickOf(R), { x: 0.5, y: -0.7 });
  assert.deepEqual(stickOf({ axes: [0.2, 0.3] }), { x: 0.2, y: 0.3 }, 'two axes read as the stick');
});

test('a held button fires once on press and once on release, per hand', () => {
  const edges = createButtonEdges();
  const out = [];
  const L = gamepadLike('left'), R = gamepadLike('right');
  edges.poll('left', L, (e) => out.push(e));
  assert.equal(out.length, 0, 'nothing down, nothing said');
  L.press('xr-standard-squeeze', true);
  for (let i = 0; i < 30; i++) edges.poll('left', L, (e) => out.push(e));
  assert.deepEqual(out, [{ hand: 'left', name: 'grip', pressed: true }], 'thirty frames held is one press');
  L.press('x-button', true); R.press('b-button', true);
  edges.poll('left', L, (e) => out.push(e)); edges.poll('right', R, (e) => out.push(e));
  assert.deepEqual(out.slice(1), [{ hand: 'left', name: 'a', pressed: true }, { hand: 'right', name: 'b', pressed: true }]);
  L.press('xr-standard-squeeze', false);
  edges.poll('left', L, (e) => out.push(e)); edges.poll('left', L, (e) => out.push(e));
  assert.deepEqual(out.at(-1), { hand: 'left', name: 'grip', pressed: false });
  assert.equal(out.filter((e) => e.name === 'grip').length, 2);
  L.press('xr-standard-trigger', true);
  assert.equal(edges.poll('left', L, (e) => out.push(e)), 0, 'the trigger is not a button event');
  edges.forget('right');
  const before = out.length;
  edges.poll('right', R, (e) => out.push(e));
  assert.equal(out.length, before + 1, 'a forgotten hand seen with a button down reports it once');
});

test('a stepper gives one step a push, repeats while held, and re-arms only through the middle', () => {
  const s = createStepper({ delay: 0.4, repeat: 0.3 });
  assert.equal(s.step(0.9, 0.01), 1);
  assert.equal(s.step(0.9, 0.2), 0);
  assert.equal(s.step(0.9, 0.25), 1, 'repeat after the delay');
  assert.equal(s.step(0.45, 0.01), 0, 'between off and on: still held');
  assert.equal(s.step(0.1, 0.01), 0, 're-armed');
  assert.equal(s.step(-0.9, 0.01), -1);
});

// ---- 2. haptics ----
test('haptics: at most 25 a second per hand, a stronger pulse cuts in, 0 stops, both is two, off is silent', () => {
  let now = 1000;
  const L = gamepadLike('left'), R = gamepadLike('right');
  const acts = { left: actuatorOf(L), right: actuatorOf(R) };
  const h = createHaptics({ actuatorFor: (hand) => acts[hand], now: () => now });
  assert.equal(h.pulse('left', 0.4, 14), 1);
  now += 10;
  assert.equal(h.pulse('left', 0.3, 14), 0, 'a weaker pulse 10 ms later is dropped');
  assert.equal(h.pulse('left', 0.8, 14), 1, 'a stronger one while the first still plays wins');
  now += 30;
  assert.equal(h.pulse('left', 0.9, 14), 0, 'too close, and the last one has ended: dropped');
  assert.equal(h.pulse('right', 0.5, 20), 1, 'the other hand has its own budget');
  // a steady stream every 10 ms for two seconds never goes over 25 in any second
  L.pulses.length = 0;
  const stamps = [];
  for (let i = 0; i < 200; i++) { now += 10; if (h.pulse('left', 0.1 + (i % 10) * 0.09, 30)) stamps.push(now); }
  for (const t0 of stamps) assert.ok(stamps.filter((t) => t >= t0 && t < t0 + 1000).length <= HAPTIC_LIMIT.maxPerSecond);
  assert.ok(stamps.length >= 40, 'and still about 25 a second get through');
  assert.equal(L.pulses.length, stamps.length);
  // stop: intensity 0 ends a playing pulse, uncounted and unlimited
  now += 100; h.pulse('left', 0.5, 500);
  const n = L.pulses.length;
  now += 5; h.stop('left');
  assert.deepEqual(L.pulses.at(-1), { v: 0, ms: 1 });
  assert.equal(L.pulses.length, n + 1);
  now += 100;
  assert.equal(h.pulse('both', 0.45, 90), 2, 'both = left and right');
  assert.equal(h.pulse('nose', 0.5, 10), 0);
  const off = createHaptics({ actuatorFor: (hand) => acts[hand], now: () => now, enabled: false });
  assert.equal(off.pulse('both', 1, 100), 0, '?off=haptics: nothing');
  // clamps
  now += 100; L.pulses.length = 0;
  h.pulse('left', 7, 1e9);
  assert.deepEqual(L.pulses[0], { v: 1, ms: HAPTIC_LIMIT.maxMs });
});

test('the actuator: hapticActuators[0].pulse first, the standard vibrationActuator next, silence without either', () => {
  const calls = [];
  assert.equal(actuatorOf(null), null);
  assert.equal(actuatorOf({ buttons: [] }), null, 'no actuator: no call, no throw');
  actuatorOf({ hapticActuators: [{ pulse: (v, ms) => { calls.push(['h', v, ms]); } }] })(0.4, 14);
  actuatorOf({ hapticActuators: [], vibrationActuator: { pulse: (v, ms) => { calls.push(['vp', v, ms]); } } })(0.4, 14);
  actuatorOf({ vibrationActuator: { playEffect: (k, o) => { calls.push(['ve', k, o.duration, o.strongMagnitude]); return Promise.reject(new Error('no')); } } })(0.4, 14);
  assert.deepEqual(calls, [['h', 0.4, 14], ['vp', 0.4, 14], ['ve', 'dual-rumble', 14, 0.4]]);
});

// ---- 3. the Ripple ----
test('a grip or lower face press casts ONE ripple through the right-click entry at that ray\'s field point', () => {
  const { field, port } = makeField();
  field.spawn(treatAt(400, 300));
  const { xr, xf } = makePresenter(port);
  xf.tick(1 / 72);
  const seen = [];
  // chaosRun's own entry, in miniature: window capture, button 2, clientX / clientY (the field's px)
  const entry = (e) => { if (e.button !== 2) return; seen.push({ x: e.clientX, y: e.clientY, xr: e.dtrhXr }); field.castRipple(e.clientX, e.clientY, 160, 900); };
  fakeWindow.addEventListener('pointerdown', entry, true);
  try {
    const ray = rayAt(xr, 420, 310);
    assert.equal(xf.onButton({ hand: 'left', name: 'grip', pressed: true, pointerId: 0, ray }), true);
    assert.equal(seen.length, 1);
    assert.ok(Math.abs(seen[0].x - 420) < 0.5 && Math.abs(seen[0].y - 310) < 0.5, 'at the px where that ray meets the field');
    assert.equal(seen[0].xr.ray, ray, 'carrying the controller ray like every headset pointer event');
    assert.deepEqual(xr.buzz.at(-1), { hand: 'left', v: 0.6, ms: 60 }, 'the ripple buzzes the hand that cast it');
    // a release, the upper face button, the stick: no ripple
    xf.onButton({ hand: 'left', name: 'grip', pressed: false, pointerId: 0, ray });
    xf.onButton({ hand: 'left', name: 'b', pressed: true, pointerId: 0, ray });
    xf.onButton({ hand: 'left', name: 'stick', pressed: true, pointerId: 0, ray });
    assert.equal(seen.length, 1);
    // the lower face button of the other hand, its own ray
    const ray2 = rayAt(xr, 900, 500);
    xf.onButton({ hand: 'right', name: 'a', pressed: true, pointerId: 1, ray: ray2 });
    assert.equal(seen.length, 2);
    assert.ok(Math.abs(seen[1].x - 900) < 0.5 && Math.abs(seen[1].y - 500) < 0.5);
    assert.equal(xr.buzz.at(-1).hand, 'right');
    // a ripple no button cast (a toy, a biome) buzzes nobody once the cast's own waves are spent
    const n = xr.buzz.length;
    field.castRipple(600, 300, 160, 900); field.castRipple(600, 300, 160, 900);
    assert.equal(xr.buzz.length, n + 2, 'the skipping stone\'s two more waves');
    field.castRipple(600, 300, 160, 900);
    assert.equal(xr.buzz.length, n + 2, 'and no more');
    assert.equal(xf.ripplesSent, 2);
  } finally {
    fakeWindow.removeEventListener('pointerdown', entry, true);
    xf.unmount();
    field.dispose();
  }
});

test('the Ripple reaches the game by the same entry the right mouse button uses', () => {
  const run = read('game/chaosRun.js');
  const m = /function onPointerDownGlobal\(e\) \{([\s\S]*?)\n {2}\}/.exec(run);
  assert.ok(m, 'chaosRun still has the right-click entry');
  assert.match(m[1], /e\.button !== 2/);
  assert.match(m[1], /const x = e\.clientX, y = e\.clientY;/);
  assert.match(run, /window\.addEventListener\('pointerdown', onPointerDownGlobal, true\)/, 'a window capture listener');
  // the headset sends exactly that: a right-button pointerdown on window
  const got = [];
  const w = new EventTarget();
  w.addEventListener('pointerdown', (e) => got.push([e.button, e.clientX, e.clientY, e.dtrhRipple]), true);
  assert.equal(sendRipple(w, 12, 34, { pointerId: 1 }), true);
  assert.deepEqual(got, [[2, 12, 34, true]]);
  assert.equal(sendRipple(w, NaN, 3), false);
});

// ---- 4. tick, thrum, thud ----
test('a pop ticks the hand that made it, a hold thrums rising in the holding hand, a detonation thuds both', () => {
  const win = new EventTarget();
  const buzz = [];
  const xr = { haptic: (h, v, ms) => { buzz.push({ h, v: +v.toFixed(3), ms }); return h === 'both' ? 2 : 1; } };
  let hand = 'right', holder = 'left';
  const feel = createHandFeel({ xr, win, handAt: () => hand, holdHand: () => holder });
  const fire = (detail) => win.dispatchEvent(Object.assign(new Event('dtrh:feel'), { detail }));
  fire({ kind: 'pop', streak: 1, x: 10, y: 10 });
  assert.deepEqual(buzz.at(-1), { h: 'right', v: 0.4, ms: 14 });
  fire({ kind: 'pop', streak: 13, x: 10, y: 10 });
  assert.ok(buzz.at(-1).v > 0.4 && buzz.at(-1).v <= 0.55 + 1e-9, 'a little stronger on a streak');
  assert.equal(tickStrength(100), FEEL_HAPTICS.tick.base + FEEL_HAPTICS.tick.streakMax);
  hand = null;
  const n = buzz.length;
  fire({ kind: 'pop', streak: 2, x: 10, y: 10 });
  assert.equal(buzz.length, n, 'a pop no hand made (a chain, a toy far from both rays) buzzes nobody');
  // the hold
  fire({ kind: 'hold', phase: 'start', t: 0.18 });
  fire({ kind: 'hold', phase: 'progress', t: 0.5 });
  fire({ kind: 'hold', phase: 'progress', t: 0.9 });
  const th = buzz.slice(n);
  assert.deepEqual(th.map((b) => b.h), ['left', 'left', 'left']);
  assert.ok(th[0].v < th[1].v && th[1].v < th[2].v, 'rising with the hold');
  assert.ok(th.every((b) => b.ms > 100), 'each pulse outlasts the 100 ms between reports');
  assert.equal(thrumStrength(1), FEEL_HAPTICS.thrum.to);
  fire({ kind: 'hold', phase: 'end', t: 0.95, how: 'release' });
  assert.deepEqual(buzz.at(-1), { h: 'left', v: 0, ms: 1 }, 'the thrum stops on release');
  fire({ kind: 'detonate', x: 5, y: 5, strength: 1 });
  assert.deepEqual(buzz.at(-1), { h: 'both', v: FEEL_HAPTICS.thud.v, ms: FEEL_HAPTICS.thud.ms }, 'one soft thud in both hands');
  const m = buzz.length;
  fire({ kind: 'moment', event: 'combo' }); fire({ kind: 'tick', t: 1 }); fire({ kind: 'arrive' });
  assert.equal(buzz.length, m, 'nothing else buzzes');
  feel.dispose();
  fire({ kind: 'pop', streak: 1, x: 0, y: 0 });
  assert.equal(buzz.length, m, 'disposed: deaf');
});

test('the field says whose pop and whose hold it is: the pressing hand, else the ray nearest the pop', () => {
  let whose = 'unset';
  let xfRef = null;
  const { field, port } = makeField({ benign: (spec, x, y) => { whose = xfRef.handAt(x != null ? x : 0, y != null ? y : 0); } });
  const treat = field.spawn(treatAt(400, 300));
  const lv = field.spawn(liveAt(900, 400));
  const { xr, xf } = makePresenter(port);
  xfRef = xf;
  xf.tick(1 / 72);
  // a press with the left controller pops the treat: the pop is the left hand's
  assert.equal(xf.onRay(evt('down', castAt(xr, xf, treat.x, treat.y), 0, 'left')), true);
  assert.equal(whose, 'left');
  xf.onRay(evt('up', castAt(xr, xf, treat.x, treat.y), 0, 'left'));
  // a hold with the right controller: the hold is the right hand's
  xf.tick(1 / 72);
  assert.equal(xf.onRay(evt('down', castAt(xr, xf, lv.x, lv.y), 1, 'right')), true);
  assert.equal(xf.holdHand(), 'right');
  xf.onRay(evt('up', castAt(xr, xf, lv.x, lv.y), 1, 'right'));
  assert.equal(xf.holdHand(), null);
  // off any press: the hand whose ray meets the field nearest the pop (xr.hands, read each frame)
  xr.hands.left.userData = { tracked: true, ray: rayAt(xr, 200, 200), speed: 0 };
  xr.hands.right.userData = { tracked: true, ray: rayAt(xr, 1000, 600), speed: 0 };
  xf.tick(1 / 72);
  assert.equal(xf.handAt(210, 190), 'left');
  assert.equal(xf.handAt(990, 610), 'right');
  assert.equal(xf.handAt(640, 30), null, 'far from both rays: nobody');
  xf.unmount();
  field.dispose();
});

// ---- 5. placeOf ----
test('placeOf answers a drawn bubble\'s place in rig space by id, by bubble or by px, read-only, null otherwise', () => {
  const { field, port } = makeField();
  const b = field.spawn(treatAt(500, 260));
  const xr = fakeXr();
  xr.rig.position.set(3, -2, 40);   // the fall moved the rig: rig space is not world space
  xr.rig.rotation.y = 0.7;
  const { xf } = makePresenter(port, xr);
  xf.tick(1 / 72);
  assert.equal(placeOf(9999), null);
  const id = bubbleIdOf(b);
  assert.equal(bubbleIdOf(b), id, 'stable');
  const byId = placeOf(id), byObj = placeOf(b), byPx = placeOf({ x: b.x + 3, y: b.y - 2 });
  xr.scene.updateMatrixWorld(true);
  const mesh = xf.placeOf(b).mesh;
  const want = mesh.getWorldPosition(new THREE.Vector3()).applyMatrix4(new THREE.Matrix4().copy(xr.rig.matrixWorld).invert());
  for (const p of [byId, byObj, byPx]) {
    assert.ok(p && Math.hypot(p.x - want.x, p.y - want.y, p.z - want.z) < 1e-6, 'the bubble in rig space');
  }
  byId.x += 5;
  assert.ok(Math.abs(placeOf(id).x - want.x) < 1e-6, 'a copy: changing it moves nothing');
  assert.equal(placeOf({ x: 1200, y: 700 }), null, 'no bubble there');
  xf.unmount();
  assert.equal(placeOf(id), null, 'no presenter: null');
  field.dispose();
});

// ---- 6. the picker ----
function pickerRig() {
  const xr = fakeXr();
  xr.head.position.set(0, 0, 0);
  return xr;
}
test('the picker lists what the lanes registered and steps it through switches.js, the stick owning it while open', () => {
  switches._reset('');
  switches.option('demo-near', ['stream', 'drift', 'rush']);
  switches.option('demo-card', ['glass', 'gilt', 'block']);
  const heard = [];
  switches.onOption('demo-card', (v) => heard.push(v));
  const xr = pickerRig();
  const pk = createPicker({ THREE, xr, kit, switches, createCanvas: stubCanvas });
  assert.equal(pk.panel(), null, 'nothing built before the first open');
  assert.equal(pk.toggle('right'), true);
  const panel = pk.panel();
  assert.equal(panel.mesh.parent, xr.rigLocked, 'in the cockpit');
  assert.ok(panel.mesh.position.z < -0.5 && panel.mesh.position.y < 0, 'in front, a little low');
  assert.equal(xr.targets.length, 1, 'rows answer a ray too');
  assert.deepEqual(pk.rows().map((r) => r.text), ['demo-near', 'demo-card']);
  assert.match(pk.rows()[0].sub, /stream/);
  // fades in over 300 ms, never at once
  pk.tick(0.1, 0); assert.ok(pk.alpha > 0 && pk.alpha < 1);
  pk.tick(0.25, 400); assert.equal(pk.alpha, 1);
  // down moves the highlight, right steps that option
  pk.stick('right', 0, 0.9, 0.016);
  assert.equal(pk.highlight, 1);
  pk.stick('right', 0, 0, 0.016);
  pk.stick('right', 0.9, 0, 0.016);
  assert.equal(switches.optionValue('demo-card'), 'gilt');
  assert.deepEqual(heard, ['gilt'], 'listeners told');
  assert.match(pk.rows()[1].sub, /gilt/);
  pk.stick('right', 0, 0, 0.016);
  pk.stick('right', -0.9, 0, 0.016);
  assert.equal(switches.optionValue('demo-card'), 'glass', 'left steps back');
  pk.stick('left', 0.9, 0, 0.016);
  assert.equal(switches.optionValue('demo-card'), 'glass', 'the other hand\'s stick does nothing');
  // up wraps the highlight
  pk.stick('right', 0, 0, 0.016); pk.stick('right', 0, -0.9, 0.016);
  assert.equal(pk.highlight, 0);
  // a trigger on a row picks it and steps it
  panel.widgets.find((w) => w.kind === 'list').props.onPick(0);
  assert.equal(switches.optionValue('demo-near'), 'drift');
  assert.equal(pk.toggle('right'), false, 'the stick again closes it');
  assert.equal(xr.targets.length, 0);
  pk.tick(0.1, 500); assert.ok(pk.alpha < 1 && pk.alpha > 0, 'and it fades out');
  pk.tick(0.3, 900); assert.equal(pk.alpha, 0);
  pk.stick('right', 0.9, 0, 0.016);
  assert.equal(switches.optionValue('demo-card'), 'glass', 'closed: the stick steps nothing');
  pk.dispose();
  assert.equal(xr.rigLocked.children.length, 0, 'freed');
  switches._reset('');
});

test('with nothing registered the picker says so', () => {
  switches._reset('');
  const pk = createPicker({ THREE, xr: pickerRig(), kit, switches, createCanvas: stubCanvas });
  pk.open('left');
  assert.equal(pk.rows().length, 1);
  assert.match(pk.rows()[0].text, /nothing/);
  pk.dispose();
});

// ---- 6b. the fall speed slider row (wave 9b) ----
/** A canvas that records each fillRect with the colours of the fill in force (a gradient reports its stops). */
function recordingCanvas(w, h) {
  const c = stubCanvas(w, h);
  const ctx = c.getContext();
  const rects = [];
  ctx.createLinearGradient = () => { const g = { stops: [], addColorStop(o, col) { g.stops.push(col); } }; return g; };
  ctx.fillRect = function (x, y, rw, rh) { const f = this.fillStyle; rects.push({ x, y, w: rw, h: rh, colors: typeof f === 'string' ? [f] : (f && f.stops) || [] }); };
  c.rects = rects;
  return c;
}
const SPEED = { min: 0.5, max: 4, step: 0.25, fallback: 2, label: 'fall speed' };

test('the picker shows a slider first as a bar with its number, and the stick moves it a stop at a time', () => {
  switches._reset('');
  switches.option('demo-near', ['stream', 'drift', 'rush']);
  switches.range('speed', SPEED);
  const heard = [];
  switches.onRange('speed', (v) => heard.push(v));
  const xr = pickerRig();
  const canvases = [];
  const pk = createPicker({ THREE, xr, kit, switches, createCanvas: (w, h) => { const c = recordingCanvas(w, h); canvases.push(c); return c; } });
  pk.open('right');
  assert.deepEqual(pk.rows().map((r) => r.text), ['fall speed', 'demo-near'], 'the slider row comes first, under its label');
  assert.match(pk.rows()[0].sub, /2\.00/);
  assert.equal(pk.highlight, 0);
  assert.deepEqual(pk.bars(), [{ row: 0, name: 'speed', value: 2, frac: (2 - 0.5) / 3.5, hot: true }]);
  assert.equal(xr.rigLocked.children.length, 1, 'still the one card: the bar is painted into its canvas, no new mesh');
  // right: one stop up, live (listeners told at once); left: back down
  pk.stick('right', 0.9, 0, 0.016);
  assert.equal(switches.rangeValue('speed'), 2.25);
  assert.match(pk.rows()[0].sub, /2\.25/);
  pk.stick('right', 0, 0, 0.016); pk.stick('right', -0.9, 0, 0.016); pk.stick('right', 0, 0, 0.016);
  assert.equal(switches.rangeValue('speed'), 2);
  assert.deepEqual(heard, [2.25, 2]);
  // held right walks the whole range in its stops and stops at the top
  let steps = 0, last = switches.rangeValue('speed');
  for (let i = 0; i < 400; i++) {
    pk.stick('right', 0.9, 0, 0.05);
    const v = switches.rangeValue('speed');
    if (v !== last) { steps++; assert.ok(Math.abs(v - last - 0.25) < 1e-9, `one stop (${last} -> ${v})`); last = v; }
  }
  assert.equal(last, 4);
  assert.equal(steps, 8, 'from 2 to 4 in eight quarter stops');
  pk.stick('right', 0, 0, 0.016);
  assert.equal(pk.bars()[0].frac, 1);
  // the option row under it still cycles its choices
  pk.stick('right', 0, 0.9, 0.016); pk.stick('right', 0, 0, 0.016);
  assert.equal(pk.highlight, 1);
  assert.equal(pk.bars()[0].hot, false);
  pk.stick('right', 0.9, 0, 0.016);
  assert.equal(switches.optionValue('demo-near'), 'drift');
  assert.equal(switches.rangeValue('speed'), 4, 'the slider stays put while another row is stepped');
  // a trigger on the slider row only highlights it
  pk.panel().widgets.find((w) => w.kind === 'list').props.onPick(0);
  assert.equal(pk.highlight, 0);
  assert.equal(switches.rangeValue('speed'), 4);
  // a ray on the bar reaches the slider row under it (the painted bars are invisible to rays)
  const panel = pk.panel();
  const bar = panel.widgets.find((w) => w.kind === 'paint');
  const hit = panel.widgetAt({ x: (bar.x + bar.w - 60) / panel.width, y: 1 - (bar.y + 40) / panel.height });
  assert.equal(hit && hit.widget.kind, 'list');
  assert.equal(hit.row, 0);
  pk.dispose();
  switches._reset('');
});

test('the top quarter of the bar is warm and the rest cool, without a word of warning', () => {
  switches._reset('');
  switches.range('speed', SPEED);
  const canvases = [];
  const make = () => createPicker({ THREE, xr: pickerRig(), kit, switches,
    createCanvas: (w, h) => { const c = recordingCanvas(w, h); canvases.push(c); return c; } });
  const warm = (c) => c.colors.some((x) => /^#ff9a3d|^#ff5a28|^rgba\(255, 140, 60/.test(x));
  const cool = (c) => c.colors.some((x) => /^#7ae0ff|^#b0f0ff/.test(x));
  // low: the fill is cool only, the empty warm end of the track still shows
  switches.setRange('speed', 1);
  let pk = make(); pk.open('right'); pk.tick(0.4, 0);
  let rects = canvases.at(-1).rects;
  const trackWarm = rects.filter((r) => warm(r) && !r.colors.includes('#ff9a3d'));
  assert.equal(trackWarm.length, 1, 'the warm end of the empty track');
  const fills = rects.filter((r) => cool(r));
  assert.equal(fills.length, 1);
  const x0 = fills[0].x;
  const x1 = trackWarm[0].x + trackWarm[0].w;
  assert.ok(Math.abs((trackWarm[0].x - x0) / (x1 - x0) - 0.75) < 1e-6, 'it starts three quarters along');
  assert.ok(Math.abs(fills[0].w / (x1 - x0) - (1 - 0.5) / 3.5) < 1e-6, 'the cool fill ends at the value');
  assert.ok(!rects.some((r) => r.colors.includes('#ff9a3d')), 'no warm fill below the top quarter');
  pk.dispose();
  // high: the fill runs cool to three quarters, warm past it
  switches.setRange('speed', 3.75);
  pk = make(); pk.open('right'); pk.tick(0.4, 0);
  rects = canvases.at(-1).rects;
  const warmFill = rects.filter((r) => r.colors.includes('#ff9a3d'));
  assert.equal(warmFill.length, 1);
  const coolFill = rects.find((r) => cool(r));
  assert.ok(Math.abs(coolFill.x + coolFill.w - warmFill[0].x) < 1e-6, 'the warm fill takes over where the cool ends');
  const texts = pk.rows().flatMap((r) => [r.text, r.sub]).join(' ');
  assert.doesNotMatch(texts, /sick|warn|careful|comfort|fast|danger/i, 'no words of warning');
  pk.dispose();
  switches._reset('');
});

// ---- 7. the session's hands core ----
function handsRig({ search = '' } = {}) {
  switches._reset(search);
  const xr = fakeXr();
  const grips = [new THREE.Group(), new THREE.Group()];
  for (const g of grips) g.visible = false;
  const renderer = { xr: { getControllerGrip: (i) => grips[i] } };
  const L = gamepadLike('left'), R = gamepadLike('right');
  const pointers = [
    { i: 0, connected: true, hand: 'left', src: { gamepad: L }, ray: new THREE.Ray() },
    { i: 1, connected: true, hand: 'right', src: { gamepad: R }, ray: new THREE.Ray() },
  ];
  const events = [];
  let now = 0;
  const core = createHands({ THREE, renderer, xr, pointers, kit, switches, createCanvas: stubCanvas, now: () => now,
    emit: (e) => events.push({ ...e }) });
  return { xr, grips, L, R, pointers, events, core, tick: (ms) => { now += ms; } };
}

test('the hands core: edges with the ray, the stick opens the picker and claims the sticks, grip poses with speed', () => {
  const { xr, grips, L, R, pointers, events, core, tick } = handsRig();
  switches.option('demo-x', ['one', 'two']);
  L.press('xr-standard-squeeze', true);
  core.poll(0.011); core.poll(0.011);
  assert.equal(events.length, 1);
  assert.equal(events[0].hand, 'left'); assert.equal(events[0].name, 'grip'); assert.equal(events[0].pressed, true);
  assert.equal(events[0].ray, pointers[0].ray); assert.equal(events[0].pointerId, 0);
  assert.equal(core.stickClaimed(), false);
  R.press('xr-standard-thumbstick', true); core.poll(0.011);
  assert.equal(events.at(-1).name, 'stick');
  assert.equal(core.stickClaimed(), true, 'a stick press opens the picker');
  R.press('xr-standard-thumbstick', false); core.poll(0.011);
  R.axes = [0, 0, 0.9, 0]; core.poll(0.011);
  assert.equal(switches.optionValue('demo-x'), 'two', 'the opener\'s stick steps it');
  R.axes = [0, 0, 0, 0];
  R.press('xr-standard-thumbstick', true); core.poll(0.011);
  assert.equal(core.stickClaimed(), false, 'pressed again: closed');
  // grip poses
  core.track(0.011, 0);
  assert.equal(xr.hands.left.visible, false, 'untracked: hidden');
  grips[0].visible = true; grips[0].position.set(0.2, -0.3, -0.4);
  core.track(0.011, 11);
  assert.equal(xr.hands.left.visible, true);
  assert.ok(xr.hands.left.position.distanceTo(grips[0].position) < 1e-12);
  assert.equal(xr.hands.left.userData.ray, pointers[0].ray);
  for (let i = 0; i < 40; i++) { grips[0].position.x += 0.02; core.track(0.01, 20 + i * 10); }
  assert.ok(Math.abs(xr.hands.left.userData.speed - 2) < 0.05, `about 2 m/s (got ${xr.hands.left.userData.speed})`);
  grips[0].visible = false; core.track(0.01, 500);
  assert.equal(xr.hands.left.visible, false);
  assert.equal(xr.hands.left.position.length(), 0, 'at the origin while untracked');
  assert.equal(xr.hands.left.userData.speed, 0);
  // haptics through the core
  tick(100);
  assert.equal(core.haptic('right', 0.4, 14), 1);
  assert.deepEqual(R.pulses.at(-1), { v: 0.4, ms: 14 });
  // session end frees everything
  core.poll(0.011);   // re-open the picker
  R.press('xr-standard-thumbstick', false); core.poll(0.011);
  R.press('xr-standard-thumbstick', true); core.poll(0.011);
  assert.equal(core.stickClaimed(), true);
  grips[1].visible = true; core.track(0.01, 600);
  core.end();
  assert.equal(core.stickClaimed(), false);
  assert.equal(core.picker.panel(), null, 'the picker panel is freed');
  assert.equal(xr.rigLocked.children.length, 0);
  assert.equal(xr.hands.right.visible, false);
  assert.equal(xr.targets.length, 0);
  switches._reset('');
});

test('?off=haptics silences every buzz the core would send', () => {
  const { R, core, tick } = handsRig({ search: '?off=haptics' });
  tick(100);
  assert.equal(core.haptic('both', 1, 50), 0);
  assert.equal(R.pulses.length, 0);
  switches._reset('');
});

test('installXrField wires the button event and the hands\' feel on start and lets both go on end', () => {
  const { field, port } = makeField();
  const xr = fakeXr();
  const inst = installXrField({ THREE, xr, onField: (fn) => { fn(port); return () => {}; }, win: fakeWindow, createCanvas: stubCanvas,
    loadImage: (u, cb) => { if (cb) cb(true); return { complete: true, naturalWidth: 1, width: 1, height: 1 }; }, lifeOf: () => null, motion: () => 1 });
  assert.equal(xr.subs.button.size, 0);
  xr.emit('start');
  assert.equal(xr.subs.button.size, 1);
  assert.ok(inst.feel(), 'the feel listens while presenting');
  xr.emit('end');
  assert.equal(xr.subs.button.size, 0);
  assert.equal(inst.feel(), null);
  inst.dispose();
  field.dispose();
});

// ---- 8. the contract and rule zero ----
test('session.js only gains members: the wave 1 contract stands and haptic, hands and the button event are added', async () => {
  const { xr } = await import('../engine/xr/session.js');
  for (const k of ['offered', 'presenting', 'on', 'head', 'rig', 'headLocked', 'rigLocked', 'addRayTarget', 'speedScale']) assert.ok(k in xr, k);
  assert.equal(typeof xr.haptic, 'function');
  assert.equal(xr.haptic('both', 1, 10), 0, 'no session: nothing');
  assert.equal(xr.hands.left.parent, xr.rig);
  assert.equal(xr.hands.right.parent, xr.rig);
  assert.equal(xr.hands.left.visible, false);
  assert.equal(xr.hands.left.userData.speed, 0);
  let heard = 0;
  const off = xr.on('button', () => { heard++; });
  assert.equal(typeof off, 'function');
  off();
  const src = read('engine/xr/session.js');
  assert.match(src, /const listeners = \{ start: new Set\(\), end: new Set\(\), frame: new Set\(\), button: new Set\(\) \};/);
  assert.match(src, /const claimed = handsCore\.stickClaimed\(\);/, 'the speed stick stands aside while the picker is open');
  assert.match(src, /if \(claimed\) \{[\s\S]*?st\.t = Infinity;[\s\S]*?continue;/);
});

// ---- 8b. the fall speed: slider, ease, default (wave 9b) ----
test('the fall speed eases to every new value over more than 400 ms, without overshoot, and a new aim mid-way carries on', async () => {
  const { createSpeedEase } = await import('../engine/xr/session.js');
  const e = createSpeedEase(2);
  assert.equal(e.step(0.011), 2, 'at rest: nothing moves');
  e.aim(3);
  const at = (secs) => { let v = e.value; const n = Math.round(secs / 0.011); for (let i = 0; i < n; i++) v = e.step(0.011); return v; };
  const v01 = at(0.1);
  assert.ok(v01 - 2 < 0.25, `a quarter at most after 0.1 s (${v01.toFixed(3)})`);
  const v04 = at(0.3);
  assert.ok(v04 - 2 < 0.9 && v04 - 2 > 0.4, `still on the way after 0.4 s (${v04.toFixed(3)})`);
  let prev = e.value, max = prev;
  for (let i = 0; i < 200; i++) { const v = e.step(0.011); assert.ok(v >= prev - 1e-12, 'never turns back'); prev = v; max = Math.max(max, v); }
  assert.equal(e.value, 3, 'lands exactly on it');
  assert.ok(max <= 3, 'no overshoot');
  // a long frame cannot jump it either: the solution is exact for any step
  e.aim(1); const big = e.step(0.05);
  assert.ok(big > 1.9, `one 50 ms frame moves it a little (${big.toFixed(3)})`);
  // a new aim mid-way: the value carries on from where it is, with no step in it
  e.snap(2); e.aim(3); at(0.2);
  const before = e.value;
  e.aim(2.5);
  const after = e.step(0.011);
  assert.ok(Math.abs(after - before) < 0.05, `no jump when the aim changes (${before.toFixed(3)} -> ${after.toFixed(3)})`);
  e.snap(4); assert.equal(e.value, 4); assert.equal(e.moving, false);
});

test('the default fall is 1.5, the slider\'s saved value or ?opt=speed: comes next, and the ?speed= knob beats everything', async () => {
  const { readKnobs } = await import('../engine/xr/session.js');
  switches._reset('');
  assert.equal(readKnobs('').speed, 1.5, 'never touched: 1.5 (wave 10; was 2, before that 2.5)');
  assert.equal(readKnobs('').speedFromUrl, false);
  assert.equal(switches.listRanges()[0].label, 'fall speed', 'reading the knobs registers the slider');
  assert.equal(switches.listRanges()[0].stops, 23, 'half to six times (wave 12; was half to four, 15 stops)');
  switches.setRange('speed', 1.25);
  assert.equal(readKnobs('').speed, 1.25, 'the slider\'s value');
  assert.equal(readKnobs('?speed=3.5').speed, 3.5, 'the debug knob wins');
  assert.equal(readKnobs('?speed=3.5').speedFromUrl, true);
  switches._reset('?opt=speed:1.5');
  assert.equal(readKnobs('?opt=speed:1.5').speed, 1.5);
  switches._reset('');
});

test('the session wires it: a session starts at the saved value, the slider and the closed-panel stick both ease the fall and save', async () => {
  const S = await import('../engine/xr/session.js');
  const store = new Map();
  const hadLs = Object.getOwnPropertyDescriptor(globalThis, 'localStorage');
  Object.defineProperty(globalThis, 'localStorage', { configurable: true, writable: true, value: {
    getItem: (k) => (store.has(k) ? store.get(k) : null), setItem: (k, v) => { store.set(k, String(v)); }, removeItem: (k) => { store.delete(k); } } });
  store.set('dtrh.xr.ranges.v1', JSON.stringify({ speed: 1.5 }));
  switches._reset('', { reload: true });
  fakeWindow.requestAnimationFrame = () => 1;
  fakeWindow.cancelAnimationFrame = () => {};
  const knobs = S.readKnobs('');
  const dbg = S.installDebug(knobs);
  clearInterval(dbg._timer);
  assert.equal(S.xr.speedScale, 1.5, 'the page starts on the saved slider value');
  const rl = {};
  let session = null;
  const renderer = { xr: {
    enabled: false, getController: () => new THREE.Group(), getControllerGrip: () => { const g = new THREE.Group(); g.visible = false; return g; },
    getSession: () => session, setReferenceSpaceType() {}, setSession() {}, updateCamera() {},
    addEventListener(t, f) { rl[t] = f; }, removeEventListener(t) { delete rl[t]; },
  } };
  const nav = { opts: null, mount(rig, opts) { this.opts = rig ? opts : null; } };
  const core = S.installXR({ renderer, scene: new THREE.Scene(), camera: new THREE.PerspectiveCamera(), nav, canvas: new FakeEl('canvas'), dbg, knobs });
  try {
    const gp = { axes: [0, 0, 0, 0], buttons: [] };
    session = { inputSources: [{ handedness: 'right', gamepad: gp }] };
    let t = 0;
    const frames = (secs) => { const n = Math.round(secs / 0.011); for (let i = 0; i < n; i++) { t += 11; core.beginFrame(t, 0.011); } };
    rl.sessionstart();
    assert.equal(S.xr.speedScale, 1.5);
    assert.equal(nav.opts.speedScale(), 1.5, 'the fall reads the live number');
    // the slider (the picker calls stepRange / setRange): eased, never a jump
    switches.setRange('speed', 2.5);
    assert.equal(S.xr.speedScale, 1.5, 'nothing jumps at the change');
    frames(0.1);
    assert.ok(S.xr.speedScale > 1.5 && S.xr.speedScale < 1.75, `0.1 s in: under a quarter of the way (${S.xr.speedScale})`);
    frames(0.3);
    assert.ok(S.xr.speedScale < 2.4, `0.4 s in: still easing (${S.xr.speedScale})`);
    frames(1.2);
    assert.equal(S.xr.speedScale, 2.5);
    assert.equal(typeof nav.opts.speedScale(), 'number');
    assert.deepEqual(JSON.parse(store.get('dtrh.xr.ranges.v1')), { speed: 2.5 });
    // the thumbstick with the panel closed: forward is one 15 % step, eased, and it writes the same saved value
    gp.axes[3] = -0.9;
    frames(0.011);
    gp.axes[3] = 0;
    frames(0.011);
    const stepped = S.clampSpeed(2.5 * 1.15);
    assert.ok(Math.abs(stepped - 2.875) < 0.006);
    assert.equal(switches.rangeValue('speed'), stepped);
    assert.deepEqual(JSON.parse(store.get('dtrh.xr.ranges.v1')), { speed: stepped }, 'saved');
    assert.ok(S.xr.speedScale < 2.6, `eased, not jumped (${S.xr.speedScale})`);
    frames(1.5);
    assert.equal(S.xr.speedScale, stepped);
    assert.equal(dbg.speedTarget, stepped);
    // a new session starts on the saved value at once (under the entry fade)
    rl.sessionend();
    switches.setRange('speed', 1);
    rl.sessionstart();
    assert.equal(S.xr.speedScale, 1, 'the new session starts on the slider value, not easing from the last one');
    rl.sessionend();
  } finally {
    core.dispose();
    delete fakeWindow.requestAnimationFrame; delete fakeWindow.cancelAnimationFrame;
    if (hadLs) Object.defineProperty(globalThis, 'localStorage', hadLs); else delete globalThis.localStorage;
    switches._reset('');
  }
});

test('inside the desktop app none of the hands code is imported', () => {
  // session.js is reached only through scene.js's dynamic import behind !bridge.isHosted, and xrField.js only
  // through chaosField.js's dynamic import behind isHosted: the hands modules have no other door
  const scene = read('engine/scene.js');
  assert.match(scene, /if \(!bridge\.isHosted\) \{[\s\S]{0,200}import\('\.\/xr\/session\.js'\)/);
  assert.match(read('game/chaosField.js'), /if \(isHosted \|\| headsetFieldLoad\) return;\s*headsetFieldLoad = import\('\.\/xrField\.js'\)/);
  const roots = ['engine', 'game', 'shared', 'webhost'];
  const files = [];
  const walk = (dir) => { for (const e of fs.readdirSync(path.join(here, '..', dir), { withFileTypes: true })) {
    const rel = `${dir}/${e.name}`;
    if (e.isDirectory()) walk(rel); else if (e.name.endsWith('.js')) files.push(rel);
  } };
  for (const r of roots) walk(r);
  files.push('boot.js', 'bridge.js');
  const importers = files.filter((f) => /from '[^']*hands\/|import\('[^']*hands\//.test(read(f)));
  assert.deepEqual(importers.sort(), ['engine/xr/session.js', 'game/xrField.js'], 'only the two headset-only modules open the hands folder');
  for (const f of files) {
    if (f === 'engine/scene.js' || f.startsWith('engine/xr/')) continue;
    assert.doesNotMatch(read(f), /^import [^;]*xr\/session\.js/m, `${f} has no static import of the session`);
  }
  assert.doesNotMatch(read('game/chaosField.js'), /^import [^;]*xrField/m);
});
