import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

/* Wave 10, lane X: the headset narration and the main menu. game/xrVoice.js follows the Warren's seam (its 'visible'
 * record): when a run hands back to the menu, a lesson card the run left up (the last "discovered" explainer) is
 * cleared through the card's own advance verb; a lesson the menu opens itself stays; and while the menu is up the
 * cards that stand ahead ease to VOICE_HUB_LAYOUT, clear of the FALL IN sheet, the dock and the niche card. Proven with
 * a fake xr, a fake THREE, a stub canvas and fake seams; nothing here can say how the menu reads inside a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8').replace(/\r\n/g, '\n');

const fakeWindow = new EventTarget();
Object.assign(fakeWindow, { innerWidth: 1280, innerHeight: 720, setTimeout: () => 0, clearTimeout: () => {} });
globalThis.window = fakeWindow;
globalThis.document = { createElement: () => ({}), getElementById: () => null };

const { createXrVoice, installXrVoice } = await import('../game/xrVoice.js');
const kit = await import('../engine/xr/ui/index.js');
const WR = await import('../engine/xr/warren/index.js');
const { createNicheCard } = await import('../engine/xr/ui/nicheCard.js');
const { VOICE_LAYOUT, VOICE_HUB_LAYOUT, VOICE_HUB, VOICE_FADES } = await import('../engine/xr/voice/look.js');

class V3 {
  constructor(x = 0, y = 0, z = 0) { this.x = x; this.y = y; this.z = z; }
  set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; }
  copy(v) { this.x = v.x; this.y = v.y; this.z = v.z; return this; }
  clone() { return new V3(this.x, this.y, this.z); }
  applyMatrix4() { return this; }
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
  CanvasTexture: class { constructor(img) { this.image = img; } set needsUpdate(v) {} dispose() {} },
  MeshBasicMaterial: class { constructor(o) { Object.assign(this, { opacity: 1 }, o); } dispose() {} },
  PlaneGeometry: class { constructor(w, h) { this.parameters = { width: w, height: h }; } dispose() {} },
  Mesh: class extends Object3D { constructor(g, m) { super(); this.geometry = g; this.material = m; } },
  Group: class extends Object3D {},
};
function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, filter: 'none', letterSpacing: '0px',
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText() {}, drawImage() {}, stroke() {}, fill() {}, clearRect() {}, fillRect() {},
    createLinearGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, closePath() {}, clip() {}, translate() {}, rotate() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
function fakeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const targets = [];
  const rig = new THREE.Group(), headLocked = new THREE.Group(), rigLocked = new THREE.Group();
  rig.add(headLocked); rig.add(rigLocked);
  return {
    offered: true, presenting: false, rig, headLocked, rigLocked, head: new Object3D(), targets,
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
/** The Warren's seam as game/warren.js gives it: observe(fn) hears ('visible', bool) among others; snapshot().visible. */
function fakeWarren(visible = false) {
  const watchers = new Set();
  const seen = { visible };
  return {
    observe(fn) { watchers.add(fn); return () => watchers.delete(fn); },
    snapshot: () => ({ visible: seen.visible, chrome: null, station: null, modal: null }),
    show() { seen.visible = true; for (const f of [...watchers]) f('visible', true); },
    hide() { seen.visible = false; for (const f of [...watchers]) f('visible', false); },
    chrome() { for (const f of [...watchers]) f('chrome', { dock: [] }); },
    get watching() { return watchers.size; },
  };
}
/** The page's lesson card as game/lessonCard.js runs it: ONE tap for whichever card is current (false inside the
 *  300 ms arm guard or with no card up), and every open hands that same tap as advance(). */
