import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

/* The headset run HUD (VR wave 1, lane C): game/xrHud.js reads the DOM run HUD's own calls through the observer
 * seam in game/chaosHud.js, mounts in xr.headLocked on 'start', ticks on the session's 'frame' and unmounts on
 * 'end'. Proven with a fake xr, a fake THREE, a stub canvas and a small fake DOM for the real chaosHud; nothing
 * here can say how it looks or reads inside a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');

// ---- a small fake DOM, enough for createChaosHud (no webview host: the page is not hosted) ----
class FakeEl {
  constructor(tag) {
    this.tagName = String(tag).toUpperCase(); this.children = []; this.parentNode = null; this.className = ''; this.textContent = '';
    this.title = ''; this.hidden = false; this.dataset = {}; this.attrs = {}; this.listeners = {};
    const cls = new Set();
    this.classList = {
      add: (...c) => c.forEach((x) => cls.add(x)), remove: (...c) => c.forEach((x) => cls.delete(x)),
      contains: (c) => cls.has(c), toggle: (c, f) => { const on = f === undefined ? !cls.has(c) : !!f; if (on) cls.add(c); else cls.delete(c); return on; },
    };
    const style = { setProperty(k, v) { style[k] = v; } };
    this.style = style;
  }
  set innerHTML(v) { this.children = []; }
  get firstChild() { return this.children[0] || null; }
  get childElementCount() { return this.children.length; }
  get offsetWidth() { return 0; }
  appendChild(c) { c.parentNode = this; this.children.push(c); return c; }
  append(...c) { c.forEach((x) => this.appendChild(x)); }
  insertBefore(c) { c.parentNode = this; this.children.unshift(c); return c; }
  remove() { if (this.parentNode) this.parentNode.children = this.parentNode.children.filter((x) => x !== this); this.parentNode = null; }
  setAttribute(k, v) { this.attrs[k] = v; }
  addEventListener(t, f) { (this.listeners[t] ||= []).push(f); }
  removeEventListener() {}
  getBoundingClientRect() { return { left: 0, top: 0, width: 0, height: 0 }; }
}
const fakeWindow = new EventTarget();
Object.assign(fakeWindow, { innerWidth: 1280, innerHeight: 720, setTimeout: () => 0, clearTimeout: () => {}, setInterval: () => 0, clearInterval: () => {} });
globalThis.window = fakeWindow;
globalThis.document = { createElement: (t) => new FakeEl(t), documentElement: new FakeEl('html'), body: new FakeEl('body') };
globalThis.requestAnimationFrame = () => 0;
globalThis.cancelAnimationFrame = () => {};

const { createChaosHud, onChaosHud } = await import('../game/chaosHud.js');
const { createXrHud, installXrHud, HUD_LAYOUT, TIMING, heartsLine, lifeAlpha } = await import('../game/xrHud.js');
const kit = await import('../engine/xr/ui/index.js');

// ---- fake THREE + stub canvas (same shape as xr-ui.test.mjs) ----
class V3 { constructor(x = 0, y = 0, z = 0) { this.x = x; this.y = y; this.z = z; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } length() { return Math.hypot(this.x, this.y, this.z); } }
class Euler { constructor() { this.x = 0; this.y = 0; this.z = 0; this.order = 'XYZ'; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Object3D {
  constructor() { this.position = new V3(); this.rotation = new Euler(); this.scale = new V3(1, 1, 1); this.visible = true; this.userData = {}; this.children = []; this.parent = null; }
  add(o) { o.parent = this; this.children.push(o); }
  remove(o) { this.children = this.children.filter((c) => c !== o); o.parent = null; }
}
const THREE = {
  SRGBColorSpace: 'srgb', LinearMipmapLinearFilter: 1008,
  CanvasTexture: class { constructor(img) { this.image = img; this.uploads = 0; } set needsUpdate(v) { if (v) this.uploads++; } dispose() { this.disposed = true; } },
  MeshBasicMaterial: class { constructor(o) { Object.assign(this, { opacity: 1 }, o); } dispose() { this.disposed = true; } },
  PlaneGeometry: class { constructor(w, h) { this.parameters = { width: w, height: h }; } dispose() { this.disposed = true; } },
  Mesh: class extends Object3D { constructor(g, m) { super(); this.geometry = g; this.material = m; } },
  Group: class extends Object3D {},
};
function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, filter: 'none', letterSpacing: '0px',
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText() {}, drawImage() {}, stroke() {}, fill() {}, clearRect() {},
    createLinearGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, closePath() {}, clip() {}, translate() {}, rotate() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}

/** A fake of the engine/xr/session.js contract: on/emit, the rig groups, addRayTarget. */
function fakeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const targets = [];
  const rig = new THREE.Group();
  const headLocked = new THREE.Group();
  rig.add(headLocked);
  return {
    offered: true, presenting: false, rig, headLocked, rigLocked: new THREE.Group(), head: new Object3D(), speedScale: 0.6, targets,
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); },
    emit(ev, arg) { if (ev === 'start') this.presenting = true; if (ev === 'end') this.presenting = false; for (const f of [...subs[ev]]) f(arg); },
    subs,
    addRayTarget(t) { targets.push(t); return () => { const i = targets.indexOf(t); if (i >= 0) targets.splice(i, 1); }; },
  };
}
/** A fake of the chaos HUD seam. */
function fakeSource(snap = {}) {
  const watchers = new Set();
  let clicks = 0;
  return {
    observe(fn) { watchers.add(fn); return () => watchers.delete(fn); },
    snapshot: () => ({ st: null, visible: true, hidden: false, picks: [], habits: [], loadout: [], clock: false, toys: [], gold: 0, weather: null, biome: null, ...snap }),
    clickWeather() { clicks++; },
    get clicks() { return clicks; },
    send(type, data) { for (const f of watchers) f(type, data); },
    get watching() { return watchers.size; },
  };
}
const ST = { score: 1234.5, emotes: 120, totalMult: 2.4, combo: 26, focus: 12, elapsedSec: 75, runDurationSec: 960,
  waveIndex: 2, waveCount: 4, rippleCost: 30, shields: 2, startingShields: 3, collarSaves: 1, heat: 0.5 };
