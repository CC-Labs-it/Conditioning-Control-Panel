// Lane HOUSE (round 9): the quiet hud of theater mode (hud/quiet.js, hud/index.js, hud/ui.js), mounted in node with
// three.js and a canvas stand-in (the harness of hud-mount.test.mjs): no score, no corner score, no streak meter, no
// streak and no hit marks in a theater run, the waveform soft unless the owner flips it there, and play as it was.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, makeGrid } from '../core/contract.js';
import { createQuietChoice, quietWave, quietNudge, QUIET, hudParts } from '../hud/quiet.js';

class Ctx2D {
  constructor(c) { this.canvas = c; this.font = ''; }
  measureText(s) { return { width: String(s).length * 40 }; }
}
for (const m of ['clearRect', 'fillRect', 'fillText', 'strokeText', 'drawImage', 'save', 'restore', 'beginPath', 'closePath', 'moveTo', 'lineTo', 'arc', 'arcTo', 'fill', 'stroke', 'clip']) Ctx2D.prototype[m] = function () {};
Ctx2D.prototype.createLinearGradient = () => ({ addColorStop() {} });
class FakeCanvas { constructor(w = 1, h = 1) { this.width = w; this.height = h; } getContext() { return new Ctx2D(this); } }
globalThis.OffscreenCanvas = globalThis.OffscreenCanvas || FakeCanvas;
globalThis.document = globalThis.document || { createElement: () => new FakeCanvas() };

const webRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { mount } = await import('../hud/index.js');

function fakeSwitches(values = {}) {
  const listeners = new Map();
  return {
    option(name, choices, fallback) { return values[name] && choices.includes(values[name]) ? values[name] : fallback; },
    onOption(name, fn) { listeners.set(name, fn); return () => listeners.delete(name); },
    set(name, v) { const fn = listeners.get(name); if (fn) fn(v); },
  };
}
const dome = { preset: { palette: { accent: '#ff69b4', hot: '#ff1493', pale: '#ffe4f1', soft: '#e8c9ff', second: '#8a5cff' } }, on() { return () => {}; } };
async function setup({ values = {}, mode = 'play' } = {}) {
  const field = new THREE.Group();
  const cut = createCut();
  cut.setMode(mode);
  cut.setGrid(makeGrid({ bpm: 120, sections: [{ t: 0, kind: 'intro', energy: 0.4 }, { t: 30, kind: 'drop', energy: 1 }] }));
  cut.setTrack({ id: 'x', duration: 60, capS: null });
  cut.setPlan([{ at: 1.58, popAt: 2 }, { at: 3.58, popAt: 4 }]);
  const switches = fakeSwitches(values);
  const h = await mount({ THREE, field, scene: field, dome, cut, boot: { switches }, params: new URLSearchParams('board=off') });   // pass 22: today's hud
  return { h, cut, field, switches };
}
const visibleDraws = (field) => { let n = 0; field.traverse((o) => { if (o.isMesh && o.visible) { let p = o, vis = true; while (p) { if (!p.visible) vis = false; p = p.parent; } if (vis) n++; } }); return n; };
const run = (h, cut, n = 30) => { for (let i = 0; i < n; i++) { cut.tick(1 / 30); h.frame(1 / 30); } };

test('quiet.js: the wave starts soft in every theater mode, the nudge off in watch and deeper; a flip there holds', () => {
  assert.deepEqual(['play', 'watch', 'bubbles', 'deeper'].map(quietWave), [false, true, true, true]);
  assert.deepEqual(['play', 'watch', 'bubbles', 'deeper'].map(quietNudge), [false, true, false, true]);
  const n = createQuietChoice({ quiet: QUIET.nudge, when: quietNudge });
  assert.equal(n.value('play', 'soft'), 'soft');
  assert.equal(n.value('watch', 'soft'), 'off');
  assert.equal(n.value('bubbles', 'strong'), 'strong', 'bubbles keeps the nudge');
  n.flipped('play');
  assert.equal(n.value('deeper', 'strong'), 'off', 'a flip during play does not count for theater');
  n.flipped('deeper');
  assert.equal(n.value('deeper', 'strong'), 'strong', 'his flip in a quiet run is his pick from then on');
  assert.equal(n.value('watch', 'soft'), 'soft');
  assert.deepEqual(hudParts(true), { score: false, corner: false, meter: false, marks: false, targets: false });
  assert.ok(Object.values(hudParts(false)).every(Boolean));
});

