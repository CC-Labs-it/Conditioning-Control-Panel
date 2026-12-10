import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* Lane B, wave 4: the spiral has real depth along the view axis (option spiraldepth: every point of the disc pushed
 * along its own line of sight into a funnel, the pull building and letting go, the arms running inward, motes riding
 * down the wall, a second sheet for deep, and what the motion level leaves of it), and the pictures a pop puts up
 * show plainly over a watched tile (option poppics). The vendored three.js runs the scene graph and maths only;
 * nothing is drawn, so nothing here says how any of it looks or feels in the headset. */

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
const { loomBandAt, normalizeParams2 } = await import('../../dtrh/shared/loomField.js');
const { createDome, ROOM } = await import('../core/state.js');
const C = await import('../air/curves.js');
const S = await import('../air/spiral.js');
const { mount } = await import('../air/index.js');
const { SPIRALS, OPTIONS, OPTION_DEFAULTS } = await import('../air/effects.js');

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
const clock = { t: 90000, now: () => clock.t };
function spyRenderer() {
  const calls = { compile: 0, initTexture: 0, compiled: [] };
  return { calls, compile(obj) { calls.compile++; calls.compiled.push(obj.name || obj.type); return new Set(); }, initTexture() { calls.initTexture++; },
    xr: { getController: () => new THREE.Group() } };
}
function fakeXr() {
  const rig = new THREE.Group();
  const head = new THREE.PerspectiveCamera(90, 1, 0.05, 100);
  head.position.set(0, ROOM.centreY, 0);
  rig.add(head);
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const hands = { left: new THREE.Group(), right: new THREE.Group() };
  for (const s of ['left', 'right']) { hands[s].userData.tracked = false; rig.add(hands[s]); }
  return { presenting: true, rig, head, headLocked: new THREE.Group(), rigLocked: new THREE.Group(), hands,
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); }, emit(ev, a) { for (const f of [...subs[ev]]) f(a); },
    addRayTarget() { return () => {}; }, haptic() { return 1; } };
}
const DEG = Math.PI / 180;
const pose = (head, yawDeg, pitchDeg, rollDeg = 0) => head.rotation.set(pitchDeg * DEG, yawDeg * DEG, rollDeg * DEG, 'YXZ');
function axisAngle(head, obj) {
  head.updateWorldMatrix(true, false);
  obj.updateWorldMatrix(true, false);
  const h = new THREE.Vector3().setFromMatrixPosition(head.matrixWorld);
  const c = new THREE.Vector3().setFromMatrixPosition(obj.matrixWorld).sub(h).normalize();
  const f = new THREE.Vector3(0, 0, -1).transformDirection(head.matrixWorld);
  return Math.acos(Math.max(-1, Math.min(1, f.dot(c))));
}
function spiral(motion = () => 'full') {
  const xr = fakeXr();
  const scene = new THREE.Scene();
  scene.add(xr.rig);
  const renderer = spyRenderer();
  const sp = S.createNearSpiral({ THREE, renderer, xr, spirals: SPIRALS, createCanvas: stubCanvas, fieldFactory: () => ({ render() {}, canvas: stubCanvas(4, 4) }),
    now: clock.now, motion, rand: seeded(3) });
  sp.warm(scene);
  const run = (sec, each = null, mul = 1) => { const n = Math.round(sec * 90); for (let i = 0; i < n; i++) { clock.t += 1000 / 90; sp.tick(1 / 90, mul); if (each) each(i); } };
  return { xr, scene, renderer, sp, run, U: sp.material.uniforms, UI: sp.inner.material.uniforms, UM: sp.motes.material.uniforms };
}
/** The angle (degrees) the two eyes turn in to meet on a point `z` metres straight ahead, 63 mm apart. */
const vergence = (z) => (2 * Math.atan(0.0315 / z)) / DEG;

// ------------------------------------------------------------------ the funnel's shape
test('the funnel: the rim stays where the disc was, the centre goes to the far point, and the wall only ever narrows on the way', () => {
  assert.deepEqual([...S.DEPTH_CHOICES], ['flat', 'funnel', 'deep']);
  assert.equal(S.DEPTH_DEFAULT, 'funnel');
  for (const name of ['funnel', 'deep']) {
    const far = S.SPIRAL_DEPTHS[name].farM, near = 1.5;
    assert.ok(Math.abs(S.depthScale(1, near, far) - 1) < 1e-12, 'the rim is not pushed');
    assert.ok(Math.abs(S.depthScale(0, near, far) * near - far) < 1e-9, name + ': the centre at ' + far + ' m');
    let lastK = 0, lastRho = Infinity;
    for (let s = 1; s >= 0; s -= 0.01) {
      const k = S.depthScale(s, near, far);
      assert.ok(k >= lastK - 1e-12 && k >= 1, 'deeper toward the centre, never nearer than the disc was');
      const rho = s * k;   // the real radius, in rim radii
      assert.ok(rho <= lastRho + 1e-12, 'the wall narrows toward the far point: a funnel, not a bulb');
      lastK = k; lastRho = rho;
    }
    assert.ok(Math.abs(S.depthScale(0.5, near, far, 0.5) - (1 + (S.depthScale(0.5, near, far) - 1) / 2)) < 1e-12, 'half the pull is half the push');
  }
  assert.equal(S.depthScale(0.2, 1.5, 8, 0), 1, 'no pull: the flat disc');
  assert.equal(S.depthScale(0.2, 1.5, 0), 1, 'flat has no far point');
  // real depth: what the two eyes see. Flat, every point asks for the same vergence; the funnel spreads it widely
  const flat = vergence(1.5), funnelCentre = vergence(8), deepCentre = vergence(16);
  assert.ok(flat > 2.3 && flat < 2.5, 'the disc at 1.5 m: ' + flat.toFixed(2) + ' deg');
  assert.ok(flat - funnelCentre > 1.8, 'funnel: rim to centre differ by ' + (flat - funnelCentre).toFixed(2) + ' deg of vergence');
  assert.ok(flat - deepCentre > 2.1, 'deep: ' + (flat - deepCentre).toFixed(2));
  const mid = vergence(1.5 * S.depthScale(0.5, 1.5, 8));
  assert.ok(mid < flat - 0.5 && mid > funnelCentre + 0.5, 'and the wall half way out sits clearly between them: ' + mid.toFixed(2));
});

