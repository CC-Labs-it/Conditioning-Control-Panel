/* ui/season-snow-paint.js - the page snow and the attached score cap (lane SNOW2, Christmas update round 2, 2026-12-16).
 * A port of CCP's SnowSprites.cs and WinterLayer.Paint / SnowScene paint (release 7.4.7), for a 2D canvas:
 *   - one small sprite atlas built once (soft flake, clumps, crystals, out-of-focus disc, sparkle, chunks, puff, a blue
 *     dust dot), each kept at 8, 16, 32 and 64 px like a hand-made mip chain, so a sprite is always drawn at 0.5 to 1 of
 *     its level and a tiny flake never samples a big blob (CCP's SKIA STRETCH TRAP reasoning: small sprites drawn at
 *     size, no filter at frame time, no shadow blur per flake);
 *   - each cap rendered into its own small cached canvas only when its heights change (soft underside, a cold vertical
 *     gradient, packed-snow grain, a bright rim, overhang curls and drips), then stamped every frame.
 * Nothing here reads the page or the clock. */

import * as Ld from './season-snow-ledge.js';
import { FLAKE, CLUMP0, CRYSTAL0, BOKEH, SPARKLE, CHUNK0, PUFF, DUST } from './season-snow-fall.js';

const LEVELS = [8, 16, 32, 64], LEVEL_X = [0, 10, 28, 62], ROW_H = 66, ROWS = 12;
/** How far a drip may hang below the edge (px): the piles stay above their edge. */
export const DRIP_MAX = 3;

function makeCanvas(doc, w, h) {
  if (typeof OffscreenCanvas !== 'undefined' && !doc) return new OffscreenCanvas(w, h);
  const c = doc.createElement('canvas'); c.width = w; c.height = h; return c;
}

function softBlob(g, x, y, rad, a, tint = '255,255,255') {
  const gr = g.createRadialGradient(x, y, 0, x, y, rad);
  gr.addColorStop(0, `rgba(${tint},${a / 255})`); gr.addColorStop(0.45, `rgba(${tint},${(a * 0.75) / 255})`); gr.addColorStop(1, `rgba(${tint},0)`);
  g.fillStyle = gr; g.beginPath(); g.arc(x, y, rad, 0, Math.PI * 2); g.fill();
}

