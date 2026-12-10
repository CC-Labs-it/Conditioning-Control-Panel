// node --test dome/cut/tests/picker-pages.test.mjs   lane PICKER (2026-12-10). The owner, in the headset: "in the level
// picker I got no way to scroll or select other levels". The house's pickers (Play and the session picker) now list
// EVERY level, six to a page, shortest first, with two arrows and "page n of m" at the right end of the pills row; the
// stick up or down turns the page; the page is kept between visits and follows the video a run played. The pure rules,
// the panel on the real UI kit, the stream lane mounted in node as the house mounts it, and the lobby's Enter button
// with the picked video's thumbnail.
import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';
import { createCut } from '../core/contract.js';
import { PAGE, allLevels, pageCount, clampPage, pageOf, pageOfId, pageLine, stickStep } from '../stream/flow.js';

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });

// fourteen levels, lengths out of order, one with no Deeper show (no author)
const levels = Array.from({ length: 14 }, (_, k) => ({ id: String(1000 + k), title: 'level ' + k, length: 100 + ((k * 37) % 14) * 10, author: k === 3 ? null : 'maker' }));

test('every level, shortest first; six to a page; the ends stop; the stick maps to a step', () => {
  const all = allLevels(levels, []);
  assert.equal(all.length, 14, 'every level, not three');
  for (let i = 1; i < all.length; i++) assert.ok(all[i - 1].duration <= all[i].duration, 'shortest first');
  assert.deepEqual([PAGE.cols, PAGE.rows, PAGE.size], [3, 2, 6]);
  assert.equal(pageCount(14), 3);
  assert.equal(pageCount(48), 8, 'the 48 catalogue levels: eight pages');
  assert.equal(pageCount(0), 1);
  assert.equal(clampPage(-1, 14), 0);
  assert.equal(clampPage(9, 14), 2);
  assert.equal(clampPage(1.7, 14), 1);
  assert.equal(pageOf(all, 2).length, 2, 'the last page holds what is left');
  assert.deepEqual(pageOf(all, 1).map((v) => v.id), all.slice(6, 12).map((v) => v.id));
  assert.equal(pageOfId(all, all[13].id), 2);
  assert.equal(pageOfId(all, 'nope'), -1);
  assert.equal(pageLine(1, 8), 'page 2 of 8');
  assert.deepEqual(['down', 'up', 'left', 'right', null].map(stickStep), [1, -1, 0, 0, 0]);
  assert.ok(!/[–—!]/.test(pageLine(0, 1)), 'no dash or exclamation mark');
});

// ---------------------------------------------------------------- the panel, on the real kit
const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const kit = await import('../../../dtrh/engine/xr/ui/index.js');
const { createPickPanel } = await import('../stream/panels.js');
const { createPickHot } = await import('../score/pickHot.js');
function stubCanvas(w = 1, h = 1) {
  const texts = [];
  const ctx = {
    texts, font: '10px x', fillStyle: '', strokeStyle: '', lineWidth: 1, globalAlpha: 1, textAlign: 'left', textBaseline: 'alphabetic',
    shadowColor: '', shadowBlur: 0, shadowOffsetY: 0, filter: 'none', letterSpacing: '0px', fills: 0,
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText(s) { texts.push(String(s)); }, strokeText() {}, drawImage() {}, stroke() {}, fill() { this.fills++; }, clearRect() { texts.length = 0; }, fillRect() {},
    createLinearGradient() { return { addColorStop() {} }; }, createRadialGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arc() {}, arcTo() {}, closePath() {}, clip() {}, translate() {}, rotate() {}, scale() {}, setTransform() {},
    roundRect() {},
  };
  return { width: w, height: h, getContext: () => ctx, style: {} };
}
const textsOf = (p) => { p.update(performance.now() + 1e6); return p.ctx ? p.ctx.texts : []; };
const uvOf = (p, w) => ({ x: (w.x + w.w / 2) / p.width, y: 1 - (w.y + w.h / 2) / p.height });
const press = (p, w, id = 1) => { const uv = uvOf(p, w); p.onRay({ phase: 'down', uv, pointerId: id }); p.onRay({ phase: 'up', uv, pointerId: id }); };
const none = () => {};
const houseOf = (kind, pages) => ({ kind, copy: { title: 'pick a level', sub: 'every level', row: 'difficulty', back: 'back', hint: () => 'hint' },
  pills: kind === 'play' ? ['easy', 'medium', 'hard'] : ['plain', 'deeper'], maxPills: 3, onHouse: none, onBack: none, onPage: (s) => pages.push(s) });

