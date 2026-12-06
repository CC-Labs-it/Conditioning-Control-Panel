/* The Renewal nudge (owner 2026-12-01): the Sky opens before a new run only when a star is affordable. */
import test from 'node:test';
import assert from 'node:assert/strict';
import * as P from '../sim/prestige.js';
import { STAR_BY_ID } from '../data/prestige.js';
import { renewNudge } from '../ui/renewal-nudge.js';

test('anyAffordable: only with the Stardust for an open star', () => {
  assert.equal(P.anyAffordable(null), false);
  const p = P.createPrestige();
  p.depth = 1;
  p.dust = STAR_BY_ID.pay_1.cost - 1;
  assert.equal(P.anyAffordable(p), Object.values(STAR_BY_ID).some((s) => s.n === 1 && s.depth <= 1 && s.cost <= p.dust));
  p.dust = 1e12;
  assert.equal(P.anyAffordable(p), true);
  p.dust = 0;
  assert.equal(P.anyAffordable(p), false);
});

test('the nudge opens only for a finished run, with Renewal, when something is affordable', () => {
  const rich = P.createPrestige(); rich.depth = 1; rich.dust = 1e12;
  const poor = P.createPrestige(); poor.depth = 1; poor.dust = 0;
  assert.equal(renewNudge({ renewal: true, ended: true, prestige: rich, P }), true);
  assert.equal(renewNudge({ renewal: true, ended: true, prestige: poor, P }), false);
  assert.equal(renewNudge({ renewal: false, ended: true, prestige: rich, P }), false);   // small edition: no Renewal
  assert.equal(renewNudge({ renewal: true, ended: false, prestige: rich, P }), false);   // mid-run start over: no nudge
  assert.equal(renewNudge({ renewal: true, ended: true, prestige: null, P }), false);    // never renewed
  assert.equal(renewNudge({ renewal: true, ended: true, prestige: rich, P: null }), false);
});
