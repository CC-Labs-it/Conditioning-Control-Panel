import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* The tunnel veils in the headset (VR wave 8, lane M): engine/bubbles.js tells its watchers every effect it draws
 * into the DOM (the observer seam), and game/xrVeil.js turns each into a calm world version: the payload layer's
 * spiral disc, wash shells round the eyes, a picture tile at 2 m and the payload layer's world word. Proven with the
 * real bubble field over a small fake DOM, the real payload presenter, a fake xr, a fake THREE and a stub canvas;
 * nothing here can say how any of it looks or feels inside a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..');   // .../Resources/web, which the page serves as /
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});

// ---- a small fake DOM, enough for the bubble field (no webview host and no host=web: the headset module never loads) ----
class FakeEl {
  constructor(tag) {
    this.tagName = String(tag).toUpperCase(); this.children = []; this.parentNode = null; this.className = ''; this.textContent = '';
    this.listeners = {}; this.attrs = {};
    const cls = new Set();
    this.classList = {
      add: (...c) => c.forEach((x) => cls.add(x)), remove: (...c) => c.forEach((x) => cls.delete(x)),
      contains: (c) => cls.has(c), toggle: (c, f) => { const on = f === undefined ? !cls.has(c) : !!f; if (on) cls.add(c); else cls.delete(c); return on; },
    };
    const props = {};
    this.style = { opacity: '', setProperty(k, v) { props[k] = String(v); }, removeProperty(k) { delete props[k]; }, getPropertyValue(k) { return props[k] || ''; } };
  }
  get firstChild() { return this.children[0] || null; }
  appendChild(c) { c.parentNode = this; this.children.push(c); return c; }
  insertBefore(c, ref) { c.parentNode = this; const i = ref ? this.children.indexOf(ref) : -1; if (i < 0) this.children.push(c); else this.children.splice(i, 0, c); return c; }
  remove() { if (this.parentNode) this.parentNode.children = this.parentNode.children.filter((x) => x !== this); this.parentNode = null; }
  setAttribute(k, v) { this.attrs[k] = v; }
  removeAttribute(k) { delete this.attrs[k]; }
  addEventListener(t, f) { (this.listeners[t] ||= []).push(f); }
  removeEventListener() {}
  querySelector() { return null; }
  getBoundingClientRect() { return { left: 0, top: 0, width: 0, height: 0 }; }
  animate() { return { onfinish: null, oncancel: null, cancel() {} }; }
  play() { return Promise.resolve(); }
  pause() {}
  load() {}
}
const fakeWindow = new EventTarget();
Object.assign(fakeWindow, {
  innerWidth: 1280, innerHeight: 720,
  setTimeout: (...a) => globalThis.setTimeout(...a), clearTimeout: (id) => globalThis.clearTimeout(id),
  setInterval: (...a) => globalThis.setInterval(...a), clearInterval: (id) => globalThis.clearInterval(id),
});
globalThis.window = fakeWindow;
globalThis.location = { href: 'http://localhost:8767/dtrh/index.html', search: '' };
globalThis.document = {
  createElement: (t) => new FakeEl(t), documentElement: new FakeEl('html'), body: new FakeEl('body'),
  addEventListener() {}, querySelectorAll: () => [], hidden: false,
};
globalThis.requestAnimationFrame = () => 0;
globalThis.cancelAnimationFrame = () => {};

const { createBubbles, onBubblesFx } = await import('../engine/bubbles.js');
const { S, getVeilWords } = await import('../engine/settings.js');
const { createXrPayload } = await import('../game/xrPayload.js');
const { createXrVeil, installXrVeil, VEIL_TIMING, VEIL_LAYOUT, sameOriginUrl } = await import('../game/xrVeil.js');
const kit = await import('../engine/xr/ui/index.js');

