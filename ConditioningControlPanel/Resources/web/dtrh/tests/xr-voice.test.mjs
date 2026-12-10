import test from 'node:test';
import assert from 'node:assert/strict';

/* The headset narration presenter (VR wave 4, lane G): game/xrVoice.js draws the narration surfaces with the
 * wave 1 kit, mounts on xr 'start', ticks on 'frame', unmounts on 'end', and turns a trigger press into the
 * surface's own advance verb through a catch-all ray target that sits between the cards and the bubble shell.
 * Proven with a fake xr, a fake THREE, a stub canvas, fake seams and a fake page; nothing here can say how the
 * panels look or read inside a headset. */

// ---- the page globals the narration modules read when imported (no webview host: not hosted) ----
const fakeWindow = new EventTarget();
Object.assign(fakeWindow, { innerWidth: 1280, innerHeight: 720, setTimeout: () => 0, clearTimeout: () => {} });
globalThis.window = fakeWindow;
globalThis.document = { createElement: () => ({}), getElementById: () => null };

const { createXrVoice, installXrVoice, SURFACE_SOURCE } = await import('../game/xrVoice.js');
const kit = await import('../engine/xr/ui/index.js');
const { SHELL, raySphere } = await import('../engine/xr/field/shell.js');
const { VOICE_LAYOUT, VOICE_HINTS } = await import('../engine/xr/voice/look.js');
const { wrapLines, fitParagraph, drawParagraph } = await import('../engine/xr/voice/text.js');

// ---- fake THREE (the kit's shapes plus the small vector set the catch-all's raycast uses) ----
class V3 {
  constructor(x = 0, y = 0, z = 0) { this.x = x; this.y = y; this.z = z; }
  set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; }
  copy(v) { this.x = v.x; this.y = v.y; this.z = v.z; return this; }
  clone() { return new V3(this.x, this.y, this.z); }
  applyMatrix4() { return this; }   // the rig sits at the world origin in these tests
  distanceTo(v) { return Math.hypot(this.x - v.x, this.y - v.y, this.z - v.z); }
  length() { return Math.hypot(this.x, this.y, this.z); }
}
class Matrix4 { copy() { return this; } invert() { return this; } }
class Ray {
  constructor(o = new V3(), d = new V3(0, 0, -1)) { this.origin = o; this.direction = d; }
  copy(r) { this.origin.copy(r.origin); this.direction.copy(r.direction); return this; }
  applyMatrix4() { return this; }
}
class Euler { constructor() { this.x = 0; this.y = 0; this.z = 0; this.order = 'XYZ'; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Object3D {
  constructor() { this.position = new V3(); this.rotation = new Euler(); this.scale = new V3(1, 1, 1); this.visible = true; this.userData = {}; this.children = []; this.parent = null; this.matrixWorld = new Matrix4(); }
  add(o) { o.parent = this; this.children.push(o); }
  remove(o) { this.children = this.children.filter((c) => c !== o); o.parent = null; }
}
const THREE = {
  SRGBColorSpace: 'srgb', LinearMipmapLinearFilter: 1008, Matrix4, Ray, Vector3: V3, Object3D,
  CanvasTexture: class { constructor(img) { this.image = img; this.uploads = 0; } set needsUpdate(v) { if (v) this.uploads++; } dispose() { this.disposed = true; } },
  MeshBasicMaterial: class { constructor(o) { Object.assign(this, { opacity: 1 }, o); } dispose() { this.disposed = true; } },
  PlaneGeometry: class { constructor(w, h) { this.parameters = { width: w, height: h }; } dispose() { this.disposed = true; } },
  Mesh: class extends Object3D { constructor(g, m) { super(); this.geometry = g; this.material = m; } },
  Group: class extends Object3D {},
};
function stubCanvas(w, h) {
  const texts = [];
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, filter: 'none', letterSpacing: '0px', texts,
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText(s) { texts.push(String(s)); }, drawImage() {}, stroke() {}, fill() {}, clearRect() { texts.length = 0; },
    createLinearGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, closePath() {}, clip() {}, translate() {}, rotate() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
function fakeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const targets = [];
  const rig = new THREE.Group();
  const headLocked = new THREE.Group();
  const rigLocked = new THREE.Group();
  rig.add(headLocked); rig.add(rigLocked);
  return {
    offered: true, presenting: false, rig, headLocked, rigLocked, head: new Object3D(), speedScale: 0.6, targets,
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); },
    emit(ev, arg) { if (ev === 'start') this.presenting = true; if (ev === 'end') this.presenting = false; for (const f of [...subs[ev]]) f(arg); },
    addRayTarget(t) { targets.push(t); return () => { const i = targets.indexOf(t); if (i >= 0) targets.splice(i, 1); }; },
  };
}
function fakeSource(snap = []) {
  const watchers = new Set();
  return {
    observe(fn) { watchers.add(fn); return () => watchers.delete(fn); },
    snapshot: () => snap,
    send(type, data) { for (const f of [...watchers]) f(type, data); },
    get watching() { return watchers.size; },
  };
}
/** The page's pause card and skip button as engine/scene.js builds them (only what the reader touches). */
function fakePage() {
  const cls = (...names) => ({ contains: (c) => names.includes(c) });
  const btn = (label, ...names) => ({ textContent: label, hidden: false, clicks: 0, classList: cls('sf-btn', ...names), click() { this.clicks++; } });
  const keep = btn('keep falling', 'sf-btn-primary');
  const surface = btn('surface (end run)');
  const body = { textContent: 'the fall waits for you', hidden: false, classList: cls() };
  const hint = { textContent: 'Press Esc again to leave', hidden: true, classList: cls('sf-pause-hint') };
  const card = { classList: cls('sf-results-card'), querySelector: (s) => (s === 'h2' ? { textContent: 'paused' } : null),
    querySelectorAll: (s) => (s === 'p' ? [body, hint] : s === 'button' ? [keep, surface] : []) };
  const pause = { hidden: true, isConnected: true, querySelector: (s) => (s === '.sf-results-card' ? card : null) };
  const skipBtn = btn('skip video ▸');
  const skip = { hidden: true, isConnected: true, querySelector: (s) => (s === 'button' ? skipBtn : null) };
  return { pause, skip, keep, surface, skipBtn, querySelector: (s) => (s === '.sf-pause' ? pause : s === '.sf-skip' ? skip : null) };
}