const frames = (hud, n, dt = 1 / 72) => { for (let i = 0; i < n; i++) hud.tick(dt); };
const make = (source, win = new EventTarget()) => createXrHud({ THREE, kit, xr: fakeXr(), source, win, loadImage: () => null, createCanvas: stubCanvas });

// ---- the seam in chaosHud.js ----
test('the DOM HUD tells its watchers what it renders, and keeps rendering it the same way', () => {
  const hudRoot = new FakeEl('div');
  let wxClicks = 0;
  const hud = createChaosHud(hudRoot, { onWeatherClick: () => wxClicks++ });
  const heard = [];
  const off = hud.observe((type, data) => heard.push([type, data]));
  hud.setVisible(true);
  hud.update(ST);
  hud.announce('CHAMBER II', 'depth', 2000, { subText: 'fear' });
  hud.toast('a quiet line');
  hud.bumpGold(5, 40);
  hud.setPicks([{ id: 'x', name: 'X' }]);
  hud.setClock(true);
  hud.setWeather({ glyph: '☁', name: 'MIST', rerollable: false });
  hud.clickWeather();
  assert.equal(wxClicks, 0, 'no reroll offered: the headset button does nothing, like the DOM chip');
  hud.setWeather({ glyph: '☁', name: 'MIST', rerollable: true });
  hud.clickWeather();
  assert.equal(wxClicks, 1);
  const types = heard.map(([t]) => t);
  for (const t of ['visible', 'update', 'announce', 'toast', 'gold', 'picks', 'clock', 'weather']) assert.ok(types.includes(t), t);
  assert.equal(heard.find(([t]) => t === 'update')[1], ST, 'the same state object the DOM rendered');
  assert.deepEqual(heard.find(([t]) => t === 'gold')[1], { delta: 5, total: 40 });
  // the DOM side still rendered: the multiplier text sits in the badge as before
  const all = []; const walk = (e) => { all.push(e); e.children.forEach(walk); }; walk(hudRoot);
  assert.ok(all.some((e) => e.className === 'cf-mult-hero' && e.textContent === '×2.4'));
  assert.ok(all.some((e) => e.className === 'cf-toast' && e.textContent === 'a quiet line'));
  const snap = hud.snapshot();
  assert.equal(snap.st, ST);
  assert.equal(snap.visible, true);
  assert.equal(snap.clock, true);
  assert.equal(snap.gold, 40);
  off();
  const n = heard.length;
  hud.toast('unheard');
  assert.equal(heard.length, n, 'unsubscribed');
  hud.observe(() => { throw new Error('a broken watcher'); });
  assert.doesNotThrow(() => hud.toast('still fine'));
  hud.dispose();
});

test('onChaosHud hands over the live HUD and null once it is disposed', () => {
  const seen = [];
  const off = onChaosHud((h) => seen.push(h));
  const hud = createChaosHud(new FakeEl('div'), {});
  assert.equal(seen.at(-1), hud);
  hud.dispose();
  assert.equal(seen.at(-1), null);
  off();
});

