// tests/map-pinch.test.mjs - pinch to zoom on the phone maps (owner 2026-12-01: "lets add pinch to resize on phones, for
// this map and the power up maps"): ui/map-zoom.js and how the Renewal Sky, the Guide and the phone cockpit use it.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { MAP_PINCH_ATTR, inMapPinch, fingers, pinchZoom, pinchScroll, skyZoomRange, guideZoomRange } from '../ui/map-zoom.js';

const src = (f) => readFileSync(new URL(`../ui/${f}`, import.meta.url), 'utf8');

test('two fingers: spread and midpoint, never a zero spread', () => {
  assert.deepEqual(fingers({ x: 0, y: 0 }, { x: 30, y: 40 }), { d: 50, m: { x: 15, y: 20 } });
  assert.equal(fingers({ x: 5, y: 5 }, { x: 5, y: 5 }).d, 1);
});

test('the pinch zoom follows the spread and holds inside its range', () => {
  assert.equal(pinchZoom(1, 100, 200, 0.5, 3), 2);
  assert.equal(pinchZoom(1, 100, 50, 0.5, 3), 0.5);
  assert.equal(pinchZoom(1, 100, 1000, 0.5, 3), 3);
  assert.equal(pinchZoom(1, 100, 10, 0.5, 3), 0.5);
  assert.equal(pinchZoom(1.2, 0, 50, 0.5, 3), 1.2);
});

test('a scrolled map keeps the world point under the fingers, and travels with them', () => {
  const start = { left: 300, top: 900, z: 0.6 }, m0 = { x: 180, y: 200 };
  const world = { x: (300 + 180) / 0.6, y: (900 + 200) / 0.6 };
  // same midpoint, zoom doubled: the same world point stays under it
  const a = pinchScroll(start, m0, m0, 1.2);
  assert.ok(Math.abs((a.left + m0.x) / 1.2 - world.x) < 1e-9 && Math.abs((a.top + m0.y) / 1.2 - world.y) < 1e-9);
  // the fingers slide 40 px right at the same zoom: the map moves with them
  const b = pinchScroll(start, m0, { x: 220, y: 200 }, 0.6);
  assert.deepEqual(b, { left: 260, top: 900 });
  // never scrolled past the top left
  assert.deepEqual(pinchScroll({ left: 0, top: 0, z: 1 }, { x: 10, y: 10 }, { x: 400, y: 400 }, 1), { left: 0, top: 0 });
});

test('zoom ranges: a desktop keeps its own, a phone pinches from the fit to a few times closer', () => {
  assert.deepEqual(skyZoomRange(false), { min: 0.8, max: 4.5 });
  const sky = skyZoomRange(true);
  assert.equal(sky.min, 1);
  assert.ok(sky.max >= 3);
  assert.deepEqual(guideZoomRange(false), { min: 0.35, max: 1.25 });
  const g = guideZoomRange(true);
  assert.ok(g.min <= 0.35 && g.max > 1.25 && g.max <= 2);
});

test('inMapPinch reads the attribute up the tree', () => {
  const el = (hit) => ({ closest: (sel) => (sel === `[${MAP_PINCH_ATTR}]` && hit ? {} : null) });
  assert.equal(inMapPinch(el(true)), true);
  assert.equal(inMapPinch(el(false)), false);
  assert.equal(inMapPinch(null), false);
  assert.equal(inMapPinch({}), false);
});

test('the Sky wears the attribute, pinches around the fingers and never taps after a pinch', () => {
  const s = src('prestige-sky.js');
  assert.match(s, /root\.setAttribute\(MAP_PINCH_ATTR, ''\)/);
  assert.match(s, /cam\.z = pinchZoom\(pinch0\.z, pinch0\.d, f\.d, zMin\(\), zMax\(\)\)/);
  assert.match(s, /moved > tapSlop\(e\.pointerType\) \|\| pinched \|\|/);
  assert.match(s, /skyZoomRange\(phone\)/);
});

test('the Guide pinches on a phone only, keeps the page from zooming, and its buttons share the range', () => {
  const s = src('guide-map.js');
  assert.match(s, /scroll\.setAttribute\(MAP_PINCH_ATTR, ''\)/);
  assert.match(s, /if \(e\.touches\.length !== 2 \|\| !pinchOn\(\) \|\| !shown\) return;/);
  assert.match(s, /const pinchOn = \(\) => PHONE_SHELL \|\| phone\(\);/);
  assert.match(s, /\.gr-scroll \{ touch-action: pan-x pan-y; \}/);
  assert.match(s, /const zoom = \(d\) => \{ const r = range\(\);/);
});

test('the phone cockpit leaves two fingers on a map to the map, never to Safari or its own pinch', () => {
  const s = src('cockpit.js');
  assert.match(s, /if \(!pinch && !safariOwns && \(mapOwns \|\| onMap\(ev\)\)\) \{ mapOwns = true; return; \}/);
  assert.match(s, /if \(safariOwns \|\| mapOwns\) return;/);
  assert.match(s, /if \(mapOwns \|\| inMapPinch\(ev\.target\)\) \{ ev\.preventDefault\(\); return; \}/);
  // the map check comes before Safari is handed the gesture
  assert.ok(s.indexOf('onMap(ev))) { mapOwns = true') < s.indexOf('safariOwns = safariTakes(ev)'));
});
