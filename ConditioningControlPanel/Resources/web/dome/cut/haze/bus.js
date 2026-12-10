/* ============================================================================
 * dome/cut/haze/bus.js - the one meeting place of the steam (haze/index.js)
 * and the sync lane's light shell (sync/lights.js, lane HAZE's file too), so
 * the two are one picture. Both are lane HAZE's own files; no other lane reads
 * or writes this. Pure data, no three.js.
 *
 *   lights.js writes  heart  where the video hangs (setHeart) and video, its
 *                            texture (setVideo), so the steam knows where the
 *                            light comes from and can wear the picture's colours
 *   index.js writes   light  the light state (light.js) while the steam runs,
 *                            and tick, its frame count, so lights.js can tell
 *                            the steam is running and read the same pulses
 *
 * With only one of the two mounted, each keeps working on its own: the steam
 * takes the default heart, the shell its own beat glow.
 *
 * Round 6 (lane TUNE): heart.drop is how far a portrait picture's middle was
 * lowered (radians, sync/heart.js PORTRAIT_DROP_DEG; 0 for a landscape one and
 * before the video is known). What hangs on the picture reads it here and
 * lowers itself by as much: the hud at its foot and the streak mode's
 * vanishing point (hud/), the words printed on it (words/index.js), the take
 * lane's count (take/index.js). They only read; lights.js stays the writer.
 * ==========================================================================*/

const DEG = Math.PI / 180;

/** The default heart: sync/heart.js SCREENS.far (5 m, its middle 18 degrees up, a portrait box 60 degrees tall drawn
 *  at SHRINK, round 10: 54 tall and about 30 wide), before a video is known, so nothing is lowered yet. */
export const HEART_DEFAULT = Object.freeze({ el: 18 * DEG, halfAz: 15.3 * DEG, halfEl: 27 * DEG, r: 5, drop: 0 });

/** The picture's face as the seat sees it, in degrees ({ halfAz, halfEl, el, lo, hi }, as sync/heart.js faceDeg),
 *  from where the light shell says it hangs; null before the shell has said (no sync lane). */
export function heartFaceDeg() {
  const h = hazeBus.heart;
  if (!h.set) return null;
  const halfAz = h.halfAz / DEG, halfEl = h.halfEl / DEG, el = h.el / DEG;
  return { halfAz, halfEl, el, lo: el - halfEl, hi: el + halfEl };
}

/** How far a portrait picture was lowered, in degrees (0 with no video or a landscape one). */
export function heartDropDeg() { const d = hazeBus.heart.drop; return Number.isFinite(d) ? d / DEG : 0; }

export const hazeBus = {
  tick: 0,
  light: null,
  heart: { ...HEART_DEFAULT, set: false },
  video: { tex: null, has: false },
};

/** The heart's middle as a point of the field (-Z ahead, +Y up), into out. Pure. */
export function heartPoint(heart, out = { x: 0, y: 0, z: 0 }) {
  out.x = 0; out.y = Math.sin(heart.el) * heart.r; out.z = -Math.cos(heart.el) * heart.r;
  return out;
}
