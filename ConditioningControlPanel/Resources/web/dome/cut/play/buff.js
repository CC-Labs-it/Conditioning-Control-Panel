/* ============================================================================
 * dome/cut/play/buff.js - the rules of Rush's shots in the play lane (pass 20,
 * lane BUFF). Pure: no three.js, no DOM, so node tests drive it bare.
 *
 * The owner: "a reward for a combo streak, meaby we can power up their shoots
 * somehow (imagine kinda like a berserker mode after X shot chained togheter
 * they gain some kind of buff that changes the gameplay a bit, making them
 * stronger"; and of everything in the pass: "provided we dont fuck up the
 * performances". The contract (core/flow.js, round 12) decides when a Rush runs
 * and which buff it deals (cut.buff); this file holds what the play lane needs
 * to give the shots that buff and to show it:
 *   aimWide      the aim cone grows with the multiplier's step (MULT.aimK at the top)
 *   gridStep     a counter of the grid's half beats (a held trigger's Stream fires on each new one)
 *   snapDelay    how long to wait for the next quarter of a beat (the option snap)
 *   rushTarget, approach   the Rush look's strength, eased in and out, thinned in its last two bars
 *   nameLook     the buff's name at the hand when a Rush begins
 *   arcJag       the lightning arc's twitch, a deterministic hash
 *   createStream the held triggers and the half beats they have fired on
 * Every number in BUFF is a guess for the owner's eye and hands.
 * ==========================================================================*/

import { MULT, RUSH, CHAIN as FLOW_CHAIN, PIERCE, STREAM, beatCount, beatTime } from '../core/contract.js';

export { PIERCE, STREAM };
/**
 * Pass 27 (lane CHAIN; the owner: "we should also sho an indicator on why the cards chain togheter, we need cues,
 * visually"). The chain's rule is the contract's (two jumps, CHAIN.reachM); its beat is longer here: the arc leaves
 * the target the player shot, runs to the next one over hopS and only then pops it, a beat of cause and then effect
 * (0.09 s read as two pops at once).
 */
export const CHAIN = Object.freeze({ ...FLOW_CHAIN, hopS: 0.34 });
/**
 * Pass 27: the chain's own colour, electric violet. Never the blue of the slow-mo or the orange of the Laser
 * (hud/cueColours.js), never the Rush's white gold. 0..255 sRGB: core (the hot line), glow (round it), ink (the dark
 * edge that makes the arc read over a bright picture), text (the count at the popped target).
 */
export const CHAIN_RGB = Object.freeze({
  core: Object.freeze([250, 238, 255]), glow: Object.freeze([190, 77, 255]), ink: Object.freeze([26, 6, 46]), text: Object.freeze([178, 58, 250]),   // the count: the arc's own violet, deep enough to read over a white picture
});

export const BUFF = Object.freeze({
  // ---- the Rush look, eased (never a jump): in over inS, out over outS; in the last thinBars bars it thins to thinTo
  inS: 0.45, outS: 0.6, thinBars: 2, thinTo: 0.4,
  // ---- the shot itself in a Rush (white gold, the longer trail, each buff's head): shotFx.js FEEL, its rush rows
  // ---- each hand's glow: a small soft dot and a thin ring at the controller (the sprite layer, no draw of its own),
  //      breathing at breathHz (never faster than 3 Hz; steady at low motion)
  handR: 0.011, handA: 0.32, handRingR: 0.024, handRingW: 0.0016, handRingA: 0.4, breathHz: 0.5,
  // ---- the aim line goes solid: its fade along the line is gone by this share, and it is this much stronger
  solid: 0.85, solidA: 1.6,
  // ---- the buff's name at the hand when a Rush begins: lifeS long, in over inS, out over outS, h metres tall, upM
  //      above the hand
  nameS: 1.5, nameInS: 0.3, nameOutS: 0.45, nameH: 0.018, nameUpM: 0.065,
  // ---- the chain's lightning arc: gone in arcS (in over arcInS), arcW metres wide at a metre from the eye, jag the
  //      share of its length it strays from the straight line, twitching twitchHz times a second (steady at low motion)
  arcS: 0.25, arcInS: 0.04, arcLowInS: 0.12, arcLowS: 0.4, arcW: 0.0045, jag: 0.07, twitchHz: 2.5, arcSegs: 12, arcs: 6,
  // ---- pass 27 (CHAIN): the chain's own arc, thick enough to read over a picture card. It runs from the shot target
  //      to the next over chainRunS (CHAIN.hopS: it arrives as the target pops), holds chainHoldS and fades over
  //      chainOutS; its light rises over chainInS (0.3 s, nothing flashes). chainW metres wide (half) at a metre from
  //      the eye, the running head chainHeadK wider; chainJag the share of its length it strays; chainEdge the share
  //      of the arc the head's soft front spans. At low motion it does not run or twitch: it rises whole and fades.
  chainRunS: 0.34, chainInS: 0.3, chainHoldS: 0.22, chainOutS: 0.5, chainLowOutS: 0.7, chainW: 0.0045, chainHeadK: 0, chainJag: 0.07,   /* pass 28 (the owner: "they were perfect before, rn they read as a cardboard and are super thick"): the old arc's width and jag; 0.032, 0.6, 0.1 before */ chainEdge: 0.3,
  // ---- the count at the popped target ("chain 2"): countS long, in over countInS, out over countOutS, countH metres
  //      tall at a metre from the eye, countUpM above the target (and a little more as it rises)
  countS: 1.1, countInS: 0.3, countOutS: 0.4, countH: 0.058, countNumK: 1.4, countUpM: 0.07, countRiseM: 0.035, counts: 4,
  // ---- sounds on the grid (option snap): the next quarter of a beat
  snapFrac: 0.25,
});

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : (v === v ? v : 0));

