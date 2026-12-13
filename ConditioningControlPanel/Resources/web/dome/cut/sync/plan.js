/* ============================================================================
 * dome/cut/sync/plan.js - from a level's kicks to a target plan (round 4,
 * lane SHOOT; first written by lane SYNC, round 2 by MUSIC, round 3 by
 * FLIGHT). Pure: no three.js, no DOM. The analyser's second step
 * (C:/wt-vr-kit/deepcut/analyze/make-level.mjs) runs it to write a level file,
 * the page runs it when a track has no file but the live follower has found a
 * steady beat, and the node tests read it bare.
 *
 * The owner, round 4: "we time each spown to the bass beat, a bit before, so
 * we shoot it on beat", and anything can be shot at any moment. So the plan
 * is the music's choreography of TARGETS, the contract's round 4 entries:
 *   { type: 'bubble' | 'card', kind (a bubble's: subliminal | spiral | glitch
 *     | flash), at, popAt, az, el, cards }: a flash bubble's cards are the
 *     three it throws when shot; a lone card's one entry is its own arrival
 *     at the edge (where and when, so a word may ride it); every other bubble's
 *     list is empty, so a reader walking entry.cards never trips.
 *
 *   - ON A KICK. Every target ripens on a kick of the level (onsets.kick, the
 *     strong ones first) that sits on the one or the three of a bar of the grid
 *     (within KICK_NEAR_S):
 *     popAt is that kick's beat, the very time cut.judge calls on the beat, so
 *     the natural shot at the ripening is a PERFECT; it appears PLAY.leadS
 *     before it (at = popAt - leadS). Where the level
 *     knows no kick in a bar, the bar's first and third beats stand in. With no
 *     kick list at all, the beats do.
 *   - CALM, FOLLOWING THE SECTION. A target at most every GAP beats by the
 *     section's density, and at most AIR targets in the air at once (from its
 *     appearing until it has gone: a bubble PLAY.bubbleLifeBeats after its kick,
 *     a card when it has floated to the edge and dissolved), so the air is never
 *     a wall and the words lane's own words have room:
 *       rest    nothing
 *       float   one every 16 beats       (a long quiet tail)
 *       sparse  one every 8 beats        (intro, break: nearly empty)
 *       steady  one every 4 beats        (a build)
 *       dense   one every 2 beats        (a drop: generous, still calm)
 *     The bar before a drop starts nothing new, nothing starts in the opening
 *     bars, and the last target has gone PLAN.tailS before the end.
 *   - CARDS LAND ON THE BACKBEAT. A lone card ripens on its kick, then floats
 *     to the edge and arrives on a backbeat (the two or the four of a bar),
 *     one with a listed snare first, at least PLAN.cardTravelS later; a flash
 *     bubble's three cards, if it is shot on its kick, land the same way on
 *     the backbeats after their flight, two beats apart.
 *   - A MIX THAT COMES ROUND. Lone cards and bubbles by turns; the bubbles'
 *     four kinds dealt from a shuffled bag, so each kind comes round and the
 *     same kind never twice running. The first target of each drop is a flash
 *     bubble (three cards to shoot as the drop lands).
 *   - OUT OF THE WHOLE PICTURE (round 6, lane TUNE; the owner: "spown bubbles
 *     and images not always on the same spot using the whole video"). Each
 *     target's place is the next point of an even, seeded spread over the
 *     video's face as the seat sees it (spreadPlace: its full width and
 *     height, a target's size inside its rim, never into the floor), so the
 *     targets come out of the picture from anywhere on it, cover its four
 *     quarters about evenly, and two in a row are never near each other. The
 *     same track always gets the same places. Round 4's sound placing (the
 *     kick's stereo side, its brightness) is gone; its random draws are still
 *     taken, so the kinds' bag deals exactly as it did.
 *
 * A `tune` (the hand pass for one track) may set: sections (replacing the
 * grid's), density (kind -> level), rest (bar numbers that start nothing),
 * openBars. Its reach (azDeg, elDeg, round 4) and its `cards` (round 3) are
 * ignored: the reach is the video's face now.
 * ==========================================================================*/

