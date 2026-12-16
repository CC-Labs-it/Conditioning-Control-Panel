// The phone beta (handoff-1130/tc-phone-beta, contract C3): the beta game at tc-beta.cclabs.app and every address of its
// Pages project, and the live project's own pages.dev address, hand out no dev lever. The bench previews keep theirs.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { tuneHost, phoneShellFor, safariPinchFor, budgetFor, BUDGET_DEFAULTS } from '../ui/perf.js';
import { livePagesHost, BETA_HOST, BETA_PAGES_PROJECT } from '../ui/live-hosts.js';
import { previewBarAllowed } from '../ui/preview-bar-model.js';
import { devSpeedDoor } from '../ui/dev-speed.js';
import { readEdition, phoneCaps } from '../ui/edition.js';
import { PHONE_CAPS } from '../data/editions.js';

const BETA_ADDRESSES = [
  BETA_HOST,
  `${BETA_PAGES_PROJECT}.pages.dev`,
  `0a1b2c3d.${BETA_PAGES_PROJECT}.pages.dev`,
  `main.${BETA_PAGES_PROJECT}.pages.dev`,
  `${BETA_PAGES_PROJECT.toUpperCase()}.PAGES.DEV`,
];
const LIVE_ADDRESSES = ['tc.cclabs.app', 'terms-and-conditioning.pages.dev'];
const BENCH_ADDRESSES = ['phone-bench.terms-and-conditioning.pages.dev', 'small-preview.terms-and-conditioning.pages.dev', '27e3a523.terms-and-conditioning.pages.dev'];

test('the beta and the live addresses are never a tune host', () => {
  for (const h of [...BETA_ADDRESSES, ...LIVE_ADDRESSES]) assert.equal(tuneHost(h), false, h);
});

test('local, LAN and the bench previews stay tune hosts', () => {
  for (const h of ['localhost', '127.0.0.1', '192.168.1.204', '10.0.0.5', ...BENCH_ADDRESSES]) assert.equal(tuneHost(h), true, h);
});

test('livePagesHost names only the live root and the beta project', () => {
  assert.equal(livePagesHost('terms-and-conditioning.pages.dev'), true);
  assert.equal(livePagesHost(`${BETA_PAGES_PROJECT}.pages.dev`), true);
  assert.equal(livePagesHost(`x.${BETA_PAGES_PROJECT}.pages.dev`), true);
  assert.equal(livePagesHost('phone-bench.terms-and-conditioning.pages.dev'), false);
  assert.equal(livePagesHost(`not${BETA_PAGES_PROJECT}.pages.dev`), false);
  assert.equal(livePagesHost(''), false);
  assert.equal(livePagesHost(undefined), false);
});

test('no lever opens on the beta: speed, phone shell, safari pinch, budget numbers, phone caps', () => {
  for (const h of [...BETA_ADDRESSES, ...LIVE_ADDRESSES]) {
    assert.equal(devSpeedDoor(h, () => {}), null, h);
    assert.equal(phoneShellFor({ hostname: h, search: '?phone-shell=1', media: {} }), false, h);
    assert.equal(phoneShellFor({ hostname: h, search: '?phone-shell=0', media: { coarse: true, side: 400 } }), true, h);
    assert.equal(safariPinchFor({ hostname: h, search: '?safari-pinch=off' }), 'always', h);
    assert.deepEqual(budgetFor({ shell: true, hostname: h, search: '?heat-liveMp=99&heat-btnScale=1' }), BUDGET_DEFAULTS, h);
    const full = readEdition({ caps: { edition: 'full' } }, { hostname: h, hosted: true });
    /* Owner 2026-11-30: full on a phone takes the phone caps everywhere, and the bench's ?phone-caps=0 cannot lift
     * them on the beta or the live addresses. */
    const phone = { location: { hostname: h, search: '?phone-caps=0' }, matchMedia: () => ({ matches: true }) };
    assert.deepEqual(phoneCaps(phone, full), PHONE_CAPS, h);
  }
});

test('the speed lever still opens on a bench preview', () => {
  const set = () => {};
  assert.equal(devSpeedDoor('phone-bench.terms-and-conditioning.pages.dev', set), set);
});

test('the preview bar never shows on the beta or the live pages.dev address, still on a bench preview', () => {
  for (const h of [...BETA_ADDRESSES, ...LIVE_ADDRESSES]) assert.equal(previewBarAllowed({ hostname: h, search: '?bar=1' }), false, h);
  assert.equal(previewBarAllowed({ hostname: 'phone-bench.terms-and-conditioning.pages.dev', search: '' }), true);
});

test('the beta host reads ?edition like the live site: ignored', () => {
  const ed = readEdition(null, { hostname: BETA_HOST, search: '?edition=full', hosted: false });
  assert.equal(ed.edition, 'small');
});
