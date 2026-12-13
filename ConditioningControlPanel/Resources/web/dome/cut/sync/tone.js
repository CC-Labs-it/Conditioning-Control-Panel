/* ============================================================================
 * dome/cut/sync/tone.js - the room's tone per section (lane TONE, round 6).
 * Pure: no three.js, no DOM; node tests import it bare.
 *
 * The owner: "we should change the hue of the dome when the different
 * segments start ... we might wanna shift the tone drastically during those".
 * The sync lane writes cut.tone (core/contract.js, ROUND 6) and every lane that
 * lights the room reads its colour from there, through the functions here:
 *
 *   WHEEL           a small wheel of strong neon pairs, a and b the two ends of a
 *                   section's gradient, in hue order round the colour circle, so
 *                   two neighbours on it are near in hue and the rest are far
 *   toneSequence()  one pair per section of the song: never the same pair twice
 *                   running and never a neighbour of the last one (a DRASTIC
 *                   shift every time), calm sections leaning to the cool and deep
 *                   pairs and intense ones to the hot and bright, the same level
 *                   giving the same tones on every run (seeded by the level's id)
 *   crossK()        the crossing: a smooth fade over TONE.crossBeats beats
 *   createToneRoom  the state the sync lane steps each frame at the eye time: it
 *                   writes cut.tone in place (a and b blended from the tone before
 *                   while k runs 0..1, the section's own pair once k is 1, so a
 *                   reader that only reads a and b already fades) and answers the
 *                   'tone' event's payload when a new tone begins
 *   toneRole()      one palette role of the tone in force, as linear rgb written
 *                   into a given object (a three.js Color takes it as it is): the
 *                   lanes that set a colour every frame (the light shell's hot,
 *                   the steam's cool and hot) read it, allocating nothing
 *   tonePalette()   the eight roles of dome/core/palette.js for a pair, as
 *                   '#rrggbb': the shell's theme (the collage, the backdrop, the
 *                   dome's steam), the air (floor spiral, mist, dust, breath) and
 *                   the hud's glow are painted with it when a tone begins, each
 *                   easing over its own second
 *
 * BRIGHTNESS. A tone never lights the room more than today's pink: every role is
 * capped at the luminance of the same role in the trance palette (the room as it
 * was), and each end of a pair at the luminance of today's accent, the pair's mean
 * at today's pink pair's mean. A cap scales the colour in linear light, so the
 * hue and the saturation stay and only the light comes down: an acid green or a
 * cyan is a deeper green or cyan, never a paler one. On top of that the summed
 * light of every site of the shell's theme a palette paints is held at or under
 * trance's (tonePalette, siteLight). The node test tone-light checks both.
 *
 * Colours: cut.tone's a and b are LINEAR 0..1, as the contract says; the wheel is
 * written in '#rrggbb' (sRGB) for reading and converted once at load.
 * ==========================================================================*/

import { PALETTES, PALETTE_ROLES, DEFAULT_PALETTE_ID } from '../../core/palette.js';
import { tonesFor, SITES, SITE_NAMES } from '../../shell/theme.js';
import { toneRgb, hexToRgb, toSrgb as airSrgb } from '../../air/tones.js';
import { FLOOR_TONES } from '../../air/floor.js';
import { MIST_TONES } from '../../air/mist.js';
import { DUST_TONES } from '../../air/dust.js';
import { BREATH_TONES } from '../../air/breath.js';
import { STILL_TONE } from './room.js';   // pass 20 (lane ROOM): the Stillness's one cool tone

export const TONE = Object.freeze({
  crossBeats: 2,          // a new tone crosses over this many beats, always a fade
  jitter: 0.2,            // how far the seed may move a pick off the one nearest the section's want (in heat)
  backPenalty: 0.12,      // a pair used two sections back costs this much more (more variety)
});

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v === v ? v : 0);
export const toLin = (v) => (v <= 0.04045 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4));
export const toSrgb = (v) => (v <= 0.0031308 ? v * 12.92 : 1.055 * Math.pow(Math.max(0, v), 1 / 2.4) - 0.055);
/** Relative luminance of a linear { r, g, b }. */
export const lum = (c) => 0.2126 * c.r + 0.7152 * c.g + 0.0722 * c.b;
const hexLin = (hex) => {
  const n = parseInt(String(hex).replace('#', ''), 16);
  return { r: toLin(((n >> 16) & 255) / 255), g: toLin(((n >> 8) & 255) / 255), b: toLin((n & 255) / 255) };
};
/** A linear { r, g, b } as '#rrggbb'. */
export function linHex(c) {
  const h = (v) => Math.round(clamp01(toSrgb(clamp01(v))) * 255).toString(16).padStart(2, '0');
  return '#' + h(c.r) + h(c.g) + h(c.b);
}

