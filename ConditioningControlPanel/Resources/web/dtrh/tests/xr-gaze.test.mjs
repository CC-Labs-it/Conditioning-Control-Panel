import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* Lane G of VR wave 9b ("gaze"): the owner's notes after wearing wave 9. The subliminal word is bigger and full
 * white, sized by the option `words`, and no phrase in the game's lists is ever cut; every headset spiral is woven from
 * Loom params whatever the page picked, counted on window.__dtrhVR.spiral; the spiral hold sits bigger and closer,
 * placed by the option `spiral`; the glitch veil's faded picture is shown round the eyes. Proven with the real
 * presenters over a fake xr, a fake THREE and a stub canvas; nothing here can say how any of it looks or feels inside
 * a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const dtrh = path.resolve(here, '..');
const webRoot = path.resolve(dtrh, '..');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});

const fakeWindow = new EventTarget();
Object.assign(fakeWindow, { innerWidth: 1280, innerHeight: 720, __dtrhVR: {} });
globalThis.window = fakeWindow;
globalThis.location = { href: 'http://localhost:8776/dtrh/index.html', search: '' };
globalThis.document = { createElement: () => ({}), documentElement: {}, body: {}, addEventListener() {}, querySelectorAll: () => [] };
globalThis.requestAnimationFrame = () => 0;
globalThis.cancelAnimationFrame = () => {};

const P = await import('../game/xrPayload.js');
const { createXrVeil, VEIL_LAYOUT } = await import('../game/xrVeil.js');
const kit = await import('../engine/xr/ui/index.js');
const fx = await import('../engine/xr/fx/index.js');
const sw = await import('../engine/xr/switches.js');
const spirals = await import('../engine/loomSpirals.js');
const { WORD_PACKS } = await import('../engine/settings.js');
const { SUBLIMINAL_WORDS } = await import('../assets/bubbles/manifest.js');

