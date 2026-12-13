// node --test dome/cut/tests/room-flow.test.mjs   lane ROOM (pass 20): the room's answer to the round 12 rules. The
// Stillness room (sync/room.js, the tone's still hold in sync/tone.js, the muffle, the held waveform and its lights),
// the release (the tone back, the set's total), the multiplier's ladder and the "x" by the corner score, the Rush
// following 'buff' (hud/index.js), the charge arc, and the breath after a full bar (sync/deal.js). No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, makeGrid, STILL, RUSH, MULT } from '../core/contract.js';
import { STREAK } from '../hud/streak.js';
import { roomRate, ladderOf, ramp, holdLights, createLadder, createSetTotal, TOTAL, LADDER, STILL_CROSS } from '../sync/room.js';
import { createToneRoom, STILL_LIN, WHEEL_LIN, END_CAP, lum, tonePalette } from '../sync/tone.js';
import { dealPlan, dealStats } from '../sync/deal.js';

class Ctx2D {
  constructor(c) { this.canvas = c; this.font = ''; }
  measureText(s) { return { width: String(s).length * 40 }; }
}
for (const m of ['clearRect', 'fillRect', 'fillText', 'strokeText', 'drawImage', 'save', 'restore', 'beginPath', 'closePath', 'moveTo', 'lineTo', 'arc', 'arcTo', 'fill', 'stroke', 'clip']) Ctx2D.prototype[m] = function () {};
Ctx2D.prototype.createLinearGradient = () => ({ addColorStop() {} });
class FakeCanvas { constructor(w = 1, h = 1) { this.width = w; this.height = h; } getContext() { return new Ctx2D(this); } }
globalThis.OffscreenCanvas = globalThis.OffscreenCanvas || FakeCanvas;
globalThis.document = globalThis.document || { createElement: () => new FakeCanvas(), addEventListener() {}, removeEventListener() {} };
globalThis.location = globalThis.location || { search: '', pathname: '/dome/cut/', href: 'http://localhost/dome/cut/' };

const webRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { mount } = await import('../hud/index.js');

const dome = { preset: { palette: { accent: '#ff69b4', hot: '#ff1493', pale: '#ffe4f1', soft: '#e8c9ff', second: '#8a5cff' } }, on() { return () => {}; } };
const switches = { option(n, c, f) { return f; }, onOption() { return () => {}; } };
async function setupHud({ flow = true } = {}) {
  const field = new THREE.Group();
  const cut = createCut();
  cut.setFlow(flow);
  cut.setGrid(makeGrid({ bpm: 120, sections: [{ t: 0, kind: 'intro', energy: 0.4 }, { t: 30, kind: 'drop', energy: 1 }] }));
  cut.setTrack({ id: 'x', duration: 120, capS: null });
  const h = await mount({ THREE, field, scene: field, dome, cut, boot: { switches }, params: new URLSearchParams('board=off') });   // pass 22: today's hud (hud-board.test.mjs has the board)
  return { h, cut, field };
}
const visibleDraws = (field) => { let n = 0; field.traverse((o) => { if (o.isMesh && o.visible) { let p = o, vis = true; while (p) { if (!p.visible) vis = false; p = p.parent; } if (vis) n++; } }); return n; };
const run = (h, cut, seconds, dt = 1 / 30) => { for (let i = 0; i < Math.round(seconds / dt); i++) { cut.tick(dt); h.frame(dt); } };
const pop = (cut, i, onBeat = true) => cut.emit('pop', { id: 'p' + i, onBeat, by: 'ray', point: { x: 0, y: 0, z: -3 } });

// ---------------------------------------------------------------- the pure numbers
test('room.js: the room runs at the field\'s rate capped at roomMax; the ladder lights one part a step pair; nothing jumps', () => {
  assert.equal(roomRate({ still: { rate: 1 } }), 1);
  assert.equal(roomRate({ still: { rate: 0.12 } }), 0.12);
  assert.equal(roomRate({ still: { rate: 3 } }), STILL.roomMax);
  assert.equal(roomRate(null), 1);
  assert.deepEqual([1, 2, 3, 4, 5, 6, 7, 8].map((x) => ladderOf('wave', x)), [0, 0.5, 1, 1, 1, 1, 1, 1]);
  assert.deepEqual([1, 3, 4, 5, 8].map((x) => ladderOf('seams', x)), [0, 0, 0.5, 1, 1]);
  assert.deepEqual([5, 6, 7].map((x) => ladderOf('floor', x)), [0, 0.5, 1]);
  assert.deepEqual([7, 8].map((x) => ladderOf('steam', x)), [0, 1]);
  assert.equal(ladderOf('steam', MULT.top), 1, 'a Rush (x at the top) lights all four');
  assert.ok(LADDER.riseS >= 0.5 && LADDER.fallS >= 0.5);
  // the full range never in less than riseS
  let v = 0, t = 0;
  while (v < 1) { v = ramp(v, 1, 1 / 60); t += 1 / 60; }
  assert.ok(t >= LADDER.riseS - 1e-6, 'rose over ' + t);
  const L = createLadder();
  for (let i = 0; i < 120; i++) L.step(1 / 60, 1);
  assert.deepEqual([L.wave, L.seams, L.floor, L.steam], [0, 0, 0, 0], 'x1 (and flow=off) lights nothing');
  assert.ok(STILL_CROSS.inS >= 0.3 && STILL_CROSS.outS >= 0.3);
});

