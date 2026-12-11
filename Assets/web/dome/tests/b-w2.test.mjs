import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* Lane B, wave 2: the bubble kinds (each bubble shows the DtRH bubble of its payload and its pop fires that kind),
 * the near spiral (woven and compiled at mount, never redrawn while it shows, held where the head looked), the
 * subliminals (an exact number of frames, gentle under the comfort floors) and where their words come from. The
 * vendored three.js runs the scene graph and maths only; nothing is drawn, so nothing here can say how any of it
 * looks, or whether the device still tears. */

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
const { PAYLOADS, pickPayload } = await import('../air/curves.js');
const K = await import('../air/kinds.js');
const { VARIANTS } = await import('../../dtrh/game/variants.js');
const { createBubbleField, bubbleShaderSource, BUBBLE_VERT_INSTANCED, faceTurn } = await import('../air/bubbles.js');
const { BUBBLE_FRAG } = await import('../../dtrh/engine/xr/field/bubbleMaterial.js');
const S = await import('../air/spiral.js');
const SUB = await import('../air/subliminal.js');
const W = await import('../air/words.js');
const { mount } = await import('../air/index.js');
const { SPIRALS } = await import('../air/effects.js');

function seeded(seed = 7) { let s = seed >>> 0; return () => { s = (s * 1664525 + 1013904223) >>> 0; return s / 4294967296; }; }
function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, globalCompositeOperation: 'source-over', shadowBlur: 0, shadowColor: '',
    textAlign: 'left', textBaseline: 'alphabetic', drawn: 0,
    measureText(s) { return { width: String(s).length * 60 * (parseInt(this.font.match(/(\d+)px/)?.[1] || '100', 10) / 100) }; },
    fillText() { this.drawn++; }, drawImage() { this.drawn++; }, stroke() {}, fill() {}, clearRect() {}, fillRect() {}, strokeRect() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, arc() {}, closePath() {}, clip() {}, translate() {}, rotate() {}, scale() {},
    getImageData: () => ({ data: new Uint8ClampedArray(4) }), putImageData() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
const clock = { t: 1000, now: () => clock.t };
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
const lookAt = (head, yawDeg, pitchDeg) => head.rotation.set(pitchDeg * Math.PI / 180, yawDeg * Math.PI / 180, 0, 'YXZ');

// ------------------------------------------------------------------ the kinds
test('every payload wears the DtRH bubble that does the same thing: its sprite, tint and glyph, imported', () => {
  const byId = Object.fromEntries(VARIANTS.map((v) => [v.id, v]));
  for (const p of PAYLOADS) {
    const k = K.KIND_LOOKS[p];
    assert.ok(k, p);
    const file = path.join(webRoot, k.sprite);
    assert.ok(fs.existsSync(file) && fs.statSync(file).size > 1000, p + ' sprite ships in the tree: ' + k.sprite);
    assert.equal(k.tint.length, 3);
  }
  assert.equal(K.KIND_LOOKS.flash.sprite, byId.flash.sprite);
  assert.equal(K.KIND_LOOKS.spiral.sprite, byId.spiral.sprite);
  assert.equal(K.KIND_LOOKS.spiral.label, byId.spiral.label);
  assert.equal(K.KIND_LOOKS.subword.label, byId.subliminal.label, 'the whisper bubble wears its heart');
  assert.equal(K.KIND_LOOKS.pink.sprite, byId.pink.sprite);
  assert.equal(K.KIND_LOOKS.glitch.sprite, byId.braindrain.sprite);
  assert.deepEqual(K.parseRgb(byId.spiral.tint), [64 / 255, 208 / 255, 192 / 255]);
  assert.ok(K.SPRITE_LIST.length <= K.ATLAS_GRID.cols * K.ATLAS_GRID.rows, 'every sprite has a cell');
  const cells = new Set(PAYLOADS.map(K.cellOf));
  assert.equal(cells.size, K.SPRITE_LIST.length, 'one cell per distinct sprite');
  for (const i of cells) {
    const [u, v, du, dv] = K.cellRect(i);
    assert.ok(u >= 0 && v >= 0 && u + du <= 1 + 1e-9 && v + dv <= 1 + 1e-9);
  }
  assert.ok(K.LABELS.length >= 3 && !K.LABELS.includes(''));
});