import { PLAY, beatTime, makeGrid } from '../core/contract.js';
import { playFaceDeg } from './heart.js';

export const PLAN = Object.freeze({
  openBars: 2,            // nothing starts in the first bars
  leadMinS: PLAY.leadS,   // a target appears exactly PLAY.leadS before its kick (the least lead, as round 3's readers ask)
  tailS: 2.5,             // the last target has gone this long before the end
  azDeg: 30,              // targets appear within this of straight ahead (PLAY allows 42)
  elDeg: [2, 22],         // and between these heights (PLAY allows -8..28)
  panClear: 0.35,         // a sound this far to one side picks the target's side
  cardTravelBeats: 10,    // a lone card floats from its kick to the edge in at least this many beats (play/rules.js CARD_TRAVEL),
  cardTravelS: 4.3,       // never faster than this, arriving on a backbeat (a snare: it ripened on a kick); pass 25: 5 beats and 2.4 s before, about 30 % slower; pass 27: 7 beats and 3.1 s before, about 40 % longer
  cardEdgeS: 0.95,        // then waits and dissolves this long (play/rules.js EDGE_S)
  landBeats: 4,           // a card may wait this many beats more to land on a snare
});
/** Beats between two targets at each density, and how many may be in the air at once. */
export const GAP = Object.freeze({ float: 16, sparse: 8, steady: 4, dense: 2 });
export const AIR = Object.freeze({ float: 3, sparse: 3, steady: 4, dense: 5 });   // pass 27 (FLIGHT): about 40 % more, as the targets fly about 40 % longer (was 2, 2, 3, 4)
export const DENSITY_OF = Object.freeze({ intro: 'sparse', build: 'steady', drop: 'dense', break: 'sparse', float: 'float', outro: 'rest' });
export const KINDS = Object.freeze(['subliminal', 'spiral', 'glitch', 'flash']);
export const KICK_NEAR_S = 0.07;      // a kick this near a beat of the grid is on it (the judge allows 0.09)
export const KICK_MIN = 0.3;          // and at least this strong
export const STAND_IN = 0.45;         // the strength a stand-in beat counts for
export const SNARE_NEAR_S = 0.04;     // a listed snare this near a beat puts it on that beat
export const SNARE_MIN = 0.35;        // and at least this strong

const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);

/** A small seeded random source (mulberry32), so a track always gets the same plan. */
export function seeded(seed) {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}
export function seedOf(text) {
  let h = 2166136261;
  for (const ch of String(text)) { h ^= ch.charCodeAt(0); h = Math.imul(h, 16777619); }
  return h >>> 0;
}

// ---------------------------------------------------------------- round 6: the spread over the video's face
/** The face a plan is made for when nothing says otherwise: a portrait video on the far screen (the HypnoTube pool's
 *  usual shape, the test video's), lowered as sync/heart.js lowers it: about 34 degrees wide, 17 down to 43 up. */
export const FACE_DEFAULT = Object.freeze(playFaceDeg(9 / 16, 'far'));
/**
 * insetAz, insetEl: a target's middle stays this far inside the face's rim (degrees: a far bubble is about 5 across,
 * so it never hangs half off the picture). floorEl: never lower than this (at 4 m the floor hides what is under about
 * 16 down, and a bubble is about 0.4 m round). jitter: a seeded wobble on the even sequence, a share of the face.
 */
/* Round 10 (lane LEVELS; the owner: "keep the bubbles and targets slightly closer to the center when they spown"):
 * inward is the share of the face's half width and half height given up at its rim (the inset when that is more), so
 * a target's middle keeps further inside the picture. 0.22, about a quarter, keeps the even sequence's two in a row at
 * least 15 degrees apart on the far portrait face, as round 6's test pinned. gapDeg: the least distance, as the seat
 * sees it, between a target the sync lane adds for a harder difficulty and any target in the air with it. */
export const SPREAD = Object.freeze({ insetAz: 3.5, insetEl: 3.5, floorEl: -9, jitter: 0.05, inward: 0.22, gapDeg: 8 });
/** Where a plan's own places may sit (any face the screen choices make, spread as above): the seated window
 *  (PLAY.spawnAzDeg, spawnElDeg) for a hand level's aim, this for the rest. */
