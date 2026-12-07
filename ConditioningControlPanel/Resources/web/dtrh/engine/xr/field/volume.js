/* ============================================================================
 * engine/xr/field/volume.js - the headset's play VOLUME: how far away each
 * bubble floats (VR wave 6, depth).
 *
 * Wave 2 laid the whole field on one shell at 2.2 m, which in stereo read as a
 * sheet of stickers right behind the HUD. Here every bubble keeps the
 * direction shell.js gives its px (x to azimuth, y to elevation, unchanged, so
 * the rules and the hit test by direction stay the flat game's) and gets its
 * OWN distance along that direction, between DEPTH.nearM and DEPTH.farM. Its
 * world size scales with that distance so its angular size, the thing the
 * game's balance rests on, is exactly what the flat game gives it.
 *
 * What a bubble's depth means (baseDepth, targetDepth):
 *  - big slow giants (the video and gif rain lives, Heavy Drop treats, any
 *    bubble over GIANT_PX) sit at the back of the volume;
 *  - everything else spreads over the middle by a golden-ratio sequence of the
 *    spawn order, small things (rabbits, hearts, droplets, materials) a little
 *    nearer than big ones;
 *  - the DOM's own stacking comes nearest: a bubble born over live bubbles
 *    takes a depth in front of every one it overlaps (the newer sibling is on
 *    top on the flat page), and a held bubble (CSS raises it) lifts toward the
 *    player while the hold runs;
 *  - a live bubble drifts slowly toward the player as its fuse runs down, and
 *    the darter rabbit weaves in and out as it darts.
 * Every change of target is eased and capped at DEPTH.maxSpeedMps, so nothing
 * pops between layers. The HUD keep-out (hudFloor) is a continuous floor over
 * direction, never a step.
 *
 * Pure and allocation free when handed `out` objects; no THREE in here.
 * ==========================================================================*/

import { degPerPx } from './shell.js';

/** The numbers of the play volume. Change them here and nothing else. */
export const DEPTH = Object.freeze({
  nearM: 1.3,            // the nearest a bubble floats from the rig origin
  farM: 4.5,             // the farthest
  refM: 2.2,             // the wave 2 shell: where the fx layer and the off-bubble cursor stay
  giantBand: [0.74, 1],  // giants: this part of the volume (0 = near, 1 = far)
  restBand: [0.06, 0.66], // everything else (1.5 to 3.4 m: the nearest 0.2 m is kept for the DOM stacking, holds and fuses)
  stackGapM: 0.22,       // a bubble born over another sits at least this much nearer
  holdLiftM: 0.3,        // a held bubble lifts this much toward the player (kept small: the hold must not slide off the ray)
  fuseDriftM: 0.45,      // a live drifts this much nearer over its whole fuse
  weaveM: 0.28,          // the darter's weave, each way
  weaveHz: 0.25,         // its rate (0.28 m at 0.25 Hz peaks near 0.44 m a second, under the cap)
  easeS: 0.45,           // time constant of every eased depth change
  maxSpeedMps: 0.8,      // and its cap, metres a second
  hudClearM: 1.6,        // nothing nearer than this in the solid angle behind a HUD panel
  hudMarginDeg: 6,       // the floor ramps in over this many degrees round each keep-out box (0.3 m, so 0.075 m a degree at most)
  wordLeadM: 0.15,       // a pop word starts this much nearer than its bubble
  wordRiseM: 0.25,       // and comes this much further toward the player as it fades
});

/**
 * The depth planes (VR wave 12; a Quest 3S admin: "There's only one plane that bubbles can spawn on [...] and it's
 * *very* close to your face [...] at least like 5/6 different planes [...] with the current plane being the closest
 * one"). Plane 0 is the whole volume above (nearM to farM, with its stacking, holds and fuses): today's plane. Behind
 * it stand five far planes. A bubble on a far plane keeps the field's own px, but the field is drawn there as a
 * smaller screen further off: its direction is the flat game's angle times `k` (drawn in toward straight ahead at the
 * horizon, the way a far screen narrows), so a far plane spans less of the view and needs less turning of the head,
 * and its size is its px times `k`, never under `minDeg` in view so a ray still takes it. Every plane keeps inside
 * `wallM` of the tube's axis (the tube is 5.5 m in radius, engine/tunnel.js), the widest field being 110 degrees.
 * `share` is how often a newly bound bubble goes to each plane (plane 0 first); the big slow giants, the darter, the
 * hearts, droplets and materials (spilled where something popped) and the quick goldens stay on plane 0, an escort
 * rides its host's plane and a bubble born over a far one stacks in front of it on that plane.
 */
