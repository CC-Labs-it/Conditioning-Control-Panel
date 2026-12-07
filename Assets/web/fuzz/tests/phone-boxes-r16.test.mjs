// Round sixteen (2026-11-30, fix9/NOTES.md "Round sixteen"): on the phone cockpit a Mystery Box drops onto the page and
// lies there on top until it is tapped; no casing, tag, pill, pile slot or red count, and never on the main button.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { boxLanding, BOX_LAND } from '../ui/cockpit-rules.js';
import { PILE_SOURCES, PILE_SELECTOR } from '../ui/pile.js';
import { GUARDED_SOURCES } from '../ui/arrival-guard.js';

const src = (rel) => readFileSync(new URL(rel, import.meta.url), 'utf8');
const seeded = (seed) => () => { seed = (seed * 16807) % 2147483647; return (seed - 1) / 2147483646; };
const hits = (a, b, m = 0) => a.x < b.x + b.w + m && b.x < a.x + a.w + m && a.y < b.y + b.h + m && b.y < a.y + a.h + m;
// the phone at 428 x 781 after round fifteen: the top row and the power-up strip end near 190, the strip starts at 729
const PAGE = { W: 428, top: 198, bottom: 729, btn: { x: 143, y: 526, w: 140, h: 77 } };

test('a box lands whole on screen, above the strip, under the top row and the power-up strip, clear of the button', () => {
  for (let s = 1; s < 400; s++) {
    const p = boxLanding({ ...PAGE, rng: seeded(s) });
    assert.ok(p, `seed ${s}`);
    const f = p.foot;
    assert.ok(f.x >= BOX_LAND.pad && f.x + f.w <= PAGE.W - BOX_LAND.pad, `inside the width (seed ${s})`);
    assert.ok(f.y >= PAGE.top && f.y + f.h <= PAGE.bottom - BOX_LAND.pad, `between the strips (seed ${s})`);
    const b = PAGE.btn, g = BOX_LAND.btnGap;
    assert.ok(!hits(f, { x: b.x - g, y: b.y - g, w: b.w + g * 2, h: b.h + g * 2 }), `clear of the button (seed ${s})`);
    // the box (not its tag) sits inside the footprint on the side away from the tag
    assert.ok(p.x >= f.x && p.x + BOX_LAND.w <= f.x + f.w);
    assert.equal(p.side, f.x + f.w / 2 > PAGE.W / 2 ? 'left' : 'right', 'the tag hangs toward the middle');
  }
});

test('three boxes at once do not stack on one spot', () => {
  for (let s = 1; s < 200; s++) {
    const rng = seeded(s), taken = [];
    for (let i = 0; i < 3; i++) { const p = boxLanding({ ...PAGE, taken, rng }); assert.ok(p); taken.push(p.foot); }
    for (let i = 0; i < 3; i++) for (let j = i + 1; j < 3; j++) assert.ok(!hits(taken[i], taken[j]), `boxes ${i} and ${j} apart (seed ${s})`);
  }
});

test('no room at all: null, and the drop is skipped as a fourth box is', () => {
  assert.equal(boxLanding({ W: 120, top: 200, bottom: 260, rng: seeded(3) }), null);
  assert.equal(boxLanding({ W: 428, top: 400, bottom: 520, btn: { x: 0, y: 380, w: 428, h: 160 }, rng: seeded(3) }), null, 'only the button\'s area left');
  assert.match(src('../ui/unlocks/basics/side.js'), /if \(layer && !spot\) return;/);
  assert.match(src('../ui/unlocks/basics/side.js'), /if \(live >= 3\) return;/, 'three at most, the desktop\'s own rule');
});

test('the pile no longer lists the boxes, the guard watches their layer, the budget counts them as touch', () => {
  assert.ok(!PILE_SOURCES.some((s) => s.sel.includes('fz-box')));
  assert.ok(!PILE_SELECTOR.includes('fz-box'));
  assert.ok(!GUARDED_SOURCES.some((s) => s.includes('fz-box')));
  assert.match(src('../ui/arrival-guard.js'), /const boxHost = doc\.getElementById\('ck-boxes'\);\s+if \(boxHost && mo\) mo\.observe\(boxHost, \{ childList: true \}\);/);
  assert.match(src('../ui/live-budget.js'), /const TOUCH_SEL = '[^']*#ck-boxes'/);
});

test('the boxes have no casing, tag or pill on the cockpit; their layer stands over an opened toy', () => {
  const side = src('../ui/unlocks/basics/side.js'), ck = src('../ui/cockpit.js');
  assert.doesNotMatch(side, /title: 'Mystery Boxes'/, 'no dock object for the boxes');
  assert.match(side, /if \(layer\) layer\.appendChild\(box\.el\);/);
  const boxes = Number(ck.match(/html\[data-phone-cockpit\] #ck-boxes \{ z-index: (\d+); \}/)[1]);
  const open = Number(ck.match(/html\[data-ck-open\] #l-side \{ z-index: (\d+); \}/)[1]);
  const tips = Number(src('../ui/tips.js').match(/#tc-tips \{[^}]*z-index: (\d+);/)[1]);
  const shop = Number(src('../ui/phone-shell.js').match(/\[data-phone-sheet=shop\] #phone-sheet \{ z-index: (\d+); \}/)[1]);
  assert.ok(boxes > open && boxes < tips && boxes < shop, `boxes ${boxes} over an open toy ${open}, under the tips ${tips} and the Shop sheet ${shop}`);
});
