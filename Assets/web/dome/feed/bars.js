/* ============================================================================
 * dome/feed/bars.js - the picture inside a padded clip (lane A, wave 2, item 2).
 * Pure, no DOM: node tests feed it numbers.
 *
 * Many clips in the pool are a tall video padded out to a wide frame (black
 * bars, or a blurred copy of itself on both sides), or a wide one letterboxed.
 * On the dome the tile's melt hides the frame's own border, but the edge of the
 * picture INSIDE the padding still shows as a hard rectangle with sharp corners,
 * worst on the watched tile. findInner() looks at one small grey copy of the
 * clip's poster for margins on both sides that carry almost no detail (black or
 * blurred), roughly the same width each side, ending at a real edge, or for two
 * straight lines running the whole frame at mirrored places (the edge of the
 * inner picture against a busy blurred pad), and gives back the inner rectangle; the tile then fits that rectangle instead of the
 * whole frame (cropUv() folds it into the cover fit), so the padding never
 * reaches the screen. When in doubt it finds nothing and the frame stays whole.
 * ==========================================================================*/

export const BARS = Object.freeze({
  minPad: 0.06,        // a margin narrower than this share of the frame is not padding
  maxPad: 0.4,
  symmetry: 0.06,      // the two margins differ by at most this share of the frame
  padDetail: 0.3,      // a margin's detail is at most this share of the middle's
  edgeLum: 5,          // the mean step in grey across the inner edge, 0..255
  minMidDetail: 1.5,   // a frame flatter than this is left alone
  lineStep: 8,         // a straight padding edge: the grey steps this much over two pixels ...
  lineCons: 0.6,       // ... on at least this share of the lines across the frame ...
  lineCalm: 0.3,       // ... while just outside it such steps are at most this share as common
});

const median = (arr) => { const s = Array.from(arr).sort((a, b) => a - b); return s.length ? s[s.length >> 1] : 0; };

/** Detail per column (mean vertical step) and per row (mean horizontal step) of a grey image (0..255, row major). */
export function detailProfile(lum, w, h) {
  const col = new Float64Array(w), row = new Float64Array(h);
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      const v = lum[y * w + x];
      if (y + 1 < h) col[x] += Math.abs(lum[(y + 1) * w + x] - v);
      if (x + 1 < w) row[y] += Math.abs(lum[y * w + x + 1] - v);
    }
  }
  for (let x = 0; x < w; x++) col[x] /= Math.max(1, h - 1);
  for (let y = 0; y < h; y++) row[y] /= Math.max(1, w - 1);
  return { col, row };
}

// one axis: the margins at both ends of a detail profile, or null. step(i) = the mean grey step across line i.
function margins(detail, n, step) {
  const mid = median(detail.slice(Math.floor(n * 0.35), Math.ceil(n * 0.65)));
  if (mid < BARS.minMidDetail) return null;
  const low = BARS.padDetail * mid;
  const run = 2;
  let a = 0;
  while (a < n && !(detail[a] >= low && detail[Math.min(n - 1, a + run)] >= low)) a++;
  let b = n - 1;
  while (b >= 0 && !(detail[b] >= low && detail[Math.max(0, b - run)] >= low)) b--;
  const left = a, right = n - 1 - b;
  if (left < BARS.minPad * n || right < BARS.minPad * n) return null;
  if (left > BARS.maxPad * n || right > BARS.maxPad * n) return null;
  if (Math.abs(left - right) > BARS.symmetry * n) return null;
  let padMean = 0;
  for (let i = 0; i < left; i++) padMean += detail[i];
  for (let i = b + 1; i < n; i++) padMean += detail[i];
  padMean /= Math.max(1, left + right);
  if (padMean > BARS.padDetail * mid) return null;
  if (step(a) < BARS.edgeLum || step(b + 1) < BARS.edgeLum) return null;
  return [a, b + 1];
}

/**
 * The second signature of padding: a straight line running the whole height (or width) of the frame, one on
 * each side at mirrored places, with calm on its outer side. cons(i) is the share of the lines across the frame
 * in which the grey steps by at least BARS.lineStep over two pixels at place i: a padding edge shows on almost
 * every line, while the blurred pad outside it has hardly any such step. Returns [a, b] (the inner span) or
 * null; `diag` gets the numbers.
 */