test('inside the desktop app the headset module is never loaded', () => {
  const src = read('game/chaosHud.js');
  assert.match(src, /import \{ isHosted \} from '\.\.\/bridge\.js';/);
  assert.match(src, /if \(isHosted \|\| headsetLoad\) return;/);
  assert.equal((src.match(/import\('\.\/xrHud\.js'\)/g) || []).length, 1, 'one dynamic import, behind the guard');
  const xrSrc = read('game/xrHud.js');
  assert.ok(!/document\.|innerHTML|appendChild/.test(xrSrc), 'the headset HUD adds no DOM');
  assert.ok(!/requestAnimationFrame|setTimeout|setInterval/.test(xrSrc.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/.*$/gm, '')),
    'all headset timing runs on the session frame clock');
});

// ---- lifecycle against the xr contract ----
test("installXrHud mounts in xr.headLocked on 'start', ticks on 'frame' and leaves nothing behind on 'end'", () => {
  const xr = fakeXr();
  const src = fakeSource({ st: ST });
  let give = null;
  const inst = installXrHud({ THREE, kit, xr, onHud: (fn) => { give = fn; return () => {}; }, win: new EventTarget(), loadImage: () => null, createCanvas: stubCanvas });
  give(src);
  assert.equal(xr.headLocked.children.length, 0, 'nothing before a session');
  assert.equal(xr.subs.frame.size, 0);
  xr.emit('start');
  const hud = inst.hud();
  assert.equal(xr.headLocked.children.length, Object.keys(hud.panels).length);
  assert.equal(xr.targets.length, 1, 'the kit panel (weather chip) is a ray target');
  assert.equal(xr.subs.frame.size, 1);
  assert.equal(src.watching, 1);
  const textures = Object.values(hud.panels).map((p) => p.texture);
  xr.emit('frame', 1 / 72);
  assert.equal(hud.panels.stats.mesh.visible, true, 'the stats panel shows while the run HUD is up');
  xr.emit('end');
  assert.equal(xr.headLocked.children.length, 0);
  assert.equal(xr.targets.length, 0);
  assert.equal(xr.subs.frame.size, 0);
  assert.equal(src.watching, 0);
  assert.ok(textures.every((t) => t.disposed), 'every canvas texture is freed');
  xr.emit('start');
  assert.equal(xr.headLocked.children.length, Object.keys(inst.hud().panels).length, 'a second session mounts again');
  inst.dispose();
  assert.equal(xr.headLocked.children.length, 0);
});

test('the HUD sits low and to the sides, never in the centre of view, never nearer than 0.6 m', () => {
  const hud = make(fakeSource());
  hud.mount(new THREE.Group());
  for (const [name, p] of Object.entries(hud.panels)) {
    const v = p.mesh.position;
    const d = v.length();
    assert.ok(d >= 0.6, `${name} at ${d} m`);
    const offAxisDeg = Math.acos(-v.z / d) * 180 / Math.PI;
    assert.ok(offAxisDeg >= 8, `${name} is ${offAxisDeg.toFixed(1)} degrees off the line of sight`);
    if (['stats', 'kit', 'gold', 'bag', 'toasts', 'wake'].includes(name)) assert.ok(v.y < 0, `${name} sits low`);
  }
  assert.ok(HUD_LAYOUT.stats.az < 0 && HUD_LAYOUT.kit.az > 0, 'stats left, kit right');
  hud.unmount();
});

// ---- the readouts ----
test('the stats panel reads the same numbers the DOM HUD renders', () => {
  const src = fakeSource();
  const hud = make(src);
  hud.mount(new THREE.Group());
  src.send('visible', true);
  src.send('update', ST);
  const w = hud.widgets;
  assert.equal(w.pts.props.text, `${(1234).toLocaleString()} pts`, 'the DOM HUD formats with toLocaleString too');
  assert.equal(w.mult.props.text, '×2.4');
  assert.equal(w.mult.props.color, kit.MULT_TIERS[2].color, 'streak 26 burns at fire tier 2');
  assert.equal(w.streak.props.text, 'STREAK 26');
  assert.equal(w.hearts.props.text, heartsLine(ST));
  assert.equal(heartsLine(ST), '♥♥♡ \u{1F4FF}×1');
  assert.equal(w.focus.props.value, 0.12);
  assert.deepEqual(w.focus.props.fill, kit.COLORS.focusLowFill, 'focus under the defuse cost reads low');
  assert.equal(w.heat.props.value, 0.5);
  assert.equal(w.clock.props.text, 'LOOP 2/4', 'no pocket watch, no time');
  src.send('clock', true);
  assert.equal(w.clock.props.text, '01:15 / 16:00 · LOOP 2/4');
  assert.equal(w.ripple.props.text, '\u{1F30A} 30 focus');
  src.send('update', { ...ST, focus: 80 });
  assert.equal(w.ripple.props.text, '\u{1F30A} ripple READY', 'no mouse verb in a headset');
  // emotes ease up on the frame clock, and settle exactly
  assert.equal(w.emoteNum.props.text, '0');
  frames(hud, 5);
  const mid = Number(w.emoteNum.props.text.replace(/,/g, ''));
  assert.ok(mid > 0 && mid < 120, `easing (${mid})`);
  frames(hud, 120);
  assert.equal(w.emoteNum.props.text, '120');
  hud.unmount();
});

