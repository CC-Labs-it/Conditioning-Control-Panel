/* ============================================================================
 * dome/cut/play/barred.js - pass 25 (lane TARGETS): the barred card's rules
 * and the way a bar leaves. Pure: no three.js, no DOM (the node tests import
 * it bare). cards.js draws with these numbers, play/index.js plays by them.
 *
 * The owner: "Cards with 3d black bars on top with the triggers written on
 * them that cover some cards - we shoot those 3 times (takes 3 hits, laser is
 * efficient here and shoots them rapidly) each hit makes one of the black
 * bars visibly jump off, and disappear (take inspo on how we make the bricks
 * hit in the breakthrough disappear)".
 *
 * Three black slabs lie across the picture, one trigger word on each. A bar
 * is the deck's own card body collapsed onto a strip (cards.js, one more
 * instance of the one draw), standing proud of the card. A hit knocks ONE bar
 * off, the bar the shot met (else the nearest one left).
 *
 * How a bar leaves is Breakout's brick (backroom/stations/breakout/game.js
 * popOut and render-fx.js createDebris): a kick off the wall along the hit, a
 * small hop up, then weight pulls it down while it tumbles at 5 to 10 radians
 * a second, and it is gone in about half a second, fading over the last part.
 * Here the wall is the card: the bar pops off TOWARD the player and to one
 * side, tumbles about the card's facing and about its own long axis, shrinks
 * and burns out, with a small burst where it sat.
 * ==========================================================================*/

import { BARRED } from '../core/variants.js';

/** The look: three bars in face units (y from -1 at the card's foot to 1 at its top), their size over the card's. */
export const BARS = Object.freeze({
  n: BARRED.hits,
  // each bar's band of the card's face, top bar first: together they cover most of the picture, a strip of it between
  bands: Object.freeze([Object.freeze([0.36, 0.9]), Object.freeze([-0.27, 0.27]), Object.freeze([-0.9, -0.36])]),
  over: 1.07,          // a bar is this much wider than the card (it overhangs both edges like a strap)
  proud: 0.62,         // the share of the card's thickness a bar stands in front of the card's face
  lifeS: 0.5,          // a knocked bar is gone inside this long
  kickM: 1.5,          // its speed off the card toward the player, metres a second at full card size
  sideM: 1.15,         // its speed to the side
  hopM: 0.75,          // its hop up
  gravM: 4.6,          // the weight that takes it down, metres a second squared
  dragK: 2.2,          // the air slows it
  rollMin: 5, rollMax: 10,   // radians a second about the card's facing (Breakout's 5 to 10)
  flipMin: 4, flipMax: 9,    // and about its own long axis
  holdS: 0.045,        // it swells where it sat for this long before it flies (the pop)
  swell: 1.14,         // by this much
  shrinkFrom: 0.5,     // from this share of its life it shrinks
  fadeFrom: 0.62,      // from this share of its life it burns away
  flashS: 0.09,        // the hit's flash on the bar
  words: 12,           // the word atlas holds this many words (2 columns by 6 rows of 128 by 42 px, on a 256 px sheet)
  atlas: 256, cols: 2, rows: 6,
});

/** The Laser on a barred card: while the beam rests on it the beam takes a bar this often. */
export const BARRED_LASER = Object.freeze({ everyS: 0.12 });

/** The words a bar shows when the level has no triggers of its own (the words lane's own tone, short and plain). */
export const BAR_WORDS = Object.freeze(['OBEY', 'DROP', 'DEEPER', 'SINK', 'BLANK', 'GOOD', 'YES', 'GIVE IN', 'MELT', 'FOCUS', 'EMPTY', 'SLEEP']);

/** Every bar still on: bit i is bar i (0 the top one). */
export const FULL_MASK = (1 << BARS.n) - 1;

export function barsLeft(mask) { let n = 0; for (let i = 0; i < BARS.n; i++) if (mask & (1 << i)) n++; return n; }

/** The middle of bar i in face units. */
export function barMid(i) { const b = BARS.bands[i]; return (b[0] + b[1]) / 2; }

