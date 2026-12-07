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

// Round thirteen's "every middle size stops at the cap" was taken back in round fifteen (owner on his iPhone: "have
// them be able to put the images where they want, but the button stays on top"): only the feed is capped, and nothing
// is moved into a band. Pinned the other way round here.
test('round fifteen: only the feed is capped, nothing is moved into a band, a pinch lands where it ends', () => {
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /const cap = canEnlarge\(s\.phone\) \? Infinity : capOf\(s, natW, natH\);/, 'only what cannot enlarge');
  assert.doesNotMatch(ck, /rel = \{ to: 'free', w: Math\.min\(rel\.w, capOf\(s\)\) \}/, 'no clamp on a pinch release');
  assert.doesNotMatch(ck, /cy = capY\(/, 'no band in put, for a resting or a dragged object');
});

test('the banners turn every 10 s', () => {
  assert.equal(BANNER_TURN_MS, 10000);
});
