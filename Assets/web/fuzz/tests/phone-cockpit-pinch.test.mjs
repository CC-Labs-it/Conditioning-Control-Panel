// The phone cockpit, round four (2026-11-29, handoff-1129/tc-phone-cockpit/FIX4-BRIEF.md): pinch to expand. The pure
// rules: the rubber band, the transform under the fingers, the release decision and its speed, whose pinch it is, the
// big size, the opt-out, and the page side's wiring (page zoom closed, Safari's gesture events cancelled).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { PINCH, rubber, pinchTransform, pinchDecision, pinchVelocity, pinchTarget, bigBox, pinchable, expandedState, isExpanded,
  counts, layoutFor } from '../ui/cockpit-rules.js';
import { COCKPIT_CSS } from '../ui/cockpit.js';

const near = (a, b, e = 1e-6) => Math.abs(a - b) <= e;

test('the rubber band follows inside its ends and gives less and less past them, never a hard stop', () => {
  assert.equal(rubber(1.4, 0.85, 3), 1.4);
  assert.equal(rubber(0.85, 0.85, 3), 0.85);
  const a = rubber(3.3, 0.85, 3), b = rubber(5, 0.85, 3), c = rubber(50, 0.85, 3);
  assert.ok(a > 3 && b > a && c > b, 'keeps moving past the top');
  assert.ok(c < 3 * (1 + PINCH.band), 'never more than the band past the top');
  const d = rubber(0.7, 0.85, 3), e = rubber(0.2, 0.85, 3);
  assert.ok(d < 0.85 && e < d && e > 0.85 * (1 - PINCH.band), 'and past the bottom');
  assert.equal(rubber(NaN, 1, 2), 1);
});

test('the pinched box scales around the fingers and travels with them', () => {
  const o = { x: 100, y: 200 };
  // fingers still: the point under them stays put
  const t = pinchTransform(o, { x: 150, y: 250 }, { x: 150, y: 250 }, 2);
  assert.equal(t, 'translate(-50.0px, -50.0px) scale(2.0000)');
  // a point at local (50, 50) maps to o + t + k * 50 = 100 - 50 + 100 = 150: under the fingers
  const moved = pinchTransform(o, { x: 150, y: 250 }, { x: 170, y: 240 }, 1);
  assert.equal(moved, 'translate(20.0px, -10.0px) scale(1.0000)');
});

test('the release: open past 1.25 or on a fast spread, close under 0.8 or on a fast pinch in, else back', () => {
  assert.equal(pinchDecision({ ratio: 1.3 }), 'expand');
  assert.equal(pinchDecision({ ratio: 1.2 }), 'back');
  assert.equal(pinchDecision({ ratio: 1.1, velocity: 2 }), 'expand', 'a flick open');
  assert.equal(pinchDecision({ ratio: 1.01, velocity: 3 }), 'back', 'a flick needs some spread');
  assert.equal(pinchDecision({ ratio: 0.6 }), 'back', 'a resting object pinched in just springs back');
  assert.equal(pinchDecision({ expanded: true, ratio: 0.75 }), 'close');
  assert.equal(pinchDecision({ expanded: true, ratio: 0.9 }), 'back');
  assert.equal(pinchDecision({ expanded: true, ratio: 0.9, velocity: -2 }), 'close', 'a flick shut');
  assert.equal(pinchDecision({ expanded: true, ratio: 1.6 }), 'back', 'spreading an open one keeps it open');
});

test('the speed of a pinch is read over its last moment', () => {
  assert.equal(pinchVelocity([]), 0);
  assert.equal(pinchVelocity([{ t: 0, r: 1 }]), 0);
  assert.ok(near(pinchVelocity([{ t: 0, r: 1 }, { t: 500, r: 1.1 }, { t: 550, r: 1.2 }, { t: 600, r: 1.3 }]), 2));
});