const failImage = (url, onSettle) => { if (onSettle) onSettle(false); return null; };
function make({ sources = {}, page = fakePage(), loadImage = failImage } = {}) {
  const xr = fakeXr();
  const voice = createXrVoice({ THREE, kit, xr, sources, doc: page, loadImage, createCanvas: stubCanvas });
  return { xr, voice, page };
}
const frames = (voice, n, dt = 1 / 72) => { for (let i = 0; i < n; i++) voice.tick(dt); };
const targetOf = (xr, obj) => xr.targets.find((t) => t.object3D === obj);
/** The middle of a widget as a ray uv on its panel (three.js uv: origin bottom-left). */
const uvOf = (panel, wd) => ({ x: (wd.x + wd.w / 2) / panel.width, y: 1 - (wd.y + wd.h / 2) / panel.height });

/** session.js's press routing: the targets under the ray nearest first; the first that keeps 'down' gets the 'up'. */
function pressRay(hits) {
  const sorted = hits.slice().sort((a, b) => a.distance - b.distance);
  for (const h of sorted) {
    const evt = (phase) => ({ phase, uv: h.uv || null, point: new V3(0, 0, -h.distance), distance: h.distance, pointerId: 0 });
    if (h.target.onRay(evt('down')) === true) { h.target.onRay(evt('up')); return h.target; }
  }
  return null;
}
function fakeShell() {
  let downs = 0;
  return { target: { object3D: new Object3D(), onRay: (e) => { if (e.phase === 'down') { downs++; return true; } return false; } },
    get downs() { return downs; } };
}

