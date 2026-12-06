/* ============================================================================
 * engine/xr/voice/look.js - where the headset's narration panels sit, how long
 * they fade, and the colours they wear, in one place (game/xrVoice.js reads it).
 *
 * Places are degrees round the parent's origin (az + right, el + up) and a
 * distance in metres; the kit's placeAt keeps each panel's designed angle at
 * any distance (engine/xr/ui/theme.js LEGIBILITY). Head-locked panels sit in
 * xr.headLocked at 1 m, low and out of the centre of view, clear of the run
 * HUD's own panels (game/xrHud.js HUD_LAYOUT). The cards that hold the run
 * sit in xr.rigLocked at 1.6 m, ahead of the player and in front of the bubble
 * shell (2.2 m, engine/xr/field/shell.js).
 *
 * Colours are copied from the CSS that draws each DOM surface (cheshireVn.js,
 * lessonCard.js, vnPortrait.js, styles.css); each token names its rule. No new
 * look is invented here.
 * ==========================================================================*/

export const VOICE_LAYOUT = Object.freeze({
  // the corner line (cheshireVn say): head-locked, low and to the left, under the
  // HUD's stats column and left of its centre chip; never across the line of sight
  say: { az: -11, el: -36, distanceM: 1.0 },
  // the cards that hold the run: a figure beside a text card, ahead of the player
  storyFigure: { az: -14.5, el: -3, distanceM: 1.6 },
  story: { az: 6.5, el: -3, distanceM: 1.6 },
  lesson: { az: 0, el: -3, distanceM: 1.6 },
  pause: { az: 0, el: -3, distanceM: 1.6 },
  // the skip-video button: head-locked, low centre, above the HUD's toy-wake chip
  skip: { az: 0, el: -18, distanceM: 1.0 },
  // the "Ready? :3 GO!" beat: head-locked, above the line of sight, where the HUD
  // draws 3 2 1 GO (the two never show at once: one opens a run, one follows a draft)
  ready: { az: 0, el: 9, distanceM: 1.0 },
});

/**
 * Wave 10 (lane X): where the cards that stand ahead go while the Warren (the headset's main menu, game/xrWarren.js)
 * is up, so the Cheshire's welcome and a hub lesson sit clear of the menu instead of over the top of its FALL IN
 * sheet. The menu holds the middle (engine/xr/warren/look.js WARREN_LAYOUT and game/xrWarren.js MENU_LAYOUT, in
 * degrees round the rig origin; a panel is its canvas px / 48 degrees wide): the FALL IN sheet az -17.5 to 17.5 below
 * el -13, the dock az -36.5 to -21.5 below el -13, the niche card az -18.75 to 18.75 from el 20 down, the marquee over
 * el 16, the rank and wallet chips az 13.5 to 36.5 at el 14 to 16. The right of that, under the chips, is open: the
 * text card (26 degrees wide) stands from az 22 to 48 and her figure (11.7 degrees) just right of it, both under el 8.
 * Moving between the two places eases over VOICE_HUB.moveMs (never a snap while a card shows).
 */
export const VOICE_HUB_LAYOUT = Object.freeze({
  storyFigure: { az: 54.5, el: -3, distanceM: 1.6 },
  story: { az: 35, el: -3, distanceM: 1.6 },
  lesson: { az: 35, el: -3, distanceM: 1.6 },
});
export const VOICE_HUB = Object.freeze({
  moveMs: 700,                 // the ease between the run's place and the menu's (comfort floor 300 ms)
  leftovers: Object.freeze(['lesson']),   // run cards a return to the menu clears (the "discovered" explainer)
  retryMs: 2000,               // how long a refused clear keeps asking the card's own verb (its 300 ms arm guard)
});

/**
 * The trigger catch-all is a sphere round the rig origin this far inside the
 * bubble shell (engine/xr/field/shell.js SHELL.radiusM, 2.2 m): every ray from
 * the player meets it after the cards (1.6 m) and the HUD (1 m) and before the
 * shell, so while a line holds the run it takes the press the shell would get. */
export const CATCH_INSET_M = 0.15;

