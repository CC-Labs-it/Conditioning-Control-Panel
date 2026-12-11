/* ============================================================================
 * dome/shell/theme.js - the shell's colours by role (lane A, wave 5). Pure: no
 * DOM, no three.js; node tests import it bare.
 *
 * The owner: "pick a niche and we jump right in, having the correct
 * subliminals, scroller images/vids and colors/effects (drone might wanna have
 * everything green-black colored themed)". Every colour the shell, the tiles and
 * the steam draw is a SITE here: today's colour (the trance look, value for
 * value) and the palette role it is read from (core/palette.js). A site's tone
 * for a palette keeps the site's offset from its role: the same hue turn, and
 * the same share of saturation and of lightness (scaled down toward 0, or
 * carried up toward 1, whichever way the site lay from its role in trance). So
 * trance gives exactly today's colour, and any other palette gives the same
 * relation to its own role: drone's steam is drone's accent as the trance steam
 * is the trance accent, a touch deeper.
 *
 * Two things are not one colour: the soap film's rainbow (the `film` melt and
 * the shell's film) runs round the whole hue circle. It stays a rainbow only in
 * the trance palette (`iri` 1); any other palette runs it between two of its own
 * tones (iriA, iriB), so drone has no pink in it anywhere.
 *
 * createTheme(preset) eases every site from where it is to the new palette over
 * THEME_EASE_S on set(preset), and lands exactly, so nothing is left in the old
 * colour. Colours ease in sRGB.
 * ==========================================================================*/

import { PALETTES, PALETTE_ROLES, DEFAULT_PALETTE_ID, paletteFor, rgbOf } from '../core/palette.js';

export const THEME_EASE_S = 1.0;

const hex = (h) => rgbOf(h).map((v) => v / 255);

/**
 * The sites, with today's colour (sRGB, 0..1) and the role it is read from:
 *   accent      the watched tile's halo (was engine/xr/ui/theme.js COLORS.pink)
 *   filmTint    the `film` melt's tint (uFilmTint)
 *   steam       the steam's body and the colour a thinning picture takes on (FOG_COLORS.steam, uFogA)
 *   steamPale   the steam's pale cores (FOG_COLORS.pale, uFogB)
 *   steamDeep   the puffs behind the tiles (FOG_COLORS.deep)
 *   sky         the shell's lift behind the steam (FOG_COLORS.sky, the backdrop's uFogTint)
 *   threadA/B   the backdrop's Loom threads (its LOOM colours)
 *   low, mid, high, top   the backdrop's wash, plum to blush (vec3s in its GLSL until wave 5)
 *   glow        the backdrop's slow glows; contour  its film's bright contours
 *   iriA, iriB  the two tones a non-trance soap film runs between (no trance value: the rainbow is used there)
 */
export const SITES = Object.freeze({
  accent: { role: 'accent', today: hex('#ff69b4'), as: 'color' },
  filmTint: { role: 'soft', today: hex('#e8c9ff'), as: 'color' },
  steam: { role: 'accent', today: hex('#ff5fa8'), as: 'color' },
  steamPale: { role: 'pale', today: hex('#ffc4de'), as: 'color' },
  steamDeep: { role: 'deep', today: hex('#c8448a'), as: 'color' },
  sky: { role: 'deep', today: hex('#c85a92'), as: 'color' },
  threadA: { role: 'accent', today: hex('#ff9cba'), as: 'color' },
  threadB: { role: 'soft', today: hex('#e8c9ff'), as: 'color' },
  low: { role: 'deep', today: [0.596, 0.310, 0.514], as: 'srgb' },
  mid: { role: 'deep', today: [0.667, 0.408, 0.620], as: 'srgb' },
  high: { role: 'soft', today: [0.745, 0.592, 0.765], as: 'srgb' },
  top: { role: 'pale', today: [0.961, 0.788, 0.890], as: 'srgb' },
  glow: { role: 'pale', today: [1.0, 0.79, 0.73], as: 'srgb' },
  contour: { role: 'pale', today: [1.0, 0.95, 0.86], as: 'srgb' },
  iriA: { role: 'soft', today: null, as: 'color' },
  iriB: { role: 'hot', today: null, as: 'color' },
});
export const SITE_NAMES = Object.freeze(Object.keys(SITES));

// ---- HSL in 0..1 ------------------------------------------------------------------------------------------------
export function rgbToHsl([r, g, b]) {
  const max = Math.max(r, g, b), min = Math.min(r, g, b);
  const l = (max + min) / 2;
  const d = max - min;
  if (d === 0) return [0, 0, l];
  const s = d / (1 - Math.abs(2 * l - 1));
  let h;
  if (max === r) h = ((g - b) / d) % 6;
  else if (max === g) h = (b - r) / d + 2;
  else h = (r - g) / d + 4;
  h /= 6;
  if (h < 0) h += 1;
  return [h, s, l];
}
export function hslToRgb([h, s, l]) {
  const c = (1 - Math.abs(2 * l - 1)) * s;
  const hp = (((h % 1) + 1) % 1) * 6;
  const x = c * (1 - Math.abs((hp % 2) - 1));
  let r = 0, g = 0, b = 0;
  if (hp < 1) { r = c; g = x; } else if (hp < 2) { r = x; g = c; } else if (hp < 3) { g = c; b = x; }
  else if (hp < 4) { g = x; b = c; } else if (hp < 5) { r = x; b = c; } else { r = c; b = x; }
  const m = l - c / 2;
  return [r + m, g + m, b + m].map((v) => Math.max(0, Math.min(1, v)));
}

