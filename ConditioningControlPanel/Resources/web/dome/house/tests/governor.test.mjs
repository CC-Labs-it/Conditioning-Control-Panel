// Pass 23 (lane PERF): the house's frame governor steps one rung at a time, with hysteresis, only while a level plays.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createGovernor, govKnob, rungEffects, GOV, GOV_TOP, GOV_RUNGS } from '../governor.js';

// a fake clock and a fake meter: frames of a given period, for a given number of seconds
function rig(pin = null) {
  let t = 0;
  const g = createGovernor({ now: () => t, pin });
  const run = (periodMs, seconds, eligible = true, hz = 72) => { const end = t + seconds * 1000; while (t < end) { t += periodMs; g.frame(periodMs, hz, eligible); } return g.rung; };
  return { g, run, at: () => t };
}
const GOOD = 1000 / 72, BAD = 3 * 1000 / 72;

test('good frames never step', () => {
  const { g, run } = rig();
  run(GOOD, 60);
  assert.equal(g.rung, 0); assert.equal(g.steps, 0);
});

test('about 3 s of late frames step down one rung, never two steps closer than 3 s', () => {
  const { g, run, at } = rig();
  const when = []; let was = 0;
  for (let k = 0; k < 600; k++) { run(BAD, 0.05); if (g.rung !== was) { when.push(at()); was = g.rung; } }
  assert.equal(g.rung, GOV_TOP, 'stops at the top rung');
  assert.equal(when.length, GOV_TOP);
  assert.ok(when[0] >= 2900 && when[0] <= 3200, 'the first step after about 3 s: ' + when[0]);
  for (let i = 1; i < when.length; i++) assert.ok(when[i] - when[i - 1] >= GOV.gapS * 1000 - 1);
});

test('about 10 s of good frames step back up one rung', () => {
  const { g, run } = rig();
  run(BAD, 8);
  const low = g.rung;
  assert.ok(low >= 2);
  run(GOOD, 9);
  assert.equal(g.rung, low);
  run(GOOD, 2.5);
  assert.equal(g.rung, low - 1);
  run(GOOD, 10.5);
  assert.equal(g.rung, low - 2);
});

test('a mixed share between the thresholds holds the rung (hysteresis)', () => {
  const { g, run } = rig();
  // one frame in seven late: about 14 %, over upShare and under downShare
  let t = 0; for (let k = 0; k < 72 * 30; k++) run(k % 7 === 0 ? BAD : GOOD, 0.001);
  assert.equal(g.rung, 0);
  assert.ok(GOV.upShare < 1 / 7 && 1 / 7 < GOV.downShare);
});

test('no step outside a level, in a Stillness, the pause or a card (eligible false), and the counts restart', () => {
  const { g, run } = rig();
  run(BAD, 2.5);
  run(BAD, 30, false);
  assert.equal(g.rung, 0);
  run(BAD, 2.5);
  assert.equal(g.rung, 0, 'the run of late seconds started over');
  run(BAD, 1.6);
  assert.equal(g.rung, 1);
});

test('the late line is 1.5 periods of the session rate', () => {
  const a = rig(); a.run(1000 / 90 * 1.4, 10, true, 90); assert.equal(a.g.rung, 0);
  const b = rig(); b.run(1000 / 90 * 1.6, 10, true, 90); assert.ok(b.g.rung >= 1);
});

test('gov=off and gov=<n>', () => {
  assert.deepEqual(govKnob('?gov=off'), { off: true, pin: null });
  assert.deepEqual(govKnob('?gov=3'), { off: false, pin: 3 });
  assert.deepEqual(govKnob('?gov=9'), { off: false, pin: GOV_TOP });
  assert.deepEqual(govKnob('?frames=1'), { off: false, pin: null });
  const { g, run } = rig(3);
  run(GOOD, 30);
  assert.equal(g.rung, 3); assert.equal(g.steps, 0); assert.equal(g.state().pinned, true);
});

test('the rungs, cheapest look cost first', () => {
  assert.deepEqual(GOV_RUNGS, ['none', 'foveate', 'tiles8', 'tilesHeld', 'mipHalf']);
  assert.deepEqual(rungEffects(0), { foveate: false, tileStepS: null, tilesHeld: false, mipEvery: 1 });
  assert.deepEqual(rungEffects(1), { foveate: true, tileStepS: null, tilesHeld: false, mipEvery: 1 });
  assert.deepEqual(rungEffects(2), { foveate: true, tileStepS: 1 / 8, tilesHeld: false, mipEvery: 1 });
  assert.deepEqual(rungEffects(3), { foveate: true, tileStepS: 1 / 8, tilesHeld: true, mipEvery: 1 });
  assert.deepEqual(rungEffects(4), { foveate: true, tileStepS: 1 / 8, tilesHeld: true, mipEvery: 2 });
});

test('the house wires the governor, the dealer holds, the sync lane paces the mips, the frame log carries the rung', () => {
  const main = readFileSync(new URL('../main.js', import.meta.url), 'utf8');
  assert.match(main, /createGovernor\(\{ pin: govK\.pin \}\)/);
  assert.match(main, /dealer\.setLiveHeld\(/);
  assert.match(main, /governor: \(\) => \(gov \? gov\.state\(\) : null\)/);
  const dealer = readFileSync(new URL('../../feed/dealer.js', import.meta.url), 'utf8');
  assert.match(dealer, /setLiveHeld\(on\)/);
  const sync = readFileSync(new URL('../../cut/sync/index.js', import.meta.url), 'utf8');
  assert.match(sync, /setMipEvery\(n\)/);
  const heart = readFileSync(new URL('../../cut/sync/heart.js', import.meta.url), 'utf8');
  assert.match(heart, /tex\.onUpdate = onUp/);
  const flog = readFileSync(new URL('../framelog.js', import.meta.url), 'utf8');
  assert.match(flog, /gov: governor\(\)/);
});