// ---- fake THREE that counts what it makes and what it frees (as tests/xr-payload.test.mjs) ----
const made = { texture: 0, material: 0, geometry: 0 };
const freed = { texture: 0, material: 0, geometry: 0 };
class V2 { constructor(x = 0, y = 0) { this.x = x; this.y = y; } set(x, y) { this.x = x; this.y = y; return this; } }
class V3 { constructor(x = 0, y = 0, z = 0) { this.x = x; this.y = y; this.z = z; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Euler { constructor() { this.x = 0; this.y = 0; this.z = 0; this.order = 'XYZ'; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Color { constructor(v) { this.v = v; this.h = 0; } set(v) { this.v = v; return this; } setHSL(h) { this.h = h; return this; } }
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
  SRGBColorSpace: 'srgb', LinearMipmapLinearFilter: 1008, BackSide: 1, AdditiveBlending: 2, NormalBlending: 1,
  Color, Vector2: V2,
  CanvasTexture: Tex, ShaderMaterial: Mat, MeshBasicMaterial: Mat,
  PlaneGeometry: class extends Geo {}, SphereGeometry: class extends Geo {},
  Mesh: class extends Object3D { constructor(g, m) { super(); this.geometry = g; this.material = m; } },
  Group: class extends Object3D {},
};
const live = () => ({ texture: made.texture - freed.texture, material: made.material - freed.material, geometry: made.geometry - freed.geometry });

function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, letterSpacing: '0px', draws: 0,
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText() {}, drawImage() { this.draws++; }, stroke() {}, fill() {}, clearRect() {}, fillRect() {}, strokeRect() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, arc() {}, closePath() {}, clip() {}, translate() {}, rotate() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
function fakeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const rig = new THREE.Group();
  const head = new Object3D(), headLocked = new THREE.Group(), rigLocked = new THREE.Group();
  rig.add(head); rig.add(headLocked); rig.add(rigLocked);
  return {
    offered: true, presenting: false, rig, head, headLocked, rigLocked, speedScale: 0.6,
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); },
    emit(ev, arg) { if (ev === 'start') this.presenting = true; if (ev === 'end') this.presenting = false; for (const f of [...subs[ev]]) f(arg); },
    subs, addRayTarget() { return () => {}; },
  };
}
function clock(start = 1000) { const c = { t: start, now: () => c.t, step(ms) { c.t += ms; } }; return c; }
const pictures = { asked: [] };
function loadImage(url, done) { pictures.asked.push(url); done(String(url).includes('bad') ? null : { naturalWidth: 800, naturalHeight: 600, width: 800, height: 600 }); }
const fieldFactory = (canvas) => ({ canvas, gl: null, render() {} });

/** The real payload presenter and the veil layer on one clock and one fake session. */
function makeWorld(extra = {}) {
  const c = clock();
  const xr = fakeXr();
  const payload = createXrPayload({ THREE, kit, xr, now: c.now, loadImage, createCanvas: stubCanvas, fieldFactory, motion: () => 'full', accent: '#ff69b4' });
  const veil = createXrVeil({ THREE, xr, payload, now: c.now, loadImage, createCanvas: stubCanvas, motion: () => 'full', accent: '#ff69b4',
    setTimer: () => 0, clearTimer: () => {}, createVideo: () => null, ...extra });
  const start = () => { xr.emit('start'); payload.mount(); veil.mount(); };
  const frames = (ms, each) => { const dt = 1000 / 72; for (let t = 0; t < ms; t += dt) { c.step(dt); payload.tick(dt / 1000); veil.tick(dt / 1000); if (each) each(); } };
  return { c, xr, payload, veil, start, frames };
}
const shellOpacity = (veil, k) => veil.world.shells[k].uniforms.uOpacity.value;
const settle = async () => { for (let i = 0; i < 8; i++) await Promise.resolve(); };

// ---- the seam in bubbles.js ----
function fakeMedia() {
  return {
    hasUserMedia: () => true,
    drawLoop: () => ({ kind: 'loop', name: 'loop:a.mp4', acquire: async () => ({ url: '/__media/a.mp4' }) }),
    drawKind: (k) => ({ kind: k, name: 'b', acquire: async () => ({ url: k === 'video' ? '/__media/b.mp4' : '/__media/b.png' }) }),
    draw: () => ({ kind: 'image', name: 'c.png', acquire: async () => ({ url: '/__media/c.png' }) }),
  };
}
function makeField(media = null) {
  const hud = new FakeEl('div');
  const canvas = new FakeEl('canvas');
  const field = createBubbles({ hud, canvas, media });
  field.setPaused(true);   // game mode: the field stands down for the whole session, veils are forced through
  const fxLayer = hud.children.find((e) => e.className === 'rh-bubble-fx');
  return { field, hud, canvas, fxLayer, classes: () => fxLayer.children.map((e) => e.className) };
}

