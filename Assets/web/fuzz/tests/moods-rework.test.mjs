/* The Run Moods rework (owner 2026-12-01, beta feedback): every mood helps, none mutes sound, hides pictures, shrinks the
 * shop or raises a price. */
import test from 'node:test';
import assert from 'node:assert/strict';
import * as E from '../sim/economy.js';
import { ITEMS } from '../data/items.js';
import { MOODS as MOOD_TEXT } from '../data/content/combos.js';
import { MOODS, MOOD_IDS, musicLevel, goldenGap, watchTip, adClickFactor } from '../sim/moods.js';
import { readFileSync } from 'node:fs';

const rows = ITEMS.filter((it) => it.group === 'run' && it.cost > 0);

test('no mood raises any price', () => {
  for (const id of MOOD_IDS) {
    const m = MOODS[id];
    if (!m.price) continue;
    for (const it of rows) assert.ok(m.price(100, it) <= 100, `${id} on ${it.id}`);
  }
});

test('no mood lowers any pay', () => {
  for (const id of MOOD_IDS) {
    const m = MOODS[id];
    if (!m.pay) continue;
    for (const it of ITEMS) assert.ok(m.pay(100, it) >= 100, `${id} on ${it.id}`);
  }
});

test('no mood mutes, hides or shrinks: no silence list, no shop window, music never below 0.8', () => {
  for (const id of MOOD_IDS) {
    const m = MOODS[id];
    assert.equal(m.silentUntil, undefined, id);
    assert.equal(m.window, undefined, id);
    assert.equal(m.critChance, undefined, id);
    assert.ok((m.walls ?? 1) >= 1 && (m.walls ?? 1) <= 1.25, id);
    const run = E.createRun({ mood: id });
    assert.ok(musicLevel(run) >= 0.8 && musicLevel(run) <= 1, id);
    assert.ok(goldenGap(run) <= 1, id);
    assert.ok(adClickFactor(run) >= 1, id);
  }
  assert.equal(musicLevel(E.createRun({ mood: 'm_quiet' })), 0.8);
  assert.equal(musicLevel(E.createRun()), 1);
  assert.doesNotMatch(readFileSync(new URL('../ui/engine.js', import.meta.url), 'utf8'), /silentUntil/);
  assert.doesNotMatch(readFileSync(new URL('../ui/unlocks/extras/moods.js', import.meta.url), 'utf8'), /silentUntil|sayRate/);
});

test('the numbers: Busy 1.25x, Rush 15% off, Lucky twice as often, Sponsored ads x2, Hushed Rest +25%', () => {
  assert.equal(MOODS.m_static.walls, 1.25);
  assert.equal(MOODS.m_rush.price(100, rows[0]), 85);
  assert.equal(MOODS.m_lucky.goldenEvery, 0.5);
  assert.equal(MOODS.m_broke.pay(10, { id: 'banner', lane: 'x' }), 20);
  assert.equal(MOODS.m_broke.pay(10, { id: 'x', lane: 'other' }), 10);
  assert.equal(MOODS.m_quiet.pay(10, { id: 'x', lane: 'sweet' }), 12.5);
  assert.equal(MOODS.m_pink.price(100, { id: 'colour', lane: 'look' }), 0);
  assert.equal(MOODS.m_pink.price(100, { id: 'x', lane: 'look' }), 50);
  assert.equal(MOODS.m_pink.price(100, { id: 'x', lane: 'other' }), 100);
});

test('Watched: a comment tips about 5 s of income, and tips never pass 5% of income', () => {
  assert.equal(watchTip(100, 1000), 500);          // long gap: the full 5 s
  assert.equal(watchTip(100, 20), 100);            // short gap: 5% of the 20 s since the last tip
  assert.equal(watchTip(0, 100), 0);
  let paid = 0, last = 0;
  for (let t = 3; t <= 3600; t += 3) { paid += watchTip(100, t - last); last = t; }   // a comment every 3 s for an hour
  assert.ok(paid <= 0.05 * 100 * 3600 + 1e-6, String(paid));
});