export const PLANES = Object.freeze({
  far: Object.freeze([
    Object.freeze({ d: 5.0, k: 0.66 }),
    Object.freeze({ d: 6.5, k: 0.56 }),
    Object.freeze({ d: 8.0, k: 0.49 }),
    Object.freeze({ d: 10.0, k: 0.42 }),
    Object.freeze({ d: 12.5, k: 0.34 }),
  ]),
  share: Object.freeze([0.34, 0.15, 0.14, 0.13, 0.12, 0.12]),
  jitter: 0.05,          // a far bubble sits within this part of its plane's distance, either way (not a flat sheet)
  minDeg: 4.2,           // the least a far bubble spans in view (its own size when that is smaller already)
  wallM: 4.3,            // the farthest any far plane reaches off the axis (the widest field, 110 by 70 degrees)
  stackGapM: 0.35,       // a bubble born over a far one sits this much nearer, on that plane
});
const PLANE_KINDS_NEAR = new Set(['darter', 'heart', 'droplet', 'material', 'golden']);
const PLASTIC = 0.7548776662466927;   // a second low-discrepancy sequence, so the plane and the depth spread never line up

/** The far plane a 1-based index names (1..5), or null for plane 0. */
export function farPlane(i) { return i >= 1 && i <= PLANES.far.length ? PLANES.far[i - 1] : null; }

/**
 * Which plane a newly bound bubble takes (0 = today's volume, 1..5 the far planes). seq = its bind order,
 * inherit = the plane it must share (an escort's host, a far bubble it was born over), or -1 for its own pick.
 */
export function pickPlane(b, seq, inherit = -1) {
  if (inherit >= 0) return inherit;
  const sp = (b && b.spec) || {};
  if (isGiant(b) || PLANE_KINDS_NEAR.has(sp.kind)) return 0;   // (an Incognito run's disguised bubbles take planes too)
  const u = (seq * PLASTIC) % 1;
  let acc = 0;
  for (let i = 0; i < PLANES.share.length; i++) { acc += PLANES.share[i]; if (u < acc) return i; }
  return 0;
}

/** The distance a bubble on far plane i (1..5) floats at, spread a little within the plane by its seq. */
export function planeDepth(i, seq) {
  const P = farPlane(i);
  if (!P) return DEPTH.refM;
  const ld = (seq * 0.6180339887498949) % 1;
  return P.d * (1 + PLANES.jitter * (2 * ld - 1));
}

/** The size factor for a bubble `deg` degrees wide on the flat game drawn on a plane of factor k: k, held to minDeg. */
export function planeSizeK(k, deg) {
  if (!(k < 1)) return 1;
  if (!(deg > 0)) return k;
  return Math.min(1, Math.max(k, PLANES.minDeg / deg));
}

const D2R = Math.PI / 180;
const GIANT_PX = 200;            // a bubble this many field px wide counts as a giant
const GIANT_IDS = new Set(['video', 'htlink']);
const PHI = 0.6180339887498949;

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
const smooth = (u) => u * u * (3 - 2 * u);
const lerp = (a, b, u) => a + (b - a) * u;

/** Metres a run of field px spans at distance d, measured flat across the line of sight (exact angle kept). */
export function metresForPx(px, w, h, d) {
  const ang = Math.max(0, px) * degPerPx(w, h) * D2R;
  return 2 * d * Math.tan(Math.min(1.5, ang / 2));
}

/** The angle (radians) a width of m metres at distance d subtends, flat across the line of sight. */
export function angleOf(m, d) {
  return 2 * Math.atan(m / (2 * Math.max(1e-6, d)));
}

/** Is this bubble one of the big slow ones? */
export function isGiant(b) {
  const sp = (b && b.spec) || {};
  return GIANT_IDS.has(sp.variantId) || (sp.payMult >= 3 && sp.speedMult < 0.6) || (b && b.size >= GIANT_PX);
}

