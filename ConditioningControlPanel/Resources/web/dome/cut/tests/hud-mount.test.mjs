// node --test dome/cut/tests/hud-mount.test.mjs   lane HUD mounted in node with three.js and a canvas stand-in: the UI shows
// only in play, the streak opens the mode at twelve cuts in a row and cut.rush is written in place with 'rush' told on
// the begin, each step and the end, the option `rush` off keeps the mode closed, and the draw budget holds. No browser.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut, makeGrid } from '../core/contract.js';
import { STREAK } from '../hud/streak.js';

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

function fakeSwitches(values = {}) {
  const listeners = new Map();
  return {
    option(name, choices, fallback) { return values[name] && choices.includes(values[name]) ? values[name] : fallback; },
    onOption(name, fn) { listeners.set(name, fn); return () => listeners.delete(name); },
    set(name, v) { const fn = listeners.get(name); if (fn) fn(v); },
  };
}
const dome = { preset: { palette: { accent: '#ff69b4', hot: '#ff1493', pale: '#ffe4f1', soft: '#e8c9ff', second: '#8a5cff' } }, on() { return () => {}; } };

async function setup({ values = {}, query = '' } = {}) {
  const field = new THREE.Group();
  const cut = createCut();
  cut.setGrid(makeGrid({ bpm: 120, sections: [{ t: 0, kind: 'intro', energy: 0.4 }, { t: 30, kind: 'drop', energy: 1 }] }));
  cut.setTrack({ id: 'x', duration: 60, capS: null });
  const switches = fakeSwitches(values);
  const h = await mount({ THREE, field, scene: field, dome, cut, boot: { switches }, params: new URLSearchParams('board=off&' + query) });   // pass 22: today's hud (the board's own mount test is hud-board.test.mjs)
  return { h, cut, field, switches };
}
const visibleDraws = (field) => { let n = 0; field.traverse((o) => { if (o.isMesh && o.visible) { let p = o, vis = true; while (p) { if (!p.visible) vis = false; p = p.parent; } if (vis) n++; } }); return n; };

test('the instrument shows only in play, the UI in two draws and the waveform in two, under the video and clear of its middle', async () => {
  const { h, cut, field } = await setup();
  for (let i = 0; i < 10; i++) h.frame(1 / 30);
  assert.equal(h.api.state().look.ui.visible, false, 'nothing before play');
  cut.setPhase('play');
  for (let i = 0; i < 30; i++) { cut.tick(1 / 30); h.frame(1 / 30); }
  const st = h.api.state();
  assert.equal(st.look.ui.visible, true);
  assert.equal(st.look.ui.draws, 2);
  assert.equal(st.look.wave.draws, 2);
  assert.equal(st.look.corner.draws, 1, 'round 8: the quiet score at the video\'s top left corner');
  assert.equal(visibleDraws(field), 5, 'no streak mode yet: only the UI, the waveform and the corner score draw');
  assert.equal(st.song.marks, 2);
  assert.ok(st.song.progress > 0);
  // the UI's middle hangs well under the video's lower edge (round 10: the default picture drawn a tenth smaller, its
  // foot 9 degrees down at 5 m, the instrument 3.5 under it)
  const g = field.getObjectByName('cut-hud');
  const el = Math.atan2(g.position.y, -g.position.z) * 180 / Math.PI;
  assert.ok(el < -12 && el > -24, 'el ' + el);
  h.dispose();
});

test('flow=off: twelve cuts in a row open the mode; more deepen it; the combo easing ends it softly', async () => {
  const { h, cut, field } = await setup();
  cut.setFlow(false);   // pass 20 (lane ROOM): the old rule stays for flow=off; with the rules the mode follows 'buff' (room-flow.test.mjs)
  const told = [];
  cut.on('rush', (e) => told.push({ ...e }));
  cut.setPhase('play');
  const rushRef = cut.rush;
  const s = cut.score;
  for (let c = 1; c <= STREAK.full + STREAK.stepCuts; c++) {
    s.combo = c; s.score += 20; cut.emit('score', s);
    for (let i = 0; i < 3; i++) { cut.tick(1 / 30); h.frame(1 / 30); }
  }
  assert.equal(told.length, 2);
  assert.deepEqual(told.map((e) => e.on), [true, true]);
  assert.equal(told[0].level, STREAK.levels[0]);
  assert.equal(told[1].level, STREAK.levels[1]);
  assert.equal(cut.rush, rushRef, 'written in place');
  assert.equal(cut.rush.on, true);
  for (let i = 0; i < 90; i++) { cut.tick(1 / 30); h.frame(1 / 30); }
  assert.ok(Math.abs(cut.rush.level - STREAK.levels[1]) < 0.03, 'settled at its step ' + cut.rush.level);
  const st = h.api.state();
  assert.ok(st.look.rush.draws >= 2 && st.look.rush.draws <= 3, 'the mode draws ' + st.look.rush.draws);
  assert.ok(visibleDraws(field) <= 2 + 2 + 3 + 1);
  assert.ok(st.look.rush.born >= 1, 'rings born on the bar');
  // the combo eases down by one: the mode ends, its level falls over about two seconds, never at once
  s.combo -= 1; cut.emit('score', s);
  h.frame(1 / 30);
  assert.equal(told.at(-1).on, false);
  assert.equal(cut.rush.on, false);
  assert.ok(cut.rush.level > 0.4, 'no cut to black');
  for (let i = 0; i < 150; i++) { cut.tick(1 / 30); h.frame(1 / 30); }
  assert.ok(cut.rush.level < 0.01);
  assert.equal(h.api.state().look.rush.draws, 0);
  h.dispose();
});

test('the option rush off keeps the mode closed and draws nothing of it; ui off and wave off draw nothing', async () => {
  const { h, cut, field } = await setup({ values: { rush: 'off', ui: 'off', wave: 'off' } });
  const told = [];
  cut.on('rush', (e) => told.push(e));
  cut.setPhase('play');
  for (let c = 1; c <= 30; c++) { cut.score.combo = c; cut.emit('score', cut.score); cut.tick(1 / 30); h.frame(1 / 30); }
  assert.equal(told.length, 0);
  assert.equal(cut.rush.on, false);
  assert.equal(cut.rush.level, 0);
  assert.equal(visibleDraws(field), 0);
  h.dispose();
});

test('a phase out of play ends the mode, and the dev knob holds it open for a still', async () => {
  const { h, cut } = await setup();
  cut.setFlow(false);   // pass 20 (lane ROOM): the combo's rule, as flow=off keeps it
  cut.setPhase('play');
  for (let c = 1; c <= 13; c++) { cut.score.combo = c; cut.emit('score', cut.score); h.frame(1 / 30); }
  assert.equal(cut.rush.on, true);
  cut.setPhase('done');
  assert.equal(cut.rush.on, false);
  h.dispose();
  const dev = await setup({ query: 'rushdev=0.8' });
  dev.cut.setPhase('play');
  for (let i = 0; i < 90; i++) dev.h.frame(1 / 30);
  assert.ok(Math.abs(dev.cut.rush.level - 0.8) < 0.03);
  dev.h.dispose();
});
