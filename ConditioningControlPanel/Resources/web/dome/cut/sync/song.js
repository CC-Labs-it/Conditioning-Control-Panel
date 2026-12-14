/* ============================================================================
 * dome/cut/sync/song.js - the whole song known ahead (lane MUSIC, round 2).
 * Pure: no three.js, no DOM; node tests import it bare.
 *
 * A `cut-level/2` file is a chart in the Racing Thoughts sense (research/
 * SYNC-2.md): beside the grid, the sections and the curves it lists every hit
 * of three bands, `onsets: { kick, snare, hat }` as [t, strength] pairs, the
 * drops (the bar a build lands on), the builds before them, and the bar and
 * phrase lines (`marks`). This file reads it:
 *
 *   readSong(level)          the level's lists as sorted typed arrays, once, so
 *                            every question in a frame is a binary search and
 *                            nothing is allocated (Racing Thoughts' chart.js)
 *   hitEnv(list, t, shape)   one band "right now": it starts to rise a little
 *                            BEFORE each hit and peaks exactly ON it, then
 *                            falls with the band's own time (kick slow, hat
 *                            quick), as tall as the hit was
 *   buildAt, dropAt          0..1 through a build toward its drop; 1 on a drop's
 *                            bar line, falling to 0 over DROP.bars bars
 *   createCrossings(times)   which listed times the clock crossed since the
 *                            last frame, and nothing across a seek
 *   marksOf(...)             make-level's step: bar and phrase lines, drops and
 *                            builds, from the grid, the sections and the bar
 *                            energies (the same rules for every analysed track)
 *
 * Everything here is asked at the EYE time (sync/index.js: cut.time() less the
 * lag knob), so a peak is drawn when the sound reaches the ear.
 * ==========================================================================*/

export const LEVEL_FORMATS = Object.freeze(['cut-level/1', 'cut-level/2', 'cut-level/3']);
export const BANDS = Object.freeze(['kick', 'snare', 'hat']);
/** Each band's shape about a hit: the rise before it (s) and the fall after it (s). Racing Thoughts uses a 12 ms
 *  lead and 0.13 / 0.065 s falls; the kick keeps the room's own 0.17 s fall and a longer lead, as level.js did. */
export const SHAPE = Object.freeze({
  kick: Object.freeze({ riseS: 0.06, fallS: 0.17 }),
  snare: Object.freeze({ riseS: 0.035, fallS: 0.13 }),
  hat: Object.freeze({ riseS: 0.015, fallS: 0.065 }),
});
export const DROP = Object.freeze({ bars: 4, minBuildBars: 2, maxBuildBars: 8, phraseBars: 4 });
/** A jump of the clock larger than this, or any step back, is a seek: nothing is emitted across it. */
export const SEEK_S = 0.5;

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
const isNum = (v) => typeof v === 'number' && Number.isFinite(v);

/** Last index with arr[i] <= t (arr sorted), -1 before the first. */
export function lastAtOrBefore(arr, t) {
  let lo = 0, hi = arr.length - 1, best = -1;
  while (lo <= hi) {
    const mid = (lo + hi) >> 1;
    if (arr[mid] <= t) { best = mid; lo = mid + 1; } else hi = mid - 1;
  }
  return best;
}

function pairs(list) {
  const ok = (Array.isArray(list) ? list : []).filter((p) => Array.isArray(p) && isNum(p[0])).slice().sort((a, b) => a[0] - b[0]);
  return { t: Float64Array.from(ok, (p) => p[0]), v: Float32Array.from(ok, (p) => clamp01(isNum(p[1]) ? p[1] : 1)) };
}

/**
 * The level's song as typed arrays: { onsets: { kick, snare, hat: { t, v } }, drops: { t, v, bar }, builds: [{ t,
 * end }], bars, phrases (Float64Array), barS (the length of a bar), known (true when the file listed onsets) }.
 */
