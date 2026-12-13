import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* Cards are objects (VR wave 9, lane O): engine/xr/cards/slab.js gives every picture card the headset shows a
 * solid body in one of three finishes (option `card`), engine/xr/cards/heldCard.js carries the held card on a
 * damped spring (option `spring`, family `wobble`), engine/xr/cards/paddle.js and wallCards.js sweepHeld let
 * the held card pop with its whole face. Proven with the vendored three.js (scene graph and math only, no
 * renderer), fake sessions, a fake field presenter and a fake chaos field. Nothing here can say how a slab
 * looks, how the wobble feels or whether a pop under the card's edge reads as fair inside a headset. */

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

// ---- a small fake page (as tests/xr-wall-cards.test.mjs) ----
function stubCtx() {
  const noop = () => {};
  return {
    fillStyle: '', strokeStyle: '', globalAlpha: 1, font: '', textAlign: '', textBaseline: '', lineWidth: 1,
    shadowColor: '', shadowBlur: 0, globalCompositeOperation: '', imageSmoothingQuality: '',
    createRadialGradient: () => ({ addColorStop: noop }), createLinearGradient: () => ({ addColorStop: noop }),
    fillRect: noop, beginPath: noop, moveTo: noop, arcTo: noop, arc: noop, closePath: noop, fill: noop, stroke: noop,
    fillText: noop, drawImage: noop, clearRect: noop, measureText: (s) => ({ width: String(s).length * 10 }),
  };
}
const store = new Map();
globalThis.localStorage = { getItem: (k) => (store.has(k) ? store.get(k) : null), setItem: (k, v) => store.set(k, String(v)), removeItem: (k) => store.delete(k) };
const fakeWindow = new EventTarget();
Object.assign(fakeWindow, { innerWidth: 1280, innerHeight: 720, devicePixelRatio: 1, location: { search: '' } });
globalThis.window = fakeWindow;
globalThis.location = fakeWindow.location;
if (!globalThis.navigator || !globalThis.navigator.userAgent) {
  Object.defineProperty(globalThis, 'navigator', { value: { platform: 'Win32', userAgent: 'node test Chrome' }, configurable: true });
}
globalThis.document = {
  hidden: false,
  createElement: (tag) => (tag === 'canvas' ? { width: 0, height: 0, style: {}, getContext: () => stubCtx() } : { style: {}, addEventListener() {}, removeEventListener() {} }),
  createElementNS: () => ({ style: {}, addEventListener() {}, removeEventListener() {} }),
  documentElement: { dataset: {} }, addEventListener() {}, removeEventListener() {}, querySelectorAll: () => [],
};
globalThis.fetch = async () => ({ blob: async () => ({ type: 'image/webp' }), arrayBuffer: async () => new ArrayBuffer(8) });
globalThis.createImageBitmap = async () => ({ width: 1200, height: 900, close() {} });

const THREE = await import('three');
const sw = await import('../engine/xr/switches.js');
sw._reset('');
const slabM = await import('../engine/xr/cards/slab.js');
const held = await import('../engine/xr/cards/heldCard.js');
const paddle = await import('../engine/xr/cards/paddle.js');
const cards = await import('../engine/xr/cards/wallCards.js');
const { addCardDepth, CARD_DEPTH } = await import('../engine/xr/depth/cardDepth.js');
const quality = await import('../shared/quality.js');
const { createSpawner } = await import('../engine/spawner.js');
const { buildLoopLayout } = await import('../engine/tunnel.js');
const { SHELL, anglesToLocal, pxToAngles } = await import('../engine/xr/field/shell.js');
const D2R = Math.PI / 180;

function seeded(fn) {
  let seed = 4242;
  const real = Math.random;
  Math.random = () => { seed = (seed * 1103515245 + 12345) % 2147483648; return seed / 2147483648; };
  try { return fn(); } finally { Math.random = real; }
}

/** A card group as spawner.js dressCard builds it: glow, frame, content (the picture plane). */
function fakeCard(w = 3.2, h = 2.4) {
  const plane = new THREE.PlaneGeometry(1, 1);
  const group = new THREE.Group();
  const glowMat = new THREE.MeshBasicMaterial({ transparent: true });
  const glow = new THREE.Mesh(plane, glowMat); glow.position.z = -0.06; glow.scale.set(w * 1.6, h * 1.75, 1);
  const frameMat = new THREE.MeshBasicMaterial({ color: 0xd070ff, transparent: true });
  const frame = new THREE.Mesh(plane, frameMat); frame.position.z = 0.01; frame.scale.set(w * 1.04, h * 1.04, 1);
  const contentMat = new THREE.MeshBasicMaterial({ transparent: true, alphaTest: 0.5 });
  const content = new THREE.Mesh(plane, contentMat); content.scale.set(w, h, 1);
  group.add(glow, frame, content);
  return { group, kind: 'image', contentMat, dressedMats: [glowMat, frameMat], depth: 0, billboard: true };
}

/** Is every triangle of the plain arrays wound to face where it is seen from? (outer faces out, the well in) */
function windingOk(a, spec, mode, hx = 1.6, hy = 1.2) {
  const pos = (i) => [a.anchor[2 * i] * hx + a.position[3 * i], a.anchor[2 * i + 1] * hy + a.position[3 * i + 1], a.position[3 * i + 2]];
  const zs = a.position.filter((_, i) => i % 3 === 2);
  const zmid = (Math.max(...zs) + Math.min(...zs)) / 2;
  let bad = 0;
  for (let t = 0; t < a.index.length; t += 3) {
    const [p, q, r] = [pos(a.index[t]), pos(a.index[t + 1]), pos(a.index[t + 2])];
    const u = [q[0] - p[0], q[1] - p[1], q[2] - p[2]], v = [r[0] - p[0], r[1] - p[1], r[2] - p[2]];
    const n = [u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0]];
    const nl = Math.hypot(...n); if (nl < 1e-12) continue;
    const c = [(p[0] + q[0] + r[0]) / 3, (p[1] + q[1] + r[1]) / 3, (p[2] + q[2] + r[2]) / 3];
    const well = mode === 'window' && Math.abs(c[0]) < hx + 1e-6 && Math.abs(c[1]) < hy + 1e-6 && c[2] <= spec.recess + 1e-6 && Math.abs(n[2]) / nl < 0.5;
    const d = well ? -(n[0] * c[0] + n[1] * c[1]) : n[0] * c[0] + n[1] * c[1] + n[2] * (c[2] - zmid);
    if (!(d > 0)) bad++;
  }
  return bad;
}

