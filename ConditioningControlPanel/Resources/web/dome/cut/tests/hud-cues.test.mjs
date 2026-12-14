// node --test dome/cut/tests/hud-cues.test.mjs   pass 24 (lane CUES): the corner glows that ride with the head (hud/corners.js),
// the one colour language (hud/cueColours.js: blue the slow-mo, orange the Laser) and the ready chimes (play/sound.js
// createChimes, played by the hud). No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, makeGrid } from '../core/contract.js';
import { CORNERS, CORNER_KNOBS, cornersLive, coverOf, createCornerState, cornerCentre, cornerPatch, cornerKnobs, glowAt } from '../hud/corners.js';
import { CUE_HEX, CUE_RGB, cueLin } from '../hud/cueColours.js';
import { READY_AIM, createReadyAim } from '../play/readyAim.js';
import { RAIL_BLUE, RAIL_ORANGE } from '../hud/rails.js';
import { SOUND, CHIME_FILES, POP_FILES, DUCK_K, createChimes } from '../play/sound.js';

class Ctx2D {
  constructor(c) { this.canvas = c; this.font = ''; }
  measureText(s) { return { width: String(s).length * 20 }; }
  fillText() {}
}
for (const m of ['clearRect', 'fillRect', 'strokeText', 'drawImage', 'save', 'restore', 'beginPath', 'closePath', 'moveTo', 'lineTo', 'arc', 'arcTo', 'fill', 'stroke', 'clip']) Ctx2D.prototype[m] = function () {};
Ctx2D.prototype.createLinearGradient = () => ({ addColorStop() {} });
class FakeCanvas { constructor(w = 1, h = 1) { this.width = w; this.height = h; } getContext() { return new Ctx2D(this); } }
globalThis.OffscreenCanvas = FakeCanvas;
globalThis.document = globalThis.document || { createElement: () => new FakeCanvas() };

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { mount } = await import('../hud/index.js');

const DEG = 180 / Math.PI;
const readyCut = (still, laser) => ({ phase: 'play', flowOn: true, theater: false, recording: false,
  still: { ready: still, on: false, catching: false }, laser: { ready: laser, on: false } });

// ---- where the corners hang -------------------------------------------------------------------------------------------
test('pass 33 (was pass 25\'s brightest point at 24 / 20): the light comes from the lens corner 40 to the side and 32 down, 1.5 m out, the patch 54 degrees a side', () => {
  assert.equal(CORNERS.azDeg, 40); assert.equal(CORNERS.elDeg, -32);
  for (const side of [-1, 1]) {
    const c = cornerCentre(side);
    const L = Math.hypot(c.x, c.y, c.z);
    assert.ok(Math.abs(L - CORNERS.distM) < 1e-9 && CORNERS.distM >= 1.2 && CORNERS.distM <= 2, 'comfortable depth, not at the lens');
    assert.ok(Math.sign(c.x) === side, 'on its own side (left is the slow-mo)');
    assert.ok(Math.abs(Math.atan2(c.x, -c.z) * DEG - side * 40) < 1e-6);
    assert.ok(Math.abs(Math.asin(c.y / L) * DEG + 32) < 1e-6);
    const off = Math.acos(-c.z / L) * DEG;
    assert.ok(off > 46 && off < 54, 'the corner sits at the lens rim; the lit body reaches in to pass 25 place (next test): ' + off.toFixed(1));
    // the patch: points of the sphere round the head, from inDeg inside that point to outDeg past it, toward the rim
    const { pts, ang } = cornerPatch(side);
    assert.equal(pts.length, (CORNERS.grid + 1) ** 2);
    for (const p of pts) assert.ok(Math.abs(Math.hypot(...p) - CORNERS.distM) < 1e-9, 'on the sphere (one depth)');
    const azs = ang.map((a) => a[0] * side), els = ang.map((a) => a[1]);
    assert.ok(Math.abs(Math.min(...azs) - (40 - CORNERS.inDeg)) < 1e-9 && Math.abs(Math.max(...azs) - (40 + CORNERS.outDeg)) < 1e-9);
    assert.ok(Math.abs(Math.max(...els) - (-32 + CORNERS.inDeg)) < 1e-9 && Math.abs(Math.min(...els) - (-32 - CORNERS.outDeg)) < 1e-9);
    assert.ok(CORNERS.inDeg + CORNERS.outDeg <= 56, 'a corner patch, never a layer across the view');
  }
});

