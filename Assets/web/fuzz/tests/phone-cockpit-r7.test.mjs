// Round seven (the owner after round six on his iPhone): Scrolling Thoughts gets a slim row of its own on the phone
// cockpit, and a stacking power-up shows how many the player owns on its strip tile.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { layoutFor, fitWhole, TICKER_ROW_H, TICKER_ROW_GAP } from '../ui/cockpit-rules.js';
import { upCount } from '../ui/phone-ups.js';
import { BY_ID } from '../data/items.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');

test('Scrolling Thoughts has its own row once owned, and the props stay whole under it in late run R', () => {
  assert.equal(TICKER_ROW_H, 20);
  const css = src('../ui/cockpit.js');
  assert.match(css, /html body\.phone-cockpit #l-ticker:not\(\.on\) \{ position: absolute !important; height: 0 !important;/, 'hidden only until it is owned');
  assert.match(css, /#stage > #l-ticker\.on \{ visibility: visible !important; position: absolute !important; top: var\(--ps-ctl-h, 56px\) !important;/);
  assert.match(css, /#stage\[data-ticker\] \{ padding-top: calc\(var\(--ps-ctl-h, 52px\) \+ \$\{TICKER_ROW_H \+ TICKER_ROW_GAP\}px\) !important; \}/);
  assert.match(src('../ui/unlocks/basics/trunk.js'), /classList\.add\('on'\);[^\n]*\n[\s\S]{0,400}host\.setAttribute\('data-ticker', ''\)/, 'the strip marks its stage when it turns on');
  // run R's counter block ends at y 154 without the row; the row pushes it by its height and gap
  for (const hud of [154 + TICKER_ROW_H + TICKER_ROW_GAP, TICKER_ROW_H + TICKER_ROW_GAP + 121]) {
    const r = layoutFor({ W: 428, H: 781, hud }).rects;
    const radio = fitWhole(r.L1, 110, 110 / 0.82, { minW: 110 }), race = fitWhole(r.R1, 110, 110 / 1.18, { minW: 110 });
    assert.ok(r.L1.h >= 134 && radio.w >= 110, `radio whole at hud ${hud}: L1 ${r.L1.h} tall, drawn ${radio.w} wide`);
    assert.ok(r.R1.h >= 93 && race.w >= 110, `race whole at hud ${hud}`);
  }
});

test('a stacking power-up shows x2 and up on its strip tile; a single copy or a plain item shows nothing', () => {
  const stray = BY_ID.stray;
  assert.ok(stray.grow, 'the Bouncing Button grows');
  assert.equal(upCount(stray, { owned: { stray: 1 } }), null, 'one owned: the shop\'s own + is enough');
  assert.deepEqual(upCount(stray, { owned: { stray: 3 } }), { text: 'x3', label: 'You have 3' });
  assert.equal(upCount(BY_ID.rounded, { owned: { rounded: 1 } }), null);
  assert.equal(upCount(undefined, { owned: {} }), null);
  const ups = src('../ui/phone-ups.js');
  assert.match(ups, /#ck-ups > \.row \.rep-badge\.ck-count { top: 1px; left: 1px; right: auto; bottom: auto;/, 'small, on the tile\'s top left corner, off the icon');
  assert.match(ups, /#ck-ups > \.row \.rep-ico > \.rep-badge { top: 1px; right: 1px; bottom: auto; left: auto;/, 'the shop\'s + on the tile\'s top right corner');
  assert.match(ups, /paintCount\(c\.el, p\.ghost \? null : count\(p\.key\)\)/, 'a Next up ghost shows no count');
  assert.match(src('../ui/app.js'), /count: \(key\) => upCount\(BY_ID\[key\], engine\.run\)/);
});

import { pinchRelease, FREE_SNAP, freeSizes, stickUps, UPS_MAX, counts } from '../ui/cockpit-rules.js';
import { upsHeld } from '../ui/phone-ups.js';
import { FREE_DRAG_SLOP, TOUCH_HOLD_SLOP } from '../ui/dock.js';

test('a pinch let go lands in its slot, big, or free at the width it was left (three bands)', () => {
  assert.equal(FREE_SNAP, 0.1);
  const base = { startW: 124, restW: 124, bigW: 404 };
  assert.deepEqual(pinchRelease({ ...base, endW: 124 }), { to: 'rest' });
  assert.deepEqual(pinchRelease({ ...base, endW: 136 }), { to: 'rest' }, 'within 10 % of rest: back into its slot');
  assert.deepEqual(pinchRelease({ ...base, endW: 137 }), { to: 'free', w: 137 });
  assert.deepEqual(pinchRelease({ ...base, endW: 250 }), { to: 'free', w: 250 });
  assert.deepEqual(pinchRelease({ ...base, endW: 363 }), { to: 'free', w: 363 });
  assert.deepEqual(pinchRelease({ ...base, endW: 364 }), { to: 'big' }, 'within 10 % of big: big as today');
  assert.deepEqual(pinchRelease({ ...base, endW: 420 }), { to: 'big' }, 'past big on the rubber band');
  // from a free size or from big, the same bands
  assert.deepEqual(pinchRelease({ startW: 250, restW: 124, bigW: 404, endW: 120 }), { to: 'rest' });
  assert.deepEqual(pinchRelease({ startW: 404, restW: 124, bigW: 404, endW: 200 }), { to: 'free', w: 200 });
  // a flick still throws it all the way
  assert.deepEqual(pinchRelease({ ...base, endW: 150, velocity: 2 }), { to: 'big' });
  assert.deepEqual(pinchRelease({ startW: 250, restW: 124, bigW: 404, endW: 230, velocity: -2 }), { to: 'rest' });
  assert.ok(freeSizes('alive') && freeSizes('passive') && !freeSizes('timed') && !freeSizes('skill'), 'timed and skill toys keep their snap');
  assert.ok(counts('alive', 'free') && !counts('passive', 'free'), 'a free-sized prop still counts as the prop it is');
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /if \(s\.ck\.freeW > 0 && freeSizes\(s\.ckKind\)\) return 'free';/);
  assert.match(ck, /PROP_Z_MAX = 50, FREE_Z = '55'/, 'above the props, under the glass');
  assert.match(ck, /s\.ck\.pos = \{\}; s\.ck\.freeW = 0;/, 'Tidy resets it');
  assert.match(ck, /freeW: Number\(saved\.free\) > 0 \? Number\(saved\.free\) : 0/, 'kept with the phone layout');
});

test('a passive thing moves on a plain drag of 8 px, no hold; the rest keep the hold', () => {
  assert.equal(FREE_DRAG_SLOP, 8);
  assert.ok(FREE_DRAG_SLOP < TOUCH_HOLD_SLOP);
  const dk = src('../ui/dock.js');
  assert.match(dk, /d\.free = kind === 'object' && d\.touch && !!cockpit\?\.freeDrag\?\.\(s\) && !scrollContainer\(d\.from, s\.root\);/);
  assert.match(dk, /if \(d\.touch && !free\) \{/);
  // feedback round 1, item 12: every kind on the glass (tests/phone-glass-gesture.test.mjs)
  assert.match(src('../ui/cockpit.js'), /freeDrag: \(s\) => managed\(s\) && !!s\.ck && !s\.ck\.docked && \(!openS \|\| openS === s\),/);
});

test('the power-up strip is sticky: a shown tile stays until it is bought or retired', () => {
  const t = (key, buyable, ghost = false) => ({ key, buyable, ghost });
  let st = stickUps(null, [t('a', true), t('b', true), t('c', false), t('d', false)]);
  assert.deepEqual(st.keys, ['a', 'b', 'c'], 'first fill: buyable, then the one coming');
  assert.equal(st.coming, 'c');
  // affordability drops: a and b stay, in place, as not affordable
  st = stickUps(st, [t('a', false), t('b', false), t('c', false), t('d', false)]);
  assert.deepEqual(st.keys, ['a', 'b', 'c']);
  assert.deepEqual(st.added, []);
  // a buy frees a's place: the gap closes, the next buyable in shop order takes a place before the coming tile
  st = stickUps(st, [t('b', false), t('c', false), t('d', true), t('e', true)]);
  assert.deepEqual(st.keys, ['b', 'd', 'e', 'c']);
  assert.deepEqual(st.added, ['d', 'e']);
  // the coming tile turns buyable: it stays where it is, a normal tile, and a new coming one joins when there is room
  st = stickUps(st, [t('b', false), t('c', true), t('d', true), t('e', true), t('f', false)]);
  assert.deepEqual(st.keys, ['b', 'd', 'e', 'c', 'f']);
  assert.equal(st.coming, 'f');
  // a stacking item bought: its row stays (with its next price), so its tile does
  st = stickUps(st, [t('b', false), t('c', false), t('d', false), t('e', true), t('f', false), t('g', true)]);
  assert.deepEqual(st.keys, ['b', 'd', 'e', 'c', 'f'], 'five at most, nothing jumps');
  // retired by a fork: the place frees
  st = stickUps(st, [t('c', false), t('d', false), t('e', true), t('f', false), t('g', true)]);
  assert.deepEqual(st.keys, ['d', 'e', 'c', 'g', 'f'], 'the freed place goes to the next buyable, before the coming tile');
  assert.equal(stickUps(null, [t('g1', false, true), t('a', true)]).keys.join(), 'a,g1', 'a Next up ghost as the coming one');
  assert.ok(UPS_MAX === 5);
});

test('the shown set survives a reload of the same run, never a new run, and lives with the phone layouts', () => {
  const saved = { keys: ['a', 'b'], coming: 'b', seed: 7, buys: 12 };
  assert.deepEqual(upsHeld(saved, { seed: 7, buys: 12 }), { keys: ['a', 'b'], coming: 'b' });
  assert.deepEqual(upsHeld(saved, { seed: 7, buys: 15 }), { keys: ['a', 'b'], coming: 'b' });
  assert.equal(upsHeld(saved, { seed: 8, buys: 15 }), null, 'another run');
  assert.equal(upsHeld(saved, { seed: 7, buys: 2 }), null, 'a new run on the same seed');
  assert.equal(upsHeld(null, { seed: 7 }), null);
  // lane S (2026-12-01): the strip is not started on the cockpit any more (the Shop sheet holds the tiles, ui/phone-shop.js); its rules stay pinned here
  const ups = src('../ui/phone-ups.js');
  assert.match(ups, /const live = !!shop && !shop\.hidden && info\.length > 0;/, 'a reload before the rows are built keeps what it held');
  assert.match(ups, /stickUps\(held, info, UPS_MAX\)/);
});

import { PILE_SOURCES } from '../ui/pile.js';

test('the golden button flies free of the pile, whole: never queued, never held by the live budget', () => {
  assert.ok(!PILE_SOURCES.some((s) => s.sel.includes('fz-gold')), 'not in the pile (display:none while it waited, its trail flying on)');
  assert.match(src('../ui/unlocks/basics/gold-fx.js'), /b\.setAttribute\('data-seat-free', ''\);/);
  assert.match(src('../ui/live-budget.js'), /!a\.effect\.target\.closest\?\.\(`\[\$\{SEAT_FREE\}\]`\)/, 'a loop inside a seat-free thing is never held');
});

test('a touch drag survives the hand-over of capture from the part it landed on to the casing', () => {
  assert.match(src('../ui/dock.js'), /if \(event === 'lostpointercapture' && s\.gesture && ev\.target !== s\.gesture\.target\) return;/);
});

test('flying copies pass under the strip, the counter and its meter lines (z order on the cockpit)', () => {
  const css = src('../styles.css');
  assert.match(css, /#l-floaters \{ z-index: 20; \}/, 'the copies fly in #l-floaters');
  assert.match(src('../ui/phone-shell.js'), /html\[data-phone-shell\] #stage \{ z-index: 64; \}/, 'counter and meter lines sit in #stage');
  assert.match(src('../ui/phone-ups.js'), /#ck-ups \{ position: absolute; z-index: 66;/, 'the strip');
});

import { drivesOpacity, sweepFree } from '../ui/loop-sweep.js';

test('the heat sweep never freezes a loop in a dark frame of its own opacity, nor the golden button', () => {
  const anim = (frames) => ({ effect: { getKeyframes: () => frames, getTiming: () => ({ iterations: Infinity }) } });
  assert.ok(drivesOpacity(anim([{ opacity: 1 }, { opacity: 0 }])), 'a line boil layer is judged by its box only');
  assert.ok(!drivesOpacity(anim([{ transform: 'none' }, { transform: 'scale(1.1)' }])));
  assert.ok(!drivesOpacity(null));
  const inGold = { closest: (sel) => (sel === '[data-seat-free]' ? {} : null) };
  assert.ok(sweepFree(inGold) && !sweepFree({ closest: () => null }) && !sweepFree(null));
  assert.match(src('../ui/loop-sweep.js'), /return s\.visibility !== 'hidden' && \(s\.opacity !== '0' \|\| drivesOpacity\(a\)\);/);
});
