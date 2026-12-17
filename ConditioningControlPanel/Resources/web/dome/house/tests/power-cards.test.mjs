// Pass 22, lane CARDS: three moment cards in Play (c5 the Stillness ready, c6 the first Rush, c7 the Laser ready), a
// recap card from the options menu's help row, and the house's both-grips shortcut switched off while a level plays.
// The cards' numbers are pinned here to the cut contract's constants, so a later tuning never leaves a card lying.
// The Laser is lane BLADE's: until it merges its constants are read behind a guard and its state is a test double.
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
const { createHouse, COPY, MOMENTS, CARD_FOR_MOMENT, CARD_IDS, POWER_CARD_IDS, RECAP_ID, SEEN_KEY, helpCardFor } = await import('../contract.js');
const { mountHelp } = await import('../help/index.js');
const { optionRows, rowsKey } = await import('../help/options.js');
const { cardLayout, countLine } = await import('../help/cards.js');
const { runsOf, plainOf, phraseOf, glyphOf, colorOf, INK, QUEST, DESK, GAZE, detectDevice } = await import('../help/device.js');
const { drawGlyph } = await import('../help/glyphs.js');
const { createMoments, gripsGoHome, POWER, GRIPS_S } = await import('../flow.js');
const cutC = await import('../../cut/core/contract.js');
const flowC = await import('../../cut/core/flow.js');
const { STILL, RUSH, MULT } = cutC;
// lane BLADE's LASER (landed with the pass 22 merge): c7's bars pin to the real constant
const LASER = cutC.LASER;
const LASER_BARS = LASER.bars;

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
function fakeXr() {
  const subs = {};
  const rig = new THREE.Group();
  const head = new THREE.PerspectiveCamera(90, 1, 0.05, 100);
  const headLocked = new THREE.Group(), rigLocked = new THREE.Group();
  rig.add(head); rig.add(headLocked); rig.add(rigLocked);
  const targets = new Set();
  return { presenting: true, rig, head, headLocked, rigLocked, targets,
    on(ev, fn) { (subs[ev] || (subs[ev] = new Set())).add(fn); return () => subs[ev].delete(fn); },
    emit(ev, arg) { for (const f of [...(subs[ev] || [])]) f(arg); },
    addRayTarget(t) { targets.add(t); return () => targets.delete(t); } };
}
function fakeDome() {
  const subs = {};
  return { on(ev, fn) { (subs[ev] || (subs[ev] = new Set())).add(fn); return () => subs[ev].delete(fn); },
    emit(ev, arg) { for (const f of [...(subs[ev] || [])]) f(arg); } };
}
function rig({ storage = memStore() } = {}) {
  const c = { t: 100 };
  const xr = fakeXr();
  const house = createHouse({ storage });
  const camera = new THREE.PerspectiveCamera(75, 16 / 9, 0.05, 60);
  const keys = { addEventListener() {}, removeEventListener() {} };
  const help = mountHelp({ THREE, kit, house, dome: fakeDome(), xr, camera, createCanvas: stubCanvas, now: () => c.t, onFrame: () => () => {},
    keyTarget: keys, flatPointer: false, userAgent: '' });
  const run = (s, dt = 0.05) => { for (let k = 0; k < Math.round(s / dt); k++) { c.t += dt; help.frame(dt); } };
  return { c, house, help, run, storage };
}
const ctx = stubCanvas(8, 8).getContext('2d');
const POWER_IDS = [...POWER_CARD_IDS, RECAP_ID];
const said = (text, control, d) => plainOf(runsOf(text, control, d));
const cardText = (id) => [COPY.cards[id].title, COPY.cards[id].lede || '', ...COPY.cards[id].rules.map((r) => r[1])].join(' | ');

// ---- the contract ----
test('three power-up cards beside the four, each on its own Play moment; the four keep their count line', () => {
  assert.deepEqual([...CARD_IDS], ['c1', 'c2', 'c3', 'c4'], 'CARD_IDS stays four, so the count line still says "of 4"');
  assert.deepEqual([...POWER_CARD_IDS], ['c5', 'c6', 'c7']);
  assert.equal(MOMENTS.c5, 'play-still-ready');
  assert.equal(MOMENTS.c6, 'play-first-rush');
  assert.equal(MOMENTS.c7, 'play-laser-ready');
  for (const id of POWER_CARD_IDS) { assert.equal(CARD_FOR_MOMENT[MOMENTS[id]], id); assert.equal(countLine(id), null, id + ' has no count line'); }
  assert.equal(countLine('c4'), '4 of 4');
  assert.equal(countLine(RECAP_ID), null);
  for (const id of POWER_IDS) assert.equal(COPY.cards[id].resume, 'the level', id);
  assert.equal(helpCardFor('play'), RECAP_ID);
  assert.equal(helpCardFor('drift'), 'c2', 'every other place unchanged');
});