test('the house picker: six cards in two rows, the arrows and the page line in the pills row, the up arrow dim on the first page', () => {
  const pages = [];
  const pk = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: none, house: houseOf('play', pages) });
  const all = allLevels(levels, []);
  pk.show({ cards: pageOf(all, 0), houseValue: 'medium', page: 0, pages: 3 });
  assert.equal(pk.cells.length, 6);
  assert.ok(pk.cells.every((c) => c.b.visible));
  assert.ok(pk.cells[3].b.y > pk.cells[0].b.y && pk.cells[3].b.x === pk.cells[0].b.x, 'the fourth card starts the second row');
  const [up, down] = pk.arrows;
  assert.ok(up.b.visible && down.b.visible);
  assert.equal(up.b.interactive, false, 'no page before the first');
  assert.equal(down.b.interactive, true);
  assert.ok(up.b.y === pk.housePills[0].y && down.b.x === up.b.x && down.b.y > up.b.y, 'up in the pills row, down under it, as the stick moves');
  assert.ok(up.b.x > pk.housePills[2].x + pk.housePills[2].w, 'right of the difficulty pills');
  const t = textsOf(pk.panel);
  assert.ok(t.includes('page 1 of 3'), t.join('|'));
  assert.ok(t.includes('level 0') || t.some((x) => x.startsWith('level ')), 'card titles drawn');
  press(pk.panel, up.b);
  press(pk.panel, down.b);
  assert.deepEqual(pages, [1], 'the dim arrow takes no press; down asks for the next page');
  // the last page: two cards, the down arrow dim
  pk.show({ cards: pageOf(all, 2), houseValue: 'medium', page: 2, pages: 3 });
  assert.equal(pk.cells.filter((c) => c.b.visible).length, 2);
  assert.equal(pk.arrows[1].b.interactive, false);
  assert.equal(pk.arrows[0].b.interactive, true);
  assert.ok(textsOf(pk.panel).includes('page 3 of 3'));
  // one page only: no arrows, no page line
  pk.show({ cards: pageOf(all, 0).slice(0, 3), houseValue: 'medium', page: 0, pages: 1 });
  assert.ok(pk.arrows.every((a) => !a.b.visible));
  assert.ok(!textsOf(pk.panel).some((x) => x.startsWith('page ')));
  // the session kind has the same grid and arrows beside its two pills
  const sp = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: none, house: houseOf('session', []) });
  sp.show({ cards: pageOf(all, 0), houseValue: 'plain', page: 0, pages: 3 });
  assert.equal(sp.cells.filter((c) => c.b.visible).length, 6);
  assert.ok(sp.arrows.every((a) => a.b.visible));
});

test('the cut page picker keeps its three cards, roll again and no arrows', () => {
  const pk = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: none, onLen: none, onRoll: none, onFree: none });
  assert.equal(pk.cells.length, 3);
  assert.deepEqual(pk.arrows, []);
  assert.equal(pk.pageText, null);
});

test('the arrows light on their own quads (no picker redraw) and a laser press lands on them through the panel', () => {
  const pages = [];
  const pk = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: none, house: houseOf('play', pages) });
  const hot = createPickHot({ THREE, pick: pk, createCanvas: stubCanvas, upload: () => {} });
  pk.show({ cards: pageOf(allLevels(levels, []), 0), houseValue: 'easy', page: 0, pages: 3 });
  hot.frame(0);
  const draws0 = pk.panel.draws;
  pk.panel.onRay({ phase: 'hover', uv: uvOf(pk.panel, pk.arrows[1].b), pointerId: 1 });
  hot.frame(16);
  assert.equal(pk.panel.draws, draws0, 'lighting the arrow does not draw the picker again');
  assert.equal(hot.stats().on, 1);
  // menu shots (house/menuShots.js) find the widget a ray meets on 'cut-pick': the arrow is an interactive one there
  const at = pk.panel.widgetAt(uvOf(pk.panel, pk.arrows[1].b));
  assert.ok(at && at.widget === pk.arrows[1].b && at.widget.interactive);
  assert.equal(pk.panel.name, 'cut-pick');
  // posters handed over together: one change
  const img = { complete: true, naturalWidth: 10, naturalHeight: 10, width: 10, height: 10 };
  pk.setPosters([[0, img], [4, img], [9, img]]);
  assert.equal(pk.state.posters[0], img);
  assert.equal(pk.state.posters[4], img);
  assert.equal(pk.state.posters.length, 6, 'a pair past the page is ignored');
});

