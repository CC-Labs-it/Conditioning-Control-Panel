// The phone bench's one game hook (ui/edition.js benchPhoneCaps, 2026-11-29): ?phone-caps=1 holds the phone caps in
// full on dev hosts only, and never anywhere else.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readEdition, phoneCaps } from '../ui/edition.js';
import { tuneHost } from '../ui/perf.js';
import { PHONE_CAPS } from '../data/editions.js';

const phone = (hostname, search = '') => ({ location: { hostname, search }, matchMedia: () => ({ matches: true }) });
const full = readEdition({ caps: { edition: 'full' } }, { hostname: 'x', hosted: true });
const small = readEdition({ caps: { edition: 'small' } }, { hostname: 'x', hosted: true });

test('full on a phone keeps everything unless a dev host asks for the caps', () => {
  assert.equal(phoneCaps(phone('192.168.1.20'), full), null);
  assert.equal(phoneCaps(phone('192.168.1.20', '?phone-caps=1'), full), PHONE_CAPS);
  assert.equal(phoneCaps(phone('phone-bench.terms-and-conditioning.pages.dev', '?phone-caps=1'), full), PHONE_CAPS);
});

test('the live site ignores phone-caps', () => {
  assert.equal(tuneHost('tc.cclabs.app'), false);
  assert.equal(phoneCaps(phone('tc.cclabs.app', '?phone-caps=1'), full), null);
});

test('small keeps its caps on a phone and none off one', () => {
  assert.equal(phoneCaps(phone('tc.cclabs.app'), small), PHONE_CAPS);
  assert.equal(phoneCaps({ location: { hostname: '127.0.0.1', search: '?phone-caps=1' }, matchMedia: () => ({ matches: false }) }, full), null);
});
