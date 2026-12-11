/* ============================================================================
 * dome/feed/flipbook.js - video tiles that move without holding a decoder
 * (lane A, wave 2, item 1).
 *
 * The owner: "everything is kind of still - the images on the dome should all
 * be animated imo, at least those in our field of view". The headset can keep
 * only about three clips decoding at once, so a video tile that is not live
 * wears a FLIPBOOK: an atlas of BOOK.frames frames of its own cut, taken across
 * about BOOK.spanS seconds of the clip, which the tile shader plays as a loop at
 * the clip's own speed with a cross-blend between neighbouring frames
 * (shell/tileMaterial.js picture()).
 *
 * Capture goes through ONE decoder slot, one clip after the other, the tiles
 * nearest the gaze first (the dealer chooses; rankBook() is its rule). A job
 * seeks once to the cut's start and then PLAYS the muted clip a little faster
 * than real time, drawing one frame into the atlas each time the clip's clock
 * passes the next mark, at most one frame per rendered frame, so there is one
 * seek per clip and no stream of seeks. The atlas is uploaded once, in one go,
 * at a frame boundary, and its canvas is then emptied: the frames live in GPU
 * memory only, are freed when the tile is dealt away, and for a Scrolller clip
 * that is the whole of their life (nothing is written anywhere). A job that has
 * to give its slot up early (the watched tile wants to go live) keeps what it
 * has when that is at least BOOK.minFrames.
 *
 * The pure rules (the plan, the atlas size, the capture rate, when a job may
 * start, which tile goes next) are exported for the node tests.
 *
 * Wave 4, grain. A wave 3 book was 256 px on the clip's long side, stretched
 * over a tile about fifty degrees wide, and its cover fit then threw away the
 * part of every frame the tile never shows: about three texels a degree where
 * the headset draws about fourteen pixels. A job may now be given its tile's
 * window (`pa`, the patch's aspect, and `crop`, the picture inside any bars):
 * only the part of the frame the tile shows is drawn, into cells sized by
 * cellFor() from the texels the tile's degrees need, capped so one book never
 * holds more than BOOK.cellAreaMax pixels a frame. A small tile gets a small
 * book, so the books of a dense dome hold about what the old ones did.
 * ==========================================================================*/

export const BOOK = Object.freeze({
  frames: 16, cols: 4,
  cellMax: 256,          // the long side of one frame, px
  spanS: 3.2,            // seconds of the clip a book covers
  minFrames: 6,          // a job stopped early keeps its frames from here on
  maxRate: 2, minRate: 0.5,
  jobTimeoutS: 14,
  viewHalfDeg: 55,       // a tile whose centre is this near the gaze counts as in view
  // wave 4: a windowed book's cells
  texPerDeg: 6,          // texels a degree of the tile (the headset draws about 14 eye-buffer pixels a degree)
  cellAreaMax: 40000,    // pixels in one cell at most (16 frames: 2.56 MB a book)
  cellMin: 96,           // never a cell side under this
});
const DEG = Math.PI / 180;

/** Wave 4: the cell for a tile drawn over wDeg x hDeg (the window's aspect is the tile's): BOOK.texPerDeg texels a
 *  degree, scaled down to BOOK.cellAreaMax pixels at most. -> { cw, ch, bytes } (bytes of a 16-frame book). Pure. */
export function cellFor(wDeg, hDeg, { texPerDeg = BOOK.texPerDeg, areaMax = BOOK.cellAreaMax, min = BOOK.cellMin, frames = BOOK.frames } = {}) {
  let cw = Math.max(1, wDeg) * texPerDeg, ch = Math.max(1, hDeg) * texPerDeg;
  const k = Math.min(1, Math.sqrt(areaMax / (cw * ch)));
  cw = Math.max(min, Math.round(cw * k)); ch = Math.max(min, Math.round(ch * k));
  return { cw, ch, bytes: cw * ch * frames * 4 };
}

/** Wave 4: the part of a srcW x srcH frame a tile of aspect pa shows under its cover fit, inside the picture's bars
 *  (crop [u0, v0, du, dv] in uv with v up, or null): { sx, sy, sw, sh } in pixels, top-left origin. Pure. */
