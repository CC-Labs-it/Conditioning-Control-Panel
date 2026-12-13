// node --test dome/cut/tests/levels-screen.test.mjs   lane LEVELS (round 10): the owner's "we should prob shrink by about
// 10 the screen of the video". The picture is drawn at SHRINK (0.9) of what its box fits, in both spans, every screen
// choice and both shapes, about the same middle; a portrait one keeps its drop and its foot sits higher than before;
// what hangs on it follows (the hud instrument under its foot, the corner score at its top left). No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, makeGrid } from '../core/contract.js';
import { pictureSpans, faceDeg, SCREENS, SHRINK, PORTRAIT_SHRINK, LANDSCAPE_SHRINK, PORTRAIT_DROP_DEG, shapeShrink, drawnShare } from '../sync/heart.js';
const kOf = (aspect) => SHRINK * (aspect < 1 ? PORTRAIT_SHRINK : LANDSCAPE_SHRINK);   // pass 26: a portrait picture is smaller again; pass 27: a landscape one too
import { hazeBus, heartFaceDeg, HEART_DEFAULT } from '../haze/bus.js';
import { cornerPlace, FACE_FALLBACK } from '../hud/corner.js';
import { footRiseDeg, LAYOUT } from '../hud/ui.js';

const DEG = Math.PI / 180;
const here = path.dirname(fileURLToPath(import.meta.url));

/** The round 6 fit (no shrink), worked out here on its own so the test does not read the code it checks. */
function fitted(aspect, choice) {
  const s = SCREENS[choice];
  let w = s.boxDeg[0], h = w / aspect;
  if (h > s.boxDeg[1]) { h = s.boxDeg[1]; w = h * aspect; }
  return { w, h };
}

test('the picture is a tenth smaller in both spans, every choice and shape, about the same middle', () => {
  assert.equal(SHRINK, 0.9);
  for (const choice of ['far', 'near']) for (const aspect of [360 / 640, 9 / 16, 1, 4 / 3, 16 / 9, 2.35]) {
    const s = pictureSpans(aspect, choice), f = fitted(aspect, choice);
    assert.ok(Math.abs(2 * s.halfAz / DEG - f.w * kOf(aspect)) < 1e-9, choice + ' ' + aspect + ' width');
    assert.ok(Math.abs(2 * s.halfEl / DEG - f.h * kOf(aspect)) < 1e-9, choice + ' ' + aspect + ' height');
    const drop = (aspect < 1 ? PORTRAIT_DROP_DEG : 0) + f.h * SHRINK * (1 - (aspect < 1 ? PORTRAIT_SHRINK : LANDSCAPE_SHRINK)) / 2;   // pass 26 and 27: shrunk from its top, the foot stays
    assert.ok(Math.abs(s.el / DEG - (SCREENS[choice].elDeg - drop)) < 1e-9, 'the same middle');
  }
});

test('a portrait picture keeps its 5 degree drop and its foot sits higher than in round 6, never further into the floor', () => {
  for (const choice of ['far', 'near']) {
    const f = faceDeg(9 / 16, choice);
    const before = SCREENS[choice].elDeg - PORTRAIT_DROP_DEG - SCREENS[choice].boxDeg[1] / 2;   // round 6's foot
    assert.ok(f.lo > before + 2.9, choice + ' foot ' + f.lo + ' against ' + before);
    assert.ok(f.drop > 5 && f.drop < 13, 'pass 26: the 5 degree drop and half of what the smaller picture gave up: ' + f.drop);
  }
  // far: 54 tall, from 14 down to 40 up; near: 59.4 tall, from 13.7 down to 45.7 up
  const far = faceDeg(9 / 16, 'far'), near = faceDeg(9 / 16, 'near');
  assert.ok(Math.abs(far.lo + 14) < 1e-9 && Math.abs(far.hi - 28.525) < 1e-9);   // pass 26: 40.5 tall, the same foot; pass 28: 42.525 tall (5 % bigger)
  assert.ok(Math.abs(near.lo + 13.7) < 1e-9 && Math.abs(near.hi - 33.0775) < 1e-9);
});

test('the defaults before a video is known are the far portrait box at SHRINK', () => {
  assert.ok(Math.abs(HEART_DEFAULT.halfEl / DEG - 27) < 1e-9 && Math.abs(HEART_DEFAULT.halfAz / DEG - 15.3) < 1e-9);
  assert.equal(FACE_FALLBACK.halfEl, 27); assert.equal(FACE_FALLBACK.lo, 18 - 27); assert.equal(FACE_FALLBACK.hi, 18 + 27);
});

test('the corner score follows the smaller picture\'s top left by itself', () => {
  for (const aspect of [9 / 16, 16 / 9]) {
    const f = faceDeg(aspect, 'far');
    const p = cornerPlace(f, 5, 9, 3);
    assert.ok(p.right < -f.halfAz && p.right > -f.halfAz - 4, 'just left of the rim: ' + p.right + ' against ' + f.halfAz);
    assert.ok(Math.abs(p.top - f.hi) < 1, 'at its top');
  }
});

test('the foot rises by what the shrink gave up under the middle', () => {
  assert.equal(footRiseDeg(27, 1), 0);
  assert.ok(Math.abs(footRiseDeg(27, 0.9) - 3) < 1e-9);
  assert.equal(footRiseDeg(NaN, 0.9), 0);
  for (const aspect of [9 / 16, 16 / 9]) {
    const f = faceDeg(aspect, 'far');
    const before = SCREENS.far.elDeg - f.drop - fitted(aspect, 'far').h / 2;
    assert.ok(Math.abs(f.lo - before - footRiseDeg(f.halfEl, kOf(aspect))) < 1e-9);
  }
});

