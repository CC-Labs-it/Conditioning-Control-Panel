/* ui/gif-canvas.js - T&C's door to the shared GIF canvas player (shared/gif-canvas.js), paced by LighterEffects. */
import { isLighter } from './perf.js';
import { setGifCanvasLighter } from '../../shared/gif-canvas.js';

setGifCanvasLighter(isLighter);

export * from '../../shared/gif-canvas.js';
