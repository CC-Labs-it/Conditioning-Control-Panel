/* ============================================================================
 * dome/cut/play/laser.js - pass 22 (lane BLADE), the Laser's pure maths: the
 * beam's touch against a card, the cut's line, the swing ladder and the beam's
 * look over its four bars. No three.js and no DOM, so node tests import it bare.
 *
 * bladeTouch, cutLine, planeShare, clipToBox and beamPad are the retired blade's
 * (git 1c0d0a443b play/rules.js, round 2 and 3), brought back unchanged but for
 * the names of their constants: the owner threw the always-on blade out for a
 * shooter, and today's laser is his own ask, a four-bar treat earned by shooting.
 *
 * Every point is in the play FIELD (metres, origin at the seated eye, -Z ahead).
 * ==========================================================================*/

import { PLAY, LASER, sweepMul } from '../core/contract.js';

const DEG = Math.PI / 180;
const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);
const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : (v === v ? v : 0));

/**
 * BLADE: the beam's touch (round 2: touch is a cut, at any speed). How long it is, how far past the card's plane its
 * tip still counts, how thick a card counts for a beam lying along it, how much bigger than drawn a card counts, how
 * far the touch point must move in a frame for the cut line to follow the motion.
 */
export const BLADE = Object.freeze({
  lengthM: PLAY.bladeM, // the beam's length (6 m: the round 3 answer to "the blade could not reach cards in flight")
  startM: 0.03,
  reachM: 0.08,         // a beam that stops this short of the plane still crosses it (a forgiving tip)
  slabM: 0.02,          // a beam lying this near the card's face touches it
  margin: 0.12,         // the card counts this share bigger on each side (forgiving)
  padDeg: 1.2,          // and this many degrees bigger, seen from the hand
  samples: 24,          // points along the beam tested for a sweep through the plane and for lying on the face
  stillM: 0.002,        // the touch point moved less than this in a frame: the cut line runs along the beam itself
});

/**
 * The beam's look (pass 22 design): it grows over growS to its length, a white core in the preset's second colour,
 * half width w0 at the hand to w1 at the tip; it thins over the last bar and draws back over backS; three thin
 * afterimages trail a swing; motes along it. The ready cue: a pilot beam pilotM long breathing at pilotHz.
 */
export const BEAM = Object.freeze({
  growS: 0.35,
  backS: 0.5,
  w0: 0.008,            // half widths in metres (second pass: 5 to 45 mm read as a hairline in the stills)
  w1: 0.09,
  thinTo: 0.45,         // the width share left at the very end of the last bar
  ghosts: 3,            // afterimages behind a swing
  ghostS: 0.09,         // each afterimage is this much older than the one before (s)
  ghostA: 0.28,         // the first afterimage's strength (the others fall off)
  ghostMinDeg: 0.6,     // the beam moved less than this since the oldest afterimage: none drawn
  motes: 10,             // motes along the beam (motion full)
  pilotM: 0.06,
  pilotHz: 0.5,
  rays: 3,              // bubbles and words are tested on this many rays between last frame's beam and this one
  sparksFrom: 3,        // a swing's cuts shed a few sparks from its third cut on
});

/** How much bigger (metres on each side) a card counts for a beam whose start is `dist` metres away (BLADE.padDeg). */
export function beamPad(dist) { return Math.max(0, dist) * Math.tan(BLADE.padDeg * DEG); }

/**
 * Where the line a -> b crosses the plane through c with unit normal n: the share s along it (any real), or null when
 * the line runs along the plane.
 */
export function planeShare(a, b, c, n) {
  const da = (a.x - c.x) * n.x + (a.y - c.y) * n.y + (a.z - c.z) * n.z;
  const db = (b.x - c.x) * n.x + (b.y - c.y) * n.y + (b.z - c.z) * n.z;
  const d = da - db;
  if (Math.abs(d) < 1e-9) return null;
  return da / d;
}

