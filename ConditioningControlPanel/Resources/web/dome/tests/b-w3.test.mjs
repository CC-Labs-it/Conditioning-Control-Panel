import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* Lane B, wave 3: the spiral follows the view rigidly (placed from this frame's head pose, so the angle between the
 * view axis and its centre is zero on every frame while the head turns), the subliminals are seen (9 frames by
 * default, riding the line of sight, a word as likely as a picture, a plate under the word) and the one-frame screen
 * flash (option subflash) with its comfort rules. The vendored three.js runs the scene graph and maths only; nothing
 * is drawn, so nothing here says how any of it looks or feels in the headset. */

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
const { payloadWeights, pickPayload } = await import('../air/curves.js');
const S = await import('../air/spiral.js');
const SUB = await import('../air/subliminal.js');
const F = await import('../air/flash.js');
const { mount } = await import('../air/index.js');
const { SPIRALS, OPTIONS, OPTION_DEFAULTS } = await import('../air/effects.js');

function seeded(seed = 7) { let s = seed >>> 0; return () => { s = (s * 1664525 + 1013904223) >>> 0; return s / 4294967296; }; }
function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, lineJoin: 'miter', globalCompositeOperation: 'source-over', shadowBlur: 0, shadowColor: '',
    textAlign: 'left', textBaseline: 'alphabetic', drawn: 0, plates: 0, strokes: 0,
    measureText(s) { return { width: String(s).length * 60 * (parseInt(this.font.match(/(\d+)px/)?.[1] || '100', 10) / 100) }; },
    fillText() { this.drawn++; }, strokeText() { this.strokes++; }, drawImage() { this.drawn++; }, stroke() {}, fill() { this.plates++; }, clearRect() {}, fillRect() {}, strokeRect() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, arc() {}, closePath() {}, clip() {}, translate() {}, rotate() {}, scale() {},
    getImageData: () => ({ data: new Uint8ClampedArray(4) }), putImageData() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
const clock = { t: 50000, now: () => clock.t };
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
/** The angle (rad) between the head's view axis and the line from the head to an object's centre, in world space. */
function axisAngle(head, obj) {
  head.updateWorldMatrix(true, false);
  obj.updateWorldMatrix(true, false);
  const h = new THREE.Vector3().setFromMatrixPosition(head.matrixWorld);
  const c = new THREE.Vector3().setFromMatrixPosition(obj.matrixWorld).sub(h).normalize();
  const f = new THREE.Vector3(0, 0, -1).transformDirection(head.matrixWorld);
  return Math.acos(Math.max(-1, Math.min(1, f.dot(c))));
}

// ------------------------------------------------------------------ the spiral follows the view
test('followPose: the disc sits on the view axis at its distance, faces the eye and carries the spin about that axis', () => {
  const r = seeded(3);
  for (let i = 0; i < 200; i++) {
    const q = new THREE.Quaternion().setFromEuler(new THREE.Euler((r() - 0.5) * 3, (r() - 0.5) * 6.2, (r() - 0.5) * 1.2, 'YXZ'));
    const hp = new THREE.Vector3(r() - 0.5, 1.6 + r() * 0.3, r() - 0.5);
    const spin = r() * 6.28;
    const pos = new THREE.Vector3(), out = new THREE.Quaternion();
    S.followPose(hp, q, 1.5, spin, pos, out);
    const f = new THREE.Vector3(0, 0, -1).applyQuaternion(q);
    assert.ok(pos.clone().sub(hp).sub(f.clone().multiplyScalar(1.5)).length() < 1e-12, 'on the axis, 1.5 m out');
    const want = q.clone().multiply(new THREE.Quaternion().setFromAxisAngle(new THREE.Vector3(0, 0, 1), spin));
    assert.ok(Math.abs(Math.abs(out.dot(want)) - 1) < 1e-12, 'head orientation, then the spin about the view axis');
    const n = new THREE.Vector3(0, 0, 1).applyQuaternion(out);
    assert.ok(n.dot(f) < -1 + 1e-12, 'its face looks straight back at the eye');
  }
});