const pages = new WeakMap();
function lessonPage(src) {
  let page = pages.get(src);
  if (page) return page;
  page = { current: null,
    tap() {
      const c = page.current;
      if (!c || !c.armed) return false;
      c.taps++; c.up = false; page.current = null;
      src.send('close', { surface: 'lesson' });
      return true;
    } };
  pages.set(src, page);
  return page;
}
function fakeLessonCard(src, name, { armed = true } = {}) {
  const page = lessonPage(src);
  const card = { name, up: true, armed, taps: 0 };
  page.current = card;
  src.send('open', { surface: 'lesson', kicker: 'discovered', glyph: '✋', name, desc: 'press and hold', flavor: '', accent: '255,105,180',
    hint: 'click to continue ▸', blocking: true, advance: page.tap });
  return card;
}
const nullPage = { querySelector: () => null };
function make({ sources = {}, warren = null } = {}) {
  const xr = fakeXr();
  const voice = createXrVoice({ THREE, kit, xr, sources, doc: nullPage, loadImage: (u, s) => { if (s) s(false); return null; }, createCanvas: stubCanvas, warren });
  return { xr, voice };
}
const frames = (voice, n, dt = 1 / 72) => { for (let i = 0; i < n; i++) voice.tick(dt); };
const angles = (mesh) => {
  const p = mesh.position, d = Math.hypot(p.x, p.y, p.z);
  return { az: Math.atan2(p.x, -p.z) * 180 / Math.PI, el: Math.asin(p.y / d) * 180 / Math.PI, d };
};

// ---- item 2: the leftover card ----
test('a lesson the run left up is cleared through its own verb when the run hands back to the menu', () => {
  const lesson = fakeSource();
  const warren = fakeWarren(false);
  const { voice } = make({ sources: { lesson }, warren });
  voice.mount();
  assert.equal(warren.watching, 1, 'the presenter follows the Warren');
  const card = fakeLessonCard(lesson, 'hold to snap');   // opened mid-run
  frames(voice, 60);
  assert.equal(voice.panels.lesson.opacity, 1);
  assert.equal(voice.topHold(), 'lesson');
  warren.show();   // the run ended: the menu is back
  assert.equal(card.taps, 1, 'the card\'s own advance ran once, as a trigger press would');
  assert.equal(card.up, false, 'so the page\'s card (and its hold on the field) is gone too');
  assert.equal(voice.topHold(), null, 'nothing holds the menu');
  frames(voice, Math.ceil(VOICE_FADES.lesson[1] / (1000 / 72)) + 3);
  assert.equal(voice.panels.lesson.opacity, 0, 'faded out over its own out time');
  assert.equal(voice.panels.lesson.mesh.visible, false);
  assert.equal(voice.hub.cleared, 1);
  voice.unmount();
  assert.equal(warren.watching, 0, 'and lets the Warren go on unmount');
});

test('a lesson the menu opens itself stays, and a menu that was already up clears nothing', () => {
  const lesson = fakeSource();
  const warren = fakeWarren(true);
  const { voice } = make({ sources: { lesson }, warren });
  voice.mount();
  const card = fakeLessonCard(lesson, 'THE TOYBOX');   // the hub guide's own card
  frames(voice, 30);
  warren.chrome();
  warren.show();   // a repeat of visible:true (a refresh) is not a return from a run
  frames(voice, 30);
  assert.equal(card.taps, 0);
  assert.equal(voice.panels.lesson.opacity, 1);
  assert.equal(voice.hub.cleared, 0);
  // the player falls in and comes back with the menu's card still up: it was the menu's, it stays
  warren.hide(); warren.show();
  assert.equal(card.taps, 0);
  voice.unmount();
});

test('a leftover still inside its arm guard is asked again until it takes, and a new card is never pressed', () => {
  const lesson = fakeSource();
  const warren = fakeWarren(false);
  const { voice } = make({ sources: { lesson }, warren });
  voice.mount();
  const card = fakeLessonCard(lesson, 'freeze', { armed: false });
  frames(voice, 2);
  warren.show();
  assert.equal(card.taps, 0, 'refused inside its 300 ms guard');
  assert.equal(voice.topHold(), null, 'but already out of the menu\'s way');
  frames(voice, 5);
  card.armed = true;
  frames(voice, 1);
  assert.equal(card.taps, 1, 'asked again once it is armed');
  // a second leftover refused; the player's own press takes it, then the menu's own card opens at once (inside the
  // fade, the same record comes back): the retry stops and never presses the new card with the page's one tap
  frames(voice, 60);
  warren.hide();
  const c2 = fakeLessonCard(lesson, 'ripple', { armed: false });
  frames(voice, 2);
  warren.show();
  assert.equal(voice.hub.leftovers.length, 1);
  c2.armed = true;
  lessonPage(lesson).tap();
  const menuCard = fakeLessonCard(lesson, 'THE DIALS');
  frames(voice, 10);
  assert.equal(menuCard.taps, 0, 'the menu\'s card is left alone');
  assert.equal(menuCard.up, true);
  assert.equal(voice.topHold(), 'lesson', 'and it holds, as the menu\'s card should');
  assert.ok(voice.panels.lesson.opacity > 0.3, 'and shows');
  assert.equal(voice.hub.leftovers.length, 0);
  // the same after the leftover's record has faded away and a new one opens
  lessonPage(lesson).tap();
  frames(voice, 60);
  warren.hide();
  const c3 = fakeLessonCard(lesson, 'focus', { armed: false });
  frames(voice, 2);
  warren.show();
  frames(voice, 60);   // faded and gone
  c3.armed = true;
  lessonPage(lesson).current = null; c3.up = false;   // taken some other way
  const menu2 = fakeLessonCard(lesson, 'THE TOYBOX');
  frames(voice, 10);
  assert.equal(menu2.taps, 0);
  // nothing keeps asking after retryMs
  frames(voice, Math.ceil(VOICE_HUB.retryMs / (1000 / 72)) + 5);
  assert.equal(voice.hub.leftovers.length, 0);
  voice.unmount();
});

