// node --test dome/cut/tests/p31-hud-quiet.test.mjs   pass 31 (lane HUD): the foot's score panel is hidden while the
// board shows (and in a theater run), and a hidden panel never redraws its canvas: before pass 31 it redrew up to 24 a
// second through every count-up of the score, for nobody. The first frame it shows again draws the score it missed.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, makeGrid } from '../core/contract.js';

class Ctx2D {
  constructor(c) { this.canvas = c; this.font = ''; }
  measureText(s) { return { width: String(s).length * 40 }; }
}
for (const m of ['clearRect', 'fillRect', 'fillText', 'strokeText', 'drawImage', 'save', 'restore', 'beginPath', 'closePath', 'moveTo', 'lineTo', 'arc', 'arcTo', 'fill', 'stroke', 'clip']) Ctx2D.prototype[m] = function () {};
Ctx2D.prototype.createLinearGradient = () => ({ addColorStop() {} });
class FakeCanvas { constructor(w = 1, h = 1) { this.width = w; this.height = h; } getContext() { return new Ctx2D(this); } }
globalThis.OffscreenCanvas = FakeCanvas;
globalThis.document = { createElement: () => new FakeCanvas() };
// a clock the test moves, so the panels' redraw budget (maxHz) is never what holds a redraw back
let clockMs = 0;
Object.defineProperty(globalThis, 'performance', { value: { now: () => clockMs }, configurable: true, writable: true });

const webRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { mount } = await import('../hud/index.js');

const dome = { preset: { palette: { accent: '#ff69b4', hot: '#ff1493', pale: '#ffe4f1', soft: '#e8c9ff', second: '#8a5cff' } }, on() { return () => {} } };

async function setup(query = '') {
  const field = new THREE.Group();
  const cut = createCut();
  cut.setGrid(makeGrid({ bpm: 120, sections: [{ t: 0, kind: 'intro', energy: 0.4 }] }));
  cut.setTrack({ id: 'x', duration: 60, capS: null });
  const h = await mount({ THREE, field, scene: field, dome, cut, boot: {}, params: new URLSearchParams(query) });
  return { h, cut };
}
const step = (h, cut, n = 1) => { for (let i = 0; i < n; i++) { clockMs += 1000 / 30; cut.tick(1 / 30); h.frame(1 / 30); } };

test('with the board on, the foot keeps its score hidden and its canvas is never redrawn while the score counts up', async () => {
  const { h, cut } = await setup('');
  cut.setPhase('play');
  step(h, cut, 30);
  const ui0 = h.api.state().look.ui;
  assert.ok(h.api.state().look.board && h.api.state().look.board.visible, 'the board shows');
  assert.equal(ui0.draws, 1, 'the foot draws its song line only, no score panel');
  const before = ui0.panelDraws;
  for (let k = 0; k < 20; k++) { cut.score.score += 250; cut.emit('score', cut.score); step(h, cut, 6); }
  const ui1 = h.api.state().look.ui;
  assert.equal(ui1.draws, 1);
  assert.equal(ui1.panelDraws, before, 'a hidden score panel never redraws: ' + before + ' -> ' + ui1.panelDraws);
  h.dispose();
});

test('board=off: the foot\'s score counts up and redraws as before, and lands on the score', async () => {
  const { h, cut } = await setup('board=off');
  cut.setPhase('play');
  step(h, cut, 30);
  const before = h.api.state().look.ui.panelDraws;
  for (let k = 0; k < 5; k++) { cut.score.score += 250; cut.emit('score', cut.score); step(h, cut, 12); }
  step(h, cut, 60);
  const ui = h.api.state().look.ui;
  assert.equal(ui.draws, 2, 'the score panel draws');
  assert.ok(ui.panelDraws > before, 'it redraws as the score grows');
  assert.equal(ui.shown, 1250, 'it lands on the score');
  h.dispose();
});

test('a theater run hides the foot\'s score without redraws; back in a game run it draws the score it missed at once', async () => {
  const { h, cut } = await setup('board=off');
  cut.setPhase('play');
  cut.setMode('watch');
  step(h, cut, 30);
  const before = h.api.state().look.ui.panelDraws;
  for (let k = 0; k < 5; k++) { cut.score.score += 100; cut.emit('score', cut.score); step(h, cut, 12); }
  assert.equal(h.api.state().look.ui.draws, 1);
  assert.equal(h.api.state().look.ui.panelDraws, before, 'no redraw while quiet');
  cut.setMode('play');
  step(h, cut, 30);
  const ui = h.api.state().look.ui;
  assert.equal(ui.draws, 2);
  assert.ok(ui.panelDraws > before, 'it draws once it shows');
  assert.equal(ui.shown, 500);
  h.dispose();
});
