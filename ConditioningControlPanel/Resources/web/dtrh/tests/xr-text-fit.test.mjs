import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

/* Preview bug 11 (12 December 2026, ccp-bugs #1878, a staff tester on the 7.4.7 build): "almost all the descriptive text
 * in VR is cut off". Every headset text box of the Descent that holds a description is checked here against every
 * text the game can put in it, measured on a stub context that is a little WIDER than the real fonts (0.55 em a
 * character; Segoe UI and Arial average about 0.5), so a pass here leaves room for the headset browser's own font:
 *   the caption under a doorway prize card (engine/rewardCaption.js, was 42 characters x 2 lines),
 *   the in-tube draft caption and the fallback draft table (engine/xr/ends, were 3 and 2 lines),
 *   the Cheshire's corner line and the lesson card (game/xrVoice.js, were cut at the 1.1 degree floor),
 *   the niche card's blurbs (engine/xr/ui/nicheCard.js, 3 lines: they fit, kept as a guard).
 * Nothing here can say how the words read inside a headset. */

const fakeWindow = new EventTarget();
Object.assign(fakeWindow, { innerWidth: 1280, innerHeight: 720, setTimeout: () => 0, clearTimeout: () => {} });
globalThis.window = fakeWindow;
globalThis.document = { createElement: () => ({}), getElementById: () => null };

const { BOONS, DEEPEN_CARDS } = await import('../game/boons.js');
const { LIFETIME_BOONS, DIARY_CODEX, DIARY_VERBS } = await import('../game/catalog.js');
const { PACKS } = await import('../webhost/packs.js');
const { MAX_BLURB_LINES } = await import('../engine/xr/ui/nicheCard.js');
const { CHESHIRE } = await import('../assets/vn/cheshire_script.js');
const { CAPTION, rewardCaptionLayout, cardFit, wrapByWidth } = await import('../engine/rewardCaption.js');
const { CHROME, TABLE, PLACE } = await import('../engine/xr/ends/looks.js');
const { wrapLines: sheetWrap } = await import('../engine/xr/ends/widgets.js');
const { fitParagraph } = await import('../engine/xr/voice/text.js');
const { createXrVoice, VOICE_GROW, SAY_SHIFT_DEG, VOICE_LAYOUT } = await import('../game/xrVoice.js');
const { headsetWords: hw } = await import('../engine/xr/ui/words.js');
const kit = await import('../engine/xr/ui/index.js');
const { textPx, CSS_PX, degOfPx } = await import('../engine/xr/ui/theme.js');
const { fontOf } = await import('../engine/xr/ui/draw.js');

const stubCtx = () => ({
  font: '10px x', fillStyle: '', strokeStyle: '', globalAlpha: 1, filter: 'none', letterSpacing: '0px', texts: [],
  measureText(s) { const p = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: Array.from(String(s)).length * p * 0.55 }; },
  fillText(s) { this.texts.push(String(s)); }, drawImage() {}, stroke() {}, fill() {}, clearRect() { this.texts.length = 0; },
  createLinearGradient() { return { addColorStop() {} }; },
  save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, closePath() {}, clip() {}, translate() {}, rotate() {},
});
const words = (s) => String(s || '').split(/\s+/).filter(Boolean).join(' ');
const px = (css) => Math.round(css * CSS_PX);
const rarity = (b) => (b.curse ? 'a sin' : String(b.rarity || '').toLowerCase());

const REWARDS = [
  ...BOONS.map((b) => ({ id: b.id, glyph: b.curse ? '☠' : '◈', name: b.name, desc: b.desc })),
  ...DEEPEN_CARDS.map((b) => ({ id: b.id, glyph: '◈', name: b.name, desc: b.desc })),
  ...LIFETIME_BOONS.map((d) => ({ id: d.id, glyph: d.glyph || '◈', name: d.name, desc: d.desc || '' })),
  { id: 'gold', glyph: '🪙', name: '100 Gold', desc: 'a pouch of gold, no questions asked. spend it at the dollhouse.' },
];