test('the four pause cards c1 to c4 keep their words exactly', () => {
  assert.equal(COPY.cards.c4.title, 'shoot what the music throws');
  assert.equal(COPY.cards.c4.lede, 'every level is a video from the Deeper catalogue');
  assert.deepEqual(COPY.cards.c4.rules.map((r) => r.join(':')), [
    'aim:{} a bubble, a word or a card flying in the air', 'trigger:{} to shoot the bubble, word or card',
    'info:a shot on the beat of the music scores a perfect', 'info:a bubble shot up close gives a stronger effect than a bubble shot far away']);
  assert.equal(COPY.cards.c1.title, 'before you pick');
  assert.equal(COPY.cards.c2.rules.length, 4);
  assert.equal(COPY.cards.c3.title, 'that was the Deeper show');
});

test('the power-up cards are kept as seen (once per player); the recap never is', () => {
  const st = memStore();
  const h = createHouse({ storage: st });
  for (const id of POWER_CARD_IDS) { assert.equal(h.seen(id), false); h.markSeen(id); assert.equal(h.seen(id), true); }
  h.markSeen(RECAP_ID);
  assert.equal(h.seen(RECAP_ID), false, 'the recap is never marked seen');
  const again = createHouse({ storage: st });
  for (const id of POWER_CARD_IDS) assert.equal(again.seen(id), true, id + ' kept across a page load');
  assert.deepEqual(JSON.parse(st.getItem(SEEN_KEY)).sort(), ['c5', 'c6', 'c7']);
});

// ---- the numbers, pinned to the cut contract ----
test('every number a card states is the cut contract\'s: STILL, RUSH, MULT and the Laser', () => {
  const c5 = cardText('c5'), c6 = cardText('c6'), c7 = cardText('c7'), rc = cardText(RECAP_ID);
  assert.ok(c5.includes(`stop the targets for ${STILL.beats} beats`), 'c5 hold length');
  assert.ok(c5.includes(`up to ${STILL.maxMarks} targets`), 'c5 marks');
  assert.ok(c5.includes(`when the ${STILL.beats} beats end`), 'c5 release');
  assert.ok(STILL.markStep > 0, 'each mark worth more than the one before');
  assert.ok(c6.includes(`${RUSH.hits} hits in a row start a Rush`), 'c6 lede');
  assert.ok(c6.includes(`a Rush lasts ${RUSH.bars} bars`), 'c6 length');
  assert.ok(c6.includes(`every hit scores x${MULT.top}`), 'c6 multiplier');
  assert.ok(c6.includes(`takes ${RUSH.missBars} bar away`), 'c6 a miss');
  assert.ok(RUSH.hitBeats > 0, 'every hit adds time');
  const names = RUSH.buffs.slice();   // pass 32 (lane SHOW): the buffs' names lowercase on the cards
  assert.ok(c6.includes(`${names[0]}, ${names[1]} or ${names[2]}`), 'c6 the buffs in turn');
  assert.ok(c7.includes(`draw the laser for ${LASER_BARS} bars`), 'c7 the laser\'s length');
  assert.ok(rc.includes(`the targets stop for ${STILL.beats} beats`), 'recap hold');
  assert.ok(rc.includes(`${RUSH.hits} hits in a row start a Rush: ${RUSH.bars} bars at x${MULT.top} with ${names[0]}, ${names[1]} or ${names[2]} shots`), 'recap Rush');
  // every digit on a power-up card is one of the pinned numbers
  const allowed = new Set([STILL.beats, STILL.maxMarks, RUSH.hits, RUSH.bars, MULT.top, RUSH.missBars, LASER_BARS].map(String));
  for (const id of POWER_IDS) for (const n of cardText(id).match(/\d+/g) || []) assert.ok(allowed.has(n), id + ' states an unpinned number ' + n);
});

