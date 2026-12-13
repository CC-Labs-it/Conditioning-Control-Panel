// node --test dome/cut/tests/hud-board.test.mjs   pass 22 (lane SCORE): the streak rule (round 13, cut.streak and
// 'streak'), the scoreboard over the video (hud/board.js: where it hangs, its tiers on the room's LADDER, the bank that
// pours the chip into the total, a lost streak read softly) mounted in the hud with three.js and a canvas stand-in, and
// the room drawn in round the targets as the streak builds (sync/room.js focusOf, sync/react.js). No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, makeGrid, RUSH } from '../core/contract.js';
import { LADDER, focusOf, FOCUS, boardKnob } from '../sync/room.js';
import { createReact } from '../sync/react.js';
import { faceDeg } from '../sync/heart.js';
import { BOARD, BOARD_LAYOUT, boardPlace, tierOf, createBank, swellAt, powerRow, boardSockets, readySign, PLATE_TOP, TONGUE_BASE } from '../hud/board.js';
import { READY, breathOf } from '../play/readyFx.js';
import { hazeBus } from '../haze/bus.js';

class Ctx2D {
  constructor(c) { this.canvas = c; this.font = ''; this.texts = []; }
  measureText(s) { return { width: String(s).length * 20 }; }
  fillText(s) { this.canvas.texts.push(String(s)); }
}
for (const m of ['clearRect', 'fillRect', 'strokeText', 'drawImage', 'save', 'restore', 'beginPath', 'closePath', 'moveTo', 'lineTo', 'arc', 'arcTo', 'fill', 'stroke', 'clip']) Ctx2D.prototype[m] = function () {};
Ctx2D.prototype.createLinearGradient = () => ({ addColorStop() {} });
class FakeCanvas { constructor(w = 1, h = 1) { this.width = w; this.height = h; this.texts = []; } getContext() { return new Ctx2D(this); } }
globalThis.OffscreenCanvas = FakeCanvas;
globalThis.document = { createElement: () => new FakeCanvas() };

const webRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { mount } = await import('../hud/index.js');

// ---- the rule ---------------------------------------------------------------------------------------------------
function rules() {
  const cut = createCut();
  const clock = { t: 0 };
  cut.setGrid(makeGrid({ bpm: 120, offset: 0 }));
  cut.setClock(() => clock.t);
  cut.setPhase('play');
  const told = [];
  cut.on('streak', (e) => told.push({ ...e }));
  const go = (t) => { while (clock.t < t - 1e-9) { clock.t = Math.min(t, clock.t + 0.05); cut.tick(0.05); } };
  const hit = (onBeat = true, kind = 'pop', by = 'ray') => cut.emit(kind, { id: 'x', t: clock.t, onBeat, point: { x: 0, y: 0, z: -3 }, by });
  const miss = () => cut.emit('shot', { hand: 'right', t: clock.t, hit: null });
  return { cut, clock, told, go, hit, miss };
}