// ---- 1. the slab itself ----

test('slabs: three finishes, every face turned the way it is seen, sizes true in metres at any aspect', () => {
  assert.deepEqual([...slabM.FINISHES], ['glass', 'gilt', 'block']);
  const S = slabM.SLAB;
  assert.ok(S.glass.depth >= 0.12 && S.glass.depth <= 0.18 && S.glass.recess >= 0.01 && S.glass.recess <= 0.02, 'glass: a deep frame, the picture a centimetre or two back');
  assert.equal(S.gilt.depth, 0.015, 'gilt: a 1.5 cm playing card');
  assert.ok(S.block.depth >= 0.15 && S.block.depth <= 0.18 && S.block.edgeSegs >= 3, 'block: 15 to 18 cm, rounded edges');
  assert.ok(S.glass.gloss > 0 && S.gilt.gloss === 0 && S.block.gloss === 0, 'only glass carries the highlight band');
  assert.ok(S.gilt.edgeTint[0] > 1.2, 'gilt: a bright edge');
  for (const f of slabM.FINISHES) {
    for (const mode of ['window', 'solid']) {
      const a = slabM.slabArrays(S[f], mode);
      assert.equal(windingOk(a, S[f], mode), 0, `${f} ${mode}: every triangle faces out (the well faces in)`);
      assert.equal(windingOk(a, S[f], mode, 0.7, 1.25), 0, `${f} ${mode}: a portrait card too`);
      assert.ok(a.tris < 600, `${f} ${mode}: ${a.tris} triangles`);
      // the outermost point is half + border on each axis, whatever the half size
      let maxX = 0, maxY = 0, minZ = 0, maxZ = -1;
      for (let i = 0; i < a.position.length / 3; i++) {
        maxX = Math.max(maxX, a.anchor[2 * i] * 1.6 + a.position[3 * i]);
        maxY = Math.max(maxY, a.anchor[2 * i + 1] * 0.9 + a.position[3 * i + 1]);
        minZ = Math.min(minZ, a.position[3 * i + 2]); maxZ = Math.max(maxZ, a.position[3 * i + 2]);
      }
      const b = mode === 'window' ? S[f].border : 0;
      assert.ok(Math.abs(maxX - (1.6 + b)) < 1e-9 && Math.abs(maxY - (0.9 + b)) < 1e-9, `${f} ${mode}: the frame is ${b} m wide on every side`);
      assert.ok(Math.abs(maxZ - minZ - S[f].depth) < 1e-9, `${f} ${mode}: ${S[f].depth} m deep`);
      if (mode === 'window') assert.ok(Math.abs(maxZ - S[f].recess) < 1e-9, 'the frame stands proud of the picture by the recess');
    }
  }
});

test('slabs: one lamp top left, lighter top and left edges, darker bottom and right, a plain back', () => {
  const a = slabM.slabArrays(slabM.SLAB.block, 'window');
  // the side band vertices: their outward direction is anchor-signed; compare the top-left corner to the bottom-right
  let tl = [], br = [], back = [];
  const B = slabM.SLAB.block;
  const zb = B.recess - B.depth;
  for (let i = 0; i < a.position.length / 3; i++) {
    const z = a.position[3 * i + 2], ax = a.anchor[2 * i], ay = a.anchor[2 * i + 1];
    const ox = a.position[3 * i], oy = a.position[3 * i + 1];
    const shade = a.color[3 * i];
    if (Math.abs(z - zb) < 1e-9 && Math.abs(ox) < 1e-9 && Math.abs(oy) < 1e-9 && ax === 0) back.push(shade);
    if (z <= B.recess - B.edgeR + 1e-9 && z >= zb + B.edgeR - 1e-9) {   // the straight side's two rings
      if (ax === -1 && ay === 1 && ox < 0 && oy > 0) tl.push(shade);
      if (ax === 1 && ay === -1 && ox > 0 && oy < 0) br.push(shade);
    }
  }
  const mean = (xs) => xs.reduce((s, x) => s + x, 0) / xs.length;
  assert.ok(tl.length && br.length && back.length);
  assert.ok(mean(tl) > mean(br) + 0.25, `top left ${mean(tl).toFixed(2)} lit, bottom right ${mean(br).toFixed(2)} in shade`);
  assert.equal(back[0], slabM.LAMP.back);
});

test('slabs: a body follows its picture, swaps finish live with option card, and the kit is freed with the last slab', () => {
  sw._reset('');
  const c = fakeCard();
  const s = slabM.makeSlab(THREE, { group: c.group, mode: 'window', w: 3.2, h: 2.4, frameColor: 0xd070ff, follow: c.contentMat });
  assert.equal(slabM.slabStats(THREE).live, 1);
  assert.equal(s.finish, 'glass');
  assert.equal(s.body.name, 'xr-slab');
  assert.equal(s.body.material.transparent, false, 'opaque while whole');
  assert.ok(s.gloss.visible && s.gloss.material.blending === THREE.AdditiveBlending, 'the glass band is a small additive quad');
  // raycasts never land on the body (picks stay the flat planes')
  const hits = []; s.body.raycast(new THREE.Raycaster(), hits); assert.equal(hits.length, 0);
  // the picture lights up from dark and fades: the body copies both at its next draw
  c.contentMat.color.setScalar(0.4);
  s.body.onBeforeRender();
  assert.ok(Math.abs(s.body.material.color.r - new THREE.Color(0xd070ff).multiplyScalar(slabM.LAMP.frameTint).r * 0.4) < 1e-6);
  c.contentMat.opacity = 0.5; c.contentMat.color.setScalar(1);
  s.body.onBeforeRender();
  assert.equal(s.body.material.transparent, true, 'blended while it fades');
  assert.equal(s.body.material.depthWrite, false);
  assert.equal(s.body.material.opacity, 0.5);
  c.contentMat.opacity = 0;
  s.body.onBeforeRender();
  assert.equal(s.body.visible, false, 'gone with its picture');
  c.contentMat.opacity = 1; s.body.onBeforeRender();
  assert.equal(s.body.material.transparent, false, 'opaque again');
  // the owner cycles the finish in the headset: every live slab changes
  const geoGlass = s.body.geometry;
  sw.cycleOption('card');
  assert.equal(sw.optionValue('card'), 'gilt');
  assert.equal(s.finish, 'gilt');
  assert.notEqual(s.body.geometry, geoGlass);
  assert.equal(s.gloss.visible, false, 'no band on a playing card');
  const face = s.face({});
  assert.ok(Math.abs(face.x - (1.6 + slabM.SLAB.gilt.border)) < 1e-9 && Math.abs(face.y - (1.2 + slabM.SLAB.gilt.border)) < 1e-9);
  sw.setOption('card', 'glass');
  // a second card shares the geometry
  const c2 = fakeCard(1.5, 2.6);
  const s2 = slabM.makeSlab(THREE, { group: c2.group, mode: 'window', w: 1.5, h: 2.6, frameColor: 0xffffff, follow: c2.contentMat });
  assert.equal(s2.body.geometry, s.body.geometry, 'one geometry per finish, shared');
  assert.notEqual(s2.body.material, s.body.material, 'its own small material (its own fade and frame colour)');
  s.dispose(); assert.equal(slabM.slabStats(THREE).kit, true);
  s2.dispose();
  assert.deepEqual(slabM.slabStats(THREE), { live: 0, kit: false, finish: 'glass' }, 'the last slab frees the kit');
  assert.equal(c.group.children.length, 3, 'the card group is as the spawner built it');
});