test('follow is the default and rigid: while the head turns fast, the spiral centre stays on the view axis on every frame', () => {
  assert.deepEqual([...S.HOLD_CHOICES], ['follow', 'world']);
  assert.equal(S.HOLD_DEFAULT, 'follow');
  assert.equal(OPTION_DEFAULTS.spiralhold, 'follow');
  const xr = fakeXr();
  const scene = new THREE.Scene();
  scene.add(xr.rig);
  xr.rig.position.set(0.3, -0.2, 0.1);
  xr.rig.rotation.set(0, 0.4, 0);                 // a rig that is not at the origin, to keep the spaces honest
  const sp = S.createNearSpiral({ THREE, renderer: spyRenderer(), xr, spirals: SPIRALS, createCanvas: stubCanvas,
    fieldFactory: () => ({ render() {}, canvas: stubCanvas(4, 4) }), now: clock.now });
  sp.warm(scene);
  pose(xr.head, 10, 5);
  sp.fire(0, { durMs: 6000, rampMs: 600, opacity: 0.8, look: 'near' });
  assert.equal(sp.stats().hold, 'follow', 'no hold given: follow');
  assert.equal(sp.mesh.parent, xr.rig);
  let worst = 0, frames = 0;
  // 3 s at 90 Hz: yaw sweeps 120 degrees a second one way then back, pitch bobs, the head rolls a little
  for (let i = 0; i < 270; i++) {
    clock.t += 1000 / 90;
    const t = i / 90;
    pose(xr.head, 10 + 120 * (t < 1.5 ? t : 3 - t), 5 + 20 * Math.sin(t * 4), 8 * Math.sin(t * 3));
    xr.head.position.set(0.05 * Math.sin(t * 5), ROOM.centreY + 0.03 * Math.cos(t * 2), 0.04 * Math.sin(t));
    sp.tick(1 / 90, 1);
    if (!sp.mesh.visible) continue;
    frames++;
    worst = Math.max(worst, axisAngle(xr.head, sp.mesh));
  }
  assert.ok(frames > 200, 'up for most of the run: ' + frames);
  assert.ok(worst < 1e-6, 'the view axis and the spiral centre agree to within rounding on every frame: ' + (worst / DEG) + ' deg');
  assert.equal(sp.stats().follows >= frames, true, 'placed on every visible frame');
  // world: born where the head looked, then the head turns away from it
  pose(xr.head, 0, 0);
  sp.fire(1, { durMs: 6000, rampMs: 600, look: 'near', hold: 'world' });
  for (let i = 0; i < 90; i++) { clock.t += 1000 / 90; pose(xr.head, i * 0.5, 0); sp.tick(1 / 90, 1); }
  assert.ok(Math.abs(axisAngle(xr.head, sp.mesh) / DEG - 44.5) < 0.6, 'world: held where it was born while the head turned 44.5 degrees');
  sp.dispose();
});

// ------------------------------------------------------------------ the subliminals
test('subliminal frames: 2, 4, 6, 9, 14, 22 and gentle, 9 by default', () => {
  assert.deepEqual([...SUB.SUB_FRAMES], ['2', '4', '6', '9', '14', '22', 'gentle']);
  assert.equal(SUB.SUB_DEFAULT, '9');
  assert.equal(OPTION_DEFAULTS.subframes, '9');
  for (const v of ['2', '4', '6', '9', '14', '22']) assert.deepEqual(SUB.subMode(v), { gentle: false, frames: Number(v) });
  assert.equal(SUB.subMode('gentle').gentle, true);
  assert.equal(SUB.subMode('22', 'reduced').gentle, true, 'a motion level below full still asks for gentle');
  assert.equal(SUB.subMode(undefined).frames, 9);
});

test('a subliminal rides the line of sight on every frame it shows, and a word sits on a soft plate that never reaches the canvas edge', () => {
  const xr = fakeXr();
  const sub = SUB.createSubliminal({ THREE, renderer: spyRenderer(), xr, createCanvas: stubCanvas, now: clock.now, allow: () => true });
  pose(xr.head, 0, 0);
  assert.ok(sub.showWord('DROP'));
  let vis = 0, worst = 0;
  for (let i = 0; i < 14; i++) {
    clock.t += 1000 / 90;
    pose(xr.head, i * 2, i * 0.5);      // 180 degrees a second
    sub.tick(1);
    if (sub.mesh.visible) { vis++; worst = Math.max(worst, axisAngle(xr.head, sub.mesh)); }
  }
  assert.equal(vis, 9, 'nine frames by default');
  assert.ok(worst < 1e-6, 'centred on the view axis on every frame: ' + worst);
  assert.equal(sub.stats().framesShown, 9);
  assert.equal(sub.stats().words, 1);
  const ctx = stubCanvas(4, 4).getContext();   // a fresh one to read what a word draws
  const sub2 = SUB.createSubliminal({ THREE, renderer: spyRenderer(), xr, now: clock.now, allow: () => true,
    createCanvas: (w, h) => (w === SUB.WORD_CANVAS.w ? { width: w, height: h, getContext: () => ctx } : stubCanvas(w, h)) });
  sub2.showWord('QUIET MIND');
  assert.equal(ctx.plates, 1, 'one plate under the letters');
  assert.ok(ctx.strokes >= 1, 'a dark rim round the letters');
  assert.ok(ctx.drawn >= 3, 'two glow passes and a clean pass');
  for (const w of [0, 120, 600, 900, 2000]) {
    const { rx, ry } = SUB.plateSize(w);
    assert.ok(rx < SUB.WORD_CANVAS.w / 2 && ry < SUB.WORD_CANVAS.h / 2, 'the plate fades out inside the canvas: no card edge');
    assert.ok(rx >= Math.min(SUB.WORD_CANVAS.w / 2 - 4, w / 2), 'and spans the word');
  }
  assert.equal(SUB.PLATE.stops.at(-1)[1], 0, 'nothing at the plate\'s rim');
  sub.dispose(); sub2.dispose();
});

