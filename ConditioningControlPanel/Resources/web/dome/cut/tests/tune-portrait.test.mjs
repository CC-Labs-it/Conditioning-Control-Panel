// node --test dome/cut/tests/tune-portrait.test.mjs   lane TUNE (round 6): the owner's "the vertical videos might wanna
// be adjusted slightly down". A portrait picture comes down PORTRAIT_DROP_DEG and a landscape one stays; what hangs on
// the picture follows it (the hud at its foot, the streak's vanishing point, the words printed on it, the take lane's
// count); the hud ticks the waveform for each recorded press; the stream lane shows no result card while recording.
// No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, makeGrid } from '../core/contract.js';
import { pictureSpans, faceDeg, PORTRAIT_DROP_DEG, SCREENS } from '../sync/heart.js';
import { hazeBus, heartDropDeg, heartFaceDeg, HEART_DEFAULT } from '../haze/bus.js';
import { countSpot } from '../take/record.js';
import { showsResult } from '../stream/flow.js';
import { wordPose, screenSpot, makePose } from '../words/cursor.js';

const DEG = Math.PI / 180;
const here = path.dirname(fileURLToPath(import.meta.url));

test('a portrait picture comes down PORTRAIT_DROP_DEG, a landscape or square one only by what its own shrink gave up (pass 27)', () => {
  assert.equal(PORTRAIT_DROP_DEG, 5);
  for (const choice of ['far', 'near']) {
    const port = pictureSpans(360 / 640, choice), land = pictureSpans(16 / 9, choice), sq = pictureSpans(1, choice);
    const more = SCREENS[choice].boxDeg[1] * 0.9 * (1 - 0.7875) / 2;   // pass 28: 0.7875 of its height (0.75 in pass 26)   // pass 26: shrunk to three quarters from its top, so its middle comes down half of what it gave up
    assert.ok(Math.abs(port.el / DEG - (SCREENS[choice].elDeg - 5 - more)) < 1e-9, choice + ' portrait middle ' + port.el / DEG);
    assert.ok(Math.abs(port.drop / DEG - 5 - more) < 1e-9);
    // pass 27: a landscape or square picture is shrunk to 0.7 from its top: its foot stays, its middle comes down half of
    // what it gave up (and nothing of the portrait drop)
    const LK = 0.735;   // pass 28: 0.7 before
    const landH = 2 * land.halfEl / DEG / LK, sqH = 2 * sq.halfEl / DEG / LK;
    assert.ok(Math.abs(land.el / DEG - (SCREENS[choice].elDeg - landH * (1 - LK) / 2)) < 1e-9, choice + ' landscape foot stays');
    assert.ok(Math.abs(land.drop / DEG - landH * (1 - LK) / 2) < 1e-9);
    assert.ok(Math.abs(sq.el / DEG - (SCREENS[choice].elDeg - sqH * (1 - LK) / 2)) < 1e-9);
    // its size is the box's at SHRINK (round 10): the drop only moves its place
    const before = 2 * port.halfEl / DEG;
    assert.ok(Math.abs(before - SCREENS[choice].boxDeg[1] * 0.9 * 0.7875) < 0.5);
  }
  const f = faceDeg(9 / 16, 'far');
  assert.ok(Math.abs(f.el - 7.2625) < 1e-9 && Math.abs(f.lo + 14) < 1e-9 && Math.abs(f.hi - 28.525) < 1e-9 && Math.abs(f.drop - 10.7375) < 1e-9);   // pass 28
});

test('the light shell hands the drop on (haze/bus.js), and nothing is lowered before a video is known', () => {
  const save = { ...hazeBus.heart };
  try {
    Object.assign(hazeBus.heart, HEART_DEFAULT, { set: false });
    assert.equal(heartDropDeg(), 0);
    assert.equal(heartFaceDeg(), null);
    const lights = readFileSync(path.join(here, '..', 'sync', 'lights.js'), 'utf8');
    assert.match(lights, /setHeart\(el, halfAz, halfEl, r = null, drop = 0\)/);
    assert.match(lights, /h\.drop = Number\.isFinite\(drop\) \? drop : 0;/);
    const p = pictureSpans(360 / 640, 'far');
    Object.assign(hazeBus.heart, { el: p.el, halfAz: p.halfAz, halfEl: p.halfEl, r: p.r, drop: p.drop, set: true });
    assert.ok(Math.abs(heartDropDeg() - 10.7375) < 1e-9);   // pass 28: 11.75 before the 5 % larger picture
    const f = heartFaceDeg();
    assert.ok(Math.abs(f.el - 7.2625) < 1e-9 && Math.abs(f.lo + 14) < 1e-9);   // pass 28: 6.25 before
  } finally { Object.assign(hazeBus.heart, save); }
});

test('the take lane\'s count comes down as far, and never into the floor', () => {
  const base = { el: -26, d: 2.2 };
  assert.deepEqual(countSpot(base, 0), base);
  const s = countSpot(base, 5);
  assert.equal(s.el, -31);
  const under = (p) => p.d * Math.sin(-p.el * DEG);
  assert.ok(Math.abs(under(s) - under(base)) < 1e-9, 'as high over the floor as before');
  assert.ok(s.d < base.d && s.d > 1.6);
});

