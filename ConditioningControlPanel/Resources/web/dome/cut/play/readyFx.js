/* ============================================================================
 * dome/cut/play/readyFx.js - pass 22, lane READY: the Stillness shows when it
 * is ready (the owner, seated: "an heads up indicator showing us when its
 * ready (like a lightning eff on the left pad a circle expanding with
 * particles ... lets add visual indicators that hint at the ready of the
 * slomo").
 *
 * Only the LEFT grip starts the Stillness now (the right grip is kept for the
 * next power-up and does nothing yet); the charge ring lives at the left hand.
 * The moment the charge is ready ('charge' with ready true) the left hand gets
 * ONE burst over READY.burstS: a soft lightning arc over the controller (lane
 * BUFF's chain arc, buffFx.js createArcs, with a slow shape of its own) and a
 * ring that opens outward from the hand with a few particles riding it (the
 * play lane's ring and dot sprites, no new texture). While the Stillness stays
 * ready and unused the ring breathes once a bar (a slow swell on the song's
 * own bar, never a blink) and a short arc runs every second bar.
 *
 * THE PERFORMANCE LAW: the ring and the particles ride the sprite layer that
 * already draws (no draw of their own); the arcs are lane BUFF's one arc mesh,
 * one draw while an arc lives and none at rest. Nothing allocates in a frame.
 * Comfort: everything rises over at least READY.riseS (0.3 s), no flash, no
 * strobe (the breath is one swell a bar, under half a hertz at any tempo the
 * game plays). Low motion: no arc, no particles, no swell; the ring opens as a
 * soft glow only.
 *
 * Pure but for draw(), which writes sprites and fires arcs handed in.
 * ==========================================================================*/

import { beatAt } from '../core/contract.js';

/** The hand that starts the Stillness: the left grip, or the flat page (Space, the right mouse button). */
export const STILL_HAND = 'left';
export function stillHand(hand) { return hand === STILL_HAND || hand === 'mouse'; }

export const READY = Object.freeze({
  burstS: 0.6,          // the ready burst, all of it
  riseS: 0.3,           // rising over this long (the comfort floor), then falling to nothing by burstS
  ringTo: 3.4,          // the ring opens from the charge ring's radius to this many of it
  ringW: 0.08,          // its line, a share of the charge ring's radius
  ringA: 0.55,
  sparks: 6,            // the particles riding the ring
  sparkR: 0.1,          // a particle's radius, a share of the charge ring's radius
  sparkA: 0.75,
  arcBackM: 0.07,       // the arc runs over the controller: from this far behind the ring...
  arcUpM: 0.012,        // ...a little above the hand...
  arcAheadM: 0.02,      // ...to this far past the ring
  barBeats: 4,          // a bar of the song
  breathR: 0.1,         // the ring swells by this share of itself at the top of a breath
  breathA: 0.5,         // and its ready glow by this share
  arcEveryBars: 2,      // a short arc every second bar while ready
  shortArcK: 0.6,       // the short arc is this long of the burst's
  shortS: 0.55,         // and lives this long (rising over riseS)
});

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : (v === v ? v : 0));
const sstep = (a, b, x) => { const t = clamp01((x - a) / (b - a)); return t * t * (3 - 2 * t); };

/** An arc's shape for buffFx createArcs: rises over inS, gone by lifeS. */
export const BURST_ARC = Object.freeze({ inS: READY.riseS, lifeS: READY.burstS });
export const SHORT_ARC = Object.freeze({ inS: READY.riseS, lifeS: READY.shortS });
/** A shaped arc's alpha at age a (s): a smooth rise over inS, a smooth fall to 0 at lifeS. 0 before and after. */
export function shapeAlpha(a, shape) {
  if (!shape || !(a >= 0) || a >= shape.lifeS) return 0;
  return sstep(0, shape.inS, a) * (1 - sstep(shape.inS, shape.lifeS, a));
}

