/* ============================================================================
 * dome/cut/hud/wave.js - the waveform's numbers (lane WAVE, round 4). Pure:
 * no three.js, no DOM, so node tests drive it bare.
 *
 * The owner: "lets also add a waveform for the beat under the video, in neon
 * colors morphin, with particles - so they can see the music". The band is a
 * mirror of time: the "now" line is its middle and the song AHEAD runs out to
 * both ends, so everything the level knows is coming flows inward from both
 * sides and meets at the middle at the moment it is heard. A kick is a tall
 * peak that travels inward and arrives on the now line exactly on its time,
 * which lets the player SEE the beat coming and time a shot on it.
 *
 * What this file answers, every question a binary search with nothing
 * allocated in a frame:
 *   createKicks(level, grid)   the kicks as sorted typed arrays: the level's
 *                              `onsets.kick` when it has them, else the grid's
 *                              own beats (a downbeat strong, the rest medium)
 *   createTargets()            the times targets ripen on (the plan's popAt,
 *                              a word's fly time plus PLAY.leadS): a kick that
 *                              lands one of them is drawn tallest
 *   kicksAhead(...)            the kicks in the window, packed four numbers each
 *                              for the shader: seconds ahead, strength, target
 *   curvesAhead(...)           the level's curves read across the window, so the
 *                              body swells where the bass will swell
 *   peakX(ahead, W)            where a kick is drawn (degrees off the now line)
 *   hitEnv(kicks, tE)          the now line's answer to a kick that just arrived
 *   createLagEstimate()        the eye's wait for the ear, read off the sync
 *                              lane's own 'onset' events (it emits each one at
 *                              cut.time() less its lag), so the peak meets the
 *                              now line when the kick is HEARD, as the room does
 *
 * Nothing here asks performance.now(): every time is the cut clock's.
 * ==========================================================================*/

import { PLAY, beatCount, beatTime } from '../core/contract.js';

export const WAVE_CHOICES = Object.freeze(['off', 'soft', 'bright']);
export const WAVE_DEFAULT = 'bright';
/** Per choice: the band's alpha, its glow, and how many particles of the pool may live. */
export const WAVE_LOOKS = Object.freeze({
  off: Object.freeze({ alpha: 0, glow: 0, particles: 0 }),
  soft: Object.freeze({ alpha: 0.62, glow: 0.6, particles: 0.5 }),
  bright: Object.freeze({ alpha: 1, glow: 1, particles: 1 }),
});

export const WAVE = Object.freeze({
  windowS: 2.4,        // seconds of the song ahead shown on each side of the now line
  pastS: 0.3,          // a kick this long gone still answers on the now line
  halfW: 17,           // degrees from the now line to either end (the video above is about 34 degrees wide)
  halfH: 2,            // degrees: the band's unit of height above its middle line (the body is at most about half)
  // a kick's peak height in halfH: base + slope x its strength; a kick a target ripens on stands far taller, so the
  // one to shoot on is unmistakable (the tallest, 1.9 halfH, reaches the video's foot)
  peak: Object.freeze({ kick: Object.freeze([0.55, 0.6]), target: Object.freeze([1.4, 0.5]) }),
  reflect: 0.55,       // the lower half is the band's reflection, this much as tall
  samples: 40,         // curve points across the window
  kicks: 16,           // the most kicks drawn at once
  targetSnapS: 0.06,   // a kick this near a target's ripening time is that target's kick
  hitFallS: 0.2,       // the now line's glow falls this long after a kick
  hitRiseS: 0.05,      // and starts to rise this long before it
  marks: 4,            // the shot marks shown at once on the now line
  markS: 0.55,         // and how long each lives
});

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
const isNum = (v) => typeof v === 'number' && Number.isFinite(v);

/** Last index with arr[i] <= t (arr sorted), -1 before the first. */
export function lastAtOrBefore(arr, t, n = arr.length) {
  let lo = 0, hi = n - 1, best = -1;
  while (lo <= hi) { const mid = (lo + hi) >> 1; if (arr[mid] <= t) { best = mid; lo = mid + 1; } else hi = mid - 1; }
  return best;
}

