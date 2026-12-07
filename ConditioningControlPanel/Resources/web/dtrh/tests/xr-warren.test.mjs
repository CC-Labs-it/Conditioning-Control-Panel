import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

/* The Warren front door in the headset (VR wave 5, lane I): game/xrWarren.js draws the Warren's DOM chrome
 * (marquee, chips, the FALL IN setup, the dock, the hint, unlock cards, the intro and the how-to cards) on kit
 * panels in xr.rigLocked, fed by the observer seam in game/warren.js, and every control runs the DOM control's
 * own handler. Proven with the real warren.js over a small fake DOM (the page as the browser stand-in host
 * serves it, ?host=web), a fake xr, a fake THREE and a stub canvas; nothing here can say how any of it looks,
 * reads or feels inside a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');
const webRoot = path.resolve(here, '..', '..');   // .../Resources/web, which the page serves as /
registerHooks({
  resolve(spec, ctx, next) {
    if (spec.startsWith('/dtrh/')) return { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true };
    return next(spec, ctx);
  },
});

// ---- a small fake DOM, enough for createWarren's chrome, dock and modals ----
class FakeEl {
  constructor(tag) {
    this.tagName = String(tag).toUpperCase(); this.children = []; this.parentNode = null; this.className = '';
    this._text = ''; this.title = ''; this.hidden = false; this.dataset = {}; this.attrs = {}; this.listeners = {};
    this.value = ''; this.src = ''; this.alt = ''; this.type = '';
    const cls = new Set();
    const self = this;
    this.classList = {
      add: (...c) => c.forEach((x) => cls.add(x)), remove: (...c) => c.forEach((x) => cls.delete(x)),
      contains: (c) => cls.has(c) || String(self.className).split(/\s+/).includes(c),
      toggle: (c, f) => { const on = f === undefined ? !cls.has(c) : !!f; if (on) cls.add(c); else cls.delete(c); return on; },
    };
    const style = { setProperty(k, v) { style[k] = v; } };
    this.style = style;
  }
  get textContent() { return this._text + this.children.map((c) => c.textContent).join(''); }
  set textContent(v) { this._text = String(v); this.children = []; }
  set innerHTML(v) { this.children = []; this._text = ''; }
  get isConnected() { return true; }
  appendChild(c) { if (c.parentNode) c.remove(); c.parentNode = this; this.children.push(c); return c; }
  append(...c) { c.forEach((x) => this.appendChild(x)); }
  insertBefore(c) { c.parentNode = this; this.children.unshift(c); return c; }
  remove() { if (this.parentNode) this.parentNode.children = this.parentNode.children.filter((x) => x !== this); this.parentNode = null; }
  setAttribute(k, v) { this.attrs[k] = v; }
  addEventListener(t, f) { (this.listeners[t] ||= []).push(f); }
  removeEventListener() {}
  dispatchEvent(ev) { for (const f of this.listeners[ev.type] || []) f(ev); return true; }
  click() {
    const ev = { type: 'click', target: this, stopPropagation() {}, preventDefault() {} };
    for (let n = this; n; n = n.parentNode) for (const f of n.listeners.click || []) f(ev);
  }
  focus() {} blur() {}
  closest() { return null; }
  querySelector() { return null; }
  querySelectorAll(sel) {
    const want = sel.replace(/^\./, '');
    const out = [];
    const walk = (e) => { for (const c of e.children) { if (c.classList.contains(want)) out.push(c); walk(c); } };
    walk(this);
    return out;
  }
  getBoundingClientRect() { return { left: 0, top: 0, width: 0, height: 0 }; }
}
const store = new Map();
const fakeWindow = new EventTarget();
Object.assign(fakeWindow, {
  innerWidth: 1280, innerHeight: 720, setTimeout: () => 0, clearTimeout: () => {}, setInterval: () => 0, clearInterval: () => {},
  localStorage: { getItem: (k) => (store.has(k) ? store.get(k) : null), setItem: (k, v) => store.set(k, String(v)), removeItem: (k) => store.delete(k) },
});
globalThis.window = fakeWindow;
globalThis.localStorage = fakeWindow.localStorage;
globalThis.location = { search: '?host=web', href: 'http://127.0.0.1/dtrh/index.html?host=web', origin: 'http://127.0.0.1' };
globalThis.document = {
  createElement: (t) => new FakeEl(t), createTextNode: (s) => { const n = new FakeEl('#text'); n.textContent = s; return n; },
  documentElement: new FakeEl('html'), body: new FakeEl('body'), addEventListener() {}, querySelectorAll: () => [],
  getElementById: () => null,
};
globalThis.requestAnimationFrame = () => 0;
globalThis.cancelAnimationFrame = () => {};
const realSetTimeout = globalThis.setTimeout;

const { createWarren, onWarren } = await import('../game/warren.js');
const { createXrWarren, installXrWarren, headsetHint, STATION_NOTE, drainAlpha, WARREN_LAYOUT, WARREN_TIMING } = await import('../game/xrWarren.js');
const kit = await import('../engine/xr/ui/index.js');
const WR = await import('../engine/xr/warren/index.js');
const { HOWTO_CARDS } = await import('../game/catalog.js');

// ---- fake THREE + stub canvas (the shape of xr-hud.test.mjs) ----
class V3 { constructor(x = 0, y = 0, z = 0) { this.x = x; this.y = y; this.z = z; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } length() { return Math.hypot(this.x, this.y, this.z); } }
class Euler { constructor() { this.x = 0; this.y = 0; this.z = 0; this.order = 'XYZ'; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Object3D {
  constructor() { this.position = new V3(); this.rotation = new Euler(); this.scale = new V3(1, 1, 1); this.visible = true; this.userData = {}; this.children = []; this.parent = null; }
  add(o) { o.parent = this; this.children.push(o); }
  remove(o) { this.children = this.children.filter((c) => c !== o); o.parent = null; }
}
const textures = [];
const THREE = {
  SRGBColorSpace: 'srgb', LinearMipmapLinearFilter: 1008,
  CanvasTexture: class { constructor(img) { this.image = img; this.uploads = 0; textures.push(this); } set needsUpdate(v) { if (v) this.uploads++; } dispose() { this.disposed = true; } },
  MeshBasicMaterial: class { constructor(o) { Object.assign(this, { opacity: 1 }, o); } dispose() { this.disposed = true; } },
  PlaneGeometry: class { constructor(w, h) { this.parameters = { width: w, height: h }; } dispose() { this.disposed = true; } },
  Mesh: class extends Object3D { constructor(g, m) { super(); this.geometry = g; this.material = m; } },
  Group: class extends Object3D {},
};
const drawn = [];   // every fillText: { text, px }
function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, filter: 'none', letterSpacing: '0px', lineWidth: 1,
    shadowColor: '', shadowBlur: 0, shadowOffsetY: 0, textAlign: 'left', textBaseline: 'alphabetic',
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText(s) { drawn.push({ text: String(s), px: Number((/(\d+)px/.exec(this.font) || [0, 0])[1]) }); },
    drawImage() {}, stroke() {}, fill() {}, clearRect() {},
    createLinearGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, closePath() {}, clip() {}, translate() {}, rotate() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}

/** A fake of the engine/xr/session.js contract. */
function fakeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const targets = [];
  const rig = new THREE.Group();
  const headLocked = new THREE.Group();
  const rigLocked = new THREE.Group();
  rig.add(headLocked); rig.add(rigLocked);
  return {
    offered: true, presenting: false, rig, headLocked, rigLocked, head: new Object3D(), speedScale: 0.6, targets, subs,
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); },
    emit(ev, arg) { if (ev === 'start') this.presenting = true; if (ev === 'end') this.presenting = false; for (const f of [...subs[ev]]) f(arg); },
    addRayTarget(t) { targets.push(t); return () => { const i = targets.indexOf(t); if (i >= 0) targets.splice(i, 1); }; },
  };
}
const frames = (p, n, dt = 1 / 72) => { for (let i = 0; i < n; i++) p.tick(dt); };

