/* ============================================================================
 * dome/cut/play/birth.js - round 10, lane BIRTH: how a target is BORN, how
 * fast a bubble flies in on each difficulty, and how the places that hang on
 * the video follow the picture's size. Pure: no three.js and no DOM, so the
 * node tests (dome/cut/tests/birth-*.test.mjs) import it bare.
 *
 * The owner, after playing the catalogue levels: "also add some effects on the
 * spown, so they are noticeable". A bubble or a lone picture card that appears
 * (the 'spawn' the play lane emits) is born with one effect a player notices in
 * the corner of the eye, all of it over in under half a second, drawn with what
 * the play lane already draws and in the room's own tone (cut.tone):
 *   - a scale POP: it jumps from nothing to BIRTH.popTo of its full size in
 *     BIRTH.popS with a small overshoot, and its ripening (rules.js ripen)
 *     carries it on to full on its kick as before;
 *   - its own GLOW: the bubble's tint (a card's glow) brightened at once and
 *     easing back over BIRTH.glowS;
 *   - a soft BLOOM of the tone behind it (one soft dot of the sprite layer);
 *   - motes of the tone GATHERING IN onto it from BIRTH.gatherK radii out,
 *     arriving as it settles, and its ripening ring drawn bright in the tone
 *     for the first moment.
 * Everything pulls inward or swells once and nothing flies out from it, so a
 * birth never reads as a hit (a hit shatters outward with sparks, rings and
 * droplets). Brighter when the spawn falls on a kick (kickAt). Only mode
 * 'play' gives births: the theater modes (the deeper performance's flash cards
 * and plain bubbles, the sleeping bubbles mode) and a take being recorded keep
 * the entrance they had (strengthFor answers 0).
 *
 * The flight (contract ROUND 10): in mode 'play' a bubble reaches the edge
 * PLAY.approachBeats * DIFFICULTY[d].approach beats after its kick, rounded to
 * the nearest whole beat so it still pops itself ON a beat (easy 8, medium 7,
 * hard 6). Every other mode, and a take, flies today's 8.
 *
 * The picture (round 10, lane LEVELS shrinks it by a tenth): the places that
 * hang on it (a word's first print, a flash card out of the video, a plain
 * bubble of the performance) were set on the far screen's portrait picture as
 * it was before (PICTURE_REF). pictureK(face) is the picture's own share of
 * that, across and up, never over 1, and towardMiddle draws a place in toward
 * the picture's middle by it: on the portrait picture shrunk by a tenth every
 * such place comes a tenth nearer its middle, as the picture's own rim does.
 * ==========================================================================*/

import { PLAY, DIFFICULTY, ONBEAT_S } from '../core/contract.js';

export const BIRTH = Object.freeze({
  lifeS: 0.45,          // every part of a birth is over by this (the owner's eye: under half a second)
  popS: 0.14,           // the scale pop, from nothing to popTo
  popTo: 0.62,          // ... of its full size; the ripening carries it on to full on its kick
  over: 0.14,           // the pop's small overshoot, a share of popTo
  glowS: 0.32,          // its own glow eases back over this
  glow: 0.9,            // ... starting this much brighter (a share of its brightness)
  kickGlow: 0.6,        // ... and this much more again on a kick
  bloomK: 2.3,          // the soft bloom behind it, this many of its radii
  bloomA: 0.3,          // ... at this strength (0.45 on a kick), quick in and gone by bloomS (fxPool envelope 0)
  kickBloomA: 0.45,
  bloomS: 0.34,
  motes: 9,             // the motes that gather in onto it (13 on a kick)
  kickMotes: 13,
  gatherK: 2.7,         // they start this many of its radii out
  gatherS: 0.36,        // and arrive as it settles
  ringS: 0.3,           // its ripening ring is drawn bright in the tone this long
  ringA: 0.75,
});

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : (v === v ? v : 0));

/** How strongly a target dealt now is born: 1 in mode 'play', 0 in every theater mode and while a take is recorded
 *  (over a level too: record mode is as it was). */
export function strengthFor(cut) {
  if (!cut || cut.recording) return 0;
  return cut.mode === 'play' || !cut.mode ? 1 : 0;
}

/**
 * How much the spawn at t falls on a kick, 0..1: the strongest kick the level knows within ONBEAT_S of t
 * (level.onsets.kick, [t, strength] sorted by t), or the live kick the sync lane writes (energy.kick), the larger.
 */
export function kickAt(level, energy, t) {
  let k = energy && Number.isFinite(energy.kick) ? clamp01(energy.kick) : 0;
  const list = level && level.onsets && Array.isArray(level.onsets.kick) ? level.onsets.kick : null;
  if (list && list.length && Number.isFinite(t)) {
    let lo = 0, hi = list.length;
    while (lo < hi) { const mid = (lo + hi) >> 1; if (list[mid][0] < t - ONBEAT_S) lo = mid + 1; else hi = mid; }
    for (let i = lo; i < list.length && list[i][0] <= t + ONBEAT_S; i++) {
      const s = Number(list[i][1]);
      if (Number.isFinite(s) && s > k) k = clamp01(s);
    }
  }
  return k;
}

