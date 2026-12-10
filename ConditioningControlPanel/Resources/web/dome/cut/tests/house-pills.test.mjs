// Lane HOUSE (round 9): theater mode in the picker. The four mode pills under the length row (stream/panels.js), the
// pure rules behind them (stream/flow.js: the remembered mode, which pill lights, which cards each mode rolls, which
// level a card starts, the grip hold that leaves a run) and the end card with no score. Made-up tracks only, on the
// real UI kit with a fake THREE and a stub canvas (the pattern of stream-panels.test.mjs).
import test from 'node:test';
import assert from 'node:assert/strict';
import * as kit from '../../../dtrh/engine/xr/ui/index.js';
import { createPickPanel, createDonePanel, COPY } from '../stream/panels.js';
import { readMode, recallMode, storeMode, MODE_KEY, MODE_PILLS, modeLit, modeInForce, cardsFor, canRollIn, levelKnobFor, createGripHold, tracksOnly } from '../stream/flow.js';

class V3 { constructor(x = 0, y = 0, z = 0) { this.x = x; this.y = y; this.z = z; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Euler { constructor() { this.x = 0; this.y = 0; this.z = 0; this.order = 'XYZ'; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Object3D {
  constructor() { this.position = new V3(); this.rotation = new Euler(); this.scale = new V3(1, 1, 1); this.visible = true; this.userData = {}; this.children = []; this.parent = null; }
  add(o) { o.parent = this; this.children.push(o); }
  remove(o) { this.children = this.children.filter((c) => c !== o); o.parent = null; }
}
const THREE = {
  SRGBColorSpace: 'srgb', LinearMipmapLinearFilter: 1008,
  CanvasTexture: class { constructor(img) { this.image = img; } set needsUpdate(v) { /* not counted here */ } dispose() {} },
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
    fillText(s) { texts.push(String(s)); }, drawImage() {}, stroke() {}, fill() {}, clearRect() { texts.length = 0; },
    createLinearGradient() { return { addColorStop() {} }; },
    save() {}, restore() {}, beginPath() {}, moveTo() {}, lineTo() {}, arcTo() {}, closePath() {}, clip() {}, translate() {}, rotate() {},
  };
  return { width: w, height: h, getContext: () => ctx };
}
const uvOf = (p, w) => ({ x: (w.x + w.w / 2) / p.width, y: 1 - (w.y + w.h / 2) / p.height });
const press = (p, w, id = 1) => { const uv = uvOf(p, w); p.onRay({ phase: 'down', uv, pointerId: id }); p.onRay({ phase: 'up', uv, pointerId: id }); };
const none = () => {};
const memStore = () => { const m = new Map(); return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), m }; };

const tracks = [{ id: '100', title: 'track one', length: 135, author: 'maker a', take: { n: 2, over: true } },
  { id: '200', title: 'track two', length: 142, author: 'maker b' }, { id: '300', title: 'track three', length: 170, author: null, show: true }];   // round 14: show said
const pool = [
  { id: '100', title: 'Video One', pageUrl: 'p100', duration: 135, mark: 'strong', picked: true },
  { id: '501', title: 'Calm', pageUrl: 'p501', duration: 300, mark: 'none', picked: false },
  { id: '502', title: 'Quiet', pageUrl: 'p502', duration: 400, mark: null, picked: false },
  { id: '503', title: 'Loud', pageUrl: 'p503', duration: 500, mark: 'strong', picked: false },
];

test('the mode is read, remembered the way the length is, and deeper only lights with catalogue levels', () => {
  assert.equal(readMode('Deeper'), 'deeper');
  assert.equal(readMode('cinema'), undefined);
  assert.equal(readMode(null), undefined);
  const s = memStore();
  assert.equal(recallMode(s), undefined, 'nothing remembered yet');
  storeMode(s, 'watch');
  assert.equal(s.m.get(MODE_KEY), 'watch');
  assert.equal(recallMode(s), 'watch');
  storeMode(s, 'nonsense');
  assert.equal(recallMode(s), 'watch', 'an unknown mode is never stored');
  // round 11 (the owner cut the bubbles mode): the knob still reaches it for probes, a remembered pick reads as watch,
  // and it is never stored again
  assert.equal(readMode('bubbles'), 'bubbles');
  s.m.set(MODE_KEY, 'bubbles');
  assert.equal(recallMode(s), 'watch', 'a remembered bubbles pick reads as watch');
  storeMode(s, 'deeper'); storeMode(s, 'bubbles');
  assert.equal(s.m.get(MODE_KEY), 'deeper', 'bubbles is no pill and never stored');
  assert.deepEqual([...MODE_PILLS], ['play', 'watch', 'deeper']);
  assert.equal(recallMode(null), undefined);
  assert.equal(modeLit('deeper', 0), false);
  assert.equal(modeLit('deeper', 3), true);
  for (const m of ['play', 'watch', 'bubbles']) assert.equal(modeLit(m, 0), true, m + ' always lights');
  assert.equal(modeInForce('deeper', 0), 'play', 'deeper with no track level falls back to play');
  assert.equal(modeInForce('deeper', 9), 'deeper');
  assert.equal(modeInForce(undefined, 9), 'play');
});

test('play and deeper show the catalogue levels; watch and bubbles roll the whole pool, beat or not, crediting a track', () => {
  const rng = () => 0;
  const play = cardsFor('play', tracks, pool, [], rng);
  assert.deepEqual(play.map((v) => v.id), ['100', '200', '300']);
  assert.deepEqual(cardsFor('deeper', tracks, pool, [], rng).map((v) => v.id), ['100', '200', '300']);
  assert.ok(tracksOnly('play') && tracksOnly('deeper') && !tracksOnly('watch') && !tracksOnly('bubbles'));
  const watch = cardsFor('watch', tracks, pool, [], rng);
  assert.equal(watch.length, 3);
  for (const v of watch) assert.ok(pool.some((p) => p.id === v.id), 'a pool video: ' + v.id);
  // over many rolls, videos with no clear beat come up too (play's roll would never offer them)
  const seen = new Set();
  let r = 0.01;
  for (let i = 0; i < 40; i++) { r = (r * 9301 + 0.49297) % 1; const rr = r; cardsFor('bubbles', tracks, pool, [], () => rr).forEach((v) => seen.add(v.id)); }
  assert.ok(seen.has('501') && seen.has('502'), 'no-beat videos offered: ' + [...seen]);
  const withTrack = cardsFor('watch', tracks, [pool[0]], [], rng);
  assert.equal(withTrack[0].id, '100');
  assert.deepEqual(withTrack[0].track, { author: 'maker a', title: 'track one', show: true }, 'a pool video with a level carries its track');
  assert.deepEqual(withTrack[0].take, { n: 2, over: true });
  // no catalogue levels: play rolls the pool as before
  assert.ok(cardsFor('play', [], pool, [], rng).every((v) => v.mark === 'strong' || v.picked), 'play keeps its beat filter');
  assert.equal(canRollIn('play', tracks), false, 'three track levels: nothing else to roll');
  assert.equal(canRollIn('watch', tracks), true);
});

test('which level a card starts: deeper always its catalogue level (never his take); the other modes as before', () => {
  const take = { id: '100', track: { author: 'a' }, take: { n: 2, over: true } };
  const plain = { id: '501', track: null };
  assert.equal(levelKnobFor(take, { mode: 'deeper' }), 'track');
  assert.equal(levelKnobFor(plain, { mode: 'deeper' }), null);
  assert.equal(levelKnobFor(take, { mode: 'play' }), 'hand');
  assert.equal(levelKnobFor(take, { mode: 'watch' }), 'hand');
  assert.equal(levelKnobFor(take, {}), 'hand', 'no mode given: as round 8');
  assert.equal(levelKnobFor(take, { recording: true, over: true, mode: 'deeper' }), 'track', 'a take records over the level as before');
});

test('both grips held for a second leave a theater run, once; letting go re-arms it', () => {
  const g = createGripHold(1);
  assert.equal(g.step(0.5, true, false), false);
  assert.equal(g.held, 0, 'one grip is no hold');
  assert.equal(g.step(0.5, true, true), false);
  assert.equal(g.step(0.49, true, true), false);
  assert.equal(g.step(0.02, true, true), true, 'fires the frame the hold reaches a second');
  assert.equal(g.step(0.5, true, true), false, 'once');
  g.step(0.1, false, true);
  assert.equal(g.step(1.0, true, true), true, 'let go and held again: fires again');
});

test('the picker: three mode pills under the length row (round 11: no bubbles); a press picks a mode; deeper dims with no track level', () => {
  const got = [];
  const pk = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: none, onLen: none, onRoll: none, onFree: none, onMode: (m) => got.push(m) });
  pk.show({ cards: [{ id: '1', title: 'One', duration: 135, pageUrl: 'p1' }], lengths: [null], len: null, mode: 'watch', lit: { deeper: false } });
  const p = pk.panel;
  p.update(0);
  const texts = p.ctx.texts.join(' | ');
  for (const t of ['mode', 'play', 'watch', 'deeper', COPY.modeSub.watch]) assert.ok(texts.includes(t), 'drawn: ' + t);
  assert.equal(texts.includes('bubbles'), false, 'no bubbles pill');
  assert.equal(pk.modePills.length, 3);
  assert.ok(pk.modePills.every((b) => b.visible));
  assert.ok(pk.modePills[0].y > pk.pills[0].y, 'the mode row is under the length row');
  assert.equal(pk.modePills[1].props.primary, true, 'the mode in force is lit');
  assert.equal(pk.modePills[0].props.primary, false);
  press(p, pk.modePills[0]);
  assert.deepEqual(got, ['play']);
  press(p, pk.modePills[2]);
  assert.deepEqual(got, ['play'], 'deeper does nothing with no catalogue level');
  assert.equal(pk.modePills[2].interactive, false);
  pk.show({ cards: [{ id: '1', title: 'One', duration: 135, pageUrl: 'p1' }], lengths: [null], len: null, mode: 'deeper', lit: { deeper: true } });
  press(p, pk.modePills[2]);
  assert.deepEqual(got, ['play', 'deeper']);
  p.update(1);
  assert.ok(p.ctx.texts.join(' | ').includes(COPY.modeSub.deeper), 'the line under the title says what the mode does');
});

