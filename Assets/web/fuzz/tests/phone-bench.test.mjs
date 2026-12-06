// The phone bench's one game hook (ui/edition.js benchNoCaps): since lane FULL (2026-11-30) the full edition on a phone
// takes the phone caps; ?phone-caps=0 lifts them in full on dev hosts only, to measure, and never anywhere else.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readEdition, phoneCaps } from '../ui/edition.js';
import { tuneHost } from '../ui/perf.js';
import { PHONE_CAPS } from '../data/editions.js';

const phone = (hostname, search = '') => ({ location: { hostname, search }, matchMedia: () => ({ matches: true }) });
const full = readEdition({ caps: { edition: 'full' } }, { hostname: 'x', hosted: true });
const small = readEdition({ caps: { edition: 'small' } }, { hostname: 'x', hosted: true });

test('full on a phone takes the caps unless a dev host lifts them', () => {
  assert.equal(phoneCaps(phone('192.168.1.20'), full), PHONE_CAPS);
  assert.equal(phoneCaps(phone('192.168.1.20', '?phone-caps=1'), full), PHONE_CAPS);
  assert.equal(phoneCaps(phone('192.168.1.20', '?phone-caps=0'), full), null);
  assert.equal(phoneCaps(phone('phone-bench.terms-and-conditioning.pages.dev', '?phone-caps=0'), full), null);
});

test('the live site ignores phone-caps', () => {
  assert.equal(tuneHost('tc.cclabs.app'), false);
  assert.equal(phoneCaps(phone('tc.cclabs.app', '?phone-caps=0'), full), PHONE_CAPS);
  assert.equal(phoneCaps(phone('app.cclabs.app', '?phone-caps=0'), full), PHONE_CAPS);
});

test('small keeps its caps on a phone and none off one', () => {
  assert.equal(phoneCaps(phone('tc.cclabs.app'), small), PHONE_CAPS);
  assert.equal(phoneCaps(phone('192.168.1.20', '?phone-caps=0'), small), PHONE_CAPS, 'the switch never lifts small');
  assert.equal(phoneCaps({ location: { hostname: '127.0.0.1', search: '?phone-caps=1' }, matchMedia: () => ({ matches: false }) }, full), null);
});
