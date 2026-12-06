/* ============================================================================
 * exec/background.js - the living backdrop on #gg-bg (z0).
 *
 * WHAT IT IS. A single 2D canvas under every effect and the HUD: a dark room
 * glow in the flavour's hues, a few broad pools of coloured light drifting
 * round the edges, one slow Loom-style spiral turning at low opacity, a light
 * dust of rising motes and a vignette. It is secondary by design: low
 * contrast, dark in the middle of the screen where the media lands, and
 * nothing in it ever flashes (every change glides over a second or more).
 *
 * THE SPIRAL. Drawn the way the game suite's Loom draws its spirals
 * (arcademy/engine/loom/loomSpiral.js drawSpiral: arms as filled annular
 * wedge strips, a log radius curve, a twist across the radius), as a small
 * self-contained copy of the technique. It is NOT imported from arcademy/:
 * the web and phone builds of this page ship the goon folder without
 * arcademy beside it, and a backdrop must never stop the page from booting.
 * The spiral is baked once per palette into a small sprite and only rotated
 * per frame, so its cost is one drawImage.
 *
 * IT READS THE PLAYER'S HEAT. `window` CustomEvent `gg-heat` {detail:{heat}}
 * (0..1, ~10 Hz, sent by the scoring lane). Behind = calm: slow, greyer, dim,
 * few motes. Ahead / on a combo = warmer, brighter pools, a stronger spiral
 * that turns a little faster, more motes. Heat GLIDES (exponential approach),
 * it never snaps. Until the event exists the heat idles at DEFAULT_HEAT.
 * Dev hooks:
 *   ?heat=0.8     pins the heat (events ignored)
 *   ?bgflavour=x  pins the palette (trance|pink|frills|shiny|censored|mine)
 *   ?bgdebug      a heat slider + a frame-cost readout, bottom left
 *   window.__ggBg { setHeat, setFlavour, stats }
 *
 * COST CONTROL. Full tier: <= 30 fps, 15 fps while html[data-gg-fx="hot"] or
 * the load governor is busy. Lite tier (exec/perfTier.js): a static field,
 * repainted only while the heat or palette is gliding, at 2 fps. Reduced
 * motion (and Gentle, which sets data-gg-motion="reduced"): the field stands
 * still (motion clock frozen) and only its colour and brightness follow the
 * heat. The Options intensity slider scales the whole field
 * (applyIntensity); at 0 it is a still dark gradient. The field is painted at
 * <= FIELD_MAX_PX on its long side and stretched by CSS. A hidden page
 * schedules nothing.
 *
 * Pure parts (palettes, heat -> params, glide, hue mix, query parsing) are
 * exported for test/selftest-background.js and import clean under node.
 * ==========================================================================*/

import { perfLite } from './perfTier.js';
import { governorBusy } from './loadGovernor.js';

const TAU = Math.PI * 2;
const clamp01 = x => (Number.isFinite(x) ? Math.max(0, Math.min(1, x)) : 0);
const fract = x => x - Math.floor(x);

export const DEFAULT_HEAT = 0.3;
export const FIELD_MAX_PX = 960;
/** Arms on the backdrop spiral (Loom range is 2-8; four reads calm at low opacity). */
export const SPIRAL_ARMS = 4;
export const MAX_MOTES = 90;
/** Heat glides up faster than it cools: a lead should be felt, a loss should settle. */
export const HEAT_TAU_UP_S = 0.9;
export const HEAT_TAU_DOWN_S = 2.4;
export const PALETTE_TAU_S = 1.2;

/* ---------------------------------------------------------------------------
 * PALETTES. hues = [room/primary, secondary, accent]; sat = the palette's own
 * saturation ceiling (Censored is nearly grey on purpose); light = the room's
 * centre lightness at full heat. Tints match ui/flavours.js cards.
 * ------------------------------------------------------------------------ */
export const BG_PALETTES = Object.freeze({
  trance:   Object.freeze({ hues: [266, 292, 232], sat: 62, light: 15 }),
  pink:     Object.freeze({ hues: [322, 300, 342], sat: 70, light: 16 }),
  frills:   Object.freeze({ hues: [334, 352, 312], sat: 52, light: 18 }),
  shiny:    Object.freeze({ hues: [168, 196, 284], sat: 64, light: 13 }),
  censored: Object.freeze({ hues: [208, 222, 196], sat: 20, light: 14 }),
  mine:     Object.freeze({ hues: [292, 318, 250], sat: 50, light: 14 }),
});
/** The house look (the page's own pink-violet) for no flavour or an unknown id. */
export const HOUSE_PALETTE = BG_PALETTES.mine;
export const paletteFor = id => BG_PALETTES[String(id || '').toLowerCase()] || HOUSE_PALETTE;