// ---- the cap: today's room ------------------------------------------------------------------------------------
const TRANCE = PALETTES[DEFAULT_PALETTE_ID];
/** Each role's luminance in the trance palette: the most a tone's role may reach. */
export const ROLE_CAP = Object.freeze(Object.fromEntries(PALETTE_ROLES.map((r) => [r, lum(hexLin(TRANCE[r]))])));
/** An end of a pair is never brighter than today's accent, and a pair's mean never brighter than today's pink pair. */
export const END_CAP = ROLE_CAP.accent;
export const PAIR_MEAN_CAP = (ROLE_CAP.accent + ROLE_CAP.second) / 2;

/** Scale c (linear, in place) so its luminance is at most cap. Returns c. */
export function capLum(c, cap) {
  const y = lum(c);
  if (y > cap && y > 1e-9) { const s = cap / y; c.r *= s; c.g *= s; c.b *= s; }
  return c;
}

// ---- the wheel ------------------------------------------------------------------------------------------------
/**
 * The neon pairs in hue order round the colour circle (by a's hue): a neighbour on the wheel is the entry before or
 * after it (the last and the first are neighbours too). heat 0 cool and deep .. 1 hot and bright: calm sections take
 * the low ones, intense sections the high ones.
 */
export const WHEEL = Object.freeze([
  Object.freeze({ id: 'ember', name: 'deep red to orange', a: '#ff1a1a', b: '#ff7a00', heat: 1.0 }),
  Object.freeze({ id: 'amber', name: 'amber to magenta', a: '#ffb000', b: '#ff1fc0', heat: 0.85 }),
  Object.freeze({ id: 'acid', name: 'acid green to teal', a: '#a8ff00', b: '#00d6a8', heat: 0.5 }),
  Object.freeze({ id: 'cyan', name: 'cyan to electric blue', a: '#00e5ff', b: '#1f4dff', heat: 0.25 }),
  Object.freeze({ id: 'ultra', name: 'indigo to ultraviolet', a: '#6a2bff', b: '#c026ff', heat: 0.15 }),
  Object.freeze({ id: 'frost', name: 'lilac to ice', a: '#b48cff', b: '#4fd8ff', heat: 0.05 }),
  Object.freeze({ id: 'pink', name: 'hot pink to violet', a: '#ff2d9b', b: '#8a3cff', heat: 0.7 }),
]);

/** A pair's two ends in linear light with the caps applied: { a, b }. Pure. */
export function capPair(aLin, bLin) {
  const a = capLum({ ...aLin }, END_CAP), b = capLum({ ...bLin }, END_CAP);
  const mean = (lum(a) + lum(b)) / 2;
  if (mean > PAIR_MEAN_CAP) { const s = PAIR_MEAN_CAP / mean; for (const c of [a, b]) { c.r *= s; c.g *= s; c.b *= s; } }
  return { a, b };
}
/** Every wheel entry's ends, linear and capped. */
export const WHEEL_LIN = Object.freeze(WHEEL.map((w) => Object.freeze(capPair(hexLin(w.a), hexLin(w.b)))));
/** Pass 20 (lane ROOM): the Stillness's tone, linear and capped as the wheel's are. */
export const STILL_LIN = Object.freeze(capPair(hexLin(STILL_TONE.a), hexLin(STILL_TONE.b)));

/** Whether wheel entries i and j are the same or neighbours. Pure. */
export function nearOnWheel(i, j) {
  if (i < 0 || j < 0) return false;
  const n = WHEEL.length, d = Math.abs(i - j) % n;
  return d === 0 || d === 1 || d === n - 1;
}

