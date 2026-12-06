// The phone shell, step 1 (2026-11-29, handoff-1129/tc-phone-ux direction A): one reading of "this is a phone", the
// switch only on tune hosts, the live budget's seat rules, the tab sort, and the one-time phone notice.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { PHONE_SHELL, BUDGET, BUDGET_DEFAULTS, phoneReading, phoneShellFor, budgetFor, PHONE_SIDE } from '../ui/perf.js';
import { planSeats, turnOf, classOf, CLASS, holdable, seatOff, SEAT_OFF } from '../ui/live-budget.js';
import { TABS, tabOf, stripSlot, stripCell, sheetSpot, counterScale, noticeDue, showPhoneNotice, PHONE_NOTICE, PHONE_NOTICE_KEY } from '../ui/phone-shell.js';

const touch = { coarse: true, fine: false, hover: false };
const memory = () => { const m = new Map(); return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), m }; };
const fakeCards = () => { const opened = []; return { opened, open(spec) { opened.push(spec); return { close() {} }; } }; };

test('a touch-only screen under 600 on its short side is a phone in either orientation', () => {
  assert.equal(PHONE_SIDE, 600);
  for (const side of [320, 375, 390, 428, 599]) assert.equal(phoneReading({ ...touch, side }), true, String(side));
  // landscape reads the short side the same way (the caller passes min(width, height))
  assert.equal(phoneReading({ ...touch, side: Math.min(926, 428) }), true);
});

test('every iPad, every desktop and every touch laptop keeps today\'s layout', () => {
  for (const side of [600, 744, 768, 820, 1024]) assert.equal(phoneReading({ ...touch, side }), false, `iPad ${side}`);
  assert.equal(phoneReading({ coarse: false, fine: true, hover: true, side: 900 }), false, 'desktop');
  assert.equal(phoneReading({ coarse: false, fine: true, hover: true, side: 500 }), false, 'a small desktop window');
  assert.equal(phoneReading({ coarse: true, fine: true, hover: true, side: 500 }), false, 'touch laptop with a mouse');
  assert.equal(phoneReading({ coarse: true, fine: false, hover: true, side: 500 }), false, 'a pointer that hovers');
  assert.equal(phoneReading(), false);
});

test('?phone-shell=1/0 works only on the tune hosts; the live site reads the device', () => {
  const desk = { coarse: false, fine: true, hover: true, side: 900 };
  const phone = { ...touch, side: 390 };
  for (const hostname of ['localhost', '127.0.0.1', '192.168.1.204', '10.0.0.5', 'phone-bench.terms-and-conditioning.pages.dev']) {
    assert.equal(phoneShellFor({ hostname, search: '?phone-shell=1', media: desk }), true, hostname);
    assert.equal(phoneShellFor({ hostname, search: '?phone-shell=0', media: phone }), false, hostname);
  }
  for (const hostname of ['tc.cclabs.app', 'app.cclabs.app', 'cclabs.app', 'evil.example']) {
    assert.equal(phoneShellFor({ hostname, search: '?phone-shell=1', media: desk }), false, hostname);
    assert.equal(phoneShellFor({ hostname, search: '?phone-shell=0', media: phone }), true, hostname);
  }
});

test('the budget numbers: off (all 0) without the shell, tunable as heat-<name> on tune hosts only', () => {
  assert.equal(PHONE_SHELL, false);   // no window here: a desktop stand-in
  for (const v of Object.values(BUDGET)) assert.equal(v, 0);
  assert.deepEqual(budgetFor({ shell: true }), { ...BUDGET_DEFAULTS });
  assert.equal(BUDGET_DEFAULTS.canvases, 2); assert.equal(BUDGET_DEFAULTS.anims, 12); assert.equal(BUDGET_DEFAULTS.videos, 1);
  assert.equal(budgetFor({ shell: true, hostname: 'localhost', search: '?heat-canvases=3&heat-anims=20' }).canvases, 3);
  assert.equal(budgetFor({ shell: true, hostname: 'localhost', search: '?heat-canvases=3&heat-anims=20' }).anims, 20);
  assert.equal(budgetFor({ shell: true, hostname: 'tc.cclabs.app', search: '?heat-canvases=9' }).canvases, 2);
  for (const v of Object.values(budgetFor({ shell: false, hostname: 'localhost', search: '?heat-canvases=9' }))) assert.equal(v, 0);
});