test('the shader reads each bubble\'s cell, glyph and face turn from instance values; the vertex maths matches cellRect', () => {
  const s = bubbleShaderSource();
  assert.ok(s.includes('vec4 faceTex(vec2 u)'));
  assert.equal(s.split('faceTex(').length - 1, 4, 'the declaration plus the three face samples');
  assert.equal(s.split('texture2D(uMap, ').length - 1, 1, 'only faceTex samples the face map');
  assert.ok(s.includes('#define uLabel vLabel') && s.includes('#define uLabelA vLabelA'));
  assert.throws(() => bubbleShaderSource(BUBBLE_FRAG.replace('texture2D(uMap, fuv)', 'texture2D(uMap,fuv)')));
  // the vertex shader's cell from the index, re-done in JS, against cellRect
  const cols = K.ATLAS_GRID.cols, rows = K.ATLAS_GRID.rows;
  for (let i = 0; i < cols * rows; i++) {
    const col = i % cols, row = Math.floor(i / cols + 0.001);
    assert.deepEqual([col / cols, 1 - (row + 1) / rows, 1 / cols, 1 / rows], K.cellRect(i));
  }
  assert.ok(BUBBLE_VERT_INSTANCED.includes('attribute vec4 aLabel;'));
  assert.equal(faceTurn('flash', 5), 0, 'only the spiral turns');
  assert.ok(Math.abs(faceTurn('spiral', 3.5) + Math.PI / 2) < 1e-9, 'a quarter turn in 3.5 s (14 s a turn)');
});

test('the field deals each bubble its payload at birth, and a pop hands that very bubble on', () => {
  const r = seeded(4);
  const f = createBubbleField({ rand: r, pickKind: (d) => pickPayload(d, r, false) });
  const s = { depth: 1, head: { x: 0, y: ROOM.centreY, z: 0 }, gaze: { x: 0, y: 0, z: -1 } };
  const popped = [];
  for (let i = 0; i < 60 * 20; i++) f.step(1 / 60, s, (b) => popped.push(b.payload));
  const kinds = f.stats().kinds;
  assert.ok(Object.keys(kinds).length >= 5, 'a mix of kinds deep: ' + JSON.stringify(Object.keys(kinds)));
  for (const k of Object.keys(kinds)) assert.ok(PAYLOADS.includes(k));
  const live = f.list.find((b) => b.state === 'live');
  const shown = live.payload;
  let heard = null;
  f.popAt(live.i, 'ray', 'right', (b) => { heard = b.payload; });
  assert.equal(heard, shown);
  assert.ok(popped.length > 0 && popped.every((p) => PAYLOADS.includes(p)));
});

// ------------------------------------------------------------------ the near spiral
test('the near spiral: a long soft rim, way bigger and closer than wave 1, a capped turn from the Loom', () => {
  assert.equal(S.featherAt(0), 1);
  assert.equal(S.featherAt(1), 0);
  for (let r = 0; r < 1; r += 0.05) assert.ok(S.featherAt(r + 0.05) <= S.featherAt(r) + 1e-12, 'never brighter outward');
  assert.ok(S.featherAt(0.9) < 0.1, 'nearly nothing left near the rim');
  assert.ok(S.SPIRAL_LOOKS.near.sizeDeg >= 2.5 * 40 && S.SPIRAL_LOOKS.near.distanceM <= 4 / 2.5, 'near: much wider and much closer than 40 deg at 4 m');
  assert.ok(S.sideFor('near') > 4, 'the near disc is more than 4 m across at 1.5 m: ' + S.sideFor('near').toFixed(2));
  for (const p of SPIRALS) { const w = S.spinRate(p); assert.ok(w !== 0 && Math.abs(w) <= S.SPIN_CAP, 'rate ' + w); }
  assert.deepEqual(S.SPIRAL_CHOICES, ['near', 'mid', 'kit', 'off']);
});

