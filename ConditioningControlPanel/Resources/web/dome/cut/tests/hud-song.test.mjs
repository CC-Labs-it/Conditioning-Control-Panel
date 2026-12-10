// node --test dome/cut/tests/hud-song.test.mjs   the song line's length, progress and section marks (lane HUD, round 3)
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { MAX_MARKS, KIND_CODE, songLength, progressOf, songMarks, packMarks, nextDropIn, kindCode } from '../hud/song.js';

const level = JSON.parse(readFileSync(new URL('../levels/113466.json', import.meta.url), 'utf8'));

test('the run is the cap when one was picked, else the video, else the level', () => {
  assert.equal(songLength({ duration: 135, capS: null }, null), 135);
  assert.equal(songLength({ duration: 900, capS: 300 }, null), 300);
  assert.equal(songLength({ duration: 135, capS: 300 }, null), 135);
  assert.equal(songLength(null, { duration: 134.8 }), 134.8);
  assert.equal(songLength(null, null), 0);
  assert.equal(progressOf(30, 120), 0.25);
  assert.equal(progressOf(500, 120), 1);
  assert.equal(progressOf(5, 0), 0);
});

test('the test level marks its sections, its four drops gold, inside the run', () => {
  const len = songLength({ duration: level.duration, capS: null }, level);
  const marks = songMarks(level.grid.sections, len, level.drops);
  assert.equal(marks.length, level.grid.sections.length);
  const drops = marks.filter((m) => m.code === KIND_CODE.drop);
  assert.equal(drops.length, 4);
  for (const m of marks) { assert.ok(m.a >= 0 && m.b <= 1 && m.b > m.a); }
  for (let i = 1; i < marks.length; i++) assert.ok(marks[i].a >= marks[i - 1].a);
  // the first drop lands at 22.7 s, so 10 s in it is about 12.7 s ahead
  assert.ok(Math.abs(nextDropIn(marks, 10, len) - 12.74) < 0.05);
  assert.equal(nextDropIn(marks, 100, len), Infinity);
});

test('a cap cuts the marks at the cap; a drop that is not a section start gets its own mark', () => {
  const sections = [{ t: 0, kind: 'intro', energy: 0.5 }, { t: 30, kind: 'build', energy: 0.8 }, { t: 90, kind: 'drop', energy: 1 }];
  const capped = songMarks(sections, 60, null);
  assert.equal(capped.length, 2);
  assert.equal(capped[1].b, 1);
  const withDrop = songMarks(sections, 60, [{ t: 45, strength: 0.7 }]);
  assert.equal(withDrop.filter((m) => m.code === KIND_CODE.drop).length, 1);
  assert.equal(songMarks(sections, 0, null).length, 0);
  assert.equal(kindCode('float'), KIND_CODE.plain);
  assert.equal(kindCode('break'), KIND_CODE.break);
});

test('packing fills the shader array and parks the unused slots past the line', () => {
  const marks = songMarks(Array.from({ length: 40 }, (_, i) => ({ t: i * 3, kind: i % 4 === 2 ? 'drop' : 'build', energy: 0.5 })), 120);
  assert.equal(marks.length, MAX_MARKS);
  const out = new Float32Array(MAX_MARKS * 4);
  assert.equal(packMarks(marks, out), MAX_MARKS);
  const few = new Float32Array(MAX_MARKS * 4);
  assert.equal(packMarks(marks.slice(0, 3), few), 3);
  assert.equal(few[3 * 4], 2);
  assert.equal(few[(MAX_MARKS - 1) * 4 + 1], 2);
});