test('the bubble field tells its watchers what each veil drew into the DOM, and draws exactly the same with nobody watching', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout', 'setInterval'] });
  const seen = [];
  const offFx = onBubblesFx((f) => seen.push(f));

  // nobody watching: the DOM the veils leave behind
  const quiet = makeField(null);
  quiet.field.triggerVeil('pinkfilter', true);
  quiet.field.triggerVeil('spiral', true);
  quiet.field.triggerVeil('glitch', true);
  const quietClasses = quiet.classes();
  const quietCanvas = quiet.canvas.classList.contains('rh-canvas-glitch');
  quiet.field.dispose();

  // watched: the same DOM, plus what the seam says
  const watched = makeField(null);
  const seam = seen[seen.length - 1];
  assert.ok(seam && typeof seam.observe === 'function', 'onBubblesFx hands over the live field');
  const heard = [];
  const off = seam.observe((type, d) => heard.push([type, d]));
  watched.field.triggerVeil('pinkfilter', true);
  watched.field.triggerVeil('spiral', true);
  watched.field.triggerVeil('glitch', true);
  assert.deepEqual(watched.classes(), quietClasses, 'the DOM is the same whether or not anyone listens');
  assert.equal(watched.canvas.classList.contains('rh-canvas-glitch'), quietCanvas);

  const wash = heard.find(([x, d]) => x === 'wash' && d.cls === 'rh-fx-flash')[1];
  assert.deepEqual([wash.kind, wash.opacity, wash.durMs, wash.origin], ['pink', S.pinkOpacity, 5000, 'veil'], 'the pink veil: the opacity and length the DOM wash runs');
  const ov = heard.find(([x]) => x === 'overlay')[1];
  assert.deepEqual([ov.cls, ov.kind, ov.opacity, ov.durMs, ov.origin, ov.video], ['rh-fx-spiralvid', 'spiral', S.spiralOpacity, 5000, 'veil', false]);
  assert.equal(typeof ov.src, 'string', 'the very spiral picture the DOM overlay shows');
  assert.ok(heard.some(([x, d]) => x === 'canvasGlitch' && d.durMs === 420 && d.origin === 'veil'), 'the canvas glitch');
  assert.ok(heard.some(([x, d]) => x === 'wash' && d.cls === 'rh-fx-glitch' && d.durMs === 420), 'and the glitch lines with no media to play');
  // game mode holds the field paused, so the DOM shows no veil word, and the seam reports none
  assert.ok(getVeilWords().pinkfilter || getVeilWords().spiral, 'the word pack has veil words');
  assert.ok(!heard.some(([x]) => x === 'word'), 'no word was drawn, so none is told');
  assert.ok(!watched.classes().includes('rh-sublim-word'));

  off();
  const n = heard.length;
  watched.field.triggerVeil('pinkfilter', true);
  assert.equal(heard.length, n, 'unsubscribed');
  seam.observe(() => { throw new Error('a broken watcher'); });
  assert.doesNotThrow(() => watched.field.triggerVeil('pinkfilter', true));
  watched.field.dispose();
  assert.equal(seen[seen.length - 1], null, 'a disposed field hands watchers null');
  offFx();
});

test('a flash veil tells its clip with the place, size and length the DOM gave it, and its end; a payload burst is marked as such', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout', 'setInterval'] });
  let seam = null;
  const offFx = onBubblesFx((f) => { seam = f; });
  const { field, classes } = makeField(fakeMedia());
  const heard = [];
  seam.observe((type, d) => heard.push([type, d]));
  field.triggerVeil('flash', true);
  await settle();
  const clip = heard.find(([x]) => x === 'clip')[1];
  assert.equal(clip.origin, 'veil');
  assert.equal(clip.kind, 'loop', 'a moving picture first, as the DOM draws it');
  assert.equal(clip.url, '/__media/a.mp4');
  assert.ok(clip.left >= 16 && clip.left <= 84 && clip.top >= 22 && clip.top <= 78);
  assert.ok(Math.abs(clip.widthVw - 34 * 0.7 * S.gifSize) < 1e-9);
  assert.equal(clip.durMs, 5000);
  assert.equal(clip.opacity, S.gifOpacity);
  assert.ok(clip.el && classes().includes('rh-fx-flashclip'), 'the element itself rides along');
  t.mock.timers.tick(5000);
  assert.ok(heard.some(([x, d]) => x === 'clipEnd' && d.id === clip.id), 'the clip leaving is told once');
  assert.equal(heard.filter(([x]) => x === 'clipEnd').length, 1);

  field.flashBurst(1);
  t.mock.timers.tick(10);
  await settle();
  assert.equal(heard.filter(([x, d]) => x === 'clip' && d.origin === 'burst').length, 1, 'a payload flash burst is marked burst');
  field.dispose();
  offFx();
});

