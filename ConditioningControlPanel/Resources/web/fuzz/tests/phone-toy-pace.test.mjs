// Feedback round 1, item 7 of the T&C phone beta (2026-12-01, owner: "lets have the active toys open less often (about 30%
// lower, toy box, dispenser, slot, etc), and also pay more to compensate"): on the phone cockpit every timed toy waits
// 1 / TOY_PACE as long and pays 1 / TOY_PACE as much, through one knob. The desktop runs at pace 1, exactly as before.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { TOY_PACE, toyPace, toyWaitMs, toyPay, TAG_ORDER } from '../ui/cockpit-rules.js';
import { coinMs, slotStepRanked } from '../ui/unlocks/arcade/slot-upgrades.js';
import { boxInterval, createToyBox, restoreBox } from '../ui/unlocks/arcade/toy-box-model.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('one knob: 0.7, the phone only', () => {
  assert.equal(TOY_PACE, 0.7);
  assert.equal(toyPace(true), TOY_PACE);
  assert.equal(toyPace(false), 1);
});

test('waits grow by 1 / TOY_PACE, to the whole second; pace 1 leaves them alone', () => {
  for (const ms of [15000, 17600, 22000, 26000, 30000, 35000, 45000, 90000]) {
    assert.equal(toyWaitMs(ms, 1), ms);
    const w = toyWaitMs(ms, TOY_PACE);
    assert.equal(w % 1000, 0);
    assert.ok(Math.abs(w - ms / TOY_PACE) <= 500, `${ms} -> ${w}`);
  }
  assert.equal(coinMs(0), 45000, 'desktop slots unchanged');
  assert.equal(coinMs(0, TOY_PACE), 64000);
  assert.equal(coinMs(2, TOY_PACE), 50000);
  const s = { coins: 0, elapsed: 0 };
  slotStepRanked(s, 63999, 0, TOY_PACE);
  assert.equal(s.coins, 0, 'the clock it prints is the clock it keeps');
  slotStepRanked(s, 1, 0, TOY_PACE);
  assert.equal(s.coins, 1);
});

test('the Toy Box rolls its wait 1 / TOY_PACE longer, and a reload keeps it', () => {
  const r = () => 0.5;
  assert.equal(boxInterval(r), 22.5);
  assert.ok(Math.abs(boxInterval(r, TOY_PACE) - 22.5 / TOY_PACE) < 1e-9);
  const box = createToyBox(() => 1, TOY_PACE);
  assert.ok(Math.abs(box.interval - 30 / TOY_PACE) < 1e-9);
  const back = restoreBox({ ...box, round: 0, pieces: [], tray: [], placed: [] }, TOY_PACE);
  assert.ok(Math.abs(back.nextIn - 30 / TOY_PACE) < 1e-9, 'not clamped back to the desktop 30 s');
  assert.equal(restoreBox({ ...box, round: 0, pieces: [], tray: [], placed: [] }).nextIn, 30, 'desktop clamp unchanged');
});

test('a timed toy pays 1 / TOY_PACE as much on the phone; anything else, and the desktop, pay as before', () => {
  for (const id of TAG_ORDER) {
    assert.ok(Math.abs(toyPay(70, id, TOY_PACE) - 100) < 1e-9, id);
    assert.equal(toyPay(70, id, 1), 70);
  }
  assert.equal(toyPay(70, 'gold', TOY_PACE), 70);
  assert.deepEqual([...TAG_ORDER], ['mini_slots', 'dispenser', 'toy_box', 'wheel', 'boxes']);
  assert.match(src('../ui/context.js'), /pay: \(amount, source = item\.id, at = null\) => engine\.pay\(popupPay\(toyPay\(amount, item\.id, toyPaceFor\(item\.id, PHONE_SHELL\)\), popupPace\(item\.id, PHONE_SHELL\)\), source, at, item\.id\),/);
});

test('every timed toy takes its wait through the knob', () => {
  assert.match(src('../ui/unlocks/arcade/dispenser.js'), /const cooldown = \(\) => toyWaitMs\(/);
  assert.match(src('../ui/unlocks/arcade/dispenser.js'), /autopilot\(ctx, \{ dueMs: toyWaitMs\(30000, pace\) \}\)/);
  assert.match(src('../ui/unlocks/arcade/slots.js'), /slotStepRanked\(s,step,rank\(\),pace\)/);
  assert.match(src('../ui/unlocks/basics/prize-wheel.js'), /const fullWait = toyWaitMs\(WHEEL_WAIT \* 1000, toyPace\(PHONE_SHELL\)\) \/ 1000;/);
  assert.match(src('../ui/unlocks/arcade/toy-box.js'), /restoreBox\(ctx\.store\.get\('box'\), pace(, plus)?\) \|\| createToyBox\(ctx\.rng, pace\)/);
  assert.match(src('../ui/unlocks/basics/side.js'), /ctx\.every\(toyWaitMs\(26000, toyPace\(phoneShell\) \* popupPace\('boxes', phoneShell\)\), drop\)/);
});
