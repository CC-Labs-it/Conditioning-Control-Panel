// Lane FULL (2026-11-30, handoff-1130/tc-phone-beta/full/NOTES.md): the full edition in the phone cockpit as finished as
// the free one. Pins for what the late full run on a phone showed: the row over the llama pen, the cut EMI fate tile, the
// minis and the fake desktop spilling past their slots, the Voice Reactions orb on the toy tags, the tainted canvas lines.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { ROW_STEPS, rowStep } from '../ui/cockpit-rules.js';
import { longCost } from '../ui/phone-ups.js';
import { readsTainted, thumbnailKeyReader } from '../ui/photo-identity.js';
import { COCKPIT_CSS } from '../ui/cockpit.js';

const src = (rel) => readFileSync(new URL(rel, import.meta.url), 'utf8');

test('the controls row tightens until its buttons fit the room right of the llama pen', () => {
  // the signed-out row at 428 px measured in WebKit: Tidy 44, four 40 px bevels, the audio pair 80, Wake Up 69, gaps 2
  const wide = [44, 40, 40, 40, 40, 80, 69];
  assert.equal(rowStep({ avail: 404, widths: wide, gap: 2 }), 0);
  assert.equal(rowStep({ avail: 350, widths: wide, gap: 2 }), 1, 'beside the pen on a 428 px phone it does not fit as it is');
  // step 3 on a 375 px phone (iPhone 12 mini): Tidy 40, four 36 px bevels, the pair 72, Wake Up 55, 1 px gaps
  assert.equal(rowStep({ avail: 322, widths: [40, 36, 36, 36, 36, 72, 55], gap: 1 }), 0);
  assert.equal(rowStep({ avail: 0, widths: [], gap: 2 }), 0);
  assert.equal(ROW_STEPS, 4, 'fix1: a fourth step, 34 px buttons, for a pen a theme pushed right');
});