test('each veil kind mounts its world piece: the payload disc, a wash shell, the glitch drift, a picture tile', () => {
  const w = makeWorld();
  w.start();
  w.veil.handle('overlay', { cls: 'rh-fx-spiralvid', kind: 'spiral', src: '/dtrh/assets/bubbles/effects/spirals/sp1.gif', video: false, opacity: 0.3, durMs: 5000, origin: 'veil' });
  w.frames(800);
  const disc = w.payload.world.discs.spiral;
  assert.ok(disc.mesh.visible, 'the spiral is the payload layer\'s own disc');
  assert.ok(Math.abs(disc.material.opacity - 0.3 * 0.85) < 0.01);
  const holdsIn = (o) => (o.name === 'xr-spiral-hold' ? 1 : 0) + o.children.reduce((n, c) => n + holdsIn(c), 0);
  assert.equal(holdsIn(w.xr.rigLocked), 1, 'one spiral disc in the scene (wave 10: on the gaze anchor in the rig)');

  w.veil.handle('wash', { cls: 'rh-fx-flash', kind: 'pink', opacity: 0.25, durMs: 5000, origin: 'veil' });
  w.frames(600);
  assert.ok(w.veil.world.shells.pink.mesh.visible);
  assert.ok(Math.abs(shellOpacity(w.veil, 'pink') - 0.25) < 0.005, 'the DOM wash\'s own opacity');
  assert.equal(w.veil.world.shells.pink.mesh.parent, w.xr.head, 'a shell round the eyes');

  w.veil.handle('canvasGlitch', { durMs: 420, origin: 'veil' });
  w.veil.handle('overlay', { cls: 'rh-fx-glitchvid', kind: 'glitch', src: '/__media/b.mp4', video: true, opacity: 0.3, durMs: 5000, origin: 'veil' });
  w.frames(600);
  assert.ok(w.veil.world.shells.glitch.mesh.visible);
  assert.equal(w.veil.world.shells.glitch.uniforms.uSplit.value, 1, 'the colour-split drift is on');
  const p0 = w.veil.world.shells.glitch.uniforms.uPhase.value;
  w.frames(500);
  const p1 = w.veil.world.shells.glitch.uniforms.uPhase.value;
  assert.ok(Math.abs(p1 - p0) < (2 * Math.PI) * (600 / VEIL_TIMING.glitchDriftMs), 'a slow drift, one turn in 5.2 s');

  w.veil.handle('clip', { id: 7, kind: 'image', url: '/__media/c.png', el: null, gen: 0, widthVw: 11.9, left: 30, top: 40, opacity: 0.95, durMs: 5000, origin: 'veil' });
  w.frames(500);
  const tiles = w.veil.world.pool.tiles.filter((x) => x.active);
  assert.equal(tiles.length, 1, 'a picture tile from the pool');
  const tl = tiles[0];
  const p = tl.mesh.position;
  // wave 10: drawn its layer's small step nearer (engine/xr/fx/tiles.js tileLayer), at most 12 cm
  assert.ok(tl.near > 0 && tl.near < 0.12, 'the veil pool sits on a stepped layer');
  assert.ok(Math.abs(Math.hypot(p.x, p.y, p.z) - (VEIL_LAYOUT.clip.distanceM - tl.near)) < 1e-6, 'at 2 m, less its layer step');
  assert.ok(p.x < 0 && p.y > 0, 'left of and above the centre, where the DOM put it');
  assert.ok(tl.mesh.visible && tl.material.opacity > 0.9);
  assert.equal(tl.mesh.parent, w.veil.world.picGaze.group, 'wave 12: on the gaze anchor of the pictures');
  assert.equal(w.veil.world.picGaze.group.parent, w.xr.rigLocked, 'which hangs in the rig');

  w.veil.handle('clip', { id: 8, kind: 'image', url: 'https://elsewhere.example/x.png', el: null, durMs: 5000, origin: 'veil' });
  assert.equal(sameOriginUrl('https://elsewhere.example/x.png'), false);
  assert.equal(w.veil.stats.clipsSkipped, 0, 'the live veil clip took the second crossing');
  w.veil.handle('clip', { id: 9, kind: 'image', url: '/__media/d.png', el: null, durMs: 5000, origin: 'burst' });
  assert.equal(w.veil.stats.burstSkipped, 1, 'the payload layer draws a burst\'s pictures itself');
});

