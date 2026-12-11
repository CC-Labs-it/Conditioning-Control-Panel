// Lane STREAM: the in-scene panels (stream/panels.js) on the real UI kit with a fake THREE and a stub canvas (the
// pattern of dtrh/tests/xr-ui.test.mjs), and the decoder budget the track relies on (videoGate reserveSlot).
import test from 'node:test';
import assert from 'node:assert/strict';
import * as kit from '../../../dtrh/engine/xr/ui/index.js';
import { resetVideoGate, reserveSlot, canReserve } from '../../../dtrh/engine/xr/video/videoGate.js';
import { createPickPanel, createLoadPanel, createCountPanel, createDonePanel, COPY, failLines, wrapWords, FAIL_LINES } from '../stream/panels.js';

class V3 { constructor(x = 0, y = 0, z = 0) { this.x = x; this.y = y; this.z = z; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Euler { constructor() { this.x = 0; this.y = 0; this.z = 0; this.order = 'XYZ'; } set(x, y, z) { this.x = x; this.y = y; this.z = z; return this; } }
class Object3D {
  constructor() { this.position = new V3(); this.rotation = new Euler(); this.scale = new V3(1, 1, 1); this.visible = true; this.userData = {}; this.children = []; this.parent = null; }
  add(o) { o.parent = this; this.children.push(o); }
  remove(o) { this.children = this.children.filter((c) => c !== o); o.parent = null; }
}
const THREE = {
  SRGBColorSpace: 'srgb', LinearMipmapLinearFilter: 1008,
  CanvasTexture: class { constructor(img) { this.image = img; } set needsUpdate(v) { /* counted by the kit's own tests */ } dispose() {} },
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
const cards = [
  { id: '1', title: 'One', duration: 135, mark: 'strong', bpm: 123, picked: true, pageUrl: 'p1' },
  { id: '2', title: 'Two', duration: 652, mark: 'some', bpm: 66, picked: false, pageUrl: 'p2' },
  { id: '3', title: 'Three', duration: 3905, mark: 'none', picked: true, pageUrl: 'p3' },
];

test('the picker: one ray press on a card picks it; the length row and roll again answer; art never eats the press', () => {
  const got = [];
  const pk = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: (i) => got.push(['pick', i]), onLen: (l) => got.push(['len', l]),
    onRoll: () => got.push(['roll']), onFree: () => got.push(['free']) });
  pk.show({ cards, lengths: [300, 600, 1200, null], len: 300 });
  const p = pk.panel;
  p.update(0);
  const texts = p.ctx.texts.join(' | ');
  for (const t of [COPY.pickTitle, 'One', 'Two', 'Three', '2:15  ·  plays whole', '10:52  ·  plays 5 min', 'strong beat  ·  123 bpm', COPY.picked, '5 min', 'full', COPY.roll]) {
    assert.ok(texts.includes(t), 'drawn: ' + t);
  }
  press(p, pk.cells[1].b);
  assert.deepEqual(got.pop(), ['pick', 1], 'a press on the card under its art picks it');
  press(p, pk.pills[3]);
  assert.deepEqual(got.pop(), ['len', null]);
  press(p, pk.roll);
  assert.deepEqual(got.pop(), ['roll']);
  assert.equal(pk.pills[0].props.primary, true, 'the length in force is lit');
});

test('the picker hides a length no shown video reaches and lays the rest out without a gap', () => {
  const pk = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick() {}, onLen() {}, onRoll() {}, onFree() {} });
  pk.show({ cards: cards.slice(0, 1), lengths: [null], len: null });
  assert.deepEqual(pk.pills.map((b) => b.visible), [false, false, false, true]);
  assert.equal(pk.pills[3].x, pk.pills[0].x, 'full moves to the first place');
  assert.equal(pk.cells[1].b.visible, false, 'only the cards there are');
});

test('with no pool the picker offers play without a video', () => {
  let free = 0;
  const pk = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick() {}, onLen() {}, onRoll() {}, onFree: () => free++ });
  pk.show({ cards: [], lengths: [], noPool: true });
  assert.equal(pk.cells[0].b.visible, false);
  assert.equal(pk.free.visible, true);
  press(pk.panel, pk.free);
  assert.equal(free, 1);
});

