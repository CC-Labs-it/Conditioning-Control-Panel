// Lane GIFDOORS (owner go 2026-12-11, "do doors gif and stills from gifs on the cards"): the owner's headset on "my media"
// showed the same spiral on both doors, because the doors took stills only and his own library is one still, several
// GIFs and some videos. The doors now wear GIFs that play and stills (house/doorPics.js), each on its door's own
// picture quad (doors.js setPicture): a GIF frame marks that quad's texture alone, never the door's art nor the
// screen's canvas. Node proves the picks, the wiring, the clock and the disposal; whether it looks right only the
// headset can show.
import test from 'node:test';
import assert from 'node:assert/strict';
import * as kit from '../../../dtrh/engine/xr/ui/index.js';
import { mountDoors, PICQ } from '../doors.js';
import { pickDoorItems, createDoorPictures, DOORPICS } from '../doorPics.js';
import { yLine as helpYLine } from '../help/look.js';
import { presetList } from '../../presets/table.js';
import { THREE, stubCanvas, uvOf, fakeXr } from './fakes.mjs';

const wait = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const seq = (vals) => { let i = 0; return () => vals[i++ % vals.length]; };

// a library like the owner's: one still, seven GIFs, seven videos (stand-ins, no file of his)
const ownLike = () => [
  { id: 'own/s0', kind: 'still', url: '/__media/s0.webp', remote: false },
  ...Array.from({ length: 7 }, (_, i) => ({ id: 'own/g' + i, kind: 'gif', url: `/__media/g${i}.gif`, remote: false })),
  ...Array.from({ length: 7 }, (_, i) => ({ id: 'own/v' + i, kind: 'video', url: `/__media/v${i}.mp4`, remote: false })),
];

function setup() {
  const list = presetList();
  const presets = { list: () => list, get preset() { return { ...list[0] }; }, pick() { return list[0]; } };
  const ups = [];
  const yLine = (panel, x, y, w, h) => helpYLine({ kit, panel, x, y, w, h, onPress: () => {} });
  const d = mountDoors({ THREE, kit, xr: fakeXr(), field: new THREE.Group(), canvasFn: stubCanvas, yLine, presets, on: {}, upload: (t) => ups.push(t) });
  d.show('doors');
  const run = (n, dt = 1 / 72) => { for (let i = 0; i < n; i++) d.frame(dt); };
  run(80);
  return { d, ups, run };
}

/** A media stand-in: loadGif / loadStill hand out sources that count their own ticks and disposal. */
function fakeMedia(items) {
  const made = [];
  const src = (it, kind) => {
    let n = 0;
    const s = { kind, item: it.id, tex: new THREE.CanvasTexture({ width: 320, height: 320 }), aspect: kind === 'gif' ? 1 : 0.75, animated: kind === 'gif',
      ticks: 0, disposed: 0, ups: 0,
      tick(now) { s.ticks++; s.lastNow = now; return ++n % 2 === 0; },   // a new frame every other tick
      dispose() { s.disposed++; } };
    Object.defineProperty(s.tex, 'needsUpdate', { set(v) { if (v) s.ups++; } });
    made.push(s);
    return s;
  };
  return {
    items, made,
    loadGif: async (it) => { await wait(); return src(it, 'gif'); },
    loadStill: async (it) => { await wait(); return src(it, 'still'); },
  };
}

test('door picks take GIFs and stills only, a screen\'s two pictures differ whenever two exist, all four when four exist', () => {
  const own = ownLike();
  for (let k = 0; k < 40; k++) {
    const p = pickDoorItems(own, Math.random);
    assert.equal(p.length, 4);
    assert.ok(p.every((it) => DOORPICS.kinds.includes(it.kind)), 'never a video');
    assert.equal(new Set(p.map((it) => it.id)).size, 4, 'four different pictures from a library of eight');
  }
  const two = own.slice(0, 2), three = own.slice(0, 3);
  for (let k = 0; k < 40; k++) {
    const a = pickDoorItems(two), b = pickDoorItems(three);
    assert.notEqual(a[0].id, a[1].id, 'the two doors differ with two pictures');
    assert.notEqual(a[2].id, a[3].id, 'the two watch cards differ with two pictures');
    assert.notEqual(b[0].id, b[1].id); assert.notEqual(b[2].id, b[3].id);
  }
  const one = pickDoorItems(own.slice(0, 1));
  assert.deepEqual(one.map((it) => it.id), ['own/s0', 'own/s0', 'own/s0', 'own/s0'], 'one picture: as before, on every door');
  assert.deepEqual(pickDoorItems(own.slice(8)), [], 'videos only: no picture');
  assert.deepEqual(pickDoorItems([]), []);
});