/**
 * The kicks to draw: { t: Float64Array, v: Float32Array, n, source: 'level' | 'grid' }. From the level's onsets when
 * it lists kicks; else null, and kicksAhead reads the grid's own beats (known ahead for any grid, listed or even).
 */
export function createKicks(level) {
  const list = level && level.onsets && Array.isArray(level.onsets.kick) ? level.onsets.kick : null;
  if (!list || !list.length) return null;
  const ok = list.filter((p) => Array.isArray(p) && isNum(p[0])).slice().sort((a, b) => a[0] - b[0]);
  if (!ok.length) return null;
  return { t: Float64Array.from(ok, (p) => p[0]), v: Float32Array.from(ok, (p) => clamp01(isNum(p[1]) ? p[1] : 1)), n: ok.length, source: 'level' };
}

/**
 * The times targets ripen on, sorted: each plan entry's popAt (a bubble or a lone card) and each word's flyAt plus
 * PLAY.leadS (a word lifts off that long before its kick). set(plan, words) rebuilds; near(t) is true when a target
 * ripens within WAVE.targetSnapS of t.
 */
export function createTargets(cap = 4096) {
  const times = new Float64Array(cap);
  const st = { n: 0 };
  function set(plan, words) {
    let n = 0;
    if (Array.isArray(plan)) for (const p of plan) { if (p && isNum(p.popAt) && n < cap) times[n++] = p.popAt; }
    if (Array.isArray(words)) for (const w of words) { if (w && !w.card && isNum(w.flyAt) && n < cap) times[n++] = w.flyAt + PLAY.leadS; }
    const view = times.subarray(0, n);
    view.sort();
    st.n = n;
  }
  function near(t, snap = WAVE.targetSnapS) {
    if (!st.n) return false;
    const i = lastAtOrBefore(times, t, st.n);
    return (i >= 0 && t - times[i] <= snap) || (i + 1 < st.n && times[i + 1] - t <= snap);
  }
  return { set, near, get n() { return st.n; }, times };
}

/**
 * The kicks within [tE - pastS, tE + windowS], packed into out (Float32Array of WAVE.kicks * 4) as
 * [seconds ahead (negative once passed), strength 0..1, target 0|1, 0]; unused slots get ahead = 99. Answers the count.
 * kicks from createKicks, or null to read the grid's beats (a downbeat strength 1, the rest 0.62).
 */
export function kicksAhead(kicks, grid, targets, tE, out, W = WAVE) {
  const max = Math.min(W.kicks, out.length >> 2);
  let n = 0;
  const from = tE - W.pastS, to = tE + W.windowS;
  if (kicks && kicks.n) {
    let i = Math.max(0, lastAtOrBefore(kicks.t, from, kicks.n) + 1);
    for (; i < kicks.n && n < max; i++) {
      const tk = kicks.t[i];
      if (tk > to) break;
      out[n * 4] = tk - tE; out[n * 4 + 1] = kicks.v[i]; out[n * 4 + 2] = targets && targets.near(tk) ? 1 : 0; out[n * 4 + 3] = 0;
      n++;
    }
  } else if (grid) {
    const per = grid.beatsPerBar || 4;
    for (let b = Math.max(0, beatCount(grid, from)); n < max; b++) {
      const tk = beatTime(grid, b);
      if (tk == null || tk > to) break;
      if (tk < from) continue;
      out[n * 4] = tk - tE; out[n * 4 + 1] = b % per === 0 ? 1 : 0.62; out[n * 4 + 2] = targets && targets.near(tk) ? 1 : 0; out[n * 4 + 3] = 0;
      n++;
    }
  }
  for (let k = n; k < max; k++) { out[k * 4] = 99; out[k * 4 + 1] = 0; out[k * 4 + 2] = 0; out[k * 4 + 3] = 0; }
  return n;
}

