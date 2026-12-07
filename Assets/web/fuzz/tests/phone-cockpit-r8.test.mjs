// Round eight (the owner on his iPhone): a dragged picture leaves no marks, Score Heat shows, the buy card's preview keeps
// playing, and the fake ads answer a finger.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dragTransform, DRAG_LIFT, pinchOwner, refuseSafariZoom, safariPinchTouchAction, SAFARI_PINCH_MODES } from '../ui/cockpit-rules.js';
import { safariPinchFor } from '../ui/perf.js';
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

test('a tap on a fake ad shows its answer: the floats layer stands above the pop-up layer on the cockpit', () => {
  const ck = src('../ui/cockpit.js');
  const over = Number(ck.match(/html\[data-phone-cockpit\] #l-over \{ z-index: (\d+); \}/)[1]);
  const fx = Number(ck.match(/html\[data-phone-cockpit\] #l-fx \{ z-index: (\d+); \}/)[1]);
  assert.ok(fx > over, `#l-fx ${fx} above #l-over ${over}`);
  assert.match(src('../ui/app.js'), /el\.fx\.appendChild\(f\)/, 'floats are drawn in #l-fx');
});

test('who owns a two-finger gesture (safari-pinch switch)', () => {
  assert.deepEqual(SAFARI_PINCH_MODES, ['always', 'pause', 'off']);
  // always: Safari unless the fingers start on one of ours that pinches; the pause card hands it to Safari
  assert.equal(pinchOwner({ mode: 'always' }), 'safari');
  assert.equal(pinchOwner({ mode: 'always', own: true }), 'game');
  assert.equal(pinchOwner({ mode: 'always', own: true, paused: true }), 'safari');
  // pause: only with the pause card up
  assert.equal(pinchOwner({ mode: 'pause' }), 'game');
  assert.equal(pinchOwner({ mode: 'pause', own: true }), 'game');
  assert.equal(pinchOwner({ mode: 'pause', paused: true }), 'safari');
  // off: today's behaviour
  assert.equal(pinchOwner({ mode: 'off', paused: true }), 'game');
  assert.equal(pinchOwner({ mode: 'off' }), 'game');
  assert.equal(pinchOwner(), 'safari');
  // only a zoom-in is refused
  assert.equal(refuseSafariZoom(0.6), false);
  assert.equal(refuseSafariZoom(1), false);
  assert.equal(refuseSafariZoom(1.2), true);
  assert.equal(refuseSafariZoom(undefined), false);
  assert.equal(safariPinchTouchAction('always'), 'manipulation');
  assert.equal(safariPinchTouchAction('pause'), 'pan-x pan-y');
  assert.equal(safariPinchTouchAction('pause', true), 'manipulation');
  assert.equal(safariPinchTouchAction('off', true), 'pan-x pan-y');
});

test('the safari-pinch switch reads only on a tune host, always by default', () => {
  assert.equal(safariPinchFor({ hostname: 'app.cclabs.app', search: '?safari-pinch=off' }), 'always');
  assert.equal(safariPinchFor({ hostname: 'localhost', search: '?safari-pinch=off' }), 'off');
  assert.equal(safariPinchFor({ hostname: 'x.pages.dev', search: '?safari-pinch=pause' }), 'pause');
  assert.equal(safariPinchFor({ hostname: 'localhost', search: '?safari-pinch=zoom' }), 'always');
  assert.equal(safariPinchFor({ hostname: 'localhost' }), 'always');
});

test('the cockpit lets Safari keep a pinch it owns and claims ours as before', () => {
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /root\.setAttribute\('data-safari-pinch', SAFARI_PINCH_MODES\.includes\(safariPinch\) \? safariPinch : 'always'\);/);
  assert.match(ck, /if \(!pinch && !safariOwns\) safariOwns = safariTakes\(ev\);\s+if \(safariOwns\) return;\s+ev\.preventDefault\(\); if \(!pinch\) pinchStart\(ev\);/, 'touchstart');
  assert.match(ck, /doc\.addEventListener\('touchmove', \(ev\) => \{\s+if \(safariOwns \|\| mapOwns\) return;/, 'touchmove');
  assert.match(ck, /if \(safariOwns\) \{ if \(ev\.touches\.length === 0\) safariOwns = false; return; \}/, 'touchend');
  assert.match(ck, /if \(pinchMode === 'off' \|\| \(pinch && !safariOwns\)\) \{ ev\.preventDefault\(\); return; \}\s+if \(type === 'gesturechange' && refuseSafariZoom\(ev\.scale\)\) ev\.preventDefault\(\);/, 'gesture events');
  assert.match(ck, /const own = !!pinchTarget\(m0, pt\(a\), objAt\);/, 'ours = the same target our pinch would take');
  assert.match(ck, /\[data-safari-pinch=always\] body,/);
  assert.match(ck, /\[data-safari-pinch=pause\]:has\(#pause:not\(\[hidden\]\)\) body \{ touch-action: manipulation; \}/);
  assert.match(src('../ui/app.js'), /safariPinch: SAFARI_PINCH,/);
  assert.doesNotMatch(src('../index.html'), /user-scalable|maximum-scale/, 'the viewport never forbids a pinch');
});