test('every wash, picture and word eases in and out over at least 300 ms', () => {
  const w = makeWorld();
  w.start();
  const t0 = w.c.now();
  w.veil.handle('wash', { cls: 'rh-fx-flash', opacity: 0.25, durMs: 5000, origin: 'veil' });
  assert.equal(w.veil.state.washes.pink.deadline, t0 + 5000 * 0.86, 'the pink holds to 86 % of its 5 s, as rhFadePink does');
  assert.equal(w.veil.state.washes.pink.outMs, 700, 'and goes out over the last 0.7 s');
  w.veil.handle('wash', { cls: 'rh-fx-drain', opacity: null, durMs: 5000, origin: 'pop' });
  w.veil.handle('canvasGlitch', { durMs: 420, origin: 'veil' });
  for (const k of ['pink', 'drain', 'glitch']) assert.ok(w.veil.state.washes[k].ch.dur >= 300, `${k} rises over at least 300 ms`);
  w.frames(100);
  assert.ok(shellOpacity(w.veil, 'pink') < 0.25 * 0.5, 'nothing is near full strength 100 ms in');
  assert.ok(shellOpacity(w.veil, 'glitch') < 0.9 * 0.5);
  // the 0.42 s glitch is held long enough to ease in and out, and goes out over at least 300 ms
  let up = 0, last = 0;
  w.frames(2000, () => { const v = shellOpacity(w.veil, 'glitch'); if (v > 0.002) up += 1000 / 72; last = v; });
  assert.ok(up >= 900, 'the short glitch lasts long enough to ease');
  assert.equal(last, 0);
  assert.ok(w.veil.state.washes.glitch.ch.dur >= 300, 'and went out over at least 300 ms');
  w.frames(2500);
  assert.equal(w.veil.state.washes.pink.ch.to, 0, 'the pink went out');
  assert.equal(w.veil.state.washes.pink.ch.dur, 700);

  w.veil.handle('clip', { id: 1, kind: 'image', url: '/__media/c.png', el: null, widthVw: 12, left: 50, top: 50, opacity: 0.95, durMs: 5000, origin: 'veil' });
  const tl = w.veil.world.pool.tiles.find((x) => x.active);
  assert.ok(tl.inMs >= 300 && tl.outMs >= 300);
  w.frames(100);
  assert.ok(tl.material.opacity < 0.5, 'the picture fades in');
  w.veil.handle('clipEnd', { id: 1 });
  const before = tl.material.opacity;
  w.frames(30);
  assert.ok(tl.material.opacity >= before * 0.5, 'a clip that ends early leaves from where it is, without a jump');

  w.veil.handle('word', { word: 'sink', durMs: 500, origin: 'pop' });
  const sub = w.payload.state.sub;
  assert.ok(sub && sub.word === 'sink' && sub.inMs >= 300 && sub.outMs >= 300, 'the word is the payload layer\'s world word, eased');
});

test('a second crossing during a live effect holds it longer instead of stacking a second copy', () => {
  const w = makeWorld();
  w.start();
  const pink = { cls: 'rh-fx-flash', opacity: 0.25, durMs: 5000, origin: 'veil' };
  w.veil.handle('wash', pink);
  w.frames(3000);
  const firstDeadline = w.veil.state.washes.pink.deadline;
  w.veil.handle('wash', pink);
  assert.ok(w.veil.state.washes.pink.deadline > firstDeadline + 2500, 'held longer');
  let dipped = false, prev = shellOpacity(w.veil, 'pink');
  w.frames(4000, () => { const v = shellOpacity(w.veil, 'pink'); if (v < prev - 1e-6) dipped = true; prev = v; });
  assert.equal(dipped, false, 'no dip at the second crossing');
  assert.ok(shellOpacity(w.veil, 'pink') > 0.24, 'still up 7 s after the first crossing');
  assert.equal(w.xr.head.children.filter((m) => m.name === 'xr-veil-pink').length, 1, 'one pink shell');

  // the spiral: the disc keeps its picture and is held longer
  const spiral = { cls: 'rh-fx-spiralvid', src: '/dtrh/assets/bubbles/effects/spirals/sp1.gif', video: false, opacity: 0.3, durMs: 5000, origin: 'veil' };
  w.veil.handle('overlay', spiral);
  w.frames(2000);
  const h = w.payload.state.holds.spiral;
  const src = h.src, d0 = h.deadline;
  w.veil.handle('overlay', { ...spiral, src: '/dtrh/assets/bubbles/effects/spirals/sp2.gif' });
  assert.equal(h.src, src, 'the same picture stays on the one disc');
  assert.ok(h.deadline > d0 + 1500, 'held longer');
  // a payload spiral that runs longer is never cut short by a veil
  w.payload.handle('hold', { kind: 'spiral', opacity: 0.7, durMs: 20000 });
  const long = h.deadline;
  w.veil.handle('overlay', spiral);
  assert.equal(h.deadline, long);

  // a flash: one tile, kept up longer
  const clip = { kind: 'image', url: '/__media/c.png', el: null, widthVw: 12, left: 40, top: 50, opacity: 0.95, durMs: 5000, origin: 'veil' };
  w.veil.handle('clip', { ...clip, id: 1 });
  w.frames(3000);
  w.veil.handle('clip', { ...clip, id: 2, url: '/__media/e.png' });
  assert.equal(w.veil.world.pool.tiles.filter((x) => x.active).length, 1, 'one picture');
  w.frames(3500);
  assert.equal(w.veil.world.pool.tiles.filter((x) => x.active).length, 1, 'still up past the first clip\'s 5 s');
  w.veil.handle('clipEnd', { id: 1 });
  w.frames(100);
  assert.ok(w.veil.world.pool.tiles.find((x) => x.active).material.opacity > 0.8, 'the first clip leaving does not take the held picture down');
});

