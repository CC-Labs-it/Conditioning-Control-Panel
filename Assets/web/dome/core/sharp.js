/* ============================================================================
 * dome/core/sharp.js - the dome's own `sharp` table (wave 5, lane P).
 *
 * The framebuffer scale is set by DtRH's session alone, once at each Enter
 * (engine/xr/session.js); the dome hands it this table through installXR's
 * `sharp` option. These are the dome's values since wave 1 (1, 1.2, 1.4, with
 * 1.2 the default the owner has worn; below it he finds the pictures grainy),
 * spelled as the dome always stored them, so a choice he saved still counts.
 * None of them is a DtRH choice (full, soft, softer), so the two pages never
 * read each other's saved value. Pure: node tests import it bare.
 * ==========================================================================*/

export const SHARP = Object.freeze({
  scales: Object.freeze({ '1': 1, '1.2': 1.2, '1.4': 1.4 }),
  fallback: '1.2',
});
