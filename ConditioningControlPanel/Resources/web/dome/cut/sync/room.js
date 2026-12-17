/* ============================================================================
 * dome/cut/sync/room.js - what the room does with the round 12 rules (lane
 * ROOM, pass 20). Pure: no three.js, no DOM; node tests import it bare. The
 * sync, show, haze and hud lanes each read it, so the four answer the same
 * numbers:
 *
 *   STILL_TONE   the one cool tone the room drains to in a Stillness (sync/
 *                tone.js holds it over the section's own pair)
 *   roomRate()   how fast the room's own clocks run now: cut.still.rate,
 *                capped at STILL.roomMax (1 at rest, low in a hold)
 *   LADDER       which share of the room each step of the multiplier lights:
 *                the waveform (steps 2 and 3), the collage seams (4 and 5),
 *                the floor spiral (6 and 7), the steam (8); a Rush runs at
 *                the top step, so all four are lit
 *   ramp()       a level moved toward its target no faster than its full
 *                range in riseS (up) or fallS (down): nothing ever flashes
 *   holdLights() the four small lights on the waveform in a hold, one out per
 *                beat (cut.still.left beats remaining)
 *   createSetTotal()  the set's points gathered into one total: the score
 *                gained from 'release' to the last 'markpop', shown once
 * ==========================================================================*/

import { STILL } from '../core/contract.js';

/** The Stillness tone: ice blue at both ends, one tone (sRGB hex, as the wheel is written). A guess to tune. */
export const STILL_TONE = Object.freeze({ id: 'still', name: 'ice', a: '#5ab8ff', b: '#3d78ff' });
/** The tone crosses in this fast at a squeeze and back this fast at the release (seconds, both at least 0.3). */
export const STILL_CROSS = Object.freeze({ inS: 0.35, outS: 0.6 });

export const LADDER = Object.freeze({
  wave: Object.freeze([2, 3]),     // the first step lights half of it, the second all of it
  seams: Object.freeze([4, 5]),
  floor: Object.freeze([6, 7]),
  steam: Object.freeze([8, 8]),
  riseS: 0.6,                      // each part eases in over this long (the brief: at least 0.5 s) ...
  fallS: 0.8,                      // ... and out over this long
});

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v === v ? v : 0);

/** The room's own clocks' rate now (cut.still.rate capped at STILL.roomMax); 1 with no flow. Pure. */
export function roomRate(cut) {
  const r = cut && cut.still ? Number(cut.still.rate) : 1;
  return Number.isFinite(r) && r > 0 ? Math.min(STILL.roomMax, r) : 1;
}

/** One part of the ladder's target for a multiplier x: 0 under its first step, 0.5 on it, 1 from its second. Pure. */
export function ladderOf(part, x) {
  const s = LADDER[part];
  if (!s) return 0;
  const v = Math.floor(Number(x) || 0);
  if (v >= s[1]) return 1;
  return v >= s[0] ? 0.5 : 0;
}

/** v moved toward target over at least riseS for the full range going up, fallS going down. Pure. */
export function ramp(v, target, dt, riseS = LADDER.riseS, fallS = LADDER.fallS) {
  if (!(dt > 0)) return v;
  const up = target > v;
  const step = dt / Math.max(0.05, up ? riseS : fallS);
  return up ? Math.min(target, v + step) : Math.max(target, v - step);
}

/**
 * createLadder() -> { step(dt, x), wave, seams, floor, steam }: the four parts eased toward the ladder for the
 * multiplier in force x (cut.mult.x; 1 with flow=off, so all stay 0 at rest).
 */
export function createLadder() {
  const L = { wave: 0, seams: 0, floor: 0, steam: 0 };
  L.step = (dt, x) => {
    for (const k of ['wave', 'seams', 'floor', 'steam']) L[k] = ramp(L[k], ladderOf(k, x), dt);
    return L;
  };
  return L;
}