test('the squeeze crowds the weave toward the far point, and the far end fades into the dark, both only as the pull builds', () => {
  for (const name of ['funnel', 'deep']) {
    const D = S.SPIRAL_DEPTHS[name];
    assert.equal(S.squeezeAt(0.4, D.squeeze, 0), 0.4, 'no pull: the weave as it is');
    assert.ok(S.squeezeAt(0.4, D.squeeze, 1) > 0.4, 'squeezed: a ring of the weave shows nearer the centre than before');
    assert.ok(Math.abs(S.squeezeAt(1, D.squeeze, 1) - 1) < 1e-12, 'the rim stays the rim');
    assert.equal(S.holeAt(0.01, D.hole, 1), 0, 'dark at the far end: no back wall');
    assert.equal(S.holeAt(0.5, D.hole, 1), 1, 'full on the wall');
    assert.equal(S.holeAt(0.01, D.hole, 0), 1, 'no pull: the weave\'s own centre shows, as it always did');
    // how wide the calm middle is on the near look (112 degrees across): dark inside about 3 degrees, soft to under 25
    const ang = (s) => Math.atan(s * Math.tan(56 * DEG)) / DEG;
    assert.ok(ang(D.hole[0]) > 2 && ang(D.hole[0]) < 4 && ang(D.hole[1]) > 15 && ang(D.hole[1]) < 25, name + ' hole ' + ang(D.hole[0]).toFixed(1) + ' to ' + ang(D.hole[1]).toFixed(1));
  }
});

test('the sheet: a ring on every stop of the rim\'s feather, finer toward the centre, about five thousand triangles', () => {
  const rings = S.sheetRings();
  for (const [r] of S.FEATHER) if (r > 0) assert.ok(rings.includes(r), 'a ring at ' + r);
  assert.equal(rings.at(-1), 1);
  for (let i = 1; i < rings.length; i++) assert.ok(rings[i] > rings[i - 1]);
  assert.ok(rings.filter((r) => r < 0.25).length >= 12, 'at least a dozen rings inside a quarter of the radius, where the depth changes fastest');
  const { sp } = spiral();
  const tri = sp.mesh.geometry.index.count / 3;
  assert.ok(tri > 4000 && tri < 6000, tri + ' triangles a sheet');
  assert.equal(sp.trianglesPerEye('flat'), tri);
  assert.equal(sp.trianglesPerEye('funnel'), tri + 2 * S.SPIRAL_DEPTHS.funnel.motes);
  assert.equal(sp.trianglesPerEye('deep'), 2 * tri + 2 * S.SPIRAL_DEPTHS.deep.motes);
  assert.ok(sp.trianglesPerEye('deep') < 11000, 'deep, the dearest: ' + sp.trianglesPerEye('deep'));
  // the per-vertex rim is the feather: nothing at the outer ring, all of it at the centre
  const f = sp.mesh.geometry.getAttribute('aFeather');
  assert.equal(f.getX(0), 1);
  assert.equal(f.getX(f.count - 1), 0);
  assert.equal(sp.inner.geometry, sp.mesh.geometry, 'the second sheet shares the geometry');
  sp.dispose();
});

test('overdraw: one layer for flat and for funnel, about a fifth of a layer more for deep', () => {
  assert.equal(S.viewCover(112, 45, 45), 1, 'the near disc is wider than a 90 degree view');
  const flat = S.overdrawLayers('flat');
  assert.ok(flat > 0.95 && flat <= 1, 'on the Quest\'s wider view it leaves only the far corners: ' + flat.toFixed(2) + ' of a layer');
  assert.equal(S.overdrawLayers('funnel'), flat, 'pushed along the lines of sight: every line still crosses the wall once, so funnel costs what flat costs');
  const deep = S.overdrawLayers('deep');
  assert.ok(deep - flat > 0.15 && deep - flat < 0.3, 'deep: ' + deep.toFixed(2) + ' layers, ' + (deep - flat).toFixed(2) + ' more');
});

// ------------------------------------------------------------------ inward
test('the depth spiral rolls the way that runs its arms inward, whatever way the Loom itself turns', () => {
  for (const p of SPIRALS) {
    const sign = S.inwardRoll(p);
    assert.ok(sign === 1 || sign === -1);
    // check it against the Loom's own band rule: roll the picture a little that way and a band edge moves in
    const L = normalizeParams2(p).layer;
    const edges = (roll) => { const out = []; let was = loomBandAt(L, 0.3, 1.9 + roll).cov;
      for (let r = 0.3; r < 0.9; r += 0.0002) { const c = loomBandAt(L, r, 1.9 + roll).cov; if (c !== was) { out.push(r); was = c; } } return out; };
    const before = edges(0), after = edges(sign * 0.02);
    const e0 = before[Math.floor(before.length / 2)];                       // an edge in the middle of the wall
    const e1 = after.reduce((best, e) => (Math.abs(e - e0) < Math.abs(best - e0) ? e : best), 99);   // the same edge, rolled
    assert.ok(before.length >= 4 && e1 < e0 && e0 - e1 < 0.01, 'rolled by ' + sign + ' * 0.02 the edge at ' + e0.toFixed(4) + ' came in to ' + e1.toFixed(4));
    assert.equal(S.inwardRoll({ ...p, layer: { ...p.layer, direction: -1 } }), sign, 'the weave winds the same way whichever way the Loom turns it');
  }
});

