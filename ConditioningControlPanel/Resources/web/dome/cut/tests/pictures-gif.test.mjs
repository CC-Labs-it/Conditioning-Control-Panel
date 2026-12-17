// node --test dome/cut/tests/pictures-gif.test.mjs   lane GIFDOORS (owner go 2026-12-11, "stills from gifs on the cards"):
// a card wears a GIF's first frame, decoded once into its layer as a still is, and no picture rides two cards in the
// air while another is to be had (a round through the pool before a picture comes again). play/pictures.js for real,
// the network and the decoder stubbed, a picker that keeps feed/media.js's contract (kind list, avoid, credit holds).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { registerHooks } from 'node:module';

const webRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
registerHooks({ resolve(spec, ctx, next) { return spec.startsWith('/dtrh/') ? { url: pathToFileURL(path.join(webRoot, spec)).href, shortCircuit: true } : next(spec, ctx); } });
class Ctx2D { getImageData(x, y, w, h) { return { data: new Uint8ClampedArray(w * h * 4) }; } }
for (const m of ['clearRect', 'fillRect', 'drawImage', 'save', 'restore']) Ctx2D.prototype[m] = function () {};
globalThis.OffscreenCanvas = class { constructor(w, h) { this.width = w; this.height = h; } getContext() { return new Ctx2D(); } };

const THREE = await import('../../../dtrh/vendor/three/three.module.min.js');
const { createPictures, PICS } = await import('../play/pictures.js');

const wait = (ms = 0) => new Promise((r) => setTimeout(r, ms));

// a library like the owner's: one still, seven GIFs, seven videos (stand-ins)
const ownLike = () => [
  { id: 'own/s0', kind: 'still', url: '/__media/s0.webp' },
  ...Array.from({ length: 7 }, (_, i) => ({ id: 'own/g' + i, kind: 'gif', url: `/__media/g${i}.gif` })),
  ...Array.from({ length: 7 }, (_, i) => ({ id: 'own/v' + i, kind: 'video', url: `/__media/v${i}.mp4` })),
];
/** feed/media.js's pick contract: kind (a name or a list), avoid (a Set of ids), a credit hold until release(id). */
function pickerOf(items) {
  const holds = new Map();
  return {
    items, holds, asks: [],
    async pick({ kind = 'any', count = 1, avoid = null } = {}) {
      this.asks.push(Array.isArray(kind) ? kind.join('+') : kind);
      let list = kind === 'any' ? items : items.filter((it) => (Array.isArray(kind) ? kind.includes(it.kind) : it.kind === kind));
      if (avoid && avoid.size) list = list.filter((it) => !avoid.has(it.id));
      const out = [];
      for (let k = 0; k < count && list.length; k++) out.push(list[Math.floor(Math.random() * list.length)]);
      for (const it of out) holds.set(it.id, (holds.get(it.id) || 0) + 1);
      return out.map((it) => ({ id: it.id, kind: it.kind, url: it.url, posterUrl: it.url, remote: false }));
    },
    release(id) { const n = (holds.get(id) || 0) - 1; if (n <= 0) holds.delete(id); else holds.set(id, n); },
  };
}
function stubNet() {
  const saved = { fetch: globalThis.fetch, cib: globalThis.createImageBitmap };
  const fetched = [], decodes = [];
  globalThis.fetch = async (url) => { fetched.push(url); return { ok: true, blob: async () => ({ url }) }; };
  globalThis.createImageBitmap = async (src, ...rest) => { decodes.push(src && src.url ? src.url : 'crop'); return { width: 576, height: 768, close() {} }; };
  return { fetched, decodes, restore() { globalThis.fetch = saved.fetch; globalThis.createImageBitmap = saved.cib; } };
}
async function fill(pics, n = 40) { for (let k = 0; k < n; k++) { pics.frame(); await wait(1); } }

test('a card takes GIFs as well as stills: a GIF\'s first frame decoded once into its layer, as a still, no video ever', async () => {
  const net = stubNet();
  const media = pickerOf(ownLike());
  const pics = createPictures({ THREE, media });
  await fill(pics);
  const st = pics.stats();
  assert.ok(media.asks.every((k) => k === 'still+gif'), 'asked for stills and GIFs');
  assert.ok(st.gifFrames >= 1, 'GIF frames on the cards: ' + st.gifFrames);
  assert.ok(net.fetched.every((u) => !u.endsWith('.mp4')), 'never a video');
  // each load is one fetch and one decode of the file (and one crop): no frame of a GIF is decoded or uploaded after that
  assert.equal(net.fetched.length, st.loaded + st.failed);
  assert.equal(net.decodes.filter((u) => u !== 'crop').length, st.loaded, 'one decode of each file');
  assert.equal(st.uploads, st.loaded - st.staged, 'one layer upload a picture');
  const uploads0 = st.uploads;
  for (let k = 0; k < 30; k++) pics.frame();
  assert.equal(pics.stats().uploads, uploads0, 'nothing plays: no upload once the layers are written');
  pics.dispose();
  net.restore();
});

