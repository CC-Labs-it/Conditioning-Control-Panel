/* ============================================================================
 * dome/core/frames.js - the dome's frame clock and its frame meter (wave 6,
 * lane FRAMES).
 *
 * The owner saw tearing in the headset "especially when things move". Two
 * things live here:
 *
 * stepOf(core, time, wallDt, presenting) is the delta the whole dome steps by.
 * While a session presents it is the kit session's frame clock
 * (engine/xr/session.js core.frameDelta): the difference between this XR frame's
 * time and the last one's, which is the display's own clock. Until wave 6 the
 * dome stepped by THREE.Clock's getDelta, read when the callback happened to
 * run, so a callback that started a few milliseconds late moved the turn, the
 * tiles and the air by more than the frame it showed and the next one by less:
 * uneven steps on a steady display, seen as judder and doubling on anything
 * that moves. Calling frameDelta also starts the kit's frame clock, so xr.now()
 * follows the same display times (the air's effects animate on it). The clamp
 * stays 0.05 s.
 *
 * createFrameMeter() is the instrument the director reads on the real headset
 * through window.__dome.frames(): numbers only, no request and no storage.
 * Each frame the loop calls begin(time, presenting) first and end() after
 * render(); the WebGL wrap (instrumentGl) books every texture upload (level 0
 * of texImage2D, texSubImage2D, texImage3D, texSubImage3D, with its texels),
 * every generateMipmap and every linkProgram (a shader program compiled) into
 * the frame they happen in, or the next frame when they happen between frames.
 * read({ hz }) answers over the last FRAMES.windowS seconds:
 *
 *   frames: { total, window, seconds }   frames since the meter started, in the window, the window's length
 *   hz, lateMs                           the rate the lateness is timed against and its threshold (1.5 periods)
 *   late, lateShare                      frames in the window whose period passed lateMs, and their share (0..1)
 *   periodMs: { p50, p95, worst }        the time between this frame's display time and the last one's
 *   cpuMs: { p50, p95, worst }           main-thread time from the loop's start to the end of render()
 *   uploads: { n, mpx, mips, worstN, worstMpx }   texture uploads in the window, megatexels, mipmap builds,
 *                                        and the most uploads and texels any one frame carried
 *   compiles                             programs linked in the window (0 after the first seconds is right)
 *   worst: { periodMs, cpuMs, uploads, mpx, compiles, agoS }   the slowest frame of the window and what it carried
 *   totals: { uploads, mpx, mips, compiles, late }             since the meter started
 *
 * Cost per frame: two clock reads and a few array writes; the sort runs only
 * when someone calls read(). The wrap adds one counter call per upload.
 * Pure but for the injected clock: node tests drive it with a fake one.
 * ==========================================================================*/

export const FRAMES = Object.freeze({ windowS: 10, ring: 2048, lateK: 1.5 });
/** Lane TEAR: the upper edges (ms) of the bins a tagged frame's period and CPU time are counted in; one more bin holds
 *  the rest. At 72 Hz a frame on time lands in 12 to 16, one missed refresh in 21 to 30, two in 30 to 45. */
export const PERIOD_BINS = Object.freeze([10, 12, 16, 21, 30, 45, 70, 120]);
export const CPU_BINS = Object.freeze([4, 8, 11, 14, 21, 30, 45]);
/** An upload of a megapixel or more is a whole panel's canvas (the pictures of the dome are smaller): counted apart (big),
 *  with the worst CPU time of a frame that carried one (bigCpu). */
export const BIG_UPLOAD_PX = 1e6;
export function binOf(edges, ms) { let i = 0; while (i < edges.length && ms >= edges[i]) i++; return i; }

/** The delta (s, unclamped) the dome steps by this frame: the display's own while presenting (see the header). */
export function stepOf(core, time, wallDt, presenting) {
  const w = Math.max(0, Number(wallDt) || 0);
  if (presenting && core && typeof core.frameDelta === 'function') {
    const d = Number(core.frameDelta(time, w));
    return Number.isFinite(d) && d >= 0 ? d : w;
  }
  return w;
}

