import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* Lane CLICK (ship wave): the owner, wearing the dome, "sometimes the bubbles arent clickable ( i think might be a
 * layering issue )". Measured in the emulated headset: a press on a bubble the eye sees clearly was taken by a flash
 * picture whenever the hand's ray crossed one on the way (the hand sits below and aside of the eye, so near a
 * picture's edge the two lines part), or by a picture fading in or out that the bubble showed through. The fix: a
 * press goes to what the eye sees on top. A picture at least BATCH.coverAlpha solid drawn over a bubble (as the eye
 * sees it, whatever their distances, since the pictures have no depth test) keeps the press; a bubble the eye sees
 * uncovered wins over any picture on the hand's ray; a press pops the very bubble the ray entered; and the air keeps
 * a press log the director can read on the real headset. These tests drive the targets the way the kit session
 * does (engine/xr/session.js pressPointer: every ray target cast, nearest first, the first onRay that answers true
 * keeps the press). Nothing here is drawn, so nothing says how it looks or feels in the headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});
if (!globalThis.window) { const w = new EventTarget(); Object.assign(w, { innerWidth: 1280, innerHeight: 720 }); globalThis.window = w; }
if (!globalThis.document) {
  const el = () => ({ style: { setProperty() {}, removeProperty() {} }, classList: { add() {}, remove() {}, toggle() {}, contains: () => false },
    appendChild(c) { return c; }, setAttribute() {}, addEventListener() {}, removeEventListener() {}, querySelector: () => null });
  globalThis.document = { createElement: el, documentElement: el(), body: el(), addEventListener() {}, querySelectorAll: () => [] };
}

const THREE = await import('../../dtrh/vendor/three/three.module.min.js');
const switches = await import('../../dtrh/engine/xr/switches.js');
const { createDome, ROOM } = await import('../core/state.js');
const B = await import('../air/flashbatch.js');
const { createBubbleField } = await import('../air/bubbles.js');
const { mount } = await import('../air/index.js');
const { BUBBLES } = await import('../air/curves.js');

function seeded(seed = 7) { let s = seed >>> 0; return () => { s = (s * 1664525 + 1013904223) >>> 0; return s / 4294967296; }; }
function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, lineJoin: 'miter', globalCompositeOperation: 'source-over', shadowBlur: 0, shadowColor: '',
    textAlign: 'left', textBaseline: 'alphabetic', letterSpacing: '0px',
    measureText(s) { return { width: String(s).length * 6 }; },
    fillText() {}, strokeText() {}, drawImage() {}, stroke() {}, fill() {}, clearRect() {}, fillRect() {}, strokeRect() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, arc() {}, closePath() {}, clip() {}, translate() {}, rotate() {}, scale() {},
    getImageData: () => ({ data: new Uint8ClampedArray(4) }), putImageData() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
const clock = { t: 900000, now: () => clock.t };
const V = (x = 0, y = 0, z = 0) => new THREE.Vector3(x, y, z);

function fakeXr() {
  const rig = new THREE.Group();
  const head = new THREE.PerspectiveCamera(90, 1, 0.05, 100);
  head.position.set(0, ROOM.centreY, 0);
  rig.add(head);
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const hands = { left: new THREE.Group(), right: new THREE.Group() };
  for (const s of ['left', 'right']) { hands[s].userData.tracked = false; rig.add(hands[s]); }
  const targets = [];
  return { presenting: true, rig, head, headLocked: new THREE.Group(), rigLocked: new THREE.Group(), hands, targets,
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); }, emit(ev, a) { for (const f of [...subs[ev]]) f(a); },
    addRayTarget(t) { targets.push(t); return () => { const i = targets.indexOf(t); if (i >= 0) targets.splice(i, 1); }; }, haptic() { return 1; } };
}
// two fixed controllers, as three's WebXRManager hands them out (the press log listens on them)
function fakeRenderer() {
  const ctl = [new THREE.Group(), new THREE.Group()];
  return { ctl, compile() { return new Set(); }, initTexture() {}, xr: { getController: (i) => ctl[i] } };
}