// ---- fake THREE that counts what it makes and frees ----
const made = { texture: 0, material: 0, geometry: 0 };
const freed = { texture: 0, material: 0, geometry: 0 };
class V2 { constructor(x = 0, y = 0) { this.x = x; this.y = y; } set(x, y) { this.x = x; this.y = y; return this; } }
class V3 { constructor(x = 0, y = 0, z = 0) { this.x = x; this.y = y; this.z = z; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Euler { constructor() { this.x = 0; this.y = 0; this.z = 0; this.order = 'XYZ'; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Color { constructor(v) { this.v = v; } set(v) { this.v = v; return this; } setHSL() { return this; } }
class Object3D {
  constructor() { this.position = new V3(); this.rotation = new Euler(); this.scale = new V3(1, 1, 1); this.visible = true; this.userData = {}; this.children = []; this.parent = null; }
  add(o) { if (o.parent) o.parent.remove(o); o.parent = this; this.children.push(o); }
  remove(o) { this.children = this.children.filter((c) => c !== o); o.parent = null; }
}
class Tex { constructor(img) { made.texture++; this.image = img; this.uploads = 0; this.repeat = new V2(1, 1); this.offset = new V2(0, 0); }
  set needsUpdate(v) { if (v) this.uploads++; } dispose() { if (!this.disposed) { this.disposed = true; freed.texture++; } } }
class Mat { constructor(o) { made.material++; Object.assign(this, { opacity: 1, color: new Color('#fff') }, o); } dispose() { if (!this.disposed) { this.disposed = true; freed.material++; } } }
class Geo { constructor(...a) { made.geometry++; this.args = a; } dispose() { if (!this.disposed) { this.disposed = true; freed.geometry++; } } }
const THREE = {
  SRGBColorSpace: 'srgb', BackSide: 1, AdditiveBlending: 2, NormalBlending: 1, Color, Vector2: V2,
  CanvasTexture: Tex, ShaderMaterial: Mat, MeshBasicMaterial: Mat,
  PlaneGeometry: class extends Geo {}, SphereGeometry: class extends Geo {},
  Mesh: class extends Object3D { constructor(g, m) { super(); this.geometry = g; this.material = m; } },
  Group: class extends Object3D {},
};
const live = () => ({ texture: made.texture - freed.texture, material: made.material - freed.material, geometry: made.geometry - freed.geometry });

function stubCtx() {
  return {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, letterSpacing: '0px', draws: 0, fills: 0,
    // a heavy face: 0.62 em a character, the widest the game's 900-weight words run
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.62 }; },
    fillText() {}, drawImage() { this.draws++; }, stroke() {}, fill() { this.fills++; }, clearRect() {}, fillRect() {}, strokeRect() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, arc() {}, closePath() {}, clip() {}, translate() {}, rotate() {},
  };
}
function stubCanvas(w, h) { const ctx = stubCtx(); return { width: w, height: h, getContext: () => ctx }; }
function fakeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const rig = new THREE.Group();
  const head = new Object3D(), headLocked = new THREE.Group(), rigLocked = new THREE.Group();
  rig.add(head); rig.add(headLocked); rig.add(rigLocked);
  return {
    offered: true, presenting: false, rig, head, headLocked, rigLocked,
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); },
    emit(ev, arg) { for (const f of [...subs[ev]]) f(arg); }, subs,
  };
}
function clock(start = 1000) { const c = { t: start, now: () => c.t, step(ms) { c.t += ms; } }; return c; }
const pictures = { asked: [] };
function loadImage(url, done) { pictures.asked.push(url); done(String(url).includes('bad') ? null : { naturalWidth: 800, naturalHeight: 600, width: 800, height: 600 }); }
const field = { renders: 0 };
const fieldFactory = (canvas) => ({ canvas, gl: null, render() { field.renders++; } });
function makePresenter(extra = {}) {
  const c = clock();
  const xr = fakeXr();
  const p = P.createXrPayload({ THREE, kit, xr, now: c.now, loadImage, createCanvas: stubCanvas, fieldFactory, motion: () => 'full', accent: '#ff69b4', ...extra });
  return { p, xr, c };
}
function run(p, c, ms, hz = 72) { const dt = 1000 / hz; for (let t = 0; t < ms; t += dt) { c.step(dt); p.tick(dt / 1000); } }
/** The word's em height in view, in degrees, from the panel's scale and its font size (the kit draws at 48 texels a degree at 1 m). */
function wordEmDeg(p) {
  const panel = p.world.words.sub.panel;
  const f = p.state.subFit;
  const d = Math.hypot(panel.mesh.position.x, panel.mesh.position.y, panel.mesh.position.z);
  return (panel.mesh.scale.x * f.px) / kit.LEGIBILITY.texelsPerDeg / d;
}

// ---------------------------------------------------------------------------------------------------------------
test('the two options are registered for the picker with their fallbacks: words bigger, spiral fill', () => {
  makePresenter();
  const list = sw.listOptions();
  const words = list.find((o) => o.name === 'words');
  const spiral = list.find((o) => o.name === 'spiral');
  assert.deepEqual(words.choices, ['big', 'bigger', 'huge']);
  assert.equal(words.value, 'bigger');
  assert.deepEqual(spiral.choices, ['wide', 'fill', 'wrap']);
  assert.equal(spiral.value, 'fill');
  assert.ok(Math.abs(P.SUB_WORD.sizes.bigger - 2) < 1e-9, 'the fallback is twice the old height');
});

test('a subliminal word is drawn at each size, full white at its peak, and keeps the short comfort-floored life', () => {
  const before = P.SUB_WORD.baseDeg;
  assert.ok(Math.abs(before - 0.09 * fx.SCREEN.vSpanDeg) < 1e-9, 'today: 9vmin, about 3.4 degrees');
  for (const size of ['big', 'bigger', 'huge']) {
    sw.setOption('words', size);
    const { p, c } = makePresenter();
    p.mount();
    p.handle('subliminal', { durMs: 400, url: null, word: 'sink' });
    const want = before * P.SUB_WORD.sizes[size];
    assert.ok(Math.abs(wordEmDeg(p) - want) < 0.01, `${size}: ${wordEmDeg(p).toFixed(2)} degrees, want ${want.toFixed(2)}`);
    const panel = p.world.words.sub.panel;
    c.step(100); p.tick(0.1);
    assert.ok(panel.opacity < 0.5, 'never at full strength in 100 ms (the 300 ms floor)');
    c.step(350); p.tick(0.35);
    assert.ok(panel.opacity > 0.99, `full white at the peak (${panel.opacity.toFixed(3)})`);
    run(p, c, 600, 100);
    assert.equal(p.world.words.sub, null, 'gone again within about 900 ms');
    p.unmount();
  }
  sw.setOption('words', 'bigger');
});