test('the row starts right of the pen, steps tighter, and the account chip and meter sit on the pause card', () => {
  assert.match(COCKPIT_CSS, /#game-controls \{ left: max\(12px, env\(safe-area-inset-left, 0px\), var\(--ck-row-left, 0px\)\); \}/);
  for (const k of [1, 2, 3, 4]) assert.ok(COCKPIT_CSS.includes(`[data-ck-row="${k}"]`), `step ${k} has rules`);
  assert.match(COCKPIT_CSS, /#ck-account #account-chip span \{ display: inline !important; \}/, 'the name shows on the pause card');
  const cockpit = src('../ui/cockpit.js');
  assert.match(cockpit, /function seatAccount\(\)/);
  assert.match(cockpit, /rowLeftOf\(\{ box: p\.box, screen: p\.box \+ penPush \}\)/, 'the pen\'s layout box plus the push of a transformed world (fix1)');
  assert.match(src('../ui/app.js'), /cockpit\?\.seatAccount\?\.\(\);/);
});

test('a power-up tile whose price line is words wraps small instead of being cut', () => {
  assert.equal(longCost('Wait for EMI'), true);
  assert.equal(longCost('at 1.5M'), false, 'seven characters fit');
  assert.equal(longCost('at 123,456'), true);
  assert.equal(longCost('Choose'), false);
  assert.equal(longCost('1,605,000'), false, 'a number keeps its size');
  assert.equal(longCost(''), false);
  assert.equal(longCost(undefined), false);
  assert.match(src('../ui/phone-ups.js'), /#ck-ups > \.row\[data-ck-long\] \.cost \{ white-space: normal;/);
});

test('a cross-origin picture without CORS is never read back (no tainted canvas line), anything else still is', () => {
  const page = 'https://tc.cclabs.app';
  assert.equal(readsTainted({ src: 'https://images.scrolller.com/a.jpg' }, page), true);
  assert.equal(readsTainted({ src: 'https://images.scrolller.com/a.jpg', crossOrigin: 'anonymous' }, page), false);
  assert.equal(readsTainted({ src: 'https://tc.cclabs.app/fuzz/assets/x.png' }, page), false);
  assert.equal(readsTainted({ src: 'blob:https://tc.cclabs.app/1234' }, page), false);
  assert.equal(readsTainted({ currentSrc: 'data:image/png;base64,AA' }, page), false);
  assert.equal(readsTainted({ width: 100, height: 100 }, page), false, 'a test double with no source is read');
  assert.equal(readsTainted({ src: 'https://images.scrolller.com/a.jpg' }, ''), false, 'no page origin: try, as before');
  let drawn = 0;
  const pen = { clearRect() {}, drawImage() { drawn++; }, getImageData() { return { data: Uint8Array.of(1, 2, 3, 255) }; } };
  const doc = { defaultView: { location: { origin: page } }, createElement: () => ({ getContext: () => pen }) };
  const read = thumbnailKeyReader(doc);
  assert.equal(read({ src: 'https://images.scrolller.com/a.jpg', naturalWidth: 10, naturalHeight: 10 }, 'fallback'), 'fallback');
  assert.equal(drawn, 0, 'nothing drawn for a picture that would taint');
  assert.notEqual(read({ src: 'blob:https://tc.cclabs.app/1', naturalWidth: 10, naturalHeight: 10 }, 'fallback'), 'fallback');
  assert.equal(drawn, 1);
});

test('at rest The Deep End and Mini Breakout show only what fits their slot; grown, everything is back', () => {
  assert.match(src('../ui/unlocks/arcade/deep-end.js'), /\.dk:is\(\[data-phone-state=small\],\[data-phone-state=prop\]\) :is\(\.mde-line,\.mde-head\)\{display:none\}/);
  const bo = src('../ui/unlocks/arcade/breakout.js');
  assert.match(bo, /:is\(\.mbo-board,\.mbo-mode,\.mbo-receipt,\.mbo-toggle\)\{display:none\}/);
  for (const c of ['mbo-board', 'mbo-mode', 'mbo-receipt', 'mbo-toggle']) assert.ok(bo.includes(`'${c}'`), c + ' is named');
});

test('on the phone the fake desktop has no icon column and the Voice Reactions orb rides the main button', () => {
  assert.match(COCKPIT_CSS, /html\[data-phone-cockpit\] \.wp-icons \{ display: none !important; \}/);
  assert.match(src('../ui/unlocks/basics/trunk.js'), /icons\.className = 'wp-icons';/);
  const side2 = src('../ui/unlocks/basics/side2.js');
  assert.match(side2, /classList\.contains\('phone-cockpit'\)\) \{ orb\.style\.left = `\$\{Math\.round\(c\.x - c\.w \/ 2 - 14\)\}px`;/);
  assert.match(side2, /else \{ orb\.style\.left = '10px'; orb\.style\.top = `\$\{c\.y - 18\}px`; \}/, 'the desktop keeps its place');
});

test('during an ending show and on the Llama wormhole card the Tidy button leaves the row', () => {
  assert.ok(COCKPIT_CSS.includes('body[data-tc-ending] #ck-tidy, body[data-expo~="worm"] #ck-tidy { display: none; }'));
  assert.match(src('../ui/unlocks/fate/llama/ending.js'), /markWhileAttached\(root, doc\.body, 'data-expo', 'worm'\);/, 'the wormhole card holds the mark');
});

test('rows-and-text surfaces open on a darker glass; the toys and minis keep the faint one', async () => {
  const { DENSE_GLASS, DENSE_GLASS_BG, denseGlassCss } = await import('../ui/cockpit-rules.js');
  assert.deepEqual([...DENSE_GLASS], ['toy_box', 'inbox', 'fakechat', 'screen']);
  for (const id of ['mini_slots', 'wheel', 'dispenser', 'mini_deep', 'mini_breakout', 'mini_race', 'boxes']) assert.ok(!DENSE_GLASS.includes(id), id + ' keeps the faint glass');
  assert.ok(COCKPIT_CSS.includes(denseGlassCss()), 'the one rule is in the cockpit CSS');
  assert.ok(denseGlassCss().includes('.dk[data-fz-owner="toy_box"] > .ck-glass'));
  assert.match(DENSE_GLASS_BG, /^#140f32[0-9a-f]{2}$/);
  assert.ok(parseInt(DENSE_GLASS_BG.slice(-2), 16) > 0x59, 'denser than the faint glass (#140f3259)');
});

test('the approved phone notice is frozen word for word', async () => {
  const { PHONE_NOTICE } = await import('../ui/phone-shell.js');
  assert.deepEqual({ ...PHONE_NOTICE }, { title: 'Phone edition', body: 'The same game, rearranged for one thumb, so a few things take turns instead of piling up.', button: 'Fine' });
  assert.match(src('../ui/phone-shell.js'), /approved by the owner 2026-11-30 and\s+\*\s+frozen/);
});

test('the home-screen tip waits while the Expo, its ticket or the wormhole card is up', () => {
  assert.ok(src('../styles.css').includes('body:is([data-expo~="root"], [data-expo~="ticket"], [data-expo~="worm"]) #home-tip { visibility: hidden; pointer-events: none; }'));
});

test('a Museum exhibit asks only for art that ships; the rest keep their drawn card', async () => {
  const { DOCUMENTARY_ART_FILES, hasDocumentaryArt, STORY_ART_SLOTS } = await import('../ui/documentary/model.js');
  const { readdirSync } = await import('node:fs');
  const files = readdirSync(new URL('../assets/documentary/art/', import.meta.url)).filter((f) => f.endsWith('.webp')).map((f) => f.slice(0, -5)).sort();
  assert.deepEqual([...DOCUMENTARY_ART_FILES].sort(), files, 'the list matches the folder');
  assert.equal(hasDocumentaryArt('b-nametag-frame'), false);
  assert.equal(hasDocumentaryArt('b-booth'), true);
  for (const slot of STORY_ART_SLOTS) assert.ok(hasDocumentaryArt(slot), slot + ' ships');
  assert.match(src('../ui/documentary/scene.js'), /if \(slot && hasDocumentaryArt\(slot\)\) \{/);
});

test('on the phone a floating pop keeps clear of the screen edges', async () => {
  const { FLOAT_EDGE } = await import('../ui/cockpit-rules.js');
  assert.equal(FLOAT_EDGE, 34);
  assert.match(src('../ui/app.js'), /if \(PHONE_SHELL\) x = Math\.max\(FLOAT_EDGE, Math\.min\(viewSize\(\)\.w - FLOAT_EDGE, x\)\);/);   // the viewport read once (ui/perf.js viewSize)
});

test('the cockpit strip, the power-up strip and Tidy step aside for the Expo and its ticket', () => {
  assert.ok(COCKPIT_CSS.includes('body:is([data-expo~="root"], [data-expo~="ticket"]) :is(#ck-strip, #ck-ups, #ck-tidy) { visibility: hidden !important; pointer-events: none !important; }'));
  assert.match(src('../ui/expo/scene.js'), /const unmark = mark\(doc\.body, 'data-expo', 'root'\);/, 'the Expo root holds the mark');
  assert.match(src('../ui/unlocks/fate/llama/ending.js'), /markWhileAttached\(cover, doc\.body, 'data-expo', 'ticket'\);/, 'the ticket cover holds the mark');
});
