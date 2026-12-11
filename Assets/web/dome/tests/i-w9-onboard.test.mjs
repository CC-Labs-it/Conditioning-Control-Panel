import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* Wave 9, onboarding: when the title's hold lets go (per deal, at the cap with no pictures), the welcome card once
 * per device and closed by a press, the menu's first open on Tilt with the How it works row, and the line under a
 * Quest window following 'away'. Node proves the numbers and the wiring with the real three.js and a stub canvas;
 * nothing here can say how any of it reads inside a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});

const THREE = await import('../../dtrh/vendor/three/three.module.min.js');
const kit = await import('../../dtrh/engine/xr/ui/index.js');
const { createDome } = await import('../core/state.js');
const { createLoadHold, LOAD, fillLine } = await import('../onboard/load.js');
const { mountTitle } = await import('../onboard/title.js');
const { mountWelcome, WELCOME_KEY, WELCOME_COPY, WELCOME } = await import('../onboard/welcome.js');
const { createAwayLine, AWAY_OPACITY, AWAY_COPY } = await import('../onboard/away.js');
const { mountOnboard } = await import('../onboard/index.js');
const { createMenuState, ROWS, FIRST_ROW, MENU_FIRST_KEY } = await import('../menu/state.js');
const { itemsFor } = await import('../menu/index.js');
const { CARD, WR } = await import('../presets/card.js');
const { fakeStorage } = await import('./c-fakes.mjs');

function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, letterSpacing: '0px', textAlign: 'left', textBaseline: 'alphabetic',
    measureText(s) { return { width: String(s).length * 6 }; },
    fillText() {}, drawImage() {}, stroke() {}, fill() {}, clearRect() {}, fillRect() {}, strokeRect() {}, strokeText() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, arc() {}, closePath() {}, clip() {},
    quadraticCurveTo() {}, translate() {}, rotate() {}, scale() {}, setTransform() {}, resetTransform() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
function fakeXr({ presenting = true } = {}) {
  const subs = {};
  const rig = new THREE.Group();
  const head = new THREE.PerspectiveCamera(90, 1, 0.05, 100);
  const headLocked = new THREE.Group(), rigLocked = new THREE.Group();
  rig.add(head); rig.add(headLocked); rig.add(rigLocked);
  return {
    presenting, rig, head, headLocked, rigLocked,
    on(ev, fn) { (subs[ev] || (subs[ev] = new Set())).add(fn); return () => subs[ev].delete(fn); },
    emit(ev, arg) { for (const f of [...(subs[ev] || [])]) f(arg); },
    addRayTarget() { return () => {}; },
  };
}
function fakeBoot() {
  const holders = {};
  return { holders, setHold(level, now = false, key = 'card') { holders[key] = level; } };
}
const clock = () => { const c = { t: 100, now: () => c.t }; return c; };
/** Run frames of dt seconds for s seconds, moving the clock with them. */
function run(xr, c, s, dt = 0.1) { for (let k = 0; k < Math.round(s / dt); k++) { c.t += dt; xr.emit('frame', dt); } }

// ---- the hold -------------------------------------------------------------------------------------------------------

test('the hold lifts at the cap with no pictures, and the welcome card follows it', () => {
  const xr = fakeXr(), dome = createDome(), boot = fakeBoot(), c = clock(), storage = fakeStorage();
  const ob = mountOnboard({ THREE, xr, dome, boot, card: null, getDeal: () => null, storage, now: c.now, createCanvas: stubCanvas });
  xr.emit('start');
  assert.equal(boot.holders.load, CARD.hold, 'the start holds the dome dark at the card\'s own level');
  assert.equal(ob.title.stats().place, 'alone', 'no card: the title and the bar stand alone');
  run(xr, c, LOAD.capS - 0.5);
  assert.equal(ob.title.stats().phase, 'filling', 'nothing dealt: still holding just before the cap');
  assert.equal(ob.welcome.isOpen, false);
  run(xr, c, 1);
  const st = ob.title.stats();
  assert.equal(st.phase, 'lifted');
  assert.equal(st.by, 'cap');
  assert.ok(st.liftedAfterS >= LOAD.capS && st.liftedAfterS < LOAD.capS + 0.3, String(st.liftedAfterS));
  assert.equal(boot.holders.load, 0, 'the load hold lets go');
  assert.equal(ob.welcome.isOpen, true, 'a first-timer gets the welcome card when the hold lifts');
  assert.equal(storage.getItem(WELCOME_KEY), '1');
  ob.dispose();
});

