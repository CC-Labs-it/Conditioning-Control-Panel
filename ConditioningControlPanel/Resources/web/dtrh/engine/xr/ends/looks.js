/* ============================================================================
 * engine/xr/ends/looks.js - the look, the comfort caps and the placements of
 * the run's ends in the headset (game/xrEnds.js): the Surfacing wash, the
 * recap card with its payout and plan row, the edge bloom, the in-tube draft's
 * caption and buttons, and the DOM draft table's fallback.
 *
 * Every colour, radius and text size is copied from the rule that draws it on
 * the flat page (styles.css, feel-hub.css, game/momentFeel.js) and names it.
 * Text sizes are degrees of view: the kit maps one CSS rem to its body step
 * (1.4 degrees, engine/xr/ui/theme.js), so a rule's rem size times 1.4 gives
 * its degrees, and nothing goes under the kit's 1.1 degree floor.
 *
 * Nothing here imports three or the kit.
 * ==========================================================================*/

/** CSS rem to degrees of view (the kit's body step is 1 rem = 1.4 degrees). */
export const remDeg = (rem) => Math.max(1.1, Math.round(rem * 1.4 * 100) / 100);

export const RECAP = Object.freeze({
  widthCss: 460,                         // .cf-recap-card max-width min(520px, 88vw), a touch narrower in the world
  padXCss: 40, padYCss: 28,              // .cf-recap-card padding 28px 40px
  radiusCss: 16,                         // .cf-recap-card border-radius
  bg: 'rgba(24, 8, 24, 0.92)',           // .cf-recap-card background
  ring: 'rgba(255, 105, 180, 0.35)',     // .cf-recap-card border
  text: '#ffdef0',                       // .cf-recap-card color
  titleDeg: remDeg(1.5),                 // .cf-recap-card h2 1.5rem
  titleGapCss: 12,
  scoreDeg: remDeg(1.9),                 // .cf-recap-score 1.9rem, weight 800
  bodyDeg: remDeg(0.95),                 // .cf-recap-card p 0.95rem, opacity 0.9
  rowGapCss: 5,                          // p margin 5px 0
  page: '#ffd7ec',                       // .cf-recap-page
  mirrorRule: 'rgba(255, 138, 194, 0.35)',   // .cf-recap-mirror border-top
  mirrorText: '#cfc7ea',                 // .cf-recap-mirror p
  mirrorDeg: remDeg(0.8),
  mirrorHead: '#ff8ac2',                 // .cf-recap-mirror-h, letter-spacing 0.2em
  mirrorHeadDeg: remDeg(0.72),
  chipDeg: remDeg(0.68),                 // .cf-recap-mirror-chip
  chip: Object.freeze({ bg: 'rgba(184, 184, 208, 0.12)', ring: 'rgba(184, 184, 208, 0.35)', color: '#d9d4f2' }),
  chipCurse: Object.freeze({ bg: 'rgba(255, 90, 90, 0.14)', ring: 'rgba(255, 110, 110, 0.5)', color: '#ffb9b9' }),
  chipToy: Object.freeze({ bg: 'rgba(102, 224, 208, 0.12)', ring: 'rgba(102, 224, 208, 0.45)', color: '#bdf3ec' }),
  payout: '#ffe9a0',                     // .cf-recap-payout color
  payoutRule: 'rgba(255, 105, 180, 0.25)',   // .cf-recap-payout borders
  payoutRows: 4,                         // xp, emotes, rank up, personal best: the most showPayout writes
  rankup: '#ffd700',                     // .cf-recap-rankup, weight 800, letter-spacing 0.1em
  buttonWCss: 150, buttonGapCss: 12, buttonsTopCss: 16,   // .cf-recap-btns
  planRule: 'rgba(255, 105, 180, 0.15)', // .cf-recap-plan border-top
  planLineDeg: remDeg(0.86),             // .cf-recap-plan-line, opacity 0.75
  planPriceDeg: remDeg(0.78),            // .cf-recap-plan-price, opacity 0.6
  ghost: Object.freeze({ ring: 'rgba(255, 105, 180, 0.4)', color: '#e8d8ee' }),   // .sf-btn-ghost
  planFadeMs: 1400,                      // .cf-recap-plan transition 1.4 s
  inMs: 420, outMs: 320,                 // the card's own fade in the world (the DOM card is under the wash)
});

/** The words a headset shows in place of a link it cannot open (the inventory's row 47 rule). */
export const DESKTOP_ONLY = 'on your desktop';

export const CHROME = Object.freeze({
  widthCss: 480,                         // .cf-boonpick-cap max-width min(680px, 86vw), narrowed to about 39 degrees
  capBg: 'rgba(12, 8, 20, 0.66)',        // .cf-boonpick-cap
  capRing: 'rgba(255, 255, 255, 0.1)',
  capColor: '#efe7ff',
  capDeg: remDeg(1.2),                   // .cf-boonpick-cap 1.2rem, line-height 1.4
  // preview bug 11 (ccp-bugs #1878): "name · rarity — description" takes up to five lines here (measured on every
  // draft card), so six, never cut; the sheet grows upward and its place below (PLACE.chrome) keeps the buttons put
  capLines: 6,
  capRadiusCss: 12,
  buttonWCss: 190, buttonGapCss: 12,     // .cf-boonpick-btns gap 12px
  fadeMs: 250,                           // feel-hub.css .cf-boonpick-reroll / -resist transition 0.25 s
  pollMs: 66,                            // how often the DOM chrome is read (about 15 times a second)
});

