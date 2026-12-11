// Lane TAKE (round 5): the sync lane prefers the owner's hand level under hand=1 and falls back to the analysed
// level without one (sync/hand.js chooseLevel, which sync/index.js runs on every track).
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { makeGrid, beatTime } from '../core/contract.js';
import { chooseLevel, readHand, HAND_FORMAT } from '../sync/hand.js';
import { checkLevel } from '../sync/level.js';
import { takeToHand, TAKE_FORMAT } from '../take/level.js';

const level = JSON.parse(readFileSync(new URL('../levels/113466.json', import.meta.url), 'utf8'));
const grid = makeGrid(level.grid);
const take = { format: TAKE_FORMAT, video: '113466', length: 60, grid: { bpm: grid.bpm, offset: grid.beats[0] },
  taps: [16, 20, 24, 28].map((n, i) => ({ t: beatTime(grid, n) + 0.15, hand: i === 2 ? 'left' : 'right', button: i === 3 ? 'a' : 'trigger', az: 4, el: 9 })) };
const hand = takeToHand({ take, level, heard: [], pool: ['OBEY'], n: 1 });

test('hand=1 with a take: the hand plan over the analysed level, level.hand true, the room\'s onsets kept', () => {
  const pick = chooseLevel({ analysed: level, hand, want: true, id: '113466' });
  assert.equal(pick.source, 'hand');
  assert.equal(pick.level.hand, true);
  assert.equal(pick.level.plan, hand.plan);
  assert.equal(pick.level.plan.length, 3);
  assert.equal(pick.level.handWords.length, 1);
  for (const k of ['grid', 'curves', 'onsets', 'drops', 'builds', 'marks', 'beat']) assert.equal(pick.level[k], level[k], k);
  assert.equal(pick.level.handInfo.take, 1);
  assert.equal(checkLevel(pick.level).ok, true);
  assert.notEqual(level.hand, true, 'the analysed level itself is left alone');
});

test('falls back to the analysed level: no take yet, hand=1 not asked, a bad file, another video', () => {
  for (const [args, why] of [
    [{ analysed: level, hand: null, want: true }, 'no take yet'],
    [{ analysed: level, hand: { ...hand, format: 'cut-hand/0' }, want: true }, 'format is not ' + HAND_FORMAT],
    [{ analysed: level, hand: { ...hand, plan: null }, want: true }, 'no plan'],
    [{ analysed: level, hand, want: true, id: '999' }, 'another video'],
  ]) {
    const pick = chooseLevel(args);
    assert.equal(pick.source, 'file', why);
    assert.equal(pick.level, level);
    assert.equal(pick.why, why);
  }
  const off = chooseLevel({ analysed: level, hand, want: false });
  assert.equal(off.source, 'file');
  assert.equal(off.level, level);
  assert.equal(chooseLevel({ analysed: null, hand: null, want: true }).source, 'none');
});

test('a hand level with no analysed level stands on the take\'s own even grid', () => {
  const pick = chooseLevel({ analysed: null, hand, want: true, id: '113466' });
  assert.equal(pick.source, 'hand');
  assert.equal(pick.level.grid.beats, null);
  assert.ok(Math.abs(pick.level.grid.bpm - grid.bpm) < 1e-9);
  assert.equal(checkLevel(pick.level).ok, true, checkLevel(pick.level).why);
  assert.equal(readHand(hand, '113466').ok, true);
  assert.equal(readHand('x').ok, false);
});