function drawMaster(g, row, r) {
  switch (row) {
    case FLAKE: softBlob(g, 32, 32, 30, 255); softBlob(g, 32, 32, 16, 120); break;
    case DUST: softBlob(g, 32, 32, 30, 255, '214,228,255'); softBlob(g, 32, 32, 16, 120, '214,228,255'); break;
    case CLUMP0: case CLUMP0 + 1: case CLUMP0 + 2: {
      const n = 5 + Math.floor(r() * 3);
      for (let i = 0; i < n; i++) { const a = r() * Math.PI * 2, d = r() * 13; softBlob(g, 32 + Math.cos(a) * d, 32 + Math.sin(a) * d, 9 + r() * 9, 170); }
      softBlob(g, 32, 32, 14, 140);
      break;
    }
    case CRYSTAL0: case CRYSTAL0 + 1: {
      softBlob(g, 32, 32, 16, 90);
      g.strokeStyle = 'rgba(255,255,255,.92)'; g.lineCap = 'round'; g.lineWidth = row === CRYSTAL0 ? 3.2 : 2.6;
      const R = 26, m = row === CRYSTAL0 ? 0.5 : 0.62, b = row === CRYSTAL0 ? 9 : 7;
      g.beginPath();
      for (let k = 0; k < 6; k++) {
        const a = k * Math.PI / 3, co = Math.cos(a), si = Math.sin(a);
        g.moveTo(32, 32); g.lineTo(32 + co * R, 32 + si * R);
        const mx = 32 + co * R * m, my = 32 + si * R * m;
        g.moveTo(mx, my); g.lineTo(mx + Math.cos(a + 0.85) * b, my + Math.sin(a + 0.85) * b);
        g.moveTo(mx, my); g.lineTo(mx + Math.cos(a - 0.85) * b, my + Math.sin(a - 0.85) * b);
      }
      g.stroke();
      break;
    }
    case BOKEH: {
      const gr = g.createRadialGradient(32, 32, 0, 32, 32, 31);
      [[0, 170], [0.4, 150], [0.65, 95], [0.85, 30], [1, 0]].forEach(([p, a]) => gr.addColorStop(p, `rgba(255,255,255,${a / 255})`));
      g.fillStyle = gr; g.beginPath(); g.arc(32, 32, 31, 0, Math.PI * 2); g.fill();
      break;
    }
    case SPARKLE: {
      softBlob(g, 32, 32, 12, 255);
      g.fillStyle = '#fff';
      g.beginPath(); g.ellipse(32, 32, 30, 2.2, 0, 0, Math.PI * 2); g.ellipse(32, 32, 2.2, 30, 0, 0, Math.PI * 2); g.fill();
      g.fillStyle = 'rgba(255,255,255,.6)';
      g.beginPath(); g.ellipse(32, 32, 14, 1.6, Math.PI / 4, 0, Math.PI * 2); g.ellipse(32, 32, 14, 1.6, -Math.PI / 4, 0, Math.PI * 2); g.fill();
      break;
    }
    case CHUNK0: case CHUNK0 + 1: {
      // a packed lump: dense core, a lavender shade on the lower right (the light is top left)
      const n = 6 + Math.floor(r() * 3);
      for (let i = 0; i < n; i++) { const a = r() * Math.PI * 2, d = r() * 11; softBlob(g, 34 + Math.cos(a) * d, 34 + Math.sin(a) * d, 12 + r() * 6, 230, '196,210,242'); }
      for (let i = 0; i < n; i++) { const a = r() * Math.PI * 2, d = r() * 10; softBlob(g, 30 + Math.cos(a) * d, 30 + Math.sin(a) * d, 10 + r() * 6, 240); }
      break;
    }
    case PUFF: {
      const gr = g.createRadialGradient(32, 32, 0, 32, 32, 31);
      [[0, 255], [0.35, 150], [0.7, 45], [1, 0]].forEach(([p, a]) => gr.addColorStop(p, `rgba(246,250,255,${a / 255})`));
      g.fillStyle = gr; g.beginPath(); g.arc(32, 32, 31, 0, Math.PI * 2); g.fill();
      break;
    }
    default: break;
  }
}

/** The ink rim of the menu's snow (lane TC-MENU): white snow on the main menu's cream paper reads only with a cool rim.
 *  Owner 2026-12-17 ("make the menu snow stronger too"): darker, and cast down and right as a soft shadow (INK_DROP). */
export const INK_RIM = 'rgba(40,46,98,.9)';
/** The menu sprite's baked shadow, as fractions of the sprite level: blur, then the drop right and down (the light is top
 *  left). The menu's flake is laid at `size` of its cell so its shadow ends inside the cell (a full-size flake's shadow was
 *  cut square at the cell's edge, seen on a close flake). Baked once into the atlas: never a blur or a filter per frame. */
export const INK_DROP = Object.freeze({ blur: 1 / 14, x: 1 / 18, y: 1 / 16, size: 0.78 });
/** The atlas: ROWS sprites x 4 levels, built once per page. ink: the same sprites with a soft cool shadow baked in and the
 *  sprite laid twice over it, a filled flake rather than a pale ring (the main menu's pale paper, as the phone Shop sheet's
 *  caps take an ink line); the run's snow never asks for it. */
