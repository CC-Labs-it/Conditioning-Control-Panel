// The phone cockpit, fix round five (2026-11-29, handoff-1129/tc-phone-cockpit/FIX5-BRIEF.md): the layout with the
// power-up strip, the strip's pick of five, the popup count on its card's corner, an expanded object kept whole on
// screen, EMI's bubble off the main button, and run 0's own save on the bench.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { REF, LAYOUT, LAYOUT_R4, UPS_MAX, UPS_MIN, layoutFor, fitWhole, pickUps, countCorner, onScreenShift, emiBubbleAt, PROP_SLOTS, SMALL_SLOT, bannerTurn, BANNER_TURN_MS } from '../ui/cockpit-rules.js';
import { ZERO_KEY, PRIOR_KEY, zeroStart, zeroKeep, zeroEnd, zeroRecover } from '../dev/phone-bench/zero.js';

const overlap = (a, b) => a.x < b.x + b.w && a.x + a.w > b.x && a.y < b.y + b.h && a.y + a.h > b.y;
const rect = (v) => ({ x: v[0], y: v[1], w: v[2], h: v[3] });

test('layout after round five: the strip is the first row under the counter, the banner under it, the button and tags stay', () => {
  for (const secondBanner of [true, false]) {
    const lay = layoutFor({ secondBanner });
    const ups = lay.rects.ups, counter = lay.rects.counter;
    assert.equal(ups.y, counter.y + counter.h + 10, 'ten px under the counter');
    assert.ok(ups.h >= UPS_MIN, 'its entries can be 44 px tap targets');
    assert.equal(lay.rects.ban2.y, ups.y + ups.h + 10, 'the second banner comes under it');
    for (const k of [...PROP_SLOTS, 'pop', 'ban2']) assert.ok(!overlap(lay.rects[k], ups), k + ' clear of the strip');
    for (const k of ['main', 'BL', 'BR1', 'BR2', 'ban1', 'strip']) assert.deepEqual(Object.values(lay.rects[k]).slice(0, 4), k === 'strip' ? Object.values(lay.rects.strip) : [...LAYOUT[k]], k + ' unchanged');
    for (const k of PROP_SLOTS) assert.ok(lay.rects[k].y + lay.rects[k].h <= lay.rects.main.y - 10 || lay.rects[k].x + lay.rects[k].w <= lay.rects.main.x, k + ' above the button zone');
  }
  // six interactive places still: the five slots and the small slot
  assert.equal(PROP_SLOTS.length + [SMALL_SLOT].length, 6);
});

test('the slots shrink evenly: each row keeps about the same share of the room it had in round four', () => {
  const lay = layoutFor({ secondBanner: true });
  const k = (a) => lay.rects[a].h / LAYOUT_R4[a][3];
  for (const [a, b] of [['L1', 'L2'], ['C1', 'pop'], ['R1', 'R2']]) assert.ok(Math.abs(k(a) - k(b)) < 0.05, `${a} and ${b} give alike`);
  for (const a of ['L1', 'L2', 'C1', 'pop', 'R1', 'R2']) assert.ok(k(a) > 0.7 && k(a) < 0.85, a + ' gives about a fifth');
});

test('Lo-fi Radio and Racing Thoughts at their measured proportions: whole at min width only without the second banner', () => {
  const radio = { aspect: 0.82, minW: 110 }, race = { aspect: 1.18, minW: 110 };
  const whole = (slot, p, sb) => { const r = layoutFor({ secondBanner: sb }).rects[slot]; return r.h >= p.minW / p.aspect; };
  assert.equal(whole('L1', radio, false), true, 'radio fits whole at 110 wide without the banner');
  assert.equal(whole('L1', radio, true), false, 'with the second banner L1 is 116 high, the radio needs 134 (owner call, not squeezed)');
  assert.equal(whole('R1', race, false), true);
  assert.equal(whole('R1', race, true), true, 'the race needs 93, R1 is 101 high');
  const f = fitWhole(layoutFor({ secondBanner: true }).rects.L1, 82, 100, { minW: 110 });
  assert.ok(f.h <= 116 && f.w < 110, 'it stays whole, smaller than its min width');
});