test('the hold is per deal: a pick starts the count and the cap again, and a full enough deal lifts it early', () => {
  const c = clock();
  const h = createLoadHold({ now: c.now });
  h.begin(0, 'start');
  h.wait();   // the niche card is up: the bar shows the first deal, nothing lifts
  c.t += 30;
  assert.equal(h.step({ dealt: 24, total: 24 }), false);
  assert.equal(h.progress, 1);
  h.begin(24, 'pick');   // the pick re-deals: the count starts from the 24 already dealt
  assert.equal(h.step({ dealt: 24, total: 24 }), false);
  assert.equal(h.progress, 0, 'the fill marks of the first deal do not count for the pick');
  c.t += 2;
  assert.equal(h.step({ dealt: 30, total: 24 }), false, 'a quarter of the new deal is not enough');
  assert.equal(h.step({ dealt: 24 + Math.ceil(24 * LOAD.enough), total: 24 }), true);
  assert.equal(h.stats().by, 'fill');
  // a pick of the niche already in force deals nothing new: full at once, lifted after the short minimum
  const g = createLoadHold({ now: c.now });
  g.begin(10, 'pick'); g.full();
  assert.equal(g.step({ dealt: 10, total: 24 }), false, 'never shorter than the minimum');
  c.t += LOAD.minS;
  assert.equal(g.step({ dealt: 10, total: 24 }), true);
  // the 2D page's line follows the fill marks
  assert.equal(fillLine({}), 'waking up');
  assert.equal(fillLine({ boot: 1, presets: 2, media: 3, dealAsked: 4, firstTile: 5 }, { dealt: 7, total: 24 }), 'filling the dome, 7 of 24');
  assert.equal(fillLine({ boot: 1, presets: 2, media: 3, allTiles: 9 }, { dealt: 24, total: 24 }), 'full, it opens in the headset');
  assert.equal(fillLine({ boot: 1, presets: 2, media: 3 }, { pictures: false }), 'no pictures tonight, it opens in the headset anyway');
});

test('on a first visit the title stands above the card, and a pick of a new niche holds until its own deal fills', () => {
  const xr = fakeXr(), dome = createDome(), boot = fakeBoot(), c = clock();
  const card = { isOpen: true };
  const deal = { dealt: 24, total: 24, sw: { same: 0, switches: 0 } };
  const lifts = [];
  const t = mountTitle({ THREE, kit, xr, dome, boot, card, getDeal: () => deal, now: c.now, createCanvas: stubCanvas, onLift: (s) => lifts.push(s) });
  assert.equal(t.stats().place, 'card');
  assert.equal(t.stats().phase, 'card');
  run(xr, c, 20);
  assert.equal(lifts.length, 0, 'never while the card is up');
  dome.emit('preset', dome.preset, { first: false, pick: true, by: 'card' });
  card.isOpen = false;
  run(xr, c, 3);
  assert.equal(t.stats().phase, 'filling', 'the old deal does not count for the new niche');
  assert.equal(t.stats().place, 'alone', 'the card went: the title moved, faded out and in');
  deal.dealt += 20; deal.sw = { same: 0, switches: 1 };
  run(xr, c, 0.2);
  assert.equal(lifts.length, 1);
  assert.equal(lifts[0].by, 'fill');
  t.dispose();
});

test('a returning start counts the tiles: the page\'s own first "same" answer does not make it full', () => {
  const xr = fakeXr(), dome = createDome(), boot = fakeBoot(), c = clock();
  const deal = { dealt: 0, total: 56, sw: { same: 0, switches: 0 } };
  const lifts = [];
  const t = mountTitle({ THREE, kit, xr, dome, boot, card: null, getDeal: () => deal, now: c.now, createCanvas: stubCanvas, onLift: (s) => lifts.push(s) });
  deal.sw = { same: 1, switches: 0 };   // the first 'preset' reaches the dealer after the start
  deal.dealt = 10;
  run(xr, c, 3);
  assert.equal(lifts.length, 0, '10 of 56 is not full');
  assert.ok(t.stats().progress < 0.2);
  deal.dealt = 34;
  run(xr, c, 0.2);
  assert.equal(lifts.length, 1);
  assert.equal(lifts[0].by, 'fill');
  t.dispose();
});

// ---- the welcome card ----------------------------------------------------------------------------------------------

