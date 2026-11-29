// Round thirteen (2026-11-29, fix9/NOTES.md "Round thirteen"): every middle size under the cap, only phrases on top,
// the banners turn every 10 s.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { floaterTier, FLOATER_Z, BANNER_TURN_MS } from '../ui/cockpit-rules.js';

const src = (rel) => readFileSync(new URL(rel, import.meta.url), 'utf8');

test('a floater that answers a tap goes under the objects, a phrase stays over them', () => {
  assert.equal(floaterTier({ tappable: false }), 'phrase');
  assert.equal(floaterTier({ tappable: false, z: 15 }), 'phrase');
  assert.equal(floaterTier({ tappable: true }), 'tap');
  assert.equal(floaterTier({ tappable: true, z: 15 }), 'tapUp', 'the ending panel keeps standing over the stray words');
  assert.ok(FLOATER_Z.phrase > 62 && FLOATER_Z.tap === 20 && FLOATER_Z.tapUp > FLOATER_Z.tap);
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /watchFloaters\(\);/, 'the cockpit sorts the floaters');
  assert.match(ck, /getComputedStyle\(n\)\.pointerEvents\) !== 'none'/, 'a tap is anything in it that takes the pointer');
  assert.match(ck, /\.observe\(layer, \{ childList: true, subtree: true \}\)/, 'no style watching: floaters move every frame');
});

test('every middle size stops at the cap, alive or passive', () => {
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /const cap = capOf\(s, natW, natH\);/, 'paint caps every free size');
  assert.match(ck, /Math\.min\(s\.ck\.freeW \* lay\.sx, win\.innerWidth - 8, cap\)/);
  assert.match(ck, /if \(rel\.to === 'free'\) rel = \{ to: 'free', w: Math\.min\(rel\.w, capOf\(s\)\) \};/, 'a pinch release lands at the cap at most');
  assert.match(ck, /if \(st === 'free'\) \{ const b = capBand\(\); cy = capY\(/, 'held between the strip and the main button, dragged too');
});

test('the banners turn every 10 s', () => {
  assert.equal(BANNER_TURN_MS, 10000);
});