/** Hue a -> b by k along the SHORTER arc (never through the whole wheel). */
export function mixHue(a, b, k) {
  const d = ((((b - a) % 360) + 540) % 360) - 180;
  return (((a + d * clamp01(k)) % 360) + 360) % 360;
}
export function mixPalette(a, b, k) {
  const t = clamp01(k);
  return {
    hues: [0, 1, 2].map(i => mixHue(a.hues[i], b.hues[i], t)),
    sat: a.sat + (b.sat - a.sat) * t,
    light: a.light + (b.light - a.light) * t,
  };
}

/** Exponential approach: frame-rate independent, never overshoots, never snaps. */
export function glide(cur, target, dt, tau) {
  if (!Number.isFinite(cur)) return target;
  if (!(dt > 0) || !(tau > 0)) return cur;
  return cur + (target - cur) * (1 - Math.exp(-dt / tau));
}

/**
 * Heat (0..1) -> what the field does. Every value is monotone in heat, so a
 * rising lead only ever ADDS life. The mote count stays fractional: the
 * renderer fades the last mote in instead of popping it.
 */
export function heatParams(heat) {
  const h = clamp01(heat);
  return {
    heat: h,
    rate: 0.3 + 1.1 * h,              // motion clock speed
    pools: 0.1 + 0.18 * h,            // coloured light pools' opacity
    spiral: 0.04 + 0.07 * h,          // spiral opacity (always faint)
    motes: 18 + 72 * h,               // motes shown (of MAX_MOTES)
    sat: 0.45 + 0.55 * h,             // calm is greyer
    room: 0.55 + 0.45 * h,            // room light
  };
}

/* ---------------------------------------------------------------------------
 * INTENSITY (the Options slider, 0..1, default 1 = as built). It scales how much
 * of the heat's life the field shows: 0 is the static dark room gradient with
 * no pools, spiral, motes or motion; 1 is exactly heatParams(). The pref lives
 * in ui/prefs.js and reaches this tier as <html data-gg-bgint>, the same way
 * data-gg-shader does (exec/ never imports ui/). Absent = 1.
 * ------------------------------------------------------------------------ */
export const BG_INTENSITY_ATTR = 'data-gg-bgint';
export function readIntensity(value) {
  if (value === null || value === undefined || value === '') return 1;
  const n = Number(value);
  return Number.isFinite(n) ? clamp01(n) : 1;
}
/** Scale a heatParams() bag by intensity k. Pure; k = 1 returns the same values. */
export function applyIntensity(P, k) {
  const i = clamp01(k);
  if (i >= 1) return P;
  return {
    ...P,
    rate: P.rate * i,
    pools: P.pools * i,
    spiral: P.spiral * i,
    motes: P.motes * i,
    sat: P.sat * (0.6 + 0.4 * i),
    room: P.room * (0.55 + 0.45 * i),
    intensity: i,
  };
}

/** Read the dev hooks from a location.search string. Pure. */
export function readBgQuery(search) {
  const out = { heat: null, flavour: null, debug: false };
  let q;
  try { q = new URLSearchParams(String(search || '')); } catch (_e) { return out; }
  if (q.has('heat')) { const v = parseFloat(q.get('heat')); if (Number.isFinite(v)) out.heat = clamp01(v); }
  if (q.has('bgflavour')) { const f = String(q.get('bgflavour')).toLowerCase(); if (BG_PALETTES[f]) out.flavour = f; }
  out.debug = q.has('bgdebug');
  return out;
}
/** A `gg-heat` event's detail -> a heat, or null for junk. */
export function heatFromDetail(detail) {
  const v = detail && typeof detail === 'object' ? Number(detail.heat) : NaN;
  return Number.isFinite(v) ? clamp01(v) : null;
}

/* ---------------------------------------------------------------------------
 * RENDERER
 * ------------------------------------------------------------------------ */
const hs = (h, s, l, a) => `hsla(${h.toFixed(1)},${s.toFixed(1)}%,${l.toFixed(1)}%,${Math.max(0, Math.min(1, a)).toFixed(3)})`;
const SPIRAL_PX = 512;