// ------------------------------------------------------------------ what the motion level leaves
// wave 6 (lane MOTION) changed `reduced`, which the dome's low motion setting sets: "the spiral keeps turning at half
// speed with no travel in depth" (it was half the depth at a third of the turn)
test('motion: full gives the choice, reduced the flat disc turning at half its full rate with nothing in depth, off the flat still spiral', () => {
  for (const name of ['funnel', 'deep']) {
    const D = S.SPIRAL_DEPTHS[name];
    const full = S.depthPlan(name, 'full'), red = S.depthPlan(name, 'reduced'), off = S.depthPlan(name, 'off');
    assert.deepEqual(full, { name, pull: 1, turn: D.turn, buildMs: D.buildMs, motes: D.motes, inner: !!D.inner, grow: true });
    assert.equal(red.pull, 0, 'no travel in depth');
    assert.equal(red.name, name, 'it keeps its depth\'s way of turning');
    assert.ok(Math.abs(red.turn - D.turn * 0.5) < 1e-12 && red.motes === 0 && red.inner === false && red.grow === false);
    assert.ok(Math.abs(S.turnShare(red, 0) - S.turnShare(full, 1) / 2) < 1e-12, 'half the rate it turns at once built in full');
    assert.deepEqual(off, { name: 'flat', pull: 0, turn: 1, buildMs: 0, motes: 0, inner: false, grow: false });
    assert.ok(D.buildMs >= 2000, 'the pull builds over two seconds or more');
    assert.ok(D.turn <= 1 && D.travelS >= 7, 'modest: never above the Loom\'s capped rate, a mote takes seven seconds or more');
  }
  assert.equal(S.depthPlan('flat', 'full').name, 'flat');
  assert.equal(S.depthPlan('nonsense', 'full').name, 'flat');
  const flatRed = S.depthPlan('flat', 'reduced'), flatFull = S.depthPlan('flat', 'full');
  assert.ok(flatRed.turn === flatFull.turn / 2 && flatRed.grow === false && flatFull.grow === true, 'the flat look too: half the turn, no growth');
  assert.ok(S.SPIRAL_DEPTHS.funnel.turn < S.SPIRAL_DEPTHS.deep.turn && S.SPIRAL_DEPTHS.funnel.farM < S.SPIRAL_DEPTHS.deep.farM
    && S.SPIRAL_DEPTHS.funnel.motes < S.SPIRAL_DEPTHS.deep.motes, 'deep pulls harder than funnel in every number');
});

// ------------------------------------------------------------------ a spiral's life
test('funnel: it arrives flat, the pull builds over 2.4 s with the turn, holds, and lets go before the fade ends', () => {
  const { sp, run, U, UM, xr } = spiral();
  pose(xr.head, 0, 0);
  sp.fire(0, { durMs: 6000, rampMs: 1100, opacity: 0.8, look: 'near', depth: 'funnel' });
  assert.equal(U.uPull.value, 0, 'born flat');
  assert.ok(Math.abs(U.uEps.value - 1.5 / 6.5) < 1e-9 && U.uDist.value === 1.5, 'the funnel of the near look: 1.5 m to 8 m');
  const pulls = [], rolls = [];
  let last = sp.mesh.quaternion.clone();
  run(2.4, () => { pulls.push(U.uPull.value); rolls.push(2 * Math.asin(Math.min(1, last.clone().invert().multiply(sp.mesh.quaternion).z)) ); last = sp.mesh.quaternion.clone(); });
  for (let i = 1; i < pulls.length; i++) assert.ok(pulls[i] >= pulls[i - 1] - 1e-12, 'the pull only builds');
  assert.ok(pulls[44] < 0.2, 'half a second in it has barely begun: ' + pulls[44].toFixed(3));
  assert.ok(pulls.at(-1) > 0.999, 'built after 2.4 s');
  const steps = pulls.slice(1).map((p, i) => p - pulls[i]);
  assert.ok(Math.max(...steps) < 0.012, 'no frame moves the pull by more than about a hundredth: ' + Math.max(...steps).toFixed(4));
  // the turn: inward (this weave: clockwise as seen, a negative roll), slow at first, three quarters of the Loom's rate once built
  const rate = sp.stats().rate, inward = sp.stats().inward;
  // (the first few frames are not drawn yet, so the sheet is first placed on about the fourth: measure from the tenth)
  assert.ok(rolls.slice(10).every((r) => Math.sign(r) === inward), 'rolling inward on every frame');
  for (let i = 10; i < rolls.length; i++) {
    const want = Math.abs(rate) * 0.75 * (0.4 + 0.6 * pulls[i]);
    assert.ok(Math.abs(Math.abs(rolls[i]) * 90 - want) < 0.01, 'frame ' + i + ': the turn follows the pull, ' + (Math.abs(rolls[i]) * 90).toFixed(3) + ' against ' + want.toFixed(3));
  }
  const first = Math.abs(rolls[10]) * 90, built = Math.abs(rolls.at(-1)) * 90;
  assert.ok(first < Math.abs(rate) * 0.75 * 0.42, 'it starts at about 0.4 of its turn: ' + first.toFixed(3) + ' rad/s');
  assert.ok(Math.abs(built - Math.abs(rate) * 0.75) < 0.01, 'and reaches 0.75 of the Loom\'s rate: ' + built.toFixed(3) + ' rad/s');
  assert.ok(built <= S.SPIN_CAP * 0.75 + 1e-6);
  // the motes ride while it holds
  assert.ok(sp.motes.visible && sp.motes.geometry.instanceCount === 110, 'the motes are out: ' + sp.motes.geometry.instanceCount);
  assert.equal(sp.inner.visible, false, 'funnel is one sheet');
  assert.equal(sp.stats().layers, 1);
  const flow0 = UM.uFlow.value;
  run(1);
  assert.ok(Math.abs(((UM.uFlow.value - flow0 + 1) % 1) - 1 / 10) < 0.002, 'a mote takes ten seconds for its ride');
  assert.equal(U.uPull.value, 1, 'held');
  // 3.4 s in; the release starts at 5.3 s (0.7 s before the 6 s deadline) and takes 1.5 s
  run(1.8);
  assert.equal(U.uPull.value, 1, 'still held at 5.2 s');
  run(0.9);
  assert.ok(U.uPull.value < 0.75 && U.uPull.value > 0.2, 'letting go at 6.1 s: ' + U.uPull.value.toFixed(2));
  assert.ok(sp.mesh.visible, 'while the spiral itself is still fading');
  run(0.7);
  assert.ok(U.uPull.value < 0.002, 'flat again at 6.8 s, a tenth of a second before the fade ends: ' + U.uPull.value);
  assert.ok(sp.mesh.visible && sp.material.opacity < 0.05, 'the spiral nearly gone: ' + sp.material.opacity.toFixed(3));
  run(0.2);
  assert.ok(!sp.live() && !sp.mesh.visible && !sp.motes.visible && !sp.inner.visible, 'and everything of it is off screen');
  sp.dispose();
});