const round1 = (v) => Math.round(v * 10) / 10;
const round3 = (v) => Math.round(v * 1000) / 1000;

/** Nearest-rank percentile of the first n numbers of a sorted array. */
function pct(sorted, n, p) {
  if (!(n > 0)) return 0;
  return sorted[Math.min(n - 1, Math.max(0, Math.ceil(p * n) - 1))];
}

export function createFrameMeter({ now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now()), ring = FRAMES.ring,
  windowS = FRAMES.windowS } = {}) {
  const size = ring;
  const at = new Float64Array(size);      // wall ms when the frame ended
  const period = new Float32Array(size);  // ms since the last frame's display time
  const cpu = new Float32Array(size);     // ms from begin() to end()
  const up = new Uint16Array(size);       // texture uploads booked to the frame
  const upPx = new Float32Array(size);    // their texels
  const mip = new Uint16Array(size);      // mipmap builds
  const comp = new Uint16Array(size);     // programs linked
  const scratch = new Float32Array(size);
  let head = 0, count = 0, started = -1, lastTime = null, curPeriod = 0, live = false;
  let fUp = 0, fPx = 0, fMip = 0, fComp = 0, fBig = 0;
  const totals = { frames: 0, uploads: 0, px: 0, mips: 0, compiles: 0 };
  // lane TEAR: the frames booked by what the page was showing (tag), for the kit's headset frame log; off until tagged
  let tag = null, buckets = null, gpuMs = -1;
  const bucketOf = (k) => buckets[k] || (buckets[k] = { n: 0, period: new Array(PERIOD_BINS.length + 1).fill(0), cpu: new Array(CPU_BINS.length + 1).fill(0),
    periodMax: 0, cpuMax: 0, cpuSum: 0, up: 0, mpx: 0, mips: 0, compiles: 0, big: 0, bigCpu: 0, gpuN: 0, gpuSum: 0, gpuMax: 0 });

  return {
    /** First thing in a frame: time = the frame's own time (the XR frame's while presenting), ms. */
    begin(time, presenting = false) {
      const t = Number(time);
      const w = now();
      started = w;
      const clock = Number.isFinite(t) ? t : w;
      curPeriod = lastTime == null ? 0 : clock - lastTime;
      if (!(curPeriod >= 0)) curPeriod = 0;
      lastTime = clock;
      live = !!presenting;
    },
    /** After render(): the frame is booked with what happened since the last end(). */
    end() {
      const w = now();
      const i = head;
      at[i] = w;
      period[i] = curPeriod;
      cpu[i] = started >= 0 ? w - started : 0;
      up[i] = Math.min(65535, fUp); upPx[i] = fPx; mip[i] = Math.min(65535, fMip); comp[i] = Math.min(65535, fComp);
      totals.frames++; totals.uploads += fUp; totals.px += fPx; totals.mips += fMip; totals.compiles += fComp;
      if (tag != null && live) {
        const k = bucketOf(tag);
        k.n++; k.period[binOf(PERIOD_BINS, curPeriod)]++; k.cpu[binOf(CPU_BINS, cpu[i])]++;
        if (curPeriod > k.periodMax) k.periodMax = curPeriod;
        if (cpu[i] > k.cpuMax) k.cpuMax = cpu[i];
        k.cpuSum += cpu[i]; k.up += fUp; k.mpx += fPx / 1e6; k.mips += fMip; k.compiles += fComp;
        if (fBig) { k.big += fBig; if (cpu[i] > k.bigCpu) k.bigCpu = cpu[i]; }
        if (gpuMs >= 0) { k.gpuN++; k.gpuSum += gpuMs; if (gpuMs > k.gpuMax) k.gpuMax = gpuMs; gpuMs = -1; }
      }
      fUp = 0; fPx = 0; fMip = 0; fComp = 0; fBig = 0;
      started = -1;
      head = (head + 1) % size;
      if (count < size) count++;
    },
    /** A session starts or ends: the next frame's period is not measured across the gap. */
    reset() { lastTime = null; },
    upload(px) { fUp++; fPx += Math.max(0, Number(px) || 0); if (px >= BIG_UPLOAD_PX) fBig++; },
    mipmap() { fMip++; },
    compile() { fComp++; },
    get presenting() { return live; },
    /** Lane TEAR: book the frames from here on under key (what the page shows); null stops the booking. */
    tag(key) { tag = key == null ? null : String(key); if (tag != null && !buckets) buckets = {}; },
    /** Lane TEAR: a GPU time (ms) measured for a frame, booked with the next frame that ends. */
    gpu(ms) { const v = Number(ms); if (v >= 0) gpuMs = v; },
    /** Lane TEAR: the tagged frames since the last drain, by key, numbers only (period and cpu as counts per bin). */
    drain() {
      const out = {};
      for (const [k, v] of Object.entries(buckets || {})) {
        out[k] = { n: v.n, period: v.period, cpu: v.cpu, periodMax: round1(v.periodMax), cpuMax: round1(v.cpuMax), cpuMean: round1(v.n ? v.cpuSum / v.n : 0),
          up: v.up, mpx: round3(v.mpx), mips: v.mips, compiles: v.compiles, big: v.big, bigCpu: round1(v.bigCpu), gpu: v.gpuN ? { n: v.gpuN, mean: round1(v.gpuSum / v.gpuN), max: round1(v.gpuMax) } : null };
      }
      if (buckets) buckets = {};
      return out;
    },
    /** The numbers above, over the last windowS seconds; hz = the rate to time lateness against. */
    read({ hz = 72 } = {}) {
      const rate = Number(hz) > 0 ? Number(hz) : 72;
      const lateMs = (1000 / rate) * FRAMES.lateK;
      const tNow = now();
      let n = 0, late = 0, nUp = 0, px = 0, mips = 0, compiles = 0, worstN = 0, worstPx = 0;
      let worstK = -1, oldest = tNow;
      // the window, newest first; a frame whose period is 0 (the first after a reset) counts but times nothing
      for (let k = 0; k < count; k++) {
        const i = (head - 1 - k + size) % size;
        if (tNow - at[i] > windowS * 1000) break;
        n++;
        oldest = at[i];
        if (period[i] > lateMs) late++;
        nUp += up[i]; px += upPx[i]; mips += mip[i]; compiles += comp[i];
        if (up[i] > worstN) worstN = up[i];
        if (upPx[i] > worstPx) worstPx = upPx[i];
        if (worstK < 0 || period[i] > period[worstK]) worstK = i;
      }
      const stats = (arr) => {
        for (let k = 0; k < n; k++) scratch[k] = arr[(head - 1 - k + size) % size];
        const s = scratch.subarray(0, n);
        s.sort();
        return { p50: round1(pct(s, n, 0.5)), p95: round1(pct(s, n, 0.95)), worst: round1(n ? s[n - 1] : 0) };
      };
      const periodMs = stats(period), cpuMs = stats(cpu);
      return {
        presenting: live,
        frames: { total: totals.frames, window: n, seconds: round1(n ? (tNow - oldest) / 1000 : 0) },
        hz: rate, lateMs: round1(lateMs), late, lateShare: n ? round3(late / n) : 0,
        periodMs, cpuMs,
        uploads: { n: nUp, mpx: round3(px / 1e6), mips, worstN, worstMpx: round3(worstPx / 1e6) },
        compiles,
        worst: worstK < 0 ? null : { periodMs: round1(period[worstK]), cpuMs: round1(cpu[worstK]), uploads: up[worstK],
          mpx: round3(upPx[worstK] / 1e6), compiles: comp[worstK], agoS: round1((tNow - at[worstK]) / 1000) },
        totals: { uploads: totals.uploads, mpx: round3(totals.px / 1e6), mips: totals.mips, compiles: totals.compiles },
      };
    },
  };
}

