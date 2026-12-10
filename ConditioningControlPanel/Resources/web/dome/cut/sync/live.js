/* ============================================================================
 * dome/cut/sync/live.js - following the sound live (lane SYNC), for a track
 * with no level file and as the first source of cut.energy while the sound can
 * be read. The follower is pure (it is fed the analyser's byte spectrum and the
 * track time, so node tests drive it with made-up spectra); createTap is the
 * thin Web Audio part.
 *
 * What it reads each frame from one spectrum:
 *   level, bass, mid, high   the band's mean, against its own slow peak (the
 *                            top LIVE.spanDb of it), so a quiet track still
 *                            moves the room and a loud one does not pin it;
 *   kick                     the rise of the low band since the last frame
 *                            against its own recent peak, held and let fall
 *                            over LIVE.kickFallS;
 *   the beat                 that rise, kept as a curve for the last LIVE.windowS
 *                            seconds (LIVE.sampleHz points a second), is asked one
 *                            question for every tempo in the range: how much of it
 *                            lines up on one pulse of that tempo (the length of its
 *                            mean phase vector, at the tempo and at twice it, so an
 *                            off-beat bass does not cancel the kick). The work is
 *                            spread over a few frames. When the best tempo and its
 *                            phase have stayed the same for LIVE.steadyReads reads
 *                            and line up well, the follower has a grid: { bpm,
 *                            offset, source: 'analysis' }. It is looser than a
 *                            level file and it cannot know a beat ahead.
 *   snare, hat (round 2)     the rise of the snare's crack (1.5 to 5 kHz with a
 *                            share of its body) and of the top (7 to 12 kHz),
 *                            each against its own recent peak, held and let fall
 *                            with Racing Thoughts' times; a clear rise of a band
 *                            (kick, snare, hat) past its refractory time is a hit,
 *                            queued for the page's 'onset' event (takeHits)
 *   drop, build (round 2)    Racing Thoughts' re-entry rule: after at least
 *                            LIVE.quietArmS of a quieter stretch, the sound coming
 *                            back loud is a drop (1, falling over LIVE.dropFallS),
 *                            never twice within LIVE.dropCooldownS; the build is
 *                            the slow level rising over the longer one. Both are
 *                            late by nature: only a level file knows them ahead.
 * ==========================================================================*/

export const LIVE = Object.freeze({
  fftSize: 2048,
  minDb: -90, maxDb: -20,
  low: [25, 150], bass: [30, 150], mid: [200, 2000], high: [4000, 12000],
  spanDb: 30,             // a band shows the top 30 dB under its own slow peak
  peakFallS: 10,          // that peak falls this slowly
  kickFallS: 0.17,
  riseLagS: 0.015,        // the rise peaks a little after the attack itself (the low band about 30 ms, the whole spectrum none)
  sampleHz: 40,           // the low band's rise is kept at this many points a second
  windowS: 20,            // for this long
  minS: 8,                // nothing is said before this much has been heard
  readEveryS: 0.5,
  steadyReads: 8,         // the same tempo and phase this many reads in a row
  agreePct: 1.5,
  minLineUp: 0.3,         // how much of the rise must sit on the pulse (a sound with no pulse stays under 0.2)
  halfShare: 0.85,        // what a rise on the half beat counts toward it
  minStands: 3.0,         // the best tempo must stand this many times above the middle of all the answers
  halvesS: 0.045,         // the two halves of what was heard must agree on the beat this closely
  bpmStep: 0.5,
  perFrame: 24,           // tempos asked in one frame
  snare: [1500, 5000], snareBody: [160, 320], hat: [7000, 12000],
  fallS: Object.freeze({ kick: 0.17, snare: 0.13, hat: 0.065 }),
  refractoryS: Object.freeze({ kick: 0.16, snare: 0.14, hat: 0.055 }),   // Racing Thoughts' musicVisualData.js
  hitOn: 0.55, hitOff: 0.35,
  quietArmS: 0.45, dropCooldownS: 2.75, dropFallS: 3.5,
});
const HIT_BANDS = ['kick', 'snare', 'hat'];

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);

/**
 * createFollower({ sampleRate, fftSize, bpmRange, latencyS }) -> {
 *   energy { level, kick, bass, mid, high }, push(bytes, t, dt), grid(), stats(), reset() }
 * bytes: the analyser's getByteFrequencyData (fftSize / 2 values); t: the track's time in seconds; dt: the frame.
 * grid() is null until a steady beat is found.
 */
