import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* Lane B, wave 5: the niche presets. Every colour the air draws is a tone of a palette role (air/tones.js): the
 * default preset `trance` gives every old colour back exactly, the drone palette leaves no pink hue anywhere in the
 * air, a 'preset' event repaints the families over about a second and leaves nothing in the old colour, and the
 * preset's words and veil reach the subliminals. The vendored three.js runs the scene graph and maths only; nothing
 * is drawn, so nothing here says how a palette looks in the headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});
if (!globalThis.window) { const w = new EventTarget(); Object.assign(w, { innerWidth: 1280, innerHeight: 720 }); globalThis.window = w; }
if (!globalThis.document) {
  const el = () => ({ style: { setProperty() {}, removeProperty() {} }, classList: { add() {}, remove() {}, toggle() {}, contains: () => false },
    appendChild(c) { return c; }, setAttribute() {}, addEventListener() {}, removeEventListener() {}, querySelector: () => null });
  globalThis.document = { createElement: el, documentElement: el(), body: el(), addEventListener() {}, querySelectorAll: () => [] };
}

const THREE = await import('../../dtrh/vendor/three/three.module.min.js');
const switches = await import('../../dtrh/engine/xr/switches.js');
const { createDome, ROOM } = await import('../core/state.js');
const { PALETTES, paletteFor } = await import('../core/palette.js');
const { packById } = await import('../../dtrh/webhost/packs.js');
const { washLooks } = await import('../../dtrh/game/xrPayload.js');
const T = await import('../air/tones.js');
const { FLOOR_TONES } = await import('../air/floor.js');
const { MIST_TONES } = await import('../air/mist.js');
const { DUST_TONES } = await import('../air/dust.js');
const { BREATH_TONES } = await import('../air/breath.js');
const { TRAIL_TONES } = await import('../air/hands.js');
const { WORD_TONES, wordColours, PLATE } = await import('../air/subliminal.js');
const { flashColour, FLASH } = await import('../air/flash.js');
const { bubbleTones, TINTS } = await import('../air/bubbles.js');
const { KIND_LOOKS } = await import('../air/kinds.js');
const { SPIRALS, spiralsFor, washTones, veilWord, VEIL_OF } = await import('../air/effects.js');
const { mount, readPreset } = await import('../air/index.js');

const IDS = Object.keys(PALETTES);
const TRANCE = paletteFor('trance'), DRONE = paletteFor('drone');

// every hex tone the air holds, with its role: [trance colour, role]
function hexTones() {
  const out = [];
  for (const tab of [FLOOR_TONES, DUST_TONES, BREATH_TONES, WORD_TONES]) for (const k of Object.keys(tab)) out.push(tab[k]);
  for (const p of SPIRALS) {
    for (const c of [...p.layer.colors, ...((p.layer2 && p.layer2.colors) || []), p.bg.color, p.bg.outer].filter(Boolean)) out.push([c, null]);
  }
  out.push(['#ff1493', 'hot'], ['#d6087a', 'hot'], ['#0a0410', 'ink'], ['#120610', 'ink'], ['#ff69b4', 'accent']);
  return out;
}
const hsl = (hex) => T.rgbToHsl(T.hexToRgb(hex));
/** A colour is "pink" when its hue sits in the magenta-pink band with real saturation and it is neither black nor white. */
const pinkish = ([h, s, l]) => s > 0.2 && l > 0.06 && l < 0.97 && (h >= 280 || h <= 15);

test('tones: trance gives every old colour back exactly, hex, linear and the bubbles\' raw tints', () => {
  for (const [hex, role] of hexTones()) assert.equal(T.tone(TRANCE, hex, role), hex.toLowerCase(), hex + ' ' + role);
  for (const tab of [MIST_TONES, TRAIL_TONES]) for (const k of Object.keys(tab)) assert.deepEqual(T.toneLinear(TRANCE, tab[k][0], tab[k][1]), tab[k][0]);
  const b = bubbleTones(TRANCE);
  for (const k of Object.keys(KIND_LOOKS)) assert.deepEqual(b.kinds[k], [...KIND_LOOKS[k].tint]);
  assert.deepEqual(b.spare, TINTS.map((t) => [...t]));
  assert.deepEqual(b.film, [1, 0.86, 0.95]);
  assert.equal(b.hue, 0);
  assert.equal(flashColour(TRANCE), '#' + FLASH.color.toString(16));
  assert.deepEqual(wordColours(TRANCE), { glow: [255, 20, 147], rim: [30, 4, 26], plate: [...PLATE.rgb] });
  assert.deepEqual(spiralsFor(TRANCE), SPIRALS.map((p) => JSON.parse(JSON.stringify(p))));
  // the kit's washes: no palette is the CSS, and the dome's trance palette is the CSS too
  const w = washTones(TRANCE);
  assert.deepEqual(washLooks(w.accent, w.palette), washLooks());
  assert.deepEqual(washLooks('#ff69b4', null), washLooks());
  // with no preset at all the air reads trance
  assert.deepEqual(readPreset(undefined).palette, Object.fromEntries(Object.entries(TRANCE)));
});

