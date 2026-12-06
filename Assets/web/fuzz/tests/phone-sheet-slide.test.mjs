// Feedback round 1 of the T&C phone beta (2026-12-01): on the phone cockpit the Shop sheet slides up when it opens and
// back down when it closes, by its X, by the Shop button or by a press anywhere outside it, and the press that closes it
// lands on nothing under it. Phone cockpit only.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { SHEET_SLIDE, sheetSlide, outsideSheet, SHOP_SHEET_CSS } from '../ui/phone-shell.js';

const src = readFileSync(new URL('../ui/phone-shell.js', import.meta.url), 'utf8');

test('the close is the open played backwards: same keyframes, same curve, same length', () => {
  for (const calm of [false, true]) {
    const a = sheetSlide({ calm }), b = sheetSlide({ calm, close: true });
    assert.deepEqual(b.keyframes, a.keyframes);
    assert.equal(a.options.easing, b.options.easing);
    assert.equal(a.options.duration, b.options.duration);
    assert.equal(a.options.direction, 'normal');
    assert.equal(b.options.direction, 'reverse');
    assert.equal(b.options.fill, 'both', 'it holds the shut place until the sheet hides');
  }
  const k = sheetSlide().keyframes;
  assert.match(k[0].transform, /translateY\(100%\)/, 'it rises from the bottom edge');
  assert.match(k[1].transform, /translateY\(0\)/);
  assert.ok(sheetSlide({ calm: true }).keyframes.every((f) => !('transform' in f)), 'reduced motion: a fade, no slide');
  assert.ok(SHEET_SLIDE.calmMs < SHEET_SLIDE.ms);
});

test('only a press outside the sheet closes it', () => {
  const r = { left: 0, right: 390, top: 400, bottom: 780, width: 390, height: 380 };
  assert.equal(outsideSheet({ x: 200, y: 600 }, r), false, 'inside: a tile, a tab, the list');
  assert.equal(outsideSheet({ x: 200, y: 400 }, r), false, 'its top edge counts as inside');
  assert.equal(outsideSheet({ x: 200, y: 200 }, r), true, 'above it: the counter, the main button');
  assert.equal(outsideSheet({ x: 200, y: 790 }, r), true);
});

test('the scrim only stands behind the cockpit Shop sheet, and a closing sheet takes no presses', () => {
  assert.match(SHOP_SHEET_CSS, /#ps-scrim \{ display: none; \}/);
  assert.match(SHOP_SHEET_CSS, /html\[data-phone-cockpit\]\[data-phone-sheet=shop\] #ps-scrim:not\(\[hidden\]\) \{ display: block;/);
  assert.match(SHOP_SHEET_CSS, /html\[data-phone-cockpit\] #phone-sheet\.ps-closing > :not\(#ps-scrim\)/);
  assert.match(src, /scrim\.hidden = !\(tab === 'shop' && cockpit\(\)\);/, 'never on the desktop or a shell without the cockpit');
  assert.match(src, /const slides = \(\) => open === 'shop' && !!cockpit\(\);/);
  // the press is decided on pointerdown and closes on pointerup on the scrim itself, so a drag from inside never closes
  assert.match(src, /scrim\.addEventListener\('pointerup', \(e\) => \{ e\.stopPropagation\(\); if \(pressAt !== null && e\.pointerId === pressAt/);
});
