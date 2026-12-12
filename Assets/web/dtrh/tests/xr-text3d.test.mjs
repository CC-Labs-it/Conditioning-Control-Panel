import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* Text with a body (VR wave 9b, lane T): engine/xr/text/text3d.js gives the payload's bouncing phrase
 * (game/xrPayload.js) and the field's bouncing logos (game/xrField.js) a body in one of the looks of option `text`
 * (plaque, stack, flat), a slow depth of their own and a tumble on a damped spring; family `text3d`. Proven with
 * the vendored three.js (scene graph and math only, no renderer), a fake session and stub canvases. Nothing here
 * can say how thick a word reads in stereo or whether the tumble feels calm inside a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.join(here, '..', '..');
const threeUrl = pathToFileURL(path.join(here, '..', '..', 'vendor', 'three', 'three.module.min.js')).href;
registerHooks({
  resolve(spec, ctx, next) {
    if (spec === 'three') return next(threeUrl, ctx);
    if (spec.startsWith('/dtrh/')) return next(pathToFileURL(path.join(webRoot, spec)).href, ctx);
    return next(spec, ctx);
  },
});
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');

const store = new Map();
globalThis.localStorage = { getItem: (k) => (store.has(k) ? store.get(k) : null), setItem: (k, v) => store.set(k, String(v)), removeItem: (k) => store.delete(k) };
const fakeWindow = new EventTarget();
Object.assign(fakeWindow, { innerWidth: 1280, innerHeight: 720 });
globalThis.window = fakeWindow;
globalThis.requestAnimationFrame = () => 0;
globalThis.cancelAnimationFrame = () => {};

const THREE = await import('three');
const sw = await import('../engine/xr/switches.js');
const T3 = await import('../engine/xr/text/text3d.js');
const { createXrPayload, LAYOUT } = await import('../game/xrPayload.js');
const kit = await import('../engine/xr/ui/index.js');
const D2R = Math.PI / 180;

function fresh(search = '') { sw._reset(search); T3._resetText3d(); store.clear(); }

function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, letterSpacing: '0px', textAlign: 'left', textBaseline: 'alphabetic',
    measureText(s) {
      const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]);
      const width = String(s).length * px * 0.6;
      return { width, actualBoundingBoxLeft: width / 2, actualBoundingBoxRight: width / 2, actualBoundingBoxAscent: 0.36 * px, actualBoundingBoxDescent: 0.36 * px };
    },
    fillText() {}, drawImage() {}, stroke() {}, fill() {}, clearRect() {}, fillRect() {}, strokeRect() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, arc() {}, closePath() {}, clip() {}, translate() {}, rotate() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
function fakeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const rig = new THREE.Group(), head = new THREE.Group(), headLocked = new THREE.Group(), rigLocked = new THREE.Group();
  rig.add(head, headLocked, rigLocked);
  return { offered: true, presenting: false, rig, head, headLocked, rigLocked,
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); }, emit(ev, a) { for (const f of [...subs[ev]]) f(a); }, addRayTarget() { return () => {}; } };
}
function payload() {
  const c = { t: 1000, now: () => c.t };
  const xr = fakeXr();
  const p = createXrPayload({ THREE, kit, xr, now: c.now, loadImage: (u, done) => done(null), createCanvas: stubCanvas,
    fieldFactory: (canvas) => ({ canvas, gl: null, render() {} }), motion: () => 'full', accent: '#ff69b4' });
  const run = (ms, hz = 72) => { const dt = 1000 / hz; for (let t = 0; t < ms; t += dt) { c.t += dt; p.tick(dt / 1000); } };
  return { p, xr, c, run };
}
const named = (root, name) => { const out = []; root.traverse((o) => { if (o.name === name) out.push(o); }); return out; };