/**
 * Clip the 2D segment p0 -> p1 to the box |x| <= hw, |y| <= hh (Liang-Barsky). Answers [s0, s1] (shares along the
 * segment) or null when it misses the box.
 */
export function clipToBox(x0, y0, x1, y1, hw, hh) {
  let s0 = 0, s1 = 1;
  const dx = x1 - x0, dy = y1 - y0;
  const p = [-dx, dx, -dy, dy], q = [x0 + hw, hw - x0, y0 + hh, hh - y0];
  for (let i = 0; i < 4; i++) {
    if (Math.abs(p[i]) < 1e-12) { if (q[i] < 0) return null; continue; }
    const r = q[i] / p[i];
    if (p[i] < 0) { if (r > s1) return null; if (r > s0) s0 = r; } else { if (r < s0) return null; if (r < s1) s1 = r; }
  }
  return s1 > s0 ? [s0, s1] : null;
}

const DIAG = Math.SQRT1_2;
// scratch, so a test against every card in every frame allocates nothing
const LB0 = { x: 0, y: 0, z: 0 }, LT0 = { x: 0, y: 0, z: 0 }, LB1 = { x: 0, y: 0, z: 0 }, LT1 = { x: 0, y: 0, z: 0 };
const X0 = { x: 0, y: 0 }, X1 = { x: 0, y: 0 };
const inBox = (x, y, hw, hh) => Math.abs(x) <= hw && Math.abs(y) <= hh;
function toLocal(p, card, o) {
  const dx = p.x - card.c.x, dy = p.y - card.c.y, dz = p.z - card.c.z;
  o.x = dx * card.r.x + dy * card.r.y + dz * card.r.z;
  o.y = dx * card.u.x + dy * card.u.y + dz * card.u.z;
  o.z = dx * card.n.x + dy * card.n.y + dz * card.n.z;
  return o;
}
function crossing(b, t, reach, o) {
  const d = b.z - t.z;
  if (Math.abs(d) < 1e-9) return NaN;
  const s = b.z / d;
  const L = Math.hypot(t.x - b.x, t.y - b.y, t.z - b.z) || 1;
  if (s < -reach / L || s > 1 + reach / L) return NaN;
  o.x = b.x + (t.x - b.x) * s; o.y = b.y + (t.y - b.y) * s;
  return s;
}

/**
 * The beam's test against one card this frame, at any speed. The beam is a segment from base to tip, given at the
 * last frame (b0, t0) and now (b1, t1); prev false means there is no last frame. It touches when its line crosses the
 * card's plane inside the card now or swept across the card since the last frame, when a point along it passed
 * through the plane inside the card (an edge-on chop), or when a point along it lies on the face now.
 * Card = { c, r, u, n, hw, hh } (unit right, up, facing). Answers null, or writes and answers out = { x0, y0, x1, y1 }
 * (the touch in the card's own right / up metres), { lx, ly } (the cut line's unit direction there), dir (that
 * direction in the field), speed (m/s of the touch point) and at (the field point of the touch).
 */