/** The kit session's press road (engine/xr/session.js hitTargets + pressPointer): every target cast, nearest first. */
function pressRoad(xr, origin, dir, hand = 'right', pointerId = 1) {
  const rc = new THREE.Raycaster(origin, dir.clone().normalize());
  const hits = [];
  for (const t of xr.targets) { const h = rc.intersectObject(t.object3D, true)[0]; if (h) hits.push({ t, h }); }
  hits.sort((a, b) => a.h.distance - b.h.distance);
  for (const { t, h } of hits) {
    if (t.onRay({ phase: 'down', uv: null, point: h.point.clone(), distance: h.distance, pointerId, hand }) === true) return { target: t, hits: hits.length };
  }
  return { target: null, hits: hits.length };
}
function hoverRoad(xr, origin, dir, pointerId = 1) {
  const rc = new THREE.Raycaster(origin, dir.clone().normalize());
  const hits = [];
  for (const t of xr.targets) { const h = rc.intersectObject(t.object3D, true)[0]; if (h) hits.push({ t, h }); }
  hits.sort((a, b) => a.h.distance - b.h.distance);
  if (hits[0]) hits[0].t.onRay({ phase: 'hover', uv: null, point: hits[0].h.point.clone(), distance: hits[0].h.distance, pointerId, hand: 'right' });
  return hits[0] ? hits[0].t : null;
}

async function mounted() {
  switches._reset('');
  const scene = new THREE.Scene();
  const world = new THREE.Group();
  scene.add(world);
  const xr = fakeXr();
  scene.add(xr.rig);
  const dome = createDome();
  const renderer = fakeRenderer();
  let n = 0;
  const media = { async pick({ kind, count = 1 }) { return Array.from({ length: count }, () => ({ id: 'm' + (n++), kind, url: 'https://ccp.assets/x/' + n + '.png', remote: false })); }, release() {} };
  const img = { naturalWidth: 800, naturalHeight: 600, width: 800, height: 600 };
  const air = await mount({ THREE, renderer, scene, world, xr, dome, media, rand: seeded(11), wordsRoute: false,
    effectsOptions: { createCanvas: stubCanvas, loadImage: (u, d) => d(img), fieldFactory: () => ({ render() {} }), now: clock.now,
      bubbleOptions: { createCanvas: stubCanvas, loadImage: (u, d) => d(img) } } });
  const run = (sec) => { const k = Math.round(sec * 90); for (let i = 0; i < k; i++) { clock.t += 1000 / 90; scene.updateMatrixWorld(true); xr.emit('frame', 1 / 90); } };
  const settle = async () => { for (let i = 0; i < 6; i++) await new Promise((r) => setTimeout(r, 0)); };
  const fx = air.api.parts.effects, field = air.api.parts.bubbles.field;
  const bubbleTarget = () => xr.targets.find((t) => t.object3D === air.api.parts.bubbles.mesh);
  /** Put a flash batch up and let it settle (pictures fully up, at rest). */
  const picturesUp = async () => { air.api.fire('flash'); await settle(); run(1.6); return fx.batch.slots.filter((s) => s.live && s.alpha > 0.99); };
  /** One bubble, live, at a world point (the world group sits at the origin here), every other one gone. */
  const onlyBubble = (p, r = 0.12, k = 0) => {
    for (const b of field.list) b.state = 'dead';
    const b = field.list[k];
    Object.assign(b, { state: 'live', x: p.x, y: p.y, z: p.z, r, scale: 1, alpha: 1, by: null });
    scene.updateMatrixWorld(true);
    return b;
  };
  const eye = () => xr.head.getWorldPosition(V());
  return { air, fx, field, xr, scene, world, dome, renderer, run, settle, picturesUp, onlyBubble, eye, bubbleTarget };
}
/** A picture's point (rig space is world space here): its middle plus shares of its half-width and half-height. */
const picPoint = (s, a, b) => V(s.quad.c[0] + a * s.quad.r[0] + b * s.quad.u[0], s.quad.c[1] + a * s.quad.r[1] + b * s.quad.u[1], s.quad.c[2] + a * s.quad.r[2] + b * s.quad.u[2]);

