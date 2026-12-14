// Pass 31 (lane HOUSE): a mode's frame listener through the house's scope (house/scope.js) builds no rest array per
// frame (the session's 'frame' carries dt alone), and still passes dt at the room's speed, nothing while asleep.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createScope } from '../scope.js';
import { fakeXr } from './fakes.mjs';

test('the frame wrapper takes dt alone and scales it by the room\'s speed', () => {
  const src = readFileSync(new URL('../scope.js', import.meta.url), 'utf8');
  assert.ok(/wrapped = \(dt\) => \{/.test(src), 'one argument');
  assert.ok(!/wrapped = \(dt, \.\.\.a\) =>/.test(src), 'no rest array per frame');
  const xr = fakeXr();
  let rate = 1;
  const scope = createScope({ xr, rate: () => rate });
  const got = [];
  scope.xr.on('frame', (dt) => got.push(dt));
  xr.emit('frame', 0.02);
  rate = 0.5; xr.emit('frame', 0.02);
  rate = 0; xr.emit('frame', 0.02);
  rate = 1; scope.sleep(); xr.emit('frame', 0.02);
  scope.wake(); xr.emit('frame', 0.016);
  assert.deepEqual(got, [0.02, 0.01, 0.016]);
  scope.dispose();
});
