// Pass 32, lane PLAY, change 2 (the owner's pick "wild cards obey low motion"): with the low motion option on
// (dome/core/motion.js), a wild card glides to its place with no darts and no dart trail. Its look (the variant the
// deck draws purple), its points (2.5 cards) and its still window stay. Switched to low while a card is in the air:
// no new dart starts, the one under way lands, and no trail is left.
import test from 'node:test';
import assert from 'node:assert/strict';
import { makeDarts, wildPlan, wildGo, wildDarts, wildCalm } from '../play/wild.js';
import { pointsFor, SPECIAL } from '../play/rules.js';
import { stage, mountIt, frames, HAND } from './stage-harness.mjs';

test('wildDarts: darts in full motion, none in low; wildCalm ends the dealt darts but lets the one under way land', () => {
  assert.equal(wildDarts(false), true);
  assert.equal(wildDarts(true), false);
  const W = makeDarts();
  const n = wildPlan(W, 12345, 0, 2, 8, 0, 0);
  assert.ok(n >= 4, 'darts dealt: ' + n);
  const t0 = W.d[0], d0 = W.d[1];
  wildGo(W, t0 + d0 * 0.3);
  assert.equal(W.moving, true, 'the first dart is under way');
  const to = [W.az1, W.el1];
  wildCalm(W);
  assert.equal(W.i, W.n);
  wildGo(W, t0 + d0 * 2);
  assert.deepEqual([W.az, W.el], to, 'the dart under way lands where it was going');
  wildGo(W, 7.5);
  assert.deepEqual([W.az, W.el], to, 'and no other dart starts');
  assert.equal(W.moving, false);
});

/** A wild card flown with the motion level `level` (switched to `later` at 2 s when given). */
async function flyWild(level, later = null) {
  const s = stage('variant=wild&flow=off');
  s.boot.motion.level = level;
  s.cut.setPlan([{ type: 'card', at: 1.0, popAt: 3.0, az: 4, el: 6 }]);
  const h = await mountIt(s);
  let maxOff = 0, darting = 0, trailAtSwitch = -1;
  for (let i = 0; i < 120; i++) {
    if (later && i === 60) { s.boot.motion.level = later; trailAtSwitch = h.api.stats().special.trail; }
    await frames(s, h, 1 / 30);
    const c = h.api.targets().cards[0];
    if (!c) continue;
    maxOff = Math.max(maxOff, Math.hypot(c.offAz, c.offEl));
    if (c.darting) darting++;
  }
  return { s, h, maxOff, darting, trailAtSwitch };
}

test('low motion: a wild card glides its own way, no dart and no trail, and still pays 2.5 cards', async () => {
  const full = await flyWild('full');
  assert.ok(full.maxOff > 4 && full.darting > 3 && full.h.api.stats().special.trail > 0, 'full motion darts as before');
  full.h.dispose();

  const low = await flyWild('low');
  const c = low.h.api.targets().cards[0];
  assert.equal(c.variant, 'wild', 'still a wild card (its purple look)');
  assert.equal(c.darts, 0, 'no darts dealt');
  assert.equal(low.maxOff, 0, 'never off its own way');
  assert.equal(low.darting, 0);
  assert.equal(low.h.api.stats().special.darts, 0);
  assert.equal(low.h.api.stats().special.trail, 0, 'no dart trail');
  low.h.api.fireAt(c, 'right', HAND);
  await frames(low.s, low.h, 0.5);
  assert.equal(low.s.events.cut.length, 1);
  assert.equal(low.s.events.cut[0].variant, 'wild');
  const j = low.s.events.cut[0].onBeat;
  assert.equal(low.s.cut.score.score, Math.round(pointsFor('cut', j, 1) * SPECIAL.wild), 'two and a half cards');
  low.h.dispose();
});

test('low motion switched on mid-flight: no new dart and no more trail from that frame', async () => {
  const r = await flyWild('full', 'low');
  const st = r.h.api.stats().special;
  assert.ok(r.trailAtSwitch > 0, 'the card darted before the switch: ' + r.trailAtSwitch);
  assert.ok(st.trail <= r.trailAtSwitch, 'no trail after the switch: ' + st.trail + ' against ' + r.trailAtSwitch);
  const c = r.h.api.targets().cards[0];
  assert.ok(c, 'the card is still up');
  assert.equal(c.dart, c.darts, 'every later dart was dropped');
  r.h.dispose();
});
