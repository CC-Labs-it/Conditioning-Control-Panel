// node --test dome/cut/tests/   round 13 (pass 22, lane BLADE): the Laser's rules in the contract: its own ring,
// the squeeze, four bars ending on a beat, what a laser cut counts for, the swing ladder. No browser, no lane.
import { test } from 'node:test';
import { powerRow } from '../hud/board.js';
import assert from 'node:assert/strict';
import { createCut, makeGrid, LASER, STILL, RUSH, sweepMul } from '../core/contract.js';

function setup() {
  const cut = createCut();
  const clock = { t: 0 };
  cut.setGrid(makeGrid({ bpm: 120, offset: 0 }));
  cut.setClock(() => clock.t);
  cut.setPhase('play');
  const told = [];
  for (const name of ['mult', 'charge', 'lasercharge', 'laser', 'buff', 'still']) cut.on(name, (e) => told.push({ name, ...e }));
  const go = (t) => { while (clock.t < t - 1e-9) { clock.t = Math.min(t, clock.t + 0.05); cut.tick(0.05); } };
  const hit = (kind = 'cut', by = 'shot', onBeat = true) => {
    const e = { id: 'x' + Math.random(), t: clock.t, onBeat, point: { x: 0, y: 0, z: -3 }, by };
    cut.emit(kind === 'word' ? 'wordcut' : kind, e);
  };
  return { cut, clock, told, go, hit };
}

test('the numbers are the ones the design names', () => {
  assert.deepEqual({ ...LASER }, { chargeCuts: 10, bars: 4, sweepBeats: 0.5, sweepStep: 0.5, sweepMax: 8 });
  assert.equal(sweepMul(0), 1);
  assert.equal(sweepMul(1), 1.5);
  assert.equal(sweepMul(7), 4.5);
  assert.equal(sweepMul(20), 4.5, 'the ladder stops at the eighth cut');
});

test('only picture cards and words fill the laser ring, on or off the beat; bubbles never do', () => {
  const { cut, hit, told } = setup();
  for (let i = 0; i < 20; i++) hit('pop');
  assert.equal(cut.laser.charge, 0);
  for (let i = 0; i < 5; i++) hit('cut', 'shot', false);
  assert.ok(Math.abs(cut.laser.charge - 0.5) < 1e-9);
  for (let i = 0; i < 4; i++) hit('word');
  assert.equal(cut.laser.ready, false);
  hit('cut', 'still');
  assert.equal(cut.laser.ready, true);
  assert.equal(told.filter((e) => e.name === 'lasercharge' && e.ready).length, 1);
});

test('the two rings share no charge: on-beat bubbles fill the Stillness only', () => {
  const { cut, hit } = setup();
  for (let i = 0; i < STILL.chargeHits; i++) hit('pop');
  assert.equal(cut.still.ready, true);
  assert.equal(cut.laser.charge, 0);
});

test('a squeeze answers false until ready, then the laser runs four bars and ends on a beat', () => {
  const { cut, hit, go, clock, told } = setup();
  assert.equal(cut.laserStart('right'), false);
  for (let i = 0; i < LASER.chargeCuts; i++) hit('cut');
  go(1.13);
  assert.equal(cut.laserStart('right'), true);
  assert.equal(cut.laser.on, true);
  assert.equal(cut.laser.ready, false);
  assert.equal(cut.laser.charge, 0);
  // 120 BPM: a beat is 0.5 s; the beat after 1.13 is beat 3 (1.5 s), the end 16 beats later at 9.5 s... from beatCount
  assert.ok(Math.abs(cut.laser.until - 9.0) < 1e-6 || Math.abs(cut.laser.until - 9.5) < 1e-6, 'ends on a beat: ' + cut.laser.until);
  assert.ok(Math.abs((cut.laser.until * 2) - Math.round(cut.laser.until * 2)) < 1e-6);
  const on = told.find((e) => e.name === 'laser' && e.on);
  assert.equal(on.hand, 'right');
  assert.equal(on.cancelled, false);
  go(5);
  assert.ok(cut.laser.left > 0 && cut.laser.left <= LASER.bars * 4);
  assert.equal(cut.laserStart('right'), false, 'no second laser while one runs');
  go(cut.laser.until + 0.1);
  assert.equal(cut.laser.on, false);
  const off = told.filter((e) => e.name === 'laser' && !e.on);
  assert.equal(off.length, 1);
  assert.equal(off[0].cancelled, false);
  void clock;
});

