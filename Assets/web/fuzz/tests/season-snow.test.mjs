/* The Christmas snow, round 2 (lane SNOW2, 2026-12-16; ui/season-snow*.js, a port of CCP's Services/Season snow, release
 * 7.4.7): loaded only in season; no frame while hidden, paused, ended or calm, 30 a second at most; the height map rules
 * with CCP's numbers (melt in, slump, knock, cap, coverage on arrival); piles never below their edge; and the
 * 'tc:snow-knocked' seam other lanes build on. */
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import * as Ld from '../ui/season-snow-ledge.js';
import * as Sc from '../ui/season-snow-scene.js';
import { paintFrame, SCORE_TOP } from '../ui/season-snow-paint.js';
import { wantFor, DUST_PER_MP, PLANE_PER_MP, CLOSE_PER_MP, FALL_CEILING } from '../ui/season-snow-fall.js';
import { mountSeasonSnow, SNOW_EVENT, SNOW_FPS, frameDue, knockDetail, knockShare, roomAbove, pickEdges, snowKey, PHONE_EDGES, WALK_EVERY, CALM_EVERY, CALM_SOON_MS } from '../ui/season-snow.js';

const read = (p) => readFileSync(new URL(p, import.meta.url), 'utf8');
const src = ['../ui/season-snow.js', '../ui/season-snow-ledge.js', '../ui/season-snow-fall.js', '../ui/season-snow-scene.js', '../ui/season-snow-paint.js'].map(read).join('\n');

test('off season nothing loads: main.js only imports the snow file behind the season switch', () => {
  const main = read('../main.js');
  assert.doesNotMatch(main, /^import[^\n]*season-snow/m, 'no static import');
  assert.match(main, /if \(isChristmas\(\)\) import\('\.\/ui\/season-snow\.js'\)/);
  assert.match(main, /import \{ isChristmas \} from '\.\/sim\/season\.js';/);
  for (const f of ['ledge', 'fall', 'scene', 'paint']) {
    assert.doesNotMatch(main, new RegExp(`season-snow-${f}`), 'the helpers come only through season-snow.js');
  }
  assert.match(read('../ui/season-snow.js'), /from '\.\/season-snow-scene\.js'/);
});