test('the mode row hides while recording a take, and a picker without onMode is as it was', () => {
  const rec = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: none, onLen: none, onRoll: none, onFree: none, onMode: none, onRecord: none, recording: true });
  rec.show({ cards: [{ id: '1', title: 'One', duration: 135, pageUrl: 'p1' }], lengths: [null], len: null });
  assert.ok(rec.modePills.every((b) => !b.visible), 'record mode is its own way in');
  const old = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: none, onLen: none, onRoll: none, onFree: none });
  assert.equal(old.modePills.length, 0);
  assert.ok(old.height < rec.height, 'the panel grows by the one row only with the pills');
});

test('the end card of a theater run: again and another, no score, no combo, no counts', () => {
  const got = [];
  const dn = createDonePanel({ THREE, kit, createCanvas: stubCanvas, onAgain: () => got.push('again'), onAnother: () => got.push('another') });
  dn.set({ title: 'One', score: 1234, best: 17, pops: 3, cuts: 9, misses: 1, played: 135, theater: 'deeper' });
  dn.panel.update(0);
  const t = dn.panel.ctx.texts.join(' | ');
  assert.ok(t.includes(COPY.watched) && t.includes('deeper  ·  2:15'), t);
  assert.ok(!t.includes('1234') && !t.includes(COPY.best) && !t.includes('pops'), 'no score: ' + t);
  press(dn.panel, dn.again); press(dn.panel, dn.other);
  assert.deepEqual(got, ['again', 'another']);
  dn.set({ theater: null });
  dn.panel.update(1);
  assert.ok(dn.panel.ctx.texts.join(' | ').includes('1234'), 'a play run shows its score again');
});