/** Degrees off the now line a kick `ahead` seconds away is drawn at (on each side). 0 exactly on its time. Pure. */
export function peakX(ahead, W = WAVE) {
  return (Math.max(0, ahead) / W.windowS) * W.halfW;
}

/** A kick's peak height in degrees above the band's middle (its full height, before the ends' taper). Pure. */
export function peakH(strength, target, W = WAVE) {
  const k = target ? W.peak.target : W.peak.kick;
  return W.halfH * (k[0] + k[1] * clamp01(strength));
}

/** The seconds ahead a point `xDeg` off the now line shows (the inverse of peakX). Pure. */
export function aheadAt(xDeg, W = WAVE) {
  return (Math.min(W.halfW, Math.abs(xDeg)) / W.halfW) * W.windowS;
}

/** A level curve (whole numbers 0..100, or shares 0..1) at time t, between its two nearest points. 0..1. Pure. */
export function curveAt(arr, rate, t) {
  if (!arr || !arr.length || !(rate > 0)) return 0;
  const x = t * rate;
  const scale = arr.scale || 100;
  if (x <= 0) return clamp01(arr[0] / scale);
  const i = Math.floor(x);
  if (i >= arr.length - 1) return clamp01(arr[arr.length - 1] / scale);
  const u = x - i;
  return clamp01((arr[i] * (1 - u) + arr[i + 1] * u) / scale);
}

/** How a raw band reads in the band's shape: the loud middle of these curves spread out so the body really moves. */
export const SPREAD = Object.freeze({ bass: [0.55, 1.5], mid: [0.4, 1.2], high: [0.3, 1.2], level: [0.5, 1] });
export function spread(v, band) {
  const s = SPREAD[band] || SPREAD.level;
  return Math.pow(clamp01((v - s[0]) / (1 - s[0])), s[1]);
}

/**
 * The curves across the window: out (Float32Array of WAVE.samples * 4) gets [level, bass, mid, high] (each spread to
 * 0..1) at tE + i / (samples - 1) * windowS. With no curves the whole window holds `live` (cut.energy now), spread
 * the same way, so a page with no level still breathes. Answers true when the level's curves were read.
 */
export function curvesAhead(level, tE, live, out, W = WAVE) {
  const c = level && level.curves;
  const N = Math.min(W.samples, out.length >> 2);
  const ok = !!(c && c.rate > 0 && Array.isArray(c.bass) && c.bass.length);
  for (let i = 0; i < N; i++) {
    if (ok) {
      const t = tE + (i / (N - 1)) * W.windowS;
      out[i * 4] = spread(curveAt(c.level, c.rate, t), 'level');
      out[i * 4 + 1] = spread(curveAt(c.bass, c.rate, t), 'bass');
      out[i * 4 + 2] = spread(curveAt(c.mid, c.rate, t), 'mid');
      out[i * 4 + 3] = spread(curveAt(c.high, c.rate, t), 'high');
    } else {
      const e = live || {};
      out[i * 4] = spread(e.level || 0, 'level');
      out[i * 4 + 1] = spread(Math.max(e.bass || 0, 0.5 * (e.kick || 0)), 'bass');
      out[i * 4 + 2] = spread(e.mid || 0, 'mid');
      out[i * 4 + 3] = spread(e.high || 0, 'high');
    }
  }
  return ok;
}

/**
 * The now line's answer to the kicks: 0..1, rising over hitRiseS before a kick, 1 x its strength ON it, falling over
 * hitFallS after (an exponential, so it never snaps). packed = kicksAhead's out, n its count. Pure.
 */
export function hitEnv(packed, n, W = WAVE) {
  let v = 0;
  for (let k = 0; k < n; k++) {
    const a = packed[k * 4], s = packed[k * 4 + 1] * (packed[k * 4 + 2] > 0.5 ? 1 : 0.8);
    let e = 0;
    if (a >= 0 && a < W.hitRiseS) e = 1 - a / W.hitRiseS;
    else if (a < 0) e = Math.exp(a / (W.hitFallS / 3));
    if (e * s > v) v = e * s;
  }
  return v;
}