/** Press a widget through its panel's ray-target path (down + up at its centre), as a controller would. */
function rayPress(panel, widget, pointerId = 1) {
  const uv = { x: (widget.x + widget.w / 2) / panel.width, y: 1 - (widget.y + widget.h / 2) / panel.height };
  const down = panel.onRay({ phase: 'down', uv, pointerId });
  const up = panel.onRay({ phase: 'up', uv, pointerId });
  return { down, up };
}
const labelOf = (w) => (w.props && w.props.label) || '';
const find = (panel, label) => panel.widgets.find((w) => labelOf(w) === label);

// ---- the real Warren with the seam on (host=web) ----
function makeWarren(metaPatch = {}, opts = {}) {
  const sent = [];
  const bridge = { send: (m) => sent.push(m), log() {} };
  let meta = { runsCompleted: 3, sparks: 120, gold: 40, seenIntroGuide: true, seenDollhouse: true, runPresets: [], ...metaPatch };
  const descends = [];
  const exits = [];
  const hud = new FakeEl('div');
  const warren = createWarren({
    hud, bridge, stations: null, getMeta: () => meta, getMediaStats: () => null,
    runSetup: { difficulty: 'Easy', durationSec: 960 }, onDescend: (s) => descends.push(s), onExit: () => exits.push(1),
    onOptions: () => {}, onReportBug: () => {}, fullscreen: null, guide: null, ...opts,
  });
  return { warren, sent, descends, exits, hud, setMeta: (m) => { meta = { ...meta, ...m }; } };
}

test('the Warren tells its watchers what its chrome renders, with each control\'s own click', () => {
  const { warren, sent, descends } = makeWarren({ runPresets: [{ name: 'quick', setup: { difficulty: 'Easy', durationSec: 240 } }] });
  const heard = [];
  let current = null;
  const off = onWarren((w) => { current = w; });
  assert.equal(current, warren, 'onWarren hands watchers the live Warren');
  warren.observe((type, data) => heard.push([type, data]));
  warren.show();
  const types = heard.map(([t]) => t);
  assert.ok(types.includes('chrome') && types.includes('visible'));
  const ch = warren.snapshot().chrome;
  assert.ok(ch, 'a late watcher catches up on the chrome');
  assert.equal(ch.logo, 'https://ccp.art/hub/logo.png');
  assert.equal(ch.sub, 'the fall is the easy part.');
  assert.deepEqual(ch.chips.map((c) => c.text), ['Tempted', '✦ 120', '🪙 40']);
  assert.equal(ch.fall.label, 'FALL IN');
  assert.ok(ch.dropHint.label.includes('click the spiral'));
  assert.deepEqual(ch.diffs.map((d) => d.label), ['Gentle', 'Teasing', 'Inescapable 🔒'], 'Relentless waits on its reveal');
  assert.equal(ch.diffs[0].on, true);
  assert.equal(ch.diffs[2].locked, true, 'the locked door is marked');
  assert.deepEqual(ch.lengths.map((l) => l.label), ['4 min', '12 min', '16 min', '20 min']);
  assert.deepEqual(ch.presets.map((p) => p.label), ['quick']);
  assert.equal(ch.roll.label, '🎲 surprise me');
  assert.deepEqual(ch.dock.map((d) => d.id), ['options', 'howto', 'report', 'exit']);
  assert.ok(ch.hint.includes('3 descents finished'));
  assert.equal(ch.hourglass, null, 'no Hourglass until it is owned');

  // a length chip pressed through the seam is the DOM chip's own click: the setup moves and the chrome is re-told
  sent.length = 0;
  ch.lengths[0].press();
  assert.equal(warren.currentSetup().durationSec, 240);
  assert.ok(sent.some((m) => m.type === 'sfx' && m.name === 'ui_click'), 'the same click sound runs');
  const ch2 = warren.snapshot().chrome;
  assert.notEqual(ch2, ch);
  assert.equal(ch2.lengths[0].on, true);
  // the locked door refuses, as the DOM's does
  sent.length = 0;
  ch2.diffs[2].press();
  assert.equal(warren.currentSetup().difficulty, 'Easy');
  assert.ok(sent.some((m) => m.type === 'sfx' && m.name === 'ui_denied'));
  // a preset loads through loadPreset
  warren.snapshot().chrome.lengths[2].press();
  warren.snapshot().chrome.presets[0].press();
  assert.equal(warren.currentSetup().durationSec, 240);
  // FALL IN (intro already seen) descends at once, and the setup turns into the waiting line
  warren.snapshot().chrome.fall.press();
  assert.equal(descends.length, 1);
  assert.equal(warren.snapshot().chrome.waiting, 'she opens the hole…');
  assert.equal(warren.snapshot().chrome.fall, null);
  warren.hide();
  assert.equal(heard[heard.length - 1][0], 'visible');
  assert.equal(heard[heard.length - 1][1], false);
  off();
  warren.dispose();
});

test('the Hourglass becomes minus and plus in the slider\'s own 30 s steps, through setDur', () => {
  const { warren } = makeWarren({ purchasedUpgrades: ['custom_duration'] });
  warren.show();
  const hg = warren.snapshot().chrome.hourglass;
  assert.ok(hg, 'owned: the Hourglass is in the record');
  assert.equal(hg.step, 30);
  assert.equal(hg.min, 120); assert.equal(hg.max, 7200);
  const start = warren.currentSetup().durationSec;
  hg.nudge(1);
  assert.equal(warren.currentSetup().durationSec, start + 30);
  assert.equal(hg.value, start + 30, 'the record reads the live value');
  assert.equal(hg.text, '16m 30s', 'and the DOM readout setDur wrote');
  hg.nudge(-1); hg.nudge(-1);
  assert.equal(warren.currentSetup().durationSec, start - 30);
  for (let i = 0; i < 400; i++) hg.nudge(-1);
  assert.equal(warren.currentSetup().durationSec, 120, 'clamped at two minutes like the slider');
  warren.hide();
  warren.dispose();
});

test('the first-run intro is a gate in the seam, and its button runs the DOM button', () => {
  const { warren, sent, descends } = makeWarren({ runsCompleted: 0, seenIntroGuide: false });
  const modals = [];
  warren.observe((type, data) => { if (type === 'modal') modals.push(data); });
  warren.show();
  warren.snapshot().chrome.fall.press();
  assert.equal(descends.length, 0, 'no fall before the gate');
  const m = warren.snapshot().modal;
  assert.equal(m.kind, 'intro');
  assert.equal(m.title, '🐇 DOWN THE RABBIT HOLE');
  assert.equal(m.rules.length, 4);
  assert.equal(m.rules[0].verb, 'LEFT-CLICK');
  assert.equal(m.go.label, 'i understand. take me down');
  assert.ok(sent.some((x) => x.type === 'meta-command' && x.op === 'set-flag' && x.key === 'seenIntroGuide'));
  m.go.press();
  assert.equal(descends.length, 1, 'take me down falls');
  assert.equal(warren.snapshot().modal, null);
  assert.equal(modals[modals.length - 1], null, 'the close is told');
  warren.hide();
  warren.dispose();
});

