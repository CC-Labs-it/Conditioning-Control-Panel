// Pass 17, lane MINE: the pictures and words rows of the Y options menu. Node proves the rows' place and words, that a
// choice not offered cannot be pressed, that a ray resting on a choice lights a quad and never redraws the panel (lane
// TEAR's rule), and that a pick draws the panel once more without building it again. How the rows read in the headset
// is for the stills and the owner.
import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..', '..');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});

const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const kit = await import('../../../dtrh/engine/xr/ui/index.js');
const { createHouse, COPY } = await import('../contract.js');
const { mountHelp } = await import('../help/index.js');
const { optionRows, rowsKey } = await import('../help/options.js');
const M = await import('../../core/mine.js');

const texts = [];
function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, textAlign: 'left', textBaseline: 'alphabetic', shadowColor: '', shadowBlur: 0, shadowOffsetY: 0,
    measureText(s) { return { width: String(s).length * 30 }; },
    fillText(s) { texts.push(String(s)); }, drawImage() {}, stroke() {}, fill() {}, clearRect() {}, fillRect() {}, strokeRect() {}, strokeText() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, arc() {}, closePath() {}, clip() {},
    quadraticCurveTo() {}, translate() {}, rotate() {}, scale() {}, setTransform() {}, resetTransform() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
function memStore() { const m = new Map(); return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)) }; }
function fakeXr() {
  const subs = {};
  const rig = new THREE.Group(), head = new THREE.PerspectiveCamera(90, 1, 0.05, 100), headLocked = new THREE.Group(), rigLocked = new THREE.Group();
  rig.add(head); rig.add(headLocked); rig.add(rigLocked);
  const targets = new Set();
  return { presenting: true, rig, head, headLocked, rigLocked, targets,
    on(ev, fn) { (subs[ev] || (subs[ev] = new Set())).add(fn); return () => subs[ev].delete(fn); },
    addRayTarget(t) { targets.add(t); return () => targets.delete(t); } };
}
/** A stand-in for core/mine.js createMine: Scrolller held back for consent, 15 own pictures, 21 phrases. */
function fakeMine() {
  const st = { pictures: 'mine', words: 'mine', picks: [] };
  const app = { appSource: 'online', scrolller: { allowed: false, why: 'consent' } };
  return {
    st,
    rows: ({ where, session }) => M.mineRows({ where, session,
      pictures: { value: st.pictures, offer: M.picturesOffer({ own: 15, remote: 0, app }) },
      words: { value: st.words, offer: M.wordsOffer({ own: 21 }) } }),
    pick(key, id) { st.picks.push([key, id]); st[key] = id; return true; },
    stats: () => ({ pictures: st.pictures, words: st.words }),
  };
}
function helpRig() {
  const c = { t: 100 };
  const xr = fakeXr();
  const house = createHouse({ storage: memStore() });
  const mine = fakeMine();
  const help = mountHelp({ THREE, kit, house, dome: { on: () => () => {} }, xr, camera: new THREE.PerspectiveCamera(), createCanvas: stubCanvas, now: () => c.t,
    onFrame: () => () => {}, keyTarget: null, flatPointer: false, session: null, userAgent: '', tear: { hot: true, grey: true }, mine });
  const run = (s, dt = 0.05) => { for (let k = 0; k < Math.round(s / dt); k++) { c.t += dt; help.frame(dt); } };
  const panelOf = (name) => { let m = null; xr.rig.traverse((o) => { if (o.name === name) m = o; }); return m; };
  return { c, xr, house, help, run, panelOf, mine };
}

test('the two rows sit after the help rows and before the way back and the exit, in every place', () => {
  const mine = fakeMine();
  for (const where of ['doors', 'drift', 'session', 'play']) {
    const rows = optionRows(where, { menuWords: 'the room menu', mine: mine.rows({ where }) });
    const keys = rows.map((r) => r.key);
    assert.deepEqual(keys.slice(-4), ['pictures', 'words', 'doors', 'exit'], where);
    assert.deepEqual(keys.slice(0, 2), ['close', 'help']);
  }
  assert.deepEqual(optionRows('drift').map((r) => r.key), ['close', 'help', 'doors', 'exit'], 'no provider: the menu as it was');
  const a = rowsKey(optionRows('drift', { mine: mine.rows({ where: 'drift' }) }));
  const b = rowsKey(optionRows('session', { mine: mine.rows({ where: 'session', session: 'deeper' }) }));
  assert.notEqual(a, b, 'the Deeper hint builds the panel again');
  mine.st.words = 'preset';
  assert.equal(rowsKey(optionRows('drift', { mine: mine.rows({ where: 'drift' }) })), a, 'a value change never does');
});

test('the menu draws both rows: their labels, every choice, and the hint naming what is not offered', () => {
  texts.length = 0;
  const r = helpRig();
  r.house.go('drift');
  r.help.openOptions('test');
  r.run(0.5);
  const P = M.MINE_COPY.pictures, W = M.MINE_COPY.words;
  for (const s of [P.label, P.scrolller, P.mine, P.both, W.label, W.preset, W.mine, COPY.options.doors, COPY.options.exit]) assert.ok(texts.includes(s), 'drawn: ' + s);
  const hint = texts.join(' ');
  assert.ok(hint.includes('Scrolller is not offered until you agree'), 'the consent hint, wrapped');
  assert.equal(r.help.stats().optionRows, 'close,help,pictures,words,doors,exit');
});

