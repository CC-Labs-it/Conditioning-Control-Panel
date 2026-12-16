// A later run is known by run.later, not by a mood: since the Mood Ring (owner 2026-12-01) most later runs carry none.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import * as E from '../sim/economy.js';
import { serialize, parse as deserialize } from '../sim/save.js';

const read = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
const sideOrder = (s) => E.openItems(s).filter((it) => it.lane === 'side').map((it) => it.id).join();

test('a later run without a mood still shuffles the side rows, a first run does not', () => {
  const first = E.createRun({ seed: 12345 });
  const later = E.createRun({ seed: 12345, later: true });
  assert.equal(first.later, false);
  assert.equal(later.later, true);
  // give both a little to open side rows
  for (const s of [first, later]) { s.fuzz = 1e12; s.total = 1e12; }
  const a = sideOrder(first), b = sideOrder(later);
  if (a.split(',').length > 2) assert.notEqual(a, b, 'the later run sorts side rows by its own seed');
});

test('the flag survives a save, and an old save with a mood reads as later', () => {
  const s = E.createRun({ seed: 7, later: true });
  const back = deserialize(serialize(s, {}, {}))?.run;
  assert.equal(back.later, true);
  const old = JSON.parse(serialize(E.createRun({ seed: 7, mood: 'm_rush' }), {}, {}));
  delete old.run.later;
  assert.equal(deserialize(JSON.stringify(old)).run.later, true);
});

test('main.js marks a run later from the second one, and the clause card reads the flag', () => {
  assert.match(read('../main.js'), /later: life\.runs > 0 \}\)/);
  assert.match(read('../ui/app.js'), /laterRun = !!\(run\.later \|\| run\.mood\)/);
});
