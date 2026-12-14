// Pass 32, lane PLAY, change 1 (the owner's pick "pay marks at level end"): when the level ends while a hold runs, the
// hold is released at once and every marked target pops and pays exactly as a normal release would, before the
// results card reads the score. Before this pass the level's end dropped the marks unpaid (p31 rules R4).
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createCut, makeGrid, STILL } from '../core/contract.js';
import { stage, mountIt, frames, HAND } from './stage-harness.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));

function listen(s) {
  const ev = { still: [], mark: [], release: [], markpop: [] };
  for (const k of Object.keys(ev)) s.cut.on(k, (e) => ev[k].push({ ...e, now: s.cut.time() }));
  return ev;
}
const PLAN = [
  { type: 'bubble', kind: 'subliminal', at: 1.0, popAt: 1.42, az: -14, el: 8 },
  { type: 'card', at: 1.0, popAt: 1.42, az: 0, el: 2 },
];
/** A hold with a bubble and a card marked; answers the stage, its events, the lane and the targets' ids. */
async function markTwo() {
  const s = stage('');
  const ev = listen(s);
  s.cut.flowDev({ charge: true });
  s.cut.setPlan(PLAN.map((e) => ({ ...e })));
  const h = await mountIt(s);
  await frames(s, h, 1.5);
  assert.ok(h.api.squeeze('right'), 'the hold began');
  const T = h.api.targets();
  h.api.fireAt(T.bubbles[0], 'right', HAND); await frames(s, h, 1 / 60);
  h.api.fireAt(T.cards[0], 'right', HAND); await frames(s, h, 1 / 60);
  assert.equal(ev.mark.length, 2, 'two marks');
  s.cut.flowDev({});
  return { s, ev, h, T };
}

test('the level ends inside a hold: every mark pops and pays as the release would, before the phase leaves play', async () => {
  // the same hold, released by its own clock: what a normal release pays
  const n = await markTwo();
  await frames(n.s, n.h, 6);
  assert.equal(n.ev.markpop.length, 2);
  const normal = n.s.cut.score.score;
  assert.ok(normal > 0, 'a normal release pays: ' + normal);
  n.h.dispose();

  const { s, ev, h, T } = await markTwo();
  assert.equal(s.cut.score.score, 0, 'nothing booked in the hold');
  let atEnd = null;
  s.cut.on('phase', (p) => { if (p === 'done') atEnd = s.cut.score.score; });
  s.cut.setPhase('done');
  assert.equal(ev.release.length, 1, 'the hold was released');
  assert.equal(ev.markpop.length, 2, 'both marks popped');
  assert.deepEqual(ev.markpop.map((m) => m.mul), [1, 1 + STILL.markStep], 'each with its own step');
  assert.ok(ev.markpop.every((m) => m.end === true), 'told as the level\'s end');
  assert.equal(s.cut.score.score, normal, 'paid exactly as the normal release: ' + s.cut.score.score + ' of ' + normal);
  assert.equal(atEnd, normal, 'paid before anyone hears the run end');
  const pop = s.events.pop.find((e) => e.id === T.bubbles[0].id), cut = s.events.cut.find((e) => e.id === T.cards[0].id);
  assert.ok(pop && pop.by === 'still' && pop.onBeat === true, 'the bubble popped by the release, on the beat');
  assert.ok(cut && cut.by === 'still' && cut.onBeat === true, 'the card was cut by the release, on the beat');
  const last = ev.still[ev.still.length - 1];
  assert.equal(last.on, false); assert.notEqual(last.cancelled, true, 'not a cancel');
  assert.equal(s.cut.still.on || s.cut.still.catching, false, 'the hold is over');
  assert.equal(s.cut.marked('bubble', T.bubbles[0].id), false);
  assert.equal(s.cut.fieldTime(), s.cut.time(), 'the field is back on the song\'s clock');
  await frames(s, h, 1);
  assert.equal(h.api.stats().still.hanging, 0, 'nothing hangs');
  assert.equal(ev.markpop.length, 2, 'nothing popped twice');
  assert.equal(s.cut.score.score, normal, 'nothing paid twice');
  h.dispose();
});

test('cut.settle() pays the marks while the phase is still play (what the stream lane calls before it reads the score)', async () => {
  const { s, ev, h } = await markTwo();
  assert.equal(s.cut.settle(), 2, 'two marks popped');
  assert.equal(s.cut.phase, 'play');
  assert.ok(s.cut.score.score > 0, 'paid');
  const paid = s.cut.score.score;
  s.cut.setPhase('done');
  assert.equal(ev.markpop.length, 2, 'the phase change pops nothing more');
  assert.equal(s.cut.score.score, paid);
  assert.equal(s.cut.settle(), 0, 'nothing to settle after the run');
  h.dispose();
});

test('the stream lane settles the hold first thing in finish(), before it reads the score for the results card', () => {
  const src = fs.readFileSync(path.join(here, '..', 'stream', 'index.js'), 'utf8');
  const a = src.indexOf('function finish(by)');
  assert.ok(a > 0);
  const body = src.slice(a, src.indexOf('cut.setPhase(\'done\')', a));
  const settle = body.indexOf('cut.settle()'), score = body.indexOf('const sc = cut.score');
  assert.ok(settle > 0 && score > settle, 'cut.settle() comes before the score is read');
});

test('a release already popping: the level\'s end pops only the marks still waiting, and no seek, leave or theater pays', () => {
  const cut = createCut();
  const clock = { t: 0 };
  cut.setGrid(makeGrid({ bpm: 120, offset: 0 }));
  cut.setClock(() => clock.t);
  cut.setPhase('play');
  const pops = [];
  cut.on('markpop', (e) => pops.push(e));
  const go = (t) => { while (clock.t < t - 1e-9) { clock.t = Math.min(t, clock.t + 0.01); cut.tick(0.01); } };
  cut.flowDev({ charge: true }); go(0.05); cut.flowDev({});
  assert.ok(cut.stillStart('right'));
  for (let i = 0; i < 4; i++) assert.ok(cut.mark({ type: 'bubble', id: 'b' + i, point: { x: 0, y: 0, z: -3 } }));
  go(cut.still.until + 0.1);   // the first marks have popped, the rest wait
  const early = pops.length;
  assert.ok(early > 0 && early < 4, 'part of the release has popped: ' + early);
  assert.equal(cut.settle(), 4 - early);
  assert.deepEqual(pops.map((p) => p.i), [0, 1, 2, 3], 'each mark once, in order');
  assert.ok(pops.slice(early).every((p) => p.end === true));
  assert.equal(cut.still.catching, false);

  // a leave to the doors (phase idle) still drops a hold unpaid, as before
  const c2 = createCut(); const k2 = { t: 0 };
  c2.setGrid(makeGrid({ bpm: 120, offset: 0 })); c2.setClock(() => k2.t); c2.setPhase('play');
  const p2 = []; c2.on('markpop', (e) => p2.push(e));
  c2.flowDev({ charge: true }); k2.t = 0.05; c2.tick(0.05); c2.flowDev({});
  assert.ok(c2.stillStart('right'));
  c2.mark({ type: 'card', id: 'c', point: { x: 0, y: 0, z: -1 } });
  c2.setPhase('idle'); k2.t += 0.05; c2.tick(0.05);
  assert.equal(p2.length, 0, 'leaving is not the level\'s end');
  assert.equal(c2.settle(), 0);
});