export function createFollower({ sampleRate = 48000, fftSize = LIVE.fftSize, bpmRange = [85, 170], latencyS = null } = {}) {
  const binHz = sampleRate / fftSize;
  const bins = fftSize / 2;
  const range = ([a, b]) => [Math.max(1, Math.round(a / binHz)), Math.min(bins - 1, Math.max(Math.round(a / binHz) + 1, Math.round(b / binHz)))];
  const R = { low: range(LIVE.low), bass: range(LIVE.bass), mid: range(LIVE.mid), high: range(LIVE.high), all: [1, Math.min(bins - 1, Math.round(12000 / binHz))] };
  const spanBytes = (LIVE.spanDb / (LIVE.maxDb - LIVE.minDb)) * 255;
  // the analyser's own window puts what it shows about half a frame in the past
  const lag = latencyS == null ? fftSize / 2 / sampleRate : latencyS;
  const energy = { level: 0, kick: 0, bass: 0, mid: 0, high: 0, snare: 0, hat: 0, build: 0, drop: 0, section: 0 };
  R.snare = range(LIVE.snare); R.snareBody = range(LIVE.snareBody); R.hat = range(LIVE.hat);
  const prevSn = new Float32Array(R.snare[1] - R.snare[0] + 1), prevSb = new Float32Array(R.snareBody[1] - R.snareBody[0] + 1);
  const prevHat = new Float32Array(R.hat[1] - R.hat[0] + 1);
  const bandPeak = { snare: 1e-3, hat: 1e-3 };
  const hitArmed = { kick: true, snare: true, hat: true }, hitLast = { kick: -9, snare: -9, hat: -9 };
  const HQ = 16, hq = [];
  for (let i = 0; i < HQ; i++) hq.push({ band: '', t: 0, strength: 0 });
  let hqHead = 0, hqN = 0;
  const lvl = { fast: 0, slow: 0, mid: 0, long: 0, quietS: 0, armedUntil: -9, quietLevel: 0, candS: 0, dropS: -99, dropPeak: 0 };
  const peak = { level: 0, bass: 0, mid: 0, high: 0 };
  const prevLow = new Float32Array(R.low[1] - R.low[0] + 1);
  R.wide = range([150, 8000]);
  const prevWide = new Float32Array(R.wide[1] - R.wide[0] + 1);
  let widePeak = 1e-3;
  const CAP = Math.ceil(LIVE.windowS * LIVE.sampleHz);
  const sT = new Float64Array(CAP), sF = new Float32Array(CAP), sW = new Float32Array(CAP);
  let sN = 0, sHead = 0, binT = -1, binMax = 0, firstT = null;
  let fluxPeak = 1e-3, primed = false, avgDt = 1 / 72;
  let lastRead = -1e9, found = null, runBpm = 0, runBeat = 0, run = 0, reads = 0, silentS = 0, lastT = 0, lastLineUp = 0, lastBpm = 0, lastHalves = 0, lastStands = 0;
  const cands = [];
  for (let b = bpmRange[0]; b < bpmRange[1]; b += LIVE.bpmStep) cands.push(b);
  const score = new Float32Array(cands.length), sorted = new Float32Array(cands.length);
  let scan = -1, wsum = 0;         // the tempo being asked (-1: no read under way)
  let primedBands = false;

  function mean(bytes, [a, b]) { let s = 0; for (let i = a; i <= b; i++) s += bytes[i]; return s / (b - a + 1); }
  function band(key, v, dt) {
    const fall = Math.exp(-dt / LIVE.peakFallS);
    peak[key] = Math.max(v, peak[key] * fall + v * (1 - fall));
    return clamp01((v - (peak[key] - spanBytes)) / spanBytes);
  }

  function riseOf(bytes, [a, b], prev) {
    let f = 0;
    for (let i = a, k = 0; i <= b; i++, k++) { const d = bytes[i] - prev[k]; if (d > 0) f += d; prev[k] = bytes[i]; }
    return f / (prev.length * 255);
  }
  function hit(band, k, t) {
    if (k < LIVE.hitOff) { hitArmed[band] = true; return; }
    if (!hitArmed[band] || k < LIVE.hitOn || t - hitLast[band] < LIVE.refractoryS[band]) return;
    hitArmed[band] = false; hitLast[band] = t;
    const h = hq[(hqHead + hqN) % HQ];
    h.band = band; h.t = t; h.strength = k;
    if (hqN < HQ) hqN++; else hqHead = (hqHead + 1) % HQ;
  }
  function levels(all01, t, step) {
    const L = lvl;
    L.fast += (all01 - L.fast) * (1 - Math.exp(-step / 0.075));
    L.slow += (all01 - L.slow) * (1 - Math.exp(-step / 2));
    L.mid += (all01 - L.mid) * (1 - Math.exp(-step / 1.5));
    L.long += (all01 - L.long) * (1 - Math.exp(-step / 6));
    if (L.fast < Math.max(0.008, L.slow * 0.66)) {
      L.quietS += step; L.quietLevel += (L.fast - L.quietLevel) * (1 - Math.exp(-step / 0.16));
      if (L.quietS >= LIVE.quietArmS) L.armedUntil = t + 1.5;
    } else L.quietS = 0;
    const reentry = t < L.armedUntil && L.fast > Math.max(0.035, L.slow * 1.22) && L.fast > L.quietLevel * 1.65;
    L.candS = reentry ? L.candS + step : 0;
    if (L.candS >= 0.12 && t - L.dropS >= LIVE.dropCooldownS) { L.dropS = t; L.dropPeak = 1; L.armedUntil = -9; L.candS = 0; }
    const age = t - L.dropS;
    energy.drop = age >= 0 && age < LIVE.dropFallS ? L.dropPeak * (1 - age / LIVE.dropFallS) * (1 - age / LIVE.dropFallS) : 0;
    energy.build = age >= 0 && age < 4 ? 0 : clamp01((L.mid - L.long) / 0.25);
    energy.section = clamp01(L.long * 1.2);
  }

  function addSample(t, f) {
    sT[sHead] = t; sF[sHead] = f;
    sHead = (sHead + 1) % CAP;
    if (sN < CAP) sN++;
  }

  /** The two sums for one tempo over the kept curve: into out [re, im, re2, im2]. */
  const sums = [0, 0, 0, 0];
  function ask(bpm, from = -Infinity, to = Infinity) {
    const k = (2 * Math.PI * bpm) / 60;
    let re = 0, im = 0, re2 = 0, im2 = 0;
    for (let i = 0; i < sN; i++) {
      const w = sW[i];
      if (w <= 0 || sT[i] < from || sT[i] >= to) continue;
      const a = k * sT[i], c = Math.cos(a), sn = Math.sin(a);
      re += w * c; im += w * sn;
      re2 += w * (2 * c * c - 1); im2 += w * 2 * sn * c;
    }
    sums[0] = re; sums[1] = im; sums[2] = re2; sums[3] = im2;
    return Math.max(Math.hypot(re, im), LIVE.halfShare * Math.hypot(re2, im2));
  }

  /** Start a read: the curve's rise above its own mean is what votes. False when there is too little to go on. */
  function beginRead() {
    if (sN < LIVE.minS * LIVE.sampleHz * 0.5 || firstT == null || lastT - firstT < LIVE.minS) return false;
    let m = 0;
    for (let i = 0; i < sN; i++) m += sF[i];
    m /= sN;
    wsum = 0;
    for (let i = 0; i < sN; i++) { const w = sF[i] - m; sW[i] = w > 0 ? w : 0; wsum += sW[i]; }
    if (wsum <= 1e-6) return false;
    scan = 0;
    return true;
  }

  /** Ask a few more tempos; when all are asked, the best one: { bpm, offset, lineUp }, else null. */
  function stepRead() {
    const end = Math.min(cands.length, scan + LIVE.perFrame);
    for (; scan < end; scan++) score[scan] = ask(cands[scan]) / wsum;
    if (scan < cands.length) return null;
    scan = -1;
    let bi = 0;
    for (let i = 1; i < cands.length; i++) if (score[i] > score[bi]) bi = i;
    // how far the best tempo stands above the others (the middle one of all the answers)
    sorted.set(score); sorted.sort();
    const stands = score[bi] / Math.max(1e-6, sorted[sorted.length >> 1]);
    // between two asked tempos: a parabola through the best and its neighbours
    let bpm = cands[bi];
    if (bi > 0 && bi < cands.length - 1) {
      const a = score[bi - 1], b = score[bi], c = score[bi + 1], den = a - 2 * b + c;
      if (Math.abs(den) > 1e-9) bpm += LIVE.bpmStep * Math.max(-0.5, Math.min(0.5, (0.5 * (a - c)) / den));
    }
    const p = 60 / bpm;
    // a pulse that is really there is there in both halves of what was heard, at the same phase; one that only
    // happens to line up is not. Both halves must put the beat within 45 ms of each other.
    let lo = Infinity, hi = -Infinity;
    for (let i = 0; i < sN; i++) { if (sT[i] < lo) lo = sT[i]; if (sT[i] > hi) hi = sT[i]; }
    const mid = (lo + hi) / 2;
    ask(bpm, -Infinity, mid);
    const pa = Math.atan2(sums[1], sums[0]);
    ask(bpm, mid, Infinity);
    const pb = Math.atan2(sums[1], sums[0]);
    let d = (pb - pa) / (2 * Math.PI);
    d -= Math.round(d);
    const lineUp = ask(bpm) / wsum;
    let ph = Math.atan2(sums[1], sums[0]) / (2 * Math.PI);
    if (ph < 0) ph += 1;
    return { bpm, offset: ph * p, lineUp, halves: Math.abs(d * p), stands };
  }

  return {
    energy,
    /** One frame of spectrum. Returns true when the grid it offers changed (found, or moved enough to matter). */
    push(bytes, t, dt) {
      const step = dt > 0 ? Math.min(0.1, dt) : 1 / 60;
      if (t < lastT - 0.5) this.reset();          // a seek back: the old onsets vote for nothing now
      lastT = t;
      const all = mean(bytes, R.all);
      silentS = all < 0.5 ? silentS + step : 0;
      energy.level = band('level', all, step);
      energy.bass = band('bass', mean(bytes, R.bass), step);
      energy.mid = band('mid', mean(bytes, R.mid), step);
      energy.high = band('high', mean(bytes, R.high), step);
      // the low band's rise since the last frame
      let flux = 0;
      for (let i = R.low[0], k = 0; i <= R.low[1]; i++, k++) {
        const d = bytes[i] - prevLow[k];
        if (d > 0) flux += d;
        prevLow[k] = bytes[i];
      }
      flux /= prevLow.length * 255;
      // the whole spectrum's rise as well (an attack is sharpest there): it votes for the beat with the low band's
      let wide = 0;
      for (let i = R.wide[0], k = 0; i <= R.wide[1]; i++, k++) {
        const d = bytes[i] - prevWide[k];
        if (d > 0) wide += d;
        prevWide[k] = bytes[i];
      }
      wide /= prevWide.length * 255;
      if (!primed) { primed = true; flux = 0; wide = 0; }
      widePeak = Math.max(wide, widePeak * Math.exp(-step / 6), 1e-3);
      fluxPeak = Math.max(flux, fluxPeak * Math.exp(-step / 6), 1e-3);
      const k = clamp01(flux / fluxPeak);
      energy.kick = Math.max(k, energy.kick * Math.exp(-step / LIVE.kickFallS));
      // round 2: the snare and the hat, each its own rise against its own peak, and the hits of all three
      let sn = riseOf(bytes, R.snare, prevSn) + 0.35 * riseOf(bytes, R.snareBody, prevSb);
      let ht = riseOf(bytes, R.hat, prevHat);
      if (!primedBands) { primedBands = true; sn = 0; ht = 0; }
      bandPeak.snare = Math.max(sn, bandPeak.snare * Math.exp(-step / 6), 1e-3);
      bandPeak.hat = Math.max(ht, bandPeak.hat * Math.exp(-step / 6), 1e-3);
      const ks = clamp01(sn / bandPeak.snare), kh = clamp01(ht / bandPeak.hat);
      energy.snare = Math.max(ks, energy.snare * Math.exp(-step / LIVE.fallS.snare));
      energy.hat = Math.max(kh, energy.hat * Math.exp(-step / LIVE.fallS.hat));
      const heard = t - lag;
      hit('kick', k, heard); hit('snare', ks, heard); hit('hat', kh, heard);
      levels(clamp01(all / 255 * 2.5), t, step);
      // the rise kept as a curve: the tallest of each 1 / sampleHz s, stamped where the analyser really heard it
      // (the low band's rise peaks LIVE.riseLagS after the attack itself, and a rise is seen half a frame late on average)
      avgDt += (step - avgDt) * 0.05;
      const when = t - lag - LIVE.riseLagS - 0.5 * avgDt;
      if (firstT == null) firstT = t;
      const bin = Math.floor(when * LIVE.sampleHz);
      const vote = k + wide / widePeak;
      if (bin !== binT) { if (binT >= 0 && binMax >= 0) addSample((binT + 0.5) / LIVE.sampleHz, binMax); binT = bin; binMax = vote; }
      else if (vote > binMax) binMax = vote;
      // the tempo question, a few tempos a frame
      let r = null;
      if (scan >= 0) r = stepRead();
      else if (t - lastRead >= LIVE.readEveryS) { lastRead = t; beginRead(); }
      if (!r) return false;
      reads++;
      lastLineUp = r.lineUp; lastBpm = r.bpm;
      lastHalves = r.halves; lastStands = r.stands;
      if (r.lineUp < LIVE.minLineUp || r.halves > LIVE.halvesS || r.stands < LIVE.minStands) { run = 0; return false; }
      // the same pulse as the read before: the same tempo, and its beat nearest now within 40 ms of where that one put it
      const pr = 60 / r.bpm;
      const beatNow = r.offset + Math.round((t - r.offset) / pr) * pr;
      if (run && Math.abs(r.bpm - runBpm) / runBpm * 100 <= LIVE.agreePct && Math.abs(beatNow - runBeat - Math.round((beatNow - runBeat) / pr) * pr) < 0.04) run++; else run = 1;
      runBpm = r.bpm; runBeat = beatNow;
      if (run < LIVE.steadyReads) return false;
      // the grid is anchored on a beat near now, so a small error of tempo costs little where the player is
      const next = { bpm: r.bpm, offset: beatNow - Math.floor(beatNow / pr) * pr, anchor: beatNow, lineUp: r.lineUp };
      if (found) {
        // the same pulse a little better known: move the grid only when it has slipped a real amount here and now
        const po = 60 / found.bpm;
        const oldBeat = found.offset + Math.round((t - found.offset) / po) * po;
        if (Math.abs(oldBeat - beatNow) < 0.03 && Math.abs(next.bpm - found.bpm) < 0.5) return false;
      }
      found = next;
      return true;
    },
    /** The grid found, in the contract's shape, or null. The offset is the first beat at or after 0. */
    grid() {
      if (!found) return null;
      return { bpm: found.bpm, offset: found.offset, beats: null, beatsPerBar: 4, sections: [], source: 'analysis' };
    },
    /** Hand every hit queued since the last call to fn({ band, t, strength }) (t in track seconds as heard), oldest first. */
    takeHits(fn) {
      while (hqN > 0) { const h = hq[hqHead]; hqHead = (hqHead + 1) % HQ; hqN--; fn(h); }
    },
    /** True when the spectrum has been empty for over a second (a suspended context, a muted source). */
    get silent() { return silentS > 1; },
    stats() {
      return { samples: sN, reads, run, lastBpm: Math.round(lastBpm * 100) / 100, lastLineUp: Math.round(lastLineUp * 100) / 100, lastHalvesMs: Math.round(lastHalves * 1000), lastStands: Math.round(lastStands * 10) / 10,
        found: found ? { bpm: Math.round(found.bpm * 100) / 100, offset: Math.round(found.offset * 1000) / 1000, lineUp: Math.round(found.lineUp * 100) / 100 } : null, silent: silentS > 1 };
    },
    reset() {
      sN = 0; sHead = 0; binT = -1; binMax = 0; firstT = null; run = 0; found = null; lastRead = -1e9; primed = false; silentS = 0; scan = -1;
      primedBands = false; hqN = 0; for (const b of HIT_BANDS) { hitArmed[b] = true; hitLast[b] = -9; }
      Object.assign(lvl, { fast: 0, slow: 0, mid: 0, long: 0, quietS: 0, armedUntil: -9, quietLevel: 0, candS: 0, dropS: -99, dropPeak: 0 });
    },
  };
}

/**
 * The Web Audio part: an AnalyserNode fed from `node` (the track's sound, a fan-out that changes nothing it plays).
 * -> { analyser, bytes, read() -> bytes, sampleRate, dispose() }, or null when it cannot be made.
 */
export function createTap(ctx, node) {
  if (!ctx || !node || typeof ctx.createAnalyser !== 'function') return null;
  try {
    const analyser = ctx.createAnalyser();
    analyser.fftSize = LIVE.fftSize;
    analyser.smoothingTimeConstant = 0;
    analyser.minDecibels = LIVE.minDb; analyser.maxDecibels = LIVE.maxDb;
    node.connect(analyser);
    const bytes = new Uint8Array(analyser.frequencyBinCount);
    return {
      analyser, bytes, sampleRate: ctx.sampleRate,
      read() { analyser.getByteFrequencyData(bytes); return bytes; },
      dispose() { try { node.disconnect(analyser); } catch (e) { /* already gone */ } },
    };
  } catch (e) { return null; }
}