test('no rng of the sim, no sound, no settings, no setInterval', () => {
  assert.doesNotMatch(src, /ctx\.rng|new Audio|\.play\(|AudioContext|setInterval/);
  assert.doesNotMatch(src, /localStorage|engine\.save/);
});

test('the frame clock runs at most 30 a second', () => {
  assert.equal(SNOW_FPS, 30);
  for (const hz of [60, 90, 120, 144]) {
    let last = 0, n = 0;
    for (let i = 1; i <= hz; i++) { const t = (i * 1000) / hz; if (frameDue(t, last)) { last = t; n++; } }
    assert.ok(n <= 31 && n >= 20, `${hz} Hz gives ${n} snow frames a second`);
  }
});

test('a cap: CCP ceiling 8 + 6.5 % of the width, 8 to 32 px, cells of 2.4 px, the room above caps it too', () => {
  assert.equal(Ld.maxHeightFor(0), 8);
  assert.equal(Ld.maxHeightFor(1000), 32);
  assert.ok(Math.abs(Ld.maxHeightFor(200) - 21) < 1e-9);
  assert.ok(Math.abs(Ld.CELL - 2.4) < 1e-9);
  const roomy = Ld.createLedge({ x0: 0, x1: 300, y: 100, seed: 3 });
  const tight = Ld.createLedge({ x0: 0, x1: 300, y: 100, seed: 3, room: 5 });
  assert.ok(Math.abs(roomy.maxH - Ld.maxHeightFor(300)) < 1e-9);
  assert.equal(tight.maxH, 5);
  for (let i = 0; i < 400; i++) Ld.deposit(tight, i % tight.n, 5);
  assert.ok(Ld.peak(tight) <= 5 + 1e-6, 'a pile never reaches into the thing above it');
});

test('uneven from the start: families and coverage on arrival follow CCP (about half full, a quarter half, a quarter light)', () => {
  const fams = new Set();
  const cov = { full: 0, half: 0, light: 0 };
  for (let s = 1; s <= 400; s++) {
    const l = Ld.createLedge({ x0: 0, x1: 260, y: 50, seed: s });
    fams.add(l.family);
    const c = Ld.coverage(l);
    if (c > 0.95) cov.full++; else if (c > 0.38) cov.half++; else cov.light++;
    assert.ok(l.buildSecs >= 40 && l.buildSecs <= 90);
  }
  assert.ok(fams.size >= 5, 'no two caps alike');
  assert.ok(cov.full > 160 && cov.full < 240, JSON.stringify(cov));
  assert.ok(cov.half > 60 && cov.light > 60, JSON.stringify(cov));
  const a = Ld.createLedge({ x0: 0, x1: 260, y: 50, seed: 77 }), b = Ld.createLedge({ x0: 0, x1: 260, y: 50, seed: 77 });
  assert.deepEqual([...a.h], [...b.h], 'the same edge always gets the same snow');
});

test('melt in: a landing flake spreads over five cells, more where there is room, never past the cap', () => {
  const l = Ld.createLedge({ x0: 0, x1: 200, y: 50, seed: 9 });
  l.h.fill(0);
  Ld.deposit(l, 20, 4);
  assert.ok(l.h[20] > l.h[19] && l.h[19] > l.h[18] && l.h[18] > 0 && l.h[17] === 0 && l.h[23] === 0);
  for (let i = 0; i < 5000; i++) Ld.deposit(l, 20, 4);
  assert.ok(l.h[20] <= l.maxH + 1e-6);
});

test('slump: a step steeper than the angle of repose (1.2 px) spills a quarter of the excess sideways', () => {
  const l = Ld.createLedge({ x0: 0, x1: 200, y: 50, seed: 9 });
  l.h.fill(0); l.h[40] = 10;
  const sum = l.h.reduce((a, b) => a + b, 0);
  Ld.relax(l);
  assert.ok(l.h[40] < 10 && l.h[41] > 0, 'it slumps');
  assert.ok(Math.abs(l.h.reduce((a, b) => a + b, 0) - sum) < 1e-4, 'snow is moved, not made');
  for (let i = 0; i < 500; i++) Ld.relax(l);
  for (let i = 0; i < l.n - 1; i++) assert.ok(Math.abs(l.h[i] - l.h[i + 1]) <= Ld.REPOSE + 0.05);
  assert.ok(Math.abs(Ld.REPOSE - 1.2) < 1e-9);
});

test('a rounded corner holds no snow on its steep side (CCP slope rule), the flat top holds it all', () => {
  const { gnd, sup } = Ld.roundGround(51, 120, 12);
  assert.equal(sup[0], 0);
  assert.equal(sup[25], 1);
  assert.ok(gnd[0] > 10 && gnd[25] === 0);
});

test('a press knocks off a section about 90 px wide around it; a whole knock clears the edge; heights never go below the edge', () => {
  const l = Ld.createLedge({ x0: 0, x1: 400, y: 50, seed: 4 });
  l.h.fill(6);
  const takes = new Float32Array(l.n);
  const total = Ld.knock(l, 1, takes, 200, Sc.KNOCK_HALF_W);
  assert.equal(l.h[Ld.cellAt(l, 200)], 0);
  assert.equal(l.h[Ld.cellAt(l, 200 + 31)], 0, 'full inside 70 % of the half width');
  assert.equal(l.h[Ld.cellAt(l, 200 + 46)], 6, 'untouched past 45 px');
  assert.ok(total > 0);
  Ld.knock(l, 1, takes);
  assert.ok(l.h.every((v) => v === 0));
  const S = Sc.createScene({ rand: Ld.seeded(2) });
  Sc.saw(S, 'a', { left: 0, right: 300, top: 200, height: 60 }, { radius: 8 });
  Sc.saw(S, 'b', { left: 40, right: 260, top: 320, height: 60 }, { radius: 8 });
  let t = 0;
  for (let i = 0; i < 300; i++) {
    t += 1 / 30;
    Sc.step(S, t, 1 / 30, 400, 600, { falling: true, capsA: 1, ptr: { inside: true, x: 20 + (i * 7) % 280, y: 199 } });
    if (i % 50 === 0) Sc.knockLedge(S, S.ledges[0], 1, { cx: 150, halfWidth: Sc.KNOCK_HALF_W, now: t });
    for (const l2 of S.ledges) for (const v of l2.h) assert.ok(v >= 0, 'a pile never sinks below its edge');
  }
});

test('a knock bursts into chunks with gravity that settle on the ledge below; calm knocks make no chunks', () => {
  const S = Sc.createScene({ rand: Ld.seeded(11) });
  const top = Sc.saw(S, 'top', { left: 100, right: 300, top: 100, height: 40 }, {});
  const low = Sc.saw(S, 'low', { left: 60, right: 340, top: 260, height: 40 }, {});
  for (const l of S.ledges) { l.alpha = 1; l.h.fill(5); }
  Sc.step(S, 0, 1 / 30, 400, 600, { falling: false });
  const before = Ld.mean(low);
  Sc.knockLedge(S, top, 1, { cx: 200, halfWidth: Sc.KNOCK_HALF_W, now: 0 });
  assert.ok(S.chunks.length >= 3 && S.puffs.length >= 3 && S.motes.length >= 6);
  for (let i = 0; i < 90; i++) Sc.step(S, i / 30, 1 / 30, 400, 600, { falling: false });
  assert.equal(S.chunks.length, 0, 'every chunk has landed or left');
  assert.ok(Ld.mean(low) > before, 'some settled into the ledge below');
  const C = Sc.createScene({ rand: Ld.seeded(12) });
  const c = Sc.saw(C, 'c', { left: 100, right: 300, top: 100, height: 40 }, {});
  c.h.fill(5);
  Sc.knockLedge(C, c, 1, { calm: true, cx: 200, halfWidth: Sc.KNOCK_HALF_W });
  assert.equal(C.chunks.length, 0);
});

test('an edge shows while the last walk found it, fades in and out, and is forgotten after 30 s', () => {
  const S = Sc.createScene({ rand: Ld.seeded(1) });
  Sc.beginWalk(S); Sc.saw(S, 'x', { left: 0, right: 100, top: 50, height: 40 }, { now: 0 }); Sc.endWalk(S, 0);
  const l = S.ledges[0];
  assert.equal(l.alpha, 0, 'a new pile fades in');
  Sc.step(S, 0.1, 0.1, 400, 400, { falling: false });
  assert.ok(l.alpha > 0 && l.alpha < 1);
  Sc.step(S, 0.3, 0.2, 400, 400, { falling: false });
  assert.equal(l.alpha, 1);
  Sc.beginWalk(S); Sc.endWalk(S, 1);
  assert.equal(l.shown, false);
  Sc.step(S, 1.1, 0.1, 400, 400, { falling: false });
  assert.ok(l.alpha < 1 && l.alpha > 0, 'it fades out, it never pops');
  Sc.beginWalk(S); Sc.endWalk(S, 40);
  assert.equal(S.ledges.length, 0);
  assert.ok(S.memory.has('x'), 'a tile seen again gets the snow it had');
});

test('snowfall in CCP bands per megapixel: far dust, plane flakes, a few close ones; patchy, with gusts', () => {
  assert.deepEqual([DUST_PER_MP, PLANE_PER_MP, CLOSE_PER_MP], [365, 340, 4]);
  const d = wantFor(1280, 800);
  assert.deepEqual(d, { dust: 373, plane: 348, close: 5 });
  assert.equal(wantFor(390, 844, 1, { dust: 0, plane: 0.5, close: 1 }).dust, 0);
  assert.match(src, /gustOn/);
  assert.match(src, /spawnX/);
});

test('falling snow has a ceiling for very large screens: dust and plane flakes together stop at 1,500, keeping their ratio', () => {
  assert.equal(FALL_CEILING, 1500);
  /* a phone keeps exactly the count it had before any ceiling */
  assert.deepEqual(wantFor(390, 844), { dust: 120, plane: 111, close: 2 });
  /* a 1080p desk page keeps its 756 + 705 = 1,461, the look as approved */
  assert.deepEqual(wantFor(1920, 1080), { dust: 756, plane: 705, close: 9 });
  /* a 4K page asked for about 5,800 and stops at the ceiling */
  const uhd = wantFor(3840, 2160);
  assert.equal(uhd.dust + uhd.plane, 1500);
  assert.ok(Math.abs(uhd.dust / uhd.plane - DUST_PER_MP / PLANE_PER_MP) < 0.01, 'the ratio is kept');
  assert.equal(uhd.close, 34, 'the close band is not part of the ceiling');
  /* below the ceiling nothing changes: the old formula, by hand */
  for (const [w, h] of [[390, 844], [1280, 800], [1366, 768], [1100, 800], [1920, 1080]]) {
    const mp = w * h / 1e6, want = wantFor(w, h);
    assert.ok(want.dust + want.plane <= FALL_CEILING);
    assert.equal(want.dust, Math.floor(DUST_PER_MP * mp), `${w}x${h}`);
    assert.equal(want.plane, Math.floor(PLANE_PER_MP * mp), `${w}x${h}`);
  }
});

test('the room above an edge, the phone cap and the tile key', () => {
  const a = { left: 0, right: 100, top: 100, bottom: 200 }, above = { left: 10, right: 110, top: 0, bottom: 90 };
  assert.equal(roomAbove(a, [a, above]), 8);
  assert.equal(roomAbove(a, [a]), 64);
  const many = Array.from({ length: 30 }, (_, i) => ({ kind: 'dock', w: i, h: 10 }));
  many.push({ kind: 'counter', w: 1, h: 1 });
  const kept = pickEdges(many, PHONE_EDGES);
  assert.equal(kept.length, 12);
  assert.equal(kept[0].kind, 'counter');
  assert.equal(snowKey({ dataset: { id: 'quiz' } }), 'quiz');
  assert.equal(snowKey({ dataset: {} }), '');
  assert.ok(WALK_EVERY >= 1, 'edges are measured on a slow walk');
  assert.doesNotMatch(read('../ui/season-snow.js').split('function frame(')[1].split('function paint(')[0], /getBoundingClientRect|getComputedStyle|offsetWidth|elementFromPoint/, 'no layout read in the frame itself');
});

test('the knock seam: event name, the four detail fields, nothing for an empty edge', () => {
  assert.equal(SNOW_EVENT, 'tc:snow-knocked');
  const d = knockDetail(0.25, true, 120.04, 33.33);
  assert.deepEqual(Object.keys(d).sort(), ['amount', 'press', 'x', 'y']);
  assert.equal(d.press, true);
  assert.equal(knockDetail(0, true, 1, 1), null);
  const l = Ld.createLedge({ x0: 0, x1: 200, y: 50, seed: 2 });
  assert.ok(Math.abs(knockShare(l, Ld.fullSum(l)) - 1) < 1e-9, 'a whole pile is 1');
});

/* ---- a fake page: enough DOM for the mount, no browser ---- */
function fakePage({ hidden = false, ended = false } = {}) {
  const ctx = new Proxy({}, { get: (t, k) => (k in t ? t[k] : k === 'canvas' ? { width: 1, height: 1 } : () => ({ addColorStop() {} })), set: (t, k, v) => { t[k] = v; return true; } });
  const listeners = {}, winListeners = {}, rafs = [], timers = [], events = [];
  const el = (tag) => ({
    tagName: tag.toUpperCase(), id: '', style: {}, dataset: {}, children: [], attrs: {}, className: '',
    classList: { add() {}, remove() {}, toggle() {} },
    setAttribute(k, v) { this.attrs[k] = v; }, getAttribute(k) { return this.attrs[k] ?? null; }, hasAttribute(k) { return k in this.attrs; },
    appendChild(c) { this.children.push(c); return c; }, insertBefore(c) { this.children.push(c); return c; }, remove() {},
    getContext: () => ctx, contains: () => false, closest: () => null,
  });
  const body = el('body'); if (ended) body.attrs['data-tc-ending'] = '';
  const html = el('html');
  const doc = {
    body, head: el('head'), documentElement: html, hidden,
    createElement: el, getElementById: () => null, querySelectorAll: () => [],
    addEventListener(t, f) { (listeners[t] ||= []).push(f); }, removeEventListener() {},
  };
  globalThis.Path2D ||= class { moveTo() {} lineTo() {} quadraticCurveTo() {} closePath() {} };
  const win = {
    performance: { now: () => 1000 }, matchMedia: () => ({ matches: false }),
    requestAnimationFrame: (f) => { rafs.push(f); return rafs.length; }, cancelAnimationFrame() {},
    setTimeout: (f, ms) => { timers.push({ f, ms }); return timers.length; }, clearTimeout() {},
    addEventListener(t, f) { (winListeners[t] ||= []).push(f); }, removeEventListener() {},
    getComputedStyle: () => ({}),
    CustomEvent: class { constructor(type, o) { this.type = type; this.detail = o.detail; } },
    dispatchEvent(e) { events.push(e); return true; },
  };
  return { doc, win, rafs, timers, events, listeners, winListeners, flush() { const t = timers.splice(0); for (const x of t) x.f(); } };
}

test('no frame clock while hidden, paused, ended or calm; a frame clock when playing', () => {
  for (const [name, o, m] of [['hidden', { hidden: true }, {}], ['ended', { ended: true }, {}], ['paused', {}, { frozen: () => true }], ['calm', {}, { gentle: () => true }]]) {
    const p = fakePage(o);
    const api = mountSeasonSnow({ doc: p.doc, win: p.win, ...m });
    p.flush(); p.flush();
    assert.equal(p.rafs.length, 0, `${name}: no frame`);
    api.stop();
  }
  const p = fakePage();
  const api = mountSeasonSnow({ doc: p.doc, win: p.win });
  p.flush();
  assert.equal(p.rafs.length, 1, 'playing: one frame clock');
  api.stop();
});

test('the score paints in its own space as the card moves, while other piles stay on the page', () => {
  const calls = [];
  const pen = (id) => ({
    canvas: {}, setTransform() {}, clearRect() {}, save() {}, restore() {},
    drawImage(img, x, y, w) { calls.push([id, x, y, w]); },
  });
  const scene = Sc.createScene({ rand: Ld.seeded(3), now: 0 });
  for (const key of ['counter', 'tile:x']) {
    const l = Sc.saw(scene, key, { left: 150, right: 350, top: 100, height: 42 });
    Object.assign(l, { alpha: 1, cap: {}, capShow: true, capVersion: l.version, capPpd: 2,
      capWidth: 200, capTop: -32, capH: 50, capLeft: -13 });
  }
  const opts = { dpr: 2, calm: true, scorePen: pen('score') };
  paintFrame(pen('page'), null, null, scene, opts);
  assert.deepEqual(calls, [['score', 0, SCORE_TOP - 32, 226], ['page', 137, 68, 226]]);
  const l = scene.byKey.get('counter');
  Ld.place(l, 145, 355, 88, 52);
  paintFrame(pen('page'), null, null, scene, opts);
  assert.deepEqual(calls[2], calls[0]);
});

test('gentle mode attaches the score snow before its opening fade', () => {
  const p = fakePage();
  const counter = p.doc.createElement('div');
  p.doc.getElementById = id => id === 'counter' ? counter : null;
  const api = mountSeasonSnow({ doc: p.doc, win: p.win, gentle: () => true });
  assert.equal(counter.children.length, 1);
  assert.equal(counter.children[0].className, 'tc-score-snow tc-snow-off');
  assert.equal(counter.children[0].getAttribute('aria-hidden'), 'true');
  api.stop();
});

test('the transparent prize wheel has no rectangular snow ledge', () => {
  const p = fakePage();
  const body = { querySelector: (sel) => sel === '.tc-prize-wheel' ? {} : null,
    getBoundingClientRect() { throw Error('measured transparent cabinet'); } };
  p.doc.querySelectorAll = (sel) => sel.includes('.dk-b') ? [body] : [];
  const api = mountSeasonSnow({ doc: p.doc, win: p.win });
  api.walk();
  assert.equal(api.scene.ledges.length, 0);
  api.stop();
});

test('a press on a pile sends one tc:snow-knocked event with the four fields; an empty edge sends nothing', () => {
  const p = fakePage();
  const api = mountSeasonSnow({ doc: p.doc, win: p.win });
  const l = Sc.saw(api.scene, 'tile:x', { left: 100, right: 260, top: 200, height: 80 }, { now: 0 });
  l.alpha = 1; l.h.fill(4);
  const down = (x, y) => { for (const f of p.listeners.pointerdown) f({ target: null, clientX: x, clientY: y, pointerType: 'touch' }); };
  down(180, 230);
  assert.equal(p.events.length, 1);
  assert.equal(p.events[0].type, 'tc:snow-knocked');
  assert.deepEqual(Object.keys(p.events[0].detail).sort(), ['amount', 'press', 'x', 'y']);
  assert.equal(p.events[0].detail.press, true);
  assert.ok(p.events[0].detail.amount > 0 && p.events[0].detail.amount <= 1);
  assert.equal(p.events[0].detail.x, 180);
  l.h.fill(0);
  down(180, 230);
  assert.equal(p.events.length, 1, 'no snow fell: no event');
  down(20, 20);
  assert.equal(p.events.length, 1, 'no edge there: no event');
  api.stop();
});

test('calm snow follows a scroll: a layout hint brings one calm repaint within 100 ms, a burst gives one, stop clears it', () => {
  const p = fakePage();
  const live = new Map();
  let id = 0;
  p.win.setTimeout = (f, ms) => { live.set(++id, { f, ms }); return id; };
  p.win.clearTimeout = (k) => { live.delete(k); };
  const fire = () => { const all = [...live.values()]; live.clear(); for (const t of all) t.f(); };
  const api = mountSeasonSnow({ doc: p.doc, win: p.win, gentle: () => true });
  fire(); fire();   // the first resume, then the first calm step
  assert.deepEqual([...live.values()].map((t) => t.ms), [CALM_EVERY * 1000], 'calm: only the slow timer');
  assert.equal(p.rafs.length, 0, 'no frame clock');
  assert.ok(CALM_SOON_MS <= 100);
  for (let i = 0; i < 6; i++) for (const f of p.winListeners.resize) f();
  assert.deepEqual([...live.values()].map((t) => t.ms), [CALM_SOON_MS], 'one repaint, soon, for the whole burst');
  fire();
  assert.deepEqual([...live.values()].map((t) => t.ms), [CALM_EVERY * 1000], 'then the slow timer again');
  for (const f of p.winListeners.resize) f();
  assert.deepEqual([...live.values()].map((t) => t.ms), [CALM_SOON_MS], 'the next hint brings the next one');
  assert.equal(p.rafs.length, 0, 'still no frame clock');
  api.stop();
  assert.equal(live.size, 0, 'stop clears the timer');
  /* the scroll path reaches the same hint */
  const snow = read('../ui/season-snow.js').replace(/\/\*[\s\S]*?\*\//g, '');
  assert.match(snow, /function onScroll\(e\) \{[^}]*\n[\s\S]*?walkSoon\(\);\r?\n  \}/);
  assert.match(snow, /const walkSoon = [^\n]*calmSoon\(\); \};/);
  /* playing (not calm): a hint never starts a timer */
  const q = fakePage();
  const qa = mountSeasonSnow({ doc: q.doc, win: q.win });
  q.flush();
  for (const f of q.winListeners.resize) f();
  assert.equal(q.timers.length, 0);
  qa.stop();
});

