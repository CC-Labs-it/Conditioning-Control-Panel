/* ============================================================================
 * dome/cut/words/fx/atlas.js - the letters of every word on screen, in one
 * texture (lane WORDFX). Browser only (a canvas paints the letters).
 *
 * One single-channel texture of ATLAS.rows rows; each row holds one word as a
 * signed distance field (field.js), painted once when the word first shows and
 * kept while anything of it is drawn (its body, its pieces, its trace) or
 * until a new word needs the row (pools.js createRowCache, keyed by the text,
 * so a recurring word is never painted twice). The font is the kit's (the
 * Descent's ui/draw.js fontOf) in its heaviest weight, upper case, so the
 * letters are thick enough to extrude.
 *
 * Painting costs one canvas fill and a distance sweep over the word's own box
 * (not the whole row), then one upload of the texture (1024 x 1344 bytes);
 * it happens when a new word appears, never in an ordinary frame.
 * ==========================================================================*/

import { measureTextBox } from '../../../../dtrh/engine/xr/text/text3d.js';
import { fontOf } from '../../../../dtrh/engine/xr/ui/draw.js';
import { signedField, inkPoints } from './field.js';
import { createRowCache } from './pools.js';

export const ATLAS = Object.freeze({ w: 1024, rowH: 112, rows: 12, px: 76, weight: 900, spread: 10, pad: 14, letterEm: 0.72, points: 64 });

export function createAtlas(THREE) {
  const W = ATLAS.w, RH = ATLAS.rowH, H = RH * ATLAS.rows;
  const data = new Uint8Array(W * H).fill(255);
  const tex = new THREE.DataTexture(data, W, H, THREE.RedFormat, THREE.UnsignedByteType);
  tex.minFilter = THREE.LinearFilter; tex.magFilter = THREE.LinearFilter; tex.generateMipmaps = false;
  tex.wrapS = tex.wrapT = THREE.ClampToEdgeWrapping;
  tex.unpackAlignment = 1;
  tex.needsUpdate = true;

  const canvas = document.createElement('canvas');
  canvas.width = W; canvas.height = RH;
  const ctx = canvas.getContext('2d', { willReadFrequently: true });
  const field = new Uint8Array(W * RH);
  const scratch = [new Float32Array(W * RH), new Float32Array(W * RH)];
  const box = { x0: 0, y0: 0, x1: 1, y1: 1, em: ATLAS.px };
  const rows = createRowCache(ATLAS.rows);
  const info = [];
  for (let i = 0; i < ATLAS.rows; i++) {
    info.push({ text: '', rect: [0, 0, 1, 1], aspect: 1, em: ATLAS.px, wPx: 1, hPx: 1, points: new Float32Array(ATLAS.points * 2), np: 0 });
  }
  let painted = 0;

  function paint(row, text) {
    const t = String(text).toUpperCase();
    ctx.clearRect(0, 0, W, RH);
    const cx = W / 2, cy = RH / 2;
    measureTextBox(ctx, { text: t, px: ATLAS.px, weight: ATLAS.weight, maxW: W - 2 * (ATLAS.pad + 4), cx, cy }, box);
    ctx.save();
    ctx.font = fontOf(box.em, ATLAS.weight);
    ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
    ctx.fillStyle = '#ffffff';
    ctx.fillText(t, cx, cy);
    ctx.restore();
    // the word's own box with room for the bevel, the outline and the glow
    const x0 = Math.max(0, Math.floor(box.x0 - ATLAS.pad)), x1 = Math.min(W, Math.ceil(box.x1 + ATLAS.pad));
    const y0 = Math.max(0, Math.floor(box.y0 - ATLAS.pad)), y1 = Math.min(RH, Math.ceil(box.y1 + ATLAS.pad));
    const sw = Math.max(1, x1 - x0), sh = Math.max(1, y1 - y0);
    const img = ctx.getImageData(x0, y0, sw, sh).data;
    signedField(img, sw, sh, ATLAS.spread, field, scratch, 4);
    const base = row * RH * W;
    data.fill(255, base, base + RH * W);
    for (let y = 0; y < sh; y++) data.set(field.subarray(y * sw, y * sw + sw), base + (y0 + y) * W + x0);
    tex.needsUpdate = true;
    const inf = info[row];
    inf.text = t;
    // uv rect (u0, v at the bottom of the box, u1, v at its top): the canvas runs downward, the texture's rows too
    inf.rect[0] = x0 / W; inf.rect[2] = x1 / W;
    inf.rect[1] = (row * RH + y1) / H; inf.rect[3] = (row * RH + y0) / H;
    inf.wPx = sw; inf.hPx = sh; inf.aspect = sw / sh; inf.em = box.em;
    inf.np = inkPoints(field, sw, sh, { x0: 0, y0: 0, x1: sw, y1: sh }, ATLAS.spread, ATLAS.points, inf.points);
    painted++;
  }

  return {
    tex, rows, info,
    texel: [1 / W, 1 / H],
    /** The row for a word's text (painted now when new), or -1 when every row is busy. */
    acquire(text) {
      const key = String(text).toUpperCase();
      const r = rows.acquire(key);
      if (r.row >= 0 && r.fresh) paint(r.row, key);
      return r.row;
    },
    hold(row) { rows.hold(row); },
    release(row) { rows.release(row); },
    /** Metres per atlas pixel for a word whose letters stand h metres tall. */
    mpp(row, h) { return h / (ATLAS.letterEm * info[row].em); },
    stats() { return { rows: ATLAS.rows, used: rows.used(), painted }; },
    dispose() { tex.dispose(); },
  };
}