const SCENE_LINE = { surface: 'scene', speaker: 'THE CHESHIRE', figure: '/dtrh/assets/vn/cheshire/base.webp', prop: null,
  text: 'down you go, kitten. all the way down.', typed: '', done: false, hint: 'click ▸', blocking: true };

// ---- the paragraph helpers ----
test('a paragraph wraps once on its full text and draws only the typed part', () => {
  const ctx = stubCanvas(10, 10).getContext();
  const w = wrapLines(ctx, 'one two three four five six', 40, 600, 40 * 0.55 * 9);
  assert.ok(w.lines.length >= 2);
  for (const ln of w.lines) assert.ok(ctx.measureText(w.chars.slice(ln.start, ln.end).join('')).width <= 40 * 0.55 * 9);
  const fit = fitParagraph(ctx, 'one two three four five six', 40 * 0.55 * 9, 1000, { startPx: 40, minPx: 30 });
  ctx.texts.length = 0;
  drawParagraph(ctx, fit, 5, 0, 0, 200, {});
  assert.deepEqual(ctx.texts.filter((s) => !/^\s*$/.test(s)), ['one t'], 'five characters typed: only they show');
  const tight = fitParagraph(ctx, 'word '.repeat(80), 300, 100, { startPx: 40, minPx: 30 });
  assert.equal(tight.cut, true);
  assert.equal(tight.px, 30, 'a long line shrinks to the floor before it is cut');
});

// ---- presenter ----
test('a held scene line opens in the world ahead, types, and closes through the seam', () => {
  const chesh = fakeSource();
  const { xr, voice } = make({ sources: { chesh } });
  voice.mount();
  assert.equal(chesh.watching, 1);
  assert.ok(xr.rigLocked.children.includes(voice.panels.story.mesh), 'the card stands in the rig, ahead of the player');
  assert.ok(xr.rigLocked.children.includes(voice.panels.storyFigure.mesh));
  assert.ok(xr.headLocked.children.includes(voice.panels.say.mesh), 'the corner line rides the head');
  const p = voice.panels.story.mesh.position;
  assert.ok(Math.abs(Math.hypot(p.x, p.y, p.z) - VOICE_LAYOUT.story.distanceM) < 1e-9, 'about 1.6 m out');
  let advances = 0;
  chesh.send('open', { ...SCENE_LINE, advance: () => { advances++; return true; } });
  frames(voice, 80);
  assert.equal(voice.panels.story.opacity, 1);
  assert.equal(voice.panels.storyFigure.opacity, 1);
  assert.equal(voice.widgets.storyHint.props.text, VOICE_HINTS.scene, 'the card says how to go on');
  chesh.send('change', { ...SCENE_LINE, typed: 'down you', advance: () => { advances++; return true; } });
  assert.equal(voice.widgets.storyText.props.key.typed, 'down you');
  voice.tick(1 / 72);
  assert.ok(voice.panels.story.ctx.texts.some((s) => s.startsWith('down you')));
  assert.ok(voice.panels.storyFigure.ctx.texts.includes('THE CHESHIRE'), 'a portrait that fails to load falls back to the name');
  assert.equal(voice.topHold(), 'scene');
  chesh.send('close', { surface: 'scene' });
  assert.equal(voice.topHold(), null, 'the hold is over the moment the page lets go');
  frames(voice, 80);
  assert.equal(voice.panels.story.mesh.visible, false);
  assert.equal(voice.surfaces.size, 0);
  voice.unmount();
});

