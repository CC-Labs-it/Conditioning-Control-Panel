// node --test dome/cut/tests/p31-hud-face.test.mjs   pass 31 (lane HUD): the hud reads the picture's face into one object
// of its own every frame (haze/bus.js heartFaceDeg answered a new object a frame); the board, the rails, and the streak bar
// still follow the picture wherever it hangs, a frame after it moves, and before the light shell
// has said they keep their fallbacks. The board's words canvas is not touched while nothing it says changes.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, makeGrid } from '../core/contract.js';
import { hazeBus, heartFaceDeg, HEART_DEFAULT } from '../haze/bus.js';
import { boardPlace } from '../hud/board.js';
import { railPlace } from '../hud/rails.js';

class Ctx2D {
  constructor(c) { this.canvas = c; this.font = ''; }
  measureText(s) { return { width: String(s).length * 40 }; }
}
for (const m of ['clearRect', 'fillRect', 'fillText', 'strokeText', 'drawImage', 'save', 'restore', 'beginPath', 'closePath', 'moveTo', 'lineTo', 'arc', 'arcTo', 'fill', 'stroke', 'clip']) Ctx2D.prototype[m] = function () {};
Ctx2D.prototype.createLinearGradient = () => ({ addColorStop() {} });
class FakeCanvas { constructor(w = 1, h = 1) { this.width = w; this.height = h; } getContext() { return new Ctx2D(this); } }
globalThis.OffscreenCanvas = FakeCanvas;
globalThis.document = { createElement: () => new FakeCanvas() };
let clockMs = 0;
Object.defineProperty(globalThis, 'performance', { value: { now: () => clockMs }, configurable: true, writable: true });

const webRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { mount } = await import('../hud/index.js');
const dome = { preset: { palette: { accent: '#ff69b4', hot: '#ff1493', pale: '#ffe4f1', soft: '#e8c9ff', second: '#8a5cff' } }, on() { return () => {}; } };
const DEG = Math.PI / 180;

async function setup() {
  const field = new THREE.Group();
  const cut = createCut();
  cut.setGrid(makeGrid({ bpm: 120, sections: [{ t: 0, kind: 'intro', energy: 0.4 }] }));
  cut.setTrack({ id: 'x', duration: 60, capS: null });
  const h = await mount({ THREE, field, scene: field, dome, cut, boot: {}, params: new URLSearchParams('') });
  cut.setPhase('play');
  return { h, cut };
}
const step = (h, cut, n = 1) => { for (let i = 0; i < n; i++) { clockMs += 1000 / 30; cut.tick(1 / 30); h.frame(1 / 30); } };
const hang = (elDeg, halfAzDeg, halfElDeg) => { Object.assign(hazeBus.heart, { el: elDeg * DEG, halfAz: halfAzDeg * DEG, halfEl: halfElDeg * DEG, r: 5, set: true }); };
const close = (a, b, msg) => assert.ok(Math.abs(a - b) < 0.011, `${msg}: ${a} against ${b}`);

test('the board and the rails follow the picture as heartFaceDeg says it, frame after frame', async () => {
  const saved = { ...hazeBus.heart };
  try {
    const { h, cut } = await setup();
    for (const [el, az, he] of [[10.8, 23.2, 13.0], [5.9, 7.4, 15.9], [20, 30, 10]]) {   // a far landscape, a portrait, anything
      hang(el, az, he);
      step(h, cut, 20);
      const face = heartFaceDeg();
      const look = h.api.state().look;
      close(look.board.place.el, boardPlace(face, 5).el, 'the board over the picture');
      const rp = railPlace(face, 5);
      close(look.rails.place.az, rp.az, 'the rails beside it');
      close(look.rails.place.lo, rp.lo, 'the rails\' foot');
    }
    h.dispose();
  } finally { Object.assign(hazeBus.heart, saved); }
});

test('before the light shell has said, the hud keeps its fallbacks (no face)', async () => {
  const saved = { ...hazeBus.heart };
  try {
    Object.assign(hazeBus.heart, { ...HEART_DEFAULT, set: false });
    const { h, cut } = await setup();
    step(h, cut, 20);
    const look = h.api.state().look;
    close(look.board.place.el, boardPlace(null, 5).el, 'the board at its fallback');
    close(look.rails.place.az, railPlace(null, 5).az, 'the rails at theirs');
    h.dispose();
  } finally { Object.assign(hazeBus.heart, saved); }
});

test('the board\'s words canvas is redrawn only when what it says changes', async () => {
  const { h, cut } = await setup();
  step(h, cut, 40);
  const r0 = h.api.state().look.board.redraws;
  step(h, cut, 120);
  assert.equal(h.api.state().look.board.redraws, r0, 'idle: no redraw');
  cut.score.score += 300; cut.emit('score', cut.score);
  step(h, cut, 60);
  assert.ok(h.api.state().look.board.redraws > r0, 'a new score redraws');
  assert.equal(h.api.state().look.board.total + h.api.state().look.board.chip, 300);
  h.dispose();
});
