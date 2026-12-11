/* ============================================================================
 * dome/cut/show/seams.js - the seams of the collage (lane BOLT, round 7;
 * lane COLLAGE drew motes here before). Pure: no three.js, no DOM.
 *
 * The motes that ran along the straight lines between the tiles are gone
 * (the owner: "too regular ... prob because they travel along the straight
 * line for the image boxes"). The seams are now the ROUND edges of the
 * pictures, and what runs in them is neon lightning that fractures through
 * them with the music:
 *   show/boltPath.js  the seam geometry (each tile's round edge ring, from the
 *                     dome's own layout) and the jagged walk along it
 *   show/bolt.js      the strikes: crackle (hat), fork (snare), strike (kick),
 *                     storm (drop), their colours from cut.tone, the segment ring
 *   show/boltDraw.js  all of it in one instanced draw
 * This file keeps the names show/index.js imports.
 * ==========================================================================*/

export { seamGraph, EDGE, FRACTURE, HEAD } from './boltPath.js';
export { createSeamFlow, SEAMS, SEAM_R, intensity, toneColours } from './bolt.js';
