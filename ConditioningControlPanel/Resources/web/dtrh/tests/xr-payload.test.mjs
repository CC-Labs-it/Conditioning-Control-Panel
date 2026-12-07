import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* The payload layer in the headset (VR wave 3, lane F): game/xrPayload.js shows the DOM payload layer's effects
 * through the observer seam in game/payloadFx.js, as washes on xr.head, spiral discs and picture and word quads in
 * xr.rigLocked. Proven with the real payloadFx over a small fake DOM, a fake xr, a fake THREE, a stub canvas and a
 * fake Loom field; nothing here can say how any of it looks or feels inside a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..');   // .../Resources/web, which the page serves as /
// the game imports a few absolute '/dtrh/...' paths (settings.js -> the bubble manifest); map them onto the tree
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});

// ---- a small fake DOM, enough for payloadFx (no webview host and no host=web: the headset module never loads) ----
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
    const style = { opacity: '', setProperty(k, v) { props[k] = String(v); }, removeProperty(k) { delete props[k]; }, getPropertyValue(k) { return props[k] || ''; } };
    this.style = style;
  }
  get offsetWidth() { return 0; }
  appendChild(c) { c.parentNode = this; this.children.push(c); return c; }
  append(...c) { c.forEach((x) => this.appendChild(x)); }
  remove() { if (this.parentNode) this.parentNode.children = this.parentNode.children.filter((x) => x !== this); this.parentNode = null; }
  setAttribute(k, v) { this.attrs[k] = v; }
  removeAttribute(k) { delete this.attrs[k]; }
  addEventListener(t, f) { (this.listeners[t] ||= []).push(f); }
  removeEventListener() {}
  querySelector() { return null; }
  play() { return Promise.resolve(); }
  pause() {}
  load() {}
}
const fakeWindow = new EventTarget();
Object.assign(fakeWindow, { innerWidth: 1280, innerHeight: 720 });
globalThis.window = fakeWindow;
globalThis.document = {
  createElement: (t) => new FakeEl(t), documentElement: new FakeEl('html'), body: new FakeEl('body'),
  addEventListener() {}, querySelectorAll: () => [],
};
globalThis.requestAnimationFrame = () => 0;
globalThis.cancelAnimationFrame = () => {};

const { createPayloadFx, onPayloadFx } = await import('../game/payloadFx.js');
const { S } = await import('../engine/settings.js');
const { createXrPayload, installXrPayload, LAYOUT, TIMING, ORDER } = await import('../game/xrPayload.js');
const kit = await import('../engine/xr/ui/index.js');
const fx = await import('../engine/xr/fx/index.js');

// ---- fake THREE that counts what it makes and what it frees ----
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
/** A fake of the engine/xr/session.js contract. */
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
/** A clock the presenter reads; tests move it by hand. */
function clock(start = 1000) { const c = { t: start, now: () => c.t, step(ms) { c.t += ms; } }; return c; }
/** Pictures: 'bad...' urls fail, everything else decodes at 800 x 600, synchronously. */
const pictures = { asked: [] };
function loadImage(url, done) { pictures.asked.push(url); done(String(url).startsWith('bad') ? null : { naturalWidth: 800, naturalHeight: 600, width: 800, height: 600 }); }
const field = { renders: 0 };
const fieldFactory = (canvas) => ({ canvas, gl: null, render() { field.renders++; } });
const WEAVE = { loom: true, params: { schema: 2, speed: 5, pulse: { amp: 0.2, cycles: 4 }, centerpiece: { kind: 'mantra', text: 'sink', flashCycles: 4 } }, id: 'loom:1', href: '/dtrh/assets/bubbles/effects/spirals/sp6.gif' };

function makePresenter(extra = {}) {
  const c = clock();
  const xr = fakeXr();
  const p = createXrPayload({ THREE, kit, xr, now: c.now, loadImage, createCanvas: stubCanvas, fieldFactory, motion: () => 'full', accent: '#ff69b4', ...extra });
  return { p, xr, c };
}
/** Run frames for `ms` at 72 Hz on the shared clock. */
function run(p, c, ms, hz = 72) { const dt = 1000 / hz; for (let t = 0; t < ms; t += dt) { c.step(dt); p.tick(dt / 1000); } }

