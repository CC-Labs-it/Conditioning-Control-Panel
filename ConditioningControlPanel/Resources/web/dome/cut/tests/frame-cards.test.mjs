// node --test dome/cut/tests/frame-cards.test.mjs   pass 30 (lane FRAMES): cards cut from the video itself. When the
// playing video has a frame atlas (the kit's analyze/frames.mjs), about half of the picture cards wear one of its
// frames, drawn into a card layer exactly as a Scrolller picture is (no new texture, no new draw), a memory of the
// video and never a spoiler. play/pictures.js and play/frameAtlas.js for real; the network, the decoder and the game's
// cut stubbed.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

const webRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
class Ctx2D { getImageData(x, y, w, h) { return { data: new Uint8ClampedArray(w * h * 4) }; } }
for (const m of ['clearRect', 'fillRect', 'save', 'restore']) Ctx2D.prototype[m] = function () {};
const drawn = [];
Ctx2D.prototype.drawImage = function (img, ...a) { drawn.push({ img, a }); };
globalThis.OffscreenCanvas = class { constructor(w, h) { this.width = w; this.height = h; } getContext() { return new Ctx2D(); } };

const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { createPictures, PICS } = await import('../play/pictures.js');
const { linkOf } = await import('../play/solidLink.js');
const FA = await import('../play/frameAtlas.js');
const { FRAMECARDS, framecardsKnob, framesBase, checkIndex, cellRect, isMemory, pickFrame, createFrameAtlas } = FA;

const wait = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const BASE = 'http://frames.test/';
const AT = Array.from({ length: 40 }, (_, i) => 7 + i * 2.2);   // 40 cells, the first at 7 s
const INDEX = { count: 40, cols: 10, rows: 4, cell: 256, at: AT };

function pickerOf(n = 30) {
  const items = Array.from({ length: n }, (_, i) => ({ id: 'sc/' + i, kind: 'still', url: '/__media/s' + i + '.webp' }));
  const holds = new Map();
  return {
    items, holds,
    async pick({ count = 1, avoid = null } = {}) {
      let list = items;
      if (avoid && avoid.size) list = list.filter((it) => !avoid.has(it.id));
      const out = list.slice(0, count);
      for (const it of out) holds.set(it.id, (holds.get(it.id) || 0) + 1);
      return out.map((it) => ({ id: it.id, kind: it.kind, url: it.url }));
    },
    release(id) { const k = (holds.get(id) || 0) - 1; if (k <= 0) holds.delete(id); else holds.set(id, k); },
  };
}
function stubNet({ atlas = true } = {}) {
  const saved = { fetch: globalThis.fetch, cib: globalThis.createImageBitmap };
  const fetched = [];
  globalThis.fetch = async (url) => {
    fetched.push(url);
    if (url.startsWith(BASE)) {
      if (!atlas) return { ok: false, status: 404 };
      if (url.endsWith('.json')) return { ok: true, status: 200, json: async () => INDEX };
      return { ok: true, status: 200, blob: async () => ({ atlas: true }) };
    }
    return { ok: true, blob: async () => ({ url }) };
  };
  globalThis.createImageBitmap = async (src) => (src && src.atlas ? { width: 1920, height: 1024, atlas: true, close() {} } : { width: 576, height: 768, close() {} });
  return { fetched, restore() { globalThis.fetch = saved.fetch; globalThis.createImageBitmap = saved.cib; } };
}
/** The game's cut, as far as the pictures read it: time(), track, level, on('track'). */
function cutOf(id = '39326') {
  const ls = [];
  return {
    t: 0, track: id ? { id } : null, level: null,
    time() { return this.t; },
    on(ev, fn) { if (ev === 'track') ls.push(fn); return () => {}; },
    setTrack(tr) { this.track = tr; for (const f of ls) f(tr); },
  };
}
function setSearch(s) { globalThis.location = { search: s }; }
async function run(pics, n = 30) { for (let k = 0; k < n; k++) { pics.frame(); await wait(1); } }

// ---- the pure parts ------------------------------------------------------------------------------------------------

test('the knob: half by default, off and all when asked, anything else is half', () => {
  assert.equal(framecardsKnob(''), 'half');
  assert.equal(framecardsKnob('?framecards=off'), 'off');
  assert.equal(framecardsKnob('?framecards=all'), 'all');
  assert.equal(framecardsKnob('?framecards=most'), 'half');
});

test('where the atlas is read: the knob, else the kit route, else nowhere (the website asks nothing)', () => {
  assert.equal(framesBase('?framesbase=http://127.0.0.1:8849', { mode: 'site' }), 'http://127.0.0.1:8849/');
  assert.equal(framesBase('', { mode: 'kit' }), '/__cut/frames/');
  assert.equal(framesBase('', { mode: 'site' }), null);
});