export function windowOf(srcW, srcH, pa, crop = null) {
  let x0 = 0, y0 = 0, w = srcW, h = srcH;
  if (crop) { x0 = crop[0] * srcW; w = crop[2] * srcW; h = crop[3] * srcH; y0 = (1 - crop[1] - crop[3]) * srcH; }
  if (!(pa > 0) || !(w > 0) || !(h > 0)) return { sx: x0, sy: y0, sw: w, sh: h };
  const ia = w / h;
  if (ia > pa) { const ww = h * pa; x0 += (w - ww) / 2; w = ww; }
  else { const hh = w / pa; y0 += (h - hh) / 2; h = hh; }
  return { sx: x0, sy: y0, sw: w, sh: h };
}

/** Atlas layout for a clip of aspect w/h: cells keep the clip's aspect, long side BOOK.cellMax. */
export function atlasDims(aspect, frames = BOOK.frames, cols = BOOK.cols, cellMax = BOOK.cellMax) {
  const a = aspect > 0 ? aspect : 16 / 9;
  const cw = Math.max(16, Math.round(a >= 1 ? cellMax : cellMax * a));
  const ch = Math.max(16, Math.round(a >= 1 ? cellMax / a : cellMax));
  const rows = Math.ceil(frames / cols);
  return { cols, rows, cw, ch, W: cw * cols, H: ch * rows, bytes: cw * cols * ch * rows * 4 };
}

/**
 * The capture plan for a clip of durationSec whose cut starts at startSec (already placed, past any black
 * first frame) and runs lenSec: the frame marks on the clip's clock and the playback speed of the loop.
 * -> { start, span, step, times: number[], fps, frames }
 */
export function flipPlan(durationSec, startSec, lenSec, { frames = BOOK.frames, spanS = BOOK.spanS } = {}) {
  const d = durationSec > 0 && isFinite(durationSec) ? durationSec : spanS + 0.5;
  const start = Math.max(0, Math.min(d - 0.3, startSec || 0));
  let span = Math.min(spanS, lenSec > 0 ? lenSec : spanS, Math.max(0.3, d - start - 0.12));
  if (!(span > 0)) span = 0.3;
  const step = span / frames;
  const times = [];
  for (let k = 0; k < frames; k++) times.push(start + k * step);
  return { start, span, step, times, fps: frames / span, frames };
}

/** How fast to play the clip while capturing: a frame mark every ~2.2 rendered frames, within the bounds. */
export function captureRate(stepSec, frameDt) {
  const dt = frameDt > 0 ? frameDt : 1 / 72;
  const r = stepSec / (2.2 * dt);
  return Math.max(BOOK.minRate, Math.min(BOOK.maxRate, r));
}

/** May the capture job start now? Never on a slot the live tiles want. While posters wait for a decoder, only on
 *  the book's turn (wave 5, bookTurn: a poster has had a decoder since the last book that started while posters
 *  waited), so books and posters take turns and tiles in view come alive without starving the posters (wave 4
 *  stood aside for every waiting poster: on the headset at 56 tiles, 15 books in several minutes). */
export function mayStart({ used, max, liveShort = 0, postersWaiting = 0, bookTurn = false }) {
  return (postersWaiting <= 0 || bookTurn) && used + 1 + Math.max(0, liveShort) <= max;
}

/**
 * Which tile gets the next flipbook: candidates [{ i, angle, live }] (angle = radians from the gaze to the
 * tile's centre). In view and not live first, nearest first; then in view and live (it needs a book only to fall
 * back on); then the rest, nearest first. Returns the chosen i or -1.
 */
export function rankBook(cands, viewHalf = BOOK.viewHalfDeg * DEG, count = cands.length) {
  let best = -1, bestKey = Infinity;
  for (let n = 0; n < count; n++) {
    const c = cands[n];
    const inView = c.angle <= viewHalf;
    const tier = inView ? (c.live ? 1 : 0) : 2;
    const key = tier * 10 + c.angle;
    if (key < bestKey) { bestKey = key; best = c.i; }
  }
  return best;
}

const HAVE_CURRENT_DATA = 2;