// ---- the seam in payloadFx.js ----
function fakeMedia() {
  let n = 0;
  return {
    hasDomMedia: () => true,
    drawDom: (kind) => ({ name: kind === 'video' ? 'clip.mp4' : `pic${++n}.png`, acquire: async () => ({ url: kind === 'video' ? 'https://ccp.assets/clip.mp4' : `https://ccp.assets/pic${n}.png` }) }),
  };
}

test('the DOM payload layer tells its watchers each effect it starts and ends, and still renders it', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  S.runPinnedSpiral = true;
  const hud = new FakeEl('div');
  const pfx = createPayloadFx({ hud, fx: { pulseFlash() {} }, media: fakeMedia(), flashBurst: null });
  const heard = [];
  const off = pfx.observe((type, data) => heard.push([type, data]));
  const types = () => heard.map(([x]) => x);
  const settle = async () => { for (let i = 0; i < 6; i++) await Promise.resolve(); };

  pfx.applyPayload({ strength: 100, payload: { kind: 'overlay', overlay: 'spiral' } });
  const hold = heard.find(([x, d]) => x === 'hold' && d.kind === 'spiral')[1];
  assert.equal(hold.opacity, 0.7, 'the same opacity the DOM layer was given');
  assert.equal(hold.durMs, 4500);
  const paint = heard.find(([x, d]) => x === 'paint' && d.kind === 'spiral')[1];
  assert.equal(typeof paint.src, 'string', 'the very spiral loomSpirals picked for the DOM');
  const layer = hud.children[0].children.find((e) => e.className.includes('sf-pfx-spiral'));
  assert.equal(layer.style.opacity, '0.7', 'the DOM hold still shows');
  t.mock.timers.tick(4500);
  assert.ok(heard.some(([x, d]) => x === 'holdEnd' && d.kind === 'spiral'));
  assert.equal(layer.style.opacity, '0', 'and still fades the same way');

  pfx.applyPayload({ strength: 0, payload: { kind: 'overlay', overlay: 'pink_filter' } });
  assert.ok(heard.some(([x, d]) => x === 'hold' && d.kind === 'pink' && d.opacity === 0.25));
  t.mock.timers.tick(1500);
  assert.ok(heard.some(([x, d]) => x === 'holdEnd' && d.kind === 'pink'));

  pfx.applyPayload({ strength: 50, payload: { kind: 'melt' } });
  assert.ok(heard.some(([x, d]) => x === 'hold' && d.kind === 'pink' && d.melt === true && d.rampMs === d.durMs));
  t.mock.timers.tick(4000);

  pfx.applyPayload({ strength: 50, payload: { kind: 'glitch' } });
  await settle();
  assert.ok(types().includes('glitch'));
  assert.ok(heard.some(([x, d]) => x === 'paint' && d.kind === 'braindrain' && /pic\d\.png$/.test(d.src)), 'the drain picture the DOM drew');
  t.mock.timers.tick(9000);
  assert.ok(types().includes('glitchEnd'));
  assert.ok(heard.some(([x, d]) => x === 'holdEnd' && d.kind === 'braindrain'));

  pfx.applyPayload({ strength: 50, payload: { kind: 'blackout' } });
  assert.ok(heard.some(([x, d]) => x === 'hold' && d.kind === 'blackout' && d.cut));
  t.mock.timers.tick(1200);
  assert.ok(heard.some(([x, d]) => x === 'holdEnd' && d.kind === 'blackout'));

  pfx.applyPayload({ strength: 0, payload: { kind: 'flash' } });
  await settle();
  const fi = heard.find(([x]) => x === 'flashImage');
  assert.ok(fi && fi[1].url && fi[1].left >= 14 && fi[1].left <= 86 && fi[1].top >= 16, 'the flash picture and where the DOM put it');

  pfx.applyPayload({ strength: 50, payload: { kind: 'bambiFreeze' } });
  assert.ok(heard.some(([x, d]) => x === 'freeze' && d.text === 'FREEZE' && d.lacquer === false));
  pfx.applyPayload({ strength: 50, payload: { kind: 'bouncingText' } });
  const b = heard.find(([x]) => x === 'bounce')[1];
  assert.ok(b.text && b.durMs === 8000);
  pfx.applyPayload({ strength: 50, payload: { kind: 'gifCascade' } });
  assert.ok(types().includes('cascade'));
  pfx.applyPayload({ strength: 50, payload: { kind: 'video' } });
  await settle();
  const v = heard.find(([x]) => x === 'video');
  assert.ok(v && v[1].url.endsWith('clip.mp4') && v[1].holdMs === pfx.videoHoldSec() * 1000);
  assert.equal(pfx.snapshot().video.url, v[1].url, 'a late watcher can catch up on the card');
  pfx.cancelHeavy();
  assert.ok(types().includes('videoEnd'));
  assert.ok(types().includes('cascadeEnd'));

  pfx.showPinnedSpiral();
  assert.ok(heard.some(([x, d]) => x === 'pinned' && d.on === true && d.src));
  pfx.hidePinnedSpiral();
  assert.ok(heard.some(([x, d]) => x === 'pinned' && d.on === false));

  off();
  const n = heard.length;
  pfx.applyPayload({ strength: 50, payload: { kind: 'overlay', overlay: 'pink_filter' } });
  assert.equal(heard.length, n, 'unsubscribed');
  pfx.observe(() => { throw new Error('a broken watcher'); });
  assert.doesNotThrow(() => pfx.applyPayload({ strength: 50, payload: { kind: 'overlay', overlay: 'pink_filter' } }));
  pfx.dispose();
  S.runPinnedSpiral = false;
});