test('flat is the spiral of wave 3: one disc, no pull, no motes, the Loom\'s own turn', () => {
  const { sp, run, U, xr } = spiral();
  pose(xr.head, 0, 0);
  sp.fire(1, { durMs: 5000, look: 'near', depth: 'flat' });
  let last = sp.mesh.quaternion.clone(), roll = 0;
  run(2, () => { assert.equal(U.uPull.value, 0); assert.ok(!sp.inner.visible && !sp.motes.visible);
    roll = 2 * Math.asin(last.clone().invert().multiply(sp.mesh.quaternion).z); last = sp.mesh.quaternion.clone(); });
  assert.ok(Math.abs(roll * 90 - sp.stats().rate) < 0.02, 'turning at the Loom\'s own signed rate: ' + (roll * 90).toFixed(3));
  assert.equal(sp.stats().shown, 'flat');
  assert.ok(Math.abs(sp.mesh.scale.x - S.sideFor('near') * (0.94 + 0.1 * (3 * 0.16 - 2 * 0.064))) < 0.01, 'and growing as it did');
  sp.dispose();
  // a caller that names no depth gets the flat disc (the option's default is set in effects.js)
  const b = spiral();
  b.sp.fire(0, {});
  b.run(1);
  assert.equal(b.sp.stats().depth, 'flat');
  b.sp.dispose();
});

