/* ============================================================================
 * dome/air/fit.js - how big and how near a picture may come (wave 12, item 3).
 *
 * An admin on a Quest 3S: "some images show up *right in your face* and only
 * fit about 10% of it in the frame, impossible to make out what they're
 * supposed to be *and* they block from seeing anything else". Those were the
 * two washes that carry a picture, the glitch and the faded gif wash: the
 * payload layer (dtrh/game/xrPayload.js paintWash) crops the picture to cover a
 * 16:9 patch of 64 by 38 degrees on a shell half a metre round the eyes and
 * feathers it from the middle out, so a portrait picture kept about a third of
 * its height and the clear part of that was a strip in the middle, half a
 * metre away.
 *
 * The rule for every picture that comes up in front of the eyes on its own
 * (a pop's pictures, the flash batch, the washes' pictures):
 *   - its long side is at most PICTURE_FIT.maxLongDeg in view, so the whole
 *     picture sits in the part of the view the eyes read without turning, and
 *     the dome stays in sight all round it;
 *   - it is never nearer than PICTURE_FIT.nearestM;
 *   - it is shown whole (fitted inside, never cropped to cover).
 *
 * For the washes the dome hands the payload layer, through the loader it is
 * given (no kit edit), a picture already laid out on the layer's own 512 by
 * 288 canvas: fitted inside a box of maxLongDeg on its long side, centred, with
 * a soft transparent edge, so the wash's colour shows round it. The layer is
 * then told to map that canvas over WASH_FIT.mapScale of its screen patch, and
 * the two picture shells are hung at WASH_FIT.distM instead of half a metre.
 *
 * Pure apart from composeWashPicture, which draws on a canvas it is handed.
 * ==========================================================================*/

const DEG = Math.PI / 180;

export const PICTURE_FIT = Object.freeze({
  maxLongDeg: 36,     // the long side of any picture that comes up in front of the eyes
  nearestM: 1.9,      // no such picture nearer than this (the flash batch's own nearest)
});

/** The payload layer's wash canvas and the screen patch it is laid over (dtrh/engine/xr/fx/ease.js SCREEN). */
export const WASH_CANVAS = Object.freeze({ w: 512, h: 288, hSpanDeg: 64, vSpanDeg: 38 });

const T_LONG = Math.tan((PICTURE_FIT.maxLongDeg / 2) * DEG);
const T_H = Math.tan((WASH_CANVAS.hSpanDeg / 2) * DEG);
const T_V = Math.tan((WASH_CANVAS.vSpanDeg / 2) * DEG);
const MARGIN = 0.04;   // of the canvas's half height left clear all round, so the clamped edge pixel is transparent

export const WASH_FIT = Object.freeze({
  // the canvas is laid over this share of the screen patch, so its height spans just over maxLongDeg
  mapScale: T_LONG / (T_V * (1 - MARGIN)),
  feather: Object.freeze([1.02, 1.08]),   // the layer's own fade sits outside the canvas: the canvas carries its edge
  featherShare: 0.05,                     // of the picture's short side: its soft edge
  distM: 2.0,                             // the picture shells' radius (the kit's flash and subliminal distance)
  renderOrder: 5,                         // under the bubbles (6): every bubble nearer than the picture stays in front
});

/** Clamp a long side (degrees) to the rule. */
export const capLongDeg = (deg) => Math.min(PICTURE_FIT.maxLongDeg, Math.max(0, Number(deg) || 0));
/** Clamp a distance (metres) to the rule. */
export const capNearM = (m) => Math.max(PICTURE_FIT.nearestM, Number(m) || 0);

/**
 * Where a picture of iw x ih goes on the wash canvas: { x, y, w, h } in canvas pixels, centred, fitted inside
 * maxLongDeg on its long side and inside the canvas. Pure.
 */