export const FACE_LIMIT = Object.freeze({ azDeg: 50, elDeg: Object.freeze([SPREAD.floorEl, 46]) });
/** The plastic number's two steps (Roberts' R2 sequence): consecutive points are always about half the face apart. */
const R2 = Object.freeze([0.7548776662466927, 0.5698402909980532]);
const frac = (x) => x - Math.floor(x);

/** Whether a plan entry's place (degrees) is one the page accepts: inside FACE_LIMIT or the seated window. Pure. */
export function inPlanLimit(az, el) {
  if (!Number.isFinite(az) || !Number.isFinite(el)) return false;
  const seat = Math.abs(az) <= PLAY.spawnAzDeg && el >= PLAY.spawnElDeg[0] && el <= PLAY.spawnElDeg[1];
  return seat || (Math.abs(az) <= FACE_LIMIT.azDeg && el >= FACE_LIMIT.elDeg[0] && el <= FACE_LIMIT.elDeg[1]);
}

/** The box a face's targets are spread over, in degrees: { az (half width), lo, hi }. Pure. */
export function spreadBox(face = FACE_DEFAULT) {
  const f = face || FACE_DEFAULT;
  // round 10: the rim given up is the inset or SPREAD.inward of the half span, whichever is more
  const halfEl = Number.isFinite(f.halfEl) ? f.halfEl : (f.hi - f.lo) / 2;
  const mAz = Math.max(SPREAD.insetAz, SPREAD.inward * (Number(f.halfAz) || 0));
  const mEl = Math.max(SPREAD.insetEl, SPREAD.inward * (Number(halfEl) || 0));
  const az = Math.max(1, Math.min(FACE_LIMIT.azDeg, f.halfAz - mAz));
  const lo = Math.max(SPREAD.floorEl, f.lo + mEl);
  const hi = Math.max(lo + 1, Math.min(FACE_LIMIT.elDeg[1], f.hi - mEl));
  return { az, lo, hi };
}

/**
 * The place of the i-th target of a level over a video's face (degrees about straight ahead, as the contract's plan
 * carries them): the i-th point of an R2 sequence started where the seed says, wobbled a little by the seed, mapped
 * over spreadBox(face). Even over the whole face with no corner favoured, consecutive points about half the face
 * apart, and the same (i, seed, face) always the same place. Writes out { az, el } and answers it. Pure.
 */
export function spreadPlace(i, seed, face = FACE_DEFAULT, out = { az: 0, el: 0 }) {
  const s0 = seeded(seed >>> 0);
  const u0 = s0(), v0 = s0();
  const w = seeded((Math.imul((i | 0) + 1, 0x9e3779b1) ^ seed) >>> 0);
  const u = clamp(frac(u0 + i * R2[0]) + (w() * 2 - 1) * SPREAD.jitter, 0, 1);
  const v = clamp(frac(v0 + i * R2[1]) + (w() * 2 - 1) * SPREAD.jitter, 0, 1);
  const box = spreadBox(face);
  out.az = (u * 2 - 1) * box.az;
  out.el = box.lo + v * (box.hi - box.lo);
  return out;
}

/** Every beat time of a grid up to `duration` (a listed grid as it is, an even one counted out). Pure. */
export function beatsOf(grid, duration) {
  if (grid.beats) return grid.beats.filter((t) => t < duration);
  const out = [];
  for (let n = 0; ; n++) { const t = beatTime(grid, n); if (t == null || t >= duration) break; out.push(t); }
  return out;
}

/** The section in force at time t: { t, kind, energy, index }, or null before the first. Pure. */
export function sectionAt(sections, t) {
  let hit = null;
  for (let i = 0; i < sections.length; i++) { if (sections[i].t <= t + 1e-6) hit = i; else break; }
  return hit == null ? null : { ...sections[hit], index: hit };
}