test('pass 33 (was pass 25\'s blob; director\'s shape): brightest at the corner, falling off smoothly every way, pass 25\'s place about half lit, gone before the middle 12 degrees', () => {
  for (const side of [-1, 1]) {
    const at = glowAt(side, side * 40, -32);
    assert.ok(at.hue > 0.99 && Math.abs(at.hot - CORNERS.hotK) < 1e-9, 'brightest at the corner, with its hot centre');
    assert.ok(glowAt(side, side * 30, -24).hot < 0.1, 'the hot centre only right at the corner');
    const rim = glowAt(side, side * 46, -38).hue;
    assert.ok(rim > 0.2 && rim < 0.8, 'dying away toward the rim, no plateau: ' + rim.toFixed(3));
    assert.ok(glowAt(side, side * 54, -46).hue < 0.1, 'nearly gone further out, no edge to read');
    const at25 = glowAt(side, side * 24, -20).hue;
    assert.ok(at25 > 0.5 && at25 < 0.6, 'pass 25\'s place keeps about 0.55 of the corner: ' + at25.toFixed(3));
    const half = glowAt(side, side * 18, -14).hue;
    assert.ok(half > 0.1 && half < at25, 'further in, falling off: ' + half.toFixed(3));
    for (const [az, el] of [[0, 0], [side * 4, -4], [0, -6], [side * 6, 0], [side * 3, -5]]) {
      assert.equal(glowAt(side, az, el, 1).hue, 0, 'never in the middle 12 degrees: ' + az + ',' + el);
      assert.equal(glowAt(side, az, el, 1).ink, 0);
    }
    assert.ok(glowAt(side, side * 7, -6).hue < 0.05, 'nearly nothing just outside it');
    // nothing at the patch's own edges (no shape to read)
    assert.ok(glowAt(side, side * (40 - CORNERS.inDeg), -32).hue < 1e-6 && glowAt(side, side * 40, -32 - CORNERS.outDeg).hue < 1e-6 && glowAt(side, side * (40 + CORNERS.outDeg), -32).hue < 1e-6);
    assert.ok(glowAt(side, side * 30, -24).ink > 0.5, 'a wide under-wash under the hue');
  }
  assert.ok(CORNERS.inkR > CORNERS.inkL && CORNERS.inkR <= 0.4 && CORNERS.inkL <= 0.2, 'a light under-wash, stronger under the orange (a gold room)');
});

test('pass 25: the address knobs cornerdeg=<side>,<down> and cornergain=<n>', () => {
  assert.deepEqual(cornerKnobs(''), { azDeg: 40, elDeg: -32, gain: 1 });   // pass 33: was 24, -20
  assert.deepEqual(cornerKnobs('cornerdeg=30,15&cornergain=1.5'), { azDeg: 30, elDeg: -15, gain: 1.5 });
  assert.deepEqual(cornerKnobs(new URLSearchParams('cornerdeg=18')), { azDeg: 18, elDeg: -32, gain: 1 });
  assert.deepEqual(cornerKnobs('cornerdeg=99,-99&cornergain=9'), { azDeg: CORNER_KNOBS.sideMax, elDeg: -CORNER_KNOBS.downMax, gain: CORNER_KNOBS.gainMax });
  assert.deepEqual(cornerKnobs('cornerdeg=x,y&cornergain=nope'), { azDeg: 40, elDeg: -32, gain: 1 }, 'unreadable: as built');
  assert.equal(cornerKnobs('cornergain=0').gain, CORNER_KNOBS.gainMin);
  // the knobs move the brightest point
  const p = { azDeg: 30, elDeg: -15, gain: 1 };
  assert.ok(glowAt(1, 30, -15, 0, p).hue > 0.95);
  const c = cornerCentre(-1, undefined, p);
  assert.ok(Math.abs(Math.atan2(c.x, -c.z) * DEG + 30) < 1e-6);
});