// ---- the sequence ---------------------------------------------------------------------------------------------
/** A string's FNV-1a hash, the seed of a level's tones. Pure. */
export function seedOf(s) {
  let h = 0x811c9dc5;
  const str = String(s == null ? '' : s);
  for (let i = 0; i < str.length; i++) { h ^= str.charCodeAt(i); h = Math.imul(h, 0x01000193) >>> 0; }
  return h >>> 0;
}
function rand01(seed, i) {
  let a = (seed ^ Math.imul((i | 0) + 1, 0x9e3779b1)) >>> 0;
  a = (a + 0x6d2b79f5) >>> 0;
  let t = a;
  t = Math.imul(t ^ (t >>> 15), t | 1);
  t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
  return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
}
/** The kinds that lean a section's want: a drop hotter, a break, a float, an intro and an outro cooler. */
export const KIND_LEAN = Object.freeze({ drop: 0.15, build: 0.05, intro: -0.1, break: -0.15, float: -0.15, outro: -0.15 });
/** What heat a section wants, 0..1, from its energy and its kind. Pure. */
export function wantOf(section) {
  const e = section && Number.isFinite(section.energy) ? section.energy : 0.5;
  const lean = section && KIND_LEAN[section.kind] != null ? KIND_LEAN[section.kind] : 0;
  return clamp01(e + lean);
}

/**
 * The tone of each section: an array of wheel indices, one per section. Each pick is the allowed pair (not the last
 * one, not its neighbours) nearest in heat to what the section wants, moved by a seeded jitter and costing more if it
 * was used two sections back. The same sections and seed always give the same list. Pure.
 */
export function toneSequence(sections, seed = 0) {
  const out = [];
  const list = Array.isArray(sections) ? sections : [];
  for (let i = 0; i < list.length; i++) {
    const want = wantOf(list[i]);
    const last = i > 0 ? out[i - 1] : -1, back = i > 1 ? out[i - 2] : -1;
    let best = -1, bestScore = Infinity;
    for (let w = 0; w < WHEEL.length; w++) {
      if (nearOnWheel(w, last)) continue;
      const score = Math.abs(WHEEL[w].heat - want) + TONE.jitter * rand01(seed, i * 16 + w) + (w === back ? TONE.backPenalty : 0);
      if (score < bestScore) { bestScore = score; best = w; }
    }
    out.push(best);
  }
  return out;
}

/** The crossing's share at `since` seconds after a tone began, beats of beatS seconds: a smoothstep over TONE.crossBeats. Pure. */
export function crossK(since, beatS) {
  const len = TONE.crossBeats * (beatS > 0.05 ? beatS : 0.5);
  if (!(since > 0)) return since < -0.05 ? 1 : 0;   // a step back past the start is a seek: the tone is simply there
  const u = since >= len ? 1 : since / len;
  return u * u * (3 - 2 * u);
}

const setC = (o, c) => { o.r = c.r; o.g = c.g; o.b = c.b; return o; };
const mixC = (o, x, y, k) => { o.r = x.r + (y.r - x.r) * k; o.g = x.g + (y.g - x.g) * k; o.b = x.b + (y.b - x.b) * k; return o; };

/** Round 9 (lane HOUSE): the wheel entry of the pink pair, what a long pink band of the Deeper performance holds. */
export const PINK_WHEEL = WHEEL.findIndex((w) => w.id === 'pink');

/** Round 9 (lane HOUSE): a crossing of a set length in seconds (a pink band's own ramp): a smoothstep. Pure. */
export function crossS(since, lenS) {
  if (!(since > 0)) return since < -0.05 ? 1 : 0;
  const u = since >= lenS ? 1 : since / Math.max(0.05, lenS);
  return u * u * (3 - 2 * u);
}

/**
 * createToneRoom(tone) -> { setSections(sections, seed), step(index, t, beatS) -> payload | null, seq, wheel(), stats(),
 *   hold(wheel, crossSeconds) }
 * Round 9 (lane HOUSE): hold(w) makes wheel entry w the tone in force over the sections (a long pink band of the Deeper
 * performance), crossing over crossSeconds (its ramp; null: the usual two beats); hold(-1) lets go, back to the
 * section's own pair over the usual two beats. A held tone's payload carries hold: true; cut.tone.index stays the
 * section's. Before any section a hold waits (the room is the stand-in pink then).
 * tone is cut.tone, written in place (its a and b objects are kept, so a reader may hold them). setSections takes the
 * grid's sections (a new array makes a new sequence and forgets the section in force); step is called every frame with
 * the section index in force at the eye time t (-1 before the first): when it changes to a section, a new tone begins
 * at t, crossing from the colours shown now, and the 'tone' event's payload { index, a, b, t } is returned (a and b
 * fresh copies of the target). Before any section the tone is left as it is (the contract's stand-in, today's pink).
 */