test('tones: drone leaves no pink in the air, its darks stay near black, and every palette keeps its roles\' hues', () => {
  const all = hexTones();
  for (const [hex, role] of all) {
    const c = T.tone(DRONE, hex, role);
    assert.ok(!pinkish(hsl(c)), `${hex} (${role || T.nearestRole(T.hexToRgb(hex))}) became ${c}, still pink`);
  }
  for (const tab of [MIST_TONES, TRAIL_TONES]) for (const k of Object.keys(tab)) {
    const c = T.toneLinear(DRONE, tab[k][0], tab[k][1]).map(T.toSrgb);
    assert.ok(!pinkish(T.rgbToHsl(c)), k + ' still pink');
  }
  const b = bubbleTones(DRONE);
  for (const k of Object.keys(b.kinds)) assert.ok(!pinkish(T.rgbToHsl(b.kinds[k])), k + ' bubble still pink');
  for (const c of [...wordColours(DRONE).glow]) assert.ok(c >= 0);
  assert.ok(!pinkish(T.rgbToHsl(wordColours(DRONE).glow.map((v) => v / 255))));
  // near-black stays near-black: every ink and ground tone is darker than 8 % lightness
  for (const [hex, role] of all) {
    const r = role || T.nearestRole(T.hexToRgb(hex));
    if (r === 'ink' || r === 'ground') assert.ok(hsl(T.tone(DRONE, hex, role))[2] < 0.08, hex + ' is not near black in drone');
  }
  // the face pictures turn by the accent's hue: about half a turn for drone
  assert.ok(Math.abs(Math.abs(T.hueTurn(DRONE)) - Math.PI) < 0.2);
  // in every palette a tone with a role takes that role's hue (or is grey/white/black)
  for (const id of IDS) {
    const P = PALETTES[id];
    for (const [hex, role] of all) {
      const r = role || T.nearestRole(T.hexToRgb(hex));
      const c = hsl(T.tone(P, hex, role)), want = hsl(P[r]);
      // (near black and near white an 8-bit colour cannot hold a hue to the degree, so those are left out)
      if (id === 'trance' || c[1] < 0.05 || c[2] > 0.97 || c[2] < 0.06 || want[1] < 0.05) continue;
      const d = Math.abs(((c[0] - want[0] + 540) % 360) - 180);
      assert.ok(d < 6, `${id}: ${hex} -> hue ${c[0].toFixed(0)}, role ${r} hue ${want[0].toFixed(0)}`);
    }
  }
});

test('tones: relate keeps a colour\'s place against its role, and the eases land exactly', () => {
  assert.equal(T.relate(0.5, 1, 0.6), 0.3);
  assert.equal(T.relate(0.75, 0.5, 0.6), 0.8);
  assert.equal(T.relate(0.4, 0.4, 0.9), 0.9);
  const a = [0, 0, 0];
  for (let i = 0; i < 200; i++) T.easeTriple(a, [1, 0.5, 0.25], T.easeK(1 / 90));
  assert.deepEqual(a, [1, 0.5, 0.25]);
  // the ease is about a second: most of the way at 0.6 s, all of it but a trace at 1 s
  let x = 0; for (let i = 0; i < 54; i++) x += (1 - x) * T.easeK(1 / 90);
  assert.ok(x > 0.8 && x < 0.9, 'at 0.6 s ' + x);
  for (let i = 0; i < 36; i++) x += (1 - x) * T.easeK(1 / 90);
  assert.ok(x > 0.95, 'at 1 s ' + x);
});

