import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

/* The run's ends in the headset (VR wave 5, lane H): the seams in game/overlays.js, game/momentFeel.js and
 * game/planCard.js, and the world presenter game/xrEnds.js with its helpers in engine/xr/ends/. Proven with a fake
 * xr, a fake THREE that counts what it makes and frees, a stub canvas and a small fake DOM for the real overlays;
 * nothing here can say how any of it looks, reads or feels inside a headset. */

const here = path.dirname(fileURLToPath(import.meta.url));
const read = (rel) => fs.readFileSync(path.join(here, '..', rel), 'utf8');

// ---- a small fake DOM, enough for createOverlays (no webview host: the page is not hosted) ----
class FakeEl {
  constructor(tag) {
    this.tagName = String(tag).toUpperCase(); this.children = []; this.parentNode = null; this.className = ''; this.textContent = '';
    this.hidden = false; this.disabled = false; this.dataset = {}; this.attrs = {}; this.listeners = {}; this.gone = false;
    const cls = new Set();
    this.classList = {
      add: (...c) => c.forEach((x) => cls.add(x)), remove: (...c) => c.forEach((x) => cls.delete(x)),
      contains: (c) => cls.has(c), toggle: (c, f) => { const on = f === undefined ? !cls.has(c) : !!f; if (on) cls.add(c); else cls.delete(c); return on; },
    };
    const style = { setProperty(k, v) { style[k] = v; }, getPropertyValue(k) { return style[k] || ''; } };
    this.style = style;
  }
  set innerHTML(v) { for (const c of this.children) c.gone = true; this.children = []; }
  get isConnected() { return !this.gone; }
  get offsetWidth() { return 0; }
  appendChild(c) { c.parentNode = this; c.gone = false; this.children.push(c); return c; }
  append(...c) { c.forEach((x) => this.appendChild(x)); }
  remove() { if (this.parentNode) this.parentNode.children = this.parentNode.children.filter((x) => x !== this); this.parentNode = null; this.gone = true; }
  setAttribute(k, v) { this.attrs[k] = v; }
  addEventListener(t, f) { (this.listeners[t] ||= []).push(f); }
  removeEventListener() {}
  click() { if (this.disabled) return; for (const f of [...(this.listeners.click || [])]) f({ preventDefault() {} }); }
  *walk() { for (const c of this.children) { yield c; yield* c.walk(); } }
  hasClass(n) { return String(this.className).split(/\s+/).includes(n) || this.classList.contains(n); }
  getElementsByClassName(n) { return [...this.walk()].filter((e) => e.hasClass(n)); }
  querySelector(sel) { const n = sel.replace(/^\./, ''); return [...this.walk()].find((e) => e.hasClass(n)) || null; }
}
const timers = [];
const fakeWindow = new EventTarget();
Object.assign(fakeWindow, {
  innerWidth: 1280, innerHeight: 720,
  setTimeout: (f, ms) => { timers.push({ f, ms }); return timers.length; }, clearTimeout: () => {},
  setInterval: (f, ms) => { timers.push({ f, ms, every: true }); return timers.length; }, clearInterval: () => {},
});
globalThis.window = fakeWindow;
globalThis.document = { createElement: (t) => new FakeEl(t), documentElement: new FakeEl('html'), body: new FakeEl('body') };
globalThis.requestAnimationFrame = () => 0;
globalThis.cancelAnimationFrame = () => {};
const runTimers = (pred = () => true) => {
  for (let i = 0; i < timers.length; i++) { const tm = timers[i]; if (!tm.done && !tm.every && pred(tm)) { tm.done = true; tm.f(); } }
};

const { createOverlays, onRunEnds } = await import('../game/overlays.js');
const { createMomentFeel, BLOOM_IN_MS, BLOOM_HOLD_MS, BLOOM_OUT_MS, RECAP_COUNT_MS } = await import('../game/momentFeel.js');
const { planRowView, buildPlanRow, planRowFor } = await import('../game/planCard.js');
const { createXrEnds, installXrEnds, readChrome } = await import('../game/xrEnds.js');
const E = await import('../engine/xr/ends/index.js');
const kit = await import('../engine/xr/ui/index.js');