test('no picture on two cards in the air while another is to be had, and a round through the pool before one comes again', async () => {
  const net = stubNet();
  const media = pickerOf(ownLike());   // eight pictures (one still, seven GIFs)
  const pics = createPictures({ THREE, media });
  await fill(pics);
  assert.equal(new Set(net.fetched).size, net.fetched.length, 'the deck ready ahead holds no picture twice');
  // a run of cards: up to six in the air, given back at random, the deck refilling as it goes
  const air = [];
  let worst = 0;
  for (let step = 0; step < 400; step++) {
    if (air.length < 6 && Math.random() < 0.6) { const l = pics.lend(); if (l) air.push(l.layer); }
    if (air.length && Math.random() < 0.35) pics.giveBack(air.splice(Math.floor(Math.random() * air.length), 1)[0]);
    pics.frame();
    if (step % 5 === 0) await wait(1);
    const s = pics.stats();
    worst = Math.max(worst, s.airNow - s.airDistinct);
  }
  // the first eight loads were the eight pictures, once each
  assert.ok(net.fetched.length >= 16);
  assert.equal(new Set(net.fetched.slice(0, 8)).size, 8, 'a round through all eight before a repeat');
  assert.equal(worst, 0, 'never the same picture on two cards in the air (eight pictures, at most six cards)');
  assert.ok(pics.stats().rounds >= 1, 'went round the pool more than once');
  for (const l of air) pics.giveBack(l);
  pics.dispose();
  await wait(10);   // a load still on its way lets its hold go when it lands
  assert.equal(media.holds.size, 0, 'every hold let go');
  net.restore();
});

test('with one picture it is as before: the cards all wear it', async () => {
  const net = stubNet();
  const media = pickerOf(ownLike().slice(0, 1));
  const pics = createPictures({ THREE, media });
  await fill(pics);
  const a = pics.lend(), b = pics.lend();
  assert.ok(a && b, 'cards dealt');
  assert.ok(pics.stats().lentTwice >= 1 || pics.stats().airDistinct === 1);
  assert.equal(pics.stats().airDistinct, 1);
  pics.giveBack(a.layer); pics.giveBack(b.layer);
  pics.dispose();
  net.restore();
});

test('a lent card prefers a ready picture no card in the air wears', async () => {
  const net = stubNet();
  const media = pickerOf(ownLike().slice(0, 3));   // three pictures for 18 layers: the layers must repeat
  const pics = createPictures({ THREE, media });
  await fill(pics);
  assert.ok(pics.stats().ready >= PICS.keepReady - 1, 'the deck is ready');
  const lent = [pics.lend(), pics.lend(), pics.lend()];
  assert.equal(pics.stats().airDistinct, 3, 'three cards, three pictures');
  for (const l of lent) pics.giveBack(l.layer);
  pics.dispose();
  net.restore();
});

test('a small pool that grows (the Scrolller pool filling, own pictures arriving late) brings its new pictures to the cards', async () => {
  const net = stubNet();
  const lib = ownLike();
  const media = pickerOf(lib.slice(0, 3));
  const pics = createPictures({ THREE, media });
  await fill(pics);
  const run = async (n) => {
    const air = [];
    for (let step = 0; step < n; step++) {
      if (air.length < 3) { const l = pics.lend(); if (l) air.push(l.layer); }
      if (air.length && step % 3 === 0) pics.giveBack(air.shift());
      pics.frame();
      if (step % 4 === 0) await wait(1);
    }
    for (const l of air) pics.giveBack(l);
  };
  await run(60);
  assert.ok(pics.stats().lent >= 20 && pics.stats().empty === 0, 'a pool of three deals every card');
  const before = new Set(net.fetched);
  lib.slice(3, 8).forEach((it) => media.items.push(it));
  await run(120);
  const after = new Set(net.fetched);
  assert.ok(after.size >= before.size + 4, 'the new pictures were loaded: ' + before.size + ' -> ' + after.size);
  pics.dispose();
  net.restore();
});
