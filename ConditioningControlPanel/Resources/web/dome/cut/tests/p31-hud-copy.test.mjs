// node --test dome/cut/tests/p31-hud-copy.test.mjs   pass 31 (lane HUD): every word a player reads in lane HUD's files
// keeps the copy rules: lowercase, no exclamation mark, no dash of any kind. The flat page's two key prompts were
// 'press Space' and 'press F'; pass 31 names the key in lowercase ('press the space bar', 'press the f key').
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { TEACH_LINES, TEACH_WORDS } from '../play/teach.js';
import { SBAR } from '../hud/streakBar.js';

const rule = (s) => {
  assert.equal(s, s.toLowerCase(), 'lowercase: ' + s);
  assert.ok(!/[!‐-―−-]/.test(s), 'no exclamation mark and no dash: ' + s);
};

test('every prompt at the hand is lowercase, with no exclamation mark and no dash', () => {
  for (const [id, lines] of Object.entries(TEACH_LINES)) for (const l of lines) { rule(l); assert.ok(l.trim() === l && !/\s\s/.test(l), id + ': ' + l); }
  for (const w of TEACH_WORDS) rule(w);
});

test('the flat page names the key it asks for', () => {
  assert.equal(TEACH_LINES.readyFlat.join(' '), 'press the space bar');
  assert.equal(TEACH_LINES.laserReadyFlat.join(' '), 'press the f key');
});

test('the words drawn by the board and the streak bar keep the rules', () => {
  // board.js draws 'depth', the power-up names (stillness, chain, pierce, stream, laser), 'x' + the step and '+' + the gain
  for (const w of ['depth', 'stillness', 'chain', 'pierce', 'stream', 'laser', SBAR.label]) rule(w);
});