test('each door picture is a quad of its own under the door\'s art, clipped by its outline, and a GIF frame redraws nothing else', async () => {
  const { d, ups, run } = setup();
  const quads = d.pictureQuads();
  assert.equal(quads.length, 4);
  const [doorsP] = d.widget('watch');
  for (const q of quads) {
    assert.ok(q.mesh.material.alphaMap, 'the outline mask');
    assert.equal(q.mesh.renderOrder, (doorsP.mesh.renderOrder || 0) + PICQ.order, 'between the screen and the door\'s art quads');
    assert.equal(q.visible, true, 'shown with its door\'s art');
  }
  const media = fakeMedia(ownLike().slice(0, 8));
  const dp = createDoorPictures({ media, doors: d, rand: seq([0.1, 0.5, 0.9, 0.3, 0.7, 0.2, 0.6]) });
  dp.frame(1 / 72, 1);
  dp.deal();
  await wait(5);
  assert.equal(d.pictures, 4, 'four pictures on their quads');
  assert.equal(dp.stats().distinctShown, 4);
  const own0 = d.state().own, ups0 = ups.length;
  for (let i = 0; i < 144; i++) { dp.frame(1 / 72, 1); d.frame(1 / 72); }
  const own1 = d.state().own;
  assert.equal(own1.drawn, own0.drawn, 'no door art drawn again while GIFs play');
  assert.equal(own1.screenDraws, own0.screenDraws, 'no screen drawn again');
  assert.equal(ups.length, ups0, 'nothing sent through the art\'s upload path');
  // only the shown screen's GIFs advance: the doors screen's two, not the watch cards'
  const kinds = dp.stats().kinds;
  assert.ok([0, 1].some((i) => kinds[i] === 'gif'), 'a GIF on a door (one still among eight)');
  const byDoor = (i) => media.made.find((s) => s.item === dp.ids()[i]);
  for (const i of [0, 1]) if (kinds[i] === 'gif') { assert.ok(byDoor(i).ticks > 100, 'door ' + i + ' plays'); assert.ok(byDoor(i).ups > 50, 'its frames go to its own texture'); }
  for (const i of [2, 3]) if (kinds[i] === 'gif') assert.equal(byDoor(i).ticks, 0, 'the watch cards wait while the doors show');
  d.show('watch'); run(2);
  for (let i = 0; i < 20; i++) dp.frame(1 / 72, 1);
  for (const i of [2, 3]) if (kinds[i] === 'gif') assert.ok(byDoor(i).ticks >= 20, 'the watch screen\'s GIFs play there');
  dp.dispose(); d.dispose();
});

test('the room\'s speed drives the door GIFs: a held room freezes them, a slowed one eases them', async () => {
  const { d } = setup();
  const gifs = ownLike().slice(1, 3);
  const media = fakeMedia(gifs);
  const dp = createDoorPictures({ media, doors: d, rand: seq([0.2]) });
  dp.frame(1 / 72, 1);
  dp.deal();
  await wait(5);
  const s = media.made.find((x) => x.item === dp.ids()[0]);
  for (let i = 0; i < 30; i++) dp.frame(1 / 72, 0);
  assert.equal(s.ticks, 0, 'held: frozen');
  dp.frame(0.05, 0.5);
  dp.frame(0.05, 0.5);
  assert.ok(Math.abs(s.lastNow - 50) < 1e-6, 'eased: the clock runs at the room\'s speed (' + s.lastNow + ')');
  dp.dispose(); d.dispose();
});

