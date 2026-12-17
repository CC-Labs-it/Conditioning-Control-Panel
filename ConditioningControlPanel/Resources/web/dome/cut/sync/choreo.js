/* ============================================================================
 * dome/cut/sync/choreo.js - the choreographer (lane CHOREO, pass 30). Pure: no
 * three.js, no DOM; node imports it bare. Deterministic for the same input.
 *
 * The owner: "atm the levels we made are quite random, even tho they should
 * synch to music". Every target already ripens on a beat (sync/plan.js,
 * sync/deal.js); what read as random was everything else: WHERE a target
 * appears (an even seeded spread blind to the music), WHICH type it is (a
 * quota), and a phrase that returns getting a different deal each time. This
 * file takes a plan whose TIMES are settled (after dealPlan's density work) and
 * re-chooses places, types, kinds and the special cards so the level reads as
 * written for the song:
 *
 *   choreograph({ level, plan, grid, beats, per, duration, difficulty, id, face, seed }) -> plan
 *
 *   - THE SONG'S SHAPE (songShape). Phrases and their motifs from the level's
 *     `phrases` (cut-level/3), else derived: the phrase lines of marks.phrases
 *     (else every four bars), each phrase described by its per-beat kick,
 *     snare and hat pattern and its energy, phrases that agree on
 *     CHOREO.motifMatch of their beats sharing a motif. The finale from
 *     `finale`, else the last drop section. Scene cuts (`cuts`), voice spans
 *     (`voice`) and analysis.kind when the level has them.
 *   - A PATTERN VOCABULARY (FIGURES). A phrase is cut into figures of up to
 *     CHOREO.figureBeats beats, a new one at a drop, a section change, a strong
 *     scene cut near a beat and the fill of its last bar: stream (a sweep one
 *     way), answer (left and right in turn), fan (opening from the middle),
 *     stair (rising steps), ring, burst (a tight ring on a fill), wall (rows
 *     across the field on a drop), hold (one target at a time in the middle of
 *     a break) and drift (one long slow arc for a spoken or weak video).
 *   - THE MUSIC PICKS THE PLACE. A figure's anchor sits low for a kick
 *     figure, in the middle for a snare one, high for a hat one; the snare
 *     figure is the answer; the beat's own pan and brightness pull each place
 *     a few degrees (CHOREO.pull).
 *   - MOTIF MEMORY. A phrase whose motif was seen before gets the same
 *     figures, directions, anchors, types and kinds at the same offsets as the
 *     first time, mirrored left to right on every second return. Round 2: the
 *     places are decided in two passes; every phrase whose figures play more
 *     than once is placed first, in time order, a return taking the points the
 *     first time really used (the whole figure moved a quarter cell at a time
 *     when its points are taken, never one target alone); the phrases that play
 *     once walk round what is taken. A figure's cards arrive at the edge as one
 *     formation (its own shape at a single scale), not each drawn in alone.
 *   - THE SHAPE OF THE SONG. A build narrows and climbs toward its drop; a
 *     drop opens with a wall and a flash bubble; a break holds the middle,
 *     narrow (round 2: one slow line of cards up through the middle, no
 *     bubbles among them); the finale plays every figure at its fullest.
 *   - TYPES BY ROLE. Each phrase keeps the number of bubbles the deal gave it
 *     (so the card share, the air and the pools stay as the deal left them),
 *     but they go where they belong: bar lines, drops, strong kicks, voice
 *     spans; flash bubbles at drops and phrase starts (as many as the deal
 *     dealt); barred cards where three kicks run in a row, wild cards on fills,
 *     at the deal's shares (DEAL in sync/deal.js, the same numbers here).
 *   - THE RULES THAT STAND. Never a target nearer than SPREAD.gapDeg to one in
 *     the air with it where any room is left, measured as the seat sees it
 *     (where each target is at the newcomer's appearing and over its first
 *     second, against those still in the far half of their way: CHOREO.seenAt,
 *     farShare, the angle eased as the play lane's flight eases it); a target
 *     whose figure point stays taken walks on, the freest point of a 9 by 9
 *     lattice last. Never more in the air than the
 *     deal allowed (a type change that would is taken back), a bubble only
 *     where its flight ends before the video does, the deal's card share, no
 *     more flash bubbles than it dealt, an entry with an aim never touched.
 *
 * choreoOf(search): the address knob choreo=off (the pass 29 deal as it is) or
 * on (the default). sync/deal.js planToDeal is the one caller.
 * ==========================================================================*/

import { PLAY, DIFFICULTY } from '../core/contract.js';
import { PLAN, KINDS, KICK_NEAR_S, KICK_MIN, SNARE_NEAR_S, SNARE_MIN, SPREAD, FACE_DEFAULT, spreadBox, seeded, seedOf, hitsOnBeats,
  edgeOf, travelEnd, landings } from './plan.js';
import { VARIANTS, isLoneCard } from '../core/variants.js';

export const CHOREO_VERSION = 'choreo/1';

export const CHOREO = Object.freeze({
  phraseBars: 4,          // a phrase when the level lists no phrase lines
  motifGroove: 0.18,      // two derived phrases share a motif when their grooves differ by at most this on average (61 % repeat)
  hatMin: 0.3,            // a hat this strong counts on a beat
  hatNearS: 0.035,        // and this near it
  cutNearS: 0.08,         // a scene cut this near a beat ...
  cutMin: 0.35,           // ... and this strong starts a new figure
  figureBeats: 8,         // a figure lasts at most this many beats
  fillShare: 1.5,         // a phrase's last bar is a fill when it holds this many times the snares and hats of the others' mean
  fillMin: 4,             // and at least this many
  pull: 3,                // degrees the beat's pan and brightness pull a place
  flashGap: 4,            // a flash bubble never within this many bubbles of another (the deal keeps 5 between the ones it adds, its level's own nearer)
  barred: 0.12, barredMost: 0.16, wild: 0.1, specialFromBar: 8,   // sync/deal.js DEAL's shares, the same rules
  farShare: 0.5,          // the gap is kept from targets still in the far half of their way (one nearer floats at arm's length, in front)
  walkTries: 6,           // a target that leaves its figure walks on at most this many cells before the freest cell of the field is used
  farM: 4.3, edgeM: 0.65,  // a target's way, metres from the eye (rules.js farDist, strikeDist): the seen angle's share (round 2)
  holdSway: 3,            // a break's line through the middle sways this many degrees either side (round 2)
  edgeScale: 0.6,         // a figure's cards arrive at the edge as its own shape at this scale at most (round 2)
  edgeBox: Object.freeze({ az: 26, el: Object.freeze([-14, 10]) }),   // where a figure's cards may arrive (inside the strike zone)
  mirrorEvery: 2,         // a returning motif is mirrored on every second return
  seenAt: Object.freeze([0, 0.6, 1.2]),   // the gap is kept at these seconds after a target appears (where each target is seen then)
});

/** The figures, strongest last but one: the order the stats print them in. */
/**
 * Round 4: the key a phrase's script is kept under: its motif, and where any drop falls in it (in beats, rounded), so a
 * motif heard once without its drop and once with it gets two scripts. A drop within half a beat of a phrase's start
 * keys as offset 0; a drop in the phrase's last half beat belongs to the next phrase.
 */
export const PHRASE_EARLY = 0.25;
export function scriptKeys(S) {
  const half = S.beatS * 0.5 + 1e-6;
  return S.phrases.map((P) => {
    const offs = [];
    for (const d of S.drops) if (d >= P.t - half && d < P.end - half) offs.push(Math.max(0, Math.floor((d - P.t) / S.beatS + 0.25)));
    return offs.length ? P.motif + ':drop' + offs.join(',') : String(P.motif);
  });
}

export const FIGURES = Object.freeze(['hold', 'drift', 'stream', 'answer', 'stair', 'fan', 'ring', 'burst', 'wall']);

const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);
const r1 = (v) => Math.round(v * 10) / 10;
const r4 = (v) => Math.round(v * 1e4) / 1e4;
const isNum = (v) => typeof v === 'number' && Number.isFinite(v);
const hasAim = (e) => !!(e && e.aim && Number.isFinite(Number(e.aim.az)) && Number.isFinite(Number(e.aim.el)));
const hidden = (o, k, v) => Object.defineProperty(o, k, { value: v, enumerable: false, configurable: true, writable: true });