/** How much wider the aim cone is at the multiplier's step: 1 at step 1, 1 + MULT.aimK at MULT.top, linear between. */
export function aimWide(step, M = MULT) {
  const s = Number(step) || 1;
  return 1 + M.aimK * clamp01((s - 1) / Math.max(1, M.top - 1));
}

/** The beat t sits in: { prev, span } (the beat at or before t and the time to the next), with the bpm past the ends. */
export function beatSpan(grid, t, out = { prev: 0, span: 0.6 }) {
  const bs = 60 / ((grid && grid.bpm) || 100);
  const c = beatCount(grid, t);
  let prev = c > 0 ? beatTime(grid, c - 1) : null;
  let next = beatTime(grid, c);
  if (prev == null) {
    const first = beatTime(grid, 0);
    const b0 = first == null ? 0 : first;
    prev = b0 + Math.floor((t - b0) / bs) * bs;
    next = prev + bs;
  } else if (next == null || !(next > prev)) next = prev + bs;
  out.prev = prev; out.span = next - prev;
  return out;
}

const _bs = { prev: 0, span: 0.6 };
/**
 * A counter of the grid's steps of `stepBeats` (STREAM.stepBeats: half beats) at t: it grows by one at every step
 * of the grid, beat by beat as the analysis placed them, and never runs backwards while t grows.
 */
export function gridStep(grid, t, stepBeats = STREAM.stepBeats) {
  const per = Math.max(1, Math.round(1 / Math.max(1e-3, stepBeats)));
  const b = beatSpan(grid, t, _bs);
  const c = beatCount(grid, t);
  const n = c > 0 ? c - 1 : Math.round((b.prev - (beatTime(grid, 0) || 0)) / b.span);
  return n * per + Math.min(per - 1, Math.floor(((t - b.prev) / b.span) * per + 1e-6));
}

/** Seconds from t to the next quarter of a beat (0 when t is on one): never more than a quarter of the beat. */
export function snapDelay(grid, t, frac = BUFF.snapFrac) {
  const b = beatSpan(grid, t, _bs);
  const q = b.span * frac;
  if (!(q > 0)) return 0;
  const into = (t - b.prev) - Math.floor((t - b.prev) / q + 1e-9) * q;
  return into < 1e-3 || q - into < 1e-3 ? 0 : q - into;
}

/** Where the Rush look heads now: 0 off; on, 1, thinning to BUFF.thinTo through its last BUFF.thinBars bars (left 0..1). */
export function rushTarget(on, left, bars = RUSH.bars) {
  if (!on) return 0;
  const barsLeft = clamp01(left) * bars;
  if (barsLeft >= BUFF.thinBars) return 1;
  return BUFF.thinTo + (1 - BUFF.thinTo) * clamp01(barsLeft / BUFF.thinBars);
}
/** One step of the look toward its target: rises at 1 / BUFF.inS a second, falls at 1 / BUFF.outS (never a jump). */
export function approach(cur, target, dt) {
  const d = target - cur;
  if (d > 0) return Math.min(target, cur + Math.max(0, dt) / BUFF.inS);
  if (d < 0) return Math.max(target, cur - Math.max(0, dt) / BUFF.outS);
  return cur;
}
/** The eased look for a raw share v (smoothstep), so it eases into and out of every change. */
export const ease = (v) => { const x = clamp01(v); return x * x * (3 - 2 * x); };

/** The buff's name at age a: { alpha, rise 0..1, done }. */
export function nameLook(a, out = { alpha: 0, rise: 0, done: true }) {
  out.done = !(a >= 0 && a < BUFF.nameS);
  if (out.done) { out.alpha = 0; out.rise = 1; return out; }
  out.alpha = ease(a / BUFF.nameInS) * ease((BUFF.nameS - a) / BUFF.nameOutS);
  out.rise = 1 - Math.pow(1 - a / BUFF.nameS, 2);
  return out;
}
/** The words shown at the hand, one per buff. */
export const BUFF_NAMES = Object.freeze({ chain: 'chain', pierce: 'pierce', stream: 'stream', laser: 'laser' });   // pass 22 (BLADE): the laser's name shows where a Rush names its buff