export function washPictureRect(iw, ih, out = { x: 0, y: 0, w: 0, h: 0 }) {
  const a = (iw > 0 && ih > 0) ? iw / ih : 1;
  // half extents on the plane one unit ahead (tangents), long side = maxLongDeg
  let tx = a >= 1 ? T_LONG : T_LONG * a, ty = a >= 1 ? T_LONG / a : T_LONG;
  const k = WASH_FIT.mapScale;
  const fitX = (k * T_H * (1 - MARGIN)) / tx, fitY = (k * T_V * (1 - MARGIN)) / ty;
  const s = Math.min(1, fitX, fitY);
  tx *= s; ty *= s;
  const hw = (WASH_CANVAS.w / 2) * tx / (k * T_H), hh = (WASH_CANVAS.h / 2) * ty / (k * T_V);
  out.w = Math.round(hw * 2); out.h = Math.round(hh * 2);
  out.x = Math.round(WASH_CANVAS.w / 2 - out.w / 2); out.y = Math.round(WASH_CANVAS.h / 2 - out.h / 2);
  return out;
}

/** The angular size (degrees) a rect on the wash canvas shows at in view: { wDeg, hDeg }. Pure (the tests read it). */
export function washRectDeg(r) {
  const k = WASH_FIT.mapScale;
  const tx = (r.w / WASH_CANVAS.w) * k * T_H, ty = (r.h / WASH_CANVAS.h) * k * T_V;
  return { wDeg: 2 * Math.atan(tx) / DEG, hDeg: 2 * Math.atan(ty) / DEG };
}

/**
 * Lay a picture on a fresh wash canvas (createCanvas(w, h) -> a canvas with a 2D context): fitted, centred, its
 * edge feathered to transparent. Returns the canvas (the payload layer draws it as it would an image), or null.
 */
export function composeWashPicture(img, createCanvas) {
  if (!img || typeof createCanvas !== 'function') return null;
  const iw = img.naturalWidth || img.width || 0, ih = img.naturalHeight || img.height || 0;
  if (!(iw > 0 && ih > 0)) return null;
  let c = null, ctx = null;
  try { c = createCanvas(WASH_CANVAS.w, WASH_CANVAS.h); ctx = c && c.getContext('2d'); } catch (e) { return null; }
  if (!ctx) return null;
  const r = washPictureRect(iw, ih);
  try {
    ctx.clearRect(0, 0, WASH_CANVAS.w, WASH_CANVAS.h);
    ctx.drawImage(img, 0, 0, iw, ih, r.x, r.y, r.w, r.h);
    // the soft edge: two passes that keep the picture's alpha only where the ramps are opaque (each multiplies)
    const f = Math.max(2, Math.round(Math.min(r.w, r.h) * WASH_FIT.featherShare));
    if (typeof ctx.createLinearGradient === 'function') {
      ctx.globalCompositeOperation = 'destination-in';
      const gx = ctx.createLinearGradient(r.x, 0, r.x + r.w, 0);
      const fx = Math.min(0.49, f / r.w);
      gx.addColorStop(0, 'rgba(0,0,0,0)'); gx.addColorStop(fx, 'rgba(0,0,0,1)');
      gx.addColorStop(1 - fx, 'rgba(0,0,0,1)'); gx.addColorStop(1, 'rgba(0,0,0,0)');
      ctx.fillStyle = gx; ctx.fillRect(0, 0, WASH_CANVAS.w, WASH_CANVAS.h);
      const gy = ctx.createLinearGradient(0, r.y, 0, r.y + r.h);
      const fy = Math.min(0.49, f / r.h);
      gy.addColorStop(0, 'rgba(0,0,0,0)'); gy.addColorStop(fy, 'rgba(0,0,0,1)');
      gy.addColorStop(1 - fy, 'rgba(0,0,0,1)'); gy.addColorStop(1, 'rgba(0,0,0,0)');
      ctx.fillStyle = gy; ctx.fillRect(0, 0, WASH_CANVAS.w, WASH_CANVAS.h);
      ctx.globalCompositeOperation = 'source-over';
    }
  } catch (e) { return null; }
  return c;
}