export function readSong(level) {
  const L = level && typeof level === 'object' ? level : {};
  const on = L.onsets && typeof L.onsets === 'object' ? L.onsets : {};
  const onsets = {};
  for (const b of BANDS) onsets[b] = pairs(on[b]);
  const dl = (Array.isArray(L.drops) ? L.drops : []).filter((d) => d && isNum(d.t)).slice().sort((a, b) => a.t - b.t);
  const drops = { t: Float64Array.from(dl, (d) => d.t), v: Float32Array.from(dl, (d) => clamp01(isNum(d.strength) ? d.strength : 1)) };
  const builds = (Array.isArray(L.builds) ? L.builds : []).filter((b) => b && isNum(b.t) && isNum(b.end) && b.end > b.t)
    .map((b) => ({ t: b.t, end: b.end })).sort((a, b) => a.t - b.t);
  const m = L.marks && typeof L.marks === 'object' ? L.marks : {};
  const times = (a) => Float64Array.from((Array.isArray(a) ? a : []).filter(isNum).sort((x, y) => x - y));
  const g = L.grid || {};
  const barS = (g.beatsPerBar || 4) * 60 / (isNum(g.bpm) && g.bpm > 0 ? g.bpm : 100);
  return { onsets, drops, builds, bars: times(m.bars), phrases: times(m.phrases), barS,
    known: BANDS.some((b) => onsets[b].t.length > 0) };
}

/**
 * One band right now, 0..1: the strongest of the hits about t, each shaped by `shape` (rise before the hit, 1 on
 * it, a fall after). Looks at the next hit and up to six before. Pure, allocates nothing.
 */
export function hitEnv(list, t, shape) {
  if (!list || !list.t.length) return 0;
  const rise = shape.riseS, fall = shape.fallS;
  let i = lastAtOrBefore(list.t, t + rise), best = 0;
  for (let k = 0; i >= 0 && k < 7; i--, k++) {
    const d = t - list.t[i];
    if (d > fall * 6) break;
    let e;
    if (d < 0) { const u = 1 + d / rise; e = u * u * (3 - 2 * u); } else e = Math.exp(-d / fall);
    const v = list.v[i] * e;
    if (v > best) best = v;
  }
  return clamp01(best);
}

/** 0..1 through the build that holds t (eased, so most of the rise comes near its drop), 0 outside every build. */
export function buildAt(song, t) {
  const B = song.builds;
  for (let i = 0; i < B.length; i++) {
    const b = B[i];
    if (t < b.t) break;
    if (t < b.end) { const u = (t - b.t) / (b.end - b.t); return u * u; }
  }
  return 0;
}

/** 1 on a drop's bar line (as strong as the drop), falling to 0 over DROP.bars bars; 0 before it. Peaks ON it. */
export function dropAt(song, t) {
  const i = lastAtOrBefore(song.drops.t, t);
  if (i < 0) return 0;
  const d = t - song.drops.t[i];
  const len = DROP.bars * song.barS;
  if (d >= len) return 0;
  const u = 1 - d / len;
  return clamp01(song.drops.v[i] * u * u);
}

/**
 * createCrossings(times) -> { step(prev, t, fn) -> count, reset() }. step calls fn(index) for every listed time in
 * (prev, t]. A step back (more than 50 ms) or forward by more than SEEK_S emits nothing: a seek is never a crossing.
 */
export function createCrossings(times) {
  const T = times || new Float64Array(0);
  return {
    step(prev, t, fn) {
      if (!(t > prev) || t < prev - 0.05 || t - prev > SEEK_S) return 0;
      let i = lastAtOrBefore(T, prev) + 1, n = 0;
      for (; i < T.length && T[i] <= t; i++) { fn(i); n++; }
      return n;
    },
  };
}

/**
 * make-level's step: { bars, phrases, drops, builds } from the listed grid (bar lines every beatsPerBar beats, from
 * beat 0), the sections by time (the tune's when there is one), and the analyser's energy of each bar (0..1).
 *   phrases  every DROP.phraseBars bars from the bar where most section starts fall in that count
 *   drops    the start of every section of kind 'drop' (a tune names them by hand); with no such section, the bar
 *            lines where the energy of the next two bars rises 0.18 or more over the four before, on a phrase line;
 *            strength from that rise
 *   builds   before each drop: back to the start of the section before it when that one is a build (at most
 *            DROP.maxBuildBars), else the DROP.minBuildBars bars before it
 */