test('a trigger press anywhere advances a held line once, and the bubble shell never gets it', () => {
  const chesh = fakeSource();
  const { xr, voice } = make({ sources: { chesh } });
  voice.mount();
  let advances = 0;
  chesh.send('open', { ...SCENE_LINE, advance: () => { advances++; return true; } });
  frames(voice, 80);
  const shell = fakeShell();
  const card = targetOf(xr, voice.panels.story.mesh);
  const catcher = targetOf(xr, voice.catchAll.object3D);
  assert.ok(card && catcher, 'the card and the catch-all are both ray targets');
  // a press on the card's text: the card keeps nothing, the catch-all takes it
  const got = pressRay([{ target: card, distance: 1.6, uv: { x: 0.5, y: 0.5 } },
    { target: catcher, distance: 2.05 }, { target: shell.target, distance: 2.2 }]);
  assert.equal(got, catcher);
  assert.equal(advances, 1);
  assert.equal(shell.downs, 0);
  // a press off the card (the ray meets only the catch-all and the shell)
  pressRay([{ target: catcher, distance: 2.05 }, { target: shell.target, distance: 2.2 }]);
  assert.equal(advances, 2, 'each press advances once');
  assert.equal(shell.downs, 0);
  // the line lets go: the next press is the shell's again
  chesh.send('close', { surface: 'scene' });
  const hits = [];
  voice.catchAll.object3D.raycast({ ray: new Ray(new V3(), new V3(0, 0, -1)), near: 0, far: Infinity }, hits);
  assert.equal(hits.length, 0, 'with nothing held the catch-all answers no ray');
  pressRay([{ target: catcher, distance: 2.05 }, { target: shell.target, distance: 2.2 }]);
  assert.equal(shell.downs, 1);
  assert.equal(advances, 2);
  voice.unmount();
});

test('the catch-all sits behind the cards and the HUD and in front of the bubble shell along any ray', () => {
  const chesh = fakeSource();
  const { voice } = make({ sources: { chesh } });
  voice.mount();
  chesh.send('open', { ...SCENE_LINE, advance: () => true });
  const rays = [
    new Ray(new V3(0, 0, 0), new V3(0, 0, -1)),
    new Ray(new V3(0.2, -0.3, -0.4), new V3(0, 0.05, -1)),         // a controller held out in front, pointing ahead
    new Ray(new V3(-0.25, -0.35, -0.3), new V3(0.6, -0.3, -0.74)), // pointing down and across
    new Ray(new V3(0, 0, 0), new V3(0, 0, 1)),                     // pointing behind: still caught
  ];
  for (const r of rays) {
    const n = r.direction.length();
    r.direction.set(r.direction.x / n, r.direction.y / n, r.direction.z / n);
    const hits = [];
    voice.catchAll.object3D.raycast({ ray: r, near: 0, far: Infinity }, hits);
    assert.equal(hits.length, 1);
    const o = r.origin, d = r.direction;
    const shellT = raySphere(o.x, o.y, o.z, d.x, d.y, d.z, SHELL.radiusM);
    assert.ok(hits[0].distance < shellT, 'nearer than the bubble shell');
    assert.ok(hits[0].distance > 1.6 - o.length(), 'farther than the 1.6 m cards');
  }
  voice.unmount();
});

test('the corner line rides the head, never holds, and takes no press', () => {
  const chesh = fakeSource();
  const { xr, voice } = make({ sources: { chesh } });
  voice.mount();
  chesh.send('open', { surface: 'say', speaker: 'THE CHESHIRE', figure: '/dtrh/assets/vn/cheshire/base.webp',
    prop: { key: 'gold', img: null, emoji: '🪙' }, text: 'look at you go.', typed: 'look at you go.', done: true, blocking: false });
  frames(voice, 80);
  assert.equal(voice.panels.say.opacity, 1);
  const { az, el } = VOICE_LAYOUT.say;
  assert.ok(az !== 0 && el < -20, 'low and to one side, never the centre of view');
  assert.equal(voice.topHold(), null);
  const shell = fakeShell();
  pressRay([{ target: targetOf(xr, voice.catchAll.object3D), distance: 2.05 }, { target: shell.target, distance: 2.2 }]);
  assert.equal(shell.downs, 1, 'the run keeps falling and the field keeps its presses');
  chesh.send('close', { surface: 'say' });
  frames(voice, 80);
  assert.equal(voice.panels.say.mesh.visible, false);
  voice.unmount();
});