// ------------------------------------------------------------------ the pure halves
test('a picture covers what the eye sees through it, at any distance, only when it is at least half solid', () => {
  assert.equal(B.BATCH.coverAlpha, 0.5);
  assert.ok(B.BATCH.coverAlpha > B.BATCH.hitAlpha, 'a picture can still be clicked away long before it hides anything');
  // one picture 2 m ahead, a metre wide and tall, facing the eye at the origin
  const s = { live: true, alpha: 1, quad: { c: [0, 0, -2], r: [0.5, 0, 0], u: [0, 0.5, 0] } };
  assert.equal(B.coveringSlot([s], [0, 0, 0], [0, 0, -1]), s, 'straight through its middle');
  const toward = (x, y, z) => { const L = Math.hypot(x, y, z); return [x / L, y / L, z / L]; };
  assert.equal(B.coveringSlot([s], [0, 0, 0], toward(0.45, 0, -2)), s, 'near its edge');
  assert.equal(B.coveringSlot([s], [0, 0, 0], toward(0.55, 0, -2)), null, 'just past its edge');
  assert.equal(B.coveringSlot([s], [0, 0, 0], toward(0.2, 0, -1)), s, 'a point nearer than the picture is still under it (the pictures have no depth test)');
  assert.equal(B.coveringSlot([s], [0, 0, 0], [0, 0, 1]), null, 'nothing behind the eye');
  for (const [alpha, covers] of [[0.49, false], [0.5, true], [0.24, false], [0.06, false]]) {
    assert.equal(!!B.coveringSlot([{ ...s, alpha }], [0, 0, 0], [0, 0, -1]), covers, 'alpha ' + alpha);
  }
  assert.equal(B.coveringSlot([{ ...s, live: false }], [0, 0, 0], [0, 0, -1]), null, 'a gone picture covers nothing');
  assert.equal(B.coveringSlot([{ ...s, dismissedAt: 1200 }], [0, 0, 0], [0, 0, -1]), null, 'nor one already sent away, on its quick out');
  assert.equal(B.coveringSlot([{ ...s, alpha: 0.3 }], [0, 0, 0], [0, 0, -1], 0.2) !== null, true, 'the threshold is a parameter');
});

test('the bubble field can turn a bubble down for a ray, and then the next one on the ray is the hit', () => {
  const f = createBubbleField({ rand: seeded(3) });
  for (const b of f.list) b.state = 'dead';
  Object.assign(f.list[0], { state: 'live', x: 0, y: 0, z: -2, r: 0.1, scale: 1 });
  Object.assign(f.list[1], { state: 'live', x: 0, y: 0, z: -4, r: 0.1, scale: 1 });
  const o = { x: 0, y: 0, z: 0 }, d = { x: 0, y: 0, z: -1 };
  assert.equal(f.nearestToRay(o, d).bubble.i, 0);
  assert.ok(Math.abs(f.nearestToRay(o, d).t - 1.9) < 1e-9, 'its real ball: the film');
  assert.equal(f.nearestToRay(o, d).near, false);
  const asked = [];
  const hit = f.nearestToRay(o, d, (b, t, near) => { asked.push([b.i, +t.toFixed(2), near]); return b.i !== 0; });
  assert.equal(hit.bubble.i, 1);
  assert.deepEqual(asked.sort(), [[0, 1.9, false], [1, 3.9, false]]);
  assert.equal(f.nearestToRay(o, d, () => false), null);
  assert.equal(f.nearestToRay(o, { x: 1, y: 0, z: 0 }), null, 'a ray past both');
});

// ------------------------------------------------------------------ through the door, on the session's road
test('the hand ray crosses a solid picture that, from the eye, is not over the bubble: the bubble pops and the picture stays', async () => {
  const s = await mounted();
  const live = await s.picturesUp();
  assert.ok(live.length >= 3, live.length + ' pictures up');
  const pic = live[0];
  const e = s.eye();
  // the eye sees the bubble just past the picture's right edge, 4 m out; the hand's ray to it crosses the picture
  // well inside its edge (the hand sits below and aside of the eye, as a controller at the hip does)
  const past = picPoint(pic, 1.2, 0);
  const B4 = e.clone().add(past.clone().sub(e).normalize().multiplyScalar(4));
  const inside = picPoint(pic, 0.85, 0);
  const hand = inside.clone().add(inside.clone().sub(B4).normalize().multiplyScalar(1.8));
  const bubble = s.onlyBubble(B4, 0.12);
  assert.equal(B.coveringSlot(s.fx.batch.slots, [e.x, e.y, e.z], B4.clone().sub(e).normalize().toArray()), null, 'the eye sees the bubble uncovered');
  const pickT = s.fx.batch.pick(hand.toArray(), B4.clone().sub(hand).normalize().toArray());
  assert.ok(pickT && pickT.slot === pic && pickT.t < hand.distanceTo(B4) - 0.5, 'the hand ray does cross the picture, nearer than the bubble');
  const dismissedBefore = s.fx.batch.stats().dismissed;
  const got = pressRoad(s.xr, hand, B4.clone().sub(hand));
  assert.equal(got.target, s.bubbleTarget(), 'the bubble keeps the press');
  assert.ok(bubble.state === 'pop' && bubble.by === 'ray', 'and pops');
  assert.equal(s.fx.batch.stats().dismissed, dismissedBefore, 'the picture is not sent away: one press, one thing');
  assert.ok(pic.live && pic.dismissedAt == null);
  assert.ok(s.fx.batch.stats().yields >= 1, 'the picture let the ray pass');
  s.air.dispose();
});