test('the option follows live: a word on screen takes the new size at once', () => {
  sw.setOption('words', 'big');
  const { p, c } = makePresenter();
  p.mount();
  p.handle('subliminal', { durMs: 400, word: 'deeper' });
  c.step(200); p.tick(0.2);
  const small = wordEmDeg(p);
  sw.setOption('words', 'huge');
  const large = wordEmDeg(p);
  assert.ok(large > small * 1.7, `${small.toFixed(2)} -> ${large.toFixed(2)} degrees`);
  p.unmount();
  sw.setOption('words', 'bigger');
});

test('no phrase in the game\'s word lists is ever cut by its panel, even at the biggest size', () => {
  const lists = new Set(['quiet', 'drop', 'sink', 'obey', 'deeper', 'blank', 'melt', 'pink', 'empty', 'yes', ...SUBLIMINAL_WORDS]);
  for (const pack of WORD_PACKS) { for (const w of pack.words) lists.add(w); for (const w of Object.values(pack.veil)) lists.add(w); }
  lists.add('X'.repeat(24));                      // a custom word runs to 24 characters (settings.addCustomWord)
  lists.add('Mmmmmmmmmmmmmmmmmmmmmmmm');           // and wide ones
  sw.setOption('words', 'huge');
  const { p } = makePresenter();
  p.mount();
  const ctx = stubCtx();
  for (const word of lists) {
    p.handle('subliminal', { durMs: 400, word });
    const f = p.state.subFit;
    ctx.font = kit.fontOf(f.px, 900);
    const drawn = ctx.measureText(word).width + P.SUB_WORD.letterSpacing * f.px * word.length;
    assert.ok(drawn <= P.SUB_WORD.canvasW, `"${word}" fits its canvas (${Math.round(drawn)} px of ${P.SUB_WORD.canvasW})`);
    const fit = kit.fitText(ctx, word, f.px, 900, P.SUB_WORD.canvasW);
    assert.equal(fit.text, word, `"${word}" is never shortened with an ellipsis`);
    assert.ok(f.px >= P.SUB_WORD.legiblePx, 'never under the kit\'s legibility floor');
    assert.ok(f.widthDeg <= P.SUB_WORD.maxWidthDeg + 1e-6, `"${word}" stays within ${P.SUB_WORD.maxWidthDeg} degrees of view (${f.widthDeg.toFixed(1)})`);
    p.handle('subliminal', { durMs: 0, word: '' });
  }
  p.unmount();
  sw.setOption('words', 'bigger');
});