test('pass 27: the streak counts every hit whatever destroyed it; a press that hits nothing keeps it, being hit loses it', () => {
  const { cut, told, hit, miss } = rules();
  assert.deepEqual({ ...cut.streak }, { n: 0 });
  hit(); hit(false); hit(true, 'cut'); hit(true, 'wordcut'); hit(true, 'pop', 'chain'); hit(true, 'pop', 'still');
  assert.equal(cut.streak.n, 6);
  assert.deepEqual(told.map((e) => e.dir), ['up', 'up', 'up', 'up', 'up', 'up']);
  assert.deepEqual(told[5], { n: 6, dir: 'up', was: 5 });
  cut.emit('pop', { id: 'g', by: 'gaze', onBeat: false });   // a bubble the gaze popped is not a hit and loses nothing
  assert.equal(cut.streak.n, 6);
  miss(); miss();   // pass 27: a press that hits nothing no longer ends the streak
  assert.equal(cut.streak.n, 6);
  assert.equal(told.length, 6, 'and tells nothing');
  cut.emit('pop', { id: 'e', by: 'edge', onBeat: false });   // a bubble goes off by itself at the edge: the player is hit
  assert.equal(cut.streak.n, 0);
  assert.deepEqual(told[told.length - 1], { n: 0, dir: 'lost', was: 6, by: 'bubble' });
  hit(); hit(); hit();
  cut.emit('miss', { id: 'c', kind: 'card' });   // a card arrives uncut: the player is hit
  assert.equal(cut.streak.n, 0);
  assert.deepEqual(told[told.length - 1], { n: 0, dir: 'lost', was: 3, by: 'card' });
  cut.emit('miss', { id: 'b', kind: 'bubble' });   // only a card's 'miss' is a hit taken
  const n = told.length;
  cut.emit('miss', { id: 'c2', kind: 'card' });   // nothing to lose: no event
  cut.emit('pop', { id: 'e2', by: 'edge', onBeat: false });
  assert.equal(told.length, n);
  cut.emit('shot', { hand: 'right', hit: null, auto: true });   // a Stream shot's miss costs nothing
  assert.equal(told.length, n);
});

test('pass 27: being hit costs nothing in a hold or its catch-up; in a Rush and while a laser runs it ends the streak, a miss never does', () => {
  const { cut, hit, miss, go, clock } = rules();
  cut.flowDev({ charge: true }); go(0.1);
  for (let i = 0; i < 5; i++) hit();
  assert.ok(cut.stillStart('right'));
  miss();
  cut.emit('pop', { id: 'e', by: 'edge', onBeat: false });
  cut.emit('miss', { id: 'c', kind: 'card' });
  assert.equal(cut.streak.n, 5, 'a hold');
  while (cut.still.on) go(clock.t + 0.05);
  assert.ok(cut.still.catching, 'the catch-up');
  cut.emit('pop', { id: 'e', by: 'edge', onBeat: false });
  cut.emit('miss', { id: 'c', kind: 'card' });
  assert.equal(cut.streak.n, 5, 'the catch-up');
  go(clock.t + 6);
  cut.flowDev({});
  for (let i = 0; i < RUSH.hits; i++) hit();
  assert.ok(cut.buff.on);
  miss();
  assert.equal(cut.streak.n, 5 + RUSH.hits, 'a miss in a Rush');
  const step = cut.mult.step;
  cut.emit('miss', { id: 'c', kind: 'card' });
  assert.equal(cut.streak.n, 0, 'a card that arrives uncut in a Rush ends the streak');
  assert.ok(cut.buff.on, 'the Rush runs on');
  assert.equal(cut.mult.step, step, 'and the multiplier is left alone');
  // lane BLADE's laser, as the contract names it (arriving at the merge)
  const r = rules();
  for (let i = 0; i < 4; i++) r.hit();
  r.cut.laser = { ready: false, charge: 0, on: true, since: 0, until: 9, left: 1 };
  r.miss();
  assert.equal(r.cut.streak.n, 4, 'a miss while the laser runs');
  r.cut.laser.on = false;
  r.miss();
  assert.equal(r.cut.streak.n, 4, 'a miss with no laser');
  assert.equal(r.cut.buff.count, 4, 'the count toward a Rush is kept too');
  r.cut.emit('pop', { id: 'e', by: 'edge', onBeat: false });
  assert.equal(r.cut.streak.n, 0);
  assert.equal(r.cut.buff.count, 0, 'the count toward a Rush ends with the streak');
});

test('round 13: no streak in a theater mode, in a take, with flow=off, and a fresh run starts at 0 without an event', () => {
  for (const set of [(c) => c.setMode('watch'), (c) => c.setRecording(true), (c) => c.setFlow(false)]) {
    const { cut, hit } = rules();
    set(cut); hit(); hit();
    assert.equal(cut.streak.n, 0);
  }
  const { cut, hit, told } = rules();
  hit(); hit(); hit();
  const n = told.length;
  cut.reset();
  assert.equal(cut.streak.n, 0);
  assert.equal(told.length, n);
});