test('slabs: a seated wall card is a slab (frame quad down, glow back, one body draw), yawed 20 to 35 degrees, and the session end gives the flat card back', () => {
  sw._reset('');
  const layout = seeded(() => buildLoopLayout());
  let endFn = null;
  const xr = { presenting: true, on(ev, fn) { if (ev === 'end') endFn = fn; return () => {}; } };
  const on = seeded(() => cards.createWallCardsXR({ layout, xr }));
  sw._reset('?off=slabs,wobble');
  const off = seeded(() => cards.createWallCardsXR({ layout, xr }));
  sw._reset('');
  const camera = new THREE.PerspectiveCamera(90, 1, 0.1, 400);
  const a = fakeCard(), b = fakeCard();
  a.depth = b.depth = 200;
  seeded(() => { on.seat(a); off.seat(b); });
  b.xrSeat.side = a.xrSeat.side; b.xrSeat.lat = a.xrSeat.lat; b.xrSeat.vert = a.xrSeat.vert; off.place(b);
  for (let i = 0; i < 20; i++) { on.tick(a, 0.1); off.tick(b, 0.1); }   // the ease-in
  // the body
  const body = a.group.children.find((o) => o.name === 'xr-slab');
  assert.ok(body, 'the card has a body');
  assert.equal(a.group.children[1].visible, false, 'the flat frame quad stands down (the body is the frame)');
  assert.equal(a.group.children[0].position.z, CARD_DEPTH.glowBackZ);
  const drawn = (g) => g.children.filter((o) => o.isMesh && o.visible).length;
  assert.equal(drawn(a.group), 4, 'glass: glow, picture, body, band');
  assert.equal(drawn(b.group), 4, 'wave 7: glow, frame, picture, plate');
  sw.setOption('card', 'block');
  assert.equal(drawn(a.group), 3, 'block: glow, picture, body');
  sw.setOption('card', 'glass');
  // the turn: the same seat, a slab yawed off the plain turn about the tube's up
  let lo = 99, hi = 0;
  const na = new THREE.Vector3(), nb = new THREE.Vector3();
  for (let i = 0; i < 400; i++) {
    const dc = 160 + i * 0.1;
    const f = layout.frameAtDepth(dc);
    camera.position.copy(f.pos); camera.lookAt(f.pos.clone().add(f.tangent)); camera.updateMatrixWorld(true);
    on.step(dc, 1 / 10); off.step(dc, 1 / 10);
    on.turn(a, camera); off.turn(b, camera);
    na.set(0, 0, 1).applyQuaternion(a.group.quaternion); nb.set(0, 0, 1).applyQuaternion(b.group.quaternion);
    const deg = na.angleTo(nb) / D2R;
    lo = Math.min(lo, deg); hi = Math.max(hi, deg);
    const right = new THREE.Vector3(1, 0, 0).applyQuaternion(a.group.quaternion);
    assert.ok(Math.abs(right.dot(layout.frameAtDepth(a.depth).normal)) < 1e-6, 'still upright in the tube (the yaw adds no roll)');
    assert.ok(Math.abs(na.dot(layout.frameAtDepth(a.depth).normal) - nb.dot(layout.frameAtDepth(a.depth).normal)) < 1e-6, 'nor any pitch');
  }
  assert.ok(lo >= TURNmin() - 0.01 && hi <= TURNmax() + 0.01, `yawed ${lo.toFixed(1)} to ${hi.toFixed(1)} degrees off the plain turn`);
  assert.ok(hi - lo > 2, 'and turning slowly as it passes');
  // the session ends: the flat card comes back
  on.release(a);
  assert.equal(a.group.children.length, 3);
  assert.equal(a.group.children[1].visible, true, 'frame quad back');
  assert.equal(a.group.children[0].position.z, -0.06, 'glow at its flat depth');
  assert.equal(a.xrSeat, null);
  off.release(b);
  assert.equal(slabM.slabStats(THREE).live, 0);
  assert.equal(slabM.slabStats(THREE).kit, false, 'nothing of the kit outlives the session');
  void endFn;
});
function TURNmin() { return cards.TURN.yawMinDeg - cards.TURN.swingDeg; }
function TURNmax() { return cards.TURN.yawMaxDeg + cards.TURN.swingDeg; }

