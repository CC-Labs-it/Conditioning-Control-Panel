// Lane S of the T&C phone beta layout fix round (2026-12-01, handoff-1130/tc-playtest/FIX-BRIEF.md calls 2, 3 and the
// upgrade-row part of 4): the Shop button opens the upgrades, the band under the counter is the deck (ads, passive cards,
// two leaning toy tags), toys open away from the main button, anything resting on the button drifts off it slowly, and
// the Shop sheet's tiles never move. Phone cockpit only: the desktop never meets any of it.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { layoutFor, tagHome, TAG, DRIFT_MS, DRIFT_REST_MS, DRIFT_GAP, DECK_TILT, DECK_TAGS, deckRect, deckParts, deckTagHome, deckTilt, openBand,
  bigCardPlace, driftTarget, driftAt, driftMay, shopOrder, awayScale, awayNext, emiHome, buttonTop, tweenFrom } from '../ui/cockpit-rules.js';
import { SHOP_TABS, shopTabFor, shopButtonState, SHOP_SHEET_CSS } from '../ui/phone-shell.js';
import { tileWord, SHOP_GRID_CSS, SHOP_GRID_SOURCES } from '../ui/phone-shop.js';
import { LANE_S_CSS } from '../ui/cockpit.js';
import { BY_ID } from '../data/items.js';

const src = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
const SIZES = [[390, 844], [375, 667], [360, 780], [430, 932], [428, 781]];
const inside = (a, b) => a.x >= b.x && a.y >= b.y && a.x + a.w <= b.x + b.w && a.y + a.h <= b.y + b.h;
const clear = (a, b) => a.x + a.w <= b.x || b.x + b.w <= a.x || a.y + a.h <= b.y || b.y + b.h <= a.y;

test('the deck is the band under the counter: above the slots, its tags at its ends, its centre between them', () => {
  for (const [W, H] of SIZES) for (const hud of [0, 150, 190]) {
    const lay = layoutFor({ W, H, hud }), p = deckParts(lay), d = deckRect(lay);
    assert.equal(d.y, lay.rects.ups.y, 'it starts where the power-up strip stood');
    assert.ok(d.y + d.h <= Math.min(lay.rects.L1.y, lay.rects.C1.y, lay.rects.R1.y), `${W}x${H} hud ${hud}: above the top slots`);
    assert.ok(d.h >= TAG, 'a tag fits in its height');
    for (const k of ['left', 'right', 'center']) assert.ok(inside(p[k], d), `${k} inside the deck`);
    assert.ok(clear(p.left, p.center) && clear(p.right, p.center), 'the tags never sit on the centre');
    assert.ok(clear(d, lay.rects.main), 'nowhere near the main button');
  }
});

test('two toy tags live in the deck, leaning left and right like stickers; the others keep their homes', () => {
  assert.equal(DECK_TAGS, 2);
  const lay = layoutFor({ W: 390, H: 844 }), p = deckParts(lay);
  assert.deepEqual(deckTagHome(0, lay), p.left);
  assert.deepEqual(deckTagHome(1, lay), p.right);
  for (const i of [2, 3, 4, 5, 9]) assert.deepEqual(deckTagHome(i, lay), tagHome(i, lay));
  assert.equal(deckTilt(0), 'l'); assert.equal(deckTilt(1), 'r'); assert.equal(deckTilt(2), '');
  assert.ok(DECK_TILT.l < 0 && DECK_TILT.r > 0 && Math.abs(DECK_TILT.l) <= 12 && DECK_TILT.r <= 12, 'a lean, not a spin');
  assert.match(LANE_S_CSS, /\.dk\[data-ck-lean=l\] > \.ck-tag \{ rotate: \$\{DECK_TILT\.l\}deg; \}|\.dk\[data-ck-lean=l\] > \.ck-tag \{ rotate: -?\d+deg; \}/);
});

test('an opened toy stands between the deck and the main button; a big card shows from the deck down, never on the button', () => {
  for (const [W, H] of SIZES) {
    const lay = layoutFor({ W, H }), band = openBand(lay), main = lay.rects.main;
    assert.ok(band.bottom < main.y && band.top >= deckRect(lay).y, `${W}x${H}`);
    for (const [w, h] of [[284, 190], [300, 420], [900, 300]]) {
      const c = bigCardPlace(lay, w, h, { W });
      assert.equal(c.y, deckRect(lay).y);
      assert.ok(c.y + h * c.k <= main.y - 8 + 0.5, `card ${w}x${h} ends above the button at ${W}x${H}`);
      assert.ok(c.x >= 0 && c.x + w * c.k <= W, 'whole across');
    }
  }
  assert.match(src('../ui/cockpit.js'), /const \{ top, bottom \} = openBand\(lay, 14, mainY\(\)\);   \/\/ lane S \(call 3\)/, 'the opened toy uses the band');
});