// ---- the board, pure --------------------------------------------------------------------------------------------
test('pass 23: the board hangs ABOVE portrait, landscape and lowered pictures, clear of the top edge, behind every target', () => {
  for (const aspect of [9 / 16, 16 / 9, 1]) {
    const f = faceDeg(aspect);
    const p = boardPlace(f, 5);
    assert.equal(p.az, 0);
    assert.equal(p.el, f.hi + BOARD.gapDeg + BOARD.hDeg / 2);
    assert.ok(p.el - BOARD.hDeg / 2 >= f.hi + 1, 'its foot clear of the picture\'s top edge (aspect ' + aspect + ')');
    assert.ok(p.el - BOARD.hDeg / 2 <= f.hi + 2, 'and close over it');
    assert.ok(p.dist > 4.6 && p.dist < 5, 'behind the farthest target (4.6 m), in front of the picture');
    // a larger ui size grows the board about its middle: its foot stays clear
    const big = boardPlace(f, 5, undefined, BOARD, 1.3);
    assert.ok(big.el - 1.3 * BOARD.hDeg / 2 >= f.hi + 1);
  }
  // lowered (lane READY's lower screen): the board comes down with the picture, still above it
  const f = faceDeg(9 / 16), low = { ...f, el: f.el - 8, lo: f.lo - 8, hi: f.hi - 8 };
  const a = boardPlace(f, 5), b = boardPlace(low, 5);
  assert.ok(Math.abs(a.el - b.el - 8) < 1e-9);
  assert.ok(b.el - BOARD.hDeg / 2 >= low.hi);
  // a screen tilted overhead: never past maxEl
  assert.ok(boardPlace({ ...f, el: 80, hi: 90 }, 5).el <= BOARD.maxEl);
  // no face yet: the default picture's place
  assert.ok(Number.isFinite(boardPlace(null, NaN).el));
  const s = boardSockets(f, 5);
  assert.ok(s.left.az < -5 && s.right.az > 5 && s.left.el === s.right.el);
});

test('the tiers step with the room\'s LADDER, and a Rush is the top tier', () => {
  assert.equal(tierOf(1), 0);
  for (const [i, part] of [[1, 'wave'], [2, 'seams'], [3, 'floor'], [4, 'steam']]) {
    assert.equal(tierOf(LADDER[part][0]), i, part);
    assert.equal(tierOf(LADDER[part][0] - 1), i - 1, part + ' below');
  }
  assert.equal(tierOf(1, true), 4);
  assert.equal(BOARD.flameDeg[3], 3.4);   // pass 23: tongues over the plate's top edge (third pass 2.4 / 3.2 behind the tiles)
  assert.equal(BOARD.flameDeg[4], 4.8);
});

test('the bank: hits gather in the chip, it pours on the first beat 0.3 s after the last hit or on the bar line, and the total is never above the score', () => {
  const b = createBank();
  let score = 0;
  const steps = [];
  const at = (t, add) => { score += add || 0; b.step(1 / 60, score, t); steps.push([b.total, b.chip, score]); };
  at(0, 0);
  at(1.0, 120);
  assert.equal(b.chip, 120); assert.equal(b.total, 0);
  assert.equal(b.beat(1.1, false), false, 'too soon after the hit');
  assert.equal(b.beat(1.5, false), true, 'the first beat after 0.3 s');
  for (let t = 1.5; t < 2; t += 1 / 60) at(t);
  assert.equal(b.total, 120); assert.equal(b.chip, 0);
  at(2.0, 80);
  assert.equal(b.beat(2.05, true), true, 'a bar line pours at once');
  // in a Stillness's release the chip waits for the last mark
  for (let t = 2.05; t < 2.6; t += 1 / 60) at(t);
  b.hold(true);
  at(3.0, 50); at(3.3, 75);
  assert.equal(b.beat(4, true), false, 'held through the release');
  b.pourNow();
  at(4.01);
  assert.ok(b.pouring);
  for (let t = 4.01; t < 4.6; t += 1 / 60) at(t);
  assert.equal(b.total, 325);
  // a new run (a lower score)
  score = 0; at(10);
  assert.equal(b.total, 0); assert.equal(b.chip, 0);
  for (const [tot, chip, s] of steps) { assert.ok(tot <= s, 'total ' + tot + ' over ' + s); assert.equal(tot + chip, s); }
});

