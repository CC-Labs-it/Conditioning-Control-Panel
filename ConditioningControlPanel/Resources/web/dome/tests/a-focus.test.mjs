// Lane A: when a tile is watched, pinned and let go, and the Lights Down curve.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createFocusModel, dimCeiling, stepDim, FOCUS } from '../focus/model.js';

const run = (m, gaze, seconds, dt = 1 / 90) => { for (let t = 0; t < seconds; t += dt) m.update(dt, gaze); };

test('a gaze resting one second inside a tile focuses it, and it warms before that', () => {
  const m = createFocusModel();
  run(m, 4, 0.3);
  assert.equal(m.warm, 4, 'warm after a quarter second');
  assert.equal(m.focused, -1);
  run(m, 4, 0.75);
  assert.equal(m.focused, 4);
  assert.equal(m.warm, -1, 'the focused tile is no longer the warm one');
});

test('looking away for 0.6 s lets it go, a glance does not', () => {
  const m = createFocusModel();
  run(m, 2, 1.1);
  run(m, -1, 0.4);
  assert.equal(m.focused, 2, 'a 0.4 s glance away keeps it');
  run(m, 2, 0.2);
  run(m, -1, 0.65);
  assert.equal(m.focused, -1);
});

test('a trigger press focuses and pins; a pinned tile stays while the eyes wander; a second press unpins', () => {
  const m = createFocusModel();
  m.press(7);
  assert.equal(m.focused, 7);
  assert.equal(m.pinned, true);
  run(m, 3, 3);
  assert.equal(m.focused, 7, 'pinned through three seconds on another tile');
  m.press(7);
  assert.equal(m.pinned, false);
  run(m, 3, 1.1);
  assert.equal(m.focused, 3, 'unpinned, the gaze moves it on');
  m.release();
  assert.equal(m.focused, -1);
});

test('the dim rises about 63 percent of the way in 1.1 s, falls in 0.4 s, and its ceiling rises with depth', () => {
  assert.equal(dimCeiling(0), 0.64);
  assert.ok(Math.abs(dimCeiling(1) - 0.85) < 1e-9);
  let d = 0;
  for (let t = 0; t < 1.1 - 1e-9; t += 0.01) d = stepDim(d, 0.64, 0.01);
  assert.ok(Math.abs(d / 0.64 - (1 - Math.exp(-1))) < 0.01, `in: ${d / 0.64}`);
  let e = 0.64;
  for (let t = 0; t < 0.4 - 1e-9; t += 0.01) e = stepDim(e, 0, 0.01);
  assert.ok(Math.abs(e / 0.64 - Math.exp(-1)) < 0.01, `out: ${e / 0.64}`);
  assert.equal(FOCUS.dwellS, 1);
  assert.equal(FOCUS.releaseS, 0.6);
});

test('wave 12: a tile the stick pushed away is not pulled back by the gaze until the eyes leave it and return', () => {
  const m = createFocusModel();
  run(m, 5, 1.1);
  assert.equal(m.focused, 5);
  assert.equal(m.pushAway(), 5);
  assert.equal(m.focused, -1);
  run(m, 5, 4);
  assert.equal(m.focused, -1, 'four seconds resting on it: still pushed away');
  assert.equal(m.warm, -1, 'and it does not warm either');
  run(m, 6, 0.2);
  run(m, 5, 1.5);
  assert.equal(m.focused, -1, 'a 0.2 s glance off it is not leaving it');
  run(m, 6, FOCUS.leaveS + 0.05);
  assert.equal(m.pushed, -1, 'off it long enough: the refusal ends');
  run(m, 5, 0.9);
  assert.equal(m.focused, -1, 'coming back starts a fresh dwell');
  run(m, 5, 0.2);
  assert.equal(m.focused, 5, 'and a full dwell pulls it on purpose');
  // a trigger press still pulls a pushed tile at once
  m.pushAway();
  run(m, 5, 0.5);
  m.press(5);
  assert.equal(m.focused, 5); assert.equal(m.pinned, true); assert.equal(m.pushed, -1);
  // other tiles are free while one is pushed
  m.press(5); run(m, 5, 0.1);
  m.pushAway();
  run(m, 8, 1.1);
  assert.equal(m.focused, 8);
  // nothing watched: the tile the eyes were settling on is the one pushed
  m.release(); run(m, 3, 0.5);
  assert.equal(m.pushAway(), 3);
  run(m, 3, 2);
  assert.equal(m.focused, -1);
});