export function buildAtlas(doc, seed = 1201, { ink = false } = {}) {
  const atlas = makeCanvas(doc, 128, ROW_H * ROWS), g = atlas.getContext('2d');
  const master = makeCanvas(doc, 64, 64), mg = master.getContext('2d');
  let s = seed;
  const r = () => { s = (Math.imul(s, 1664525) + 1013904223) >>> 0; return s / 4294967296; };
  g.imageSmoothingEnabled = true; if ('imageSmoothingQuality' in g) g.imageSmoothingQuality = 'high';
  for (let row = 0; row < ROWS; row++) {
    mg.clearRect(0, 0, 64, 64);
    drawMaster(mg, row, r);
    for (let l = 0; l < 4; l++) {
      const L = LEVELS[l];
      if (ink) {
        g.shadowColor = INK_RIM; g.shadowBlur = L * INK_DROP.blur; g.shadowOffsetX = L * INK_DROP.x; g.shadowOffsetY = L * INK_DROP.y;
        const k = L * INK_DROP.size, o = (L - k) / 2;
        g.drawImage(master, 0, 0, 64, 64, LEVEL_X[l] + o, row * ROW_H + 1 + o, k, k);
        g.shadowColor = 'rgba(0,0,0,0)'; g.shadowBlur = 0; g.shadowOffsetX = 0; g.shadowOffsetY = 0;
        g.drawImage(master, 0, 0, 64, 64, LEVEL_X[l] + o, row * ROW_H + 1 + o, k, k);
        continue;
      }
      g.drawImage(master, 0, 0, 64, 64, LEVEL_X[l], row * ROW_H + 1, L, L);
    }
  }
  return atlas;
}

/** The atlas level to draw a sprite about px device pixels wide from (the first level at least that big). */
export function levelFor(px) {
  let l = 0;
  while (l < 3 && LEVELS[l] < px) l++;
  return l;
}

function sprite(g, atlas, row, x, y, size, rot, alpha, dpr) {
  if (alpha <= 0.004 || size <= 0) return;
  const l = levelFor(size * dpr), s = LEVELS[l], sx = LEVEL_X[l], sy = row * ROW_H + 1;
  g.globalAlpha = alpha > 1 ? 1 : alpha;
  if (rot) {
    const c = Math.cos(rot) * dpr, n = Math.sin(rot) * dpr;
    g.setTransform(c, n, -n, c, x * dpr, y * dpr);
    g.drawImage(atlas, sx, sy, s, s, -size / 2, -size / 2, size, size);
    g.setTransform(dpr, 0, 0, dpr, 0, 0);
  } else g.drawImage(atlas, sx, sy, s, s, x - size / 2, y - size / 2, size, size);
}

/* ---- caps ---- */
// The score gets one small surface with room for a 32px pile, the blur and the knock wobble.
export const CAP_PAD = 13, SCORE_TOP = 44, SCORE_HEIGHT = 68;
let grain = null;
function grainPattern(doc, g) {
  if (!grain) {
    // packed-snow texture: faint cool pits and bright grains (CCP draws W x maxH / 9 of them per render; here once, as a tile)
    const c = makeCanvas(doc, 96, 48), tg = c.getContext('2d');
    let s = 977;
    const r = () => { s = (Math.imul(s, 1664525) + 1013904223) >>> 0; return s / 4294967296; };
    for (let i = 0; i < 96 * 48 / 9; i++) {
      const pit = r() < 0.55;
      tg.fillStyle = pit ? 'rgba(190,206,240,.18)' : 'rgba(255,255,255,.47)';
      tg.beginPath(); tg.arc(r() * 96, r() * 48, 0.35 + r() * (pit ? 1.1 : 0.6), 0, Math.PI * 2); tg.fill();
    }
    grain = c;
  }
  return g.createPattern(grain, 'repeat');
}