test('every swell rises over 0.3 s at least, and nothing about the board is drawn as added light', async () => {
  assert.equal(swellAt(0), 0);
  assert.ok(swellAt(0.1) < 0.3);
  assert.ok(swellAt(BOARD.riseS) > 0.99);
  assert.equal(swellAt(BOARD.riseS + BOARD.fallS), 0);
  assert.ok(BOARD.riseS >= 0.3 && BOARD.fallS >= 0.3 && BOARD.tierUpS >= 0.3 && BOARD.tierDownS >= 0.3 && BOARD.pipsOutS >= 0.3);
  assert.ok(FOCUS.slewS >= 0.3);
  const { h, field } = await setupHud();
  field.traverse((o) => { if (o.isMesh && o.name.startsWith('cut-hud-board')) assert.notEqual(o.material.blending, THREE.AdditiveBlending, o.name); });
  h.dispose();
});

test('pass 23: the plate is lighter over the dome and still holds the digits, in the fixed ink whatever the tier or tone', async () => {
  assert.ok(BOARD.plateA >= 0.7 && BOARD.plateA < 0.85, 'plate cover ' + BOARD.plateA);
  const { h, field } = await setupHud();
  const plate = field.getObjectByName('cut-hud-board-plate');
  const src = plate.material.fragmentShader;
  assert.ok(src.includes('over(uInk, inside(plate, 0.35) * ' + BOARD.plateA.toFixed(3) + ')'), 'the plate is the ink at the cover');
  // white digits (#fff4fa) over the dome's brightest tile (the collage, dimmed by the room: linear 0.55 at the most)
  // under the plate: contrast at least 4.5 to 1 (linear luminance)
  const ink = 0.0045, bg = (1 - BOARD.plateA) * 0.55 + BOARD.plateA * ink;
  assert.ok((1 + 0.05) / (bg + 0.05) >= 4.5, 'contrast ' + ((1.05) / (bg + 0.05)).toFixed(2));
  h.dispose();
});

test('second pass: the board fades out over 0.3 s while the house is paused and comes back on resume', async () => {
  const { h, cut, run } = await setupHud();
  cut.setPhase('play'); run(2);
  let b = h.api.state().look.board;
  assert.equal(b.visible, true); assert.equal(b.alpha, 1);
  h.api.hush(0.15, true);
  b = h.api.state().look.board;
  assert.ok(b.alpha > 0.4 && b.alpha < 0.6, 'half way at 0.15 s: ' + b.alpha);
  h.api.hush(0.2, true);
  b = h.api.state().look.board;
  assert.equal(b.visible, false); assert.equal(b.draws, 0);
  run(0.1);   // a slowing frame while paused never shows it again
  assert.equal(h.api.state().look.board.visible, false);
  h.api.hush(0.15, false);
  b = h.api.state().look.board;
  assert.equal(b.visible, true); assert.ok(b.alpha > 0.4 && b.alpha < 0.6);
  h.api.hush(0.2, false);
  assert.equal(h.api.state().look.board.alpha, 1);
  h.dispose();
});

