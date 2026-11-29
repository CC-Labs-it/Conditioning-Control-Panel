/* Bouncing Button candidates (handoff-1129/tc-phone-cockpit/BOUNCE-BRIEF.md, numbers in bounce/NOTES.md). Nothing is
 * decided: the game plays 'off', which is today's game, and each candidate's maths is pinned here. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import * as E from '../sim/economy.js';
import { CONFIG } from '../data/config.js';
import { createJourney } from '../sim/journey.js';

const near = (a, b, msg) => assert.ok(Math.abs(a - b) <= 1e-9 * Math.max(1, Math.abs(b)), `${msg}: ${a} against ${b}`);
/** A late run: the trunk to the Warp Tunnel and n copies of the Bouncing Button. */
function late(n = 12) {
  const s = E.createRun();
  E.grant(s, 'tunnel');
  E.grant(s, 'wallpop');
  s.owned.stray = n;
  E.recalc(s);
  return s;
}
/** The share part of one hit: what the candidates scale. */
const sharePart = (s) => { const r = E.rates(s); return r.bounce - r.wall; };

test('the game plays today: off is the default and changes nothing', (t) => {
  t.after(() => E.setBounceTune('off'));
  assert.equal(CONFIG.BOUNCE_TUNE, 'off');
  assert.deepEqual(Object.keys(CONFIG.BOUNCE_TUNES), ['off', 'gentle', 'rally', 'bold']);
  assert.equal(E.bounceTune(), CONFIG.BOUNCE_TUNES.off);
  const s = late();
  const r = E.rates(s);
  assert.equal(r.rally, 1);
  assert.equal(E.copyGrowth(12), 1);
  assert.equal(E.rallyCap(12), 1);
  /* today's formula, written out */
  assert.equal(r.bounce, (s.base.wall + s.base.fps * CONFIG.BOUNCE_PASSIVE_SHARE) * 1);
  for (const m of [1, 3, 99, NaN]) assert.equal(E.hitAt(r, m), r.bounce, 'a multi means nothing with the rally off');
  const before = s.total;
  E.wallHit(s, null, s.clock, 'stray', false, 7);
  assert.equal(s.total - before, r.bounce, 'a wall hit pays what it paid');
  assert.equal(E.price(s, 'drop'), Math.round(BYCOST('drop') * CONFIG.PRICE_SCALE));
  assert.equal(createJourney(E.createRun()).price('stray'), 5, 'the first copy still costs 5 in the Journey');
});
const BYCOST = (id) => E.price(E.createRun(), id) / CONFIG.PRICE_SCALE;

test('gentle: the share part grows 6% a copy, compounding; the flat wall pay stays', (t) => {
  t.after(() => E.setBounceTune('off'));
  const offShare = sharePart(late()), offWall = E.rates(late()).wall;
  E.setBounceTune('gentle');
  assert.equal(E.copyGrowth(1), 1);
  near(E.copyGrowth(12), 1.06 ** 11, 'twelve copies');
  assert.ok(Math.abs(E.copyGrowth(12) - 1.898) < 1e-3, 'about x1.9');
  const s = late();
  near(sharePart(s), offShare * 1.06 ** 11, 'share part');
  assert.equal(E.rates(s).wall, offWall, 'flat wall pay');
  assert.equal(E.rates(s).rally, 1, 'no multi to show');
  near(sharePart(late(1)), sharePart((E.setBounceTune('off'), late(1))), 'one copy pays as today');
});

test('rally: a multi per copy from x1 to 1 + 0.25 a copy, climbing while the player is there', (t) => {
  t.after(() => E.setBounceTune('off'));
  const offShare = sharePart(late()), offWall = E.rates(late()).wall, offPrice = E.price(E.createRun(), 'drop');
  E.setBounceTune('rally');
  assert.equal(E.rallyCap(0), 1);
  assert.equal(E.rallyCap(4), 2);
  assert.equal(E.rallyCap(12), 4);
  /* the ladder a copy climbs, one wall hit at a time */
  let m = 1;
  const seen = [];
  for (let i = 0; i < 14; i++) seen.push(m = E.rallyStep(m, { n: 12, present: true }));
  assert.deepEqual(seen.slice(0, 4), [1.25, 1.5, 1.75, 2]);
  assert.equal(seen.at(-1), 4, 'capped at x4 with twelve copies');
  assert.equal(E.rallyStep(1.5, { n: 12, present: true, corner: true }), 4, 'a corner jumps to the cap');
  assert.equal(E.rallyStep(4, { n: 12 }), 3.75, 'an absent player lets it fall a step a hit');
  assert.equal(E.rallyStep(1, { n: 12 }), 1, 'never under x1');
  assert.equal(E.rallyStep(9, { n: 4, present: true }), 2, 'never over the cap, even from a stale value');
  assert.equal(E.rallyStep(NaN, { n: 4, present: true }), 1.25);
  /* what a hit pays at each multi: the number shown is the number paid */
  const s = late(), r = E.rates(s);
  assert.equal(r.rally, 4);
  assert.equal(r.wall, offWall);
  near(r.bounce - r.wall, offShare * 4, 'rates().bounce is the full rally');
  near(E.hitAt(r, 1), offWall + offShare, 'x1 pays today');
  near(E.hitAt(r, 2.5), offWall + offShare * 2.5, 'x2.5');
  near(E.hitAt(r, 40), r.bounce, 'clamped to the cap');
  near(E.hitAt(r, 0), E.hitAt(r, 1), 'clamped to x1');
  const before = s.total;
  E.wallHit(s, null, s.clock, 'stray', false, 3);
  near(s.total - before, offWall + offShare * 3, 'wallHit pays hitAt');
  /* its retune: every catalog price x1.07, so the catalog run keeps its length */
  assert.equal(E.price(E.createRun(), 'drop'), Math.round(offPrice * 1.07));
  assert.equal(createJourney(E.createRun()).price('stray'), 5, 'the first copy still costs 5 in the Journey');
});

test('bold: compounding 15% a copy and the rally on top, every catalog price x1.4', (t) => {
  t.after(() => E.setBounceTune('off'));
  const offShare = sharePart(late()), offPrice = E.price(E.createRun(), 'drop');
  E.setBounceTune('bold');
  near(E.copyGrowth(12), 1.15 ** 11, 'growth');
  assert.equal(E.rallyCap(12), 4);
  const r = E.rates(late());
  near(r.bounce - r.wall, offShare * 1.15 ** 11 * 4, 'full rally');
  near(E.hitAt(r, 1) - r.wall, offShare * 1.15 ** 11, 'idle copies still grow');
  assert.equal(E.price(E.createRun(), 'drop'), Math.round(offPrice * 1.4));
});

test('a Bouncing Word (owner e_bounce) is never scaled or multiplied', (t) => {
  t.after(() => E.setBounceTune('off'));
  E.setBounceTune('bold');
  const s = late(), r = E.rates(s), before = s.total;
  E.wallHit(s, null, s.clock, 'e_bounce', false, 4);
  assert.equal(s.total - before, r.wall);
});