test('mood text: tile names and what lines are the approved ones', () => {
  const by = Object.fromEntries(ITEMS.filter((i) => i.lane === 'meta').map((i) => [i.id, i]));
  assert.equal(by.m_quiet.name, 'Mood: Hushed');
  assert.equal(by.m_quiet.line, 'Shh.');
  assert.equal(by.m_broke.name, 'Mood: Sponsored');
  assert.equal(by.m_broke.line, 'Brought to you by you.');
  assert.equal(by.m_rush.what, 'Everything costs 15% less.');
  for (const m of MOOD_TEXT) assert.equal(by[m.id].what, m.rule, m.id);
  for (const it of Object.values(by)) assert.doesNotMatch(it.name + it.what + it.line, /[\u2013\u2014]/);
});

test('Mood Ring: two different moods only with pay_3, never a mood without it', async () => {
  const { rollMoods, rollMood, hasMoodRing, MOOD_STAR } = await import('../sim/moods.js');
  assert.equal(MOOD_STAR, 'pay_3');
  assert.deepEqual(rollMoods(false, () => 0), []);
  assert.equal(rollMood(9, () => 0), null);
  assert.equal(hasMoodRing({ own: { pay_2: 1 } }), false);
  assert.equal(hasMoodRing({ own: { pay_3: 1 } }), true);
  assert.equal(hasMoodRing(null), false);
  for (const r of [0, 0.1, 0.33, 0.5, 0.7, 0.99, 0.999999]) {
    for (const r2 of [0, 0.4, 0.999999]) {
      let k = 0;
      const two = rollMoods(true, () => (k++ === 0 ? r : r2));
      assert.equal(two.length, 2);
      assert.notEqual(two[0], two[1]);
      for (const id of two) assert.ok(MOOD_IDS.includes(id), id);
    }
  }
});

test('Mood Ring card: two moods with emoji and name, then No mood; each press picks', async () => {
  const { moodPickSpec } = await import('../ui/mood-pick.js');
  const picked = [];
  const spec = moodPickSpec({ ids: ['m_static', 'm_watch'], onPick: (id) => picked.push(id) });
  assert.equal(spec.title, 'Today you feel like this');
  assert.deepEqual(spec.buttons.map((b) => b.label), ['📺 Busy', '👀 Watched', 'No mood']);
  for (const b of spec.buttons) b.onPress();
  assert.deepEqual(picked, ['m_static', 'm_watch', null]);
});

test('Mood Ring star: pay_3 is the Mood Ring, its +10% moved into pay_2 so the lane pays the same', async () => {
  const { STAR_BY_ID } = await import('../data/prestige.js');
  const { payMult } = await import('../ui/unlocks/prestige/boosts.js');
  assert.equal(STAR_BY_ID.pay_3.name, 'Mood Ring');
  assert.equal(STAR_BY_ID.pay_3.plain, 'Each run you pick a mood from two, or none. Moods only help.');
  assert.equal(STAR_BY_ID.pay_2.plain, 'All income +20%.');
  /* The old lane: pay_2 +10%, pay_3 +10%. With both owned (every depth from 3), income is unchanged. */
  const OLD = { pay_2: 0.1, pay_3: 0.1, pay_5: 0.15, pay_6: 0.15, pay_8: 0.2, pay_9: 0.2 };
  for (let d = 3; d <= 10; d++) {
    const own = {};
    for (let n = 1; n <= d; n++) own[`pay_${n}`] = 1;
    const p = { has: (id) => !!own[id], dust: 0 };   // the ctx.prestige view boosts.js reads (no dust, no saving: Compound and Interest 0)
    const pct = Object.entries(OLD).reduce((a, [id, v]) => a + (own[id] ? v : 0), 0);
    const old = 1.25 * (1 + pct) * (own.pay_10 ? 2 : 1);
    assert.ok(Math.abs(payMult(p) - old) < 1e-9, `depth ${d}: ${payMult(p)} vs ${old}`);
  }
});