test('the full-stop card, the portrait beat and the lesson card each open, take a press and close', () => {
  const chesh = fakeSource(), vn = fakeSource(), lesson = fakeSource();
  const { xr, voice } = make({ sources: { chesh, vn, lesson } });
  voice.mount();
  const catcher = () => targetOf(xr, voice.catchAll.object3D);
  const counts = { overlay: 0, vn: 0, lesson: 0 };
  chesh.send('open', { surface: 'overlay', speaker: 'THE CHESHIRE', figure: null, text: 'a held moment.', typed: 'a held',
    sub: 'and a smaller line under it', hint: 'click to continue ▸', blocking: true, advance: () => counts.overlay++ });
  frames(voice, 80);
  assert.equal(voice.widgets.storySub.visible, true);
  assert.equal(voice.widgets.storyHint.props.text, VOICE_HINTS.overlay);
  pressRay([{ target: catcher(), distance: 2.05 }]);
  chesh.send('close', { surface: 'overlay' });
  vn.send('open', { surface: 'vn', speaker: 'SISSY', figure: '/dtrh/assets/vn/x/0.png', accent: '255,64,180', text: 'hi.',
    typed: '', hint: 'click to skip ▸', blocking: true, advance: () => counts.vn++ });
  frames(voice, 80);
  assert.equal(voice.widgets.storyHint.props.text, VOICE_HINTS.vn);
  assert.equal(voice.widgets.storyName.props.color, 'rgb(255,64,180)', 'the persona tint rings the card');
  pressRay([{ target: catcher(), distance: 2.05 }]);
  vn.send('close', { surface: 'vn' });
  lesson.send('open', { surface: 'lesson', kicker: 'discovered', glyph: '🧊', name: 'Freeze', desc: 'everything holds still',
    flavor: '', accent: '150,210,255', hint: 'click to continue ▸', blocking: true, advance: () => counts.lesson++ });
  frames(voice, 80);
  assert.equal(voice.panels.lesson.opacity, 1);
  assert.equal(voice.widgets.lessonKicker.props.text, 'DISCOVERED');
  assert.equal(voice.widgets.lessonName.props.text, 'Freeze');
  assert.equal(voice.widgets.lessonHint.props.text, VOICE_HINTS.lesson);
  pressRay([{ target: targetOf(xr, voice.panels.lesson.mesh), distance: 1.6, uv: { x: 0.5, y: 0.5 } }, { target: catcher(), distance: 2.05 }]);
  lesson.send('close', { surface: 'lesson' });
  frames(voice, 80);
  assert.deepEqual(counts, { overlay: 1, vn: 1, lesson: 1 });
  assert.equal(voice.panels.lesson.mesh.visible, false);
  assert.equal(voice.panels.story.mesh.visible, false);
  voice.unmount();
});

test('the pause card shows the page\'s own words and buttons, presses them, and swallows presses elsewhere', () => {
  const { xr, voice, page } = make();
  voice.mount();
  page.pause.hidden = false;
  frames(voice, 40);
  assert.equal(voice.panels.pause.opacity, 1);
  assert.equal(voice.widgets.pauseTitle.props.key.title, 'paused');
  assert.equal(voice.widgets.pauseText.props.text, 'the fall waits for you');
  assert.equal(voice.widgets.pauseHint.props.text, '', 'the hosted-only Esc hint stays hidden here, as on the page');
  const [b0, b1] = voice.widgets.pauseButtons;
  assert.equal(b0.props.label, 'keep falling');
  assert.equal(b0.props.primary, true);
  assert.equal(b1.props.label, 'surface (end run)');
  const panel = targetOf(xr, voice.panels.pause.mesh);
  const catcher = targetOf(xr, voice.catchAll.object3D);
  const shell = fakeShell();
  pressRay([{ target: panel, distance: 1.6, uv: uvOf(voice.panels.pause, b0) }, { target: catcher, distance: 2.05 }, { target: shell.target, distance: 2.2 }]);
  assert.equal(page.keep.clicks, 1, 'keep falling runs the page\'s own button');
  pressRay([{ target: panel, distance: 1.6, uv: { x: 0.5, y: 0.95 } }, { target: catcher, distance: 2.05 }, { target: shell.target, distance: 2.2 }]);
  assert.equal(page.keep.clicks + page.surface.clicks, 1, 'a press off the buttons does nothing, as the page\'s dim does');
  assert.equal(shell.downs, 0);
  page.pause.hidden = true;
  frames(voice, 40);
  assert.equal(voice.panels.pause.mesh.visible, false);
  assert.equal(voice.topHold(), null);
  voice.unmount();
});