test('the copy voice: lowercase but for the names, no em or en dash, no exclamation, names the thing', () => {
  const names = /\b(Stillness|Rush|Chain|Pierce|Stream|Space|F|Y)\b/g;
  for (const id of POWER_IDS) {
    const t = cardText(id);
    assert.ok(!/[–—!]/.test(t), id);
    assert.equal(t.replace(names, '').replace(/\[[^\]]*\]/g, '').toLowerCase(), t.replace(names, '').replace(/\[[^\]]*\]/g, ''), id + ' lowercase');
    assert.ok(!/\b(it|this)\b/i.test(t), id + ' names the thing, never it or this: ' + t);
  }
  for (const k of ['gripL', 'gripR']) for (const v of Object.values(COPY.controls[k])) if (v != null) assert.ok(!/[–—!]/.test(v));
  assert.equal(COPY.options.helpPlay, 'show the controls and power-ups');
});

// ---- devices and glyphs ----
test('each rule has its glyph and colour; on hands and gaze the grip rules drop out', () => {
  assert.deepEqual(glyphOf('gripL', QUEST), { name: 'grip', dir: 'l' });
  assert.deepEqual(glyphOf('gripR', QUEST), { name: 'grip', dir: 'r' });
  assert.deepEqual(glyphOf('gripL', DESK), { name: 'spacebar' });
  assert.deepEqual(glyphOf('gripR', DESK), { name: 'key', key: 'F' });
  assert.deepEqual(glyphOf('swing', QUEST), { name: 'swing' });
  assert.equal(colorOf('gripL'), INK.still);
  assert.equal(colorOf('gripR'), INK.laser);
  assert.equal(colorOf('swing'), INK.laser);
  assert.notEqual(INK.still, INK.options, 'the Stillness is not the options yellow');
  assert.equal(new Set(Object.values(INK)).size, Object.keys(INK).length, 'one colour per control');
  assert.equal(said('{} to draw the laser for 4 bars', 'gripR', QUEST), 'squeeze the right grip to draw the laser for 4 bars');
  assert.equal(said('{} to stop the targets for 4 beats', 'gripL', DESK), 'press Space to stop the targets for 4 beats');
  const hands = detectDevice({ presenting: true, sources: [{ hand: {}, profiles: [] }] });
  assert.equal(hands.kind, 'hands');
  assert.equal(phraseOf('gripL', hands), null);
  assert.equal(phraseOf('gripR', GAZE), null);
  assert.equal(phraseOf('trigger', hands), '[pinch] thumb and finger', 'every other control as before');
  assert.equal(phraseOf('look', hands), '[look] at');
  const L = cardLayout(ctx, RECAP_ID, { kit, dev: hands });
  assert.equal(L.rules.length, COPY.cards[RECAP_ID].rules.length - 2, 'the recap without its two grip rules on hands');
  // every glyph draws into the stub without throwing
  for (const g of [glyphOf('gripL', QUEST), glyphOf('gripR', QUEST), glyphOf('gripL', DESK), glyphOf('gripR', DESK), glyphOf('swing', QUEST)]) {
    assert.doesNotThrow(() => drawGlyph(ctx, g, 0, 0, 64, INK.laser));
  }
});

test('the card layouts: nothing overlaps, and the recap is at most 1.5 times the height of c4', () => {
  for (const dev of [QUEST, DESK]) {
    const h4 = cardLayout(ctx, 'c4', { kit, dev }).H;
    for (const id of POWER_IDS) {
      const L = cardLayout(ctx, id, { kit, dev });
      let last = L.title.y + L.title.h;
      if (L.lede) { assert.ok(L.lede.y >= last); last = L.lede.y + L.lede.h; }
      for (const r of L.rules) { assert.ok(r.y >= last, id + ' rule below the one before'); last = r.y + r.h; }
      assert.ok(L.foot.y >= last && L.y.y >= L.foot.y + L.foot.h, id + ' foot then the Y line');
      assert.ok(L.y.y + L.y.h <= L.H - L.m, id + ' inside the plate');
      assert.equal(L.rules.length, COPY.cards[id].rules.length, id + ' every rule on a device with grips');
      assert.ok(L.H <= h4 * 1.5, `${id} on ${dev.kind}: ${L.H} against c4 ${h4}`);
    }
  }
});

