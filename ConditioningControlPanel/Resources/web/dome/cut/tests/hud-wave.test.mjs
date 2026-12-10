// node --test dome/cut/tests/hud-wave.test.mjs   lane WAVE: the waveform under the video. The pure parts (the kicks of
// the test level arriving on the now line exactly on their time, the eye's lag, the targets' kicks drawn tallest, the
// grid's beats with no level, the now line's answer, the curves read ahead, the instrument's layout) and the mount in
// node with three.js (a shot on the beat lights the now line, a shot that hit leaves a mark and one that missed does
// not, kicks burst motes, the pool and the draw budget hold, motion low halves the motes). No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, makeGrid, PLAY } from '../core/contract.js';
import { WAVE, createKicks, createTargets, kicksAhead, peakX, aheadAt, curvesAhead, curveAt, hitEnv, peakH, createLagEstimate, sectionAt, hueKeys, neon, spread } from '../hud/wave.js';
import { LAYOUT, layoutBoxes } from '../hud/ui.js';
import { QUAD, PARTICLES } from '../hud/waveLook.js';

const here = path.dirname(fileURLToPath(import.meta.url));
const level = JSON.parse(readFileSync(path.join(here, '..', 'levels', '113466.json'), 'utf8'));
const packed = () => new Float32Array(WAVE.kicks * 4);
/** The packed entry for the kick at time tk, or null. */
function entryFor(out, n, tE, tk) {
  for (let k = 0; k < n; k++) if (Math.abs(tE + out[k * 4] - tk) < 1e-6) return { ahead: out[k * 4], strength: out[k * 4 + 1], target: out[k * 4 + 2] };
  return null;
}

test('every kick of the test level reaches the now line exactly on its time, travelling in at a steady pace', () => {
  const kicks = createKicks(level);
  assert.equal(kicks.source, 'level');
  assert.equal(kicks.n, level.onsets.kick.length);
  const out = packed();
  let checked = 0;
  for (let i = 0; i < kicks.n; i++) {
    const tk = kicks.t[i];
    // on its time: in the list, 0 seconds ahead, drawn on the now line itself
    let n = kicksAhead(kicks, null, null, tk, out);
    const on = entryFor(out, n, tk, tk);
    assert.ok(on, 'kick ' + i + ' at ' + tk + ' is drawn on its time');
    assert.ok(Math.abs(on.ahead) < 1e-6);
    assert.equal(peakX(on.ahead), 0);
    // half the window before: half way in from the end; the whole window before: at the end
    n = kicksAhead(kicks, null, null, tk - WAVE.windowS / 2, out);
    const half = entryFor(out, n, tk - WAVE.windowS / 2, tk);
    if (half) { assert.ok(Math.abs(peakX(half.ahead) - WAVE.halfW / 2) < 1e-6); checked++; }
    // a hair before: still ahead (it has not yet arrived); a hair after: passed
    n = kicksAhead(kicks, null, null, tk - 0.004, out);
    assert.ok(entryFor(out, n, tk - 0.004, tk).ahead > 0);
    n = kicksAhead(kicks, null, null, tk + 0.004, out);
    const after = entryFor(out, n, tk + 0.004, tk);
    assert.ok(after && after.ahead < 0);
  }
  assert.ok(checked > kicks.n * 0.8, 'most kicks seen half way in (' + checked + ')');
  // the inverse: the point a kick is drawn at shows its own time ahead
  for (const a of [0, 0.3, 1.1, WAVE.windowS]) assert.ok(Math.abs(aheadAt(peakX(a)) - a) < 1e-9);
});

test('the window holds only what is coming (and a kick just gone), sorted, and never more than its slots', () => {
  const kicks = createKicks(level);
  const out = packed();
  for (let t = 0; t < level.duration; t += 0.37) {
    const n = kicksAhead(kicks, null, null, t, out);
    assert.ok(n <= WAVE.kicks);
    for (let k = 0; k < n; k++) {
      assert.ok(out[k * 4] >= -WAVE.pastS - 1e-9 && out[k * 4] <= WAVE.windowS + 1e-9);
      if (k) assert.ok(out[k * 4] >= out[(k - 1) * 4]);
    }
    for (let k = n; k < WAVE.kicks; k++) assert.equal(out[k * 4], 99);
  }
});