// ---- the body builder ----
test('a plaque is the cards\' solid slab with the words in front: solid first, the face last, sides and a back', () => {
  const a = T3.bodyArrays('plaque');
  const n = a.position.length / 3;
  assert.equal(a.anchor.length, n * 2); assert.equal(a.layer.length, n); assert.equal(a.shade.length, n);
  for (const i of a.index) assert.ok(i >= 0 && i < n);
  const C = T3.TEXT3D.plaque;
  const zs = []; for (let i = 2; i < a.position.length; i += 3) zs.push(a.position[i]);
  assert.ok(Math.min(...zs) < -C.depth + 1e-6 && Math.min(...zs) > -C.depth - 0.01, 'the back sits the plaque\'s depth behind its face');
  assert.ok(Math.abs(Math.max(...zs) - C.faceZ) < 1e-9, 'the words float just in front');
  // the last two triangles are the face (layer 0), everything before is the slab (layer -1)
  const tail = a.index.slice(-6);
  for (const i of tail) assert.equal(a.layer[i], 0);
  for (const i of a.index.slice(0, -6)) assert.equal(a.layer[i], -1);
  // facing: some triangles face the viewer, some face away (the back), some face sideways (the sides)
  let front = 0, back = 0, side = 0;
  const P = (i) => [a.anchor[i * 2] * 2 + a.position[i * 3], a.anchor[i * 2 + 1] * 0.5 + a.position[i * 3 + 1], a.position[i * 3 + 2]];
  for (let t = 0; t < a.index.length; t += 3) {
    const [p0, p1, p2] = [P(a.index[t]), P(a.index[t + 1]), P(a.index[t + 2])];
    const u = [p1[0] - p0[0], p1[1] - p0[1], p1[2] - p0[2]], v = [p2[0] - p0[0], p2[1] - p0[1], p2[2] - p0[2]];
    const nz = u[0] * v[1] - u[1] * v[0], nl = Math.hypot(u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], nz) || 1;
    if (nz / nl > 0.9) front++; else if (nz / nl < -0.9) back++; else side++;
  }
  assert.ok(front > 0 && back > 0 && side > 0, `front ${front}, back ${back}, sides ${side}`);
  // the lamp is baked in: the sides are not all the same shade
  const sideShades = new Set(a.shade.map((s) => s.toFixed(2)));
  assert.ok(sideShades.size >= 4, 'lit and shaded faces');
});

test('a stack is copies of the words stepped back, far to near, darker toward the back, the face last', () => {
  const a = T3.bodyArrays('stack');
  const C = T3.TEXT3D.stack;
  assert.equal(a.index.length, (C.layers + 1) * 6, 'one quad a copy and one for the face');
  const quadZ = [], quadLayer = [], quadShade = [];
  for (let q = 0; q < C.layers + 1; q++) { const v = a.index[q * 6]; quadZ.push(a.position[v * 3 + 2]); quadLayer.push(a.layer[v]); quadShade.push(a.shade[v]); }
  for (let q = 1; q < quadZ.length; q++) assert.ok(quadZ[q] > quadZ[q - 1], 'drawn far to near, so no depth test is needed');
  assert.ok(Math.abs(quadZ[0] + C.depth) < 1e-9, 'the last copy sits the stack\'s depth behind the face');
  assert.equal(quadZ.at(-1), 0); assert.equal(quadLayer.at(-1), 0, 'the face is last');
  for (let q = 0; q < C.layers; q++) assert.ok(quadLayer[q] > 0, 'the copies are alpha tested');
  for (let q = 1; q < C.layers; q++) assert.ok(quadShade[q] > quadShade[q - 1], 'each nearer copy is lighter');
  assert.ok(quadShade[0] <= C.back + 1e-9 && quadShade[C.layers - 1] >= C.front - 1e-9);
  assert.throws(() => T3.bodyArrays('flat'), /no body/);
});

