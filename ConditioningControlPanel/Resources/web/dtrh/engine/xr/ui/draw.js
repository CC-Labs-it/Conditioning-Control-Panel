/* ============================================================================
 * engine/xr/ui/draw.js - small 2D canvas helpers the kit's widgets share:
 * rounded shapes, fitted text, soft text glow, linear gradients. Everything
 * draws into a plain CanvasRenderingContext2D, so a stub context in a node
 * test can record the calls.
 * ==========================================================================*/

import { FONT, CSS_PX } from './theme.js';

/** Trace a rounded rectangle path (radius in canvas px, clamped to half the short side). */
export function roundRectPath(ctx, x, y, w, h, r) {
  const rr = Math.max(0, Math.min(r, w / 2, h / 2));
  ctx.beginPath();
  ctx.moveTo(x + rr, y);
  ctx.lineTo(x + w - rr, y);
  ctx.arcTo(x + w, y, x + w, y + rr, rr);
  ctx.lineTo(x + w, y + h - rr);
  ctx.arcTo(x + w, y + h, x + w - rr, y + h, rr);
  ctx.lineTo(x + rr, y + h);
  ctx.arcTo(x, y + h, x, y + h - rr, rr);
  ctx.lineTo(x, y + rr);
  ctx.arcTo(x, y, x + rr, y, rr);
  ctx.closePath();
}

/** Fill (and optionally ring) a rounded plate. fill may be a colour or [from, to] for a left-to-right gradient. */
export function plate(ctx, x, y, w, h, { radius = 0, fill = null, ring = null, ringWidth = 1.5 * CSS_PX } = {}) {
  roundRectPath(ctx, x, y, w, h, radius);
  if (fill) {
    ctx.fillStyle = Array.isArray(fill) ? hGradient(ctx, x, w, fill) : fill;
    ctx.fill();
  }
  if (ring) {
    ctx.lineWidth = ringWidth;
    ctx.strokeStyle = ring;
    ctx.stroke();
  }
}

export function hGradient(ctx, x, w, [from, to]) {
  const g = ctx.createLinearGradient(x, 0, x + w, 0);
  g.addColorStop(0, from);
  g.addColorStop(1, to);
  return g;
}

export function fontOf(px, weight = 700) {
  return `${weight} ${Math.round(px)}px ${FONT}`;
}

/**
 * Fit a string into maxW: shrink the font down to minScale of its size, then cut
 * it with an ellipsis. Returns { text, px } for the caller to draw.
 */
export function fitText(ctx, text, px, weight, maxW, minScale = 0.8) {
  let s = String(text == null ? '' : text);
  let size = px;
  ctx.font = fontOf(size, weight);
  if (!(maxW > 0) || ctx.measureText(s).width <= maxW) return { text: s, px: size };
  const ratio = maxW / Math.max(1, ctx.measureText(s).width);
  size = Math.max(px * minScale, Math.floor(px * ratio));
  ctx.font = fontOf(size, weight);
  if (ctx.measureText(s).width <= maxW) return { text: s, px: size };
  while (s.length > 1 && ctx.measureText(s + '…').width > maxW) s = s.slice(0, -1);
  return { text: s + '…', px: size };
}

/**
 * Draw one line of text at (x, y) with the HUD's text shadow and an optional glow.
 * align: left | center | right; y is the vertical middle of the line.
 */
export function drawText(ctx, text, x, y, { px, weight = 700, color = '#fff', align = 'left',
  glow = null, glowBlur = 0, shadow = 'rgba(0, 0, 0, 0.8)', alpha = 1, maxW = 0, letterSpacing = 0 } = {}) {
  if (!text || alpha <= 0) return;
  ctx.save();
  // Measured WITH its letter spacing, so a spaced line (the stage banner) is fitted to its box instead of running
  // past it and being cut by the canvas edge (the owner, wave 10).
  if (letterSpacing && 'letterSpacing' in ctx) ctx.letterSpacing = `${Math.round(letterSpacing * px)}px`;
  const fit = fitText(ctx, text, px, weight, maxW);
  ctx.globalAlpha = alpha;
  ctx.font = fontOf(fit.px, weight);
  ctx.textAlign = align;
  ctx.textBaseline = 'middle';
  if (letterSpacing && 'letterSpacing' in ctx) ctx.letterSpacing = `${Math.round(letterSpacing * fit.px)}px`;
  if (glow && glowBlur > 0) {
    ctx.shadowColor = glow;
    ctx.shadowBlur = glowBlur;
    ctx.shadowOffsetY = 0;
    ctx.fillStyle = color;
    ctx.fillText(fit.text, x, y);
  }
  if (shadow) {
    ctx.shadowColor = shadow;
    ctx.shadowBlur = 3 * CSS_PX;
    ctx.shadowOffsetY = 1 * CSS_PX;
  }
  ctx.fillStyle = color;
  ctx.fillText(fit.text, x, y);
  ctx.restore();
}

/** Draw an image cropped to cover a box (the CSS object-fit: cover the HUD's art tiles use). */
export function drawCover(ctx, img, x, y, w, h, radius = 0) {
  const iw = img.naturalWidth || img.width || 1;
  const ih = img.naturalHeight || img.height || 1;
  const s = Math.max(w / iw, h / ih);
  const sw = w / s, sh = h / s;
  ctx.save();
  if (radius > 0) { roundRectPath(ctx, x, y, w, h, radius); ctx.clip(); }
  ctx.drawImage(img, (iw - sw) / 2, (ih - sh) / 2, sw, sh, x, y, w, h);
  ctx.restore();
}

/** Draw an image scaled to fit inside a box, centred (CSS object-fit: contain, the announcer's banner art). */
export function drawContain(ctx, img, x, y, w, h, radius = 0) {
  const iw = img.naturalWidth || img.width || 1;
  const ih = img.naturalHeight || img.height || 1;
  const s = Math.min(w / iw, h / ih);
  const dw = iw * s, dh = ih * s;
  const dx = x + (w - dw) / 2, dy = y + (h - dh) / 2;
  ctx.save();
  if (radius > 0) { roundRectPath(ctx, dx, dy, dw, dh, radius); ctx.clip(); }
  ctx.drawImage(img, dx, dy, dw, dh);
  ctx.restore();
}

/** True when an image element (or bitmap) has decoded pixels to draw. */
export function imageReady(img) {
  if (!img) return false;
  if (typeof img.complete === 'boolean') return img.complete && (img.naturalWidth || img.width) > 0;
  return (img.width || 0) > 0;
}