test('the doorway caption shows every boon, deepen card and power-up description whole, inside its width', () => {
  assert.equal(BOONS.length + DEEPEN_CARDS.length, 46, 'the 46 the report counted');
  const ctx = stubCtx();
  let grown = 0;
  for (const r of REWARDS) {
    const L = rewardCaptionLayout(ctx, r);
    assert.equal(words(L.lines.join(' ')), words(r.desc), `${r.id}: nothing cut`);
    ctx.font = `${L.px}px x`;
    for (const l of L.lines) assert.ok(ctx.measureText(l).width <= CAPTION.textW, `${r.id}: "${l}" fits the plate`);
    assert.ok(L.px >= 24, `${r.id}: never under 24 px on the plate`);
    const fit = cardFit(L);
    assert.ok(fit.card.h / 3.05 >= 0.75, `${r.id}: the card above keeps at least 75 % of its height (${(fit.card.h / 3.05).toFixed(2)})`);
    // card and plate together keep the old footprint: the card's top and the plate's bottom never move
    assert.ok(Math.abs(fit.card.y + fit.card.h / 2 - (0.35 + 3.05 / 2)) < 1e-9, `${r.id}: card top`);
    assert.ok(Math.abs(fit.plate.y - fit.plate.h / 2 - (0.35 - 3.05 / 2 - 0.5 - 0.43)) < 1e-9, `${r.id}: plate bottom`);
    if (L.h > CAPTION.baseH) grown++;
  }
  assert.ok(grown > 0);
});

test('a description of one or two lines keeps the old plate exactly', () => {
  const ctx = stubCtx();
  const two = rewardCaptionLayout(ctx, { name: 'Golden Touch', desc: '+0.15x run multiplier, immediately.' });
  assert.deepEqual([two.h, two.px, two.ys], [200, 27, [122]]);
  const L = rewardCaptionLayout(ctx, { name: 'x', desc: 'every loop opens with 6 treats raining from the top of the screen.' });
  assert.deepEqual([L.h, L.px, L.lines.length, L.ys], [200, 27, 2, [106, 144]]);
  const fit = cardFit(L);
  assert.deepEqual([fit.card.w, fit.card.h, fit.card.y, fit.plate.w, fit.plate.h], [2.4, 3.05, 0.35, 2.75, 0.86]);
  assert.ok(Math.abs(fit.plate.y - (0.35 - 3.05 / 2 - 0.5)) < 1e-9, 'the plate where it always sat');
  assert.deepEqual(wrapByWidth(ctx, 'a ' + 'w'.repeat(60), '27px x', 600).join('').replace(' ', ''), 'a' + 'w'.repeat(60), 'a word wider than the line is cut by characters, never dropped');
});

test('junctions.js draws the caption through rewardCaption.js, with no character cap left', () => {
  const src = readFileSync(new URL('../engine/junctions.js', import.meta.url), 'utf8');
  assert.ok(src.includes('rewardCaptionLayout('), 'laid out by measured width');
  assert.ok(src.includes('cardFit('), 'the card gives up what the plate takes');
  assert.ok(!/\.length > 42/.test(src) && !src.includes('at most 2 lines'), 'the 42 x 2 cut is gone');
});

test('the in-tube draft caption holds every "name · rarity — description" whole, and its buttons stay where they were', () => {
  const ctx = stubCtx();
  const W = px(CHROME.widthCss), maxW = W - px(16) * 2;
  const font = fontOf(textPx(CHROME.capDeg), 400);
  let most = 0;
  for (const b of [...BOONS, ...DEEPEN_CARDS]) {
    const text = `${b.name} · ${rarity(b)} — ${b.desc}`;
    const lines = sheetWrap(ctx, text, font, maxW, CHROME.capLines);
    assert.equal(words(lines.join(' ')), words(text), `${b.id}: nothing cut`);
    most = Math.max(most, lines.length);
  }
  assert.ok(most > 3, 'some captions need more than the three lines it used to keep');
  // the sheet is placed by its middle: the extra lines raise it by half of what they add, so the buttons stay at -17
  const capLineH = Math.round(textPx(CHROME.capDeg) * 1.4);
  const extraDeg = degOfPx((CHROME.capLines - 3) * capLineH, PLACE.chrome.distanceM);
  assert.ok(Math.abs(PLACE.chrome.el - extraDeg / 2 - -17) < 0.15, `buttons at ${(PLACE.chrome.el - extraDeg / 2).toFixed(2)} degrees`);
});