test('the eye waits for the ear: read off the onset events, the peak meets the now line when the kick is heard', () => {
  const lag = createLagEstimate();
  assert.equal(lag.s, 0, 'nothing heard yet: no wait');
  // the sync lane emits each hit in the first frame whose cut.time() less its lag (here 70 ms) has crossed it, at 72 fps
  const lagS = 0.07, dt = 1 / 72;
  const kicks = createKicks(level);
  let t = 0, i = 0;
  while (i < 20) {
    t += dt;
    while (i < kicks.n && kicks.t[i] <= t - lagS) { lag.note(t, kicks.t[i]); i++; }
  }
  assert.ok(lag.s >= lagS - 1e-9 && lag.s < lagS + dt, 'estimate ' + lag.s);
  // drawn at the eye time, kick 30 arrives when the clock is a lag past it
  const tk = kicks.t[30];
  const out = packed();
  const n = kicksAhead(kicks, null, null, (tk + lagS) - lagS, out);
  assert.ok(Math.abs(entryFor(out, n, tk, tk).ahead) < 1e-6);
  // a seek's odd reading is refused, the estimate stays in its bounds
  lag.note(100, 3);
  assert.ok(lag.s < 0.4 && lag.s > -0.1);
});

test('a kick a target ripens on is marked: the plan\'s popAt and a lone word\'s fly time plus the lead', () => {
  const kicks = createKicks(level);
  const pick = [kicks.t[10], kicks.t[40], kicks.t[90]];
  const targets = createTargets();
  targets.set([{ at: pick[0] - PLAY.leadS, popAt: pick[0] + 0.02 }, { type: 'card', at: pick[1] - PLAY.leadS, popAt: pick[1] }],
    [{ id: 'w', text: 'deeper', flyAt: pick[2] - PLAY.leadS, card: null }, { id: 'c', text: 'on a card', flyAt: kicks.t[120] - PLAY.leadS, card: '1.0' }]);
  assert.equal(targets.n, 3, 'a word riding a card is the card\'s, not a target of its own');
  const out = packed();
  for (const tk of pick) {
    const n = kicksAhead(kicks, null, targets, tk - 1, out);
    assert.equal(entryFor(out, n, tk - 1, tk).target, 1, 'kick at ' + tk);
  }
  const n = kicksAhead(kicks, null, targets, kicks.t[120] - 1, out);
  assert.equal(entryFor(out, n, kicks.t[120] - 1, kicks.t[120]).target, 0);
});

test('with no level the grid\'s own beats are the kicks, a downbeat strongest', () => {
  assert.equal(createKicks(null), null);
  assert.equal(createKicks({ onsets: { kick: [] } }), null);
  const grid = makeGrid({ bpm: 120, offset: 0.5 });
  const out = packed();
  const n = kicksAhead(null, grid, null, 0.5 + 0.001, out);
  assert.equal(n, Math.floor((WAVE.windowS + WAVE.pastS) / 0.5));
  const first = entryFor(out, n, 0.501, 0.5);
  assert.ok(first && first.strength === 1, 'the first beat is a downbeat');
  const second = entryFor(out, n, 0.501, 1.0);
  assert.ok(second.strength < 1);
  // and on its time it sits on the now line
  const m = kicksAhead(null, grid, null, 2.5, out);
  assert.ok(Math.abs(entryFor(out, m, 2.5, 2.5).ahead) < 1e-9);
});

