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
import { CORNERS, cornersLive, swellAt, coverOf, createCornerState, cornerCentre, cornerQuad } from '../hud/corners.js';
import { CUE_HEX, CUE_RGB, cueLin } from '../hud/cueColours.js';
import { READY_AIM, createReadyAim } from '../play/readyAim.js';
import { RAIL_BLUE, RAIL_ORANGE } from '../hud/rails.js';
import { SOUND, CHIME_FILES, POP_FILES, createChimes } from '../play/sound.js';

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
test('each corner hangs about 31 degrees to its side and 27 down, 1.5 m out, under 34 degrees across, facing the eye', () => {
  for (const side of [-1, 1]) {
    const c = cornerCentre(side);
    const L = Math.hypot(c.x, c.y, c.z);
    assert.ok(Math.abs(L - CORNERS.distM) < 1e-9 && CORNERS.distM >= 1.2 && CORNERS.distM <= 2, 'comfortable depth, not at the lens');
    assert.ok(Math.sign(c.x) === side, 'on its own side (left is the slow-mo)');
    assert.ok(Math.abs(Math.atan2(c.x, -c.z) * DEG - side * 31) < 1e-6);
    assert.ok(Math.abs(Math.asin(c.y / L) * DEG + 27) < 1e-6);
    const q = cornerQuad(side);
    const span = (a, b) => Math.acos((a[0] * b[0] + a[1] * b[1] + a[2] * b[2]) / (Math.hypot(...a) * Math.hypot(...b))) * DEG;
    assert.ok(span(q[0], q[1]) < 34 && span(q[0], q[2]) < 34, 'under 34 degrees across: ' + span(q[0], q[1]).toFixed(1));
    // the quad faces the eye: its normal is along the line of sight
    const e1 = q[1].map((v, i) => v - q[0][i]), e2 = q[2].map((v, i) => v - q[0][i]);
    const n = [e1[1] * e2[2] - e1[2] * e2[1], e1[2] * e2[0] - e1[0] * e2[2], e1[0] * e2[1] - e1[1] * e2[0]];
    const cos = Math.abs(n[0] * c.x + n[1] * c.y + n[2] * c.z) / (Math.hypot(...n) * L);
    assert.ok(cos > 0.999, 'faces the eye');
    // every corner of the quad inside the emulator's view (90 degrees tall, 16:9) and a Quest 3 eye's (about 45 down, 50 out)
    for (const p of q) {
      const az = Math.atan2(p[0], -p[2]) * DEG, el = Math.atan2(p[1], Math.hypot(p[0], p[2])) * DEG;
      assert.ok(Math.abs(az) < 60 && el > -50, 'the quad\'s far edge may leave the view, its bright middle stays inside: ' + az.toFixed(1) + ', ' + el.toFixed(1));
    }
  }
});

// ---- the state -------------------------------------------------------------------------------------------------------
test('the corner follows cut.still (left) and cut.laser (right): fades in over 0.4 s with one swell, out when used', () => {
  const s = createCornerState();
  const cut = readyCut(false, false);
  let m = 0;
  for (let i = 0; i < 30; i++) m |= s.step(1 / 30, cut, true, false, 0.5);
  assert.equal(m, 0); assert.equal(s.cover(0), 0); assert.equal(s.cover(1), 0);
  cut.still.ready = true;
  const moments = [];
  for (let i = 0; i < 6; i++) moments.push(s.step(1 / 30, cut, true, false, 0.5));
  assert.equal(moments.filter((x) => x & 1).length, 1, 'one moment of ready');
  assert.equal(moments.filter((x) => x & 2).length, 0, 'the right one stays dark');
  assert.ok(s.cover(0) > 0 && s.cover(1) === 0);
  // the fade in takes riseS (0.4 s): not full after 0.2 s
  for (let i = 0; i < 6; i++) s.step(1 / 30, cut, true, false, 0.5);
  assert.ok(s.side[0].on > 0.3 && s.side[0].on < 0.9, 'half way: ' + s.side[0].on);
  // the swell tops out above the settled glow, then settles
  let top = 0;
  for (let i = 0; i < 60; i++) { s.step(1 / 30, cut, true, false, 0.5); top = Math.max(top, s.cover(0)); }
  for (let i = 0; i < 30; i++) s.step(1 / 30, cut, true, false, 0.5);
  const settled = s.cover(0);
  assert.ok(top > settled * 1.2, 'one brighter swell: ' + top.toFixed(3) + ' over ' + settled.toFixed(3));
  assert.ok(Math.abs(settled - CORNERS.base) < 0.01, 'settles at the base');
  // used: the slow-mo starts -> fades out over fallS, no new moment
  cut.still.ready = false; cut.still.on = true;
  m = 0;
  for (let i = 0; i < 15; i++) m |= s.step(1 / 30, cut, true, false, 0.5);
  assert.equal(m, 0); assert.equal(s.cover(0), 0, 'gone within 0.5 s');
  // the Laser, on the right
  cut.laser.ready = true;
  m = 0;
  for (let i = 0; i < 30; i++) m |= s.step(1 / 30, cut, true, false, 0.5);
  assert.equal(m, 2); assert.ok(s.cover(1) > 0 && s.cover(0) === 0);
});