function makeCanvas(w, h) {
  if (typeof document !== 'undefined') { const c = document.createElement('canvas'); c.width = w; c.height = h; return c; }
  return typeof OffscreenCanvas !== 'undefined' ? new OffscreenCanvas(w, h) : null;
}

/** A small seeded generator, so the mote field is the same on every machine. */
function seeded(seed) {
  let n = seed >>> 0;
  return () => { n = (Math.imul(n, 1664525) + 1013904223) >>> 0; return n / 4294967296; };
}
function buildMotes() {
  const rnd = seeded(0x5eed);
  return Array.from({ length: MAX_MOTES }, () => ({
    x: rnd(), y: rnd(), z: rnd(), phase: rnd() * TAU, speed: 0.006 + rnd() * 0.014, hue: Math.floor(rnd() * 3),
  }));
}

/**
 * Bake the spiral into a square sprite, Loom style: SPIRAL_ARMS arms as filled
 * annular wedge strips, log radius curve, the arms alternating the palette's
 * first two hues, then a radial mask so the eye of the spiral and its rim melt
 * into the room. Rebuilt only when the (rounded) palette changes.
 */
function bakeSpiral(cv, hues, sat) {
  const s = cv.getContext('2d');
  const size = cv.width, c = size / 2, maxR = c;
  const armSpan = TAU / SPIRAL_ARMS, lit = armSpan * 0.5, twist = 1.6 * TAU;
  const RINGS = 160;
  s.setTransform(1, 0, 0, 1, 0, 0);
  s.globalCompositeOperation = 'source-over'; s.globalAlpha = 1;
  s.clearRect(0, 0, size, size);
  const cols = [hs(hues[0], sat, 60, 1), hs(hues[1], sat, 52, 1)];
  for (let ring = 0; ring < RINGS; ring++) {
    const t0 = ring / RINGS, t1 = (ring + 1) / RINGS;
    const r0 = Math.pow(t0, 1.75) * maxR, r1 = Math.pow(t1, 1.75) * maxR + 0.75;
    if (r1 <= 0.5) continue;
    const shear = twist * ((t0 + t1) / 2);
    for (let arm = 0; arm < SPIRAL_ARMS; arm++) {
      const a0 = arm * armSpan + shear;
      s.fillStyle = cols[arm % 2];
      s.beginPath();
      s.arc(c, c, r1, a0, a0 + lit, false);
      if (r0 > 0.5) s.arc(c, c, r0, a0 + lit, a0, true); else s.lineTo(c, c);
      s.closePath(); s.fill();
    }
  }
  s.globalCompositeOperation = 'destination-in';
  const m = s.createRadialGradient(c, c, 0, c, c, c);
  m.addColorStop(0, 'rgba(0,0,0,0)'); m.addColorStop(0.12, 'rgba(0,0,0,0.35)');
  m.addColorStop(0.45, 'rgba(0,0,0,1)'); m.addColorStop(0.8, 'rgba(0,0,0,0.6)'); m.addColorStop(1, 'rgba(0,0,0,0)');
  s.fillStyle = m; s.fillRect(0, 0, size, size);
  s.globalCompositeOperation = 'source-over';
}

/**
 * Paint one frame. Pure of timers: (ctx, W, H, u = motion clock, params,
 * palette, res). Exported so a harness can render a still without a loop.
 */