test('how to play walks its cards with back, next and done', () => {
  const { warren } = makeWarren();
  warren.show();
  warren.snapshot().chrome.dock.find((d) => d.id === 'howto').press();
  let m = warren.snapshot().modal;
  assert.equal(m.kind, 'howto');
  assert.equal(m.step, 0);
  assert.equal(m.stepText, `STEP 1 / ${HOWTO_CARDS.length}`);
  assert.equal(m.back.shown, false);
  assert.equal(m.next.label, 'NEXT  ›');
  m.next.press();
  m = warren.snapshot().modal;
  assert.equal(m.step, 1);
  assert.equal(m.back.shown, true);
  m.back.press();
  assert.equal(warren.snapshot().modal.step, 0);
  for (let i = 0; i < HOWTO_CARDS.length - 1; i++) warren.snapshot().modal.next.press();
  m = warren.snapshot().modal;
  assert.equal(m.next.label, 'DONE');
  m.next.press();
  assert.equal(warren.snapshot().modal, null);
  warren.hide();
  warren.dispose();
});

test('rule zero: inside the desktop app the seam records nothing and the headset module is never imported', () => {
  const src = read('game/warren.js');
  assert.ok(/const seamOn = !isHosted && hostMode === 'web';/.test(src));
  assert.ok(!/^import[^\n]*xrWarren/m.test(src), 'no static import of the headset module');
  assert.ok(/if \(!seamOn \|\| headsetLoad\) return;\s*headsetLoad = import\('\.\/xrWarren\.js'\)/.test(src), 'the only import sits behind seamOn');
  for (const m of src.matchAll(/tell\('(\w+)'/g)) assert.ok(m[1], 'tell is called with a type');
  // every recording path is behind seamOn (the only non-gated tells go through tellStation / tellModal, which check it)
  assert.ok(/function tellStation\(\) \{\s*if \(!seamOn/.test(src));
  assert.ok(/const tellModal = \(m\) => \{ if \(!seamOn\) return;/.test(src));
  assert.ok(/if \(seamOn\) tell\('unlockCard'/.test(src));
  assert.ok(/if \(seamOn\) \{ seen\.visible = true; tell\('visible', true\); \}/.test(src));
  const loaders = ['game/', 'engine/', 'shared/'].flatMap((d) => fs.readdirSync(path.join(here, '..', d), { recursive: true })
    .filter((f) => String(f).endsWith('.js')).map((f) => path.join(d, String(f))));
  for (const f of loaders) {
    if (f.replace(/\\/g, '/') === 'game/warren.js' || f.replace(/\\/g, '/') === 'game/xrWarren.js') continue;
    assert.ok(!/import\b[^;]*xrWarren/.test(read(f)), `${f} does not load the headset Warren`);
  }
  // openStation, renderWorktableWin and the Loom stay untouched by this lane's seam
  const openStation = src.slice(src.indexOf('  function openStation('), src.indexOf('  /** A freshly-gated-in pane'));
  assert.ok(!/seam|tell/.test(openStation));
});

// ---------------- the presenter, on a fake source ----------------
function fakeSource(snap = {}) {
  const watchers = new Set();
  return {
    observe(fn) { watchers.add(fn); return () => watchers.delete(fn); },
    snapshot: () => ({ visible: false, chrome: null, station: null, modal: null, ...snap }),
    send(type, data) { for (const f of watchers) f(type, data); },
    get watching() { return watchers.size; },
  };
}
function item(label, extra = {}) {
  const it = { label, on: false, locked: false, presses: 0, ...extra };
  it.press = () => { it.presses++; };
  return it;
}
function chromeRecord(extra = {}) {
  return {
    logo: 'https://ccp.art/hub/logo.png', logoAlt: 'DOWN THE RABBIT HOLE', sub: 'the fall is the easy part.',
    chips: [{ text: 'Tempted', drain: false }, { text: '✦ 120', drain: false }, { text: '🪙 40', drain: false }],
    waiting: null, fall: item('FALL IN'), dropHint: item('↑ click the spiral (or here) to drop in'),
    diffs: [item('Gentle', { on: true }), item('Teasing'), item('Inescapable 🔒', { locked: true })],
    lengths: [item('4 min'), item('12 min', { on: true }), item('16 min'), item('20 min'), item('∞ endless')],
    hourglass: null, roll: item('🎲 surprise me'), presets: [item('quick')],
    dock: [item('⚙ options', { id: 'options' }), item('how to play', { id: 'howto' }), item('🐛 report bug', { id: 'report', dim: true }),
      item('wake up (exit)', { id: 'exit', dim: true })],
    hint: '3 descents finished · click the hole to fall · hold ESC to wake up',
    ...extra,
  };
}
function makePresenter({ snap = {}, images, endSession, timers } = {}) {
  const xr = fakeXr();
  const source = fakeSource(snap);
  const imgs = images || WR.createImageCache((url, done) => done(null));
  const p = createXrWarren({ THREE, kit, xr, source, images: imgs, createCanvas: stubCanvas, endSession: endSession || (() => {}),
    setTimer: timers ? timers.set : (f, ms) => realSetTimeout(f, ms), clearTimer: timers ? timers.clear : (id) => clearTimeout(id) });
  p.setSource(source);
  return { p, xr, source };
}

test('mounts in rigLocked on start, every sheet at 1.4 to 1.8 m facing the player, and frees every texture on end', () => {
  const xr = fakeXr();
  const source = fakeSource({ visible: true, chrome: chromeRecord() });
  const before = textures.length;
  const inst = installXrWarren({ THREE, kit, xr, onSource: (fn) => { fn(source); return () => {}; }, createCanvas: stubCanvas,
    images: WR.createImageCache((u, d) => d(null)) });
  assert.equal(xr.rigLocked.children.length, 0, 'nothing in the world before the session');
  xr.emit('start');
  const P = inst.presenter.panels;
  for (const k of ['marquee', 'chips', 'sheet', 'dock']) {
    assert.equal(P[k].mesh.parent, xr.rigLocked, `${k} lives in rigLocked`);
    const d = P[k].mesh.position.length();
    assert.ok(d >= 1.4 - 1e-9 && d <= 1.8 + 1e-9, `${k} sits ${d.toFixed(2)} m out`);
  }
  assert.equal(xr.targets.length, 2, 'the setup sheet and the dock take the ray');
  for (let i = 0; i < 30; i++) xr.emit('frame', 1 / 72);
  assert.ok(P.sheet.mesh.visible && P.sheet.opacity > 0.99, 'the setup shows with the Warren');
  // the sheet sits low and centred, under the portal straight ahead
  assert.ok(P.sheet.mesh.position.y < 0 && Math.abs(P.sheet.mesh.position.x) < 1e-9);
  const made = textures.slice(before);
  xr.emit('end');
  assert.ok(made.length >= 4 && made.every((tx) => tx.disposed), 'every texture freed on end');
  assert.equal(xr.targets.length, 0);
  assert.equal(xr.rigLocked.children.length, 0);
  inst.dispose();
});

test('the setup sheet: FALL IN, difficulty with the lock marked, lengths, dice and presets all run their own press', () => {
  const ch = chromeRecord();
  const { p, xr, source } = makePresenter({ snap: { visible: true, chrome: ch } });
  xr.emit('start'); p.mount(); frames(p, 30);
  const S = p.panels.sheet;
  const labels = S.widgets.map(labelOf).filter(Boolean);
  for (const l of ['FALL IN', '↑ trigger the spiral (or here) to drop in' /* wave 12: the headset's word */, 'Gentle', 'Teasing', 'Inescapable 🔒', '4 min', '∞ endless',
    '🎲 surprise me', 'quick']) assert.ok(labels.includes(l), l);
  assert.equal(find(S, 'Inescapable 🔒').props.alpha, 0.45, 'the locked segment is marked like .is-locked');
  assert.equal(find(S, 'Gentle').props.bg, WR.WARREN_LOOK.segOn.bg, 'the picked one wears .is-on');
  // a ray press on a segment calls its record's press, and the press is captured
  const r = rayPress(S, find(S, 'Teasing'));
  assert.equal(r.down, true);
  assert.equal(ch.diffs[1].presses, 1);
  rayPress(S, find(S, 'FALL IN'));
  assert.equal(ch.fall.presses, 1);
  rayPress(S, find(S, 'quick'));
  assert.equal(ch.presets[0].presses, 1);
  rayPress(S, find(S, '🎲 surprise me'));
  assert.equal(ch.roll.presses, 1);
  // a press on an empty part of the sheet is not captured, so it goes on into the game
  assert.equal(S.onRay({ phase: 'down', uv: { x: 0.01, y: 0.01 }, pointerId: 2 }), false);
  // a press re-reads the live state next frame: the record's getters decide what is on
  ch.diffs[0].on = false; ch.diffs[1].on = true;
  p.tick(1 / 72);
  assert.equal(find(S, 'Teasing').props.bg, WR.WARREN_LOOK.segOn.bg);
  // the hint drops the keyboard clause; the waiting line replaces the controls
  const hintWidget = S.widgets.find((w) => w.kind === 'paint' && w.props.key && String(w.props.key).includes('descents finished'));
  assert.ok(hintWidget);
  assert.equal(hintWidget.props.key, '3 descents finished · trigger the hole to fall', 'wave 12: the headset names its trigger');
  source.send('chrome', { ...ch, waiting: 'she opens the hole…', fall: null, dropHint: null, diffs: [], lengths: [], roll: null, presets: [] });
  p.tick(1 / 72);
  assert.ok(find(S, 'she opens the hole…'));
  assert.ok(!find(S, 'FALL IN'));
  assert.ok(!S.widgets.some((w) => w.interactive), 'nothing to press while she opens the hole');
  p.unmount();
});

test('the Hourglass draws minus and plus, each a nudge in the slider\'s steps, and stops at its ends', () => {
  const hg = { value: 720, text: '12 min', min: 120, max: 7200, step: 30, nudges: [] };
  hg.nudge = (d) => { hg.nudges.push(d); hg.value += d * 30; hg.text = `${hg.value}s`; };
  const { p, xr } = makePresenter({ snap: { visible: true, chrome: chromeRecord({ hourglass: hg }) } });
  xr.emit('start'); p.mount(); frames(p, 30);
  const S = p.panels.sheet;
  rayPress(S, find(S, '+'));
  rayPress(S, find(S, '−'));
  rayPress(S, find(S, '+'));
  assert.deepEqual(hg.nudges, [1, -1, 1]);
  p.tick(1 / 72);
  assert.ok(S.widgets.some((w) => w.kind === 'text' && w.props.text === '750s'), 'the readout follows the live value');
  hg.value = 7200; p.handle('chrome', chromeRecord({ hourglass: hg })); p.tick(1 / 72);
  assert.equal(find(S, '+').interactive, false, 'plus rests at two hours');
  p.unmount();
});

test('the dock shows how to play and wake up only; wake up ends the session, then runs the DOM button', () => {
  const ch = chromeRecord();
  let ended = 0;
  const pending = [];
  const timers = { set: (f, ms) => { pending.push({ f, ms }); return pending.length; }, clear: (id) => { pending[id - 1] = null; } };
  const { p, xr } = makePresenter({ snap: { visible: true, chrome: ch }, endSession: () => { ended++; }, timers });
  xr.emit('start'); p.mount(); frames(p, 30);
  const D = p.panels.dock;
  assert.deepEqual(D.widgets.map(labelOf), ['how to play', 'wake up (exit)']);
  assert.equal(find(D, 'wake up (exit)').props.alpha, 0.6, 'dim like .wr-dock-btn--dim');
  rayPress(D, find(D, 'how to play'));
  assert.equal(ch.dock[1].presses, 1);
  rayPress(D, find(D, 'wake up (exit)'));
  assert.equal(ended, 1, 'the session is asked to end first');
  assert.equal(ch.dock[3].presses, 0, 'the DOM handler waits for the end');
  rayPress(D, find(D, 'wake up (exit)'));
  assert.equal(ended, 1, 'a second press while waking does nothing');
  xr.emit('end');
  assert.equal(ch.dock[3].presses, 1, 'then the DOM button runs, once');
  assert.equal(pending[0], null, 'the fallback timer is cleared');
  // a session that never reports its end still wakes, from the fallback timer
  const ch2 = chromeRecord();
  const pend2 = [];
  const t2 = { set: (f, ms) => { pend2.push({ f, ms }); return pend2.length; }, clear: () => {} };
  const b = makePresenter({ snap: { visible: true, chrome: ch2 }, endSession: () => {}, timers: t2 });
  b.xr.emit('start'); b.p.mount(); frames(b.p, 30);
  rayPress(b.p.panels.dock, find(b.p.panels.dock, 'wake up (exit)'));
  assert.equal(pend2[0].ms, WARREN_TIMING.wakeFallbackMs);
  pend2[0].f();
  assert.equal(ch2.dock[3].presses, 1);
  b.p.unmount();
});

test('the marquee: the logo art, its text fallback when it fails, and it yields while a station is open', () => {
  const ok = { width: 600, height: 300, naturalWidth: 600, naturalHeight: 300, complete: true };
  const loads = [];
  const images = WR.createImageCache((url, done) => loads.push({ url, done }));
  const { p, xr, source } = makePresenter({ snap: { visible: true, chrome: chromeRecord() }, images });
  xr.emit('start'); p.mount(); frames(p, 30);
  const W = p.widgets;
  assert.equal(W.logo.visible, false, 'nothing while the art loads');
  assert.equal(W.logoName.visible, false);
  loads[0].done(ok);
  p.tick(1 / 72);
  assert.equal(W.logo.visible, true);
  assert.equal(W.logo.props.image, ok);
  assert.equal(W.logoSub.props.key, 'the fall is the easy part.');
  // a failed logo shows the DOM's text fallback
  const fail = makePresenter({ snap: { visible: true, chrome: chromeRecord() } });
  fail.xr.emit('start'); fail.p.mount(); frames(fail.p, 2);
  assert.equal(fail.p.widgets.logoName.visible, true);
  assert.equal(fail.p.widgets.logoName.props.text, 'DOWN THE RABBIT HOLE');
  fail.p.unmount();
  // station open: the marquee fades out and the note says how to close it
  assert.ok(p.panels.marquee.opacity > 0.99);
  source.send('station', 'toybox');
  frames(p, 40);
  assert.equal(p.panels.marquee.opacity, 0);
  assert.ok(p.panels.sheet.widgets.some((w) => w.kind === 'paint' && w.props.key === STATION_NOTE));
  source.send('station', null);
  frames(p, 40);
  assert.ok(p.panels.marquee.opacity > 0.99);
  p.unmount();
});

test('chips: rank and wallets right-aligned, and a spend dips the chip like hubDrain', () => {
  const { p, xr, source } = makePresenter({ snap: { visible: true, chrome: chromeRecord() } });
  xr.emit('start'); p.mount(); frames(p, 30);
  const chips = p.widgets.chips;
  assert.deepEqual(chips.map((c) => c.props.text), ['Tempted', '✦ 120', '🪙 40']);
  assert.ok(chips[0].x < chips[1].x && chips[1].x < chips[2].x);
  assert.ok(Math.abs(chips[2].x + chips[2].w - p.panels.chips.width) < 1, 'flush right');
  source.send('chrome', chromeRecord({ chips: [{ text: 'Tempted', drain: false }, { text: '✦ 20', drain: true }, { text: '🪙 40', drain: false }] }));
  let low = 1;
  for (let i = 0; i < 80; i++) { p.tick(1 / 72); low = Math.min(low, chips[1].props.alpha); }
  assert.ok(low < 0.85 && low >= WARREN_TIMING.drainDip - 0.01, `dips to ${low}`);
  assert.equal(chips[1].props.alpha, 1, 'and comes back');
  assert.equal(chips[0].props.alpha, 1, 'only the spent chip dips');
  assert.equal(drainAlpha(0), 1);
  assert.ok(Math.abs(drainAlpha(0.28 * WARREN_TIMING.drainMs) - WARREN_TIMING.drainDip) < 1e-9);
  p.unmount();
});

test('unlock cards play one at a time, 4.5 s each on the frame clock, then free their textures', () => {
  const { p, xr, source } = makePresenter({ snap: { visible: true, chrome: chromeRecord() } });
  xr.emit('start'); p.mount(); frames(p, 2);
  source.send('unlockCard', { ribbon: 'HABIT TRAINED', accent: '156,232,160', title: 'Slow Fuses', desc: 'live bubbles burn longer.',
    flavor: 'patience is a kink.', context: 'always on from your next descent.', glyph: '⏳', art: 'https://ccp.art/upgrades/slow_fuses.png' });
  source.send('unlockCard', { ribbon: 'CAPSTONE REACHED', accent: '255,200,60', title: 'Deep', desc: 'x', glyph: '✦' });
  p.tick(1 / 72);
  const first = p.state.card;
  assert.ok(first && first.data.ribbon === 'HABIT TRAINED');
  assert.equal(first.panel.mesh.parent, xr.rigLocked);
  const d = first.panel.mesh.position.length();
  assert.ok(d >= 1.4 && d <= 1.8);
  let prev = 0, maxStep = 0;
  for (let ms = 0; ms < 4400; ms += 1000 / 72) {
    p.tick(1 / 72);
    if (p.state.card !== first) break;
    maxStep = Math.max(maxStep, Math.abs(first.panel.opacity - prev)); prev = first.panel.opacity;
  }
  assert.equal(p.state.card, first, 'still the first card before 4.5 s');
  assert.ok(maxStep < 0.1, 'it eases in, never pops');
  frames(p, 40);
  assert.notEqual(p.state.card, first, 'the next card follows after 4.8 s');
  assert.equal(first.panel.texture.disposed, true);
  assert.equal(p.state.card.data.ribbon, 'CAPSTONE REACHED');
  // a descent starting (the Warren hides) eases the card on show out at once
  const second = p.state.card;
  source.send('visible', false);
  frames(p, 30);
  assert.equal(p.state.card, null);
  assert.equal(second.panel.texture.disposed, true);
  source.send('visible', true);
  // the card's text: ribbon, title, the arrowed context
  const texts = drawn.map((x) => x.text);
  assert.ok(texts.includes('HABIT TRAINED') && texts.some((s) => s.includes('→')));
  p.unmount();
  assert.equal(p.state.card, null);
});

test('the intro modal is a gate: the chrome steps back and the one button runs the DOM button', () => {
  const ch = chromeRecord();
  const go = item('i understand. take me down', { id: 'go' });
  const intro = { kind: 'intro', hero: 'https://ccp.art/guide/intro.png', title: '🐇 DOWN THE RABBIT HOLE',
    sub: 'you don’t have to understand it. you just have to fall.', go,
    rules: [
      { glyph: '🫧', color: '255,208,232', verb: 'LEFT-CLICK', head: 'pop the treats. ', rest: 'a click is enough. they feed your streak.' },
      { glyph: '◉', color: '255,210,40', verb: 'PRESS & HOLD', head: 'hold the burning ones. ', rest: 'press and keep pressing until they snap. let one finish its trance and it goes off.' },
      { glyph: '🌊', color: '122,224,255', verb: 'RIGHT-CLICK', head: 'ripple the water. ', rest: 'a right-click near the bubbles sends out a wave — treats pop, trances snap, rabbits go flying. it spends 30 focus, no cooldown — chain them while your focus holds.' },
      { glyph: '🐇', color: '255,105,180', verb: null, head: 'follow the white rabbit. ', rest: 'everything else down there is yours to find out.' },
    ] };
  const { p, xr, source } = makePresenter({ snap: { visible: true, chrome: ch } });
  xr.emit('start'); p.mount(); frames(p, 30);
  source.send('modal', intro);
  frames(p, 40);
  const M = p.panels.modal.panel;
  assert.ok(p.panels.modal.laidOutH <= WR.WARREN_SIZE.modal.maxH, `the whole invitation fits (${p.panels.modal.laidOutH} px)`);
  assert.equal(M.mesh.parent, xr.rigLocked);
  const d = M.mesh.position.length();
  assert.ok(d >= 1.4 - 1e-9 && d <= 1.8, 'the modal sits 1.4 m out');
  assert.ok(M.opacity > 0.99);
  for (const k of ['sheet', 'dock', 'chips', 'marquee']) assert.equal(p.panels[k].mesh.visible, false, `${k} steps back behind the gate`);
  assert.ok(xr.targets.some((t) => t.object3D === M.mesh), 'the modal takes the ray');
  const btn = find(M, 'i understand. take me down');
  assert.ok(btn && btn.y + btn.h <= M.height, 'the way on is on the sheet');
  rayPress(M, btn);
  assert.equal(go.presses, 1);
  source.send('modal', null);
  frames(p, 40);
  assert.equal(p.panels.modal, null);
  assert.ok(p.panels.sheet.mesh.visible, 'the chrome comes back');
  p.unmount();
});

test('how to play in the headset: back hidden on the first card, next and done run the DOM buttons, every card fits', () => {
  const { p, xr, source } = makePresenter({ snap: { visible: true, chrome: chromeRecord() } });
  xr.emit('start'); p.mount(); frames(p, 2);
  HOWTO_CARDS.forEach((card, i) => {
    const back = item('‹  BACK', { id: 'back', shown: i > 0 });
    const next = item(i < HOWTO_CARDS.length - 1 ? 'NEXT  ›' : 'DONE', { id: 'next' });
    source.send('modal', { kind: 'howto', step: i, count: HOWTO_CARDS.length, stepText: `STEP ${i + 1} / ${HOWTO_CARDS.length}`,
      card, image: `https://ccp.art/howto/${card.image}.png`, back, next });
    p.tick(1 / 72);
    const rec = p.panels.modal;
    const M = rec.panel;
    assert.ok(rec.laidOutH <= WR.WARREN_SIZE.modal.maxH, `card ${i + 1} fits (${rec.laidOutH} px)`);
    assert.equal(!!find(M, '‹  BACK'), i > 0);
    rayPress(M, find(M, next.label));
    assert.equal(next.presses, 1);
    if (i > 0) { rayPress(M, find(M, '‹  BACK')); assert.equal(back.presses, 1); }
  });
  p.unmount();
});

test('an overlong modal keeps its way on: the buttons stay at the foot', () => {
  const { p, xr, source } = makePresenter({ snap: { visible: true, chrome: chromeRecord() } });
  xr.emit('start'); p.mount(); frames(p, 2);
  const long = { title: 'x', image: 'n', lines: [{ body: 'word '.repeat(2000) }] };
  source.send('modal', { kind: 'howto', step: 0, count: 1, stepText: 'STEP 1 / 1', card: long, image: null,
    back: item('‹  BACK', { shown: false }), next: item('DONE') });
  p.tick(1 / 72);
  const M = p.panels.modal.panel;
  assert.equal(M.height, WR.WARREN_SIZE.modal.maxH);
  const done = find(M, 'DONE');
  assert.ok(done && done.y >= 0 && done.y + done.h <= M.height);
  p.unmount();
});

test('legibility: nothing the Warren draws in the headset is under the kit\'s 1.1 degree floor', () => {
  drawn.length = 0;
  const hg = { value: 720, text: '12 min', min: 120, max: 7200, step: 30, nudge() {} };
  const { p, xr, source } = makePresenter({ snap: { visible: true, chrome: chromeRecord({ hourglass: hg }), station: 'dials' } });
  xr.emit('start'); p.mount(); frames(p, 40);
  source.send('unlockCard', { ribbon: 'R', accent: '1,2,3', title: 'T', desc: 'd', flavor: 'f', context: 'c', glyph: 'g' });
  source.send('modal', { kind: 'howto', step: 1, count: 5, stepText: 'STEP 2 / 5', card: HOWTO_CARDS[1], image: null,
    back: item('‹  BACK', { shown: true }), next: item('NEXT  ›') });
  frames(p, 40);
  for (const k of ['marquee', 'chips', 'sheet', 'dock']) p.panels[k].redraw();
  p.panels.modal.panel.redraw();
  p.state.card.panel.redraw();
  assert.ok(drawn.length > 30);
  const floor = kit.textPx('small');
  const small = drawn.filter((x) => x.px > 0 && x.px < floor);
  assert.deepEqual(small, [], `every line is at least ${floor} px (1.1 degrees)`);
  p.unmount();
});

test('calm: every panel eases in and out over 300 ms and nothing jumps in one frame', () => {
  const { p, xr, source } = makePresenter({ snap: { visible: false, chrome: chromeRecord() } });
  xr.emit('start'); p.mount();
  let maxStep = 0;
  let prev = p.panels.sheet.opacity;
  source.send('visible', true);
  for (let i = 0; i < 40; i++) { p.tick(1 / 72); maxStep = Math.max(maxStep, Math.abs(p.panels.sheet.opacity - prev)); prev = p.panels.sheet.opacity; }
  assert.ok(p.panels.sheet.opacity > 0.99);
  source.send('visible', false);
  for (let i = 0; i < 40; i++) { p.tick(1 / 72); maxStep = Math.max(maxStep, Math.abs(p.panels.sheet.opacity - prev)); prev = p.panels.sheet.opacity; }
  assert.equal(p.panels.sheet.opacity, 0);
  assert.equal(p.panels.sheet.mesh.visible, false, 'a hidden sheet takes no ray');
  assert.ok(maxStep < 0.12, `largest step ${maxStep.toFixed(3)}`);
  p.unmount();
});

test('the hint line drops only the keyboard\'s hold-ESC clause', () => {
  // wave 12: the hint also names the headset's trigger where the page says click
  assert.equal(headsetHint('3 descents finished · click the hole to fall · hold ESC to wake up'), '3 descents finished · trigger the hole to fall');
  assert.equal(headsetHint('your first descent is a gentle one. she’ll show you the verbs. click the hole to fall.'),
    'your first descent is a gentle one. she’ll show you the verbs. trigger the hole to fall.');
  assert.equal(headsetHint(null), '');
});

test('the text helpers wrap the DOM\'s **bold** spans at full size', () => {
  const ctx = stubCanvas(8, 8).getContext();
  assert.deepEqual(WR.parseBold('a **b** c'), [{ text: 'a ', bold: false }, { text: 'b', bold: true }, { text: ' c', bold: false }]);
  const lines = WR.wrapRuns(ctx, WR.parseBold('one two **three four** five six seven'), { px: 20, maxW: 120 });
  assert.ok(lines.length > 1);
  for (const ln of lines) assert.ok(ln.w <= 120 + 1e-9, 'no line wider than the box');
  const all = lines.map((l) => l.parts.map((x) => x.text).join('')).join(' ');
  assert.equal(all.replace(/\s+/g, ' '), 'one two three four five six seven');
  assert.ok(lines.some((l) => l.parts.some((x) => x.bold && x.text.includes('three'))));
  assert.equal(WR.clipText(ctx, 'abcdefghijkl', '700 20px x', 60).endsWith('…'), true);
  const { places, rows } = WR.rowLayout([100, 100, 100], 250, 10);
  assert.equal(rows, 2);
  assert.equal(places[2].row, 1);
});

test('layout: every Warren surface sits 1.4 to 1.8 m out, never nearer than 0.6 m', () => {
  for (const [k, v] of Object.entries(WARREN_LAYOUT)) {
    assert.ok(v.distanceM >= 1.4 && v.distanceM <= 1.8, k);
  }
});

// ---------------- wave 10 (lane M): the main menu, the niche pick, skip the tutorial, options by ray ----------------
const { MENU_COPY, MENU_LAYOUT, pickerToggle, menuFromRegistry } = await import('../game/xrWarren.js');
const { NICHE_COPY, nicheGrid } = await import('../engine/xr/ui/nicheCard.js');
const hostMenuMod = await import('../engine/xr/ui/hostMenu.js');

const SIX = ['trance', 'bimbo', 'sissy', 'drone', 'goon', 'chastity'];
/** A fake of webhost/packs.js with a table of n (the shapes the contract fixes), recording every choosePack. */
function fakePacks(n = 6, chosen = null) {
  const PACKS = SIX.slice(0, n).map((id) => ({ id, name: id, blurb: `a dry line about ${id}, long enough that it has to wrap at least once.` }));
  let cur = chosen;
  const subs = new Set();
  const picks = [];
  return {
    PACKS, picks,
    chosenPackId: () => cur,
    currentPack: () => PACKS.find((p) => p.id === (cur || 'trance')) || PACKS[0],
    choosePack(id) { const p = PACKS.find((x) => x.id === id) || PACKS[0]; cur = p.id; picks.push(p.id); for (const f of [...subs]) f(p); return p; },
    onPack(fn) { subs.add(fn); return () => subs.delete(fn); },
  };
}
/** A fake of the browser host's menu calls: the tutorial ahead until skipped. */
function fakeMenu(open = true) {
  const subs = new Set();
  const m = { open, skips: 0,
    tutorialOpen: () => m.open,
    skipTutorial() { if (!m.open) return false; m.open = false; m.skips++; for (const f of [...subs]) f(); return true; },
    onChange(fn) { subs.add(fn); return () => subs.delete(fn); },
    reopen() { m.open = true; for (const f of [...subs]) f(); } };
  return m;
}
function makeMenuPresenter({ packs = null, menu = null, openOptions = null, snap = null } = {}) {
  const xr = fakeXr();
  const source = fakeSource(snap || { visible: true, chrome: chromeRecord() });
  const p = createXrWarren({ THREE, kit, xr, source, images: WR.createImageCache((u, d) => d(null)), createCanvas: stubCanvas,
    endSession: () => {}, packs, menu, openOptions });
  p.setSource(source);
  return { p, xr, source };
}
const dockLabels = (p) => p.panels.dock.widgets.map(labelOf);

test('the niche card is the first thing the menu shows while no niche was chosen: six packs, two columns of three', () => {
  const packs = fakePacks(6, null);
  const { p, xr } = makeMenuPresenter({ packs });
  xr.emit('start'); p.mount(); frames(p, 40);
  assert.equal(p.niche.open, true, 'asked at once');
  assert.equal(p.niche.first, true);
  const N = p.nichePanel;
  assert.ok(N && N.mesh.parent === xr.rigLocked && N.opacity > 0.99, 'the card is up in rigLocked');
  const d = N.mesh.position.length();
  assert.ok(d >= 1.4 - 1e-9 && d <= 1.8, `the card sits ${d.toFixed(2)} m out`);
  assert.ok(xr.targets.some((t) => t.object3D === N.mesh), 'the card takes the ray');
  for (const k of ['sheet', 'dock', 'chips', 'marquee']) assert.equal(p.panels[k].mesh.visible, false, `${k} steps back while it asks`);
  const cells = N.widgets.filter((w) => w.interactive);
  assert.deepEqual(cells.map((w) => w.packId), SIX, 'every pack, in the table order');
  assert.deepEqual(nicheGrid(6), { cols: 2, rows: 3 });
  assert.equal(new Set(cells.map((w) => w.x)).size, 2, 'two columns');
  assert.equal(new Set(cells.map((w) => w.y)).size, 3, 'three rows');
  for (const w of cells) assert.ok(w.x >= 0 && w.y >= 0 && w.x + w.w <= N.width && w.y + w.h <= N.height, `${w.packId} sits on the card`);
  assert.ok(!cells.some((w) => w.props.bg === WR.WARREN_LOOK.segOn.bg), 'a first ask marks no pack as in force');
  // every name and blurb is drawn at or over the 1.1 degree floor, the title and the line under it too
  drawn.length = 0;
  N.redraw();
  const texts = drawn.map((x) => x.text).join(' | ');
  for (const id of SIX) assert.ok(texts.includes(id), `${id} is on the card`);
  assert.ok(texts.includes(NICHE_COPY.title));
  assert.ok(drawn.every((x) => x.px >= kit.textPx('small')), 'nothing under 1.1 degrees');
  p.unmount();
});

test('one press on a cell chooses that pack and the card goes; the dock then shows the niche and reopens the same card', () => {
  const packs = fakePacks(6, null);
  const { p, xr } = makeMenuPresenter({ packs });
  xr.emit('start'); p.mount(); frames(p, 40);
  const N = p.nichePanel;
  const bimbo = N.widgets.find((w) => w.packId === 'bimbo');
  const r = rayPress(N, bimbo);
  assert.equal(r.down, true, 'the press is the card\'s');
  assert.deepEqual(packs.picks, ['bimbo'], 'choosePack(id), once');
  assert.equal(p.niche.open, false);
  frames(p, 40);
  assert.equal(p.nichePanel, null);
  assert.equal(xr.targets.some((t) => t.object3D === N.mesh), false, 'the card no longer takes the ray');
  assert.equal(N.material.disposed, true, 'faded out and freed');
  assert.ok(p.panels.sheet.mesh.visible, 'the menu comes back');
  assert.equal(dockLabels(p)[0], MENU_COPY.niche('bimbo'), 'the dock names the niche in force');
  // the niche row reopens the card with the pack in force marked; a press on it keeps it and closes the card
  rayPress(p.panels.dock, find(p.panels.dock, MENU_COPY.niche('bimbo')));
  frames(p, 40);
  assert.equal(p.niche.open, true);
  assert.equal(p.niche.first, false);
  const N2 = p.nichePanel;
  assert.equal(N2.widgets.find((w) => w.packId === 'bimbo').props.bg, WR.WARREN_LOOK.segOn.bg, 'the pack in force is marked');
  rayPress(N2, N2.widgets.find((w) => w.packId === 'chastity'));
  assert.deepEqual(packs.picks, ['bimbo', 'chastity']);
  frames(p, 40);
  assert.equal(dockLabels(p)[0], MENU_COPY.niche('chastity'));
  // a niche already chosen: the card is not asked again on the next session
  p.unmount();
  xr.emit('end'); xr.emit('start'); p.mount(); frames(p, 40);
  assert.equal(p.niche.open, false, 'a chosen niche is never asked again');
  p.unmount();
});

test('the niche card waits for the Warren and goes with it when a descent begins', () => {
  const packs = fakePacks(6, null);
  const { p, xr, source } = makeMenuPresenter({ packs, snap: { visible: false, chrome: chromeRecord() } });
  xr.emit('start'); p.mount(); frames(p, 20);
  assert.equal(p.niche.open, false, 'mid-descent nothing is asked');
  source.send('visible', true);
  frames(p, 40);
  assert.equal(p.niche.open, true, 'asked when the menu comes up');
  source.send('visible', false);
  frames(p, 40);
  assert.equal(p.niche.open, false);
  assert.equal(p.nichePanel, null);
  p.unmount();
});

test('one column for up to three packs, and the table of one on the base fits', () => {
  assert.deepEqual(nicheGrid(1), { cols: 1, rows: 1 });
  assert.deepEqual(nicheGrid(3), { cols: 1, rows: 3 });
  assert.deepEqual(nicheGrid(4), { cols: 2, rows: 2 });
  const { p, xr } = makeMenuPresenter({ packs: fakePacks(1, null) });
  xr.emit('start'); p.mount(); frames(p, 40);
  const cells = p.nichePanel.widgets.filter((w) => w.interactive);
  assert.equal(cells.length, 1);
  p.unmount();
});

test('skip the tutorial: a dock row while it is ahead, one press asks the host, and the row goes', () => {
  const menu = fakeMenu(true);
  const { p, xr } = makeMenuPresenter({ menu, packs: fakePacks(6, 'trance') });
  xr.emit('start'); p.mount(); frames(p, 40);
  assert.deepEqual(dockLabels(p).slice(0, 2), [MENU_COPY.niche('trance'), MENU_COPY.skip]);
  rayPress(p.panels.dock, find(p.panels.dock, MENU_COPY.skip));
  assert.equal(menu.skips, 1);
  frames(p, 2);
  assert.ok(!dockLabels(p).includes(MENU_COPY.skip), 'gone once the save took it');
  // a replay (reset-onboarding) brings the tutorial back, and the row with it
  menu.reopen();
  frames(p, 2);
  assert.ok(dockLabels(p).includes(MENU_COPY.skip));
  p.unmount();
});

test('the hint drops her promise to show the verbs once the tutorial is skipped, and wraps instead of cutting', () => {
  const first = 'your first descent is a gentle one. she’ll show you the verbs. click the hole to fall.';
  assert.equal(headsetHint(first, { tutorial: false }), 'trigger the hole to fall.');   // wave 12: the headset's word
  assert.equal(headsetHint(first, { tutorial: true }), first.replace('click', 'trigger'));
  const menu = fakeMenu(true);
  const { p, xr, source } = makeMenuPresenter({ menu, snap: { visible: true, chrome: chromeRecord({ hint: first }) } });
  xr.emit('start'); p.mount(); frames(p, 10);
  drawn.length = 0;
  p.panels.sheet.redraw();
  const before = drawn.map((x) => x.text).join(' ');
  assert.ok(before.includes('verbs') && before.includes('fall.'), 'the whole hint is drawn, nothing cut');
  assert.ok(!drawn.some((x) => x.text.endsWith('…')), 'no ellipsis');
  menu.skipTutorial();
  source.send('chrome', chromeRecord({ hint: first }));
  frames(p, 2);
  drawn.length = 0;
  p.panels.sheet.redraw();
  const after = drawn.map((x) => x.text).join(' ');
  assert.ok(!after.includes('verbs') && after.includes('trigger the hole to fall.'));
  p.unmount();
});

test('options: a dock row that opens the headset\'s own option picker by ray', () => {
  let opened = 0;
  const { p, xr } = makeMenuPresenter({ openOptions: () => { opened++; } });
  xr.emit('start'); p.mount(); frames(p, 40);
  assert.deepEqual(dockLabels(p), [MENU_COPY.options, 'how to play', 'wake up (exit)']);
  rayPress(p.panels.dock, find(p.panels.dock, MENU_COPY.options));
  assert.equal(opened, 1);
  p.unmount();
  // the toggle reaches the session's live picker only while presenting, and opens it with no owning hand
  const calls = [];
  const picker = { toggle: (h) => { calls.push(h); return true; } };
  const session = { installXR: (o) => { assert.deepEqual(o, {}); return { hands: { picker } }; } };
  const fx = { presenting: false };
  const tog = pickerToggle(session, fx);
  assert.equal(tog(), false, 'no session, no picker');
  fx.presenting = true;
  assert.equal(tog(), true);
  assert.deepEqual(calls, [null]);
  assert.equal(pickerToggle({ installXR: () => { throw new Error('x'); } }, fx)(), false, 'a fault leaves the menu as it was');
});

test('the dock: the menu rows on top, then how to play and wake up, every row on the panel, all 1.4 to 1.8 m out', () => {
  const { p, xr } = makeMenuPresenter({ packs: fakePacks(6, 'chastity'), menu: fakeMenu(true), openOptions: () => {} });
  xr.emit('start'); p.mount(); frames(p, 40);
  const D = p.panels.dock;
  assert.deepEqual(dockLabels(p), [MENU_COPY.niche('chastity'), MENU_COPY.skip, MENU_COPY.options, 'how to play', 'wake up (exit)']);
  for (const w of D.widgets) assert.ok(w.y + w.h <= D.height && w.x + w.w <= D.width, `${labelOf(w)} fits the dock`);
  for (const w of D.widgets) {
    const font = WR.fontStr(kit.textPx('small'), 600);
    assert.ok(WR.measure(D.ctx, labelOf(w), font) <= w.w, `${labelOf(w)} is not cut`);
  }
  const dist = D.mesh.position.length();
  assert.ok(dist >= 1.4 - 1e-9 && dist <= 1.8 + 1e-9);
  assert.ok(D.mesh.position.x < 0, 'left of the setup sheet');
  assert.equal(MENU_LAYOUT.dock.topEl, WARREN_LAYOUT.sheet.topEl, 'its top edge level with the sheet\'s');
  assert.ok(MENU_LAYOUT.niche.distanceM >= 1.4 && MENU_LAYOUT.niche.distanceM <= 1.8);
  p.unmount();
});

test('the host menu registry: a provider lent, read through the adapter, told of every change', () => {
  const seen = [];
  const off = hostMenuMod.onHostMenu((prov) => seen.push(!!prov));
  let open = true;
  const withdraw = hostMenuMod.provideHostMenu({ tutorialOpen: () => open, skipTutorial: () => { open = false; return true; } });
  const m = menuFromRegistry(hostMenuMod);
  assert.equal(m.tutorialOpen(), true);
  let told = 0;
  const off2 = m.onChange(() => { told++; });
  assert.equal(m.skipTutorial(), true);
  hostMenuMod.hostMenuChanged();
  assert.equal(told, 1);
  assert.equal(m.tutorialOpen(), false);
  withdraw();
  assert.equal(m.tutorialOpen(), false, 'no provider reads as nothing ahead');
  assert.equal(m.skipTutorial(), false);
  off(); off2();
  assert.deepEqual(seen.slice(0, 1), [true]);
});

test('rule zero for wave 10: the new menu files load only behind the web host', () => {
  const warrenSrc = read('game/warren.js');
  assert.ok(/if \(!seamOn \|\| headsetLoad\) return;\s*headsetLoad = import\('\.\/xrWarren\.js'\)/.test(warrenSrc), 'xrWarren still loads only behind seamOn');
  const loaders = ['game/', 'engine/', 'shared/', ''].flatMap((d) => fs.readdirSync(path.join(here, '..', d), { recursive: d !== '' })
    .filter((f) => String(f).endsWith('.js')).map((f) => path.join(d, String(f))));
  for (const f of loaders) {
    const rel = f.replace(/\\/g, '/');
    if (rel === 'game/xrWarren.js' || rel.startsWith('webhost/')) continue;
    const src = read(f);
    assert.ok(!/import\b[^;]*nicheCard/.test(src), `${rel} does not load the niche card`);
    assert.ok(!/import\b[^;]*hostMenu/.test(src), `${rel} does not load the host menu seam`);
  }
  // the guide's skip listener is registered only on the web page with the browser host
  const guide = read('game/cheshireGuide.js');
  assert.ok(/const skipOn = !isHosted && hostMode === 'web'/.test(guide));
  assert.ok(/if \(skipOn\) window\.addEventListener\(TUTORIAL_SKIP_EVENT, onSkip\)/.test(guide));
  assert.equal((guide.match(/\.addEventListener\(/g) || []).length, 1, 'no other listener added to the guide');
  assert.ok(/const TUTORIAL_SKIP_EVENT = 'dtrh:tutorial-skip';/.test(guide));
  assert.ok(/export const TUTORIAL_SKIP_EVENT = 'dtrh:tutorial-skip';/.test(read('webhost/meta.js')), 'the host fires the same name');
});