test('a solid picture drawn over a bubble, nearer or farther, keeps the press, and the bubble is no ray target there', async () => {
  const s = await mounted();
  const live = await s.picturesUp();
  const e = s.eye();
  let claimed = 0;
  for (const [dist, pic] of [[4, live[1]], [1.4, live[2]]]) {   // behind a picture, and nearer than one (drawn under it all the same)
    const dir = picPoint(pic, 0.2, -0.1).sub(e).normalize();
    const P = e.clone().addScaledVector(dir, dist);
    const bubble = s.onlyBubble(P, 0.12);
    // the hand below and aside of the eye, its ray through the bubble's middle and through the picture
    const X = picPoint(pic, -0.2, 0.1);
    const hand = dist > 2 ? X.clone().add(X.clone().sub(P).normalize().multiplyScalar(1.9)) : P.clone().add(P.clone().sub(X).normalize().multiplyScalar(1.1));
    const aim = P.clone().sub(hand);
    assert.ok(s.fx.batch.pick(hand.toArray(), aim.clone().normalize().toArray()), dist + ' m: the hand ray crosses the picture');
    assert.ok(hand.distanceTo(e) < 0.6, 'a hand within reach: ' + hand.distanceTo(e).toFixed(2) + ' m from the eye');
    const rc = new THREE.Raycaster(hand, aim.clone().normalize());
    assert.equal(rc.intersectObject(s.air.api.parts.bubbles.mesh, true).length, 0, dist + ' m: the covered bubble is not a hit, so the ray rests on the picture');
    const before = s.fx.batch.stats().dismissed;
    const got = pressRoad(s.xr, hand, aim);
    assert.equal(got.target.object3D, s.fx.batch.mesh, dist + ' m: the picture the eye sees takes the press');
    assert.equal(s.fx.batch.stats().dismissed, before + 1);
    claimed++;
    assert.equal(bubble.state, 'live', dist + ' m: the bubble under the picture does not pop');
  }
  assert.equal(claimed, 2);
  s.air.dispose();
});

test('a picture the eye sees over a bubble but the hand ray passes beside leaves the bubble to the press', async () => {
  const s = await mounted();
  const live = await s.picturesUp();
  let checked = 0;
  for (const pic of live) {
    const e = s.eye();
    const P = e.clone().add(picPoint(pic, 0.8, 0).sub(e).normalize().multiplyScalar(4));   // under the picture, near its edge
    const X = picPoint(pic, 1.35, 0);                                                      // the hand ray passes the plane outside it
    const hand = X.clone().add(X.clone().sub(P).normalize().multiplyScalar(1.9));
    const dir = P.clone().sub(hand).normalize();
    if (s.fx.batch.pick(hand.toArray(), dir.toArray())) continue;   // another picture of the batch is in the way: not this case
    const bubble = s.onlyBubble(P, 0.12);
    assert.ok(B.coveringSlot(s.fx.batch.slots, [e.x, e.y, e.z], P.clone().sub(e).normalize().toArray()), 'the eye sees a picture over it');
    const got = pressRoad(s.xr, hand, dir);
    assert.equal(got.target, s.bubbleTarget(), 'the bubble keeps the press (it does not fall through to the tile behind)');
    assert.equal(bubble.state, 'pop');
    checked++;
  }
  assert.ok(checked >= 1, checked + ' pictures checked');
  s.air.dispose();
});