export function bladeTouch(card, b0, t0, b1, t1, dt, out = null, reach = BLADE.reachM, prev = true, pad = 0) {
  const o = out || { x0: 0, y0: 0, x1: 0, y1: 0, lx: 0, ly: 0, dir: { x: 0, y: 0, z: 0 }, speed: 0, at: { x: 0, y: 0, z: 0 } };
  if (!(card.hw > 0) || !(card.hh > 0) || !(Math.abs(card.n.x) + Math.abs(card.n.y) + Math.abs(card.n.z) > 0.5)) return null;
  const m = 1 + BLADE.margin, p = pad > 0 ? pad : 0, HW = card.hw * m + p, HH = card.hh * m + p;
  toLocal(b1, card, LB1); toLocal(t1, card, LT1);
  const was = !!prev && !!b0 && !!t0;
  if (was) { toLocal(b0, card, LB0); toLocal(t0, card, LT0); }
  let found = false, mx = 0, my = 0, move = 0, move3 = 0;
  const s1 = crossing(LB1, LT1, reach, X1);
  if (s1 === s1) {
    const s0 = was ? crossing(LB0, LT0, reach, X0) : NaN;
    if (s0 === s0) {
      const clip = clipToBox(X0.x, X0.y, X1.x, X1.y, HW, HH);
      if (clip) {
        const ax = X0.x + (X1.x - X0.x) * clip[0], ay = X0.y + (X1.y - X0.y) * clip[0];
        const bx = X0.x + (X1.x - X0.x) * clip[1], by = X0.y + (X1.y - X0.y) * clip[1];
        o.x0 = ax; o.y0 = ay; o.x1 = bx; o.y1 = by;
        mx = X1.x - X0.x; my = X1.y - X0.y; move = Math.hypot(mx, my);
        found = true;
      }
    } else if (inBox(X1.x, X1.y, HW, HH)) {
      o.x0 = o.x1 = X1.x; o.y0 = o.y1 = X1.y;
      if (was) {
        const px = LB0.x + (LT0.x - LB0.x) * s1, py = LB0.y + (LT0.y - LB0.y) * s1, pz = LB0.z + (LT0.z - LB0.z) * s1;
        mx = X1.x - px; my = X1.y - py; move = Math.hypot(mx, my); move3 = Math.hypot(mx, my, pz);
      }
      found = true;
    }
  }
  if (!found) {
    const N = BLADE.samples;
    for (let k = 0; k <= N && !found; k++) {
      const s = k / N;
      const x1 = LB1.x + (LT1.x - LB1.x) * s, y1 = LB1.y + (LT1.y - LB1.y) * s, z1 = LB1.z + (LT1.z - LB1.z) * s;
      let x0 = x1, y0 = y1, z0 = z1;
      if (was) { x0 = LB0.x + (LT0.x - LB0.x) * s; y0 = LB0.y + (LT0.y - LB0.y) * s; z0 = LB0.z + (LT0.z - LB0.z) * s; }
      if (was && (z0 > 0) !== (z1 > 0) && Math.abs(z0 - z1) > 1e-9) {
        const q = z0 / (z0 - z1);
        const x = x0 + (x1 - x0) * q, y = y0 + (y1 - y0) * q;
        if (inBox(x, y, HW, HH)) { o.x0 = o.x1 = x; o.y0 = o.y1 = y; found = true; }
      }
      if (!found && Math.abs(z1) <= BLADE.slabM && inBox(x1, y1, HW, HH)) { o.x0 = o.x1 = x1; o.y0 = o.y1 = y1; found = true; }
      if (found) { mx = x1 - x0; my = y1 - y0; move = Math.hypot(mx, my); move3 = Math.hypot(mx, my, z1 - z0); }
    }
  }
  if (!found) return null;
  if (move3 < move) move3 = move;
  if (move > BLADE.stillM && move >= 0.5 * move3) { o.lx = mx / move; o.ly = my / move; }
  else {
    const bx = LT1.x - LB1.x, by = LT1.y - LB1.y, bl = Math.hypot(bx, by), L = Math.hypot(bx, by, LT1.z - LB1.z) || 1;
    if (bl > 0.15 * L) { o.lx = bx / bl; o.ly = by / bl; } else { o.lx = DIAG; o.ly = -DIAG; }
    const hx = (o.x0 + o.x1) / 2, hy = (o.y0 + o.y1) / 2;
    o.x0 = o.x1 = hx; o.y0 = o.y1 = hy;
  }
  o.speed = dt > 0 ? move3 / dt : 0;
  const r = card.r, u = card.u;
  o.dir.x = r.x * o.lx + u.x * o.ly; o.dir.y = r.y * o.lx + u.y * o.ly; o.dir.z = r.z * o.lx + u.z * o.ly;
  const cx = (o.x0 + o.x1) / 2, cy = (o.y0 + o.y1) / 2;
  o.at.x = card.c.x + r.x * cx + u.x * cy; o.at.y = card.c.y + r.y * cx + u.y * cy; o.at.z = card.c.z + r.z * cx + u.z * cy;
  return o;
}