// ---------------------------------------------------------------- the hud mounted in node, one frame and on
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
const elOf = (o) => Math.atan2(o.position.y, Math.hypot(o.position.x, o.position.z)) / DEG;

// pass 27 (FLIGHT): a landscape picture is now shrunk from its top too (LANDSCAPE_SHRINK), so its drop is no longer 0 and
// hud/index.js (lane STREAK's file) still reads `drop > 0` as "portrait" for the foot's rise: the landscape case waits
// on that line (patch request: S.footRise = footRiseDeg(halfEl, drop > 0 ? drawnShare(halfAz, halfEl) : SHRINK), sync/heart.js)
const hudShapes = (shapes) => async () => {
  const save = { ...hazeBus.heart };
  const errors = [];
  const was = console.error;
  console.error = (...a) => { errors.push(a.map(String).join(' ')); };
  try {
    const field = new THREE.Group();
    const cut = createCut();
    let clock = 0;
    cut.setClock(() => clock);
    cut.setGrid(makeGrid({ bpm: 120, offset: 0 }));
    cut.setTrack({ id: 'x', duration: 60, capS: null });
    const h = await mount({ THREE, field, scene: field, dome, cut, boot: { switches }, params: new URLSearchParams('') });
    cut.setPhase('play');
    const run = (s, dt = 1 / 36) => { for (let t = 0; t < s; t += dt) { clock += dt; cut.tick(dt); h.frame(dt); } };
    const g = field.getObjectByName('cut-hud');
    for (const [aspect, gap] of shapes) {
      const p = pictureSpans(aspect, 'far');
      Object.assign(hazeBus.heart, { el: p.el, halfAz: p.halfAz, halfEl: p.halfEl, r: p.r, drop: p.drop, set: true });
      run(0.3);
      const f = heartFaceDeg();
      const sink = h.api.state().look.waveSink;   // pass 27 (lane STREAK): the waveform sinks under the streak bar
      const el = elOf(g) + sink;
      // the instrument rose with the foot: round 6's place (LAYOUT.el less the drop) plus what the foot rose
      const want = LAYOUT.el - p.drop / DEG + footRiseDeg(f.halfEl, kOf(aspect));
      assert.ok(Math.abs(el - want) < 0.05, aspect + ': ' + el + ' against ' + want);
      if (gap != null) assert.ok(Math.abs(f.lo - el - gap) < 0.05, 'portrait: 3.5 degrees under the foot, ' + (f.lo - el));
      else assert.ok(f.lo - el > 5 && f.lo - el < 6, 'landscape: about 5.4 under the foot, ' + (f.lo - el));
      assert.ok(Math.abs(h.api.state().footRise - footRiseDeg(f.halfEl, kOf(aspect))) < 0.01);
    }
    h.dispose();
    assert.deepEqual(errors.filter((e) => /threw/.test(e)), []);
  } finally { console.error = was; Object.assign(hazeBus.heart, save); }
};
test('the hud instrument hangs under the smaller portrait picture\'s foot, the gap it had before', hudShapes([[9 / 16, 3.5]]));
test('the hud instrument hangs under the smaller landscape picture\'s foot, the gap it had before', hudShapes([[16 / 9, null]]));

test('pass 27: a landscape picture is drawn at 0.7 again, shrunk from its top so its foot stays; the play field keeps its size', async () => {
  const { playFaceDeg } = await import('../sync/heart.js');
  assert.equal(LANDSCAPE_SHRINK, 0.735);   // pass 28 (the owner: "the screen is too small , make it about 5% bigger"): 0.7 before
  for (const aspect of [1, 4 / 3, 16 / 9, 2.35]) assert.equal(shapeShrink(aspect), LANDSCAPE_SHRINK, 'square and 4:3 follow the landscape rule: ' + aspect);
  assert.equal(shapeShrink(9 / 16), PORTRAIT_SHRINK);
  const f = faceDeg(16 / 9, 'far'), before = faceDeg(16 / 9, 'far', 1);
  assert.ok(Math.abs(2 * f.halfAz - 66.15) < 1e-9 && Math.abs(2 * f.halfEl - 37.209375) < 1e-9, 'far 16:9 66.15 by 37.2 (pass 28, 63 by 35.4 before): ' + 2 * f.halfAz + ' by ' + 2 * f.halfEl);
  assert.ok(Math.abs(f.lo - before.lo) < 1e-9, 'the foot stays: ' + f.lo + ' against ' + before.lo);
  assert.ok(f.hi < before.hi - 12, 'the top comes down (pass 28: 5 % less far than in pass 27): ' + f.hi);
  const play = playFaceDeg(16 / 9, 'far');
  assert.ok(Math.abs(play.halfAz - 45) < 1e-9 && Math.abs(play.lo - before.lo) < 1e-9 && Math.abs(play.hi - before.hi) < 1e-9, 'the play field is the size it was');
  for (const aspect of [9 / 16, 16 / 9]) { const s = pictureSpans(aspect, 'far'); assert.ok(Math.abs(drawnShare(s.halfAz, s.halfEl) - kOf(aspect)) < 1e-9); }
});