/** Fade spans in ms, copied from each DOM surface's opacity transition (in, out). */
export const VOICE_FADES = Object.freeze({
  say: [700, 700],        // .chc-root transition .7s
  scene: [900, 900],      // .chs-root transition .9s
  overlay: [760, 760],    // .cho-root transition .76s
  vn: [450, 450],         // .vn-root transition .45s
  lesson: [380, 380],     // .lc-root transition .38s
  pause: [250, 250],      // the DOM card shows at once; the headset fades it so nothing snaps
  skip: [250, 250],
  ready: [200, 200],      // a calm stand-in for the beat breath (xrHud countBeatInMs)
  figure: [300, 300],     // a pose change: out, swap, in (.chs-fig transition .6s, split)
});

/** Which held surface is on top when two are up: the DOM's z-index order (lesson 42, scene 41, card 40, vn 40, pause 20). */
export const HOLD_ORDER = Object.freeze(['lesson', 'scene', 'overlay', 'vn', 'pause']);

/** The headset's own words where the page says "click": a trigger press does what the click does. */
export const VOICE_HINTS = Object.freeze({
  scene: 'trigger to continue ▸',
  overlay: 'trigger to continue ▸',
  lesson: 'trigger to continue ▸',
  vn: 'trigger to skip ▸',
});

const ACCENT_A = '255,64,200';   // cheshireVn.js ACCENT_A (her magenta)
const ACCENT_B = '64,224,255';   // cheshireVn.js ACCENT_B (her cyan)

export const VOICE_COLORS = Object.freeze({
  accentA: ACCENT_A,
  accentB: ACCENT_B,
  name: `rgb(${ACCENT_A})`,                       // .chs-name / .chc-name / .cho-name
  nameGlow: `rgba(${ACCENT_A}, 0.75)`,
  text: '#fdf1ff',                                // .chs-text / .chc-text / .cho-text / .vn-text
  textGlow: `rgba(${ACCENT_A}, 0.3)`,
  sub: '#d9c9e8',                                 // .cho-sub
  hint: 'rgba(255, 255, 255, 0.42)',              // .cho-hint / .lc-hint
  skip: 'rgba(255, 255, 255, 0.5)',               // .chs-skip / .vn-skip
  sceneBg: 'rgba(12, 4, 20, 0.93)',               // .chs-bubble
  sayBg: 'rgba(12, 4, 20, 0.88)',                 // .chc-bubble
  sayRing: `rgba(${ACCENT_A}, 0.9)`,
  overlayBg: 'rgba(12, 4, 20, 0.94)',             // .cho-card
  vnBg: 'rgba(9, 4, 15, 0.93)',                   // .vn-bubble
  ring: `rgb(${ACCENT_A})`,
  propBg: 'rgba(12, 4, 20, 0.94)',                // .ch-prop (its radial fill ends in this)
  propRing: `rgba(${ACCENT_B}, 0.75)`,
  lessonBg: 'rgba(9, 4, 15, 0.94)',               // .lc-card
  lessonName: '#fdf1ff',                          // .lc-name
  lessonDesc: '#e8dcf2',                          // .lc-desc
  lessonFlavor: 'rgba(255, 255, 255, 0.62)',      // .lc-flavor
  lessonAccent: '255,105,180',                    // lessonCard.js DEFAULT_ACCENT
  pauseBg: 'rgba(24, 12, 32, 0.92)',              // .sf-results-card
  pauseRing: 'rgba(255, 105, 180, 0.45)',
  pauseSoftRing: 'rgba(255, 138, 194, 0.6)',      // .sf-results-card.sf-pause-soft
  pauseTitle: ['#ff69b4', '#b388ff'],             // .sf-results-card h2 gradient
  pauseSoftTitle: '#ff8ac2',
  pauseText: '#e8d8ee',                           // .sf-results-card p
});

/** Corner radii in CSS px, copied from each rule. */
export const VOICE_RADII = Object.freeze({
  scene: 24,     // .chs-bubble
  say: 16,       // .chc-bubble
  overlay: 22,   // .cho-card
  vn: 24,        // .vn-bubble
  lesson: 22,    // .lc-card
  pause: 22,     // .sf-results-card
  prop: 999,     // .ch-prop (a pill)
});