// ---- HELP shows them ----
test('a power-up moment shows its card once, paused, with its words; Play\'s help row shows the recap', () => {
  const r = rig();
  r.house.go('play');
  texts.length = 0;
  r.house.moment(MOMENTS.c5);
  assert.equal(r.help.card, 'c5');
  assert.equal(r.house.paused, true);
  assert.equal(r.house.seen('c5'), true);
  r.run(0.4);
  const all = texts.map((t) => t.s).join(' ').replace(/\s+/g, ' ');
  assert.ok(all.includes(COPY.cards.c5.title));
  assert.ok(all.includes('squeeze the left grip'));
  r.run(1.5);
  r.help.closeCard('got');
  assert.equal(r.house.paused, false);
  r.house.moment(MOMENTS.c5);
  assert.equal(r.help.card, null, 'never twice');
  // the options menu in Play: the help row says what it shows, and shows the recap, which is never kept as seen
  const rows = optionRows('play');
  assert.equal(rows.find((x) => x.key === 'help').label, COPY.options.helpPlay);
  assert.equal(optionRows('session').find((x) => x.key === 'help').label, COPY.options.help);
  assert.notEqual(rowsKey(optionRows('play')), rowsKey(optionRows('session')), 'the menu is rebuilt between a session and Play');
  r.help.openOptions();
  r.help.pick('help');
  assert.equal(r.help.card, RECAP_ID);
  assert.equal(r.house.seen(RECAP_ID), false);
  r.run(1.6);
  r.help.closeCard('got');
  r.help.openOptions(); r.help.pick('help');
  assert.equal(r.help.card, RECAP_ID, 'the recap shows every time it is asked for');
});

// ---- when the moments come (house/flow.js) ----
const PV = (o = {}) => ({ allowed: true, grip: true, ready: false, on: false, catching: false, rush: false, rushAge: 0, barS: 2.4, laserReady: false, laserOn: false, ...o });
function moments(seen = new Set()) {
  const said = [];
  const m = createMoments({ moment: (n) => said.push(n), seen: (id) => seen.has(id) });
  m.enter('play');
  const step = (s, v, dt = 1 / 30) => { for (let i = 0; i < Math.round(s / dt); i++) { m.run(dt); m.power(v); } };
  return { m, said, step };
}

test('c5 comes POWER.readyAfterS after the Stillness is ready, while it stays ready; c7 the same for the Laser', () => {
  assert.equal(POWER.readyAfterS, 0.8);
  let t = moments();
  t.step(0.7, PV({ ready: true }));
  assert.deepEqual(t.said, []);
  t.step(0.2, PV({ ready: true }));
  assert.deepEqual(t.said, [MOMENTS.c5]);
  t = moments();
  t.step(0.5, PV({ ready: true })); t.step(0.1, PV()); t.step(0.5, PV({ ready: true }));
  assert.deepEqual(t.said, [], 'ready again: the wait starts over');
  t = moments();
  t.step(1, PV({ laserReady: true }));
  assert.deepEqual(t.said, [MOMENTS.c7]);
});

test('never in a hold, its catch-up or a lit laser; a refused moment is not used up and comes at the next chance', () => {
  for (const busy of [{ on: true }, { catching: true }, { laserOn: true }]) {
    const t = moments();
    t.step(2, PV({ ready: true, ...busy }));
    assert.deepEqual(t.said, [], JSON.stringify(busy));
    t.step(0.1, PV({ ready: true }));
    assert.deepEqual(t.said, [MOMENTS.c5], 'once the room is free again');
  }
  const t = moments();
  t.step(2, PV({ ready: true, allowed: false }));
  assert.deepEqual(t.said, [], 'not while the room is held or outside a level');
});

test('POWER.gapS of running time after the run\'s last card, any card; a paused frame adds no running time', () => {
  assert.equal(POWER.gapS, 20);
  const t = moments();
  t.step(1, PV());
  t.m.card();                     // c4 was up
  t.m.run(0); t.m.run(0);         // paused frames
  t.step(POWER.gapS - 1, PV({ ready: true }));
  assert.deepEqual(t.said, [], 'inside the gap');
  t.step(1.1, PV({ ready: true }));
  assert.deepEqual(t.said, [MOMENTS.c5], 'after the gap, the Stillness still ready');
  // a power-up card starts its own gap: the Laser ready just after waits 20 s
  t.step(POWER.gapS - 1, PV({ laserReady: true }));
  assert.equal(t.said.length, 1);
  t.step(1.1, PV({ laserReady: true }));
  assert.deepEqual(t.said, [MOMENTS.c5, MOMENTS.c7]);
});

