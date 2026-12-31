// Feedback round 2, item B of the T&C phone beta (2026-12-01, owner: "also increase the reload time of slot and dispenser
// (balance giving more sparkles)"): on the phone cockpit the Mini Slots and the Dispenser wait 1.5 times their round 1
// phone wait and pay 1.5 times as much on top, so what they earn a minute stays about the same. The desktop is unchanged.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { TOY_PACE, RELOAD_SLOWER, toyPaceFor, toyWaitMs, toyPay, TAG_ORDER } from '../ui/cockpit-rules.js';
import { coinMs } from '../ui/unlocks/arcade/slot-upgrades.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('slots and dispenser only, 1.5 on top of TOY_PACE, the phone only', () => {
  assert.deepEqual({ ...RELOAD_SLOWER }, { mini_slots: 1.5, dispenser: 1.5 });
  for (const id of TAG_ORDER) assert.equal(toyPaceFor(id, false), 1, id);
  for (const id of ['toy_box', 'wheel', 'boxes']) assert.equal(toyPaceFor(id, true), TOY_PACE, id);
  for (const id of ['mini_slots', 'dispenser']) assert.ok(Math.abs(toyPaceFor(id, true) - TOY_PACE / 1.5) < 1e-12, id);
});

test('the waits: about 1.5 times the round 1 phone wait, whole seconds', () => {
  const p = toyPaceFor('dispenser', true);
  for (const ms of [30000, 22000, 15000, 12000]) {
    const before = toyWaitMs(ms, TOY_PACE), after = toyWaitMs(ms, p);
    assert.equal(after % 1000, 0);
    assert.ok(Math.abs(after / before - 1.5) < 0.04, `${ms}: ${before} -> ${after}`);
  }
  assert.equal(toyWaitMs(30000, p), 64000, 'dispenser 43 s -> 64 s');
  assert.equal(coinMs(0, toyPaceFor('mini_slots', true)), 96000, 'slots coin 64 s -> 96 s');
  assert.equal(coinMs(2, toyPaceFor('mini_slots', true)), 75000, 'big tray coin 50 s -> 75 s');
  assert.equal(coinMs(0, toyPaceFor('mini_slots', false)), 45000, 'desktop unchanged');
});

test('the pay: 1.5 times the round 1 phone pay, so a minute pays about the same', () => {
  for (const id of ['mini_slots', 'dispenser']) {
    const before = toyPay(70, id, TOY_PACE), after = toyPay(70, id, toyPaceFor(id, true));
    assert.ok(Math.abs(after / before - 1.5) < 1e-9, id);
    const perMinBefore = before / toyWaitMs(30000, TOY_PACE), perMinAfter = after / toyWaitMs(30000, toyPaceFor(id, true));
    assert.ok(Math.abs(perMinAfter / perMinBefore - 1) < 0.03, `${id} per minute`);
    assert.equal(toyPay(70, id, toyPaceFor(id, false)), 70);
  }
});

test('wired: the two toys and every pay take the toy\'s own pace', () => {
  assert.match(src('../ui/unlocks/arcade/dispenser.js'), /const pace = toyPaceFor\('dispenser', PHONE_SHELL\);/);
  assert.match(src('../ui/unlocks/arcade/slots.js'), /const pace=toyPaceFor\('mini_slots',PHONE_SHELL\);/);
  assert.match(src('../ui/context.js'), /engine\.pay\(popupPay\(toyPay\(amount, item\.id, toyPaceFor\(item\.id, PHONE_SHELL\)\), popupPace\(item\.id, PHONE_SHELL\)\), source, at, item\.id\)/);
});
