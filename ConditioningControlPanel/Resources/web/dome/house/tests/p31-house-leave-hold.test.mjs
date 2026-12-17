// Pass 31 (lane HOUSE, the RULES lane's note): "back to the doors" in the middle of a hold and a Rush once left both on
// (fixed at 4591f1c6cf in house/cutMode.js sleep()). Proven here through the mode's own leave path with the real cut
// contract: the hold, the Rush and the multiplier end, and every lane hears the 'still' and 'buff' ends BEFORE the one
// still frame it gets to settle out of the run, then nothing more until the next wake.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createHouse } from '../contract.js';
import { mountCutMode } from '../cutMode.js';
import { pickerKnob } from '../flow.js';
import { createDome } from '../../core/state.js';
import { THREE, fakeXr } from './fakes.mjs';

async function mountWithHeld() {
  const xr = fakeXr();
  const dome = createDome();
  const house = createHouse();
  const field = new THREE.Group();
  const renderer = { xr: { getController: () => ({ children: [] }) } };
  const audio = { ctx: { state: 'running', suspend() { this.state = 'suspended'; }, resume() { this.state = 'running'; } } };
  const heard = [];
  const lane = { mount: ({ cut }) => {
    cut.on('still', (e) => heard.push('still ' + (e.on ? 'on' : 'off')));
    cut.on('buff', (e) => heard.push('buff ' + (e.on ? 'on' : 'off')));
    return { frame(dt) { if (dt === 0) heard.push('settle'); } };
  } };
  const knob = pickerKnob('play', { difficulty: 'easy' });
  const h = await mountCutMode({ THREE, renderer, scene: field, world: field, field, xr, dome, media: {}, boot: {}, shell: {}, audio, house, knob,
    lanes: ['play'], importLane: async () => lane, search: '' });
  return { h, heard, audio };
}

test('back to the doors in a hold with a Rush running: both end, the multiplier is back to one, the lanes hear it first', async () => {
  const { h, heard, audio } = await mountWithHeld();
  const cut = h.cut;
  assert.equal(cut.phase, 'play', 'no stream lane: free play at once');
  assert.equal(cut.flowOn, true);
  cut.flowDev({ charge: true, step: 5, buff: 'chain' });
  for (let i = 0; i < 4; i++) h.frame(0.016);
  assert.equal(cut.buff.on, true, 'a Rush runs');
  assert.equal(cut.mult.step, 5);
  assert.equal(cut.still.ready, true);
  assert.equal(cut.stillStart('left'), true, 'the hold begins');
  assert.equal(cut.still.on, true);
  cut.flowDev({});   // the probe's holds let go: only the leave path may end them now
  h.frame(0.016);
  assert.equal(cut.still.on, true); assert.equal(cut.buff.on, true);
  heard.length = 0;
  h.sleep();
  assert.equal(cut.still.on, false, 'the hold ended');
  assert.equal(cut.still.catching, false);
  assert.equal(cut.buff.on, false, 'the Rush ended');
  assert.equal(cut.mult.step, 1, 'the multiplier is back to one');
  assert.equal(cut.flowOn, true, 'the flow is switched on again for the next level');
  assert.ok(heard.includes('still off') && heard.includes('buff off'), heard.join());
  assert.ok(heard.indexOf('still off') < heard.indexOf('settle') && heard.indexOf('buff off') < heard.indexOf('settle'), 'the ends come before the settle frame: ' + heard.join());
  assert.equal(audio.ctx.state, 'suspended');
  const n = heard.length;
  h.frame(0.016); h.frame(0.016);
  assert.equal(heard.length, n, 'asleep: no frame, no event');
  h.dispose();
});

test('back to the doors with nothing running leaves the flow alone (no reset, no event)', async () => {
  const { h, heard } = await mountWithHeld();
  h.frame(0.016);
  heard.length = 0;
  h.sleep();
  assert.deepEqual(heard, ['settle']);
  assert.equal(h.cut.flowOn, true);
  h.dispose();
});
