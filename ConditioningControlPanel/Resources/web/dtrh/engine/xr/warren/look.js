/* ============================================================================
 * engine/xr/warren/look.js - where the Warren's chrome sits in the headset,
 * how long its fades run, and the look of each piece, copied from the rules
 * in styles.css that draw the DOM chrome (each token names its rule).
 *
 * Sizes stay in the kit's units: text steps from engine/xr/ui/theme.js (or a
 * size in degrees), boxes in canvas pixels at the kit's 48 texels per degree,
 * so a width of 1680 px is 35 degrees of view wherever the panel is placed.
 * Nothing here goes under the kit's 1.1 degree text floor.
 * ==========================================================================*/

/**
 * Where each panel sits in xr.rigLocked (degrees round the rig origin, + az right, + el up, metres out).
 * Interactive sheets sit 1.4 to 1.8 m out and face the player; the setup sheet sits low and centred,
 * where a controller ray held at rest already points, and well under the FALL IN portal straight ahead.
 */
export const WARREN_LAYOUT = Object.freeze({
  marquee: { az: 0, el: 21, distanceM: 1.8 },     // .wr-logo-wrap: top centre, over the stations
  chips: { az: 25, el: 15, distanceM: 1.8 },      // .wr-chips--corner: top right
  sheet: { az: 0, topEl: -13, distanceM: 1.5 },   // .wr-fall + .wr-hub-hint: low centre (top edge pinned, content grows down)
  dock: { az: -30, el: -22, distanceM: 1.5 },     // .wr-dock: low left
  card: { az: 0, el: 7, distanceM: 1.6 },         // .wr-cards: under the marquee, over the portal
  modal: { az: 0, topEl: 20, distanceM: 1.4 },    // .wr-modal: straight ahead (top edge pinned)
});

/** Panel sizes in canvas pixels (48 px = 1 degree at any distance). */
export const WARREN_SIZE = Object.freeze({
  marquee: { w: 760, h: 470, logoW: 680, logoH: 360 },
  chips: { w: 1100, h: 92 },
  sheet: { w: 1680, h: 1300 },
  dock: { w: 1000, h: 110 },
  card: { w: 1250 },
  modal: { w: 1920, maxH: 2208 },
});

/** Frame-clock timings in ms (the CSS transition each one mirrors). */
export const WARREN_TIMING = Object.freeze({
  fadeMs: 300,          // .wr-logo-wrap transition 0.3s: every panel eases in and out over this
  cardMs: 4500,         // nextUnlockCard: each card holds 4.5 s
  cardInMs: 220,        // .wr-unlock transition: opacity 0.22s
  cardOutMs: 300,       // nextUnlockCard: removed 300 ms after is-in drops
  drainMs: 950,         // feel-hub.css --hub-drain-dur (DRAIN_MS in warren.js)
  drainDip: 0.78,       // hubDrain's brightness(0.78) at 28 %, drawn as a calm dip in opacity
  wakeFallbackMs: 1500, // wake up: run the DOM handler even if the session never reports its end
});

export const MONO = "Consolas, 'Courier New', monospace";   // .wr-unlock-ribbon, .wr-howto-step, .wr-intro-verb

/** Looks copied from styles.css. */
export const WARREN_LOOK = Object.freeze({
  // .wr-chip
  chip: { bg: 'rgba(20,14,32,0.75)', ring: 'rgba(232,67,147,0.45)', color: '#ffd6ea', weight: 600 },
  // .wr-logo-sub, .wr-corner-name
  logoSub: { color: '#ffffff', alpha: 0.6 },
  cornerName: { color: '#ffffff', glow: 'rgba(232,67,147,0.85)', letterSpacing: 0.12 },
  logoGlow: 'rgba(232,67,147,0.5)',
  // .wr-fall (its radial wash, drawn as a quiet plate) + .wr-fall-cap + .wr-fall-hint
  fallBg: 'rgba(8,6,18,0.5)',
  fallRadius: 18,
  cap: { color: '#ffffff', glow: 'rgba(232,67,147,0.95)', letterSpacing: 0.22, weight: 800,
    hoverGlow: 'rgba(232,67,147,1)', hoverBg: 'rgba(232,67,147,0.16)', hoverRing: 'rgba(232,67,147,0.55)' },
  dropHint: { color: 'rgba(255,255,255,0.62)', hoverColor: 'rgba(255,255,255,0.92)', glow: 'rgba(232,67,147,0.5)',
    letterSpacing: 0.08, weight: 600 },
  // .wr-seg, .wr-seg.is-on, .wr-seg.is-locked, .wr-seg--roll
  seg: { bg: 'rgba(24,21,46,0.88)', ring: 'rgba(232,67,147,0.4)', color: '#cfd0e8', hoverBg: 'rgba(50,22,62,0.95)',
    hoverRing: '#e84393', weight: 600 },
  segOn: { bg: 'rgba(232,67,147,0.35)', ring: '#e84393', color: '#ffffff' },
  segLockedAlpha: 0.45,
  roll: { ring: 'rgba(193,120,255,0.6)', color: '#e6d4ff', hoverBg: 'rgba(193,120,255,0.22)', hoverRing: '#c178ff' },
  // .wr-dial-input (the Hourglass readout)
  dial: { bg: 'rgba(24,21,46,0.88)', ring: 'rgba(232,67,147,0.4)', color: '#ffd6ea', weight: 800 },
  // .wr-hub-hint
  hint: { color: '#ffffff', alpha: 0.72 },
  // .wr-dock-btn, .wr-dock-btn--dim
  dock: { bg: 'rgba(20,17,38,0.72)', ring: 'rgba(255,255,255,0.22)', color: '#cfd0e8', hoverBg: 'rgba(60,40,90,0.85)',
    hoverRing: 'rgba(232,67,147,0.55)', weight: 600, dimAlpha: 0.6, dimWeight: 500 },
  // .wr-unlock
  unlock: { bg: 'rgba(28,26,54,0.97)', ringAlpha: 0.8, ring: 2, radius: 14, title: '#ffffff', desc: '#d8d8ee',
    flavor: 'rgba(160,160,192,0.85)', contextAlpha: 0.9 },
  // .wr-icon
  icon: { radius: 12, ringAlpha: 0.8, ring: 2.5, bgAlpha: 0.18 },
  // .wr-modal-card
  modal: { bg: '#14122a', ring: '#e84393', ringW: 2, radius: 16 },
  // .wr-howto-*
  howtoStep: { color: '#8a86b8', letterSpacing: 0.1 },
  howtoText: { color: '#c8c8de', bold: '#ffffff' },
  dot: { off: 'rgba(255,255,255,0.3)', on: '#e84393' },
  // .wr-intro-*
  introTitle: { color: '#ffffff', glow: 'rgba(232,67,147,0.85)' },
  introSub: { color: '#ffffff', alpha: 0.65 },
  introText: { color: 'rgba(200,200,222,0.85)', bold: '#ffffff' },
  introBtn: { fill: ['#e84393', '#8b5cf6'], color: '#ffffff', radius: 12, weight: 800 },
});

/** "r,g,b" (the --acc custom property the DOM sets) -> an rgba() string. */
export function rgbaOf(acc, a = 1) {
  const s = String(acc || '232,67,147').trim();
  return `rgba(${s},${a})`;
}