test('wave 4: a subliminal is always a word, and as many bubbles carry one as carried a word or a picture before', () => {
  for (let d = 0; d <= 1.0001; d += 0.05) {
    const w = payloadWeights(d);
    assert.equal(w.subpic, undefined, 'no picture subliminal at depth ' + d.toFixed(2));
    // wave 3 gave the word and the picture 2.25 falling to 2.1 each; the word now carries both
    assert.ok(w.subword >= 4.2 - 1e-9 && w.subword <= 4.5 + 1e-9, 'depth ' + d.toFixed(2) + ': ' + w.subword);
  }
  const r = seeded(11);
  let words = 0, pics = 0, all = 0;
  for (let i = 0; i < 40000; i++) { const k = pickPayload(0.5, r, false); all++; if (k === 'subword') words++; else if (k === 'subpic') pics++; }
  assert.equal(pics, 0, 'no bubble is dealt a picture subliminal');
  const w = payloadWeights(0.5), sum = Object.values(w).reduce((a, b) => a + b, 0);
  assert.ok(Math.abs(words / all - w.subword / sum) < 0.01, `words ${words} of ${all}`);
});

// ------------------------------------------------------------------ the screen flash
test('flashPlan: one frame when on and full motion, a swell when gentle, nothing when off or under motion off', () => {
  assert.deepEqual([...F.FLASH_CHOICES], ['on', 'off']);
  assert.equal(F.FLASH_DEFAULT, 'on');
  assert.deepEqual(OPTIONS.subflash, F.FLASH_CHOICES);
  assert.equal(OPTION_DEFAULTS.subflash, 'on');
  assert.equal(F.flashPlan('on', false, 'full'), 'frame');
  assert.equal(F.flashPlan('off', false, 'full'), 'none');
  assert.equal(F.flashPlan('on', true, 'full'), 'swell', 'gentle option: never a one-frame flash');
  assert.equal(F.flashPlan('on', false, 'reduced'), 'swell', 'motion below full: never a one-frame flash');
  assert.equal(F.flashPlan('on', true, 'off'), 'none');
  assert.equal(F.flashPlan(undefined, false), 'frame', 'default on');
  assert.ok(F.FLASH.swellInMs >= 300 && F.FLASH.swellOutMs >= 300, 'the swell keeps the comfort floors');
  assert.equal(F.swellAlpha(0), 0);
  assert.ok(F.swellAlpha(F.FLASH.swellInMs) > 0.95);
  assert.ok(F.swellAlpha(F.FLASH.swellInMs + F.FLASH.swellOutMs) < 0.01);
  for (let ms = 0; ms < 60; ms += 11) assert.ok(F.swellAlpha(ms) < 0.25, 'no jump in its first frames');
});

test('the flash shows on exactly one frame, costs nothing idle, asks the comfort guard and stands down with dim and focus', () => {
  const xr = fakeXr();
  let allowed = true, asked = [];
  const fl = F.createFlash({ THREE, xr, now: clock.now, allow: (a) => { asked.push(a); return allowed; } });
  assert.equal(fl.mesh.parent, xr.head, 'hung on the head: it covers the whole view');
  assert.equal(fl.mesh.visible, false, 'idle: not drawn');
  assert.ok(fl.mesh.geometry.index.count / 3 < 200, 'a small sphere: ' + fl.mesh.geometry.index.count / 3 + ' triangles');
  const run = (n, mul = 1, dim = 0) => { const seen = []; for (let i = 0; i < n; i++) { clock.t += 1000 / 90; fl.tick(mul, dim); seen.push(fl.mesh.visible ? fl.material.opacity : 0); } return seen; };
  assert.ok(fl.trigger('frame'));
  assert.equal(asked.at(-1), 1, 'asked as a whole-view change');
  const seen = run(6);
  assert.equal(seen.filter((o) => o > 0).length, 1, 'exactly one frame');
  assert.ok(Math.abs(seen[0] - F.FLASH.peak) < 1e-9, 'and that is the first one');
  assert.ok(fl.trigger('frame'));
  assert.ok(Math.abs(run(1, 0.5, 1)[0] - F.FLASH.peak * 0.5 * (1 - F.FLASH.dimK)) < 1e-9, 'half under focus, dimmed with the room');
  run(2);
  allowed = false;
  assert.equal(fl.trigger('frame'), false, 'refused by the comfort guard: skipped');
  assert.equal(run(3).filter((o) => o > 0).length, 0, 'never queued');
  allowed = true;
  assert.ok(fl.trigger('swell'));
  const sw = run(Math.ceil((F.FLASH.swellInMs + F.FLASH.swellOutMs) / (1000 / 90)) + 4);
  const lit = sw.filter((o) => o > 0).length;
  assert.ok(lit > 90, 'the swell lasts about a second: ' + lit + ' frames');
  assert.ok(Math.max(...sw) <= F.FLASH.swellPeak + 1e-9, 'soft');
  assert.equal(sw.at(-1), 0, 'and it ends');
  assert.equal(fl.trigger('none'), false);
  assert.deepEqual(fl.stats(), { shown: 2, swells: 1, refused: 1, skipped: 1, frames: 2 + lit });
  fl.dispose();
  assert.equal(fl.mesh.parent, null);
});