test('the GIFs are let go when the doors hide and when the pick changes; the stills stay while their pick stands', async () => {
  const { d } = setup();
  const own = ownLike();
  const media = fakeMedia(own.slice(0, 5));   // one still, four GIFs
  const dp = createDoorPictures({ media, doors: d, rand: seq([0.05, 0.4, 0.8, 0.6]) });
  dp.frame(1 / 72, 1);
  dp.deal();
  await wait(5);
  const gifs = () => media.made.filter((s) => s.kind === 'gif');
  const live = () => media.made.filter((s) => !s.disposed);
  assert.equal(live().length, 4);
  // the house leaves for Drift: every GIF source disposed, the stills kept
  d.show(null);
  dp.frame(1 / 72, 1);
  assert.ok(gifs().every((s) => s.disposed === 1), 'every GIF let go when the doors hide');
  assert.ok(media.made.filter((s) => s.kind === 'still').every((s) => !s.disposed), 'the still stays');
  assert.equal(d.pictures, live().length, 'a quad wears only what is held');
  // back at the doors: the same GIFs again
  const ids0 = dp.ids();
  d.show('doors');
  dp.frame(1 / 72, 1);
  await wait(5);
  assert.deepEqual(dp.ids(), ids0, 'the same pictures come back');
  assert.equal(live().length, 4, 'loaded again');
  // a new pick (my media to Scrolller, say): what it replaces is let go
  media.items = [{ id: 'sc/a', kind: 'still', url: '/__remote/a', remote: true }, { id: 'sc/b', kind: 'still', url: '/__remote/b', remote: true }];
  assert.equal(dp.remote, false);
  dp.deal();
  await wait(5);
  assert.ok(media.made.filter((s) => s.item.startsWith('own/')).every((s) => s.disposed === 1), 'every old picture let go exactly once');
  assert.equal(dp.remote, true, 'a Scrolller picture on a door: the house holds the credit');
  assert.notEqual(dp.ids()[0], dp.ids()[1]);
  dp.dispose();
  assert.ok(media.made.every((s) => s.disposed === 1), 'dispose lets go of the rest');
  d.dispose();
});

test('a GIF that arrives after the doors hid is never kept, and a load that fails tries another picture', async () => {
  const { d } = setup();
  const media = fakeMedia(ownLike().slice(1, 6));
  const dp = createDoorPictures({ media, doors: d, rand: seq([0.3, 0.6]) });
  dp.frame(1 / 72, 1);
  dp.deal();
  d.show(null);
  dp.frame(1 / 72, 1);   // hidden before the loads land
  await wait(5);
  assert.ok(media.made.every((s) => s.disposed === 1), 'late GIFs let go at once');
  assert.equal(d.pictures, 0);
  dp.dispose();
  // a failing load
  const m2 = fakeMedia(ownLike().slice(0, 6));
  let fails = 1;
  const real = m2.loadGif;
  m2.loadGif = async (it) => { if (fails-- > 0) { await wait(); throw new Error('gif not decodable'); } return real(it); };
  const d2 = setup().d;
  const dp2 = createDoorPictures({ media: m2, doors: d2, rand: seq([0.5]) });
  dp2.frame(1 / 72, 1);
  dp2.deal();
  await wait(20);
  assert.equal(dp2.stats().failed, 1);
  assert.equal(d2.pictures, 4, 'all four doors wear a picture after one failed');
  dp2.dispose(); d.dispose(); d2.dispose();
});

test('the cover fit: a wide GIF on a tall door shows its middle, no stretch', () => {
  const { d } = setup();
  const tex = new THREE.CanvasTexture({ width: 320, height: 180 });
  tex.repeat = { x: 1, y: 1, set(x, y) { this.x = x; this.y = y; } };
  tex.offset = { x: 0, y: 0, set(x, y) { this.x = x; this.y = y; } };
  d.setPicture(1, { tex, aspect: 16 / 9 });
  const q = d.pictureQuads()[1];
  const A = 600 / 820;   // the Play door
  assert.ok(Math.abs(tex.repeat.x - A / (16 / 9)) < 1e-9 && tex.repeat.y === 1);
  assert.ok(Math.abs(tex.offset.x - (1 - A / (16 / 9)) / 2) < 1e-9 && tex.offset.y === 0);
  assert.deepEqual(q.window, [tex.offset.x, 0, tex.repeat.x, 1]);
  d.setPicture(1, null);
  assert.equal(d.pictures, 0, 'back to the dark fill');
  d.dispose();
});

test('a lit door lifts its picture with it', () => {
  const { d, run } = setup();
  const [p, wd] = d.widget('watch');
  const q = d.pictureQuads()[0];
  const y0 = q.mesh.position.y;
  p.onRay({ phase: 'hover', uv: uvOf(p, wd), pointerId: 1 });
  run(3);
  assert.ok(q.mesh.position.y > y0, 'raised with the lit art');
  p.onRay({ phase: 'leave', pointerId: 1 });
  run(2);
  assert.equal(q.mesh.position.y, y0, 'and down again');
  d.dispose();
});
