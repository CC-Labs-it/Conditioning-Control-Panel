/* engine/xr/ui - the in-world UI kit for the headset (canvas-texture panels and their widgets).
 * theme.js holds the legibility numbers and the CSS-derived look; panel.js the quad, redraw and ray
 * hit testing; widgets.js text, icon, bar, button, list and paint. */

export { LEGIBILITY, PX_PER_M, metresPerDeg, textPx, degOfPx, scaleForDistance, metresOfPx, FONT, CSS_PX,
  COLORS, MULT_TIERS, ANNOUNCE_KINDS, RADII } from './theme.js';
export { createPanel, setPanelDensity, panelDensity } from './panel.js';
export { text, icon, bar, button, list, paint } from './widgets.js';
export { headsetWords, HEADSET_GESTURE } from './words.js';
export { plate, drawText, fitText, roundRectPath, fontOf, drawCover, drawContain, imageReady } from './draw.js';
