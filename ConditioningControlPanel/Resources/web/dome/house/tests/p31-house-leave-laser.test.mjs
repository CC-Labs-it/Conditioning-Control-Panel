// Pass 31 (lane HOUSE, the RULES lane's R3): "back to the doors" while the laser ran, at a multiplier of one and with the
// hold's charge empty, once left cut.laser.on true (house/cutMode.js sleep() reset the flow only for a hold, a Rush, a
// multiplier over one or a hold charge). Proven here through the mode's own leave path with the real cut contract: the
// laser, its ring and the streak go back to rest, and the lanes hear the laser end BEFORE their settle frame.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createHouse } from '../contract.js';
import { mountCutMode } from '../cutMode.js';
import { pickerKnob } from '../flow.js';
import { createDome } from '../../core/state.js';
import { THREE, fakeXr } from './fakes.mjs';

async function mountHeard() {
  const field = new THREE.Group();
  const renderer = { xr: { getController: () => ({ children: [] }) } };
  const audio = { ctx: { state: 'running', suspend() { this.state = 'suspended'; }, resume() { this.state = 'running'; } } };
  const heard = [];
  const lane = { mount: ({ cut }) => {
    cut.on('laser', (e) => heard.push('laser ' + (e.on ? 'on' : 'off')));
    cut.on('lasercharge', (e) => heard.push('ring ' + (e.ready ? 'ready' : 'empty')));
    cut.on('streak', (e) => heard.push('streak ' + e.dir));
    return { frame(dt) { if (dt === 0) heard.push('settle'); } };
  } };
  const h = await mountCutMode({ THREE, renderer, scene: field, world: field, field, xr: fakeXr(), dome: createDome(), media: {}, boot: {},
    shell: {}, audio, house: createHouse(), knob: pickerKnob('play', { difficulty: 'easy' }), lanes: ['play'], importLane: async () => lane, search: '' });
  return { h, heard };
}

function atRest(cut, what) {
  assert.equal(cut.laser.on, false, what + ': the laser is off');
  assert.equal(cut.laser.ready, false, what + ': the ring is not ready');
  assert.equal(cut.laser.charge, 0, what + ': the ring is empty');
  assert.equal(cut.streak.n, 0, what + ': the streak is back to nothing');
  assert.equal(cut.mult.step, 1);
  assert.equal(cut.flowOn, true, what + ': the flow is on again for the next level');
}

test('back to the doors while the laser runs at a multiplier of one: the laser ends before the settle frame', async () => {
  const { h, heard } = await mountHeard();
  const cut = h.cut;
  cut.flowDev({ laseron: true });
  h.frame(1 / 60);
  cut.flowDev({});   // the probe lets go: only the leave path may end the laser now
  h.frame(1 / 60);
  assert.equal(cut.laser.on, true, 'the laser runs');
  assert.equal(cut.mult.step, 1, 'the multiplier is at one');
  assert.equal(cut.still.charge, 0, 'the hold charge is empty');
  assert.equal(cut.still.on || cut.still.catching || cut.buff.on, false, 'no hold, no Rush');
  heard.length = 0;
  h.sleep();
  atRest(cut, 'laser on');
  assert.ok(heard.includes('laser off'), heard.join());
  assert.ok(heard.indexOf('laser off') < heard.indexOf('settle'), 'the laser ends before the settle frame: ' + heard.join());
  h.dispose();
});

test('back to the doors with the ring full and the laser unused: the ring empties before the settle frame', async () => {
  const { h, heard } = await mountHeard();
  const cut = h.cut;
  cut.flowDev({ laser: true });
  h.frame(1 / 60);
  cut.flowDev({});
  assert.equal(cut.laser.ready, true, 'the ring is full');
  heard.length = 0;
  h.sleep();
  atRest(cut, 'ring full');
  assert.ok(heard.indexOf('ring empty') >= 0 && heard.indexOf('ring empty') < heard.indexOf('settle'), heard.join());
  h.dispose();
});

test('back to the doors with only a streak running: the streak is back to nothing', async () => {
  const { h } = await mountHeard();
  const cut = h.cut;
  h.frame(1 / 60);
  cut.emit('pop', { by: 'laser', onBeat: false });   // a hit that fills neither charge nor the count toward a Rush
  assert.equal(cut.streak.n, 1, 'a streak of one');
  assert.equal(cut.still.charge, 0); assert.equal(cut.laser.charge, 0); assert.equal(cut.mult.step, 1);
  h.sleep();
  atRest(cut, 'streak');
  h.dispose();
});
