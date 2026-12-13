// node --test dome/cut/tests/hud-corner.test.mjs   round 8, lane FAR: the quiet score at the video's top left corner.
// It hangs just outside the picture's top left corner for a portrait and a landscape video (the light shell's heart,
// haze/bus.js), shows only while the level plays and never while the owner records, ticks brighter only when the score
// grows (nothing pulses on its own), and the ui option sizes or hides it. No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, makeGrid } from '../core/contract.js';
import { faceDeg, SCREENS } from '../sync/heart.js';
import { cornerPlace, CORNER, FACE_FALLBACK } from '../hud/corner.js';
import { hazeBus } from '../haze/bus.js';

class Ctx2D {
  constructor(c) { this.canvas = c; this.font = ''; }
  measureText(s) { return { width: String(s).length * 40 }; }
}
for (const m of ['clearRect', 'fillRect', 'fillText', 'strokeText', 'drawImage', 'save', 'restore', 'beginPath', 'closePath', 'moveTo', 'lineTo', 'arc', 'arcTo', 'fill', 'stroke', 'clip']) Ctx2D.prototype[m] = function () {};
Ctx2D.prototype.createLinearGradient = () => ({ addColorStop() {} });
class FakeCanvas { constructor(w = 1, h = 1) { this.width = w; this.height = h; } getContext() { return new Ctx2D(this); } }
globalThis.OffscreenCanvas = FakeCanvas;
globalThis.document = { createElement: () => new FakeCanvas() };

const webRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { mount } = await import('../hud/index.js');

const DEG = Math.PI / 180;
const dome = { preset: { palette: { accent: '#ff69b4', hot: '#ff1493', pale: '#ffe4f1', soft: '#e8c9ff', second: '#8a5cff' } }, on() { return () => {}; } };
function fakeSwitches(values = {}) {
  return { option(name, choices, fallback) { return values[name] && choices.includes(values[name]) ? values[name] : fallback; }, onOption() { return () => {}; } };
}
async function setup(values = {}) {
  const field = new THREE.Group();
  const cut = createCut();
  cut.setGrid(makeGrid({ bpm: 120 }));
  cut.setTrack({ id: 'x', duration: 60, capS: null });
  const h = await mount({ THREE, field, scene: field, dome, cut, boot: { switches: fakeSwitches(values) }, params: new URLSearchParams('board=off') });   // pass 22: today's hud (the board takes the corner's place)
  return { h, cut, field };
}
/** What the light shell writes for a picture of this aspect (sync/lights.js setHeart, from sync/heart.js). */
function hang(aspect, choice = 'far') {
  const f = faceDeg(aspect, choice);
  Object.assign(hazeBus.heart, { el: f.el * DEG, halfAz: f.halfAz * DEG, halfEl: f.halfEl * DEG, r: SCREENS[choice].r, drop: f.drop * DEG, set: true });
  return f;
}
const angOf = (p) => { const d = Math.hypot(p.x, p.y, p.z); return { az: Math.atan2(p.x, -p.z) / DEG, el: Math.asin(p.y / d) / DEG, d }; };

test('the place: just outside the top left corner of a portrait and of a landscape picture, in front of its face', () => {
  for (const aspect of [9 / 16, 16 / 9]) {
    for (const choice of ['far', 'near']) {
      const f = faceDeg(aspect, choice);
      const p = cornerPlace(f, SCREENS[choice].r, 9, 3);
      assert.ok(p.right < -f.halfAz && p.right > -f.halfAz - 3, aspect.toFixed(2) + ' ' + choice + ': its right end just left of the left rim: ' + p.right + ' against ' + -f.halfAz);
      assert.ok(p.top <= f.hi && p.top > f.hi - 1.5, 'its top level with the picture\'s top: ' + p.top + ' against ' + f.hi);
      assert.ok(p.az < p.right && p.el < p.top, 'the panel lies left of and under that point');
      assert.ok(p.dist < SCREENS[choice].r && p.dist > SCREENS[choice].r - 0.6, 'a little in front of the picture: ' + p.dist);
    }
  }
  const portrait = cornerPlace(faceDeg(9 / 16), 5, 9, 3), landscape = cornerPlace(faceDeg(16 / 9), 5, 9, 3);
  assert.ok(landscape.right < portrait.right - 20, 'a landscape picture\'s corner is far out to the left: ' + landscape.right + ' against ' + portrait.right);
  assert.ok(portrait.top < landscape.top && landscape.top - portrait.top < 18);   // pass 26: the smaller portrait picture's top is lower
  // a portrait picture hangs lowered (sync/heart.js PORTRAIT_DROP_DEG): its corner comes down with it
  assert.ok(Math.abs(portrait.top - faceDeg(9 / 16).hi) < 1);
  // no heart yet: the default picture's corner
  assert.equal(cornerPlace(null, NaN, 9, 3).right, -(FACE_FALLBACK.halfAz + CORNER.padAz));
});