test('one draw a text: one transparent single-pass material with no depth test, one shared geometry per look', () => {
  fresh('');
  const tex = new THREE.Texture();
  const a = T3.makeTextBody(THREE, { map: tex, canvasW: 512, canvasH: 176, kind: 'stack', renderOrder: 15 });
  const b = T3.makeTextBody(THREE, { map: tex, canvasW: 512, canvasH: 176, kind: 'stack' });
  assert.equal(a.mesh.geometry, b.mesh.geometry, 'the geometry is shared');
  assert.ok(Array.isArray(a.mesh.material) === false && a.mesh.material.isShaderMaterial);
  const m = a.mesh.material;
  assert.equal(m.transparent, true); assert.equal(m.depthTest, false); assert.equal(m.depthWrite, false);
  assert.equal(m.side, THREE.FrontSide, 'one pass (the census books a double-sided transparent material twice)');
  assert.equal(a.mesh.renderOrder, 15); assert.equal(a.mesh.name, 'xr-text3d');
  assert.ok(/discard/.test(T3.TEXT_FRAG) && /uCut/.test(T3.TEXT_FRAG), 'the copies are alpha tested');
  // the box: words centred on the canvas map to its centre, an em to its font size
  a.setBox({ x0: 156, x1: 356, y0: 48, y1: 128, em: 112 });
  assert.ok(Math.abs(a.uniforms.uUvC.value.x - 0.5) < 1e-9 && Math.abs(a.uniforms.uUvC.value.y - (1 - 88 / 176)) < 1e-9);
  assert.ok(Math.abs(a.uniforms.uUvS.value.x - 112 / 512) < 1e-9);
  assert.ok(Math.abs(a.uniforms.uHalf.value.x - (100 / 112 + T3.TEXT3D.stack.pad)) < 1e-9);
  a.setScale(0.001);
  assert.ok(Math.abs(a.mesh.scale.x - 0.112) < 1e-9, 'metres per em');
  assert.ok(Math.abs(a.thicknessM() - T3.TEXT3D.stack.depth * 0.112) < 1e-9);
  a.setKind('plaque');
  assert.equal(a.kind, 'plaque'); assert.notEqual(a.mesh.geometry, b.mesh.geometry);
  assert.equal(a.uniforms.uPlaque.value, 1);
  a.setOpacity(0); assert.equal(a.mesh.visible, false);
  a.setOpacity(1); assert.equal(a.mesh.visible, true);
  a.dispose(); assert.equal(T3.textBodyStats(THREE).live, 1);
  b.dispose(); assert.equal(T3.textBodyStats(THREE).kit, false, 'the shared geometry goes with the last body');
});

// ---- the option and the family ----
test('option `text`: plaque, stack and flat, the fallback first, the URL and the picker change it live', () => {
  fresh('');
  assert.equal(T3.textBodyKind(), T3.TEXT_FALLBACK);
  assert.ok(['plaque', 'stack'].includes(T3.TEXT_FALLBACK), 'the fallback is a body, flat is only for comparison');
  const o = sw.listOptions().find((x) => x.name === 'text');
  assert.deepEqual(o.choices, ['plaque', 'stack', 'flat']);
  sw.setOption('text', 'plaque'); assert.equal(T3.textBodyKind(), 'plaque');
  sw.cycleOption('text'); assert.equal(T3.textBodyKind(), 'stack');
  sw.setOption('text', 'flat'); assert.equal(T3.textBodyKind(), 'flat');
  fresh('?opt=text:plaque');
  assert.equal(T3.textBodyKind(), 'plaque');
});

test('?off=text3d: never registered, always flat', () => {
  fresh('?off=text3d');
  assert.equal(T3.text3dOn(), false);
  assert.equal(T3.textBodyKind(), 'flat');
  assert.equal(sw.listOptions().some((x) => x.name === 'text'), false, 'the picker never lists it');
  fresh('');
});