test('row 3: newest power-up wins (Stillness lights, a Rush bar, the laser read only when it is there)', () => {
  const cut = { still: { on: true, since: 5, left: 2 }, buff: { on: true, kind: 'pierce', since: 3, left: 0.4 } };
  const r = powerRow(cut, 6);
  assert.equal(r.kind, 'still'); assert.equal(r.name, 'stillness'); assert.ok(r.lights);
  cut.buff.since = 6;
  assert.equal(powerRow(cut, 6).name, 'pierce');
  assert.equal(powerRow(cut, 6).k, 0.4);
  cut.laser = { on: true, since: 7, until: 11 };
  const l = powerRow(cut, 9);
  assert.equal(l.name, 'laser'); assert.equal(l.k, 0.5);
  assert.equal(powerRow({ still: { on: false }, buff: { on: false } }, 0).kind, null);
});

// ---- the board, mounted in the hud ------------------------------------------------------------------------------
const dome = { preset: { palette: { accent: '#ff69b4', hot: '#ff1493', pale: '#ffe4f1', soft: '#e8c9ff', second: '#8a5cff' } }, on() { return () => {}; } };
const fakeSwitches = () => ({ option(n, c, f) { return f; }, onOption() { return () => {}; } });
async function setupHud(query = '') {
  const field = new THREE.Group();
  const cut = createCut();
  const clock = { t: 0 };
  cut.setGrid(makeGrid({ bpm: 120, sections: [{ t: 0, kind: 'intro', energy: 0.4 }] }));
  cut.setTrack({ id: 'x', duration: 120, capS: null });
  cut.setClock(() => clock.t);
  const h = await mount({ THREE, field, scene: field, dome, cut, boot: { switches: fakeSwitches() }, params: new URLSearchParams(query) });
  const run = (s, dt = 1 / 30) => { for (let i = 0; i < Math.round(s / dt); i++) { clock.t += dt; cut.tick(dt); h.frame(dt); } };
  return { h, cut, field, clock, run };
}
const visibleDraws = (field) => { let n = 0; field.traverse((o) => { if (o.isMesh && o.visible) { let p = o, vis = true; while (p) { if (!p.visible) vis = false; p = p.parent; } if (vis) n++; } }); return n; };

test('mounted: the board draws in two and the hud with it never draws more than today\'s; board=off is today\'s hud', async () => {
  const on = await setupHud(), off = await setupHud('board=off');
  for (const s of [on, off]) { s.cut.setPhase('play'); s.run(1); }
  // pass 27 (the join): the board's tongues (hud/boardFlames.js) stay in the scene until they were drawn once, to warm
  // their shader; no renderer runs here, so the test plays that one draw. At rest (x1) they then draw nothing.
  const flames = on.field.getObjectByName('cut-hud-board-flames');
  assert.ok(flames, 'the board carries its tongues'); assert.equal(flames.visible, true, 'in the scene for the warm-up draw');
  flames.onAfterRender(); on.run(0.2);
  assert.equal(flames.visible, false, 'no flame draw at rest');
  const a = on.h.api.state().look, b = off.h.api.state().look;
  assert.equal(a.board.visible, true); assert.equal(a.board.draws, 2);
  assert.equal(a.corner.draws, 0, 'no corner score with the board');
  assert.equal(a.ui.draws, 1, 'the foot keeps its song line only');
  assert.equal(b.board, null);
  assert.equal(b.corner.draws, 1); assert.equal(b.ui.draws, 2);
  // pass 23 (lane HUD): plus ONE for the charge rails on the picture's sides (the law allows 2 at rest)
  assert.equal(a.rails.draws, 1);
  // pass 27 (lane STREAK): plus TWO for the streak bar under the picture's foot (the bar, its digits)
  assert.equal(a.streakBar.draws, 2);
  assert.equal(b.streakBar, null, 'board=off builds no streak bar');
  assert.ok(visibleDraws(on.field) <= visibleDraws(off.field) + 3, visibleDraws(on.field) + ' > ' + visibleDraws(off.field) + ' + 3');
  assert.equal(off.field.getObjectByName('cut-hud-board'), undefined, 'board=off builds nothing');
  // no board in a theater run or a take
  on.cut.setMode('watch'); on.run(0.5);
  assert.equal(on.h.api.state().look.board.visible, false);
  on.cut.setMode('play'); on.cut.setRecording(true); on.run(0.5);
  assert.equal(on.h.api.state().look.board.visible, false);
  on.h.dispose(); off.h.dispose();
});