test('the kit\'s washLooks: the palette is optional and only touches the stops it names', () => {
  const plain = washLooks('#3ddc84');
  const p = washLooks('#3ddc84', { hot: '#00ff41', deep: '#07c638', ink: '#020905', ground: '#030a06' });
  assert.equal(p.pink.a[0], '#3ddc84');
  assert.equal(p.pink.b[0], '#00ff41');
  assert.equal(p.melt.c[0], '#07c638');
  assert.equal(p.braindrain.a[0], '#020905');
  assert.equal(p.gifwash.a[0], '#030a06');
  for (const k of ['frost', 'lacquer', 'blackout']) assert.deepEqual(p[k], plain[k]);
  assert.deepEqual(washLooks('#3ddc84', { hot: '#00ff41' }).melt.c, plain.melt.c, 'a role left out keeps the CSS colour');
});

test('readPreset: the contract shape, the pack behind an id, and trance for nothing at all', () => {
  const none = readPreset(undefined);
  assert.equal(none.id, 'trance');
  assert.deepEqual(none.words, packById('trance').words);
  assert.deepEqual(none.veil, packById('trance').veil);
  const drone = readPreset({ id: 'drone', words: ['A', 'B'], veil: { spiral: 'X' }, palette: DRONE });
  assert.deepEqual(drone.words, ['A', 'B']);
  assert.deepEqual(drone.veil, { spiral: 'X' });
  assert.equal(drone.palette.accent, DRONE.accent);
  const censored = readPreset({ id: 'censored', words: ['W'], palette: { accent: '#FF5A4D' } });
  assert.equal(censored.palette.accent, '#ff5a4d');
  assert.equal(censored.palette.ink, paletteFor('censored').ink, 'a role left out comes from the preset\'s own palette');
  assert.equal(censored.veil, null, 'censored has no DtRH pack and brought no veil');
  assert.equal(veilWord(packById('drone').veil, 'pink'), 'COMPLY');
  assert.equal(veilWord(packById('drone').veil, 'melt'), 'COMPLY');
  assert.equal(veilWord(packById('drone').veil, 'gifwash'), null);
  assert.deepEqual(Object.values(VEIL_OF).filter((v, i, a) => a.indexOf(v) === i).sort(), ['flash', 'glitch', 'pinkfilter', 'spiral']);
});

// ------------------------------------------------------------------ mounted
function seeded(seed = 7) { let s = seed >>> 0; return () => { s = (s * 1664525 + 1013904223) >>> 0; return s / 4294967296; }; }
function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, lineJoin: 'miter', globalCompositeOperation: 'source-over', shadowBlur: 0, shadowColor: '',
    textAlign: 'left', textBaseline: 'alphabetic', letterSpacing: '0px',
    measureText(s) { return { width: String(s).length * 6 }; },
    fillText() {}, strokeText() {}, drawImage() {}, stroke() {}, fill() {}, clearRect() {}, fillRect() {}, strokeRect() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, arc() {}, closePath() {}, clip() {}, translate() {}, rotate() {}, scale() {},
    getImageData: () => ({ data: new Uint8ClampedArray(4) }), putImageData() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