/**
 * The depth a bubble is born with. seq = its bind order (spreads them), live = the field's
 * live set with depthOf(b) for the ones already placed (null when unplaced), so a bubble born
 * over others comes in front of them.
 */
export function baseDepth(b, seq, live, depthOf) {
  const span = DEPTH.farM - DEPTH.nearM;
  const ld = (seq * PHI) % 1;
  let u;
  if (isGiant(b)) u = lerp(DEPTH.giantBand[0], DEPTH.giantBand[1], ld);
  else {
    const sizeK = clamp01(((b.size || 100) - 60) / (GIANT_PX - 60));
    u = lerp(DEPTH.restBand[0], DEPTH.restBand[1], 0.6 * ld + 0.4 * sizeK);
  }
  let d = DEPTH.nearM + span * u;
  if (live && depthOf) {
    for (const o of live) {
      if (o === b || o.state !== 'live') continue;
      const od = depthOf(o);
      if (od == null) continue;
      const reach = ((o.size || 0) + (b.size || 0)) / 2;
      if (Math.hypot(o.x - b.x, o.y - b.y) < reach && d > od - DEPTH.stackGapM) d = od - DEPTH.stackGapM;
    }
  }
  return Math.max(DEPTH.nearM, Math.min(DEPTH.farM, d));
}

/**
 * Where a placed bubble wants to be this frame: its base, lifted while held, drifting in as its fuse
 * runs down, the darter weaving. t = seconds, phase = a per-bubble offset, m = motion scale (0 keeps it still).
 */
export function targetDepth(b, base, t, phase, m) {
  let d = base;
  if (b.ring && b.spec && b.spec.kind === 'live' && b.fuseTotal > 0) {
    d -= DEPTH.fuseDriftM * (1 - clamp01(Math.max(0, b.fuseLeft) / b.fuseTotal));
  }
  if (b.channel) d -= DEPTH.holdLiftM;
  if (b.spec && b.spec.kind === 'darter' && m > 0) {
    d += DEPTH.weaveM * Math.min(1, m) * Math.sin((t * DEPTH.weaveHz + phase) * Math.PI * 2);
  }
  // a bubble on a far plane (wave 12) keeps its plane: the volume's far edge never pulls it in
  return Math.max(DEPTH.nearM, Math.min(Math.max(DEPTH.farM, base), d));
}

/** One eased step from cur toward target over dt seconds, never faster than DEPTH.maxSpeedMps. */
export function easeDepth(cur, target, dt) {
  if (!(dt > 0)) return cur;
  let step = (target - cur) * (1 - Math.exp(-dt / DEPTH.easeS));
  const cap = DEPTH.maxSpeedMps * dt;
  if (step > cap) step = cap; else if (step < -cap) step = -cap;
  return cur + step;
}

/**
 * The HUD keep-out, head-relative degrees (az + right, el + up), one box per group of head-locked panels
 * at 1 m, each grown a little past the panel's own size (sizes from the CSS px widths and text rows in
 * game/xrHud.js at the kit's 0.0875 degrees a CSS px):
 *  - the left column: stats (-22, -14, 16 x 15 deg), gold (-22, -26.5) and bag (-22, -31) chips;
 *  - the right column: the kit (22, -15) and the toasts (22, -31);
 *  - the bottom middle: the wake line (0, -25), the credit mark (-8, -37, engine/xr/credit.js) and the
 *    voice line and its skip (engine/xr/voice/look.js: -11, -36 and 0, -18);
 *  - the top middle: the countdown and ready beats (0, 9) and the announcement banner (0, 16).
 * headLocked follows the head's position and yaw (never pitch), so each box turns with the head's yaw
 * (hudFloor's headYawDeg). The space straight ahead between them (about 26 degrees wide, el -16 to +4),
 * where most of the field is, keeps the near layer.
 */
