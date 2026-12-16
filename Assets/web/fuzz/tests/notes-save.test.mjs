/* The notepad's last-read marker (sim/save.js life.notesRead, owner 2026-12-01): it lives in the lifetime part of the
 * save, survives a round trip and New run, an old save still loads (and reads as returning), an odd value reads as none.
 * main.js sets it to the current version at once for a fresh player, so only a returning save gets the card. */
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import * as E from '../sim/economy.js';
import { createLife, load, parse, serialize, store, SAVE_KEY } from '../sim/save.js';
import { wantCard } from '../ui/notes-model.js';
import { GAME_VERSION } from '../data/content/changelog.js';

function fakeStorage() {
  const m = new Map();
  return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), removeItem: (k) => m.delete(k) };
}

test('a new life has read nothing yet', () => {
  assert.equal(createLife().notesRead, null);
});

test('notesRead round-trips with the life, with and without a run', () => {
  const life = createLife();
  life.contract = true;
  life.notesRead = '1.0';
  assert.equal(parse(serialize(E.createRun({ pace: 1 }), life, {})).life.notesRead, '1.0');
  assert.equal(parse(serialize(null, life, {})).life.notesRead, '1.0', 'New run keeps the life');
  const shelf = fakeStorage();
  assert.ok(store(shelf, null, life, {}));
  assert.equal(load(shelf).life.notesRead, '1.0');
});

test('a save from before the notepad loads, and reads as a returning player', () => {
  const life = createLife();
  life.contract = true;
  delete life.notesRead;
  const raw = serialize(E.createRun({ pace: 1 }), life, {});
  assert.ok(!raw.includes('notesRead'));
  const back = parse(raw);
  assert.ok(back, 'the old save still loads');
  assert.equal(back.life.contract, true);
  assert.equal(back.life.notesRead, null);
  assert.equal(wantCard({ hasSave: true, lastRead: back.life.notesRead, current: GAME_VERSION }), true);
});

test('an odd marker reads as none', () => {
  for (const bad of [7, 'v1', '', { v: '1.0' }, '1.0; drop', 'x'.repeat(50)]) {
    const raw = JSON.stringify({ v: 2, run: null, life: { contract: true, notesRead: bad }, extras: {} });
    assert.equal(parse(raw).life.notesRead, null, JSON.stringify(bad));
  }
});

test('main.js: a fresh player is marked read at once; a fresh or memory session has no save', () => {
  const main = readFileSync(new URL('../main.js', import.meta.url), 'utf8');
  assert.match(main, /if \(!saved\) life\.notesRead = GAME_VERSION;/);
  assert.equal(load(fakeStorage()), null, 'an empty storage (the fresh memory one) is no save');
  assert.equal(typeof SAVE_KEY, 'string');
});