/** The address knob: 'off' for choreo=off (or 0), else '1'. Pure. */
export function choreoOf(search) {
  const m = /[?&]choreo=([a-z0-9]+)/i.exec(String(search || ''));
  if (!m) return '1';
  const v = m[1].toLowerCase();
  return v === 'off' || v === '0' ? 'off' : '1';
}

function nearestIndex(list, t) {
  let lo = 0, hi = list.length;
  while (lo < hi) { const m = (lo + hi) >> 1; if (list[m] < t) lo = m + 1; else hi = m; }
  if (lo > 0 && (lo >= list.length || Math.abs(list[lo - 1] - t) <= Math.abs(list[lo] - t))) lo--;
  return Math.max(0, Math.min(list.length - 1, lo));
}
/** How many of a rising list are at or below x. */
function upper(list, x) {
  let lo = 0, hi = list.length;
  while (lo < hi) { const m = (lo + hi) >> 1; if (list[m] <= x) lo = m + 1; else hi = m; }
  return lo;
}
/** The deal's carried grid (sync/deal.js extendBeats, the same arithmetic): whole bars before the first beat, plain beats to the end. */
function extend(beats, beatS, per, duration) {
  const shift = beats[0] > beatS * 0.5 ? Math.ceil(beats[0] / (per * beatS)) * per : 0;
  const list = [];
  for (let i = shift; i > 0; i--) list.push(r4(beats[0] - i * beatS));
  for (const b of beats) list.push(b);
  if (isNum(duration)) for (let t = beats[beats.length - 1] + beatS; t < duration - 1e-6 && list.length < beats.length + 4096; t += beatS) list.push(r4(t));
  return { list, shift };
}
/** The whole beats a bubble flies at a difficulty's pace (sync/deal.js flightBeatsOf). */
function flightBeats(approach) {
  const k = isNum(approach) && approach > 0 ? approach : 1;
  return Math.max(2, Math.round(PLAY.approachBeats * k));
}
/** A section's role: drop, build, break, intro, outro, or steady by its energy. */
function roleOf(s) {
  if (!s) return 'steady';
  const k = String(s.kind || '');
  if (k === 'drop' || k === 'build' || k === 'intro' || k === 'outro') return k;
  if (k === 'break' || k === 'float') return 'break';
  const e = Number(s.energy);
  return isNum(e) ? (e >= 0.7 ? 'drop' : e <= 0.3 ? 'break' : 'steady') : 'steady';
}
const validSpans = (list) => (Array.isArray(list) ? list.filter((v) => v && isNum(v.t) && isNum(v.end) && v.end > v.t).map((v) => ({ t: v.t, end: v.end })) : []);

/**
 * The song's shape as the choreographer reads it, from a cut-level/3 when it has the fields, else derived from the /2
 * fields (or from nothing but the beat and the sections, for a hand or live level). beats: the beat times the deal used.
 * Returns { G, shift, beatS, per, kick, snare, hat, snares, pan, bright, sections, drops, builds, finale, voice, cuts,
 * kind, phrases [{ t, end, n0, len, motif }], barEnergy, from { phrases, finale, kind } }. Pure.
 */
export function songShape({ level = null, grid = null, beats, per = 4, duration }) {
  const beatS = (beats[beats.length - 1] - beats[0]) / (beats.length - 1);
  const dur = isNum(duration) && duration > 0 ? duration : beats[beats.length - 1] + beatS;
  const { list: G, shift } = extend(beats, beatS, per, dur);
  const L = level || {};
  const on = L.onsets || null;
  const kick = hitsOnBeats(G, on && on.kick, KICK_NEAR_S);
  const snare = hitsOnBeats(G, on && on.snare, SNARE_NEAR_S);
  const hat = hitsOnBeats(G, on && on.hat, CHOREO.hatNearS);
  const snares = on && Array.isArray(on.snare) && on.snare.length ? snare : null;
  // the analysis's per-beat stereo side and brightness sit on the level's listed beats (the deal's beats less the shift)
  const pan = new Float32Array(G.length), bright = new Float32Array(G.length).fill(0.5);
  if (L.beat && Array.isArray(L.beat.pan) && L.grid && Array.isArray(L.grid.beats)) {
    for (let n = 0; n < G.length; n++) {
      const k = n - shift;
      if (k < 0 || k >= L.beat.pan.length || k >= beats.length) continue;
      if (isNum(L.beat.pan[k])) pan[n] = clamp(L.beat.pan[k], -1, 1);
      if (Array.isArray(L.beat.bright) && isNum(L.beat.bright[k])) bright[n] = clamp(L.beat.bright[k], 0, 1);
    }
  }
  const secList = (grid && Array.isArray(grid.sections) && grid.sections.length ? grid.sections : L.grid && Array.isArray(L.grid.sections) ? L.grid.sections : [])
    .filter((s) => s && isNum(s.t)).map((s) => ({ t: s.t, kind: s.kind, energy: s.energy, role: roleOf(s) }));
  // drops: the level's, and every drop section's start
  const drops = [];
  if (Array.isArray(L.drops)) for (const d of L.drops) if (d && isNum(d.t)) drops.push(d.t);
  for (const s of secList) if (s.role === 'drop' && s.t > 1e-3) drops.push(s.t);
  drops.sort((a, b) => a - b);
  for (let i = drops.length - 1; i > 0; i--) if (drops[i] - drops[i - 1] < beatS) drops.splice(i, 1);
  let builds = validSpans(L.builds);
  if (!builds.length) for (let i = 0; i < secList.length; i++) if (secList[i].role === 'build') builds.push({ t: secList[i].t, end: i + 1 < secList.length ? secList[i + 1].t : dur });
  // the finale: the level's, else the last drop section to the next section
  let finale = null, finaleFrom = 'none';
  if (L.finale && isNum(L.finale.t) && isNum(L.finale.end) && L.finale.end > L.finale.t) { finale = { t: L.finale.t, end: L.finale.end }; finaleFrom = 'level'; }
  else for (let i = secList.length - 1; i >= 0; i--) if (secList[i].role === 'drop') { finale = { t: secList[i].t, end: i + 1 < secList.length ? secList[i + 1].t : dur }; finaleFrom = 'derived'; break; }
  const voice = validSpans(L.voice);
  const cuts = Array.isArray(L.cuts) ? L.cuts.filter((c) => Array.isArray(c) && isNum(c[0])).map((c) => [c[0], isNum(c[1]) ? c[1] : 1]) : [];
  const kind = L.analysis && ['beat', 'weak', 'spoken'].includes(L.analysis.kind) ? L.analysis.kind : 'beat';
  // the energy of each bar of G: the level's loudness curve, else its sections' energy
  const bars = Math.max(1, Math.ceil((G.length - shift) / per) + Math.ceil(shift / per));
  const barEnergy = new Float32Array(bars + 1);
  const curve = L.curves && Array.isArray(L.curves.level) && isNum(L.curves.rate) && L.curves.rate > 0 ? L.curves : null;
  const secAt = (t) => { let s = null; for (const x of secList) { if (x.t <= t + 1e-6) s = x; else break; } return s; };
  for (let b = 0; b <= bars; b++) {
    const n0 = shift + (b - Math.ceil(shift / per)) * per;
    const t0 = G[clamp(n0, 0, G.length - 1)], t1 = t0 + per * beatS;
    if (curve) {
      let sum = 0, c = 0;
      for (let i = Math.max(0, Math.floor(t0 * curve.rate)); i < Math.min(curve.level.length, Math.ceil(t1 * curve.rate)); i++) { sum += Number(curve.level[i]) || 0; c++; }
      barEnergy[b] = c ? sum / c / 100 : 0;
    } else { const s = secAt(t0); barEnergy[b] = s && isNum(s.energy) ? s.energy : 0.5; }
  }
  const barOfT = (t) => clamp(Math.floor((nearestIndex(G, t) - shift) / per) + Math.ceil(shift / per), 0, bars);
  // the phrases: the level's (cut-level/3), else the phrase lines, else every CHOREO.phraseBars bars
  let phrases = [], phrasesFrom = 'derived';
  const P3 = Array.isArray(L.phrases) ? L.phrases.filter((p) => p && isNum(p.t) && isNum(p.end) && p.end > p.t && Number.isInteger(p.motif) && p.motif >= 0) : [];
  if (P3.length) {
    phrasesFrom = 'level';
    let top = 0;
    for (const p of P3) top = Math.max(top, p.motif + 1);
    if (P3[0].t > beatS * 0.5) phrases.push({ t: 0, end: P3[0].t, motif: top++ });
    for (let i = 0; i < P3.length; i++) phrases.push({ t: P3[i].t, end: i + 1 < P3.length ? Math.max(P3[i].end, P3[i + 1].t) : Math.max(P3[i].end, dur), motif: P3[i].motif });
    for (let i = 0; i + 1 < phrases.length; i++) phrases[i].end = phrases[i + 1].t;
  } else {
    let lines = L.marks && Array.isArray(L.marks.phrases) ? L.marks.phrases.filter(isNum) : [];
    if (lines.length < 2) { lines = []; for (let n = shift; n < G.length; n += CHOREO.phraseBars * per) lines.push(G[n]); }
    if (lines[0] > beatS * 0.5) lines.unshift(0);
    for (let i = 0; i < lines.length; i++) if (lines[i] < dur - 1e-6) phrases.push({ t: lines[i], end: i + 1 < lines.length ? Math.min(dur, lines[i + 1]) : dur, motif: -1 });
    // the motifs: each phrase's groove (how often a kick, a snare and a hat falls on each beat of its bars), its length,
    // its section's role and energy; a phrase joins the first earlier motif of the same length, role and energy whose
    // groove differs by at most CHOREO.motifGroove on average (an exact beat-by-beat match repeats under one phrase in
    // twenty on the 48 levels: the hits the analyser lists are too noisy for it)
    const reps = [];
    for (const p of phrases) {
      const n0 = nearestIndex(G, p.t), n1 = Math.max(n0 + 1, nearestIndex(G, p.end));
      const prof = new Float32Array(3 * per);
      for (let n = n0; n < n1; n++) { const q = (n - n0) % per; prof[q] += kick[n] >= KICK_MIN ? 1 : 0; prof[per + q] += snare[n] >= SNARE_MIN ? 1 : 0; prof[2 * per + q] += hat[n] >= CHOREO.hatMin ? 1 : 0; }
      const bars = Math.max(1, (n1 - n0) / per);
      for (let q = 0; q < prof.length; q++) prof[q] /= bars;
      const sec = secAt(p.t + 1e-3);
      const role = roleOf(sec), eClass = Math.min(2, Math.floor((sec && isNum(sec.energy) ? sec.energy : 0.5) * 3));
      let hit = null;
      for (const r of reps) {
        if (r.len !== n1 - n0 || r.role !== role || r.eClass !== eClass) continue;
        let d = 0;
        for (let q = 0; q < prof.length; q++) d += Math.abs(prof[q] - r.prof[q]);
        if (d / prof.length <= CHOREO.motifGroove + 1e-9) { hit = r; break; }
      }
      if (!hit) { hit = { prof, role, eClass, len: n1 - n0, motif: reps.length }; reps.push(hit); }
      p.motif = hit.motif;
    }
  }
  for (const p of phrases) { p.n0 = nearestIndex(G, p.t); p.len = Math.max(1, Math.round((p.end - p.t) / beatS)); }
  return { G, shift, beatS, per, kick, snare, hat, snares, pan, bright, sections: secList, drops, builds, finale, voice, cuts, kind,
    phrases, barEnergy, barOfT, secAt, from: { phrases: phrasesFrom, finale: finaleFrom, kind: L.analysis && L.analysis.kind ? 'level' : 'default' } };
}