// ---- depth and tumble ----
test('the depth of its own: a shallow drift round its place, never nearer than 1.2 m, still when motion is off', () => {
  const P = T3.TEXT3D.payload;
  let lo = Infinity, hi = -Infinity;
  for (let t = 0; t < 60; t += 0.05) for (const ph of [0, 0.3, 0.77]) {
    const d = T3.driftDepth(t, ph, LAYOUT.bounce.distanceM, P.ampM, P.periodS);
    lo = Math.min(lo, d); hi = Math.max(hi, d);
  }
  assert.ok(lo >= T3.TEXT3D.nearestM && lo >= 1.75 && hi <= 2.65, `payload ${lo.toFixed(2)} .. ${hi.toFixed(2)} m`);
  assert.ok(hi - lo > 0.6, 'it really moves in depth');
  for (const [mid, k] of [[2.8, 'logo'], [2.0, 'thought']]) {
    const L = T3.TEXT3D[k];
    for (let t = 0; t < 30; t += 0.1) assert.ok(T3.driftDepth(t, 0.2, mid, L.ampM, L.periodS) >= 1.2);
  }
  assert.equal(T3.driftDepth(0, 0.75, 1.0, 0.1, 10), 1.2, 'a too-near middle is held at the floor');
  assert.equal(T3.driftDepth(3.3, 0.1, 2.2, 0.4, 11, 0), 2.2, 'motion off: still');
  // slow: never faster than a third of a metre a second
  let dmax = 0;
  for (let t = 0; t < 20; t += 0.01) dmax = Math.max(dmax, Math.abs(T3.driftDepth(t + 0.01, 0, 2.2, P.ampM, P.periodS) - T3.driftDepth(t, 0, 2.2, P.ampM, P.periodS)) / 0.01);
  assert.ok(dmax < 0.33, `${dmax.toFixed(2)} m/s`);
});

test('the tumble follows the motion, turns over a bounce in more than 300 ms, settles, never spins', () => {
  const tb = T3.createTumble();
  const dt = 1 / 72;
  let t = 0;
  const cap = T3.tumbleCapRad();
  let maxRate = 0;
  const go = (s, vx, vy) => { for (let i = 0; i < Math.round(s / dt); i++) { const y0 = tb.yaw; tb.step(dt, vx, vy, 1, t, 0); t += dt;
    maxRate = Math.max(maxRate, Math.abs(tb.yaw - y0) / dt); assert.ok(Math.abs(tb.yaw) <= cap && Math.abs(tb.pitch) <= cap, 'within a few degrees'); } };
  go(3, 1, 1);
  const lean = T3.TEXT3D.tumble.yawDeg * D2R * Math.tanh(1);
  assert.ok(Math.abs(tb.yaw - lean) < 3 * D2R, 'moving right it has turned right and settled there (the breath on top)');
  assert.ok(tb.pitch > 0, 'moving down it has turned down');
  // the bounce: its sideways motion flips
  const before = tb.yaw;
  go(0.3, -1, 1);
  const covered = (before - tb.yaw) / (2 * lean);
  assert.ok(covered < 0.6, `after 300 ms it has turned ${(covered * 100).toFixed(0)} % of the way, not snapped`);
  go(1.5, -1, 1);
  assert.ok(Math.abs(tb.yaw + lean) < 3 * D2R, 'and settles on the other side');
  assert.ok(maxRate < 60 * D2R, `turn rate at most ${(maxRate / D2R).toFixed(0)} deg/s`);
  // motion off: it settles flat
  go(4, 1, 1); for (let i = 0; i < 400; i++) { tb.step(dt, 1, 1, 0, t, 0); t += dt; }
  assert.ok(Math.abs(tb.yaw) < 0.2 * D2R && Math.abs(tb.pitch) < 0.2 * D2R);
});

test('posed half way between facing the player and facing down the tube, plus the tumble', () => {
  const o = new THREE.Object3D();
  const a = 20 * D2R;
  o.position.set(2 * Math.sin(a), 0, -2 * Math.cos(a));
  T3.poseBody(o, 0, 0);
  assert.ok(Math.abs(o.rotation.y + a * (1 - T3.TEXT3D.tumble.faceForward)) < 1e-9);
  T3.poseBody(o, 0.1, -0.05);
  assert.ok(Math.abs(o.rotation.y - (-a * 0.5 + 0.1)) < 1e-9 && Math.abs(o.rotation.x + 0.05) < 1e-9 && o.rotation.z === 0, 'no roll');
});

