/* ============================================================================
 * dome/cut/play/deck.js - the body every picture card of the cut game wears
 * (lane SOLID, round 2: "make those actual 3d images like in the rabbit hole
 * VR, so they got depth too").
 *
 * The Descent's headset cards are solid slabs (dtrh/engine/xr/cards/slab.js):
 * a framed slab with rounded corners, the picture set back behind a front
 * frame, side faces that catch one lamp from the top left baked into the
 * vertex colours, a plain back, in three finishes (glass, gilt, block). Its
 * builder is a pure function (slabArrays) laid out in wall-card metres round
 * an anchor; this file imports it where it sits and lays the result out at
 * the deck's size, so the cut game's cards are the same object at arm's
 * length: x and y scale with the card's width (a wall card is 3.2 m wide, a
 * deck card 0.168 m), z is set per finish to a thickness that reads in stereo
 * at arm's length (the wall card's own share of its width would make a gilt
 * card under a millimetre). The picture is one more fan on the same anchors
 * (slab.js glossArrays, moved back to the picture plane), so a card is ONE
 * mesh: body and picture together, every card of the deck one instanced draw.
 *
 * The body is closed (front frame, the well round the picture, the picture,
 * the sides and the back), which is what lets a cut show its thickness: a
 * half keeps one side of the cut line, and through the open cut the eye sees
 * the body's inner faces from behind, which the shader paints as the solid
 * core of the card.
 *
 * Pure (no three.js, no DOM): the node tests import it bare.
 * ==========================================================================*/

import { SLAB, FINISHES, LAMP, slabArrays, glossArrays } from '../../../dtrh/engine/xr/cards/slab.js';
import { PLAY } from '../core/contract.js';

export { FINISHES };

/**
 * Round 3 (lane CARDS): the unit card is the full card at the edge, PLAY.cardHalfH (0.21 m) half height, three
 * quarters as wide, so the play lane's size scale s is 1 there and PLAY.cardGrow[0] as a card leaves its bubble.
 * Round 2's card was 0.084 x 0.112; its thicknesses grow in the same proportion (x 1.875), so a block card is 34 mm
 * thick at the edge and 17 mm at half size four metres out, where stereo still reads it.
 */
const GROW = PLAY.cardHalfH / 0.112;

/** The deck card's face, frame included (the same half sizes the play lane hits against). */
export const DECK = Object.freeze({
  hw: PLAY.cardHalfH * 0.75,
  hh: PLAY.cardHalfH,
  wallW: 3.2,          // slab.js lays a wall card out at this width
  // the thickness each finish gets at deck size, metres (front of the frame to the back face)
  depth: Object.freeze({ glass: 0.012 * GROW, gilt: 0.004 * GROW, block: 0.018 * GROW }),
  gloss: Object.freeze({ glass: 0.16, gilt: 0, block: 0 }),   // slab.js SLAB[f].gloss, the glass band's strength
});

/** The layout of one finish at deck size: the metric scale in the face plane, the one in depth, the picture's half size. */
export function deckSpec(finish) {
  const f = SLAB[finish] ? finish : 'glass';
  const spec = SLAB[f];
  const k = (2 * DECK.hw) / DECK.wallW;
  const kz = DECK.depth[f] / spec.depth;
  const border = spec.border * k;
  return {
    finish: f, spec, k, kz,
    border,
    picHW: DECK.hw - border,
    picHH: DECK.hh - border,
    front: spec.recess * kz,              // the frame's front face, in front of the picture plane (z 0)
    back: (spec.recess - spec.depth) * kz,
    thick: DECK.depth[f],
    gloss: DECK.gloss[f] != null ? DECK.gloss[f] : spec.gloss,
    lamp: LAMP,
  };
}

/**
 * The card mesh of one finish as plain arrays, at deck size with the picture's half size still in the anchor:
 * a vertex sits at anchor * (picHW, picHH) + position.xy, position.z, in metres, before the instance's own scale.
 * { position, anchor, color, uv, kind, index, tris, bodyTris, picTris, spec }. kind 0 = the body (colour = the
 * baked lamp shade times the finish's edge tint), 1 = the picture (uv over the picture).
 */
export function deckArrays(finish) {
  const d = deckSpec(finish);
  const body = slabArrays(d.spec, 'window');
  const pic = glossArrays(d.spec, 'window');
  const nb = body.position.length / 3, np = pic.position.length / 3;
  const position = new Float32Array((nb + np) * 3);
  const anchor = new Float32Array((nb + np) * 2);
  const color = new Float32Array((nb + np) * 3);
  const uv = new Float32Array((nb + np) * 2);
  const kind = new Float32Array(nb + np);
  for (let i = 0; i < nb; i++) {
    position[i * 3] = body.position[i * 3] * d.k;
    position[i * 3 + 1] = body.position[i * 3 + 1] * d.k;
    position[i * 3 + 2] = body.position[i * 3 + 2] * d.kz;
    anchor[i * 2] = body.anchor[i * 2]; anchor[i * 2 + 1] = body.anchor[i * 2 + 1];
    color[i * 3] = body.color[i * 3]; color[i * 3 + 1] = body.color[i * 3 + 1]; color[i * 3 + 2] = body.color[i * 3 + 2];
    uv[i * 2] = 0.5; uv[i * 2 + 1] = 0.5;
    kind[i] = 0;
  }
  for (let j = 0; j < np; j++) {
    const i = nb + j;
    position[i * 3] = 0; position[i * 3 + 1] = 0; position[i * 3 + 2] = 0;   // the picture plane
    anchor[i * 2] = pic.anchor[j * 2]; anchor[i * 2 + 1] = pic.anchor[j * 2 + 1];
    color[i * 3] = 1; color[i * 3 + 1] = 1; color[i * 3 + 2] = 1;
    uv[i * 2] = pic.uv[j * 2]; uv[i * 2 + 1] = pic.uv[j * 2 + 1];
    kind[i] = 1;
  }
  const index = new Uint16Array(body.index.length + pic.index.length);
  index.set(body.index, 0);
  for (let k = 0; k < pic.index.length; k++) index[body.index.length + k] = pic.index[k] + nb;
  return { position, anchor, color, uv, kind, index, tris: index.length / 3, bodyTris: body.index.length / 3, picTris: pic.index.length / 3, spec: d };
}

/** Where a deck vertex lands in the card's own frame (metres, before the instance's scale): for tests and probes. */
export function deckPoint(arrays, i, out = { x: 0, y: 0, z: 0 }) {
  const d = arrays.spec;
  out.x = arrays.anchor[i * 2] * d.picHW + arrays.position[i * 3];
  out.y = arrays.anchor[i * 2 + 1] * d.picHH + arrays.position[i * 3 + 1];
  out.z = arrays.position[i * 3 + 2];
  return out;
}
