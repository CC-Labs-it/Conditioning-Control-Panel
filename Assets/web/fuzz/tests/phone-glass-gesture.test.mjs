// Feedback round 1, item 12 (owner on the phone beta: "i say we tap an item to interact, drag to move it, pinch to
// resize - this keeping pressed to move is counter intuitive"). On the phone cockpit every thing on the glass moves on a
// plain drag past FREE_DRAG_SLOP, with no hold; a press that lifts inside the slop is a tap however long it lasted; two
// fingers are the cockpit's pinch. Parts played by dragging inside them keep their own drags (canMoveFrom).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { glassGesture, canMoveFrom, FREE_DRAG_SLOP } from '../ui/dock.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('the glass gesture: two fingers pinch, past the slop drags, lifted inside it taps', () => {
  assert.equal(FREE_DRAG_SLOP, 8);
  assert.equal(glassGesture({ fingers: 2 }), 'pinch');
  assert.equal(glassGesture({ fingers: 2, travel: 40 }), 'pinch', 'a second finger turns a drag into the pinch');
  assert.equal(glassGesture({ travel: 0 }), 'press', 'down and still: not decided');
  assert.equal(glassGesture({ travel: 8 }), 'press', 'at the slop: still not a drag');
  assert.equal(glassGesture({ travel: 8.5 }), 'drag', 'just past it: a drag at once, no hold');
  assert.equal(glassGesture({ travel: 30 }), 'drag');
  assert.equal(glassGesture({ travel: 7, lifted: true }), 'tap', 'a press that lifts inside the slop is a tap');
  assert.equal(glassGesture({ travel: 0, lifted: true }), 'tap', 'a long still press is a tap too');
  assert.equal(glassGesture({ travel: 20, lifted: true }), 'drag', 'a drag that lifts was never a tap');
});

test('the dock arms no hold for a free touch and moves it past the slop; the cockpit frees every kind', () => {
  const dk = src('../ui/dock.js');
  assert.match(dk, /if \(\(kind === 'object' \|\| d\.touch\) && !d\.free\) d\.timer = timer\(hold, HOLD_MS\);/, 'no hold timer: a long still press stays a tap');
  assert.match(dk, /if \(free \? glassGesture\(\{ travel: Math\.hypot\(dx, dy\) \}\) !== 'drag' : Math\.hypot\(dx, dy\) <= holdSlop\(d\.touch\)\) return;/);
  assert.match(dk, /if \(d\.held \|\| d\.moved\) \{\s*s\.suppressClick = true;/, 'a drag never fires the tap');
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /freeDrag: \(s\) => managed\(s\) && !!s\.ck && !s\.ck\.docked && \(!openS \|\| openS === s\),/);
  assert.doesNotMatch(ck, /freeDrag:[^\n]*ckKind/, 'no kind is left on the hold');
});

/* A small stand-in for elements: tag names and [attr] selectors, which is all canMoveFrom asks. */
function el(tag = 'div', attrs = {}, parent = null) {
  const e = { tagName: tag.toUpperCase(), parentElement: parent, scrollHeight: 0, clientHeight: 0, scrollWidth: 0, clientWidth: 0,
    hasAttribute: (n) => n in attrs,
    closest(sel) {
      const parts = sel.split(',').map((x) => x.trim());
      for (let x = e; x; x = x.parentElement) {
        if (parts.some((p) => (p.startsWith('[') ? x.hasAttribute(p.slice(1, -1).split('=')[0]) && !p.includes('=') : x.tagName === p.toUpperCase()))) return x;
      }
      return null;
    } };
  return e;
}

test('parts played by dragging inside them keep their drags; the frame still moves the thing', () => {
  const root = el('section', { 'data-dock-surface': '' });
  const frame = el('div', {}, root);
  const board = el('div', { 'data-dock-interactive': '' }, root);
  const cell = el('span', {}, board);
  const piece = el('button', {}, root);
  const plainCanvas = el('canvas', {}, root);
  const surfaceCanvas = el('canvas', { 'data-dock-surface': '' }, root);
  assert.equal(canMoveFrom(frame, root), true, 'the frame moves it');
  assert.equal(canMoveFrom(cell, root), false, 'inside a board that plays by dragging');
  assert.equal(canMoveFrom(piece, root), false, 'a button (a Toy Box piece)');
  assert.equal(canMoveFrom(plainCanvas, root), false, 'a canvas the game draws and plays on');
  assert.equal(canMoveFrom(surfaceCanvas, root), true, 'a canvas marked as casing');
  // the toys that play by dragging inside them mark those parts
  assert.match(src('../ui/unlocks/arcade/deep-end.js'), /board\.dataset\.dockInteractive = '';/, 'The Deep End board');
  assert.match(src('../ui/unlocks/arcade/toy-box.js'), /b\.dataset\.dockInteractive = ''; b\.dataset\.toyPiece = id;/, 'Toy Box pieces');
  assert.match(src('../ui/unlocks/basics/prize-wheel-view.js'), /grip\.setAttribute\('data-dock-interactive',''\);/, 'Prize Wheel ring');
  assert.match(src('../ui/unlocks/routes/metronome.js'), /<g class="mt-arm" data-dock-interactive>/, 'Metronome weight');
  assert.match(src('../ui/unlocks/arcade/breakout.js'), /canvas\.toggleAttribute\('data-dock-interactive', ownsDrag\);/, 'Breakout paddle');
  assert.match(src('../ui/screens.js'), /if \(handle\) body\.dataset\.dockInteractive = '';/, 'Scrolling Thoughts feed');
  assert.match(src('../ui/unlocks/arcade/slots.js'), /caseDraggable:true,onControl:\(\)=>dock\.dock\?\.cancelMove\(\)/, 'Mini Slots lever');
});