/** A tone colour (linear 0..1, cut.tone.a or .b) as sRGB 0..255 for the sprites, lifted toward white by lift (0..1). */
export function toneRGB(c, lift = 0, out = [0, 0, 0]) {
  const L = clamp01(lift);
  const one = (v) => 255 * (Math.pow(clamp01(Number(v) || 0), 1 / 2.2) * (1 - L) + L);
  out[0] = one(c && c.r); out[1] = one(c && c.g); out[2] = one(c && c.b);
  return out;
}

/**
 * The birth's look at age a seconds for strength s (0..1) and kick k (0..1), written into out:
 *   floor  the least share of its full size it is drawn at (the pop: 0 when no birth)
 *   glow   how much brighter it is (a share, 0 when over)
 *   ring   the strength of its ripening ring in the tone (0..1)
 *   done   true once every part is over (a < BIRTH.lifeS is false)
 * The floor holds at popTo after the pop until the ripening passes it (the caller takes the larger of the two).
 */
export function birthLook(a, s, k = 0, out = { floor: 0, glow: 0, ring: 0, done: true }) {
  const str = clamp01(s);
  if (!(str > 0) || !(a >= 0)) { out.floor = 0; out.glow = 0; out.ring = 0; out.done = true; return out; }
  const kick = clamp01(k);
  const to = BIRTH.popTo * (0.5 + 0.5 * str);
  if (a < BIRTH.popS) {
    const u = a / BIRTH.popS;
    out.floor = to * (1 - (1 - u) * (1 - u) * (1 - u)) * (1 + BIRTH.over * Math.sin(Math.PI * u));
  } else out.floor = to;
  const g = a < BIRTH.glowS ? (1 - a / BIRTH.glowS) : 0;
  out.glow = str * (BIRTH.glow + BIRTH.kickGlow * kick) * g * g;
  const r = a < BIRTH.ringS ? (1 - a / BIRTH.ringS) : 0;
  out.ring = str * BIRTH.ringA * r;
  out.done = !(a < BIRTH.lifeS);
  return out;
}

/** The motes a birth gathers in: BIRTH.motes, more on a kick, scaled by the strength (never fewer than 3 when born). */
export function birthMotes(s, k = 0) {
  const str = clamp01(s);
  if (!(str > 0)) return 0;
  return Math.max(3, Math.round((BIRTH.motes + (BIRTH.kickMotes - BIRTH.motes) * clamp01(k)) * str));
}

// ---------------------------------------------------------------- the flight per difficulty
/**
 * The beats a bubble takes from its kick to the edge: PLAY.approachBeats * DIFFICULTY[difficulty].approach rounded to
 * a whole beat in mode 'play' (not recording), else PLAY.approachBeats. Easy is exactly today's (8).
 */
export function approachBeatsFor(difficulty, mode = 'play', recording = false) {
  if (recording || (mode && mode !== 'play')) return PLAY.approachBeats;
  const d = DIFFICULTY[difficulty] || DIFFICULTY.easy;
  const k = Number.isFinite(d.approach) && d.approach > 0 ? d.approach : 1;
  return Math.max(2, Math.round(PLAY.approachBeats * k));
}

// ---------------------------------------------------------------- places on the picture
/** The picture the places were set on: the far screen's 9:16 portrait before round 10 (sync/heart.js SCREENS.far,
 *  60 degrees tall), its half width and half height in degrees. */
export const PICTURE_REF = Object.freeze({ halfAz: 16.875, halfEl: 30 });
/** The picture's own share of PICTURE_REF across (az) and up (el), each at most 1 (a wider picture spreads nothing out);
 *  { az: 1, el: 1 } with no picture known. Into out. */
export function pictureK(face, out = { az: 1, el: 1 }) {
  const ok = face && Number.isFinite(face.halfAz) && Number.isFinite(face.halfEl);
  out.az = ok ? Math.max(0.3, Math.min(1, face.halfAz / PICTURE_REF.halfAz)) : 1;
  out.el = ok ? Math.max(0.3, Math.min(1, face.halfEl / PICTURE_REF.halfEl)) : 1;
  return out;
}
/** A place { az, el } on the picture drawn in toward its middle (az 0, el mid) by k = pictureK(face); into out. */
export function towardMiddle(az, el, mid, k, out = { az: 0, el: 0 }) {
  const m = Number.isFinite(mid) ? mid : el;
  out.az = az * k.az;
  out.el = m + (el - m) * k.el;
  return out;
}
