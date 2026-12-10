/* ============================================================================
 * engine/xr/ui/theme.js - the one place the headset UI kit takes its sizes
 * and its look from.
 *
 * LEGIBILITY. Every panel is designed for a reader at LEGIBILITY.designDistanceM
 * (1 m). Text sizes are set in degrees of view, not pixels: body text is 1.4
 * degrees tall (the CSS em box), nothing goes under 1.1 degrees, and the canvas
 * behind a panel carries 48 texels per degree, about twice the Quest 3's own
 * pixels per degree at the centre of the lens, so a mipmapped texture stays
 * crisp as the head moves. At 1 m that is PX_PER_M, about 2750 canvas pixels
 * per metre of panel. A panel placed nearer or farther is scaled by
 * scaleForDistance(), which keeps both the angle and the texel density.
 * Change a number here and every panel follows; nothing else in the kit holds
 * a size of its own.
 *
 * LOOK. Colours, fonts and corner shapes are copied from the game's own CSS
 * (styles.css, feel-field.css, feel-hub.css); each token names the rule it
 * comes from. No new look is invented here.
 * ==========================================================================*/

export const LEGIBILITY = Object.freeze({
  designDistanceM: 1.0,
  texelsPerDeg: 48,
  textDeg: Object.freeze({
    small: 1.1,      // labels, hints, statuses (the CSS 0.62 to 0.8rem lines)
    body: 1.4,       // toasts, chips, rows (the CSS 0.82 to 1.05rem lines)
    title: 1.8,      // names, gold total, hearts row (the CSS 1.1 to 1.3rem lines)
    hero: 2.4,       // the emotes number and the multiplier (the CSS 2.1 and 2.6rem heroes)
    banner: 2.8,     // the announcer (.cf-announce 2.1rem, read at a glance mid-fall)
    countdown: 5.0,  // 3 2 1 GO (.cf-countdown-num 7rem)
  }),
  minTextDeg: 1.1,
});

/** Metres one degree of view spans at distance d (metres). */
export function metresPerDeg(d = LEGIBILITY.designDistanceM) {
  return 2 * d * Math.tan(Math.PI / 360);
}

/** Canvas pixels per metre of panel at the design distance. */
export const PX_PER_M = LEGIBILITY.texelsPerDeg / metresPerDeg(LEGIBILITY.designDistanceM);

/** Font size in canvas pixels for a text step name or a size in degrees. */
export function textPx(step) {
  const deg = typeof step === 'number' ? step : (LEGIBILITY.textDeg[step] || LEGIBILITY.textDeg.body);
  return Math.round(Math.max(LEGIBILITY.minTextDeg, deg) * LEGIBILITY.texelsPerDeg);
}

/** Degrees of view a run of canvas pixels covers on a panel at distance d. */
export function degOfPx(px, d = LEGIBILITY.designDistanceM) {
  const metres = (px / PX_PER_M) * scaleForDistance(d);
  return (2 * Math.atan(metres / (2 * d)) * 180) / Math.PI;
}

/** The scale a panel takes at distance d so it keeps its designed angle. */
export function scaleForDistance(d) {
  return d / LEGIBILITY.designDistanceM;
}

/** Panel size in metres (before distance scaling) for a canvas size in pixels. */
export function metresOfPx(px) {
  return px / PX_PER_M;
}

// index.html overrides body to this stack (no Poppins ships offline), so the DOM HUD renders in it.
export const FONT = "'Segoe UI', system-ui, -apple-system, sans-serif";

/** Canvas pixels per CSS pixel, for borders, radii and paddings copied from the CSS. The CSS sizes
 * assume a 16 px rem; a body rem maps to textPx('body'), so one CSS pixel maps to textPx('body') / 16. */
export const CSS_PX = textPx('body') / 16;