/** The index of the beat nearest t in a sorted list, and how far it is. Pure. */
function nearestBeat(beats, t) {
  let lo = 0, hi = beats.length;
  while (lo < hi) { const m = (lo + hi) >> 1; if (beats[m] < t) lo = m + 1; else hi = m; }
  let i = lo;
  if (i > 0 && (i >= beats.length || Math.abs(beats[i - 1] - t) <= Math.abs(beats[i] - t))) i--;
  return { i, d: Math.abs(beats[i] - t) };
}

/** Whether beat n is the one or the three of its bar (the one alone in a bar of three). */
export const strongBeat = (n, per = 4) => (per % 2 === 0 ? n % 2 === 0 : n % per === 0);
/** Whether beat n is a backbeat: the two or the four of a bar of four (any beat but the one in another metre). */
export const backBeat = (n, per = 4) => (per % 2 === 0 ? n % 2 === 1 : n % per !== 0);

/**
 * The moments a target may ripen on: [{ t, s, n }] sorted by time (t the kick's own time, s its strength, n the beat
 * it sits on). The level's kicks that sit on the one or the three of a bar and are strong enough; for each bar holding
 * none, its first and third beats at STAND_IN; with no kick list, every first and third beat. Pure.
 */
export function kickSlots(beats, onsets, per = 4) {
  const out = [];
  const list = onsets && Array.isArray(onsets.kick) ? onsets.kick : null;
  const has = new Set();
  if (list && list.length) {
    const seen = new Map();   // beat -> slot (one slot a beat, the strongest kick on it)
    for (const k of list) {
      const t = Number(k[0]), s = Number(k[1]) || 0;
      if (!Number.isFinite(t) || s < KICK_MIN) continue;
      const nb = nearestBeat(beats, t);
      if (nb.d > KICK_NEAR_S || !strongBeat(nb.i, per)) continue;
      const old = seen.get(nb.i);
      if (!old || s > old.s) seen.set(nb.i, { t, s, n: nb.i });
    }
    for (const v of seen.values()) { out.push(v); has.add(Math.floor(v.n / per)); }
  }
  const bars = Math.floor(beats.length / per);
  for (let b = 0; b < bars; b++) {
    if (has.has(b)) continue;
    for (const k of [0, 2]) { const n = b * per + k; if (n < beats.length) out.push({ t: beats[n], s: STAND_IN, n }); }
  }
  return out.sort((a, b) => a.t - b.t);
}

/** For every beat, the strongest listed hit within `near` seconds of it (0 when none). Pure. */
export function hitsOnBeats(beats, list, near) {
  const out = new Float32Array(beats.length);
  if (!Array.isArray(list) || !list.length) return out;
  let j = 0;
  for (let i = 0; i < beats.length; i++) {
    const b = beats[i];
    while (j < list.length && list[j][0] < b - near) j++;
    for (let k = j; k < list.length && list[k][0] <= b + near; k++) out[i] = Math.max(out[i], Number(list[k][1]) || 0);
  }
  return out;
}

/**
 * Where a lone card that appeared at (az, el) arrives at the edge, drawn in toward the middle and a little low (the
 * play lane's rules.js edgeOf, the same numbers), and when: on the first backbeat at least PLAN.cardTravelBeats after
 * its kick (beat n) and at least PLAN.cardTravelS on. Pure.
 */
export function edgeOf(az, el) {
  return { az: clamp(az * 0.45, -PLAY.strikeAzDeg + 6, PLAY.strikeAzDeg - 6), el: clamp(-3 + (el - 8) * 0.3, -10, 6) };
}
export function travelEnd(beats, n, beatS, per = 4, snares = null) {
  let m = n + PLAN.cardTravelBeats;
  while (m < beats.length && beats[m] < beats[n] + PLAN.cardTravelS - 1e-6) m++;
  const got = landings(beats, m, 1, per, snares);
  return got.length ? beats[got[0]] : beats[n] + Math.max(PLAN.cardTravelBeats * beatS, PLAN.cardTravelS);
}
/**
 * Where `count` cards land, from beat index m0 on: backbeats two beats apart at least, the ones carrying a listed
 * snare (snares[m] >= SNARE_MIN) first within PLAN.landBeats of the first, the plain backbeats after. Beat indices,
 * rising. Pure.
 */
