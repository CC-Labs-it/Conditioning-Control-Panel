// Lane A, wave 2: video tiles that move without a decoder. The flipbook plan and atlas, when the one capture
// slot may start, which tile goes next, and a whole capture run against a fake clip (one seek, one frame per
// rendered frame at most, one upload, the canvas emptied after it, the slot given back, an early stop keeping
// its frames). Fake clips only: no address here is real.
import test from 'node:test';
import assert from 'node:assert/strict';
import { BOOK, atlasDims, flipPlan, captureRate, mayStart, rankBook, createFlipbooks } from '../feed/flipbook.js';

const DEG = Math.PI / 180;

test('the atlas keeps the clip aspect at 256 px on the long side and stays a few megabytes', () => {
  const wide = atlasDims(16 / 9);
  assert.deepEqual([wide.cw, wide.ch, wide.cols, wide.rows], [256, 144, 4, 4]);
  assert.equal(wide.W, 1024); assert.equal(wide.H, 576);
  assert.ok(wide.bytes <= 2.5 * 1048576, `${wide.bytes} bytes`);
  const tall = atlasDims(9 / 16);
  assert.deepEqual([tall.cw, tall.ch], [144, 256]);
  assert.equal(atlasDims(0).cw, 256, 'an unknown aspect falls back to wide');
  // the whole dome at the densest setting, every tile a clip: under 80 MB of GPU memory
  assert.ok(32 * wide.bytes < 80 * 1048576);
});

test('a plan spans a few seconds of the cut the feed dealt and plays back at the clip speed', () => {
  const p = flipPlan(30, 12, 8);
  assert.equal(p.frames, BOOK.frames);
  assert.equal(p.start, 12);
  assert.ok(Math.abs(p.span - BOOK.spanS) < 1e-9);
  assert.equal(p.times.length, BOOK.frames);
  assert.ok(p.times.every((t, k) => k === 0 || t > p.times[k - 1]), 'marks rise');
  assert.ok(p.times.at(-1) < 12 + p.span);
  assert.ok(Math.abs(p.fps - BOOK.frames / p.span) < 1e-9);
  const short = flipPlan(1.4, 0.4, 0);
  assert.ok(short.start + short.span <= 1.4 - 0.1, 'a short clip is never read past its end');
  const cut = flipPlan(20, 5, 1.5);
  assert.ok(Math.abs(cut.span - 1.5) < 1e-9, 'never longer than the cut');
  assert.ok(flipPlan(NaN, 0, 0).span > 0);
});

test('the capture plays a little faster than real time, within bounds', () => {
  assert.equal(captureRate(0.2, 1 / 90), BOOK.maxRate);
  assert.equal(captureRate(0.2, 0.2), BOOK.minRate);
  const r = captureRate(0.2, 1 / 20);
  assert.ok(r > BOOK.minRate && r < BOOK.maxRate);
});

test('the capture never takes a slot the live tiles want, and stands aside for a poster', () => {
  assert.equal(mayStart({ used: 2, max: 3 }), true, 'two live, one spare');
  assert.equal(mayStart({ used: 3, max: 3 }), false);
  assert.equal(mayStart({ used: 1, max: 3, liveShort: 1 }), true);
  assert.equal(mayStart({ used: 1, max: 3, liveShort: 2 }), false, 'both free slots are wanted live');
  assert.equal(mayStart({ used: 0, max: 3, postersWaiting: 1 }), false);
});

test('the tiles nearest the gaze get their books first, live tiles after the still ones in view, the rest last', () => {
  const c = (i, deg, live = false) => ({ i, angle: deg * DEG, live });
  assert.equal(rankBook([c(0, 40), c(1, 10), c(2, 90)]), 1);
  assert.equal(rankBook([c(0, 10, true), c(1, 45)]), 1, 'a live tile already moves');
  assert.equal(rankBook([c(0, 10, true), c(1, 120)]), 0, 'but before anything out of view');
  assert.equal(rankBook([c(0, 120), c(1, 70)]), 1);
  assert.equal(rankBook([]), -1);
});

// ---- a whole capture run against fakes -------------------------------------------------------------------
function fakes({ duration = 20, fpsClock = 30 } = {}) {
  const uploads = [];
  const draws = [];
  let reserved = 0, freed = 0;
  const videos = [];
  class FakeVideo {
    constructor(url) {
      this.url = url; this.listeners = {}; this.currentTime = 0; this.duration = duration; this.videoWidth = 1280; this.videoHeight = 720;
      this._raw = this; this.readyState = 0; this.seeking = false; this.paused = true; this.ended = false; this.playbackRate = 1; this.seeks = 0; this.unloaded = false;
      videos.push(this);
      setTimeout(() => { this.readyState = 2; this.emit('loadedmetadata'); }, 1);
    }
    addEventListener(ev, fn) { (this.listeners[ev] ||= []).push(fn); }
    emit(ev) { const l = this.listeners[ev] || []; this.listeners[ev] = []; for (const f of l) f(); }
    play() { this.paused = false; return Promise.resolve(); }
    advance(dt) { const r = this._raw; if (!r.paused && !r.ended) { r.currentTime += dt * r.playbackRate; if (r.currentTime >= r.duration) { r.currentTime = r.duration; r.ended = true; } } }
  }
  // seeks: setting currentTime while seeking-capable fires 'seeked' shortly after
  const proxy = (v) => new Proxy(v, {
    set(t, k, val) {
      if (k === 'currentTime' && t.readyState >= 1 && t.listeners.seeked) { t.currentTime = val; t.seeks++; t.seeking = true; setTimeout(() => { t.seeking = false; t.emit('seeked'); }, 1); return true; }
      t[k] = val; return true;
    },
  });
  const canvases = [];
  globalThis.document = {
    createElement() {
      const c = { width: 0, height: 0, getContext: () => ({ drawImage: (v, x, y, w, h) => draws.push({ t: v.currentTime, x, y, w, h }) }) };
      canvases.push(c);
      return c;
    },
  };
  const THREE = {
    SRGBColorSpace: 'srgb', LinearFilter: 1006,
    CanvasTexture: class { constructor(c) { this.image = c; this.disposed = false; } dispose() { this.disposed = true; } },
  };
  const media = {
    gate: { reserve: () => { reserved++; return { free() { freed++; } }; } },
    makeVideo: (url) => proxy(new FakeVideo(url)),
    unload: (v) => { v.unloaded = true; v.paused = true; },
    startOf: (s, d) => Math.max(0, Math.min(d - 0.3, s)),
    uploadNow: (tex) => { uploads.push({ w: tex.image.width, h: tex.image.height }); return true; },
  };
  return { THREE, media, uploads, draws, videos, canvases, slots: () => ({ reserved, freed }) };
}
const tick = () => new Promise((r) => setTimeout(r, 3));

