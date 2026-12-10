/* ============================================================================
 * dome/cut/sync/level.js - reading a level file (lane SYNC). Pure: no three.js,
 * no DOM; node tests import it bare.
 *
 * A level is the analyser's `cut-level/2` file (C:/wt-vr-kit/deepcut/analyze/
 * README.md; a `cut-level/1` file is still read): the beat grid, the sections,
 * what each beat sounds like, the band curves at a fixed rate and the spawn plan,
 * and in /2 the hits of three bands, the drops, the builds and the bar and phrase
 * lines (read by song.js). This file checks one, and reads the sound "right now"
 * out of it for cut.energy:
 *
 *   level, bass, mid, high   the file's curves at the time, between two points;
 *   kick                     NOT the curve: a pulse built from the grid itself,
 *                            so it is known ahead. It eases in over KICK.riseS
 *                            before each beat, peaks ON the beat and falls away
 *                            over KICK.fallS, as tall as that beat's own kick
 *                            (the analyser's per-beat read), and lower where the
 *                            analyser was not sure of the beat. A pulse that
 *                            starts on the beat reads late in a headset.
 * ==========================================================================*/

import { PLAY, beatCount, beatTime } from '../core/contract.js';
import { LEVEL_FORMATS, BANDS as HIT_BANDS } from './song.js';
import { inPlanLimit, FACE_LIMIT } from './plan.js';

export const LEVEL_FORMAT = 'cut-level/2';
export const KICK = Object.freeze({ riseS: 0.08, fallS: 0.17, floor: 0.35, unsure: 0.45 });
const BANDS = Object.freeze(['level', 'kick', 'bass', 'mid', 'high']);

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
const isNum = (v) => typeof v === 'number' && Number.isFinite(v);

/**
 * Check a parsed level file. Returns { ok: true, level } with the level as read, or { ok: false, why }.
 * What is checked is what the page relies on: the format name, a sorted listed grid, sections by time, curves of
 * one length, and a plan whose every time and place the contract allows.
 */
export function checkLevel(obj) {
  const bad = (why) => ({ ok: false, why });
  if (!obj || typeof obj !== 'object') return bad('not an object');
  if (!LEVEL_FORMATS.includes(obj.format)) return bad('format is not ' + LEVEL_FORMATS.join(' or '));
  const g = obj.grid;
  if (!g || !isNum(g.bpm) || g.bpm < 30 || g.bpm > 300) return bad('grid.bpm');
  if (g.beats != null) {
    if (!Array.isArray(g.beats) || g.beats.length < 2) return bad('grid.beats');
    for (let i = 0; i < g.beats.length; i++) {
      if (!isNum(g.beats[i]) || (i && g.beats[i] <= g.beats[i - 1])) return bad('grid.beats not rising at ' + i);
    }
  } else if (!isNum(g.offset)) return bad('grid.offset');
  if (!Array.isArray(g.sections)) return bad('grid.sections');
  for (let i = 0; i < g.sections.length; i++) {
    const s = g.sections[i];
    if (!s || !isNum(s.t) || typeof s.kind !== 'string' || (i && s.t < g.sections[i - 1].t)) return bad('grid.sections at ' + i);
  }
  const c = obj.curves;
  if (c != null) {
    if (!isNum(c.rate) || c.rate <= 0) return bad('curves.rate');
    let len = -1;
    for (const k of BANDS) {
      if (!Array.isArray(c[k])) return bad('curves.' + k);
      if (len < 0) len = c[k].length; else if (c[k].length !== len) return bad('curves differ in length');
    }
  }
  // cut-level/2: the hits, the drops, the builds and the marks, each in time order
  if (obj.onsets != null) {
    if (typeof obj.onsets !== 'object') return bad('onsets');
    for (const k of HIT_BANDS) {
      const list = obj.onsets[k];
      if (list == null) continue;
      if (!Array.isArray(list)) return bad('onsets.' + k);
      for (let i = 0; i < list.length; i++) {
        const p = list[i];
        if (!Array.isArray(p) || !isNum(p[0]) || !isNum(p[1]) || p[1] < 0 || p[1] > 1 || (i && p[0] < list[i - 1][0])) return bad('onsets.' + k + ' at ' + i);
      }
    }
  }
  for (const key of ['drops', 'builds']) {
    const list = obj[key];
    if (list == null) continue;
    if (!Array.isArray(list)) return bad(key);
    for (let i = 0; i < list.length; i++) {
      const d = list[i];
      if (!d || !isNum(d.t) || (i && d.t < list[i - 1].t)) return bad(key + ' at ' + i);
      if (key === 'builds' && !(isNum(d.end) && d.end > d.t)) return bad('builds at ' + i + ': no end');
    }
  }
  if (obj.marks != null) {
    for (const key of ['bars', 'phrases']) {
      const list = obj.marks[key];
      if (list == null) continue;
      if (!Array.isArray(list) || list.some((v, i) => !isNum(v) || (i && v < list[i - 1]))) return bad('marks.' + key);
    }
  }
  if (obj.plan != null) {
    if (!Array.isArray(obj.plan)) return bad('plan');
    for (let i = 0; i < obj.plan.length; i++) {
      const why = checkBubble(obj.plan[i]);
      if (why) return bad('plan[' + i + ']: ' + why);
    }
  }
  return { ok: true, level: obj };
}

