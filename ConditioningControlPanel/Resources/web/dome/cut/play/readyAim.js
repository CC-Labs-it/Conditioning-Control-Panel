/* ============================================================================
 * dome/cut/play/readyAim.js - pass 23, lane HUD: the pointer wears the ready
 * power-up (the owner: "indicate visually even is not looking that those power
 * ups are ready").
 *
 * Where he looks is where his aim lands, so the aim carries the sign:
 *   - the LEFT hand's aim line and its aim mark wear blue (pass 23: amber) while the
 *     Stillness (the left grip) is ready and unused
 *   - the RIGHT hand's wear the laser's colour while the Laser (the right grip)
 *     is ready and unused
 *   - a thin ring sits round that hand's aim point (on the target it meets, or
 *     the line's far end), breathing once a bar with the hand's own ring
 *     (readyFx.js breathOf); on the flat page the pointer's ring takes the
 *     ready one (the Stillness first)
 * Every tint rises and falls over READY_AIM.riseS (0.3 s); low motion keeps the
 * tint and a steady ring (no breath).
 *
 * Pass 24 (lane CUES): one colour language (hud/cueColours.js): the slow-mo's
 * signs are BLUE and the Laser's ORANGE everywhere, so the left hand's tint and
 * ring are READY_AIM.blue and the right hand's READY_AIM.orange (no longer the
 * niche's second colour, which the laser's beam keeps). The hand rings in
 * play/index.js read the same two.
 *
 * THE PERFORMANCE LAW: no draw of its own. The tint is two uniforms of the aim
 * lines' own draw (play/index.js createLines); the ring and the mark ride the
 * sprite layer that already draws. Nothing allocates in a frame. Pure but for
 * ring(), which writes one sprite handed in.
 * ==========================================================================*/

import { barAt, breathOf } from './readyFx.js';
import { CUE_RGB } from '../hud/cueColours.js';   // pass 24 (lane CUES)

export const READY_AIM = Object.freeze({
  riseS: 0.3,                       // the tint rises and falls over this long
  blue: CUE_RGB.slow,               // pass 24 (CUES): the slow-mo (the board's left socket, the left rail, the left corner)
  orange: CUE_RGB.laser,            // pass 24 (CUES): the Laser (the right socket, the right rail, the right corner)
  tint: 0.85,                       // how far the line's glow and the mark turn to the ready colour
  lineBoost: 0.7,                   // the faint line this much stronger while ready (0.18 -> about 0.3)
  ringDeg: 0.9,                     // the aim ring's radius, degrees to the eye
  ringW: 0.16,                      // its line, a share of its radius
  ringA: 0.55,
  breathR: 0.14,                    // it swells by this share at the top of a breath
});

/**
 * The moment of ready: ONE soft fork of the room's seams (show/bolt.js flow.fork, the phrase's own small bolt) on that
 * hand's side of where he looks: the Stillness to the left, the Laser to the right. Its strength and how far to the side
 * its start is sought (the seams take a start within show/bolt.js SEAMS.frontDeg of that, so it lands on that side).
 */
export const READY_SEAM = Object.freeze({ strength: 0.65, sideDeg: 55 });
/** The fork's aim (radians, the world group's azimuth, left positive as shell/layout.js anglesOf) for a hand's ready
 *  event ('charge' left, 'lasercharge' right) with the player looking at frontAz. Pure. */
export function readySeamAz(frontAz, hand) {
  const f = Number(frontAz) || 0;
  return f + (hand === 'left' ? 1 : -1) * READY_SEAM.sideDeg * (Math.PI / 180);
}

/** Whether the power-up on hand 'left' (the Stillness) or 'right' (the Laser, lane BLADE's, read behind a guard) is
 *  ready and unused now. Pure. */
export function aimReady(hand, cut) {
  if (!cut) return false;
  if (hand === 'left') { const S = cut.still; return !!(S && S.ready && !S.on && !S.catching); }
  if (hand === 'right') { const L = cut.laser; return !!(L && L.ready && !L.on); }
  return false;
}

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v === v ? v : 0);

/**
 * createReadyAim() -> { k (Float32Array [left, right]), step(dt, cut, on), colour(i, laserCol, base, out), ring(sprites,
 * p, eye, i, grid, t, low, laserCol), stats() }. on: the aim lines show at all (a level plays, no theater).
 */
export function createReadyAim() {
  const k = new Float32Array(2);
  const bar = { bar: 0, phase: 0 };
  let readies = 0, rings = 0;
  const was = [false, false];
  return {
    k,
    step(dt, cut, on = true) {
      const d = dt > 0 ? dt : 0;
      for (let i = 0; i < 2; i++) {
        const r = !!on && aimReady(i === 0 ? 'left' : 'right', cut);
        if (r && !was[i]) readies++;
        was[i] = r;
        const want = r ? 1 : 0;
        k[i] = want > k[i] ? Math.min(want, k[i] + d / READY_AIM.riseS) : Math.max(want, k[i] - d / READY_AIM.riseS);
      }
      return k;
    },
    /** The hand i's ready colour (0..255): blue (left, the slow-mo), orange (right, the Laser). Pass 24: laserCol is no longer read. */
    readyCol(i, laserCol) { return i === 0 ? READY_AIM.blue : READY_AIM.orange; },
    /** A colour base (0..255) turned toward hand i's ready colour by its tint, into out. i 2: the flat page's pointer
     *  takes whichever is ready (the Stillness first). */
    colour(i, laserCol, base, out) {
      let j = i, w = i < 2 ? k[i] : 0;
      if (i >= 2) { if (k[0] >= k[1]) { j = 0; w = k[0]; } else { j = 1; w = k[1]; } }
      const c = j === 0 ? READY_AIM.blue : READY_AIM.orange;
      const m = clamp01(w) * READY_AIM.tint;
      for (let q = 0; q < 3; q++) out[q] = base[q] + (c[q] - base[q]) * m;
      return out;
    },
    /** The share of hand i's tint (i 2: the larger). */
    share(i) { return i < 2 ? k[i] : Math.max(k[0], k[1]); },
    /** The ring round hand i's aim point p (field metres), facing the eye, breathing once a bar (steady when low). */
    ring(sprites, p, eye, i, grid, t, low, laserCol) {
      const w = this.share(i);
      if (!sprites || !p || !(w > 0.003)) return false;
      const j = i < 2 ? i : (k[0] >= k[1] ? 0 : 1);
      const c = j === 0 ? READY_AIM.blue : READY_AIM.orange;
      const dist = Math.max(0.3, Math.hypot(p.x - eye.x, p.y - eye.y, p.z - eye.z));
      const breath = low ? 0.5 : breathOf(barAt(grid, t, bar).phase, false);
      const r = Math.tan((READY_AIM.ringDeg * Math.PI) / 180) * dist * (1 + READY_AIM.breathR * breath);
      sprites.ring(p.x, p.y, p.z, r, r * READY_AIM.ringW, c[0], c[1], c[2], READY_AIM.ringA * w * (0.8 + 0.2 * breath));
      rings++;
      return true;
    },
    stats: () => ({ k: [Math.round(k[0] * 100) / 100, Math.round(k[1] * 100) / 100], readies, rings }),
  };
}
