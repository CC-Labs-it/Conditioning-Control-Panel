// Pass 31 (lane HOUSE): the cut mode's frame (house/cutMode.js) runs its lanes through one function made at mount, not
// a closure made each frame, and still hands each lane the room's dt.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createHouse } from '../contract.js';
import { mountCutMode } from '../cutMode.js';
import { pickerKnob } from '../flow.js';
import { createDome } from '../../core/state.js';
import { THREE, fakeXr } from './fakes.mjs';

test('frame() makes no closure for the lanes', () => {
  const src = readFileSync(new URL('../cutMode.js', import.meta.url), 'utf8');
  const a = src.indexOf('    frame(dt0) {'), b = src.indexOf('    /** Asleep:', a);
  assert.ok(a > 0 && b > a);
  const body = src.slice(a, b);
  assert.ok(!/=>/.test(body), 'an arrow function inside frame()');
  assert.ok(/scope\.within\(laneFrames\);/.test(body));
});

test('each lane gets the frame\'s dt, at the room\'s speed, and a throwing lane never stops the next', async () => {
  const field = new THREE.Group();
  let rate = 1;
  const got = { a: [], b: [] };
  const lane = (k) => ({ mount: () => ({ frame(dt) { if (k === 'a') { got.a.push(dt); throw new Error('a lane fault'); } got.b.push(dt); } }) });
  const err = console.error; console.error = () => {};
  try {
    const h = await mountCutMode({ THREE, renderer: { xr: { getController: () => ({ children: [] }) } }, scene: field, world: field, field, xr: fakeXr(), dome: createDome(),
      media: {}, boot: {}, shell: {}, audio: {}, house: createHouse(), knob: pickerKnob('play', { difficulty: 'easy' }), still: { rate: () => rate },
      lanes: ['a', 'b'], importLane: async (k) => lane(k), search: '' });
    h.frame(0.02); rate = 0.5; h.frame(0.02); rate = 0; h.frame(0.02);
    assert.deepEqual(got.b, [0.02, 0.01]);
    assert.deepEqual(got.a, [0.02, 0.01]);
    h.dispose();
  } finally { console.error = err; }
});