test('loading, countdown and result cards draw their lines and take their presses', () => {
  const got = [];
  const ld = createLoadPanel({ THREE, kit, createCanvas: stubCanvas, onRetry: () => got.push('retry'), onAnother: () => got.push('another'), onStart: () => got.push('start') });
  ld.set({ title: 'One', line: COPY.buffering, progress: 0.5 });
  assert.equal(ld.retry.visible, false);
  ld.set({ failed: true, line: COPY.failed });
  press(ld.panel, ld.retry); press(ld.panel, ld.other);
  ld.set({ failed: false, waitStart: true });
  press(ld.panel, ld.start);
  assert.deepEqual(got, ['retry', 'another', 'start']);
  const ct = createCountPanel({ THREE, kit, createCanvas: stubCanvas });
  ct.set({ n: 2, title: 'One' });
  ct.panel.update(0);
  assert.ok(ct.panel.ctx.texts.includes('2'));
  assert.equal(ct.panel.widgetAt({ x: 0.5, y: 0.5 }), null, 'the countdown takes no press');
  const dn = createDonePanel({ THREE, kit, createCanvas: stubCanvas, onAgain: () => got.push('again'), onAnother: () => got.push('another') });
  dn.set({ title: 'One', score: 1234, best: 17, pops: 3, cuts: 9, misses: 1, played: 135 });
  dn.panel.update(0);
  const t = dn.panel.ctx.texts.join(' | ');
  assert.ok(t.includes('1234') && t.includes('best combo 17') && t.includes('2:15 played'));
  press(dn.panel, dn.again); press(dn.panel, dn.other);
  assert.deepEqual(got.slice(-2), ['again', 'another']);
});

test('the track holds one decoder slot: the dome\'s tiles get the other two of the Quest\'s three', () => {
  resetVideoGate({ maxDecoders: 3 });
  const track = reserveSlot(true);
  assert.ok(track);
  const a = reserveSlot(), b = reserveSlot();
  assert.ok(a && b, 'two left for the tiles');
  assert.equal(canReserve(), false);
  assert.equal(reserveSlot(), null, 'a third tile clip waits');
  a.free();
  assert.equal(canReserve(), true);
  track.free(); b.free();
  resetVideoGate();
});

// Lane DOME (2026-12-11): LINK's still showed the need-the-CCP-app words shrunk far under the title; every line of the
// failure card is now wrapped at the title's size, and the card grows to hold them
test('the failure card wraps its explanation at the title size, every line inside the card, the buttons below it', () => {
  const ld = createLoadPanel({ THREE, kit, createCanvas: stubCanvas, onRetry() {}, onAnother() {}, onStart() {} });
  const ctx = ld.panel.ctx;
  const f = failLines(kit, ctx, COPY.needApp, ld.panel.width - 112);
  assert.equal(f.px, kit.textPx('title'), 'the need-the-CCP-app words keep the title size');
  assert.ok(f.lines.length >= 2 && f.lines.length <= FAIL_LINES, `${f.lines.length} lines`);
  assert.equal(f.lines.join(' '), COPY.needApp, 'nothing cut');
  ctx.font = kit.fontOf(f.px, 600);
  for (const l of f.lines) assert.ok(ctx.measureText(l).width <= ld.panel.width - 112, l);
  ld.set({ title: 'One', failed: true, line: COPY.needApp });
  ctx.texts.length = 0;
  ld.panel.update(0);
  for (const l of f.lines) assert.ok(ctx.texts.includes(l), 'drawn: ' + l);
  assert.ok(ld.retry.y > 56 + 200 + FAIL_LINES * Math.round(kit.textPx('title') * 1.25), 'the buttons sit under the block');
  // a raw error text far longer than the block steps down to the body size, never smaller
  const long = failLines(kit, ctx, 'word '.repeat(200), ld.panel.width - 112);
  assert.equal(long.px, kit.textPx('body'));
  assert.deepEqual(wrapWords({ measureText: (s) => ({ width: s.length }) }, 'aa bb cc', 5), ['aa bb', 'cc']);
});