test('slabs: a power-up card gets a solid slab behind its own frame while a headset presents, freed when it stops', () => {
  sw._reset('');
  const group = new THREE.Group();
  const glow = new THREE.Mesh(new THREE.PlaneGeometry(1, 1), new THREE.MeshBasicMaterial());
  glow.position.z = CARD_DEPTH.flatGlowZ;
  group.add(glow);
  const xd = addCardDepth(THREE, { group, w: 2.4, h: 3.05, frameColor: 0x66e0d0, glow });
  assert.equal(xd.plate.name, 'xr-slab');
  xd.show(true, 0.6);
  assert.equal(glow.position.z, CARD_DEPTH.glowBackZ);
  assert.ok(xd.plate.visible && Math.abs(xd.plate.material.opacity - 0.6) < 1e-12);
  assert.equal(xd.slab.gloss.visible, false, 'no band on a power-up card: the body replaces the plate draw for draw');
  const face = xd.slab.face({});
  assert.ok(Math.abs(face.x - 1.2 * 1.08) < 1e-9 && Math.abs(face.y - 1.525 * 1.08) < 1e-9, 'the size of its frame quad');
  // a wider tumble than wave 6, still slow
  const e = new THREE.Euler();
  let maxY = 0, maxStep = 0, prev = 0;
  for (let t = 0; t < 30; t += 1 / 72) {
    e.set(0, 0, 0); xd.turn(true, e, t);
    maxY = Math.max(maxY, Math.abs(e.y));
    if (t > 0) maxStep = Math.max(maxStep, Math.abs(e.y - prev) * 72);
    prev = e.y;
  }
  assert.ok(maxY > 12 * D2R && maxY <= 16.01 * D2R, `yaw ${(maxY / D2R).toFixed(1)} degrees`);
  assert.ok(maxStep < 8 * D2R, `slow: ${(maxStep / D2R).toFixed(2)} degrees a second`);
  xd.show(false, 1);
  assert.equal(glow.position.z, CARD_DEPTH.flatGlowZ);
  assert.equal(xd.plate, null, 'the body is freed when the headset stops');
  assert.equal(group.children.length, 1);
  xd.show(true, 1);
  assert.ok(xd.plate && xd.plate.visible, 'and made again if it presents again');
  xd.dispose();
  assert.equal(slabM.slabStats(THREE).kit, false);
});

// ---- 2. the spring ----

/** A step response: the target jumps `amp` metres along x; returns the trace of x. */
function stepResponse(preset, amp = 0.5, dt = 1 / 90, secs = 2) {
  const b = held.createHoldBody();
  b.reset(0, 0, 0);
  const xs = [];
  for (let t = 0; t < secs; t += dt) { b.step(dt, amp, 0, 0, preset, false); xs.push(b.x); }
  return xs;
}

test('wobble: the soft spring lags, overshoots once and settles inside 0.6 s; firm is quicker, loose swingier', () => {
  for (const [name, settleMax] of [['soft', 0.62], ['firm', 0.4], ['loose', 1.1]]) {
    const dt = 1 / 90, amp = 0.5;
    const xs = stepResponse(held.SPRING[name], amp, dt);
    // settled: within 2 % of the step and staying there
    let lastOut = 0;
    xs.forEach((x, i) => { if (Math.abs(x - amp) > 0.02 * amp) lastOut = i; });
    const settle = (lastOut + 1) * dt;
    assert.ok(settle <= settleMax, `${name}: settled in ${settle.toFixed(2)} s`);
    const peak = Math.max(...xs);
    assert.ok(peak > amp, `${name}: it overshoots`);
    // overshoots once: the first swing past the target is the big one, any later one is under a fifth of it
    const over = peak - amp;
    const firstBack = xs.findIndex((x, i) => i > 0 && xs[i - 1] > amp && x <= amp);
    const later = Math.max(0, ...xs.slice(firstBack).map((x) => x - amp));
    assert.ok(later < over * 0.2 + 1e-9, `${name}: one overshoot (${(over * 100 / amp).toFixed(1)} %), later ${(later * 100 / amp).toFixed(2)} %`);
    assert.ok(xs[Math.round(0.05 / dt)] < amp * 0.5, `${name}: it lags the hand`);
  }
  // stable at the emulator's frame time too (the exact step), and the same curve
  const fine = stepResponse(held.SPRING.soft, 0.5, 1 / 90), coarse = stepResponse(held.SPRING.soft, 0.5, 0.1);
  assert.ok(Math.abs(coarse[5] - fine[Math.round(0.6 / (1 / 90)) - 1]) < 0.01, 'a 10 frames a second run follows the same curve');
});

test('wobble: tilt into the motion never passes 25 degrees, roll stays a trace, sway is a degree or two at rest', () => {
  const b = held.createHoldBody();
  const out = {};
  let maxTilt = 0, maxRoll = 0;
  // a hard sweep: the target swings 3 m side to side twice a second, and up and down
  b.reset(0, 0, -4.6);
  for (let t = 0; t < 6; t += 1 / 90) {
    b.step(1 / 90, 3 * Math.sin(t * 4 * Math.PI), 1.5 * Math.cos(t * 3 * Math.PI), -4.6, held.SPRING.loose, false);
    b.tilt(1, 0, 0, 0, 1, 0, t, out, false);
    maxTilt = Math.max(maxTilt, Math.abs(out.yaw), Math.abs(out.pitch));
    maxRoll = Math.max(maxRoll, Math.abs(out.roll));
  }
  assert.ok(maxTilt <= 25 * D2R + 1e-9 && maxTilt > 18 * D2R, `tilt peaks at ${(maxTilt / D2R).toFixed(1)} degrees`);
  assert.ok(maxRoll <= 3 * D2R + 1e-9, `roll ${(maxRoll / D2R).toFixed(2)} degrees`);
  // moving right the face turns right (into the motion)
  b.reset(0, 0, -4.6); b.vx = 2; b.tilt(1, 0, 0, 0, 1, 0, 0, out, false);
  assert.ok(out.yaw > 0 && out.roll < 0);
  // at rest only the breath remains
  b.reset(0, 0, -4.6);
  let maxRest = 0;
  for (let t = 0; t < 20; t += 0.05) { b.tilt(1, 0, 0, 0, 1, 0, t, out, false); maxRest = Math.max(maxRest, Math.abs(out.yaw), Math.abs(out.pitch)); }
  assert.ok(maxRest >= 0.9 * D2R && maxRest <= 2 * D2R, `sway ${(maxRest / D2R).toFixed(2)} degrees`);
  // a speed limit: a pickup from 20 m away glides in
  b.reset(20, 0, -4.6);
  let maxV = 0, px = 20;
  for (let t = 0; t < 3; t += 1 / 90) { b.step(1 / 90, 0, 0, -4.6, held.SPRING.soft, false); maxV = Math.max(maxV, Math.abs(b.x - px) * 90); px = b.x; }
  assert.ok(maxV <= held.HOLD.maxSpeed + 1e-6, `the card never passes ${held.HOLD.maxSpeed} m/s (${maxV.toFixed(2)})`);
  // rigid (wobble off): exactly on the target, no tilt
  b.step(1 / 90, 1, 2, 3, held.SPRING.soft, true); b.tilt(1, 0, 0, 0, 1, 0, 3, out, true);
  assert.deepEqual([b.x, b.y, b.z, out.yaw, out.pitch, out.roll], [1, 2, 3, 0, 0, 0]);
});

