// Lane HOUSE: sleep and wake (the director's note: keep both modes alive, one asleep, never dispose and remount). The
// keeper (house/keeper.js) names who added what from the call stack and hides a sleeping mode's objects; the scope
// (house/scope.js) stops a sleeping mode's frames, events, rays and dome buttons and keeps its dome events for wake; the
// hush (house/hush.js) holds a sleeping mode's media; Drift (house/drift.js) and the cut mode (house/cutMode.js) sleep
// and wake twenty times with fake lanes and keep the same listeners, ray targets and objects throughout.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createKeeper, ownerFromStack } from '../keeper.js';
import { createScope } from '../scope.js';
import { installHush } from '../hush.js';
import { createHouse } from '../contract.js';
import { mountDrift } from '../drift.js';
import { mountCutMode, showPointerLines } from '../cutMode.js';
import { pickerKnob } from '../flow.js';
import { createDome } from '../../core/state.js';
import { THREE, fakeXr } from './fakes.mjs';

const at = (path) => `Error\n    at keeperAdd (http://h/dome/house/keeper.js:1:1)\n    at build (http://h${path}:10:5)\n    at main (http://h/dome/house/main.js:3:3)`;

test('the call stack names the mode: dome/cut is the cut game, the dome\'s lanes are Drift, the room and help are nobody', () => {
  assert.equal(ownerFromStack(at('/dome/cut/play/index.js')), 'cut');
  assert.equal(ownerFromStack(at('/dome/air/spiral.js')), 'drift');
  assert.equal(ownerFromStack(at('/dome/sound/lofi.js')), 'drift');
  assert.equal(ownerFromStack(at('/dome/presets/card.js')), 'drift');
  assert.equal(ownerFromStack(at('/dome/house/help/index.js')), null);
  assert.equal(ownerFromStack(at('/dome/shell/index.js')), null);
  assert.equal(ownerFromStack(at('/dome/feed/dealer.js')), null, 'the room\'s tiles are nobody\'s: never hidden');
  assert.equal(ownerFromStack('Error\n    at x (file:///C:\\wt\\dome\\cut\\hud\\index.js:1:1)'), 'cut', 'a Windows path too');
});

test('the keeper hides what a sleeping mode added, gives each its own flag back, and lets a removed object go', () => {
  let who = null;
  const keeper = createKeeper({ classify: () => who });
  const scene = new THREE.Group();
  keeper.watch(scene);
  const a = new THREE.Group(), b = new THREE.Group(), room = new THREE.Group(), gone = new THREE.Group();
  who = 'drift'; scene.add(a); scene.add(b); scene.add(gone);
  who = null; scene.add(room);
  b.visible = false;
  scene.remove(gone);
  keeper.sleep('drift');
  assert.deepEqual([a.visible, b.visible, room.visible], [false, false, true]);
  who = 'drift';
  const late = new THREE.Group(); scene.add(late);
  assert.equal(late.visible, false, 'a late load of a sleeping mode starts hidden');
  keeper.wake('drift');
  assert.deepEqual([a.visible, b.visible, late.visible], [true, false, true], 'b was hidden by its lane and stays so');
  assert.equal(keeper.count('drift'), 3);
  keeper.dispose();
  who = 'drift'; scene.add(new THREE.Group());
  assert.equal(keeper.count('drift'), 0, 'dispose gives add back');
});

test('a sleeping scope: no frames, no events, no rays; its dome events are kept for wake and its buttons are never kept', () => {
  const xr = fakeXr();
  const dome = createDome();
  const on0 = dome.on;
  const scope = createScope({ xr, domeOn0: (n, f) => on0.call(dome, n, f) });
  const got = { frame: 0, button: 0, preset: [], ray: 0, dbutton: 0 };
  scope.xr.on('frame', () => got.frame++);
  scope.xr.on('button', () => got.button++);
  scope.xr.addRayTarget({ object3D: {}, onRay: () => { got.ray++; return true; } });
  scope.domeOn('preset', (p) => got.preset.push(p.id));
  scope.domeOn('button', () => got.dbutton++);
  const target = [...xr.rays][0];
  scope.sleep();
  xr.emit('frame', 0.016); xr.emit('button', { hand: 'right', name: 'a', pressed: true });
  assert.equal(target.onRay({ phase: 'down' }), false, 'a sleeping ray target answers no ray');
  assert.equal(scope.xr.presenting, false);
  dome.emit('preset', { id: 'trance' }); dome.emit('preset', { id: 'goon' });
  dome.emit('button', { hand: 'right', name: 'a', pressed: true });
  assert.deepEqual([got.frame, got.button, got.ray, got.dbutton, got.preset.length], [0, 0, 0, 0, 0]);
  scope.wake();
  assert.deepEqual(got.preset, ['goon'], 'the last niche picked while asleep reaches the lane at wake');
  assert.equal(got.dbutton, 0, 'a press made while asleep is not replayed');
  xr.emit('frame', 0.016); target.onRay({ phase: 'down' });
  assert.deepEqual([got.frame, got.ray], [1, 1]);
});