// ---------------------------------------------------------------------------------------------------------------
test('every spiral pick is woven from Loom params: wrapper, saved url, book, and the Loom\'s dice; never a picture', () => {
  const pick = fx.loomFor;
  const wrap = { loom: true, params: { schema: 2, speed: 3 }, id: 'loom:1', href: '/dtrh/assets/bubbles/effects/spirals/sp6.gif' };
  assert.equal(pick(wrap).source, 'loom');
  const savedParams = { schema: 2, layer: { arms: 3 } };
  spirals.setLoomSpirals([{ slug: 'mine', url: 'https://ccp.spirals/mine.gif', params: savedParams }]);
  assert.equal(pick('https://ccp.spirals/mine.gif').params, savedParams, 'a saved spiral\'s gif is redrawn from its own params');
  spirals.setLoomSpirals([]);
  spirals.setLoomBook(() => ({ params: { schema: 2, layer: { arms: 5 } }, id: 'loom:book' }));
  const b = pick('/dtrh/assets/bubbles/effects/spirals/sp1.gif');
  assert.equal(b.source, 'book', 'a stock gif becomes what the run\'s book would weave');
  spirals.setLoomBook(null);
  const s1 = pick('/dtrh/assets/bubbles/effects/spiral.png');
  const s2 = pick('/dtrh/assets/bubbles/effects/spiral.png');
  assert.equal(s1.source, 'surprise');
  assert.equal(s1.params, s2.params, 'one picture always maps to one weave');
  assert.ok(s1.params && s1.params.layer, 'the Loom\'s own params');

  window.__dtrhVR = {};
  const c0 = { ...fx.spiralCounter };
  const { p, c } = makePresenter();
  p.mount();
  const asked = pictures.asked.length;
  for (const src of [wrap, '/dtrh/assets/bubbles/effects/spirals/sp2.webp', '/dtrh/assets/bubbles/effects/spiral.png']) {
    p.handle('hold', { kind: 'spiral', opacity: 0.6, durMs: 3000 });
    p.handle('paint', { kind: 'spiral', src });
    assert.equal(p.world.discs.spiral.state.mode, 'weave');
    run(p, c, 100);
  }
  p.handle('pinned', { on: true, src: '/dtrh/assets/bubbles/effects/spirals/sp3.gif' });
  assert.equal(p.world.discs.pinned.state.mode, 'weave', 'the pinned spiral too');
  assert.equal(pictures.asked.length, asked, 'no spiral picture is ever loaded');
  assert.equal(window.__dtrhVR.spiral, fx.spiralCounter, 'the counter sits on window.__dtrhVR.spiral');
  assert.equal(fx.spiralCounter.woven - c0.woven, 4);
  assert.equal(fx.spiralCounter.pictures, 0);
  assert.equal(fx.spiralCounter.lastSource, 'surprise');
  assert.equal(fx.spiralCounter.lastRender, 'gl');
  assert.ok(!/[/:.]/.test(String(fx.spiralCounter.lastSource)), 'no address in the counter');
  p.unmount();
});

test('with no second WebGL context, or one lost mid-hold, the Loom still weaves through its 2D fallback', () => {
  const noGl = makePresenter({ fieldFactory: () => null });
  noGl.p.mount();
  noGl.p.handle('hold', { kind: 'spiral', opacity: 0.6, durMs: 3000 });
  noGl.p.handle('paint', { kind: 'spiral', src: { loom: true, params: { schema: 2 }, href: 'x.gif' } });
  const d = noGl.p.world.discs.spiral;
  assert.equal(d.state.mode, 'weave');
  assert.equal(d.state.render, '2d');
  assert.ok(d.state.ready, 'a frame is on the disc');
  assert.equal(fx.spiralCounter.lastRender, '2d');
  const r = { n: 0 };
  run(noGl.p, noGl.c, 1000, 90);
  noGl.p.unmount();
  void r;

  let alive = true;
  const flaky = makePresenter({ fieldFactory: (canvas) => ({ canvas, gl: null, render() { if (!alive) throw new Error('context lost'); } }) });
  flaky.p.mount();
  flaky.p.handle('hold', { kind: 'spiral', opacity: 0.6, durMs: 5000 });
  flaky.p.handle('paint', { kind: 'spiral', src: { loom: true, params: { schema: 2 }, href: 'x.gif' } });
  run(flaky.p, flaky.c, 300);
  assert.equal(flaky.p.world.discs.spiral.state.render, 'gl');
  alive = false;
  run(flaky.p, flaky.c, 300);
  assert.equal(flaky.p.world.discs.spiral.state.render, '2d', 'the weave carries on in 2D');
  assert.equal(flaky.p.world.discs.spiral.state.mode, 'weave');
  flaky.p.unmount();
  assert.equal(fx.spiralCounter.pictures, 0);
});