test('c5 before c7 before c6 when they are due together; a seen card never comes again', () => {
  // all three due on the same frame
  const t = moments();
  t.step(0.9, PV({ ready: true, laserReady: true, on: true }));   // held back by a hold, so all three come due together
  t.step(0.2, PV({ ready: true, laserReady: true, rush: true, rushAge: 1.7 }));
  assert.deepEqual(t.said, [MOMENTS.c5]);
  const u = moments(new Set(['c5']));
  u.step(0.9, PV({ ready: true, laserReady: true, on: true }));   // held back by a hold, so all three come due together
  u.step(0.2, PV({ ready: true, laserReady: true, rush: true, rushAge: 1.7 }));
  assert.deepEqual(u.said, [MOMENTS.c7]);
  const w = moments(new Set(['c5', 'c7', 'c6']));
  w.step(3, PV({ ready: true, laserReady: true, rush: true, rushAge: 1.7 }));
  assert.deepEqual(w.said, []);
});

test('c6 comes POWER.rushAfterS into a Rush and only inside its first bar (at least POWER.rushWindowS long)', () => {
  let t = moments();
  t.step(0.1, PV({ rush: true, rushAge: 1.5 }));
  assert.deepEqual(t.said, []);
  t.step(0.1, PV({ rush: true, rushAge: 1.7 }));
  assert.deepEqual(t.said, [MOMENTS.c6]);
  t = moments();
  t.step(0.1, PV({ rush: true, rushAge: 3, barS: 2.4 }));
  assert.deepEqual(t.said, [], 'past the first bar: wait for the next Rush');
  t = moments();
  t.step(0.1, PV({ rush: true, rushAge: 2.2, barS: 1.4 }));
  assert.deepEqual(t.said, [MOMENTS.c6], 'a fast song: the window is POWER.rushWindowS past rushAfterS');
});

test('without a grip (hands, gaze) c5 and c7 never come; c6 still does', () => {
  const t = moments();
  t.step(2, PV({ grip: false, ready: true, laserReady: true }));
  assert.deepEqual(t.said, []);
  t.step(0.1, PV({ grip: false, rush: true, rushAge: 1.7 }));
  assert.deepEqual(t.said, [MOMENTS.c6]);
});

test('a new run starts the clocks again and forgets the last card; each moment once a run', () => {
  const t = moments();
  t.step(1, PV({ ready: true }));
  assert.equal(t.said.length, 1);
  t.step(30, PV({ ready: true }));
  assert.equal(t.said.length, 1, 'once a run even when the card was not kept as seen');
  t.m.newRun();
  t.step(1, PV({ ready: true }));
  assert.equal(t.said.length, 2);
});

// ---- both grips held ----
test('both grips held go back to the doors from Drift and a Session, never while a level plays', () => {
  assert.equal(GRIPS_S, 1);
  assert.equal(gripsGoHome('drift'), true);
  assert.equal(gripsGoHome('session'), true);
  assert.equal(gripsGoHome('play'), false);
  assert.equal(gripsGoHome('doors'), false);
});

test('a card opened mid-level carries on with the level; c1 to c3 keep "start ... again", c4 carries on (pass 32)', async () => {
  const { footLine } = await import('../help/cards.js');
  assert.equal(COPY.cardFoot, '{} to close this card and start {resume} again');
  assert.equal(COPY.cardFootOn, '{} to close this card and carry on with {resume}');
  for (const dev of [QUEST, DESK, GAZE]) {
    const verb = phraseOf('trigger', dev);
    for (const id of [...POWER_CARD_IDS, RECAP_ID]) {
      assert.equal(COPY.cards[id].carryOn, true, id);
      assert.equal(plainOf(runsOf(verb, 'trigger', dev)) + ' to close this card and carry on with the level', footLine(id, dev), `${id} ${dev.kind}`);
    }
    for (const id of CARD_IDS.filter((i) => i !== 'c4')) {
      assert.ok(!COPY.cards[id].carryOn, id);
      assert.ok(footLine(id, dev).endsWith(` to close this card and start ${COPY.cards[id].resume} again`), `${id} ${dev.kind}`);
    }
    // pass 32 (lane SHOW): the level carries on behind c4, so its foot says so
    assert.equal(COPY.cards.c4.carryOn, true);
    assert.ok(footLine('c4', dev).endsWith('to close this card and carry on with the level'));
  }
});