/**
 * The ready burst `age` seconds in: { a (its strength 0..1), k (how far the ring has opened 0..1), done }. a rises
 * over READY.riseS and falls to 0 at READY.burstS; low motion keeps the ring where it starts. Into out. Pure.
 */
export function burstLook(age, low = false, out = { a: 0, k: 0, done: true }) {
  if (!(age >= 0) || age >= READY.burstS) { out.a = 0; out.k = low ? 0 : 1; out.done = true; return out; }
  out.a = shapeAlpha(age, BURST_ARC);
  const u = clamp01(age / READY.burstS);
  out.k = low ? 0 : 1 - (1 - u) * (1 - u) * (1 - u);   // eased out: opens quickly, settles
  out.done = false;
  return out;
}

/** The song's bar at t: { bar (whole bars since the grid's first beat), phase 0..1 through it }. Into out. Pure. */
export function barAt(grid, t, out = { bar: 0, phase: 0 }) {
  const b = beatAt(grid, Number(t) || 0);
  const n = Number.isFinite(b.n) ? b.n : 0;
  const beats = n + clamp01(b.phase);
  out.bar = Math.floor(beats / READY.barBeats);
  out.phase = clamp01((beats - out.bar * READY.barBeats) / READY.barBeats);
  return out;
}

/** The breath 0..1 for a bar's phase: one slow swell a bar, 0 on the bar line and 1 halfway (never a step). Low: 0.5. */
export function breathOf(phase, low = false) {
  if (low) return 0.5;
  return 0.5 - 0.5 * Math.cos(Math.PI * 2 * clamp01(phase));
}

/** Whether a short arc is due on entering bar `bar` from `last` (every READY.arcEveryBars bars). Pure. */
export function arcDue(last, bar) {
  return Number.isFinite(bar) && bar !== last && ((bar % READY.arcEveryBars) + READY.arcEveryBars) % READY.arcEveryBars === 0;
}

/**
 * createReadyFx() -> { start(), stop(), draw(sprites, arcs, p, d, eye, r, grid, t, dt, low, cols, ready, a), stats() }
 * p: the charge ring's centre, d: the controller's aim, r: the ring's radius, cols: { ring, spark } 0..255 arrays.
 * ready: the Stillness ready now. a: the ring's shown share (0..1). Answers the breath 0..1 the ring should wear this
 * frame (0 when not ready).
 *
 * Pass 33, lane GLOW (the owner: "the ready burst is not even visible, lets make that a glow that comes from the
 * bottom right/left color coded"): the burst at the hand is RETIRED. Nothing draws it any more: no lightning arc at the
 * ready moment, no short arc every second bar, no opening ring, no particles; the moment of ready is the corner glow in
 * the view (hud/corners.js). What stays: the hand's charge ring breathing once a bar while ready (the breath this
 * answers), the ring on the pointer (readyAim.js) and the bars beside the video. sprites, arcs, d, eye, r, cols and a
 * are still taken so the play lane's call is unchanged, and never read. Gives back BUFF's arc draw (1 while an arc
 * lived: 0.6 s at the moment, 0.55 s every second bar while ready). burstLook, BURST_ARC and SHORT_ARC stay exported for
 * the board's socket ring (hud/board.js) and the arcs' shape (buffFx.js).
 */
export function createReadyFx() {
  let readies = 0;
  const bar = { bar: 0, phase: 0 };
  return {
    /** The charge just became ready: counted only (pass 33: no burst). */
    start() { readies++; },
    /** Not ready any more: nothing to stop (pass 33). */
    stop() {},
    draw(sprites, arcs, p, d, eye, r, grid, t, dt, low, cols, ready, a = 1) {
      if (!ready || !p) return 0;
      return breathOf(barAt(grid, t, bar).phase, low);
    },
    get bursting() { return false; },
    stats: () => ({ bursts: 0, shorts: 0, bursting: false, readies, retired: true }),
  };
}
