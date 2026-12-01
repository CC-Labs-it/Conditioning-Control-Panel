// Feedback round 1, item 2 of the T&C phone beta (2026-12-01): on the phone cockpit, a shop tile that turns buyable rises
// as a small copy from behind the Shop button, holds and slides back down; a tap opens that item's own card, never the
// sheet. One at a time, never twice for the same stretch of being buyable, never while the sheet is open.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { PEEK, PEEK_CSS, peekPick, peekSpot } from '../ui/phone-shop.js';
import { layoutFor } from '../ui/cockpit-rules.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
const m = (pairs) => new Map(pairs);

test('the first read and a quiet read tell nothing, they only mark what they see', () => {
  const a = peekPick({ now: m([['a', true], ['b', false]]), told: new Set(), quiet: true });
  assert.equal(a.key, null);
  assert.deepEqual([...a.told], ['a']);
  const b = peekPick({ now: m([['a', true], ['b', true]]), told: a.told, quiet: true });
  assert.equal(b.key, null, 'the sheet is open: nothing rises');
  assert.deepEqual([...b.told].sort(), ['a', 'b']);
});

test('a tile that turns buyable is told once, and again only after it stopped being buyable', () => {
  let told = peekPick({ now: m([['a', false]]), quiet: true }).told;
  let p = peekPick({ now: m([['a', true]]), told });
  assert.equal(p.key, 'a');
  p = peekPick({ now: m([['a', true]]), told: p.told });
  assert.equal(p.key, null, 'no repeat while it stays buyable');
  p = peekPick({ now: m([['a', false]]), told: p.told });
  assert.equal(p.key, null);
  p = peekPick({ now: m([['a', true]]), told: p.told });
  assert.equal(p.key, 'a', 'it went short and came back');
  told = p.told;
  p = peekPick({ now: m([]), told });
  p = peekPick({ now: m([['a', true]]), told: p.told });
  assert.equal(p.key, 'a', 'it left the shop and came back');
});

test('several at once: the newest is told, the others count as told', () => {
  const told = peekPick({ now: m([['a', false], ['b', false], ['c', false]]), quiet: true }).told;
  const p = peekPick({ now: m([['a', true], ['b', false], ['c', true]]), told });
  assert.equal(p.key, 'c');
  assert.equal(peekPick({ now: m([['a', true], ['c', true]]), told: p.told }).key, null);
});

test('the peek stands over the Shop button, on the strip, inside the width, never on the main button', () => {
  for (const [W, H] of [[390, 844], [375, 667], [360, 780], [430, 932], [428, 781], [320, 568]]) for (const hud of [0, 190]) {
    const lay = layoutFor({ W, H, hud }), strip = lay.rects.strip, main = lay.rects.main;
    const shop = { x: 12, y: strip.y + 4, w: 104, h: 44 };
    const r = peekSpot({ shop, main, strip, W });
    if (!r) continue;
    assert.equal(r.y + r.h, strip.y, `${W}x${H}: its foot on the strip's top`);
    assert.ok(r.x >= PEEK.gap && r.x + r.w <= W - PEEK.gap, `${W}x${H}: inside the width`);
    const clear = r.x + r.w <= main.x || main.x + main.w <= r.x || r.y + r.h <= main.y || main.y + main.h <= r.y;
    assert.ok(clear, `${W}x${H} hud ${hud}: clear of the main button`);
    assert.ok(r.k >= PEEK.minK && r.k <= 1);
  }
  const strip = { x: 0, y: 700, w: 390, h: 52 };
  assert.equal(peekSpot({ shop: { x: 12, y: 704, w: 104, h: 44 }, main: { x: 0, y: 600, w: 390, h: 100 }, strip, W: 390 }), null, 'no room: no peek');
});

test('phone cockpit only, never over the sheet or an ending, and the press goes no further', () => {
  assert.match(PEEK_CSS, /html\[data-phone-sheet\] #ck-peek/);
  assert.match(PEEK_CSS, /body\[data-tc-ending\] #ck-peek/);
  assert.ok(!PEEK_CSS.includes('#ck-shopgrid'), 'its own copy of the tile look');
  const shop = src('../ui/phone-shop.js');
  assert.match(shop, /if \(layout && live\) peekTick\(byKey\);/, 'only with the cockpit layout handed in');
  assert.match(shop, /door\?\.\(\)\?\.tap\?\.\(k, el, true\);/, 'its own card, as a finger');
  assert.match(src('../ui/app.js'), /if \(cockpit\) ui\.ups = startShopGrid\(\{[^\n]*layout: \(\) => cockpit\?\.layout/);
});
