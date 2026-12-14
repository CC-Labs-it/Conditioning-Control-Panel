// Pass 31, lane RULES: "back to the doors" in the middle of a hold or a Rush (the fix at 4591f1c6cf, through the
// house's own leave path, house/cutMode.js sleep). The hold is cut short with its marks dropped, the Rush ends, the
// lanes hear both before the still frame, and the next level starts with every rule at rest. Also: while the house
// is paused the hold's clock does not move (the cut clock does not tick), so a pause in a hold costs the player nothing.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createHouse } from '../../house/contract.js';
import { mountCutMode } from '../../house/cutMode.js';
import { pickerKnob } from '../../house/flow.js';
import { createDome } from '../../core/state.js';
import { THREE, fakeXr } from '../../house/tests/fakes.mjs';

const fakeRenderer = () => ({ xr: { getController: () => null }, line: { visible: true } });

async function mountPlay() {
  const xr = fakeXr(), dome = createDome(), house = createHouse(), field = new THREE.Group();
  const seen = [];
  const lane = { async mount({ cut }) { return { api: {}, frame() { seen.push([cut.still.on, cut.still.catching, cut.buff.on]); }, dispose() {} }; } };
  const h = await mountCutMode({ THREE, renderer: fakeRenderer(), scene: field, world: field, field, xr, dome, media: {}, boot: {}, shell: {}, audio: null, house,
    knob: pickerKnob('play', { difficulty: 'easy' }), lanes: ['hud'], importLane: async () => lane });
  const ev = { still: [], buff: [] };
  h.cut.on('still', (e) => ev.still.push(e)); h.cut.on('buff', (e) => ev.buff.push(e));
  return { h, house, ev, seen };
}

test('back to the doors in a hold and a Rush: both end, the lanes hear it before the still frame, the next level starts at rest', async () => {
  const { h, ev, seen } = await mountPlay();
  const cut = h.cut;
  assert.equal(cut.phase, 'play');
  cut.flowDev({ charge: true, buff: 'chain' });
  for (let i = 0; i < 30; i++) h.frame(1 / 60);
  assert.equal(cut.buff.on, true, 'a Rush runs');
  assert.equal(cut.stillStart('right'), true, 'a hold began');
  cut.flowDev({});
  for (let i = 0; i < 30; i++) h.frame(1 / 60);
  assert.equal(cut.still.on, true);
  assert.ok(cut.mark({ type: 'bubble', id: 'b1', point: { x: 0, y: 0, z: -3 } }));
  h.sleep();
  assert.equal(cut.still.on || cut.still.catching, false, 'no hold after the doors');
  assert.equal(cut.buff.on, false, 'no Rush after the doors');
  assert.equal(cut.marked('bubble', 'b1'), false, 'the mark is dropped');
  assert.equal(ev.still[ev.still.length - 1].cancelled, true);
  assert.equal(ev.buff[ev.buff.length - 1].on, false);
  assert.deepEqual(seen[seen.length - 1], [false, false, false], 'the lanes\' still frame already sees the rules at rest');
  assert.equal(cut.mult.step, 1); assert.equal(cut.still.charge, 0); assert.equal(cut.streak.n, 0);
  assert.equal(cut.fieldTime(), cut.time(), 'the field is on the song\'s clock');
  h.wake();
  h.frame(1 / 60);
  assert.equal(cut.still.on || cut.buff.on, false, 'the next level starts with no hold and no Rush');
  h.dispose();
});

test('a house pause inside a hold stops the hold\'s clock: the beats left and the field\'s lag hold still until resume', async () => {
  const { h, house } = await mountPlay();
  const cut = h.cut;
  cut.flowDev({ charge: true });
  h.frame(1 / 60);
  assert.equal(cut.stillStart('right'), true);
  cut.flowDev({});
  for (let i = 0; i < 20; i++) h.frame(1 / 60);
  const left = cut.still.left, t = cut.time(), lag = cut.still.lag;
  house.pause('card');
  for (let i = 0; i < 120; i++) h.frame(1 / 60);
  assert.equal(cut.time(), t, 'the cut clock stands');
  assert.equal(cut.still.left, left, 'the hold keeps its beats');
  assert.equal(cut.still.lag, lag);
  assert.equal(cut.still.on, true, 'still in the hold');
  house.resume('card');
  for (let i = 0; i < 20; i++) h.frame(1 / 60);
  assert.ok(cut.still.left < left, 'the hold runs on after the pause');
  h.dispose();
});
