// The phone shell, step 2 (2026-11-29): the pile (one slot, one at a time, a waiting count, the next one opens by
// itself, nothing lost that a desktop would keep, never on without the shell), a toy shown whole in its sheet, and an
// open toy never held by the live budget.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createPile, placeIn, PILE_SOURCES, PILE_SELECTOR, PILE_BREATH_MS, PILE_TURN_MS } from '../ui/pile.js';
import { sheetSpot, slotRect, buttonScale, HUD_KEEP } from '../ui/phone-shell.js';
import { startLiveBudget, SEAT_OFF } from '../ui/live-budget.js';

const card = (n) => ({ key: n, kind: 'card' });
const pass = (n) => ({ key: n, kind: 'pass' });

test('the pile shows one item at a time and counts what waits', () => {
  const p = createPile();
  p.add(card(1)).add(card(2)).add(pass(3));
  assert.equal(p.active, null);
  const { opened } = p.step(0);
  assert.equal(opened.key, 1, 'the first to arrive opens first');
  assert.equal(p.waiting(), 2);
  assert.equal(p.step(10).opened, null, 'never a second one while the slot is busy');
  assert.equal(p.waiting(), 2);
});

test('the count can climb faster than the player clears it, and an item is never added twice', () => {
  const p = createPile();
  const items = Array.from({ length: 12 }, (_, i) => card(i));
  p.add(items[0]); p.step(0);
  for (const it of items) p.add(it);
  p.add(items[3]);
  assert.equal(p.waiting(), 11);
  assert.equal(p.line.filter((it) => it === items[3]).length, 1);
});

test('when the slot empties the next one opens by itself after a short breath', () => {
  const p = createPile();
  const a = card('a'), b = card('b');
  p.add(a).add(b); p.step(0);
  assert.equal(p.drop(a, 1000), 'active', 'its own code took it away');
  assert.equal(p.step(1000 + PILE_BREATH_MS - 1).opened, null, 'a breath first');
  assert.equal(p.step(1000 + PILE_BREATH_MS).opened, b);
});

test('nothing is thrown away by the pile: an item leaves the list only when its own code removes it', () => {
  const p = createPile();
  const items = [card(1), pass(2), card(3)];
  for (const it of items) p.add(it);
  for (let t = 0; t < 10 * PILE_TURN_MS; t += 500) p.step(t);
  // the card in the slot still holds it, and every other item still waits
  assert.equal(p.active, items[0]);
  assert.deepEqual(p.line.map((x) => x.key).sort(), [2, 3]);
  assert.equal(p.drop(items[2], 0), 'waiting', 'a waiting item that expires on its own (as on desktop) leaves the line');
  assert.equal(p.drop(items[2], 0), null);
});

test('a passive item has a turn and goes to the back of the line, a card keeps the slot until answered', () => {
  const p = createPile();
  const t1 = pass('toast'), c1 = card('quiz');
  p.add(t1).add(c1); p.step(0);
  assert.equal(p.active, t1);
  const { closed } = p.step(PILE_TURN_MS);
  assert.equal(closed, t1);
  assert.deepEqual(p.line.map((x) => x.key), ['quiz', 'toast'], 'kept, at the back');
  assert.equal(p.step(PILE_TURN_MS + PILE_BREATH_MS).opened, c1);
  assert.equal(p.step(PILE_TURN_MS * 5).closed, null, 'the card is not timed out by the pile');
  // alone in the pile, a passive item keeps the slot
  const q = createPile(); const solo = pass('ad'); q.add(solo); q.step(0);
  assert.equal(q.step(PILE_TURN_MS * 3).closed, null);
});

test('an item with nothing to show (an idle quiz, an empty ad strip) is not opened or counted', () => {
  const p = createPile();
  const idle = card('idle'), live = card('live');
  p.add(idle).add(live);
  const ready = (it) => it !== idle;
  assert.equal(p.step(0, ready).opened, live);
  assert.equal(p.waiting(ready), 0);
});

test('an item is placed inside the slot, scaled down only, never past its edges', () => {
  const slot = { x: 12, y: 300, w: 366, h: 300 };
  const small = placeIn(slot, 200, 100);
  assert.equal(small.k, 1);
  const wide = placeIn(slot, 390, 46);
  assert.ok(wide.k < 1 && wide.x >= slot.x && wide.x + 390 * wide.k <= slot.x + slot.w + 1);
  const tall = placeIn(slot, 300, 600);
  assert.ok(tall.y >= slot.y && tall.y + 600 * tall.k <= slot.y + slot.h + 1);
});

