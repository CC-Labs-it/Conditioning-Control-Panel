// node --test dome/cut/tests/p32-show-rush-word.test.mjs   pass 32 (lane SHOW): the Rush's word on the picture's top
// border (hud/rushWord.js). The owner: "make the rush visible with a text above the video (the top border, pretty
// big) so they know when is on". Pure numbers for both picture shapes, then the word mounted with the hud: it shows
// only while a Rush runs in a level, names the buff, rises in over 300 ms at least, fades out, keeps still at low
// motion, fades with the house's pause, one draw while it shows and none at rest. How it reads is for the stills.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, makeGrid } from '../core/contract.js';
import { faceDeg } from '../sync/heart.js';
import { BOARD, boardPlace } from '../hud/board.js';
import { RWORD, lineLayout, wordPlace, drawWordAtlas } from '../hud/rushWord.js';

class Ctx2D {
  constructor(c) { this.canvas = c; this.font = ''; this.drawn = []; }
  // about a bold font's widths: 0.6 of the size a letter
  measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.6 }; }
  fillText(s, x, y) { this.drawn.push({ s: String(s), x, y }); }
}
for (const m of ['clearRect', 'fillRect', 'strokeText', 'drawImage', 'save', 'restore', 'beginPath', 'closePath', 'moveTo', 'lineTo', 'arc', 'arcTo', 'fill', 'stroke', 'clip']) Ctx2D.prototype[m] = function () {};
Ctx2D.prototype.createLinearGradient = () => ({ addColorStop() {} });
class FakeCanvas { constructor(w = 1, h = 1) { this.width = w; this.height = h; this.ctx = null; } getContext() { return this.ctx || (this.ctx = new Ctx2D(this)); } }
globalThis.OffscreenCanvas = FakeCanvas;
globalThis.document = { createElement: () => new FakeCanvas() };

const webRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { mount } = await import('../hud/index.js');
const { createRushWord } = await import('../hud/rushWord.js');

const widthsOf = () => drawWordAtlas(new FakeCanvas(RWORD.atlas, RWORD.atlas), null);

test('the atlas: four words in one 256 px canvas, each in its own row and inside it', () => {
  const c = new FakeCanvas(RWORD.atlas, RWORD.atlas);
  const w = drawWordAtlas(c, null);
  assert.equal(RWORD.atlas, 256, 'no texture over 256 px');
  assert.equal(RWORD.words.length * RWORD.rowPx, RWORD.atlas);
  assert.deepEqual(c.getContext().drawn.map((d) => d.s), ['rush', 'chain', 'pierce', 'stream'], 'lowercase, the buffs\' own names');
  for (const word of RWORD.words) assert.ok(w[word] > 0 && RWORD.padPx + w[word] + RWORD.skirtPx <= RWORD.atlas, word);
  assert.ok(RWORD.baseline + RWORD.descent * RWORD.fontPx + RWORD.skirtPx * 0.5 <= RWORD.rowPx + 1, 'the descenders stay in the row');
  assert.ok(RWORD.baseline - RWORD.ascent * RWORD.fontPx - RWORD.skirtPx * 0.5 >= 0, 'the ascenders stay in the row');
});

test('pretty big: the widest line is about 18 degrees on a landscape picture, the letters one size whatever the buff', () => {
  const w = widthsOf();
  const widest = lineLayout(w, 'stream');
  assert.ok(Math.abs(Math.max(lineLayout(w, 'pierce').width, widest.width) - RWORD.wDeg) < 1e-9, 'the widest line is wDeg');
  for (const name of ['chain', 'pierce', 'stream']) {
    const l = lineLayout(w, name);
    assert.equal(l.cell, widest.cell, 'one letter size');
    assert.ok(l.width <= RWORD.wDeg + 1e-9 && l.width > 12, name + ' ' + l.width);
    assert.ok(l.rushX < 0 && l.nameX > 0, '"rush" on the left, the name beside it');
    assert.ok(Math.abs((l.rushX - l.rushW / 2 + l.nameX + l.nameW / 2)) < 1e-9, 'the line is centred');
  }
  assert.ok(lineLayout(w, null).rushX === 0, '"rush" alone is centred');
  assert.ok(widest.top + widest.bottom > 2.4, 'letters tall enough to read at a glance: ' + (widest.top + widest.bottom).toFixed(2));
});