test('a watch run: no score, no corner score, no meter; the waveform soft and the song line on; three draws instead of five', async () => {
  const { h, cut, field } = await setup({ mode: 'watch' });
  cut.setPhase('play');
  cut.score.score = 900; cut.emit('score', cut.score);
  run(h, cut);
  const st = h.api.state();
  assert.equal(st.quiet, true);
  assert.equal(st.wave, 'bright', 'his stored pick is untouched');
  assert.equal(st.waveShown, 'soft', 'the waveform soft in a theater run');
  assert.equal(st.look.ui.visible, true, 'the song line stays');
  assert.equal(st.look.ui.draws, 1, 'the score panel is not drawn');
  assert.equal(st.look.ui.quiet, true, 'the strip draws no meter');
  assert.equal(st.look.corner.draws, 0, 'no corner score');
  assert.equal(st.waveform.targets, 0, 'no kick stands taller for a target');
  assert.equal(visibleDraws(field), 3, 'the strip and the waveform\'s two');
  h.dispose();
});

test('a theater run opens no streak and leaves no hit mark; play keeps both', async () => {
  for (const mode of ['bubbles', 'play']) {
    const { h, cut } = await setup({ mode });
    const told = [];
    cut.on('rush', (e) => told.push(e));
    cut.setPhase('play');
    // pass 20 (lane ROOM): the streak follows the round 12 Rush now, which hits on the beat start (and the combo still
    // moves, for the old rule's sake); off the beat, so the gold diamond below is the only one
    for (let c = 1; c <= 30; c++) {
      cut.score.combo = c; cut.score.score += 10; cut.emit('score', cut.score);
      cut.emit('pop', { id: 'p' + c, onBeat: false, by: 'ray' });
      cut.tick(1 / 30); h.frame(1 / 30);
    }
    cut.emit('shot', { t: cut.time(), hit: { type: 'bubble', id: 'b' } });
    cut.emit('pop', { onBeat: true });
    h.frame(1 / 30);
    const st = h.api.state();
    if (mode === 'play') {
      assert.ok(told.length > 0, 'play opens the streak');
      assert.equal(st.waveform.marks, 1);
      assert.equal(st.waveform.perfects, 1);
      assert.equal(st.waveShown, 'bright');
      assert.ok(st.waveform.targets > 0);
    } else {
      assert.equal(told.length, 0, 'no streak in ' + mode);
      assert.equal(cut.rush.on, false);
      assert.equal(st.waveform.marks, 0, 'no hit mark');
      assert.equal(st.waveform.perfects, 0, 'no gold diamond');
    }
    h.dispose();
  }
});

test('the mode is read per run: play, then watch, then play again on the same mount', async () => {
  const { h, cut, switches } = await setup({ mode: 'play' });
  cut.setPhase('play');
  run(h, cut, 5);
  assert.equal(h.api.state().look.ui.draws, 2);
  cut.setPhase('pick'); cut.setMode('watch'); cut.setPhase('play');
  run(h, cut, 5);
  assert.equal(h.api.state().look.ui.draws, 1);
  assert.equal(h.api.state().waveShown, 'soft');
  // he flips the waveform during the watch run: his pick holds there
  switches.set('wave', 'bright');
  run(h, cut, 2);
  assert.equal(h.api.state().waveShown, 'bright');
  cut.setPhase('pick'); cut.setMode('play'); cut.setPhase('play');
  run(h, cut, 5);
  const st = h.api.state();
  assert.equal(st.look.ui.draws, 2, 'the score is back in play');
  assert.equal(st.look.corner.draws, 1);
  h.dispose();
});
