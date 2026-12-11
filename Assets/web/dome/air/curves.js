/* ============================================================================
 * dome/air/curves.js - the numbers of the air (lane B), with no three.js and
 * no DOM, so the node tests import them bare.
 *
 * Every family of the air reads dome.depth through depthShare() (0 at the
 * session's start depth, 1 at its fullest) and dims itself by dimFactor() with
 * its own k from DIM_K, never by a dark sheet in front of the eye.
 * ==========================================================================*/

import { DEPTH_START, ROOM } from '../core/state.js';

export const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : (v === v ? v : 0));
export const smooth = (a, b, x) => { const t = clamp01((x - a) / (b - a)); return t * t * (3 - 2 * t); };
export const lerp = (a, b, t) => a + (b - a) * t;

/** How far into the arc a depth is: 0 at DEPTH_START (the room is already alive there), 1 at depth 1. */
export function depthShare(depth) {
  return clamp01((Number(depth) - DEPTH_START) / (1 - DEPTH_START));
}

/** Each family's k in `1 - k * dome.dim` (the brief: dust and mist about 0.5, bubbles 0.4, floor 0.5). */
export const DIM_K = Object.freeze({ floor: 0.5, mist: 0.5, dust: 0.5, bubbles: 0.4, breath: 0.45, trails: 0.3 });
export function dimFactor(k, dim) { return 1 - (Number(k) || 0) * clamp01(Number(dim) || 0); }

/**
 * Wave 6: the share of full movement a family keeps this frame, from the frame state's `motion` (core/motion.js
 * motionK: 1 in full, 0.5 in the low motion setting, eased between). A state without it moves fully.
 */
export function motionShare(s) {
  const m = s && s.motion;
  return typeof m === 'number' && m === m ? clamp01(m) : 1;
}

// ---- bubbles ------------------------------------------------------------------
export const BUBBLES = Object.freeze({
  min: 12,               // at DEPTH_START
  max: 40,               // at depth 1
  popShallowS: 9,        // one pops on its own about every 9 s shallow ...
  popDeepS: 3,           // ... and every 3 s deep
  rMin: 0.085,           // m, the film's radius (wave 2: a touch bigger, so the face inside reads)
  rMax: 0.17,
  elMinDeg: -12,         // where they drift, seen from the head
  elMaxDeg: 58,
  growS: 1.4,            // s, a new bubble swells in (an in of more than 300 ms)
  popS: 0.36,            // s, a popped bubble swells and fades out (the out)
  matureS: 3,            // s, a bubble pops on its own only after this long
  touchM: 0.06,          // m, a hand within the film radius plus this pops it
  aimMarginDeg: 1.5,     // deg, a ray passing this close to the film's edge (seen from the ray's start) is on it, for
                         // hover and press; tune it from the headset's press log (window.__dome.lanes.air.pressLog())
});
export function bubbleTarget(depth) { return Math.round(lerp(BUBBLES.min, BUBBLES.max, depthShare(depth))); }
export function popInterval(depth) { return lerp(BUBBLES.popShallowS, BUBBLES.popDeepS, depthShare(depth)); }

// ---- dust ---------------------------------------------------------------------
export const DUST_ROOM = Object.freeze({
  count: 1500,
  bursts: 8,             // pop scatters alive at once (a dozen motes each)
  perBurst: 12,
  rMin: ROOM.nearClear,  // m from the head's vertical axis
  rMax: 5,
  yLow: 0.06,            // m above the floor
  yHigh: 4.2,
  burstLifeS: 2.4,
  handR: 0.34,           // m: motes inside this part round a tracked hand ...
  pushM: 0.16,           // ... pushed aside by up to this much
});
export function dustDensity(depth) { return lerp(0.55, 1.0, depthShare(depth)); }
export function dustWarmth(depth) { return smooth(0.1, 0.95, depthShare(depth)); }
/** The swirl round the vertical axis in rad/s at horizontal radius r (slower far out, a touch faster deep). */
export function swirlRate(r, depth) { return (0.045 + 0.02 * depthShare(depth)) * (1.6 / (0.6 + Math.max(0, r))); }

// ---- floor --------------------------------------------------------------------
export const FLOOR_LOOKS = Object.freeze(['weave', 'well', 'rings']);
/** The well's radius at the floor's centre (m) for a look at a depth: it opens slowly as the session deepens. */
export function wellRadius(look, depth) {
  const d = clamp01(Number(depth) || 0);
  if (look === 'well') return 0.5 + 2.3 * smooth(0.15, 0.9, d);
  if (look === 'rings') return 1.1 * smooth(0.5, 1.0, d);
  return 1.5 * smooth(0.45, 1.0, d);
}
/** How strong the spiral arms are (0..1): already there at the start, full at depth 1. */
export function armStrength(depth) { return lerp(0.38, 1.0, depthShare(depth)); }
/** Seconds the floor takes to turn once: slow, a little slower deep (the trance slows down). */
export function floorTurnSeconds(depth) { return lerp(110, 150, depthShare(depth)); }

// ---- breathing light -----------------------------------------------------------
export const BREATH_PERIOD_S = 10;          // six swells a minute
/** 0..1, a smooth swell: 0 at the start of each breath, 1 half way. */
export function breathAt(tSec) { return 0.5 - 0.5 * Math.cos((2 * Math.PI * (Number(tSec) || 0)) / BREATH_PERIOD_S); }

