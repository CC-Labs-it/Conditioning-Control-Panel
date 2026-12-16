// Feedback round 1, item 8 of the T&C phone beta (2026-12-01, owner: "also have the toy box stay open 4 sec more"): on the
// phone cockpit the Toy Box's open window is 4 s longer (flat, not paced), its clock and meter count the new window, and an
// untouched auto-opened box is not folded before its window ends. The desktop window is unchanged.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { BOX_WINDOW, BIG_WINDOW, BOX_FLIP, PHONE_WINDOW_PLUS, boxWindow, dealBox, advanceBox, createToyBox, restoreBox } from '../ui/unlocks/arcade/toy-box-model.js';
import { FOLD_MS, FOLD_MS_BY, foldMsFor, createOpenQueue, TOY_PACE } from '../ui/cockpit-rules.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('the phone window is 4 s longer, flat; the desktop keeps 9.5 s', () => {
  assert.equal(BOX_WINDOW, 9.5);
  assert.equal(PHONE_WINDOW_PLUS, 4);
  assert.equal(dealBox(0, () => 0.5).windowLeft, 9.5);
  assert.equal(dealBox(0, () => 0.5, null, TOY_PACE, PHONE_WINDOW_PLUS).windowLeft, 13.5, 'TOY_PACE never touches it');
  assert.equal(dealBox(0, () => 0.5, { big: true }, 1, PHONE_WINDOW_PLUS).windowLeft, BIG_WINDOW + 4);
  assert.equal(boxWindow({}, PHONE_WINDOW_PLUS), 13.5, 'the meter fills over the same window');
  assert.equal(boxWindow({}), 9.5);
});

test('the open box plays its whole phone window, and a reload keeps what is left', () => {
  let b = { ...createToyBox(() => 0.5, TOY_PACE), nextIn: 0 };
  let r = advanceBox(b, 0.01, () => 0.5, null, TOY_PACE, PHONE_WINDOW_PLUS);
  assert.ok(r.opened);
  r = advanceBox(r.box, 13.4, () => 0.5, null, TOY_PACE, PHONE_WINDOW_PLUS);
  assert.equal(r.box.phase, 'play', 'still open at 13.4 s');
  const back = restoreBox(r.box, TOY_PACE, PHONE_WINDOW_PLUS);
  assert.ok(Math.abs(back.windowLeft - r.box.windowLeft) < 1e-9);
  r = advanceBox(r.box, 0.2, () => 0.5, null, TOY_PACE, PHONE_WINDOW_PLUS);
  assert.equal(r.box.phase, 'closing');
});

test('an untouched auto-opened Toy Box folds only after its longest phone window and its closing flip', () => {
  assert.ok(foldMsFor('toy_box') >= (BIG_WINDOW + PHONE_WINDOW_PLUS + BOX_FLIP) * 1000, `${foldMsFor('toy_box')}`);
  assert.equal(FOLD_MS_BY.toy_box, 18000);
  assert.equal(foldMsFor('dispenser'), FOLD_MS, 'every other toy keeps 8 s');
  const q = createOpenQueue({ foldMs: foldMsFor });
  q.ready('toy_box');
  assert.equal(q.step(1000).opened, 'toy_box');
  assert.equal(q.step(1000 + FOLD_MS).closed, null, 'not at 8 s');
  assert.equal(q.step(1000 + 18000).closed, 'toy_box');
  const plain = createOpenQueue();
  plain.ready('a'); plain.step(0);
  assert.equal(plain.step(FOLD_MS).closed, 'a', 'a number still works as before');
});

test('the phone toy box takes the plus in every place, the cockpit folds by toy', () => {
  const tb = src('../ui/unlocks/arcade/toy-box.js');
  assert.match(tb, /const plus = PHONE_SHELL \? PHONE_WINDOW_PLUS : 0;/);
  assert.match(tb, /restoreBox\(ctx\.store\.get\('box'\), pace, plus\)/);
  assert.match(tb, /boxWindow\(state, plus\)/);
  assert.match(tb, /boxPerks\(toyBoxRank\(ctx\.state\)\), pace, plus\)/);
  assert.match(src('../ui/cockpit.js'), /const queue = createOpenQueue\(\{ foldMs: foldMsFor \}\);/);
});
