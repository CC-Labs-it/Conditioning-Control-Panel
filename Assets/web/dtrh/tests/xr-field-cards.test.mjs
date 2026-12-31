import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* The power-up cards in the headset (VR wave 6, lane J): engine/powerupDrops.js gains thickness, a slow
 * tumble and a set-back glow ONLY while a headset presents (engine/xr/depth/cardDepth.js). Off the headset
 * it must build and move exactly what it always did, so the flat page does not change by a pixel. Proven
 * with the vendored three.js (scene graph only, no renderer), a fake session and a seeded Math.random.
 * Nothing here can say how a card looks inside a headset. */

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

// ---- a small fake page: canvases with a stub 2D context, images that never load ----
function stubCtx() {
  const noop = () => {};
  return {
    fillStyle: '', strokeStyle: '', globalAlpha: 1, font: '', textAlign: '', textBaseline: '', lineWidth: 1, lineJoin: '',
    createRadialGradient: () => ({ addColorStop: noop }), createLinearGradient: () => ({ addColorStop: noop }),
    fillRect: noop, beginPath: noop, moveTo: noop, arcTo: noop, closePath: noop, stroke: noop, fillText: noop,
    measureText: (s) => ({ width: String(s).length * 10 }),
  };
}
const fakeWindow = new EventTarget();
Object.assign(fakeWindow, { innerWidth: 1280, innerHeight: 720, devicePixelRatio: 1 });
globalThis.window = fakeWindow;
globalThis.document = {
  createElement: (tag) => (tag === 'canvas' ? { width: 0, height: 0, style: {}, getContext: () => stubCtx() } : { style: {} }),
  createElementNS: () => ({ style: {}, addEventListener() {}, removeEventListener() {}, set src(v) { this._src = v; }, get src() { return this._src; } }),
  documentElement: { dataset: {} }, addEventListener() {}, removeEventListener() {},
};

const THREE = await import('three');
// wave 9 (lane O): the solid slab is family `slabs`; these tests pin its off path, wave 6's plate and tumble
// (the slab itself is proven in tests/xr-slabs.test.mjs)
(await import('../engine/xr/switches.js'))._reset('?off=slabs,wobble');
const { createPowerupDrops } = await import('../engine/powerupDrops.js');
const { addCardDepth, CARD_DEPTH } = await import('../engine/xr/depth/cardDepth.js');

/** Run the drops with a seeded Math.random; presentingAt(i) says whether the fake headset presents at frame i. */
function run(xrLink, presentingAt = () => false, frames = 460) {
  let seed = 12345;
  const realRandom = Math.random;
  Math.random = () => { seed = (seed * 1103515245 + 12345) % 2147483648; return seed / 2147483648; };
  try {
    const scene = new THREE.Scene();
    const camera = new THREE.PerspectiveCamera();
    const layout = { frameAtDepth: (d) => ({ pos: new THREE.Vector3(0, 0, -d) }) };
    const fake = xrLink && xrLink.xr;
    const drops = createPowerupDrops({
      scene, camera, layout, xrLink,
      getMeta: () => ({ runsCompleted: 60, lifetimeBoonLevels: {} }), canOffer: () => true, synergyBoost: () => 1, onGrab: () => true,
    });
    drops.setSpawnEnabled(true);
    const snaps = [];
    for (let i = 0; i < frames; i++) {
      if (fake) fake.presenting = presentingAt(i);
      drops.update(0.25, i * 0.2, camera.quaternion);
      snaps.push(snapshot(scene));
    }
    return { snaps, drops, scene };
  } finally { Math.random = realRandom; }
}

const r9 = (v) => Math.round(v * 1e9) / 1e9;
/** Everything a renderer reads from the scene: per object its kind, transform, visibility and material. */
function snapshot(scene, { drawnOnly = false } = {}) {
  const out = [];
  scene.updateMatrixWorld(true);
  scene.traverse((o) => {
    if (drawnOnly && !o.visible) return;
    const m = o.material;
    out.push([o.type, o.name, o.visible, o.renderOrder, ...o.matrixWorld.elements.map(r9),
      m ? [m.type, r9(m.opacity), m.color ? m.color.getHex() : null, m.transparent, m.blending, m.side, m.depthWrite, !!m.map] : null,
      o.geometry ? [o.geometry.type, JSON.stringify(o.geometry.parameters || {})] : null]);
  });
  return JSON.stringify(out);
}

test('cards: off the headset the drops build and move exactly what they did, frame for frame', () => {
  const none = run(false);
  const linked = run({ xr: { presenting: false }, addCardDepth });
  assert.ok(none.snaps.some((s) => s.includes('"Group"')), 'a card spawned during the run');
  assert.equal(linked.snaps.length, none.snaps.length);
  for (let i = 0; i < none.snaps.length; i++) assert.equal(linked.snaps[i], none.snaps[i], `frame ${i}`);
  assert.ok(!linked.snaps.some((s) => s.includes('xr-card-plate')), 'no headset part is ever made while nothing presents');
  none.drops.dispose(); linked.drops.dispose();
});