/**
 * The four lights' targets in a hold: light i (0 left .. 3 right) is lit while more than i beats are left, so the
 * rightmost goes out first, one a beat. Out of a hold all are out. Writes into out (length 4). Pure but for out.
 */
export function holdLights(on, left, out) {
  for (let i = 0; i < STILL.beats; i++) out[i] = on && Number(left) > i + 1e-6 ? 1 : 0;
  return out;
}

/**
 * Pass 22 (lane SCORE): the knob board=on|off (default on), read from the lane's params, else the page's own address
 * (the house hands its lanes params without the page's knobs). Returns 'on' or 'off'. Pure but for location.
 */
export function boardKnob(params) {
  const has = (q) => q && typeof q.has === 'function' && q.has('board');
  let q = has(params) ? params : null;
  if (!q && typeof location !== 'undefined' && location && location.search != null) q = new URLSearchParams(location.search);
  return q && q.get && q.get('board') === 'off' ? 'off' : 'on';
}
/** The boarddev= knob as a list of words (x5, lost, rush, s9), from the params, else the page's address. */
export function boardDev(params) {
  const has = (q) => q && typeof q.has === 'function' && q.has('boarddev');
  let q = has(params) ? params : null;
  if (!q && typeof location !== 'undefined' && location && location.search != null) q = new URLSearchParams(location.search);
  const v = q && q.get ? q.get('boarddev') : null;
  return v ? String(v).split(',').map((s) => s.trim()).filter(Boolean) : [];
}

/** Pass 22 (lane SCORE): the room darkens round the targets as the streak builds, at most this much more dim. */
export const FOCUS = Object.freeze({ dim: 0.25, full: 12, laser: 0.8, slewS: 1.2, maxDim: 0.8 });
/**
 * How far the room is drawn in round the targets, 0..1: the streak over FOCUS.full hits, held at FOCUS.laser while a
 * laser runs (lane BLADE's cut.laser), 0 with the board off, flow off, in a theater mode, a take or out of play. Pure.
 */
export function focusOf(cut, boardOn = true) {
  if (!boardOn || !cut || !cut.flowOn || cut.theater || cut.recording || cut.phase !== 'play') return 0;
  if (cut.laser && cut.laser.on) return FOCUS.laser;
  const n = cut.streak ? Number(cut.streak.n) || 0 : 0;
  return Math.max(0, Math.min(1, n / FOCUS.full));
}

/** How long the set's total shows, seconds, and its fade in and out. */
export const TOTAL = Object.freeze({ showS: 1.2, fadeS: 0.3 });

/**
 * createSetTotal() -> { release(score), markpop(last), frame(dt, score) -> { text, alpha } | null, stats }: on
 * 'release' it notes the score; after the LAST 'markpop' (read a frame later, once the play lane has booked it) the
 * points gained since are the total, shown for TOTAL.showS with soft edges. A cancelled hold (cancel()) shows nothing.
 */
export function createSetTotal() {
  const st = { base: null, due: false, total: 0, age: -1, shown: 0 };
  return {
    release(score) { st.base = Math.max(0, Number(score) || 0); st.due = false; },
    markpop(last) { if (last && st.base != null) st.due = true; },
    cancel() { st.base = null; st.due = false; },
    frame(dt, score) {
      if (st.due) {
        st.due = false;
        st.total = Math.max(0, Math.round((Number(score) || 0) - st.base));
        st.base = null;
        if (st.total > 0) { st.age = 0; st.shown++; }
      }
      if (st.age < 0) return null;
      st.age += Math.max(0, dt || 0);
      const a = st.age, f = TOTAL.fadeS, end = TOTAL.showS + f;
      if (a >= end) { st.age = -1; return null; }
      return { total: st.total, alpha: clamp01(Math.min(a / f, (end - a) / f)) };
    },
    get stats() { return { shown: st.shown, total: st.total, showing: st.age >= 0 }; },
  };
}
