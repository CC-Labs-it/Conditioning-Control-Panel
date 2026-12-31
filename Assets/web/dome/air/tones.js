/* ============================================================================
 * dome/air/tones.js - the air's colours by role (lane B, wave 5, the niche
 * presets).
 *
 * The owner: "pick a niche and we jump right in, having the correct
 * subliminals, scroller images/vids and colors/effects (drone might wanna have
 * everything green-black colored themed for instance)". dome/core/palette.js
 * is the contract: eight roles (accent, hot, pale, soft, second, deep, ground,
 * ink) and one palette per preset, with `trance` equal to the dome's pinks of
 * before.
 *
 * The air drew about forty colours before presets, most of them NEAR a role
 * and few of them exactly on one (the spiral's ground is #2a0a24 where the
 * role says #2a1030, the floor's ink #0b0612 where it says #140a18). The
 * default preset must change nothing on screen, so every colour the air draws
 * is written here as a TONE: the colour it was (its trance value) and the role
 * it belongs to. toneRgb() gives a tone for any palette:
 *
 *   - when the palette's role is the trance palette's role, the tone is the old
 *     colour itself, exactly (so `trance` changes nothing);
 *   - otherwise it takes the role's hue in the new palette and keeps how the
 *     old colour sat against its role in saturation and lightness: a colour
 *     darker than its role by a third is darker than the new role by a third,
 *     one between its role and white sits as far toward white. So the drone
 *     floor's ink is as near black as the trance floor's ink was, and every tone
 *     of a green palette is green (or grey where its role is grey): no hue of
 *     the old pinks survives a palette whose roles have none.
 *
 * Pure: no three.js, no DOM (the node tests import it bare). The ease between
 * palettes is each family's own (about a second, easeK below), so a pick in the
 * menu repaints the air without a reload and leaves nothing in the old colour.
 * ==========================================================================*/

import { PALETTES, DEFAULT_PALETTE_ID, PALETTE_ROLES, paletteFor, rgbOf } from '../core/palette.js';

export const EASE_TAU = 0.3;            // s: about 95 % of the way in 0.9 s, all of it by a little over a second
/** The share of the way an eased value moves this frame (the same ease every family uses for a palette). */
export function easeK(dt, tau = EASE_TAU) { return 1 - Math.exp(-Math.max(0, Number(dt) || 0) / tau); }

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : (v === v ? v : 0));
const BASE = () => PALETTES[DEFAULT_PALETTE_ID];

/** '#rrggbb' -> [r, g, b] in 0..1 (sRGB). */
export function hexToRgb(hex) { return rgbOf(hex).map((v) => v / 255); }
/** [r, g, b] in 0..1 (sRGB) -> '#rrggbb'. */
export function rgbToHex(c) {
  return '#' + c.map((v) => Math.round(clamp01(v) * 255).toString(16).padStart(2, '0')).join('');
}
/** sRGB 0..1 <-> linear 0..1 (the transfer three.js uses, so a linear uniform keeps its meaning). */
export const toLinear = (v) => (v <= 0.04045 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4));
export const toSrgb = (v) => (v <= 0.0031308 ? v * 12.92 : 1.055 * Math.pow(Math.max(0, v), 1 / 2.4) - 0.055);

/** [r, g, b] 0..1 -> [h (degrees 0..360), s, l]. */
export function rgbToHsl([r, g, b]) {
  const mx = Math.max(r, g, b), mn = Math.min(r, g, b), l = (mx + mn) / 2, d = mx - mn;
  if (d < 1e-9) return [0, 0, l];
  const s = l > 0.5 ? d / (2 - mx - mn) : d / (mx + mn);
  let h;
  if (mx === r) h = (g - b) / d + (g < b ? 6 : 0);
  else if (mx === g) h = (b - r) / d + 2;
  else h = (r - g) / d + 4;
  return [h * 60, s, l];
}
/** [h (degrees), s, l] -> [r, g, b] 0..1. */
export function hslToRgb([h, s, l]) {
  if (s <= 0) return [l, l, l];
  const q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
  const f = (t) => {
    let x = t - Math.floor(t);
    if (x < 1 / 6) return p + (q - p) * 6 * x;
    if (x < 1 / 2) return q;
    if (x < 2 / 3) return p + (q - p) * (2 / 3 - x) * 6;
    return p;
  };
  const k = (((h % 360) + 360) % 360) / 360;
  return [f(k + 1 / 3), f(k), f(k - 1 / 3)];
}

/**
 * Where `v` sat against its role `b` (one of saturation or lightness, 0..1), carried over to the new role `t`: below
 * the role it keeps its share of the way from 0, above it its share of the way to 1.
 */
export function relate(v, b, t) {
  if (v <= b) return b > 1e-9 ? t * (v / b) : v;
  return b < 1 - 1e-9 ? 1 - (1 - t) * ((1 - v) / (1 - b)) : t;
}

const sameHex = (a, b) => String(a || '').toLowerCase() === String(b || '').toLowerCase();

/** The trance role nearest a colour (sRGB distance): the role a colour belongs to when its site names none. */
export function nearestRole(rgb) {
  const base = BASE();
  let best = 'accent', bd = Infinity;
  for (const r of PALETTE_ROLES) {
    const c = hexToRgb(base[r]);
    const d = (c[0] - rgb[0]) ** 2 + (c[1] - rgb[1]) ** 2 + (c[2] - rgb[2]) ** 2;
    if (d < bd) { bd = d; best = r; }
  }
  return best;
}