// ---- payloads -----------------------------------------------------------------
/**
 * Every effect a pop can fire. Washes cover the whole view (the comfort guard counts them). Wave 4, the owner: "the
 * subliminal bubbles should not show frames of images, just the subliminal text and snap", so the picture subliminal
 * (`subpic`) is gone: a subliminal is a word, and pictures belong to the flash bubble (flashbatch.js).
 */
export const PAYLOADS = Object.freeze(['flash', 'subword', 'spiral', 'pink', 'melt', 'glitch', 'gifwash']);
export const WASHES = Object.freeze(['pink', 'melt', 'glitch', 'gifwash']);
export const isWash = (p) => WASHES.includes(p);

/**
 * Weights of each payload at a depth: subliminals and flashes from the start, spirals and washes grow in. The word
 * carries the weight the word and the picture subliminal had between them, so as many bubbles wear the subliminal
 * face as before and every one of them is a word.
 */
export function payloadWeights(depth) {
  const s = depthShare(depth);
  return {
    flash: lerp(3, 2, s), subword: lerp(4.5, 4.2, s), spiral: lerp(0.8, 2.2, s),
    pink: lerp(0.8, 1.4, s), melt: lerp(0.2, 1.4, s), glitch: lerp(0.2, 1.1, s), gifwash: lerp(0.4, 1.5, s),
  };
}

/** One payload for a pop. `busy` = a wash is already showing (then no second wash is drawn). */
export function pickPayload(depth, rand = Math.random, busy = false) {
  const w = payloadWeights(depth);
  let sum = 0;
  for (const k of PAYLOADS) if (!(busy && isWash(k))) sum += w[k];
  let x = rand() * sum;
  for (const k of PAYLOADS) {
    if (busy && isWash(k)) continue;
    x -= w[k];
    if (x <= 0) return k;
  }
  return 'subword';
}

/**
 * How long a payload holds (ms): longer when deep, as the brief's "slower pulse" asks. (The flash bubble's pictures
 * keep their own plain time on screen, flashbatch.js ON_SCREEN_MS; the figure here is only how long their loan runs.)
 */
export function payloadMs(kind, depth) {
  const s = depthShare(depth);
  const base = { flash: 3600, subword: 1100, spiral: 6000, pink: 4500, melt: 6500, glitch: 3800, gifwash: 6000 }[kind] || 1200;
  return Math.round(base * lerp(1, 1.4, s));
}

/**
 * A payload's top strength over the focused tile: never above half while a tile is being watched. From wave 4 this
 * holds for what has no picture in it (the pink wash, the melt, the spiral); the pictures follow POP_PICTURES below.
 */
export const FOCUS_CAP = 0.5;

/**
 * Wave 4, the owner after wave 3: "the glitch bubble heads up images are too faint". Two causes, both measured.
 * The cap above halved every payload while a tile was watched, and from wave 3 a tile is watched nearly always
 * (looking at one for a second watches it). And the glitch drew its picture the way the Descent's flat page does,
 * as a faint luminosity under a dark sheet: with the cap, 4 percent of the picture's own light reached the eye.
 *
 * Option `poppics`: `plain` (the default) lifts the cap off the pictures a pop puts up (the flash picture, the
 * glitch's picture, the gif wash) and gives the glitch a picture that can be seen; `faint` is wave 3 exactly, kept
 * to compare on the device. Per look: cap = the pictures' strength over a watched tile; glitch = { hold: the wash's
 * own strength, mix and luma: how much of the wash is the picture and how far it is drained to grey (the shell's
 * uMapMix and uLuma), ground: how dark the sheet round the picture is }; gifwash = { hold }.
 */
export const POP_CHOICES = Object.freeze(['plain', 'faint']);
export const POP_DEFAULT = 'plain';
export const POP_PICTURES = Object.freeze({
  plain: Object.freeze({ cap: 1, glitch: Object.freeze({ hold: 0.85, mix: 0.92, luma: 0.4, ground: 0.55 }), gifwash: Object.freeze({ hold: 0.7 }) }),
  faint: Object.freeze({ cap: FOCUS_CAP, glitch: Object.freeze({ hold: 0.45, mix: 0.35, luma: 1, ground: 1 }), gifwash: Object.freeze({ hold: 0.55 }) }),
});
/** The strength a pop's picture may reach: the look's cap while a tile is watched, all of it otherwise. */
export function pictureCap(look, watched) {
  const P = POP_PICTURES[look] || POP_PICTURES[POP_DEFAULT];
  return watched ? P.cap : 1;
}
/**
 * How much of the glitch picture's own light reaches the eye in the middle of the view, by the wash shell's own
 * arithmetic (engine/xr/fx/washShell.js): the sheet's cover there times the picture's share of the sheet's colour.
 * Returns { picture, cover }: cover is how much of the dome behind the sheet hides inside the picture.
 */
export function glitchShare(look, watched) {
  const P = POP_PICTURES[look] || POP_PICTURES[POP_DEFAULT], g = P.glitch;
  const alpha = g.ground + (1 - g.ground) * g.mix * (1 - g.luma);
  const cover = alpha * g.hold * pictureCap(look, watched);
  return { picture: cover * g.mix * ((1 - g.luma) + g.luma * 0.55), cover };
}
/** The value xrPayload's Surfacing door needs so its multiplier (1 - 0.85 * drain) lands on `mul`. */
export function drainFor(mul) { return clamp01((1 - clamp01(mul)) / 0.85); }