test('the pile knows the surfaces that interrupt, and the cards of ui/cards.js are not among them', () => {
  for (const want of ['.xq-dock', '#l-banner', '#l-toast', '#stk-notes', '.fz-line']) assert.ok(PILE_SELECTOR.includes(want), want);
  assert.ok(!PILE_SELECTOR.includes('.fz-box'), 'round sixteen: the Mystery Boxes are not in the pile');
  assert.ok(!/#cards|\.backdrop/.test(PILE_SELECTOR), 'a card the player must answer keeps its own rules');
  for (const s of PILE_SOURCES) assert.ok(s.kind === 'card' || s.kind === 'pass', s.sel);
});

test('the pile never starts off the phone: only inside the shell block of ui/app.js', () => {
  const app = readFileSync(new URL('../ui/app.js', import.meta.url), 'utf8');
  const at = app.indexOf('startPile({');
  assert.ok(at > 0);
  const block = app.lastIndexOf('if (shell) {', at);
  assert.ok(block > 0 && app.slice(block, at).split('{').length > app.slice(block, at).split('}').length, 'startPile sits inside if (shell)');
  const css = readFileSync(new URL('../ui/pile.js', import.meta.url), 'utf8');
  assert.ok(/html\[data-phone-shell\] body:not\(\.phone-cockpit\) \.xe/.test(css), 'EMI is pinned only under the shell attribute, and never on the cockpit (fix round three: she is dragged there)');
});

test('a toy in the sheet is shown whole: scaled to fit, never cropped', () => {
  const geo = { W: 428, H: 926, body: 220, reserve: 200 };
  const availH = geo.H - geo.reserve - geo.body - 8;
  for (const [w, h] of [[300, 420], [284, 900], [360, 200], [120, 120]]) {
    const s = sheetSpot(w, { ...geo, natH: h });
    assert.ok(s.fits, `${w}x${h}`);
    assert.ok(h * s.scale <= availH + 1 && w * s.scale <= geo.W - 24 + 1, `${w}x${h} fits`);
    assert.ok(s.y >= geo.body && s.x >= 0);
  }
  assert.equal(sheetSpot(300, { ...geo, natH: 0 }).fits, true, 'unknown height: width first, then refit');
});

test('the slot sits above the button zone and never overlaps it; the button is big', () => {
  for (const [W, H] of [[390, 844], [428, 926]]) {
    const reserve = 190, s = slotRect({ W, H, top: 330, reserve });
    assert.ok(s.y + s.h <= H - reserve, `${W}x${H}`);
    assert.ok(s.x >= 0 && s.x + s.w <= W);
  }
  assert.ok(buttonScale(150, 54) * 54 >= 84 - 1);
  assert.ok(buttonScale(150, 54) * 150 >= 230 - 1 || buttonScale(150, 54) === 2.2);
  assert.equal(buttonScale(400, 120), 1, 'never smaller');
  assert.deepEqual([...HUD_KEEP], ['fpsv', 'levels']);
});

/* A page small enough for the budget: canvases with an owner, outside any casing, and one infinite loop each. */
function fakePage(canvases) {
  const intervals = [];
  const els = canvases.map(({ owner }) => {
    const attrs = new Set();
    return {
      owner, isConnected: true,
      hasAttribute: (a) => attrs.has(a), setAttribute: (a) => attrs.add(a), removeAttribute: (a) => attrs.delete(a),
      getBoundingClientRect: () => ({ width: 100, height: 100 }),
      closest: (sel) => (sel === '[data-fz-owner]' ? { dataset: { fzOwner: owner } } : null),
    };
  });
  const anims = els.map((el) => ({ effect: { target: el, getTiming: () => ({ iterations: Infinity }) }, playState: 'running', pause() { this.playState = 'paused'; }, play() { this.playState = 'running'; } }));
  const doc = { hidden: false, querySelectorAll: (sel) => (sel === 'canvas' ? els : []), getAnimations: () => anims };
  const win = { setInterval: (fn) => { intervals.push(fn); return 1; }, clearInterval() {}, performance: { now: () => 0 } };
  return { doc, win, els, anims };
}

test('an open toy is not held by the budget, even past the cap; the page behind it is', () => {
  const { doc, win, els, anims } = fakePage([{ owner: 'wheel' }, { owner: 'wheel' }, { owner: 'wheel' }, { owner: 'slides' }, { owner: 'fx' }]);
  const budget = { canvases: 2, anims: 2, videos: 1, turnS: 20, seatMs: 1000 };
  const b = startLiveBudget({ doc, win, budget, sheet: () => ({ open: true, root: { contains: () => false }, owner: 'wheel' }) });
  b.sweep();
  for (const el of els) assert.equal(el.hasAttribute(SEAT_OFF), el.owner !== 'wheel', el.owner);
  for (const a of anims) assert.equal(a.playState, a.effect.target.owner === 'wheel' ? 'running' : 'paused', a.effect.target.owner);
});

test('a chip that asks for its object brings it to the front, at once over a passive item, never over a card', () => {
  const p = createPile();
  const toast = pass('toast'), ad = card('ad'), quiz = card('quiz');
  p.add(toast).add(ad).add(quiz); p.step(0);
  assert.equal(p.front(quiz, 100).key, 'toast', 'the toast steps back');
  assert.equal(p.step(100).opened, quiz);
  assert.ok(p.line.includes(toast) && p.line.includes(ad), 'nothing lost');
  const q = createPile(); q.add(ad).add(quiz); q.step(0);
  assert.equal(q.front(quiz, 50), null, 'a card keeps the slot');
  assert.equal(q.line[0], quiz);
});