test('onPayloadFx hands over the live layer and null once it is disposed; the Surfacing reads off the hud', () => {
  const seen = [];
  const off = onPayloadFx((p) => seen.push(p));
  const hud = new FakeEl('div');
  const pfx = createPayloadFx({ hud, fx: {}, media: null, flashBurst: null });
  assert.equal(seen.at(-1), pfx);
  assert.equal(pfx.surfacing(), null, 'no Surfacing yet');
  hud.classList.add('cf-surfacing');
  hud.style.setProperty('--surf-melt', '0.400');
  hud.style.setProperty('--surf-drain', '0.250');
  const out = {};
  assert.equal(pfx.surfacing(out), out, 'fills the object it is given');
  assert.deepEqual(out, { melt: 0.4, drain: 0.25 });
  pfx.dispose();
  assert.equal(seen.at(-1), null);
  off();
});

test('a flash burst through the engine tells the headset its size, and the headset draws through the same door', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  let bursts = 0;
  const pfx = createPayloadFx({ hud: new FakeEl('div'), fx: {}, media: fakeMedia(), flashBurst: () => bursts++ });
  const { p, xr, c } = makePresenter({ source: pfx });
  xr.emit('start');
  p.mount();
  pfx.applyPayload({ strength: 100, payload: { kind: 'flash' } });
  assert.equal(bursts, 1, 'the DOM burst still fires');
  for (let i = 0; i < 10; i++) await Promise.resolve();
  const urls = pictures.asked.filter((u) => /ccp\.assets\/pic/.test(u));
  assert.equal(urls.length, 3, 'three pictures for a full-strength burst, drawn from the layer\'s own DOM-safe door');
  run(p, c, 3000);
  assert.ok(p.stats.tilesShown >= 3);
  p.unmount();
  pfx.dispose();
});

// ---- the presenter ----
test('every wash and hold eases in over at least 300 ms and out again', () => {
  const { p, c } = makePresenter();
  p.mount();
  const W = p.world;
  const opacityOf = {
    pink: () => W.shells.pink.uniforms.uOpacity.value,
    braindrain: () => W.shells.braindrain.uniforms.uOpacity.value,
    blackout: () => W.shells.blackout.uniforms.uOpacity.value,
    spiral: () => W.discs.spiral.material.opacity,
  };
  for (const kind of Object.keys(opacityOf)) {
    p.handle('hold', { kind, opacity: kind === 'blackout' ? 1 : 0.7, durMs: 3000, cut: kind === 'blackout' });
    if (kind === 'spiral') p.handle('paint', { kind, src: WEAVE });
    const target = opacityOf[kind] && (kind === 'blackout' ? 1 : 0.7 * (kind === 'spiral' ? 0.85 : 1));
    let reached = null;
    for (let ms = 0; ms <= 1200; ms++) {
      c.step(1); p.tick(0.001);
      if (reached == null && opacityOf[kind]() >= target * 0.99) reached = ms;
    }
    assert.ok(reached != null && reached >= 300, `${kind} reached full strength at ${reached} ms`);
    // and out: the DOM's hold ends, the headset fades over its release, never snapping to 0
    run(p, c, 1800, 1000);
    p.handle('holdEnd', { kind });
    c.step(50); p.tick(0.05);
    assert.ok(opacityOf[kind]() > 0.05, `${kind} is still fading 50 ms after its end`);
    run(p, c, 1200, 100);
    assert.equal(opacityOf[kind](), 0, `${kind} is gone after its release`);
  }
  // the glitch's colour split rises at the floor and drifts slower than three times a second
  p.handle('hold', { kind: 'braindrain', opacity: 0.5, durMs: 3000 });
  p.handle('glitch', { ms: 2500 });
  c.step(200); p.tick(0.2);
  assert.ok(W.shells.braindrain.uniforms.uSplit.value < 0.99);
  assert.ok(TIMING.glitchDriftMs >= 1000 / 3 && TIMING.dripMs >= 1000 / 3);
  assert.ok(TIMING.blackoutInMs >= 300, 'the blackout is a fade, not a cut');
  p.unmount();
});