test('a steady run does not re-upload the stats texture every frame', () => {
  const src = fakeSource();
  const hud = make(src);
  hud.mount(new THREE.Group());
  src.send('visible', true);
  src.send('update', ST);
  frames(hud, 200);   // the emote ease settles inside this
  const before = hud.panels.stats.texture.uploads;
  for (let i = 0; i < 144; i++) { src.send('update', ST); hud.tick(1 / 72); }
  assert.equal(hud.panels.stats.texture.uploads, before, 'two seconds of the same values, no upload');
  for (let i = 0; i < 72; i++) { src.send('update', { ...ST, focus: 12 + i * 0.5 }); hud.tick(1 / 72); }
  const drawn = hud.panels.stats.texture.uploads - before;
  assert.ok(drawn > 0 && drawn <= 21, `a draining bar redraws at most 20 times a second (${drawn})`);
  hud.unmount();
});

test('the Eye and the run end hide the HUD block; toasts and the announcer stay, as in the DOM', () => {
  const src = fakeSource();
  const hud = make(src);
  hud.mount(new THREE.Group());
  src.send('visible', true);
  src.send('update', ST);
  src.send('toast', 'gold. she takes it at her bench.');
  frames(hud, 30);
  assert.equal(hud.panels.stats.mesh.visible, true);
  assert.equal(hud.panels.toasts.mesh.visible, true);
  src.send('hidden', true);
  frames(hud, 1);
  assert.equal(hud.panels.stats.mesh.visible, false);
  assert.equal(hud.panels.kit.mesh.visible, false);
  assert.equal(hud.panels.toasts.mesh.visible, true, 'toasts live outside the hideable block');
  src.send('hidden', false);
  src.send('visible', false);
  frames(hud, 1);
  assert.equal(hud.panels.stats.mesh.visible, false);
  hud.unmount();
});

test('the announcer fades in, holds and fades out on the frame clock, with no scale or movement', () => {
  const src = fakeSource();
  const hud = make(src);
  hud.mount(new THREE.Group());
  const p = hud.panels.announce;
  const pos = { ...p.mesh.position }, scale = p.mesh.scale.x;
  src.send('announce', { text: 'CHAMBER II', kind: 'depth', holdMs: 2000, subText: 'fear', artKey: 'chamber_2' });
  assert.equal(hud.widgets.annText.props.text, 'CHAMBER II');
  assert.equal(hud.widgets.annText.props.color, kit.ANNOUNCE_KINDS.depth.color);
  assert.equal(hud.widgets.annSub.props.text, 'fear', 'the sub line rides under art, as in the DOM');
  hud.tick(0.05);
  const early = p.opacity;
  assert.ok(early > 0 && early < 1, `fading in (${early})`);
  frames(hud, 50, 0.02);   // 1.05 s in
  assert.equal(p.opacity, 1);
  frames(hud, 50, 0.02);   // 2.05 s: past the hold
  assert.equal(p.opacity, 0);
  assert.deepEqual({ ...p.mesh.position }, pos);
  assert.equal(p.mesh.scale.x, scale);
  frames(hud, 50, 0.02);
  assert.equal(hud.state.ann, null, 'gone after hold + 900 ms');
  hud.unmount();
});

