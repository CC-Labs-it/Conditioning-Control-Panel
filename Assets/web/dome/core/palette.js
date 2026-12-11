/* ============================================================================
 * dome/core/palette.js - the dome's colours by role (wave 5, the fixed contract
 * between the lanes for theming).
 *
 * The owner: "pick a niche and we jump right in, having the correct subliminals,
 * scroller images/vids and colors/effects (drone might wanna have everything
 * green-black colored themed for instance)". A preset carries one palette. No
 * lane writes a colour literal for anything a theme should change: it reads a
 * ROLE from the palette of the current preset and repaints when the dome emits
 * 'preset'.
 *
 * Roles (all '#rrggbb'):
 *   accent  the theme's main colour: halos, lines, the menu, the steam's body
 *   hot     the saturated end of it: glows, the subliminal glow, the wash's core
 *   pale    the near-white tint of it: flashes, highlights, bright puffs
 *   soft    a second light tint, a neighbouring hue: film tint, the Loom's second arm
 *   second  the companion colour: the spiral's other arm, the odd bubble, motes
 *   deep    the muted mid tone: far steam, the backdrop wash
 *   ground  the dark the spiral and the floor are woven on
 *   ink     the darkest: the clear colour behind everything
 *
 * `trance` is the dome as it was before presets, value for value, so the default
 * preset changes nothing on screen. The others follow the niche palettes the
 * company already ships (fuzz/ui/palette.js THEME_PALETTES, Models/BuiltInMods
 * ModTheme), widened to the roles above. Pure: no DOM, no three.js.
 * ==========================================================================*/

export const PALETTE_ROLES = Object.freeze(['accent', 'hot', 'pale', 'soft', 'second', 'deep', 'ground', 'ink']);

const pal = (accent, hot, pale, soft, second, deep, ground, ink) => Object.freeze({ accent, hot, pale, soft, second, deep, ground, ink });

export const DEFAULT_PALETTE_ID = 'trance';

export const PALETTES = Object.freeze({
  //              accent     hot        pale       soft       second     deep       ground     ink
  trance: pal('#ff69b4', '#ff1493', '#ffe4f1', '#e8c9ff', '#8a5cff', '#c85a92', '#2a1030', '#140a18'),
  bimbo: pal('#ff4fa8', '#ff2f92', '#ffe0f0', '#ffd1e8', '#ff9cd0', '#c23a80', '#3a0726', '#1a0612'),
  sissy: pal('#d98ad6', '#e58ab0', '#f8e8f5', '#c9a8ef', '#9b59b6', '#9a5a98', '#3d1730', '#170a16'),
  drone: pal('#3ddc84', '#00ff41', '#d8f5e6', '#c9ffe6', '#8d99a1', '#1f8a57', '#07150e', '#050d09'),
  goon: pal('#a4d83a', '#7fc247', '#e8f6d4', '#d4f0a8', '#ff2f92', '#5f8f25', '#132a08', '#0a1405'),
  chastity: pal('#86b4e0', '#e3b341', '#dfeaf5', '#c3d0dc', '#e3b341', '#4f7396', '#0f1c29', '#0a121b'),
  censored: pal('#ff5a4d', '#c2261f', '#f9e2dc', '#efece4', '#8a867d', '#8f2a22', '#1a1010', '#0c0a0a'),
});

/** The palette for a preset id; an unknown id gets the default, never undefined. */
export function paletteFor(id) {
  return PALETTES[id] || PALETTES[DEFAULT_PALETTE_ID];
}

/** '#rrggbb' -> 0xrrggbb, for three.js Color.setHex and uniforms. */
export function hexNumber(hex) {
  const n = parseInt(String(hex || '').replace('#', ''), 16);
  return Number.isFinite(n) ? n : 0;
}

/** '#rrggbb' -> [r, g, b] in 0..255. */
export function rgbOf(hex) {
  const n = hexNumber(hex);
  return [(n >> 16) & 255, (n >> 8) & 255, n & 255];
}

/** 'rgba(r, g, b, a)' for canvas work. */
export function rgba(hex, alpha = 1) {
  const [r, g, b] = rgbOf(hex);
  return `rgba(${r}, ${g}, ${b}, ${alpha})`;
}

/**
 * A colour ease (wave 5, lane P: the clear colour), colours as 0xrrggbb. set(to, now?) starts an ease from where the
 * colour is now (or jumps), step(dt) moves it over `seconds` with a smoothstep per channel and returns the colour.
 */
export function createColourEase(start, seconds = 1) {
  const s = { from: start, to: start, t: 1 };
  const ch = (c, sh) => (c >> sh) & 255;
  const mix = (a, b, u) => {
    const k = u * u * (3 - 2 * u);
    let out = 0;
    for (const sh of [16, 8, 0]) out |= Math.round(ch(a, sh) + (ch(b, sh) - ch(a, sh)) * k) << sh;
    return out;
  };
  return {
    get value() { return mix(s.from, s.to, s.t); },
    get moving() { return s.t < 1; },
    set(to, now = false) { s.from = now ? to : mix(s.from, s.to, s.t); s.to = to; s.t = now ? 1 : 0; },
    step(dt) { if (s.t < 1) s.t = Math.min(1, s.t + Math.max(0, Number(dt) || 0) / Math.max(1e-3, seconds)); return mix(s.from, s.to, s.t); },
  };
}

/** A colour t of the way from a to b (both '#rrggbb'), as '#rrggbb'. For the in-between tones a lane needs. */
export function mixHex(a, b, t) {
  const k = Math.max(0, Math.min(1, Number(t) || 0));
  const A = rgbOf(a), B = rgbOf(b);
  const c = A.map((v, i) => Math.round(v + (B[i] - v) * k));
  return '#' + c.map((v) => v.toString(16).padStart(2, '0')).join('');
}