test('room.js: the four lights go out one a beat, rightmost first; the set total shows once, a frame after the last pop', () => {
  const o = new Float32Array(4);
  assert.deepEqual(Array.from(holdLights(true, 4, o)), [1, 1, 1, 1]);
  assert.deepEqual(Array.from(holdLights(true, 2.5, o)), [1, 1, 1, 0]);
  assert.deepEqual(Array.from(holdLights(true, 0.4, o)), [1, 0, 0, 0]);
  assert.deepEqual(Array.from(holdLights(false, 3, o)), [0, 0, 0, 0]);
  const T = createSetTotal();
  T.release(1000);
  assert.equal(T.frame(1 / 60, 1100), null);
  T.markpop(false);
  T.markpop(true);
  const a = T.frame(1 / 60, 1450);
  assert.equal(a.total, 450);
  assert.ok(a.alpha < 0.1, 'it fades in');
  let last = a, t = 0;
  while (last) { last = T.frame(1 / 60, 1450); t += 1 / 60; }
  assert.ok(Math.abs(t - TOTAL.showS - TOTAL.fadeS) < 0.05, 'shown for about ' + TOTAL.showS + ' s: ' + t);
  assert.equal(T.stats.shown, 1);
  T.release(2000); T.cancel(); T.markpop(true);
  assert.equal(T.frame(1 / 60, 2500), null, 'a cancelled hold shows nothing');
});

test('tone.js: the Stillness holds one cool tone over the section, crossing over its own seconds, and lets go', () => {
  assert.ok(lum(STILL_LIN.a) <= END_CAP + 1e-9 && lum(STILL_LIN.b) <= END_CAP + 1e-9, 'never brighter than today\'s accent');
  assert.ok(STILL_LIN.a.b > STILL_LIN.a.r && STILL_LIN.b.b > STILL_LIN.b.r, 'cool');
  const tone = { index: -1, a: { r: 1, g: 0.41, b: 0.71 }, b: { r: 0.62, g: 0.36, b: 1 }, k: 1, since: 0 };
  const room = createToneRoom(tone);
  room.setSections([{ t: 0, kind: 'drop', energy: 1 }], 7);
  room.step(0, 0, 0.5);
  for (let t = 0; t < 2; t += 0.05) room.step(0, t, 0.5);
  const own = { ...tone.a };
  assert.equal(room.still(true, STILL_CROSS.inS), true);
  const ev = room.step(0, 2, 0.5);
  assert.ok(ev && ev.still, 'the tone event says still');
  room.step(0, 2 + STILL_CROSS.inS / 2, 0.5);
  assert.ok(tone.k > 0.2 && tone.k < 0.8, 'crossing, never cut: ' + tone.k);
  room.step(0, 2 + STILL_CROSS.inS + 0.01, 0.5);
  assert.deepEqual(tone.a, { ...STILL_LIN.a });
  assert.equal(room.stats().still, true);
  room.still(false, STILL_CROSS.outS);
  const back = room.step(0, 3, 0.5);
  assert.ok(back && !back.still);
  room.step(0, 3 + STILL_CROSS.outS + 0.01, 0.5);
  assert.deepEqual(tone.a, own, 'the section\'s own tone again');
  // the same pair's palette is answered from memory (no stall at the next squeeze)
  assert.equal(tonePalette(STILL_LIN.a, STILL_LIN.b), tonePalette(STILL_LIN.a, STILL_LIN.b));
  assert.ok(WHEEL_LIN.length > 0);
});

