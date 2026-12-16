// The phone cockpit (2026-11-29, handoff-1129/tc-phone-cockpit/BRIEF.md): the slot table scaled to the real screen, a
// prop fitted whole, the best slot for each kind, the six limit and who docks, the timed toy's view, the queue of opened
// toys, the popup spot, and the page side never started off the phone.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { REF, LAYOUT, LIMIT, TAG, layoutFor, tagHome, fitWhole, pickSlot, admit, kindOf, counts, timedView, skillView,
  createOpenQueue, FOLD_MS, OPEN_BREATH_MS, popupPlace, toRef, fromRef, clampBox, PROP_SLOTS, HOMES, FRAME_SLOTS, TAG_ORDER } from '../ui/cockpit-rules.js';

const inside = (a, W, H) => a.x >= 0 && a.y >= 0 && a.x + a.w <= W && a.y + a.h <= H;
const overlap = (a, b) => a.x < b.x + b.w && a.x + a.w > b.x && a.y < b.y + b.h && a.y + a.h > b.y;

test('the reference layout is the mockup table, and nothing overlaps the main button', () => {
  const lay = layoutFor({ secondBanner: true });
  assert.deepEqual(Object.values(lay.rects.L1), [...LAYOUT.L1]);
  assert.deepEqual(Object.values(lay.rects.main), [...LAYOUT.main]);
  const main = lay.rects.main;
  for (const k of ['L1', 'L2', 'C1', 'R1', 'R2', 'BL', 'BR1', 'BR2', 'pop', 'ban1', 'ban2', 'strip', 'counter', 'ctl']) {
    assert.ok(!overlap(lay.rects[k], main), k + ' stays clear of the main button');
    assert.ok(inside(lay.rects[k], REF.W, REF.H), k + ' inside the screen');
  }
  for (const t of lay.tags) { assert.equal(t.w, TAG); assert.ok(!overlap(t, main), 'tags clear of the button'); }
  assert.ok(main.w * main.h > Math.max(...PROP_SLOTS.map((k) => lay.rects[k].w * lay.rects[k].h)), 'the main button zone is the biggest thing');
});

test('without the second banner the top slots start at 189, under the power-up strip, and grow', () => {
  const a = layoutFor({ secondBanner: true }), b = layoutFor({ secondBanner: false });
  for (const k of ['L1', 'C1', 'R1']) { assert.equal(b.rects[k].y, a.rects[k].y - 60); assert.equal(b.rects[k].h, a.rects[k].h + 60); }
  assert.deepEqual(a.rects.L2, b.rects.L2);
});

test('a counter block taller than the table pushes the banner down and both slot rows share the loss above the button', () => {
  const plain = layoutFor({ secondBanner: true }), a = layoutFor({ secondBanner: true, hud: 160 });
  assert.equal(a.rects.ups.y, 170, 'the power-up strip goes first, 10 px under the counter block');
  assert.equal(a.rects.ban2.y, 228);
  assert.equal(a.rects.L1.y, 288);
  const shrink = (k) => a.rects[k].h / plain.rects[k].h;
  assert.ok(Math.abs(shrink('L1') - shrink('L2')) < 0.03, 'both rows squeezed alike');
  assert.ok(shrink('C1') > 0.7, 'never crushed');
  for (const k of ['L2', 'R2', 'pop']) assert.ok(a.rects[k].y + a.rects[k].h <= a.rects.main.y, k + ' stays above the button');
  assert.ok(a.rects.L1.y + a.rects.L1.h <= a.rects.L2.y, 'rows never overlap');
  const b = layoutFor({ hud: 100 });
  assert.equal(b.rects.L1.y, 189, 'a short counter block changes nothing');
});

test('the layout scales to a real phone and keeps the safe areas', () => {
  const lay = layoutFor({ W: 390, H: 844, inset: { top: 47, bottom: 34 } });
  assert.ok(lay.rects.ctl.y >= 47, 'under the notch');
  assert.ok(lay.rects.strip.y + 52 <= 844 - 34 + 0.5, 'strip above the home bar');
  assert.equal(lay.rects.strip.h, 52 + 34);
  for (const k of Object.keys(lay.rects)) if (k !== 'strip') assert.ok(inside(lay.rects[k], 390, 844 - 34), k);
  const main = lay.rects.main;
  assert.ok(main.y + main.h <= lay.rects.ban1.y, 'main button above the bottom banner');
  assert.ok(main.y > 844 * 0.5, 'the button is low, in thumb reach');
});