test('a toy drawn taller than its band is drawn smaller, about its centre, never under half', () => {
  const f = { x: 10, y: 20, w: 200, h: 300, k: 1 };
  assert.equal(awayScale(f, 0), f); assert.equal(awayScale(f, 1), f);
  assert.deepEqual(awayScale(f, 0.5), { x: 60, y: 95, w: 100, h: 150, k: 0.5 });
  assert.equal(awayNext(0, 300, 320), null, 'it fits');
  const a = awayNext(0, 400, 300);
  assert.ok(a > 0.7 && a < 0.75, String(a));
  assert.equal(awayNext(0, 2000, 300), 0.5, 'never under half');
  assert.equal(awayNext(0.5, 2000, 300), null, 'already at the floor');
  // the smaller draw is learned once per toy and layout: a toy folded and opened again opens at that size at once (the
  // audit caught the wheel's credit line on the button for the second it took to learn it), and a new layout relearns it
  const ck = src('../ui/cockpit.js');
  assert.doesNotMatch(ck, /s\.ckOpen = false; s\.ckAway = 0;/);
  assert.match(ck, /if \(changed\) \{ for \(const s of list\) \{ s\.ckAway = 0; paint\(s\); \}/);
  assert.match(ck, /if \(opens && s\.ckAwayDue\) \{ s\.ckAwayDue = false; layout\(s, st\); \}/, 'the first open learns it before its tween');
});

test('the drift: off the main button the shortest way, over 4 to 5 s, never under a finger, never off the screen', () => {
  assert.ok(DRIFT_MS >= 4000 && DRIFT_MS <= 5000, 'the owner asked for 4 to 5 s');
  assert.ok(DRIFT_REST_MS >= 500, 'a release is never followed by a move at once');
  const btn = { x: 120, y: 500, w: 150, h: 150 }, opts = { W: 390, top: 130, bottom: 780 };
  assert.equal(driftTarget({ x: 10, y: 500, w: 60, h: 60 }, btn, opts), null, 'clear of it: stays');
  assert.deepEqual(driftTarget({ x: 100, y: 520, w: 60, h: 60 }, btn, opts), { x: 120 - DRIFT_GAP - 60, y: 520 }, 'mostly left of it: goes left');
  assert.deepEqual(driftTarget({ x: 240, y: 560, w: 60, h: 60 }, btn, opts), { x: 270 + DRIFT_GAP, y: 560 }, 'mostly right: goes right');
  assert.deepEqual(driftTarget({ x: 150, y: 470, w: 80, h: 40 }, btn, opts), { x: 150, y: 500 - DRIFT_GAP - 40 }, 'on its top edge: goes up');
  const wide = driftTarget({ x: 20, y: 520, w: 350, h: 100 }, btn, opts);
  assert.ok(wide.y + 100 <= btn.y - DRIFT_GAP + 0.5 && wide.x >= 0 && wide.x + 350 <= 390, 'too wide for the sides: up, whole on the screen');
  assert.ok(driftTarget({ x: 120 + 150 + 1, y: 500, w: 40, h: 40 }, btn, opts), 'touching counts');
  // eased, from 0 to 1, slow at both ends
  assert.equal(driftAt(0, 0), 0); assert.equal(driftAt(DRIFT_MS, 0), 1); assert.equal(driftAt(DRIFT_MS / 2, 0), 0.5);
  assert.ok(driftAt(DRIFT_MS * 0.1, 0) < 0.1, 'no snap at the start');
  // the most it moves in a 200 ms step: a finger never chases it
  const step = Math.max(...Array.from({ length: 23 }, (_, i) => driftAt((i + 1) * 200, 0) - driftAt(i * 200, 0)));
  assert.ok(step < 0.1, String(step));
  assert.equal(driftMay({ finger: true, touched: 0, now: 1e6 }), false, 'a finger on it');
  assert.equal(driftMay({ held: true, touched: 0, now: 1e6 }), false, 'held or pinched');
  assert.equal(driftMay({ touched: 1000, now: 1000 + DRIFT_REST_MS - 1 }), false, 'just let go');
  assert.equal(driftMay({ touched: 1000, now: 1000 + DRIFT_REST_MS }), true);
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /r\.animate\?\.\(\[\{ translate: `\$\{-dx\}px \$\{-dy\}px` \}, \{ translate: '0px 0px' \}\], \{ duration: DRIFT_MS/, 'translate only: a tween or drag on the transform is untouched');
  assert.match(ck, /if \(s\?\.ckDrift\) driftStop\(s\);/, 'a finger landing stops it where it is');
});

test('the Shop sheet: tiles keep their places, a new one joins at the end, a bought one leaves a hole until it shuts', () => {
  let o = shopOrder([], ['a', 'b', 'c']);
  assert.deepEqual(o, ['a', 'b', 'c'], 'first fill in shop order');
  o = shopOrder(o, ['a', 'x', 'b', 'c'], { open: true });
  assert.deepEqual(o, ['a', 'b', 'c', 'x'], 'a tile the shop slots in early still joins at the end');
  o = shopOrder(o, ['a', 'c', 'x'], { open: true });
  assert.deepEqual(o, ['a', '', 'c', 'x'], 'bought while open: a hole, so c and x stay put');
  o = shopOrder(o, ['a', 'c', 'x', 'y'], { open: true });
  assert.deepEqual(o, ['a', '', 'c', 'x', 'y'], 'never fills a hole: new ones go last');
  o = shopOrder(o, ['a', 'c', 'y'], { open: true });
  assert.deepEqual(o, ['a', '', 'c', '', 'y']);
  o = shopOrder(o, ['a', 'c'], { open: true });
  assert.deepEqual(o, ['a', '', 'c'], 'holes at the end are dropped (nothing after them moves)');
  o = shopOrder(o, ['a', 'c'], { open: false });
  assert.deepEqual(o, ['a', 'c'], 'shut: the holes close');
  assert.deepEqual(shopOrder(['a', 'b'], ['b', 'a']), ['a', 'b'], 'the shop reordering never moves a tile');
  assert.deepEqual(shopOrder(['a', 'b'], []), [], 'an empty shop');
});

test('the Shop button opens the tiles; the looks are their own tab; the button stands and wears its dot for either', () => {
  assert.deepEqual(SHOP_TABS.map((t) => t.label), ['Shop', 'Looks'], 'the one new word is "Looks"');
  assert.equal(shopTabFor({ ups: true, looks: true }), 'ups');
  assert.equal(shopTabFor({ ups: false, looks: true }), 'looks');
  assert.equal(shopTabFor({}), 'ups');
  assert.deepEqual(shopButtonState({ ups: 0, looks: false }), { exists: false, dot: false });
  assert.deepEqual(shopButtonState({ ups: 3, buyable: 0 }), { exists: true, dot: false });
  assert.deepEqual(shopButtonState({ ups: 3, buyable: 1 }), { exists: true, dot: true });
  assert.deepEqual(shopButtonState({ looks: true, looksDot: true }), { exists: true, dot: true });
  // the bottom sheet rests on the strip and the counter stays in view above it
  assert.match(SHOP_SHEET_CSS, /html\[data-phone-cockpit\]\[data-phone-sheet=shop\] #phone-sheet \{ top: auto; bottom: var\(--ps-bottom, 60px\); max-height: calc\(100% - var\(--ps-top, 140px\) - var\(--ps-bottom, 60px\)\);/);
  assert.match(SHOP_SHEET_CSS, /\.ps-tabs button \{ min-height: 44px;/);
});

test('each tile wears its item name, the name the shop already gives it, at 12 px or more', () => {
  assert.equal(tileWord({ name: '  Bouncing   Button ' }), 'Bouncing Button');
  assert.equal(tileWord({ name: '', label: 'Locked' }), 'Locked');
  assert.ok(BY_ID.stray.name, 'the names come from data/items.js');
  assert.match(src('../ui/phone-shop.js'), /src\.querySelector\('\.body > b'\)/, 'read off the tile (ui/shop.js puts brandText(item.name) there)');
  const sizes = [...SHOP_GRID_CSS.matchAll(/font(?:-size)?:[^;]*?(\d+(?:\.\d+)?)px/g)].map((m) => Number(m[1]));
  assert.ok(sizes.length && sizes.every((n) => n >= 12), `no text under 12 px: ${sizes}`);
  assert.match(SHOP_GRID_CSS, /#ck-shopgrid > \.row \{ width: 100%; height: auto; min-height: 96px;/, 'a big target');
  assert.ok(SHOP_GRID_SOURCES.includes('#rows > #locked-tile'), 'the small edition\'s locked tile is in the sheet too');
});

test('phone cockpit only: every new rule is scoped to it, and the desktop starts none of it', () => {
  const sel = (css) => css.split('}').map((r) => r.split('{')[0].trim()).filter(Boolean).filter((s) => !s.startsWith('@') && !s.startsWith('/*') && !/^\d+%$|^from$|^to$/.test(s));
  for (const s of sel(SHOP_SHEET_CSS)) assert.match(s, /html\[data-phone-cockpit\]|^#phone-sheet /, s);   // #phone-sheet exists only on the phone shell
  for (const s of sel(LANE_S_CSS)) assert.match(s, /body\.phone-cockpit|^#ck-deck/, s);
  for (const s of sel(SHOP_GRID_CSS.replace(/\/\*[\s\S]*?\*\//g, ''))) assert.match(s, /#ck-shopgrid/, s);
  const app = src('../ui/app.js');
  assert.match(app, /if \(cockpit\) ui\.ups = startShopGrid\(/, 'started only with the cockpit');
  assert.doesNotMatch(app, /startUps\(/, 'the strip under the counter is not started');
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /popupRect: \(\) => deckParts\(lay\)\.center,/, 'the pile\'s slot is the deck');
  assert.match(ck, /const spot = deckParts\(lay\)\.center;   \/\/ lane S: the ads stand in the deck/, 'so are the ads');
  assert.match(ck, /mark\(el, 'data-ck-ban-off', i !== on \|\| deckBusy \? '' : null\);/, 'and they take turns with a small card');
  assert.match(src('../ui/unlocks/basics/side.js'), /rect\('#ck-ups'\) \|\| rect\('#ck-deck'\)/, 'a Mystery Box lands under the deck');
});

test('EMI rests beside the main button, never on it, and clear of the tags and the deck', () => {
  for (const [W, H] of SIZES) {
    const lay = layoutFor({ W, H }), at = emiHome(lay, 46), box = { ...at, w: 46, h: 46 };
    assert.ok(clear(box, lay.rects.main), `${W}x${H}: off the main button zone`);
    for (const i of [2, 3, 4]) assert.ok(clear(box, deckTagHome(i, lay)), `${W}x${H}: clear of tag home ${i}`);
    assert.ok(box.x >= 0 && box.y + 46 <= lay.rects.strip.y, 'on the screen, above the strip');
  }
  assert.match(src('../ui/cockpit.js'), /const emiAt = \(\) => emiHome\(lay, EMI_PHONE_SIZE\);/);
});

test('a heated main button that grows past its zone pushes the bands up with it; a pulse or a squish never does', () => {
  for (const [W, H] of SIZES) {
    const lay = layoutFor({ W, H }), z = lay.rects.main.y;
    assert.equal(buttonTop(lay, []), z, 'no reading yet: the zone top');
    assert.equal(buttonTop(lay, [z + 20, z + 18, z + 22]), z, 'a squished button never lowers it under the zone');
    assert.equal(buttonTop(lay, [z - 40, z - 40, z - 40]), z - 40, 'a grown button that stays grown raises it');
    assert.equal(buttonTop(lay, [z, z - 40, z]), z, 'one pulse reading counts for nothing');
    const grown = z - 40, band = openBand(lay, 14, grown);
    assert.equal(band.bottom, grown - 14, 'an opened toy stops above the button as drawn');
    const card = bigCardPlace(lay, 288, 330, { W, mainY: grown });
    assert.ok(card.y + 330 * card.k <= grown - 8 + 0.5, `${W}x${H}: a tall card is drawn smaller to stay off the grown button`);
  }
  const ck = src('../ui/cockpit.js');
  assert.match(ck, /btnSeen = \[\.\.\.btnSeen, b\.top\]\.slice\(-3\)/, 'the slow tick reads the drawn top with its other reads');
  assert.match(ck, /bigCardPlace\(lay, w, h, \{ W: win\.innerWidth, mainY: mainY\(\) \}\)/);
  assert.match(ck, /const awayBottom = \(st\) => \(st === 'open' \|\| st === 'grown' \? mainY\(\) - 6/);
  // a saved or dragged spot never lays an opened toy on the button (audit: the wheel opened there and snapped up later)
  assert.match(ck, /const floor = st === 'open' \|\| st === 'grown' \? awayBottom\(st\) - m : lay\.rects\.strip\.y;/);
});

test('a toy opens from its tag lifted above the main button, so no frame of the open sweeps across it', () => {
  for (const [W, H] of SIZES) {
    const lay = layoutFor({ W, H }), floor = lay.rects.main.y - 6;
    for (let i = 0; i < 5; i++) {
      const c = tagHome(i, lay), tag = { x: c.x, y: c.y, w: c.w, h: c.h };
      const from = tweenFrom(tag, floor);
      assert.ok(from.y + from.h <= floor, `${W}x${H} tag ${i}: the tween starts above the button`);
      assert.equal(from.x, tag.x, 'same column as its tag');
      if (tag.y + tag.h <= floor) assert.equal(from, tag, 'a tag already above the button is where it starts');
    }
  }
  assert.match(src('../ui/cockpit.js'), /const from = grows && \(st === 'open' \|\| st === 'grown'\) \? tweenFrom\(before, awayBottom\(st\)\) : before;/);
});

test('the drift is switched off (owner 2026-12-01): nothing moves off the main button by itself', async () => {
  const rules = await import('../ui/cockpit-rules.js');
  assert.equal(rules.DRIFT_ON, false);
  const ck = readFileSync(new URL('../ui/cockpit.js', import.meta.url), 'utf8');
  assert.match(ck, /const drift = DRIFT_ON \? driftRead\(\) : null;/);
  assert.match(ck, /if \(drift\) driftOff\(drift\);/);
});