test('the near spiral is woven, uploaded and compiled at warm, never redrawn while it shows, and held where the head looked', () => {
  const xr = fakeXr();
  const scene = new THREE.Scene();
  scene.add(xr.rig);
  const anchor = new THREE.Group();
  xr.rig.add(anchor);
  const renderer = spyRenderer();
  let renders = 0;
  const sp = S.createNearSpiral({ THREE, renderer, xr, anchor, spirals: SPIRALS, createCanvas: stubCanvas,
    fieldFactory: () => ({ render() { renders++; }, canvas: stubCanvas(4, 4) }), now: clock.now });
  sp.warm(scene);
  assert.equal(renders, SPIRALS.length, 'each spiral woven once');
  assert.ok(renderer.calls.initTexture >= SPIRALS.length, 'every map uploaded (wave 4: the rim is worked out per vertex, so it has no texture)');
  assert.ok(renderer.calls.compiled.includes('dome-spiral'), 'its program compiled before any frame');
  const map0 = sp.material.uniforms.uMap.value;
  lookAt(xr.head, 30, 10);
  xr.head.updateMatrixWorld(true);
  sp.fire(1, { durMs: 4000, rampMs: 1100, opacity: 0.8, look: 'near', hold: 'world' });
  assert.equal(sp.mesh.parent, xr.rig);
  const at = sp.mesh.position.clone();
  const want = new THREE.Vector3(0, 0, -1).applyQuaternion(xr.head.quaternion).multiplyScalar(1.5).add(xr.head.position);
  assert.ok(at.distanceTo(want) < 1e-6, 'placed 1.5 m down the line of sight');
  assert.notEqual(sp.material.uniforms.uMap.value, map0, 'the map swaps to the dealt spiral (one program for all)');
  for (let i = 0; i < 90; i++) { clock.t += 1000 / 90; lookAt(xr.head, 30 - i, 10); sp.tick(1 / 90, 1); }
  assert.equal(renders, SPIRALS.length, 'no weave while it shows');
  assert.ok(sp.mesh.position.distanceTo(at) < 1e-9, 'held still while the head turned 90 degrees');
  assert.ok(sp.mesh.visible && sp.material.opacity > 0.5, 'up and strong after a second');
  const roll0 = sp.mesh.rotation.z;
  clock.t += 100; sp.tick(0.1, 1);
  assert.notEqual(sp.mesh.rotation.z, roll0, 'it turns every frame at the display rate');
  sp.tick(0.1, 0.5);
  assert.ok(Math.abs(sp.material.opacity - 0.4) < 0.02, 'the focus cap halves it');
  clock.t += 4000; sp.tick(0, 1);
  clock.t += 1000; sp.tick(0, 1);
  assert.ok(!sp.live() && !sp.mesh.visible, 'eased out after its life');
  sp.fire(0, { look: 'mid', hold: 'follow' });
  assert.equal(sp.mesh.parent, xr.rig, 'wave 3: follow hangs in the rig and is placed from the head every frame, never on the easing anchor');
  sp.dispose();
  assert.equal(sp.mesh.parent, null);
});

// ------------------------------------------------------------------ subliminals
test('a subliminal shows for exactly the frames the option asks, and gentle under the comfort floors', () => {
  assert.deepEqual(SUB.subMode('2'), { gentle: false, frames: 2 });
  assert.deepEqual(SUB.subMode('6'), { gentle: false, frames: 6 });
  assert.deepEqual(SUB.subMode('gentle'), { gentle: true, frames: 0 });
  assert.equal(SUB.subMode('3', 'reduced').gentle, true, 'a motion level below full asks for gentle');
  assert.equal(SUB.subMode('junk').frames, 9, 'wave 3: the default is 9 frames');
  assert.equal(SUB.fitFont(3), 200);
  assert.ok(SUB.fitFont(12) < 200 && SUB.fitFont(12) * 12 <= 960, 'a long phrase shrinks to fit');
  const xr = fakeXr();
  const renderer = spyRenderer();
  let mode = '2', motion = 'full';
  const shown = [];
  const sub = SUB.createSubliminal({ THREE, renderer, xr, getMode: () => mode, motion: () => motion, createCanvas: stubCanvas, now: clock.now,
    onShow: (info) => shown.push({ ...info }), allow: () => true });
  const run = (n) => { let vis = 0; for (let i = 0; i < n; i++) { clock.t += 1000 / 90; sub.tick(1); if (sub.mesh.visible) vis++; } return vis; };
  const up = renderer.calls.initTexture;
  assert.ok(sub.showWord('DROP'));
  assert.equal(renderer.calls.initTexture, up + 1, 'uploaded when armed, before the frame it shows in');
  assert.equal(run(10), 2, 'two frames');
  assert.equal(shown.length, 1);
  assert.equal(shown[0].frames, 2);
  // wave 12: sized to the phrase (w12-c.test.mjs); a short word keeps big letters, its quad well over a metre across
  const w = sub.mesh.scale.x;
  assert.ok(w > 1.5, 'big: the word quad is ' + w.toFixed(2) + ' m across at 2.2 m');
  assert.ok(sub.stats().layout.emDeg >= 9, 'a short word\'s letters stay big: ' + sub.stats().layout.emDeg);
  mode = '4'; sub.showWord('QUIET MIND'); assert.equal(run(10), 4);
  mode = '1'; sub.showWord('EMPTY'); assert.equal(run(10), 1);
  mode = '2'; motion = 'reduced'; sub.showWord('TRANCE');
  const vis = run(140);
  assert.ok(vis >= 75, 'gentle: on for at least about 900 ms (' + vis + ' frames)');
  assert.equal(sub.stats().refused, 0);
  // wave 4: a subliminal is a word and nothing else (the picture subliminal is retired)
  motion = 'full';
  assert.equal(typeof sub.showPicture, 'undefined', 'there is no picture subliminal to show');
  assert.ok(shown.every((s) => s.kind === 'word'));
  const sub2 = SUB.createSubliminal({ THREE, renderer, xr, createCanvas: stubCanvas, now: clock.now, allow: () => false });
  assert.equal(sub2.showWord('DROP'), false, 'a word the comfort guard refuses is skipped, never queued');
  assert.equal(sub2.stats().refused, 1);
  sub.dispose(); sub2.dispose();
});