// ---------------------------------------------------------------- the stream lane mounted in node, as the house mounts it
async function mountStream({ houseKnob, tracks = levels, images = 'never' }) {
  const store = (() => { const m = new Map(); return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)) }; })();
  globalThis.window = { localStorage: store, addEventListener() {}, removeEventListener() {} };
  globalThis.document = { createElement: () => stubCanvas() };
  const loads = [];
  globalThis.Image = class {
    constructor() { this.onload = null; this.onerror = null; this._src = ''; this.complete = false; this.naturalWidth = 0; }
    get src() { return this._src; }
    set src(v) { this._src = v; loads.push(v); if (images === 'load') setTimeout(() => { this.complete = true; this.naturalWidth = 64; this.naturalHeight = 36; if (this.onload) this.onload(); }, 1); }
  };
  globalThis.location = { search: '', pathname: '/dome/cut/', assign() { throw new Error('no reload, ever'); } };
  globalThis.fetch = async (url) => {
    const u = String(url);
    if (u.startsWith('/__cut/pool.json')) return { ok: true, status: 200, json: async () => ({ videos: [] }) };
    if (u.startsWith('/__cut/tracks.json')) return { ok: true, status: 200, json: async () => ({ tracks }) };
    return { ok: false, status: 503, json: async () => ({ error: 'offline in a test' }) };
  };
  const subs = new Map();
  const dome = { on(n, fn) { if (!subs.has(n)) subs.set(n, new Set()); subs.get(n).add(fn); return () => subs.get(n).delete(fn); },
    emit(n, e) { for (const fn of subs.get(n) || []) fn(e); } };
  const { mount } = await import('../stream/index.js');
  const cut = createCut();
  const field = new THREE.Group();
  const canvas = { getBoundingClientRect: () => ({ left: 0, top: 0, width: 100, height: 100 }), addEventListener() {}, removeEventListener() {}, style: {} };
  const camera = new THREE.PerspectiveCamera();
  const h = await mount({ THREE, renderer: { domElement: canvas }, scene: field, field, xr: null, cut, boot: { activeCamera: () => camera }, params: new URLSearchParams(''), house: houseKnob, dome });
  return { h, cut, dome, loads };
}
const knobOf = (kind, extra = {}) => ({ kind, session: 'plain', difficulty: 'medium', pills: kind === 'play' ? ['easy', 'medium', 'hard'] : ['plain', 'deeper'],
  copy: { title: 't', sub: 's', row: 'r', back: 'back', hint: () => 'h' }, onPick: none, onBack: none, onPicker: none, ...extra });
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

test('the stick and the arrows turn the page; nothing turns off the picker or while the room is held; the page follows the run', async () => {
  const was = { fetch: globalThis.fetch, error: console.error };
  const errors = [];
  console.error = (...a) => { errors.push(a.map(String).join(' ')); };
  let held = false;
  try {
    const picks = [];
    const m = await mountStream({ houseKnob: knobOf('play', { blocked: () => held, onPick: (p) => picks.push(p) }) });
    const all = allLevels(levels, []);
    let st = m.h.api.state();
    assert.deepEqual(st.paging && [st.paging.page, st.paging.pages, st.paging.levels, st.paging.shown], [0, 3, 14, 6]);
    assert.deepEqual(st.cards.map((c) => c.id), all.slice(0, 6).map((v) => v.id));
    m.dome.emit('stick', { hand: 'right', dir: 'down' });
    st = m.h.api.state();
    assert.equal(st.paging.page, 1, 'the stick pushed down shows the next page');
    assert.deepEqual(st.cards.map((c) => c.id), all.slice(6, 12).map((v) => v.id));
    m.dome.emit('stick', { hand: 'left', dir: 'left' });
    assert.equal(m.h.api.state().paging.page, 1, 'left and right are the turn, never a page');
    assert.equal(m.h.api.turn(1), 2, 'the down arrow');
    assert.equal(m.h.api.turn(1), 2, 'the last page stops');
    m.dome.emit('stick', { hand: 'left', dir: 'down' });
    assert.equal(m.h.api.state().paging.page, 2);
    held = true;
    m.dome.emit('stick', { hand: 'right', dir: 'up' });
    assert.equal(m.h.api.turn(-1), 2, 'a card holds the room: no page turns');
    held = false;
    m.dome.emit('stick', { hand: 'right', dir: 'up' });
    assert.equal(m.h.api.state().paging.page, 1);
    assert.equal(m.h.api.state().paging.sticks, 3, 'three pages turned by the stick (the sideways push and the held one are not counted)');
    // a pick on page 1 starts its run; the stick does nothing while the run loads
    assert.ok(m.h.api.pick(2));
    assert.equal(picks[0].id, all[8].id);
    m.dome.emit('stick', { hand: 'right', dir: 'up' });
    assert.equal(m.h.api.state().paging.page, 1, 'no page turns off the picker');
    // back at the picker (asleep then awake, as the house does): the same page, the card just played on it
    m.h.api.sleep(); m.h.api.wake();
    st = m.h.api.state();
    assert.equal(st.paging.page, 1);
    assert.ok(st.cards.some((c) => c.id === all[8].id));
    // the CCP app's pick of a level on the last page: back at the picker, that page
    assert.equal(m.h.api.playId(all[13].id), true);
    m.h.api.sleep(); m.h.api.wake();
    assert.equal(m.h.api.state().paging.page, 2);
    m.h.dispose();
    assert.deepEqual(errors.filter((e) => /threw|is not defined/.test(e)), []);
  } finally { globalThis.fetch = was.fetch; console.error = was.error; }
});