test('without a Warren seam nothing changes: places and lessons as before', () => {
  const lesson = fakeSource();
  const { voice } = make({ sources: { lesson } });
  voice.mount();
  const card = fakeLessonCard(lesson, 'x');
  frames(voice, 60);
  assert.equal(card.taps, 0);
  const a = angles(voice.panels.lesson.mesh);
  assert.ok(Math.abs(a.az - VOICE_LAYOUT.lesson.az) < 1e-6 && Math.abs(a.el - VOICE_LAYOUT.lesson.el) < 1e-6);
  voice.unmount();
});

// ---- item 3: the welcome card's place in the menu ----
test('while the menu is up the standing cards ease right of it; a fall eases them back', () => {
  const chesh = fakeSource();
  const warren = fakeWarren(false);
  const { voice } = make({ sources: { chesh }, warren });
  voice.mount();
  frames(voice, 2);
  const at = (n) => angles(voice.panels[n].mesh);
  assert.ok(Math.abs(at('story').az - VOICE_LAYOUT.story.az) < 1e-6, 'a run: the old place');
  warren.show();
  frames(voice, 1);
  assert.ok(Math.abs(at('story').az - VOICE_HUB_LAYOUT.story.az) < 1e-6, 'nothing showing: moved at once, unseen');
  chesh.send('open', { surface: 'scene', speaker: 'THE CHESHIRE', figure: null, text: '[chuckles] Well now. A new face', typed: null, blocking: true, advance() {} });
  frames(voice, 120);
  assert.equal(voice.panels.story.opacity, 1);
  for (const n of ['story', 'storyFigure', 'lesson']) {
    const a = at(n), b = VOICE_HUB_LAYOUT[n];
    assert.ok(Math.abs(a.az - b.az) < 1e-6 && Math.abs(a.el - b.el) < 1e-6 && Math.abs(a.d - b.distanceM) < 1e-6, n);
  }
  // the player falls in with the card up: it eases back, never in one frame
  warren.hide();
  const path = [];
  for (let i = 0; i < 90; i++) { voice.tick(1 / 72); path.push(at('story').az); }
  const steps = path.slice(1).map((v, i) => Math.abs(v - path[i]));
  assert.ok(Math.max(...steps) < 3, `largest step ${Math.max(...steps).toFixed(2)} degrees a frame`);
  const reach = path.findIndex((v) => Math.abs(v - VOICE_LAYOUT.story.az) < 1e-6);
  assert.ok(reach * 1000 / 72 >= 300, `took ${Math.round(reach * 1000 / 72)} ms (comfort floor 300)`);
  assert.ok(reach >= 0, 'and gets there');
  voice.unmount();
});