test('cards: in the headset a card has a back plate, a slow tumble and its glow set back; off it again, the flat card', () => {
  const flat = run(false);
  // presents for a stretch once the card is up, then the session ends
  const first = flat.snaps.findIndex((s) => s.includes('"Group"'));
  assert.ok(first > 0);
  const onAt = first + 5, offAt = first + 40;
  const vr = run({ xr: { presenting: false }, addCardDepth }, (i) => i >= onAt && i < offAt);
  let group = null;
  vr.scene.traverse((o) => { if (o.type === 'Group' && o.userData && o.userData.type === 'powerup') group = o; });
  assert.ok(group, 'the card is still up');
  const plate = group.children.find((c) => c.name === 'xr-card-plate');
  assert.ok(plate, 'the headset made its back plate');
  assert.equal(plate.geometry.type, 'BoxGeometry', 'a thin box: the card has thickness');
  assert.ok(Math.abs(plate.geometry.parameters.depth - CARD_DEPTH.thickness) < 1e-12);
  // while presenting the snapshot differs (plate, tumble, glow back) ...
  assert.notEqual(vr.snaps[onAt + 10], flat.snaps[onAt + 10]);
  assert.ok(vr.snaps[onAt + 10].includes('xr-card-plate'));
  // ... and once the session ends every drawn thing is the flat card's again (the hidden plate draws nothing)
  const drawnFlat = (s) => JSON.stringify(JSON.parse(s).filter((row) => row[2] === true && row[1] !== 'xr-card-plate'));
  for (let i = offAt; i < flat.snaps.length; i++) {
    assert.equal(drawnFlat(vr.snaps[i]), drawnFlat(flat.snaps[i]), `frame ${i} after the session`);
  }
  assert.equal(plate.visible, false);
  vr.drops.dispose(); flat.drops.dispose();
});

test('cards: the tumble is a few degrees and slow, the glow sits a real depth behind, dispose frees the plate', () => {
  const group = new THREE.Group();
  const glow = new THREE.Mesh(new THREE.PlaneGeometry(1, 1), new THREE.MeshBasicMaterial());
  glow.position.z = CARD_DEPTH.flatGlowZ;
  group.add(glow);
  const xd = addCardDepth(THREE, { group, w: 2.4, h: 3.05, frameColor: 0x66e0d0, glow });
  const e = new THREE.Euler();
  let maxX = 0, maxY = 0, maxStep = 0, prevY = 0;
  for (let t = 0; t < 30; t += 1 / 72) {
    e.set(0, 0, 0);
    xd.turn(true, e, t);
    maxX = Math.max(maxX, Math.abs(e.x)); maxY = Math.max(maxY, Math.abs(e.y));
    if (t > 0) maxStep = Math.max(maxStep, Math.abs(e.y - prevY) * 72);
    prevY = e.y;
  }
  assert.ok(maxY <= 6.01 * Math.PI / 180 && maxY > 4 * Math.PI / 180, 'a few degrees of yaw');
  assert.ok(maxX <= 4.01 * Math.PI / 180, 'and of pitch');
  assert.ok(maxStep < 0.05, `slow: under 3 degrees a second (${(maxStep * 180 / Math.PI).toFixed(2)})`);
  xd.show(true, 0.8);
  assert.equal(glow.position.z, CARD_DEPTH.glowBackZ);
  assert.ok(xd.plate.visible && Math.abs(xd.plate.material.opacity - 0.8) < 1e-12);
  e.set(0, 0, 0.03); xd.turn(false, e, 3);
  assert.deepEqual([e.x, e.y, e.z], [0, 0, 0.03], 'off the headset nothing is added');
  xd.show(false, 0.8);
  assert.equal(glow.position.z, CARD_DEPTH.flatGlowZ);
  assert.equal(xd.plate.visible, false);
  xd.dispose();
  assert.equal(group.children.includes(xd.plate), false);
});

test('cards: the headset parts reach powerupDrops only by a dynamic import that the desktop app never runs', async () => {
  const fs = await import('node:fs');
  const src = fs.readFileSync(path.join(here, '..', 'engine', 'powerupDrops.js'), 'utf8');
  assert.ok(!/from '\.\/xr\//.test(src), 'no static import of a headset module');
  assert.ok(/if \(xrLink == null && !isHosted\) \{/.test(src), 'the import waits behind isHosted');
  assert.equal((src.match(/import\('\.\/xr\/depth\/cardDepth\.js'\)/g) || []).length, 1);
});