test('the spiral hold sits bigger and closer, at each placement, on the gaze anchor in the rig, never nearer than 0.9 m', () => {
  const across = (m) => fx.discDeg(m.scale.x, -m.position.z);
  for (const name of ['wide', 'fill', 'wrap']) {
    sw.setOption('spiral', name);
    const { p, xr } = makePresenter();
    p.mount();
    const m = p.world.discs.spiral.mesh;
    const pl = P.SPIRAL_PLACES[name];
    // wave 10 (lane Y, the owner overruled the rig lock): on the gaze anchor, a group in the rig that eases after the
    // head with no roll (tests/xr-spiral-follow.test.mjs); never a child of the head itself
    assert.equal(m.parent, p.world.gaze.group, 'on the gaze anchor');
    assert.equal(p.world.gaze.group.parent, xr.rigLocked, 'which sits in the rig, never on the head');
    assert.ok(-m.position.z >= fx.MIN_DISC_M && Math.abs(-m.position.z - pl.distanceM) < 1e-9, `${name}: ${(-m.position.z).toFixed(2)} m`);
    assert.ok(Math.abs(across(m) - pl.sizeDeg) < 0.01, `${name}: ${across(m).toFixed(1)} degrees`);
    assert.ok(pl.sizeDeg > 40 && pl.distanceM < 4, 'bigger and closer than the old 40 degrees at 4 m');
    p.unmount();
  }
  sw.setOption('spiral', 'fill');
});

test('a placement change while the spiral shows eases over at least 300 ms; nothing is nearer than 0.9 m', () => {
  sw.setOption('spiral', 'wide');
  const { p, c } = makePresenter();
  p.mount();
  p.handle('hold', { kind: 'spiral', opacity: 0.7, durMs: 6000 });
  p.handle('paint', { kind: 'spiral', src: { loom: true, params: { schema: 2 }, href: 'x.gif' } });
  run(p, c, 600);
  const m = p.world.discs.spiral.mesh;
  const z0 = -m.position.z;
  sw.setOption('spiral', 'wrap');
  run(p, c, 100);
  const mid = -m.position.z;
  assert.ok(mid < z0 && mid > P.SPIRAL_PLACES.wrap.distanceM + 0.01, `still on its way after 100 ms (${mid.toFixed(3)} m)`);
  run(p, c, 800);
  assert.ok(Math.abs(-m.position.z - P.SPIRAL_PLACES.wrap.distanceM) < 1e-6, 'there once the ease is over');
  assert.ok(P.SPIRAL_PLACE_MS >= 300);
  const d = p.world.discs.spiral;
  d.setPlacement(90, 0.2, c.t, 0);
  run(p, c, 1000);
  assert.ok(-m.position.z >= fx.MIN_DISC_M - 1e-9, 'a placement asking for 0.2 m is held at 0.9 m');
  p.unmount();
  sw.setOption('spiral', 'fill');
});

// ---------------------------------------------------------------------------------------------------------------
function fakeVideo() {
  const l = {};
  return {
    readyState: 4, videoWidth: 640, videoHeight: 360, seeking: false, src: '', removed: 0, played: 0,
    addEventListener(t, f) { (l[t] ||= []).push(f); }, fire(t) { for (const f of l[t] || []) f(); },
    play() { this.played++; return Promise.resolve(); }, pause() {}, removeAttribute() { this.removed++; }, load() {},
  };
}
function makeVeil(extra = {}) {
  const c = clock();
  const xr = fakeXr();
  const videos = [];
  const v = createXrVeil({ THREE, xr, payload: null, now: c.now, loadImage, createCanvas: stubCanvas, motion: () => 'full', accent: '#ff69b4',
    setTimer: () => 0, clearTimer: () => {}, createVideo: () => { const x = fakeVideo(); videos.push(x); return x; }, ...extra });
  const frames = (ms) => { const dt = 1000 / 72; for (let t = 0; t < ms; t += dt) { c.step(dt); v.tick(dt / 1000); } };
  return { c, xr, v, videos, frames };
}

