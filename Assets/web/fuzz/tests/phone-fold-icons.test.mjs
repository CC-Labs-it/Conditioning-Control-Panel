// Feedback round 1, item 5 of the T&C phone beta (2026-12-01, owner: "mini icons next to the drop down menu on the audio
// button on the HUD, so its understandable at a glance"): on the phone cockpit every row of the chevron's dropdown wears a
// small picture left of its word. The stand-ins keep their button's own picture, Tidy takes a glyph, the volume row the
// mute button's speaker, a sound row its unlock's own icon (else a note).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { FOLD_IDS } from '../ui/cockpit.js';

const src = readFileSync(new URL('../ui/cockpit.js', import.meta.url), 'utf8');

test('the stand-ins draw their picture small, left of the word', () => {
  assert.deepEqual([...FOLD_IDS], ['ck-tidy', 'dock-lock', 'sticker-top', 'guide-btn', 'ctl-panel-btn'], 'the same five rows');
  assert.match(src, /#ck-fold > button \{ flex-direction: row; justify-content: flex-start; gap: 6px; min-height: 44px;/);
  assert.match(src, /#ck-fold \.ck-fold-i \{ flex: none; width: 18px; height: 18px; font: 16px\/1 "Segoe UI Emoji", "Apple Color Emoji", "Noto Color Emoji", var\(--font\); \}/);
  assert.match(src, /#ck-fold \.ck-fold-i > :is\(svg, img\) \{ width: 18px; height: 18px;/);
  assert.match(src, /#ck-fold \.ck-fold-w \{ pointer-events: none; white-space: nowrap; \}/, 'the word itself is unchanged');
});

test('Tidy, the only button with no picture, takes a glyph; the others keep their own', () => {
  assert.match(src, /const FOLD_GLYPH = \{ 'ck-tidy': '\\u\{1F9F9\}' \};/);
  assert.match(src, /const art = src\.firstElementChild \? src\.innerHTML\.replace\(\/\\sid="\[\^"\]\*"\/g, ''\) : \(FOLD_GLYPH\[id\] \|\| ''\);/);
});

test('the mixer rows: the speaker for the volume, the unlock\'s own icon for a sound, beside the label it keeps rewriting', () => {
  assert.match(src, /const master = panel\.querySelector\('\.mix-master'\), speaker = \$\('audio-mute'\)\?\.innerHTML \|\| '';/);
  assert.match(src, /i\.appendChild\(iconFor\(doc, BY_ID\[owner\]\)\)/);
  assert.match(src, /row\.insertBefore\(i, row\.firstChild\)/, 'a sibling of the label, never inside it');
  assert.match(src, /\.ck-mix-row > label \{ padding-left: 24px; \}/);
  assert.match(src, /paintMixIcons\(panel\);\r?\n  \}/, 'painted with the stand-ins, on the cockpit only');
});