/**
 * The k-th cell of a figure's walk over the field's lattice (C columns, the ones the figure's width uses, by R rows;
 * neighbouring cells about 10 to 12 degrees apart on a portrait picture, so the eye reads the shape and the gap holds):
 *   stream  a sweep across one row, the next sweep a row on (up, or down for a hat figure)
 *   answer  left and right in turn, a row on every pair (a snare figure)
 *   stair   one column and one row on each step, rising
 *   fan     the middle, then a pair either side and higher, then the widest pair higher still (a kick figure)
 *   ring    eight round the middle cell
 *   burst   a point to one side and four round it (a fill)
 *   wall    a row filled from the middle outward, then the next row (a drop)
 *   hold    the middle column, its middle cell and the two beside it (a break)
 *   drift   round the rim of the whole field, one cell a target (a spoken or weak video)
 * c: the figure (dir mirrors it left to right, up the way its rows run, rs its anchor row 0..1, cs a burst's side).
 * Writes out { col, row }.
 */
function figureCell(fig, k, c, C, R, out) {
  const d = c.dir, up = c.up;
  const ar = Math.round(c.rs * (R - 1)), ac = Math.round(((c.cs + 1) / 2) * (C - 1)), mc = Math.floor((C - 1) / 2);
  const side = (col) => (d > 0 ? col : C - 1 - col);
  let col = 0, row = ar;
  switch (fig) {
    case 'stream': col = side(k % C); row = ar + Math.floor(k / C) * up; break;
    case 'answer': col = side((k % 2) * (C - 1)); row = ar + Math.floor(k / 2) * up; break;
    case 'stair': col = side(k % C); row = ar + (k % R) * up; break;
    case 'fan': {
      const j = k % 5, w = (j + 1) >> 1, s = j % 2 ? 1 : -1;
      col = clamp(mc + d * s * w, 0, C - 1); row = ar + w + Math.floor(k / 5) * up;
      break;
    }
    case 'ring': {
      const RING = [[0, 1], [1, 1], [1, 0], [1, -1], [0, -1], [-1, -1], [-1, 0], [-1, 1]];
      const o = RING[(d > 0 ? k : 8 - (k % 8)) % 8];
      col = clamp(clamp(mc, 1, C - 2) + o[0], 0, C - 1); row = clamp(ar, 1, R - 2) + o[1];
      break;
    }
    case 'burst': {
      const B = [[0, 0], [1, 1], [-1, 1], [1, -1], [-1, -1]];
      const o = B[k % 5], sh = Math.floor(k / 5);
      col = clamp(ac + o[0] * d, 0, C - 1); row = ar + o[1] + sh * up;
      break;
    }
    case 'wall': {
      // a row filled from the middle outward, then the row above
      const j = k % C, w = (j + 1) >> 1, s = j % 2 ? 1 : -1;
      col = clamp(mc + d * s * w + (C % 2 === 0 && j === 0 ? 0 : 0), 0, C - 1); row = ar + Math.floor(k / C) * up;
      break;
    }
    case 'hold': { const H3 = [0, 1, -1]; col = mc + (C % 2 === 0 ? (k % 2) : 0); row = ar + H3[k % 3]; break; }
    case 'drift': default: {
      // round the rim of the field, one cell a target
      const P = 2 * (C - 1) + 2 * (R - 1);
      let q = ((d > 0 ? k : -k) % P + P) % P;
      if (q < C - 1) { col = q; row = 0; } else if ((q -= C - 1) < R - 1) { col = C - 1; row = q; } else if ((q -= R - 1) < C - 1) { col = C - 1 - q; row = R - 1; } else { q -= C - 1; col = 0; row = R - 1 - q; }
      break;
    }
  }
  row = ((row % R) + R) % R;
  out.col = col; out.row = row;
  return out;
}

/** Where a target placed at (az, el) is seen at time t, and how far along its way it is (out.e, the share of the
 *  distance): a bubble hangs far out most of its way (play/rules.js approachShare) and comes in to its edge at g; a card
 *  eases out toward its edge by its arrival (rules.js cardPath, 1 - (1 - u)^2). Round 2: the angle as the seat sees
 *  it, a point on the straight way from far out (about CHOREO.farM) to arm's length (CHOREO.edgeM), so it barely moves
 *  while far and swings in at the end. Degrees, written to out. */
export function seenAt(q, t, out) {
  const end = q.bubble ? q.g : q.cut;
  const u = clamp((t - q.a) / Math.max(1e-3, end - q.a), 0, 1);
  let e;
  if (q.bubble) { const v = u * u * u * u; e = 1 - (1 - v) * (1 - v); } else e = 1 - (1 - u) * (1 - u);
  const w = (e * CHOREO.edgeM) / Math.max(1e-6, (1 - e) * CHOREO.farM + e * CHOREO.edgeM);
  const edge = edgeOf(q.az, q.el);
  out.az = q.az + (edge.az - q.az) * w; out.el = q.el + (edge.el - q.el) * w; out.e = e;
  return out;
}