/** A quaternion from YXZ Euler degrees (three.js order), as a plain object. */
function quatYXZ(pitchDeg, yawDeg, rollDeg = 0) {
  const h = Math.PI / 360;
  const c1 = Math.cos(pitchDeg * h), c2 = Math.cos(yawDeg * h), c3 = Math.cos(rollDeg * h);
  const s1 = Math.sin(pitchDeg * h), s2 = Math.sin(yawDeg * h), s3 = Math.sin(rollDeg * h);
  return { x: s1 * c2 * c3 + c1 * s2 * s3, y: c1 * s2 * c3 - s1 * c2 * s3, z: c1 * c2 * s3 - s1 * s2 * c3, w: c1 * c2 * c3 + s1 * s2 * s3 };
}

test('wave 10 lane Y: every spiral gate paints its disc, not only the first of a session, and shows where the player looks', () => {
  const w = makeWorld();
  w.start();
  const gate = () => w.veil.handle('overlay', { cls: 'rh-fx-spiralvid', kind: 'spiral', src: '/dtrh/assets/bubbles/effects/spiral.png', video: false, opacity: 0.3, durMs: 5000, origin: 'veil' });
  const disc = w.payload.world.discs.spiral;
  w.xr.head.quaternion = quatYXZ(0, 0);
  gate();
  w.frames(800);
  assert.ok(disc.mesh.visible, 'the first gate shows its spiral');
  w.frames(6000);   // the hold runs out and fades all the way: the payload layer gives the disc's weave back
  assert.equal(disc.state.mode, 'none');
  assert.equal(disc.mesh.visible, false);
  // the player now looks 40 degrees to the left: the next gate's spiral comes in centred there
  w.xr.head.quaternion = quatYXZ(0, 40);
  gate();
  w.frames(800);
  assert.ok(disc.mesh.visible && disc.material.opacity > 0.2, 'the second gate shows its spiral too (before wave 10 it stayed blank)');
  assert.equal(w.veil.stats.spiralsPainted, 2);
  assert.ok(Math.abs((w.payload.world.gaze.group.rotation.y * 180) / Math.PI - 40) < 0.01, 'centred on the gaze');
  // a gate during a live spiral keeps its weave: nothing swaps under the eyes
  const gen = disc.state.gen;
  gate();
  w.frames(100);
  assert.equal(disc.state.gen, gen);
  assert.equal(w.veil.stats.spiralsPainted, 2);

  // a gate's flash clip comes in where the player looks (40 left, 10 up) and, since wave 12, follows the gaze
  w.xr.head.quaternion = quatYXZ(10, 40);
  w.veil.handle('clip', { id: 21, kind: 'image', url: '/__media/c.png', el: null, widthVw: 11.9, left: 50, top: 50, opacity: 0.95, durMs: 5000, origin: 'veil' });
  w.frames(500);
  const tl = w.veil.world.pool.tiles.find((x) => x.active && x.id === 21);
  assert.ok(tl && tl.mesh.visible);
  const p = tl.mesh.position, g = w.veil.world.picGaze.group;
  const az = (Math.atan2(p.x, -p.z) * 180) / Math.PI, el = (Math.atan2(p.y, Math.hypot(p.x, p.z)) * 180) / Math.PI;
  assert.ok(Math.abs(az) < 0.5 && Math.abs(el) < 0.5, `at the centre of its anchor (az ${az.toFixed(1)}, el ${el.toFixed(1)})`);
  const gy = (g.rotation.y * 180) / Math.PI, gx = (g.rotation.x * 180) / Math.PI;
  assert.ok(Math.abs(gy - 40) < 0.5 && Math.abs(gx - 10) < 0.5, `and the anchor on the gaze (${gy.toFixed(1)}, ${gx.toFixed(1)})`);
  assert.equal(w.veil.stats.clipsAtGaze, 1);
  w.xr.head.quaternion = quatYXZ(0, 0);
  w.frames(300);
  const gy2 = (g.rotation.y * 180) / Math.PI;
  assert.ok(gy2 < 30 && gy2 > 1, `it comes after the head when the head turns away (${gy2.toFixed(1)})`);
});

