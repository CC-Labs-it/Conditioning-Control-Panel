// Lane TRACKS (round 6): in play mode the picker's cards are the levels made from catalogue tracks (stream/flow.js
// trackCards, stream/panels.js), on the real UI kit with a fake THREE and a stub canvas (the pattern of
// stream-panels.test.mjs and take-picker.test.mjs). Made-up tracks only.
import test from 'node:test';
import assert from 'node:assert/strict';
import * as kit from '../../../dtrh/engine/xr/ui/index.js';
import { createPickPanel, COPY } from '../stream/panels.js';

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
const cards = [{ id: '1', title: 'One', duration: 135, mark: 'strong', bpm: 123, picked: true, pageUrl: 'p1' }];
const none = () => {};

// ---- lane TRACKS (round 6): the picker's three cards are the levels made from catalogue tracks ----
import { trackCards, canRoll, trackLine, lengthsOffered, CARDS } from '../stream/flow.js';

const tracks = [{ id: '100', title: 'track one', length: 135, author: 'maker a' }, { id: '200', title: 'track two', length: 142, author: 'maker b' },
  { id: '300', title: 'track three', length: 170, author: null, show: true }];   // round 14: a catalogue track the listing names no author for says show
const pool = [{ id: '100', title: 'Video One', pageUrl: 'https://hypnotube.com/video/one-100.html', duration: 134.9, mark: 'strong', bpm: 128, picked: true },
  { id: '999', title: 'Other', pageUrl: 'p', duration: 600, mark: 'strong', picked: true }];

test('trackCards: one card a track level, the video\'s own title and address from the pool, else the track\'s, never a pool video beside', () => {
  const c = trackCards(tracks, pool);
  assert.deepEqual(c.map((v) => v.id), ['100', '200', '300']);
  assert.equal(c[0].title, 'Video One');
  assert.equal(c[0].pageUrl, 'https://hypnotube.com/video/one-100.html');
  assert.equal(c[0].duration, 135);
  assert.equal(c[0].picked, false, 'no picked badge on a track card');
  assert.deepEqual(c[0].track, { author: 'maker a', title: 'track one', show: true });
  assert.equal(c[1].title, 'track two');
  assert.equal(c[1].pageUrl, '200', 'a bare id: the server resolves it');
  assert.equal(trackLine(c[0]), 'track by maker a');
  assert.equal(trackLine(c[2]), 'catalogue track');
  assert.equal(trackLine({ id: '1' }), '');
  assert.ok(!c.some((v) => v.id === '999'));
  assert.deepEqual(trackCards([{ id: '../1' }, null], pool), []);
  assert.deepEqual(lengthsOffered(c.map((v) => v.duration)), [null], 'short videos: the full length pill alone');
});

test('roll again: hidden with exactly three track levels, offered with more (rolled, none of the last roll), and with none', () => {
  assert.equal(canRoll(tracks), false);
  assert.equal(canRoll([]), true);
  const more = [...tracks, { id: '400', length: 99 }, { id: '500', length: 99 }, { id: '600', length: 99 }];
  assert.equal(canRoll(more), true);
  let s = 1;
  const rng = () => { s = (s * 16807) % 2147483647; return s / 2147483647; };
  const a = trackCards(more, [], [], rng);
  assert.equal(a.length, CARDS);
  const b = trackCards(more, [], a.map((v) => v.id), rng);
  assert.ok(b.every((v) => !a.some((x) => x.id === v.id)));
});

test('the picker draws a track card with its length and "track by", and hides roll again when there is nothing else to roll', () => {
  let picked = -1;
  const pk = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: (i) => { picked = i; }, onLen: none, onRoll: none, onFree: none, onRecord: none });
  const c = trackCards(tracks, pool);
  pk.show({ cards: c, lengths: [null], len: null, canRoll: false });
  pk.panel.redraw();
  const texts = pk.panel.ctx.texts;
  assert.ok(texts.includes('track by maker a') && texts.includes('track by maker b') && texts.includes('catalogue track'), texts.join('|'));
  assert.ok(!texts.some((t) => /beat/.test(t)), 'no beat line on a track card');
  assert.ok(!texts.includes(COPY.picked));
  assert.equal(pk.roll.visible, false);
  assert.equal(pk.pills[3].visible, true, 'the length pills stay');
  assert.equal(pk.rec.visible, true, 'record a level is still offered');
  press(pk.panel, pk.cells[1].b);
  assert.equal(picked, 1, 'one press starts it');
  pk.show({ cards: c, lengths: [null], len: null });
  assert.equal(pk.roll.visible, true, 'as before when nothing says otherwise');
});

// ---- lane OVER (round 8): record over a catalogue level from the picker, and a card plays his take when he has one ----
import { takeOf, levelKnobFor, setLevelKnob, modeSearch } from '../stream/flow.js';

const nine = [99, 128, 131, 135, 142, 166, 170, 177, 182].map((len, i) => ({ id: String(1000 + i), length: len, author: 'maker ' + i }));

test('nine levels: three cards, shortest first, and roll again walks through the rest in order, then round again', () => {
  const shuffled = [nine[4], nine[0], nine[8], nine[2], nine[6], nine[1], nine[3], nine[7], nine[5]];
  const a = trackCards(shuffled, []);
  assert.deepEqual(a.map((v) => v.duration), [99, 128, 131]);
  const b = trackCards(shuffled, [], a.map((v) => v.id));
  assert.deepEqual(b.map((v) => v.duration), [135, 142, 166]);
  const c = trackCards(shuffled, [], b.map((v) => v.id));
  assert.deepEqual(c.map((v) => v.duration), [170, 177, 182]);
  assert.deepEqual(trackCards(shuffled, [], c.map((v) => v.id)).map((v) => v.duration), [99, 128, 131]);
  assert.equal(canRoll(nine), true);
});

