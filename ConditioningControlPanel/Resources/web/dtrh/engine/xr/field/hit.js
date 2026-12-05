/* ============================================================================
 * engine/xr/field/hit.js - which bubble a headset ray is over, by the DOM's own
 * rules, in the field's px.
 *
 * In the flat game the browser hit-tests each bubble: the wrap is a square of
 * size x size centred on (b.x, b.y), and the rings that hang off it widen that
 * (the fuse ring on a live bubble is a circle 108 % of the size, the channel
 * ring while it is held 118 %). Bubbles are flat siblings, so the newest one
 * is on top, except a bubble being held, which CSS raises (z-index 30) so a
 * treat drifting over it cannot steal the hold. A press that lands on no
 * bubble at all falls to the layer, where Silk Touch (hitboxScale) and its
 * magnet let a near miss still count. These functions reproduce exactly that
 * and nothing more. Pure: they read the field's bubble records, never write.
 * ==========================================================================*/

const FUSE_RING_R = 0.54;   // .cf-fuse-ring inset -4 %: radius 0.54 of the size
const CHAN_RING_R = 0.59;   // .cf-chan-ring inset -9 %: radius 0.59 of the size
const MAGNET_REACH = 1.35;  // chaosField's layer fallback: a live within 1.35 radii

/** Is (x, y) inside bubble b's DOM hit region? */
export function overBubble(b, x, y) {
  const dx = x - b.x, dy = y - b.y, half = b.size / 2;
  if (Math.abs(dx) <= half && Math.abs(dy) <= half) return true;
  const d2 = dx * dx + dy * dy;
  if (b.channel) { const r = b.size * CHAN_RING_R; if (d2 <= r * r) return true; }
  if (b.ring) { const r = b.size * FUSE_RING_R; if (d2 <= r * r) return true; }
  return false;
}

/** The bubble a DOM press at (x, y) would land on: newest on top, a held one raised. Or null. */
export function topBubbleAt(live, x, y) {
  let top = null, topRaised = false;
  for (const b of live) {   // a Set keeps insertion order, which is the DOM order
    if (b.state !== 'live' || !overBubble(b, x, y)) continue;
    const raised = !!b.channel;
    if (!top || raised || !topRaised) { top = b; topRaised = raised; }
  }
  return top;
}

/**
 * The layer's near-miss fallback (chaosField's Silk Touch handler): nearest live
 * bubble within its reach, only when the run lets a press through and the
 * accessory is on. Or null.
 */
export function reachBubbleAt(live, x, y, phys, { held = false, inputLocked = false } = {}) {
  if (held || inputLocked || !phys) return null;
  if (!(phys.hitboxScale > 1) && !phys.magnet) return null;
  let best = null, bestD = Infinity;
  for (const b of live) {
    if (b.state !== 'live') continue;
    const d = Math.hypot(b.x - x, b.y - y);
    const reach = (b.size / 2) * Math.max(phys.hitboxScale, phys.magnet && b.spec.kind === 'live' ? MAGNET_REACH : 1);
    if (d <= reach && d < bestD) { best = b; bestD = d; }
  }
  return best;
}

/** A press at (x, y): { b, direct } for the bubble it takes, or null when it lands on no bubble. */
export function pressTarget(live, x, y, phys, flags) {
  const top = topBubbleAt(live, x, y);
  if (top) return { b: top, direct: true };
  const near = reachBubbleAt(live, x, y, phys, flags);
  return near ? { b: near, direct: false } : null;
}

/* ---- the play volume (VR wave 6): bubbles float at their own depths ----
 * A headset ray no longer meets one shell: it meets each bubble's own sphere of
 * directions at that bubble's distance. pxAt(b, out) writes the field px where
 * the ray crosses bubble b's distance (out.x, out.y) and the distance along the
 * ray (out.t), returning false when it does not reach it. The DOM's hit region
 * is then tested in those px, so a bubble is still hit by DIRECTION with its
 * flat-game size; among the bubbles a ray passes through, the NEAREST along it
 * takes the press (what the player sees in front is what they touch), except
 * that a bubble being held stays raised, as CSS raises it. */

/** The live bubble a ray meets first (a held one raised), or null; writes its px and distance into out. */
export function nearestOnRay(live, pxAt, out, scratch) {
  let best = null, bestT = Infinity, bestRaised = false;
  for (const b of live) {
    if (b.state !== 'live') continue;
    if (!pxAt(b, scratch) || !overBubble(b, scratch.x, scratch.y)) continue;
    const raised = !!b.channel;
    if (bestRaised && !raised) continue;
    if ((raised && !bestRaised) || scratch.t < bestT || (scratch.t === bestT)) {
      best = b; bestT = scratch.t; bestRaised = raised;
      out.x = scratch.x; out.y = scratch.y; out.t = scratch.t;
    }
  }
  return best;
}

/** The Silk Touch near miss along a ray: the nearest live (in its own px) within reach, or null. */
export function reachOnRay(live, pxAt, phys, { held = false, inputLocked = false } = {}, out, scratch) {
  if (held || inputLocked || !phys) return null;
  if (!(phys.hitboxScale > 1) && !phys.magnet) return null;
  let best = null, bestD = Infinity;
  for (const b of live) {
    if (b.state !== 'live' || !pxAt(b, scratch)) continue;
    const d = Math.hypot(b.x - scratch.x, b.y - scratch.y);
    const reach = (b.size / 2) * Math.max(phys.hitboxScale, phys.magnet && b.spec.kind === 'live' ? MAGNET_REACH : 1);
    if (d <= reach && d < bestD) { best = b; bestD = d; out.x = scratch.x; out.y = scratch.y; out.t = scratch.t; }
  }
  return best;
}

/** A press along a ray: { b, direct } (and its px in out), or null when it meets no bubble. */
export function pressOnRay(live, pxAt, phys, flags, out, scratch) {
  const top = nearestOnRay(live, pxAt, out, scratch);
  if (top) return { b: top, direct: true };
  const near = reachOnRay(live, pxAt, phys, flags, out, scratch);
  return near ? { b: near, direct: false } : null;
}