test('a moving clip shows a still: the DOM element\'s own frame when it has one, else one frame of a muted copy that is let go', () => {
  const timers = [];
  const copies = [];
  const makeCopy = () => {
    const v = new FakeEl('video');
    v.readyState = 0; v.videoWidth = 0; v.videoHeight = 0;
    v.removeAttribute = (k) => { v.removed = k; };
    copies.push(v);
    return v;
  };
  const w = makeWorld({ setTimer: (fn) => { timers.push(fn); return timers.length; }, createVideo: makeCopy });
  w.start();
  const clip = (id, el, origin = 'pop') => ({ id, kind: 'loop', url: '/__media/a.mp4', el, widthVw: 12, left: 40, top: 50, opacity: 0.95, durMs: 5000, origin });
  // the DOM element already holds a frame
  const ready = new FakeEl('video'); ready.readyState = 2; ready.videoWidth = 640; ready.videoHeight = 360;
  w.veil.handle('clip', clip(1, ready));
  assert.equal(w.veil.stats.stillFromDom, 1);
  // the DOM element gets its first frame a moment later
  const late = new FakeEl('video'); late.readyState = 0; late.videoWidth = 0;
  w.veil.handle('clip', clip(2, late));
  assert.equal(w.veil.stats.stillFromDom, 1, 'waits for the element');
  late.readyState = 2; late.videoWidth = 640; late.videoHeight = 360;
  for (const f of late.listeners.loadeddata) f();
  assert.equal(w.veil.stats.stillFromDom, 2);
  // the DOM element never gets a frame: a muted copy loads one, then is unloaded
  const never = new FakeEl('video'); never.readyState = 0; never.videoWidth = 0;
  w.veil.handle('clip', clip(3, never));
  timers[timers.length - 1]();   // the DOM wait runs out
  assert.equal(copies.length, 1);
  const cp = copies[0];
  assert.equal(cp.muted, true);
  assert.equal(cp.crossOrigin, 'anonymous');
  cp.readyState = 2; cp.videoWidth = 640; cp.videoHeight = 360;
  for (const f of cp.listeners.loadeddata) f();
  assert.equal(w.veil.stats.stillFromCopy, 1);
  assert.equal(cp.removed, 'src', 'the copy is let go once its frame is drawn');
  assert.equal(w.veil.world.pool.tiles.filter((x) => x.active).length, 3);
});

test('the Surfacing ends every veil effect and frees the pictures; the session end frees everything', () => {
  const base = live();
  const w = makeWorld();
  const surfacing = { drain: 0, surfacing(out) { if (!this.drain) return null; out.drain = this.drain; out.melt = 0; return out; } };
  w.veil.setSurfacing(surfacing);
  w.start();
  w.veil.handle('wash', { cls: 'rh-fx-flash', opacity: 0.25, durMs: 5000, origin: 'veil' });
  w.veil.handle('wash', { cls: 'rh-fx-drain', durMs: 5000, origin: 'pop' });
  w.veil.handle('canvasGlitch', { durMs: 420, origin: 'veil' });
  w.veil.handle('clip', { id: 1, kind: 'image', url: '/__media/c.png', el: null, widthVw: 12, left: 40, top: 50, opacity: 0.95, durMs: 5000, origin: 'veil' });
  w.frames(600);
  assert.ok(shellOpacity(w.veil, 'pink') > 0.2);
  surfacing.drain = 0.5;
  w.frames(300);
  assert.ok(shellOpacity(w.veil, 'pink') < 0.25 * 0.6, 'the layer eases out under the white');
  surfacing.drain = 1;
  w.frames(1200);
  for (const k of ['pink', 'drain', 'glitch']) {
    assert.equal(w.veil.state.washes[k].ch.to, 0, `${k} ended`);
    assert.equal(w.veil.world.shells[k].mesh.visible, false);
  }
  assert.equal(w.veil.world.pool.tiles.filter((x) => x.active).length, 0, 'the picture faded and went back');
  w.frames(VEIL_TIMING.poolIdleMs + 500);
  assert.equal(w.veil.world.pool.tiles.length, 0, 'and its texture was freed');
  assert.equal(w.veil.stats.surfacings, 1);

  w.veil.unmount();
  w.payload.unmount();
  w.xr.emit('end');
  assert.deepEqual(live(), base, 'every texture, material and geometry freed at the session end');
});

