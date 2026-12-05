/* ============================================================================
 * engine/xr/field/atlas.js - the bubble labels as one shared texture.
 *
 * Each bubble kind carries a one-character label (variants.js: the heart, the
 * half moon, the snowflake, the clover and friends) that the flat page lays
 * over the sprite as text (.cf-bubble-label: 1.6rem, white at 0.92, a soft
 * dark shadow). In the headset every glyph is drawn once into one atlas
 * canvas, in the game's own font stack, and every bubble's shader samples its
 * cell, so labels cost no texture per bubble and no upload after the first
 * time a glyph is met.
 * ==========================================================================*/

import { FONT } from '../ui/theme.js';

export const ATLAS = Object.freeze({
  cellPx: 64,         // one glyph cell
  cols: 8,            // 8 x 8 cells: 64 glyphs, far more than the game has
  fontFrac: 0.75,     // the glyph's font size as a part of its cell
});

function defaultCanvas(w, h) {
  if (typeof document !== 'undefined' && document.createElement) {
    const c = document.createElement('canvas');
    c.width = w; c.height = h;
    return c;
  }
  if (typeof OffscreenCanvas !== 'undefined') return new OffscreenCanvas(w, h);
  throw new Error('xr field: no canvas available');
}

export function createGlyphAtlas({ THREE, createCanvas = defaultCanvas } = {}) {
  const S = ATLAS.cellPx * ATLAS.cols;
  const canvas = createCanvas(S, S);
  const ctx = canvas.getContext('2d');
  const texture = new THREE.CanvasTexture(canvas);
  if ('colorSpace' in texture && THREE.SRGBColorSpace) texture.colorSpace = THREE.SRGBColorSpace;
  texture.generateMipmaps = true;
  const cells = new Map();   // glyph -> [u0, v0, du, dv]
  let next = 0;
  let dirty = false;

  /** The atlas cell (uv rect: x, y, w, h) of a glyph, drawing it the first time. */
  function cellFor(glyph) {
    const key = String(glyph || '');
    if (!key) return null;
    let c = cells.get(key);
    if (c) return c;
    if (next >= ATLAS.cols * ATLAS.cols) return null;
    const i = next++;
    const cx = (i % ATLAS.cols) * ATLAS.cellPx, cy = Math.floor(i / ATLAS.cols) * ATLAS.cellPx;
    const px = Math.round(ATLAS.cellPx * ATLAS.fontFrac * 0.9);
    try {
      ctx.save();
      ctx.font = `400 ${px}px ${FONT}, 'Noto Color Emoji', 'Segoe UI Emoji', 'Apple Color Emoji', sans-serif`;
      ctx.textAlign = 'center';
      ctx.textBaseline = 'middle';
      ctx.fillStyle = '#ffffff';                       // the shader tints it (white, or the tease's red)
      ctx.shadowColor = 'rgba(0, 0, 0, 0.6)';          // .cf-bubble-label text-shadow 0 0 8px
      ctx.shadowBlur = 8 * (px / 25.6);
      ctx.fillText(key, cx + ATLAS.cellPx / 2, cy + ATLAS.cellPx / 2 + px * 0.04);
      ctx.restore();
    } catch (err) { /* a glyph that will not draw stays blank */ }
    c = [cx / S, 1 - (cy + ATLAS.cellPx) / S, ATLAS.cellPx / S, ATLAS.cellPx / S];
    cells.set(key, c);
    dirty = true;
    return c;
  }

  /** Upload once after new glyphs were drawn (call once a frame). Returns true when it uploaded. */
  function flush() {
    if (!dirty) return false;
    dirty = false;
    texture.needsUpdate = true;
    return true;
  }

  return {
    texture, canvas, cellFor, flush,
    /** Label size (field px of a whole cell) for a font of fontPx. */
    cellPxFor: (fontPx) => fontPx / ATLAS.fontFrac,
    get count() { return cells.size; },
    dispose() { texture.dispose(); cells.clear(); },
  };
}
