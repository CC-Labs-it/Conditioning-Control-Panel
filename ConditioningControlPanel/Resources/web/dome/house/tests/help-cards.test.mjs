// Lane HELP: the four pause cards on their moments, the counted pause they hold, the Y options menu and its rows,
// the pause look and the Y chip. Node proves the wiring with the real three.js, the real house contract and a stub
// canvas that records what is written; how any of it reads in a headset is for the stills and the owner.
import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..', '..');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});

const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const kit = await import('../../../dtrh/engine/xr/ui/index.js');
const { createHouse, COPY, MOMENTS, CARD_IDS, helpCardFor, SEEN_KEY } = await import('../contract.js');
const { mountHelp, HELP, ORDER } = await import('../help/index.js');
const { optionRows } = await import('../help/options.js');
const { cardLayout, footLine } = await import('../help/cards.js');
const { runsOf, plainOf, device, detectDevice, setDevice, phraseOf, QUEST, DESK } = await import('../help/device.js');
/** A rule or a line as the player reads it on the held device (lane ONBOARD: {} filled, the [colour] marks gone). */
const said = (text, control) => plainOf(runsOf(text, control, device()));
const squash = (list) => list.map((t) => t.s).join(' ').replace(/\s+/g, ' ');

const texts = [];
function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, letterSpacing: '0px', textAlign: 'left', textBaseline: 'alphabetic',
    shadowColor: '', shadowBlur: 0, shadowOffsetY: 0,
    measureText(s) { return { width: String(s).length * 30 }; },
    fillText(s) { texts.push({ s: String(s), fill: ctx.fillStyle, font: ctx.font }); }, drawImage() {}, stroke() {}, fill() {}, clearRect() {}, fillRect() {}, strokeRect() {}, strokeText() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, arc() {}, closePath() {}, clip() {},
    quadraticCurveTo() {}, translate() {}, rotate() {}, scale() {}, setTransform() {}, resetTransform() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
function memStore() { const m = new Map(); return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), m }; }
function fakeXr({ presenting = true } = {}) {
  const subs = {};
  const rig = new THREE.Group();
  const head = new THREE.PerspectiveCamera(90, 1, 0.05, 100);
  const headLocked = new THREE.Group(), rigLocked = new THREE.Group();
  rig.add(head); rig.add(headLocked); rig.add(rigLocked);
  const targets = new Set();
  return {
    presenting, rig, head, headLocked, rigLocked, targets,
    on(ev, fn) { (subs[ev] || (subs[ev] = new Set())).add(fn); return () => subs[ev].delete(fn); },
    emit(ev, arg) { for (const f of [...(subs[ev] || [])]) f(arg); },
    addRayTarget(t) { targets.add(t); return () => targets.delete(t); },
  };
}
function fakeDome() {
  const subs = {};
  return {
    on(ev, fn) { (subs[ev] || (subs[ev] = new Set())).add(fn); return () => subs[ev].delete(fn); },
    emit(ev, arg) { for (const f of [...(subs[ev] || [])]) f(arg); },
  };
}
function fakeKeys() {
  const ls = new Set();
  return { addEventListener: (n, f) => ls.add(f), removeEventListener: (n, f) => ls.delete(f),
    press(key) { const e = { key, defaultPrevented: false, preventDefault() { e.defaultPrevented = true; } }; for (const f of [...ls]) f(e); return e; } };
}
function rig({ presenting = true, storage = memStore(), menuWords = null, openDomeMenu, session = null } = {}) {
  const c = { t: 100 };
  const xr = fakeXr({ presenting });
  const dome = fakeDome();
  const house = createHouse({ storage });
  const keys = fakeKeys();
  const calls = [];
  house.addPausable({ pause: () => calls.push('p'), resume: () => calls.push('r') });
  const camera = new THREE.PerspectiveCamera(75, 16 / 9, 0.05, 60);
  const help = mountHelp({ THREE, kit, house, dome, xr, camera, createCanvas: stubCanvas, now: () => c.t, onFrame: () => () => {},
    keyTarget: keys, flatPointer: false, menuWords, session, userAgent: '', ...(openDomeMenu ? { openDomeMenu } : {}) });
  const run = (s, dt = 0.05) => { for (let k = 0; k < Math.round(s / dt); k++) { c.t += dt; help.frame(dt); } };
  const press = (hand, name) => { dome.emit('button', { hand, name, pressed: true }); dome.emit('button', { hand, name, pressed: false }); };
  return { c, xr, dome, house, help, keys, calls, run, press, storage, camera };
}

