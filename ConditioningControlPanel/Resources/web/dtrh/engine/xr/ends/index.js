/* engine/xr/ends - the run's ends in the headset (game/xrEnds.js): looks.js holds the CSS-derived look, the comfort
 * caps and the placements; recapCard.js the recap card; draftSheets.js the draft chrome and the fallback table;
 * widgets.js a pressable paint and a word wrap in the kit's widget shape. */

export { RECAP, CHROME, TABLE, SURFACING, BLOOM, PLACE, ORDER, DESKTOP_ONLY, remDeg, scaleHex, surfacingStops, bloomStops } from './looks.js';
export { pressPaint, wrapLines } from './widgets.js';
export { createRecapCard, placePivot } from './recapCard.js';
export { createChromeSheet, createTableSheet } from './draftSheets.js';
