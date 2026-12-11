// Pass 19, lane COMET (owner 2026-12-10: "meaby we could even have them shoot at the cards whne they point in the hud"):
// a trigger press on a pointable panel's button fires Play's ball and comet trail from the controller to the button,
// the button is picked when the ball lands (a held release waits for it), with a small soft hit and a pop; never on
// the help cards, the Y chip or the Y line; a second press at an item while a ball flies to it is dropped.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createMenuShots, MENU_SHOT } from '../menuShots.js';
import { FEEL } from '../../cut/play/shotFx.js';
import { installHush } from '../hush.js';
import * as kit from '../../../dtrh/engine/xr/ui/index.js';
import { stubCanvas, fakeXr, uvOf } from './fakes.mjs';

const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const HAND = { x: 0.18, y: -0.3, z: -0.3 };

function rig({ name = 'house-doors', low = false, origin = () => HAND } = {}) {
  const scene = new THREE.Scene();
  const cam = new THREE.PerspectiveCamera();
  scene.add(cam);
  const panel = kit.createPanel({ THREE, createCanvas: stubCanvas, width: 900, height: 500, name, background: null });
  panel.mesh.position.set(0, 0, -1.4);
  scene.add(panel.mesh);
  scene.updateMatrixWorld(true);
  const picks = [];
  const a = panel.add(kit.button({ x: 40, y: 40, w: 300, h: 160, label: 'a', onPress: () => picks.push('a') }));
  const b = panel.add(kit.button({ x: 500, y: 40, w: 300, h: 160, label: 'b', onPress: () => picks.push('b') }));
  const y = panel.add(kit.button({ x: 40, y: 300, w: 760, h: 120, label: 'y', onPress: () => picks.push('y') }));
  const ys = new WeakSet([y]);
  const xr = fakeXr();
  let seed = 3;
  const rand = () => { seed = (seed * 16807) % 2147483647; return (seed - 1) / 2147483646; };
  const ms = createMenuShots({ THREE, scene, camera: () => cam, panelOf: (m) => (m === panel.mesh ? panel : null), skip: (w) => ys.has(w),
    low: () => low, originOf: origin, rand, fetchFn: null, AudioContextCtor: null });
  ms.install(xr);
  panel.bindRays(xr);
  const target = [...xr.rays][0];
  const at = (w) => {
    const uv = uvOf(panel, w);
    const p = new THREE.Vector3((uv.x - 0.5) * panel.widthM, (uv.y - 0.5) * panel.heightM, 0);
    panel.mesh.localToWorld(p);
    return { uv, point: p };
  };
  const ray = (phase, w, id = 1) => target.onRay({ phase, pointerId: id, ...(w ? at(w) : { uv: null, point: null }) });
  const run = (s) => { for (let t = 0; t < s - 1e-9; t += 1 / 72) ms.frame(1 / 72); };
  return { ms, panel, xr, target, ray, run, picks, a, b, y, scene };
}

test('a press fires the ball from the hand; a release in flight waits, and the pick comes when the ball lands', () => {
  const r = rig();
  assert.equal(r.ray('down', r.a), true, 'the panel takes the press');
  assert.equal(r.ms.stats().fired, 1);
  assert.equal(r.ms.flying(), 1);
  assert.ok(r.ms.shots.mesh.parent === r.scene && r.ms.shots.trailMesh.parent === r.scene);
  r.ray('up', r.a);
  assert.deepEqual(r.picks, [], 'not yet: the ball is in the air');
  assert.equal(r.ms.stats().held, 1);
  r.run(MENU_SHOT.flightS * 0.6);
  assert.deepEqual(r.picks, []);
  assert.ok(r.ms.shots.mesh.visible && r.ms.shots.mesh.count === 1, 'the ball is drawn');
  r.run(MENU_SHOT.flightS * 0.6);
  assert.deepEqual(r.picks, ['a'], 'picked in the frame it lands');
  assert.equal(r.ms.stats().landed, 1);
  assert.ok(r.ms.shots.trail.live() > MENU_SHOT.hitSparks, 'the trail and the soft hit hang there: ' + r.ms.shots.trail.live());
  // the hit sits on the item, a little in front of it
  let near = 0;
  const p = r.panel.mesh.localToWorld(new THREE.Vector3((((40 + 150) / 900) - 0.5) * r.panel.widthM, (0.5 - (40 + 80) / 500) * r.panel.heightM, 0));
  r.ms.shots.trail.each((x, y, z) => { if (Math.hypot(x - p.x, y - p.y, z - p.z) < 0.06) near++; });
  assert.ok(near >= MENU_SHOT.hitSparks, 'sparks and swell at the item: ' + near);
  r.run(1);
  assert.equal(r.ms.shots.trail.live(), 0);
  assert.equal(r.ms.shots.trailMesh.visible, false, 'nothing drawn once it is over');
  assert.deepEqual(r.picks, ['a'], 'picked once');
});

test('a press held past the landing picks on its release, as before; a release off the item picks nothing', () => {
  const r = rig();
  r.ray('down', r.b);
  r.run(MENU_SHOT.flightS + 0.05);
  assert.deepEqual(r.picks, [], 'the ball landed, the trigger is still held');
  r.ray('up', r.b);
  assert.deepEqual(r.picks, ['b']);
  r.ray('down', r.a);
  r.ray('up', r.b);   // let go over another item: the kit's own rule, no pick
  r.run(MENU_SHOT.flightS + 0.05);
  assert.deepEqual(r.picks, ['b']);
  assert.equal(r.ms.stats().landed, 2);
});

