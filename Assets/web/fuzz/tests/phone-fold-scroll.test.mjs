// Feedback round 2 of the T&C phone beta (2026-12-01, owner: "The top row of the drop down menu we got on the ui should
// work like the bottom row with the tags, same behaviour with the scrolling on the tags"): the chevron dropdown's top row
// (#ck-fold: Tidy, Lock layout, Sticker Book, Guide, Control Panel) stands in one row at full width and scrolls sideways
// with the bottom strip's own rules (#ck-pills), never squeezed onto the panel's width with its words cut.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { COCKPIT_CSS, STRIP_SCROLL } from '../ui/cockpit.js';

test('the strip\'s scroll rules: one sideways row, no scrollbar, edges fading, native momentum', () => {
  for (const rule of ['overflow-x: auto;', 'overflow-y: hidden;', 'scrollbar-width: none;', 'overscroll-behavior-x: contain;', 'touch-action: pan-x;',
    '-webkit-overflow-scrolling: touch;', 'mask-image: linear-gradient(to right, transparent 0, #000 14px, #000 86%, transparent);']) {
    assert.ok(STRIP_SCROLL.includes(rule), rule);
  }
});

test('the bottom strip and the dropdown\'s top row share those rules', () => {
  assert.ok(COCKPIT_CSS.includes(`#ck-pills { flex: 1; min-width: 0; display: flex; gap: 6px; height: 52px; align-items: center; padding: 0 12px 0 8px; ${STRIP_SCROLL} }`), 'the strip');
  assert.ok(COCKPIT_CSS.includes('#ck-pills::-webkit-scrollbar { display: none; }'));
  assert.ok(COCKPIT_CSS.includes(`#ck-fold { flex-wrap: nowrap; padding: 0 12px 8px 8px; ${STRIP_SCROLL} touch-action: pan-x pan-y; }`), 'the top row, one line, the strip\'s padding');
  assert.ok(COCKPIT_CSS.includes('#ck-fold::-webkit-scrollbar { display: none; }'));
});

test('each button keeps its full width, so no word is cut; the round-2 rules come after the old wrapping ones', () => {
  assert.ok(COCKPIT_CSS.includes('#ck-fold > button { flex: none; }'));
  const old = COCKPIT_CSS.indexOf('#ck-fold { display: flex; flex-wrap: wrap;'), now = COCKPIT_CSS.indexOf('#ck-fold { flex-wrap: nowrap;');
  assert.ok(old >= 0 && now > old, 'the later rule wins');
  assert.ok(COCKPIT_CSS.indexOf('#ck-fold > button { flex: none; }') > COCKPIT_CSS.indexOf('#ck-fold > button { position: relative; flex: 1 1 64px;'));
});

test('the Sticker Book\'s red dot still draws inside its button, clear of the row\'s clipped edges', () => {
  assert.ok(COCKPIT_CSS.includes('#ck-fold .ck-fold-i .sb-new { position: absolute; top: 3px; right: 3px;'));
  assert.ok(/#ck-fold > button \{ position: relative;/.test(COCKPIT_CSS), 'the dot is placed in its button');
});