test('while the laser runs a missed press and an edge bubble cost nothing; laser cuts climb Depth and nothing else', () => {
  const { cut, hit, go } = setup();
  for (let i = 0; i < LASER.chargeCuts; i++) hit('cut');
  const step0 = cut.mult.step, count0 = cut.buff.count, still0 = cut.still.charge;
  go(0.6);
  assert.equal(cut.laserStart('right'), true);
  cut.emit('shot', { hand: 'right', hit: null });
  assert.equal(cut.buff.count, count0, 'a missed press leaves the count toward a Rush');
  cut.emit('pop', { id: 'e', by: 'edge', onBeat: false });
  assert.equal(cut.mult.step, step0);
  assert.equal(cut.buff.count, 0, 'pass 27 (STREAK): a bubble that goes off by itself ends the count toward a Rush, also while the laser runs');
  for (let i = 0; i < 6; i++) hit('cut', 'laser');
  assert.ok(cut.mult.step > step0, 'laser cuts climb the multiplier');
  assert.equal(cut.buff.count, 0, 'laser cuts count toward no Rush');
  assert.equal(cut.still.charge, still0, 'nor fill the Stillness');
  assert.equal(cut.laser.charge, 0, 'nor refill the laser');
  for (let i = 0; i < 10; i++) hit('cut');
  assert.equal(cut.laser.charge, 0, 'shots while it runs fill nothing of the laser ring');
});

test('a Rush is not started or lengthened by laser cuts', () => {
  const { cut, hit, go } = setup();
  for (let i = 0; i < LASER.chargeCuts; i++) hit('cut');
  assert.equal(cut.buff.count, 10);
  go(0.6);
  cut.laserStart('right');
  for (let i = 0; i < RUSH.hits * 2; i++) hit('cut', 'laser');
  assert.equal(cut.buff.on, false);
});

test('a seek cancels the laser; a fresh run clears its ring', () => {
  const { cut, hit, go, clock, told } = setup();
  for (let i = 0; i < LASER.chargeCuts; i++) hit('cut');
  go(2);
  cut.laserStart('left');
  clock.t = 0.2; cut.tick(0.016);
  assert.equal(cut.laser.on, false);
  assert.equal(told.filter((e) => e.name === 'laser' && !e.on)[0].cancelled, true);
  for (let i = 0; i < 4; i++) hit('cut');
  assert.ok(cut.laser.charge > 0);
  cut.reset();
  assert.equal(cut.laser.charge, 0);
  assert.equal(cut.laser.ready, false);
});

test('flow=off, a theater mode and a take leave the laser at rest', () => {
  const { cut, hit } = setup();
  cut.setFlow(false);
  for (let i = 0; i < 12; i++) hit('cut');
  assert.equal(cut.laser.charge, 0);
  assert.equal(cut.laserStart('right'), false);
  cut.setFlow(true);
  cut.setMode('watch');
  for (let i = 0; i < 12; i++) hit('cut');
  assert.equal(cut.laser.charge, 0);
});

test('flowdev laser keeps the ring full; laseron keeps the laser running', () => {
  const a = setup();
  a.cut.flowDev({ laser: true });
  a.go(0.2);
  assert.equal(a.cut.laser.ready, true);
  assert.equal(a.cut.laser.on, false);
  const b = setup();
  b.cut.flowDev({ laseron: true });
  b.go(0.2);
  assert.equal(b.cut.laser.on, true);
  b.go(b.cut.laser.until + 0.2);
  assert.equal(b.cut.laser.on, true, 'held on: a new one starts as the last ends');
});

test('the Stillness and the laser run together: both squeezes answer true', () => {
  const { cut, hit, go } = setup();
  for (let i = 0; i < STILL.chargeHits; i++) hit('pop');
  for (let i = 0; i < LASER.chargeCuts; i++) hit('cut');
  go(0.6);
  assert.equal(cut.stillStart('left'), true);
  assert.equal(cut.laserStart('right'), true);
  assert.equal(cut.still.on && cut.laser.on, true);
});

test('the board (lane SCORE) reads the real laser: its bar drains from since to until, and left in beats falls back right', () => {
  const cut = { still: { on: false }, buff: { on: false }, laser: { ready: false, charge: 0, on: true, since: 10, until: 18, left: 16 } };
  assert.equal(powerRow(cut, 10).kind, 'laser');
  assert.equal(powerRow(cut, 10).k, 1);
  assert.equal(powerRow(cut, 14).k, 0.5);
  assert.equal(powerRow(cut, 18).k, 0);
  const noSpan = { still: { on: false }, buff: { on: false }, laser: { on: true, since: 0, until: 0, left: 8 } };
  assert.equal(powerRow(noSpan, NaN).k, 0.5, 'eight beats of sixteen');
});
