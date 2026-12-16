// Feedback round 1, item 11 (owner on the phone beta: "when we spawn new items, they should be slotted where possible, not
// overlapping"). A newcomer on the glass keeps its slot when that slot is clear; otherwise it takes the clear spot nearest
// its slot (never over the main button or the deck), least overlap wins, and on a full screen its slot stands.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { freeSpot, FREE_STEP, boxLanding } from '../ui/cockpit-rules.js';
import '../ui/cockpit.js';   // parses
import '../ui/unlocks/basics/side.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
const hit = (a, b) => a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h;
const btn = { x: 120, y: 470, w: 190, h: 190 }, deck = { x: 12, y: 131, w: 404, h: 110 };
const view = { W: 428, top: 249, bottom: 700, avoid: [btn, deck] };

test('a clear slot stands: nothing changes', () => {
  assert.equal(FREE_STEP, 12);
  assert.equal(freeSpot({ x: 12, y: 249, w: 120, h: 100 }, [{ x: 292, y: 249, w: 124, h: 100 }], view), null);
  assert.equal(freeSpot({ x: 12, y: 249, w: 120, h: 100 }, [], view), null);
});

test('a slot something stands on: the clear spot nearest it, never on the button or the deck', () => {
  const want = { x: 12, y: 249, w: 120, h: 100 };
  const taken = [{ x: 20, y: 260, w: 120, h: 100 }];   // a picture the player dragged onto the slot
  const p = freeSpot(want, taken, view);
  assert.ok(p, 'a better spot exists');
  assert.equal(p.overlap, 0, 'clear');
  const box = { ...p, w: want.w, h: want.h };
  assert.ok(!hit(box, taken[0]) && !hit(box, btn) && !hit(box, deck), 'clear of the picture, the button and the deck');
  assert.ok(box.x >= 4 && box.x + box.w <= view.W - 4 && box.y >= view.top && box.y + box.h <= view.bottom, 'whole in the band');
  // the nearest clear one: right beside the picture, not across the screen
  assert.ok(Math.hypot(p.x - want.x, p.y - want.y) < 140, `near its slot (${p.x}, ${p.y})`);
});

test('a full screen: the least overlap wins, and with nothing better its slot stands', () => {
  const want = { x: 12, y: 249, w: 120, h: 100 };
  const all = [{ x: 0, y: 240, w: 428, h: 480 }];   // everything covered
  assert.equal(freeSpot(want, all, view), null, 'no spot better than its slot: as before');
  // the band of slots covered, a column on each side of the button: it moves to where it overlaps least
  const small = { x: 12, y: 249, w: 100, h: 100 };
  const taken = [{ x: 0, y: 240, w: 428, h: 230 }, { x: 0, y: 470, w: 60, h: 240 }, { x: 330, y: 470, w: 98, h: 240 }];
  assert.deepEqual(freeSpot(small, taken, view), { x: 16, y: 477, overlap: 44 * 100 }, 'left of the button, under the band: 4400 against its slot\'s 10000');
});

test('the cockpit picks for the newcomer only, keeps a kept spot, and the Mystery Box lands clear of the glass', () => {
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /s\.ck\.home = r\.slot; s\.ck\.docked = false;\s*spawnSpot\(s\);/, 'when place gives it a slot');
  assert.match(ck, /if \(\(st !== 'prop' && st !== 'small'\) \|\| s\.ck\.pos\?\.\[key\]\) return;/, 'a spot the player chose wins');
  assert.match(ck, /if \(spot\) s\.ck\.pos = \{ \.\.\.s\.ck\.pos, \[key\]: toRef\(\[spot\.x, spot\.y\], lay\) \};/, 'only the newcomer moves');
  assert.match(ck, /s\.ckWH = \[w \|\| TAG, h \|\| TAG\];/, 'sizes cached as laid out, no layout read per spawn');
  assert.match(ck, /taken: \(\) => takenBoxes\(\),/);
  assert.match(src('../ui/unlocks/basics/side.js'), /taken: \[\.\.\.lying, \.\.\.glass\]/);
  // a glass box at one edge: the box lands at the other
  const seeded = (n) => () => ((n = (n * 16807) % 2147483647) / 2147483647);
  for (const s of [1, 2, 3, 4, 5]) {
    const glass = { x: 0, y: 200, w: 200, h: 460 };
    const p = boxLanding({ W: 428, top: 200, bottom: 700, taken: [glass], rng: seeded(s) });
    assert.ok(p && !hit(p.foot, glass), `clear of the glass (seed ${s})`);
  }
});
