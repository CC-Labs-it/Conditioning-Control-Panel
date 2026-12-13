/* ============================================================================
 * dome/cut/play/targetLook.js - what the round 4 targets look like and how a
 * hit answers (lane TARGETS). Pure numbers and plans: no three.js, no DOM.
 *
 * The owner: "Bubbles with effects (subliminals, spirals (the deep one we are
 * alredy using in the dtrh), fullscreengif image (the glitch bubble from the
 * dtrh), and a flash one that spowns 3 cards". The dome's bubbles already wear
 * the face of the DtRH bubble that does the same thing (dome/air/kinds.js
 * KIND_LOOKS: the shipped sprite, the variant's tint, its glyph). The game's
 * four kinds map onto those rows here, so a game bubble shows what a shot
 * will do before it is shot:
 *   subliminal  the DtRH subliminal (the whisper face, lilac, the heart glyph)
 *   spiral      the DtRH spiral (its face turns slowly, teal, the ring glyph)
 *   glitch      the DtRH BrainDrain, whose wash the glitch is (deep blue, cloud)
 *   flash       the DtRH flash (pale pink, no glyph), and the cards it throws
 *               ride inside it on their carousel (bubbleLook.js)
 *
 * A bubble hit is one short moment, different per kind so the four read apart
 * from four metres (burstPlan): the film breaks into droplets from the hit
 * point, the face flares in the kind's colour, and the light follows the
 * kind: the whisper lets a soft double ring go and slow motes rise, the spiral
 * throws its motes on turning arms, the glitch tears into short sideways
 * streaks, the flash opens a bright star. A perfect hit is gold, a second ring
 * and more of everything. Capped and halved in the low motion setting.
 * ==========================================================================*/

/** The game's bubble kinds (the contract's round 4) to the dome's payload rows in kinds.js. */
export const KIND_ROW = Object.freeze({ subliminal: 'subword', spiral: 'spiral', glitch: 'glitch', flash: 'flash' });
export const KINDS = Object.freeze(['subliminal', 'spiral', 'glitch', 'flash']);

export const TARGET = Object.freeze({
  // Bigger bubbles: they are far targets now (round 3 was 0.27 to 0.31 m at 3.8 to 4.6 m, about 7.5 degrees across).
  // 0.36 to 0.42 m is about 10 degrees across at four metres, as wide as a card's height at half size there.
  bubbleR: Object.freeze([0.36, 0.42]),
  flareS: 0.34,            // a shot bubble's own ghost swells and flares this long (when the play lane stops drawing it)
  flareSwell: 0.15,        // it grows by this much while it goes (pass 24, BUBBLE: was 0.4, a ghost that read as a big ring)
  flareBright: 1.9,        // its film tint is lifted this far in its kind's colour
  flourishS: 0.42,         // a card thrown by a flash bubble flips in and settles over this long
  flourishFrom: 0.6,       // its size as it leaves (a share of the play lane's), overshooting to flourishPeak
  flourishPeak: 1.1,
  flourishNearM: 1.6,      // a card born this near a bubble pop, within flourishWithinS after it, was thrown by it
  flourishWithinS: 0.9,
});

/**
 * What one bubble hit throws, by kind: { motes, rings, gold, bloom, life, pattern }, for a hit on or off the beat at
 * motion share m (1 full, 0.5 low, 0 none). pattern names how the motes move (cardFx.js burst).
 */
export function burstPlan(kind, onBeat, m = 1) {
  const mk = m > 0 ? Math.min(1, m) : 0;
  const k = onBeat ? 1.5 : 1;
  const base = { subliminal: 10, spiral: 14, glitch: 13, flash: 15 }[kind] || 11;   // pass 23 (BUBBLE): fewer motes, the droplets and the ring carry the pop
  return {
    kind: KIND_ROW[kind] ? kind : 'flash',
    motes: Math.min(28, Math.round(base * k * mk)),
    rings: onBeat ? 2 : 1,
    gold: !!onBeat,
    bloom: Math.min(1, (kind === 'flash' ? 0.9 : 0.8) * (onBeat ? 1.15 : 1)),   // pass 23: never past the bubble's own size
    life: kind === 'subliminal' ? 1.1 : kind === 'glitch' ? 0.32 : 0.6,
    pattern: kind === 'spiral' ? 'arms' : kind === 'glitch' ? 'streaks' : kind === 'subliminal' ? 'rise' : 'star',
  };
}

/** A shot bubble's ghost at u (0..1 over TARGET.flareS): { scale, alpha, bright }. Swells, flares, fades. */
export function flareLook(u, m = 1, out = { scale: 1, alpha: 1, bright: 1 }) {
  const x = u < 0 ? 0 : u > 1 ? 1 : u;
  const mk = Math.min(1, Math.max(0, m));
  out.scale = 1 + TARGET.flareSwell * mk * (1 - (1 - x) * (1 - x));
  out.alpha = (1 - x) * (1 - x);
  out.bright = 1 + (TARGET.flareBright - 1) * (1 - x);
  return out;
}

/**
 * A card thrown by a flash bubble, at age s since it was born: { scale (a share of the play lane's), flip (radians
 * about its up, a whole turn closing to 0) }. The card is whole and shootable from its first frame: it starts at
 * TARGET.flourishFrom of its size, never at nothing.
 */
export function flourishLook(age, m = 1, out = { scale: 1, flip: 0 }) {
  const mk = Math.min(1, Math.max(0, m));
  const u = age <= 0 ? 0 : age >= TARGET.flourishS ? 1 : age / TARGET.flourishS;
  // up to the peak by 60 percent of the way, then settling to 1
  const up = Math.min(1, u / 0.6), down = u <= 0.6 ? 0 : (u - 0.6) / 0.4;
  const eUp = 1 - (1 - up) * (1 - up), eDown = down * down * (3 - 2 * down);
  const peak = 1 + (TARGET.flourishPeak - 1) * mk;
  const from = 1 - (1 - TARGET.flourishFrom) * mk;
  out.scale = u >= 1 ? 1 : from + (peak - from) * eUp - (peak - 1) * eDown;
  // one whole turn about its up, fast then settling, so it shows its picture in its first frame and its last; none in
  // the low motion setting (a part turn there would start it edge on, hard to see and to shoot)
  const e = 1 - (1 - u) * (1 - u) * (1 - u);
  out.flip = mk >= 0.75 ? Math.PI * 2 * (1 - e) : 0;
  return out;
}