test('a moment shows its card once per player and holds the room paused as the card', () => {
  const r = rig();
  r.house.go('drift');
  r.house.moment(MOMENTS.c2);
  assert.equal(r.help.card, 'c2');
  assert.equal(r.house.paused, true);
  assert.deepEqual(r.calls, ['p'], 'every pausable was paused once');
  assert.equal(r.house.seen('c2'), true, 'seen as soon as it shows');
  r.run(0.5);
  assert.ok(r.help.stats().alpha.card > 0.9, 'the card faded in');
  r.help.closeCard('got');
  assert.equal(r.house.paused, false);
  assert.deepEqual(r.calls, ['p', 'r']);
  r.house.moment(MOMENTS.c2);
  assert.equal(r.help.card, null, 'never twice');
  const again = createHouse({ storage: r.storage });
  assert.equal(again.seen('c2'), true, 'kept in the house storage');
  assert.ok(JSON.parse(r.storage.getItem(SEEN_KEY)).includes('c2'));
});

test('a controller button closes the card only after the grace, and Y opens the options menu from the card', () => {
  const r = rig();
  r.house.go('play');
  r.house.moment(MOMENTS.c4);
  r.press('right', 'a');
  assert.equal(r.help.card, 'c4', 'a press in the grace is the room\'s, never the close');
  r.c.t += 0.2;
  r.press('left', 'b');   // Y, inside the card's second: Y opens the menu at any time
  assert.equal(r.help.card, null);
  assert.equal(r.help.optionsOpen, true);
  assert.equal(r.house.options, true);
  assert.equal(r.house.paused, true, 'the menu holds the room the moment the card lets go');
  assert.deepEqual(r.calls, ['p'], 'the room never ran between the card and the menu');
  r.press('left', 'b');
  assert.equal(r.help.optionsOpen, false);
  assert.equal(r.house.paused, false);
  assert.deepEqual(r.calls, ['p', 'r']);
  r.house.moment(MOMENTS.c4);
  assert.equal(r.help.card, null, 'the card closed by Y still counts as seen');
});

test('any button after the grace closes the card and the room runs again', () => {
  const r = rig();
  r.house.go('drift');
  r.house.moment(MOMENTS.c2);
  r.c.t += HELP.fadeS + HELP.resistS + 0.01;
  r.press('right', 'grip');
  assert.equal(r.help.card, null);
  assert.equal(r.house.paused, false);
  assert.equal(r.help.stats().closedBy.button, 1);
});

test('the right hand B is not the options button', () => {
  const r = rig();
  r.press('right', 'b');
  assert.equal(r.help.optionsOpen, false);
  r.press('left', 'b');
  assert.equal(r.help.optionsOpen, true);
});

test('the options rows are the copy, in the mockup order, with exit last and in yellow', () => {
  const rows = optionRows('session');
  assert.deepEqual(rows.map((x) => x.label), [COPY.options.close, COPY.options.help, COPY.options.doors, COPY.options.exit]);
  assert.equal(rows[rows.length - 1].exit, true);
  assert.equal(optionRows('drift').length, 4, 'no A menu row before its words are given');
  const d = optionRows('drift', { menuWords: 'the room menu' });
  assert.deepEqual(d.map((x) => x.key), ['close', 'help', 'menu', 'doors', 'exit']);
  assert.equal(optionRows('play', { menuWords: 'the room menu' }).length, 4, 'the A menu row is Drift\'s only');
  texts.length = 0;
  const r = rig();
  r.house.go('drift');
  r.help.openOptions('test');
  r.run(0.4);
  const drawn = texts.map((t) => t.s);
  for (const w of [COPY.options.title, COPY.options.close, COPY.options.help, COPY.options.doors, COPY.options.exit]) assert.ok(drawn.includes(w), 'drawn: ' + w);
  for (const [control, line] of [COPY.optionsHow, COPY.optionsFoot]) assert.ok(squash(texts).includes(said(line, control)), 'drawn: ' + said(line, control));
  const exit = texts.find((t) => t.s === COPY.options.exit);
  assert.equal(exit.fill.toLowerCase(), '#ffe14d', 'the exit row is the yellow of the Y line');
  assert.ok(/900/.test(exit.font), 'and bold');
});