export const COLORS = Object.freeze({
  pink: '#ff69b4',                        // :root --pink
  hudText: '#ffdef0',                     // .cf-hud color
  textShadow: 'rgba(0, 0, 0, 0.8)',       // .cf-hud text-shadow
  emote: '#ffe8a6',                       // .cf-emote-val
  emoteGlow: 'rgba(255, 214, 120, 0.75)',
  gold: '#ffd700',                        // .cf-hud-gold
  goldGlow: 'rgba(255, 215, 0, 0.7)',
  goldDelta: '#fff2b0',                   // .cf-gold-delta
  bag: '#ffb3dd',                         // .cf-hud-bag
  bagGlow: 'rgba(255, 140, 200, 0.7)',
  bagDelta: '#ffd7ec',                    // .cf-bag-delta
  streak: '#ffcf7a',                      // .cf-mult-streak
  shields: '#ff9db8',                     // .cf-hud-shields
  clockWatch: '#ffd9ec',                  // .cf-hud-clock.has-watch .cf-hud-clock-time
  rippleReady: '#9deaff',                 // .cf-hud-ripple.is-ready
  weatherText: '#ffd3ea',                 // .cf-hud-weather
  weatherBg: 'rgba(255, 105, 180, 0.14)',
  weatherRing: 'rgba(255, 154, 214, 0.35)',
  biomeName: '#daffe0',                   // .cf-biome-name
  biomeFx: '#bfeecb',                     // .cf-biome-fx
  biomeHint: '#cfe0d2',                   // .cf-biome-hint
  biomeBg: 'rgba(156, 232, 160, 0.12)',   // .cf-hud-biome
  biomeRing: 'rgba(156, 232, 160, 0.4)',
  toast: 'rgba(255, 222, 240, 0.92)',     // .cf-toast
  wakeBg: 'rgba(40, 14, 34, 0.55)',       // .cf-wake
  wakeRing: 'rgba(255, 190, 225, 0.55)',
  wakeText: '#ffe6f3',
  toyBg: 'rgba(20, 8, 20, 0.72)',         // .cf-toy
  toyRing: 'rgba(255, 105, 180, 0.3)',
  toyText: 'rgba(255, 222, 240, 0.55)',
  toyReadyText: '#ffdef0',                // .cf-toy.is-ready
  toyReadyRing: 'rgba(255, 105, 180, 0.65)',
  toyActiveText: '#ffe9a0',               // .cf-toy.is-active
  toyActiveRing: '#ffd700',
  barTrack: 'rgba(255, 255, 255, 0.12)',  // .cf-focus-bar / .cf-heat-bar
  barRing: 'rgba(255, 255, 255, 0.15)',
  focusFill: ['#7ae0ff', '#b0f0ff'],      // .cf-focus-fill
  focusLowFill: ['#ff5468', '#ff8a5e'],   // .cf-hud-focus.is-low .cf-focus-fill
  heatFill: ['#ff9a3d', '#ff5a28'],       // .cf-heat-fill
  pickRing: 'rgba(156, 232, 160, 0.6)',   // .cf-pick
  pickBg: 'rgba(20, 30, 20, 0.55)',
  pickSinRing: 'rgba(255, 138, 138, 0.65)', // .cf-pick--sin
  pickSinBg: 'rgba(40, 12, 16, 0.6)',
  pickToyRing: 'rgba(102, 224, 208, 0.6)',  // .cf-pick--toy
  pickToyBg: 'rgba(14, 34, 32, 0.55)',
  btnBg: 'rgba(30, 16, 40, 0.9)',         // .sf-btn
  btnRing: 'rgba(255, 105, 180, 0.55)',
  btnHoverBg: 'rgba(50, 22, 62, 0.95)',   // .sf-btn:hover
  btnText: '#fff',
  btnPrimary: ['#d6479c', '#8e50c9'],     // .sf-btn-primary
  btnPrimaryRing: 'rgba(255, 255, 255, 0.35)',
  cardBg: 'rgba(9, 4, 15, 0.95)',         // .cf-tip (the darkest card the HUD draws)
  cardRing: 'rgba(255, 105, 180, 0.65)',
  plateBg: 'rgba(40, 14, 34, 0.55)',       // a quiet plate behind floating HUD text (the .cf-wake chip's own fill)
  countdown: '#ffdef0',                   // .cf-countdown-num
  countdownGlow: 'rgba(255, 105, 180, 0.9)',
  countdownGo: '#ff69b4',                 // .cf-countdown-num.is-go
});

/** Multiplier fire tiers (.cf-mult-badge.tier-0..4: --fire1 text, --fire2 glow, --glow radius in CSS px). */
export const MULT_TIERS = Object.freeze([
  { color: '#ffb3dd', glow: 'rgba(255, 105, 180, 0)', blur: 0 },
  { color: '#ffcf7a', glow: 'rgba(255, 190, 90, 0.55)', blur: 10 },
  { color: '#ffab4a', glow: 'rgba(255, 150, 60, 0.65)', blur: 16 },
  { color: '#ff7a3d', glow: 'rgba(255, 100, 40, 0.75)', blur: 24 },
  { color: '#fff3e6', glow: 'rgba(255, 80, 200, 0.9)', blur: 32 },
]);

/** Announcer kinds (.cf-announce and .cf-announce--<kind>): text colour + glow. */
export const ANNOUNCE_KINDS = Object.freeze({
  default: { color: '#ffe9f4', glow: 'rgba(255, 105, 180, 0.85)' },
  streak: { color: '#ffe082', glow: 'rgba(255, 200, 60, 0.9)' },
  powerup: { color: '#ffd700', glow: 'rgba(255, 215, 0, 0.9)' },
  freeze: { color: '#bfe9ff', glow: 'rgba(150, 210, 255, 0.95)' },
  bad: { color: '#ff5468', glow: 'rgba(255, 60, 90, 0.95)' },
  depth: { color: '#d9b3ff', glow: 'rgba(180, 120, 255, 0.9)' },
});

/** Corner radii in CSS pixels, copied from the rules that draw each shape. */
export const RADII = Object.freeze({
  card: 12,     // .cf-tip, .cf-toy
  chip: 10,     // .cf-hud-weather, .cf-hud-biome, .cf-pick
  pill: 999,    // .sf-btn, .cf-wake (fully round ends)
  bar: 5,       // .cf-focus-bar
  thinBar: 3,   // .cf-heat-bar
  art: 8,       // .cf-biome-art
});
