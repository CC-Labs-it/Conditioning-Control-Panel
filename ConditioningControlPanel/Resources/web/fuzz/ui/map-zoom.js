/* ui/map-zoom.js - the phone maps' sizes and zoom (owner 2026-12-01, from his iPhone: "on the Sky i think the icons have
 * to be way bigger ... lets add pinch to resize on phones, for this map and the power up maps"). The Renewal Sky
 * (ui/prestige-sky.js, a canvas with its own camera) and the Guide's overworld (ui/guide-map.js, a scrolled DOM world)
 * both ask these pure numbers; neither decides its own. A map that zooms itself carries MAP_PINCH_ATTR, so the phone
 * cockpit's page-wide two-finger rule (ui/cockpit.js, pinchOwner) leaves that gesture to the map instead of handing it
 * to Safari. Pure, no DOM. */

const clamp = (v, a, b) => Math.max(a, Math.min(b, v));

/** The attribute a self-zooming map wears. */
export const MAP_PINCH_ATTR = 'data-map-pinch';
/** True when an element sits inside a map that zooms itself. */
export const inMapPinch = (el) => !!el?.closest?.(`[${MAP_PINCH_ATTR}]`);

/** Two fingers: their spread (px, never 0) and midpoint. a and b are { x, y }. */
export function fingers(a, b) {
  return { d: Math.max(1, Math.hypot(a.x - b.x, a.y - b.y)), m: { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 } };
}

/** The zoom a pinch asks for: the zoom when the fingers landed (z0) times how far they spread since (d / d0), held
 *  between min and max. */
export function pinchZoom(z0, d0, d, min, max) {
  const k = d0 > 0 && d > 0 ? d / d0 : 1;
  return clamp(z0 * k, min, max);
}

/** A scrolled map (scroll offsets in px of a world drawn at zoom z): where to scroll so the world point that was under
 *  the fingers' first midpoint m0 (relative to the scroller's top left) sits under their midpoint now (m). start =
 *  { left, top, z } at the moment the fingers landed. Answers { left, top }, never below 0. */
export function pinchScroll(start, m0, m, z) {
  const wx = (start.left + m0.x) / start.z, wy = (start.top + m0.y) / start.z;
  return { left: Math.max(0, wx * z - m.x), top: Math.max(0, wy * z - m.y) };
}

/* ---- the Renewal Sky on a phone (item G: "the icons have to be way bigger") ---- */

/** The sky's smallest star sizes on screen (radius in css px) on a desktop: a small star, a big icon star, an ending. */
export const SKY_FLOOR = Object.freeze({ small: 11, big: 21, end: 15 });
/** On a phone, at its opening zoom and closer: a big star's icon art 2x (about 43 px), an ending's art at least 36 px. */
export const SKY_FLOOR_PHONE = Object.freeze({ small: 22, big: 42, end: 34 });
/** The phone sky opens this many times closer than the whole-sky fit, so the bigger stars stand apart (3x since the
 *  2026-12-01 spacing round: at 2x the full-size icons had no room, ui/sky-layout.js); a pinch goes out to the fit (1x)
 *  and in to SKY_MAX_PHONE. */
export const SKY_HOME_PHONE = 3;
export const SKY_MAX_PHONE = 4.5;
/** The zoom the phone sky actually opens at (owner 2026-12-01, "still too cluttered, depending on the zoom"): a middle
 *  zoom that shows the stars around the next one, never the core filling the top. The floors still reach their full
 *  size at SKY_HOME_PHONE; the sky's level of detail (ui/prestige-sky.js lodOf) keeps every zoom readable. */
export const SKY_OPEN_PHONE = 2;
/** The phone sky's level of detail, against the fit: under FAR only the stars that matter (owned, the next on each
 *  lane) draw as spirals, the rest as faint dots; their icons come in at ICONS, an open star's icon at OPEN_ICONS and
 *  its spiral at NEAR, names at NAMES, and a star still behind the fog shows its icon at FOG. */
export const SKY_LOD = Object.freeze({ FAR: 1.6, ICONS: 1.6, OPEN_ICONS: 2, NEAR: 2.4, NAMES: 2.4, FOG: 3.2 });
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

/** The sky's zoom range against the fit: a desktop keeps 0.8 to 4.5, a phone pinches from the fit to SKY_MAX_PHONE. */
export const skyZoomRange = (phone = false) => (phone ? { min: 1, max: SKY_MAX_PHONE } : { min: 0.8, max: 4.5 });

/* ---- the Guide's overworld on a phone ---- */

/** The Guide's zoom range: the desktop buttons keep 0.35 to 1.25; a phone pinch goes out to a quarter (a wide look at
 *  the road) and in to 1.5 (a tile about 105 px). */
export const guideZoomRange = (phone = false) => (phone ? { min: 0.25, max: 1.5 } : { min: 0.35, max: 1.25 });