test('the help row replays the card of the place, back to the doors moves, exit reaches the house', () => {
  const r = rig();
  r.house.go('session', { session: 'deeper' });
  r.help.openOptions();
  r.help.pick('help');
  assert.equal(r.help.card, helpCardFor('session', 'deeper'));
  assert.equal(r.help.optionsOpen, false);
  assert.deepEqual(r.calls, ['p'], 'the room stays paused from the menu into the card');
  r.help.closeCard('got');
  const where = [];
  r.house.on('go', (e) => where.push(e.to));
  r.help.openOptions();
  r.help.pick('doors');
  assert.deepEqual(where, ['doors']);
  assert.equal(r.house.where, 'doors');
  assert.equal(r.house.paused, false);
  let exited = 0;
  r.house.on('exit', () => exited++);
  r.help.openOptions();
  r.help.pick('exit');
  assert.equal(exited, 1);
  assert.equal(r.help.optionsOpen, false);
});

test('the Drift row opens the dome A menu through the hook it is given', () => {
  let opened = 0;
  const r = rig({ menuWords: 'the room menu', openDomeMenu: () => { opened++; return true; } });
  r.house.go('drift');
  r.help.openOptions();
  r.help.pick('menu');
  assert.equal(opened, 1);
  assert.equal(r.help.optionsOpen, false);
});

test('a moment during the options menu waits for it to close, and a move drops it', () => {
  const r = rig();
  r.house.go('drift');
  r.help.openOptions();
  r.house.moment(MOMENTS.c2);
  assert.equal(r.help.card, null);
  assert.equal(r.help.pending, 'c2');
  r.help.closeOptions();
  assert.equal(r.help.card, 'c2', 'shown once the menu closed');
  assert.equal(r.house.paused, true);
  const r2 = rig();
  r2.house.go('drift');
  r2.help.openOptions();
  r2.house.moment(MOMENTS.c2);
  r2.house.go('doors');
  assert.equal(r2.help.pending, null);
  assert.equal(r2.help.card, null);
  assert.equal(r2.house.paused, false, 'a move lets go of every hold of HELP');
});

test('the pause look follows the house pause from any holder, the chip follows the place', () => {
  const r = rig();
  r.run(1);
  assert.equal(r.help.stats().alpha.grey, 0);
  assert.equal(r.help.stats().chip, false, 'no chip at the doors: their panels carry the Y line');
  r.house.pause('niche');
  r.run(1);
  const s = r.help.stats();
  assert.equal(s.alpha.grey, 1);
  assert.equal(s.alpha.pill, 1);
  r.house.resume('niche');
  r.run(1);
  assert.equal(r.help.stats().alpha.grey, 0);
  for (const w of ['drift', 'session', 'play']) { r.house.go(w); assert.equal(r.help.stats().chip, true, w); }
  r.help.setChip(false);
  assert.equal(r.help.stats().chip, false);
  r.help.setChip(null);
  r.run(1);
  assert.equal(r.help.stats().alpha.chip, 1);
});

test('the flat page keys: Y toggles the menu, Enter closes a card after the grace, Escape closes the menu', () => {
  const r = rig({ presenting: false });
  r.keys.press('y');
  assert.equal(r.help.optionsOpen, true);
  r.keys.press('Escape');
  assert.equal(r.help.optionsOpen, false);
  r.house.moment(MOMENTS.c1);
  assert.equal(r.help.card, 'c1');
  r.keys.press('Enter');
  assert.equal(r.help.card, 'c1', 'inside the grace');
  r.c.t += HELP.fadeS + HELP.resistS + 0.01;
  r.keys.press('Enter');
  assert.equal(r.help.card, null);
  r.run(0.5);
  assert.equal(r.help.stats().mode, 'flat');
});

test('in the headset the open card and menu take the rays, and let go of them when they close', () => {
  const r = rig();
  r.run(0.1);
  const before = r.xr.targets.size;
  r.house.moment(MOMENTS.c1);
  assert.equal(r.xr.targets.size, before + 1, 'the card is a ray target');
  r.help.closeCard('got');
  assert.equal(r.xr.targets.size, before);
  r.help.openOptions();
  assert.equal(r.xr.targets.size, before + 1, 'the menu is a ray target');
  r.help.closeOptions();
  assert.equal(r.xr.targets.size, before);
});