test('the menu places clear the FALL IN sheet, the dock, the niche card (six packs), the marquee and the chips', () => {
  const deg = (px) => kit.degOfPx(px);
  const box = (az, el, wPx, hPx) => ({ l: az - deg(wPx) / 2, r: az + deg(wPx) / 2, b: el - deg(hPx) / 2, t: el + deg(hPx) / 2 });
  const topBox = (az, topEl, wPx, hPx) => box(az, topEl - deg(hPx) / 2, wPx, hPx);
  const L = WR.WARREN_LAYOUT, S = WR.WARREN_SIZE;
  // game/xrWarren.js MENU_LAYOUT and DOCK_W / DOCK_MAX_ROWS, read from its source (the module needs the page to import)
  const src = read('game/xrWarren.js');
  const num = (re) => Number(re.exec(src)[1]);
  const dock = { az: num(/dock: \{ az: (-?[\d.]+), topEl/), topEl: num(/dock: \{ az: -?[\d.]+, topEl: (-?[\d.]+)/) };
  const niche = { az: num(/niche: \{ az: (-?[\d.]+), topEl/), topEl: num(/niche: \{ az: -?[\d.]+, topEl: (-?[\d.]+)/) };
  const dockW = num(/const DOCK_W = (\d+)/), dockRows = num(/const DOCK_MAX_ROWS = (\d+)/);
  const six = ['trance', 'bimbo', 'sissy', 'drone', 'goon', 'chastity'].map((id) => ({ id, name: id,
    blurb: 'a blurb about as long as the real ones, so the card is as tall as it will be: two lines or so of copy.' }));
  const card = createNicheCard({ THREE, kit, WR, packs: six, onPick: () => {}, createCanvas: stubCanvas });
  const nicheH = card.panel.height;
  const menu = {
    sheet: topBox(L.sheet.az, L.sheet.topEl, S.sheet.w, S.sheet.h),
    dock: topBox(dock.az, dock.topEl, dockW, dockRows * kit.textPx('small') * 2.2),
    niche: topBox(niche.az, niche.topEl, card.panel.width, nicheH),
    marquee: box(L.marquee.az, L.marquee.el, S.marquee.w, S.marquee.h),
    chips: box(L.chips.az, L.chips.el, S.chips.w, S.chips.h),
  };
  const sizes = { story: [1250, 880], storyFigure: [560, 1000], lesson: [1250, 980] };
  const GAP = 2;   // degrees of clear air at least
  for (const [n, [w, h]] of Object.entries(sizes)) {
    const p = VOICE_HUB_LAYOUT[n];
    const me = box(p.az, p.el, w, h);
    for (const [k, o] of Object.entries(menu)) {
      const apart = me.l >= o.r + GAP || me.r <= o.l - GAP || me.b >= o.t + GAP || me.t <= o.b - GAP;
      assert.ok(apart, `${n} [${me.l.toFixed(1)}..${me.r.toFixed(1)} x ${me.b.toFixed(1)}..${me.t.toFixed(1)}] against ${k} [${o.l.toFixed(1)}..${o.r.toFixed(1)} x ${o.b.toFixed(1)}..${o.t.toFixed(1)}]`);
    }
    assert.ok(me.r <= 62, `${n} stays within a head turn (right edge ${me.r.toFixed(1)} degrees)`);
  }
  // the figure stands beside the text card, not over it
  const s = box(VOICE_HUB_LAYOUT.story.az, VOICE_HUB_LAYOUT.story.el, 1250, 880);
  const f = box(VOICE_HUB_LAYOUT.storyFigure.az, VOICE_HUB_LAYOUT.storyFigure.el, 560, 1000);
  assert.ok(f.l >= s.r - 0.01, 'figure right of the card');
  assert.ok(VOICE_HUB.moveMs >= 300, 'the move eases at least as long as the comfort floor');
});

test('installXrVoice follows onWarren and hands the live Warren to each session; autoInstall loads it lazily', async () => {
  const lesson = fakeSource();
  let hear = null;
  const onWarren = (fn) => { hear = fn; return () => { hear = null; }; };
  const xr = fakeXr();
  const reg = { chesh: () => () => {}, lesson: (fn) => { fn(lesson); return () => {}; }, vn: () => () => {}, overlays: () => () => {} };
  const inst = installXrVoice({ THREE, kit, xr, registries: reg, onWarren, doc: nullPage, createCanvas: stubCanvas, loadImage: () => null });
  const w = fakeWarren(false);
  hear(w);
  xr.emit('start');
  const v = inst.voice();
  assert.equal(w.watching, 1);
  const card = fakeLessonCard(lesson, 'snap');
  for (let i = 0; i < 30; i++) xr.emit('frame', 1 / 72);
  w.show();
  assert.equal(card.taps, 1);
  xr.emit('end');
  assert.equal(w.watching, 0);
  inst.dispose();
  assert.equal(hear, null, 'the Warren subscription is let go');
  void v;
  const src = read('game/xrVoice.js');
  assert.ok(/import\('\.\/warren\.js'\)/.test(src) && !/from '\.\/warren\.js'/.test(src), 'warren.js only by a dynamic import inside autoInstall');
});
