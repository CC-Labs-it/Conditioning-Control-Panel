// Round ten (handoff-1129/tc-phone-cockpit/bounce/NOTES.md "Copy price and copies on screen"): a further Bouncing
// Button copy in the plain shop costs at least copyPayback seconds of the income-paced part of what it adds.
import test from 'node:test';
import assert from 'node:assert/strict';
import * as E from '../sim/economy.js';
import { CONFIG } from '../data/config.js';

const T = CONFIG.BOUNCE_TUNES;
const geometric = (n, t) => 3 * CONFIG.PRICE_SCALE * (t.price || 1) * 1.5 ** n;
const at = (fps, n) => { const s = E.createRun(); s.base.fps = fps; s.owned.stray = n; return s; };
const paced = (s, n, t) => E.copyGain(s, n, t) - CONFIG.WALLS_PER_STRAY * s.base.wall;

test('the rally row the game plays names a copy payback; the off row has none and prices copies as before', () => {
  assert.equal(CONFIG.BOUNCE_TUNE, 'rally');
  assert.ok(T.rally.copyPayback >= 200 && T.rally.copyPayback <= 600, `copyPayback ${T.rally.copyPayback}`);
  assert.equal(T.off.copyPayback, undefined);
  for (const n of [1, 5, 11]) assert.equal(E.copyFloor(at(300, n), n, T.off), 0);
});

test('the first copy, a fresh run and a Journey keep the old price', () => {
  assert.equal(E.copyFloor(at(300, 0), 0, T.rally), 0, 'the first copy');
  for (let n = 1; n < 12; n++) assert.equal(E.copyFloor(at(0, n), n, T.rally), 0, `no income yet, copy ${n + 1}`);
  const j = at(300, 11); j.store.journey = { ranks: {}, specs: {} };
  assert.equal(E.copyFloor(j, 11, T.rally), 0, 'a Journey prices from its own plan');
});

test('with income a further copy pays its income-paced part back in exactly copyPayback seconds, and dearer per copy', () => {
  let last = 0;
  for (let n = 1; n < 12; n++) {
    const s = at(300, n), floor = E.copyFloor(s, n, T.rally);
    assert.ok(Math.abs(floor / paced(s, n, T.rally) - T.rally.copyPayback) < 1e-9);
    assert.ok(floor > last, `copy ${n + 1} costs more than copy ${n}`);
    last = floor;
  }
});

test('the shop price is the higher of the copy curve (copyRatio) and the floor, in the plain shop only', () => {
  E.setBounceTune('rally');
  try {
    for (const n of [1, 6, 11]) for (const fps of [0, 300, 5000]) {
      const s = at(fps, n);
      const want = Math.max(geometric(n, T.rally) / 1.5 ** n * T.rally.copyRatio ** n, E.copyFloor(s, n, T.rally));
      assert.ok(Math.abs(E.price(s, "stray") - want) <= Math.max(1, want * 0.02), `copy ${n + 1} at ${fps}/s: ${E.price(s, 'stray')} vs ${want}`);
    }
    const j = at(300, 6); j.store.journey = { ranks: {}, specs: {} };
    assert.equal(E.copyCurve(j, 6, T.rally), geometric(6, { price: 1 }), 'a Journey keeps 1.5 per copy and no retune');
  } finally { E.setBounceTune(CONFIG.BOUNCE_TUNE); }
});

test('copy worth: each further copy lifts the income-linked share of every copy by the row growth, never in a Journey', () => {
  assert.equal(T.rally.growth, 0.09);
  assert.equal(T.rally.journeyGrowth, 0);
  assert.equal(E.copyGrowth(12, T.rally), 1.09 ** 11);
  assert.equal(E.copyGrowth(1, T.rally), 1);
  assert.equal(E.copyGrowth(12, T.rally, true), 1, 'the Journey plays as before');
  assert.equal(E.copyGrowth(12, T.off), 1, 'off is the game before');
  // the twelfth copy adds more than the eleventh, staying, at the same income
  const s = at(300, 11);
  assert.ok(E.copyGain(s, 11, T.rally) > E.copyGain(s, 10, T.rally));
});

test('an old save keeps every copy, and its next copy is priced on the copy curve', () => {
  E.setBounceTune('rally');
  try {
    const s = at(250, 11);
    E.lump(s, 1e7);
    assert.equal(E.count(s, 'stray'), 11);
    const twelfth = E.price(s, 'stray');
    assert.ok(Math.abs(twelfth - 3 * CONFIG.PRICE_SCALE * 1.07 * 2.6 ** 11) < 1, `twelfth at ${twelfth}`);
    assert.equal(E.buy(s, 'stray').ok, true);
    assert.equal(E.count(s, 'stray'), 12);
    assert.equal(E.buy(s, 'stray').reason, 'closed', 'the shop max of 12 stands');
  } finally { E.setBounceTune(CONFIG.BOUNCE_TUNE); }
});

test('the reference player takes a copy that pays back within copyTake, like any other buy; off keeps the old rule', () => {
  const rate = { walls: CONFIG.WALLS_PER_STRAY, bounce: 1 };
  assert.equal(E.takesCopy(at(250, 11), 1e6, rate, T.off), false);
  assert.equal(E.takesCopy(at(250, 11), 1, rate, T.off), true, 'one copy paying back inside STRAY_PAYBACK_S');
  const s = at(300, 8), gain = E.copyGain(s, 8, T.rally);
  assert.equal(T.rally.copyTake, 330);
  assert.equal(E.takesCopy(s, gain * 329, rate, T.rally), true);
  assert.equal(E.takesCopy(s, gain * 331, rate, T.rally), false, 'a copy that pays back slower than the other buys waits');
});