test('deep: a second sheet well inside the first, turning more slowly, both and the motes rigid on the line of sight', () => {
  const { sp, run, U, UI, xr } = spiral();
  pose(xr.head, 20, -5);
  sp.fire(2, { durMs: 9000, look: 'near', depth: 'deep' });
  let worst = 0, frames = 0;
  let lastO = sp.mesh.quaternion.clone(), lastI = sp.inner.quaternion.clone(), rollO = 0, rollI = 0;
  run(4, (i) => {
    const t = i / 90;
    pose(xr.head, 20 + 100 * Math.sin(t * 2), -5 + 15 * Math.sin(t * 3), 6 * Math.sin(t * 5));
    xr.head.position.set(0.04 * Math.sin(t * 4), ROOM.centreY + 0.02 * Math.cos(t * 2), 0.03 * Math.sin(t));
  });
  // (the poses above are set after the tick of the same frame; measure on frames where the head holds still)
  run(1, () => {
    frames++;
    for (const o of [sp.mesh, sp.inner, sp.motes]) { assert.ok(o.visible, o.name + ' is up'); worst = Math.max(worst, axisAngle(xr.head, o)); }
    rollO = 2 * Math.asin(lastO.clone().invert().multiply(sp.mesh.quaternion).z); lastO = sp.mesh.quaternion.clone();
    rollI = 2 * Math.asin(lastI.clone().invert().multiply(sp.inner.quaternion).z); lastI = sp.inner.quaternion.clone();
  });
  assert.ok(frames === 90 && worst < 1e-6, 'all three centred on the view axis to within rounding: ' + (worst / DEG) + ' deg');
  // and while the head turns fast: placed from the same frame's pose
  let worstTurn = 0;
  for (let i = 0; i < 90; i++) { clock.t += 1000 / 90; pose(xr.head, i * 1.3, 10 * Math.sin(i / 9), 5); sp.tick(1 / 90, 1);
    for (const o of [sp.mesh, sp.inner, sp.motes]) worstTurn = Math.max(worstTurn, axisAngle(xr.head, o)); }
  assert.ok(worstTurn < 1e-6, 'rigid at 117 degrees a second: ' + (worstTurn / DEG) + ' deg');
  assert.equal(sp.stats().layers, 2);
  assert.equal(sp.motes.geometry.instanceCount, 220);
  assert.ok(Math.sign(rollO) === sp.stats().inward && Math.sign(rollI) === sp.stats().inward, 'both sheets run inward');
  assert.ok(Math.abs(Math.abs(rollI) / Math.abs(rollO) - 0.6) < 0.02, 'the inner one at 0.6 of the outer one\'s turn: ' + (rollI / rollO).toFixed(3));
  // where the inner sheet sits: its rim at 5 m, its centre at 30 m, and deeper than the outer wall on every shared line of sight
  const In = S.SPIRAL_DEPTHS.deep.inner, d = 1.5;
  assert.ok(Math.abs(UI.uRimK.value * d - 5) < 1e-9 && Math.abs(UI.uEps.value - 5 / 25) < 1e-9);
  assert.ok(Math.abs(sp.inner.scale.x / sp.mesh.scale.x - In.size) < 1e-9, 'smaller: ' + In.size + ' of the outer width');
  for (let sIn = 0.02; sIn <= 1; sIn += 0.02) {
    const zin = d * S.depthScale(sIn, d * In.nearK, In.farM, 1, In.nearK);
    const zout = d * S.depthScale(sIn * In.size, d, S.SPIRAL_DEPTHS.deep.farM);
    assert.ok(zin > zout * 1.4, 'at ' + sIn.toFixed(2) + ' of the inner radius: ' + zin.toFixed(1) + ' m behind ' + zout.toFixed(1) + ' m');
  }
  assert.ok(Math.abs(d * S.depthScale(1, d * In.nearK, In.farM, 1, In.nearK) - 5) < 1e-9 && Math.abs(d * S.depthScale(0, d * In.nearK, In.farM, 1, In.nearK) - 30) < 1e-9);
  assert.equal(U.uPull.value, 1);
  // ended early (another big effect takes over): the pull lets go with the fade, never after it
  sp.end();
  run(1);
  assert.ok(!sp.live() && U.uPull.value < 0.002 && !sp.inner.visible && !sp.motes.visible);
  // world hold: all three stay where they were born
  pose(xr.head, 0, 0);
  sp.fire(0, { durMs: 9000, look: 'near', depth: 'deep', hold: 'world' });
  run(3.5, (i) => pose(xr.head, i * 0.1, 0));
  for (const o of [sp.mesh, sp.inner, sp.motes]) assert.ok(Math.abs(axisAngle(xr.head, o) / DEG - 31.4) < 0.6, o.name + ' held in the world');
  sp.dispose();
  for (const o of [sp.mesh, sp.inner, sp.motes]) assert.equal(o.parent, null);
});

test('under a reduced motion level (the dome\'s low) the spiral is flat, turns at half its full rate and is bare; under off it is the flat still spiral', () => {
  let level = 'reduced';
  const { sp, run, U, xr } = spiral(() => level);
  pose(xr.head, 0, 0);
  sp.fire(0, { durMs: 12000, look: 'near', depth: 'deep' });
  let last = sp.mesh.quaternion.clone(), roll = 0;
  run(2.4, () => assert.equal(U.uPull.value, 0, 'no travel in depth, ever'));
  run(4.2, () => { roll = 2 * Math.asin(last.clone().invert().multiply(sp.mesh.quaternion).z); last = sp.mesh.quaternion.clone(); });
  assert.equal(U.uPull.value, 0, 'flat');
  assert.ok(!sp.inner.visible && !sp.motes.visible, 'no second sheet and no motes');
  const fullBuilt = Math.abs(sp.stats().rate) * S.SPIRAL_DEPTHS.deep.turn;
  assert.ok(Math.abs(Math.abs(roll) * 90 - fullBuilt / 2) < 0.01, 'turning at half its full rate: ' + (Math.abs(roll) * 90).toFixed(3) + ' against ' + (fullBuilt / 2).toFixed(3) + ' rad/s');
  assert.ok(Math.abs(sp.mesh.scale.x - S.sideFor('near')) < 1e-9, 'and it does not grow toward the eye');
  // the level drops to off under a live spiral: it never jumps, then holds still
  level = 'off';
  const before = U.uPull.value;
  run(1 / 90);
  assert.ok(before - U.uPull.value < 0.01, 'no jump');
  run(2);
  assert.ok(U.uPull.value < 0.002, 'flat');
  const q0 = sp.mesh.quaternion.clone();
  run(0.5);
  assert.ok(q0.angleTo(sp.mesh.quaternion) < 1e-9, 'and still');
  sp.dispose();
  // fired under off: flat from the first frame
  const b = spiral(() => 'off');
  b.sp.fire(0, { durMs: 4000, depth: 'funnel' });
  b.run(3, () => assert.equal(b.U.uPull.value, 0));
  assert.equal(b.sp.stats().shown, 'flat');
  b.sp.dispose();
});