test('every card draws its words from COPY verbatim, its foot names what starts again, and the Y line closes it', () => {
  for (const id of CARD_IDS) {
    texts.length = 0;
    const r = rig();
    r.help.showCard(id, 'test');
    r.run(0.4);
    const all = squash(texts);
    const c = COPY.cards[id];
    assert.ok(all.includes(c.title), id + ' title');
    if (c.lede) assert.ok(all.includes(c.lede), id + ' lede');
    for (const [control, line] of c.rules) assert.ok(all.includes(said(line, control)), id + ' rule ' + said(line, control));
    assert.ok(all.includes(footLine(id)), id + ' foot');
    assert.ok(footLine(id).includes(c.resume));
    assert.ok(texts.some((t) => t.s === COPY.gotIt), id + ' got it');
    const y = texts.filter((t) => t.s === COPY.yLine);
    assert.ok(y.length >= 1 && y.every((t) => t.fill.toLowerCase() === '#ffe14d' && /800/.test(t.font)), id + ' the Y line in bold yellow');
    assert.ok(texts.some((t) => t.s === 'Y'), id + ' the round Y key');
  }
});

test('the card layout: the Y line is the last thing on the card, under its rule, and nothing overlaps', () => {
  const ctx = stubCanvas(8, 8).getContext('2d');
  for (const id of CARD_IDS) {
    const L = cardLayout(ctx, id, { kit });
    let last = L.title.y + L.title.h;
    for (const r of L.rules) { assert.ok(r.y >= last, id + ' rule below the one before'); last = r.y + r.h; }
    assert.ok(L.foot.y >= last && L.y.y >= L.foot.y + L.foot.h, id + ' foot then the Y line');
    assert.ok(L.y.y + L.y.h <= L.H - L.m, id + ' inside the plate');
    assert.ok(L.got.x + L.got.w <= L.W - L.m - L.padX + 1, id + ' got it inside');
  }
});

test('what HELP shows draws above the grey, and the grey above the room', () => {
  assert.ok(ORDER.grey > 1001, 'over the boot dip');
  assert.ok(ORDER.card > ORDER.grey && ORDER.options > ORDER.card && ORDER.hud > ORDER.grey);
});

test('the Y line widget for the house panels opens and closes the options menu, and draws the key and the words', async () => {
  const r = rig();
  const w = r.help.yLine({ x: 0, y: 0, w: 900, h: r.help.yLineHeight({ bar: true }), bar: true });
  assert.equal(w.interactive, true);
  w.press(-1);
  assert.equal(r.help.optionsOpen, true);
  w.press(-1);
  assert.equal(r.help.optionsOpen, false);
  const { yLine } = await import('../help/look.js');
  const bare = yLine({ kit, x: 0, y: 0, w: 900, h: 200 });
  assert.equal(bare.interactive, false, 'without onPress a picture only');
  texts.length = 0;
  const ctx = stubCanvas(8, 8).getContext('2d');
  bare.draw(ctx);
  assert.deepEqual(texts.map((t) => t.s).filter((s, i, a) => a.indexOf(s) === i), ['Y', COPY.yLine]);
  assert.ok(r.help.yLineHeight({ bar: true }) > r.help.yLineHeight());
});

test('lane HOUSE\'s shape: yLine handed a panel adds itself and answers { widget, h }, Y_LINE_H is its height', async () => {
  const mod = await import('../help/index.js');
  const panel = kit.createPanel({ THREE, width: 1200, height: 400, createCanvas: stubCanvas });
  let pressed = 0;
  const { widget, h } = mod.yLine({ kit, panel, x: 0, y: 100, w: 1200, onPress: () => pressed++ });
  assert.equal(h, mod.Y_LINE_H);
  assert.ok(panel.widgets.includes(widget));
  widget.press(-1);
  assert.equal(pressed, 1);
  const r = rig();
  r.help.setChip({ visible: true });
  assert.equal(r.help.stats().chip, true, 'at the doors too when HOUSE asks');
  r.help.setChip(null);
  assert.equal(r.help.stats().chip, false);
});

