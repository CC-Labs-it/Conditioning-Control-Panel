// Feedback round 1, item 4 of the T&C phone beta (2026-12-01, owner: "the bouncing buttons also go past the shop bar, they
// should bounce there"): on the phone cockpit the bouncing copies bounce off the strip's top; one already under it comes
// back up smoothly. The desktop keeps the page's own height.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { bounceFloor, riseTo, layoutFor } from '../ui/cockpit-rules.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('the floor is the strip top on the cockpit, the page height elsewhere', () => {
  for (const [W, H] of [[390, 844], [375, 667], [360, 780], [430, 932]]) {
    const lay = layoutFor({ W, H });
    assert.equal(bounceFloor(H, lay), lay.rects.strip.y, `${W}x${H}`);
    assert.ok(bounceFloor(H, lay) < H);
  }
  assert.equal(bounceFloor(844, null), 844, 'no cockpit: unchanged');
  assert.equal(bounceFloor(844, {}), 844);
  assert.equal(bounceFloor(500, { rects: { strip: { y: 792 } } }), 500, 'never lower than the page');
});

test('a copy under the floor rises to it without a snap', () => {
  let y = 840; const floor = 700; const dt = 1 / 60;
  let steps = 0, biggest = 0;
  while (y > floor && steps < 200) { const n = riseTo(y, floor, dt); biggest = Math.max(biggest, y - n); assert.ok(n >= floor && n < y); y = n; steps++; }
  assert.equal(y, floor, 'it lands on the floor');
  assert.ok(steps >= 10 && steps <= 40, `about a third of a second (${steps} frames)`);
  assert.ok(biggest <= (840 - floor) * 0.2 + 1, 'no step jumps most of the way');
  assert.equal(riseTo(700.5, 700, dt), 700, 'under a pixel: on the floor');
});

test('the bouncer reads the floor from the cockpit layout, decides a rise before its move, and pays no wall hit for it', () => {
  const b = src('../ui/unlocks/basics.js');
  assert.match(b, /const h = bounceFloor\(fullH, ctx\.cockpit\?\.layout\);/);
  assert.match(b, /const rise = h < fullH && y > h - H \+ 1;\r?\n[^\n]*\r?\n\s*x \+= dx/);
  assert.match(b, /else if \(!rise && y > h - H\) \{ y = h - H;/);
});
