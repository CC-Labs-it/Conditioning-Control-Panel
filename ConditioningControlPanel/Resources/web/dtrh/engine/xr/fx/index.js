/* engine/xr/fx - the headset payload layer's helpers (game/xrPayload.js): ease.js holds the comfort floors and the
 * screen-to-view layout, washShell.js the full-view wash round the eyes, spiral.js the Loom weaver and the spiral
 * disc, loomPick.js the rule that every disc weaves Loom params (and its window.__dtrhVR.spiral counter), tiles.js the
 * picture pool, the loader and the one video. THREE is always passed in. */

export { COMFORT, SCREEN, rise, smooth, clamp01, createChannel, channelAt, channelTo, channelSet, channelMoving,
  lifeAlpha, comfortLife, capCycles, screenToAngles, vminToDeg, spanAt, placeFacing } from './ease.js';
export { createWashShell } from './washShell.js';
export { WEAVE_PX, WEAVE_FRAME_MS, FALLBACK_FRAME_MS, MIN_DISC_M, comfortParams, createWeaver, drawRoundMask, discDeg,
  createSpiralDisc } from './spiral.js';
export { spiralCounter, publishSpiralCounter, noteSpiral, loomFor } from './loomPick.js';
export { TILE_PX, VIDEO_FRAME_MS, createImageLoader, fitBox, createTilePool, createVideoTile } from './tiles.js';