test('lane LISTEN: the stop card is drawn in the cards look from COPY.remote, pauses the room, is never counted as seen', () => {
  const r = rig();
  r.house.go('play');
  assert.equal(r.help.showCard('stop'), false, 'an unknown card is refused until it is added');
  r.help.addCard('stop', { card: COPY.remote.stop, foot: COPY.remote.stop.foot });
  texts.length = 0;
  assert.equal(r.help.showCard('stop', 'remote'), true);
  r.run(0.5);
  const drawn = squash(texts);
  assert.ok(drawn.includes(COPY.remote.stop.title) && drawn.includes(said(COPY.remote.stop.foot, 'trigger')), drawn);
  assert.equal(r.house.paused, true);
  assert.equal(r.house.seen('stop'), false);
  r.c.t += HELP.resistS;
  r.press('right', 'trigger');
  assert.equal(r.help.card, null);
  assert.equal(r.house.paused, false);
});

// ---- lane ONBOARD: the device the player holds, the words and glyphs for it, the trigger that closes a card ----
const pad = (handedness, profiles, buttons = 7, axes = 4) => ({ handedness, profiles, gamepad: { buttons: Array(buttons).fill({ pressed: false }), axes: Array(axes).fill(0) } });
const pair = (profiles, buttons, axes) => [pad('left', profiles, buttons, axes), pad('right', profiles, buttons, axes)];
const HELD = {
  quest3: pair(['meta-quest-touch-plus', 'oculus-touch-v3', 'generic-trigger-squeeze-thumbstick']),
  quest2: pair(['oculus-touch-v3', 'oculus-touch-v2', 'generic-trigger-squeeze-thumbstick']),
  questPro: pair(['meta-quest-touch-pro', 'oculus-touch-v3', 'generic-trigger-squeeze-thumbstick']),
  pico4: pair(['pico-4', 'generic-trigger-squeeze-thumbstick']),
  index: pair(['valve-index', 'generic-trigger-squeeze-touchpad-thumbstick'], 5, 4),
  unknown: pair(['acme-wand-9', 'generic-trigger-squeeze-thumbstick']),
  bare: pair(['generic-trigger-squeeze-thumbstick'], 4, 4),
  wand: pair(['htc-vive', 'generic-trigger-squeeze-touchpad'], 3, 2),
  hands: [{ handedness: 'left', profiles: ['generic-hand'], hand: {} }, { handedness: 'right', profiles: ['generic-hand'], hand: {} }],
};
const held = (k) => detectDevice({ sources: HELD[k], presenting: true });
const options = (d) => plainOf(runsOf('{}', 'options', d));

test('the held device is read from the input sources, and a letter is only named where the controller prints it', () => {
  for (const k of ['quest3', 'quest2', 'questPro', 'pico4']) assert.deepEqual([held(k).kind, held(k).key, held(k).stick], ['letters', 'Y', 'stick'], k);
  assert.equal(options(held('quest3')), 'press Y on the left controller');
  assert.equal(options(held('unknown')), 'press the upper button on the left controller', 'a button by its role, never a letter');
  for (const k of ['bare', 'wand', 'index']) assert.equal(options(held(k)), 'point at the yellow options line and press the trigger', k + ': no such button');
  assert.equal(held('wand').stick, 'touchpad');
  assert.equal(options(held('hands')), 'pinch the yellow options line');
  assert.equal(phraseOf('stickLR', held('hands')), null, 'hands have no stick');
  for (const k of ['unknown', 'bare', 'wand', 'index', 'hands']) assert.ok(!/\b[ABXY]\b/.test(['aim', 'trigger', 'stickLR', 'options'].map((c) => phraseOf(c, held(k))).join(' ')), k + ' names no letter');
  assert.equal(detectDevice({ sources: [], presenting: true, userAgent: 'Mozilla/5.0 (X11; Linux x86_64; Quest 3) OculusBrowser/33.0' }), QUEST, 'the Quest browser before a controller wakes');
  assert.equal(detectDevice({ sources: [], presenting: true, userAgent: 'Mozilla/5.0 Chrome/126' }).key, null);
  assert.equal(detectDevice({ sources: HELD.quest3, presenting: false }), DESK, 'the flat page');
  assert.equal(detectDevice({ sources: [HELD.hands[0], HELD.quest3[1]], presenting: true }).button, false, 'a bare left hand has no Y');
});

