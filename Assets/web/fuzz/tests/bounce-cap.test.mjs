// Round ten (handoff-1129/tc-phone-cockpit/bounce/NOTES.md "Copy price and copies on screen"): a phone in the small
// edition draws every Bouncing Button copy it owns, up to the shop's max, and a copy it does not draw pays the same.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { PHONE_CAPS } from '../data/editions.js';
import { ITEMS } from '../data/items.js';
import { capPlan } from '../ui/phone-caps.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('the phone copy cap is the shop max, so every owned copy is drawn', () => {
  const max = ITEMS.find((it) => it.id === 'stray').grow.max;
  assert.equal(max, 12, 'the desktop ceiling stays twelve');
  assert.equal(PHONE_CAPS.bouncingButtons, max);
  for (let n = 0; n <= max; n++) assert.deepEqual(capPlan(n, PHONE_CAPS.bouncingButtons), { drawn: n, times: 1 });
});

test('drawn copies times what each stands for is what is owned, at any cap', () => {
  for (const cap of [1, 2, 4, 12]) for (let n = 0; n <= 12; n++) {
    const { drawn, times } = capPlan(n, cap);
    assert.ok(Math.abs(drawn * times - n) < 1e-12, `cap ${cap}, owned ${n}: ${drawn} x ${times}`);
  }
});

test('a copy holds no endless loop, so the live budget never counts copies against its loop cap', () => {
  const basics = src('../ui/unlocks/basics.js');
  const css = basics.slice(basics.indexOf('const STRAY_CSS'), basics.indexOf('`;', basics.indexOf('const STRAY_CSS')));
  assert.doesNotMatch(css, /infinite/);
  const body = basics.slice(basics.indexOf('function bouncer('), basics.indexOf('export default {'));
  assert.doesNotMatch(body, /iterations:\s*Infinity/);
  assert.doesNotMatch(src('../ui/unlocks/basics/rally.js'), /infinite|iterations:\s*Infinity/);
});