test('words and pictures come in at the comfort floor; a 400 ms subliminal blip is held to at least 900 ms', () => {
  const { p, c } = makePresenter();
  p.mount();
  p.handle('subliminal', { durMs: 400, url: null, word: 'sink' });
  const panel = p.world.words.sub.panel;
  c.step(100); p.tick(0.1);
  assert.ok(panel.opacity < 0.5, 'not at full strength 100 ms in');
  c.step(300); p.tick(0.3);
  assert.ok(panel.opacity > 0.8);
  run(p, c, 700, 100);
  assert.equal(p.world.words.sub, null, 'the word panel is freed once the blip is over');
  p.handle('flashImage', { url: 'https://ccp.assets/a.png', durMs: 900, left: 30, top: 40, rot: 4 });
  const tile = p.world.pool.tiles[0];
  assert.ok(tile.active);
  c.step(150); p.tick(0.15);
  assert.ok(tile.material.opacity < 0.7, 'a flash picture eases in');
  assert.ok(tile.mesh.position.z < 0 && Math.hypot(tile.mesh.position.x, tile.mesh.position.y, tile.mesh.position.z) >= 1.5, 'ahead, at least 1.5 m out');
  assert.ok(tile.mesh.position.x < 0, 'left of centre, as the DOM put it at 30vw');
  p.handle('freeze', { text: 'FREEZE', lacquer: false, outAtMs: 1200, endMs: 1700 });
  c.step(100); p.tick(0.1);
  assert.ok(p.world.shells.frost.uniforms.uOpacity.value < 0.5, 'the frost is not a flash');
  p.unmount();
});

test('a picture that fails to load is skipped quietly and the next one still shows', () => {
  const { p, c } = makePresenter();
  p.mount();
  p.handle('flashImage', { url: 'bad://cdn/no-cors.jpg', durMs: 1200, left: 50, top: 50, rot: 0 });
  assert.equal(p.world.pool.activeCount, 0);
  assert.equal(p.stats.loadsFailed, 1);
  p.handle('cascadeImage', { id: 1, url: 'https://ccp.assets/b.png', left: 40, fallS: 3 });
  assert.equal(p.world.pool.activeCount, 1);
  run(p, c, 400);
  const tile = p.world.pool.tiles.find((x) => x.active);
  const el0 = tile.mesh.position.y;
  run(p, c, 1500);
  assert.ok(tile.mesh.position.y < el0, 'a cascade picture slides down the view');
  p.handle('hold', { kind: 'braindrain', opacity: 0.5, durMs: 2000 });
  assert.doesNotThrow(() => p.handle('paint', { kind: 'braindrain', src: 'bad://cdn/x.jpg' }));
  assert.equal(p.world.shells.braindrain.uniforms.uMapOn.value, 0, 'a failed wash picture leaves the dark wash alone');
  p.handle('video', { url: 'https://ccp.assets/clip.mp4', holdMs: 15000 });
  assert.ok(p.world.video, 'one video tile');
  p.unmount();
});