test('mounted: a lost streak of four or more sinks the board a tier for a moment; the bar shows every loss', async () => {
  const { h, cut, run, field } = await setupHud();
  cut.setPhase('play'); run(0.5);
  const shot = (i) => cut.emit('pop', { id: 'p' + i, onBeat: true, by: 'ray', point: { x: 0, y: 0, z: -3 } });
  for (let i = 0; i < 3; i++) shot(i);
  cut.emit('shot', { hand: 'right', hit: null });
  run(0.5);
  assert.equal(cut.streak.n, 3, 'pass 27: a missed shot keeps the streak');
  cut.emit('miss', { id: 'c', kind: 'card' });
  run(0.5);
  assert.equal(h.api.state().look.board.losts, 0, 'three: the board is silent');
  assert.equal(h.api.state().look.streakBar.losses, 1, 'the bar shows it');
  for (let i = 0; i < 10; i++) shot(i);
  run(0.5);
  cut.emit('pop', { id: 'e', by: 'edge', onBeat: false });
  run(0.6);
  assert.equal(h.api.state().look.board.losts, 1);
  assert.equal(h.api.state().look.streakBar.lostWas, 10);
  run(2);
  assert.equal(h.api.state().look.board.lost, null, 'gone after 1.6 s');
  assert.equal(h.api.state().look.streakBar.lost, -1, 'the bar has closed again');
  assert.equal(cut.streak.n, 0);
  h.dispose();
});

test('mounted: the gain chip pours into the total, which is never above the score; the pips follow the Rush count', async () => {
  const { h, cut, run } = await setupHud();
  cut.setPhase('play'); run(0.2);
  for (let i = 0; i < 5; i++) { cut.emit('pop', { id: 'p' + i, onBeat: true, by: 'ray' }); cut.score.score += 100; run(0.05); const b = h.api.state().look.board; assert.ok(b.total <= cut.score.score); }
  run(1.5);
  const b = h.api.state().look.board;
  assert.equal(b.total, 500); assert.equal(b.chip, 0);
  assert.ok(b.bank.pours >= 1);
  assert.equal(b.pips, 5);
  h.dispose();
});

test('mounted, pass 27: the streak bar fills a cell a hit, punches, is full and trembling in a Rush, and shows a loss', async () => {
  const { h, cut, run, field } = await setupHud();
  cut.setPhase('play'); run(0.6);
  const bar = () => h.api.state().look.streakBar;
  assert.ok(field.getObjectByName('cut-hud-streakbar'), 'built with the board');
  assert.equal(bar().visible, true); assert.equal(bar().n, 0); assert.equal(bar().digits, 0, 'no number at 0');
  const shot = (i) => cut.emit('pop', { id: 'p' + i, onBeat: true, by: 'ray', point: { x: 0, y: 0, z: -3 } });
  for (let i = 0; i < 5; i++) { shot(i); run(0.1); }
  run(0.6);
  assert.equal(bar().n, 5); assert.equal(bar().digits, 1); assert.equal(bar().punches, 5, 'a punch a hit');
  assert.ok(Math.abs(bar().fill - 5 / RUSH.hits) < 0.02, 'five cells: ' + bar().fill);
  assert.equal(bar().tremble, 0, 'steady until full');
  cut.emit('shot', { hand: 'right', hit: null }); run(0.3);
  assert.equal(bar().n, 5, 'a missed shot changes nothing on the bar'); assert.equal(bar().losses, 0);
  for (let i = 5; i < RUSH.hits; i++) { shot(i); run(0.1); }
  run(1);
  assert.ok(cut.buff.on, 'the Rush');
  assert.equal(bar().n, RUSH.hits); assert.equal(bar().digits, 2);
  assert.equal(bar().fill, 1); assert.equal(bar().full, 1, 'gold');
  assert.equal(bar().tremble, 1, 'trembling');
  let moved = 0, last = null;
  for (let i = 0; i < 12; i++) { run(1 / 30); const s = bar().shake; if (last && (s[0] !== last[0] || s[1] !== last[1])) moved++; last = s; }
  assert.ok(moved >= 10, 'the bar alone shakes every frame: ' + moved);
  assert.ok(field.getObjectByName('cut-hud-streakbar-digits').position.x === 0, 'the number stands still');
  // the player is hit: a card arrives uncut
  cut.emit('miss', { id: 'c', kind: 'card' }); run(0.4);
  assert.equal(bar().losses, 1); assert.equal(bar().lostWas, RUSH.hits); assert.equal(bar().n, 0);
  assert.ok(bar().crack > 0.9 && bar().slip > 0.5, 'cracked, its pieces apart');
  assert.ok(bar().fill < 0.6, 'running out');
  assert.equal(bar().tremble < 1, true, 'a broken bar does not tremble on');
  run(2);
  assert.equal(bar().lost, -1, 'closed again'); assert.equal(bar().crack, 0);
  // out of play the bar goes
  cut.setPhase('done'); run(0.6);
  assert.equal(bar().visible, false);
  h.dispose();
});