/** Texels of an upload source (an image, a bitmap, a canvas, a video element, a VideoFrame), or 0. */
function srcTexels(s) {
  if (!s || typeof s !== 'object') return 0;
  const w = s.videoWidth || s.naturalWidth || s.displayWidth || s.width || 0;
  const h = s.videoHeight || s.naturalHeight || s.displayHeight || s.height || 0;
  return (Number(w) || 0) * (Number(h) || 0);
}

/** Texels of one WebGL upload call, by its name and arguments. Pure (exported for the tests). */
export function uploadTexels(name, a) {
  switch (name) {
    // (t, l, ifmt, w, h, border, fmt, type, pixels[, off]) or (t, l, ifmt, fmt, type, source)
    case 'texImage2D': return a.length >= 8 ? (a[3] | 0) * (a[4] | 0) : srcTexels(a[5]);
    // (t, l, x, y, w, h, fmt, type, pixels[, off]) or (t, l, x, y, fmt, type, source)
    case 'texSubImage2D': return a.length >= 8 ? (a[4] | 0) * (a[5] | 0) : srcTexels(a[6]);
    // (t, l, ifmt, w, h, d, border, fmt, type, source)
    case 'texImage3D': return (a[3] | 0) * (a[4] | 0) * (a[5] | 0);
    // (t, l, x, y, z, w, h, d, fmt, type, source)
    case 'texSubImage3D': return (a[5] | 0) * (a[6] | 0) * (a[7] | 0);
    default: return 0;
  }
}

