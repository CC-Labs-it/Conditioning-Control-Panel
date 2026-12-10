/* ============================================================================
 * dome/air/kinds.js - what each dome bubble carries, and how it shows it
 * (lane B, wave 2, the owner's "we need to identify the bubbles, using the same
 * bubbles form the dtrh vr we got (so spiral, whisper, flash, etc)").
 *
 * DtRH's bubbles say what they do with their face: each variant in
 * dtrh/game/variants.js wears its own shipped sprite (assets/bubbles/effects/
 * flash.png, subliminal.png, spiral.png, pinkfilter.png, braindrain.png), its
 * tint and, for most, a one-glyph label, and the headset field draws that face
 * inside the soap film (engine/xr/field/bubbleMaterial.js) with the label from
 * the shared glyph atlas (engine/xr/field/atlas.js). This file maps every
 * payload the dome runs onto that very variant row, imported where it sits, so
 * a dome bubble looks like the DtRH bubble that does the same thing. The three
 * payloads DtRH has no bubble for take the effect sprite the game already ships
 * under that name (melt.png, gifwash.png) and borrow the nearest row's tint and
 * glyph (melt the pink filter's, the gif wash the gif rain's); the glitch is
 * DtRH's BrainDrain bubble, whose wash it is.
 *
 * The subliminal wears DtRH's subliminal face (the whisper) and is always a
 * word: wave 4 retired the picture subliminal, so no bubble promises a picture
 * except the flash bubble, whose pop puts up a batch of them (flashbatch.js).
 *
 * Pure data and maths (no three.js, no DOM): the node tests import it bare.
 * ==========================================================================*/

import { VARIANTS } from '../../dtrh/game/variants.js';
import { PAYLOADS } from './curves.js';

const SPRITES = '/dtrh/assets/bubbles/effects/';
const row = (id) => VARIANTS.find((v) => v.id === id) || null;

/** 'rgb(255,61,165)' -> [1, 0.239, 0.647]; anything else -> white. */
export function parseRgb(s) {
  const m = /rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)/.exec(String(s || ''));
  if (!m) return [1, 1, 1];
  return [Number(m[1]) / 255, Number(m[2]) / 255, Number(m[3]) / 255];
}

function fromRow(id, over = {}) {
  const r = row(id) || {};
  return Object.freeze({
    variant: id,
    sprite: over.sprite || r.sprite || SPRITES + 'flash.png',
    tint: Object.freeze(parseRgb(over.tint || r.tint)),
    label: over.label != null ? over.label : (r.label || ''),
    spin: !!over.spin,
    role: over.role || 'accent',
  });
}

/**
 * Payload -> the DtRH bubble that shows it. Wave 5: `role` is the palette role its tint belongs to (tones.js), so a
 * preset recolours the film while each kind keeps its own place in the palette (the flash the palest, the pink wash
 * the hottest, the glitch the deep tone).
 */
export const KIND_LOOKS = Object.freeze({
  flash: fromRow('flash', { role: 'pale' }),
  subword: fromRow('subliminal', { role: 'second' }),
  spiral: fromRow('spiral', { spin: true, role: 'soft' }),           // engine/spawner.js veils: spiral.png spins
  pink: fromRow('pink', { role: 'hot' }),
  melt: fromRow('pink', { sprite: SPRITES + 'melt.png', role: 'hot' }),
  glitch: fromRow('braindrain', { role: 'deep' }),
  gifwash: fromRow('htlink', { sprite: SPRITES + 'gifwash.png', role: 'accent' }),
});

/** The distinct sprites, in atlas order (one cell each), and each payload's cell. */
export const SPRITE_LIST = Object.freeze([...new Set(PAYLOADS.map((p) => KIND_LOOKS[p].sprite))]);
export const ATLAS_GRID = Object.freeze({ cols: 4, rows: 2, cellPx: 256, padPx: 14 });
export function cellOf(payload) {
  const k = KIND_LOOKS[payload];
  return k ? SPRITE_LIST.indexOf(k.sprite) : -1;
}
/** A cell's uv rect [u0, v0, du, dv] in the atlas texture (flipY on: v grows upward from the bottom row). */
export function cellRect(i, grid = ATLAS_GRID) {
  const c = i % grid.cols, r = Math.floor(i / grid.cols);
  const du = 1 / grid.cols, dv = 1 / grid.rows;
  return [c * du, 1 - (r + 1) * dv, du, dv];
}
/** The distinct label glyphs (the glyph atlas draws each once). */
export const LABELS = Object.freeze([...new Set(PAYLOADS.map((p) => KIND_LOOKS[p].label).filter(Boolean))]);
