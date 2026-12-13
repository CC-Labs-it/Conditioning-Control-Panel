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
 * p: the charge ring's centre, d: the controller's aim (null on the flat page: no arc), r: the ring's radius,
 * cols: { ring, spark } 0..255 arrays. ready: the Stillness ready now. a: the ring's shown share (0..1).
 * Answers the breath 0..1 the ring should wear this frame (0 when not ready).
 */
export function createReadyFx() {
  let age = -1, lastBar = null, bursts = 0, shorts = 0, fired = false;
  let arc = null;
  const look = { a: 0, k: 0, done: true };
  const bar = { bar: 0, phase: 0 };
  const R_ = { x: 1, y: 0, z: 0 }, U_ = { x: 0, y: 1, z: 0 };
  const _from = { x: 0, y: 0, z: 0 }, _to = { x: 0, y: 0, z: 0 };
  function axes(p, eye) {
    // the ring faces the eye: right = up x toward-eye, up = toward-eye x right
    let fx = eye.x - p.x, fy = eye.y - p.y, fz = eye.z - p.z;
    const fl = Math.hypot(fx, fy, fz) || 1; fx /= fl; fy /= fl; fz /= fl;
    let rx = fz, rz = -fx;   // (0,1,0) x f
    const rl = Math.hypot(rx, rz) || 1; rx /= rl; rz /= rl;
    R_.x = rx; R_.y = 0; R_.z = rz;
    U_.x = fy * rz; U_.y = fz * rx - fx * rz; U_.z = -fy * rx;
  }
  function arcPoints(p, d, k) {
    _from.x = p.x - d.x * READY.arcBackM * k; _from.y = p.y - d.y * READY.arcBackM * k + READY.arcUpM; _from.z = p.z - d.z * READY.arcBackM * k;
    _to.x = p.x + d.x * READY.arcAheadM * k; _to.y = p.y + d.y * READY.arcAheadM * k + READY.arcUpM * 0.4; _to.z = p.z + d.z * READY.arcAheadM * k;
  }
  function follow(k, p, d, len) {
    if (!k || !k.live || (k.shape !== BURST_ARC && k.shape !== SHORT_ARC)) return;   // never a chain arc that took the record over
    arcPoints(p, d, len);
    k.from.x = _from.x; k.from.y = _from.y; k.from.z = _from.z;
    k.to.x = _to.x; k.to.y = _to.y; k.to.z = _to.z;
  }
  return {
    /** The charge just became ready: the burst begins (the next draw fires its arc). */
    start() { age = 0; fired = false; lastBar = null; bursts++; },
    /** Not ready any more (a squeeze, a reset): the burst and the breath stop; a live arc runs out on its own. */
    stop() { age = -1; lastBar = null; arc = null; },
    draw(sprites, arcs, p, d, eye, r, grid, t, dt, low, cols, ready, a = 1) {
      if (!ready || !p) { if (age >= 0) this.stop(); return 0; }
      barAt(grid, t, bar);
      const breath = breathOf(bar.phase, low);
      if (age >= 0) {
        if (!fired && arcs && d && !low) { fired = true; arcPoints(p, d, 1); arc = arcs.fire(_from, _to, 4111, false, BURST_ARC); }
        burstLook(age, low, look);
        if (!look.done && sprites) {
          axes(p, eye);
          const rr = r * (1 + (READY.ringTo - 1) * look.k);
          sprites.ring(p.x, p.y, p.z, rr, r * READY.ringW * (1 - 0.4 * look.k), cols.ring[0], cols.ring[1], cols.ring[2], READY.ringA * look.a * a);
          if (!low) {
            for (let i = 0; i < READY.sparks; i++) {
              const ang = (i / READY.sparks) * Math.PI * 2 + 0.4;
              const ca = Math.cos(ang) * rr, sa = Math.sin(ang) * rr;
              sprites.dot(p.x + R_.x * ca + U_.x * sa, p.y + R_.y * ca + U_.y * sa, p.z + R_.z * ca + U_.z * sa,
                r * READY.sparkR * (1 - 0.5 * look.k), cols.spark[0], cols.spark[1], cols.spark[2], READY.sparkA * look.a * a);
            }
          }
        }
        if (d) follow(arc, p, d, 1);
        age += Math.max(0, Number(dt) || 0);
        if (look.done) { age = -1; lastBar = bar.bar; }   // the breath takes over; its first short arc two bars on
        return look.done ? breath : 0;
      }
      // the breath, and a short arc every second bar
      if (lastBar == null) lastBar = bar.bar;
      if (arcDue(lastBar, bar.bar) && arcs && d && !low) { arcPoints(p, d, READY.shortArcK); arc = arcs.fire(_from, _to, 977 + shorts, false, SHORT_ARC); shorts++; }
      lastBar = bar.bar;
      if (d) follow(arc, p, d, READY.shortArcK);
      return breath;
    },
    get bursting() { return age >= 0; },
    stats: () => ({ bursts, shorts, bursting: age >= 0 }),
  };
}
