/* ============================================================================
 * engine/xr/cards/paddle.js - the held card pops with its whole face, edges
 * and corners included, in the headset only (VR wave 9, lane O).
 *
 * The owner: "seems like the edges of the cards dont pop the bubbles". The run
 * brain (game/chaosRun.js) asks the spawner for heldCardScreenRect(), which
 * projects the card through the flat camera into canvas pixels, and hands that
 * box to the field's paddleSweep(rect), which acts on every live bubble whose
 * centre lies inside it. In the headset that box describes nothing the player
 * sees: the bubbles float at their own depths (engine/xr/field/volume.js) in
 * directions their field px give them (engine/xr/field/shell.js, an angular
 * map, not the head's perspective one), so the box misses the card's edges and
 * corners and claims bubbles the card never covers.
 *
 * The headset answer judges each bubble where the player sees the two
 * overlap: the line from the head to the bubble's drawn centre meets the
 * card's plane inside the card's true outline (the slab's face, frame
 * included, grown by the flat page's 8 % each side, corners and all). The
 * bubble is then handed to the very same paddleSweep through a box a pixel
 * wide round its own px, nudged half a pixel toward the card's centre so the
 * rabbit fling still points away from the card. Every rule stays the field's:
 * the rate cap, the per-bubble grace, the pop bonus and the fling.
 *
 * Pure helpers here; engine/xr/cards/wallCards.js runs the sweep.
 * ==========================================================================*/

export const PADDLE = Object.freeze({
  generosity: 0.08,     // the flat page's inflation, each side (spawner.js heldCardScreenRect)
  nudgePx: 0.5,         // the box's centre sits this far from the bubble toward the card's centre
  boxPx: 0.75,          // half size of the box (it holds the bubble's own centre and nothing a pixel away)
  graceMs: 650,         // after the field acted on a bubble, it is immune this long (chaosField PADDLE_IMMUNE_MS): no call
  retryMs: 200,         // a covered bubble the field declined (hand-only, rate cap) is asked again after this
  maxCalls: 8,          // the most paddleSweep calls one frame makes
  hapticIntensity: 0.35, // xr.haptic when the card's face pops or brushes a bubble
  hapticMs: 18,
});

/**
 * Does the card cover the point P as seen from the head H? Both in the card's own plane space (the picture's
 * plane is z 0, x and y in that plane's units), halfX / halfY = the outline's half size in the same units.
 * The sight line from H to P must meet the plane on P's side of the head (s > 0); the card may be in front of
 * the bubble or behind it, as on the flat page, where the paddle works on whatever the card overlaps.
 */
export function coversFromHead(hx, hy, hz, px, py, pz, halfX, halfY) {
  const den = hz - pz;
  if (Math.abs(den) < 1e-9) return false;
  const s = hz / den;
  if (!(s > 0)) return false;
  const x = hx + s * (px - hx), y = hy + s * (py - hy);
  return Math.abs(x) <= halfX && Math.abs(y) <= halfY;
}

/** The box handed to paddleSweep for one covered bubble at (bx, by), the card's centre at (cx, cy); written into rect. */
export function nudgeRect(bx, by, cx, cy, rect) {
  let dx = bx - cx, dy = by - cy;
  const d = Math.hypot(dx, dy);
  if (d < 1e-6) { dx = 0; dy = -1; } else { dx /= d; dy /= d; }
  const qx = bx - dx * PADDLE.nudgePx, qy = by - dy * PADDLE.nudgePx;
  rect.left = qx - PADDLE.boxPx; rect.right = qx + PADDLE.boxPx;
  rect.top = qy - PADDLE.boxPx; rect.bottom = qy + PADDLE.boxPx;
  return rect;
}

/** The outline's half size in the plane's own units: the face in metres over the plane's metres per unit, grown. */
export function outlineHalf(faceHalfM, metresPerUnit) {
  return (faceHalfM / Math.max(1e-9, metresPerUnit)) * (1 + 2 * PADDLE.generosity);
}