test('a second press at an item a ball flies to is dropped; the same hand on another item lands the first ball now', () => {
  const r = rig();
  r.ray('down', r.a, 1); r.ray('up', r.a, 1);
  assert.equal(r.ray('down', r.a, 2), true, 'taken (it reaches nothing else)');
  r.ray('up', r.a, 2);
  assert.equal(r.ms.stats().ignored, 1);
  r.run(MENU_SHOT.flightS + 0.05);
  assert.deepEqual(r.picks, ['a'], 'one pick');
  assert.equal(r.ms.stats().fired, 1);
  // the same hand, quickly, on two items of one panel: both picked, the first at once when the second leaves
  r.ray('down', r.a, 1); r.ray('up', r.a, 1);
  r.run(0.03);
  r.ray('down', r.b, 1);
  assert.deepEqual(r.picks, ['a', 'a'], 'the first ball landed early');
  assert.equal(r.ms.stats().early, 1);
  r.ray('up', r.b, 1);
  r.run(MENU_SHOT.flightS + 0.05);
  assert.deepEqual(r.picks, ['a', 'a', 'b']);
});

test('never on the Y line, never without a hand to fire from; the cards and the Y chip are not wrapped', () => {
  const r = rig();
  r.ray('down', r.y); r.ray('up', r.y);
  assert.deepEqual(r.picks, ['y'], 'the Y line picks at once, as ever');
  assert.equal(r.ms.stats().fired, 0);
  const n = rig({ origin: () => null });
  n.ray('down', n.a); n.ray('up', n.a);
  assert.deepEqual(n.picks, ['a'], 'no controller: the plain press');
  assert.equal(n.ms.stats().noOrigin, 1);
  for (const name of ['house-help-card-c1', 'house-help-chip', 'menu', 'cut-count']) {
    const t = { object3D: { name }, onRay: () => true };
    assert.equal(r.ms.wrap(t), t, name + ' is left alone');
  }
  for (const name of MENU_SHOT.panels) assert.notEqual(r.ms.wrap({ object3D: { name }, onRay: () => true }).onRay, undefined);
  assert.ok(!MENU_SHOT.panels.some((s) => /card|chip/.test(s) && s !== 'cut-pick'), 'no card or chip in the list');
});

test('the numbers: a short flight, a soft hit a fraction of Play, the same ball and trail, drawn over the panels', () => {
  assert.ok(MENU_SHOT.flightS >= 0.1 && MENU_SHOT.flightS <= 0.15);
  assert.ok(MENU_SHOT.hitSparks < FEEL.sparksCard && MENU_SHOT.hitSwellR < FEEL.impactGlow * 1.4 * 0.5, 'a fraction of Play');
  assert.ok(MENU_SHOT.popGain < 1);
  const r = rig();
  assert.ok(r.ms.shots.mesh.material.transparent && r.ms.shots.mesh.renderOrder > 1016, 'over the overlay panels');
  assert.ok(r.ms.shots.trailMesh.renderOrder > 1016);
  r.ray('down', r.a);
  r.run(MENU_SHOT.flightS * 0.5);
  const s = r.ms.shots.stats();
  assert.ok(s.trail.live > 10, 'Play\'s comet trail behind the ball: ' + s.trail.live);
});

test('Gentle Visuals: nothing twinkles, in the trail or the hit', () => {
  const r = rig({ low: true });
  r.ray('down', r.a); r.ray('up', r.a);
  r.run(MENU_SHOT.flightS + 0.03);
  const g = { 0: 0, 1: 0, 2: 0 };
  r.ms.shots.trail.each((x, y, z, rad, u, glint) => { g[glint]++; });
  assert.equal(g[1], 0, JSON.stringify(g));
  assert.ok(g[2] > 0, 'its glints steady: ' + JSON.stringify(g));
});

test('install wraps every target the session is handed after it, and dispose puts addRayTarget back', () => {
  const xr = fakeXr();
  const add0 = xr.addRayTarget;
  const ms = createMenuShots({ THREE, scene: new THREE.Scene(), fetchFn: null, AudioContextCtor: null });
  ms.install(xr);
  assert.notEqual(xr.addRayTarget, add0);
  const t = { object3D: { name: 'cut-pick' }, onRay: () => false };
  xr.addRayTarget(t);
  assert.notEqual([...xr.rays][0], t, 'wrapped on the way in');
  ms.dispose();
  assert.equal(xr.addRayTarget, add0);
});

test('the hush keeps a context out of its duck, so the menu pops sound while the room is held', () => {
  const nodeProto = { connect(dest) { (this.outs || (this.outs = [])).push(dest); return dest; }, disconnect() { this.outs = []; } };
  const makeCtx = () => {
    const ctx = {};
    ctx.currentTime = 0;
    ctx.destination = Object.create(nodeProto); ctx.destination.context = ctx;
    ctx.createGain = () => { const g = Object.create(nodeProto); g.context = ctx; g.gain = { value: 1, setTargetAtTime(v) { this.value = v; } }; return g; };
    return ctx;
  };
  const hush = installHush({ proto: { play() { return Promise.resolve(); }, pause() {} }, audioNode: nodeProto, audioCtx: null });
  const ducked = makeCtx(), kept = makeCtx();
  hush.keep(kept);
  const a = ducked.createGain(); a.connect(ducked.destination);
  const k = kept.createGain(); k.connect(kept.destination);
  assert.notEqual(a.outs[0], ducked.destination, 'an ordinary context goes through its duck gain');
  assert.equal(k.outs[0], kept.destination, 'the kept one reaches its destination straight');
  assert.equal(hush.stats().contexts, 1);
  hush.dispose();
});
