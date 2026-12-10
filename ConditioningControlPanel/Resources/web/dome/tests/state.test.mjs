import test from 'node:test';
import assert from 'node:assert/strict';
import { createDome, DEPTH_START, ARC_SECONDS, TILT_STEPS, TILT_STEP_RAD, ROOM } from '../core/state.js';

test('the arc carries depth from its start to 1 in the arc time and holds', () => {
  const dome = createDome();
  assert.equal(dome.depth, DEPTH_START);
  for (let i = 0; i < ARC_SECONDS / 2; i++) dome.tick(1);
  assert.ok(Math.abs(dome.depth - (DEPTH_START + (1 - DEPTH_START) / 2)) < 1e-6);
  for (let i = 0; i < ARC_SECONDS; i++) dome.tick(1);
  assert.equal(dome.depth, 1);
});

test('the dial takes the depth by hand and the arc waits for resumeArc', () => {
  const dome = createDome();
  const heard = [];
  dome.on('depth', (v) => heard.push(v));
  dome.setDepth(0.6);
  dome.tick(30);
  assert.equal(dome.depth, 0.6);
  assert.equal(dome.arcRunning, false);
  dome.resumeArc();
  dome.tick(30);
  assert.ok(dome.depth > 0.6);
  assert.equal(heard[0], 0.6);
  dome.setDepth(7);
  assert.equal(dome.depth, 1);
});

test('focus tells listeners only when the tile or its pin changes', () => {
  const dome = createDome();
  const heard = [];
  dome.on('focus', (f) => heard.push(f && f.id));
  dome.setFocus({ id: 'a', kind: 'still', pinned: false });
  dome.setFocus({ id: 'a', kind: 'still', pinned: false });
  dome.setFocus({ id: 'a', kind: 'still', pinned: true });
  dome.setFocus(null);
  dome.setFocus(null);
  assert.deepEqual(heard, ['a', 'a', null]);
});

test('dim, tilt and the menu hand clamp and report changes once', () => {
  const dome = createDome();
  const dims = [], tilts = [], menus = [];
  dome.on('dim', (v) => dims.push(v));
  dome.on('tilt', (v) => tilts.push(v));
  dome.on('menu', (v) => menus.push(v));
  dome.setDim(0.5); dome.setDim(0.5001); dome.setDim(2); dome.setDim(0);
  assert.deepEqual(dims, [0.5, 1, 0]);
  dome.setTilt(2); dome.setTilt(2); dome.setTilt(99);
  assert.deepEqual(tilts, [2, TILT_STEPS]);
  assert.ok(Math.abs(dome.tiltRad - TILT_STEPS * TILT_STEP_RAD) < 1e-9);
  dome.setMenuHand('left'); dome.setMenuHand('left'); dome.setMenuHand('nose');
  assert.deepEqual(menus, ['left', null]);
});

test('a listener that throws does not stop the others, and off works', () => {
  const dome = createDome();
  let got = 0;
  const realError = console.error;
  console.error = () => {};
  try {
    dome.on('pop', () => { throw new Error('boom'); });
    const off = dome.on('pop', () => { got++; });
    assert.equal(dome.emit('pop', {}), 1);
    off();
    assert.equal(dome.emit('pop', {}), 0);
  } finally { console.error = realError; }
  assert.equal(got, 1);
});

test('surfacing happens once and stops the arc', () => {
  const dome = createDome();
  let n = 0;
  dome.on('surface', () => n++);
  dome.surface(); dome.surface();
  const before = dome.depth;
  dome.tick(60);
  assert.equal(n, 1);
  assert.equal(dome.depth, before);
});

test('the room numbers agree with each other', () => {
  const reach = Math.sqrt(ROOM.shellRadius ** 2 - ROOM.centreY ** 2);
  assert.ok(Math.abs(reach - ROOM.floorRadius) < 0.05);
  assert.ok(ROOM.tileNear < ROOM.tileFar && ROOM.tileFar < ROOM.shellRadius);
  assert.ok(ROOM.heroDistance < ROOM.tileNear && ROOM.bubbleFar < ROOM.tileNear);
});