test('the fallback draft table shows every boon description whole', () => {
  const ctx = stubCtx();
  const W = px(TABLE.widthCss), PAD = px(18), art = px(TABLE.artCss), rowPad = px(12);
  const tw = (W - PAD * 2) - rowPad * 3 - art;
  const font = fontOf(textPx(TABLE.descDeg), 400);
  for (const b of [...BOONS, ...DEEPEN_CARDS]) {
    const lines = sheetWrap(ctx, b.desc, font, tw, TABLE.descLines);
    assert.equal(words(lines.join(' ')), words(b.desc), `${b.id}: nothing cut`);
  }
});

test('the niche card blurbs fit their lines, four where the font runs wide', () => {
  const ctx = stubCtx();
  const cellW = Math.floor((1800 - px(22) * 2 - px(12)) / 2);
  for (const p of PACKS) assert.ok(wrapByWidth(ctx, p.blurb, fontOf(textPx('small'), 500), cellW - px(14) * 2).length <= MAX_BLURB_LINES, p.id);
  assert.equal(MAX_BLURB_LINES, 4);
});

// ---- the narration panels, through createXrVoice with a fake THREE and stub canvases ----
class V3 { constructor(x = 0, y = 0, z = 0) { this.x = x; this.y = y; this.z = z; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; }
  copy(v) { this.x = v.x; this.y = v.y; this.z = v.z; return this; } clone() { return new V3(this.x, this.y, this.z); } applyMatrix4() { return this; }
  distanceTo(v) { return Math.hypot(this.x - v.x, this.y - v.y, this.z - v.z); } length() { return Math.hypot(this.x, this.y, this.z); } }