// ---- 3. the held card in the hand ----

function fakeXr(extra = {}) {
  const rig = new THREE.Group();
  rig.position.set(5, -2, -300);   // the fall has carried the rig far down the tube
  rig.rotation.y = 0.7;
  rig.updateMatrixWorld(true);
  return { presenting: true, rig, on() { return () => {}; }, ...extra };
}
/** A pointer camera at a rig-space point aimed along a rig-space direction (as session.js keeps one per controller). */
function aim(cam, xr, p, dir) {
  cam.position.copy(p).applyMatrix4(xr.rig.matrixWorld);
  const target = p.clone().add(dir).applyMatrix4(xr.rig.matrixWorld);
  cam.lookAt(target);
  cam.updateMatrixWorld(true);
}

test('held card: follows the grabbing controller ray 4.6 m out on the spring, faces the head, rides the rig, and with wobble off it is rigid', () => {
  sw._reset('');
  const layout = seeded(() => buildLoopLayout());
  const xr = fakeXr();
  const wc = cards.createWallCardsXR({ layout, xr });
  const head = new THREE.PerspectiveCamera();
  head.position.set(0, 1.6, 0).applyMatrix4(xr.rig.matrixWorld); head.updateMatrixWorld(true);
  const ctrl = new THREE.PerspectiveCamera();
  const card = fakeCard();
  card.group.position.set(2.5, 1, -12).applyMatrix4(xr.rig.matrixWorld);   // on the wall, ahead
  card.isGrabbed = true;
  aim(ctrl, xr, new THREE.Vector3(0.25, 1.3, -0.3), new THREE.Vector3(0, 0, -1));
  wc.holdStart(card, ctrl);
  assert.ok(wc.isHeld(card));
  assert.ok(card.group.children.some((o) => o.name === 'xr-slab'), 'the held card is a slab too');
  const local = new THREE.Vector3(), inv = new THREE.Matrix4().copy(xr.rig.matrixWorld).invert();
  for (let i = 0; i < 180; i++) assert.equal(wc.hold(card, 1 / 90, head, null), true);
  local.copy(card.group.position).applyMatrix4(inv);
  const want = new THREE.Vector3(0.25, 1.3, -0.3 - held.HOLD.distance);
  assert.ok(local.distanceTo(want) < 0.02, `settled on the controller ray (${local.distanceTo(want).toFixed(3)} m off)`);
  // facing the head: its +Z points at the head
  const n = new THREE.Vector3(0, 0, 1).applyQuaternion(card.group.quaternion);
  const toHead = head.position.clone().sub(card.group.position).normalize();
  assert.ok(n.angleTo(toHead) < 2.5 * D2R, `faces the head (${(n.angleTo(toHead) / D2R).toFixed(2)} degrees off, the breath)`);
  // swing the controller 20 degrees right: it lags, tilts into the move, then settles there
  aim(ctrl, xr, new THREE.Vector3(0.25, 1.3, -0.3), new THREE.Vector3(Math.sin(20 * D2R), 0, -Math.cos(20 * D2R)));
  wc.hold(card, 1 / 90, head, null);
  local.copy(card.group.position).applyMatrix4(inv);
  assert.ok(local.distanceTo(want) < 0.1, 'lags the hand');
  let maxTilt = 0;
  const base = new THREE.Vector3();
  for (let i = 0; i < 90; i++) {
    wc.hold(card, 1 / 90, head, null);
    n.set(0, 0, 1).applyQuaternion(card.group.quaternion);
    base.copy(head.position).sub(card.group.position).normalize();
    maxTilt = Math.max(maxTilt, n.angleTo(base));
  }
  assert.ok(maxTilt > 5 * D2R && maxTilt <= 26 * D2R, `tilts into the swing (${(maxTilt / D2R).toFixed(1)} degrees)`);
  // the fall moves the rig 30 m: the card rides with it, the spring feels nothing
  local.copy(card.group.position).applyMatrix4(inv);
  xr.rig.position.z -= 30; xr.rig.updateMatrixWorld(true);
  head.position.set(0, 1.6, 0).applyMatrix4(xr.rig.matrixWorld); head.updateMatrixWorld(true);
  aim(ctrl, xr, new THREE.Vector3(0.25, 1.3, -0.3), new THREE.Vector3(Math.sin(20 * D2R), 0, -Math.cos(20 * D2R)));
  const before = local.clone();
  wc.hold(card, 1 / 90, head, null);
  local.copy(card.group.position).applyMatrix4(inv.copy(xr.rig.matrixWorld).invert());
  assert.ok(local.distanceTo(before) < 0.05, 'no lurch when the rig moves');
  // let go: it stays where it is (parked) and keeps its body
  card.isGrabbed = false;
  wc.letGo(card);
  assert.equal(wc.isHeld(card), false);
  assert.equal(card.xrSeat.parked, true);
  const p0 = card.group.position.clone();
  card.depth = 50; wc.step(10, 0.1); wc.step(20, 0.1); card.depth += 1; wc.place(card);
  assert.ok(card.group.position.equals(p0), 'a parked card is not put back on a seat');
  wc.release(card);
  // wobble off: rigid on the ray
  sw._reset('?off=wobble');
  const rigid = cards.createWallCardsXR({ layout, xr });
  const c2 = fakeCard(); c2.isGrabbed = true;
  c2.group.position.set(3, 0, -10).applyMatrix4(xr.rig.matrixWorld);
  aim(ctrl, xr, new THREE.Vector3(0, 1.3, -0.3), new THREE.Vector3(0, 0, -1));
  rigid.holdStart(c2, ctrl);
  rigid.hold(c2, 1 / 90, head, null);
  local.copy(c2.group.position).applyMatrix4(inv.copy(xr.rig.matrixWorld).invert());
  assert.ok(local.distanceTo(new THREE.Vector3(0, 1.3, -0.3 - held.HOLD.distance)) < 1e-6, 'rigid: exactly on the ray at once');
  n.set(0, 0, 1).applyQuaternion(c2.group.quaternion);
  assert.ok(n.angleTo(head.position.clone().sub(c2.group.position).normalize()) < 1e-4, 'rigid: no tilt, no sway');
  rigid.release(c2);
  sw._reset('');
  assert.equal(slabM.slabStats(THREE).kit, false);
});