// a share of the way from `from` down to 0 (k <= 1, 'down') or from `from` up to 1 ('up')
function shareOf(site, role) {
  if (site <= role) return { up: false, k: role > 0 ? site / role : 1 };
  return { up: true, k: role < 1 ? (site - role) / (1 - role) : 0 };
}
const applyShare = (v, sh) => (sh.up ? v + (1 - v) * sh.k : v * sh.k);

/** The recipe of a colour against its role's trance value: hue turn and the two shares. Pure. */
export function recipeOf(today, roleRgb) {
  const [h, s, l] = rgbToHsl(today), [hr, sr, lr] = rgbToHsl(roleRgb);
  let dh = h - hr;
  if (dh > 0.5) dh -= 1; else if (dh < -0.5) dh += 1;
  return { dh, s: shareOf(s, sr), l: shareOf(l, lr) };
}
/** A recipe applied to a role's colour in another palette. Pure. */
export function applyRecipe(rec, roleRgb) {
  const [h, s, l] = rgbToHsl(roleRgb);
  return hslToRgb([h + rec.dh, applyShare(s, rec.s), applyShare(l, rec.l)]);
}

const TRANCE = PALETTES[DEFAULT_PALETTE_ID];
const RECIPES = (() => {
  const out = {};
  for (const k of SITE_NAMES) if (SITES[k].today) out[k] = recipeOf(SITES[k].today, hex(TRANCE[SITES[k].role]));
  return out;
})();

/** A full palette for a preset: its own palette (every role a '#rrggbb'), filled in from paletteFor(id) where a
 *  role is missing; no preset at all is the default (trance). Pure. */
export function paletteOf(preset) {
  const base = paletteFor(preset && preset.id);
  const own = preset && preset.palette && typeof preset.palette === 'object' ? preset.palette : null;
  const out = {};
  for (const r of PALETTE_ROLES) out[r] = own && /^#[0-9a-f]{6}$/i.test(String(own[r] || '')) ? String(own[r]).toLowerCase() : base[r];
  return out;
}
/** Whether a palette is the default one value for value (the soap film keeps its rainbow only then). Pure. */
export function isDefaultPalette(p) {
  return PALETTE_ROLES.every((r) => String(p[r]).toLowerCase() === String(TRANCE[r]).toLowerCase());
}

/** Every site's tone for a palette, sRGB 0..1, plus `iri` (1 = the film's own rainbow). Pure. */
export function tonesFor(palette) {
  const out = {};
  for (const k of SITE_NAMES) {
    const role = hex(palette[SITES[k].role]);
    out[k] = RECIPES[k] ? applyRecipe(RECIPES[k], role) : role;
  }
  out.iri = isDefaultPalette(palette) ? 1 : 0;
  return out;
}

const smooth = (u) => (u <= 0 ? 0 : u >= 1 ? 1 : u * u * (3 - 2 * u));

/**
 * createTheme(preset) -> { tones, set(preset) -> bool, step(dt) -> bool, easing, paletteId }
 * tones holds every site's current tone (arrays reused; read after step). set() returns false when the palette is
 * the one already in force or on its way; step() returns true while something changed this frame.
 */
export function createTheme(preset, easeS = THEME_EASE_S) {
  let target = tonesFor(paletteOf(preset));
  let key = JSON.stringify(paletteOf(preset));
  const tones = {}, from = {};
  for (const k of SITE_NAMES) { tones[k] = target[k].slice(); from[k] = target[k].slice(); }
  tones.iri = target.iri; from.iri = target.iri;
  let t = 1, dirty = true, id = (preset && preset.id) || DEFAULT_PALETTE_ID;
  return {
    tones,
    get easing() { return t < 1; },
    get paletteId() { return id; },
    set(p) {
      const pal = paletteOf(p);
      const k2 = JSON.stringify(pal);
      id = (p && p.id) || DEFAULT_PALETTE_ID;
      if (k2 === key) return false;
      key = k2;
      for (const k of SITE_NAMES) { from[k][0] = tones[k][0]; from[k][1] = tones[k][1]; from[k][2] = tones[k][2]; }
      from.iri = tones.iri;
      target = tonesFor(pal);
      t = 0;
      return true;
    },
    step(dt) {
      if (t >= 1) { if (dirty) { dirty = false; return true; } return false; }
      t = Math.min(1, t + Math.max(0, dt) / Math.max(1e-3, easeS));
      const s = smooth(t);
      for (const k of SITE_NAMES) {
        const a = from[k], b = target[k], c = tones[k];
        for (let j = 0; j < 3; j++) c[j] = t >= 1 ? b[j] : a[j] + (b[j] - a[j]) * s;
      }
      tones.iri = t >= 1 ? target.iri : from.iri + (target.iri - from.iri) * s;
      return true;
    },
  };
}