// ------------------------------------------------------------------ the motes
test('a mote closes on the view axis at a steady relative rate, sinks with the wall, floats inside it and is gone before the middle', () => {
  const rand = seeded(11);
  for (let n = 0; n < 60; n++) {
    const seed = [rand(), rand() * 6.283, S.MOTES.birth[0] + (S.MOTES.birth[1] - S.MOTES.birth[0]) * rand(), rand()];
    for (const [near, far] of [[1.5, 8], [1.5, 16], [2.4, 8]]) {
      let last = null;
      for (let u = 0; u < 1; u += 0.02) {
        const m = S.moteAt(seed, u, { nearM: near, farM: far, pull: 1, swirl: -1 });
        assert.ok(m.k >= 1, 'never nearer than the disc was: ' + m.k.toFixed(3));
        assert.ok(m.k <= S.depthScale(m.s, near, far), 'inside the wall, toward the eye');
        if (last) { assert.ok(m.s < last.s && m.k > last.k, 'inward and away, all the way'); assert.ok(m.th <= last.th, 'winding with the roll'); }
        last = m;
      }
      assert.equal(S.moteAt(seed, 0, { nearM: near, farM: far }).alpha, 0, 'born unseen');
      assert.equal(S.moteAt(seed, 0.999999, { nearM: near, farM: far }).alpha < 1e-6, true, 'and gone at the end');
      // where it has faded out for good (the last 5 percent of its fade), it is still outside the dark of the far end
      const gone = S.moteAt(seed, 0.68, { nearM: near, farM: far });
      assert.equal(gone.alpha, 1, 'full until 0.68 of the ride');
      assert.ok(S.moteAt(seed, 0.5, {}).alpha === 1 && S.moteAt(seed, 0.08, {}).alpha < 1, 'rising in over the first sixth');
    }
    assert.equal(S.moteAt(seed, 0.4, { pull: 0 }).alpha, 0, 'no pull, no motes');
    assert.ok(Math.abs(S.moteAt(seed, 0.4, { pull: 0 }).k - 1) < 1e-12, 'and they would sit on the disc');
  }
  // the fastest a mote crosses the view (degrees a second, near look): its birth, on the widest ring
  for (const name of ['funnel', 'deep']) {
    const T = S.SPIRAL_DEPTHS[name].travelS, s = S.MOTES.birth[1], tan56 = Math.tan(56 * DEG);
    const a = Math.atan(s * tan56);
    const degPerS = ((S.MOTES.lambda / T) * s * tan56 * Math.cos(a) ** 2) / DEG;
    assert.ok(degPerS < 13, name + ': ' + degPerS.toFixed(1) + ' degrees a second at most');
  }
});

// ------------------------------------------------------------------ the pop pictures
test('the pop pictures: plain lifts the watched-tile cap off them and gives the glitch a picture that can be seen; faint is wave 3', () => {
  assert.deepEqual([...C.POP_CHOICES], ['plain', 'faint']);
  assert.equal(C.POP_DEFAULT, 'plain');
  assert.equal(C.FOCUS_CAP, 0.5, 'the cap itself stands, for what has no picture');
  assert.equal(C.pictureCap('plain', true), 1);
  assert.equal(C.pictureCap('plain', false), 1);
  assert.equal(C.pictureCap('faint', true), C.FOCUS_CAP);
  assert.equal(C.pictureCap('faint', false), 1);
  assert.deepEqual(C.POP_PICTURES.faint, { cap: 0.5, glitch: { hold: 0.45, mix: 0.35, luma: 1, ground: 1 }, gifwash: { hold: 0.55 } }, 'faint is wave 3\'s numbers exactly');
  const was = C.glitchShare('faint', true), now = C.glitchShare('plain', true);
  assert.ok(was.picture < 0.05, 'wave 3 over a watched tile: ' + (was.picture * 100).toFixed(1) + ' percent of the picture\'s light reached the eye');
  assert.ok(now.picture > 0.45 && now.picture / was.picture > 10, 'now ' + (now.picture * 100).toFixed(0) + ' percent, over ten times as much');
  assert.ok(now.cover < 0.75, 'and the watched tile still shows through it: the sheet covers ' + now.cover.toFixed(2));
  assert.ok(C.POP_PICTURES.plain.gifwash.hold > 0.55 && C.POP_PICTURES.plain.gifwash.hold <= 0.75);
  assert.deepEqual(OPTIONS.poppics, C.POP_CHOICES);
  assert.equal(OPTION_DEFAULTS.poppics, 'plain');
  assert.deepEqual(OPTIONS.spiraldepth, S.DEPTH_CHOICES);
  assert.equal(OPTION_DEFAULTS.spiraldepth, 'funnel');
});

async function mounted(search = '', gifs = true) {
  switches._reset(search);
  const scene = new THREE.Scene();
  const world = new THREE.Group();
  scene.add(world);
  const xr = fakeXr();
  scene.add(xr.rig);
  const dome = createDome();
  const renderer = spyRenderer();
  let n = 0;
  const asked = [];
  const media = { asked, async pick({ kind, count = 1 }) { asked.push(kind); if (kind === 'gif' && !gifs) return [];
    return Array.from({ length: count }, () => ({ id: 'm' + (n++), kind, url: 'https://ccp.assets/x/' + n + '.png', remote: false })); }, release() {} };
  const img = { naturalWidth: 800, naturalHeight: 600, width: 800, height: 600 };
  const air = await mount({ THREE, renderer, scene, world, xr, dome, media, rand: seeded(5), wordsRoute: false,
    effectsOptions: { createCanvas: stubCanvas, loadImage: (u, d) => d(img), fieldFactory: () => ({ render() {} }), now: clock.now,
      bubbleOptions: { createCanvas: stubCanvas, loadImage: (u, d) => d(img) } } });
  const run = (sec) => { const k = Math.round(sec * 90); for (let i = 0; i < k; i++) { clock.t += 1000 / 90; scene.updateMatrixWorld(true); xr.emit('frame', 1 / 90); } };
  const settle = async () => { for (let i = 0; i < 4; i++) await new Promise((r) => setTimeout(r, 0)); };
  return { air, fx: air.api.parts.effects, dome, xr, renderer, run, settle, media };
}
const watch = (dome) => dome.setFocus({ id: 't1', kind: 'video', dir: { x: 0, y: 0, z: -1 }, distance: 3, pinned: false, media: null });