test('installXrVeil follows the live field, mounts on start, draws on frame and frees everything on end', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout', 'setInterval'] });
  const base = live();
  const c = clock();
  const xr = fakeXr();
  const inst = installXrVeil({ THREE, xr, payload: null, now: c.now, loadImage, createCanvas: stubCanvas, motion: () => 'full', accent: '#ff69b4',
    onPfx: null, setTimer: () => 0, clearTimer: () => {} });
  const { field } = makeField(null);
  xr.emit('start');
  assert.ok(inst.presenter.mounted);
  field.triggerVeil('pinkfilter', true);
  for (let i = 0; i < 60; i++) { c.step(1000 / 72); xr.emit('frame', 1 / 72); }
  assert.ok(shellOpacity(inst.presenter, 'pink') > 0.2, 'a real crossing reaches the world through the seam');
  xr.emit('end');
  assert.equal(inst.presenter.mounted, false);
  assert.equal(xr.subs.frame.size, 0, 'no frame listener left');
  inst.dispose();
  field.dispose();
  assert.deepEqual(live(), base);
});

test('inside the desktop app the headset veil code is never imported: bubbles.js loads it only on the web page', () => {
  const src = read('engine/bubbles.js');
  assert.match(src, /import \{ isHosted, hostMode \} from '\.\.\/bridge\.js';/);
  assert.match(src, /if \(isHosted \|\| hostMode !== 'web' \|\| headsetVeilLoad\) return;/);
  assert.match(src, /import\('\.\.\/game\/xrVeil\.js'\)/);
  assert.doesNotMatch(src, /^import .*(xrVeil|engine\/xr|\/xr\/)/m, 'no static import of headset code');
  for (const rel of ['engine/scene.js', 'boot.js', 'game/chaosRun.js', 'game/payloadFx.js']) {
    assert.doesNotMatch(read(rel), /xrVeil/, `${rel} does not reach the veil module`);
  }
});

// ---- wave 12: the ghosts (an admin: "occasional popping bubbles in rapid succession left un popable ghosts") ----
test('while the headset presents, unseen flash clips take no DOM presses, so a ray press reaches the world behind them', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout', 'setInterval'] });
  let seam = null;
  const offFx = onBubblesFx((f) => { seam = f; });
  const { field, fxLayer } = makeField(fakeMedia());
  const clips = () => fxLayer.children.filter((e) => e.className === 'rh-fx-flashclip');
  // the flat page: a clip takes presses (its own style says nothing, the stylesheet's pointer-events: auto holds)
  field.flashBurst(2);
  t.mock.timers.tick(200);
  await settle();
  assert.equal(clips().length, 2);
  assert.equal(seam.clipPresses, true);
  for (const v of clips()) assert.ok(!v.style.pointerEvents, 'untouched with no headset');
  // the headset presents: the veil layer mounts and turns clip presses off, for the live clips and the new ones
  const w = makeWorld();
  w.veil.setSource(seam);
  w.start();
  assert.equal(seam.clipPresses, false);
  for (const v of clips()) assert.equal(v.style.pointerEvents, 'none', 'a live clip stops taking presses');
  field.flashBurst(1);
  t.mock.timers.tick(200);
  await settle();
  assert.equal(clips().length, 3);
  for (const v of clips()) assert.equal(v.style.pointerEvents, 'none', 'and so does a clip born while presenting');
  // the session ends: presses come back
  w.xr.emit('end'); w.veil.unmount(); w.payload.unmount();
  assert.equal(seam.clipPresses, true);
  for (const v of clips()) assert.equal(v.style.pointerEvents, '');
  w.veil.setSource(null);
  field.dispose();
  offFx();
});

test('an effect node that leaves on animationend has a timer behind it, since an immersive session never ends its animation', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout', 'setInterval'] });
  const { field, fxLayer } = makeField(null);
  field.triggerVeil('glitch', true);   // the glitch lines: an animationend-only wash before wave 12
  field.triggerVeil('pinkfilter', true);
  const before = fxLayer.children.length;
  assert.ok(before > 0);
  t.mock.timers.tick(6000);            // no animationend ever fires in this fake DOM, as in the headset
  assert.equal(fxLayer.children.filter((e) => e.className && e.className.startsWith('rh-fx ')).length, 0, 'every wash is gone');
  const src = read('engine/bubbles.js');
  const bare = src.split('\n').filter((l) => l.includes("addEventListener('animationend'") && l.includes('.remove()'));
  assert.deepEqual(bare, [], 'no node is removed by animationend alone');
  field.dispose();
});