test('spare tag homes past the five sit above the strip and never on the main button', () => {
  const lay = layoutFor();
  for (let i = 5; i < 14; i++) {
    const t = tagHome(i, lay);
    assert.ok(!overlap(t, lay.rects.main), 'tag ' + i);
    assert.ok(t.y + t.h <= lay.rects.strip.y, 'above the strip');
  }
});

test('a prop is fitted whole: never cropped, centred, grown to its minimum width when it still fits', () => {
  const slot = { x: 12, y: 191, w: 124, h: 150 };
  const f = fitWhole(slot, 220, 300);
  assert.ok(f.w <= slot.w && f.h <= slot.h);
  assert.equal(Math.round(f.k * 300), 150);
  assert.ok(f.x >= slot.x && f.x + f.w <= slot.x + slot.w);
  const wide = fitWhole(slot, 300, 100, { minW: 96 });
  assert.ok(wide.w >= 96 - 1 && wide.h <= slot.h);
  const tooTall = fitWhole({ x: 0, y: 0, w: 124, h: 50 }, 100, 200, { minW: 96 });
  assert.ok(tooTall.h <= 50, 'minW never crops the height');
});

test('a kind from the descriptor; no descriptor is an alive prop', () => {
  assert.equal(kindOf(null), 'alive');
  assert.equal(kindOf({}), 'alive');
  assert.equal(kindOf({ kind: 'nonsense' }), 'alive');
  for (const k of ['alive', 'timed', 'skill', 'passive']) assert.equal(kindOf({ kind: k }), k);
  assert.ok(counts('alive', 'prop') && counts('skill', 'small') && counts('skill', 'grown') && counts('timed', 'prop'));
  assert.ok(!counts('timed', 'tag') && !counts('timed', 'open') && !counts('passive', 'prop') && !counts('alive', 'docked'));
});

test('each kind takes its best free slot', () => {
  const all = new Set(['L1', 'L2', 'C1', 'R1', 'R2', 'BL', 'BR1', 'BR2']);
  assert.equal(pickSlot('passive', all), 'BR1');
  assert.equal(pickSlot('passive', new Set(['L1', 'L2'])), 'L2', 'a passive takes the last prop slot');
  assert.equal(pickSlot('skill', all), 'BL');
  assert.equal(pickSlot('alive', all), 'L1');
  assert.equal(pickSlot('alive', new Set(['BL', 'BR1'])), 'BL', 'the small slot is the last resort, never a passive spot');
  assert.equal(pickSlot('alive', new Set(['BR1', 'BR2'])), null);
  const rects = layoutFor({ secondBanner: true }).rects;
  assert.equal(pickSlot('alive', new Set(['C1', 'L1']), { rects, aspect: 0.6 }), 'L1', 'a tall prop goes where it shows biggest');
});

const on = (id, kind, slot, touched, state = 'prop') => ({ id, kind, slot, touched, state });

test('six interactive things at most: a seventh brought out docks the least recently touched one', () => {
  const items = [on('a', 'alive', 'L1', 5), on('b', 'alive', 'C1', 1), on('c', 'alive', 'R1', 9), on('d', 'alive', 'R2', 7), on('e', 'alive', 'L2', 3), on('f', 'skill', 'BL', 8, 'small')];
  const r = admit(items, { id: 'g', kind: 'alive' }, { force: true });
  assert.deepEqual(r.dock, ['b']);
  assert.equal(r.slot, 'C1', 'it takes the freed slot');
  assert.deepEqual(admit(items, { id: 'g', kind: 'alive' }), { strip: true }, 'a fresh purchase with no room waits in the strip');
});