test('a card is worded for the held device: one action a rule, a rule left out when the device has no such control', () => {
  const ctx = stubCanvas(8, 8).getContext('2d');
  const rules = (id, k) => cardLayout(ctx, id, { kit, dev: held(k) }).rules.map((r) => r.text);
  assert.deepEqual(rules('c1', 'quest3'), ['point the controller at a door', 'press the trigger to open the door', 'press Y on the left controller for the options menu and the exit, in every mode']);
  assert.deepEqual(rules('c2', 'quest3'), ['look at a picture to make the picture big', 'press the trigger to keep the picture in front of you',
    'push the stick left or right for the next picture', 'push the stick up or down to turn the whole dome']);
  assert.deepEqual(rules('c2', 'hands'), ['look at a picture to make the picture big', 'pinch thumb and finger to keep the picture in front of you']);
  assert.equal(rules('c2', 'wand')[2], 'press the touchpad left or right for the next picture');
  assert.equal(footLine('c4', held('hands')), 'pinch thumb and finger to close this card and carry on with the level');   // pass 32 (lane SHOW): the level carries on behind c4
  assert.equal(footLine('c1'), 'press the trigger to close this card and start the dome again');
});

/** A session that keeps its select listeners by name; select(phase, source) fires them as the browser would. */
function fakeSession() {
  const ls = { selectstart: new Set(), selectend: new Set() };
  const right = HELD.quest3[1];
  return { inputSources: HELD.quest3, ls, right,
    addEventListener: (n, fn) => { if (ls[n]) ls[n].add(fn); }, removeEventListener: (n, fn) => { if (ls[n]) ls[n].delete(fn); },
    select(phase, inputSource = right) { for (const fn of [...ls['select' + phase]]) fn({ type: 'select' + phase, inputSource }); } };
}
/** The card up in the headset and faded in: the time it was fully shown (lane QUIET's second runs from there). */
function cardUp(r, id = 'c4') {
  r.house.go('play');
  r.help.showCard(id, 'moment');
  r.run(HELP.fadeS + 0.05);
  assert.equal(r.help.stats().alpha.card, 1, 'fully shown');
  return r.c.t;
}

test('the trigger closes a card wherever the ray points, on the frame after a press begun after the card\'s second', () => {
  const s = fakeSession();
  const r = rig({ session: () => s });
  r.run(0.1);
  assert.deepEqual([s.ls.selectstart.size, s.ls.selectend.size], [1, 1], 'the session select is heard, its start and its end');
  r.house.moment(MOMENTS.c1);
  s.select('start'); s.select('end');
  r.run(0.1);
  assert.equal(r.help.card, 'c1', 'a trigger in the card\'s first moment is not the close');
  r.run(HELP.resistS + 0.3);
  s.select('start'); s.select('end');
  assert.equal(r.house.paused, true, 'still held while the press is routed, so nothing behind the card takes the press');
  r.run(0.05);
  assert.equal(r.help.card, null);
  assert.equal(r.help.stats().closedBy.trigger, 1);
  r.help.dispose();
  assert.deepEqual([s.ls.selectstart.size, s.ls.selectend.size], [0, 0]);
});

test('lane QUIET: a trigger held from before the card and let go after the second does not close it', () => {
  const s = fakeSession();
  const r = rig({ session: () => s });
  r.run(0.1);
  s.select('start');                       // he is already shooting
  cardUp(r);
  r.run(HELP.resistS + 0.5);
  s.select('end');                         // let go well after the second
  r.run(0.1);
  assert.equal(r.help.card, 'c4', 'the held trigger is not a press on the card');
  assert.equal(r.house.paused, true);
  s.select('start'); s.select('end');      // a fresh pull
  r.run(0.05);
  assert.equal(r.help.card, null, 'a fresh press after the second closes it');
  assert.equal(r.help.stats().closedBy.trigger, 1);
});