export function landings(beats, m0, count, per = 4, snares = null) {
  const out = [];
  const until = Math.min(beats.length, m0 + PLAN.landBeats + 2 * count);
  const fits = (m) => out.every((x) => Math.abs(x - m) >= 2);
  if (snares) for (let m = m0; m < until && out.length < count; m++) if (backBeat(m, per) && snares[m] >= SNARE_MIN && fits(m)) out.push(m);
  for (let m = m0; m < beats.length && out.length < count; m++) if (backBeat(m, per) && fits(m)) out.push(m);
  return out.sort((a, b) => a - b);
}

/**
 * How long a plan entry is in the air from its appearing: a bubble its life, a lone card its float to its arrival (its
 * cards[0].cutAt, else the least float), its wait and its dissolve. Pure.
 */
export function spanOf(e, beatS) {
  if (e.type === 'card') {
    const arrive = e.cards && e.cards[0] && Number.isFinite(e.cards[0].cutAt) ? e.cards[0].cutAt : e.popAt + Math.max(PLAN.cardTravelBeats * beatS, PLAN.cardTravelS);
    return arrive + PLAN.cardEdgeS - e.at;
  }
  return PLAY.leadS + PLAY.bubbleLifeBeats * beatS;
}

/**
 * makePlan({ grid, beat?, onsets?, duration, tune?, id? }) -> the plan (time-sorted targets), [] when the grid is too
 * short. grid: the contract's; beat: the analyser's per-beat read { pan, bright } (optional); onsets: the level's
 * { kick } [t, strength] list (optional). phraseBar is accepted and unused (round 3's callers pass it).
 */