test('the spirals are the game\'s own Loom weave, made comfortable, on discs down the tube', () => {
  const q = fx.comfortParams(WEAVE.params);
  const loopS = 720 / 1000;   // speed 5: 36 frames x 2 cs
  assert.ok(q.pulse.cycles / loopS <= 3 && q.centerpiece.flashCycles / loopS <= 3, 'no pulse or flash faster than 3 Hz');
  assert.equal(WEAVE.params.pulse.cycles, 4, 'the book\'s own params are never mutated');
  const { p, c, xr } = makePresenter();
  p.handle('hold', { kind: 'spiral', opacity: 0.6, durMs: 3000 });
  p.handle('paint', { kind: 'spiral', src: WEAVE });
  p.handle('pinned', { on: true, src: WEAVE });
  p.mount();   // the session starts mid-effect: both come in as they stand
  const { spiral, pinned } = p.world.discs;
  assert.equal(spiral.state.mode, 'weave');
  assert.equal(spiral.mesh.parent, p.world.gaze.group, 'wave 10: on the gaze anchor');
  assert.equal(p.world.gaze.group.parent, xr.rigLocked);
  assert.ok(spiral.mesh.position.z <= -0.9 && pinned.mesh.position.z < spiral.mesh.position.z, 'ahead of the gaze, the pinned one behind');
  const across = (2 * Math.atan(spiral.mesh.scale.x / 2 / -spiral.mesh.position.z) * 180) / Math.PI;
  assert.ok(Math.abs(across - LAYOUT.spiral.sizeDeg) < 0.5, `the hold disc spans the placement's ${LAYOUT.spiral.sizeDeg} degrees (${across.toFixed(1)})`);
  assert.ok(pinned.mesh.scale.x / -pinned.mesh.position.z < spiral.mesh.scale.x / -spiral.mesh.position.z, 'the pinned disc is smaller');
  const r0 = field.renders;
  run(p, c, 1000, 90);
  const per = field.renders - r0;
  assert.ok(per > 20 && per <= 2 * 31, `the weave redraws at most ~30 times a second per disc (${per} in a second for two)`);
  run(p, c, 1200, 90);
  assert.ok(pinned.material.opacity <= LAYOUT.pinned.opacity + 1e-9 && pinned.material.opacity > 0.3, 'the pinned spiral is dimmer');
  p.handle('pinned', { on: false });
  run(p, c, 4000, 30);
  assert.equal(pinned.texture, null, 'a faded spiral frees its texture');
  assert.equal(spiral.texture, null);
  p.unmount();
});

test('a url spiral (no Loom book) is woven from Loom params too (wave 9b), and holds one still frame under motion off', () => {
  const { p, c } = makePresenter();
  p.mount();
  const asked = pictures.asked.length;
  p.handle('hold', { kind: 'spiral', opacity: 0.7, durMs: 5000 });
  p.handle('paint', { kind: 'spiral', src: '/dtrh/assets/bubbles/effects/spirals/sp6.gif' });
  run(p, c, 1000);
  assert.equal(p.world.discs.spiral.state.mode, 'weave', 'never a picture');
  assert.equal(pictures.asked.length, asked, 'the gif is never loaded');
  assert.equal(p.world.discs.spiral.mesh.rotation.z, 0, 'the weave spins itself; the disc does not turn');
  p.unmount();
  const still = makePresenter({ motion: () => 'off' });
  still.p.mount();
  still.p.handle('hold', { kind: 'spiral', opacity: 0.7, durMs: 5000 });
  still.p.handle('paint', { kind: 'spiral', src: '/dtrh/assets/bubbles/effects/spirals/sp6.gif' });
  const r0 = field.renders;
  run(still.p, still.c, 1000);
  assert.ok(field.renders - r0 <= 1, 'one still frame under motion off');
  still.p.unmount();
});

test('the Surfacing eases the whole layer out', () => {
  const src = { observe: () => () => {}, snapshot: () => null, surfacing(out) { out.melt = 1; out.drain = this.drain; return out; }, drain: 0 };
  const { p, c } = makePresenter({ source: src });
  p.mount();
  p.handle('hold', { kind: 'pink', opacity: 0.6, durMs: 9000 });
  run(p, c, 1000);
  const full = p.world.shells.pink.uniforms.uOpacity.value;
  src.drain = 1;
  run(p, c, 400);
  assert.ok(p.world.shells.pink.uniforms.uOpacity.value < full * 0.2);
  p.unmount();
});