test('held card: with xr.hands it knows which hand holds it; a grab from no controller follows that hand, then the cursor ray', () => {
  sw._reset('');
  const layout = seeded(() => buildLoopLayout());
  const left = new THREE.Group(), right = new THREE.Group();
  const xr = fakeXr({ hands: { left, right } });
  xr.rig.add(left, right);
  left.position.set(-0.3, 1.2, -0.3); right.position.set(0.3, 1.2, -0.3);
  xr.rig.updateMatrixWorld(true);
  const wc = cards.createWallCardsXR({ layout, xr });
  const head = new THREE.PerspectiveCamera();
  head.position.set(0, 1.6, 0).applyMatrix4(xr.rig.matrixWorld); head.updateMatrixWorld(true);
  const ctrl = new THREE.PerspectiveCamera();
  aim(ctrl, xr, new THREE.Vector3(-0.28, 1.22, -0.32), new THREE.Vector3(0, 0, -1));
  const card = fakeCard(); card.isGrabbed = true;
  wc.holdStart(card, ctrl);
  wc.hold(card, 1 / 90, head, null);
  assert.equal(window.__dtrhSlab.hand, 'left', 'the left controller grabbed it');
  assert.equal(window.__dtrhSlab.source, 'ray');
  wc.release(card);
  // a grab from the game camera (a ripped poster): the right hand's grip pose leads
  const c2 = fakeCard(); c2.isGrabbed = true;
  wc.holdStart(c2, head);
  wc.hold(c2, 1 / 90, head, null);
  assert.equal(window.__dtrhSlab.source, 'hand');
  wc.release(c2);
  // no hands at all: the flat cursor ray
  const xr2 = fakeXr();
  const wc2 = cards.createWallCardsXR({ layout, xr: xr2 });
  const c3 = fakeCard(); c3.isGrabbed = true;
  wc2.holdStart(c3, head);
  const ray = new THREE.Ray(head.position.clone(), new THREE.Vector3(0, 0, -1));
  assert.equal(wc2.hold(c3, 1 / 90, head, ray), true);
  assert.equal(window.__dtrhSlab.source, 'cursor');
  wc2.release(c3);
});

// ---- 4. the paddle ----

test('paddle: the sight line test, the nudged one-pixel box, the outline grown by the flat page\'s 8 %', () => {
  // card plane z 0, head 5 units in front, a 1 x 1 outline
  assert.equal(paddle.coversFromHead(0, 0, 5, 0.4, 0.4, -2, 0.5, 0.5), true, 'behind the card, inside the outline');
  assert.equal(paddle.coversFromHead(0, 0, 5, 0.9, 0, -2, 0.5, 0.5), false, 'behind the card, past its edge (seen from the head)');
  assert.equal(paddle.coversFromHead(0, 0, 5, 0.3, 0.3, 2, 0.5, 0.5), true, 'in front of the card, over it in view');
  assert.equal(paddle.coversFromHead(0, 0, 5, 0.1, 0.1, 6, 0.5, 0.5), false, 'behind the head');
  assert.ok(Math.abs(paddle.outlineHalf(1.7, 3.2) - (1.7 / 3.2) * 1.16) < 1e-12);
  const r = paddle.nudgeRect(100, 50, 0, 50, {});
  assert.ok(r.left <= 100 && r.right >= 100 && r.top <= 50 && r.bottom >= 50, 'holds the bubble');
  assert.ok(r.right - r.left < 2 && (r.left + r.right) / 2 < 100, 'a pixel and a half wide, its centre toward the card');
  assert.ok(!(101 >= r.left && 101 <= r.right), 'a bubble a pixel away is not in it');
});

/** A fake headset field presenter: bubbles drawn at chosen rig-space points (as game/xrField.js placeOf gives). */
function fakeField(xr, bubbles) {
  const root = new THREE.Group();
  xr.rig.add(root);
  xr.rig.updateMatrixWorld(true);
  const meshes = new Map();
  const live = new Set();
  for (const b of bubbles) {
    const m = new THREE.Mesh(new THREE.SphereGeometry(0.1), new THREE.MeshBasicMaterial());
    m.position.copy(b.at);
    root.add(m);
    meshes.set(b, m);
    b.state = 'live';
    live.add(b);
  }
  root.updateMatrixWorld(true);
  let placeCalls = 0;
  return {
    mounted: true, root,
    port: { live, view: (o) => { o.w = 1280; o.h = 720; return o; } },
    placeOf: (b) => { placeCalls++; const m = meshes.get(b); return m ? { mesh: m, drawDepth: m.position.length() } : null; },
    get placeCalls() { return placeCalls; },
  };
}
/** A fake chaos field: paddleSweep acts on every live bubble whose px centre the rect holds (the field's own rule), with its grace. */
function fakeChaos(live) {
  const calls = [];
  let clock = 0;
  return {
    calls,
    tickMs(ms) { clock += ms; },
    paddleSweep(rect) {
      const tally = { popped: 0, defused: 0, flung: 0 };
      calls.push({ ...rect });
      for (const b of [...live]) {
        if (b.state !== 'live') continue;
        if (b.x < rect.left || b.x > rect.right || b.y < rect.top || b.y > rect.bottom) continue;
        if (b.immuneUntil && clock < b.immuneUntil) continue;
        b.immuneUntil = clock + 650;
        b.hitBy = { cx: (rect.left + rect.right) / 2, cy: (rect.top + rect.bottom) / 2 };
        if (b.kind === 'darter') tally.flung++;
        else { b.state = 'popped'; live.delete(b); tally.popped++; }
      }
      return tally;
    },
  };
}