test('the breath is slow and gentle; nothing in the glow changes faster than 0.3 s', () => {
  assert.ok(CORNERS.riseS >= 0.3 && CORNERS.fallS >= 0.3 && CORNERS.hushS >= 0.3 && CORNERS.swellUpS >= 0.3 && CORNERS.swellDownS >= 0.3);
  // a full sweep of the breath moves the settled cover by under half of it
  const a = coverOf(1, 0, 0, false), b = coverOf(1, 0, 1, false);
  assert.ok(b > a && (b - a) / CORNERS.base < 0.5);
  // the swell starts and ends at zero and is smooth
  assert.equal(swellAt(-1), 0); assert.equal(swellAt(0), 0);
  assert.ok(Math.abs(swellAt(CORNERS.swellUpS) - 1) < 1e-9);
  assert.equal(swellAt(CORNERS.swellUpS + CORNERS.swellDownS), 0);
  let prev = 0, maxStep = 0;
  for (let t = 0; t < 2; t += 1 / 72) { const v = swellAt(t); maxStep = Math.max(maxStep, Math.abs(v - prev)); prev = v; }
  assert.ok(maxStep < 1 / 72 / 0.3 * 1.6, 'no jump: ' + maxStep.toFixed(4));
});

test('low motion: a steady glow, no swell and no breath', () => {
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
  assert.deepEqual([...CUE_RGB.laser], [0xff, 0x8a, 0x33]);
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
function fakeAudio() {
  const log = { started: [], stopped: 0, gains: [], pans: [] };
  const node = () => ({ connect() {}, disconnect() {} });
  const ctx = {
    currentTime: 0, state: 'running',
    createGain() { const g = { ...node(), gain: { value: 1, setValueAtTime(v) { this.value = v; } } }; log.gains.push(g); return g; },
    createStereoPanner() { const p = { ...node(), pan: { value: 0 } }; log.pans.push(p); return p; },
    createBufferSource() { const s = { ...node(), buffer: null, playbackRate: { value: 1 }, start() { log.started.push(s.buffer); }, stop() { log.stopped++; } }; return s; },
    decodeAudioData(b, res) { res({ name: b.name || 'buf' }); },
  };
  return { audio: { ready: true, ctx, sfx: node() }, log };
}
const fakeFetch = (u) => Promise.resolve({ ok: true, arrayBuffer: () => Promise.resolve({ name: u, slice() { return { name: u }; } }) });
const settle = () => new Promise((r) => setTimeout(r, 10));

test('the chimes are CCP\'s own chime1 (slow-mo) and chime3 (Laser), quiet, into the sfx bus, stopped under a card', async () => {
  assert.equal(CHIME_FILES.slow, '/__sounds/chime1.mp3');
  assert.equal(CHIME_FILES.laser, '/__sounds/chime3.mp3');
  assert.ok(POP_FILES[0].startsWith('/__sounds/'), 'beside the pops');
  assert.ok(Math.abs(SOUND.chimeGain / SOUND.popGain - 0.35) < 0.02, 'about 0.35 of a pop');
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
    // the slow-mo is used: the left goes out, no chime
    assert.equal(cut.stillStart('left'), true);
    run(0.6);
    c = h.api.cues();
    assert.equal(c.corners.left.cover, 0); assert.equal(c.played, 2);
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