test('seats: the frame and the open sheet always sit, then what the player can touch, then the ambient turn', () => {
  const it = (cls, owner) => ({ cls, owner });
  const frame = it(CLASS.frame, 'btn'), sheet = it(CLASS.sheet, 'wheel'), emi = it(CLASS.touch, 'em_head');
  const tunnel = it(CLASS.ambient, 'tunnel'), spiral = it(CLASS.ambient, 'e_spiral');
  const all = [tunnel, frame, emi, spiral];
  const s1 = planSeats(all, { cap: 2, turn: 'tunnel' });
  assert.deepEqual([...s1].map((x) => x.owner).sort(), ['btn', 'em_head']);   // frame + touch fill the two seats
  const s2 = planSeats([tunnel, emi, spiral], { cap: 2, turn: 'e_spiral' });
  assert.deepEqual([...s2].map((x) => x.owner).sort(), ['e_spiral', 'em_head']);   // one ambient effect, the one whose turn it is
  const s3 = planSeats([sheet, emi, tunnel], { cap: 2, turn: 'tunnel', sheetOpen: true });
  assert.deepEqual([...s3].map((x) => x.owner), ['wheel']);   // the page behind an open sheet waits
  const s4 = planSeats([frame, frame, frame], { cap: 2 });
  assert.equal(s4.size, 1);   // a Set of the same item; frame is never held whatever the count
  assert.equal(planSeats([tunnel, spiral, emi], { cap: 0 }).size, 3);   // no budget: everything sits, as before
});

test('ambient effects take turns in a stable order', () => {
  const owners = ['tunnel', 'e_spiral', 'overlay', 'tunnel'];
  assert.equal(turnOf(owners, 0, 20000), 'e_spiral');
  assert.equal(turnOf(owners, 20000, 20000), 'overlay');
  assert.equal(turnOf(owners, 40000, 20000), 'tunnel');
  assert.equal(turnOf(owners, 60000, 20000), 'e_spiral');
  assert.equal(turnOf([], 0, 20000), null);
  assert.equal(classOf({ frame: true }), CLASS.frame);
  assert.equal(classOf({ sheet: true }), CLASS.sheet);
  assert.equal(classOf({ touch: true }), CLASS.touch);
  assert.equal(classOf({}), CLASS.ambient);
});

test('only endless loops are ever held; a finite animation always runs to its end', () => {
  const anim = (iterations) => ({ effect: { getTiming: () => ({ iterations }) } });
  assert.equal(holdable(anim(Infinity)), true);
  assert.equal(holdable(anim(1)), false);
  assert.equal(holdable(anim(40)), false);
  assert.equal(holdable(null), false);
  const el = { attrs: new Set(), hasAttribute(k) { return this.attrs.has(k); } };
  assert.equal(seatOff(el), false);
  el.attrs.add(SEAT_OFF);
  assert.equal(seatOff(el), true);
  assert.equal(seatOff(null), false);
});

test('objects sort into the four named tabs', () => {
  assert.deepEqual(TABS.map((t) => t.label), ['Shop', 'Toys', 'Pictures', 'Sound']);
  assert.equal(tabOf({ owner: 'lofi_radio', title: 'Lo-fi Radio', lane: 'side' }), 'sound');
  assert.equal(tabOf({ owner: 'tr_pod', title: 'Podcast', lane: 'trance' }), 'sound');
  assert.equal(tabOf({ owner: 'a_tick', title: 'Metronome', lane: 'ears' }), 'sound');
  assert.equal(tabOf({ owner: 'tr_head', title: 'Picture 2', lane: 'trance' }), 'pics');
  assert.equal(tabOf({ owner: 'v_gif', title: 'Corner GIF', lane: 'slides' }), 'pics');
  assert.equal(tabOf({ owner: 'tr_feed', title: 'Trance Pictures', lane: 'trance' }), 'pics');
  assert.equal(tabOf({ owner: 'wheel', title: 'Prize Wheel', lane: 'side' }), 'toys');
  assert.equal(tabOf({ owner: 'ft_window', title: 'A Window', lane: 'fate' }), 'toys');
  assert.equal(stripSlot({ title: 'Picture 1', wantOpen: true }), true);
  assert.equal(stripSlot({ title: 'Picture 1', wantOpen: false }), false);
  assert.equal(stripSlot({ title: 'Picture 4', wantOpen: true }), false);
});

