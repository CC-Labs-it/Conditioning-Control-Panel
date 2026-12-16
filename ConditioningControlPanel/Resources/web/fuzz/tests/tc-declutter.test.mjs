// Christmas update, lane P (2026-12-16, handoff-1216/tc-christmas/BRIEF.md item 6): the four decluttering fixes on the
// phone cockpit. The quiz waits for a free spot, one badge is lit at a time, the copies of the main button sit back and
// the counter stands on a solid card. Pure rules and source scans; the pictures are in the brief's proof-P folder.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { quizRoom, quizAvoids, QUIZ_ROOM_CAP_MS, QUIZ_ROOM_RETRY_MS, BADGE_ORDER, badgeRank, litBadge, COPY_BACK_OPACITY } from '../ui/cockpit-rules.js';
import { createPile, PILE_ROOM_RETRY_MS } from '../ui/pile.js';
import { LANE_P_CSS } from '../ui/cockpit.js';
import { COUNTER_CARD_CSS } from '../ui/unlocks/basics/score-heat.js';
import { THEME_PALETTES } from '../ui/palette.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
const hit = (a, b) => a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h;
const view = { W: 390, top: 180, bottom: 790, btn: { x: 125, y: 560, w: 140, h: 120 } };

test('the quiz takes its spot when that spot covers no toy', () => {
  const want = { x: 40, y: 200, w: 300, h: 200 };
  assert.deepEqual(quizRoom(want, [{ x: 10, y: 450, w: 100, h: 80 }], view), { x: 40, y: 200, clear: true });
  assert.deepEqual(quizRoom(want, [], view), { x: 40, y: 200, clear: true });
});

test('over a toy it moves to the nearest spot that covers none, never onto the main button', () => {
  const want = { x: 100, y: 200, w: 180, h: 160 }, toys = [{ x: 90, y: 260, w: 110, h: 90 }];
  const r = quizRoom(want, toys, view);
  assert.equal(r.clear, true);
  const box = { x: r.x, y: r.y, w: want.w, h: want.h };
  assert.ok(!toys.some((t) => hit(box, t)), 'covers no toy');
  assert.ok(!hit(box, view.btn), 'off the main button');
  assert.ok(box.y >= view.top && box.y + box.h <= view.bottom && box.x >= 0 && box.x + box.w <= view.W, 'inside the band');
});

test('with no room it waits, then after the cap opens where it covers the least', () => {
  // the late phone screen: the radio and the race on both sides of the top row, the deep end and the breakout lower down
  const want = { x: 43, y: 199, w: 295, h: 300 };
  const toys = [{ x: 11, y: 269, w: 106, h: 153 }, { x: 261, y: 280, w: 117, h: 102 }, { x: 271, y: 405, w: 106, h: 80 }, { x: 15, y: 510, w: 92, h: 91 }];
  assert.deepEqual(quizRoom(want, toys, view, { waited: 0 }), { wait: true });
  assert.deepEqual(quizRoom(want, toys, view, { waited: QUIZ_ROOM_CAP_MS - 1 }), { wait: true });
  const late = quizRoom(want, toys, view, { waited: QUIZ_ROOM_CAP_MS });
  assert.equal(late.clear, false);
  assert.ok(Number.isFinite(late.x) && Number.isFinite(late.y), 'it opens');
  const area = (b) => toys.reduce((n, t) => n + Math.max(0, Math.min(b.x + b.w, t.x + t.w) - Math.max(b.x, t.x)) * Math.max(0, Math.min(b.y + b.h, t.y + t.h) - Math.max(b.y, t.y)), 0);
  assert.ok(area({ ...want, x: late.x, y: late.y }) <= area(want), 'no more toy under it than at its own spot');
  assert.equal(QUIZ_ROOM_CAP_MS, 10000, 'the cap the brief asked to state: 10 s, well inside the quiz\'s own 30 s give-up clock');
  assert.equal(PILE_ROOM_RETRY_MS, QUIZ_ROOM_RETRY_MS);
});