test('tags and passive things never count toward the six, and passives are the first to give a slot up', () => {
  const items = [on('a', 'alive', 'L1', 5), on('b', 'alive', 'C1', 1), on('c', 'alive', 'R1', 9), on('d', 'passive', 'R2', 99), on('e', 'alive', 'L2', 3),
    on('t1', 'timed', null, 1, 'tag'), on('t2', 'timed', null, 1, 'tag'), on('p', 'passive', 'BR1', 1)];
  const r = admit(items, { id: 'g', kind: 'alive' });
  assert.equal(r.slot, 'BL', 'a free slot first');
  const full = [...items, on('s', 'skill', 'BL', 4, 'small')];
  const r2 = admit(full, { id: 'g', kind: 'alive' });
  assert.deepEqual(r2.dock, ['d'], 'the passive in a prop slot docks, even though it was touched last');
  assert.equal(r2.slot, 'R2');
  assert.deepEqual(admit(full, { id: 'q', kind: 'passive' }), { strip: true, dock: [] }, 'an unnamed passive starts in the strip');
  assert.equal(admit(full, { id: 'q', kind: 'passive' }, { force: true }).slot, 'BR2', 'its pill brings it to a passive spot');
});

test('the approved homes: named toys by owner, the podcast, three frames, the tag order', () => {
  assert.equal(admit([], { id: 'r', kind: 'alive', owner: 'lofi_radio' }).slot, 'L1');
  assert.equal(admit([], { id: 'r', kind: 'alive', owner: 'mini_race' }).slot, 'R1');
  assert.equal(admit([], { id: 'r', kind: 'skill', owner: 'mini_breakout' }).slot, 'R2');
  assert.equal(admit([], { id: 'r', kind: 'skill', owner: 'mini_deep' }).slot, 'BL');
  assert.equal(admit([], { id: 'p', kind: 'passive', role: 'podcast' }).slot, 'BR1');
  const frames = [];
  for (const want of FRAME_SLOTS) { const r = admit(frames, { id: want, kind: 'passive', role: 'frame' }); assert.equal(r.slot, want); frames.push({ ...on(want, 'passive', want, 1), role: 'frame' }); }
  assert.deepEqual(admit(frames, { id: 'f4', kind: 'passive', role: 'frame' }), { strip: true, dock: [] }, 'a fourth frame starts in the strip');
  const borrowed = [{ ...on('m', 'alive', 'L1', 1), home: null }];
  assert.deepEqual(admit(borrowed, { id: 'r', kind: 'alive', owner: 'lofi_radio' }), { slot: 'L1', dock: ['m'] }, 'a borrower gives the home back');
  const r = admit([], { id: 'm', kind: 'alive', owner: 'metronome' });
  assert.ok(!Object.values(HOMES).includes(r.slot), 'an unnamed thing leaves the homes free while others are free');
  const pushed = admit([{ ...on('f', 'passive', 'L2', 1), role: 'frame' }, on('a', 'alive', 'L1', 1), on('b', 'alive', 'C1', 1), on('c', 'alive', 'R1', 1), on('d', 'alive', 'R2', 1), on('e', 'skill', 'BL', 1, 'small')], { id: 'm', kind: 'alive' });
  assert.deepEqual(pushed, { slot: 'L2', dock: ['f'] }, 'an alive thing pushes a frame into the strip');
  assert.deepEqual([...TAG_ORDER], ['mini_slots', 'dispenser', 'toy_box', 'wheel', 'boxes']);
});

test('a passive never pushes an interactive thing off the screen', () => {
  const items = [on('a', 'alive', 'L1', 5), on('b', 'alive', 'C1', 1), on('c', 'alive', 'R1', 9), on('d', 'alive', 'R2', 2), on('e', 'alive', 'L2', 3),
    on('p1', 'passive', 'BR1', 1), on('p2', 'passive', 'BR2', 2), on('s', 'skill', 'BL', 4, 'small')];
  const r = admit(items, { id: 'q', kind: 'passive' }, { force: true });
  assert.deepEqual(r.dock, ['p1']);
  assert.deepEqual(admit(items, { id: 'q', kind: 'passive' }), { strip: true, dock: [] });
});