test('the now line rises a hair before a kick, is full on it, and falls away after, never snapping', () => {
  const kicks = { t: Float64Array.of(10), v: Float32Array.of(1), n: 1, source: 'level' };
  const out = packed();
  const at = (t) => { const n = kicksAhead(kicks, null, null, t, out); return hitEnv(out, n); };
  assert.equal(at(9.5), 0);
  assert.ok(at(10 - WAVE.hitRiseS / 2) > 0.3 && at(10 - WAVE.hitRiseS / 2) < 0.7);
  assert.ok(at(10) > 0.75);
  assert.ok(at(10.05) < at(10) && at(10.05) > 0.2);
  assert.ok(at(10 + WAVE.hitFallS) < 0.1);
  let prev = at(9.9);
  for (let t = 9.9; t < 10.4; t += 1 / 90) { const v = at(t); assert.ok(Math.abs(v - prev) < 0.4, 'a step at ' + t); prev = v; }
});

test('the curves are read ahead from the level, spread to 0..1; with none the live sound fills the window', () => {
  const out = new Float32Array(WAVE.samples * 4);
  assert.equal(curvesAhead(level, 30, null, out), true);
  for (const v of out) assert.ok(v >= 0 && v <= 1);
  assert.ok(Math.abs(out[1] - spread(curveAt(level.curves.bass, level.curves.rate, 30), 'bass')) < 1e-6);
  const last = (WAVE.samples - 1) * 4;
  assert.ok(Math.abs(out[last + 1] - spread(curveAt(level.curves.bass, level.curves.rate, 30 + WAVE.windowS), 'bass')) < 1e-6);
  // the body moves: across the song the bass reads over most of its range
  let lo = 1, hi = 0;
  for (let t = 5; t < 120; t += 0.5) { curvesAhead(level, t, null, out); lo = Math.min(lo, out[1]); hi = Math.max(hi, out[1]); }
  assert.ok(hi - lo > 0.5, 'bass range ' + lo + '..' + hi);
  assert.equal(curvesAhead(null, 3, { level: 0.9, bass: 0.95, mid: 0.8, high: 0.7, kick: 0 }, out), false);
  assert.ok(out[1] > 0.5 && out[(WAVE.samples - 1) * 4 + 1] === out[1]);
});

test('the colours follow the song\'s sections through the palette, pushed to neon', () => {
  const sec = { index: -1, kind: '', energy: 0 };
  sectionAt(level.grid.sections, 25, sec);
  assert.equal(sec.kind, 'drop');
  sectionAt(level.grid.sections, 0, sec);
  assert.equal(sec.index, -1);
  assert.notDeepEqual(hueKeys('drop'), hueKeys('break'));
  assert.deepEqual(hueKeys('who knows'), hueKeys('plain'));
  for (const hex of ['#ff69b4', '#8a5cff', '#140a18', '#ffffff', 'nonsense']) {
    const c = neon(hex);
    for (const v of c) assert.ok(v >= 0 && v <= 1);
    assert.ok(Math.max(...c) > 0.55, hex + ' is bright');
  }
  const pink = neon('#ff69b4');
  assert.ok(pink[0] > pink[1] && pink[2] > pink[1], 'pink stays pink');
});