test('what the quiz keeps clear of: toys and the podcast player, never a picture, a card or a resting tag', () => {
  for (const kind of ['alive', 'skill', 'timed']) assert.equal(quizAvoids({ kind, state: 'prop' }), true, kind);
  assert.equal(quizAvoids({ kind: 'passive', role: 'podcast', state: 'prop' }), true);
  assert.equal(quizAvoids({ kind: 'passive', role: 'frame', state: 'prop' }), false);
  assert.equal(quizAvoids({ kind: 'passive', state: 'prop' }), false);
  assert.equal(quizAvoids({ kind: 'timed', state: 'tag' }), false);
  assert.equal(quizAvoids({ kind: 'alive', state: 'docked' }), false);
});

test('the pile: a card with no room goes back to the head of the line and the slot stays free for the next', () => {
  const pile = createPile({ breathMs: 0 });
  const quiz = { kind: 'card' }, toast = { kind: 'pass' };
  pile.add(quiz).add(toast);
  assert.equal(pile.step(0).opened, quiz);
  assert.equal(pile.back(quiz), true);
  assert.equal(pile.active, null);
  assert.deepEqual(pile.line, [quiz, toast]);
  assert.equal(pile.step(1, (it) => it !== quiz).opened, toast, 'while the quiz waits, the toast may show');
  assert.equal(pile.back(quiz), false, 'only the one about to open goes back');
});

test('wired: the pile asks before it places, the quiz waits unseen, a chip open never waits', () => {
  const pile = src('../ui/pile.js');
  assert.match(pile, /if \(p\?\.wait\) \{ el\.setAttribute\(PILE_WAIT, ''\); unplace\(el\); return false; \}/);
  assert.match(pile, /if \(place\(opened, \{ asked, waited \}\)\)/);
  assert.match(pile, /opened\.retryAt = t \+ PILE_ROOM_RETRY_MS; pile\.back\(opened\);/);
  assert.match(pile, /\(it\.asked \|\| !\(t < \(it\.retryAt \|\| 0\)\)\)/);
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /if \(opening && !opening\.asked && !quizDrag\) \{/);
  assert.match(ck, /if \(p\.wait\) \{ cardBig = false; deckBusy = false; root\.removeAttribute\('data-ck-card-big'\); \}/, 'a waiting quiz holds no toy back');
});

test('one badge lit: the most useful one, in the order the brief proposed', () => {
  assert.deepEqual([...BADGE_ORDER], ['dispenser', 'mini_slots', 'wheel', 'toy_box', 'boxes', 'toy', 'shop', 'new', 'fold', 'pile']);
  assert.equal(badgeRank('race'), badgeRank('toy'), 'a toy not named ranks as any toy');
  const cands = [{ id: 'fold', key: 'fold' }, { id: 'tag:3', key: 'wheel' }, { id: 'shop', key: 'shop' }, { id: 'tag:1', key: 'dispenser' }, { id: 'pile', key: 'pile' }];
  assert.equal(litBadge(cands), 'tag:1', 'a prize to collect first');
  assert.equal(litBadge(cands.filter((c) => c.key !== 'dispenser')), 'tag:3', 'then a free spin');
  assert.equal(litBadge([{ id: 'pile', key: 'pile' }, { id: 'shop', key: 'shop' }]), 'shop', 'something new before the waiting count');
  assert.equal(litBadge([]), null);
});

test('the light never hops between equals, and gives way to a better one', () => {
  const two = [{ id: 'chip:1', key: 'race' }, { id: 'chip:2', key: 'radio' }];
  assert.equal(litBadge(two), 'chip:1');
  assert.equal(litBadge(two, 'chip:2'), 'chip:2', 'kept while nothing ranks above it');
  assert.equal(litBadge([...two, { id: 'tag:9', key: 'mini_slots' }], 'chip:2'), 'tag:9');
  assert.equal(litBadge([{ id: 'shop', key: 'shop' }], 'gone'), 'shop');
});

