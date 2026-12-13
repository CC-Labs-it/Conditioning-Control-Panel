// Pass 20, lane STILL: the Stillness and the multiplier in the play lane, mounted in node (contract ROUND 12). A grip
// squeeze starts a hold when the charge is full; a shot in the hold marks its target (the comet hangs just short, the
// target is held); on the release each mark pops in order, by 'still', on the beat, its points times the multiplier
// times its own step; only the last marked effect bubble plays its effect; a cancel drops the marks with nothing booked;
// everything that flies slows with the field; with flow=off the lane is the base's.
import test from 'node:test';
import assert from 'node:assert/strict';
import { STILL } from '../core/contract.js';
import { pointsFor } from '../play/rules.js';
import { stage, mountIt, frames, HAND } from './stage-harness.mjs';

const dist = (a, b) => Math.hypot(a.x - b.x, a.y - b.y, a.z - b.z);
function listen(s) {
  const ev = { still: [], mark: [], release: [], markpop: [], phrase: [] };
  for (const k of Object.keys(ev)) s.cut.on(k, (e) => ev[k].push({ ...e, now: s.cut.time() }));
  return ev;
}
const PLAN = [
  { type: 'bubble', kind: 'subliminal', at: 1.0, popAt: 1.42, az: -14, el: 8 },
  { type: 'bubble', kind: 'spiral', at: 1.0, popAt: 1.42, az: 14, el: 8 },
  { type: 'card', at: 1.0, popAt: 1.42, az: 0, el: 2 },
];

test('a squeeze with no charge answers false and nothing happens; with the charge full it starts the hold', async () => {
  const s = stage('');
  const ev = listen(s);
  s.cut.setPlan(PLAN);
  const h = await mountIt(s);
  await frames(s, h, 0.5);
  assert.equal(h.api.squeeze('right'), false);
  assert.equal(ev.still.length, 0);
  assert.equal(h.api.stats().still.refused, 1);
  s.cut.flowDev({ charge: true });
  await frames(s, h, 0.1);
  assert.equal(h.api.squeeze('right'), true);
  assert.equal(ev.still.length, 1);
  assert.equal(ev.still[0].on, true);
  h.dispose();
});

test('the hold: shots mark, comets hang short, the release pops them in order on the beat, scored times the multiplier', async () => {
  const s = stage('');
  const ev = listen(s);
  s.cut.flowDev({ charge: true });
  s.cut.setPlan(PLAN);
  const h = await mountIt(s);
  await frames(s, h, 1.5);
  assert.ok(h.api.squeeze('right'));
  const T = h.api.targets();
  const order = [T.bubbles.find((b) => b.kind === 'subliminal'), T.bubbles.find((b) => b.kind === 'spiral'), T.cards[0]];
  assert.ok(order.every(Boolean), 'three targets up');
  for (const tg of order) { h.api.fireAt(tg, 'right', HAND); await frames(s, h, 1 / 60); }
  assert.equal(ev.mark.length, 3, 'three marks');
  assert.deepEqual(s.events.shot.map((e) => e.still), [true, true, true], 'every shot in the hold says so');
  assert.ok(s.events.shot.every((e) => e.hit), 'and each took its target');
  assert.equal(s.events.pop.length + s.events.cut.length, 0, 'nothing popped in the hold');
  assert.equal(s.cut.score.score, 0, 'nothing booked in the hold');
  // a target already marked is not taken again: the next shot at it goes past
  h.api.fireAt(h.api.targets().bubbles[0], 'left', HAND);
  await frames(s, h, 1 / 60);
  assert.equal(s.events.shot[3].hit, null);
  assert.equal(ev.mark.length, 3);
  // the field slows: a second of the song moves the targets a fraction of that
  const f0 = s.cut.fieldTime(), t0 = s.cut.time();
  await frames(s, h, 0.8);
  assert.ok(s.cut.fieldTime() - f0 < 0.4 * (s.cut.time() - t0), 'field ' + (s.cut.fieldTime() - f0).toFixed(3) + ' in ' + (s.cut.time() - t0).toFixed(3));
  // the comets hang just short of their targets, the seals and the lines are drawn
  const m = h.api.marks();
  assert.equal(m.flights.length, 3);
  assert.equal(m.slots.length, 3);
  assert.deepEqual(m.slots.map((x) => x.pips), [1, 2, 3], 'as many pips as the place in the order');
  for (const f of m.flights) assert.ok(dist(f.head, f.point) > 0.02, 'short of its target: ' + dist(f.head, f.point).toFixed(3));
  assert.equal(h.api.stats().still.fx.visible, true, 'the light lines draw');
  // the release and the catch-up
  await frames(s, h, 6);
  assert.equal(ev.release.length, 1);
  assert.equal(ev.markpop.length, 3);
  const pops = s.events.pop.filter((e) => e.by === 'still'), cuts = s.events.cut.filter((e) => e.by === 'still');
  assert.equal(pops.length, 2);
  assert.equal(cuts.length, 1);
  assert.ok([...pops, ...cuts].every((e) => e.onBeat === true), 'on the beat');
  assert.deepEqual(pops.map((e) => e.id), [order[0].id, order[1].id], 'in the order they were shot');
  for (let i = 0; i < 3; i++) assert.ok(Math.abs(ev.markpop[i].t - ev.release[0].marks[i].at) < 1e-9);
  // the multiplier read before each hit (x1 here: three on-beat hits climb it after the third) times the mark's step
  const want = pointsFor('pop', true, 1) * 1 + Math.round(pointsFor('pop', true, 2) * 1.5) + Math.round(pointsFor('cut', true, 3) * 2);
  assert.equal(s.cut.score.score, want);
  // only the last marked effect bubble plays its effect
  const fx = s.events.payload.filter((p) => p.id === order[0].id || p.id === order[1].id);
  assert.deepEqual(fx.map((p) => p.kind), ['spiral']);
  assert.equal(h.api.stats().still.fx.held, 0, 'nothing hangs any more');
  assert.equal(ev.still[ev.still.length - 1].on, false, 'the field caught up');
  assert.equal(s.cut.fieldTime(), s.cut.time(), 'and the field\'s clock is the song\'s again');
  h.dispose();
});