export function straightEdges(lum, w, h, axis, diag = null) {
  const n = axis === 'x' ? w : h, m = axis === 'x' ? h : w;
  const at = axis === 'x' ? (i, j) => lum[j * w + i] : (i, j) => lum[i * w + j];
  const memo = new Float64Array(n).fill(-1);
  const cons = (i) => {
    if (i <= 0 || i >= n - 1) return 0;
    if (memo[i] >= 0) return memo[i];
    let hit = 0;
    for (let j = 0; j < m; j++) if (Math.abs(at(i + 1, j) - at(i - 1, j)) >= BARS.lineStep) hit++;
    return (memo[i] = hit / m);
  };
  // the mean cons of the few places just outside place i (toward the frame's border, dir -1 or +1)
  const outside = (i, dir) => {
    let s = 0, k = 0;
    for (let d = 3; d <= 8; d++) { const p = i + dir * d; if (p > 0 && p < n - 1) { s += cons(p); k++; } }
    return k ? s / k : 1;
  };
  const lo = Math.max(2, Math.floor(BARS.minPad * n)), hi = Math.ceil(BARS.maxPad * n);
  let a = -1, ca = 0, b = -1, cb = 0, pl = 0, pli = -1, pr = 0, pri = -1;
  for (let i = lo; i <= hi; i++) {
    const l = cons(i);
    if (l > pl) { pl = l; pli = i; }
    if (cons(n - 1 - i) > pr) { pr = cons(n - 1 - i); pri = n - 1 - i; }
    if (l >= BARS.lineCons && l > ca && outside(i, -1) <= BARS.lineCalm * l) { ca = l; a = i; }
    const j = n - 1 - i, r = cons(j);
    if (r >= BARS.lineCons && r > cb && outside(j, 1) <= BARS.lineCalm * r) { cb = r; b = j; }
  }
  if (diag) {
    diag[axis + 'Line'] = [a, +ca.toFixed(2), b, +cb.toFixed(2)];
    diag[axis + 'Peak'] = [pli, +pl.toFixed(2), pli >= 0 ? +outside(pli, -1).toFixed(2) : 0, pri, +pr.toFixed(2), pri >= 0 ? +outside(pri, 1).toFixed(2) : 0];
  }
  if (a < 0 || b < 0) return null;
  if (Math.abs(a - (n - 1 - b)) > BARS.symmetry * n) return null;
  // the edge is between i - 1 and i + 1: keep the picture side
  return [a + 1, b];
}

/**
 * The picture inside the padding of a grey image (w x h, 0..255 row major), or null:
 * { x0, y0, x1, y1 } in pixels (x1, y1 exclusive). Either axis may be padded, or both. Found by either
 * signature: margins with almost no detail ending at a real edge, or two mirrored straight lines.
 * `diag`, when given, gets the numbers behind the answer (numbers only).
 */
export function findInner(lum, w, h, diag = null) {
  if (!lum || w < 16 || h < 16) return null;
  const { col, row } = detailProfile(lum, w, h);
  const colStep = (x) => {   // mean |L(x) - L(x - 1)| over the rows, the edge between margin and picture
    if (x <= 0 || x >= w) return 0;
    let s = 0;
    for (let y = 0; y < h; y++) s += Math.abs(lum[y * w + x] - lum[y * w + x - 1]);
    return s / h;
  };
  const rowStep = (y) => {
    if (y <= 0 || y >= h) return 0;
    let s = 0;
    for (let x = 0; x < w; x++) s += Math.abs(lum[y * w + x] - lum[(y - 1) * w + x]);
    return s / w;
  };
  const xs = margins(col, w, colStep) || straightEdges(lum, w, h, 'x', diag);
  const ys = margins(row, h, rowStep) || straightEdges(lum, w, h, 'y', diag);
  if (diag) { diag.xs = xs; diag.ys = ys; }
  if (!xs && !ys) return null;
  return { x0: xs ? xs[0] : 0, x1: xs ? xs[1] : w, y0: ys ? ys[0] : 0, y1: ys ? ys[1] : h };
}

/** The inner rectangle as a texture window [u0, v0, du, dv] (v up, as a flipped canvas texture reads) and its aspect. */
export function innerUv(rect, w, h) {
  if (!rect) return null;
  const inset = 1;   // one grey pixel in, so the edge itself never shows
  const x0 = Math.min(w, rect.x0 + (rect.x0 > 0 ? inset : 0)), x1 = Math.max(0, rect.x1 - (rect.x1 < w ? inset : 0));
  const y0 = Math.min(h, rect.y0 + (rect.y0 > 0 ? inset : 0)), y1 = Math.max(0, rect.y1 - (rect.y1 < h ? inset : 0));
  if (x1 - x0 < 4 || y1 - y0 < 4) return null;
  return { crop: [x0 / w, 1 - y1 / h, (x1 - x0) / w, (y1 - y0) / h], aspectScale: ((x1 - x0) / w) / ((y1 - y0) / h) };
}

/** Fold a texture window into a cover fit [sx, sy, ox, oy] (uv_tex = uv * s + o), in place. */
export function cropUv(fit, crop) {
  if (!crop) return fit;
  fit[2] = fit[2] * crop[2] + crop[0];
  fit[3] = fit[3] * crop[3] + crop[1];
  fit[0] *= crop[2];
  fit[1] *= crop[3];
  return fit;
}