test('a picture fading in or out that the bubble shows through does not take the press; at half solid it does', async () => {
  const s = await mounted();
  const live = await s.picturesUp();
  const pic = live[2];
  const e = s.eye();
  // the eye sees the bubble through the picture, and the hand's ray to it crosses the picture too
  const P = e.clone().add(picPoint(pic, 0.1, -0.1).sub(e).normalize().multiplyScalar(3.5));
  const X = picPoint(pic, -0.1, 0.1);
  const hand = X.clone().add(X.clone().sub(P).normalize().multiplyScalar(1.9));
  for (const [alpha, bubbleWins] of [[0.24, true], [0.27, true], [0.49, true], [0.5, false], [1, false]]) {
    const bubble = s.onlyBubble(P, 0.12);
    for (const x of s.fx.batch.slots) if (x.live) x.alpha = x === pic ? alpha : 0;   // as the batch's tick leaves it on that frame
    assert.ok(s.fx.batch.pick(hand.toArray(), P.clone().sub(hand).normalize().toArray()), 'the hand ray crosses the picture');
    const before = s.fx.batch.stats().dismissed;
    const got = pressRoad(s.xr, hand, P.clone().sub(hand), 'left', 0);
    if (bubbleWins) {
      assert.equal(got.target, s.bubbleTarget(), 'alpha ' + alpha + ': the bubble showing through takes it');
      assert.equal(bubble.state, 'pop');
      assert.equal(s.fx.batch.stats().dismissed, before, 'and the faint picture is left alone');
    } else {
      assert.equal(got.target.object3D, s.fx.batch.mesh, 'alpha ' + alpha + ': the picture takes it');
      assert.equal(bubble.state, 'live', 'the picture hides the bubble, which stays');
      assert.equal(s.fx.batch.stats().dismissed, before + 1, 'and the picture is sent away');
    }
    pic.dismissedAt = null;
  }
  s.air.dispose();
});

test('with no picture up a press pops the bubble the ray entered, not the one nearest that point', async () => {
  const s = await mounted();
  s.run(0.5);
  const big = s.onlyBubble(V(0, ROOM.centreY, -3), 0.17, 0);
  // a small one beside it, off the ray, whose middle is nearer the ray's entry point on the big one
  const small = s.field.list[1];
  Object.assign(small, { state: 'live', x: -0.3, y: ROOM.centreY, z: -2.9, r: 0.085, scale: 1, alpha: 1, by: null });
  const o = V(-0.15, ROOM.centreY, 0), d = V(0, 0, -1);
  const entry = s.field.nearestToRay(o, d);
  assert.equal(entry.bubble, big, 'the ray meets the big one only');
  const ep = o.clone().addScaledVector(d, entry.t);
  assert.ok(ep.distanceTo(V(small.x, small.y, small.z)) < ep.distanceTo(V(big.x, big.y, big.z)), 'yet the small one sits nearer that point');
  const got = pressRoad(s.xr, o, d);
  assert.equal(got.target, s.bubbleTarget());
  assert.ok(big.state === 'pop' && big.by === 'ray', 'the one under the ray pops');
  assert.equal(small.state, 'live', 'the one beside it is left');
  s.air.dispose();
});