test('paddle: the held card pops a bubble under its corner and under its edge, misses one just outside, flings a rabbit away from its centre, and ticks the hand', () => {
  sw._reset('');
  const layout = seeded(() => buildLoopLayout());
  const pulses = [];
  const right = new THREE.Group();
  const xr = fakeXr({ hands: { left: new THREE.Group(), right }, haptic: (hand, k, ms) => pulses.push([hand, k, ms]) });
  xr.rig.add(right, xr.hands.left); right.position.set(0.1, 1.5, -0.1); xr.hands.left.position.set(-0.4, 1.2, -0.3);
  xr.rig.updateMatrixWorld(true);
  // the held card: 3.2 x 2.4, straight ahead of the head 4.6 m out, facing it (rigid hold for exact geometry)
  sw._reset('?off=wobble');
  const head = new THREE.PerspectiveCamera();
  const headL = new THREE.Vector3(0, 1.6, 0);
  head.position.copy(headL).applyMatrix4(xr.rig.matrixWorld); head.updateMatrixWorld(true);
  const card = fakeCard(); card.isGrabbed = true;
  // where the card will sit, rig space: on the ray from (0, 1.6, -0.0) straight ahead
  const ctrl = new THREE.PerspectiveCamera();
  aim(ctrl, xr, new THREE.Vector3(0, 1.6, 0), new THREE.Vector3(0, 0, -1));
  const centre = new THREE.Vector3(0, 1.6, -held.HOLD.distance);
  // the slab face is (1.6 + border) x (1.2 + border); the outline grows it by 16 %
  const border = slabM.SLAB.glass.border;
  const hx = (1.6 + border) * 1.16, hy = (1.2 + border) * 1.16;
  // bubbles behind the card at 2 x its distance (seen through it from the head: the sight line scales by 1/2)
  const behind = (x, y) => new THREE.Vector3(x * 2, 1.6 + y * 2, -held.HOLD.distance * 2);
  const corner = { kind: 'treat', at: behind(hx - 0.05, hy - 0.05) };
  const edge = { kind: 'treat', at: behind(0, -(hy - 0.05)) };
  const outside = { kind: 'treat', at: behind(hx + 0.08, 0) };
  const inFront = { kind: 'treat', at: new THREE.Vector3(1.2 * 0.5, 1.6 + 0.3 * 0.5, -held.HOLD.distance * 0.5) };   // nearer than the card, over it in view
  const rabbit = { kind: 'darter', at: behind(-1.0, 0.2) };
  const bubbles = [corner, edge, outside, inFront, rabbit];
  // their field px: the direction from the field's origin, through the field's own angular map
  for (const b of bubbles) {
    const p = b.at;
    const len = p.length();
    const el = Math.asin(p.y / len), az = Math.atan2(p.x, -p.z);
    const k = Math.min(SHELL.widthDeg / 1280, SHELL.heightDeg / 720) * D2R;
    b.x = 640 + az / k; b.y = 360 - (el - SHELL.centreElevDeg * D2R) / k;
    b.spec = { kind: b.kind };
  }
  const field = fakeField(xr, bubbles);
  const chaos = fakeChaos(field.port.live);
  const wc = cards.createWallCardsXR({ layout, xr, fieldOf: () => field });
  wc.holdStart(card, ctrl);
  wc.hold(card, 1 / 90, head, null);
  card.group.updateMatrixWorld(true);
  const got = card.group.position.clone().applyMatrix4(new THREE.Matrix4().copy(xr.rig.matrixWorld).invert());
  assert.ok(got.distanceTo(centre) < 1e-6, 'the card sits where the geometry above assumes');
  const t = wc.sweepHeld(card, head, chaos, null);
  assert.ok(t, 'the headset judged it');
  assert.equal(corner.state, 'popped', 'the corner pops');
  assert.equal(edge.state, 'popped', 'the edge pops');
  assert.equal(inFront.state, 'popped', 'a bubble in front of the card, over it in view, pops');
  assert.equal(outside.state, 'live', 'just past the outline: missed');
  assert.equal(t.popped, 3);
  assert.equal(t.flung, 1);
  assert.ok(rabbit.hitBy.cx > rabbit.x, 'the rabbit is flung away from the card centre (the box sits toward the centre)');
  assert.ok(pulses.length >= 1 && pulses[0][1] === 0.35 && pulses[0][2] === 18, 'xr.haptic(hand, 0.35, 18)');
  assert.equal(pulses[0][0], 'right');
  // every box held only its own bubble
  for (const c of chaos.calls) assert.ok(c.right - c.left < 2 && c.bottom - c.top < 2);
  // the next frame: the rabbit is in its grace, so no call is made for it at all
  const n0 = chaos.calls.length;
  wc.sweepHeld(card, head, chaos, null);
  assert.equal(chaos.calls.length, n0, 'nothing in its grace is asked again');
  assert.ok(field.placeCalls <= bubbles.length + 1, 'each bubble is looked up once, not every frame');
  wc.release(card);
  sw._reset('');
});

