/* ui/map-zoom.js - the phone maps' sizes and zoom (owner 2026-12-01, from his iPhone: "on the Sky i think the icons have
 * to be way bigger"). The Renewal Sky (ui/prestige-sky.js, a canvas with its own camera) asks these pure numbers. Pure,
 * no DOM. */

const clamp = (v, a, b) => Math.max(a, Math.min(b, v));

/* ---- the Renewal Sky on a phone (item G: "the icons have to be way bigger") ---- */

/** The sky's smallest star sizes on screen (radius in css px) on a desktop: a small star, a big icon star, an ending. */
export const SKY_FLOOR = Object.freeze({ small: 11, big: 21, end: 15 });
/** On a phone, at its opening zoom and closer: a big star's icon art 2x (about 43 px), an ending's art at least 36 px. */
export const SKY_FLOOR_PHONE = Object.freeze({ small: 22, big: 42, end: 34 });
/** The phone sky opens this many times closer than the whole-sky fit, so the bigger stars stand apart; a pinch goes
 *  out to the fit (1x) and in to SKY_MAX_PHONE. */
export const SKY_HOME_PHONE = 2;
export const SKY_MAX_PHONE = 4.5;
/** Zoomed out under the opening zoom, the phone stars shrink back toward this share of SKY_FLOOR_PHONE at the fit, so
 *  the whole sky reads as a sky and not a pile. */
export const SKY_FIT_SHARE = 0.65;

/** A star's smallest radius on screen. kind = 'small' | 'big' | 'end'; zr = the zoom against the whole-sky fit. */
export function skyFloor(kind, phone = false, zr = 1) {
  const desk = SKY_FLOOR[kind] ?? SKY_FLOOR.small;
  if (!phone) return desk;
  const full = SKY_FLOOR_PHONE[kind] ?? SKY_FLOOR_PHONE.small;
  const u = clamp((zr - 1) / (SKY_HOME_PHONE - 1), 0, 1);
  return Math.max(desk, full * (SKY_FIT_SHARE + (1 - SKY_FIT_SHARE) * u));
}