test('the timed toy: a tag while it recharges, opened when ready, a whole prop with Heads Up off', () => {
  assert.equal(timedView({ headsUp: true }), 'tag');
  assert.equal(timedView({ headsUp: true, open: true }), 'open');
  assert.equal(timedView({ headsUp: false, open: true }), 'prop');
  assert.equal(skillView({}), 'small');
  assert.equal(skillView({ grown: true }), 'grown');
});

test('one toy opened at a time; the others wait their turn in order, after a breath', () => {
  const q = createOpenQueue();
  q.ready('slots').ready('wheel').ready('slots');
  assert.deepEqual(q.line, ['slots', 'wheel'], 'never twice in the line');
  assert.equal(q.step(0).opened, 'slots');
  assert.equal(q.step(10).opened, null, 'never two at once');
  assert.ok(q.close('slots', 100));
  assert.equal(q.step(100 + OPEN_BREATH_MS - 1).opened, null, 'a breath first');
  assert.equal(q.step(100 + OPEN_BREATH_MS).opened, 'wheel');
});

test('an opened toy folds after about 8 seconds untouched; a touch keeps it open', () => {
  const q = createOpenQueue();
  q.ready('a'); q.step(0);
  q.touch('a', 5000);
  assert.equal(q.step(5000 + FOLD_MS - 1).closed, null);
  assert.equal(q.step(5000 + FOLD_MS).closed, 'a');
  assert.equal(q.open, null);
});

test('in "I open it" only a tap opens one, and a tap while another is open opens it now (toybox lane, 2026-11-30)', () => {
  const q = createOpenQueue();
  q.ready('a', false);
  assert.equal(q.step(0).opened, null, 'manual: nothing opens by itself');
  assert.equal(q.request('a', 0), true);
  assert.equal(q.open, 'a');
  q.ready('b'); q.ready('c');
  assert.equal(q.request('c', 1), true, 'the tapped one opens over the opened one');
  assert.equal(q.open, 'c');
  assert.deepEqual(q.line, ['b']);
  assert.equal(q.request('c', 2), false, 'the opened one tapped again opens nothing new');
  q.forget('b'); assert.deepEqual(q.line, []);
  q.ready('d'); q.clear(); assert.deepEqual(q.line, []);
});

test('the popup spot: scaled to fit, never unreadably small, never into the main button or off the sides', () => {
  const lay = layoutFor({ secondBanner: true }), spot = lay.rects.pop, main = lay.rects.main;
  const p = popupPlace(spot, 300, 200, { W: REF.W, floorY: main.y - 8 });
  // round five: the spot gave up 32 px to the power-up strip, so a 200 px tall card stops at 0.56 (it was 0.62)
  assert.ok(p.k >= 0.55 && p.k <= 1);
  assert.ok(p.x >= 12 && p.x + 300 * p.k <= REF.W - 12);
  assert.ok(p.y + 200 * p.k <= main.y - 8);
  const small = popupPlace(spot, 100, 80, { W: REF.W, floorY: main.y - 8 });
  assert.equal(small.k, 1, 'never grown');
});

test('phone positions live in reference px and come back on another screen; boxes stay on screen', () => {
  const a = layoutFor({ W: 390, H: 844 }), b = layoutFor({ W: 428, H: 926 });
  const ref = toRef([195, 400], a);
  const back = fromRef(ref, b);
  assert.ok(Math.abs(back[0] - 214) <= 1 && Math.abs(back[1] - 439) <= 2);
  assert.deepEqual(clampBox(-20, 900, 100, 50, { W: 390, top: 60, bottom: 800 }), [0, 750]);
});

test('LIMIT is six', () => assert.equal(LIMIT, 6));

test('the cockpit runs only on the phone: ui/app.js builds it inside the PHONE_SHELL switch', () => {
  const app = readFileSync(new URL('../ui/app.js', import.meta.url), 'utf8');
  assert.match(app, /PHONE_SHELL \? createCockpit\(/);
  const dock = readFileSync(new URL('../ui/dock.js', import.meta.url), 'utf8');
  assert.match(dock, /cockpit = null/, 'the dock takes no cockpit unless one is given');
});