test('the press log counts what took each trigger press, and for a miss how far it was and whether the ray had just been on a bubble', async () => {
  const s = await mounted();
  const ctl = s.renderer.ctl;
  const aimCtl = (g, from, to) => { g.position.copy(from); g.quaternion.setFromUnitVectors(V(0, 0, -1), to.clone().sub(from).normalize()); g.updateMatrixWorld(true); };
  const fire = (i, hand) => ctl[i].dispatchEvent({ type: 'selectstart', data: { handedness: hand } });
  s.run(0.3);
  const e = s.eye();
  const hand = e.clone().add(V(0.22, -0.42, -0.28));
  // 1: on a bubble
  const P = V(0.3, ROOM.centreY + 0.2, -3);
  s.onlyBubble(P, 0.12);
  aimCtl(ctl[1], hand, P);
  pressRoad(s.xr, hand, P.clone().sub(hand));
  fire(1, 'right');
  let log = s.air.api.pressLog();
  assert.deepEqual([log.presses, log.bubble, log.picture, log.other], [1, 1, 0, 0]);
  assert.equal(log.last[0].took, 'bubble');
  assert.equal(log.last[0].hand, 'right');
  // 2: the ray rested on a bubble, then the press came 2.5 degrees past its film's edge (beyond the aim margin)
  const Q = V(-0.4, ROOM.centreY + 0.1, -3.5);
  const q = s.onlyBubble(Q, 0.1);
  assert.equal(hoverRoad(s.xr, hand, Q.clone().sub(hand)), s.bubbleTarget(), 'the ray on it first');
  const dir = Q.clone().sub(hand).normalize();
  const side = V().crossVectors(dir, V(0, 1, 0)).normalize();
  const edgeDeg = Math.asin(0.1 / hand.distanceTo(Q)) / (Math.PI / 180);
  const off = dir.clone().applyAxisAngle(side, -(edgeDeg + 2.5) * Math.PI / 180);
  const Q2 = hand.clone().add(off.multiplyScalar(4));
  aimCtl(ctl[1], hand, Q2);
  const got = pressRoad(s.xr, hand, Q2.clone().sub(hand));
  assert.notEqual(got.target, s.bubbleTarget(), 'missed');
  fire(1, 'right');
  log = s.air.api.pressLog();
  assert.deepEqual([log.presses, log.bubble, log.other], [2, 1, 1]);
  assert.equal(q.state, 'live');
  assert.ok(Math.abs(log.last[1].missDeg - 2.5) < 0.15, 'the miss is 2.5 degrees past its edge: ' + log.last[1].missDeg);
  assert.deepEqual(log.missDeg, [0, 0, 0, 1, 0], 'in the 2 to 4 degree bucket');
  assert.deepEqual(log.missEdgesDeg, [0.5, 1, 2, 4]);
  assert.equal(log.hoverLost, 1, 'and the ray was on it a moment before');
  assert.ok(log.last[1].hoverMs >= 0 && log.last[1].hoverMs < 250);
  // 3: a press on a picture
  const live = await s.picturesUp();
  const pic = live[0];
  for (const b of s.field.list) b.state = 'dead';
  const at = picPoint(pic, 0, 0);
  aimCtl(ctl[0], hand, at);
  const got3 = pressRoad(s.xr, hand, at.clone().sub(hand), 'left', 0);
  assert.equal(got3.target.object3D, s.fx.batch.mesh);
  fire(0, 'left');
  log = s.air.api.pressLog();
  assert.deepEqual([log.presses, log.bubble, log.picture, log.other], [3, 1, 1, 1]);
  assert.equal(log.last[2].took, 'picture');
  assert.equal(s.air.api.stats().press.presses, 3, 'the summary rides in stats() too');
  // the log hands back copies, and it stops listening with the air
  log.last.length = 0;
  assert.equal(s.air.api.pressLog().last.length, 3);
  s.air.dispose();
  fire(1, 'right');
  assert.equal(s.air.api.pressLog().presses, 3, 'no listener left on the controllers');
});

// ------------------------------------------------------------------ the aim margin (director's call)
const DEGR = Math.PI / 180;
/** A unit direction from o that passes gapDeg outside the film's edge of a bubble of radius r at P (in the x-z turn). */
function pastEdge(o, P, r, gapDeg, axis = V(0, 1, 0)) {
  const dir = P.clone().sub(o).normalize();
  const edge = Math.asin(r / o.distanceTo(P));
  return dir.applyAxisAngle(axis, edge + gapDeg * DEGR);
}
function field2() {
  const f = createBubbleField({ rand: seeded(5) });
  for (const b of f.list) b.state = 'dead';
  return f;
}