test('calm caps grow at real time: a burst of hints over one second steps about one second, a quiet 4 s steps 4 s', () => {
  const p = fakePage();
  let t = 1000;
  p.win.performance.now = () => t;
  const tile = { tagName: 'DIV', dataset: { id: 'calm-tile' }, textContent: '', closest: () => null, contains: () => false,
    getBoundingClientRect: () => ({ left: 0, top: 0, right: 160, bottom: 80, width: 160, height: 80 }) };
  p.doc.querySelectorAll = (sel) => (sel.includes('.row') ? [tile] : []);
  const live = new Map();
  let id = 0;
  p.win.setTimeout = (f, ms) => { live.set(++id, { f, ms }); return id; };
  p.win.clearTimeout = (k) => { live.delete(k); };
  const fire = () => { const all = [...live.values()]; live.clear(); for (const x of all) x.f(); };
  const api = mountSeasonSnow({ doc: p.doc, win: p.win, gentle: () => true });
  fire(); fire();   // the first resume, then the first calm step (CALM_EVERY, as before)
  const l = api.scene.byKey.get('tile:calm-tile');
  assert.ok(l, 'the tile carries a pile');
  const sum = () => l.h.reduce((a, b) => a + b, 0);
  const s0 = sum();
  assert.ok(s0 > 0, 'the first step grew the cap');
  /* a burst: a hint every 100 ms for one second, each bringing a calm repaint */
  for (let i = 0; i < 10; i++) {
    t += 100;
    for (const f of p.winListeners.resize) f();
    assert.deepEqual([...live.values()].map((x) => x.ms), [CALM_SOON_MS]);
    fire();
  }
  const burst = sum() - s0;
  /* then a quiet CALM_EVERY: the slow timer fires once */
  t += CALM_EVERY * 1000;
  assert.deepEqual([...live.values()].map((x) => x.ms), [CALM_EVERY * 1000]);
  fire();
  const quiet = sum() - s0 - burst;
  assert.ok(quiet > 0 && burst > 0);
  assert.ok(Math.abs(burst / quiet - 1 / CALM_EVERY) < 0.02, `ten repaints over 1 s grew ${burst}, a quiet ${CALM_EVERY} s grew ${quiet}`);
  /* a repaint with no time passed grows nothing */
  for (const f of p.winListeners.resize) f();
  const before = sum();
  fire();
  assert.equal(sum(), before, 'no time, no growth');
  api.stop();
});

test('without a document it does nothing', () => {
  assert.equal(mountSeasonSnow({ doc: null }), null);
});