/**
 * The cut's line in the card's own unit square (x, y in -1..1, the card's half sizes): the half-plane one half keeps,
 * as [nx, ny, d] with nx * x + ny * y >= d on that half. The other half keeps the opposite.
 */
export function cutLine(hit, hw, hh) {
  const ax = hit.x0 / hw, ay = hit.y0 / hh, bx = hit.x1 / hw, by = hit.y1 / hh;
  let dx = bx - ax, dy = by - ay;
  const L = Math.hypot(dx, dy);
  if (L < 1e-6) { dx = hit.lx; dy = hit.ly; } else { dx /= L; dy /= L; }
  const nx = -dy, ny = dx;
  const mx = (ax + bx) / 2, my = (ay + by) / 2;
  return [nx, ny, nx * mx + ny * my];
}

/**
 * The stroke a cut leaves on a card's face, in the field: two points on the face, a and b, through the touch along the
 * cut line, reaching past the card (the 'cut' event's line; cards.js finds the face points again from them).
 */
export function strokeOf(hit, card, out) {
  const o = out || { a: { x: 0, y: 0, z: 0 }, b: { x: 0, y: 0, z: 0 } };
  const cx = (hit.x0 + hit.x1) / 2, cy = (hit.y0 + hit.y1) / 2, k = Math.hypot(card.hw, card.hh) * 1.2;
  const r = card.r, u = card.u;
  const ax = cx - hit.lx * k, ay = cy - hit.ly * k, bx = cx + hit.lx * k, by = cy + hit.ly * k;
  o.a.x = card.c.x + r.x * ax + u.x * ay; o.a.y = card.c.y + r.y * ax + u.y * ay; o.a.z = card.c.z + r.z * ax + u.z * ay;
  o.b.x = card.c.x + r.x * bx + u.x * by; o.b.y = card.c.y + r.y * bx + u.y * by; o.b.z = card.c.z + r.z * bx + u.z * by;
  return o;
}

/**
 * The swing ladder: cuts at most LASER.sweepBeats apart are one swing; each cut answers its multiplier (sweepMul of
 * its place in the swing). beatS the seconds of one beat now.
 */
export function createSweep() {
  let last = -1e9, n = 0, best = 0;
  return {
    cut(t, beatS) {
      const gap = LASER.sweepBeats * (beatS > 0 ? beatS : 0.5);
      if (t - last > gap + 1e-9) n = 0;
      last = t;
      const mul = sweepMul(n);
      n++; if (n > best) best = n;
      return mul;
    },
    get n() { return n; },
    get best() { return best; },
    reset() { last = -1e9; n = 0; },
  };
}

/**
 * The beam's look at time t of a laser that runs since..until (seconds, the song's clock), beatS a beat: grow 0..1
 * (its length's share), width 0..1 (its width's share: 1, thinning over the last bar to BEAM.thinTo), alpha 0..1, and
 * whether it is drawn at all. After `until` it draws back over BEAM.backS. Every change rises and falls over at least
 * 0.3 s (comfort rule).
 */
export function beamLook(t, since, until, beatS, out = { grow: 0, width: 0, alpha: 0, on: false }) {
  const barS = 4 * (beatS > 0 ? beatS : 0.5);
  if (!(t >= since) || !(until > since) || t >= until + BEAM.backS) { out.grow = 0; out.width = 0; out.alpha = 0; out.on = false; return out; }
  const up = clamp01((t - since) / BEAM.growS);
  const e = 1 - (1 - up) * (1 - up);
  let width = 1;
  const tail = (until - t) / barS;   // bars left
  if (tail < 1) width = BEAM.thinTo + (1 - BEAM.thinTo) * clamp01(tail);
  let grow = e, alpha = e;
  if (t > until) {
    const b = clamp01((t - until) / BEAM.backS);
    grow = 1 - b * b; alpha = 1 - b; width = BEAM.thinTo * (1 - 0.5 * b);
  }
  out.grow = grow; out.width = width; out.alpha = alpha; out.on = grow > 0.001 && alpha > 0.001;
  return out;
}