test('paddle: the spawner hands the headset sweep to chaosRun only while a headset presents; the flat rect stays otherwise', () => {
  const sp = read('engine/spawner.js');
  assert.ok(/function heldCardSweepXR\(field\) \{\r?\n    if \(!grabbed \|\| !xc \|\| !xrOn\(\) \|\| !xc\.isHeld\(grabbed\)\) return null;/.test(sp));
  assert.ok(/heldCardScreenRect, heldCardSweepXR,/.test(sp));
  const run = read('game/chaosRun.js');
  assert.ok(/const xh = ctx\.spawner\.heldCardSweepXR \? ctx\.spawner\.heldCardSweepXR\(field\) : null;/.test(run));
  assert.ok(/const rect = ctx\.spawner\.heldCardScreenRect\(\);\r?\n\s+if \(rect\) \{\r?\n\s+const hit = field\.paddleSweep\(rect\);/.test(run), 'the flat rect path is unchanged');
});

// ---- 5. the spawner end to end: grab, hold, let go, session end ----

test('held card through the spawner: a controller ray grabs a seated card, the hold carries it, the session end gives the flat card back', async () => {
  sw._reset('');
  quality.setQuality('xr');
  let endFn = null;
  const xr = fakeXr();
  xr.rig.position.set(0, 0, 0); xr.rig.rotation.set(0, 0, 0); xr.rig.updateMatrixWorld(true);
  xr.on = (ev, fn) => { if (ev === 'end') endFn = fn; return () => {}; };
  const scene = new THREE.Scene();
  const camera = new THREE.PerspectiveCamera(90, 1, 0.1, 400);
  const layout = seeded(() => buildLoopLayout());
  const media = {
    hasUserMedia: () => true, stats: () => ({ images: 9, videos: 0, skipped: 0 }),
    draw: () => ({ kind: 'image', name: 'a.webp', acquire: async () => ({ url: '/x/a', release() {} }) }),
    drawKind: () => ({ kind: 'image', name: 'a.webp', acquire: async () => ({ url: '/x/a', release() {} }) }),
    drawLoop: () => null, loopCount: () => 0,
  };
  const sp = createSpawner({ scene, layout, media, renderer: null, camera, xrLink: { xr, createWallCardsXR: cards.createWallCardsXR }, videoLink: false });
  let depth = 40;
  sp.reset(depth);
  const dt = 1 / 30;
  let card = null;
  for (let i = 0; i < 30 * 40 && !card; i++) {
    depth += 9 * dt;
    const f = layout.frameAtDepth(depth);
    camera.position.copy(f.pos); camera.lookAt(f.pos.clone().add(f.tangent)); camera.updateMatrixWorld(true);
    seeded(() => sp.update(camera, depth, dt, i * dt, 1, 15 + i * dt));
    scene.traverse((o) => {
      const r = o.userData && o.userData.rec;
      if (!card && r && o === r.group && r.xrSeat && o.visible && r.contentMat && r.depth - depth < 25 && r.depth - depth > 8) card = r;
    });
    if (i % 3 === 0) await new Promise((res) => setTimeout(res, 3));
  }
  assert.ok(card, 'a seated card came near');
  assert.ok(card.group.children.some((o) => o.name === 'xr-slab'), 'it is a slab');
  // the rig carries the head here: put the rig at the camera so rig space is the head's frame
  xr.rig.position.copy(camera.position); xr.rig.quaternion.copy(camera.quaternion); xr.rig.updateMatrixWorld(true);
  const ctrl = new THREE.PerspectiveCamera();
  ctrl.position.copy(camera.position); ctrl.lookAt(card.group.position); ctrl.updateMatrixWorld(true);
  scene.updateMatrixWorld(true);
  assert.equal(sp.grabAtPointer(0, 0, ctrl), true, 'the ray grabs it');
  assert.equal(sp.isGrabbing(), true);
  // the ray may have met another card first on its way: the one in the hand is the one to follow
  scene.traverse((o) => { const r = o.userData && o.userData.rec; if (r && o === r.group && r.isGrabbed) card = r; });
  assert.ok(card.isGrabbed);
  const start = card.group.position.clone();
  // a card 20 m off glides in under the speed limit (14 m/s), then settles: three seconds
  for (let i = 0; i < 90; i++) {
    xr.rig.position.copy(camera.position); xr.rig.updateMatrixWorld(true);
    ctrl.position.copy(camera.position); ctrl.quaternion.copy(camera.quaternion); ctrl.updateMatrixWorld(true);
    sp.update(camera, depth, dt, 0, 1, 99);
  }
  const want = camera.position.clone().add(new THREE.Vector3(0, 0, -held.HOLD.distance).applyQuaternion(camera.quaternion));
  assert.ok(card.group.position.distanceTo(want) < 0.05, `it came to the controller ray (${card.group.position.distanceTo(want).toFixed(3)} m)`);
  assert.equal(window.__dtrhSlab.source, 'ray', 'it followed the controller ray');
  assert.ok(card.group.position.distanceTo(start) > 1, 'from the wall');
  // the paddle twin answers while presenting (the field presenter is not up in this test, so it defers: null)
  assert.equal(sp.heldCardSweepXR({ paddleSweep: () => ({ popped: 0, defused: 0, flung: 0 }) }), null);
  sp.releaseGrab();
  assert.equal(card.xrSeat.parked, true, 'let go, it hangs where it was');
  const p0 = card.group.position.clone();
  depth += 0.5;
  sp.update(camera, depth, dt, 0, 1, 99);
  assert.ok(card.group.position.distanceTo(p0) < 1e-9, 'and the fall passes it');
  xr.presenting = false;
  endFn();
  assert.equal(card.xrSeat, null);
  assert.equal(card.group.children.some((o) => o.name === 'xr-slab'), false);
  assert.equal(card.group.children[1].visible, true);
  sp.dispose();
  assert.equal(slabM.slabStats(THREE).kit, false, 'session end frees every slab and the kit');
});

// ---- 6. rule zero ----

test('slabs: nothing of lane O is imported when the page is hosted (every new module behind a dynamic import)', () => {
  const dtrh = path.join(here, '..');
  const files = [];
  const walk = (d) => { for (const e of fs.readdirSync(d, { withFileTypes: true })) {
    const p = path.join(d, e.name);
    if (e.isDirectory()) { if (!['tests', 'vendor', 'assets', 'node_modules'].includes(e.name)) walk(p); }
    else if (e.name.endsWith('.js')) files.push(p);
  } };
  walk(dtrh);
  const mine = /(from\s*|import\(\s*)['"][^'"]*cards\/(slab|heldCard|paddle)\.js['"]/;
  for (const f of files) {
    const rel = path.relative(dtrh, f).replace(/\\/g, '/');
    const src = fs.readFileSync(f, 'utf8');
    if (!mine.test(src)) continue;
    // only headset modules may name them, and only modules the desktop app never loads
    assert.ok(/^engine\/xr\//.test(rel), `${rel} names a lane O module`);
  }
  // and those headset modules reach the page only by the existing dynamic imports behind isHosted
  const sp = read('engine/spawner.js'), pu = read('engine/powerupDrops.js');
  assert.ok(!/from '\.\/xr\//.test(sp) && !/from '\.\/xr\//.test(pu));
  assert.ok(/else if \(xrLink == null && !isHosted && XC\) \{/.test(sp) && /if \(xrLink == null && !isHosted\) \{/.test(pu));
  const run = read('game/chaosRun.js');
  assert.ok(!/xr\/cards/.test(run), 'the run brain only calls a spawner method');
  // the field presenter is reached from wallCards by a dynamic import only
  const wc = read('engine/xr/cards/wallCards.js');
  assert.ok(/import\('\.\.\/\.\.\/\.\.\/game\/xrField\.js'\)/.test(wc) && !/from '\.\.\/\.\.\/\.\.\/game\//.test(wc));
});