test('detach frees every texture, material and geometry, and a session that starts again picks the effects up', () => {
  const before = live();
  const { p, c, xr } = makePresenter();
  const inst = installXrPayload({ THREE, kit, xr, onFx: (fn) => { fn(null); return () => {}; }, now: c.now, loadImage, createCanvas: stubCanvas, fieldFactory, motion: () => 'full' });
  assert.ok(inst && inst.presenter);
  xr.emit('start');
  const q = inst.presenter;
  assert.ok(q.mounted);
  q.handle('hold', { kind: 'spiral', opacity: 0.6, durMs: 20000 });
  q.handle('paint', { kind: 'spiral', src: WEAVE });
  q.handle('hold', { kind: 'braindrain', opacity: 0.5, durMs: 20000 });
  q.handle('paint', { kind: 'braindrain', src: 'https://ccp.assets/a.png' });
  q.handle('pinned', { on: true, src: WEAVE });
  q.handle('flashImage', { url: 'https://ccp.assets/a.png', durMs: 1200, left: 50, top: 50, rot: 0 });
  q.handle('subliminal', { durMs: 400, word: 'deeper' });
  q.handle('freeze', { text: 'FREEZE', outAtMs: 1200, endMs: 1700 });
  q.handle('bounce', { id: 1, text: 'DROP', x: 10, y: 10, vx: 14, vy: 12, durMs: 8000 });
  q.handle('video', { url: 'https://ccp.assets/clip.mp4', holdMs: 15000 });
  for (let i = 0; i < 30; i++) { c.step(14); xr.emit('frame', 0.014); }
  assert.ok(live().texture > before.texture);
  xr.emit('end');   // the session ends mid-effect
  assert.equal(q.mounted, false);
  assert.deepEqual(live(), before, 'nothing the headset made is left behind');
  assert.equal(xr.head.children.length, 0, 'no shell left on the head');
  assert.equal(xr.rigLocked.children.length, 0, 'no quad left in the rig');
  assert.equal(xr.subs.frame.size, 0, 'no frame listener left');
  // the DOM layer is still running: a new session shows the long effects as they stand
  c.step(2000);
  xr.emit('start');
  assert.ok(q.world.discs.spiral.state.mode === 'weave' && q.world.discs.pinned.state.mode === 'weave');
  assert.ok(q.world.video, 'the video card comes back');
  for (let i = 0; i < 40; i++) { c.step(14); xr.emit('frame', 0.014); }
  assert.ok(q.world.discs.spiral.material.opacity > 0.3);
  inst.dispose();
  assert.deepEqual(live(), before);
  void p;
});

/** A quaternion from YXZ Euler degrees (three.js order), as a plain object the gaze anchor reads. */
function quatYXZ(pitchDeg, yawDeg, rollDeg = 0) {
  const h = Math.PI / 360;
  const c1 = Math.cos(pitchDeg * h), c2 = Math.cos(yawDeg * h), c3 = Math.cos(rollDeg * h);
  const s1 = Math.sin(pitchDeg * h), s2 = Math.sin(yawDeg * h), s3 = Math.sin(rollDeg * h);
  return { x: s1 * c2 * c3 + c1 * s2 * s3, y: c1 * s2 * c3 - s1 * c2 * s3, z: c1 * c2 * s3 - s1 * s2 * c3, w: c1 * c2 * c3 + s1 * s2 * s3 };
}
const deg = (r) => (r * 180) / Math.PI;