test('lane QUIET: a press begun inside the second never closes the card, on the trigger, the buttons, the card itself or the keys', () => {
  const s = fakeSession();
  const r = rig({ session: () => s });
  r.run(0.1);
  const shown = cardUp(r);
  // the trigger, pulled inside the second and let go after it
  r.run(HELP.resistS * 0.6);
  s.select('start');
  r.run(HELP.resistS * 0.6);
  assert.ok(r.c.t > shown + HELP.resistS, 'the second is over');
  s.select('end');
  r.run(0.1);
  assert.equal(r.help.card, 'c4', 'the trigger begun inside the second');
  // a ray press on the card, down inside a second and up after it
  r.help.closeCard('test');
  r.help.showCard('c3', 'test');   // another card, a second of its own
  r.run(HELP.fadeS + 0.05);
  const panel = r.help.panels()[0];
  const target = [...r.xr.targets].find((t) => t.object3D === panel.mesh);
  assert.ok(target, 'the card takes the rays');
  const mid = { x: 0.5, y: 0.5 };
  r.run(0.4);
  assert.equal(target.onRay({ phase: 'down', uv: mid, pointerId: 0 }), true, 'the ray lands on the card');
  r.run(HELP.resistS);
  target.onRay({ phase: 'up', uv: mid, pointerId: 0 });
  assert.equal(r.help.card, 'c3', 'the ray press begun inside the second');
  // a button and a key, pressed inside a new card's second
  r.help.closeCard('test');
  r.help.showCard('c2', 'test');   // straight after another card: shown at full at once, its second starts now
  r.run(0.05);
  r.run(HELP.resistS * 0.8);
  r.press('right', 'a');
  r.keys.press('Enter');
  assert.equal(r.help.card, 'c2', 'a button or a key inside the second');
  // after the second: each fresh press closes
  r.run(HELP.resistS * 0.25);
  r.press('right', 'a');
  assert.equal(r.help.card, null, 'a fresh button after the second');
  r.help.showCard('c3', 'test');
  r.run(HELP.fadeS + HELP.resistS + 0.1);
  const p3 = r.help.panels()[0];
  p3.onRay({ phase: 'down', uv: mid, pointerId: 9001 });   // the flat page's mouse, through panel.onRay
  p3.onRay({ phase: 'up', uv: mid, pointerId: 9001 });
  assert.equal(r.help.card, null, 'a fresh press on the card after the second');
  const by = r.help.stats().closedBy;
  assert.deepEqual([by.button, by.card, by.trigger || 0], [1, 1, 0]);
});

test('lane QUIET: the second runs from the card being fully shown, and Y still opens the options inside it', () => {
  const r = rig({ presenting: false });
  r.house.go('session');
  r.help.showCard('c3', 'moment');
  r.c.t += HELP.fadeS + HELP.resistS + 0.2;   // time passed with no frame: the card was never drawn in
  r.run(0.05);                                 // its first frame: fading in now
  r.keys.press('Enter');
  assert.equal(r.help.card, 'c3', 'not fully shown yet, so the second has not started');
  r.run(HELP.fadeS + 0.05);
  r.run(HELP.resistS - 0.2);
  r.keys.press('Enter');
  assert.equal(r.help.card, 'c3', 'inside the second after it was fully shown');
  r.keys.press('y');
  assert.equal(r.help.optionsOpen, true, 'Y opens the options at any time');
  assert.equal(r.help.card, null);
  r.keys.press('y');
  r.help.showCard('c4', 'test');
  r.run(HELP.fadeS + HELP.resistS + 0.1);
  r.keys.press('Enter');
  assert.equal(r.help.card, null, 'a fresh key after the second');
});

test('when the player puts the controllers down the open card and the menu are redrawn for hands', () => {
  const session = { inputSources: HELD.quest3, addEventListener() {}, removeEventListener() {} };
  const r = rig({ session: () => session });
  r.house.go('drift');
  r.help.showCard('c2', 'test');
  r.run(0.6);
  assert.ok(squash(texts).includes('push the stick left or right'));
  session.inputSources = HELD.hands;
  texts.length = 0;
  r.run(0.8);
  assert.equal(r.help.card, 'c2', 'the card stays up');
  assert.ok(squash(texts).includes('pinch thumb and finger to keep the picture') && !squash(texts).includes('stick'), squash(texts));
  assert.ok(!texts.some((t) => t.s === 'Y'), 'no Y key for hands: the yellow line is pinched');
  r.help.closeCard('test');
  texts.length = 0;
  r.help.openOptions();
  r.run(0.4);
  assert.ok(squash(texts).includes('point at a row, then pinch thumb and finger'));
  assert.ok(!squash(texts).includes('again to close the options menu'), 'no button to name: the close row is the way');
  r.help.dispose();
  setDevice(QUEST);
});