// ---------------------------------------------------------------- the hud with the rules
test('the Rush follows the rule: twelve hits open it on \'buff\', the meter counts and drains, its end is soft', async () => {
  const { h, cut, field } = await setupHud();
  const told = [];
  cut.on('rush', (e) => told.push({ ...e }));
  cut.setPhase('play');
  run(h, cut, 0.5);
  for (let i = 1; i < RUSH.hits; i++) { pop(cut, i, i % 2 === 0); run(h, cut, 0.1); }
  assert.equal(told.length, 0, 'no mode before the twelfth');
  run(h, cut, 0.5);
  assert.ok(Math.abs(h.api.state().meter - (RUSH.hits - 1) / RUSH.hits) < 0.03, 'the meter counts cut.buff.count: ' + h.api.state().meter);
  // the combo the play lane books no longer opens it on its own
  cut.score.combo = 30; cut.emit('score', cut.score);
  assert.equal(told.length, 0);
  pop(cut, 99);
  assert.equal(cut.buff.on, true);
  assert.deepEqual(told.map((e) => e.on), [true]);
  assert.equal(told[0].level, STREAK.levels[0]);
  for (let i = 0; i < STREAK.stepCuts; i++) { pop(cut, 100 + i); run(h, cut, 0.05); }
  assert.equal(told.at(-1).level, STREAK.levels[1], 'deepened after stepCuts more hits');
  run(h, cut, 2);
  const st = h.api.state();
  assert.ok(st.mode.level > 0.4, 'open: ' + st.mode.level);
  assert.ok(st.meter < 1 && st.meter > 0.5, 'the meter drains with the Rush\'s time: ' + st.meter);
  assert.ok(visibleDraws(field) <= 5 + 3);
  // the Rush runs out by itself: the mode closes and falls softly
  let n = 0;
  while (cut.buff.on && n++ < 2000) run(h, cut, 1 / 30);
  assert.equal(told.at(-1).on, false);
  assert.ok(cut.rush.level > 0.1, 'no cut to black: ' + cut.rush.level);
  run(h, cut, 5);
  assert.ok(cut.rush.level < 0.01);
  assert.equal(h.api.state().look.rush.draws, 0);
  h.dispose();
});

test('flow on at rest draws what flow=off draws; the charge arc fills, the "x" shows by the corner score', async () => {
  const off = await setupHud({ flow: false });
  off.cut.setPhase('play'); run(off.h, off.cut, 1);
  const on = await setupHud();
  on.cut.setPhase('play'); run(on.h, on.cut, 1);
  assert.equal(visibleDraws(on.field), visibleDraws(off.field), 'no draw added at rest');
  assert.equal(off.h.api.state().look.corner.mult, 1);
  for (let i = 0; i < 4; i++) pop(on.cut, i);
  run(on.h, on.cut, 0.3);
  const s = on.h.api.state();
  assert.equal(s.look.corner.mult, 2, 'x2 after perStep on the beat');
  assert.ok(s.look.corner.multK > 0 && s.look.corner.multK < 1, 'the way to the next step: ' + s.look.corner.multK);
  assert.ok(Math.abs(s.look.ui.charge - 4 / STILL.chargeHits) < 1e-3, 'the charge arc: ' + s.look.ui.charge);
  assert.equal(visibleDraws(on.field), visibleDraws(off.field), 'the arc and the x add no draw');
  off.h.dispose(); on.h.dispose();
});

test('a Stillness: the waveform holds with four lights going out, the warmth follows the step, the total shows after the release', async () => {
  const { h, cut, field } = await setupHud();
  cut.setPhase('play');
  cut.flowDev({ charge: true, step: 3 });
  run(h, cut, 1);
  assert.ok(h.api.state().room.warm > 0.99, 'step 3: the waveform warm');
  const draws0 = visibleDraws(field);
  assert.equal(cut.stillStart('right'), true);
  run(h, cut, 0.15);
  const mid = h.api.state().room.hold;
  assert.ok(mid > 0.2 && mid < 0.8, 'the line holds over 0.3 s, never at once: ' + mid);
  run(h, cut, 0.4);
  let r = h.api.state().room;
  assert.equal(r.hold, 1);
  assert.equal(r.lights.filter((v) => v > 0.5).length, Math.ceil(cut.still.left - 1e-6), 'one light a beat left');
  cut.mark({ type: 'bubble', id: 'a', point: { x: 0, y: 0, z: -3 } });
  cut.mark({ type: 'card', id: 'b', point: { x: 0.5, y: 0, z: -3 } });
  // the play lane books each markpop (here a listener after the hud's); the total is what the set gained
  cut.on('markpop', (e) => { cut.score.score += 100 * e.mul; cut.emit('score', cut.score); });
  let seen = null, n = 0;
  while (n++ < 600) { run(h, cut, 1 / 30); const t = h.api.state().look.ui.total; if (t != null) { seen = t; break; } }
  assert.equal(seen, 100 + 150, 'the set\'s total');
  assert.equal(visibleDraws(field), draws0 + 1, 'the total is one draw while it shows');
  run(h, cut, 3);
  r = h.api.state().room;
  assert.equal(r.hold, 0);
  assert.deepEqual(r.lights, [0, 0, 0, 0]);
  assert.equal(h.api.state().look.ui.total, null);
  assert.equal(r.totals, 1);
  h.dispose();
});