/** The bar a hit at face height y takes: the one whose band holds y if that bar is still on, else the nearest one left; -1 when none is. */
export function barAt(y, mask) {
  let best = -1, bd = Infinity;
  for (let i = 0; i < BARS.n; i++) {
    if (!(mask & (1 << i))) continue;
    const d = Math.abs((Number(y) || 0) - barMid(i));
    if (d < bd) { bd = d; best = i; }
  }
  return best;
}

/** The bar the Laser takes next: the top one left (it clears a card from the top down); -1 when none is. */
export function topBar(mask) { for (let i = 0; i < BARS.n; i++) if (mask & (1 << i)) return i; return -1; }

/**
 * The words on a card's three bars as rows of the atlas, packed (row0 + row1 * 16 + row2 * 256): three different
 * words when the atlas has three, walking the list so neighbouring cards differ. n is the atlas's word count.
 */
export function barRows(seq, n) {
  const k = Math.max(1, Math.min(BARS.words, n | 0));
  const a = ((seq | 0) * 3) % k, b = (a + 1) % k, c = (a + 2) % k;
  return a + b * 16 + c * 256;
}
export function rowOf(rows, i) { return (rows >> (4 * i)) & 15; }

/**
 * The words for the atlas: the level's own triggers first (upper case, each once, at most 14 letters so a bar can
 * hold it), filled up from BAR_WORDS. Always at least three, at most BARS.words.
 */
export function barWords(list) {
  const out = [];
  const add = (t) => {
    const s = String(t == null ? '' : t).replace(/\s+/g, ' ').trim().toUpperCase();
    if (!s || s.length > 14 || out.includes(s) || out.length >= BARS.words) return;
    out.push(s);
  };
  if (Array.isArray(list)) for (const w of list) add(w && typeof w === 'object' ? w.text : w);
  if (out.length < 6) for (const w of BAR_WORDS) { if (out.length >= 6) break; add(w); }
  return out;
}

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);

/**
 * A knocked bar `age` seconds after its hit. side is -1 (it leaves to the left) or 1, seed 0..1 varies the tumble, s
 * is the card's scale (a far card's bar flies a shorter way), m the motion level (0 low: no tumble, a short hop).
 * out: dx (to the card's right), dy (up), dz (toward the player), in metres; roll (about the facing) and flip (about
 * its long axis), radians; scale (times its own); fade 1..0 (the deck's burn); flash 1..0; done.
 */
export function barFlight(age, side, seed, s = 1, m = 1, out = { dx: 0, dy: 0, dz: 0, roll: 0, flip: 0, scale: 1, fade: 1, flash: 0, done: false }) {
  const a = Math.max(0, Number(age) || 0);
  const u = a / BARS.lifeS;
  out.done = u >= 1;
  const t = Math.max(0, a - BARS.holdS);   // it flies from the end of the pop
  const k = Math.max(0.35, Number(s) || 1) * (0.45 + 0.55 * clamp01(m));
  const sd = side < 0 ? -1 : 1;
  const q = clamp01(Number(seed) || 0);
  // speed eased by the air: distance = v / drag * (1 - e^(-drag t))
  const reach = (1 - Math.exp(-BARS.dragK * t)) / BARS.dragK;
  out.dx = sd * BARS.sideM * (0.75 + 0.5 * q) * k * reach;
  out.dz = BARS.kickM * (0.85 + 0.3 * (1 - q)) * k * reach;
  out.dy = (BARS.hopM * (0.8 + 0.4 * q) * t - 0.5 * BARS.gravM * t * t) * k;
  const mm = clamp01(m);
  out.roll = -sd * (BARS.rollMin + (BARS.rollMax - BARS.rollMin) * q) * t * mm;
  out.flip = (BARS.flipMin + (BARS.flipMax - BARS.flipMin) * (1 - q)) * t * mm;
  // the pop: it swells where it sat, then keeps its size, then shrinks to a third
  const pop = a < BARS.holdS ? 1 + (BARS.swell - 1) * (a / BARS.holdS) : BARS.swell - (BARS.swell - 1) * clamp01((a - BARS.holdS) / 0.08);
  const sh = clamp01((u - BARS.shrinkFrom) / (1 - BARS.shrinkFrom));
  out.scale = pop * (1 - 0.68 * sh * sh);
  out.fade = 1 - clamp01((u - BARS.fadeFrom) / (1 - BARS.fadeFrom));
  out.flash = Math.max(0, 1 - a / BARS.flashS);
  return out;
}