test('the press that closes a card is swallowed: the house\'s listener hears it first and the mode\'s A menu never does', () => {
  const xr = fakeXr();
  const dome = createDome();
  const house = createHouse();
  const on0 = dome.on;
  const keys = new Set();
  const keyOf = (e) => e.hand + ':' + e.name;
  dome.on('button', (e) => { if (e.pressed) { if (house.paused) keys.add(keyOf(e)); else keys.delete(keyOf(e)); } });   // the house's, first
  dome.on('button', (e) => { if (e.pressed && house.paused) house.resume('card'); });                                       // the help lane's card
  const scope = createScope({ xr, domeOn0: (n, f) => on0.call(dome, n, f), frozen: () => house.paused, swallowed: (e) => keys.has(keyOf(e)) });
  let menu = 0;
  scope.domeOn('button', (e) => { if (e.pressed && e.name === 'a') menu++; });                                                // the dome's A menu
  house.pause('card');
  dome.emit('button', { hand: 'right', name: 'a', pressed: true });
  assert.equal(house.paused, false, 'the card closed');
  assert.equal(menu, 0, 'and the menu did not open on the same press');
  dome.emit('button', { hand: 'right', name: 'a', pressed: false });
  keys.clear();
  dome.emit('button', { hand: 'right', name: 'a', pressed: true });
  assert.equal(menu, 1, 'the next press opens it');
});

test('the hush holds a sleeping mode\'s elements only, and the house\'s pause does not wake them', () => {
  const proto = { play() { this.paused = false; return Promise.resolve(); }, pause() { this.paused = true; } };
  let who = null;
  const hush = installHush({ proto, owner: () => who });
  const make = () => { const el = Object.create(proto); el.paused = true; el.ended = false; return el; };
  const lofi = make(), wall = make(), clip = make();
  who = 'drift'; lofi.play();
  who = null; wall.play();
  who = 'cut'; clip.play();
  hush.sleep('drift');
  assert.deepEqual([lofi.paused, wall.paused, clip.paused], [true, false, false]);
  who = 'drift'; lofi.play();
  assert.equal(lofi.paused, true, 'a sleeping mode\'s play waits');
  hush.freeze(); hush.thaw();
  assert.equal(lofi.paused, true, 'a thaw leaves the sleeping mode held');
  assert.equal(wall.paused, false);
  hush.wake('drift');
  assert.equal(lofi.paused, false);
  wall.pause();
  hush.freeze(); clip.pause(); hush.thaw();
  assert.equal(clip.paused, true, 'a lane that paused its own element meanwhile is honoured');
  hush.dispose();
});

function fakeLane(log, name) {
  return {
    async mount({ xr, dome, field, scene }) {
      const root = new THREE.Group();
      (field || scene).add(root);
      const offs = [xr.on('frame', () => log.frames[name] = (log.frames[name] || 0) + 1), dome.on('button', () => {}), xr.addRayTarget({ object3D: root, onRay: () => true })];
      log.mounts[name] = (log.mounts[name] || 0) + 1;
      const api = { sleeps: 0, wakes: 0, sleep() { api.sleeps++; }, wake() { api.wakes++; } };
      if (name === 'sound') {
        const ctx = { state: 'running', suspend() { ctx.state = 'suspended'; }, resume() { ctx.state = 'running'; } };
        return { ctx, dispose() { offs.forEach((f) => f()); } };
      }
      return { api, frame(dt) { if (dt > 0) log.laneFrames[name] = (log.laneFrames[name] || 0) + 1; else log.settles = (log.settles || 0) + 1; }, dispose() { offs.forEach((f) => f()); } };
    },
  };
}
const fakeRenderer = () => {
  const line = { isLine: true, visible: false };
  return { line, xr: { getController: () => ({ children: [line] }) } };
};

