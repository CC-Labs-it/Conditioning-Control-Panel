// fix1 (2026-11-30, owner on the phone beta: a button clipped over the llama counter). The pen lives in #world, which
// late themes transform, while the controls row lives outside it: in WebKit at 375, 390 and 428 px the pen stood 10 to
// 16 px right of its layout box late in a full run and Tidy covered its number. These pins hold the rule that nothing in
// the row ever sits over the pen (handoff-1130/tc-phone-beta/fix1/NOTES.md).
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { rowLeftOf, rowStep, ROW_STEPS } from '../ui/cockpit-rules.js';
import { COCKPIT_CSS } from '../ui/cockpit.js';

const src = (rel) => readFileSync(new URL(rel, import.meta.url), 'utf8');

test('the row starts right of the pen where it stands on screen, not only where its layout box is', () => {
  // the 375 px late run in WebKit: layout box 4 + 38, on screen the pen reached 53 under a world transform
  assert.equal(rowLeftOf({ box: 42, screen: 0 }), 44, 'no transform: the layout box as before');
  assert.equal(rowLeftOf({ box: 42, screen: 53.2 }), 56, 'a transformed world: the box on screen wins');
  assert.equal(rowLeftOf({ box: 42, screen: 40 }), 44, 'a world pulled left never lets the row creep over the layout box');
  assert.equal(rowLeftOf({ box: 42, screen: 45, seen: 53 }), 55, 'the widest edge seen since the last refit holds, so a sway does not jitter the row');
  assert.equal(rowLeftOf({}), 0, 'no pen, no offset');
  assert.equal(rowLeftOf({ box: NaN, screen: undefined }), 0);
});

test('with the row starting there, the late 375 px row still fits in one line, and past the last step it wraps', () => {
  // step 3 widths measured in WebKit at 375 px: Tidy 40, four 36 px bevels, the audio pair 72, Wake Up 55, 1 px gaps
  const step3 = [40, 36, 36, 36, 36, 72, 55], step4 = [40, 34, 34, 34, 34, 68, 55];
  const right = 8, W = 375, room = (screen) => W - right - rowLeftOf({ box: 42, screen });
  assert.equal(rowStep({ avail: room(0), widths: step3, gap: 1 }), 0, 'no tilt: step 3 fits as before');
  assert.equal(rowStep({ avail: room(53), widths: step3, gap: 1 }), 1, 'the tilted world of the late run: step 3 no longer fits');
  assert.equal(rowStep({ avail: room(53), widths: step4, gap: 1 }), 0, 'step 4 (34 px buttons) fits it in one line');
  // a pen pushed further still (a 12-llama chip under a zoomed world): the row wraps rather than spill left
  assert.equal(rowStep({ avail: room(70), widths: step4, gap: 1 }), 1);
  assert.equal(ROW_STEPS, 4);
  assert.ok(COCKPIT_CSS.includes('html[data-ck-row="4"] body.phone-cockpit #game-controls :is(#dock-lock, #sticker-top, #ctl-panel-btn, #guide-btn, #audio-mute, #audio-toggle) { width: 34px !important;'));
  assert.match(COCKPIT_CSS, /html\[data-ck-row-wrap\] body\.phone-cockpit #game-controls \{ flex-wrap: wrap !important;/);
  const cockpit = src('../ui/cockpit.js');
  assert.match(cockpit, /if \(fits \|\| k === ROW_STEPS\) \{ rowStepNow = k; if \(!fits\) root\.setAttribute\('data-ck-row-wrap', ''\); break; \}/);
  assert.match(cockpit, /root\.removeAttribute\('data-ck-row-wrap'\);/, 'a refit that fits again drops the wrap');
});

test('a theme that moves the pen later is caught by a slow check, and the row box itself never takes the pen\'s taps', () => {
  const cockpit = src('../ui/cockpit.js');
  // hectic-run round (2026-11-30): the check is read with the cockpit's slow tick, once a second, which refits after its reads
  assert.match(cockpit, /const refit = watchRow\(\);/);
  assert.match(cockpit, /return !!\(\(p && p\.push > penPush \+ 0\.5\) \|\| spill\);/);
  assert.match(cockpit, /if \(refit\) fitRow\(true\);/);
  assert.match(cockpit, /const box = pen\.offsetLeft \+ pen\.offsetWidth, r = safe\(\(\) => pen\.getBoundingClientRect\(\)\);/, 'the push is measured on screen, #world\'s transform included');
  assert.match(COCKPIT_CSS, /html\[data-phone-cockpit\] body\.phone-cockpit #game-controls \{ pointer-events: none; \}/);
  assert.match(COCKPIT_CSS, /html\[data-phone-cockpit\] body\.phone-cockpit #game-controls > \* \{ pointer-events: auto; \}/);
});

test('the account chip and the picture meter never show in the phone row, whatever order they mount in', () => {
  assert.match(COCKPIT_CSS, /#game-controls > :is\(#account-chip, #usage-ring\) \{ display: none !important; \}/);
  const cockpit = src('../ui/cockpit.js');
  assert.match(cockpit, /\$\('account-chip'\)\?\.parentNode === controls \|\| \$\('usage-ring'\)\?\.parentNode === controls\)\) seatAccount\(\);/);
});

test('the row\'s change detector reads no layout, so a mutation that changes nothing the fit needs costs no reflow', () => {
  const cockpit = src('../ui/cockpit.js');
  const key = /const key = `\$\{view\(\)\.w\}\|\$\{\$\('llama-pen'\)\?\.textContent \|\| ''\}\|\$\{\[\.\.\.row\.children\]\.filter\(\(c\) => !c\.hidden\)/;
  assert.match(cockpit, key);
});