class Matrix4 { copy() { return this; } invert() { return this; } }
class Ray { constructor(o = new V3(), d = new V3(0, 0, -1)) { this.origin = o; this.direction = d; } copy(r) { this.origin.copy(r.origin); this.direction.copy(r.direction); return this; } applyMatrix4() { return this; } }
class Euler { constructor() { this.x = 0; this.y = 0; this.z = 0; this.order = 'XYZ'; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Object3D { constructor() { this.position = new V3(); this.rotation = new Euler(); this.scale = new V3(1, 1, 1); this.visible = true; this.userData = {}; this.children = []; this.parent = null; this.matrixWorld = new Matrix4(); }
  add(o) { o.parent = this; this.children.push(o); } remove(o) { this.children = this.children.filter((c) => c !== o); o.parent = null; } }
const THREE = {
  SRGBColorSpace: 'srgb', LinearMipmapLinearFilter: 1008, Matrix4, Ray, Vector3: V3, Object3D,
  CanvasTexture: class { constructor(img) { this.image = img; } set needsUpdate(v) {} dispose() {} },
  MeshBasicMaterial: class { constructor(o) { Object.assign(this, { opacity: 1 }, o); } dispose() {} },
  PlaneGeometry: class { constructor(w, h) { this.parameters = { width: w, height: h }; } dispose() {} },
  Mesh: class extends Object3D { constructor(g, m) { super(); this.geometry = g; this.material = m; } },
  Group: class extends Object3D {},
};
const stubCanvas = (w, h) => { const ctx = stubCtx(); return { width: w, height: h, getContext: () => ctx }; };
function fakeXr() {
  const subs = { start: new Set(), end: new Set(), frame: new Set() };
  const rig = new THREE.Group(), headLocked = new THREE.Group(), rigLocked = new THREE.Group();
  rig.add(headLocked); rig.add(rigLocked);
  return { offered: true, presenting: false, rig, headLocked, rigLocked, head: new Object3D(), targets: [],
    on(ev, fn) { subs[ev].add(fn); return () => subs[ev].delete(fn); }, emit() {}, addRayTarget(t) { this.targets.push(t); return () => {}; } };
}
function fakeSource() {
  const watchers = new Set();
  return { observe(fn) { watchers.add(fn); return () => watchers.delete(fn); }, snapshot: () => [], send(type, data) { for (const f of [...watchers]) f(type, data); } };
}
const fakePage = { querySelector: () => null };
function make() {
  const chesh = fakeSource(), lesson = fakeSource();
  const voice = createXrVoice({ THREE, kit, xr: fakeXr(), sources: { chesh, lesson }, doc: fakePage, loadImage: () => null, createCanvas: stubCanvas });
  voice.mount();
  return { voice, chesh, lesson, ctx: stubCtx() };
}
const sayFit = { startPx: textPx('body'), minPx: textPx('small'), weight: 600, lineHeight: 1.4 };
const descFit = { startPx: textPx('body'), minPx: textPx('small'), weight: 500, lineHeight: 1.5 };
const flavorFit = { startPx: textPx('small'), minPx: textPx('small'), weight: 500, lineHeight: 1.45 };

test('the lesson card shows every codex, verb and power-up description and flavour whole; a short one looks as before', () => {
  const { voice, lesson, ctx } = make();
  const w = voice.widgets;
  const open = (desc, flavor = '') => lesson.send('open', { surface: 'lesson', kicker: 'discovered', glyph: '◈', name: 'x', desc, flavor,
    accent: '150,210,255', hint: 'click to continue ▸', blocking: true, advance: () => true });
  open('everything holds still');
  assert.deepEqual([w.lessonCard.h, w.lessonDesc.h, w.lessonCard.y * 2 + w.lessonCard.h], [980, 222, VOICE_GROW.lessonH], 'the old card, in the middle');
  const corpus = [...DIARY_CODEX.map((c) => [c.desc, '']), ...DIARY_VERBS.map((v) => [v.desc, '']), ...LIFETIME_BOONS.map((d) => [d.desc || '', d.flavor || ''])];
  let grown = 0;
  for (const [desc, flavor] of corpus) {
    open(desc, flavor);
    assert.equal(fitParagraph(ctx, hw(desc), w.lessonDesc.w, w.lessonDesc.h, descFit).cut, false, `"${desc.slice(0, 40)}": the description is whole`);
    if (flavor) assert.equal(fitParagraph(ctx, hw(flavor), w.lessonFlavor.w, w.lessonFlavor.h, flavorFit).cut, false, `"${flavor.slice(0, 40)}": the flavour is whole`);
    assert.ok(w.lessonCard.y >= 0 && w.lessonCard.y + w.lessonCard.h <= VOICE_GROW.lessonH, 'the card stays on its canvas');
    assert.ok(w.lessonHint.y + w.lessonHint.h <= w.lessonCard.y + w.lessonCard.h, 'the hint inside the card');
    assert.ok(w.lessonFlavor.y >= w.lessonDesc.y + w.lessonDesc.h, 'the flavour under the description');
    if (w.lessonCard.h > 980) grown++;
  }
  assert.ok(grown > 0);
});

test('the Cheshire\'s corner line shows every line of the script whole, growing up from where it stands', () => {
  const { voice, chesh, ctx } = make();
  const w = voice.widgets;
  const say = (text) => chesh.send('change', { surface: 'say', speaker: 'THE CHESHIRE', figure: null, text, typed: text, done: true, blocking: false });
  say('hi.');
  const floor = w.sayCard.y + w.sayCard.h;
  assert.deepEqual([floor, w.sayCard.h], [VOICE_GROW.sayH, 470 - px(26)], 'a short line: the old bubble on the canvas floor');
  const lines = [];
  const walk = (o, k) => { if (typeof o === 'string') { if (k === 'text' || k === 'line' || k === 'sub') lines.push(o); return; }
    if (o && typeof o === 'object') for (const [kk, v] of Object.entries(o)) walk(v, Array.isArray(o) ? k : kk); };
  walk(CHESHIRE, '');
  assert.ok(lines.length > 100);
  for (const t of lines) {
    say(t);
    assert.equal(fitParagraph(ctx, t, w.sayText.w, w.sayText.h, sayFit).cut, false, `"${t.slice(0, 40)}" is whole`);
    assert.equal(w.sayCard.y + w.sayCard.h, floor, 'the bubble keeps its floor');
    assert.ok(w.sayCard.y >= 0 && w.sayProp.y >= 0, 'and stays on its canvas');
  }
  // the taller canvas is placed half its extra height higher, so its floor sits where lane DESCENT put the old one
  const at = VOICE_LAYOUT.say;
  const oldFloor = at.el - degOfPx(470, at.distanceM) / 2;
  const newFloor = at.el + SAY_SHIFT_DEG - degOfPx(VOICE_GROW.sayH, at.distanceM) / 2;
  assert.ok(Math.abs(newFloor - oldFloor) < 0.2, `floor ${newFloor.toFixed(2)} against ${oldFloor.toFixed(2)} degrees`);
});