test('the skip-video button follows the page and presses its real button; it never holds the run', () => {
  const { xr, voice, page } = make();
  voice.mount();
  page.skip.hidden = false;
  frames(voice, 40);
  assert.equal(voice.panels.skip.opacity, 1);
  assert.equal(voice.widgets.skip.props.label, 'skip video ▸');
  assert.equal(voice.topHold(), null);
  pressRay([{ target: targetOf(xr, voice.panels.skip.mesh), distance: 1, uv: { x: 0.5, y: 0.5 } }]);
  assert.equal(page.skipBtn.clicks, 1);
  page.skip.hidden = true;
  frames(voice, 40);
  assert.equal(voice.panels.skip.mesh.visible, false);
  voice.unmount();
});

test('the Ready beat draws above the line of sight: Ready, then GO, then gone', () => {
  const overlays = fakeSource();
  const { voice } = make({ sources: { overlays } });
  voice.mount();
  assert.ok(VOICE_LAYOUT.ready.el > 0);
  overlays.send('open', { surface: 'ready', text: 'Ready? :3', go: false });
  frames(voice, 30);
  assert.equal(voice.panels.ready.opacity, 1);
  assert.equal(voice.widgets.ready.props.text, 'Ready? :3');
  overlays.send('change', { surface: 'ready', text: 'GO!', go: true });
  assert.equal(voice.widgets.ready.props.text, 'GO!');
  assert.equal(voice.widgets.ready.props.color, kit.COLORS.countdownGo);
  assert.equal(voice.topHold(), null, 'the beat moves on by itself: nothing to press');
  overlays.send('close', { surface: 'ready' });
  frames(voice, 30);
  assert.equal(voice.panels.ready.mesh.visible, false);
  voice.unmount();
});

test('a line already up when the session starts appears at once', () => {
  const chesh = fakeSource([{ ...SCENE_LINE, surface: 'overlay', advance: () => true }]);
  const lesson = fakeSource([{ surface: 'lesson', name: 'Freeze', desc: 'x', blocking: true, advance: () => true }]);
  const { voice } = make({ sources: { chesh, lesson } });
  voice.mount();
  assert.equal(voice.panels.story.opacity, 1);
  assert.equal(voice.panels.lesson.opacity, 1);
  assert.equal(voice.topHold(), 'lesson', 'the lesson card is on top, as its z-index is on the page');
  voice.unmount();
});

test('detach frees every texture, removes every object and ray target, and leaves the seams unwatched', () => {
  const chesh = fakeSource(), lesson = fakeSource(), vn = fakeSource(), overlays = fakeSource();
  const { xr, voice } = make({ sources: { chesh, lesson, vn, overlays } });
  voice.mount();
  chesh.send('open', { ...SCENE_LINE, advance: () => true });
  frames(voice, 20);
  const panels = Object.values(voice.panels);
  assert.ok(xr.targets.length >= panels.length + 1);
  voice.unmount();
  for (const p of panels) {
    assert.equal(p.texture.disposed, true, p.name);
    assert.equal(p.material.disposed, true, p.name);
    assert.equal(p.mesh.geometry.disposed, true, p.name);
  }
  assert.equal(xr.targets.length, 0);
  assert.equal(xr.headLocked.children.length, 0);
  assert.equal(xr.rigLocked.children.length, 0);
  for (const s of [chesh, lesson, vn, overlays]) assert.equal(s.watching, 0);
});