/**
 * choreograph({ level, plan, grid, beats, per, duration, difficulty, id, face, seed, forced }) -> the plan with its
 * places, types, kinds and special cards chosen by the song (see the header). plan: the dealt plan, sorted by at;
 * beats: the beat times it was dealt on; forced: the `variant=` switch (core/variants.js), honoured as the deal does.
 * Times never change; an entry with an aim is the same object. Each entry it writes carries the figure it belongs to
 * as a hidden `fig` (with `motif`, `back` when its phrase returned and `mirror`), for the probe and the stats. Pure.
 */
export function choreograph({ level = null, plan, grid = null, beats, per = 4, duration = null, difficulty = 'easy', id = 'track', face = FACE_DEFAULT, seed = null, forced = null }) {
  if (!Array.isArray(plan) || plan.length < 2 || !Array.isArray(beats) || beats.length < 8) return plan;
  const D = DIFFICULTY[difficulty] || DIFFICULTY.easy;
  const S = songShape({ level, grid, beats, per, duration });
  const { G, shift, beatS } = S;
  if (!(beatS > 0)) return plan;
  const dur = isNum(duration) && duration > 0 ? duration : beats[beats.length - 1] + beatS;
  const rnd = seeded(seed != null ? seed >>> 0 : seedOf('choreo:' + id + ':' + difficulty));
  const box = spreadBox(face || FACE_DEFAULT);
  const W = box.az, H = box.hi - box.lo, mid = (box.lo + box.hi) / 2;
  const flight = flightBeats(D.approach) * beatS;
  const lastEnd = dur - PLAN.tailS;
  const half = Math.floor(D.inAir / 2);
  const N = plan.length;

  // ---- 1. every entry's beat, phrase and offset in it
  const free = new Uint8Array(N);
  const at = new Float64Array(N), pop = new Float64Array(N), nb = new Int32Array(N), ph = new Int32Array(N), rel = new Float64Array(N);
  const starts = S.phrases.map((p) => p.t);
  for (let i = 0; i < N; i++) {
    const e = plan[i];
    at[i] = Number(e && e.at); pop[i] = Number(e && e.popAt);
    free[i] = e && !hasAim(e) && isNum(at[i]) && isNum(pop[i]) && isNum(e.az) && isNum(e.el) && (e.type === 'card' || e.type === 'bubble') ? 1 : 0;
    nb[i] = isNum(pop[i]) ? nearestIndex(G, pop[i]) : 0;
    // round 4: a target within a quarter beat before a phrase's start belongs to that phrase (a measured phrase line
    // and the beat grid differ by a few milliseconds, and a drop's first target must not fall in the phrase before)
    ph[i] = Math.max(0, upper(starts, pop[i] + beatS * PHRASE_EARLY) - 1);
    rel[i] = isNum(pop[i]) ? (pop[i] - S.phrases[ph[i]].t) / beatS : 0;
  }
  const inSpan = (list, t) => list.some((s) => t >= s.t - 1e-6 && t < s.end - 1e-6);
  const nearDrop = (t) => S.drops.some((d) => Math.abs(d - t) <= beatS * 0.5 + 1e-6);
  const inFinale = (t) => !!S.finale && t >= S.finale.t - 1e-6 && t < S.finale.end - 1e-6;
  const onBeat = (i) => Math.abs(G[nb[i]] - pop[i]) <= beatS * 0.2;
  const barLine = (i) => onBeat(i) && ((nb[i] - shift) % per + per) % per === 0;

  // ---- 2. the scripts: a motif's figures, made the first time it plays, taken again when it returns
  const scripts = new Map();   // motif -> { chunks: [{ off, len, fig, dir, az, el, A, phase, fill }], typeAt: Map, kindAt: Map }
  const occ = new Int32Array(S.phrases.length);
  const mirrorOf = new Uint8Array(S.phrases.length), backOf = new Uint8Array(S.phrases.length);
  const seen = new Map();
  let prevFig = null, prevDir = rnd() < 0.5 ? 1 : -1;
  const buildAt = (t) => S.builds.find((b) => t >= b.t - 1e-6 && t < b.end - 1e-6) || null;
  const rawCount = (list, a, b) => { if (!Array.isArray(list)) return 0; let c = 0; for (const h of list) if (h[0] >= a && h[0] < b) c++; return c; };
  const on = level && level.onsets ? level.onsets : null;
  // a phrase holding a drop keeps its own script for its motif, keyed by where the drop falls in it (so every drop opens
  // on its wall wherever it falls in the phrase, and the drop's returns get the drop's figures back)
  const skey = scriptKeys(S);
  for (let p = 0; p < S.phrases.length; p++) {
    const P = S.phrases[p];
    const k = seen.get(skey[p]) || 0;
    seen.set(skey[p], k + 1);
    occ[p] = k; backOf[p] = k > 0 ? 1 : 0;
    mirrorOf[p] = k > 0 && k % CHOREO.mirrorEvery === 0 ? 1 : 0;
    if (scripts.has(skey[p])) continue;
    // where a new figure starts: the phrase's start, a drop, a section change, a strong cut near a beat, the fill
    const bounds = new Set([0]);
    const offOf = (t) => Math.round((t - P.t) / beatS);
    // round 4: a drop's beat in the phrase (a drop just after a beat counts from that beat), and no scene cut starts a
    // new figure inside the drop's wall: the wall holds its whole figure
    const dropOffs = new Set();
    for (const d of S.drops) if (d >= P.t - beatS * 0.5 && d < P.end - beatS * 0.5) dropOffs.add(Math.max(0, Math.floor((d - P.t) / beatS + 0.25)));
    for (const o of dropOffs) bounds.add(o);
    for (const s of S.sections) if (s.t > P.t + beatS && s.t < P.end - beatS) bounds.add(offOf(s.t));
    for (const c of S.cuts) {
      if (c[1] < CHOREO.cutMin || c[0] <= P.t + 2 * beatS || c[0] >= P.end - 2 * beatS) continue;
      const n = nearestIndex(G, c[0]);
      if (Math.abs(G[n] - c[0]) <= CHOREO.cutNearS) { const o = n - P.n0; let ok = true; for (const b of bounds) if (Math.abs(b - o) < 2) ok = false; for (const b of dropOffs) if (o > b && o < b + CHOREO.figureBeats) ok = false; if (ok) bounds.add(o); }
    }
    let fillOff = -1;
    if (on && P.len >= 2 * per) {
      const barS = per * beatS, lastB = Math.floor(P.len / per) - 1;
      const cnt = (b) => rawCount(on.snare, P.t + b * barS, P.t + (b + 1) * barS) + rawCount(on.hat, P.t + b * barS, P.t + (b + 1) * barS);
      let others = 0;
      for (let b = 0; b < lastB; b++) others += cnt(b);
      const last = cnt(lastB), mean = lastB > 0 ? others / lastB : 0;
      if (last >= CHOREO.fillMin && last >= CHOREO.fillShare * mean) { fillOff = lastB * per; bounds.add(fillOff); }
    }
    const sorted = [...bounds].filter((b) => b >= 0 && b < P.len).sort((a, b) => a - b);
    const offs = [];
    for (let j = 0; j < sorted.length; j++) {
      const end = j + 1 < sorted.length ? sorted[j + 1] : P.len;
      for (let o = sorted[j]; o < end; o += CHOREO.figureBeats) offs.push([o, Math.min(CHOREO.figureBeats, end - o)]);
    }
    const chunks = [];
    for (const [off, len] of offs) {
      const t0 = P.t + off * beatS;
      const sec = S.secAt(t0), role = roleOf(sec), fin = inFinale(t0);
      // the chunk's music: which band leads it
      let sk = 0, ss = 0, sh = 0;
      for (let n = P.n0 + off; n < Math.min(G.length, P.n0 + off + len); n++) { sk += S.kick[n] >= KICK_MIN ? 1 : 0; ss += S.snare[n] >= SNARE_MIN ? 1 : 0; sh += S.hat[n] >= CHOREO.hatMin ? 1 : 0; }
      const lead = sk + ss + sh === 0 ? 'none' : ss >= sk && ss >= sh ? 'snare' : sh > sk ? 'hat' : 'kick';
      let fig;
      if (S.kind !== 'beat') fig = 'drift';
      else if (dropOffs.has(off) || nearDrop(t0)) fig = 'wall';
      else if (off === fillOff) fig = 'burst';
      else if (role === 'break' || role === 'outro') fig = 'hold';
      else if (role === 'build') fig = prevFig === 'stair' ? 'stream' : 'stair';
      else {
        const list = role === 'drop' || fin ? ['fan', 'ring', 'answer', 'stream', 'burst'] : ['answer', 'stream', 'fan', 'stair'];
        let want = lead === 'snare' ? 'answer' : lead === 'hat' ? 'stream' : lead === 'kick' ? 'fan' : list[1];
        if (!list.includes(want)) want = list[0];
        if (want === prevFig) want = list[(list.indexOf(want) + 1) % list.length];
        fig = want;
      }
      const dir = -prevDir;
      // its width (A: the share of the field's columns it uses), its anchor row (rs, 0 low .. 1 high: a kick figure low,
      // a hat one high), the way its rows run (up), and a burst's side (cs)
      let A = role === 'drop' || fin ? 1 : role === 'break' || role === 'outro' ? 0.4 : role === 'intro' ? 0.75 : 0.85;
      let rs = lead === 'kick' ? 0.2 : lead === 'hat' ? 0.75 : 0.45;
      let up = lead === 'hat' ? -1 : 1;
      const b = role === 'build' ? buildAt(t0) || (sec ? { t: sec.t, end: S.sections[S.sections.indexOf(sec) + 1] ? S.sections[S.sections.indexOf(sec) + 1].t : dur } : null) : null;
      if (b) { const pr = clamp((t0 - b.t) / Math.max(beatS, b.end - b.t), 0, 1); A = 1 - 0.5 * pr; rs = 0.1 + 0.6 * pr; up = 1; }
      if (fig === 'hold') rs = 0.5;
      if (fig === 'wall') rs = 0.25;
      const cs = fig === 'burst' ? dir * 0.6 : 0;
      chunks.push({ off, len, fig, dir, up, rs, cs, A, fill: off === fillOff, step: 0 });
      prevFig = fig; prevDir = dir;
    }
    scripts.set(skey[p], { chunks, typeAt: new Map(), kindAt: new Map(), base: new Map(), first: p });
  }
  const chunkOf = (i) => {
    const sc = scripts.get(skey[ph[i]]);
    let c = sc.chunks[0], ci = 0;
    // a drop's wall also takes the half beat before it (the pickup into the drop)
    for (let j = 0; j < sc.chunks.length; j++) if (sc.chunks[j].off <= rel[i] + (sc.chunks[j].fig === 'wall' ? 0.55 : 0.25)) { c = sc.chunks[j]; ci = j; }
    return { sc, c, ci };
  };
  const eighth = (i) => Math.round(rel[i] * 2);
  // a figure's pace: its walk takes one cell per `unit` eighths of its time (the first time's usual spacing of targets),
  // so a target at the same offset of a returning phrase lands on the same cell whatever else the deal put round it
  {
    const offs = new Map();
    for (let i = 0; i < N; i++) {
      if (!free[i]) continue;
      const { sc, c } = chunkOf(i);
      if (sc.first !== ph[i]) continue;
      if (!offs.has(c)) offs.set(c, []);
      offs.get(c).push(eighth(i) - c.off * 2);
    }
    for (const [c, l] of offs) {
      const d = [];
      for (let j = 1; j < l.length; j++) if (l[j] > l[j - 1]) d.push(l[j] - l[j - 1]);
      d.sort((a, b) => a - b);
      c.unit = d.length ? Math.max(1, d[d.length >> 1]) : 2;
    }
  }

  // ---- 3. the types: each phrase keeps the deal's count of bubbles, placed where bubbles belong
  const type = plan.map((e) => (e ? e.type : null));
  const canBubble = (i) => pop[i] + flight <= lastEnd + 1e-6;
  const cardCut = new Float64Array(N);
  for (let i = 0; i < N; i++) {
    const e = plan[i];
    cardCut[i] = e && e.type === 'card' && e.cards && e.cards[0] && isNum(e.cards[0].cutAt) ? e.cards[0].cutAt : isNum(pop[i]) ? travelEnd(G, nb[i], beatS, per, S.snares) : 0;
  }
  const canCard = (i) => plan[i].type === 'card' || cardCut[i] + PLAN.cardEdgeS <= lastEnd + 1e-6;
  const score = new Float64Array(N);
  const voiceAt = (t) => inSpan(S.voice, t);
  for (let i = 0; i < N; i++) {
    if (!free[i]) continue;
    let s = 0;
    if (barLine(i)) s += 2;
    if (nearDrop(pop[i])) s += 4;
    if (onBeat(i)) s += S.kick[nb[i]]; else s -= 1;
    if (voiceAt(pop[i])) s += 1.5;
    if (inFinale(pop[i])) s += 0.7;
    if (S.kind !== 'beat') { if (S.voice.some((v) => Math.abs(v.t - pop[i]) <= beatS)) s += 3; s += S.barEnergy[S.barOfT(pop[i])]; }
    s += rnd() * 0.01;
    score[i] = s;
  }
  // per phrase (time order), first occurrences first in their phrase: the memory bonus needs the first one's types
  const byPhrase = S.phrases.map(() => []);
  for (let i = 0; i < N; i++) if (free[i]) byPhrase[ph[i]].push(i);
  for (let p = 0; p < S.phrases.length; p++) {
    const E = byPhrase[p];
    if (!E.length) continue;
    const sc = scripts.get(skey[p]);
    const isFirst = sc.first === p;
    let B = 0;
    for (const i of E) if (plan[i].type === 'bubble') B++;
    // round 2: a break's (or an outro's) hold is slow, single and central: cards only, no bubbles among them
    const calm = (i) => chunkOf(i).c.fig === 'hold';
    const order = E.slice().sort((x, y) => {
      const mx = !isFirst && sc.typeAt.get(eighth(x)) === 'bubble' ? 3 : 0, my = !isFirst && sc.typeAt.get(eighth(y)) === 'bubble' ? 3 : 0;
      return (score[y] + my) - (score[x] + mx) || x - y;
    });
    const want = new Set();
    for (const i of order) { if (want.size >= B) break; if (canBubble(i) && !calm(i)) want.add(i); }
    for (const i of E) {
      const t = want.has(i) ? 'bubble' : 'card';
      // pass 31 (LEVELS): a hold's target becomes a card only where a card's float still fits before the end, as any other
      type[i] = t === 'bubble' ? (canBubble(i) ? 'bubble' : plan[i].type) : (canCard(i) ? 'card' : plan[i].type);
    }
    if (isFirst) for (const i of E) sc.typeAt.set(eighth(i), type[i]);
  }
  // the air: a type change never puts more in the air than the deal's own plan had there (or the difficulty's cap)
  const goneT = (i, t) => (t === 'card' ? cardCut[i] + PLAN.cardEdgeS : pop[i] + flight);
  const dealtGone = new Float64Array(N);
  for (let i = 0; i < N; i++) dealtGone[i] = plan[i] && isNum(pop[i]) ? goneT(i, plan[i].type) : at[i];
  const atSorted = Array.from(at).map((v) => (isNum(v) ? v : Infinity)).sort((a, b) => a - b);
  const dealtEnds = Array.from(dealtGone).sort((a, b) => a - b);
  const dealtCount = new Int32Array(N);
  for (let i = 0; i < N; i++) dealtCount[i] = upper(atSorted, at[i] + 1e-9) - upper(dealtEnds, at[i] + 1e-9);
  for (let round = 0; round < 64; round++) {
    const gone = new Float64Array(N);
    for (let i = 0; i < N; i++) gone[i] = isNum(pop[i]) ? goneT(i, type[i]) : at[i];
    const ends = Array.from(gone).sort((a, b) => a - b);
    let changed = false;
    for (let i = 0; i < N; i++) {
      if (!isNum(at[i])) continue;
      const c = upper(atSorted, at[i] + 1e-9) - upper(ends, at[i] + 1e-9);
      if (c <= Math.max(D.inAir, dealtCount[i])) continue;
      // take back the change that lengthened a span over this moment the most
      let best = -1, gain = 0;
      for (let j = i; j >= 0 && at[j] > at[i] - 60; j--) {
        if (!free[j] || type[j] === plan[j].type || !(gone[j] > at[i] + 1e-9)) continue;
        const g = gone[j] - dealtGone[j];
        if (g > gain) { gain = g; best = j; }
      }
      if (best >= 0) { type[best] = plan[best].type; changed = true; }
    }
    if (!changed) break;
  }
  const gone = new Float64Array(N);
  for (let i = 0; i < N; i++) gone[i] = isNum(pop[i]) ? goneT(i, type[i]) : at[i];

  // ---- 4. the kinds: flash bubbles at the drops, then the finale's and the other phrases' starts, as many as the deal
  // dealt; the rest by role, the motif's own kind where its phrase returns
  const bub = [];
  for (let i = 0; i < N; i++) if (type[i] === 'bubble') bub.push(i);
  const kind = new Array(N).fill(null);
  let F = 0;
  for (let i = 0; i < N; i++) if (free[i] && plan[i].type === 'bubble' && plan[i].kind === 'flash') F++;
  const flashAt = new Uint8Array(bub.length);
  for (let b = 0; b < bub.length; b++) { const i = bub[b]; if (!free[i]) { kind[i] = plan[i].kind; if (plan[i].kind === 'flash') flashAt[b] = 1; } }
  const flashFits = (b) => { for (let j = Math.max(0, b - CHOREO.flashGap); j <= Math.min(bub.length - 1, b + CHOREO.flashGap); j++) if (j !== b && flashAt[j]) return false; return true; };
  const firstBubbleIn = (a, z) => { let lo = 0; while (lo < bub.length && pop[bub[lo]] < a - 1e-6) lo++; return lo < bub.length && pop[bub[lo]] < z - 1e-6 && free[bub[lo]] ? lo : -1; };
  const cands = [];
  for (const d of S.drops) cands.push([firstBubbleIn(d - beatS * 0.5, d + per * beatS), 3]);
  for (const P of S.phrases) cands.push([firstBubbleIn(P.t - beatS * 0.25, P.t + per * beatS), inFinale(P.t) ? 2 : 1 + S.barEnergy[S.barOfT(P.t)] * 0.5]);
  cands.sort((x, y) => y[1] - x[1] || x[0] - y[0]);
  for (const [b] of cands) { if (F <= 0) break; if (b < 0 || flashAt[b] || !flashFits(b)) continue; flashAt[b] = 1; kind[bub[b]] = 'flash'; F--; }
  // the deal's flash bubbles left over (its pools): on the bubbles with the best role (a bar line, a strong kick), apart
  if (F > 0) {
    const rest = [];
    for (let b = 0; b < bub.length; b++) if (free[bub[b]] && !flashAt[b]) rest.push(b);
    rest.sort((x, y) => score[bub[y]] - score[bub[x]] || x - y);
    for (const b of rest) { if (F <= 0) break; if (!flashFits(b)) continue; flashAt[b] = 1; kind[bub[b]] = 'flash'; F--; }
  }
  const ROLE_KINDS = { drop: ['glitch', 'subliminal', 'spiral'], build: ['spiral', 'glitch', 'subliminal'], voice: ['subliminal', 'spiral', 'glitch'], calm: ['spiral', 'subliminal', 'glitch'] };
  let prevKind = null;
  for (let b = 0; b < bub.length; b++) {
    const i = bub[b];
    if (kind[i]) { prevKind = kind[i]; continue; }
    const sc = scripts.get(skey[ph[i]]);
    const voiced = voiceAt(pop[i]);
    let k = voiced ? 'subliminal' : sc.first !== ph[i] ? sc.kindAt.get(eighth(i)) : null;
    if (!k || k === 'flash') {
      const role = roleOf(S.secAt(pop[i]));
      const list = voiceAt(pop[i]) ? ROLE_KINDS.voice : role === 'drop' || inFinale(pop[i]) ? ROLE_KINDS.drop : role === 'build' ? ROLE_KINDS.build : ROLE_KINDS.calm;
      const { c } = chunkOf(i);
      const start = Math.abs(rel[i] - c.off) < 0.3;
      k = start && list === ROLE_KINDS.drop ? 'glitch' : list[0];
      if (k === prevKind && !voiced) k = list.find((x) => x !== prevKind) || k;
    }
    kind[i] = k;
    prevKind = k;
    if (sc.first === ph[i] && !sc.kindAt.has(eighth(i))) sc.kindAt.set(eighth(i), k);
  }

  // ---- 5. the special cards: barred where three kicks run in a row, wild on fills, at the deal's shares
  const variant = plan.map((e, i) => (free[i] ? null : e && e.variant ? e.variant : null));
  const lone = [];
  for (let i = 0; i < N; i++) if (type[i] === 'card' && (free[i] ? true : isLoneCard(plan[i]))) lone.push(i);
  const barOf = (i) => Math.floor((nb[i] - shift) / per);
  if (forced === 'off') { /* none */ }
  else if (forced && VARIANTS.includes(forced)) { for (const i of lone) if (free[i]) variant[i] = forced; }
  else if (lone.length) {
    const fromT = G[Math.min(G.length - 1, shift + CHOREO.specialFromBar * per)] - 1e-6;
    const used = new Set();
    for (const i of lone) if (variant[i]) used.add(barOf(i));
    const ok = lone.filter((i) => free[i] && pop[i] >= fromT);
    const endsNow = Array.from(gone).sort((a, b) => a - b);
    const flying = (i) => upper(atSorted, at[i] + 1e-9) - upper(endsNow, at[i] + 1e-9) - 1;
    const kicksRun = (i) => { let c = 0, s = 0; for (let j = 0; j < 3 && nb[i] + j < G.length; j++) { if (S.kick[nb[i] + j] >= KICK_MIN) c++; s += S.kick[nb[i] + j]; } return c + s * 0.3; };
    const fillScore = (i) => {
      const { c } = chunkOf(i);
      let s = c.fill ? 3 : 0;
      if (on) s += 0.5 * (rawCount(on.snare, pop[i] - beatS, pop[i] + beatS) + rawCount(on.hat, pop[i] - beatS, pop[i] + beatS));
      if (S.cuts.some((x) => x[1] >= CHOREO.cutMin && Math.abs(x[0] - pop[i]) <= beatS)) s += 1;
      return s;
    };
    const deal = (want, scoreOf, pass, v) => {
      if (want <= 0 || !ok.length) return;
      const g = ok.length / want;
      let carry = 0;
      for (let q = 0; q < want; q++) {
        const win = ok.slice(Math.floor(q * g), Math.max(Math.floor(q * g) + 1, Math.floor((q + 1) * g)));
        let need = 1 + carry;
        const sorted = win.filter((i) => !variant[i]).sort((x, y) => scoreOf(y) - scoreOf(x) || x - y);
        for (const i of sorted) { if (!need) break; if (used.has(barOf(i)) || !pass(i)) continue; variant[i] = v; used.add(barOf(i)); need--; }
        carry = need;
      }
    };
    const k = lone.length;
    const wantB = Math.min(Math.round(CHOREO.barred * k), Math.floor(CHOREO.barredMost * k)) - lone.filter((i) => variant[i] === 'barred').length;
    deal(wantB, kicksRun, (i) => flying(i) <= half, 'barred');
    deal(Math.round(CHOREO.wild * k) - lone.filter((i) => variant[i] === 'wild').length, fillScore, () => true, 'wild');
  }

  // ---- 6. the places, in two passes (round 2). A figure is a walk over the field's lattice (as many columns as the
  // field holds 9 degrees apart, rows about 10 apart; a figure of width A uses the middle share of the columns), one
  // cell for every `unit` eighths of its time. PASS 1 places every phrase whose motif plays more than once, in time
  // order, so a returning phrase claims its cells before anything else in its time window: the first time keeps the
  // figure's points (the music's pull included) in its script, and every return takes those same points again
  // (mirrored on every second return). Where a point is taken (nearer than SPREAD.gapDeg, as the seat sees it, to a
  // target in the air), the WHOLE figure moves by half a cell or a cell so its shape survives; only a target still
  // blocked after that leaves the figure (the walk on, the freest point of the field last). PASS 2 places the phrases
  // that play once, the same way, round what is taken.
  const C = clamp(Math.floor((2 * W) / 9) + 1, 2, 7), R = clamp(Math.floor(H / 9.5) + 1, 3, 6);
  const stepAz = (2 * W) / (C - 1), stepEl = H / (R - 1);
  let maxSpan = 1;
  for (let i = 0; i < N; i++) if (isNum(at[i]) && isNum(gone[i])) maxSpan = Math.max(maxSpan, gone[i] - at[i]);
  const bucket = new Map();
  const addPlaced = (q) => { const b = Math.floor(q.a); let L = bucket.get(b); if (!L) bucket.set(b, (L = [])); L.push(q); };
  const nearOf = (a, g) => {
    const res = [];
    for (let b = Math.floor(a - maxSpan) - 1; b <= Math.floor(g) + 1; b++) { const L = bucket.get(b); if (L) for (const q of L) if (q.a < g - 1e-9 && q.g > a + 1e-9) res.push(q); }
    return res;
  };
  for (let i = 0; i < N; i++) if (plan[i] && !free[i] && isNum(at[i])) {
    const e = plan[i];
    addPlaced({ az: hasAim(e) ? Number(e.aim.az) : Number(e.az), el: hasAim(e) ? Number(e.aim.el) : Number(e.el), a: at[i], g: gone[i], cut: cardCut[i], bubble: type[i] === 'bubble' });
  }
  const sa = { az: 0, el: 0, e: 0 }, sb = { az: 0, el: 0, e: 0 }, cell = { col: 0, row: 0 };
  const stats = { exact: 0, shifted: 0, skipped: 0, crowded: 0 };
  // the gap as the seat sees it: at the target's appearing and over its first second, against every target in the
  // air then, where each one is by then (a bubble hangs far out most of its way, a card floats in to its edge)
  const dminOf = (i, p, near) => {
    const me = { az: p.az, el: p.el, a: at[i], g: gone[i], cut: cardCut[i], bubble: type[i] === 'bubble' };
    let d = Infinity;
    for (const dt of CHOREO.seenAt) {
      const t = at[i] + dt;
      if (t >= gone[i]) break;
      seenAt(me, t, sa);
      for (const q of near) if (q.a <= t + 1e-9 && q.g > t + 1e-9) { seenAt(q, t, sb); if (sb.e <= CHOREO.farShare) d = Math.min(d, Math.hypot(sa.az - sb.az, sa.el - sb.el)); }
    }
    // the two passes place out of time order: a target already placed that appears after this one keeps its gap from
    // this one at its own appearing (where this one is seen then, if still in the far half of its way)
    for (const q of near) {
      if (!(q.a > at[i] + 1e-9)) continue;
      for (const dt of CHOREO.seenAt) {
        const t = q.a + dt;
        if (t >= q.g || t >= gone[i]) break;
        seenAt(me, t, sa);
        if (sa.e > CHOREO.farShare) continue;
        seenAt(q, t, sb);
        d = Math.min(d, Math.hypot(sa.az - sb.az, sa.el - sb.el));
      }
    }
    return d;
  };
  const inBox = (p) => p.az >= -W - 1e-6 && p.az <= W + 1e-6 && p.el >= box.lo - 1e-6 && p.el <= box.hi + 1e-6;
  const boxed = (p) => ({ az: r1(clamp(p.az, -W, W)), el: r1(clamp(p.el, box.lo, box.hi)) });
  const geomOf = (i) => {
    const { c, ci } = chunkOf(i);
    const A = inFinale(pop[i]) && c.fig !== 'hold' ? 1 : c.A;
    return { c, ci, Cu: clamp(Math.round(1 + (C - 1) * A), 2, C) };
  };
  // a figure's point for walk step kk, before the mirror (the music's pull: the beat's stereo side and brightness, a
  // strong kick a little low, a lone hat a little high). A break's hold is one slow line up through the middle.
  const baseOf = (i, kk, pull) => {
    const { c, Cu } = geomOf(i);
    const n = nb[i];
    let p;
    if (c.fig === 'hold') {
      const row = ((kk % R) + R) % R;
      p = { az: CHOREO.holdSway * Math.sin(kk * 0.8), el: box.lo + row * stepEl };
      return boxed(p);
    }
    figureCell(c.fig, kk, c, Cu, R, cell);
    p = { az: (cell.col - (Cu - 1) / 2) * stepAz, el: box.lo + cell.row * stepEl };
    if (pull && onBeat(i)) {
      if (Math.abs(S.pan[n]) > 0.15) p.az += S.pan[n] * CHOREO.pull;
      p.el += (S.bright[n] - 0.5) * CHOREO.pull;
      if (S.kick[n] >= 0.6 && S.snare[n] < SNARE_MIN) p.el -= 1.5;
      if (S.hat[n] >= 0.5 && S.kick[n] < KICK_MIN) p.el += 1.5;
    }
    return boxed(p);
  };
  const stepOf = (i) => { const { c } = chunkOf(i); return Math.round((eighth(i) - c.off * 2) / (c.unit || 2)); };
  // the groups: one figure's targets in one phrase
  const groups = new Map();
  for (let i = 0; i < N; i++) {
    if (!free[i]) continue;
    const key = ph[i] + ':' + chunkOf(i).ci;
    let g = groups.get(key);
    if (!g) groups.set(key, (g = { p: ph[i], ci: chunkOf(i).ci, list: [] }));
    g.list.push(i);
  }
  const recurring = (p) => (seen.get(skey[p]) || 0) > 1;
  // the whole figure's shifts tried, in cells, the smallest first (a quarter cell is about 3 degrees)
  const SHIFTS = [];
  for (const dx of [0, 0.25, -0.25, 0.5, -0.5, 0.75, -0.75, 1, -1, 1.5, -1.5]) for (const dy of [0, 0.25, -0.25, 0.5, -0.5, 0.75, -0.75, 1, -1, 1.5, -1.5]) SHIFTS.push([dx, dy]);
  SHIFTS.sort((p, q) => Math.hypot(p[0], p[1]) - Math.hypot(q[0], q[1]));
  const pos = new Array(N);
  const inFig = new Uint8Array(N);
  let driftK = 0;
  const placeOne = (i, p) => { pos[i] = p; addPlaced({ az: p.az, el: p.el, a: at[i], g: gone[i], cut: cardCut[i], bubble: type[i] === 'bubble' }); };
  // a target that cannot stay in its figure: the walk on, then the freest point of a 9 by 9 lattice over the field
  const looseOne = (i, k0) => {
    const near = nearOf(at[i], gone[i]);
    let best = null, bestD = -1;
    for (let s = 1; s <= CHOREO.walkTries && bestD < SPREAD.gapDeg - 1e-6; s++) {
      for (const pull of [true, false]) { const p = baseOf(i, k0 + s, pull); const d = dminOf(i, p, near); if (d > bestD) { bestD = d; best = p; } if (d >= SPREAD.gapDeg - 1e-6) break; }
    }
    if (bestD >= SPREAD.gapDeg - 1e-6) stats.skipped++;
    else {
      for (let gx = 0; gx < 9; gx++) for (let gy = 0; gy < 9; gy++) {
        const p = { az: r1((gx / 4 - 1) * W), el: r1(box.lo + (gy / 8) * H) };
        const d = dminOf(i, p, near);
        if (d > bestD) { bestD = d; best = p; }
      }
      stats.crowded++;
    }
    placeOne(i, best);
  };
  const placeGroup = (g) => {
    const sc = scripts.get(skey[g.p]);
    const fig = sc.chunks[g.ci].fig;
    const mir = mirrorOf[g.p] ? -1 : 1;
    if (fig === 'drift') {
      // a spoken or weak video's one slow round of the rim, one cell a target, a taken cell skipped
      for (const i of g.list) {
        const near = nearOf(at[i], gone[i]);
        let best = null, bestD = -1, used = driftK;
        for (let s = 0; s < CHOREO.walkTries && bestD < SPREAD.gapDeg - 1e-6; s++) {
          const b = baseOf(i, driftK + s, false), p = { az: mir * b.az, el: b.el };
          const d = dminOf(i, p, near);
          if (d > bestD) { bestD = d; best = p; used = driftK + s; }
        }
        driftK = used + 1;
        if (bestD >= SPREAD.gapDeg - 1e-6) { inFig[i] = 1; stats.exact++; placeOne(i, best); } else looseOne(i, used);
      }
      return;
    }
    // the figure's points: the script's (its first time, the music's pull kept), else walked now and kept
    let mem = sc.base.get(g.ci);
    if (!mem) sc.base.set(g.ci, (mem = new Map()));
    let lastK = -1e9;
    const known = g.list.map((i) => mem.has(eighth(i)));
    const pts = g.list.map((i) => {
      const x = eighth(i);
      const k = Math.max(stepOf(i), lastK + 1);
      lastK = k;
      let b = mem.get(x);
      if (!b) { b = baseOf(i, k, true); mem.set(x, b); }
      return { az: mir * b.az, el: b.el };
    });
    const lead = known.some(Boolean) ? known : g.list.map(() => true);
    // the whole figure's shift: the first that leaves every point free, else the one that frees the most
    const nears = g.list.map((i) => nearOf(at[i], gone[i]));
    let bestS = null, bestN = -1;
    for (const [dx, dy] of SHIFTS) {
      if (fig === 'hold' && dx) continue;   // a break's line stays on the middle
      const ox = dx * stepAz, oy = dy * stepEl;
      let okAll = true, n = 0;
      for (let j = 0; j < pts.length; j++) {
        if (!lead[j]) continue;
        const p = { az: pts[j].az + ox, el: pts[j].el + oy };
        if (!inBox(p)) { okAll = false; n = -1; break; }
        if (dminOf(g.list[j], p, nears[j]) >= SPREAD.gapDeg - 1e-6) n++; else okAll = false;
      }
      if (n > bestN) { bestN = n; bestS = [ox, oy]; }
      if (okAll) break;
    }
    if (!bestS) bestS = [0, 0];
    const seq = g.list.map((_, j) => j).sort((x, y) => (lead[y] ? 1 : 0) - (lead[x] ? 1 : 0) || x - y);
    for (const j of seq) {
      const i = g.list[j];
      const p = { az: r1(pts[j].az + bestS[0]), el: r1(pts[j].el + bestS[1]) };
      if (inBox(p) && dminOf(i, p, nearOf(at[i], gone[i])) >= SPREAD.gapDeg - 1e-6) { inFig[i] = 1; if (bestS[0] || bestS[1]) stats.shifted++; else stats.exact++; placeOne(i, p); }
      else looseOne(i, stepOf(i));
      // the script keeps where the figure's point really went the first time (less the whole figure's shift), so a
      // return draws the shape the player saw
      if (!known[j]) mem.set(eighth(i), { az: r1(mir * (pos[i].az - bestS[0])), el: r1(pos[i].el - bestS[1]) });
    }
  };
  const order = [...groups.values()].sort((x, y) => at[x.list[0]] - at[y.list[0]] || x.p - y.p || x.ci - y.ci);
  for (const g of order) if (recurring(g.p)) placeGroup(g);
  for (const g of order) if (!recurring(g.p)) placeGroup(g);

  // ---- 7. the entries, written anew. A figure's cards arrive at the edge as one formation: the figure's own shape
  // drawn in to the edge round the edge of its middle (a single scale for the whole group, so its cards keep their
  // order and spacing as they come in), instead of each card drawn in on its own.
  const edgeAt = new Array(N);
  for (const g of groups.values()) {
    const cardsIn = g.list.filter((i) => type[i] === 'card' && pos[i]);
    if (!cardsIn.length) continue;
    let cx = 0, cy = 0;
    for (const i of cardsIn) { cx += pos[i].az; cy += pos[i].el; }
    cx /= cardsIn.length; cy /= cardsIn.length;
    const mid = edgeOf(cx, cy);
    let dx = 0, dy = 0;
    for (const i of cardsIn) { dx = Math.max(dx, Math.abs(pos[i].az - cx)); dy = Math.max(dy, Math.abs(pos[i].el - cy)); }
    const lim = CHOREO.edgeBox;
    let s = CHOREO.edgeScale;
    if (dx > 1e-6) s = Math.min(s, (lim.az - Math.abs(mid.az)) / dx);
    if (dy > 1e-6) s = Math.min(s, Math.min(lim.el[1] - mid.el, mid.el - lim.el[0]) / dy);
    s = Math.max(0, s);
    for (const i of cardsIn) edgeAt[i] = { az: r1(clamp(mid.az + s * (pos[i].az - cx), -lim.az, lim.az)), el: r1(clamp(mid.el + s * (pos[i].el - cy), lim.el[0], lim.el[1])) };
  }
  // round 3: each figure's number (the plan entry's fig, core/contract.js), shared by its targets so its cards fly in
  // with one bow (play/rules.js figureBow); the smallest number no figure in the air with it holds, 1 to 255
  const figNo = new Map();
  {
    const spans = [...groups.entries()].map(([k, g]) => ({ k, a: Math.min(...g.list.map((i) => at[i])), z: Math.max(...g.list.map((i) => gone[i])) }));
    spans.sort((x, y) => x.a - y.a || (x.k < y.k ? -1 : 1));
    const live = [];
    for (const sp of spans) {
      for (let j = live.length - 1; j >= 0; j--) if (live[j].z <= sp.a + 1e-9) live.splice(j, 1);
      let n = 1;
      while (n < 255 && live.some((q) => q.n === n)) n++;
      sp.n = n; live.push(sp); figNo.set(sp.k, n);
    }
  }
  const out = new Array(N);
  for (let i = 0; i < N; i++) {
    const e = plan[i];
    if (!free[i]) { out[i] = e; continue; }
    const { c, ci } = chunkOf(i);
    const n = nb[i];
    const best = pos[i];
    const t = type[i];
    const o = { ...e, type: t, az: best.az, el: best.el };
    if (t === 'bubble') {
      o.kind = kind[i] || 'subliminal';
      delete o.variant;
      if (o.kind === 'flash') {
        const centre = clamp(o.az * 0.4, -PLAY.strikeAzDeg + 16, PLAY.strikeAzDeg - 16);
        let m0 = n + 1;
        while (m0 < G.length && G[m0] < pop[i] + PLAY.flightS - 1e-6) m0++;
        const land = landings(G, m0, PLAY.flashCards, per, S.snares);
        o.cards = [];
        for (let k = 0; k < PLAY.flashCards; k++) {
          const w = PLAY.flashCards === 1 ? 0 : (k / (PLAY.flashCards - 1)) * 2 - 1;
          const cutAt = k < land.length ? G[land[k]] : pop[i] + PLAY.flightS + 2 * k * beatS;
          o.cards.push({ cutAt: r4(cutAt), az: r1(centre + w * 15), el: r1(clamp(-4 + 3 * (1 - w * w), -10, 6)) });
        }
      } else o.cards = [];
    } else {
      delete o.kind;
      const edge = edgeAt[i] || edgeOf(o.az, o.el);
      o.cards = [{ ...(e.type === 'card' && e.cards && e.cards[0] ? e.cards[0] : {}), cutAt: r4(cardCut[i]), az: r1(edge.az), el: r1(edge.el) }];
      if (variant[i]) o.variant = variant[i]; else delete o.variant;
    }
    o.fig = figNo.get(ph[i] + ':' + ci) || 0;
    if (!o.fig) delete o.fig;
    hidden(o, 'figure', c.fig); hidden(o, 'motif', S.phrases[ph[i]].motif); hidden(o, 'phrase', ph[i]); hidden(o, 'chunk', ci); hidden(o, 'back', !!backOf[ph[i]]); hidden(o, 'mirror', !!mirrorOf[ph[i]]);
    hidden(o, 'inFig', !!inFig[i]); hidden(o, 'first', scripts.get(skey[ph[i]]).first);
    out[i] = o;
  }
  hidden(out, 'choreo', { version: CHOREO_VERSION, figures: scripts.size, phrases: S.phrases.length, from: S.from, kind: S.kind, ...stats });
  return out;
}