export function createToneRoom(tone) {
  const from = { a: { r: 0, g: 0, b: 0 }, b: { r: 0, g: 0, b: 0 } };
  let to = null, key = null, seq = [], wheelAt = -1, changes = 0;
  let held = -1, holdCross = null, crossLen = null, holds = 0, share = 1, dirty = false;
  let stillOn = false, stillCross = null, stillDirty = false, stills = 0;   // pass 20 (lane ROOM): the Stillness's tone
  const blend = { a: { r: 0, g: 0, b: 0 }, b: { r: 0, g: 0, b: 0 } };
  return {
    get seq() { return seq; },
    /** The wheel entry in force, or -1. */
    wheel() { return wheelAt; },
    setSections(sections, seed = 0) {
      if (sections === key) return false;
      key = sections;
      seq = toneSequence(sections, seed);
      tone.index = -1;
      return true;
    },
    /** w the wheel entry held (-1 lets go); crossSeconds the crossing (null: two beats); amount 0..1 how far the room
     *  leans to it from the section's own pair (1: all the way; a faint authored band leans only a little). */
    hold(w, crossSeconds = null, amount = 1) {
      const want = Number.isInteger(w) && w >= 0 && w < WHEEL.length ? w : -1;
      const sh = want >= 0 ? clamp01(Number.isFinite(amount) ? amount : 1) : 1;
      if (want === held && Math.abs(sh - share) < 0.02) return false;
      if (want >= 0 && held < 0) holds++;
      held = want; share = sh; holdCross = want >= 0 && crossSeconds > 0 ? crossSeconds : null;
      dirty = true;
      return true;
    },
    get held() { return held; },
    /** Pass 20 (lane ROOM): the Stillness's cool tone over the section's pair (and over any hold) while on, crossing
     *  over crossSeconds each way. Waits for a section, as a hold does. */
    still(on, crossSeconds) {
      const want = !!on;
      if (want === stillOn) return false;
      stillOn = want; stillCross = crossSeconds > 0 ? crossSeconds : null; dirty = true; stillDirty = true;
      if (want) stills++;
      return true;
    },
    get stilled() { return stillOn; },
    get share() { return held >= 0 ? share : 0; },
    step(index, t, beatS) {
      let ev = null;
      const moved = index >= 0 && index < seq.length && index !== tone.index;
      if (moved) tone.index = index;
      const base = tone.index >= 0 && tone.index < seq.length ? seq[tone.index] : -1;
      if (base >= 0 && (moved || dirty)) {
        const byStill = stillDirty && stillCross != null;
        dirty = false; stillDirty = false;
        // the target: the section's own pair, the held one, or a lean from the first toward the second
        const full = held >= 0 && share >= 0.999;
        const w = full ? held : base;
        let target = WHEEL_LIN[w];
        if (held >= 0 && !full) {
          mixC(blend.a, WHEEL_LIN[base].a, WHEEL_LIN[held].a, share); mixC(blend.b, WHEEL_LIN[base].b, WHEEL_LIN[held].b, share);
          target = { a: { ...blend.a }, b: { ...blend.b } };
        }
        if (stillOn) target = STILL_LIN;
        const same = to && target.a.r === to.a.r && target.a.g === to.a.g && target.a.b === to.a.b && target.b.r === to.b.r && target.b.g === to.b.g && target.b.b === to.b.b;
        if (!same || (moved && held < 0)) {
          setC(from.a, tone.a); setC(from.b, tone.b);
          wheelAt = w;
          to = target;
          tone.since = t; tone.k = 0; changes++;
          crossLen = byStill ? stillCross : held >= 0 ? holdCross : null;
          ev = { index: tone.index, a: { ...to.a }, b: { ...to.b }, t };
          if (held >= 0) ev.hold = true;
          if (stillOn) ev.still = true;
        }
      }
      if (to && tone.index >= 0) {
        const k = crossLen != null ? crossS(t - tone.since, crossLen) : crossK(t - tone.since, beatS);
        tone.k = k;
        if (k >= 1) { setC(tone.a, to.a); setC(tone.b, to.b); } else { mixC(tone.a, from.a, to.a, k); mixC(tone.b, from.b, to.b, k); }
      }
      return ev;
    },
    stats() {
      const r = (v) => Math.round(v * 1000) / 1000;
      return { index: tone.index, wheel: wheelAt >= 0 ? WHEEL[wheelAt].id : null, k: r(tone.k), since: r(tone.since), changes, held: held >= 0 ? WHEEL[held].id : null, share: r(held >= 0 ? share : 0), holds, still: stillOn, stills,
        a: linHex(tone.a), b: linHex(tone.b), seq: seq.map((w) => WHEEL[w].id) };
    },
  };
}