test('follow-up: on the phone the slots never make room for a second banner, so radio and race stay whole at min width', () => {
  const src = readFileSync(new URL('../ui/cockpit.js', import.meta.url), 'utf8');
  assert.match(src, /layoutFor\(\{[^}]*secondBanner: false/, 'the cockpit lays out without a banner row');
  const radio = { aspect: 0.82, minW: 110 }, race = { aspect: 1.18, minW: 110 };
  for (const hud of [0, 154, 170]) {   // the table, run R's measured counter block, a taller one
    const r = layoutFor({ secondBanner: false, hud }).rects;
    const a = fitWhole(r.L1, radio.minW, radio.minW / radio.aspect, { minW: radio.minW }), b = fitWhole(r.R1, race.minW, race.minW / race.aspect, { minW: race.minW });
    assert.ok(r.L1.h >= radio.minW / radio.aspect, `hud ${hud}: L1 ${r.L1.h} high holds the radio's 134`);
    assert.ok(r.R1.h >= race.minW / race.aspect, `hud ${hud}: R1 ${r.R1.h} high holds the race's 93`);
    assert.ok(a.w >= radio.minW && b.w >= race.minW);
  }
});

test('follow-up: the two banners take turns in the bottom spot, one alone stays', () => {
  assert.equal(BANNER_TURN_MS, 10000);   // round thirteen: was 20000
  assert.equal(bannerTurn(0, 99999), 0);
  assert.equal(bannerTurn(1, 45000), 0, 'one banner never leaves');
  assert.equal(bannerTurn(2, 0), 0);
  assert.equal(bannerTurn(2, 9999), 0);
  assert.equal(bannerTurn(2, 10000), 1);
  assert.equal(bannerTurn(2, 20000), 0);
  assert.equal(bannerTurn(2, 20000, 20000), 1, 'a turn length passed in still rules');
  const css = readFileSync(new URL('../ui/cockpit.js', import.meta.url), 'utf8');
  assert.match(css, /\[data-ck-ban-off\] \* \{ pointer-events: none !important; \}/, 'the waiting one takes no touch');
  assert.match(css, /prefers-reduced-motion: reduce\) \{ body\.phone-cockpit #l-banner > \[data-ck-ban\] \{ transition: none; \}/, 'instant under reduced motion');
});

test('the strip picks the buyable tiles first in shop order, then one coming, five at most', () => {
  const t = (key, buyable, ghost = false) => ({ key, buyable, ghost });
  assert.deepEqual(pickUps([t('a', false), t('b', true), t('c', true), t('d', false)]).map((x) => x.key), ['b', 'c', 'a']);
  const many = ['a', 'b', 'c', 'd', 'e', 'f'].map((k) => t(k, true));
  assert.deepEqual(pickUps([...many, t('z', false)]).map((x) => x.key), ['a', 'b', 'c', 'd', 'z'], 'four buyable and the next one coming');
  assert.deepEqual(pickUps(many).map((x) => x.key), ['a', 'b', 'c', 'd', 'e'], 'nothing coming: five buyable');
  assert.deepEqual(pickUps([t('a', true), t('g1', false, true), t('g2', false, true)]).map((x) => x.key), ['a', 'g1'], 'a Next up ghost when no tile waits');
  assert.deepEqual(pickUps([t('g1', false, true), t('s', false)]).map((x) => x.key), ['s'], 'a short tile before a ghost');
  assert.deepEqual(pickUps([]), []);
  assert.equal(UPS_MAX, 5);
});

test('the strip copies the shop tiles and taps through the shop door, never its own buy', () => {
  const src = readFileSync(new URL('../ui/phone-ups.js', import.meta.url), 'utf8');
  assert.match(src, /cloneNode\(true\)/, 'a copy of the tile the shop drew');
  assert.match(src, /\.tap\(/, 'the shop door');
  assert.doesNotMatch(src, /engine\.|\.buy\(|price\(/, 'no price or buy of its own');
  const shop = readFileSync(new URL('../ui/shop.js', import.meta.url), 'utf8');
  assert.match(shop, /tap\(what, el, finger = false\)/);
});

test('the popup count sits on the card top right corner, half outside, inside the screen', () => {
  const badge = { w: 44, h: 30 };
  const at = countCorner({ x: 100, y: 300, w: 200, h: 150 }, badge, { W: 428, H: 781 });
  assert.equal(at.x + badge.w / 2, 300, 'its centre on the right edge');
  assert.equal(at.y + badge.h / 2, 300, 'its centre on the top edge');
  const edge = countCorner({ x: 200, y: 2, w: 226, h: 80 }, badge, { W: 428, H: 781 });
  assert.ok(edge.x + badge.w <= 428 - 4 && edge.y >= 4, 'kept on screen at the edge');
  const small = countCorner({ x: 150, y: 350, w: 90, h: 60 }, badge, { W: 428 });
  assert.equal(small.x, 240 - 22);
});

test('an expanded object is moved back whole on screen', () => {
  assert.deepEqual(onScreenShift({ x: 220, y: 300, w: 260, h: 200 }, { W: 428, bottom: 729, m: 4 }), { dx: -56, dy: 0 }, 'off the right edge (shot 4)');
  assert.deepEqual(onScreenShift({ x: -30, y: 300, w: 200, h: 100 }, { W: 428, bottom: 729, m: 4 }), { dx: 34, dy: 0 });
  assert.deepEqual(onScreenShift({ x: 20, y: 650, w: 200, h: 120 }, { W: 428, top: 0, bottom: 729, m: 4 }), { dx: 0, dy: -45 });
  assert.deepEqual(onScreenShift({ x: 20, y: 200, w: 200, h: 120 }, { W: 428, bottom: 729, m: 4 }), { dx: 0, dy: 0 }, 'whole already: nothing moves');
});

test("EMI's bubble goes above her, inside the screen, and off the main button zone", () => {
  const lay = layoutFor(), main = lay.rects.main;
  const emi = { x: main.x - 6, y: main.y + main.h - 46 + 2, w: 46, h: 46 };   // her phone home (ui/cockpit.js emiAt)
  for (const w0 of [90, 160, 230]) {
    let w = w0, h = 40, at = emiBubbleAt({ emi, w, h, W: 428, main, top: 59 });
    // asked to narrow to the side column: it wraps to more lines and asks again
    if (at.w) { assert.ok(at.w >= 96 && at.w < w0, 'narrowed to the column beside the button'); h = Math.ceil(40 * w0 / at.w); w = at.w; at = emiBubbleAt({ emi, w, h, W: 428, main, top: 59 }); }
    assert.equal(at.w, undefined, 'it fits the second time');
    const box = { x: at.x, y: at.y, w, h };
    assert.ok(!overlap(box, main), `a ${w} px bubble stays off the button`);
    assert.ok(at.x >= 6 && at.x + w <= 422, 'inside the screen');
    assert.ok(at.y + h <= emi.y, 'above her');
    assert.ok(emi.y - (at.y + h) <= 6, 'right above her, not across the screen');
  }
  const free = emiBubbleAt({ emi: { x: 200, y: 150, w: 46, h: 46 }, w: 120, h: 40, W: 428, main, top: 59 });
  assert.equal(free.y, 150 - 6 - 40, 'right above her when nothing is in the way');
  const high = emiBubbleAt({ emi: { x: 200, y: 70, w: 46, h: 46 }, w: 120, h: 40, W: 428, main, top: 59 });
  assert.equal(high.y, 70 + 46 + 6, 'under her when there is no room above');
});

/** A Storage stand-in with key(i) and length, like localStorage. */
const mem = (init = {}) => {
  const m = new Map(Object.entries(init));
  return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), removeItem: (k) => m.delete(k), key: (i) => [...m.keys()][i] ?? null, get length() { return m.size; }, m };
};
const gameOf = (ls) => Object.fromEntries([...ls.m].filter(([k]) => !k.startsWith('tcbench.')));

test('run 0 keeps its own game between visits and never touches the keys that were there (save, backup, notices)', () => {
  const G = 'fuzz:save', B = 'fuzz:save.bak';
  const his = { [G]: 'his-save', [B]: 'his-bak', 'fuzz:home-tip': '1' };
  const ls = mem({ ...his, 'tcbench.results.v1': '[1]' });
  assert.equal(zeroStart(ls), 'new', 'the first visit is a new game');
  assert.deepEqual(gameOf(ls), {}, 'the game loads with nothing: a first visit');
  ls.setItem(G, 'zero-1'); ls.setItem(B, 'zero-1b');
  zeroKeep(ls);
  ls.setItem(G, 'zero-2'); ls.setItem('fuzz:phone-notice', '1');
  zeroEnd(ls);
  assert.deepEqual(gameOf(ls), his, 'every key that was there is back, as it was, and nothing more');
  assert.equal(ls.getItem('tcbench.results.v1'), '[1]', "the bench's own keys are never touched");
  assert.deepEqual(JSON.parse(ls.getItem(ZERO_KEY)), { [G]: 'zero-2', [B]: 'zero-1b', 'fuzz:phone-notice': '1' }, "run 0's game is kept whole");
  assert.equal(ls.getItem(PRIOR_KEY), null);
  // a seeded run R in between changes the game keys; run 0 continues its own game and puts R's seed back after
  ls.setItem(G, 'seed-R');
  assert.equal(zeroStart(ls), 'continue');
  assert.equal(ls.getItem(G), 'zero-2');
  assert.equal(ls.getItem('fuzz:home-tip'), null, "run 0's own keys only");
  zeroEnd(ls);
  assert.equal(ls.getItem(G), 'seed-R');
  // "0 again" starts over
  assert.equal(zeroStart(ls, { fresh: true }), 'new');
  assert.deepEqual(gameOf(ls), {});
  ls.setItem(G, 'zero-b'); zeroEnd(ls);
  assert.deepEqual(JSON.parse(ls.getItem(ZERO_KEY)), { [G]: 'zero-b' });
  assert.equal(ls.getItem(G), 'seed-R');
  assert.equal(zeroKeep(ls), false, 'not live: nothing is copied');
});

test('a run 0 tab that died gives everything back on the next bench load', () => {
  const G = 'fuzz:save';
  const ls = mem({});
  zeroStart(ls);
  ls.setItem(G, 'zero-died');   // the tab dies here: no end
  assert.equal(zeroRecover(ls), true);
  assert.equal(ls.getItem(G), null, 'there was no save before: none after');
  assert.deepEqual(JSON.parse(ls.getItem(ZERO_KEY)), { [G]: 'zero-died' }, 'its game is kept');
  assert.equal(zeroRecover(ls), false, 'nothing set aside: nothing changes');
});