test('mounted: it follows the picture\'s real place for a portrait and a landscape video', async () => {
  const { h, cut, field } = await setup();
  cut.setPhase('play');
  const mesh = field.getObjectByName('cut-hud-corner');
  assert.ok(mesh, 'the corner score is in the field');
  const seen = {};
  for (const [name, aspect] of [['portrait', 9 / 16], ['landscape', 16 / 9]]) {
    const f = hang(aspect);
    for (let i = 0; i < 4; i++) { cut.tick(1 / 30); h.frame(1 / 30); }
    const a = angOf(mesh.position);
    // the panel's middle, then its right end is half its width to the right (the number is laid out to its right end)
    const st = h.api.state().look.corner;
    assert.ok(st.visible);
    assert.ok(Math.abs(st.place.right + f.halfAz + CORNER.padAz) < 0.01, name + ': right end ' + st.place.right);
    assert.ok(a.az < -f.halfAz && a.az > -f.halfAz - 10, name + ': left of the picture: ' + a.az.toFixed(1));
    assert.ok(a.el < f.hi && a.el > f.hi - 4, name + ': at the top: ' + a.el.toFixed(1) + ' against ' + f.hi.toFixed(1));
    assert.ok(Math.abs(a.d - (SCREENS.far.r - CORNER.inM)) < 1e-6);
    seen[name] = a;
  }
  assert.ok(seen.landscape.az < seen.portrait.az - 20, 'it moved with the picture');
  h.dispose();
  hazeBus.heart.set = false;
});

test('quiet: low strength at rest, a tick of light only when the score grows, nothing pulsing on its own, never while recording', async () => {
  const { h, cut } = await setup();
  hang(9 / 16);
  for (let i = 0; i < 6; i++) h.frame(1 / 30);
  assert.equal(h.api.state().look.corner.visible, false, 'nothing before play');
  cut.setPhase('play');
  const alphas = [];
  for (let i = 0; i < 120; i++) {
    cut.tick(1 / 30);
    // the music runs: beats cross and the kick rises and falls; the score stands still
    cut.energy.kick = (i % 15) / 15;
    h.frame(1 / 30);
    if (i > 60) alphas.push(h.api.state().look.corner.alpha);
  }
  const rest = alphas[0];
  assert.ok(alphas.every((a) => a === rest), 'nothing pulses on its own: ' + [...new Set(alphas)].join(', '));
  assert.ok(rest > 0.2 && rest <= 0.5, 'visible but quiet: ' + rest);
  cut.score.score = 30; cut.emit('score', cut.score);
  h.frame(1 / 30);
  let st = h.api.state().look.corner;
  assert.equal(st.shown, 30);
  assert.equal(st.grows, 1);
  assert.ok(st.alpha > rest + 0.2, 'a tick of light as it grows: ' + st.alpha);
  for (let i = 0; i < 30; i++) h.frame(1 / 30);
  st = h.api.state().look.corner;
  assert.equal(st.alpha, rest, 'and back to quiet');
  // the owner records a take: hidden (nothing is scored then)
  cut.setRecording(true);
  for (let i = 0; i < 4; i++) h.frame(1 / 30);
  assert.equal(h.api.state().look.corner.visible, false, 'hidden while recording');
  h.dispose();
  hazeBus.heart.set = false;
});

test('the ui option: small makes it smaller at the same corner, off hides it', async () => {
  hang(16 / 9);
  const full = await setup();
  const small = await setup({ ui: 'small' });
  const off = await setup({ ui: 'off' });
  for (const s of [full, small, off]) { s.cut.setPhase('play'); for (let i = 0; i < 4; i++) { s.cut.tick(1 / 30); s.h.frame(1 / 30); } }
  const mf = full.field.getObjectByName('cut-hud-corner'), ms = small.field.getObjectByName('cut-hud-corner');
  assert.ok(ms.scale.x < mf.scale.x * 0.8, 'smaller');
  assert.equal(small.h.api.state().look.corner.place.right, full.h.api.state().look.corner.place.right, 'its right end stays at the corner');
  assert.equal(off.h.api.state().look.corner.visible, false);
  for (const s of [full, small, off]) s.h.dispose();
  hazeBus.heart.set = false;
});
