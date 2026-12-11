/* ============================================================================
 * dome/cut/words/fx/flight.js - the shape of a word's life in the air (lane
 * WORDFX, round 2; lane WORDSHOT, round 4). Pure, node tested.
 *
 * The words lane (cursor.js wordPose) owns where a word IS: printed on the
 * video, drifting out to where it hangs, hanging, melting. That pose is also
 * the box a shot must hit (cut.live.words), so this file never moves the
 * word's middle; it only adds what the eye needs:
 *   - the lift-off: over LIFT.s from flyAt, which is exactly PLAY.leadS, the
 *     word peels off the picture (a turn about its lower edge that settles
 *     back), gains its thickness and trades its printed ink for its material,
 *     so it is FULLY FORMED on its kick;
 *   - the turn: a few degrees of yaw that shows the depth, largest mid drift,
 *     a small settled lean where it hangs.
 * ==========================================================================*/

import { PLAY } from '../../core/contract.js';

export const LIFT = Object.freeze({ s: PLAY.leadS, peelRad: 0.5, imprintS: 0.6 });
export const CURVE = Object.freeze({ sideM: 0, upM: 0, yawRad: 0.2, arriveYawRad: 0.07, pitchRad: 0.08, arrivePitchRad: 0.1 });

const smooth = (u) => (u <= 0 ? 0 : u >= 1 ? 1 : u * u * (3 - 2 * u));

/** How far along its drift a word is, from its distance to the eye (screenDist far, nearDist where it hangs): 0..1. */
export function flightU(dist, screenDist, nearDist) {
  const u = (screenDist - dist) / Math.max(1e-6, screenDist - nearDist);
  return u < 0 ? 0 : u > 1 ? 1 : u;
}

/** A stable side (1 or -1) for a word, from its key. */
export function sideOfKey(key) {
  let h = 2166136261;
  const s = String(key);
  for (let i = 0; i < s.length; i++) { h ^= s.charCodeAt(i); h = Math.imul(h, 16777619); }
  return (h >>> 0) % 2 ? 1 : -1;
}

/**
 * The turn at drift progress u: { side, up (always 0: the middle stays on the target box), yaw, pitch (rad) }. side
 * is 1 or -1, motion the dome's motion scale.
 */
export function flightShape(u, side, motion = 1, out = {}) {
  out.side = 0;
  out.up = 0;
  out.yaw = side * (CURVE.yawRad * Math.sin(Math.PI * u) + CURVE.arriveYawRad * smooth(u)) * motion;
  // the top leans toward the eye, so the lit tops of the letters show their depth
  out.pitch = (CURVE.pitchRad * Math.sin(Math.PI * u) + CURVE.arrivePitchRad * smooth(u)) * motion;
  return out;
}

/**
 * The lift-off s seconds after flyAt: { thick 0..1 (its depth grows), print 0..1 (the printed ink still showing),
 * peel (rad about its lower edge, top toward the eye, back to 0 by LIFT.s) }. At LIFT.s (its kick) it is whole.
 */
export function liftOff(s, motion = 1, out = {}) {
  const k = s <= 0 ? 0 : s >= LIFT.s ? 1 : s / LIFT.s;
  out.thick = smooth(k);
  out.print = 1 - smooth(Math.min(1, k * 1.4));
  out.peel = LIFT.peelRad * Math.sin(Math.PI * k) * motion;
  return out;
}

/** How melted a passing word is from the opacity the words lane gives it (1 whole, 0 gone): 0..1. */
export function meltOf(opacity) { const o = opacity < 0 ? 0 : opacity > 1 ? 1 : opacity; return 1 - o; }