test('Drift sleeps and wakes twenty times on one mount: the same listeners, rays and objects, its sound suspended asleep', async () => {
  const xr = fakeXr();
  const dome = createDome();
  const house = createHouse();
  const scene = new THREE.Group();
  const log = { mounts: {}, frames: {}, laneFrames: {} };
  const keeper = createKeeper({ classify: () => 'drift' });
  keeper.watch(scene);
  const h = await mountDrift({ THREE, renderer: {}, scene, world: scene, xr, dome, media: {}, boot: {}, house, switches: { familyOff: () => true },
    keeper, lanes: ['air', 'sound'], importLane: async (a) => fakeLane(log, a) });
  assert.equal(dome.on.name, 'on', 'dome.on is the dome\'s own again after the mount');
  const frames0 = xr.count('frame'), rays0 = xr.rays.size;
  const ctx = h.api.sound.ctx;
  for (let i = 0; i < 20; i++) {
    h.sleep();
    xr.emit('frame', 0.016);
    assert.equal(scene.children.every((o) => o.visible === false), true);
    assert.equal(ctx.state, 'suspended');
    h.wake();
    assert.equal(ctx.state, 'running');
  }
  assert.deepEqual(log.mounts, { air: 1, sound: 1 }, 'never a second mount');
  assert.equal(xr.count('frame'), frames0);
  assert.equal(xr.rays.size, rays0);
  assert.equal(scene.children.every((o) => o.visible), true);
  house.pause('card');
  assert.equal(ctx.state, 'suspended', 'the house pause quiets it too');
  h.sleep(); house.resume('card');
  assert.equal(ctx.state, 'suspended', 'a resume while Drift sleeps leaves it quiet');
  h.wake();
  assert.equal(ctx.state, 'running');
  h.dispose();
  assert.equal(xr.count('frame'), 0);
  assert.equal(xr.rays.size, 0);
});

test('the cut mode sleeps and wakes on one mount: the stream lane tears down asleep, wakes on the door the knob names, the lines come back', async () => {
  const xr = fakeXr();
  const dome = createDome();
  const house = createHouse();
  const field = new THREE.Group();
  const log = { mounts: {}, frames: {}, laneFrames: {} };
  const keeper = createKeeper({ classify: () => 'cut' });
  keeper.watch(field);
  const renderer = fakeRenderer();
  const knob = pickerKnob('session', { session: 'plain' });
  const audio = { ctx: { state: 'running', suspend() { this.state = 'suspended'; }, resume() { this.state = 'running'; } } };
  const h = await mountCutMode({ THREE, renderer, scene: field, world: field, field, xr, dome, media: {}, boot: {}, shell: {}, audio, house, knob, keeper,
    lanes: ['stream', 'show'], importLane: async (a) => fakeLane(log, a) });
  assert.equal(h.cut.mode, 'watch', 'plain is today\'s watch');
  h.frame(0.016);
  assert.equal(log.laneFrames.stream, 1);
  for (let i = 0; i < 20; i++) {
    h.sleep();
    h.frame(0.016);
    assert.equal(audio.ctx.state, 'suspended');
    Object.assign(knob, pickerKnob(i % 2 ? 'session' : 'play', { session: 'deeper', difficulty: 'hard' }));
    h.wake();
  }
  assert.equal(log.laneFrames.stream, 1, 'no frame while asleep');
  assert.equal(log.settles, 40, 'one still frame per lane at each sleep, so each settles out of its run');
  assert.equal(h.api.stream.sleeps, 20);
  assert.equal(h.api.stream.wakes, 20);
  assert.equal(h.cut.mode, 'deeper', 'the last wake was a session, deeper');
  Object.assign(knob, pickerKnob('play', { difficulty: 'hard' }));
  h.sleep(); h.wake();
  assert.equal(h.cut.mode, 'play');
  assert.equal(h.cut.difficulty, 'hard');
  renderer.line.visible = false;
  h.sleep();
  assert.equal(renderer.line.visible, true, 'the controllers\' pointer lines are back for the doors');
  assert.equal(showPointerLines(null), 0);
  assert.deepEqual(log.mounts, { stream: 1, show: 1 });
  h.dispose();
  assert.equal(xr.count('frame'), 0);
});

test('pass 22: the house pause hushes the cut\'s scoreboard on real time, also while the lanes\' frames are held', async () => {
  const xr = fakeXr();
  const dome = createDome();
  const house = createHouse();
  const field = new THREE.Group();
  const calls = [];
  const lane = { async mount() { return { api: { hush(dt, on) { calls.push([dt, on]); } }, frame() {}, dispose() {} }; } };
  const h = await mountCutMode({ THREE, renderer: fakeRenderer(), scene: field, world: field, field, xr, dome, media: {}, boot: {}, shell: {}, audio: null, house,
    knob: pickerKnob('play', { difficulty: 'easy' }), lanes: ['hud'], importLane: async () => lane });
  h.frame(0.02);
  assert.deepEqual(calls.pop(), [0.02, false]);
  house.pause('card');
  h.frame(0.02);
  assert.deepEqual(calls.pop(), [0.02, true], 'the hush runs while the room is held');
  house.resume('card');
  h.frame(0.02);
  assert.deepEqual(calls.pop(), [0.02, false]);
  h.sleep(); const n = calls.length; h.frame(0.02);
  assert.equal(calls.length, n, 'nothing asleep');
  h.dispose();
});