test('a word printed on the video and its lift-off point come down with the picture', () => {
  const w = { id: 'w1', text: 'OBEY', showAt: 10, flyAt: 12, cutAt: 13, az: 5, el: 4 };
  const sp = screenSpot(w);
  const a = wordPose(w, 11, sp, makePose()).pos;
  const lowered = { az: sp.az, el: sp.el - 5 };
  const b = wordPose(w, 11, lowered, makePose()).pos;
  const elOf = (p) => Math.atan2(p.y, Math.hypot(p.x, p.z)) / DEG;
  assert.ok(Math.abs(elOf(a) - elOf(b) - 5) < 1e-6);
  const src = readFileSync(path.join(here, '..', 'words', 'index.js'), 'utf8');
  assert.match(src, /dropNow = heartDropDeg\(\);/);
  assert.match(src, /function spotOf\(r\) \{ r\.spot\.el = r\.el0 - dropNow; return r\.spot; \}/);
  assert.equal((src.match(/wordPose\(w, [^,]+, r\.spot/g) || []).length, 0, 'every pose reads the lowered spot');
});

test('the stream lane\'s result card stays away while the owner records a take', () => {
  assert.equal(showsResult(true), false);
  assert.equal(showsResult(false), true);
  const src = readFileSync(path.join(here, '..', 'stream', 'index.js'), 'utf8');
  // pass 15 (lane SCORE): a Play run with a record shows the results card in place of the plain one, under the same rule
  assert.match(src, /show\(showsResult\(cut\.recording\) \? \(booked \? result\.panel : done\.panel\) : null\);/);
  const take = readFileSync(path.join(here, '..', 'take', 'index.js'), 'utf8');
  assert.equal(take.includes("'cut-done'"), false, 'the take lane no longer hides it itself');
});

// ---------------------------------------------------------------- the hud, mounted in node with three.js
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
const dome = { preset: { palette: { accent: '#ff69b4', hot: '#ff1493', pale: '#ffe4f1', soft: '#e8c9ff', second: '#8a5cff' } }, on() { return () => {}; } };
const switches = { option: (n, c, f) => f, onOption: () => () => {} };

async function setup() {
  const field = new THREE.Group();
  const cut = createCut();
  let clock = 0;
  cut.setClock(() => clock);
  cut.setGrid(makeGrid({ bpm: 120, offset: 0 }));
  cut.setTrack({ id: 'x', duration: 60, capS: null });
  const h = await mount({ THREE, field, scene: field, dome, cut, boot: { switches }, params: new URLSearchParams('') });
  const run = (s, dt = 1 / 36) => { for (let t = 0; t < s; t += dt) { clock += dt; cut.tick(dt); h.frame(dt); } };
  return { h, cut, field, run, setT: (t) => { clock = t; cut.resync(); } };
}
const elOf = (o) => Math.atan2(o.position.y, Math.hypot(o.position.x, o.position.z)) / DEG;

test('the hud at the video\'s foot comes down with a portrait picture, and stays for a landscape one', async () => {
  const save = { ...hazeBus.heart };
  try {
    const { h, cut, field, run } = await setup();
    cut.setPhase('play');
    Object.assign(hazeBus.heart, { drop: 0, set: true });
    run(0.2);
    const g = field.getObjectByName('cut-hud');
    const sunk = () => elOf(g) + h.api.state().look.waveSink;   // pass 27 (lane STREAK): less the waveform's sink under the streak bar
    const flat = sunk();
    Object.assign(hazeBus.heart, { drop: 10.7375 * DEG, halfEl: 21.2625 * DEG });   // pass 26: the far portrait picture as it hangs now (the same foot as before)
    run(0.2);
    assert.ok(Math.abs(flat - sunk() - 5) < 0.05, 'lowered by ' + (flat - sunk()));
    Object.assign(hazeBus.heart, { drop: 0, halfEl: 27 * DEG });
    run(0.2);
    assert.ok(Math.abs(sunk() - flat) < 0.05, 'back where it was');
    h.dispose();
  } finally { Object.assign(hazeBus.heart, save); }
});

test('each recorded press ticks the waveform against the beat, as a shot that hit does', async () => {
  const { h, cut, run, setT } = await setup();
  cut.setPhase('play');
  setT(20);
  run(0.3);
  assert.equal(h.api.state().waveform.marks, 0);
  cut.emit('tap', { t: cut.time(), hand: 'right', button: 'trigger', az: 0, el: 10 });
  cut.emit('tap', { t: cut.time() + 0.01, hand: 'left', button: 'trigger', az: 0, el: 10 });
  cut.emit('tap', { hand: 'left', button: 'a' });   // no time: nothing
  run(1 / 36);
  assert.equal(h.api.state().waveform.marks, 2);
  h.dispose();
});
