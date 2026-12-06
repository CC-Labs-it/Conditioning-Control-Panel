// Feedback round 1, item 9 of the T&C phone beta (2026-12-01, owner: "when i click an image close to the toybox it comes
// in front making the game harder to play - also make on phone the default size of the toybox bigger"): on the phone
// cockpit a toy opened on the glass keeps its z when touched, so a picture raised by a tap never covers it; and the Toy
// Box opens in a bigger box that still sits between the deck and the main button.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { OPEN_BOX, TOY_BOX_OPEN, layoutFor, openBand, fitWhole } from '../ui/cockpit-rules.js';
import { toyBoxPhone } from '../ui/unlocks/arcade/toy-box.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
/** The opened toy's box, as ui/cockpit.js lays it out (the 'open' branch of paint). */
const opened = (W, H, g, natW = 282, natH = 315) => {
  const lay = layoutFor({ W, H }), { top, bottom } = openBand(lay, 14, lay.rects.main.y);
  const room = { x: 0, y: 0, w: Math.min(g.w * lay.sx, W - 32), h: Math.max(80, Math.min(g.h * lay.sy, bottom - top)) };
  return { f: fitWhole(room, natW, natH), top, bottom, lay };
};

test('the Toy Box opens bigger than every other toy, and still fits between the deck and the button', () => {
  assert.equal(toyBoxPhone(() => null).phone.grown, TOY_BOX_OPEN);
  for (const [W, H] of [[390, 844], [375, 667], [360, 780], [430, 932]]) {
    const before = opened(W, H, OPEN_BOX).f, { f, top, bottom } = opened(W, H, TOY_BOX_OPEN);
    assert.ok(f.w > before.w && f.h > before.h, `${W}x${H}: ${before.w}x${before.h} -> ${f.w}x${f.h}`);
    assert.ok(f.w <= W - 32, `${W}x${H}: inside the width with room for the glass`);
    assert.ok(f.h <= bottom - top + 1, `${W}x${H}: inside the band above the main button`);
  }
  assert.deepEqual([opened(390, 844, OPEN_BOX).f.w, opened(390, 844, OPEN_BOX).f.h], [210, 234]);
  assert.deepEqual([opened(390, 844, TOY_BOX_OPEN).f.w, opened(390, 844, TOY_BOX_OPEN).f.h], [302, 337]);
  assert.deepEqual([opened(375, 667, OPEN_BOX).f.w, opened(375, 667, OPEN_BOX).f.h], [194, 217]);
  assert.deepEqual([opened(375, 667, TOY_BOX_OPEN).f.w, opened(375, 667, TOY_BOX_OPEN).f.h], [234, 261]);
});

test('a raise never lowers a toy on the glass: the cockpit answers the z, only for open, grown and big', () => {
  const dock = src('../ui/dock.js');
  assert.match(dock, /const kept = cockpit\?\.zFor\?\.\(s\);\r?\n\s*s\.root\.style\.zIndex = kept != null \? kept : String\(s\.z\); save\(s\);/);
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /const GLASS_Z = '2147480000', GLASS_STATES = new Set\(\['open', 'grown', 'big'\]\);/);
  assert.match(ck, /zFor\(s\) \{ return s\?\.ck && managed\(s\) && GLASS_STATES\.has\(stateOf\(s\)\) \? GLASS_Z : null; \},/);
  // the glass z is the one paint gives an opened toy, still under the X, the drag ghost and the shop sheet's own layer
  assert.ok((ck.match(/r\.style\.zIndex = '2147480000';/g) || []).length >= 2);
});