test("the 3 2 1 GO countdown follows the run's own 'dtrh:feel' count events", () => {
  const win = new EventTarget();
  const hud = make(fakeSource(), win);
  hud.mount(new THREE.Group());
  const feel = (detail) => win.dispatchEvent(new CustomEvent('dtrh:feel', { detail }));
  feel({ kind: 'count', n: 3, go: false });
  assert.equal(hud.widgets.count.props.text, '3');
  frames(hud, 15, 0.02);
  assert.equal(hud.panels.countdown.opacity, 1);
  feel({ kind: 'count', n: 0, go: true });
  assert.equal(hud.widgets.count.props.text, 'GO!');
  assert.equal(hud.widgets.count.props.color, kit.COLORS.countdownGo);
  frames(hud, 40, 0.02);   // 800 ms > the 650 ms GO hold
  assert.equal(hud.panels.countdown.opacity, 0);
  feel({ kind: 'count', n: 2, go: false });
  feel({ kind: 'phase', state: 'running' });
  hud.tick(0.02);
  assert.equal(hud.panels.countdown.opacity, 0, 'the run starting clears a stray beat');
  hud.unmount();
  feel({ kind: 'count', n: 1, go: false });
  assert.equal(hud.state.count, null, 'unmounted: the listener is gone');
});

test('toasts keep the newest four and age out; gold shows, holds and fades', () => {
  const src = fakeSource();
  const hud = make(src);
  hud.mount(new THREE.Group());
  src.send('visible', true);
  for (let i = 1; i <= 6; i++) src.send('toast', `line ${i}`);
  assert.deepEqual(hud.widgets.toasts.props.items.map((x) => x.text), ['line 3', 'line 4', 'line 5', 'line 6']);
  frames(hud, 250, 0.02);   // 5 s
  assert.equal(hud.state.toasts.length, 0);
  assert.equal(hud.panels.toasts.mesh.visible, false);
  src.send('gold', { delta: 5, total: 40 });
  assert.equal(hud.widgets.gold.props.text, '\u{1FA99} 40');
  assert.equal(hud.widgets.goldDelta.props.text, '+5');
  hud.tick(0.02);
  assert.equal(hud.panels.gold.opacity, 1);
  frames(hud, 60, 0.02);   // 1.2 s: the +N has gone, the chip holds
  assert.equal(hud.widgets.goldDelta.props.text, '');
  assert.equal(hud.panels.gold.opacity, 1);
  frames(hud, 80, 0.02);   // 2.8 s: fading or gone
  assert.ok(hud.panels.gold.opacity < 1);
  frames(hud, 20, 0.02);
  assert.equal(hud.panels.gold.opacity, 0);
  assert.equal(lifeAlpha(-1, 100, 10, 10), 0);
  assert.equal(TIMING.chipHoldMs, 2400);
  hud.unmount();
});

test('the weather chip is a ray button only while the Mood Ring offers a reroll', () => {
  const src = fakeSource();
  const xr = fakeXr();
  const hud = createXrHud({ THREE, kit, xr, source: src, win: new EventTarget(), loadImage: () => null, createCanvas: stubCanvas });
  hud.mount(xr.headLocked);
  src.send('visible', true);
  const target = xr.targets[0];
  const chip = hud.widgets.weather;
  const panel = hud.panels.kit;
  const uv = { x: (chip.x + chip.w / 2) / panel.width, y: 1 - (chip.y + chip.h / 2) / panel.height };
  src.send('weather', { glyph: '☁', name: 'MIST', forecast: '☀ SUN', rerollable: false });
  frames(hud, 2);
  assert.equal(chip.props.label, '☁ MIST → ☀ SUN');
  assert.equal(target.onRay({ phase: 'down', uv, pointerId: 0 }), false, 'not a button: the press goes into the game');
  src.send('weather', { glyph: '☁', name: 'MIST', rerollable: true });
  assert.equal(target.onRay({ phase: 'down', uv, pointerId: 0 }), true);
  target.onRay({ phase: 'up', uv, pointerId: 0 });
  assert.equal(src.clicks, 1);
  hud.unmount();
});

test('the toy dock, the strip and the biome chip read the DOM HUD values', () => {
  const src = fakeSource();
  const hud = make(src);
  hud.mount(new THREE.Group());
  src.send('toys', [
    { id: 'a', glyph: '\u{1F380}', name: 'ribbon', cooldownLeft: 0, chargesLeft: -1 },
    { id: 'b', glyph: '\u{1F48E}', name: 'gem', cooldownLeft: 4.2, chargesLeft: -1 },
    { id: 'c', glyph: '\u{1F36C}', name: 'candy', cooldownLeft: 0, chargesLeft: 0, crafted: true },
  ]);
  assert.deepEqual(hud.widgets.toys.props.items.map((x) => x.text), ['ribbon · awake', 'gem · 5s', 'candy · spent']);
  assert.equal(hud.widgets.toys.props.items[0].ring, kit.COLORS.toyReadyRing);
  src.send('picks', [{ id: 'p1', glyph: '◈' }, { id: 'p2', curse: true, spent: false }]);
  src.send('habits', [{ id: 'h', glyph: '✦', name: 'habit' }]);
  const shown = hud.widgets.strip.filter((s) => s.visible);
  assert.equal(shown.length, 3);
  assert.equal(shown[1].props.glyph, '☠');
  assert.equal(shown[1].props.ring, kit.COLORS.pickSinRing);
  src.send('biome', { id: 'undertow', glyph: '\u{1F30A}', name: 'Undertow', tagline: 'it pulls', mechHint: 'holds take longer' });
  assert.equal(hud.widgets.biomeName.props.text, '\u{1F30A} Undertow');
  assert.equal(hud.widgets.biomeHint.visible, true);
  src.send('biome', null);
  assert.equal(hud.widgets.biomeName.visible, false);
  hud.unmount();
});

