// Round eight (the owner on his iPhone): a dragged picture leaves no marks, Score Heat shows, the buy card's preview keeps
// playing, and the fake ads answer a finger.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dragTransform, DRAG_LIFT } from '../ui/cockpit-rules.js';
import { OWN_SEAT_SEL, ownSeat } from '../ui/live-budget.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('a dragged object wears no filter and travels by transform, lifted by a scale', () => {
  const ck = src('../ui/cockpit.js');
  assert.doesNotMatch(ck, /\.dk\.dragging \{[^}]*filter/, 'no filter on a dragged object (Safari left its overflow behind)');
  assert.match(ck, /body\.phone-cockpit \.dk\.dragging \{ will-change: transform; \}/);
  assert.match(ck, /r\.style\.transform = dragTransform\(cx - fx, cy - fy\);/, 'laid out where the drag began, moved by transform');
  assert.match(ck, /if \(s\.ckDragFrom\) \{ s\.ckDragFrom = null; r\.style\.transform = ''; r\.style\.transformOrigin = ''; \}/, 'dropped when the drag ends');
  assert.match(ck, /if \(s\.ckDragFrom\) paint\(s\); \}/, 'the end of a drag lays it out where it landed');
  assert.equal(DRAG_LIFT, 1.04);
  assert.equal(dragTransform(12.34, -5), 'translate(12.3px, -5px) scale(1.04)');
});

test('a canvas on the counter (Score Heat) has a seat of its own, outside the canvas cap', () => {
  assert.equal(OWN_SEAT_SEL, '#counter');
  assert.ok(ownSeat({ closest: (s) => (s === '#counter' ? {} : null) }));
  assert.ok(!ownSeat({ closest: () => null }) && !ownSeat(null));
  const lb = src('../ui/live-budget.js');
  assert.match(lb, /!seatFree\(c\) && !ownSeat\(c\) &&/, 'never planned against the cap');
  assert.match(lb, /if \(c\.hasAttribute\(SEAT_OFF\)\) c\.removeAttribute\(SEAT_OFF\); own\+\+;/, 'always seated');
});

test('the shop buy card (#tip) is part of the frame: its preview canvases and loops are never held while it is open', () => {
  const lb = src('../ui/live-budget.js');
  assert.match(lb, /const FRAME_SEL = '[^']*,#tip';/);
  assert.match(lb, /const FRAME_CANVAS_SEL = '[^']*,#tip';/);
  assert.match(src('../ui/shop-tip.js'), /el\.id = 'tip';/);
});