test('a press that hits nothing in a hold costs nothing and says still; the step holds', async () => {
  const s = stage('');
  s.cut.flowDev({ charge: true, step: 3 });
  s.cut.setPlan(PLAN);
  const h = await mountIt(s);
  await frames(s, h, 1.5);
  assert.equal(s.cut.mult.x, 3);
  assert.ok(h.api.squeeze('left'));
  h.api.fire('left', HAND, { x: 0, y: -1, z: 0.2 });
  await frames(s, h, 1 / 60);
  const e = s.events.shot[s.events.shot.length - 1];
  assert.equal(e.hit, null);
  assert.equal(e.still, true);
  assert.equal(s.cut.mult.x, 3);
  h.dispose();
});

test('a seek in a hold drops the marks softly with nothing booked', async () => {
  const s = stage('');
  const ev = listen(s);
  s.cut.flowDev({ charge: true });
  s.cut.setPlan(PLAN);
  const h = await mountIt(s);
  await frames(s, h, 1.5);
  assert.ok(h.api.squeeze('right'));
  h.api.fireAt(h.api.targets().bubbles[0], 'right', HAND);
  await frames(s, h, 0.2);
  assert.equal(ev.mark.length, 1);
  s.cut.reset();
  s.cut.tick(1 / 60); h.frame(1 / 60);
  assert.equal(ev.still[ev.still.length - 1].cancelled, true);
  s.cut.tick(1 / 60); h.frame(1 / 60);
  assert.equal(ev.markpop.length, 0);
  assert.equal(s.events.pop.filter((e) => e.by === 'still').length, 0);
  assert.equal(s.cut.score.score, 0);
  assert.equal(h.api.marks().flights.length, 0);
  h.dispose();
});

test('the multiplier: every hit\'s points are times cut.mult.x as it is booked', async () => {
  const s = stage('');
  s.cut.flowDev({ step: 5 });
  s.cut.setPlan([PLAN[0]]);
  const h = await mountIt(s);
  let fired = false;
  await frames(s, h, 2.2, (t) => { const b = h.api.targets().bubbles[0]; if (b && !fired && t >= 1.8) { fired = true; h.api.fireAt(b, 'right', HAND); } });
  const p = s.events.pop.find((e) => e.by === 'shot');
  assert.ok(p && p.onBeat);
  assert.equal(s.cut.score.score, pointsFor('pop', true, 1) * 5);
  // a phrase's points (already multiplied by the contract) are booked as they come
  s.cut.emit('phrase', { t: s.cut.time(), point: { x: 0, y: 0, z: -2 }, points: 750 });
  assert.equal(s.cut.score.score, pointsFor('pop', true, 1) * 5 + 750);
  h.dispose();
});

test('flow=off: the field\'s clock is the song\'s, no ring, no hold, no multiplier, and the marks draw nothing', async () => {
  const s = stage('');
  s.cut.setFlow(false);
  s.cut.flowDev({ charge: true, step: 5 });
  s.cut.setPlan([PLAN[0]]);
  const h = await mountIt(s);
  let fired = false, same = true;
  await frames(s, h, 2.2, (t) => {
    if (s.cut.fieldTime() !== s.cut.time()) same = false;
    const b = h.api.targets().bubbles[0];
    if (b && !fired && t >= 1.8) { fired = true; h.api.fireAt(b, 'right', HAND); }
  });
  assert.ok(same);
  assert.equal(h.api.squeeze('right'), false);
  assert.equal(s.cut.score.score, pointsFor('pop', true, 1), 'x1');
  const st = h.api.stats().still;
  assert.equal(st.ring, 0, 'no charge ring');
  assert.equal(st.fx.visible, false, 'the light lines never draw');
  assert.equal(st.fx.puts, 0);
  h.dispose();
});

test('the charge ring rises over at least 0.3 s and the light lines draw only while a mark hangs', async () => {
  const s = stage('');
  s.cut.setPlan(PLAN);
  const h = await mountIt(s);
  await frames(s, h, 1 / 60);
  assert.ok(h.api.stats().still.ring < 0.1, 'not in one frame');
  await frames(s, h, 0.5);
  assert.equal(h.api.stats().still.ring, 1);
  assert.equal(h.api.stats().still.fx.visible, false, 'no lines at rest');
  assert.ok(STILL.maxMarks <= 8);
  h.dispose();
});