test('the instrument: the waveform in the middle, the score left, the streak right, the song line beneath, nothing overlapping', () => {
  const b = layoutBoxes(LAYOUT, peakH(1, true));
  b.wave.y0 = -peakH(1, true) * WAVE.reflect;
  const apart = (p, q) => p.x1 <= q.x0 || q.x1 <= p.x0 || p.y1 <= q.y0 || q.y1 <= p.y0;
  assert.ok(apart(b.wave, b.score) && apart(b.wave, b.meter) && apart(b.wave, b.song) && apart(b.score, b.meter));
  assert.ok(b.score.x1 < b.wave.x0 && b.meter.x0 > b.wave.x1, 'beside it');
  assert.ok(b.song.y1 < b.wave.y0, 'the song line beneath it');
  assert.ok(Math.abs(b.song.x1 - b.wave.x1) < 0.5, 'as wide as it');
  assert.equal(LAYOUT.waveHalf, WAVE.halfW);
  // inside the strip's quad
  for (const k of ['score', 'meter', 'song']) {
    assert.ok(b[k].x0 > -LAYOUT.wDeg / 2 && b[k].x1 < LAYOUT.wDeg / 2 && b[k].y0 > -LAYOUT.hDeg / 2 && b[k].y1 < LAYOUT.hDeg / 2, k);
  }
  // in the view: the tallest peak reaches the video's foot (12 degrees down) but not into its middle, and the song
  // line stays above the floor's edge at 2.2 m (1.2 m under the eye: about 28.6 degrees down)
  const top = LAYOUT.el + peakH(1, true);
  assert.ok(top > -14 && top < -11, 'peaks top at ' + top);
  const floorEl = -Math.atan2(1.2, LAYOUT.dist) * 180 / Math.PI;
  assert.ok(LAYOUT.el + LAYOUT.songY - 1 > floorEl);
  assert.ok(QUAD.halfW >= WAVE.halfW && QUAD.halfH > peakH(1, true) + 1.2, 'room for the crown and the glow');
  // the one to shoot on stands out: a target's weakest kick is taller than any other kick
  assert.ok(peakH(0, true) > peakH(1, false) * 1.2);
});