test('every red badge is quiet unless it is the lit one, on the phone cockpit only; nothing is hidden', () => {
  const rules = LANE_P_CSS.trim().split('\n').filter((l) => l.includes('{'));
  for (const line of rules) for (const sel of line.slice(0, line.indexOf('{')).split(',')) if (sel.trim()) assert.match(sel.trim(), /^html\[data-phone-cockpit\]/, sel);
  for (const quiet of ['.ck-tag.ready:not([data-ck-lit]) > .ck-badge', '#ps-more:not([data-ck-lit])', '#ck-pills .dk-chip:not([data-ck-lit]) .dk-ready',
    '#ck-pills .dk-chip.ck-ready:not([data-ck-lit])::before', '#ck-shop:not([data-ck-lit]) .ck-shop-dot', '#audio-toggle.ck-fold-dot:not([data-ck-lit])::after', '.ck-new:not([data-ck-lit])']) {
    assert.ok(LANE_P_CSS.includes(quiet), quiet);
  }
  assert.doesNotMatch(LANE_P_CSS, /display:\s*none|visibility:\s*hidden|pointer-events/, 'a quiet badge stays a mark, and nothing it sits on stops working');
  assert.match(LANE_P_CSS, /transition: background-color 320ms ease, box-shadow 320ms ease;/, 'a fade in and out, gentle-safe');
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /const seenChips = badgeRead\(\);/);
  assert.match(ck, /paintBadges\(seenChips\);/);
  assert.match(ck, /if \(el !== litEl\) \{ litEl\?\.removeAttribute\('data-ck-lit'\); if \(el\) el\.setAttribute\('data-ck-lit', ''\); litEl = el; \}/, 'one element at most wears it');
});

test('the copies of the main button sit back at half strength, on the phone only, and still press', () => {
  assert.equal(COPY_BACK_OPACITY, 0.5);
  assert.match(LANE_P_CSS, /html\[data-phone-cockpit\] \[data-stray\] \{ opacity: 0\.5; \}/);
  assert.match(src('../ui/unlocks/basics.js'), /if \(ctx\.button\.pressFrom\?\.\(ev\) > 0\) pressAt = 0;/, 'a copy press still pays through the main button');
});

/* WCAG 2 contrast of srgb colours */
const hex = (h) => [1, 3, 5].map((i) => parseInt(h.slice(i, i + 2), 16));
const mix = (x, y, t) => x.map((v, i) => v * (1 - t) + y[i] * t);   // color-mix(in srgb, x (1-t), y t)
const lin = (v) => { v /= 255; return v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4; };
const lum = (c) => 0.2126 * lin(c[0]) + 0.7152 * lin(c[1]) + 0.0722 * lin(c[2]);
const ratio = (a, b) => { const x = lum(a), y = lum(b); return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05); };

test('the counter card: solid, over the fire and under the digits, with no blur on the count', () => {
  assert.match(COUNTER_CARD_CSS, /#counter\[data-score-heat\]::after \{\s*content:'';position:absolute;z-index:-1;/);
  assert.match(COUNTER_CARD_CSS, /#counter\[data-score-heat\] > \.score-heat-art \{ z-index:-2; \}/, 'the fire under the card');
  assert.match(COUNTER_CARD_CSS, /background:color-mix\(in srgb,#140f1c 86%,var\(--niche,#6b5cff\)\);/);
  assert.match(COUNTER_CARD_CSS, /#counter\[data-score-heat\] \{ filter:none; \}/);
  const heat = src('../ui/unlocks/basics/score-heat.js');
  assert.match(heat, /#counter\[data-score-heat\] > :is\(#count,#fz-roll,#cur\) \{\s*position:relative;z-index:1;/, 'the digits over both; a plain word (Vague Counter) paints over negative z too');
  assert.match(heat, /isolation:isolate/, 'the negative z stays inside the counter');
  assert.match(heat, /\$\{COUNTER_CARD_CSS\}\s*`\);/, 'the card rules come after the heat rules they refine');
});

test('the counter reads at 4.5 to 1 or better in every theme pair, at the ink tint\'s full strength', () => {
  const ids = Object.keys(THEME_PALETTES);
  assert.equal(ids.length, 8);
  let worst = Infinity;
  for (const a of ids) for (const b of ids) {
    const A = hex(THEME_PALETTES[a].a), B = hex(THEME_PALETTES[b].a);
    const card = mix(hex('#140f1c'), A, 0.14);
    for (const tint of [0, 0.25, 0.5, 0.75, 1]) for (const strength of [0, 0.43, 0.77]) {   // paintScoreInk: 43 + 34 * glint at full charge
      const dye = mix(B, A, tint);
      const fill = mix(hex('#fffbef'), mix(hex('#fffbef'), dye, strength), 0.5);
      worst = Math.min(worst, ratio(fill, card));
    }
    worst = Math.min(worst, ratio(mix(B, hex('#fff4e8'), 0.62), card));   // the currency word
  }
  assert.ok(worst >= 4.5, `worst ${worst.toFixed(2)}`);
});