// ---- the state -------------------------------------------------------------------------------------------------------
test('the corner follows cut.still (left) and cut.laser (right): rises over 0.6 s, holds, stays lit in use (pass 33; was out when used)', () => {
  const s = createCornerState();
  const cut = readyCut(false, false);
  let m = 0;
  for (let i = 0; i < 30; i++) m |= s.step(1 / 30, cut, true, false);
  assert.equal(m, 0); assert.equal(s.cover(0), 0); assert.equal(s.cover(1), 0);
  cut.still.ready = true;
  const moments = [];
  for (let i = 0; i < 6; i++) moments.push(s.step(1 / 30, cut, true, false));
  assert.equal(moments.filter((x) => x & 1).length, 1, 'one moment of ready');
  assert.equal(moments.filter((x) => x & 2).length, 0, 'the right one stays dark');
  assert.ok(s.cover(0) > 0 && s.cover(1) === 0);
  // the rise takes riseS (0.6 s): not full after 0.3 s
  for (let i = 0; i < 6; i++) s.step(1 / 30, cut, true, false);
  assert.ok(s.side[0].on > 0.3 && s.side[0].on < 0.9, 'half way: ' + s.side[0].on);
  // then a steady glow at the base
  for (let i = 0; i < 60; i++) s.step(1 / 30, cut, true, false);
  assert.ok(Math.abs(s.cover(0) - CORNERS.base) < 0.01, 'holds at the base');
  // used: the slow-mo starts -> the same corner stays lit, a little stronger, no new moment
  cut.still.ready = false; cut.still.on = true;
  m = 0;
  for (let i = 0; i < 15; i++) m |= s.step(1 / 30, cut, true, false);
  assert.equal(m, 0); assert.ok(s.cover(0) > CORNERS.base, 'stronger in use: ' + s.cover(0).toFixed(3));
  // ended: out within fallS
  cut.still.on = false;
  for (let i = 0; i < 16; i++) s.step(1 / 30, cut, true, false);
  assert.equal(s.cover(0), 0, 'gone within 0.55 s of the end');
  // the Laser, on the right
  cut.laser.ready = true;
  m = 0;
  for (let i = 0; i < 30; i++) m |= s.step(1 / 30, cut, true, false, 0.5);
  assert.equal(m, 2); assert.ok(s.cover(1) > 0 && s.cover(0) === 0);
});

test('pass 33 (was pass 25\'s swell): nothing in the glow changes faster than 0.3 s; ready is steady (the breath moves only an in-use glow)', () => {
  assert.ok(CORNERS.riseS >= 0.3 && CORNERS.fallS >= 0.3 && CORNERS.hushS >= 0.3 && CORNERS.useS >= 0.3);
  // steady while ready: the breath does not move the ready cover
  assert.equal(coverOf(1, 0, 0, false), coverOf(1, 0, 1, false));
});

test('low motion: a steady glow while ready, no breath', () => {
  const s = createCornerState();
  const cut = readyCut(true, true);
  const seen = new Set();
  for (let i = 0; i < 90; i++) { s.step(1 / 30, cut, true, true, (i % 30) / 30); if (i > 20) seen.add(s.cover(0).toFixed(4)); }
  assert.equal(seen.size, 1, 'one steady level');
  assert.ok(Math.abs(s.cover(0) - CORNERS.base) < 1e-9 && Math.abs(s.cover(1) - CORNERS.base) < 1e-9);
});