test('both shapes: inside the picture\'s top border, under the scoreboard, never wider than the picture allows', () => {
  const w = widthsOf();
  const widest = lineLayout(w, 'stream');
  for (const [shape, aspect] of [['landscape', 16 / 9], ['portrait', 9 / 16]]) {
    const f = faceDeg(aspect);
    const p = wordPlace(f, 5, widest, {});
    const b = boardPlace(f, 5, {});
    assert.ok(Math.abs(p.top - (f.hi - RWORD.topGapDeg)) < 1e-9, shape + ': the ascenders\' top just under the picture\'s top edge');
    assert.ok(p.top < b.el - BOARD.hDeg / 2, shape + ': under the board\'s foot');
    const band = f.hi - p.bottom;
    assert.ok(band > 0 && band < 4.2, shape + ': only the top border is covered (' + band.toFixed(2) + ' degrees)');
    assert.ok(band < (f.hi - f.lo) * 0.15, shape + ': under a seventh of the picture\'s height');
    assert.ok(p.width <= 2 * f.halfAz * RWORD.maxShare + 1e-9, shape + ': inside the picture\'s width');
    assert.ok(p.dist < 5 && p.dist > b.dist, shape + ': behind the board and in front of the picture');
  }
  const land = wordPlace(faceDeg(16 / 9), 5, widest, {});
  assert.equal(land.k, 1, 'full size on a landscape picture');
  assert.equal(land.width, RWORD.wDeg);
});

// ---- mounted with the hud (the board on, as he plays)
const dome = { preset: { palette: { accent: '#ff69b4', hot: '#ff1493', pale: '#ffe4f1', soft: '#e8c9ff', second: '#8a5cff' } }, on() { return () => {}; } };
const fakeSwitches = () => ({ option: (n, c, f) => f, onOption: () => () => {} });
async function setup(query = '') {
  const field = new THREE.Group();
  const cut = createCut();
  cut.setGrid(makeGrid({ bpm: 120, sections: [{ t: 0, kind: 'intro', energy: 0.4 }] }));
  cut.setTrack({ id: 'x', duration: 120, capS: null });
  const h = await mount({ THREE, field, scene: field, dome, cut, boot: { switches: fakeSwitches() }, params: new URLSearchParams(query) });
  return { h, cut, field };
}
const step = (h, cut, s, dt = 1 / 30) => { for (let i = 0; i < Math.round(s / dt); i++) { cut.tick(dt); h.frame(dt); } };
const rw = (h) => h.api.state().look.rushWord;

test('mounted: nothing at rest, "rush" and the buff\'s name while a Rush runs, held through the out, gone after', async () => {
  const { h, cut, field } = await setup();
  cut.setPhase('play');
  step(h, cut, 1);
  assert.equal(rw(h).visible, false, 'no Rush: nothing');
  assert.equal(rw(h).draws, 0, 'no draw at rest');
  const mesh = field.getObjectByName('cut-hud-rushword-mesh');
  assert.ok(mesh, 'mounted with the board');
  cut.flowDev({ buff: 'pierce' });
  step(h, cut, 0.1);
  assert.equal(cut.buff.on, true);
  assert.equal(cut.buff.kind, 'pierce');
  const early = rw(h).alpha;
  assert.ok(early > 0 && early < 0.5, 'it rises, never pops in: ' + early);
  step(h, cut, 0.6);
  assert.equal(rw(h).visible, true);
  assert.equal(rw(h).name, 'pierce');
  assert.equal(rw(h).alpha, 1);
  assert.equal(rw(h).draws, 1, 'one draw while it shows');
  cut.flowDev({});
  cut.buff.on = false; cut.buff.kind = null;   // the Rush's end as the rule writes it
  step(h, cut, 0.2);
  assert.ok(rw(h).visible && rw(h).alpha < 1, 'fading out');
  assert.equal(rw(h).name, 'pierce', 'the name holds through the out');
  step(h, cut, 1);
  assert.equal(rw(h).visible, false);
  assert.equal(rw(h).draws, 0);
  h.dispose();
});