test('a session that starts mid-run catches up from the snapshot, settled', () => {
  const src = fakeSource({ st: ST, clock: true, toys: [{ id: 'a', glyph: 'x', name: 'ribbon', cooldownLeft: 0, chargesLeft: -1 }] });
  const hud = make(src);
  hud.mount(new THREE.Group());
  assert.equal(hud.widgets.emoteNum.props.text, '120', 'no count-up from zero on a late attach');
  assert.equal(hud.widgets.clock.props.text, '01:15 / 16:00 · LOOP 2/4');
  assert.equal(hud.widgets.toys.props.items.length, 1);
  hud.unmount();
});

test('the real chaos HUD feeds the headset HUD end to end', () => {
  const xr = fakeXr();
  const inst = installXrHud({ THREE, kit, xr, win: new EventTarget(), loadImage: () => null, createCanvas: stubCanvas });
  const dom = createChaosHud(new FakeEl('div'), {});
  xr.emit('start');
  dom.setVisible(true);
  dom.update(ST);
  dom.toast('♥ resistance regrows');
  xr.emit('frame', 1 / 72);
  const w = inst.hud().widgets;
  assert.equal(w.mult.props.text, '×2.4');
  assert.equal(w.toasts.props.items[0].text, '♥ resistance regrows');
  xr.emit('end');
  dom.dispose();
  inst.dispose();
});

// ---- VR wave 12, lane A: the player places the HUD (distance near / default / far, spread narrow / default / wide) ----
const { HUD_PLACE, HUD_DIST_CHOICES, HUD_SPREAD_CHOICES, hudPlacement, hudPlace, registerHudOptions } = await import('../game/xrHud.js');

/** Each panel's angular box seen from the head (degrees) and its distance. */
function boxesOf(hud) {
  const out = {};
  for (const [name, p] of Object.entries(hud.panels)) {
    const v = p.mesh.position;
    const d = v.length();
    const az = Math.atan2(v.x, -v.z) * 180 / Math.PI, el = Math.asin(v.y / d) * 180 / Math.PI;
    const wDeg = 2 * Math.atan(p.widthM * p.mesh.scale.x / 2 / d) * 180 / Math.PI;
    const hDeg = 2 * Math.atan(p.heightM * p.mesh.scale.y / 2 / d) * 180 / Math.PI;
    out[name] = { az, el, d, wDeg, hDeg, l: az - wDeg / 2, r: az + wDeg / 2, b: el - hDeg / 2, t: el + hDeg / 2 };
  }
  return out;
}

test('wave 12: every placement keeps each panel whole, off the line of sight, apart from the others and the same size', () => {
  const sizes = {};
  for (const distance of HUD_DIST_CHOICES) {
    for (const spread of HUD_SPREAD_CHOICES) {
      const hud = createXrHud({ THREE, kit, xr: fakeXr(), source: fakeSource(), win: new EventTarget(), loadImage: () => null,
        createCanvas: stubCanvas, placement: () => hudPlacement({ distance, spread }) });
      hud.mount(new THREE.Group());
      const B = boxesOf(hud);
      const names = Object.keys(B);
      for (const n of names) {
        const b = B[n];
        assert.ok(b.d >= 0.6, `${distance}/${spread} ${n} at ${b.d} m`);
        assert.ok(Math.abs(b.d - HUD_PLACE.distance[distance]) < 1e-6, `${n} sits at the chosen distance`);
        assert.ok(Math.hypot(b.az, b.el) >= 8, `${distance}/${spread} ${n} is ${Math.hypot(b.az, b.el).toFixed(1)} degrees off the line of sight`);
        // the same angular size wherever it is: readable at every distance
        const key = n;
        if (!sizes[key]) sizes[key] = { w: b.wDeg, h: b.hDeg };
        assert.ok(Math.abs(sizes[key].w - b.wDeg) < 0.05 && Math.abs(sizes[key].h - b.hDeg) < 0.05, `${n} keeps its angular size`);
      }
      // no two panels overlap (the announcer and the countdown take turns, never at once)
      for (let i = 0; i < names.length; i++) {
        for (let j = i + 1; j < names.length; j++) {
          const a = B[names[i]], c = B[names[j]];
          const pair = [names[i], names[j]].sort().join('+');
          if (pair === 'announce+countdown') continue;
          const overlap = a.l < c.r && c.l < a.r && a.b < c.t && c.b < a.t;
          assert.ok(!overlap, `${distance}/${spread}: ${names[i]} and ${names[j]} overlap`);
        }
      }
      assert.ok(B.stats.az < 0 && B.kit.az > 0, 'stats left, kit right');
      hud.unmount();
    }
  }
});