/** Render one cap into l.cap (a small canvas) at ppd device pixels per page px. */
export function renderCap(doc, l, ppd, now, { blur = true, ink = false } = {}) {
  l.urgent = false;
  l.capVersion = l.version; l.capPpd = ppd; l.capWidth = Ld.widthOf(l); l.capAt = now;
  const pad = CAP_PAD, h = l.h, n = l.n, gp = l.gnd;
  let minG = Infinity, maxG = -Infinity;
  for (let i = 0; i < n; i++) { minG = Math.min(minG, gp[i] || 0); maxG = Math.max(maxG, gp[i] || 0); }
  const W = Ld.widthOf(l), wDip = W + 2 * pad;
  const topOff = minG - (l.maxH + 6), botOff = maxG + 16, hDip = botOff - topOff;
  const pw = Math.max(1, Math.ceil(wDip * ppd)), ph = Math.max(1, Math.ceil(hDip * ppd));
  l.capLeft = -pad; l.capTop = topOff; l.capH = hDip;
  const m = Ld.mean(l);
  if (m < 0.05 || pw > 8192) { l.capShow = false; return; }
  if (!l.cap) l.cap = makeCanvas(doc, pw, ph);
  if (l.cap.width !== pw || l.cap.height !== ph) { l.cap.width = pw; l.cap.height = ph; }
  l.capShow = true;
  const g = l.cap.getContext('2d');
  g.setTransform(1, 0, 0, 1, 0, 0);
  g.clearRect(0, 0, pw, ph);
  g.setTransform(pw / wDip, 0, 0, ph / hDip, pad * pw / wDip, -topOff * ph / hDip);   // local: x 0..W along the edge, y 0 = the edge's top

  const cw = Ld.cellW(l);
  const Hd = (i) => { const t = Math.min(1, Math.min(i / 5, (n - 1 - i) / 5)); return h[i] * (0.55 + 0.45 * Math.sin(t * Math.PI / 2)); };
  const h0 = Hd(0), hn = Hd(n - 1), g0 = gp[0] || 0, gn = gp[n - 1] || 0;
  const bare = 0.5;
  // a thin stretch eases down to the ground instead of stepping (a hard threshold drew a dotted rim)
  const Yc = (i) => { const k = Math.min(1, Math.max(0, (h[i] - 0.15) / 0.75)); return (gp[i] || 0) + 1.6 + (-Hd(i) - 2.2) * k; };
  const y0 = Yc(0), yn = Yc(n - 1);
  // overhangs only where the end carries snow on level ground; a cornice is blown out far over its corner
  let ovL = h[0] < bare || Ld.hold(l, 0) < 0.6 ? 0 : Math.min(8, 1.5 + h[Math.min(2, n - 1)] * 0.35);
  let ovR = h[n - 1] < bare || Ld.hold(l, n - 1) < 0.6 ? 0 : Math.min(8, 1.5 + h[Math.max(0, n - 3)] * 0.35);
  if (l.family === Ld.CORNICE) {
    if (l.side < 0 && ovL > 0) ovL = Math.min(18, 4 + h[Math.min(2, n - 1)] * 0.7);
    if (l.side > 0 && ovR > 0) ovR = Math.min(18, 4 + h[Math.max(0, n - 3)] * 0.7);
  }
  const path = new Path2D(), top = new Path2D();
  let run = false;
  if (ovL > 0) {
    path.moveTo(-ovL * 0.45, g0 + 2.5 + ovL * 0.55);
    path.quadraticCurveTo(-ovL * 1.15, g0 - h0 * 0.35, 0, y0);
    top.moveTo(-ovL * 0.8, g0 - h0 * 0.3); top.quadraticCurveTo(-ovL * 0.5, g0 - h0 - 0.4, 0, y0);
    run = true;
  } else {
    path.moveTo(0, g0 + 1.6); path.lineTo(0, y0);
    if (h[0] >= bare) { top.moveTo(0, y0); run = true; }
  }
  for (let i = 1; i < n; i++) {
    const xa = (i - 1) * cw, xb = i * cw, ya = Yc(i - 1), yb = Yc(i);
    const mx = (xa + xb) / 2, my = (ya + yb) / 2;
    path.quadraticCurveTo(xa, ya, mx, my);
    if (h[i - 1] >= bare && h[i] >= bare) { if (!run) { top.moveTo(xa, ya); run = true; } top.quadraticCurveTo(xa, ya, mx, my); }
    else run = false;
  }
  path.lineTo(W, yn);
  if (run) top.lineTo(W, yn);
  if (ovR > 0) {
    path.quadraticCurveTo(W + ovR * 1.15, gn - hn * 0.35, W + ovR * 0.45, gn + 2.5 + ovR * 0.55);
    if (run) top.quadraticCurveTo(W + ovR * 0.5, gn - hn - 0.4, W + ovR * 0.8, gn - hn * 0.3);
  } else path.lineTo(W, gn + 1.6);
  // back along the ground, right to left, with the drips hanging under snowy stretches only
  let di = 0;
  for (let i = n - 1; i >= 0; i--) {
    const x = i * cw;
    while (di < l.drips.length && l.drips[di].frac * W >= x) {
      const d = l.drips[di++], dx = d.frac * W;
      const dc = Math.min(n - 1, Math.max(0, Math.round(dx / Math.max(0.01, cw))));
      if (m <= 1.2 || h[dc] < 1 || Ld.hold(l, dc) < 0.5) continue;
      const gy = (gp[dc] || 0) + 1.6;
      path.lineTo(dx + d.wd, gy);
      // CCP hangs icicles up to 17 px; here a drip hangs at most DRIP_MAX px, over the edge's own border, never over a name or a price
      path.quadraticCurveTo(dx, gy + Math.min(d.len * 2, DRIP_MAX), dx - d.wd, gy);
    }
    path.lineTo(x, (gp[i] || 0) + 1.6);
  }
  path.closePath();

  // nothing is drawn beyond the snowy span
  let firstSnow = 0, lastSnow = n - 1;
  while (firstSnow < n - 1 && h[firstSnow] < 0.15) firstSnow++;
  while (lastSnow > 0 && h[lastSnow] < 0.15) lastSnow--;
  g.save();
  g.beginPath();
  const cl = firstSnow * cw - (firstSnow === 0 ? ovL * 1.3 + 2 : cw), cr = lastSnow * cw + (lastSnow === n - 1 ? ovR * 1.3 + 2 : cw);
  g.rect(cl, minG - l.maxH - 6, cr - cl, maxG - minG + l.maxH + 22);
  g.clip();

  const depth = Math.min(1, m / 4);
  // a soft underside shadow that follows the snow (bare gaps cast none); the blur runs here, once per re-render, never per frame
  g.save();
  if (blur && 'filter' in g) g.filter = `blur(${(1.6 * ppd).toFixed(2)}px)`;
  g.fillStyle = `rgba(12,6,30,${0.4 * depth + 0.1})`;
  g.translate(0.6, 2.2); g.fill(path);
  g.restore();

  // body: lit from above, bright crown, cooler blue-grey toward the shaded underside and the draped lip
  let pk = 1;
  for (let i = 0; i < n; i++) pk = Math.max(pk, Hd(i));
  const body = g.createLinearGradient(0, minG - pk - 1, 0, maxG + 6);
  body.addColorStop(0, '#ffffff'); body.addColorStop(0.45, 'rgb(240,245,255)'); body.addColorStop(0.8, 'rgb(204,217,243)'); body.addColorStop(1, 'rgb(156,175,222)');
  g.fillStyle = body; g.fill(path);
  g.save();
  g.clip(path);
  const pat = grainPattern(doc, g);
  if (pat) { g.fillStyle = pat; g.fillRect(-ovL * 1.2 - 1, minG - pk - 2, W + (ovL + ovR) * 1.2 + 2, pk + maxG - minG + 16); }
  // a cool shade low on the cap, so it reads round
  const shade = g.createLinearGradient(0, minG - Math.min(8, pk * 0.45), 0, maxG + 4);
  shade.addColorStop(0, 'rgba(150,170,222,0)'); shade.addColorStop(1, 'rgba(132,154,212,.41)');
  g.fillStyle = shade; g.fillRect(-ovL * 1.2 - 1, minG - pk, W + (ovL + ovR) * 1.2 + 2, pk + maxG - minG + 16);
  g.restore();
  g.lineCap = 'round'; g.lineJoin = 'round';
  // on a pale page (the phone's Shop sheet) white snow on near white vanishes: a thin cool contour, drawn once per re-render
  if (ink) { g.strokeStyle = 'rgba(84,74,140,.5)'; g.lineWidth = 2.6; g.stroke(top); }
  // bright rim along the top: where the light falls on the snow
  g.strokeStyle = 'rgba(255,255,255,.92)'; g.lineWidth = 1.1; g.stroke(top);
  g.strokeStyle = 'rgba(255,255,255,.27)'; g.lineWidth = 3.2; g.stroke(top);
  g.restore();
}