test('the geometry keeps the strip, the sheet and the counter inside the width', () => {
  for (const W of [375, 390, 428]) {
    const a = stripCell(0, { W, top: 200 }), c = stripCell(2, { W, top: 200 });
    assert.ok(a.x >= 0 && c.x + c.w <= W, `${W}`);
    const s = sheetSpot(220, { W, H: 844, body: 260, reserve: 200 });
    assert.ok(s.x >= 0 && s.x + s.w <= W && s.maxH > 0 && s.y + s.maxH <= 844 - 200);
  }
  assert.equal(counterScale(300, 370), 1);
  assert.equal(counterScale(740, 370), 0.5);
  assert.equal(counterScale(5000, 370), 0.45);
});

test('the phone notice shows once per device, through the card queue, with one button', () => {
  const storage = memory(), cards = fakeCards();
  assert.equal(noticeDue(storage), true);
  showPhoneNotice({ cards, storage });
  showPhoneNotice({ cards, storage });
  assert.equal(cards.opened.length, 1);
  assert.equal(cards.opened[0].title, PHONE_NOTICE.title);
  assert.equal(cards.opened[0].buttons.length, 1);
  assert.equal(storage.m.get(PHONE_NOTICE_KEY), '1');
  // from Options it shows again on purpose, over the pause card that asked
  showPhoneNotice({ cards, storage, force: true });
  assert.equal(cards.opened.length, 2);
  assert.equal(cards.opened[1].overPause, true);
  // storage that throws counts as shown: never a notice on every load
  assert.equal(noticeDue({ getItem() { throw new Error('blocked'); } }), false);
  for (const s of Object.values(PHONE_NOTICE)) { assert.ok(!/!/.test(s), s); assert.ok(!/[–—]/.test(s), s); }
});

test('with phone mode off the notice, the shell and the budget are never started', () => {
  const app = readFileSync(new URL('../ui/app.js', import.meta.url), 'utf8');
  assert.match(app, /const shell = PHONE_SHELL \? createPhoneShell\(\{ doc, cockpit: \(\) => cockpit \}\) : null;/);
  // every notice, budget and shell call sits behind `if (shell)` or `shell?.`
  const block = app.slice(app.indexOf('if (shell) {'), app.indexOf('}', app.indexOf('showPhoneNotice({ cards, storage }), PHONE_NOTICE_DELAY_MS')) + 1);
  assert.match(block, /startLiveBudget/);
  assert.match(block, /showPhoneNotice/);
  assert.equal(app.split('showPhoneNotice(').length - 1, 1);
  assert.equal(app.split('startLiveBudget(').length - 1, 1);
  // and phone mode is off here (no window): nothing would build
  assert.equal(PHONE_SHELL, false);
  const storage = memory(), cards = fakeCards();
  if (PHONE_SHELL) showPhoneNotice({ cards, storage });
  assert.equal(cards.opened.length, 0);
});

test('phone layouts live beside the desktop ones, never over them', async () => {
  const { windowPreferences } = await import('../ui/preferences.js');
  const extras = { windowLayouts: { 'wheel:_dock1': { x: 40, y: 60 } } };
  const phone = windowPreferences(extras, 'phoneLayouts');
  phone.set('wheel:_dock1', { x: 0, y: 0, min: true });
  assert.deepEqual(extras.windowLayouts['wheel:_dock1'], { x: 40, y: 60 });
  assert.deepEqual(extras.phoneLayouts['wheel:_dock1'], { x: 0, y: 0, min: true });
  const desk = windowPreferences(extras);
  assert.deepEqual(desk.get('wheel:_dock1'), { x: 40, y: 60 });
});