// ------------------------------------------------------------------ through the door
test('mounted: a subliminal washes the view for its first frame only, subflash off never, gentle swells, and the stats count it all', async () => {
  switches._reset('');
  const scene = new THREE.Scene();
  const world = new THREE.Group();
  scene.add(world);
  const xr = fakeXr();
  scene.add(xr.rig);
  const dome = createDome();
  const renderer = spyRenderer();
  const air = await mount({ THREE, renderer, scene, world, xr, dome, media: { pick: async () => [], release() {} }, rand: seeded(5), wordsRoute: false,
    effectsOptions: { createCanvas: stubCanvas, loadImage: (u, d) => d({ naturalWidth: 256, naturalHeight: 256 }), fieldFactory: () => ({ render() {} }), now: clock.now,
      bubbleOptions: { createCanvas: stubCanvas, loadImage: (u, d) => d({ naturalWidth: 256, naturalHeight: 256 }) } } });
  const fx = air.api.parts.effects;
  assert.ok(renderer.calls.compiled.includes('dome-subflash'), 'the flash program is compiled at mount');
  const run = (n) => { const out = []; for (let i = 0; i < n; i++) { clock.t += 1000 / 90; scene.updateMatrixWorld(true); xr.emit('frame', 1 / 90);
    out.push({ word: fx.sub.mesh.visible, flash: fx.flash.mesh.visible }); } return out; };
  run(3);
  clock.t += 2000;
  air.api.fire('subword');
  let f = run(14);
  assert.equal(f.filter((x) => x.word).length, 9, 'nine frames of word');
  assert.equal(f.filter((x) => x.flash).length, 1, 'one frame of flash');
  assert.ok(f.findIndex((x) => x.flash) === f.findIndex((x) => x.word), 'on the word\'s first frame');
  assert.ok(fx.flash.mesh.renderOrder < fx.sub.mesh.renderOrder, 'drawn under the word, so the word reads on that frame too');
  switches.setOption('subflash', 'off');
  clock.t += 2000;
  air.api.fire('subword');
  f = run(14);
  assert.equal(f.filter((x) => x.word).length, 9);
  assert.equal(f.filter((x) => x.flash).length, 0, 'subflash off: no flash');
  switches.setOption('subflash', 'on');
  switches.setOption('subframes', 'gentle');
  clock.t += 2000;
  air.api.fire('subword');
  f = run(200);
  const lit = f.filter((x) => x.flash).length;
  const gentleWord = f.filter((x) => x.word).length;
  assert.ok(lit > 60, 'gentle: a slow swell, never a one-frame flash (' + lit + ' frames)');
  switches.setOption('subframes', '9');
  // wave 4: an old caller that still asks for the picture subliminal gets a word, at once and without a picture
  clock.t += 2000;
  const before = fx.sub.stats().words;
  assert.equal(air.api.fire('subpic'), 'subword', 'the retired payload fires as a word');
  await new Promise((r) => setTimeout(r, 0));
  run(12);
  assert.equal(fx.sub.stats().words, before + 1, 'the subliminal landed as a word');
  const s = air.api.stats().effects;
  assert.equal(s.sub.framesShown, 9 + 9 + gentleWord + 9, 'every frame a subliminal was on screen is counted');
  assert.equal(s.flash.shown, 2, 'flashes shown: the first word and the last one');
  assert.equal(s.flash.swells, 1);
  assert.equal(s.flash.skipped, 1, 'the one with subflash off');
  assert.equal(typeof s.flash.refused, 'number');
  assert.equal(s.refused.picture, 0, 'and no picture was asked for');
  assert.equal(s.fired.subpic, undefined);
  air.dispose();
});