test('the aim margin is one named number beside the other bubble numbers, 1.5 degrees from the film edge', () => {
  assert.equal(BUBBLES.aimMarginDeg, 1.5);
  const f = field2();
  const P = V(0, 0, -3);
  Object.assign(f.list[0], { state: 'live', x: P.x, y: P.y, z: P.z, r: 0.1, scale: 1 });
  const o = V(0, 0, 0);
  const inside = f.nearestToRay(o, pastEdge(o, P, 0.1, 1.4));
  assert.ok(inside && inside.bubble === f.list[0] && inside.near === true, 'inside the margin: on the bubble');
  assert.ok(Math.abs(inside.gapDeg - 1.4) < 1e-6, 'its gap ' + inside.gapDeg);
  assert.ok(inside.t > 2.5 && inside.t < 3, 'the beam ends about at the bubble: ' + inside.t.toFixed(2));
  assert.equal(f.nearestToRay(o, pastEdge(o, P, 0.1, 1.6)), null, 'just outside it: no bubble');
  assert.equal(f.nearestToRay(o, pastEdge(o, P, 0.1, 1.4), null, 0), null, 'with no margin asked for: only a real entry');
  assert.ok(f.nearestToRay(o, pastEdge(o, P, 0.1, 1.0), null, 1.2), 'the margin is a parameter');
  assert.equal(f.nearestToRay(o, pastEdge(o, P, 0.1, 1.0).negate()), null, 'nothing behind the ray');
  // the same angle forgives more at a distance: a far bubble is as easy to hit as a near one
  const P8 = V(0, 0, -8);
  Object.assign(f.list[0], { x: P8.x, y: P8.y, z: P8.z });
  assert.ok(f.nearestToRay(o, pastEdge(o, P8, 0.1, 1.4)), 'at 8 m too');
  // a bubble still growing is poppable and gets the margin; one popping does not
  Object.assign(f.list[0], { state: 'grow', scale: 0.5, x: P.x, y: P.y, z: P.z });
  assert.ok(f.nearestToRay(o, pastEdge(o, P, 0.1 * 0.6, 1.4)), 'a growing one, from its drawn edge');
  f.list[0].state = 'pop';
  assert.equal(f.nearestToRay(o, pastEdge(o, P, 0.1, 0.5)), null, 'a popping one is gone');
});

test('a real entry beats any near miss, and among near misses the smallest angular gap wins', () => {
  const f = field2();
  const o = V(0, 0, 0);
  const A = V(0, 0, -5), N = V(0.16, 0, -2);
  Object.assign(f.list[0], { state: 'live', x: A.x, y: A.y, z: A.z, r: 0.1, scale: 1 });
  Object.assign(f.list[1], { state: 'live', x: N.x, y: N.y, z: N.z, r: 0.1, scale: 1 });
  // a ray entering A's real ball near its rim, and passing N (nearer) by under a degree
  const d = V(0.019, 0, -1).normalize();
  const gapN = Math.atan2(V().crossVectors(N, d).length(), N.dot(d)) / DEGR - Math.asin(0.1 / N.length()) / DEGR;
  assert.ok(gapN > 0 && gapN < 1.5, 'N is a near miss at ' + gapN.toFixed(2) + ' deg');
  const hit = f.nearestToRay(o, d);
  assert.ok(hit.bubble === f.list[0] && hit.near === false, 'the farther bubble the ray really enters wins');
  // two near misses: the farther one is passed closer by angle (0.3 deg), the nearer one wider (about 0.5), on the
  // other side of the ray; the smaller gap wins, not the nearer bubble
  Object.assign(f.list[0], { x: 0, y: 0, z: -6 });
  const d2 = pastEdge(o, V(0, 0, -6), 0.1, 0.3);
  const near2 = V(0.075, 0, -2);
  Object.assign(f.list[1], { x: near2.x, y: near2.y, z: near2.z });
  const gap2 = Math.atan2(V().crossVectors(near2, d2).length(), near2.dot(d2)) / DEGR - Math.asin(0.1 / near2.length()) / DEGR;
  assert.ok(gap2 > 0.4 && gap2 < 1.5, 'the nearer one is a near miss too, at ' + gap2.toFixed(2));
  const g1 = f.nearestToRay(o, d2);
  assert.ok(g1.near && g1.bubble === f.list[0], 'the smaller gap wins (' + g1.gapDeg.toFixed(2) + ' deg), not the nearer bubble');
  assert.ok(Math.abs(g1.gapDeg - 0.3) < 1e-6);
  // and a near miss the caller turns down leaves the other
  const g2 = f.nearestToRay(o, d2, (b) => b !== f.list[0]);
  assert.ok(!g2 || g2.bubble === f.list[1]);
});