/** A palette with every role filled: the given one's, then its preset's, then the default's. */
export function fullPalette(pal, id) {
  const fill = paletteFor(id);
  const out = {};
  for (const r of PALETTE_ROLES) {
    const v = pal && typeof pal[r] === 'string' && /^#?[0-9a-f]{6}$/i.test(pal[r].trim()) ? pal[r].trim() : fill[r];
    out[r] = (v[0] === '#' ? v : '#' + v).toLowerCase();
  }
  return Object.freeze(out);
}
/** True when two palettes have the same eight roles. */
export function samePalette(a, b) {
  if (a === b) return true;
  if (!a || !b) return false;
  return PALETTE_ROLES.every((r) => sameHex(a[r], b[r]));
}

/** A tone in a palette: `rgb` (sRGB 0..1) is its trance colour, `role` its role (the nearest when not named). */
export function toneRgb(pal, rgb, role = null) {
  const r = role && PALETTE_ROLES.includes(role) ? role : nearestRole(rgb);
  const base = BASE()[r], tgt = pal && pal[r];
  if (!tgt || sameHex(tgt, base)) return [rgb[0], rgb[1], rgb[2]];
  const [, sv, lv] = rgbToHsl(rgb), [, sb, lb] = rgbToHsl(hexToRgb(base)), [ht, st, lt] = rgbToHsl(hexToRgb(tgt));
  return hslToRgb([ht, relate(sv, sb, st), relate(lv, lb, lt)]);
}
/** The same for a '#rrggbb' tone, answered as '#rrggbb' (the old literal itself where the role is unchanged). */
export function tone(pal, hex, role = null) {
  const r = role && PALETTE_ROLES.includes(role) ? role : nearestRole(hexToRgb(hex));
  const tgt = pal && pal[r];
  if (!tgt || sameHex(tgt, BASE()[r])) return String(hex).toLowerCase();
  return rgbToHex(toneRgb(pal, hexToRgb(hex), r));
}
/** The same for a tone held as LINEAR 0..1 numbers (a three.js colour built from numbers, a vertex colour). */
export function toneLinear(pal, lin, role = null) {
  const srgb = lin.map((v) => toSrgb(clamp01(v)));
  const r = role && PALETTE_ROLES.includes(role) ? role : nearestRole(srgb);
  const tgt = pal && pal[r];
  if (!tgt || sameHex(tgt, BASE()[r])) return [lin[0], lin[1], lin[2]];
  return toneRgb(pal, srgb, r).map(toLinear);
}
/** 'rgba(r, g, b, a)' for canvas work, from a tone. */
export function toneRgba(pal, hex, role, alpha = 1) {
  const c = rgbOf(tone(pal, hex, role));
  return `rgba(${c[0]}, ${c[1]}, ${c[2]}, ${alpha})`;
}

/**
 * How far a palette turns the hue of what has no role of its own (the bubbles' shipped face pictures, pink and
 * lilac neon): the accent's hue against the trance accent's, in radians, in -pi..pi. 0 for trance.
 */
export function hueTurn(pal) {
  const b = BASE().accent, t = pal && pal.accent;
  if (!t || sameHex(t, b)) return 0;
  const hb = rgbToHsl(hexToRgb(b))[0], ht = rgbToHsl(hexToRgb(t))[0];
  let d = ht - hb;
  d = ((d + 180) % 360 + 360) % 360 - 180;
  return (d * Math.PI) / 180;
}

/** Ease a numeric triple `cur` toward `to` (in place) by share k; snaps when it is there. Returns cur. */
export function easeTriple(cur, to, k) {
  const m = minStep(k);
  let far = 0;
  for (let i = 0; i < 3; i++) { cur[i] = stepTo(cur[i], to[i], k, m); far = Math.max(far, Math.abs(to[i] - cur[i])); }
  if (far < 1e-4) { cur[0] = to[0]; cur[1] = to[1]; cur[2] = to[2]; }
  return cur;
}
/** Ease a three.js Color toward another (in place, in its own linear space); snaps when it is there. */
export function easeColor(cur, to, k) {
  const m = minStep(k);
  cur.r = stepTo(cur.r, to.r, k, m); cur.g = stepTo(cur.g, to.g, k, m); cur.b = stepTo(cur.b, to.b, k, m);
  if (Math.abs(to.r - cur.r) + Math.abs(to.g - cur.g) + Math.abs(to.b - cur.b) < 3e-4) cur.copy(to);
  return cur;
}
// The exponential ease alone never quite lands (3 % is left at one second), so every step also moves at least
// EASE_FLOOR a second (in 0..1 channel units): the tail closes at a steady pace and the colour is there by about 1.2 s.
export const EASE_FLOOR = 0.2;
function minStep(k) { return k > 0 && k < 1 ? EASE_FLOOR * -EASE_TAU * Math.log(1 - k) : (k >= 1 ? 1 : 0); }
function stepTo(c, t, k, m) {
  const d = t - c;
  let s = d * k;
  if (Math.abs(s) < m) s = Math.sign(d) * Math.min(Math.abs(d), m);
  return c + s;
}
