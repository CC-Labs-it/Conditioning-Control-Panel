/* ============================================================================
 * dome/cut/words/fx/field.js - a word's letters as a signed distance field
 * (lane WORDFX). Pure: typed arrays in, typed arrays out, node tested.
 *
 * The letters are painted once on a canvas (atlas.js). From their coverage
 * this makes the field every 3D look reads: the distance in pixels to the
 * letters' edge, negative inside, positive outside, so the shader can cut a
 * crisp edge at any size, tilt a bevel near the edge (the lit face), light the
 * sides from the edge's direction, draw a hollow outline (a trace) or a soft
 * glow around them. The distance is two chamfer sweeps each way, seeded with
 * the coverage of edge pixels so the contour keeps its sub-pixel shape
 * (Afterimage's word-surfaces.mjs does the same for its bevels).
 *
 * inkPoints picks points on the letters' outline (and a few inside), the seeds
 * of particles that leave a word from its own ink (word-atmosphere.mjs).
 * ==========================================================================*/

const BIG = 1e6;
const R2 = Math.SQRT2;

function sweep(d, w, h) {
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      const i = y * w + x;
      let v = d[i];
      if (v === 0) continue;
      if (x > 0) v = Math.min(v, d[i - 1] + 1);
      if (y > 0) {
        v = Math.min(v, d[i - w] + 1);
        if (x > 0) v = Math.min(v, d[i - w - 1] + R2);
        if (x < w - 1) v = Math.min(v, d[i - w + 1] + R2);
      }
      d[i] = v;
    }
  }
  for (let y = h - 1; y >= 0; y--) {
    for (let x = w - 1; x >= 0; x--) {
      const i = y * w + x;
      let v = d[i];
      if (v === 0) continue;
      if (x < w - 1) v = Math.min(v, d[i + 1] + 1);
      if (y < h - 1) {
        v = Math.min(v, d[i + w] + 1);
        if (x < w - 1) v = Math.min(v, d[i + w + 1] + R2);
        if (x > 0) v = Math.min(v, d[i + w - 1] + R2);
      }
      d[i] = v;
    }
  }
}

/**
 * The signed field of a coverage image. cov is w*h coverage 0..255, or with stride 4 an RGBA image read from its
 * alpha (the stride is given, never guessed: a buffer may be larger than the image), spread the distance in px that
 * maps to the full 0..255 range each way. Writes out (Uint8Array w*h):
 * 128 on the edge, lower inside, higher outside: byte = 128 + 127 * clamp(sd / spread, -1, 1). scratch is two
 * Float32Array(w*h) to reuse (the caller keeps them; nothing is allocated when they are given).
 */
export function signedField(cov, w, h, spread, out, scratch = null, stride = 1) {
  const n = w * h;
  const off = stride === 4 ? 3 : 0;
  const inD = scratch && scratch[0] && scratch[0].length >= n ? scratch[0] : new Float32Array(n);
  const outD = scratch && scratch[1] && scratch[1].length >= n ? scratch[1] : new Float32Array(n);
  for (let i = 0; i < n; i++) {
    const a = cov[i * stride + off] / 255;
    // inside distance: 0 outside the ink, sub-pixel seeds on the rim, big deep inside
    inD[i] = a <= 0.004 ? 0 : a >= 0.996 ? BIG : a;
    outD[i] = a >= 0.996 ? 0 : a <= 0.004 ? BIG : 1 - a;
  }
  sweep(inD, w, h);
  sweep(outD, w, h);
  for (let i = 0; i < n; i++) {
    const sd = (outD[i] >= BIG ? spread : outD[i]) - (inD[i] >= BIG ? spread : inD[i]);
    const k = sd / spread;
    out[i] = Math.round(128 + 127 * (k < -1 ? -1 : k > 1 ? 1 : k));
  }
  return out;
}

/** Read the signed distance (px) back from a field byte. */
export function fieldDist(byte, spread) { return ((byte - 128) / 127) * spread; }

/**
 * Up to max points on the ink, as box-local coordinates: x from -0.5 (left) to 0.5 (right) of the box, y from
 * -0.5 (bottom) to 0.5 (top). field is signedField's output, rect { x0, y0, x1, y1 } the box in px. The rim is
 * preferred (|sd| under 1.5 px); a few deep points are kept so the inside of a letter can shed too. The pick is
 * spread evenly over the box by a stable stride, so the same word always gives the same points. Returns the count.
 */
export function inkPoints(field, w, h, rect, spread, max, out) {
  const x0 = Math.max(1, Math.floor(rect.x0)), x1 = Math.min(w - 2, Math.ceil(rect.x1));
  const y0 = Math.max(1, Math.floor(rect.y0)), y1 = Math.min(h - 2, Math.ceil(rect.y1));
  const bw = Math.max(1, rect.x1 - rect.x0), bh = Math.max(1, rect.y1 - rect.y0);
  const rim = 128 + (1.5 / spread) * 127, low = 128 - (1.5 / spread) * 127;
  let total = 0;
  for (let y = y0; y <= y1; y += 2) for (let x = x0; x <= x1; x += 2) { const v = field[y * w + x]; if (v <= rim && v >= low) total++; }
  if (!total) return 0;
  const step = Math.max(1, total / max);
  let seen = 0, next = 0, count = 0;
  for (let y = y0; y <= y1 && count < max; y += 2) {
    for (let x = x0; x <= x1 && count < max; x += 2) {
      const v = field[y * w + x];
      if (v > rim || v < low) continue;
      if (seen >= next) {
        out[count * 2] = (x - rect.x0) / bw - 0.5;
        out[count * 2 + 1] = 0.5 - (y - rect.y0) / bh;
        count++; next += step;
      }
      seen++;
    }
  }
  return count;
}