export const HUD_KEEP_OUT = Object.freeze([
  Object.freeze({ allAz: false, az: -22, halfAz: 10, elLo: -35, elHi: -5.5 }),
  Object.freeze({ allAz: false, az: 22, halfAz: 10.5, elLo: -37, elHi: -5.5 }),
  Object.freeze({ allAz: false, az: -4, halfAz: 17, elLo: -42, elHi: -16 }),
  Object.freeze({ allAz: false, az: 0, halfAz: 14.5, elLo: 4.5, elHi: 23.5 }),
]);

function wrapDeg(a) {
  let v = a % 360;
  if (v > 180) v -= 360; else if (v < -180) v += 360;
  return v;
}

/**
 * The nearest depth allowed in a direction: DEPTH.hudClearM inside a keep-out box grown by the
 * thing's own angular radius, ramping smoothly down to `base` over DEPTH.hudMarginDeg outside it, and no
 * floor at all (0) beyond. base is the nearest the caller ever draws (DEPTH.nearM for bubbles), so the
 * floor is continuous for it: crossing the margin moves a thing at most 0.3 m over 6 degrees, about
 * 0.075 m a degree at the ramp's steepest. azDeg / elDeg are measured from the head (headYawDeg = where
 * the HUD faces), radDeg = angular radius.
 */
export function hudFloor(azDeg, elDeg, radDeg, headYawDeg = 0, base = DEPTH.nearM) {
  let w = 0;
  for (let i = 0; i < HUD_KEEP_OUT.length; i++) {
    const box = HUD_KEEP_OUT[i];
    const g = radDeg;
    let dEl = 0;
    if (elDeg < box.elLo - g) dEl = box.elLo - g - elDeg;
    else if (elDeg > box.elHi + g) dEl = elDeg - box.elHi - g;
    let dAz = 0;
    if (!box.allAz) {
      const rel = Math.abs(wrapDeg(azDeg - headYawDeg - box.az));
      if (rel > box.halfAz + g) dAz = rel - box.halfAz - g;
    }
    const out = Math.hypot(dEl, dAz);
    const k = 1 - smooth(clamp01(out / DEPTH.hudMarginDeg));
    if (k > w) w = k;
  }
  return w > 0 ? base + (DEPTH.hudClearM - base) * w : 0;
}

/** Is a direction (with its angular radius) inside a keep-out box itself (not just its margin)? */
export function behindHud(azDeg, elDeg, radDeg, headYawDeg = 0) {
  for (let i = 0; i < HUD_KEEP_OUT.length; i++) {
    const box = HUD_KEEP_OUT[i];
    if (elDeg < box.elLo - radDeg || elDeg > box.elHi + radDeg) continue;
    if (box.allAz) return true;
    if (Math.abs(wrapDeg(azDeg - headYawDeg - box.az)) <= box.halfAz + radDeg) return true;
  }
  return false;
}

/** The yaw (degrees, + to the right) a quaternion turns the -Z forward to, ignoring pitch and roll. */
export function yawDegOf(q) {
  const fx = -2 * (q.x * q.z + q.w * q.y);
  const fz = -(1 - 2 * (q.x * q.x + q.y * q.y));
  return Math.atan2(fx, -fz) / D2R;
}

/**
 * Direction (degrees) of a rig-space point as seen from a head at (hx, hy, hz): writes { az, el } into out.
 */
export function dirFrom(px, py, pz, hx, hy, hz, out) {
  const dx = px - hx, dy = py - hy, dz = pz - hz;
  const len = Math.hypot(dx, dy, dz) || 1;
  out.az = Math.atan2(dx, -dz) / D2R;
  out.el = Math.asin(Math.max(-1, Math.min(1, dy / len))) / D2R;
  out.len = len;
  return out;
}

/**
 * The painter's order for a field drawable at distance dist from the head: farther draws first, nearer
 * over it (transparency needs back to front), all inside one band so the HUD (20) stays on top.
 * tie = a tiny stable tie-breaker (the bind order).
 */
export function orderFor(base, dist, tie = 0) {
  return base + 0.02 + 0.95 * (1 - clamp01(dist / ORDER_SPAN_M)) + (tie % 100) * 1e-7;
}
// wave 12: the span covers the far planes too, so a far bubble is still painted behind a nearer one
const ORDER_SPAN_M = Math.max(DEPTH.farM, PLANES.far[PLANES.far.length - 1].d * (1 + PLANES.jitter)) + 2;