const UPLOADS = ['texImage2D', 'texSubImage2D', 'texImage3D', 'texSubImage3D'];

/**
 * instrumentGl(gl, meter) -> restore(): wraps the context's upload, mipmap and link calls so each is booked into the
 * meter (level 0 uploads only: a mip level a texture brings along is part of the same upload). The real call always
 * runs, with the context as `this`. Wrapping twice is refused.
 */
export function instrumentGl(gl, meter) {
  if (!gl || !meter || gl.__domeFrames) return () => {};
  const orig = {};
  const wrap = (name, before) => {
    const o = gl[name];
    if (typeof o !== 'function') return;
    orig[name] = o;
    gl[name] = function domeFrames() {
      try { before(arguments); } catch (e) { /* the count never stops a call */ }
      return o.apply(gl, arguments);
    };
  };
  for (const name of UPLOADS) wrap(name, (a) => { if ((a[1] | 0) === 0) meter.upload(uploadTexels(name, a)); });
  wrap('generateMipmap', () => meter.mipmap());
  wrap('linkProgram', () => meter.compile());
  gl.__domeFrames = true;
  return () => {
    for (const k of Object.keys(orig)) gl[k] = orig[k];
    delete gl.__domeFrames;
  };
}

/**
 * Lane TEAR: createGpuTimer(gl, meter) -> { ok, begin(), end() }: times what is drawn between begin() and end() on the
 * GPU with EXT_disjoint_timer_query_webgl2 (WebGL 2 only), one query a frame, read back a few frames later and booked
 * through meter.gpu(ms). ok is false where the context has no such extension (begin and end then do nothing). On a
 * tiled GPU the number is what the driver reports for the calls in between, which can be less than the frame's cost.
 */
export function createGpuTimer(gl, meter, { maxPending = 4 } = {}) {
  let ext = null;
  try { ext = gl && typeof gl.createQuery === 'function' ? gl.getExtension('EXT_disjoint_timer_query_webgl2') : null; } catch (e) { ext = null; }
  if (!ext) return { ok: false, begin() {}, end() {} };
  const pending = [];
  let open = null;
  return {
    ok: true,
    begin() {
      try {
        while (pending.length && gl.getQueryParameter(pending[0], gl.QUERY_RESULT_AVAILABLE)) {
          const q = pending.shift();
          if (!gl.getParameter(ext.GPU_DISJOINT_EXT)) meter.gpu(gl.getQueryParameter(q, gl.QUERY_RESULT) / 1e6);
          gl.deleteQuery(q);
        }
        if (pending.length >= maxPending) return;
        open = gl.createQuery();
        gl.beginQuery(ext.TIME_ELAPSED_EXT, open);
      } catch (e) { open = null; }
    },
    end() {
      if (!open) return;
      try { gl.endQuery(ext.TIME_ELAPSED_EXT); pending.push(open); } catch (e) { /* the timer never stops a frame */ }
      open = null;
    },
  };
}
