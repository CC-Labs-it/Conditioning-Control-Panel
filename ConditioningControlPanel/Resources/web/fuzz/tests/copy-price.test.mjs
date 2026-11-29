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

test('the shop price is the higher of the old curve and the floor, in the plain shop only', () => {
  E.setBounceTune('rally');
  try {
    for (const n of [1, 6, 11]) {
      const s = at(300, n);
      const want = Math.max(geometric(n, T.rally), E.copyFloor(s, n, T.rally));
      assert.ok(Math.abs(E.price(s, 'stray') - want) / want < 0.02, `copy ${n + 1}: ${E.price(s, 'stray')} vs ${want}`);
    }
  } finally { E.setBounceTune(CONFIG.BOUNCE_TUNE); }
});

test('a save with eleven cheap copies keeps them, and the twelfth is priced on the floor', () => {
  E.setBounceTune('rally');
  try {
    const s = at(250, 11);
    E.lump(s, 1e7);
    assert.equal(E.count(s, 'stray'), 11);
    assert.ok(E.copyOnFloor(s));
    assert.ok(E.price(s, 'stray') > 1000, `twelfth at ${E.price(s, 'stray')}`);
    assert.equal(E.buy(s, 'stray').ok, true);
    assert.equal(E.count(s, 'stray'), 12);
    assert.equal(E.buy(s, 'stray').reason, 'closed', 'the shop max of 12 stands');
  } finally { E.setBounceTune(CONFIG.BOUNCE_TUNE); }
});

test('the reference player keeps the old copy rule and also takes a copy priced on the floor', () => {
  const s = at(250, 11);
  const rate = { walls: CONFIG.WALLS_PER_STRAY, bounce: 1 };
  assert.equal(E.takesCopy(s, 1e6, rate, T.off), false);
  assert.equal(E.takesCopy(s, 1, rate, T.off), true, 'one copy paying back inside STRAY_PAYBACK_S');
  assert.equal(E.takesCopy(s, 1e6, rate, T.rally), true, 'a floor-priced copy is a buy like any other');
  assert.equal(E.takesCopy(at(0, 11), 1e6, rate, T.rally), false, 'no income: the old curve rules and the old rule waits');
});