test('a ray resting on a choice lights a quad and never redraws the panel', () => {
  const r = helpRig();
  r.house.go('drift');
  r.help.openOptions('test');
  r.run(0.5);
  const mesh = r.panelOf('house-help-options');
  const target = [...r.xr.targets].find((x) => x.object3D === mesh);
  const draws0 = r.help.stats().draws;
  for (let k = 0; k <= 80; k++) for (const x of [0.35, 0.6, 0.85]) { target.onRay({ phase: 'hover', pointerId: 0, uv: { x, y: 1 - k / 80 } }); r.run(0.05); }
  assert.equal(r.help.stats().draws, draws0, 'no draw of the panel while the ray swept the choices');
  const quads = mesh.children.filter((o) => o.name === 'house-help-hot');
  assert.ok(quads.length >= 7, 'the rows and the offered choices have their lit quads: ' + quads.length);
});

test('a pick draws the panel once more, never builds it again, and the menu stays open on the new value', () => {
  const r = helpRig();
  r.house.go('play');
  r.help.openOptions('test');
  r.run(0.5);
  const mesh = r.panelOf('house-help-options');
  const s0 = r.help.stats();
  assert.equal(r.help.choose('words', 'preset'), true);
  r.run(0.2);
  const s1 = r.help.stats();
  assert.deepEqual(r.mine.st.picks, [['words', 'preset']]);
  assert.equal(r.panelOf('house-help-options'), mesh, 'the same panel');
  assert.equal(s1.draws - s0.draws, 1, 'drawn once more for the new value');
  assert.equal(s1.options, true, 'the menu stays open');
  assert.equal(s1.mine.words, 'preset');
  r.run(1);
  assert.equal(r.help.stats().draws, s1.draws, 'and then left alone');
});

test('the panel\'s own press: a choice not offered is not pressable, an offered one picks through the provider', () => {
  const r = helpRig();
  r.house.go('drift');
  r.help.openOptions('test');
  r.run(0.5);
  const mesh = r.panelOf('house-help-options');
  const target = [...r.xr.targets].find((x) => x.object3D === mesh);
  // find the pills on the panel by sweeping rows: a press at each uv, counting what the provider heard
  const heard = r.mine.st.picks;
  for (let k = 0; k <= 120; k++) {
    for (const x of [0.4, 0.62, 0.84]) {
      const uv = { x, y: 1 - k / 120 };
      target.onRay({ phase: 'hover', pointerId: 0, uv });
      target.onRay({ phase: 'down', pointerId: 0, uv });
      target.onRay({ phase: 'up', pointerId: 0, uv });
    }
  }
  const ids = new Set(heard.map((h) => h.join(':')));
  assert.ok(ids.has('pictures:mine'), 'my media was pressable');
  assert.ok(ids.has('words:preset') && ids.has('words:mine'), 'both words choices were pressable');
  assert.ok(!ids.has('pictures:scrolller') && !ids.has('pictures:both'), 'Scrolller and both, held back for consent, never were');
});

// Lane DOME (2026-12-11): the Session screen's rows ride on the same provider (cut/sync/screenFit.js withFitRows)
test('in a Session the screen rows follow the pictures and words rows, a pick moves the screen, the reset row puts it back', async () => {
  const F = await import('../../cut/sync/screenFit.js');
  const store = F.createFitStore({ storage: memStore() });
  const c = { t: 100 };
  const xr = fakeXr();
  const house = createHouse({ storage: memStore() });
  const base = fakeMine();
  const mine = F.withFitRows(base, store);
  const help = mountHelp({ THREE, kit, house, dome: { on: () => () => {} }, xr, camera: new THREE.PerspectiveCamera(), createCanvas: stubCanvas, now: () => c.t,
    onFrame: () => () => {}, keyTarget: null, flatPointer: false, session: null, userAgent: '', tear: { hot: true, grey: true }, mine });
  const run = (s, dt = 0.05) => { for (let k = 0; k < Math.round(s / dt); k++) { c.t += dt; help.frame(dt); } };
  const keys = optionRows('session', { mine: mine.rows({ where: 'session', session: 'deeper' }) }).map((r) => r.key);
  assert.deepEqual(keys, ['close', 'help', 'pictures', 'words', 'screenDistance', 'screenSize', 'screenTilt', 'screenReset', 'doors', 'exit']);
  assert.ok(!optionRows('play', { mine: mine.rows({ where: 'play' }) }).some((r) => r.key.startsWith('screen')), 'never in Play');
  house.go('session');
  help.openOptions('test');
  run(0.5);
  assert.equal(help.choose('screenDistance', 'far'), true);
  assert.equal(store.get().distance, 'far');
  assert.deepEqual(base.st.picks, [], 'the screen picks never reach the pictures and words provider');
  texts.length = 0;
  help.pick('screenReset');
  run(0.2);
  assert.deepEqual(store.get(), F.FIT_DEFAULT);
  assert.equal(help.stats().options, true, 'the menu stays open after the reset');
});