test('posters: the page\'s land together, the next page is asked for ahead, and a page shown again draws them at once', async () => {
  const was = { fetch: globalThis.fetch };
  try {
    const m = await mountStream({ houseKnob: knobOf('session'), images: 'load' });
    const all = allLevels(levels, []);
    assert.equal(m.loads.length, 12, 'the six on the page and the six on the next');
    assert.ok(m.loads.every((u) => /^\/__cut\/poster\/\d+$/.test(u)), 'the kit\'s poster route');
    assert.equal(m.h.api.state().paging.posters, 0, 'not handed over one by one');
    await sleep(220);
    assert.equal(m.h.api.state().paging.posters, 6, 'handed over together');
    m.h.api.turn(1);
    assert.equal(m.h.api.state().paging.posters, 6, 'the next page was asked for ahead: its posters show at once');
    assert.equal(m.loads.length, 14, 'and the page after it (two left) is asked for now');
    m.h.api.turn(-1);
    assert.equal(m.h.api.state().paging.posters, 6);
    assert.equal(m.loads.length, 14, 'a page shown before is never asked for again');
    assert.ok(m.h.api.state().paging.kept <= 24);
    assert.ok(all.length === 14);
    m.h.dispose();
  } finally { globalThis.fetch = was.fetch; }
});

// ---------------------------------------------------------------- the lobby's Enter button, with the thumbnail
const { enterButton, THUMB } = await import('../../house/listen.js');
function fakeDoc() {
  const el = (tag) => ({ tag, id: '', style: {}, children: [], parentNode: null, textContent: '',
    set src(v) { this._src = v; }, get src() { return this._src; },
    replaceChildren(...c) { this.children = c; for (const k of c) k.parentNode = this; this.textContent = c.map((k) => k.textContent || '').join(''); },
    removeChild(k) { this.children = this.children.filter((x) => x !== k); k.parentNode = null; },
    querySelector(sel) { return this.children.find((k) => '#' + k.id === sel) || null; } });
  const button = el('button');
  button.id = 'enter-vr';
  return { button, getElementById: (id) => (id === 'enter-vr' ? button : null), createElement: el };
}

test('the Enter button shows the picked video\'s thumbnail beside its words, and plain words for Drift or with no picture', () => {
  const doc = fakeDoc();
  let bridgeOn = false;
  const b = enterButton({ doc, presenting: () => false, thumbOf: (it) => (it.mode !== 'drift' && bridgeOn ? 'https://pc.example/__cut/poster/' + it.track + '?t=x' : null) });
  const it = { mode: 'play', track: '39326', difficulty: 'medium' };
  b.set('Enter VR: Play, Drop For Cock 2, medium', it);
  assert.equal(doc.button.textContent, 'Enter VR: Play, Drop For Cock 2, medium', 'no picture yet: the words alone');
  assert.equal(doc.button.querySelector('#enter-vr-thumb'), null);
  bridgeOn = true;
  b.refresh();
  const img = doc.button.querySelector('#enter-vr-thumb');
  assert.ok(img, 'the bridge came on: the thumbnail shows');
  assert.equal(img.src, 'https://pc.example/__cut/poster/39326?t=x');
  assert.ok(img.style.cssText.includes(`width:${THUMB.w}px`) && img.style.cssText.includes(`height:${THUMB.h}px`));
  assert.equal(doc.button.children[1].textContent, 'Enter VR: Play, Drop For Cock 2, medium', 'the words beside it');
  assert.equal(doc.button.style.display, 'inline-flex');
  b.refresh();
  assert.equal(doc.button.querySelector('#enter-vr-thumb'), img, 'the same picture is never loaded again');
  img.onerror();
  assert.equal(doc.button.querySelector('#enter-vr-thumb'), null, 'a picture that does not load leaves the words');
  b.refresh();
  assert.ok(doc.button.querySelector('#enter-vr-thumb'), 'asked again on the next refresh');
  b.set('Enter VR: Drift', { mode: 'drift' });
  assert.equal(doc.button.textContent, 'Enter VR: Drift');
  assert.equal(doc.button.style.display, '');
  b.set(null);
  assert.equal(doc.button.textContent, 'Enter VR');
});