test('hidden out of play, in a theater run, while a take records, with flow=off, and while the house is paused', () => {
  assert.equal(cornersLive(readyCut(true, true)), true);
  for (const k of [{ phase: 'done' }, { phase: 'pick' }, { phase: 'count' }, { theater: true }, { recording: true }, { flowOn: false }]) {
    assert.equal(cornersLive({ ...readyCut(true, true), ...k }), false, JSON.stringify(k));
  }
  assert.equal(cornersLive(null), false);
  // a card or the Y menu: out over hushS on real time, back when play resumes, and no second moment
  const s = createCornerState();
  const cut = readyCut(true, false);
  let m = 0;
  for (let i = 0; i < 40; i++) m |= s.step(1 / 30, cut, true, false, 0.5);
  assert.equal(m, 1);
  assert.equal(s.hush(1 / 60, true), true, 'the hush begins');
  assert.equal(s.hush(1 / 60, true), false);
  for (let i = 0; i < 20; i++) s.hush(1 / 60, true);
  assert.equal(s.cover(0), 0, 'gone under the card');
  for (let i = 0; i < 30; i++) s.hush(1 / 60, false);
  m = 0;
  for (let i = 0; i < 30; i++) m |= s.step(1 / 30, cut, true, false, 0.5);
  assert.equal(m, 0, 'the same ready: no second chime');
  assert.ok(s.cover(0) > 0.3, 'back after the card');
});

test('a ready that lands with a card up (or within the grace) has its moment only once play resumes', () => {
  const s = createCornerState();
  const cut = readyCut(true, false);
  s.hush(1 / 60, true);
  let m = 0;
  for (let i = 0; i < 20; i++) m |= s.step(1 / 60, cut, true, false, 0.5);
  assert.equal(m, 0, 'nothing under the card');
  s.hush(1 / 60, false);
  const first = [];
  for (let i = 0; i < 30; i++) first.push(s.step(1 / 60, cut, true, false, 0.5));
  const at = first.findIndex((x) => x & 1);
  assert.ok(at >= Math.floor(CORNERS.graceS * 60) - 1, 'after the grace: frame ' + at);
  assert.equal(first.filter((x) => x & 1).length, 1);
});