function drawCapImage(g, l, img, capTop, capH, capLeft, a, now, dpr, local) {
  if (a <= 0.004 || !img) return;
  const x = local ? CAP_PAD : l.x0, y = local ? SCORE_TOP : l.y;
  const top = y + capTop;
  g.save();
  if (l.clip) { g.beginPath(); g.rect(l.clip.left, top - 2, l.clip.right - l.clip.left, capH + 4); g.clip(); }
  const since = now - l.wobbleAt;
  if (since >= 0 && since < 1.2) {
    // the cap that stayed squashes and settles after a knock
    const s = 1 + l.wobbleAmp * Math.sin(since * 2 * Math.PI * 4.2) * Math.exp(-since / 0.28);
    g.setTransform(dpr, 0, 0, dpr * s, 0, y * dpr * (1 - s));
  }
  g.globalAlpha = Math.min(1, a);
  g.drawImage(img, x + capLeft, top, (local ? l.capWidth : Ld.widthOf(l)) - 2 * capLeft, capH);
  g.restore();
}

/**
 * One frame. S = the scene; o = { dpr, capsA, calm, now, w, h, budget }. The caps whose heights changed re-render first
 * (the urgent ones at once, at most `budget` others, each no more than five times a second).
 */
export function paintFrame(g, doc, atlas, S, { scorePen = null, dpr = 1, capsA = 1, calm = false, now = 0, w = 0, h = 0, budget = 2, blur = true, ink = false, near = 1 } = {}) {
  g.setTransform(1, 0, 0, 1, 0, 0);
  g.globalAlpha = 1;
  g.clearRect(0, 0, g.canvas.width, g.canvas.height);
  g.setTransform(dpr, 0, 0, dpr, 0, 0);
  if (scorePen) {
    scorePen.setTransform(1, 0, 0, 1, 0, 0);
    scorePen.clearRect(0, 0, scorePen.canvas.width, scorePen.canvas.height);
  }
  const fl = S.fall.flakes, fa = S.fallA;
  // far dust, behind the caps
  if (fa > 0) for (const f of fl) if (f.band === 0) sprite(g, atlas, DUST, f.x, f.y, f.size * 1.6, 0, f.a * fa, dpr);
  if (capsA > 0) {
    for (const l of S.ledges) {
      if (l.alpha <= 0) continue;
      const stale = l.capVersion >= 0 && (Math.abs(l.capPpd - dpr) > 0.001 || Math.abs(Ld.widthOf(l) - l.capWidth) > Math.max(3, l.capWidth * 0.06));
      const changed = l.capVersion !== l.version;
      if (l.capVersion == null || l.capVersion < 0 || stale || (changed && (l.urgent || (budget > 0 && now - (l.capAt || 0) > 0.2)))) {
        if (!stale && !l.urgent) budget--;
        renderCap(doc, l, dpr, now, { blur, ink });
      }
      // Physics and pointer hits stay in world coordinates. CSS stretches the cached pile to the live score.
      const local = !!scorePen && l.key === 'counter';
      const pen = local ? scorePen : g;
      if (local) {
        const pw = Math.ceil((l.capWidth + 2 * CAP_PAD) * dpr), ph = Math.ceil(SCORE_HEIGHT * dpr);
        if (pen.canvas.width !== pw) pen.canvas.width = pw;
        if (pen.canvas.height !== ph) pen.canvas.height = ph;
        pen.setTransform(dpr, 0, 0, dpr, 0, 0);
      }
      const a = capsA * l.alpha * (l.fade ?? 1);
      if (l.capOld && l.capSwapAt != null) {
        // a calm knock (gentle visuals): the old cap fades out over the new one, no burst
        const t = Math.min(1, Math.max(0, (now - l.capSwapAt) / 0.6));
        if (t >= 1) l.capOld = null;
        else drawCapImage(pen, l, l.capOld, l.capOldTop, l.capOldH, l.capOldLeft, a * (1 - t * t * t), now, dpr, local);
        if (l.capShow) drawCapImage(pen, l, l.cap, l.capTop, l.capH, l.capLeft, a * t, now, dpr, local);
      } else if (l.capShow) drawCapImage(pen, l, l.cap, l.capTop, l.capH, l.capLeft, a, now, dpr, local);
    }
    if (!calm) {
      // glints: a cap surface catching the light now and then (slow, never a blink)
      for (const l of S.ledges) {
        if (l.alpha <= 0 || Ld.mean(l) < 2) continue;
        for (const gl of l.glints) {
          const sn = Math.sin(now * gl.sp + gl.ph);
          if (sn <= 0.9) continue;
          const x = l.x0 + gl.frac * Ld.widthOf(l), c = Ld.cellAt(l, x);
          if (c < 0 || l.h[c] < 1.5) continue;
          const k = (sn - 0.9) / 0.1;
          const local = !!scorePen && l.key === 'counter';
          const y = Ld.topAt(l, c) + l.h[c] * 0.08 - 0.5;
          sprite(local ? scorePen : g, atlas, SPARKLE, local ? CAP_PAD + gl.frac * l.capWidth : x,
            local ? SCORE_TOP + y - l.y : y, 3 + k * 6, 0.4, capsA * l.alpha * k, dpr);
        }
      }
    }
  }
  // plane flakes, melts, chunks, dust, puffs, then the close out-of-focus flakes on top
  if (fa > 0) {
    for (const f of fl) {
      if (f.band !== 1) continue;
      const face = 0.78 + 0.22 * Math.abs(Math.cos(f.rot * 0.8));
      if (f.sprite === FLAKE) sprite(g, atlas, FLAKE, f.x, f.y, f.size * 1.6, 0, f.a * face * fa, dpr);
      else sprite(g, atlas, f.sprite, f.x, f.y, f.size * 1.35, f.rot, f.a * face * fa, dpr);
      if (f.spark > 0) { const k = Math.sin(f.spark / 0.5 * Math.PI); sprite(g, atlas, SPARKLE, f.x, f.y, f.size * (2.2 + 1.6 * k), 0.3, k * 0.9 * fa, dpr); }
    }
  }
  for (const m of S.melts) {
    const l = m.l, x = l.x0 + m.frac * Ld.widthOf(l), t = m.age / m.life;
    const y = Ld.surfaceY(l, x) - m.size * 0.2 * (1 - t);
    sprite(g, atlas, m.sprite === FLAKE ? FLAKE : m.sprite, x, y, m.size * (1 - 0.45 * t) * (m.sprite === FLAKE ? 1.6 : 1), 0, m.a0 * (1 - t) * (1 - t) * l.alpha * capsA, dpr);
  }
  for (const c of S.chunks) sprite(g, atlas, c.sprite, c.x, c.y, c.size * 1.6, c.rot, c.a * capsA, dpr);
  for (const m of S.motes) {
    const t = m.age / m.life;
    const a = m.a0 * Math.min(1, m.age / 0.12) * (t < 0.6 ? 1 : (1 - t) / 0.4);
    sprite(g, atlas, FLAKE, m.x, m.y, m.size * 1.6, 0, a * capsA, dpr);
  }
  for (const p of S.puffs) {
    const t = p.age / p.life;
    const a = p.a0 * Math.min(1, p.age / 0.07) * (1 - t) * (1 - t);
    sprite(g, atlas, PUFF, p.x, p.y, p.size, 0, a * capsA, dpr);
  }
  // near: the menu's close flakes read stronger on its pale paper (MENU_NEAR); the run passes nothing (1)
  if (fa > 0) for (const f of fl) if (f.band === 2) sprite(g, atlas, BOKEH, f.x, f.y, f.size, 0, f.a * fa * near, dpr);
  g.globalAlpha = 1;
}