export function makePlan({ grid, beat = null, onsets = null, duration, tune = null, id = 'track', face = FACE_DEFAULT }) {
  const g = makeGrid(grid);
  const beats = beatsOf(g, duration);
  if (beats.length < 16) return [];
  const T = tune || {};
  const per = g.beatsPerBar || 4;
  const beatS = (beats[beats.length - 1] - beats[0]) / (beats.length - 1);
  const barS = beatS * per;
  const sections = (Array.isArray(T.sections) && T.sections.length ? T.sections : g.sections) || [];
  const densityOf = { ...DENSITY_OF, ...(T.density || {}) };
  const openBars = T.openBars == null ? PLAN.openBars : T.openBars;
  const restBars = new Set(T.rest || []);
  const rnd = seeded(seedOf(id));
  const spreadSeed = seedOf('spread:' + id);
  const levelOf = (kind) => (kind in densityOf ? densityOf[kind] : 'steady');
  const drops = sections.filter((s) => levelOf(s.kind) === 'dense').map((s) => s.t);
  const beforeDrop = (t) => drops.some((d) => d - t > 1e-3 && d - t <= barS + 1e-3);
  const slots = kickSlots(beats, onsets, per);
  const snares = onsets && Array.isArray(onsets.snare) && onsets.snare.length ? hitsOnBeats(beats, onsets.snare, SNARE_NEAR_S) : null;
  const start = beats[Math.min(beats.length - 1, openBars * per)] - 1e-6;
  const air = [];                // [at, gone] of each target taken
  const inAir = (a, b) => air.reduce((n, s) => n + (s[0] < b - 1e-6 && s[1] > a + 1e-6 ? 1 : 0), 0);
  // the kinds' bag: shuffled, each comes round, never the same twice running
  let bag = [], lastKind = null;
  const nextKind = (want = null) => {
    if (want) { const i = bag.indexOf(want); if (i >= 0) bag.splice(i, 1); lastKind = want; return want; }
    if (!bag.length) {
      bag = KINDS.slice();
      for (let i = bag.length - 1; i > 0; i--) { const j = Math.floor(rnd() * (i + 1)); const x = bag[i]; bag[i] = bag[j]; bag[j] = x; }
      if (bag[0] === lastKind && bag.length > 1) { const x = bag[0]; bag[0] = bag[1]; bag[1] = x; }
    }
    lastKind = bag.shift();
    return lastKind;
  };

  const out = [];
  const opened = new Set();     // the drops whose first target has been dealt
  rnd();                        // round 4's first side: the draw is still taken, so the kinds' bag deals as it did
  let turn = 0;
  let E = start;                // the earliest kick the next target may ripen on
  for (let guard = 0; guard < 4000; guard++) {
    // the next slot at or after E
    let i = slots.findIndex((x) => x.t >= E);
    if (i < 0) break;
    const sec = sectionAt(sections, slots[i].t);
    const kind = sec ? sec.kind : 'build';
    const level = levelOf(kind);
    const gap = GAP[level];
    if (!gap) {
      // nothing in this section: on to the next one
      const nx = sections.find((s) => s.t > slots[i].t + 1e-6);
      if (!nx) break;
      E = nx.t - 1e-6; continue;
    }
    // the strongest kick in a window of up to half the gap (at least a beat) from here, within this section
    const until = slots[i].t + Math.max(beatS, gap * beatS * 0.5) - 1e-6;
    let pick = null;
    for (let k = i; k < slots.length && slots[k].t <= until; k++) {
      const x = slots[k];
      const s2 = sectionAt(sections, x.t);
      if ((s2 ? s2.kind : 'build') !== kind) break;
      if (!pick || x.s > pick.s + 1e-9) pick = x;
    }
    const popAt = beats[pick.n];
    const bar = Math.floor(pick.n / per);
    const arrive = travelEnd(beats, pick.n, beatS, per, snares);
    const gone = (type) => (type === 'card' ? arrive + PLAN.cardEdgeS : popAt + PLAY.bubbleLifeBeats * beatS);
    if (popAt - PLAY.leadS < 0 || Math.max(gone('card'), gone('bubble')) > duration - PLAN.tailS || restBars.has(bar) || (level !== 'dense' && beforeDrop(popAt))) {
      E = pick.t + beatS * 0.5; continue;
    }
    // the type: a drop opens with a flash bubble; else lone cards and bubbles by turns
    const dropStart = level === 'dense' && sec && !opened.has(sec.t) ? sec.t : null;
    let type = dropStart != null ? 'bubble' : (turn % 2 === 0 ? 'card' : 'bubble');
    if (inAir(popAt - PLAY.leadS, gone(type)) >= AIR[level]) { E = pick.t + beatS * 0.5; continue; }
    let k = null;
    if (type === 'bubble') k = nextKind(dropStart != null ? 'flash' : null);
    if (dropStart != null) opened.add(dropStart);
    else turn++;
    // where (round 6): the next point of the even spread over the video's face. Round 4's place took a draw for the
    // brightness when the analysis had none, one for the side's reach and one for the height: they are still taken,
    // so the kinds' bag deals exactly as it did
    const n = pick.n;
    if (!(beat && beat.bright && Number.isFinite(beat.bright[n]))) rnd();
    rnd(); rnd();
    const { az, el } = spreadPlace(out.length, spreadSeed, face);
    // every entry carries a cards list (empty but for a flash) so a reader that walks entry.cards never trips
    const entry = { type, at: round(popAt - PLAY.leadS), popAt: round(popAt), az: round(az, 1), el: round(el, 1), cards: [] };
    if (type === 'bubble') entry.kind = k;
    if (type === 'card') {
      // its arrival at the edge (the play lane flies it there; the words lane may put a word on it, as 'index.0')
      const edge = edgeOf(az, el);
      entry.cards.push({ cutAt: round(arrive), az: round(edge.az, 1), el: round(edge.el, 1) });
    }
    if (k === 'flash') {
      // where its three cards fly when it is shot, spread across the middle of the view (their cutAt: the flight if
      // it is shot on its kick; the play lane times them from the shot itself)
      const centre = clamp(az * 0.4, -PLAY.strikeAzDeg + 16, PLAY.strikeAzDeg - 16);
      let m0 = n + 1;
      while (m0 < beats.length && beats[m0] < popAt + PLAY.flightS - 1e-6) m0++;
      const land = landings(beats, m0, PLAY.flashCards, per, snares);
      for (let c = 0; c < PLAY.flashCards; c++) {
        const u = PLAY.flashCards === 1 ? 0 : (c / (PLAY.flashCards - 1)) * 2 - 1;
        const cutAt = c < land.length ? beats[land[c]] : popAt + PLAY.flightS + 2 * c * beatS;   // on the backbeats after its flight, snares first
        entry.cards.push({ cutAt: round(cutAt), az: round(centre + u * 15, 1), el: round(clamp(-4 + 3 * (1 - u * u), -10, 6), 1) });
      }
    }
    out.push(entry);
    air.push([popAt - PLAY.leadS, gone(type)]);
    E = popAt + gap * beatS - KICK_NEAR_S - 1e-3;
  }
  return out.sort((a, b) => a.at - b.at);
}

