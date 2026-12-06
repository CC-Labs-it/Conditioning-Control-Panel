// fix1 (2026-11-30, owner on the phone beta: "pressing the button makes the bouncing buttons skip a frame"). Measured in
// WebKit (handoff-1130/tc-phone-beta/fix1/NOTES.md): the press's own handlers cost 2 to 5 ms, with a forced reflow from the
// cursor trail's rect read inside the press, and the trail's full-screen canvas left the page after every burst and came
// back on the next press (a new layer each time). These pins hold the press path to no reflow and one kept layer.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { TRAIL_LINGER_MS } from '../ui/unlocks/basics/cursor-trail.js';

const src = (rel) => readFileSync(new URL(rel, import.meta.url), 'utf8');

test('the trail canvas stays on the page through a run of presses and leaves only after a quiet spell', () => {
  assert.ok(TRAIL_LINGER_MS >= 2000 && TRAIL_LINGER_MS <= 8000, 'long enough to span a tapping run, short enough to leave at rest');
  const s = src('../ui/unlocks/basics/cursor-trail.js');
  assert.match(s, /if\(!dirty\)\{if\(!canvas\.hidden&&win\.performance\.now\(\)-lastLive>=TRAIL_LINGER_MS\)canvas\.hidden=true;return;\}/);
  assert.match(s, /if\(visible\)\{lastLive=win\.performance\.now\(\);if\(canvas\.hidden\)canvas\.hidden=false;\}/);
  assert.doesNotMatch(s, /canvas\.hidden=!visible/, 'never hidden the frame after the last particle');
});

test('the press handlers read this frame\'s rects, never a fresh layout', () => {
  const trail = src('../ui/unlocks/basics/cursor-trail.js');
  assert.match(trail, /const near=ctx\.button\?\.el\?frameRect\(ctx\.button\.el\):null;/);
  assert.doesNotMatch(trail, /getBoundingClientRect/);
  const wave = src('../ui/live-wave.js');
  assert.match(wave, /const bb = frameRect\(canvas\);/);
  assert.match(wave, /const b = frameRect\(button\);/);
});