test('a capture run: one seek, one frame per rendered frame at most, one upload, the canvas emptied, the slot back', async () => {
  const f = fakes();
  let clock = 0;
  const books = createFlipbooks({ THREE: f.THREE, media: f.media, now: () => clock });
  let got = null;
  const job = books.start({ item: { url: '/__media/fake.mp4' }, startSec: 6, lenSec: 8, onDone: (b) => { got = b; } });
  assert.ok(job && books.busy);
  await tick(); await tick();
  const v = f.videos[0];
  let frames = 0, drawsBefore = 0, worstPerFrame = 0;
  while (books.busy && frames < 2000) {
    const dt = 1 / 72;
    clock += dt;
    v.advance(dt);
    drawsBefore = f.draws.length;
    books.frame(dt);
    worstPerFrame = Math.max(worstPerFrame, f.draws.length - drawsBefore);
    frames++;
    if (frames % 10 === 0) await tick();
  }
  assert.ok(got, 'the book arrived');
  assert.equal(v.seeks, 1, 'one seek per clip');
  assert.equal(worstPerFrame, 1, 'never more than one frame drawn per rendered frame');
  assert.equal(f.draws.length, BOOK.frames);
  assert.ok(f.draws[0].t >= 6 && f.draws.at(-1).t < 6 + BOOK.spanS + 0.2, 'frames come from the cut');
  assert.equal(f.uploads.length, 1, 'one upload');
  assert.deepEqual(f.uploads[0], { w: 1024, h: 576 });
  assert.equal(got.tex.image.width, 1, 'the CPU copy is gone once it is in the GPU');
  assert.deepEqual(got.look.book.slice(0, 3), [4, 4, BOOK.frames]);
  assert.ok(Math.abs(got.look.book[3] - BOOK.frames / BOOK.spanS) < 1e-6, 'it loops at the clip speed');
  assert.equal(v.unloaded, true);
  assert.deepEqual(f.slots(), { reserved: 1, freed: 1 });
  assert.ok(books.counters.liveBytes > 0);
  got.dispose();
  assert.equal(books.counters.liveBytes, 0, 'freed when the tile is dealt away');
  assert.equal(got.tex.disposed, true);
});

test('a capture asked to give way keeps its frames when it has enough, and drops them when not', async () => {
  for (const [drawn, kept] of [[8, true], [3, false]]) {
    const f = fakes();
    let clock = 0;
    const books = createFlipbooks({ THREE: f.THREE, media: f.media, now: () => clock });
    let got = null, failed = false;
    books.start({ item: { url: '/__media/fake.mp4' }, startSec: 2, lenSec: 8, onDone: (b) => { got = b; }, onFail: () => { failed = true; } });
    await tick(); await tick();
    const v = f.videos[0];
    while (f.draws.length < drawn) { clock += 1 / 72; v.advance(1 / 72); books.frame(1 / 72); }
    books.yieldPartial();
    assert.equal(books.busy, false);
    assert.deepEqual(f.slots(), { reserved: 1, freed: 1 }, 'the slot is back at once');
    if (kept) { assert.ok(got); assert.equal(got.frames, drawn); assert.equal(got.look.book[2], drawn); }
    else { assert.equal(got, null); assert.equal(f.uploads.length, 0); }
    assert.equal(failed, false, 'giving way is not a failure');
  }
});

test('an aborted capture keeps nothing and gives its slot back', async () => {
  const f = fakes();
  const books = createFlipbooks({ THREE: f.THREE, media: f.media, now: () => 0 });
  let got = null;
  books.start({ item: { url: '/__media/fake.mp4' }, onDone: (b) => { got = b; } });
  await tick();
  books.abort();
  assert.equal(got, null);
  assert.equal(books.busy, false);
  assert.deepEqual(f.slots(), { reserved: 1, freed: 1 });
  assert.equal(books.start({ item: null }), null);
});

test('rankBook reads only the first count candidates of a pooled list', () => {
  const pool = [{ i: 4, angle: 0.5, live: false }, { i: 7, angle: 0.1, live: false }, { i: 9, angle: 0.01, live: false }];
  assert.equal(rankBook(pool, 1, 2), 7, 'the third entry is a stale one from an earlier frame');
  assert.equal(rankBook(pool, 1), 9);
  assert.equal(pool.length, 3, 'the pool keeps its length');
});