test('the glitch veil\'s clip shows as a faded picture over most of the view, eased in and out, then freed', () => {
  const before = live();
  const { v, xr, videos, frames, c } = makeVeil();
  v.mount();
  v.handle('overlay', { cls: 'rh-fx-glitchvid', kind: 'glitch', src: '/__media/videos/clip.mp4', video: true, loop: true, opacity: 0.3, durMs: 5000, origin: 'veil' });
  assert.equal(videos.length, 1, 'one muted clip');
  const vid = videos[0];
  assert.ok(vid.muted && vid.loop && vid.crossOrigin === 'anonymous');
  vid.fire('loadeddata');
  const shell = v.world.shells.pic;
  assert.equal(shell.mesh.parent, xr.head, 'round the eyes, in front of everything in the tube');
  assert.equal(shell.uniforms.uMapOn.value, 1);
  assert.ok(Math.abs(shell.uniforms.uMapScale.value - VEIL_LAYOUT.pic.mapScale) < 1e-9);
  frames(100);
  assert.ok(shell.uniforms.uOpacity.value < 0.2, 'eases in (300 ms floor)');
  frames(900);
  assert.ok(Math.abs(shell.uniforms.uOpacity.value - 0.3) < 0.01, `faded, at the DOM's own 0.3 (${shell.uniforms.uOpacity.value.toFixed(3)})`);
  const f0 = v.stats.picFrames;
  frames(1000);
  const per = v.stats.picFrames - f0;
  assert.ok(per >= 10 && per <= 21, `the clip plays at most 20 frames a second (${per})`);
  frames(5000);
  assert.equal(shell.uniforms.uOpacity.value, 0);
  assert.equal(v.world.picMap, null, 'the picture is freed once it has faded');
  assert.ok(vid.removed > 0, 'and the clip unloaded');
  v.handle('overlay', { cls: 'rh-fx-glitchvid', src: 'https://cdn.example.com/x.mp4', video: true, opacity: 0.3, durMs: 5000 });
  assert.equal(videos.length, 1, 'a picture from another origin is never loaded');
  assert.ok(v.stats.picsSkipped >= 1);
  v.handle('overlay', { cls: 'rh-fx-glitchvid', src: 'https://cdn.example.com/x.mp4', video: true, opacity: 0.3, durMs: 1 });
  frames(2000);
  v.handle('overlay', { cls: 'rh-fx-glitchvid', src: '/__media/images/a.png', video: false, opacity: 0.3, durMs: 5000 });
  assert.ok(v.world.picMap && v.world.picMap.ready, 'a still picture draws once');
  v.unmount();
  assert.deepEqual(live(), before, 'nothing left behind');
  void c;
});

test('nothing of this lane is imported when hosted: only headset modules reach it, and they load behind the web guard', () => {
  const files = [];
  const walk = (dir) => { for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
    if (e.name === 'node_modules' || e.name === 'tests' || e.name === 'vendor') continue;
    const p = path.join(dir, e.name);
    if (e.isDirectory()) walk(p); else if (e.name.endsWith('.js')) files.push(p);
  } };
  walk(dtrh);
  const rel = (p) => path.relative(dtrh, p).split(path.sep).join('/');
  for (const f of files) {
    const src = fs.readFileSync(f, 'utf8');
    const r = rel(f);
    if (/xr\/fx\/(loomPick|spiral|washShell|index)\.js/.test(src)) {
      assert.ok(r.startsWith('engine/xr/') || /^game\/xr[A-Z]/.test(r), `${r} reaches this lane's modules and must be headset-only`);
    }
  }
  const pfx = fs.readFileSync(path.join(dtrh, 'game/payloadFx.js'), 'utf8');
  const bub = fs.readFileSync(path.join(dtrh, 'engine/bubbles.js'), 'utf8');
  assert.match(pfx, /if \(isHosted \|\| hostMode !== 'web' \|\| headsetLoad\) return;\s*\n\s*headsetLoad = import\('\.\/xrPayload\.js'\)/);
  assert.match(bub, /if \(isHosted \|\| hostMode !== 'web' \|\| headsetVeilLoad\) return;\s*\n\s*headsetVeilLoad = import\('\.\.\/game\/xrVeil\.js'\)/);
});