/** Why a plan entry breaks the contract, or '' when it keeps it. */
export function checkBubble(b) {
  if (!b || !isNum(b.at) || !isNum(b.popAt) || !isNum(b.az) || !isNum(b.el)) return 'numbers missing';
  if (b.at > b.popAt) return 'appears after its pop beat';
  // round 6 (lane TUNE): a plan's own places spread over the whole video's face (plan.js FACE_LIMIT), wider and taller
  // than the seated window, which still holds every hand-made aim
  if (!inPlanLimit(b.az, b.el)) return Math.abs(b.az) > Math.max(PLAY.spawnAzDeg, FACE_LIMIT.azDeg) ? 'az outside the play window' : 'el outside the play window';
  // round 4 (lane SHOOT, an additive seam): a bubble that is not a flash carries no cards, a lone card at most its own
  // arrival at the edge
  if (b.type === 'card' || (b.kind != null && b.kind !== 'flash')) {
    const list = b.cards == null ? [] : b.cards;
    if (!Array.isArray(list) || list.length > (b.type === 'card' ? 1 : 0)) return 'cards on a target that throws none';
    for (const c of list) {
      if (!c || !isNum(c.cutAt) || !isNum(c.az) || !isNum(c.el)) return 'card numbers missing';
      if (c.cutAt - b.popAt < PLAY.cardFlightS - 1e-6) return 'a card has less than the least flight time';
      if (Math.abs(c.az) > PLAY.strikeAzDeg || c.el < PLAY.strikeElDeg[0] || c.el > PLAY.strikeElDeg[1]) return 'a card lands outside the strike zone';
    }
    return '';
  }
  if (!Array.isArray(b.cards) || b.cards.length < PLAY.cardsPerBubble[0] || b.cards.length > PLAY.cardsPerBubble[1]) return 'wrong number of cards';
  for (const c of b.cards) {
    if (!c || !isNum(c.cutAt) || !isNum(c.az) || !isNum(c.el)) return 'card numbers missing';
    if (c.cutAt - b.popAt < PLAY.cardFlightS - 1e-6) return 'a card has less than the least flight time';
    if (Math.abs(c.az) > PLAY.strikeAzDeg || c.el < PLAY.strikeElDeg[0] || c.el > PLAY.strikeElDeg[1]) return 'a card lands outside the strike zone';
  }
  return '';
}

/** A curve (whole numbers 0..100 at `rate` a second) read at time t, between its two nearest points. 0..1. Pure. */
export function curveAt(arr, rate, t) {
  if (!arr || !arr.length) return 0;
  const x = t * rate;
  if (x <= 0) return arr[0] / 100;
  const i = Math.floor(x);
  if (i >= arr.length - 1) return arr[arr.length - 1] / 100;
  const u = x - i;
  return (arr[i] * (1 - u) + arr[i + 1] * u) / 100;
}

/** The pulse's shape about a beat: d = seconds from the beat (negative before). 0..1, 1 on the beat. Pure. */
export function kickShape(d) {
  if (d < 0) {
    if (d <= -KICK.riseS) return 0;
    const u = 1 + d / KICK.riseS;
    return u * u * (3 - 2 * u);
  }
  return Math.exp(-d / KICK.fallS);
}

/** How tall beat n's pulse is: its own kick over a floor, lower where the analyser was not sure of the beat. Pure. */
export function kickHeight(beat, n) {
  if (!beat || !beat.kick || n < 0 || n >= beat.kick.length) return 0.7;
  const h = KICK.floor + (1 - KICK.floor) * clamp01(beat.kick[n]);
  return beat.sure && beat.sure[n] === 0 ? h * KICK.unsure : h;
}

/** The kick right now from the grid: the taller of the pulse falling from the last beat and rising to the next. Pure. */
export function kickAt(grid, beat, t) {
  const c = beatCount(grid, t);
  const prev = c > 0 ? beatTime(grid, c - 1) : null;
  const next = beatTime(grid, c);
  let v = 0;
  if (prev != null) v = kickHeight(beat, c - 1) * kickShape(t - prev);
  if (next != null) { const w = kickHeight(beat, c) * kickShape(t - next); if (w > v) v = w; }
  return clamp01(v);
}

/**
 * The file's sound at time t, written into out = { level, kick, bass, mid, high } (the shape of cut.energy).
 * grid is the grid in force (the level's own). Nothing allocates.
 */
export function energyAt(level, grid, t, out) {
  const c = level && level.curves;
  if (c) {
    out.level = curveAt(c.level, c.rate, t);
    out.bass = curveAt(c.bass, c.rate, t);
    out.mid = curveAt(c.mid, c.rate, t);
    out.high = curveAt(c.high, c.rate, t);
  } else { out.level = 0; out.bass = 0; out.mid = 0; out.high = 0; }
  out.kick = kickAt(grid, level && level.beat, t);
  return out;
}

/**
 * Where t sits among the sections: { index, kind, energy, since (s since it began), until (s to the next, Infinity
 * for the last), next (the next kind or null) }, written into out. index -1 before the first section. Nothing allocates.
 */
export function sectionState(sections, t, out) {
  let i = -1;
  for (let k = 0; k < sections.length; k++) { if (sections[k].t <= t) i = k; else break; }
  out.index = i;
  if (i < 0) {
    out.kind = 'intro'; out.energy = 0; out.since = 0;
    out.until = sections.length ? sections[0].t - t : Infinity; out.next = sections.length ? sections[0].kind : null;
    return out;
  }
  const s = sections[i], n = sections[i + 1];
  out.kind = s.kind; out.energy = isNum(s.energy) ? s.energy : 0.5; out.since = t - s.t;
  out.until = n ? n.t - t : Infinity; out.next = n ? n.kind : null;
  return out;
}