// ---- the roles --------------------------------------------------------------------------------------------------
/**
 * How each role of dome/core/palette.js is made from a pair: which end gives it ('a' or 'b'); the accent and the second
 * ARE their end; the rest take their end at full strength (its brightest channel at 1, so the hue and the saturation
 * are the end's), mixed toward white by `white` and scaled by `scale` (both in sRGB, which keeps the hue), numbers read off the trance
 * palette (its hot is its accent at full strength, its pale nearly white, its ground and ink nearly black). No hue is
 * ever computed, so a role read in the middle of a crossing moves smoothly with the blended ends.
 */
export const ROLE_FROM = Object.freeze({
  accent: Object.freeze({ end: 'a', own: true }),
  hot: Object.freeze({ end: 'a', white: 0, scale: 1 }),
  pale: Object.freeze({ end: 'a', white: 0.88, scale: 1 }),
  deep: Object.freeze({ end: 'a', white: 0.3, scale: 0.78 }),
  soft: Object.freeze({ end: 'b', white: 0.72, scale: 1 }),
  second: Object.freeze({ end: 'b', own: true }),
  ground: Object.freeze({ end: 'b', white: 0.15, scale: 0.19 }),
  ink: Object.freeze({ end: 'b', white: 0.15, scale: 0.095 }),
});

/**
 * One role of the pair (a, b), both linear { r, g, b }, written into out as linear rgb (out.r, out.g, out.b: a
 * three.js Color takes it as it is, or any object) and capped at the trance role's luminance. Allocates nothing. Pure
 * but for out.
 */
export function roleOf(role, a, b, out) {
  const how = ROLE_FROM[role] || ROLE_FROM.accent;
  const end = how.end === 'a' ? a : b;
  if (how.own) { out.r = end.r; out.g = end.g; out.b = end.b; }
  else {
    const mx = Math.max(end.r, end.g, end.b, 1e-6);
    const w = how.white, s = how.scale;
    out.r = toLin((toSrgb(end.r / mx) * (1 - w) + w) * s);
    out.g = toLin((toSrgb(end.g / mx) * (1 - w) + w) * s);
    out.b = toLin((toSrgb(end.b / mx) * (1 - w) + w) * s);
  }
  const cap = ROLE_CAP[role] == null ? ROLE_CAP.accent : ROLE_CAP[role];
  const y = 0.2126 * out.r + 0.7152 * out.g + 0.0722 * out.b;
  if (y > cap && y > 1e-9) { const k = cap / y; out.r *= k; out.g *= k; out.b *= k; }
  return out;
}
/** One role of the tone in force (cut.tone, a and b as they stand this frame, the crossing included), into out. */
export function toneRole(role, tone, out) { return roleOf(role, tone.a, tone.b, out); }

const TRANCE_SITES = tonesFor(TRANCE);
const siteLum = (c) => 0.2126 * toLin(c[0]) + 0.7152 * toLin(c[1]) + 0.0722 * toLin(c[2]);
const TRANCE_SITE_LUM = Object.freeze(Object.fromEntries(SITE_NAMES.map((k) => [k, siteLum(TRANCE_SITES[k])])));

/**
 * The sites that cover most of the view (the steam's body, pale cores and deep puffs, the shell's lift behind them, the
 * backdrop's wash): each is held at or under its own light in trance, not only in the sum. The rest (the Loom's thin
 * threads, the backdrop's slow glows and contours, the film) count in the sum.
 */
/** The least share of its first light a role is ever taken down to by the site checks. */
export const ROLE_FLOOR = 0.35;
export const BIG_SITES = Object.freeze(['steam', 'steamPale', 'steamDeep', 'sky', 'low', 'mid', 'high', 'top']);

/** The air's colours (the floor spiral, the mist, the dust, the crown halos: sync/air.js mounts them with the palette),
 *  each [name, its trance colour as sRGB 0..1, its role]: each is held at or under its own light in trance too. */
