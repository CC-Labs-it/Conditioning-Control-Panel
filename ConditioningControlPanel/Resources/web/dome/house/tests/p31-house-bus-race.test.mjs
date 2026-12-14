// Pass 31 (lane HOUSE): the cut mode's sound bus and the AudioContext's late state. A real context reports its new
// state only when the resume() or suspend() promise settles. "Back to the doors" from the Y menu closes the menu (the
// house resumes: the bus is asked to run) and puts the mode to sleep (the bus is asked to stop) in the same press; the
// sleep read 'suspended' (the resume had not settled), skipped its suspend, and the bus ran on while the mode slept
// (seen in the emulated headset: p31/house/shots/walk31-a.json, step back-to-doors).
import test from 'node:test';
import assert from 'node:assert/strict';
import { createHouse } from '../contract.js';
import { mountCutMode } from '../cutMode.js';
import { pickerKnob } from '../flow.js';
import { createDome } from '../../core/state.js';
import { THREE, fakeXr } from './fakes.mjs';

/** A context whose state follows its asks one microtask later, in order, as a browser's does. */
function lateCtx(state = 'running') {
  const c = { state, asks: [],
    resume() { c.asks.push('resume'); return Promise.resolve().then(() => { c.state = 'running'; }); },
    suspend() { c.asks.push('suspend'); return Promise.resolve().then(() => { c.state = 'suspended'; }); } };
  return c;
}
const settle = () => new Promise((r) => setTimeout(r, 0));

async function mount(ctx) {
  const house = createHouse();
  const field = new THREE.Group();
  const h = await mountCutMode({ THREE, renderer: { xr: { getController: () => ({ children: [] }) } }, scene: field, world: field, field, xr: fakeXr(), dome: createDome(),
    media: {}, boot: {}, shell: {}, audio: { ctx }, house, knob: pickerKnob('play', { difficulty: 'easy' }), lanes: [], search: '' });
  return { h, house };
}

test('a resume asked just before the sleep does not leave the bus running while the mode sleeps', async () => {
  const ctx = lateCtx('running');
  const { h, house } = await mount(ctx);
  house.pause('options'); await settle();
  assert.equal(ctx.state, 'suspended', 'the Y menu holds the bus');
  house.resume('options');   // the menu closes ...
  h.sleep();                 // ... and "back to the doors" puts the mode to sleep in the same press
  await settle();
  assert.equal(ctx.state, 'suspended', 'asleep, the bus is still: ' + ctx.asks.join(','));
  h.dispose();
});

test('a wake right after a sleep runs the bus, and repeats ask nothing more', async () => {
  const ctx = lateCtx('running');
  const { h } = await mount(ctx);
  h.sleep(); h.wake();
  await settle();
  assert.equal(ctx.state, 'running', ctx.asks.join(','));
  const n = ctx.asks.length;
  h.sleep(); await settle(); h.sleep(); await settle();
  assert.equal(ctx.state, 'suspended');
  assert.equal(ctx.asks.length, n + 1, 'a second sleep asks nothing more');
  h.dispose();
});
