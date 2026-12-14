// Pass 31, lane PERF: the show lane's late hook (boot.onFrame) is not held by the house's scope, so it keeps running
// while the cut mode sleeps at the doors and while the house pause card holds the lanes. It must never walk the room:
// a beat push it put on is taken back before the next is put on, and the settling frame (frame(0) out of a run, as
// house/cutMode.js sleep() sends it) leaves the room where it was before the run, with the tiles' fit untouched.
// Real three.js, no GPU.
import test from 'node:test';
import assert from 'node:assert/strict';
import { mount } from '../show/index.js';

const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');

function rig({ tiles = 0 } = {}) {
  const hooks = new Set();
  const listeners = new Map();
  const world = new THREE.Group();
  world.position.set(0, 0.3, -0.2);
  world.updateMatrixWorld(true);
  const field = new THREE.Group();
  const camera = new THREE.PerspectiveCamera();
  const cut = {
    phase: 'play', mode: 'play', theater: false, recording: false,
    energy: { section: 0.6, barPhase: 0, drop: 0, kick: 0.8, snare: 0, hat: 0, build: 0 },
    grid: { bpm: 120, beatsPerBar: 4, offset: 0 }, level: { onsets: [], drops: [] },
    still: { on: false }, buff: { on: false, left: 0, kind: null }, mult: { x: 1, step: 1 }, tone: null,
    t: 10, time() { return this.t; },
    on(name, fn) { if (!listeners.has(name)) listeners.set(name, new Set()); listeners.get(name).add(fn); return () => listeners.get(name).delete(fn); },
    emit(name, e) { for (const f of listeners.get(name) || []) f(e); },
  };
  const mkTile = (i) => ({ index: i, hold: 0, u: { uFitA: { value: new THREE.Vector4(1, 1, 0, 0) }, uFitB: { value: new THREE.Vector4(1, 1, 0, 0) } } });
  const shell = { tiles: tiles ? { tiles: Array.from({ length: tiles }, (_, i) => mkTile(i)), layout: [], drift: null } : null, density: 'normal', tone: null };
  const boot = {
    switches: { option: (n, c, d) => d, onOption: () => () => {}, familyOff: (f) => f === 'seams' || f === 'rushfire' },
    onFrame(fn) { hooks.add(fn); return () => hooks.delete(fn); },
    activeCamera: () => camera, camera,
  };
  return { world, field, cut, shell, boot, hooks, camera };
}

// one frame of the house: the lanes (when awake and not held), then every boot.onFrame hook (the show's late hook)
function frameOf(R, h, dt, { lanes = true } = {}) {
  if (lanes) h.frame(dt);
  for (const f of [...R.hooks]) f(dt, true);
}
const mm = (R, base) => R.world.position.distanceTo(base) * 1000;

test('the beat push never walks the room while the lanes are held (pause card) or asleep (the doors)', async () => {
  const R = rig();
  const base = R.world.position.clone();
  const h = await mount({ THREE, world: R.world, field: R.field, cut: R.cut, boot: R.boot, shell: R.shell });
  // a few frames of play with a kick in the middle, so a push is under way
  for (let i = 0; i < 3; i++) frameOf(R, h, 1 / 72);
  h.api.poke('kick', 1);
  for (let i = 0; i < 3; i++) { R.cut.t += 1 / 72; frameOf(R, h, 1 / 72); }
  const during = mm(R, base);
  assert.ok(during > 0.5 && during < 12, 'a push is on the room: ' + during.toFixed(2) + ' mm');
  // the pause card: the lanes are held, only the late hook runs; the room may hold its push but never add to it
  for (let i = 0; i < 120; i++) frameOf(R, h, 1 / 72, { lanes: false });
  const held = mm(R, base);
  assert.ok(held <= during + 1e-6, 'a held frame adds no push: ' + held.toFixed(2) + ' mm after 120 held frames, ' + during.toFixed(2) + ' before');
  // resume, then leave by "back to the doors": the run is torn down, the phase leaves play, one settling frame
  for (let i = 0; i < 2; i++) { R.cut.t += 1 / 72; frameOf(R, h, 1 / 72); }
  R.cut.phase = 'pick';
  h.frame(0);
  for (let i = 0; i < 300; i++) frameOf(R, h, 1 / 72, { lanes: false });
  assert.ok(mm(R, base) < 1e-6, 'at the doors the room is where it was before the run: ' + mm(R, base).toFixed(3) + ' mm');
  h.dispose();
  assert.ok(mm(R, base) < 1e-6);
});

test('at the doors the Ken Burns window is off the tiles: the settling frame gives the wall its own fit back', async () => {
  const R = rig({ tiles: 3 });
  const h = await mount({ THREE, world: R.world, field: R.field, cut: R.cut, boot: R.boot, shell: R.shell });
  const reset = () => { for (const t of R.shell.tiles.tiles) { t.u.uFitA.value.set(1, 1, 0, 0); t.u.uFitB.value.set(1, 1, 0, 0); } };   // the shell sets the fit afresh each frame
  for (let i = 0; i < 30; i++) { R.cut.t += 1 / 72; reset(); frameOf(R, h, 1 / 72); }
  const inPlay = R.shell.tiles.tiles[0].u.uFitA.value.clone();
  assert.ok(inPlay.x < 0.99, 'in a run the tiles pan and zoom: ' + inPlay.x);
  // held by the pause card: the window stays as it was (no snap of the wall)
  reset(); frameOf(R, h, 1 / 72, { lanes: false });
  assert.ok(Math.abs(R.shell.tiles.tiles[0].u.uFitA.value.x - inPlay.x) < 0.01, 'the pause holds the window');
  R.cut.phase = 'pick';
  h.frame(0);
  for (let i = 0; i < 5; i++) { reset(); frameOf(R, h, 1 / 72, { lanes: false }); }
  const v = R.shell.tiles.tiles[0].u.uFitA.value;
  assert.deepEqual([v.x, v.y, v.z, v.w], [1, 1, 0, 0], 'the doors show the wall as it is before any run');
  // the next run brings the window back
  R.cut.phase = 'play';
  reset(); R.cut.t += 1 / 72; frameOf(R, h, 1 / 72);
  assert.ok(R.shell.tiles.tiles[0].u.uFitA.value.x < 0.99, 'a new run pans and zooms again');
  h.dispose();
});
