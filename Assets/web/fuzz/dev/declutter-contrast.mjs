// dev/declutter-contrast.mjs - the counter's measured contrast for dev/screen-use.mjs (PROBE=1), lane P of the Christmas
// update (handoff-1216/tc-christmas/BRIEF.md item 6). DEV ONLY.
//
// The counter's text is hidden for one screenshot (dev/declutter-probe.js hideDigits), so the picture holds what stands
// behind the digits: the plate, the heat canvas, the page and its pictures. Every backdrop pixel inside each glyph box is
// compared with that glyph's fill (WCAG 2 contrast ratio). Reported per glyph and overall: the worst pixel, the 5th
// percentile (95 % of the backdrop is at least this) and the median; and the fill against its own stroke.
import { inflateSync } from 'node:zlib';

/** A PNG from Playwright (8 bit, RGB or RGBA, not interlaced) as { w, h, px: Uint8Array RGBA }. */
export function decodePng(buf) {
  let p = 8, w = 0, h = 0, type = 6;
  const idat = [];
  while (p < buf.length) {
    const len = buf.readUInt32BE(p), kind = buf.toString('latin1', p + 4, p + 8), data = buf.subarray(p + 8, p + 8 + len);
    if (kind === 'IHDR') { w = data.readUInt32BE(0); h = data.readUInt32BE(4); type = data[9]; if (data[8] !== 8 || data[12] !== 0) throw new Error('png: not 8 bit or interlaced'); }
    else if (kind === 'IDAT') idat.push(data);
    else if (kind === 'IEND') break;
    p += 12 + len;
  }
  const bpp = type === 6 ? 4 : type === 2 ? 3 : 0;
  if (!bpp) throw new Error('png: colour type ' + type);
  const raw = inflateSync(Buffer.concat(idat)), stride = w * bpp, out = new Uint8Array(w * h * 4);
  const prev = new Uint8Array(stride), cur = new Uint8Array(stride);
  for (let y = 0; y < h; y++) {
    const f = raw[y * (stride + 1)], row = raw.subarray(y * (stride + 1) + 1, (y + 1) * (stride + 1));
    for (let i = 0; i < stride; i++) {
      const a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
      let v = row[i];
      if (f === 1) v += a; else if (f === 2) v += b; else if (f === 3) v += (a + b) >> 1;
      else if (f === 4) { const pp = a + b - c, pa = Math.abs(pp - a), pb = Math.abs(pp - b), pc = Math.abs(pp - c); v += pa <= pb && pa <= pc ? a : pb <= pc ? b : c; }
      cur[i] = v & 255;
    }
    for (let x = 0; x < w; x++) { const o = (y * w + x) * 4; out[o] = cur[x * bpp]; out[o + 1] = cur[x * bpp + 1]; out[o + 2] = cur[x * bpp + 2]; out[o + 3] = bpp === 4 ? cur[x * bpp + 3] : 255; }
    prev.set(cur);
  }
  return { w, h, px: out };
}

const lin = (v) => { v /= 255; return v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4; };
export const luminance = ([r, g, b]) => 0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b);
export const contrast = (a, b) => { const x = luminance(a), y = luminance(b); return (Math.max(x, y) + 0.05) / (Math.min(x, y) + 0.05); };

/** The counter of a probe (dev/declutter-probe.js counter()) measured on the page. dpr: the context's device scale. */
export async function counterContrast(page, counter, dpr = 2) {
  if (!counter || !counter.parts.length) return null;
  const pad = 4, b = counter.box;
  const clip = { x: Math.max(0, b.x - pad), y: Math.max(0, b.y - pad), width: b.w + pad * 2, height: b.h + pad * 2 };
  await page.evaluate(() => window.__dc.hideDigits(true));
  let shot;
  try { shot = await page.screenshot({ type: 'png', clip, animations: 'disabled' }); }
  finally { await page.evaluate(() => window.__dc.hideDigits(false)); }
  const img = decodePng(shot), k = img.w / clip.width;
  const per = [];
  const all = [];
  for (const part of counter.parts) {
    const fill = part.fill;
    const vals = [];
    // the glyph box less a little at its edges (the line box is taller than the ink)
    const x0 = Math.round((part.box.x - clip.x + part.box.w * 0.06) * k), x1 = Math.round((part.box.x - clip.x + part.box.w * 0.94) * k);
    const y0 = Math.round((part.box.y - clip.y + part.box.h * 0.18) * k), y1 = Math.round((part.box.y - clip.y + part.box.h * 0.86) * k);
    for (let y = Math.max(0, y0); y < Math.min(img.h, y1); y += 1) for (let x = Math.max(0, x0); x < Math.min(img.w, x1); x += 1) {
      const o = (y * img.w + x) * 4;
      vals.push(contrast(fill, [img.px[o], img.px[o + 1], img.px[o + 2]]));
    }
    if (!vals.length) continue;
    vals.sort((p, q) => p - q);
    all.push(...vals);
    per.push({ el: part.el, fill: fill.slice(0, 3), min: +vals[0].toFixed(2), p5: +vals[Math.floor(vals.length * 0.05)].toFixed(2), median: +vals[Math.floor(vals.length / 2)].toFixed(2),
      stroke: part.stroke[3] > 0 ? +contrast(fill, part.stroke).toFixed(2) : null });
  }
  all.sort((p, q) => p - q);
  return { min: +all[0].toFixed(2), p5: +all[Math.floor(all.length * 0.05)].toFixed(2), median: +all[Math.floor(all.length / 2)].toFixed(2), worstGlyph: per.reduce((m, p) => (!m || p.p5 < m.p5 ? p : m), null), per };
}