test('wave 10 lane Y: the spirals follow the gaze with a soft lag and no roll; ?off=spiralfollow keeps the rig lock', async () => {
  const sw = await import('../engine/xr/switches.js');
  sw._reset('');
  const { p, c, xr } = makePresenter();
  xr.head.quaternion = quatYXZ(0, 40);   // the player looks 40 degrees to the left
  xr.head.position.set(0.05, 0.02, -0.01);
  p.mount();
  const g = p.world.gaze;
  assert.equal(p.world.discs.spiral.mesh.parent, g.group);
  assert.equal(p.world.discs.pinned.mesh.parent, g.group, 'the pinned spiral hangs on the same anchor');
  run(p, c, 100);
  assert.ok(Math.abs(deg(g.group.rotation.y) - 40) < 0.01, 'while nothing shows the anchor sits on the gaze at once');
  // a gate's spiral (the veil starts the same hold) comes in centred where the player looks
  p.handle('hold', { kind: 'spiral', opacity: 0.8, durMs: 6000 });
  p.handle('paint', { kind: 'spiral', src: WEAVE });
  run(p, c, 600);
  assert.ok(p.world.discs.spiral.mesh.visible && p.world.discs.spiral.material.opacity > 0.3);
  assert.ok(Math.abs(deg(g.group.rotation.y) - 40) < 0.01, 'it came in on the gaze');
  // the head turns back to dead ahead, looks up 10 degrees and rolls 20: the spiral comes after it softly, never rolled
  xr.head.quaternion = quatYXZ(10, 0, 20);
  run(p, c, 1000 / 72 + 1);
  assert.ok(deg(g.group.rotation.y) > 37, `one frame later it has barely moved (${deg(g.group.rotation.y).toFixed(1)})`);
  let maxRoll = 0;
  const dt = 1000 / 72;
  for (let t = 0; t < 330; t += dt) { c.step(dt); p.tick(dt / 1000); maxRoll = Math.max(maxRoll, Math.abs(g.group.rotation.z)); }
  const at330 = deg(g.group.rotation.y);
  assert.ok(at330 > 10 && at330 < 22, `about 59 % made up after a third of a second (${at330.toFixed(1)} degrees left of 40)`);
  for (let t = 0; t < 1500; t += dt) { c.step(dt); p.tick(dt / 1000); maxRoll = Math.max(maxRoll, Math.abs(g.group.rotation.z)); }
  assert.ok(Math.abs(deg(g.group.rotation.y)) < 0.3 && Math.abs(deg(g.group.rotation.x) - 10) < 0.3, 'then it settles on the gaze');
  assert.equal(maxRoll, 0, 'never a roll');
  assert.equal(g.group.rotation.order, 'YXZ');
  assert.deepEqual([g.group.position.x, g.group.position.y, g.group.position.z], [0.05, 0.02, -0.01], 'it hangs at the head');
  assert.ok(p.world.discs.spiral.mesh.position.z <= -0.9, 'the disc stays at the placement distance in front of the gaze');
  p.unmount();
  assert.equal(xr.rigLocked.children.length, 0, 'the anchor leaves with the session');

  sw._reset('?off=spiralfollow');
  const b = makePresenter();
  b.xr.head.quaternion = quatYXZ(0, 40);
  b.p.mount();
  assert.equal(b.p.world.gaze, null);
  assert.equal(b.p.world.discs.spiral.mesh.parent, b.xr.rigLocked, '?off=spiralfollow: the rig lock straight down the tube');
  b.p.unmount();
  sw._reset('');
});

test('the layout keeps every quad 0.6 m out or more and under the HUD', () => {
  for (const k of ['flash', 'cascade', 'sub', 'freeze', 'bounce', 'video']) {
    assert.ok(LAYOUT[k].distanceM >= 1.5 && LAYOUT[k].distanceM <= 2.5, `${k} at ${LAYOUT[k].distanceM} m`);
  }
  for (const k of Object.keys(ORDER)) assert.ok(ORDER[k] < 20, `${k} draws under the HUD panels`);
  const o = new Object3D();
  fx.placeFacing(o, 0, 0, 0.2);
  assert.ok(Math.abs(o.position.z + 0.6) < 1e-9, 'never nearer than 0.6 m');
  assert.equal(fx.rise(0), 300);
  assert.equal(fx.rise(120), 300, 'a 120 ms cut becomes a 300 ms rise');
  assert.equal(fx.rise(450), 450);
});

// ---- wave 12: the whisper bubble whispers ----
test('a whisper bubble whispers a word in the headset, never a held picture; the flat page keeps its blip', async (t) => {
  // the cause: payloadFx.subliminal hands a picture half the time (url, no word); the headset held it as a flash
  const { p } = makePresenter({ whisperWord: () => 'melt' });
  p.mount();
  const tilesBefore = p.world.pool.tiles.filter((x) => x.active).length;
  pictures.asked.length = 0;
  p.handle('subliminal', { durMs: 400, url: 'https://ccp.assets/sub.png', word: null });
  assert.ok(p.world.words.sub, 'a word panel, the whisper');
  assert.equal(p.state.sub.word, 'melt', 'the word from the pack pool');
  assert.equal(pictures.asked.length, 0, 'no picture asked for');
  assert.equal(p.world.pool.tiles.filter((x) => x.active).length, tilesBefore, 'no picture tile');
  p.unmount();
  // the comparison switch brings the old picture back
  const { p: q } = makePresenter({ whisperWord: () => 'melt', whisperWords: false });
  q.mount();
  q.handle('subliminal', { durMs: 400, url: 'https://ccp.assets/sub.png', word: null });
  assert.equal(q.world.words.sub, null);
  assert.ok(q.world.pool.tiles.some((x) => x.active), 'the picture tile, as before');
  q.unmount();
  // the flat page still blips its picture half the time: the export changed nothing there
  const { packWord } = await import('../game/payloadFx.js');
  assert.equal(typeof packWord(), 'string');
});