test('mounted, a tile watched: the flash picture, the glitch and the gif wash come at full strength, the pink wash and the spiral stay capped', async () => {
  const s = await mounted('?off=bubbles');   // no bubbles: nothing pops on its own, so every effect here is the one the test fired
  const { fx } = s;
  assert.ok(s.renderer.calls.compiled.includes('dome-spiral') && s.renderer.calls.compiled.includes('dome-spiral-motes'), 'the sheet and the motes are compiled at mount');
  const opts = Object.fromEntries(switches.listOptions().map((o) => [o.name, o]));
  assert.deepEqual(opts.spiraldepth.choices, ['flat', 'funnel', 'deep']);
  assert.equal(opts.spiraldepth.value, 'funnel');
  assert.deepEqual(opts.poppics.choices, ['plain', 'faint']);
  assert.equal(opts.poppics.value, 'plain');
  watch(s.dome);
  s.run(2.5);
  assert.ok(Math.abs(fx.mul - 0.5) < 0.01 && Math.abs(fx.picMul - 1) < 0.01, 'watched: the plain washes at half, the pictures at all of it');
  const W = fx.presenter.world, pics = () => fx.batch.slots.filter((t) => t.live);
  const kill = (name) => { for (let i = 0; i < 40 && fx.washBusy(); i++) s.run(0.5); s.run(1.2); return s.air.api.fire(name); };
  // the flash pictures (a batch of this lane's own from the owner's second pass: b-w4-flash.test.mjs)
  assert.equal(kill('flash'), 'flash');
  await s.settle();
  s.run(1.6);
  assert.ok(pics().length >= 3, 'the flash pictures are up: ' + pics().length);
  assert.ok(Math.max(...pics().map((t) => t.alpha)) > 0.95, 'at full strength over the watched tile: ' + Math.max(...pics().map((t) => t.alpha)).toFixed(2));
  assert.equal(W.pool.tiles.filter((t) => t.active).length, 0, 'and the payload layer\'s small tile is no longer used');
  // the glitch: its sheet at 0.85, its picture most of the sheet
  assert.equal(kill('glitch'), 'glitch');
  await s.settle();
  s.run(1.2);
  const drain = W.shells.braindrain.uniforms;
  assert.ok(Math.abs(drain.uOpacity.value - 0.85) < 0.01, 'the glitch\'s sheet: ' + drain.uOpacity.value.toFixed(2));
  assert.ok(drain.uMapOn.value > 0.5 && drain.uMapMix.value === 0.92 && drain.uLuma.value === 0.4 && drain.uAlphaA.value === 0.55, 'and its picture: mix, grey and ground as POP_PICTURES says');
  assert.ok(fx.presenter.state.glitch.until > 0, 'with the slow colour split over it');
  // the gif wash
  assert.equal(kill('gifwash'), 'gifwash');
  await s.settle();
  s.run(1.4);
  assert.ok(Math.abs(W.shells.gifwash.uniforms.uOpacity.value - 0.7) < 0.01, 'the gif wash: ' + W.shells.gifwash.uniforms.uOpacity.value.toFixed(2));
  // what has no picture keeps the cap
  assert.equal(kill('pink'), 'pink');
  s.run(1.4);
  assert.ok(Math.abs(W.shells.pink.uniforms.uOpacity.value - 0.42 * 0.5) < 0.01, 'the pink wash at half of its 0.42: ' + W.shells.pink.uniforms.uOpacity.value.toFixed(3));
  assert.equal(kill('spiral'), 'spiral');
  s.run(1.6);
  assert.ok(Math.abs(fx.near.material.opacity - 0.8 * 0.5) < 0.01, 'the spiral at half of its 0.8: ' + fx.near.material.opacity.toFixed(2));
  assert.equal(fx.near.stats().depth, 'funnel', 'and it is the funnel, the option\'s default');
  assert.ok(s.air.api.stats().effects.poppics === 'plain' && s.air.api.stats().effects.picMul === 1);
  // the kit's own disc has no picture either
  switches.setOption('spiral', 'kit');
  assert.equal(kill('spiral'), 'spiral');
  s.run(1.6);
  assert.ok(fx.presenter.state.holds.spiral.ch.to > 0);
  assert.ok(W.discs.spiral.mesh.material.opacity <= 0.8 * 0.85 * 0.5 + 0.01, 'the kit disc keeps the cap too: ' + W.discs.spiral.mesh.material.opacity.toFixed(2));
  switches.setOption('spiral', 'near');
  // the surfacing still takes everything down, pictures included
  s.dome.setFocus(null);
  s.dome.surface();
  s.run(3.5);
  assert.ok(fx.picMul < 0.02 && fx.mul < 0.02, 'quiet');
  assert.equal(s.air.api.fire('glitch'), null, 'and nothing fires after it');
  s.air.dispose();
});