// ---------------------------------------------------------------------------------------------- the mount, in node
class Ctx2D {
  constructor(c) { this.canvas = c; this.font = ''; }
  measureText(s) { return { width: String(s).length * 40 }; }
}
for (const m of ['clearRect', 'fillRect', 'fillText', 'strokeText', 'drawImage', 'save', 'restore', 'beginPath', 'closePath', 'moveTo', 'lineTo', 'arc', 'arcTo', 'fill', 'stroke', 'clip']) Ctx2D.prototype[m] = function () {};
Ctx2D.prototype.createLinearGradient = () => ({ addColorStop() {} });
class FakeCanvas { constructor(w = 1, h = 1) { this.width = w; this.height = h; } getContext() { return new Ctx2D(this); } }
globalThis.OffscreenCanvas = globalThis.OffscreenCanvas || FakeCanvas;
globalThis.document = globalThis.document || { createElement: () => new FakeCanvas() };
const webRoot = path.resolve(here, '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { mount } = await import('../hud/index.js');
const motion = await import('../../core/motion.js');

function fakeSwitches(values = {}) {
  const listeners = new Map();
  return {
    option(name, choices, fallback) { return values[name] && choices.includes(values[name]) ? values[name] : fallback; },
    onOption(name, fn) { listeners.set(name, fn); return () => listeners.delete(name); },
    set(name, v) { const fn = listeners.get(name); if (fn) fn(v); },
  };
}
const dome = { preset: { palette: { accent: '#ff69b4', hot: '#ff1493', pale: '#ffe4f1', soft: '#e8c9ff', second: '#8a5cff', deep: '#3a1050', ink: '#140a18' } }, on() { return () => {}; } };

async function setup({ values = {}, query = '', withLevel = true } = {}) {
  const field = new THREE.Group();
  const cut = createCut();
  let clock = 0;
  cut.setClock(() => clock);
  cut.setGrid(makeGrid({ ...level.grid, source: 'file' }));
  cut.setTrack({ id: '113466', duration: level.duration, capS: null });
  if (withLevel) cut.setLevel(level);
  const switches = fakeSwitches(values);
  const h = await mount({ THREE, field, scene: field, dome, cut, boot: { switches }, params: new URLSearchParams(query) });
  const run = (s, dt = 1 / 36) => { for (let t = 0; t < s; t += dt) { clock += dt; cut.tick(dt); h.frame(dt); } };
  return { h, cut, field, switches, run, setT: (t) => { clock = t; cut.resync(); } };
}

test('mounted: the waveform reads the level, bursts motes as kicks arrive, and holds its draw budget', async () => {
  const { h, cut, field, run, setT } = await setup();
  cut.setPhase('play');
  setT(20);
  run(6);
  const st = h.api.state();
  assert.equal(st.waveform.kicks, 'level');
  assert.equal(st.waveform.curves, 'level');
  assert.ok(st.waveform.kickN > 0 && st.waveform.kickN <= WAVE.kicks);
  assert.ok(st.waveform.arrivals >= 6, 'kicks arrived ' + st.waveform.arrivals);
  assert.equal(st.look.wave.draws, 2);
  assert.ok(st.look.wave.live > 0 && st.look.wave.live <= PARTICLES.pool);
  const motes = field.getObjectByName('cut-wave-motes');
  assert.ok(motes.geometry.isInstancedBufferGeometry, 'the particles are one instanced draw');
  assert.equal(motes.geometry.instanceCount, PARTICLES.pool);
  // the waveform hangs inside the instrument, at its middle
  const g = field.getObjectByName('cut-hud');
  assert.equal(field.getObjectByName('cut-wave').parent, g);
  // a drop blooms it
  setT(level.drops[0].t - 0.5);
  cut.energy.drop = 1;
  run(0.8);
  assert.ok(h.api.state().waveform.bloom > 0.5);
  h.dispose();
});

test('a hit on the beat lights the now line; a shot that hit leaves a mark; a shot into the room leaves nothing', async () => {
  const { h, cut, run, setT } = await setup();
  cut.setPhase('play');
  setT(40);
  run(0.3);
  cut.emit('pop', { id: 'b1', kind: 'spiral', t: cut.time(), err: 0.01, onBeat: true, point: { x: 0, y: 0, z: -3 }, hand: 'right', by: 'shot' });
  cut.emit('cut', { id: 'c1', t: cut.time(), err: 0.2, onBeat: false });
  cut.emit('wordcut', { id: 'w1', t: cut.time(), err: -0.02, onBeat: true });
  run(1 / 36);
  assert.equal(h.api.state().waveform.perfects, 2, 'two of the three on the beat');
  cut.emit('shot', { hand: 'right', origin: { x: 0, y: 0, z: 0 }, dir: { x: 0, y: 0, z: -1 }, t: cut.time(), hit: null });
  cut.emit('shot', { hand: 'left', origin: { x: 0, y: 0, z: 0 }, dir: { x: 0, y: 0, z: -1 }, t: cut.time(), hit: { type: 'card', id: 'c2', point: { x: 0, y: 0, z: -2 } } });
  run(1 / 36);
  const st = h.api.state();
  assert.equal(st.waveform.shots, 2);
  assert.equal(st.waveform.marks, 1, 'only the shot that hit leaves a mark');
  run(WAVE.markS + 0.1);
  assert.equal(h.api.state().waveform.marks, 0, 'and it fades within its life');
  h.dispose();
});

test('with no level the grid\'s beats travel in; wave off draws nothing; motion low halves the motes', async () => {
  const bare = await setup({ withLevel: false });
  bare.cut.setPhase('play');
  bare.setT(10);
  bare.run(3);
  let st = bare.h.api.state();
  assert.equal(st.waveform.kicks, 'grid');
  assert.equal(st.waveform.curves, 'live');
  assert.ok(st.waveform.arrivals >= 4);
  bare.switches.set('wave', 'off');
  bare.run(0.2);
  assert.equal(bare.h.api.state().look.wave.draws, 0);
  bare.h.dispose();

  // full and low, the same run: low keeps about half the motes
  const counts = {};
  for (const level of ['full', 'low']) {
    motion.uninstallMotion();
    motion.installMotion({ search: '?motion=' + level, storage: null, systemReduced: false, setLevel: () => {} });
    const s = await setup();
    s.cut.setPhase('play');
    s.setT(23);
    let peak = 0;
    for (let i = 0; i < 8; i++) { s.run(0.5); peak = Math.max(peak, s.h.api.state().look.wave.live); }
    counts[level] = peak;
    s.h.dispose();
  }
  motion.uninstallMotion();
  assert.ok(counts.low <= counts.full * 0.75, 'low ' + counts.low + ' against full ' + counts.full);
});