test('a phrase runs one flourish out along the band; flow=off keeps the hud as it was', async () => {
  const { h, cut } = await setupHud();
  cut.setPhase('play');
  run(h, cut, 0.2);
  cut.emit('phrase', { t: cut.time(), point: null, points: 150 });
  run(h, cut, 0.2);
  assert.equal(h.api.state().room.phrases, 1);
  h.dispose();
  const off = await setupHud({ flow: false });
  off.cut.setPhase('play');
  for (let i = 0; i < 20; i++) pop(off.cut, i);
  run(off.h, off.cut, 1);
  const s = off.h.api.state();
  assert.equal(s.mode.on, false, 'hits alone never open the old mode');
  assert.equal(s.look.ui.charge, 0);
  assert.equal(s.room.warm, 0);
  off.h.dispose();
});

// ---------------------------------------------------------------- the sync lane: the tone and the muffle
test('the sync lane drains the room to the cool tone and muffles the song on the squeeze, both back on the release', async () => {
  const level = JSON.parse(readFileSync(new URL('../levels/113466.json', import.meta.url), 'utf8'));
  const was = { fetch: globalThis.fetch, error: console.error };
  const errors = [];
  console.error = (...a) => { errors.push(a.map((x) => String(x && x.message || x)).join(' ')); };
  globalThis.fetch = async (url) => (String(url).includes('/levels/113466.json')
    ? { ok: true, status: 200, json: async () => JSON.parse(JSON.stringify(level)) } : { ok: false, status: 404, json: async () => ({}) });
  try {
    const sync = await import('../sync/index.js');
    const cut = createCut();
    const muffles = [];
    cut.audio = { ctx: null, setMuffle(k, s) { muffles.push([k, s]); }, resume() {} };
    let clock = 0;
    cut.setClock(() => clock);
    const h = await sync.mount({ THREE: null, renderer: null, scene: null, world: null, field: null, xr: null, dome: null, media: null, cut, boot: null, shell: null, params: new URLSearchParams('') });
    cut.setTrack({ id: '113466', duration: 134.8, capS: null, video: { videoWidth: 360, videoHeight: 640, readyState: 4 }, audio: null });
    for (let i = 0; i < 50 && !cut.plan; i++) await new Promise((r) => setTimeout(r, 5));
    cut.setPhase('play');
    const step = (s) => { for (let i = 0; i < Math.round(s * 60); i++) { clock += 1 / 60; cut.tick(1 / 60); h.frame(1 / 60); } };
    step(8);
    assert.ok(cut.tone.index >= 0, 'a section in force');
    cut.flowDev({ charge: true });
    step(0.1);
    assert.equal(cut.stillStart('left'), true);
    step(0.5);
    assert.equal(h.api.stats().tone.still, true);
    assert.deepEqual(muffles, [[1, undefined]]);
    let n = 0;
    while (cut.still.on && n++ < 600) step(1 / 60);
    assert.equal(h.api.stats().tone.still, false, 'the room\'s own tone back on the release');
    assert.deepEqual(muffles.at(-1), [0, 0.15]);
    assert.equal(h.api.stats().still.releases, 1);
    h.dispose();
    assert.deepEqual(errors.filter((e) => /\[cut\] (listener|a lane)|is not defined/.test(e)), []);
  } finally { globalThis.fetch = was.fetch; console.error = was.error; }
});

// ---------------------------------------------------------------- the breath
test('deal.js: no added target in a bar that follows a full bar', () => {
  const beats = []; for (let i = 0; i < 160; i++) beats.push(1 + i * 0.5);
  // the level's own plan: one target a beat in bars 2 and 10 (four: full at breathAt 4), one a bar elsewhere
  const plan = [];
  for (let b = 0; b < 40; b++) {
    const n = b === 2 || b === 10 ? 4 : 1;
    for (let k = 0; k < n; k++) { const t = beats[b * 4 + k]; plan.push({ type: 'card', at: t - 0.42, popAt: t, az: 0, el: 5, cards: [{ cutAt: t + 2, az: 0, el: 0 }] }); }
  }
  const args = { plan, beats, per: 4, difficulty: 'hard', id: 'breath', breathAt: 4 };
  const without = dealPlan({ ...args, breathe: false }), withB = dealPlan(args);
  const barOf = (t) => Math.floor(Math.floor((t - 1) / 0.5 + 1e-6) / 4);   // pass 25: an eighth belongs to the beat before it
  const count = (p, b, extra) => p.filter((e) => barOf(e.popAt) === b && (!extra || e.extra)).length;
  assert.ok(count(without, 3, true) > 0 || count(without, 11, true) > 0, 'without the breath the bar after a full one is dealt into');
  for (let b = 1; b < 40; b++) if (count(withB, b - 1) >= 4) assert.equal(count(withB, b, true), 0, 'bar ' + b + ' breathes');
  assert.ok(dealStats(withB, beats, 4, 'hard').added <= dealStats(without, beats, 4, 'hard').added);
});