// ---- wave 12: the pictures follow the gaze ----
test('flash pictures and the whisper come in where the player looks and follow the gaze, eased slower under reduced motion', async () => {
  const sw = await import('../engine/xr/switches.js');
  const { PIC_GAZE } = await import('../engine/xr/fx/spiral.js');
  sw._reset('');
  const source = { pickImage: async () => 'https://ccp.assets/flash.png' };
  const { p, c, xr } = makePresenter({ source });
  xr.head.quaternion = quatYXZ(0, 60);   // looking 60 degrees to the left, far off the tube's straight ahead
  p.mount();
  const g = p.world.picGaze;
  assert.ok(g, 'a gaze anchor of their own');
  run(p, c, 100);
  p.handle('flash', { burst: true, amount: 3, durMs: 1400 });
  for (let i = 0; i < 6; i++) await Promise.resolve();
  run(p, c, 300);
  const on = p.world.pool.tiles.filter((x) => x.active);
  assert.ok(on.length >= 1);
  for (const tl of on) {
    assert.equal(tl.mesh.parent, g.group, 'the picture hangs on the gaze anchor');
    assert.ok(Math.abs(tl.az) <= PIC_GAZE.maxOffDeg + 1e-9 && Math.abs(tl.el0) <= PIC_GAZE.maxOffDeg + 1e-9, 'drawn in round the centre of the view');
    assert.ok(tl.dist >= PIC_GAZE.minDistM);
    const wDeg = 2 * deg(Math.atan(Math.max(tl.w, tl.h) / 2 / tl.dist));
    assert.ok(wDeg <= PIC_GAZE.maxDeg + 1e-6, `never fills the view (${wDeg.toFixed(1)} degrees)`);
  }
  assert.ok(Math.abs(deg(g.group.rotation.y) - 60) < 0.01, 'it came in on the gaze');
  // the head turns: the pictures come after it, softly
  xr.head.quaternion = quatYXZ(0, 0);
  run(p, c, 330);
  const at330 = deg(g.group.rotation.y);
  assert.ok(at330 > 10 && at330 < 40, `following (${at330.toFixed(1)})`);
  p.unmount();
  assert.equal(xr.rigLocked.children.length, 0, 'the anchors leave with the session');

  // reduced motion: the same turn is followed more slowly; motion off holds it where it came in
  const lag = (level) => {
    const w = makePresenter({ source, motion: () => level });
    w.xr.head.quaternion = quatYXZ(0, 60);
    w.p.mount();
    run(w.p, w.c, 50);
    w.p.handle('subliminal', { durMs: 400, word: 'sink' });
    run(w.p, w.c, 200);
    assert.equal(w.p.world.words.sub.panel.mesh.parent, w.p.world.picGaze.group, 'the whispered word hangs on it too');
    w.xr.head.quaternion = quatYXZ(0, 0);
    run(w.p, w.c, 330);
    const y = deg(w.p.world.picGaze.group.rotation.y);
    w.p.unmount();
    return y;
  };
  const full = lag('full'), reduced = lag('reduced'), still = lag('off');
  assert.ok(reduced > full + 8, `reduced eases slower (${full.toFixed(1)} against ${reduced.toFixed(1)})`);
  assert.ok(Math.abs(still - 60) < 0.01, 'motion off: set where the player looked, then still');

  // ?off=picfollow: the rig lock, as before wave 12
  sw._reset('?off=picfollow');
  const b = makePresenter({ source });
  b.p.mount();
  assert.equal(b.p.world.picGaze, null);
  b.p.unmount();
  sw._reset('');
});