const clock = { t: 500000, now: () => clock.t };
function spyRenderer() {
  const calls = { compile: 0, initTexture: 0, compiled: [] };
  return { calls, compile(obj) { calls.compile++; calls.compiled.push(obj.name || obj.type); return new Set(); }, initTexture() { calls.initTexture++; },
    xr: { getController: () => new THREE.Group() } };
}
function fakeXr() {
  const rig = new THREE.Group();
  const head = new THREE.PerspectiveCamera(90, 1, 0.05, 100);
  head.position.set(0, ROOM.centreY, 0);
  rig.add(head);
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const hands = { left: new THREE.Group(), right: new THREE.Group() };
  for (const s of ['left', 'right']) { hands[s].userData.tracked = false; rig.add(hands[s]); }
  return { presenting: true, rig, head, headLocked: new THREE.Group(), rigLocked: new THREE.Group(), hands,
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); }, emit(ev, a) { for (const f of [...subs[ev]]) f(a); },
    addRayTarget() { return () => {}; }, haptic() { return 1; } };
}
async function mounted(search = '?off=bubbles', preset = undefined) {
  switches._reset(search);
  const scene = new THREE.Scene();
  const world = new THREE.Group();
  scene.add(world);
  const xr = fakeXr();
  scene.add(xr.rig);
  const dome = createDome();
  if (preset) dome.preset = preset;
  const renderer = spyRenderer();
  let woven = 0;
  const img = { naturalWidth: 800, naturalHeight: 600, width: 800, height: 600 };
  const media = { async pick({ kind, count = 1 }) { return Array.from({ length: count }, (_, i) => ({ id: kind + i + Math.random(), kind, url: '/x.png', remote: false })); }, release() {} };
  const air = await mount({ THREE, renderer, scene, world, xr, dome, media, rand: seeded(5),
    effectsOptions: { createCanvas: stubCanvas, loadImage: (u, d) => d(img), fieldFactory: () => ({ render() { woven++; } }), now: clock.now,
      bubbleOptions: { createCanvas: stubCanvas, loadImage: (u, d) => d(img) } } });
  const run = (sec) => { const k = Math.round(sec * 90); for (let i = 0; i < k; i++) { clock.t += 1000 / 90; scene.updateMatrixWorld(true); xr.emit('frame', 1 / 90); } };
  return { air, p: air.api.parts, fx: air.api.parts.effects, dome, run, woven: () => woven };
}
const presetOf = (id) => {
  const pack = id === 'censored' ? packById('trance') : packById(id);
  return { id, name: id, blurb: '', niches: pack.niches, words: pack.words.slice(), veil: { ...pack.veil }, voice: pack.voice, station: pack.station, palette: paletteFor(id) };
};
const hexOf = (c) => '#' + c.getHexString();

test('mounted with no preset: every family is in the trance colours of before', async () => {
  const s = await mounted('?off=bubbles');
  const U = s.p.floor.uniforms;
  for (const k of Object.keys(FLOOR_TONES)) assert.equal(hexOf(U[k].value), FLOOR_TONES[k][0].toLowerCase(), k);
  assert.deepEqual(s.p.mist.uniforms.tintA.value.toArray(), [0.5, 0.1, 0.32]);
  assert.equal(hexOf(s.p.dust.uniforms.uWarm.value), '#ffb08a');
  assert.deepEqual(s.p.trails.colours().hand, [1.0, 0.62, 0.86]);
  assert.equal(hexOf(s.fx.flash.material.color), '#ffe4f1');
  assert.equal(s.fx.stats().words.source, 'preset:trance');
  assert.equal(s.air.api.preset().id, 'trance');
  s.run(0.2);
  const W = s.fx.presenter.world;
  assert.equal(hexOf(W.shells.pink.uniforms.uColB.value), '#ff1493');
  assert.equal(hexOf(W.shells.braindrain.uniforms.uColA.value), '#0a0410');
  s.air.dispose();
});