/** The section in force at t: { index, kind, energy } (index -1 before the first). out is filled in place. Pure. */
export function sectionAt(sections, t, out) {
  out.index = -1; out.kind = ''; out.energy = 0.5;
  if (!Array.isArray(sections)) return out;
  for (let i = 0; i < sections.length; i++) {
    const s = sections[i];
    if (!s || !(s.t <= t)) break;
    out.index = i; out.kind = String(s.kind || ''); out.energy = isNum(s.energy) ? s.energy : 0.5;
  }
  return out;
}

/**
 * The band's three neon hues for a section kind, as palette keys: the middle (the now line), the body, the ends. The
 * colours move with the song: a build warms toward the hot pink, a drop is the hottest with gold at the heart, a break
 * and a float cool to the second colour. Pure.
 */
export const SECTION_HUES = Object.freeze({
  intro: Object.freeze(['pale', 'accent', 'second']),
  build: Object.freeze(['accent', 'hot', 'second']),
  drop: Object.freeze(['gold', 'hot', 'accent']),
  break: Object.freeze(['soft', 'second', 'accent']),
  float: Object.freeze(['soft', 'second', 'deep']),
  outro: Object.freeze(['pale', 'second', 'deep']),
  plain: Object.freeze(['pale', 'accent', 'second']),
});
export function hueKeys(kind) { return SECTION_HUES[String(kind || '').toLowerCase()] || SECTION_HUES.plain; }

/** '#rrggbb' pushed to neon: full saturation, lightness held in a bright band. Answers [r, g, b] 0..1. Pure. */
export function neon(hex, lightness = 0.6) {
  const m = /^#?([a-f\d]{6})$/i.exec(hex || '');
  const h6 = m ? m[1] : 'ff69b4';
  const r = parseInt(h6.slice(0, 2), 16) / 255, g = parseInt(h6.slice(2, 4), 16) / 255, b = parseInt(h6.slice(4, 6), 16) / 255;
  const mx = Math.max(r, g, b), mn = Math.min(r, g, b), d = mx - mn;
  let hh = 0;
  if (d > 1e-6) {
    if (mx === r) hh = ((g - b) / d) % 6; else if (mx === g) hh = (b - r) / d + 2; else hh = (r - g) / d + 4;
    hh /= 6; if (hh < 0) hh += 1;
  }
  const l0 = (mx + mn) / 2;
  const s = d < 0.04 ? 0.35 : 1;                          // a near grey stays a soft tint, never a garish hue
  const l = Math.max(lightness, Math.min(0.78, l0));
  const q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
  const f = (t) => { t = t < 0 ? t + 1 : t > 1 ? t - 1 : t; return t < 1 / 6 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2 / 3 ? p + (q - p) * (2 / 3 - t) * 6 : p; };
  return [f(hh + 1 / 3), f(hh), f(hh - 1 / 3)];
}

/**
 * The eye's wait for the ear, from the sync lane's 'onset' events: it emits each listed hit as cut.time() less its
 * lag crosses the hit, so cut.time() minus the hit's own time at that moment is the lag plus at most one frame. The
 * estimate is the smallest of the last few such readings (the frame's share is always late), held between -0.1 and
 * 0.4 s; with no onsets it is 0 (nothing to wait for: the room's live path has no lag either).
 */
export function createLagEstimate(size = 8) {
  const ring = new Float64Array(size);
  const st = { n: 0, i: 0, s: 0 };
  return {
    note(now, hitT) {
      const d = now - hitT;
      if (!Number.isFinite(d) || d < -0.15 || d > 0.5) return st.s;
      ring[st.i] = d; st.i = (st.i + 1) % size; st.n = Math.min(size, st.n + 1);
      let m = Infinity;
      for (let k = 0; k < st.n; k++) if (ring[k] < m) m = ring[k];
      st.s = Math.max(-0.1, Math.min(0.4, m));
      return st.s;
    },
    reset() { st.n = 0; st.i = 0; st.s = 0; },
    get s() { return st.s; },
    get count() { return st.n; },
  };
}