test('the pinch belongs to the object under the midpoint, else to the one under the first finger', () => {
  const at = (map) => (p) => map[`${p.x},${p.y}`] || null;
  assert.equal(pinchTarget({ x: 1, y: 1 }, { x: 2, y: 2 }, at({ '1,1': 'mid', '2,2': 'first' })), 'mid');
  assert.equal(pinchTarget({ x: 1, y: 1 }, { x: 2, y: 2 }, at({ '2,2': 'tag' })), 'tag', 'a 40 px tag under one finger');
  assert.equal(pinchTarget({ x: 1, y: 1 }, { x: 2, y: 2 }, at({})), null);
});

test('big is the largest whole fit between the counter and the strip, 12 px at the sides, or the descriptor size', () => {
  const lay = layoutFor();
  const area = { W: 428, top: lay.rects.ban2.y, bottom: lay.rects.strip.y - 10, side: 12 };
  const wide = bigBox(area, 2);
  assert.equal(wide.w, 404); assert.equal(wide.h, 202); assert.equal(wide.x, 12);
  const tall = bigBox(area, 0.5);
  assert.equal(tall.h, area.bottom - area.top); assert.ok(tall.w < 404 && tall.x > 12, 'centred');
  const own = bigBox(area, 1, { w: 200, h: 200 }, lay);
  assert.equal(own.w, 200); assert.equal(own.h, 200);
  const huge = bigBox(area, 1, { w: 900, h: 900 }, lay);
  assert.equal(huge.w, 404, 'never past the area');
  assert.ok(huge.y >= area.top && huge.y + huge.h <= area.bottom);
});

test('who expands to what, the opt-out, and a big object still counts as on screen', () => {
  assert.equal(expandedState('timed', 'tag'), 'open');
  assert.equal(expandedState('timed', 'prop'), 'big', 'a timed toy standing as a prop (Heads Up off) goes big');
  assert.equal(expandedState('skill', 'small'), 'grown');
  assert.equal(expandedState('alive', 'prop'), 'big');
  assert.equal(expandedState('passive', 'prop'), 'big');
  for (const s of ['open', 'grown', 'big']) assert.ok(isExpanded(s));
  for (const s of ['prop', 'tag', 'small', 'docked']) assert.ok(!isExpanded(s));
  assert.equal(pinchable(null), true);
  assert.equal(pinchable({ kind: 'alive' }), true);
  assert.equal(pinchable({ kind: 'alive', pinch: false }), false);
  assert.ok(counts('alive', 'big') && !counts('passive', 'big'));
});

test('the page side: no page zoom in phone mode, Safari gesture events cancelled, taps eaten under a pinch', () => {
  assert.match(COCKPIT_CSS, /html\[data-phone-cockpit\], html\[data-phone-cockpit\] body \{ touch-action: pan-x pan-y; \}/);
  const src = readFileSync(new URL('../ui/cockpit.js', import.meta.url), 'utf8');
  // round eight: Safari's gesture events are cancelled while our pinch runs or with safari-pinch=off (phone-cockpit-r8)
  assert.match(src, /for \(const type of \['gesturestart', 'gesturechange', 'gestureend'\]\) doc\.addEventListener\(type, \(ev\) => \{\s+if \(mapOwns \|\| inMapPinch\(ev\.target\)\) \{ ev\.preventDefault\(\); return; \}[^\n]*\s+if \(pinchMode === 'off' \|\| \(pinch && !safariOwns\)\) \{ ev\.preventDefault\(\); return; \}/);
  assert.match(src, /const opt = \{ capture: true, passive: false \};/);
  assert.match(src, /dock\?\.cancelGesture\?\.\(\);/);
  assert.match(readFileSync(new URL('../ui/dock.js', import.meta.url), 'utf8'), /cancelGesture\(\) \{ if \(active\) cancel\(active\); \}/);
  // the pinch block moves only transform (and its origin) on the object while the fingers are down
  const part = src.slice(src.indexOf('/* ---- round four: pinch'), src.indexOf('/* ---- Options'));
  for (const [, prop] of part.matchAll(/s\.root\.style\.(\w+) =/g)) assert.ok(['transform', 'transformOrigin'].includes(prop), prop);
  assert.doesNotMatch(part, /will-change|box-shadow|filter/);
});
