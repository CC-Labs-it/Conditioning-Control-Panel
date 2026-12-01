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
  for (const it of Object.values(by)) assert.doesNotMatch(it.name + it.what + it.line, /[–—]/);
});
