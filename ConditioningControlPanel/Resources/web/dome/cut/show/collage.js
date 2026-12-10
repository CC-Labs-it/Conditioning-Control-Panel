/* ============================================================================
 * dome/cut/show/collage.js - the option `collage` (lane COLLAGE, point 5):
 * calm | alive | wild, default alive, one knob the owner cycles in the headset
 * that scales the three effects of the picture dome together: the Ken Burns
 * travel and pace, the current in the seams, and the floor spiral's morph.
 * Pure; read by show/index.js and by the sync hub (look.js) for the floor.
 * ==========================================================================*/

export const COLLAGE_CHOICES = Object.freeze(['calm', 'alive', 'wild']);
export const COLLAGE_DEFAULT = 'alive';
export const COLLAGE_LABEL = 'collage';
export const COLLAGE = Object.freeze({
  calm: Object.freeze({ kb: 0.6, pace: 0.7, motes: 0.5, spiral: 0.6 }),
  alive: Object.freeze({ kb: 1, pace: 1, motes: 1, spiral: 1 }),
  wild: Object.freeze({ kb: 1.45, pace: 1.35, motes: 1.6, spiral: 1.4 }),
});
export const collageOf = (v) => COLLAGE[v] || COLLAGE[COLLAGE_DEFAULT];
