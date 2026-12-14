// node --test dome/cut/tests/p31-levels-own-gone.test.mjs   pass 31, lane LEVELS (L3): a level's own entry that cannot
// be gone before the video ends is not dealt. Fourteen levels and kit track levels carried such a last target (a
// bubble a few seconds before the end, or on the kit tracks 113466 and 113595 a card ripening 1.1 s before the end
// with its edge after it), so the player saw about 5 s of nothing and then one stray card in the last second. An
// entry he aimed (his own take) is never dropped, and a deal that does not know the video's length drops nothing.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { DIFFICULTY, PLAY } from '../core/contract.js';
import { dealPlan, planToDeal, goneOf, dealStats, beatsOf, placeInward, spreadSeedOf } from '../sync/deal.js';
import { checkLevel } from '../sync/level.js';

const dir = new URL('../levels/', import.meta.url);
const read = (id) => checkLevel(JSON.parse(readFileSync(new URL(id + '.json', dir), 'utf8'))).level;
const beatSOf = (b) => (b[b.length - 1] - b[0]) / (b.length - 1);

/** The pool level with one own card put where the kit tracks had theirs: ripening 1.1 s before the end, its edge after. */
function withStray(id) {
  const l = read(id);
  const pop = Math.round((l.duration - 1.1) * 1e4) / 1e4;
  const stray = { type: 'card', at: pop - PLAY.leadS, popAt: pop, az: 5, el: 20, cards: [{ cutAt: pop + 2.5, az: 2, el: 1 }] };
  return { ...l, plan: [...l.plan, stray], stray };
}

test('an own card whose edge comes after the video\'s end is not dealt, every difficulty, choreo on and off', () => {
  for (const id of ['113466', '113595']) {
    const l = withStray(id);
    const beats = beatsOf(l.grid, l.duration), beatS = beatSOf(beats);
    for (const d of Object.keys(DIFFICULTY)) for (const choreo of ['1', 'off']) {
      const P = planToDeal({ level: l, mode: 'play', difficulty: d, id, choreo }).plan;
      const late = P.filter((e) => goneOf(e, beatS, DIFFICULTY[d].approach) > l.duration + 1e-6);
      assert.deepEqual(late.map((e) => e.popAt), [], id + ' ' + d + ' ' + choreo);
      assert.ok(dealStats(P, beats, 4, d).longestGapS <= 3 + 1e-6, id + ' ' + d + ' ' + choreo + ' a gap over 3 s');
    }
  }
});

test('the pool levels\' own last targets that ran past the end are gone from the deal', () => {
  for (const id of ['110660', '113522', '128126', '46754', '80089']) {
    const l = read(id);
    const beats = beatsOf(l.grid, l.duration), beatS = beatSOf(beats);
    for (const d of Object.keys(DIFFICULTY)) {
      const P = planToDeal({ level: l, mode: 'play', difficulty: d, id, choreo: 'off' }).plan;
      for (const e of P) assert.ok(goneOf(e, beatS, DIFFICULTY[d].approach) <= l.duration + 1e-6, id + ' ' + d + ' ripens ' + e.popAt);
    }
  }
});

test('an aimed entry stays wherever it falls, and a deal with no known length keeps every own entry', () => {
  const l = withStray('113466');
  const aimed = { ...l.stray, aim: { az: 5, el: 20 } };
  const plan = [...l.plan.slice(0, -1), aimed];
  const placed = placeInward(plan, undefined, spreadSeedOf(l));
  const beats = beatsOf(l.grid, l.duration);
  const P = dealPlan({ plan: placed, beats, onsets: l.onsets, sure: l.beat.sure, duration: l.duration, difficulty: 'easy', id: '113466' });
  assert.ok(P.some((e) => e.popAt === aimed.popAt && e.aim && e.aim.az === 5), 'his aimed entry is kept');
  const Q = dealPlan({ plan: placeInward(l.plan, undefined, spreadSeedOf(l)), beats, onsets: l.onsets, sure: l.beat.sure, duration: null, difficulty: 'easy', id: '113466' });
  assert.ok(Q.some((e) => e.popAt === l.stray.popAt), 'no length, nothing dropped');
});