export function marksOf({ grid, barEnergy = [], sections = null }) {
  const beats = grid && Array.isArray(grid.beats) ? grid.beats : [];
  const per = (grid && grid.beatsPerBar) || 4;
  const bars = [];
  for (let n = 0; n < beats.length; n += per) bars.push(beats[n]);
  const secs = Array.isArray(sections) ? sections : (grid && grid.sections) || [];
  const barOf = (t) => { const i = lastAtOrBefore(bars, t + 1e-3); return i < 0 ? 0 : i; };
  // the phrase lines: the count of four whose start most section starts share
  const votes = new Array(DROP.phraseBars).fill(0);
  for (const s of secs) votes[barOf(s.t) % DROP.phraseBars]++;
  let ph = 0;
  for (let k = 1; k < votes.length; k++) if (votes[k] > votes[ph]) ph = k;
  const phrases = bars.filter((_, i) => i % DROP.phraseBars === ph);
  const E = barEnergy;
  const mean = (a, b) => { let s = 0, n = 0; for (let i = Math.max(0, a); i < Math.min(E.length, b); i++) { s += E[i]; n++; } return n ? s / n : 0; };
  const rise = (b) => mean(b, b + 2) - mean(b - 4, b);
  let dropBars = secs.filter((s) => s.kind === 'drop').map((s) => barOf(s.t));
  if (!dropBars.length) {
    dropBars = [];
    for (let b = 4; b < bars.length - 1; b++) {
      if (b % DROP.phraseBars !== ph || rise(b) < 0.18) continue;
      if (dropBars.length && b - dropBars[dropBars.length - 1] < 2 * DROP.phraseBars) continue;
      dropBars.push(b);
    }
  }
  const r3 = (v) => Math.round(v * 1000) / 1000;
  const drops = dropBars.map((b) => ({ t: bars[b], bar: b, strength: r3(Math.max(0.4, Math.min(1, 0.6 + 1.6 * rise(b)))) }));
  const builds = [];
  for (const d of drops) {
    const before = secs.filter((s) => s.t < d.t - 1e-3).pop();
    let from = d.bar - DROP.minBuildBars;
    if (before && before.kind === 'build') from = Math.max(barOf(before.t), d.bar - DROP.maxBuildBars);
    const last = builds.length ? builds[builds.length - 1] : null;
    if (last && bars[Math.max(0, from)] < last.end) from = barOf(last.end);
    if (from < d.bar && from >= 0) builds.push({ t: bars[from], end: d.t, bars: d.bar - from });
  }
  return { bars, phrases, drops, builds };
}

/**
 * The known-ahead fields of cut.energy at the eye time t, written into out: snare, hat, build, drop, and kickHit
 * (the listed kicks' envelope, which index.js joins to the grid's pulse). Nothing allocates.
 */
export function songEnergyAt(song, t, out) {
  out.snare = hitEnv(song.onsets.snare, t, SHAPE.snare);
  out.hat = hitEnv(song.onsets.hat, t, SHAPE.hat);
  out.kickHit = hitEnv(song.onsets.kick, t, SHAPE.kick);
  out.build = buildAt(song, t);
  out.drop = dropAt(song, t);
  return out;
}

/**
 * createSongEvents(song) -> { step(prev, t, sections, emit) }: emits, for the eye clock moving from prev to t,
 * 'onset' { band, t, strength } for every listed hit crossed, 'drop' { t, strength } for every drop, and 'section'
 * { index, kind, energy, t } for every section start crossed, in time order within each kind. A seek emits nothing.
 */
export function createSongEvents(song) {
  const cross = {};
  for (const b of BANDS) cross[b] = createCrossings(song.onsets[b].t);
  const drops = createCrossings(song.drops.t);
  let secTimes = null, secList = null, secX = null;
  return {
    step(prev, t, sections, emit) {
      let n = 0;
      for (const b of BANDS) {
        const L = song.onsets[b];
        n += cross[b].step(prev, t, (i) => emit('onset', { band: b, t: L.t[i], strength: L.v[i] }));
      }
      if (sections !== secList) {
        secList = sections;
        secTimes = Float64Array.from((sections || []).map((s) => s.t));
        secX = createCrossings(secTimes);
      }
      n += secX.step(prev, t, (i) => { const s = secList[i]; emit('section', { index: i, kind: s.kind, energy: Number.isFinite(s.energy) ? s.energy : 0.5, t: s.t }); });
      n += drops.step(prev, t, (i) => emit('drop', { t: song.drops.t[i], strength: song.drops.v[i] }));
      return n;
    },
  };
}