test('on the session road a near miss gets the hover (the beam shortens onto it) and pops on the press', async () => {
  const s = await mounted();
  s.run(0.5);
  const e = s.eye();
  const hand = e.clone().add(V(0.22, -0.42, -0.28));
  const P = V(-0.3, ROOM.centreY + 0.25, -3.2);
  const b = s.onlyBubble(P, 0.1);
  const d = pastEdge(hand, P, 0.1, 1.2);
  const rc = new THREE.Raycaster(hand, d);
  const h = rc.intersectObject(s.air.api.parts.bubbles.mesh, true)[0];
  assert.ok(h, 'the bubbles answer the cast');
  assert.ok(Math.abs(h.distance - hand.distanceTo(P)) < 0.25, 'and the beam ends at the bubble: ' + h.distance.toFixed(2) + ' of ' + hand.distanceTo(P).toFixed(2));
  assert.equal(hoverRoad(s.xr, hand, d), s.bubbleTarget(), 'the hover is on it');
  const got = pressRoad(s.xr, hand, d);
  assert.equal(got.target, s.bubbleTarget());
  assert.ok(b.state === 'pop' && b.by === 'ray', 'it pops');
  // and 1.7 degrees out it does not
  const b2 = s.onlyBubble(P, 0.1, 1);
  assert.notEqual(pressRoad(s.xr, hand, pastEdge(hand, P, 0.1, 1.7)).target, s.bubbleTarget());
  assert.equal(b2.state, 'live');
  s.air.dispose();
});

test('a near miss never beats a solid picture the ray truly meets: the picture keeps the press', async () => {
  const s = await mounted();
  const live = await s.picturesUp();
  let checked = 0;
  for (const pic of live) {
    const e = s.eye();
    const hand = e.clone().add(V(0.15, -0.35, -0.2));
    const X = picPoint(pic, 0, 0);
    const dir = X.clone().sub(hand).normalize();
    // a bubble beyond the picture, 0.8 degrees off the ray (past the film's edge): a near miss
    const side = V().crossVectors(dir, V(0, 1, 0)).normalize();
    const L = 4.2, r = 0.1;
    const P = hand.clone().add(dir.clone().applyAxisAngle(side, Math.asin(r / L) + 0.8 * DEGR).multiplyScalar(L));
    const bubble = s.onlyBubble(P, r);
    const nm = s.field.nearestToRay(hand, dir);
    assert.ok(nm && nm.near, 'the ray only passes near the bubble');
    if (!s.fx.batch.pick(hand.toArray(), dir.toArray())) continue;
    const before = s.fx.batch.stats().dismissed;
    const got = pressRoad(s.xr, hand, dir);
    assert.equal(got.target && got.target.object3D, s.fx.batch.mesh, 'the picture takes the press');
    assert.equal(s.fx.batch.stats().dismissed, before + 1, 'and leaves');
    assert.equal(bubble.state, 'live', 'one press, one thing: the bubble stays');
    checked++;
    pic.dismissedAt = null;
  }
  assert.ok(checked >= 1, checked + ' pictures checked');
  s.air.dispose();
});

test('a panel the ray meets nearer than a near-missed bubble keeps the press', async () => {
  const s = await mounted();
  s.run(0.5);
  const e = s.eye();
  const hand = e.clone().add(V(0.2, -0.4, -0.25));
  const P = V(0.1, ROOM.centreY + 0.1, -3.5);
  const b = s.onlyBubble(P, 0.12);
  const d = pastEdge(hand, P, 0.12, 1.0);
  // a card-like panel a metre out across the ray (the kit panels are ray targets that answer true on a press)
  const panel = new THREE.Mesh(new THREE.PlaneGeometry(0.6, 0.4), new THREE.MeshBasicMaterial());
  panel.position.copy(hand).addScaledVector(d, 1);
  panel.lookAt(hand);
  s.scene.add(panel);
  s.scene.updateMatrixWorld(true);
  let panelPresses = 0;
  const off = s.xr.addRayTarget({ object3D: panel, onRay: (ev) => { if (ev.phase === 'down') panelPresses++; return true; } });
  const got = pressRoad(s.xr, hand, d);
  assert.equal(got.target.object3D, panel, 'the panel, nearer, keeps it');
  assert.equal(panelPresses, 1);
  assert.equal(b.state, 'live');
  off();
  assert.equal(pressRoad(s.xr, hand, d).target, s.bubbleTarget(), "with the panel gone the near miss is the bubble's");
  s.air.dispose();
});