/** An arc's alpha at age a (s); low (Gentle Visuals) rises and falls slower. 0 once over. */
export function arcAlpha(a, low = false) {
  const life = low ? BUFF.arcLowS : BUFF.arcS, rise = low ? BUFF.arcLowInS : BUFF.arcInS;
  if (!(a >= 0) || a >= life) return 0;
  return ease(a / rise) * (1 - ease((a - rise) / Math.max(1e-3, life - rise)));
}

/** Pass 27: the chain arc's life (s): the run, the hold, the fade (longer at low motion). */
export function chainLife(low = false) { return BUFF.chainRunS + BUFF.chainHoldS + (low ? BUFF.chainLowOutS : BUFF.chainOutS); }
/**
 * Pass 27: the chain arc's light at age a (s), 0..1: up over BUFF.chainInS (never faster), full through the hold,
 * down over the fade. 0 once over.
 */
export function chainAlpha(a, low = false) {
  const life = chainLife(low);
  if (!(a >= 0) || a >= life) return 0;
  const out = low ? BUFF.chainLowOutS : BUFF.chainOutS;
  return ease(a / BUFF.chainInS) * ease((life - a) / out);
}
/** Pass 27: how far along the arc its head has run at age a, 0..1 (eased out, there at BUFF.chainRunS); 1 at low motion. */
export function chainHead(a, low = false) {
  if (low) return 1;
  const u = clamp01(a / BUFF.chainRunS);
  return 1 - (1 - u) * (1 - u);
}
/** Pass 27: the share of the arc's light at s (0..1 along it) with its head at h: full behind the head, a soft front. */
export function chainFront(s, h, edge = BUFF.chainEdge) {
  if (h >= 1) return 1;
  return clamp01((h * (1 + edge) - s) / edge);
}
/** Pass 27: the count at a popped target at age a: { alpha, rise 0..1, done }. */
export function countLook(a, out = { alpha: 0, rise: 0, done: true }) {
  out.done = !(a >= 0 && a < BUFF.countS);
  if (out.done) { out.alpha = 0; out.rise = 1; return out; }
  out.alpha = ease(a / BUFF.countInS) * ease((BUFF.countS - a) / BUFF.countOutS);
  out.rise = 1 - Math.pow(1 - a / BUFF.countS, 2);
  return out;
}

/** A hash 0..1 of two whole numbers, the arc's twitch (the same on every run). */
export function arcJag(seed, i) {
  let h = (Math.imul(seed | 0, 0x9e3779b1) ^ Math.imul((i | 0) + 17, 0x85ebca6b)) >>> 0;
  h = Math.imul(h ^ (h >>> 15), 0x2c1b3c6d) >>> 0;
  h = (h ^ (h >>> 12)) >>> 0;
  return h / 4294967296;
}

/** The distance from a to b if it is within reach (CHAIN.reachM), else Infinity: the chain's pick. */
export function chainNear(a, b, reach = CHAIN.reachM) {
  const d = Math.hypot(b.x - a.x, b.y - a.y, b.z - a.z);
  return d <= reach ? d : Infinity;
}

/**
 * When a pierce shot reaches a target `s` metres along its line of `len`, as a share of the flight's time: the shot
 * leaves the hand eased (shotFx.js along: share of the way = share of the time ^ ease), so this is its inverse.
 */
export function pierceAt(s, len, launchEase) {
  if (!(len > 0)) return 1;
  return Math.pow(clamp01(s / len), 1 / Math.max(1e-3, launchEase));
}

/** The held triggers (a hand, the flat page's button, a probe) and the grid step each last fired on. */
export function createStream() {
  const hands = new Map();
  const rec = (hand) => { let h = hands.get(hand); if (!h) { h = { held: false, step: 0 }; hands.set(hand, h); } return h; };
  return {
    /** The trigger went down at t: the press fires as always, the first Stream shot waits for the next step. */
    press(hand, t, grid) { const h = rec(hand); h.held = true; h.step = gridStep(grid, t); },
    release(hand) { const h = hands.get(hand); if (h) h.held = false; },
    releaseAll() { for (const h of hands.values()) h.held = false; },
    held(hand) { const h = hands.get(hand); return !!(h && h.held); },
    /** True once per new step of the grid while the hand is held (and the step is booked). */
    due(hand, t, grid) {
      const h = hands.get(hand);
      if (!h || !h.held) return false;
      const n = gridStep(grid, t);
      if (n > h.step) { h.step = n; return true; }
      if (n < h.step) h.step = n;   // a seek back: wait for the next step from here
      return false;
    },
  };
}