test('mounted, poppics faint: the same pops over a watched tile are wave 3 again', async () => {
  const s = await mounted('?off=bubbles&opt=poppics:faint,spiraldepth:flat');
  const { fx } = s;
  watch(s.dome);
  s.run(2.5);
  assert.ok(Math.abs(fx.picMul - 0.5) < 0.01, 'the pictures capped at half again');
  const W = fx.presenter.world;
  s.run(1.2);
  s.air.api.fire('flash');
  await s.settle();
  s.run(1.6);
  const top = Math.max(...fx.batch.slots.filter((t) => t.live).map((t) => t.alpha));
  assert.ok(Math.abs(top - 0.5) < 0.03, 'the flash pictures at half: ' + top.toFixed(2));
  for (let i = 0; i < 40 && fx.washBusy(); i++) s.run(0.5);
  s.run(1.2);
  s.air.api.fire('glitch');
  await s.settle();
  s.run(1.2);
  const drain = W.shells.braindrain.uniforms;
  assert.ok(Math.abs(drain.uOpacity.value - 0.45 * 0.5) < 0.01, 'the glitch\'s sheet: ' + drain.uOpacity.value.toFixed(3));
  assert.ok(drain.uMapMix.value === 0.35 && drain.uLuma.value === 1 && drain.uAlphaA.value === 1, 'and its picture a faint grey under a dark sheet, as the Descent draws it');
  for (let i = 0; i < 40 && fx.washBusy(); i++) s.run(0.5);
  s.run(1.2);
  s.air.api.fire('spiral');
  s.run(2);
  assert.equal(fx.near.stats().shown, 'flat', 'spiraldepth flat from the address bar');
  assert.ok(!fx.near.inner.visible && !fx.near.motes.visible);
  s.air.dispose();
});

test('a pool with no GIF in it (Scrolller alone): the gif wash takes a still and comes up, where it used to stay away', async () => {
  const s = await mounted('?off=bubbles', false);
  const { fx } = s;
  s.run(2.5);
  s.media.asked.length = 0;
  assert.equal(s.air.api.fire('gifwash'), 'gifwash');
  await s.settle();
  await s.settle();
  s.run(1.4);
  assert.deepEqual(s.media.asked, ['gif', 'still'], 'a GIF first, then a still');
  const u = fx.presenter.world.shells.gifwash.uniforms;
  assert.ok(Math.abs(u.uOpacity.value - 0.7) < 0.01, 'the wash is up: ' + u.uOpacity.value.toFixed(2));
  assert.equal(s.air.api.stats().effects.refused.picture, 0, 'and nothing was refused');
  s.air.dispose();
});

test('a preset can hand in its own spirals: the weave, the count and the tint of the motes all follow that one value', async () => {
  switches._reset('');
  const scene = new THREE.Scene(), world = new THREE.Group(), xr = fakeXr(), dome = createDome();
  scene.add(world); scene.add(xr.rig);
  const mine = [{ layer: { style: 'log', arms: 5, turns: 2, duty: 0.5, colors: ['#39ff9d', '#000000'] }, speed: 2, bg: { kind: 'solid', color: '#020a04' } }];
  const air = await mount({ THREE, renderer: spyRenderer(), scene, world, xr, dome, media: { pick: async () => [], release() {} }, rand: seeded(5), wordsRoute: false,
    effectsOptions: { createCanvas: stubCanvas, loadImage: (u, d) => d(null), fieldFactory: () => ({ render() {} }), now: clock.now, spirals: mine,
      bubbleOptions: { createCanvas: stubCanvas, loadImage: (u, d) => d(null) } } });
  const fx = air.api.parts.effects;
  assert.equal(fx.near.maps.length, 1, 'one spiral woven: the preset\'s');
  clock.t += 3000;
  air.api.fire('spiral');
  for (let i = 0; i < 300; i++) { clock.t += 1000 / 90; scene.updateMatrixWorld(true); xr.emit('frame', 1 / 90); }
  const tint = fx.near.motes.material.uniforms.uTint.value;
  assert.ok(tint.g > tint.r && tint.g > tint.b, 'the motes take the preset\'s green, lifted toward white');
  air.dispose();
});

// wave 6 (lane MOTION): the dome's low motion setting switched on under a deep spiral that has built in full
test('switched to low under a built deep spiral: the pull lets go over about a second and the turn eases to half, never a jump', () => {
  let level = 'full';
  const { sp, run, U, xr } = spiral(() => level);
  pose(xr.head, 0, 0);
  sp.fire(0, { durMs: 20000, look: 'near', depth: 'deep' });
  let last = sp.mesh.quaternion.clone();
  const rolls = [], pulls = [];
  const track = () => { rolls.push(Math.abs(2 * Math.asin(last.clone().invert().multiply(sp.mesh.quaternion).z)) * 90); last = sp.mesh.quaternion.clone(); pulls.push(U.uPull.value); };
  run(7, track);
  assert.ok(U.uPull.value > 0.999, 'built in full');
  const fullRate = rolls.at(-1);
  level = 'reduced';
  rolls.length = 0; pulls.length = 0;
  run(2, track);
  for (let i = 1; i < rolls.length; i++) assert.ok(Math.abs(rolls[i] - rolls[i - 1]) < 0.02, 'frame ' + i + ': the rate eases, ' + rolls[i - 1].toFixed(3) + ' to ' + rolls[i].toFixed(3));
  for (let i = 1; i < pulls.length; i++) assert.ok(pulls[i] <= pulls[i - 1] + 1e-12 && pulls[i - 1] - pulls[i] < 0.03, 'the pull only lets go, gently');
  assert.ok(pulls[60] > 0.05, 'not at once: ' + pulls[60].toFixed(3) + ' after 2/3 s');
  assert.ok(pulls[100] < 0.002, 'flat after about a second: ' + pulls[100].toFixed(4));
  assert.ok(Math.abs(rolls.at(-1) - fullRate / 2) < 0.01, 'turning at half: ' + rolls.at(-1).toFixed(3) + ' against ' + fullRate.toFixed(3));
  assert.ok(!sp.motes.visible && !sp.inner.visible, 'bare');
});