test('wave 12: no placement sits behind a bubble it draws over (the field\'s HUD floor stays nearer than the panel nowhere)', async () => {
  const { hudFloor } = await import('../engine/xr/field/volume.js');
  const SIDE = ['stats', 'gold', 'bag', 'kit', 'toasts'];
  let worst = Infinity, at = '';
  for (const distance of HUD_DIST_CHOICES) {
    for (const spread of HUD_SPREAD_CHOICES) {
      const hud = createXrHud({ THREE, kit, xr: fakeXr(), source: fakeSource(), win: new EventTarget(), loadImage: () => null,
        createCanvas: stubCanvas, placement: () => hudPlacement({ distance, spread }) });
      hud.mount(new THREE.Group());
      const B = boxesOf(hud);
      for (const n of SIDE) {
        const b = B[n];
        // sample the panel's face: the field may put a bubble (radius 0) no nearer than hudFloor there
        for (let i = 0; i <= 8; i++) {
          for (let j = 0; j <= 4; j++) {
            const az = b.l + (b.r - b.l) * i / 8, el = b.b + (b.t - b.b) * j / 4;
            const floor = hudFloor(az, el, 0, 0);
            const gap = floor - b.d;   // > 0: every bubble there is behind the panel
            if (gap < worst) { worst = gap; at = `${distance}/${spread} ${n} at az ${az.toFixed(1)} el ${el.toFixed(1)}: floor ${floor.toFixed(2)} m, panel ${b.d} m`; }
          }
        }
      }
      hud.unmount();
    }
  }
  assert.ok(worst >= 0, `a bubble can sit in front of the HUD: ${at}`);
});

test('wave 12: the default sits closer to the middle and deeper than wave 11, and the laser still draws over it', () => {
  const def = hudPlacement();
  assert.equal(def.distanceM, HUD_PLACE.distance.default);
  assert.ok(def.distanceM > 1.0 && def.distanceM < 1.6, 'deeper than 1 m, still nearer than the field keeps clear behind the HUD (1.6 m)');
  assert.ok(Math.abs(hudPlace('stats', def).az) < 22 && Math.abs(hudPlace('kit', def).az) < 22, 'nearer the middle');
  assert.ok(hudPlacement({ distance: 'far' }).distanceM <= 1.6, 'far stays inside the field\'s clear space');
  assert.ok(hudPlace('stats', hudPlacement({ spread: 'wide' })).az <= -22, 'wide is at least as wide as wave 11 (the Quest 2 admin)');
  assert.deepEqual(hudPlacement({ distance: 'nonsense', spread: 42 }), def, 'unknown choices fall back');
  const hud = make(fakeSource());
  hud.mount(new THREE.Group());
  for (const p of Object.values(hud.panels)) assert.ok(p.mesh.renderOrder < 45, 'under the laser (session.js draws it at 45)');
  hud.unmount();
});