test('mounted, a pick of drone: the families ease over about a second to green, the words and veil follow, the spiral is woven again once none shows', async () => {
  const s = await mounted('?off=bubbles');
  s.run(0.5);
  // a pink wash and a spiral are up when the pick lands
  assert.equal(s.air.api.fire('pink'), 'pink');
  s.run(1.2);
  s.fx.near.fire(0, { durMs: 30000, rampMs: 300, opacity: 0.8, look: 'near', hold: 'follow', depth: 'funnel' });
  s.run(0.5);
  const woven0 = s.woven();
  const before = hexOf(s.p.floor.uniforms.uThreadA.value);
  const told = s.dome.emit('preset', presetOf('drone'));
  assert.ok(told >= 1, 'the air listens for preset');
  s.run(0.25);
  const mid = s.p.floor.uniforms.uThreadA.value.clone();
  const want = new THREE.Color(T.tone(DRONE, '#ff69b4', 'accent'));
  assert.ok(hexOf(mid) !== before && hexOf(mid) !== hexOf(want), 'a quarter second in, the floor is on its way: ' + hexOf(mid));
  const pinkMid = hexOf(s.fx.presenter.world.shells.pink.uniforms.uColB.value);
  assert.ok(pinkMid !== '#ff1493' && pinkMid !== DRONE.hot, 'the live pink wash eases too: ' + pinkMid);
  assert.equal(s.fx.near.stats().weaving, 3, 'the new weaves wait while the old spiral eases out');
  s.run(1.4);
  // everything is there, exactly
  for (const k of Object.keys(FLOOR_TONES)) assert.equal(hexOf(s.p.floor.uniforms[k].value), new THREE.Color(T.tone(DRONE, ...FLOOR_TONES[k])).getHexString().replace(/^/, '#'), k);
  assert.equal(hexOf(s.p.breath.uniforms.uEdge.value), hexOf(new THREE.Color(T.tone(DRONE, ...BREATH_TONES.uEdge))));
  assert.deepEqual(s.p.trails.colours().hand, T.toneLinear(DRONE, ...TRAIL_TONES.hand));
  assert.equal(hexOf(s.fx.presenter.world.shells.pink.uniforms.uColB.value), DRONE.hot, 'the pink wash is in the drone\'s hot');
  assert.equal(hexOf(s.fx.flash.material.color), hexOf(new THREE.Color(flashColour(DRONE))));
  assert.deepEqual(s.fx.sub.colours(), wordColours(DRONE));
  // the spiral that was up eased out, and the three weaves came one a frame after it had gone
  assert.equal(s.fx.near.live(), false, 'the old spiral is gone');
  assert.equal(s.fx.near.stats().weaving, 0);
  assert.equal(s.woven() - woven0, 3, 'three weaves, once each');
  assert.equal(s.fx.spirals[0].layer.colors[0], T.tone(DRONE, '#ff69b4'));
  // words and veil
  assert.deepEqual(s.fx.stats().words, { source: 'preset:drone', count: packById('drone').words.length, veil: true, veilSpoken: 0 });
  const said = [];
  const show = s.fx.sub.showWord;
  s.fx.sub.showWord = (w) => { said.push(w); return show(w); };
  s.run(1.2);
  // three large washes inside a second fill the comfort guard; the fourth lands as a word, the pink veil's word
  assert.equal(s.air.api.fire('pink'), 'pink');
  assert.equal(s.air.api.fire('melt'), 'melt');
  assert.equal(s.air.api.fire('glitch'), 'glitch');
  assert.equal(s.air.api.fire('pink'), 'subword');
  assert.deepEqual(said, ['COMPLY']);
  assert.equal(s.fx.stats().words.veilSpoken, 1);
  // and back to trance: every colour returns exactly
  s.dome.emit('preset', presetOf('trance'));
  s.run(2);
  for (const k of Object.keys(FLOOR_TONES)) assert.equal(hexOf(s.p.floor.uniforms[k].value), FLOOR_TONES[k][0].toLowerCase(), k);
  assert.deepEqual(s.p.mist.uniforms.tintA.value.toArray(), [0.5, 0.1, 0.32]);
  assert.deepEqual(s.p.trails.colours().hand, [1.0, 0.62, 0.86]);
  assert.equal(s.fx.spirals[0].layer.colors[0], '#ff69b4');
  s.air.dispose();
});

test('mounted with drone already set: built green, no ease, and the bubbles\' films and faces follow', async () => {
  const s = await mounted('', presetOf('drone'));
  assert.equal(hexOf(s.p.floor.uniforms.uThreadA.value), hexOf(new THREE.Color(T.tone(DRONE, '#ff69b4', 'accent'))));
  const b = s.p.bubbles;
  assert.ok(Math.abs(b.uniforms.uHue.value - T.hueTurn(DRONE)) < 1e-9);
  assert.deepEqual(b.tones().kinds.pink, T.toneRgb(DRONE, KIND_LOOKS.pink.tint, 'hot'));
  // the same preset again (the page's first event) changes nothing
  const before = hexOf(s.p.floor.uniforms.uThreadA.value);
  s.dome.emit('preset', presetOf('drone'));
  s.run(0.1);
  assert.equal(hexOf(s.p.floor.uniforms.uThreadA.value), before);
  assert.equal(s.fx.near.stats().repaints, 0, 'no weave for a palette already in force');
  // instant (the first preset of a page) paints at once
  s.air.api.applyPreset(presetOf('goon'), true);
  assert.equal(hexOf(s.p.floor.uniforms.uThreadA.value), hexOf(new THREE.Color(T.tone(paletteFor('goon'), '#ff69b4', 'accent'))));
  s.air.dispose();
});