test('an index is checked: counts agree, times rise', () => {
  assert.deepEqual(checkIndex(INDEX).at.length, 40);
  assert.equal(checkIndex({ ...INDEX, at: AT.slice(1) }), null);
  assert.equal(checkIndex({ ...INDEX, cols: 3, rows: 3 }), null);
  assert.equal(checkIndex({ ...INDEX, at: [...AT.slice(0, 39), 1] }), null);
  assert.equal(checkIndex(null), null);
});

test('a cell is cut from its place in the atlas, cover cropped to the card when its shape differs', () => {
  assert.deepEqual(cellRect(0, INDEX, 1920, 1024, 0.75), [0, 0, 192, 256]);
  assert.deepEqual(cellRect(13, INDEX, 1920, 1024, 0.75), [576, 256, 192, 256]);
  // a landscape cell (256 x 144) gives its middle 108 px
  const r = cellRect(0, { cols: 1, rows: 1 }, 256, 144, 0.75);
  assert.ok(Math.abs(r[2] - 108) < 1e-9 && Math.abs(r[0] - 74) < 1e-9 && r[3] === 144);
});

test('a frame card is a memory: never a frame the video has not shown, never one shown in the last few seconds', () => {
  const worn = new Uint16Array(AT.length);
  assert.equal(pickFrame(AT, AT[0] + FRAMECARDS.pastS - 0.01, worn), -1, 'nothing before the first frame is old enough');
  for (let now = 10; now < 100; now += 0.7) {
    const i = pickFrame(AT, now, worn);
    if (i >= 0) { assert.ok(AT[i] <= now - FRAMECARDS.pastS, `frame at ${AT[i]} at ${now}`); worn[i]++; }
  }
});

test('memories with cuts: a strong cut must lie between the frame and now', () => {
  const at = [8, 12, 25];
  const cuts = [[10, 0.8], [26, 0.1]];
  assert.equal(isMemory(at, 0, 20, cuts), true, 'frame 8 s, cut at 10 s, now 20 s');
  assert.equal(isMemory(at, 1, 20, cuts), false, 'frame 12 s: no strong cut since (the same shot may be on screen)');
  assert.equal(isMemory(at, 2, 40, cuts), false, 'frame 25 s: the cut at 26 s is weak');
  assert.equal(isMemory(at, 1, 20, null), true, 'with no cuts known, time alone');
});

test('the least worn memory first, then the newest, and never a cell already on a card or waiting', () => {
  const worn = new Uint16Array(AT.length);
  const now = 40;
  const a = pickFrame(AT, now, worn);
  assert.equal(AT[a] <= now - FRAMECARDS.pastS && AT[a + 1] > now - FRAMECARDS.pastS, true, 'the newest memory');
  worn[a] = 1;
  const b = pickFrame(AT, now, worn, new Set([a - 1]));
  assert.equal(b, a - 2, 'the next newest not busy');
});

test('the atlas loader refuses an atlas over 2048 px and a missing one, and a later load wins', async () => {
  const big = createFrameAtlas({ base: BASE, fetchImpl: async (u) => (u.endsWith('.json') ? { ok: true, json: async () => INDEX } : { ok: true, blob: async () => ({}) }),
    decode: async () => ({ width: 4096, height: 1024, close() {} }) });
  assert.equal(await big.load('1'), false); assert.equal(big.ready, false);
  const none = createFrameAtlas({ base: BASE, fetchImpl: async () => ({ ok: false, status: 404 }) });
  assert.equal(await none.load('2'), false); assert.match(none.why, /404/);
  const off = createFrameAtlas({ base: null });
  assert.equal(await off.load('3'), false); assert.equal(off.why, 'no route');
  let release = null;
  const slow = createFrameAtlas({ base: BASE, fetchImpl: async (u) => {
    if (u.includes('/5.')) await new Promise((r) => { release = r; });
    return u.endsWith('.json') ? { ok: true, json: async () => INDEX } : { ok: true, blob: async () => ({}) };
  }, decode: async () => ({ width: 1920, height: 1024, close() {} }) });
  const first = slow.load('5');
  const second = slow.load('6');
  release();
  assert.equal(await first, false);
  assert.equal(await second, true);
  assert.equal(slow.id, '6');
});

// ---- the pictures with frame cards ---------------------------------------------------------------------------------

test('with an atlas, about half the cards wear a frame of the video, each a memory, holding no Scrolller credit', async () => {
  const net = stubNet();
  setSearch('?framesbase=' + BASE);
  const media = pickerOf();
  const pics = createPictures({ THREE, media });
  const cut = cutOf();
  linkOf(THREE).cut = cut;
  cut.t = 60;
  await run(pics, 40);
  assert.ok(net.fetched.includes(BASE + '39326.json') && net.fetched.includes(BASE + '39326.jpg'), 'the atlas was read');
  assert.equal(pics.stats().frames.atlas, 'ready');
  let total = 0;
  const air = [];
  for (let k = 0; k < 80; k++) {
    cut.t += 0.25;
    pics.frame(); await wait(1);
    if (air.length < 6) { const l = pics.lend(); if (l) { total++; air.push(l.layer); } }
    if (air.length >= 4) pics.giveBack(air.shift());
  }
  const st = pics.stats();
  assert.ok(total >= 40, 'cards lent: ' + total);
  const share = st.frameLent / st.lent;
  assert.ok(share > 0.4 && share < 0.6, 'about half wear a frame: ' + share.toFixed(2));
  // the credit holds: one for each Scrolller layer not free, none for a frame layer
  const scHeld = [...media.holds.values()].reduce((a, b) => a + b, 0);
  assert.ok(scHeld <= PICS.layers - st.frames.readyNow - st.frames.airNow, 'no credit hold for a frame');
  // each frame drawn into a layer came from the atlas, a cell of 192 x 256
  const fromAtlas = drawn.filter((d) => d.img && d.img.atlas);
  assert.equal(fromAtlas.length, st.frameStaged);
  for (const d of fromAtlas) assert.deepEqual([d.a[2], d.a[3]], [192, 256]);
  pics.dispose();
  linkOf(THREE).cut = null;
  net.restore();
});