test('words: his active set first, then the app\'s default pool, then DtRH\'s; the route is read once and never kept as text', async () => {
  assert.deepEqual([...W.CCP_DEFAULT_POOL], ['FOCUS', 'BREATHE', 'RELAX', 'LISTEN', 'DEEPER', 'OBEY', 'SUBMIT', 'QUIET MIND', 'EMPTY', 'DROP', 'TRANCE']);
  assert.deepEqual(W.cleanPhrases(['  a  b ', 'a b', '', 7, null, 'x'.repeat(60), 'c']), ['a b', 'c']);
  assert.equal(W.chooseWords(['ONE', 'TWO']).source, 'ccp-active');
  assert.equal(W.chooseWords([]).source, 'ccp-default');
  assert.equal(W.chooseWords(null, ['sink']).words.length, W.CCP_DEFAULT_POOL.length);
  const ok = async (u) => ({ ok: true, json: async () => ({ phrases: ['A', 'B'] }), url: u });
  assert.deepEqual(await W.fetchActive(ok), ['A', 'B']);
  assert.equal(await W.fetchActive(async () => ({ ok: false })), null);
  assert.equal(await W.fetchActive(async () => { throw new Error('down'); }), null);
  let asked = null;
  await W.fetchActive(async (u, o) => { asked = [u, o]; return { ok: false }; });
  assert.equal(asked[0], '/__dome/subliminals.json');
  assert.equal(asked[1].cache, 'no-store');
});

// ------------------------------------------------------------------ through the door
test('mounted: options registered with their defaults, a subword pop shows big for 9 frames and emits the snap point', async () => {
  switches._reset('');
  const scene = new THREE.Scene();
  const world = new THREE.Group();
  scene.add(world);
  const xr = fakeXr();
  scene.add(xr.rig);
  const dome = createDome();
  const renderer = spyRenderer();
  const air = await mount({ THREE, renderer, scene, world, xr, dome, media: { pick: async () => [], release() {} }, rand: seeded(9), wordsRoute: false,
    effectsOptions: { createCanvas: stubCanvas, loadImage: (u, d) => d({ naturalWidth: 256, naturalHeight: 256 }), fieldFactory: () => ({ render() {} }), now: clock.now,
      bubbleOptions: { createCanvas: stubCanvas, loadImage: (u, d) => d({ naturalWidth: 256, naturalHeight: 256 }) } } });
  const opts = Object.fromEntries(switches.listOptions().map((o) => [o.name, o]));
  assert.equal(opts.spiral.value, 'near');
  assert.equal(opts.spiralhold.value, 'follow');
  assert.equal(opts.subframes.value, '9');
  assert.deepEqual(opts.subframes.choices, ['2', '4', '6', '9', '14', '22', 'gentle']);
  assert.equal(opts.subflash.value, 'on');
  assert.deepEqual(opts.subflash.choices, ['on', 'off']);
  const fx = air.api.parts.effects;
  assert.ok(renderer.calls.compiled.includes('dome-spiral') && renderer.calls.compiled.includes('dome-subliminal'), 'warmed at mount');
  assert.equal(typeof fx.stats().warmMs, 'number');
  const heard = [];
  dome.on('subliminal', (e) => heard.push(e));
  const run = (n) => { for (let i = 0; i < n; i++) { clock.t += 1000 / 90; scene.updateMatrixWorld(true); xr.emit('frame', 1 / 90); } };
  run(2);
  assert.equal(air.api.fire('subword'), 'subword');
  run(12);
  assert.equal(heard.length, 1, 'one subliminal event, on its first frame');
  // wave 12: the word sits at SUB_LOOK.distanceM (2.2 m; it was 1.8 m)
  assert.ok(Number.isFinite(heard[0].point.x) && Math.abs(Math.hypot(heard[0].point.x, heard[0].point.y - ROOM.centreY, heard[0].point.z) - SUB.SUB_LOOK.distanceM) < 0.05,
    'the point is the word, ' + SUB.SUB_LOOK.distanceM + ' m from the head, in the world group');
  assert.equal(fx.sub.stats().lastFrames, 9);
  // wave 5: with no dome.preset the air behaves as the trance preset, whose words are DtRH's trance pack
  assert.equal(fx.stats().words.source, 'preset:trance');
  assert.deepEqual(fx.setWords(['MINE']), { source: 'ccp-active', count: 1 });
  // a spiral bubble's pop fires the near spiral; option kit hands it to the wave 1 disc instead
  assert.equal(air.api.fire('spiral'), 'spiral');
  assert.ok(fx.near.live());
  switches.setOption('spiral', 'kit');
  run(120);
  assert.equal(air.api.fire('spiral'), 'spiral');
  assert.ok(fx.presenter.state.holds.spiral.ch.to > 0, 'the kit disc holds');
  air.dispose();
});