export const AIR_SITES = Object.freeze([
  ...Object.entries(FLOOR_TONES).map(([k, [hex, role]]) => ['floor.' + k, hexToRgb(hex), role]),
  ...Object.entries(MIST_TONES).map(([k, [lin, role]]) => ['mist.' + k, lin.map((v) => airSrgb(v)), role]),
  ...Object.entries(DUST_TONES).map(([k, [hex, role]]) => ['dust.' + k, hexToRgb(hex), role]),
  ...Object.entries(BREATH_TONES).map(([k, [hex, role]]) => ['breath.' + k, hexToRgb(hex), role]),
].map(Object.freeze));
const AIR_TRANCE_LUM = Object.freeze(AIR_SITES.map(([, rgb]) => siteLum(rgb)));
/** Each air colour's light for a palette as a share of its trance light: { name: share }. Pure. */
export function airLight(pal) {
  const out = {};
  AIR_SITES.forEach(([name, rgb, role], i) => { out[name] = siteLum(toneRgb(pal, rgb, role)) / Math.max(1e-6, AIR_TRANCE_LUM[i]); });
  return out;
}

/** The summed luminance of the shell's theme sites for a palette, as a share of trance's (1 = today's room). Pure. */
export function siteLight(pal) {
  const sites = tonesFor(pal);
  let y = 0, yt = 0;
  for (const k of SITE_NAMES) { if (!SITES[k].today) continue; y += siteLum(sites[k]); yt += TRANCE_SITE_LUM[k]; }
  return y / yt;
}

/**
 * The eight roles of a pair as '#rrggbb' (a palette of dome/core/palette.js), each capped at its trance role. Then the
 * light of every site of the shell's theme it paints (shell/theme.js tonesFor) is summed and held at or under the sum
 * of trance: a site lighter than its role keeps its share of the way to white, so a green or an amber role lights its
 * pale sites more than pink did at the same lightness, and the roles whose sites come out brightest are taken down a
 * little at a time until the sum is no more than today's; and each of BIG_SITES, the ones covering most of the view,
 * is held at or under its own light in trance, as is every colour of the air (AIR_SITES). Pure.
 */
const palMemo = new Map();
export function tonePalette(a, b) {
  // pass 20 (lane ROOM): the same pair asks again at every Stillness: answered from memory, so a squeeze never stalls
  const key = linHex(a) + linHex(b);
  const was = palMemo.get(key);
  if (was) return was;
  const pal = tonePaletteOf(a, b);
  if (palMemo.size > 64) palMemo.clear();
  palMemo.set(key, pal);
  return pal;
}
function tonePaletteOf(a, b) {
  const lin = {};
  for (const r of PALETTE_ROLES) lin[r] = roleOf(r, a, b, { r: 0, g: 0, b: 0 });
  let pal = null;
  const taken = {};
  for (const r of PALETTE_ROLES) taken[r] = 1;
  for (let pass = 0; pass < 24; pass++) {
    pal = {};
    for (const r of PALETTE_ROLES) pal[r] = linHex(lin[r]);
    const sites = tonesFor(pal);
    const over = {}, hard = {};
    let y = 0, yt = 0;
    for (const k of SITE_NAMES) {
      if (!SITES[k].today) continue;
      const v = siteLum(sites[k]), ref = TRANCE_SITE_LUM[k];
      y += v; yt += ref;
      const q = v / Math.max(1e-6, ref), role = SITES[k].role;
      if (q > 1 && q > (over[role] || 0)) over[role] = q;
      if (BIG_SITES.includes(k) && q > 1.005 && q > (hard[role] || 0)) hard[role] = q;
    }
    AIR_SITES.forEach(([, rgb, role], i) => {
      const q = siteLum(toneRgb(pal, rgb, role)) / Math.max(1e-6, AIR_TRANCE_LUM[i]);
      if (q > 1.005 && q > (hard[role] || 0)) hard[role] = q;
    });
    const sumOver = y > yt * 0.995;
    if (!sumOver && !Object.keys(hard).length) break;
    for (const r of PALETTE_ROLES) {
      let s = (hard[r] ? Math.pow(1 / hard[r], 0.8) : 1) * (sumOver && over[r] ? Math.pow(1 / over[r], 0.35) : 1);
      // never below ROLE_FLOOR of the role as it was made: a site that keeps its light whatever its role does (a pale
      // tint the recipe holds near white) must not take the role's colour away with it
      s = Math.max(s, ROLE_FLOOR / taken[r]);
      if (s < 0.999) { taken[r] *= s; lin[r].r *= s; lin[r].g *= s; lin[r].b *= s; }
    }
  }
  return Object.freeze(pal);
}
/** The palette of a wheel entry (by index). Pure. */
export function wheelPalette(i) { const w = WHEEL_LIN[i]; return w ? tonePalette(w.a, w.b) : null; }