export function paintField(c, W, H, u, P, pal, res) {
  const S = H / 900;
  const [h0, h1, h2] = pal.hues, sat = pal.sat * P.sat;
  c.setTransform(1, 0, 0, 1, 0, 0);
  c.globalCompositeOperation = 'source-over'; c.globalAlpha = 1;

  // 1. The room.
  const g = c.createRadialGradient(W / 2, H * 0.46, 10, W / 2, H * 0.46, Math.max(W, H) * 0.8);
  g.addColorStop(0, hs(h0, sat, pal.light * P.room, 1));
  g.addColorStop(0.6, hs(h1, sat * 0.9, 6 + 2 * P.heat, 1));
  g.addColorStop(1, hs(h2, sat * 0.8, 2.5, 1));
  c.fillStyle = g; c.fillRect(0, 0, W, H);

  c.globalCompositeOperation = 'screen';
  // 2. Pools of light drift slowly round the edges (kept off the dead centre).
  if (P.pools > 0.002) {
    for (let i = 0; i < 4; i++) {
      const ang = i * (TAU / 4) + 0.6 + u * 0.03 * (i % 2 ? 1 : -1);
      const x = W / 2 + Math.cos(ang) * W * 0.36, y = H / 2 + Math.sin(ang) * H * 0.34;
      const r = Math.max(W, H) * (0.32 + 0.04 * Math.sin(u * 0.05 + i));
      const pg = c.createRadialGradient(x, y, 0, x, y, r);
      const hue = [h0, h1, h2, h1][i];
      pg.addColorStop(0, hs(hue, sat, 50, P.pools));
      pg.addColorStop(0.5, hs(hue, sat, 40, P.pools * 0.4));
      pg.addColorStop(1, hs(hue, sat, 30, 0));
      c.fillStyle = pg; c.fillRect(0, 0, W, H);
    }
  }

  // 3. The spiral: baked once per palette, turned slowly, always faint.
  if (P.spiral > 0.002 && res.spiral) {
    const key = `${Math.round(h0 / 3)}|${Math.round(h1 / 3)}|${Math.round(sat / 4)}`;
    if (res.spiralKey !== key) { bakeSpiral(res.spiral, [h0, h1], sat); res.spiralKey = key; }
    const d = Math.hypot(W, H) * 1.05;
    c.globalAlpha = P.spiral;
    c.translate(W / 2, H * 0.48); c.rotate(u * 0.06);
    c.drawImage(res.spiral, -d / 2, -d / 2, d, d);
    c.setTransform(1, 0, 0, 1, 0, 0);
    c.globalAlpha = 1;
  }

  // 4. Motes rise slowly; the last one shown fades in with the heat.
  const count = Math.min(MAX_MOTES, P.motes);
  for (let i = 0; i < MAX_MOTES; i++) {
    const vis = clamp01(count - i);
    if (vis < 0.01) break;
    const m = res.motes[i];
    const x = m.x * W + Math.sin(u * 0.05 + m.phase) * (20 + m.z * 30) * S;
    const y = fract(m.y - u * m.speed) * (H + 60 * S) - 30 * S;
    const rad = (1 + m.z * m.z * 3.5) * S * 2;
    const a = vis * (0.18 + m.z * 0.32) * (0.6 + 0.4 * P.heat);
    c.fillStyle = hs([h0, h1, h2][m.hue], sat, 78, a);
    c.beginPath(); c.arc(x, y, rad, 0, TAU); c.fill();
  }

  // 5. Vignette + a slightly darker centre keep the field secondary to the media.
  c.globalCompositeOperation = 'source-over'; c.globalAlpha = 1;
  const v = c.createRadialGradient(W / 2, H / 2, Math.min(W, H) * 0.1, W / 2, H / 2, Math.max(W, H) * 0.75);
  v.addColorStop(0, 'rgba(6,2,10,0.3)'); v.addColorStop(0.45, 'rgba(6,2,10,0)'); v.addColorStop(1, 'rgba(3,1,6,0.62)');
  c.fillStyle = v; c.fillRect(0, 0, W, H);
}

function reducedMotion() {
  try {
    if (document.documentElement.getAttribute('data-gg-motion') === 'reduced') return true;
    return typeof matchMedia === 'function' && matchMedia('(prefers-reduced-motion: reduce)').matches;
  } catch (_e) { return false; }
}
function intensity() {
  try { return readIntensity(document.documentElement.getAttribute(BG_INTENSITY_ATTR)); } catch (_e) { return 1; }
}
function fxHot() {
  try { return document.documentElement.getAttribute('data-gg-fx') === 'hot'; } catch (_e) { return false; }
}

/**
 * Mount on #gg-bg. Returns { setFlavour, setHeat, stop, stats }. Idempotent:
 * a second call returns the running instance. Never throws into boot.
 */