// ---- one colour language ---------------------------------------------------------------------------------------------
test('one colour language: blue for the slow-mo, orange for the Laser, on the aim, the rails, the board and the hand rings', () => {
  assert.deepEqual([...CUE_RGB.slow], [0x4d, 0x94, 0xff]);
  assert.deepEqual([...CUE_RGB.laser], [0xff, 0x7a, 0x1f]);   // pass 25 (director): a deeper orange, so a gold room cannot swallow the Laser's colour
  assert.ok(CUE_HEX.slow && CUE_HEX.laser);
  const bl = cueLin('slow'), or = cueLin('laser');
  assert.ok(bl.b > bl.g && bl.g > bl.r && or.r > or.g && or.g > or.b);
  assert.equal(READY_AIM.blue, CUE_RGB.slow); assert.equal(READY_AIM.orange, CUE_RGB.laser);
  const a = createReadyAim();
  assert.equal(a.readyCol(0, [1, 2, 3]), CUE_RGB.slow); assert.equal(a.readyCol(1, [1, 2, 3]), CUE_RGB.laser, 'never the niche colour');
  assert.ok(RAIL_BLUE.b > RAIL_BLUE.r && RAIL_ORANGE.r > RAIL_ORANGE.b);
  const play = fs.readFileSync(path.join(here, '..', 'play', 'index.js'), 'utf8');
  assert.ok(play.includes('RCOL.ring = READY_AIM.blue;'), 'the slow-mo hand ring and burst');
  assert.ok(play.includes('CCOL.ready = READY_AIM.blue;'), 'the slow-mo ring\'s ready glow');
  assert.ok(play.includes('LCOL.ready = READY_AIM.orange;'), 'the Laser ring\'s ready glow');
  assert.ok(play.includes('LCOL.tick = _beamC;'), 'the beam keeps its own colours');
  const board = fs.readFileSync(path.join(here, '..', 'hud', 'board.js'), 'utf8');
  assert.ok(board.includes("capLum(cueLin('slow')") && board.includes("capLum(cueLin('laser')"));
  assert.ok(!/uColR\.value\.setRGB\(lc\./.test(board), 'the board\'s right socket no longer follows the niche');
});

// ---- the chimes ------------------------------------------------------------------------------------------------------
function fakeAudio({ music = true } = {}) {
  const log = { started: [], stopped: 0, gains: [], pans: [], music: [] };
  const node = () => ({ connect() {}, disconnect() {} });
  const ctx = {
    currentTime: 0, state: 'running',
    createGain() { const g = { ...node(), gain: { value: 1, setValueAtTime(v) { this.value = v; } } }; log.gains.push(g); return g; },
    createStereoPanner() { const p = { ...node(), pan: { value: 0 } }; log.pans.push(p); return p; },
    createBufferSource() { const s = { ...node(), buffer: null, playbackRate: { value: 1 }, start() { log.started.push(s.buffer); }, stop() { log.stopped++; } }; return s; },
    decodeAudioData(b, res) { res({ name: b.name || 'buf', duration: /chime1/.test(b.name) ? 1.46 : 1.63 }); },
  };
  // the music bus's gain (core/audio.js LEVELS.music 0.8), logging its automation
  const mg = { value: 0.8,
    cancelAndHoldAtTime(t) { log.music.push(['hold', t]); },
    cancelScheduledValues(t) { log.music.push(['cancel', t]); },
    setValueAtTime(v, t) { log.music.push(['set', v, t]); },
    linearRampToValueAtTime(v, t) { log.music.push(['ramp', v, t]); } };
  return { audio: { ready: true, ctx, sfx: node(), music: music ? { ...node(), gain: mg } : null }, log };
}
const fakeFetch = (u) => Promise.resolve({ ok: true, arrayBuffer: () => Promise.resolve({ name: u, slice() { return { name: u }; } }) });
const settle = () => new Promise((r) => setTimeout(r, 10));

test('pass 25: the chimes are CCP\'s own chime1 (slow-mo) and chime3 (Laser), louder, into the sfx bus, stopped under a card', async () => {
  assert.equal(CHIME_FILES.slow, '/__sounds/chime1.mp3');
  assert.equal(CHIME_FILES.laser, '/__sounds/chime3.mp3');
  assert.ok(POP_FILES[0].startsWith('/__sounds/'), 'beside the pops');
  assert.equal(SOUND.chimeGain, 0.6, 'pass 25: about 0.6 (pass 24: 0.26)');
  const { audio, log } = fakeAudio();
  const cut = { audio };
  const c = createChimes({ cut, fetchFn: fakeFetch });
  assert.equal(c.play('slow'), false, 'not decoded yet');
  c.warm(); await settle();
  assert.equal(c.stats().loaded, 2);
  assert.equal(c.play('slow'), true);
  assert.equal(log.started.at(-1).name, '/__sounds/chime1.mp3');
  assert.ok(log.pans.at(-1).pan.value < 0, 'toward the left hand');
  assert.equal(c.play('laser'), true);
  assert.equal(log.started.at(-1).name, '/__sounds/chime3.mp3');
  assert.ok(log.pans.at(-1).pan.value > 0);
  assert.ok(log.gains.some((g) => Math.abs(g.gain.value - SOUND.chimeGain) < 1e-9));
  c.hush();
  assert.equal(log.stopped, 2, 'both stop under a card');
  assert.equal(c.stats().sounding, 0);
  // no audio yet (no gesture): nothing plays, nothing throws
  const none = createChimes({ cut: { audio: null }, fetchFn: fakeFetch });
  assert.equal(none.play('slow'), false);
  // the chime path is a recording: no oscillator anywhere in the sound file
  const src = fs.readFileSync(path.join(here, '..', 'play', 'sound.js'), 'utf8');
  assert.ok(!/createOscillator|OscillatorNode/.test(src));
});

test('pass 28: a ready chime leaves the song\'s level alone', async () => {
  assert.equal(SOUND.duck, false);
  const { audio, log } = fakeAudio();
  const c = createChimes({ cut: { audio }, fetchFn: fakeFetch });
  c.warm(); await settle();
  audio.ctx.currentTime = 10;
  assert.equal(c.play('slow'), true); assert.equal(c.play('laser'), true);
  assert.equal(log.music.length, 0, 'nothing written to the music bus');
  assert.equal(c.stats().duck.ducks, 0);
});

test('pass 25: asked to, the song ducks about 5 dB under each chime, eased over 0.15 s, held for the chime, lifted under a card', async () => {
  assert.equal(SOUND.duckDb, -5); assert.equal(SOUND.duckS, 0.15);
  assert.ok(Math.abs(DUCK_K - 0.5623) < 1e-3);
  const { audio, log } = fakeAudio();
  const c = createChimes({ cut: { audio }, fetchFn: fakeFetch, duck: true });
  c.warm(); await settle();
  audio.ctx.currentTime = 10;
  assert.equal(c.play('slow'), true);
  const low = 0.8 * DUCK_K;
  const ramps = log.music.filter((e) => e[0] === 'ramp');
  assert.deepEqual(log.music[0], ['hold', 10], 'from where the song is now');
  assert.ok(Math.abs(ramps[0][1] - low) < 1e-9 && Math.abs(ramps[0][2] - 10.15) < 1e-9, 'down over 0.15 s');
  const held = log.music.find((e) => e[0] === 'set');
  assert.ok(Math.abs(held[1] - low) < 1e-9 && Math.abs(held[2] - (10 + 0.15 + 1.46)) < 1e-9, 'held for the chime\'s own length');
  assert.ok(Math.abs(ramps[1][1] - 0.8) < 1e-9 && Math.abs(ramps[1][2] - (10 + 0.3 + 1.46)) < 1e-9, 'back up over 0.15 s');
  // a second chime inside the duck: the duck is extended from the same level, never ducked twice
  audio.ctx.currentTime = 11;
  audio.music.gain.value = low;
  c.play('laser');
  const r2 = log.music.filter((e) => e[0] === 'ramp').slice(-2);
  assert.ok(Math.abs(r2[0][1] - low) < 1e-9, 'still the first duck\'s level, not ducked twice');
  assert.ok(Math.abs(r2[1][1] - 0.8) < 1e-9 && Math.abs(r2[1][2] - (11 + 0.3 + 1.63)) < 1e-9);
  // a card: the song comes back up at once
  audio.ctx.currentTime = 11.5;
  c.hush();
  const last = log.music.at(-1);
  assert.ok(last[0] === 'ramp' && Math.abs(last[1] - 0.8) < 1e-9 && Math.abs(last[2] - 11.65) < 1e-9, 'lifted over 0.15 s');
  const s = c.stats();
  assert.equal(s.duck.ducks, 2); assert.equal(s.duck.lifts, 1); assert.equal(s.gain, 0.6);
  assert.deepEqual(s.duck.lens, { slow: 1.46, laser: 1.63 });
  // no music bus (a page with no song): the chime still plays, nothing throws
  const bare = fakeAudio({ music: false });
  const c2 = createChimes({ cut: { audio: bare.audio }, fetchFn: fakeFetch, duck: true });
  c2.warm(); await settle();
  assert.equal(c2.play('slow'), true);
  assert.equal(c2.stats().duck.missing, 1);
  c2.hush();
});

// ---- mounted in the hud ----------------------------------------------------------------------------------------------
const dome = { preset: { palette: { accent: '#ff69b4', hot: '#ff1493', pale: '#ffe4f1', soft: '#e8c9ff', second: '#8a5cff' } }, on() { return () => {}; } };
const fakeSwitches = () => ({ option(n, c, f) { return f; }, onOption() { return () => {}; } });

test('mounted: the corners ride the head, one draw for both, none at rest, and ONE chime per ready moment', async () => {
  const realFetch = globalThis.fetch;
  globalThis.fetch = fakeFetch;
  try {
    const field = new THREE.Group();
    const head = new THREE.Group();
    const cut = createCut();
    const { audio, log } = fakeAudio();
    cut.audio = audio;
    const clock = { t: 0 };
    cut.setGrid(makeGrid({ bpm: 120, sections: [{ t: 0, kind: 'intro', energy: 0.4 }] }));
    cut.setTrack({ id: 'x', duration: 120, capS: null });
    cut.setClock(() => clock.t);
    const h = await mount({ THREE, field, scene: field, dome, cut, xr: { head, presenting: true }, boot: { switches: fakeSwitches() }, params: new URLSearchParams('') });
    const run = (s, dt = 1 / 30) => { for (let i = 0; i < Math.round(s / dt); i++) { clock.t += dt; cut.tick(dt); h.frame(dt); } };
    const mesh = head.getObjectByName('cut-hud-corners');
    assert.ok(mesh, 'on the head');
    assert.equal(field.getObjectByName('cut-hud-corners'), undefined, 'not in the field');
    cut.setPhase('play'); run(0.5);
    await settle(); run(0.1);
    assert.equal(mesh.visible, false, 'nothing ready: no draw');
    assert.equal(h.api.cues().played, 0);
    cut.flowDev({ charge: true }); run(0.2); cut.flowDev({}); run(1.0);
    let c = h.api.cues();
    assert.equal(mesh.visible, true);
    assert.equal(c.played, 1, 'one chime');
    assert.equal(log.started.at(-1).name, '/__sounds/chime1.mp3');
    assert.ok(c.corners.left.cover > 0.2 && c.corners.right.cover === 0);
    run(2); assert.equal(h.api.cues().played, 1, 'still one while it stays ready');
    // the Laser too: a second, its own chime
    cut.flowDev({ laser: true }); run(0.2); cut.flowDev({}); run(1.0);
    c = h.api.cues();
    assert.equal(c.played, 2); assert.equal(log.started.at(-1).name, '/__sounds/chime3.mp3');
    assert.ok(c.corners.right.cover > 0.2);
    assert.equal(c.corners.draws, 1, 'one draw for both corners');
    assert.equal(c.corners.range.count, CORNERS.grid * CORNERS.grid * 12, 'both sides in the one draw');
    // the slow-mo is used: pass 33, the left stays lit while it runs (pass 25: it went out), no chime
    assert.equal(cut.stillStart('left'), true);
    run(0.6);
    c = h.api.cues();
    assert.ok(c.corners.left.cover > CORNERS.base, 'stronger in use: ' + c.corners.left.cover); assert.equal(c.played, 2);
    assert.equal(c.corners.left.using, true);
    const per = CORNERS.grid * CORNERS.grid * 6;
    assert.equal(c.corners.draws, 1, 'still one draw');
    // the slow-mo runs out (hold and catch-up): the left goes out, only the right drawn
    run(8);
    c = h.api.cues();
    assert.equal(c.corners.left.cover, 0, 'out once the slow-mo has ended'); assert.equal(c.corners.left.using, false);
    assert.deepEqual(c.corners.range, { start: per, count: per }, 'pass 25: only the side that shows is drawn (one draw)');
    // a card: everything out on real time, a sounding chime stopped
    h.api.hush(0.05, true); for (let i = 0; i < 10; i++) h.api.hush(0.05, true);
    c = h.api.cues();
    assert.equal(c.corners.right.cover, 0); assert.equal(mesh.visible, false); assert.equal(c.hushes, 1);
    for (let i = 0; i < 10; i++) h.api.hush(0.05, false);
    run(0.6);
    assert.ok(h.api.cues().corners.right.cover > 0.2, 'back after the card'); assert.equal(h.api.cues().played, 2, 'no second chime');
    // the end card: out of play, out
    cut.setPhase('done'); run(0.6);
    assert.equal(mesh.visible, false);
    assert.ok(h.api.state().look.corners, 'numbers in the hud state');
    h.dispose();
    assert.equal(head.getObjectByName('cut-hud-corners'), undefined, 'taken off the head');
  } finally { globalThis.fetch = realFetch; }
});

test('mounted with no head (the flat page, node): the state runs, nothing is drawn, nothing throws', async () => {
  const field = new THREE.Group();
  const cut = createCut();
  const h = await mount({ THREE, field, scene: field, dome, cut, boot: { switches: fakeSwitches() }, params: new URLSearchParams('') });
  cut.setPhase('play');
  for (let i = 0; i < 10; i++) h.frame(1 / 30);
  assert.equal(h.api.cues().corners.mounted, false);
  h.dispose();
});