test('the card lines: play mode names his take on the video; record mode says what a press records', () => {
  const [v] = trackCards([{ ...tracks[0], take: { n: 2, over: true } }], pool);
  assert.deepEqual(v.take, { n: 2, over: true });
  assert.equal(trackLine(v), 'track by maker a + your take 2');
  assert.equal(trackLine({ ...v, take: { n: 3, over: false } }), 'your take 3', 'a blank take of his');
  assert.equal(trackLine({ ...v, take: null }), 'track by maker a');
  assert.equal(trackLine(v, 'over'), 'over the track by maker a');
  assert.equal(trackLine({ ...v, track: { author: null, show: true } }, 'over'), 'over the catalogue track');
  assert.equal(trackLine(v, 'blank'), 'a blank take');
  assert.equal(trackLine({ id: '9' }, 'over'), 'a blank take', 'a video with no catalogue level records blank');
  assert.equal(takeOf({ n: '4', over: 1 }).n, 4);
  for (const bad of [null, {}, { n: 0 }, { n: -1 }, { n: 1.5 }, 'x']) assert.equal(takeOf(bad), null, JSON.stringify(bad));
});

test('which level a card starts: his take (hand=1), else its catalogue level (level=track); in record mode the catalogue level or blank', () => {
  const withTake = { id: '1', track: { author: 'a' }, take: { n: 2, over: true } };
  const plain = { id: '2', track: { author: 'a' }, take: null };
  const bare = { id: '3' };
  assert.equal(levelKnobFor(withTake), 'hand');
  assert.equal(levelKnobFor({ ...withTake, take: { n: 1, over: false } }), 'hand', 'his blank take is the newest word too');
  assert.equal(levelKnobFor(plain), 'track');
  assert.equal(levelKnobFor(bare), null);
  assert.equal(levelKnobFor(withTake, { recording: true, over: true }), 'track', 'a new take over a level starts from the catalogue level');
  assert.equal(levelKnobFor(withTake, { recording: true, over: false }), null);
  assert.equal(levelKnobFor(bare, { recording: true, over: true }), null);
  const q = new URLSearchParams('level=track&lanes=all');
  setLevelKnob(q, 'hand');
  assert.equal(q.get('hand'), '1'); assert.equal(q.get('level'), null);
  setLevelKnob(q, 'track');
  assert.equal(q.get('hand'), null); assert.equal(q.get('level'), 'track');
  setLevelKnob(q, null);
  assert.equal(q.toString(), 'lanes=all');
  const off = new URLSearchParams('level=off');
  setLevelKnob(off, null);
  assert.equal(off.get('level'), 'off', 'level=off is not the picker\'s to clear');
  // the record switch goes into record mode over the level, the pill switches over and blank, leaving takes the knobs away
  assert.equal(modeSearch('?lanes=all&hand=1', { record: true }), '?lanes=all&record=1&over=1');
  assert.equal(modeSearch('?record=1&over=1&level=track', { record: true, over: false }), '?record=1');
  assert.equal(modeSearch('?record=1&over=1', { record: false }), '?');
});

test('the record picker: the over pill beside the length pills says over the level or blank, a press flips it, each card says what it records', () => {
  const flips = [];
  const pk = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: none, onLen: none, onRoll: none, onFree: none, onRecord: none, recording: true,
    onOver: (on) => flips.push(on) });
  const c = trackCards(tracks, pool);
  pk.show({ cards: c, lengths: [null], len: null, canRoll: false, over: true, lineMode: 'over' });
  pk.panel.redraw();
  let texts = pk.panel.ctx.texts;
  assert.equal(pk.overPill.visible, true);
  assert.equal(pk.overPill.props.label, COPY.overOn);
  assert.ok(texts.includes('over the track by maker a') && texts.includes('over the catalogue track'), texts.join('|'));
  assert.ok(texts.includes(COPY.pickOverSub));
  const pillRight = pk.pills[3].x + pk.pills[3].w;
  assert.ok(pk.overPill.x >= pillRight, 'beside the length pills, after them');
  assert.ok(pk.overPill.x + pk.overPill.w <= pk.roll.x, 'and before roll again');
  press(pk.panel, pk.overPill);
  assert.deepEqual(flips, [false]);
  pk.show({ cards: c, lengths: [null], len: null, canRoll: false, over: false, lineMode: 'blank' });
  pk.panel.redraw();
  texts = pk.panel.ctx.texts;
  assert.equal(pk.overPill.props.label, COPY.overOff);
  assert.equal(texts.filter((t) => t === 'a blank take').length, 3);
  assert.ok(texts.includes(COPY.pickRecordSub));
  press(pk.panel, pk.overPill);
  assert.deepEqual(flips, [false, true]);
  // play mode: no pill, and a card with his take says so
  const play = createPickPanel({ THREE, kit, createCanvas: stubCanvas, onPick: none, onLen: none, onRoll: none, onFree: none, onRecord: none });
  play.show({ cards: trackCards([{ ...tracks[0], take: { n: 2, over: true } }, tracks[1], tracks[2]], pool), lengths: [null], len: null, canRoll: false });
  play.panel.redraw();
  assert.equal(play.overPill.visible, false);
  assert.ok(play.panel.ctx.texts.includes('track by maker a + your take 2'), play.panel.ctx.texts.join('|'));
  assert.ok(play.panel.ctx.texts.includes('track by maker b'));
});