let live = null;
export function mountBackground(opts = {}) {
  if (live) return live;
  if (typeof document === 'undefined' || typeof window === 'undefined') return null;
  const canvas = opts.canvas || document.getElementById('gg-bg');
  const c = canvas && canvas.getContext ? canvas.getContext('2d', { alpha: false }) : null;
  if (!c) return null;

  const query = readBgQuery(window.location && window.location.search);
  const res = { spiral: makeCanvas(SPIRAL_PX, SPIRAL_PX), spiralKey: '', motes: buildMotes() };
  let target = query.heat != null ? query.heat : DEFAULT_HEAT, heat = target;
  let flavour = query.flavour || '', from = paletteFor(flavour), to = from, palK = 1;
  let u = 0, last = 0, lastPaint = 0, raf = 0, dirty = true;
  const stats = { frames: 0, avgMs: 0, maxMs: 0, w: 0, h: 0, mode: '' };

  function size() {
    const iw = Math.max(1, window.innerWidth || 1), ih = Math.max(1, window.innerHeight || 1);
    const k = Math.min(1, FIELD_MAX_PX / Math.max(iw, ih));
    const w = Math.round(iw * k), h = Math.round(ih * k);
    if (canvas.width !== w || canvas.height !== h) { canvas.width = w; canvas.height = h; dirty = true; }
  }
  function frame(now) {
    raf = 0;
    if (document.hidden) return;
    const dt = last ? Math.min(0.1, (now - last) / 1000) : 0;
    last = now;
    const lite = perfLite(), still = reducedMotion() || intensity() <= 0.001;
    const busy = fxHot() || governorBusy();
    const minGap = lite ? 500 : busy ? 66 : 33;
    heat = glide(heat, target, dt, target > heat ? HEAT_TAU_UP_S : HEAT_TAU_DOWN_S);
    palK = glide(palK, 1, dt, PALETTE_TAU_S);
    const gliding = Math.abs(heat - target) > 0.003 || palK < 0.997;
    if (gliding) dirty = true;
    const P = applyIntensity(heatParams(heat), intensity());
    if (!still && !lite) { u += dt * P.rate; dirty = true; }
    stats.mode = lite ? 'lite' : still ? 'still' : busy ? 'busy' : 'full';
    if (dirty && now - lastPaint >= minGap) {
      const t0 = performance.now();
      paintField(c, canvas.width, canvas.height, u, P, mixPalette(from, to, palK), res);
      const ms = performance.now() - t0;
      stats.frames++; stats.avgMs += (ms - stats.avgMs) / Math.min(stats.frames, 60); stats.maxMs = Math.max(stats.maxMs, ms);
      stats.w = canvas.width; stats.h = canvas.height; stats.heat = heat;
      lastPaint = now; dirty = false;
      if (debugOut) debugOut.textContent = `heat ${heat.toFixed(2)} ${stats.mode} ${stats.avgMs.toFixed(2)} ms ${canvas.width}x${canvas.height}`;
    }
    // Lite / still with nothing gliding: sleep until something changes.
    if ((lite || still) && !gliding && !dirty) return;
    raf = requestAnimationFrame(frame);
  }
  function wake() { if (!raf && !document.hidden) { last = 0; raf = requestAnimationFrame(frame); } }

  const api = {
    setHeat(v) { if (query.heat != null) return; const h = clamp01(Number(v)); if (Number.isFinite(Number(v))) { target = h; wake(); } },
    setFlavour(id) {
      const next = query.flavour || String(id || '');
      if (next === flavour) return;
      from = mixPalette(from, to, palK); to = paletteFor(next); flavour = next; palK = 0; dirty = true; wake();
    },
    stop() { if (raf) cancelAnimationFrame(raf); raf = 0; window.removeEventListener('gg-heat', onHeat); live = null; },
    stats,
  };
  const onHeat = e => { const h = heatFromDetail(e && e.detail); if (h != null) api.setHeat(h); };
  window.addEventListener('gg-heat', onHeat);
  window.addEventListener('resize', () => { size(); wake(); });
  document.addEventListener('visibilitychange', () => { if (!document.hidden) { dirty = true; wake(); } });
  try {
    new MutationObserver(() => { dirty = true; wake(); })
      .observe(document.documentElement, { attributes: true, attributeFilter: ['data-gg-perf', 'data-gg-motion', 'data-gg-fx', BG_INTENSITY_ATTR] });
  } catch (_e) { /* no observer: the loop still picks the change up on its next frame */ }

  let debugOut = null;
  if (query.debug) {
    const box = document.createElement('div');
    box.style.cssText = 'position:fixed;left:8px;bottom:8px;z-index:95;font:11px monospace;color:#fff;background:rgba(0,0,0,.55);padding:6px 8px;border-radius:6px';
    const slider = document.createElement('input');
    slider.type = 'range'; slider.min = '0'; slider.max = '1'; slider.step = '0.01'; slider.value = String(target);
    slider.addEventListener('input', () => { query.heat = null; api.setHeat(slider.value); });
    debugOut = document.createElement('div');
    box.append(slider, debugOut); document.body.appendChild(box);
  }

  size();
  window.__ggBg = api;
  live = api;
  wake();
  return api;
}

export default mountBackground;