// ---- the payload phrase ----
test('the payload phrase wears the body in the panel\'s place: one draw, its own depth, the panel\'s canvas', () => {
  fresh('?opt=text:stack');
  const { p, xr, run } = payload();
  p.mount();
  p.handle('bounce', { id: 1, text: 'DROP', x: 30, y: 30, vx: 14, vy: 12, durMs: 30000 });
  run(600);
  const bodies = named(xr.rigLocked, 'xr-text3d');
  const panels = named(xr.rigLocked, 'xr-payload-bounce');
  assert.equal(bodies.length, 1); assert.equal(panels.length, 1);
  assert.equal(bodies[0].visible, true); assert.equal(panels[0].visible, false, 'only one of the two draws');
  assert.equal(bodies[0].material.uniforms.uMap.value, panels[0].material.map, 'the words come from the panel\'s own canvas');
  let lo = Infinity, hi = -Infinity;
  for (let i = 0; i < 60; i++) { run(200); const d = bodies[0].position.length(); lo = Math.min(lo, d); hi = Math.max(hi, d); }
  assert.ok(lo >= 1.2 && lo >= 1.75 && hi <= 2.65 && hi - lo > 0.3, `${lo.toFixed(2)} .. ${hi.toFixed(2)} m`);
  const mpm = bodies[0].scale.x;
  assert.ok(mpm > 0.05 && mpm < 0.15, `one em is ${(mpm * 100).toFixed(1)} cm`);
  // the owner flips it live: flat is today's panel, back at 2.2 m
  sw.setOption('text', 'flat');
  run(50);
  assert.equal(named(xr.rigLocked, 'xr-text3d').length, 0, 'the body is freed');
  assert.equal(panels[0].visible, true);
  assert.ok(Math.abs(panels[0].position.length() - LAYOUT.bounce.distanceM) < 1e-9);
  sw.setOption('text', 'plaque');
  run(50);
  const pl = named(xr.rigLocked, 'xr-text3d');
  assert.equal(pl.length, 1); assert.equal(pl[0].material.uniforms.uPlaque.value, 1);
  p.unmount();
  assert.equal(xr.rigLocked.children.length, 0, 'nothing left in the rig');
  assert.equal(T3.textBodyStats(THREE).kit, false);
});

test('?off=text3d gives back today\'s flat phrase untouched', () => {
  fresh('?off=text3d');
  const { p, xr, run } = payload();
  p.mount();
  p.handle('bounce', { id: 1, text: 'DROP', x: 30, y: 30, vx: 14, vy: 12, durMs: 8000 });
  run(2000);
  assert.equal(named(xr.rigLocked, 'xr-text3d').length, 0);
  const panel = named(xr.rigLocked, 'xr-payload-bounce')[0];
  assert.equal(panel.visible, true);
  assert.ok(Math.abs(panel.position.length() - LAYOUT.bounce.distanceM) < 1e-9, 'on today\'s flat sheet');
  assert.equal(panel.rotation.z, 0);
  p.unmount();
  fresh('');
});

// ---- the logos and the desktop ----
test('the logos wear the same body from their own canvas, and the hull comes back for flat', () => {
  const src = read('game/xrField.js');
  assert.ok(/makeTextBody\(THREE, \{ map: s\.tex/.test(src), 'the logo\'s own canvas');
  assert.ok(/field: shared\.uField/.test(src), 'the field\'s dim and held filter carry over');
  assert.ok(/const m = want \? s\.body\.mesh : s\.hull/.test(src), 'one of the two draws, never both');
});

test('nothing of mine is imported when hosted: only the two headset presenters import it, and they load lazily', () => {
  const files = [];
  const walk = (dir) => { for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
    const p = path.join(dir, e.name);
    if (e.isDirectory()) { if (!['vendor', 'tests', 'node_modules'].includes(e.name)) walk(p); } else if (/\.(m?js|html)$/.test(e.name)) files.push(p);
  } };
  walk(path.join(here, '..'));
  const importers = files.filter((f) => /text\/text3d\.js/.test(fs.readFileSync(f, 'utf8')) && !/text3d\.js$/.test(f)).map((f) => path.basename(f)).sort();
  assert.deepEqual(importers, ['xrField.js', 'xrPayload.js']);
  assert.ok(/import\('\.\/xrPayload\.js'\)/.test(read('game/payloadFx.js')) && !/from '\.\/xrPayload\.js'/.test(read('game/payloadFx.js')));
  assert.ok(/import\('\.\/xrField\.js'\)/.test(read('game/chaosField.js')) && !/from '\.\/xrField\.js'/.test(read('game/chaosField.js')));
});