test('never a frame early in the video (nothing shown long enough ago), Scrolller cards as before', async () => {
  const net = stubNet();
  setSearch('?framesbase=' + BASE);
  const pics = createPictures({ THREE, media: pickerOf() });
  const cut = cutOf();
  linkOf(THREE).cut = cut;
  cut.t = AT[0] + FRAMECARDS.pastS - 0.5;
  await run(pics, 30);
  for (let k = 0; k < 6; k++) assert.ok(pics.lend(), 'a Scrolller card');
  assert.equal(pics.stats().frameLent, 0);
  assert.equal(pics.stats().frameStaged, 0);
  pics.dispose(); linkOf(THREE).cut = null; net.restore();
});

test('a seek back makes a waiting frame a spoiler: it is given back, never worn', async () => {
  const net = stubNet();
  setSearch('?framesbase=' + BASE + '&framecards=all');
  const pics = createPictures({ THREE, media: pickerOf() });
  const cut = cutOf();
  linkOf(THREE).cut = cut;
  cut.t = 80;
  await run(pics, 30);
  assert.equal(pics.stats().frames.readyNow, FRAMECARDS.readyAhead);
  cut.t = 5;   // the run starts again
  const l = pics.lend();
  assert.ok(l, 'a Scrolller card instead');
  assert.equal(pics.stats().frameLent, 0);
  assert.equal(pics.stats().frames.readyNow, 0, 'the spoilers were given back');
  pics.dispose(); linkOf(THREE).cut = null; net.restore();
});

test('a new video: the old video\'s waiting frames go, the new atlas is read', async () => {
  const net = stubNet();
  setSearch('?framesbase=' + BASE);
  const pics = createPictures({ THREE, media: pickerOf() });
  const cut = cutOf('39326');
  linkOf(THREE).cut = cut;
  cut.t = 80;
  await run(pics, 30);
  assert.ok(pics.stats().frames.readyNow > 0);
  cut.setTrack({ id: '103899' });
  pics.frame();
  assert.equal(pics.stats().frames.readyNow, 0, 'the old frames were given back at once');
  await run(pics, 20);
  assert.ok(net.fetched.includes(BASE + '103899.json'));
  assert.equal(pics.stats().frames.id, '103899');
  pics.dispose(); linkOf(THREE).cut = null; net.restore();
});

test('framecards=off and a video with no atlas: exactly the cards of before', async () => {
  for (const [q, atlas] of [['?framecards=off&framesbase=' + BASE, true], ['?framesbase=' + BASE, false]]) {
    const net = stubNet({ atlas });
    setSearch(q);
    const pics = createPictures({ THREE, media: pickerOf() });
    const cut = cutOf();
    linkOf(THREE).cut = cut;
    cut.t = 80;
    await run(pics, 30);
    for (let k = 0; k < 6; k++) assert.ok(pics.lend());
    const st = pics.stats();
    assert.equal(st.frameLent, 0, q);
    assert.equal(st.frameStaged, 0, q);
    if (q.includes('off')) assert.ok(!net.fetched.some((u) => u.startsWith(BASE)), 'nothing asked with the knob off');
    pics.dispose(); linkOf(THREE).cut = null; net.restore();
  }
});

test('one layer upload a frame at most, frames and Scrolller pictures taking turns', async () => {
  const net = stubNet();
  setSearch('?framesbase=' + BASE + '&framecards=all');
  const pics = createPictures({ THREE, media: pickerOf() });
  const cut = cutOf();
  linkOf(THREE).cut = cut;
  cut.t = 90;
  let prev = pics.stats().uploads;
  for (let k = 0; k < 60; k++) {
    pics.frame(); await wait(1);
    const u = pics.stats().uploads;
    assert.ok(u - prev <= 1, 'one upload a frame');
    prev = u;
    if (k % 5 === 4) { const l = pics.lend(); if (l) pics.giveBack(l.layer); }
  }
  const st = pics.stats();
  assert.ok(st.frameStaged > 0 && st.loaded > 0, 'both kinds were written');
  pics.dispose(); linkOf(THREE).cut = null; net.restore();
});
