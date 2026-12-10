// Lane SCORE (pass 15): the records on the device (score/records.js), the run's tally on the contract's events
// (score/tally.js), the results card (score/card.js), the picker's stars, best score and totals (stream/panels.js) and
// the picker lit on its own quads (score/pickHot.js), on the real UI kit with a fake THREE and a stub canvas.
import test from 'node:test';
import assert from 'node:assert/strict';
import * as kit from '../../../dtrh/engine/xr/ui/index.js';
import { createCut } from '../core/contract.js';
import { RECORDS_KEY, PASS, levelKey, accuracyOf, passes, recordable, readRecords, createRecords } from '../score/records.js';
import { createTally } from '../score/tally.js';
import { WORDS, scoreLabel, pctLabel, playedLabel } from '../score/look.js';
import { createResultPanel } from '../score/card.js';
import { createPickHot } from '../score/pickHot.js';
import { createPickPanel } from '../stream/panels.js';

class V3 { constructor(x = 0, y = 0, z = 0) { this.x = x; this.y = y; this.z = z; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Euler { constructor() { this.x = 0; this.y = 0; this.z = 0; this.order = 'XYZ'; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Object3D {
  constructor() { this.position = new V3(); this.rotation = new Euler(); this.scale = new V3(1, 1, 1); this.visible = true; this.userData = {}; this.children = []; this.parent = null; }
  add(o) { o.parent = this; this.children.push(o); }
  remove(o) { this.children = this.children.filter((c) => c !== o); o.parent = null; }
}
let uploads = 0;
const THREE = {
  SRGBColorSpace: 'srgb', LinearMipmapLinearFilter: 1008,
  CanvasTexture: class { constructor(img) { this.image = img; } set needsUpdate(v) { if (v) uploads++; } dispose() {} },
  MeshBasicMaterial: class { constructor(o) { Object.assign(this, { opacity: 1 }, o); } dispose() {} },
  PlaneGeometry: class { constructor(w, h) { this.parameters = { width: w, height: h }; } dispose() {} },
  Mesh: class extends Object3D { constructor(g, m) { super(); this.geometry = g; this.material = m; } },
  Group: class extends Object3D {},
};
function stubCanvas(w, h) {
  const texts = [];
  const ctx = {
    texts, font: '10px x', fillStyle: '', strokeStyle: '', lineWidth: 1, globalAlpha: 1, textAlign: 'left', textBaseline: 'alphabetic',
    shadowColor: '', shadowBlur: 0, shadowOffsetY: 0, filter: 'none', letterSpacing: '0px',
    measureText(s) { const px = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: String(s).length * px * 0.55 }; },
    fillText(s) { texts.push(String(s)); }, drawImage() {}, stroke() {}, fill() {}, fillRect() {}, clearRect() { texts.length = 0; }, arc() {},
    createLinearGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, closePath() {}, clip() {}, translate() {}, rotate() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
function memStore() { const m = new Map(); return { m, getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)) }; }

test('records: the level key, accuracy, the pass thresholds, and who may record', () => {
  assert.equal(levelKey('113466'), '113466');
  assert.equal(levelKey(56194, { startS: 416.242, endS: 837.5 }), '56194@416', 'a stretch records under its own key');
  assert.equal(levelKey(null), null);
  assert.equal(accuracyOf(3, 4), 0.75);
  assert.equal(accuracyOf(5, 0), 0);
  assert.deepEqual(PASS, { easy: 0.5, medium: 0.6, hard: 0.7 });
  assert.equal(passes('medium', 0.6), true);
  assert.equal(passes('medium', 0.599), false);
  assert.equal(passes('hard', 0.69), false);
  const cut = createCut();
  cut.setTrack({ id: '1', title: 't', duration: 60 });
  assert.equal(recordable(cut), true);
  cut.setMode('watch'); assert.equal(recordable(cut), false, 'a Session records nothing');
  cut.setMode('deeper'); assert.equal(recordable(cut), false);
  cut.setMode('play'); cut.setRecording(true); assert.equal(recordable(cut), false, 'a take records nothing');
  cut.setRecording(false); cut.setTrack(null); assert.equal(recordable(cut), false, 'free play with no video records nothing');
});

test('records: a run is booked per level and difficulty; bests, passes, stars, new bests and the totals', () => {
  const store = memStore();
  let t = 1000;
  const rec = createRecords(store, { now: () => t });
  const a = rec.book({ key: 'L1', difficulty: 'medium', score: 900, hits: 5, dealt: 10, streak: 4, timeS: 120, finished: true });
  assert.equal(a.passed, false, '50% does not pass medium');
  assert.deepEqual(a.newBest, { score: false, accuracy: false, streak: false }, 'nothing is a new best on the first play');
  assert.deepEqual(a.stars, { easy: false, medium: false, hard: false });
  t = 2000;
  const b = rec.book({ key: 'L1', difficulty: 'medium', score: 1500, hits: 8, dealt: 10, streak: 3, timeS: 118, finished: true });
  assert.equal(b.passed, true); assert.equal(b.firstPass, true);
  assert.deepEqual(b.newBest, { score: true, accuracy: true, streak: false });
  assert.deepEqual(b.stars, { easy: false, medium: true, hard: false });
  const c = rec.book({ key: 'L1', difficulty: 'medium', score: 100, hits: 9, dealt: 10, streak: 9, timeS: 10, finished: false });
  assert.equal(c.passed, false, 'a run that failed to finish never passes');
  assert.equal(c.firstPass, false);
  const row = rec.row('L1', 'medium');
  assert.deepEqual(row, { bestScore: 1500, bestAccuracy: 0.9, bestStreak: 9, plays: 3, passes: 1, timeS: 248, firstAt: 1000, lastAt: 2000 });
  assert.equal(rec.best('L1', 'medium'), 1500);
  assert.equal(rec.best('L1', 'hard'), null);
  rec.book({ key: 'L2', difficulty: 'easy', score: 10, hits: 1, dealt: 1, streak: 1, timeS: 30 });
  const tot = rec.totals(['L1', 'L2', 'L3']);
  assert.deepEqual(tot, { runs: 4, timeS: 278, passed: { easy: 1, medium: 1, hard: 0 }, stars: 2, of: 9 });
  // stored as plain JSON under one versioned key, and read back the same
  const saved = JSON.parse(store.getItem(RECORDS_KEY));
  assert.equal(saved.v, 1);
  assert.equal(saved.levels.L1.medium.bestScore, 1500);
  assert.deepEqual(createRecords(store).totals(['L1', 'L2', 'L3']), tot);
  assert.equal(rec.book({ key: null, difficulty: 'easy' }), null);
});

test('records: unreadable storage is read as empty, and a newer version is never written over', () => {
  assert.deepEqual(readRecords('{nope').levels, {});
  assert.deepEqual(readRecords({ v: 1, levels: { A: { easy: { plays: 'x' } }, B: { hard: { plays: 2, passes: 1, bestScore: -5 } } } }).levels,
    { B: { hard: { bestScore: 0, bestAccuracy: 0, bestStreak: 0, plays: 2, passes: 1, timeS: 0, firstAt: 0, lastAt: 0 } } });
  const store = memStore();
  store.setItem(RECORDS_KEY, JSON.stringify({ v: 2, other: true }));
  const rec = createRecords(store);
  rec.book({ key: 'A', difficulty: 'easy', score: 1, hits: 1, dealt: 1 });
  assert.deepEqual(JSON.parse(store.getItem(RECORDS_KEY)), { v: 2, other: true });
  const broken = { getItem() { throw new Error('denied'); }, setItem() { throw new Error('denied'); } };
  assert.equal(createRecords(broken).book({ key: 'A', difficulty: 'easy', hits: 1, dealt: 1 }).passed, true, 'private mode still gives a result');
});

test('tally: hits and targets gone unshot on the contract events, only while a Play run plays', () => {
  const cut = createCut();
  const tally = createTally(cut);
  cut.setTrack({ id: '7', duration: 60 });
  cut.setPhase('play');
  cut.emit('pop', { id: 'b1', by: 'shot' });
  cut.emit('pop', { id: 'b2', by: 'edge' });
  cut.emit('cut', { id: 'c1', by: 'shot' });
  cut.emit('cut', { id: 'b3.0', bubble: 'b3', by: 'shot' });
  cut.emit('miss', { id: 'c2', kind: 'card' });
  cut.emit('wordcut', { id: 'w1', text: 'deeper', by: 'shot' });
  cut.emit('wordcut', { id: 'w1', text: 'deeper', by: 'shot' });
  cut.emit('wordpass', { id: 'w2' });
  assert.deepEqual(tally.read(), { hits: 4, passed: 3, dealt: 7 });
  cut.setMode('watch');
  cut.emit('pop', { id: 'b4', by: 'gaze' });
  cut.emit('pop', { id: 'b5', by: 'shot' });
  assert.deepEqual(tally.read(), { hits: 4, passed: 3, dealt: 7 }, 'a Session counts nothing');
  cut.setMode('play');
  cut.setTrack({ id: '8', duration: 60 });
  assert.deepEqual(tally.read(), { hits: 0, passed: 0, dealt: 0 }, 'a new track starts the count again');
  tally.dispose();
});

test('look: the numbers in words', () => {
  assert.equal(scoreLabel(1234567), '1,234,567');
  assert.equal(scoreLabel(12), '12');
  assert.equal(pctLabel(0.823), '82%');
  assert.equal(pctLabel(0.6), '60%');
  assert.equal(playedLabel(30), 'under a minute');
  assert.equal(playedLabel(40 * 60 + 5), '40 min');
  assert.equal(playedLabel(125 * 60), '2 h 5 min');
  assert.equal(WORDS.totalStars(12, 78), '12 of 78 stars');
  assert.equal(WORDS.totalPlayed('2 h 5 min'), '2 h 5 min played');
});

test('the results card: score, accuracy, best streak, time, the pass line, the stars and new bests; again and back answer', () => {
  const got = [];
  const r = createResultPanel({ THREE, kit, createCanvas: stubCanvas, onAgain: () => got.push('again'), onBack: () => got.push('back') });
  r.set({ title: 'Glow', difficulty: 'medium', score: 15230, accuracy: 0.82, streak: 34, timeS: 252, passed: true, need: 0.6, firstPass: true,
    newBest: { score: true, accuracy: false, streak: true }, stars: { easy: true, medium: true, hard: false } });
  r.panel.update(0);
  const texts = r.panel.ctx.texts;
  for (const t of ['medium  ·  Glow', '15,230', '82%', '34', '4:12', WORDS.accuracy, WORDS.streak, WORDS.time, WORDS.passed('medium'),
    WORDS.need('82%', '60%'), 'easy', 'hard', 'again', WORDS.back]) assert.ok(texts.includes(t), 'drawn: ' + t);
  assert.equal(texts.filter((t) => t === WORDS.newBest).length, 2, 'one new best by the score, one by the streak');
  r.set({ passed: false, newBest: { score: false, streak: false } });
  r.panel.update(0);
  assert.ok(r.panel.ctx.texts.includes(WORDS.notPassed('medium')));
  assert.equal(r.panel.ctx.texts.includes(WORDS.newBest), false);
  const uv = (w) => ({ x: (w.x + w.w / 2) / r.panel.width, y: 1 - (w.y + w.h / 2) / r.panel.height });
  for (const [w, want] of [[r.again, 'again'], [r.other, 'back']]) {
    r.panel.onRay({ phase: 'down', uv: uv(w), pointerId: 1 }); r.panel.onRay({ phase: 'up', uv: uv(w), pointerId: 1 });
    assert.equal(got.pop(), want);
  }
});

const levels = [
  { id: '1', title: 'One', duration: 135, pageUrl: 'p1', track: { show: 3 }, rec: { stars: { easy: true, medium: true, hard: false }, best: 15230 } },
  { id: '2', title: 'Two', duration: 652, pageUrl: 'p2', track: { show: 3 }, rec: { stars: { easy: true, medium: false, hard: false }, best: null } },
  { id: '3', title: 'Three', duration: 905, pageUrl: 'p3', track: { show: 0 }, rec: { stars: { easy: false, medium: false, hard: false }, best: null } },
];
function housePicker() {
  const house = { kind: 'play', copy: { title: 'pick a level', sub: 'sub', row: 'difficulty', back: 'back', hint: () => 'hint' }, pills: ['easy', 'medium', 'hard'], maxPills: 3,
    onHouse() {}, onBack() {} };
  return createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick() {}, house });
}

test('the Play picker: each level card carries its best score on the difficulty in force, and the totals line', () => {
  const pk = housePicker();
  pk.show({ cards: levels, houseValue: 'medium', totals: { stars: WORDS.totalStars(3, 9), played: WORDS.totalPlayed('40 min') } });
  pk.panel.update(0);
  const texts = pk.panel.ctx.texts;
  assert.ok(texts.includes(WORDS.best('15,230')));
  assert.equal(texts.filter((t) => t.startsWith('best ')).length, 1, 'a level with no record shows no best');
  assert.ok(texts.includes('3 of 9 stars') && texts.includes('40 min played'));
  pk.show({ cards: levels.map(({ rec, ...v }) => v), houseValue: 'medium' });
  pk.panel.update(0);
  assert.equal(pk.panel.ctx.texts.some((t) => t.startsWith('best ') || t.endsWith(' stars') || t.endsWith(' played')), false, 'no records, no strip and no totals');
});

test('the picker lights a card on its own quad: no redraw of the whole picker when a ray comes onto it', () => {
  const pk = housePicker();
  const hot = createPickHot({ THREE, pick: pk, createCanvas: stubCanvas, upload: () => {} });
  pk.show({ cards: levels, houseValue: 'easy' });
  hot.frame(0);
  const draws0 = pk.panel.draws;
  for (let i = 1; i < 60; i++) hot.frame(i * 16);
  const uv = (w) => ({ x: (w.x + w.w / 2) / pk.panel.width, y: 1 - (w.y + w.h / 2) / pk.panel.height });
  pk.panel.onRay({ phase: 'hover', uv: uv(pk.cells[1].b), pointerId: 1 });
  hot.frame(1000);
  assert.equal(pk.panel.draws, draws0, 'the picker canvas is not drawn again');
  assert.equal(hot.stats().on, 1, 'one lit quad shows');
  pk.panel.onRay({ phase: 'leave', pointerId: 1 });
  hot.frame(1016);
  assert.equal(hot.stats().on, 0);
  assert.equal(pk.panel.draws, draws0);
  pk.show({ cards: levels, houseValue: 'hard' });
  hot.frame(1032);
  assert.equal(pk.panel.draws, draws0 + 1, 'shown again with other numbers: drawn once more');
  const card = hot.stats();
  assert.ok(card.buttons >= 3 + 3 + 1, 'the three cards, the three pills and back are lit the cheap way');
});

test('the cut page picker in play: the best score whole on the card, under the title', () => {
  const pk = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick() {}, onLen() {}, onRoll() {}, onFree() {} });
  pk.show({ cards: levels, lengths: [null], len: null });
  pk.panel.update(0);
  assert.ok(pk.panel.ctx.texts.includes(WORDS.best('15,230')));
});