test('wave 12: the two options are registered, saved through switches, and a change eases in live (no jump)', () => {
  const opts = new Map();
  const sw = {
    option(name, choices, fallback, meta) { opts.set(name, { choices, value: fallback, meta }); return fallback; },
    optionValue(name) { return opts.has(name) ? opts.get(name).value : null; },
  };
  const placement = registerHudOptions(sw);
  assert.deepEqual(opts.get('huddist').choices, ['near', 'default', 'far']);
  assert.deepEqual(opts.get('hudspread').choices, ['narrow', 'default', 'wide']);
  assert.equal(opts.get('huddist').meta.label, 'hud distance');
  assert.equal(opts.get('hudspread').meta.label, 'hud spread');
  const hud = createXrHud({ THREE, kit, xr: fakeXr(), source: fakeSource(), win: new EventTarget(), loadImage: () => null,
    createCanvas: stubCanvas, placement });
  hud.mount(new THREE.Group());
  const before = boxesOf(hud);
  opts.get('huddist').value = 'far';
  opts.get('hudspread').value = 'narrow';
  hud.tick(1 / 72);
  const one = boxesOf(hud);
  const want = hudPlacement({ distance: 'far', spread: 'narrow' });
  const span = want.distanceM - before.stats.d;
  assert.ok(one.stats.d > before.stats.d && one.stats.d - before.stats.d < span * 0.2, 'one frame moves it only a little');
  for (let i = 0; i < 72 * 2; i++) hud.tick(1 / 72);
  const after = boxesOf(hud);
  assert.ok(Math.abs(after.stats.d - want.distanceM) < 1e-3, 'it lands on the new distance');
  assert.ok(Math.abs(after.stats.az - hudPlace('stats', want).az) < 0.05, 'and the new spread');
  // every HUD panel follows
  for (const n of Object.keys(after)) assert.ok(Math.abs(after[n].d - want.distanceM) < 1e-3, n);
  hud.unmount();
  assert.equal(typeof registerHudOptions(null), 'function', 'no switches: the default placement');
});

// ---- lane DESCENT (2026-12-11): the HUD in the world, lower and further, read by looking down ----
const { HUD_WORLD, HUD_SPOT_CHOICES, hudInWorld } = await import('../game/xrHud.js');
const { SHELL } = await import('../engine/xr/field/shell.js');

test('lane DESCENT: hudspot is a third option (head by default), and world panels hang on the cockpit, low and further out', () => {
  const opts = new Map();
  const sw = {
    option(name, choices, fallback, meta) { opts.set(name, { choices, value: fallback, meta }); return fallback; },
    optionValue(name) { return opts.has(name) ? opts.get(name).value : null; },
  };
  const placement = registerHudOptions(sw);
  assert.deepEqual(opts.get('hudspot').choices, ['head', 'world']);
  assert.deepEqual([...HUD_SPOT_CHOICES], ['head', 'world']);
  assert.equal(opts.get('hudspot').value, 'head', 'the head placement stays the default');
  assert.equal(opts.get('hudspot').meta.label, 'hud place');
  assert.equal(hudPlacement({ spot: 'nonsense' }).spot, 'head', 'an unknown spot falls back');
  const xr = fakeXr();
  const hud = createXrHud({ THREE, kit, xr, source: fakeSource(), win: new EventTarget(), loadImage: () => null,
    createCanvas: stubCanvas, placement });
  hud.mount(xr.headLocked);
  for (const p of Object.values(hud.panels)) assert.equal(p.mesh.parent, xr.headLocked, 'head: every panel rides the head');
  const head = boxesOf(hud);
  opts.get('hudspot').value = 'world';
  hud.tick(1 / 72);
  const world = boxesOf(hud);
  const fieldLowest = SHELL.centreElevDeg - SHELL.heightDeg / 2;
  for (const name of Object.keys(hud.panels)) {
    const p = hud.panels[name];
    if (hudInWorld(name, hudPlacement({ spot: 'world' }))) {
      assert.equal(p.mesh.parent, xr.rigLocked, `${name} stands in the world`);
      assert.ok(world[name].t < fieldLowest, `${name} sits under the field's lowest edge (top ${world[name].t.toFixed(1)})`);
      assert.ok(world[name].d > head[name].d, `${name} is further out`);
      assert.ok(world[name].el < head[name].el, `${name} is lower`);
      assert.ok(Math.abs(world[name].hDeg - head[name].hDeg) < 0.05, `${name} reads the same size`);
    } else assert.equal(p.mesh.parent, xr.headLocked, `${name} (a moment) stays with the head`);
  }
  // world panels never overlap one another
  const W = Object.keys(HUD_WORLD).filter((n) => n !== 'distanceM');
  for (let i = 0; i < W.length; i++) for (let j = i + 1; j < W.length; j++) {
    const a = world[W[i]], b = world[W[j]];
    const apart = a.r <= b.l || b.r <= a.l || a.t <= b.b || b.t <= a.b;
    assert.ok(apart, `${W[i]} and ${W[j]} overlap`);
  }
  opts.get('hudspot').value = 'head';
  hud.tick(1 / 72);
  for (const p of Object.values(hud.panels)) assert.equal(p.mesh.parent, xr.headLocked, 'back on the head');
  hud.unmount();
});
