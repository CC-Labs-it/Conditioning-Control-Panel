/* engine/xr/warren - the Warren front door in the headset: where its chrome sits and how it looks (look.js),
 * wrapped and italic text (text.js), the glowing caption button and the pill-row layout (widgets.js), and the
 * art cache (images.js). game/xrWarren.js composes them with the kit in engine/xr/ui. */

export { WARREN_LAYOUT, WARREN_SIZE, WARREN_TIMING, WARREN_LOOK, MONO, rgbaOf } from './look.js';
export { fontStr, parseBold, clipText, measure, wrapRuns, drawLines, drawLine } from './text.js';
export { glowButton, rowLayout } from './widgets.js';
export { createImageCache } from './images.js';