/**
 * Pass 23 (lane FLAIR): where the beam ends. The room in the field (origin the seated eye): the picture is a patch of
 * a sphere round the eye (haze/bus.js heart { r, el, halfAz, halfEl }), the wall is the dome's tiles (core/state.js
 * ROOM: tiles between 5.5 and 6.8 m round the same centre, taken at their near face, wallR), the floor lies floorY under the eye
 * (ROOM.centreY). All three are closed forms: no mesh is asked in a frame.
 */
export const ROOM_END = Object.freeze({ wallR: 5.45, floorY: -1.2, maxM: 7.6 });   // just inside the tiles' near face (5.5 m), so no tile hides the beam's end

/** The share s >= 0 where the ray o + d * s (d unit) leaves the sphere of radius R round the origin, or -1. */
export function sphereExit(o, d, R) {
  const b = o.x * d.x + o.y * d.y + o.z * d.z;
  const c = o.x * o.x + o.y * o.y + o.z * o.z - R * R;
  const q = b * b - c;
  if (!(q >= 0)) return -1;
  const s = -b + Math.sqrt(q);
  return s > 0 ? s : -1;
}

/**
 * The beam's end: the nearest of the picture's face, the floor and the wall along the ray o + d * s (d unit), no
 * further than maxM. Writes and answers out { kind: 'video' | 'floor' | 'wall' | '', s, p, n } (p the point, n the
 * surface's unit normal into the room); kind '' when nothing lies within maxM.
 */
export function beamEnd(o, d, heart, out, maxM = ROOM_END.maxM, room = ROOM_END) {
  const e = out || { kind: '', s: 0, p: { x: 0, y: 0, z: 0 }, n: { x: 0, y: 1, z: 0 } };
  let kind = '', s = maxM;
  if (heart && heart.r > 0.5) {
    const sv = sphereExit(o, d, heart.r);
    if (sv > 0 && sv < s) {
      const x = o.x + d.x * sv, y = o.y + d.y * sv, z = o.z + d.z * sv;
      const el = Math.asin(clamp(y / heart.r, -1, 1)), az = Math.atan2(-x, -z);
      if (Math.abs(az) <= heart.halfAz && Math.abs(el - heart.el) <= heart.halfEl) { kind = 'video'; s = sv; }
    }
  }
  if (d.y < -1e-6) {
    const sf = (room.floorY - o.y) / d.y;
    if (sf > 0 && sf < s) { kind = 'floor'; s = sf; }
  }
  const sw = sphereExit(o, d, room.wallR);
  if (sw > 0 && sw < s) { kind = 'wall'; s = sw; }
  e.kind = kind; e.s = kind ? s : maxM;
  e.p.x = o.x + d.x * e.s; e.p.y = o.y + d.y * e.s; e.p.z = o.z + d.z * e.s;
  if (kind === 'floor') { e.n.x = 0; e.n.y = 1; e.n.z = 0; }
  else {
    const L = Math.hypot(e.p.x, e.p.y, e.p.z) || 1;
    e.n.x = -e.p.x / L; e.n.y = -e.p.y / L; e.n.z = -e.p.z / L;
  }
  return e;
}

/** The pilot beam's breath at time t: 0..1, a slow sine at BEAM.pilotHz (never faster than 3 Hz). */
export function pilotBreath(t) { return 0.55 + 0.45 * Math.sin(t * Math.PI * 2 * BEAM.pilotHz); }

/** The beam's half width at share s along it (0 the hand, 1 the tip), metres. */
export function beamWidth(s) { return BEAM.w0 + (BEAM.w1 - BEAM.w0) * clamp(s, 0, 1); }