export const TABLE = Object.freeze({
  widthCss: 480,                         // the DOM deals the cards side by side; here they stack, about 39 degrees wide
  titleDeg: remDeg(1.3),                // .cf-draft-card h2 1.3rem, letter-spacing 0.12em, pink glow
  titleGlow: 'rgba(255, 105, 180, 0.7)',
  text: '#ffdef0',                       // .cf-draft-card
  bg: 'rgba(9, 4, 15, 0.95)',            // a quiet card behind the table (the DOM dims the whole view instead)
  ring: 'rgba(255, 105, 180, 0.35)',
  artCss: 72,                            // .cf-boon-art, a square here
  nameDeg: remDeg(0.98), descDeg: remDeg(0.76), flavorDeg: remDeg(0.7), tagDeg: remDeg(0.62),
  descLines: 5,                          // preview bug 11: a boon description takes up to four lines here (was cut at two)
  boon: Object.freeze({ bg: 'rgba(14, 24, 14, 0.88)', ring: 'rgba(156, 232, 160, 0.45)', color: '#e8ffe9' }),   // .cf-boon
  rings: Object.freeze({ uncommon: 'rgba(120, 200, 255, 0.5)', rare: 'rgba(216, 160, 255, 0.6)', duo: 'rgba(255, 215, 0, 0.7)' }),
  sin: Object.freeze({ bg: 'rgba(34, 8, 12, 0.9)', ring: 'rgba(255, 110, 110, 0.65)', color: '#ffe2e2' }),   // .cf-boon--sin
  radiusCss: 14,
  autoDeg: remDeg(0.78),                 // .cf-draft-auto, opacity 0.65
  inMs: 300, outMs: 300,
});

/**
 * The Surfacing (.cf-surface-wash): radial at 50% 42%, #fff8fc -> #ffeaf5 at 55% -> #ffdcee, a circle out to the
 * far corner (on a 16:9 screen that is 0.6 of the width and 1.06 of the height from the centre).
 * COMFORT CAP: the flat page goes to full white; a headset puts that white on both eyes with nowhere to look
 * away, so the wash stops at peakOpacity 0.72 and its colours are scaled to brightness 0.82 of the CSS white.
 * At the peak the view is about 59 % of the panel's full white (0.72 x 0.82) over 28 % of the darkened scene.
 */
export const SURFACING = Object.freeze({
  peakOpacity: 0.72,
  brightness: 0.82,
  stops: Object.freeze({ a: ['#fff8fc', 1], b: ['#ffeaf5', 1], c: ['#ffdcee', 1], mid: 0.55, centre: [0.5, 0.42], radius: [0.6, 1.06] }),
  minRiseMs: 300,                        // the Gentle Visuals floor under any rise
  cancelOutMs: 400,                      // a torn-down wash eases away instead of vanishing
});

/**
 * The edge bloom (game/momentFeel.js bloom: radial, clear inside BLOOM_CLEAR_PCT, warm amber at the edge at 0.55).
 * Calm in a headset: the peak the DOM would reach is kept, but never past maxPeak, and the rise never under 300 ms.
 */
export const BLOOM = Object.freeze({
  edgeAlpha: 0.55,
  radius: [0.707, 0.707],                // 'ellipse at center' reaches the screen corners
  maxPeak: 0.5,
  minRiseMs: 300,
});

/**
 * Where each sheet sits: in xr.rigLocked, facing the player, low enough to reach with a ray held at rest.
 * The recap and the table hang where the head looked when they opened; the draft chrome sits under the cards
 * the fall parked ahead.
 */
export const PLACE = Object.freeze({
  recap: Object.freeze({ el: -4, distanceM: 1.6 }),
  table: Object.freeze({ el: -4, distanceM: 1.6 }),
  // the sheet is placed by its middle: raised by half of what the caption lines past three add, so the buttons stay
  // at -17 degrees as they were (a line is capDeg x 1.4 degrees)
  chrome: Object.freeze({ az: 0, el: -17 + ((CHROME.capLines - 3) * CHROME.capDeg * 1.4) / 2, distanceM: 1.5 }),
});

/** Draw order: the bloom under the HUD (20), the sheets over it, the wash over the sheets (the DOM wash sits on top),
 *  all under the session's own fade and vignette (998 and up). */
export const ORDER = Object.freeze({ bloom: 11, sheet: 24, wash: 30 });

/** A #rrggbb colour with each channel scaled by k (0..1): the wash's brightness cap. */
export function scaleHex(hex, k) {
  const m = /^#?([0-9a-f]{6})$/i.exec(String(hex || ''));
  if (!m) return '#000000';
  const n = parseInt(m[1], 16);
  const ch = (s) => Math.max(0, Math.min(255, Math.round(((n >> s) & 255) * k))).toString(16).padStart(2, '0');
  return `#${ch(16)}${ch(8)}${ch(0)}`;
}

/** The Surfacing's gradient with the brightness cap applied (washShell setGradient stops). */
export function surfacingStops(k = SURFACING.brightness) {
  const s = SURFACING.stops;
  return { a: [scaleHex(s.a[0], k), s.a[1]], b: [scaleHex(s.b[0], k), s.b[1]], c: [scaleHex(s.c[0], k), s.c[1]],
    mid: s.mid, centre: s.centre, radius: s.radius };
}

/** The edge bloom's gradient: clear inside clearPct, warm amber at the edge (momentFeel.js BLOOM_RGB). */
export function bloomStops(rgb = '255,176,112', clearPct = 58) {
  const hex = '#' + String(rgb).split(',').slice(0, 3).map((v) => Math.max(0, Math.min(255, parseInt(v, 10) || 0)).toString(16).padStart(2, '0')).join('');
  return { a: [hex, 0], b: [hex, 0], c: [hex, BLOOM.edgeAlpha], mid: Math.max(0.01, Math.min(0.99, clearPct / 100)),
    centre: [0.5, 0.5], radius: BLOOM.radius };
}
