/* ============================================================================
 * dome/cut/hud/cueColours.js - pass 24, lane CUES: one colour language for
 * the two power-ups (the owner: "a blue hue on the bottom left corner and a
 * orange hue on the bottom right when the cooldown for the special abilities
 * are ready").
 *
 *   slow    BLUE    the slow-mo (the Stillness, the left grip)
 *   laser   ORANGE  the Laser (the right grip)
 *
 * Every ready sign wears these: the corner glows (hud/corners.js), the charge
 * rails (hud/rails.js), the board's two sockets (hud/board.js), the aim's tint
 * and ring (play/readyAim.js) and the hand rings (play/index.js, through
 * READY_AIM). The laser's beam keeps its own colours. Pure: no three.js, no DOM.
 * Kept apart from corners.js so readyAim.js can read it without an import loop.
 * ==========================================================================*/

import { toLin } from '../sync/tone.js';

export const CUE_HEX = Object.freeze({ slow: '#4d94ff', laser: '#ff8a33' });

const srgb = (hex) => { const n = parseInt(String(hex).replace('#', ''), 16); return Object.freeze([(n >> 16) & 255, (n >> 8) & 255, n & 255]); };
/** 0..255 sRGB, as the sprite layer and the aim lines take them. */
export const CUE_RGB = Object.freeze({ slow: srgb(CUE_HEX.slow), laser: srgb(CUE_HEX.laser) });
/** Linear 0..1, as the shaders take them (before their own colour-space step). */
export const cueLin = (which) => { const c = CUE_RGB[which === 'laser' ? 'laser' : 'slow']; return { r: toLin(c[0] / 255), g: toLin(c[1] / 255), b: toLin(c[2] / 255) }; };
