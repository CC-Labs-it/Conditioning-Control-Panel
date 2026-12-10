// node --test dome/cut/tests/hud-streak.test.mjs   the streak meter and the streak mode's thresholds (lane HUD, round 3)
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { STREAK, createStreak, rushStepOf, rushLevelOf, meterOf, settle, ease } from '../hud/streak.js';

const score = (combo, s = 100) => ({ score: s, combo });

test('the meter fills one share a cut and is full at the director\'s twelve', () => {
  assert.equal(STREAK.full, 12);
  assert.equal(meterOf(0), 0);
  assert.equal(meterOf(6), 0.5);
  assert.equal(meterOf(12), 1);
  assert.equal(meterOf(40), 1);
});

test('the mode opens at twelve in a row and deepens every eight more, up to 1', () => {
  assert.equal(rushStepOf(11), 0);
  assert.equal(rushStepOf(12), 1);
  assert.equal(rushStepOf(19), 1);
  assert.equal(rushStepOf(20), 2);
  assert.equal(rushStepOf(36), 4);
  assert.equal(rushStepOf(500), STREAK.levels.length);
  assert.equal(rushLevelOf(0), 0);
  assert.equal(rushLevelOf(1), STREAK.levels[0]);
  assert.equal(rushLevelOf(99), 1);
  for (let i = 1; i < STREAK.levels.length; i++) assert.ok(STREAK.levels[i] > STREAK.levels[i - 1]);
});

test('cuts read from the combo open the mode, deepen it, and an ease of the combo ends it', () => {
  const s = createStreak();
  const seen = [];
  for (let c = 1; c <= 21; c++) { const ev = s.score(score(c)); if (ev) seen.push(ev); }
  assert.deepEqual(seen.map((e) => e.kind), ['begin', 'deepen']);
  assert.equal(seen[0].level, STREAK.levels[0]);
  assert.equal(s.state.count, 21);
  assert.equal(s.state.on, true);
  // a 'score' that changes nothing of the combo (a pop, a repaint) is not a cut
  assert.equal(s.score(score(21, 999)), null);
  assert.equal(s.state.count, 21);
  // the combo eases down by one: the streak is broken, the mode ends
  const end = s.score(score(20));
  assert.equal(end.kind, 'end');
  assert.equal(s.state.count, 0);
  assert.equal(s.state.on, false);
  // and a new streak counts from the break, not from the eased combo
  for (let c = 21; c <= 31; c++) s.score(score(c));
  assert.equal(s.state.count, 11);
  assert.equal(s.state.on, false);
  assert.equal(s.score(score(32)).kind, 'begin');
});

test('two cuts booked in one change count as two; a fresh run empties the meter', () => {
  const s = createStreak();
  s.score(score(5));
  assert.equal(s.state.count, 5);
  s.score(score(13));
  assert.equal(s.state.on, true);
  const ev = s.score({ score: 0, combo: 0 });
  assert.equal(ev.kind, 'end');
  assert.equal(s.state.count, 0);
  assert.equal(s.reset(), null);
});

test('the settle rises and falls without a step or an overshoot', () => {
  const st = { x: 0, v: 0 };
  let prev = 0, max = 0;
  for (let i = 0; i < 120; i++) { const x = settle(st, 0.6, 1 / 60, STREAK.riseS, STREAK.fallS); assert.ok(x - prev < 0.05, 'no jump in a frame'); prev = x; max = Math.max(max, x); }
  assert.ok(max <= 0.6 + 1e-6, 'no overshoot');
  assert.ok(Math.abs(st.x - 0.6) < 0.02, 'there after two seconds');
  // 300 ms in it is still well short of the target (the gentle-visuals floor)
  const s2 = { x: 0, v: 0 };
  for (let i = 0; i < 18; i++) settle(s2, 1, 1 / 60, STREAK.riseS, STREAK.fallS);
  assert.ok(s2.x < 0.6);
  for (let i = 0; i < 300; i++) settle(st, 0, 1 / 60, STREAK.riseS, STREAK.fallS);
  assert.equal(st.x, 0);
  assert.equal(settle(st, 1, 0, 1, 1), 0, 'dt 0 changes nothing');
  assert.ok(Math.abs(ease(0, 1, 1, 1 / 3) - 0.95) < 0.01);
});