test('the room is drawn in round the targets as the streak builds, held while a laser runs, never past 0.8 dim', () => {
  const cut = createCut();
  cut.setPhase('play');
  assert.equal(focusOf(cut), 0);
  cut.streak.n = 6; assert.equal(focusOf(cut), 0.5);
  cut.streak.n = 30; assert.equal(focusOf(cut), 1);
  assert.equal(focusOf(cut, false), 0, 'board off');
  cut.laser = { on: true }; assert.equal(focusOf(cut), FOCUS.laser);
  cut.laser = null; cut.setMode('watch'); assert.equal(focusOf(cut), 0);
  assert.equal(boardKnob(new URLSearchParams('board=off')), 'off');
  assert.equal(boardKnob(new URLSearchParams('')), 'on');
  // the react: the dim adds a quarter of the focus, slewed, and never goes past 0.8
  const r = createReact();
  const E = { level: 0.5, kick: 0, bass: 0.5, mid: 0.5, high: 0.5 };
  const inp = (focus, roomDim) => ({ energy: E, beatS: 0.5, sinceBeat: 0.1, sinceBar: 0.1, barPos: 0, section: null, choice: 'soft', motion: 1, playing: true, roomDim, focus });
  for (let i = 0; i < 300; i++) r.step(1 / 60, inp(0, 0.34));
  const base = r.drive.dim;
  for (let i = 0; i < 300; i++) r.step(1 / 60, inp(1, 0.34));
  assert.ok(Math.abs(r.drive.dim - (base + 0.25)) < 0.02, base + ' -> ' + r.drive.dim);
  for (let i = 0; i < 300; i++) r.step(1 / 60, inp(1, 0.7));
  assert.ok(r.drive.dim <= 0.8 + 1e-9);
  for (let i = 0; i < 600; i++) r.step(1 / 60, inp(0, 0.34));
  assert.ok(Math.abs(r.drive.dim - base) < 0.02, 'the lights come back');
});

test('hazeBus untouched by the board (it only reads where the picture hangs)', () => {
  assert.equal(typeof hazeBus.heart.el, 'number');
});