// ---- fake THREE that counts what it makes and what it frees ----
const made = { texture: 0, material: 0, geometry: 0 };
const freed = { texture: 0, material: 0, geometry: 0 };
class V2 { constructor(x = 0, y = 0) { this.x = x; this.y = y; } set(x, y) { this.x = x; this.y = y; return this; } }
class V3 { constructor(x = 0, y = 0, z = 0) { this.x = x; this.y = y; this.z = z; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Euler { constructor() { this.x = 0; this.y = 0; this.z = 0; this.order = 'XYZ'; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Color { constructor(v) { this.v = v; } set(v) { this.v = v; return this; } }
class Object3D {
  constructor() { this.position = new V3(); this.rotation = new Euler(); this.scale = new V3(1, 1, 1); this.visible = true; this.userData = {}; this.children = []; this.parent = null; }
  add(o) { if (o.parent) o.parent.remove(o); o.parent = this; this.children.push(o); }
  remove(o) { this.children = this.children.filter((c) => c !== o); o.parent = null; }
}
class Tex { constructor(img) { made.texture++; this.image = img; this.uploads = 0; } set needsUpdate(v) { if (v) this.uploads++; } dispose() { if (!this.disposed) { this.disposed = true; freed.texture++; } } }
class Mat { constructor(o) { made.material++; Object.assign(this, { opacity: 1 }, o); } dispose() { if (!this.disposed) { this.disposed = true; freed.material++; } } }
class Geo { constructor(...a) { made.geometry++; this.parameters = { width: a[0], height: a[1] }; } dispose() { if (!this.disposed) { this.disposed = true; freed.geometry++; } } }
const THREE = {
  SRGBColorSpace: 'srgb', LinearMipmapLinearFilter: 1008, BackSide: 1, AdditiveBlending: 2, NormalBlending: 1,
  Color, Vector2: V2, CanvasTexture: Tex, ShaderMaterial: Mat, MeshBasicMaterial: Mat,
  PlaneGeometry: class extends Geo {}, SphereGeometry: class extends Geo {},
  Mesh: class extends Object3D { constructor(g, m) { super(); this.geometry = g; this.material = m; } },
  Group: class extends Object3D {},
};
const live = () => ({ texture: made.texture - freed.texture, material: made.material - freed.material, geometry: made.geometry - freed.geometry });
const texts = [];
function stubCanvas(w, h) {
  const ctx = {
    font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, lineWidth: 1, letterSpacing: '0px',
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText(s) { texts.push(String(s)); }, drawImage() {}, stroke() {}, fill() {}, clearRect() {}, fillRect() {},
    createLinearGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, closePath() {}, clip() {}, translate() {}, rotate() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
function fakeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const rig = new THREE.Group();
  const head = new Object3D(), headLocked = new THREE.Group(), rigLocked = new THREE.Group();
  rig.add(head); rig.add(headLocked); rig.add(rigLocked);
  const targets = [];
  return {
    offered: true, presenting: false, rig, head, headLocked, rigLocked, speedScale: 0.6, targets, subs,
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); },
    emit(ev, arg) { if (ev === 'start') this.presenting = true; if (ev === 'end') this.presenting = false; for (const f of [...subs[ev]]) f(arg); },
    addRayTarget(tg) { targets.push(tg); return () => { const i = targets.indexOf(tg); if (i >= 0) targets.splice(i, 1); }; },
  };
}
const frames = (p, ms, step = 1000 / 72) => { for (let t = 0; t < ms; t += step) p.tick(step / 1000); };
/** Press a widget through the ray contract: down then up at its centre. Returns what 'down' answered. */
function rayPress(xr, panel, w) {
  const tg = xr.targets.find((x) => x.object3D === panel.mesh);
  assert.ok(tg, 'the panel is a ray target');
  const uv = { x: (w.x + w.w / 2) / panel.width, y: 1 - (w.y + w.h / 2) / panel.height };
  const took = tg.onRay({ phase: 'down', uv, pointerId: 0 });
  tg.onRay({ phase: 'up', uv, pointerId: 0 });
  return took;
}
const STATS = { score: 4321.4, difficulty: 'Medium', waveCount: 4, depth: 1234, bestCombo: 26, defused: 3, detonated: 1,
  biomes: [{ glyph: '🍄', name: 'Mushroom' }], compact: true, picks: [{ glyph: '◈', name: 'Soft Focus' }, { glyph: '☠', name: 'Greed', curse: true }],
  materials: [{ glyph: '🧵', count: 2 }], trickleDrops: 0 };

// ---------------- seams ----------------
test('the overlays seam: the wash, the recap, the payout and the table carry the DOM text, presses click the DOM controls', () => {
  timers.length = 0;
  const hud = new FakeEl('div');
  const ov = createOverlays(hud);
  let seam = null;
  const off = onRunEnds((s) => { seam = s; });
  assert.ok(seam && typeof seam.observe === 'function', 'the live seam is handed over');
  const heard = [];
  seam.observe((type, data) => heard.push([type, data]));

  let peaks = 0;
  ov.showSurfaceWash(() => { peaks++; }, { inMs: 3400 });
  assert.deepEqual(heard.at(-1), ['wash', { phase: 'in', inMs: 3400, holdMs: 300, outMs: 1600 }]);
  assert.equal(seam.snapshot().wash.phase, 'in');
  runTimers((tm) => tm.ms === 3400);
  assert.equal(peaks, 1, 'the DOM peak still fires');
  assert.equal(heard.at(-1)[1].phase, 'peak');
  runTimers(); runTimers();
  assert.deepEqual(heard.filter(([k]) => k === 'wash').map(([, d]) => d.phase), ['in', 'peak', 'out', 'done']);
  assert.equal(seam.snapshot().wash, null, 'a finished wash is gone from the snapshot');

  let again = 0, surface = 0;
  ov.showRecap(STATS, { onAgain: () => again++, onSurface: () => surface++ });
  const [type, recap] = heard.at(-1);
  assert.equal(type, 'recap');
  assert.equal(recap.title, 'you surface…');
  assert.equal(recap.rows[0].text, `${(4321).toLocaleString()} pts`, 'the DOM line, word for word');
  assert.ok(recap.rows.some((r) => r.kind === 'mirror' && r.chips.length === 2 && r.chips[1].curse), 'the mirror and its chips');
  assert.equal(recap.again.label, 'fall again');
  recap.again.press();
  recap.surface.press();
  assert.equal(again, 1, 'Again clicks the DOM button');
  assert.equal(surface, 1, 'Surface clicks the DOM button');
  assert.ok(seam.recapUp());

  ov.showPayout({ baseXp: 120, finalXp: 180, skillMult: 1.5, sparksEarned: 14, rankUp: 'Slipping', previousBest: 10 }, {});
  const pay = heard.at(-1)[1];
  assert.equal(heard.at(-1)[0], 'payout');
  assert.equal(pay.rows[0].final, '+120 XP × 1.5 skills = 180 XP', 'the DOM render function, ending on the DOM text');
  assert.equal(pay.rows[0].render(90), '+120 XP × 1.5 skills = 90 XP');
  assert.equal(pay.rows[1].delay, 180);
  assert.equal(pay.rows[2].text, 'RANK UP — Slipping');
  assert.equal(pay.rows[3].text, 'new personal best!');
  assert.ok(seam.snapshot().recap && seam.snapshot().payout, 'a late watcher gets the card and the payout');
  ov.hideRecap();
  assert.equal(seam.recapUp(), false);
  assert.equal(seam.snapshot().recap, null, 'a hidden recap is not caught up');

  // the fallback draft table
  let picked = null, skipped = null, rolls = 0;
  const options = [{ id: 'a', name: 'Soft', desc: 'calm', rarity: 'Rare' }, { id: 'b', name: 'Greed', desc: 'more', curse: true }];
  ov.showDraft({ wave: 2, options, rerollsLeft: 1, allowSkip: true, onPick: (b) => { picked = b; }, onSkip: (auto) => { skipped = auto; },
    onReroll: () => { rolls++; return { options: [{ id: 'c', name: 'New', desc: 'fresh' }, ...options.slice(1)], rerollsLeft: 0 }; } });
  let draft = heard.at(-1)[1];
  assert.equal(heard.at(-1)[0], 'draft');
  assert.equal(draft.title, 'loop 2 clear — she offers');
  assert.deepEqual(draft.options.map((o) => o.name), ['◈ Soft', '☠ Greed']);
  assert.equal(draft.options[0].tag, 'rare');
  assert.equal(draft.reroll.label, '🎲 reroll (1)');
  assert.equal(draft.auto, 'she chooses for you in 15s');
  draft.reroll.press();
  assert.equal(rolls, 1);
  draft = heard.at(-1)[1];
  assert.equal(draft.options[0].name, '◈ New', 'the rerolled table is told again');
  assert.equal(draft.reroll, null, 'the spent reroll button left the table');
  draft.options[0].press();
  assert.equal(picked && picked.id, 'c', 'a pick clicks the DOM card');
  assert.equal(heard.at(-1)[0], 'draft-end');
  assert.equal(skipped, null);
  off();
  ov.dispose();
});

test('the plan row: one source of words for the DOM row and the headset, told when the row fades in', () => {
  const row = planRowFor({ daily_gift: true });
  const view = planRowView({ row, plans: { currency: 'USD', basic: { name: 'Basic', monthly: '5' } } });
  assert.equal(view.label, 'Get Basic');
  assert.equal(view.price, 'USD 5 a month');
  const box = buildPlanRow({ doc: document, row, plans: { currency: 'USD', basic: { name: 'Basic', monthly: '5' } }, env: {} });
  assert.equal(box.children[0].textContent, view.line);
  assert.equal(box.children[1].textContent, view.label);
  assert.equal(box.children[2].textContent, view.price);

  timers.length = 0;
  const ov = createOverlays(new FakeEl('div'));
  let seam = null;
  const off = onRunEnds((s) => { seam = s; });
  const heard = [];
  seam.observe((type, data) => heard.push([type, data]));
  ov.showRecap({ ...STATS, compact: false }, { onAgain() {}, onSurface() {} });
  const real = globalThis.setTimeout;
  let planFn = null;
  globalThis.setTimeout = (f) => { planFn = f; return 1; };
  try { ov.showPayout({ baseXp: 10, finalXp: 10, skillMult: 1, sparksEarned: 0, daily_gift: true }, { plans: null }); }
  finally { globalThis.setTimeout = real; }
  assert.ok(planFn, 'the row waits on its own delay');
  assert.notEqual(heard.at(-1)[0], 'plan', 'nothing before the row fades in');
  planFn();
  assert.deepEqual(heard.at(-1)[0], 'plan');
  assert.equal(heard.at(-1)[1].label, 'Get Basic');
  off();
  ov.dispose();
});

test('the bloom seam: momentFeel tells the peak and the timing it animates, and only when it blooms', () => {
  const hadEl = 'Element' in globalThis;
  globalThis.Element = class { animate() {} };
  FakeEl.prototype.animate = function animate() { return { cancel() {}, set onfinish(v) {} }; };
  try {
    const mf = createMomentFeel(new FakeEl('div'));
    const heard = [];
    mf.observe((type, data) => heard.push([type, data]));
    mf.bloom(0);
    assert.equal(heard.length, 0, 'no bloom, no word');
    mf.bloom(0.3);
    assert.equal(heard[0][0], 'bloom');
    assert.equal(heard[0][1].peak, 0.3);
    assert.equal(heard[0][1].inMs, BLOOM_IN_MS);
    assert.equal(heard[0][1].holdMs, BLOOM_HOLD_MS);
    assert.equal(heard[0][1].outMs, BLOOM_OUT_MS);
    mf.dispose();
  } finally {
    if (!hadEl) delete globalThis.Element;
    delete FakeEl.prototype.animate;
  }
});

// ---------------- the presenter ----------------
/** A fake of the run-ends seam. */
function fakeSeam(snap = {}) {
  const watchers = new Set(), moments = new Set();
  const s = {
    up: { recap: false, draft: false }, roots: [],
    observe(fn) { watchers.add(fn); return () => watchers.delete(fn); },
    observeMoments(fn) { moments.add(fn); return () => moments.delete(fn); },
    snapshot: () => ({ wash: null, draft: null, recap: null, payout: null, plan: null, ...snap }),
    recapUp: () => s.up.recap, draftUp: () => s.up.draft, alive: () => true,
    draftChromes: () => s.roots,
    send(type, data) { for (const f of watchers) f(type, data); },
    moment(type, data) { for (const f of moments) f(type, data); },
    get watching() { return watchers.size + moments.size; },
  };
  return s;
}
const recapView = (presses) => ({
  title: 'you surface…', tallying: 'tallying…',
  rows: [{ kind: 'line', cls: 'cf-recap-score', text: '4,321 pts' }, { kind: 'line', cls: '', text: 'Teasing · 4 loops · you sank 1,234 m' },
    { kind: 'mirror', head: '— the mirror —', chips: [{ text: '◈ Soft Focus' }, { text: '☠ Greed', curse: true }], lines: ['the haul: 🧵 ×2'] }],
  again: { label: 'fall again', press: () => presses.push('again') },
  surface: { label: 'wake up', press: () => presses.push('surface') },
});
const make = (source, xr = fakeXr()) => ({ xr, p: createXrEnds({ THREE, kit, xr, source, createCanvas: stubCanvas, loadImage: (u, done) => done(null) }) });

test('the Surfacing: a slow warm fade on the frame clock that never passes its comfort cap', () => {
  const seam = fakeSeam();
  const { xr, p } = make(seam);
  p.mount();
  const wash = p.world.wash;
  assert.equal(wash.mesh.parent, xr.head, 'a shell round the eyes');
  assert.equal(wash.mesh.renderOrder, E.ORDER.wash);
  assert.ok(E.ORDER.wash > 24 && E.ORDER.wash < 998, 'over the sheets and the HUD, under the session fade');
  seam.send('wash', { phase: 'in', inMs: 3400, holdMs: 300, outMs: 1600 });
  let max = 0, prev = 0, rising = true;
  for (let i = 0; i < 300; i++) {
    p.tick(1 / 72);
    const o = wash.uniforms.uOpacity.value;
    if (o + 1e-9 < prev) rising = false;
    prev = o; max = Math.max(max, o);
  }
  assert.ok(rising, 'it only rises while the DOM wash rises');
  assert.ok(max <= E.SURFACING.peakOpacity + 1e-9, `capped at ${E.SURFACING.peakOpacity}`);
  assert.ok(max > E.SURFACING.peakOpacity * 0.95, 'and reaches its cap');
  const quarter = p.channels.wash;
  assert.ok(quarter.dur >= 3400, 'over the DOM rise, never faster');
  seam.send('wash', { phase: 'out', outMs: 1600 });
  frames(p, 1700);
  assert.equal(wash.mesh.visible, false, 'gone once the white lifts');
  seam.send('wash', { phase: 'in', inMs: 3400 });
  frames(p, 200);
  seam.send('wash', { phase: 'cancel' });
  frames(p, E.SURFACING.cancelOutMs + 50);
  assert.equal(wash.mesh.visible, false, 'a cancelled wash eases away');
  // the colours carry the brightness cap
  assert.equal(E.scaleHex('#ffffff', 0.82), '#d1d1d1');
  assert.equal(E.surfacingStops().a[0], E.scaleHex('#fff8fc', E.SURFACING.brightness));
  p.unmount();
});

test('the recap card: built from the seam, rows arrive, the payout counts on the frame clock, Again clicks through', () => {
  const before = live();
  const seam = fakeSeam();
  const presses = [];
  const { xr, p } = make(seam);
  xr.headLocked.rotation.y = -0.5;   // the head looks to the right: the card opens there
  p.mount();
  seam.up.recap = true;
  seam.send('recap', recapView(presses));
  const card = p.world.card.card;
  assert.equal(card.object3D.parent, xr.rigLocked, 'in the rig, not glued to the head');
  assert.equal(card.panel.mesh.parent, card.object3D);
  const pos = card.object3D.position;
  assert.ok(pos.x > 0, 'where the head looked');
  const d = Math.hypot(pos.x, pos.y, pos.z);
  assert.ok(d >= 1.4 && d <= 1.8, `at ${d.toFixed(2)} m, within reach`);
  assert.ok(pos.y < 0, 'a little low');
  assert.ok(Math.abs(card.object3D.scale.x - d) < 1e-9, 'scaled so the text keeps its designed angle');
  frames(p, 2500);
  assert.ok(card.panel.opacity > 0.99, 'faded in');
  const drawsBefore = card.panel.draws;

  seam.send('payout', { rows: [{ cls: '', total: 180, render: (v) => `+${v} XP`, final: '+180 XP', delay: 0 },
    { cls: 'cf-recap-rankup', text: 'RANK UP — Slipping' }] });
  p.tick(0.3);
  const mid = card.widgets.payoutSlots[0].props.text;
  assert.match(mid, /^\+\d+ XP$/);
  assert.notEqual(mid, '+180 XP', 'still counting');
  frames(p, RECAP_COUNT_MS + 600);
  assert.equal(card.widgets.payoutSlots[0].props.text, '+180 XP', 'lands exactly on the DOM text');
  assert.equal(card.widgets.payoutSlots[1].props.color, E.RECAP.rankup);
  assert.ok(card.panel.draws - drawsBefore <= 2, 'the count re-uploads only the small payout panel, not the card');
  assert.ok(card.payPanel.draws > 5);

  // a press on the card's words is kept off the game; a press on Again clicks the DOM button
  assert.equal(rayPress(xr, card.panel, { x: 10, y: 10, w: 2, h: 2 }), true, 'the card keeps a stray press');
  assert.deepEqual(presses, []);
  const catchTarget = xr.targets.find((tg) => tg.object3D === card.panel.mesh);
  const drawsAtRest = card.panel.draws;
  for (let i = 0; i < 20; i++) { catchTarget.onRay({ phase: 'hover', uv: { x: i / 20, y: 0.5 }, pointerId: 0 }); p.tick(1 / 72); }
  catchTarget.onRay({ phase: 'leave', uv: null, pointerId: 0 });
  p.tick(1 / 72);
  assert.equal(card.panel.draws, drawsAtRest, 'a ray moving over the card never re-uploads it');
  assert.equal(rayPress(xr, card.btnPanel, card.widgets.again), true);
  assert.deepEqual(presses, ['again']);

  // the plan row says where to go and takes no press
  seam.send('plan', { line: 'Open today. Basic keeps it open.', label: 'Get Basic', price: '' });
  frames(p, 1600);
  assert.match(card.widgets.planLink.props.text, /Get Basic · on your desktop/);
  assert.equal(card.widgets.planLink.interactive, false, 'no link opens in a headset');
  assert.ok(xr.targets.every((tg) => tg.object3D !== card.planPanel.mesh), 'the plan row takes no ray');
  assert.ok(card.planPanel.opacity > 0.95, 'faded in over the DOM 1.4 s');
  assert.ok(card.usedHeight <= card.height);
  assert.deepEqual(presses, ['again']);

  // the DOM recap closes: the card fades, leaves the ray and frees its texture
  seam.up.recap = false;
  frames(p, 600);
  assert.equal(p.world.card, null);
  assert.equal(xr.targets.length, 0);
  p.unmount();
  assert.deepEqual(live(), before, 'every texture, material and geometry freed');
});

test('a press reaches the DOM only while its control is really up', () => {
  const seam = fakeSeam();
  const presses = [];
  const { xr, p } = make(seam);
  p.mount();
  seam.up.recap = true;
  seam.send('recap', recapView(presses));
  frames(p, 1500);
  const card = p.world.card.card;
  seam.up.recap = false;   // the DOM recap closed between frames
  rayPress(xr, card.btnPanel, card.widgets.again);
  assert.deepEqual(presses, [], 'a stale card never starts a second descent');
  p.unmount();
});

test('a session that starts at the recap catches up from the snapshot, counts already landed', () => {
  const presses = [];
  const seam = fakeSeam({ recap: recapView(presses), payout: { rows: [{ total: 50, render: (v) => `+${v} XP`, final: '+50 XP', delay: 0 }] },
    plan: { line: 'Open today. Basic keeps it open.', label: 'Get Basic', price: 'USD 5 a month' } });
  seam.up.recap = true;
  const { xr, p } = make(seam);
  assert.ok(p.state.recap, 'kept before any session');
  xr.emit('start');
  p.mount();
  p.tick(1 / 72);
  const card = p.world.card.card;
  assert.equal(card.widgets.payoutSlots[0].props.text, '+50 XP');
  assert.equal(card.widgets.planPrice.props.text, 'USD 5 a month');
  p.unmount();
});

test('the edge bloom: calm, capped, eased in and out on the frame clock', () => {
  const seam = fakeSeam();
  const { xr, p } = make(seam);
  p.mount();
  const bloom = p.world.bloom;
  assert.equal(bloom.mesh.parent, xr.head);
  assert.ok(bloom.mesh.renderOrder < 20, 'under the HUD');
  seam.moment('bloom', { peak: 0.6, inMs: 420, holdMs: 260, outMs: 1500, rgb: '255,176,112', clearPct: 58 });
  let max = 0;
  for (let i = 0; i < 72 * 3; i++) { p.tick(1 / 72); max = Math.max(max, bloom.uniforms.uOpacity.value); }
  assert.ok(max <= E.BLOOM.maxPeak + 1e-9, 'never past the headset cap');
  assert.ok(max > E.BLOOM.maxPeak * 0.95);
  assert.equal(bloom.mesh.visible, false, 'and gone again');
  p.unmount();
});

/** A fake .cf-boonpick chrome root the way boonPick.js and chaosRun.js build it. */
function chromeRoot() {
  const root = new FakeEl('div'); root.className = 'cf-boonpick'; root.hidden = true;
  const cap = new FakeEl('div'); cap.className = 'cf-boonpick-cap';
  const btns = new FakeEl('div'); btns.className = 'cf-boonpick-btns';
  const reroll = new FakeEl('button'); reroll.className = 'sf-btn cf-boonpick-reroll';
  const resist = new FakeEl('button'); resist.className = 'sf-btn cf-boonpick-resist'; resist.textContent = '♥ resist (+1)';
  btns.append(reroll, resist); root.append(cap, btns);
  const clicks = { reroll: 0, resist: 0 };
  reroll.addEventListener('click', () => clicks.reroll++);
  resist.addEventListener('click', () => clicks.resist++);
  return { root, cap, reroll, resist, clicks };
}

test('the draft chrome: caption, reroll and resist read from the DOM, pressed through the DOM buttons', () => {
  const before = live();
  const seam = fakeSeam();
  const c = chromeRoot();
  seam.roots = [c.root];
  const { xr, p } = make(seam);
  p.mount();
  frames(p, 200);
  assert.equal(p.world.chrome, null, 'nothing while the chrome is hidden');
  c.root.hidden = false;
  c.cap.textContent = 'aim a card to read it · click to take it';
  c.reroll.textContent = '🎲 reroll (2)';
  frames(p, 400);
  const sheet = p.world.chrome.sheet;
  assert.ok(sheet.panel.opacity > 0.99);
  assert.equal(sheet.panel.mesh.parent, xr.rigLocked);
  const pos = sheet.panel.mesh.position;
  assert.ok(pos.y < 0 && Math.hypot(pos.x, pos.y, pos.z) >= 1.4, 'under the cards, within reach');
  assert.equal(sheet.widgets.reroll.props.label, '🎲 reroll (2)');
  assert.equal(sheet.widgets.resist.props.label, '♥ resist (+1)');
  assert.equal(rayPress(xr, sheet.panel, sheet.widgets.reroll), true);
  assert.equal(c.clicks.reroll, 1, 'the DOM reroll ran');
  c.resist.hidden = true;   // resist is not revealed yet
  frames(p, 100);
  assert.equal(sheet.widgets.resist.visible, false);
  assert.equal(rayPress(xr, sheet.panel, { x: 0, y: 0, w: 4, h: 4 }), false, 'the caption lets a press through to the cards');
  c.cap.textContent = 'Soft Focus · rare — the fall slows when you breathe';
  frames(p, 100);
  assert.ok(texts.some((s) => s.includes('Soft Focus')), 'the aimed card is read out');
  c.root.hidden = true;
  frames(p, 500);
  assert.equal(p.world.chrome, null, 'it fades and frees itself');
  p.unmount();
  assert.deepEqual(live(), before);
});

test('the fallback table: shown only from the DOM table, every control clicks the DOM one', () => {
  const seam = fakeSeam();
  const { xr, p } = make(seam);
  p.mount();
  const presses = [];
  const opt = (id, extra = {}) => ({ id, name: `◈ ${id}`, desc: 'a long description that wraps onto a second line in the world', flavor: '',
    tag: 'rare', rarity: 'rare', art: `https://ccp.art/boons/${id}.png`, press: () => presses.push(id), ...extra });
  seam.up.draft = true;
  seam.send('draft', { title: 'loop 2 clear — she offers', options: [opt('a'), opt('b', { curse: true })],
    reroll: { label: '🎲 reroll (1)', enabled: true, press: () => presses.push('reroll') },
    resist: { label: '♥ resist (+1 resistance)', press: () => presses.push('resist') }, auto: 'she chooses for you in 15s' });
  frames(p, 400);
  const table = p.world.table.table;
  assert.equal(table.count, 2);
  assert.equal(rayPress(xr, table.panel, table.widgets.rows[1]), true);
  assert.equal(rayPress(xr, table.panel, table.widgets.reroll), true);
  assert.equal(rayPress(xr, table.panel, table.widgets.resist), true);
  assert.deepEqual(presses, ['b', 'reroll', 'resist']);
  seam.send('draft', { title: 'loop 2 clear — she offers', options: [opt('a'), opt('b')], reroll: null, resist: null, auto: 'she chooses for you in 14s' });
  assert.equal(p.world.table.table, table, 'same count: updated in place');
  assert.equal(table.widgets.auto.props.text, 'she chooses for you in 14s');
  assert.equal(table.widgets.reroll.visible, false);
  seam.up.draft = false;
  seam.send('draft-end', {});
  frames(p, 400);
  assert.equal(p.world.table, null);
  p.unmount();
});

test('install: follows the live seam, mounts on start, ticks on frame, frees everything on end', () => {
  const before = live();
  const xr = fakeXr();
  let hand = null;
  const seam = fakeSeam();
  const inst = installXrEnds({ THREE, kit, xr, onEnds: (fn) => { hand = fn; fn(seam); return () => { hand = null; }; },
    createCanvas: stubCanvas, loadImage: (u, done) => done(null) });
  assert.ok(seam.watching > 0, 'watching before any session');
  xr.emit('start');
  assert.equal(inst.presenter.mounted, true);
  xr.emit('frame', 1 / 72);
  assert.ok(inst.presenter.clock > 0, 'the session frame drives it');
  xr.emit('end');
  assert.equal(inst.presenter.mounted, false);
  assert.equal(xr.subs.frame.size, 0);
  assert.deepEqual(live(), before);
  inst.dispose();
  assert.equal(seam.watching, 0);
  assert.equal(hand, null);
});

test('the presenter runs on the frame clock only: no window timers, no rAF', () => {
  const calls = { timeout: 0, raf: 0 };
  const realTimeout = window.setTimeout, realRaf = globalThis.requestAnimationFrame;
  window.setTimeout = () => { calls.timeout++; return 0; };
  globalThis.requestAnimationFrame = () => { calls.raf++; return 0; };
  try {
    const seam = fakeSeam();
    const { p } = make(seam);
    p.mount();
    seam.up.recap = true;
    seam.send('wash', { phase: 'in', inMs: 3400 });
    seam.send('recap', recapView([]));
    seam.send('payout', { rows: [{ total: 9, render: (v) => `${v}`, final: '9', delay: 0 }] });
    frames(p, 3000);
    p.unmount();
  } finally { window.setTimeout = realTimeout; globalThis.requestAnimationFrame = realRaf; }
  assert.deepEqual(calls, { timeout: 0, raf: 0 });
});

test('rule zero: the headset module loads only on the web page with the stand-in host, never inside the app', () => {
  const ov = read('game/overlays.js');
  assert.match(ov, /if \(endsHosted \|\| endsHostMode !== 'web' \|\| headsetEndsLoad\) return;/);
  assert.match(ov, /import\('\.\/xrEnds\.js'\)/);
  for (const f of ['game/overlays.js', 'game/momentFeel.js', 'game/planCard.js', 'game/chaosRun.js']) {
    assert.doesNotMatch(read(f), /from '\.\/xrEnds\.js'|engine\/xr\/ends/, `${f} never imports the headset code`);
  }
  assert.equal(readChrome(null), null);
  const xe = read('game/xrEnds.js');
  assert.doesNotMatch(xe, /setTimeout|setInterval|requestAnimationFrame\(/, 'no window timers in the presenter');
});