test('the welcome card is shown once per device and any press closes it', () => {
  const xr = fakeXr(), dome = createDome(), storage = fakeStorage(), c = clock();
  const w = mountWelcome({ THREE, kit, WR, xr, dome, storage, now: c.now, createCanvas: stubCanvas });
  assert.equal(WELCOME_COPY.rules.length, 5, 'wave 10: the grip hold is the fifth line');
  assert.deepEqual(WELCOME_COPY.rules.map((r) => r.verb), ['look', 'trigger', 'stick', 'A', 'grips']);
  assert.equal(w.maybeShow(), true);
  assert.equal(w.isOpen, true);
  run(xr, c, 0.5);
  assert.ok(w.panel.opacity > 0.99, 'faded in');
  dome.emit('button', { hand: 'right', name: 'trigger', pressed: false });
  assert.equal(w.isOpen, true, 'a release is not a press');
  dome.emit('button', { hand: 'left', name: 'b', pressed: true });
  assert.equal(w.isOpen, false, 'any button press closes it');
  run(xr, c, 0.5);
  assert.equal(w.panel ? w.panel.mesh.visible : false, false);
  // the same device again: never shown by itself, but the menu row shows it
  const w2 = mountWelcome({ THREE, kit, WR, xr, dome, storage, now: c.now, createCanvas: stubCanvas });
  assert.equal(w2.maybeShow(), false);
  assert.equal(w2.replay(), true);
  dome.emit('button', { hand: 'right', name: 'a', pressed: true });
  assert.equal(w2.isOpen, true, 'the press that asked for it, in its first moment, is kept');
  c.t += WELCOME.graceS;
  dome.emit('button', { hand: 'right', name: 'a', pressed: true });
  assert.equal(w2.isOpen, false);
  w.dispose(); w2.dispose();
});

// ---- the menu -------------------------------------------------------------------------------------------------------

test('the menu\'s first open lands on Tilt, later opens keep their row, and How it works replays the card', () => {
  const dome = createDome(), storage = fakeStorage();
  const replays = [];
  const onboard = { replay: () => { replays.push(1); return true; } };
  const m = createMenuState({ dome, onboard: () => onboard, firstOpen: { storage } });
  m.onButton({ hand: 'right', name: 'a', pressed: true });
  assert.equal(ROWS[m.row].id, FIRST_ROW);
  assert.equal(FIRST_ROW, 'tilt');
  assert.equal(storage.getItem(MENU_FIRST_KEY), '1');
  const items = itemsFor(m.view());
  assert.equal(items[m.row].sub, '‹  upright  ›', 'the Tilt row with its own value line');
  const how = ROWS.findIndex((r) => r.id === 'howto');
  assert.equal(how, ROWS.length - 2, 'wave 10: How it works sits just above Leave');
  assert.equal(items[how].text, 'How it works');
  m.select(0);
  m.onButton({ hand: 'right', name: 'a', pressed: true });   // closes
  m.onButton({ hand: 'right', name: 'a', pressed: true });   // opens again
  assert.equal(m.row, 0, 'only the first open lands on Tilt');
  const again = createMenuState({ dome: createDome(), firstOpen: { storage } });
  again.onButton({ hand: 'left', name: 'a', pressed: true });
  assert.equal(again.row, 0, 'the device has opened it before');
  // How it works: no arrows, left and right do nothing, the trigger closes the menu and shows the card
  m.select(how);
  assert.equal(itemsFor(m.view())[how].sub, 'the trigger shows the welcome card');
  assert.equal(m.change(1), false);
  assert.equal(m.trigger(how), true);
  assert.equal(replays.length, 1);
  assert.equal(m.open, false);
  // without firstOpen (every older test and page) the menu opens where it always did
  const plain = createMenuState({ dome: createDome() });
  plain.onButton({ hand: 'right', name: 'a', pressed: true });
  assert.equal(plain.row, 0);
});

// ---- the away line --------------------------------------------------------------------------------------------------

test('the away line follows away: up under a Quest window, gone when it closes', () => {
  const dome = createDome();
  const line = createAwayLine({ THREE, kit, dome, createCanvas: stubCanvas });
  const parent = new THREE.Group();
  line.mount(parent);
  assert.equal(AWAY_COPY.line, 'the aim comes back when the window closes');
  for (let i = 0; i < 10; i++) line.tick(0.05);
  assert.equal(line.state().opacity, 0);
  dome.emit('away', { away: true, state: 'visible-blurred' });
  for (let i = 0; i < 10; i++) line.tick(0.05);
  assert.equal(line.state().opacity, AWAY_OPACITY);
  assert.equal(line.panel.mesh.visible, true);
  assert.equal(line.panel.mesh.parent, parent, 'locked to the head (the parent it was mounted in)');
  dome.emit('away', { away: false, state: 'visible' });
  for (let i = 0; i < 10; i++) line.tick(0.05);
  assert.equal(line.state().opacity, 0);
  assert.equal(line.panel.mesh.visible, false);
  assert.equal(line.state().risen, 1);
  line.dispose();
});