/**
 * createFlipbooks({ THREE, media })
 *   media: the dome's media object (gate, makeVideo, unload, uploadNow, stats).
 * -> { busy, job, start({ item, startSec, lenSec, aspect, key, onDone, onFail }), abort(), yieldPartial(), frame(dt), counters }
 * onDone(book) gets { tex, look: { book: [cols, rows, frames, fps] }, aspect, bytes, frames, dispose() }.
 */
export function createFlipbooks({ THREE, media, now = () => performance.now() / 1000 }) {
  const counters = { started: 0, done: 0, partial: 0, failed: 0, aborted: 0, frames: 0, liveBytes: 0, peakBytes: 0, lastMs: 0 };
  let job = null;
  let avgDt = 1 / 72;

  function cleanup(j) {
    if (j.video) { media.unload(j.video); j.video = null; }
    if (j.token) { j.token.free(); j.token = null; }
  }

  function fail(j, why) {
    if (job !== j) return;
    job = null;
    cleanup(j);
    if (j.canvas) { j.canvas.width = j.canvas.height = 1; j.canvas = null; }
    if (why === 'abort') counters.aborted++; else counters.failed++;
    if (j.onFail && why !== 'abort') { try { j.onFail(why); } catch (e) { /* ignore */ } }
  }

  function finish(j) {
    if (job !== j) return;
    job = null;
    cleanup(j);
    const k = j.k;
    if (k < BOOK.minFrames) { if (j.canvas) { j.canvas.width = j.canvas.height = 1; } counters.failed++; if (j.onFail) j.onFail('short'); return; }
    const tex = new THREE.CanvasTexture(j.canvas);
    tex.colorSpace = THREE.SRGBColorSpace;
    tex.generateMipmaps = false;
    tex.minFilter = THREE.LinearFilter;
    tex.magFilter = THREE.LinearFilter;
    // wave 6 (lane FRAMES): the atlas goes up through the media's upload queue (feed/uploads.js), in a frame of its
    // own when it is the biggest thing waiting, never beside a page of pictures; without a queue, at once as before
    const q = media.uploads;
    if (q && typeof q.ready === 'function') q.ready(tex, () => land(j, k, tex, q.isUploaded(tex) || media.uploadNow(tex)));
    else land(j, k, tex, media.uploadNow(tex));
  }

  function land(j, k, tex, ok) {
    const canvas = j.canvas;
    j.canvas = null;
    if (ok) { canvas.width = canvas.height = 1; }   // in the GPU now: the CPU copy goes
    const span = j.plan.step * k;
    const bytes = j.dims.bytes;
    counters.liveBytes += bytes;
    if (counters.liveBytes > counters.peakBytes) counters.peakBytes = counters.liveBytes;
    if (k < j.plan.frames) counters.partial++; else counters.done++;
    counters.lastMs = Math.round((now() - j.t0) * 1000);
    let freed = false;
    const book = {
      tex, aspect: j.aspect, bytes, frames: k,
      // wave 4: a windowed book holds only its tile's window, whose aspect is the one to fit it by
      windowed: !!j.win, cell: [j.dims.cw, j.dims.ch], fitAspect: j.win ? j.win.sw / Math.max(1e-6, j.win.sh) : j.aspect,
      look: { book: [j.dims.cols, j.dims.rows, k, k / Math.max(0.1, span)] },
      dispose() { if (freed) return; freed = true; counters.liveBytes -= bytes; tex.dispose(); if (!ok) { canvas.width = canvas.height = 1; } },
    };
    if (j.onDone) { try { j.onDone(book); } catch (e) { book.dispose(); } } else book.dispose();
  }

  /** tile (wave 4, optional): { pa, wDeg, hDeg, crop } of the tile the book is for: only its window is taken. */
  function start({ item, startSec = 0, lenSec = 0, aspect = 16 / 9, key = null, onDone = null, onFail = null, tile = null }) {
    if (job || !item) return null;
    const token = media.gate.reserve(false);
    if (!token) return null;
    const j = { item, key, onDone, onFail, token, video: null, canvas: null, ctx: null, plan: null, dims: null, aspect,
      k: 0, phase: 'meta', t0: now(), win: null, tile };
    job = j;
    counters.started++;
    const v = media.makeVideo(item.url);
    v.loop = false;
    j.video = v;
    v.addEventListener('loadedmetadata', () => {
      if (job !== j) return;
      const d = v.duration;
      const w = v.videoWidth || 16, h = v.videoHeight || 9;
      j.aspect = w / h;
      j.plan = flipPlan(d, media.startOf(startSec, d), lenSec);
      if (tile && tile.pa > 0) {
        // wave 4: the tile's own window of the frame, into cells sized for the tile
        j.win = windowOf(w, h, tile.pa, tile.crop || null);
        const c = cellFor(tile.wDeg, tile.hDeg, { frames: j.plan.frames });
        const rows = Math.ceil(j.plan.frames / BOOK.cols);
        j.dims = { cols: BOOK.cols, rows, cw: c.cw, ch: c.ch, W: c.cw * BOOK.cols, H: c.ch * rows, bytes: c.cw * BOOK.cols * c.ch * rows * 4 };
      } else j.dims = atlasDims(j.aspect, j.plan.frames);
      const c = document.createElement('canvas');
      c.width = j.dims.W; c.height = j.dims.H;
      j.canvas = c;
      j.ctx = c.getContext('2d', { alpha: false });
      if (!j.ctx) { fail(j, 'canvas'); return; }
      j.phase = 'seek';
      if (j.plan.start > 0.01) { try { v.currentTime = j.plan.start; } catch (e) { fail(j, 'seek'); } }
      else j.phase = 'play';
    }, { once: true });
    v.addEventListener('seeked', () => { if (job === j && j.phase === 'seek') j.phase = 'play'; }, { once: true });
    v.addEventListener('error', () => fail(j, 'error'), { once: true });
    return j;
  }

  /** Once a frame: at most one frame drawn into the atlas, the job finished or timed out. */
  function frame(dt) {
    if (dt > 0) avgDt += (Math.min(0.2, dt) - avgDt) * 0.1;
    const j = job;
    if (!j) return;
    if (now() - j.t0 > BOOK.jobTimeoutS) { if (j.k >= BOOK.minFrames) finish(j); else fail(j, 'timeout'); return; }
    const v = j.video;
    if (!v || j.phase === 'meta' || j.phase === 'seek') return;
    if (j.phase === 'play') {
      j.phase = 'run';
      v.playbackRate = captureRate(j.plan.step, avgDt);
      const p = v.play(); if (p && p.catch) p.catch(() => {});
      return;
    }
    v.playbackRate = captureRate(j.plan.step, avgDt);
    if (v.seeking || !(v.readyState >= HAVE_CURRENT_DATA)) return;
    const t = v.currentTime;
    if (t + 1e-3 >= j.plan.times[j.k]) {
      const col = j.k % j.dims.cols, row = Math.floor(j.k / j.dims.cols);
      try {
        if (j.win) j.ctx.drawImage(v, j.win.sx, j.win.sy, j.win.sw, j.win.sh, col * j.dims.cw, row * j.dims.ch, j.dims.cw, j.dims.ch);
        else j.ctx.drawImage(v, col * j.dims.cw, row * j.dims.ch, j.dims.cw, j.dims.ch);
      } catch (e) { fail(j, 'draw'); return; }
      j.k++;
      counters.frames++;
      if (j.k >= j.plan.frames) { finish(j); return; }
    }
    if (v.ended || (v.paused && t > j.plan.start + 0.05 && j.k > 0)) {
      if (j.k >= BOOK.minFrames) finish(j); else fail(j, 'ended');
    }
  }

  return {
    get busy() { return !!job; },
    get job() { return job; },
    counters,
    start,
    frame,
    /** Drop the job (its tile was dealt away): nothing is kept. */
    abort() { if (job) fail(job, 'abort'); },
    /** Give the slot up now (the watched tile wants to go live), keeping the frames if there are enough. */
    yieldPartial() {
      const j = job;
      if (!j) return;
      if (j.k >= BOOK.minFrames) finish(j); else fail(j, 'abort');
    },
  };
}