test('install: mounts on start, ticks on frame, unmounts on end, and follows a new engine', () => {
  const xr = fakeXr();
  const regs = {};
  const hand = {};
  for (const name of ['chesh', 'lesson', 'vn', 'overlays']) {
    regs[name] = (fn) => { hand[name] = fn; return () => { hand[name] = null; }; };
  }
  const inst = installXrVoice({ THREE, kit, xr, registries: regs, doc: fakePage(), loadImage: failImage, createCanvas: stubCanvas });
  const first = fakeSource();
  hand.chesh(first);
  assert.equal(inst.voice(), null, 'nothing is built before the session starts');
  xr.emit('start');
  const voice = inst.voice();
  assert.ok(voice && voice.mounted);
  assert.equal(first.watching, 1);
  const second = fakeSource();
  hand.chesh(second);   // chaosRun built a new engine mid-session
  assert.equal(first.watching, 0);
  assert.equal(second.watching, 1);
  second.send('open', { ...SCENE_LINE, advance: () => true });
  for (let i = 0; i < 80; i++) xr.emit('frame', 1 / 72);
  assert.equal(voice.panels.story.opacity, 1);
  xr.emit('end');
  assert.equal(inst.voice(), null);
  assert.equal(xr.targets.length, 0);
  assert.equal(second.watching, 0);
  xr.emit('start');
  assert.ok(inst.voice().mounted, 'a second session builds a fresh presenter');
  inst.dispose();
  assert.equal(xr.targets.length, 0);
  assert.equal(hand.chesh, null);
});

test('portraits load with crossOrigin anonymous', () => {
  const made = [];
  globalThis.Image = class { constructor() { made.push(this); } set src(v) { this._src = v; } get src() { return this._src; } };
  try {
    const chesh = fakeSource();
    const xr = fakeXr();
    const voice = createXrVoice({ THREE, kit, xr, sources: { chesh }, doc: fakePage(), createCanvas: stubCanvas });
    voice.mount();
    chesh.send('open', { ...SCENE_LINE, advance: () => true });
    frames(voice, 10);
    assert.ok(made.length >= 1);
    assert.ok(made.every((img) => img.crossOrigin === 'anonymous'));
    assert.ok(made.some((img) => img.src === SCENE_LINE.figure));
    voice.unmount();
  } finally { delete globalThis.Image; }
});

test('a new pose fades the portrait out and the next one in, never a cut', () => {
  const chesh = fakeSource();
  const { voice } = make({ sources: { chesh } });
  voice.mount();
  chesh.send('open', { ...SCENE_LINE, advance: () => true });
  voice.tick(1 / 72);
  assert.equal(voice.widgets.storyFig.props.key.url, SCENE_LINE.figure, 'an opening card shows its portrait straight away');
  frames(voice, 80);
  const next = '/dtrh/assets/vn/cheshire/lean_fwd.webp';
  chesh.send('change', { ...SCENE_LINE, figure: next, text: 'two.', advance: () => true });
  voice.tick(1 / 72);
  const o1 = voice.panels.storyFigure.opacity;
  assert.ok(o1 > 0 && o1 < 1, 'the old pose starts to fade');
  assert.equal(voice.widgets.storyFig.props.key.url, SCENE_LINE.figure);
  frames(voice, 24);   // past the 300 ms out-fade
  assert.equal(voice.widgets.storyFig.props.key.url, next);
  frames(voice, 30);
  assert.equal(voice.panels.storyFigure.opacity, 1);
  voice.unmount();
});

test('every surface names its source', () => {
  for (const id of ['scene', 'say', 'overlay', 'lesson', 'vn', 'ready', 'pause', 'skip']) assert.ok(SURFACE_SOURCE[id], id);
});