test('the in rises over 300 ms at least, nothing flashes, and low motion has no movement', async () => {
  const field = new THREE.Group();
  const w = createRushWord({ THREE, kit: null, parent: field, createCanvas: (a, b) => new FakeCanvas(a, b) });
  const face = faceDeg(16 / 9);
  const v = { on: true, name: 'chain', face, r: 5, size: 1, low: 0, tone: null };
  const mesh = field.getObjectByName('cut-hud-rushword-mesh');
  const box = () => mesh.material.uniforms.uBox.value[0].y;
  let t = 0, last = 0, firstFull = null, lifts = [];
  for (let i = 0; i < 60; i++) {
    w.frame(1 / 60, v); t += 1 / 60;
    const a = w.stats().alpha;
    assert.ok(a >= last - 1e-9, 'never dips while it comes in');
    if (a - last > 0.08) assert.fail('a step of ' + (a - last) + ' in one frame');
    last = a;
    lifts.push(box());
    if (a >= 1 && firstFull == null) firstFull = t;
  }
  assert.ok(firstFull >= 0.3, 'full only after 300 ms: ' + firstFull);
  assert.ok(lifts[0] < 0 && Math.abs(lifts[lifts.length - 1]) < 1e-9, 'it rises into place');
  // steady once in: the same numbers frame after frame (no pulse, no shake)
  const was = mesh.material.uniforms.uBox.value[1].toArray().join(',');
  for (let i = 0; i < 30; i++) w.frame(1 / 60, v);
  assert.equal(mesh.material.uniforms.uBox.value[1].toArray().join(','), was, 'steady while the Rush runs');
  w.dispose();
  // low motion: it only fades in
  const field2 = new THREE.Group();
  const w2 = createRushWord({ THREE, kit: null, parent: field2, createCanvas: (a, b) => new FakeCanvas(a, b) });
  const m2 = field2.getObjectByName('cut-hud-rushword-mesh');
  for (let i = 0; i < 40; i++) { w2.frame(1 / 60, { ...v, low: 1 }); assert.equal(m2.material.uniforms.uBox.value[0].y, 0, 'no movement at low motion'); }
  w2.dispose();
});

test('the house\'s pause fades the word with the board; the uniforms are the same objects every frame (no allocation)', async () => {
  const field = new THREE.Group();
  const w = createRushWord({ THREE, kit: null, parent: field, createCanvas: (a, b) => new FakeCanvas(a, b) });
  const v = { on: true, name: 'stream', face: faceDeg(9 / 16), r: 5, size: 1, low: 0, tone: null };
  for (let i = 0; i < 40; i++) w.frame(1 / 30, v);
  const U = field.getObjectByName('cut-hud-rushword-mesh').material.uniforms;
  const refs = [U.uBox.value[0], U.uBox.value[1], U.uUv.value[1], U.uWA.value, U.uDepth.value, U.uSideB.value];
  for (let i = 0; i < 10; i++) { w.hush(1 / 30, true); w.frame(1 / 30, v); }
  assert.equal(w.stats().visible, false, 'paused: gone over 0.3 s');
  for (let i = 0; i < 10; i++) { w.hush(1 / 30, false); w.frame(1 / 30, v); }
  assert.equal(w.stats().visible, true, 'back on resume');
  const now = [U.uBox.value[0], U.uBox.value[1], U.uUv.value[1], U.uWA.value, U.uDepth.value, U.uSideB.value];
  now.forEach((o, i) => assert.equal(o, refs[i]));
  assert.ok(w.stats().place.widestDeg <= 2 * faceDeg(9 / 16).halfAz * RWORD.maxShare + 0.01, 'portrait: inside the narrower picture');
  w.dispose();
});