function round(v, d = 4) { const m = 10 ** d; return Math.round(v * m) / m; }

/** The most of the given spans [from, to] open at once. Pure. */
export function airPeak(spans) {
  let peak = 0;
  for (const s of spans) {
    let n = 0;
    for (const q of spans) if (q[0] <= s[0] + 1e-9 && q[1] > s[0] + 1e-9) n++;
    if (n > peak) peak = n;
  }
  return peak;
}

/**
 * What a plan holds, for the logs and the tests: { targets, bubbles, cards (lone), kinds { subliminal, spiral,
 * glitch, flash }, firstPopS, lastPopS, peakAir (the most targets in the air at once), outside (places outside PLAY),
 * minGapS (the least time between two kicks taken), gaps (the stretches with nothing in the air between the first
 * appearing and the last kick, longest first, in seconds), and round 3's clashes, lastCutS and peakPerS }. beatS: the
 * beat's length (for the spans).
 */
export function planStats(plan, beatS = 0.469) {
  const P = plan || [];
  const kinds = { subliminal: 0, spiral: 0, glitch: 0, flash: 0 };
  let bubbles = 0, cards = 0, outside = 0;
  const spans = [];
  for (const e of P) {
    if (e.type === 'card') cards++; else { bubbles++; if (e.kind in kinds) kinds[e.kind]++; }
    if (!inPlanLimit(e.az, e.el)) outside++;
    spans.push([e.at, e.at + spanOf(e, beatS)]);
  }
  const pops = P.map((e) => e.popAt).sort((a, b) => a - b);
  let minGapS = Infinity;
  for (let i = 1; i < pops.length; i++) minGapS = Math.min(minGapS, pops[i] - pops[i - 1]);
  spans.sort((a, b) => a[0] - b[0]);
  const gaps = [];
  let reach = spans.length ? spans[0][1] : 0;
  for (let i = 1; i < spans.length; i++) { if (spans[i][0] > reach + 1e-6) gaps.push(Math.round((spans[i][0] - reach) * 100) / 100); reach = Math.max(reach, spans[i][1]); }
  gaps.sort((a, b) => b - a);
  // the fields round 3's readers ask: two targets ripening nearer than KICK_NEAR_S (none), the last arrival or kick, and
  // the most targets ripening in any 4 s, per second
  let clashes = 0, peak = 0, lastCutS = pops.length ? pops[pops.length - 1] : null;
  for (let i = 1; i < pops.length; i++) if (pops[i] - pops[i - 1] < KICK_NEAR_S) clashes++;
  for (let i = 0, j = 0; i < pops.length; i++) { while (pops[i] - pops[j] > 4) j++; peak = Math.max(peak, i - j + 1); }
  for (const e of P) for (const c of e.cards || []) if (lastCutS == null || c.cutAt > lastCutS) lastCutS = c.cutAt;
  return { targets: P.length, bubbles, cards, kinds, firstPopS: pops.length ? pops[0] : null, lastPopS: pops.length ? pops[pops.length - 1] : null,
    peakAir: airPeak(spans), outside, minGapS: Number.isFinite(minGapS) ? Math.round(minGapS * 1000) / 1000 : null, gaps,
    clashes, lastCutS, peakPerS: Math.round((peak / 4) * 100) / 100 };
}