// ---- third pass: the sockets are the heads-up ready signs ---------------------------------------------------------
test('third pass: the sockets are rings of 1 degree at the board\'s ends, opening to 3 degrees, all inside the quad', () => {
  const L = BOARD_LAYOUT;
  assert.equal(L.sockR, 1.0); assert.equal(L.burstR, 3.0);
  assert.ok(L.sockX - L.sockR < BOARD.wDeg / 2 && L.sockX + L.sockR > BOARD.wDeg / 2, 'half outside the plate\'s end');
  assert.ok(L.sockX + L.burstR + 0.2 <= BOARD.quadW / 2, 'the opening ring fits the quad across');
  assert.ok(Math.abs(L.sockY) + L.burstR + 0.2 <= BOARD.quadLo, 'and down');
  assert.ok(TONGUE_BASE + Math.max(...BOARD.flameDeg) + 0.2 <= BOARD.quadHi, 'the tallest tongue fits over the plate (pass 23)');
  assert.ok(TONGUE_BASE < PLATE_TOP && TONGUE_BASE > PLATE_TOP - 0.5, 'the tongues rise out of the plate\'s top edge');
  const face = { halfAz: 15, halfEl: 27, el: 18, lo: -9, hi: 45 };
  const s = boardSockets(face, 5), p = boardPlace(face, 5);
  assert.equal(s.left.az, -L.sockX); assert.equal(s.right.az, L.sockX);
  assert.equal(s.left.el, p.el + L.sockY); assert.equal(s.left.dist, p.dist);
});

test('third pass: the ready moment opens one ring over READY.burstS; ready, the ring breathes once a bar; low motion is steady', () => {
  const o = readySign(true, 0.3, 0.5, false);
  assert.ok(o.a > 0.5 && o.k > 0.5 && o.k < 1 && !o.done, JSON.stringify(o));
  assert.equal(readySign(true, 0, 0, false).k, 0, 'it starts at the socket');
  assert.equal(readySign(true, READY.burstS, 0, false).done, true);
  assert.equal(readySign(true, READY.burstS, 0, false).a, 0, 'gone by the end');
  assert.equal(READY.burstS, 0.6);
  assert.equal(readySign(true, -1, 0, false).breath, 0, 'on the bar line');
  assert.equal(readySign(true, -1, 0.5, false).breath, 1, 'halfway through the bar');
  assert.equal(readySign(true, -1, 0.25, false).breath, breathOf(0.25), 'READY\'s own breath');
  assert.equal(readySign(false, -1, 0.5, false).breath, 0, 'not ready: no breath');
  const lo = readySign(true, 0.3, 0.5, true);
  assert.equal(lo.a, 0, 'low motion: no opening ring'); assert.equal(lo.breath, 0, 'and no breath');
});

test('third pass mounted: the Stillness ready lights the left socket (one opening ring, the rim, the breath), the laser the right', async () => {
  const { h, cut, run } = await setupHud();
  cut.setPhase('play'); run(1);
  let b = h.api.state().look.board;
  assert.equal(b.ready.left, 0); assert.equal(b.ready.readies, 0);
  cut.flowDev({ charge: true }); run(1 / 30);
  cut.flowDev({});
  assert.equal(cut.still.ready, true);
  run(0.2);
  b = h.api.state().look.board;
  assert.equal(b.ready.readies, 1, 'one ready moment');
  assert.ok(b.ready.burst[0] > 0.2, 'the ring is opening: ' + b.ready.burst[0]);
  assert.ok(b.ready.left > 0.4 && b.ready.left < 1, 'the rim and glow rise over 0.3 s: ' + b.ready.left);
  run(0.6);
  b = h.api.state().look.board;
  assert.equal(b.ready.burst[0], 0, 'one ring, then gone');
  assert.equal(b.ready.left, 1);
  const seen = [];
  for (let i = 0; i < 20; i++) { run(0.1); seen.push(h.api.state().look.board.ready.breath); }
  assert.ok(Math.max(...seen) > 0.85 && Math.min(...seen) < 0.15, 'one breath a bar: ' + seen.join(','));
  assert.equal(h.api.state().look.board.ready.readies, 1, 'staying ready opens no second ring');
  // the laser's ready on the right
  cut.flowDev({ laser: true }); run(0.2);
  b = h.api.state().look.board;
  assert.equal(b.ready.readies, 2);
  assert.ok(b.ready.burst[1] > 0.2 && b.ready.right > 0.4);
  cut.flowDev({});
  h.dispose();
});
