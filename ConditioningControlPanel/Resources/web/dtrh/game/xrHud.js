/* ============================================================================
 * xrHud.js - the in-run HUD in the headset (VR wave 1).
 *
 * In an immersive WebXR session only the WebGL canvas reaches the headset, so
 * the DOM run HUD (chaosHud.js) is invisible there. This module draws the same
 * readouts on canvas-texture panels (engine/xr/ui) that ride xr.headLocked,
 * low and to the sides of the view, about a metre out, never in its centre.
 * It reads ONE source: the observer seam on the live chaos HUD
 * (hud.observe / hud.snapshot / onChaosHud), so both HUDs show the very calls
 * chaosRun makes; and the 3 2 1 GO comes from the run's own 'dtrh:feel'
 * count events (the countdown lives in overlays.js, not in chaosHud.js).
 *
 * Shown: emotes (eased count-up, the three-face mark), points, the multiplier
 * with its fire-tier colour and streak, resistance hearts and collar saves,
 * FOCUS and LUST bars, LOOP (and the clock when the pocket watch is owned),
 * the ripple charge, the gold and material chips, the biome chip, the weather
 * chip (a button while the Mood Ring offers a reroll), the toy dock, the
 * picks / loadout / habits strip, the announcer with its art, the toasts,
 * the toy-wake chip and the countdown. Not shown: the hover tooltips, and the
 * screen effects (pulse, heat tint, reward flights, embers) - see the
 * inventory, wave 7.
 *
 * Trance rules: everything fades in and out; nothing scales, shakes, flashes
 * or snaps. All timing runs on the session's own frame clock (xr 'frame'),
 * never on window rAF or timers, which a headset browser may throttle.
 *
 * Attach: autoInstall() (loaded by chaosHud.js only when the page is not
 * hosted by the desktop app) waits for xr 'start', mounts on 'start' and
 * unmounts (disposing every texture) on 'end'.
 * ==========================================================================*/

import { EMOTE_STACK, onChaosHud } from './chaosHud.js';
import { headsetWords as hw } from '../engine/xr/ui/words.js';

const ART = 'https://ccp.art/';

/** Where each panel sits round the head, in degrees (az + right, el + up) at distanceM. */
export const HUD_LAYOUT = Object.freeze({
  distanceM: 1.0,
  stats: { az: -22, el: -14 },
  gold: { az: -22, el: -26.5 },
  bag: { az: -22, el: -31 },
  kit: { az: 22, el: -15 },
  toasts: { az: 22, el: -31 },
  wake: { az: 0, el: -25 },
  announce: { az: 0, el: 16 },
  countdown: { az: 0, el: 9 },
});

/*
 * Wave 12 (lane A): where the HUD sits is the player's. A Quest 3S admin found the panels "slightly too far off centre,
 * and difficult to read" and asked for them "a little closer to the middle but set back much deeper"; a Quest 2 admin
 * found them "a little in my face" and wanted them further from the centre. Two headset options, saved on the device
 * and applied live: `huddist` (near, default, far) and `hudspread` (narrow, default, wide). HUD_LAYOUT above stays the
 * design (each panel's direction at spread 1); the spread scales every direction's azimuth by its factor and its
 * elevation by half as much (so the stacked chips keep their gaps), and the distance moves every panel out along its
 * own direction. placeAt keeps each panel's angular size at any distance, so text reads the same size wherever it is.
 * The default is closer in and deeper than wave 11's (az 22 at 1.0 m, which is `near` with a spread a little under
 * `wide`). The panels draw over everything (overlay, no depth test), and the bubble field keeps only DEPTH.hudClearM
 * (1.6 m) clear behind wave 11's keep-out boxes (engine/xr/field/volume.js HUD_KEEP_OUT, fixed angles), so every
 * placement stays at or nearer than 1.5 m and inside those boxes or their 6 degree ramp: a deeper or narrower HUD
 * would sit behind a bubble it draws over, which reads wrong in stereo. Going deeper than that needs the keep-out to
 * follow the placement (the field's code, offered in the lane report).
 */
export const HUD_PLACE = Object.freeze({
  distance: Object.freeze({ near: 1.0, default: 1.3, far: 1.5 }),
  spread: Object.freeze({ narrow: 0.8, default: 0.88, wide: 1.1 }),
  elShare: 0.5,          // the elevation moves by this part of the azimuth's change
  easeS: 0.35,           // a change of either option eases in over about this long (critically damped), never a jump
});
export const HUD_DIST_CHOICES = Object.freeze(Object.keys(HUD_PLACE.distance));
export const HUD_SPREAD_CHOICES = Object.freeze(Object.keys(HUD_PLACE.spread));

/*
 * Lane DESCENT (2026-12-11, tester reports): "the UI should sit in the world, lower, so you look down to read it"
 * (two testers) and "HUD further away" (a Quest 2 on Wolvic). A third headset option, `hudspot`: `head` (the panels
 * ride the head's yaw, as since wave 1; the default) or `world` (the readouts stand still in the cockpit, low ahead
 * and further out, like a desk under the view: the player looks down to read them and up to play). In `world` the
 * panels HUD_WORLD names mount on xr.rigLocked at its places, which sit below the bubble field's lowest edge (the
 * field's plane spans at most 35 degrees under its centre at -10, engine/xr/field/shell.js SHELL), so no bubble is
 * ever behind a world panel and the field's head-yaw keep-out (volume.js HUD_KEEP_OUT) is not needed there. The
 * announcer and the 3 2 1 GO are moments that must be seen, so they stay with the head in both. The distance and
 * spread options shape the `head` placement only.
 */
export const HUD_SPOT_CHOICES = Object.freeze(['head', 'world']);
export const HUD_WORLD = Object.freeze({
  distanceM: 1.8,
  stats: Object.freeze({ az: -20, el: -55 }),
  gold: Object.freeze({ az: -40, el: -51 }),
  bag: Object.freeze({ az: -40, el: -56 }),
  kit: Object.freeze({ az: 20, el: -56 }),
  toasts: Object.freeze({ az: 41, el: -53 }),
  wake: Object.freeze({ az: 0, el: -50 }),
});
/** True when panel `name` stands in the world under this placement. */
export function hudInWorld(name, placement) {
  return !!(placement && placement.spot === 'world' && HUD_WORLD[name] && typeof HUD_WORLD[name] === 'object');
}

/** The numbers of a placement choice: { k (azimuth factor), kEl (elevation factor), distanceM, spot }. Unknown -> default. */
export function hudPlacement({ distance = 'default', spread = 'default', spot = 'head' } = {}) {
  const has = (o, key) => Object.prototype.hasOwnProperty.call(o, key);
  const d = has(HUD_PLACE.distance, distance) ? HUD_PLACE.distance[distance] : HUD_PLACE.distance.default;
  const k = has(HUD_PLACE.spread, spread) ? HUD_PLACE.spread[spread] : HUD_PLACE.spread.default;
  return { k, kEl: 1 + (k - 1) * HUD_PLACE.elShare, distanceM: d, spot: HUD_SPOT_CHOICES.includes(spot) ? spot : 'head' };
}

/** Where one panel sits under a placement: { az, el, distanceM } (round the rig origin for a world panel). */
export function hudPlace(name, placement = hudPlacement()) {
  const base = HUD_LAYOUT[name];
  if (!base) return null;
  if (hudInWorld(name, placement)) return { az: HUD_WORLD[name].az, el: HUD_WORLD[name].el, distanceM: HUD_WORLD.distanceM };
  // the centre column (the wake line, the countdown, the announcer) keeps its height: only the sides spread
  return { az: base.az * placement.k, el: base.az === 0 ? base.el : base.el * placement.kEl, distanceM: placement.distanceM };
}

// DOM timings this HUD mirrors (chaosHud.js, styles.css), in ms
export const TIMING = Object.freeze({
  toastInMs: 250,        // cfToastIn
  toastHoldMs: 4200,     // toast(): is-gone at 4200
  toastFadeMs: 600,      // .cf-toast transition
  chipHoldMs: 2400,      // bumpGold / bumpBag: hold past the last bump
  chipFadeMs: 450,       // .cf-hud-gold transition
  deltaMs: 1100,         // cfGoldDelta
  wakeMs: 2300,          // cfWake
  countBeatInMs: 200,    // a calm stand-in for the beat breath
  countGoMs: 650,        // showCountdown: GO! holds 650
  countIdleMs: 1300,     // a number with no next beat leaves on its own
  announceTailMs: 900,   // announce(): removed at holdMs + 900
});

const DEFUSE_COST = 30;  // chaosHud.js: FOCUS reads low under this
const RIPPLE_COST = 30;
const EMOTE_EASE_PER_S = -Math.log(1 - 0.18) * 60;   // chaosHud's 18 % a frame at 60 fps
const tierOf = (c) => (c >= 100 ? 4 : c >= 50 ? 3 : c >= 25 ? 2 : c >= 15 ? 1 : 0);
const fmtClock = (s) => `${String(Math.floor(s / 60)).padStart(2, '0')}:${String(Math.floor(s % 60)).padStart(2, '0')}`;
const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);

/** Strings the DOM HUD renders, shared so both read alike. */
export function heartsLine(st) {
  if (!st) return '';
  const capacity = Math.max(st.startingShields, st.shields);
  return (capacity > 0 || st.collarSaves > 0)
    ? '♥'.repeat(Math.max(0, st.shields)) + '♡'.repeat(Math.max(0, st.startingShields - st.shields))
      + (st.collarSaves > 0 ? ` \u{1F4FF}×${st.collarSaves}` : '')
    : '';
}
export function toyStatus(t) {
  return t.chargesLeft >= 0
    ? (t.chargesLeft === 0 ? 'spent' : 'waiting')
    : (t.cooldownLeft > 0 ? `${Math.ceil(t.cooldownLeft)}s` : 'awake');
}
/** Panel opacity for an element born at `born` that lives `life` ms with fade in / fade out spans. */
export function lifeAlpha(age, life, inMs, outMs) {
  if (age < 0 || age >= life) return 0;
  if (age < inMs) return clamp01(age / Math.max(1, inMs));
  if (age > life - outMs) return clamp01((life - age) / Math.max(1, outMs));
  return 1;
}

function defaultLoadImage() {
  const cache = new Map();
  return function loadImage(url, onSettle) {
    if (!url) return null;
    let e = cache.get(url);
    if (!e) {
      e = { img: null, ok: null, waiters: [] };
      cache.set(url, e);
      try {
        const img = new Image();
        img.crossOrigin = 'anonymous';   // a response without CORS fails to load instead of tainting the canvas
        img.decoding = 'async';
        img.onload = () => { e.ok = true; for (const f of e.waiters.splice(0)) f(true); };
        img.onerror = () => { e.ok = false; for (const f of e.waiters.splice(0)) f(false); };
        img.src = url;
        e.img = img;
      } catch (err) { e.ok = false; }
    }
    if (onSettle) { if (e.ok == null) e.waiters.push(onSettle); else onSettle(e.ok); }
    return e.ok === false ? null : e.img;
  };
}

/**
 * createXrHud({ THREE, kit, xr, source?, win?, loadImage?, resolveUrl?, createCanvas?, placement? })
 * kit = the engine/xr/ui exports. placement() answers the wanted hudPlacement (wave 12: the player's two options),
 * read every frame and eased to. Returns { mount(parent), unmount(), tick(dt), handle(type, data),
 * setSource(hud), panels, state, mounted, placement() }.
 */
export function createXrHud({ THREE, kit, xr = null, source = null, win = (typeof window !== 'undefined' ? window : null),
  loadImage = defaultLoadImage(), resolveUrl = (u) => u, createCanvas, placement = () => hudPlacement() } = {}) {
  const { createPanel, text, icon, bar, button, list, paint, textPx, CSS_PX, COLORS, MULT_TIERS, ANNOUNCE_KINDS, RADII } = kit;
  const T = (step) => textPx(step);
  const px = (cssPx) => Math.round(cssPx * CSS_PX);
  const PAD = px(6);

  const state = {
    visible: false, hidden: false, st: null, clock: false,
    emoteTarget: 0, emoteShown: 0,
    toys: [], picks: [], habits: [], loadout: [], weather: null, biome: null,
    gold: null, bag: null, toasts: [], wake: null, ann: null, count: null,
  };
  let t = 0;            // ms on the session frame clock
  let panels = null;    // built on mount, disposed on unmount
  let w = null;         // widgets by name
  let parent = null;
  let offSource = null;
  let mounted = false;

  // wave 12: the placement now (eased) and its velocity; a mount lands on the wanted one at once
  const wantPlace = () => { try { return placement() || hudPlacement(); } catch (e) { return hudPlacement(); } };
  const placeNow = { ...wantPlace() };
  const placeVel = { k: 0, kEl: 0, distanceM: 0 };
  function placeAll() {
    if (!panels) return;
    for (const [name, p] of Object.entries(panels)) { const at = hudPlace(name, placeNow); if (at) p.placeAt(at); }
  }
  // lane DESCENT: a world panel hangs on the cockpit (xr.rigLocked), the rest on the head's parent
  function parentFor(name) {
    const world = xr && xr.rigLocked;
    return hudInWorld(name, placeNow) && world ? world : parent;
  }
  function hangAll() {
    if (!panels) return;
    for (const [name, p] of Object.entries(panels)) {
      const into = parentFor(name);
      if (into && p.mesh.parent !== into) { if (p.mesh.parent) p.mesh.parent.remove(p.mesh); into.add(p.mesh); }
    }
  }
  function easePlace(step) {
    const want = wantPlace();
    let moved = false;
    if (want.spot !== placeNow.spot) { placeNow.spot = want.spot; hangAll(); moved = true; }
    const w0 = 1 / Math.max(0.05, HUD_PLACE.easeS) * 2.2;   // rad/s: about nine tenths of the way in easeS
    const e = Math.exp(-w0 * step);
    for (const key of ['k', 'kEl', 'distanceM']) {
      const to = Number(want[key]);
      if (!Number.isFinite(to)) continue;
      const x = placeNow[key], v = placeVel[key];
      if (x === to && v === 0) continue;
      const d = x - to, c = v + w0 * d;
      let nx = to + (d + c * step) * e, nv = (v - w0 * c * step) * e;
      if (Math.abs(nx - to) < 1e-4 && Math.abs(nv) < 1e-3) { nx = to; nv = 0; }
      placeNow[key] = nx; placeVel[key] = nv;
      moved = true;
    }
    if (moved) placeAll();
  }

  const panelOpts = (o) => ({ THREE, createCanvas, ...o });
  const url = (u) => (u ? resolveUrl(u) : u);

  // ---------------- build ----------------
  function build() {
    const P = {};
    const W = {};

    // ---- stats (left): emotes + pts, multiplier + streak, hearts, FOCUS, LUST, LOOP / clock, ripple ----
    const SW = px(182);
    let y = PAD;
    const rowHero = Math.round(T('hero') * 1.2), rowTitle = Math.round(T('title') * 1.25), rowSmall = Math.round(T('small') * 1.35);
    const statsH = PAD * 2 + rowHero * 2 + rowTitle + rowSmall * 4;
    P.stats = createPanel(panelOpts({ name: 'xr-hud-stats', width: SW, height: statsH, background: 'plate', maxHz: 20 }));
    const emoteMarkW = Math.round(T('hero') * 1.35);
    W.emoteMark = P.stats.add(paint({ x: PAD, y, w: emoteMarkW, h: rowHero, key: 'mark', draw: drawEmoteMark }));
    W.emoteNum = P.stats.add(text({ x: PAD + emoteMarkW, y, w: SW * 0.55, h: rowHero, text: '0', size: 'hero', weight: 900,
      color: COLORS.emote, glow: COLORS.emoteGlow, glowBlur: 14 }));
    W.pts = P.stats.add(text({ x: SW * 0.55, y, w: SW * 0.45 - PAD, h: rowHero, text: '0 pts', size: 'small', align: 'right', alpha: 0.62 }));
    y += rowHero;
    W.mult = P.stats.add(text({ x: PAD, y, w: SW * 0.5, h: rowHero, text: '×1.0', size: 'hero', weight: 900,
      color: MULT_TIERS[0].color }));
    W.streak = P.stats.add(text({ x: SW * 0.5, y, w: SW * 0.5 - PAD, h: rowHero, text: '', size: 'small', align: 'right',
      color: COLORS.streak, alpha: 0.9, letterSpacing: 0.22 }));
    y += rowHero;
    W.hearts = P.stats.add(text({ x: PAD, y, w: SW - PAD * 2, h: rowTitle, text: '', size: 'title', color: COLORS.shields }));
    y += rowTitle;
    const labelW = px(44);
    W.focusLabel = P.stats.add(text({ x: PAD, y, w: labelW, h: rowSmall, text: 'FOCUS', size: 'small', alpha: 0.85, letterSpacing: 0.2 }));
    W.focus = P.stats.add(bar({ x: PAD + labelW + px(6), y: y + (rowSmall - px(9)) / 2, w: SW - PAD * 2 - labelW - px(6), h: px(9),
      fill: COLORS.focusFill, radius: RADII.bar }));
    y += rowSmall;
    W.heatLabel = P.stats.add(text({ x: PAD, y, w: labelW, h: rowSmall, text: 'LUST', size: 'small', alpha: 0.85, letterSpacing: 0.2 }));
    W.heat = P.stats.add(bar({ x: PAD + labelW + px(6), y: y + (rowSmall - px(5)) / 2, w: SW - PAD * 2 - labelW - px(6), h: px(5),
      fill: COLORS.heatFill, ring: null, radius: RADII.thinBar }));
    y += rowSmall;
    W.clock = P.stats.add(text({ x: PAD, y, w: SW - PAD * 2, h: rowSmall, text: '', size: 'small', alpha: 0.9 }));
    y += rowSmall;
    W.ripple = P.stats.add(text({ x: PAD, y, w: SW - PAD * 2, h: rowSmall, text: '', size: 'small', alpha: 0.75 }));

    // ---- gold + bag chips (under the stats, each fades on its own) ----
    const chipW = px(130), chipH = Math.round(T('title') * 1.3);
    P.gold = createPanel(panelOpts({ name: 'xr-hud-gold', width: chipW, height: chipH }));
    W.gold = P.gold.add(text({ x: 0, y: 0, w: chipW * 0.72, h: chipH, text: '', size: 'title', weight: 800, color: COLORS.gold,
      glow: COLORS.goldGlow, glowBlur: 12 }));
    W.goldDelta = P.gold.add(text({ x: chipW * 0.72, y: 0, w: chipW * 0.28, h: chipH, text: '', size: 'body', weight: 900,
      color: COLORS.goldDelta }));
    P.bag = createPanel(panelOpts({ name: 'xr-hud-bag', width: chipW, height: chipH }));
    W.bag = P.bag.add(text({ x: 0, y: 0, w: chipW * 0.72, h: chipH, text: '', size: 'title', weight: 800, color: COLORS.bag,
      glow: COLORS.bagGlow, glowBlur: 12 }));
    W.bagDelta = P.bag.add(text({ x: chipW * 0.72, y: 0, w: chipW * 0.28, h: chipH, text: '', size: 'body', weight: 900,
      color: COLORS.bagDelta }));

    // ---- kit (right): biome chip, weather chip, toy dock, picks / loadout / habits strip ----
    const KW = px(182);
    const biomeArt = px(30);
    const biomeH = Math.max(biomeArt + PAD * 2, Math.round(T('body') * 1.3 + T('small') * 2.6) + PAD);
    const weatherH = Math.round(T('small') * 1.7);
    const toyRowH = Math.round(T('body') * 1.5);
    const stripIcon = px(22);
    const kitH = PAD * 2 + biomeH + px(4) + weatherH + px(4) + (toyRowH + px(3)) * 3 + px(4) + stripIcon;
    P.kit = createPanel(panelOpts({ name: 'xr-hud-kit', width: KW, height: kitH }));
    let ky = PAD;
    W.biomePlate = P.kit.add(paint({ x: PAD, y: ky, w: KW - PAD * 2, h: biomeH, visible: false, key: 'plate',
      draw: (ctx, b) => kit.plate(ctx, b.x, b.y, b.w, b.h, { radius: RADII.chip * CSS_PX, fill: COLORS.biomeBg, ring: COLORS.biomeRing }) }));
    W.biomeArt = P.kit.add(icon({ x: PAD * 2, y: ky + (biomeH - biomeArt) / 2, w: biomeArt, h: biomeArt, visible: false,
      size: 'title', radius: RADII.art }));
    const btx = PAD * 2 + biomeArt + px(6), btw = KW - btx - PAD * 2;
    W.biomeName = P.kit.add(text({ x: btx, y: ky + PAD / 2, w: btw, h: Math.round(T('body') * 1.3), visible: false, size: 'body',
      weight: 800, color: COLORS.biomeName, letterSpacing: 0.04 }));
    W.biomeFx = P.kit.add(text({ x: btx, y: ky + PAD / 2 + Math.round(T('body') * 1.3), w: btw, h: Math.round(T('small') * 1.3),
      visible: false, size: 'small', weight: 600, color: COLORS.biomeFx, alpha: 0.82 }));
    W.biomeHint = P.kit.add(text({ x: btx, y: ky + PAD / 2 + Math.round(T('body') * 1.3 + T('small') * 1.3), w: btw,
      h: Math.round(T('small') * 1.3), visible: false, size: 'small', weight: 600, color: COLORS.biomeHint, alpha: 0.95 }));
    ky += biomeH + px(4);
    W.weather = P.kit.add(button({ x: PAD, y: ky, w: KW - PAD * 2, h: weatherH, visible: false, size: 'small', weight: 700,
      bg: COLORS.weatherBg, ring: COLORS.weatherRing, color: COLORS.weatherText, hoverBg: 'rgba(255, 105, 180, 0.3)',
      hoverRing: COLORS.weatherRing, radius: RADII.chip, dimDisabled: false, enabled: false,
      onPress: () => { if (source && source.clickWeather) source.clickWeather(); } }));
    ky += weatherH + px(4);
    W.toys = P.kit.add(list({ x: PAD, y: ky, w: KW - PAD * 2, h: (toyRowH + px(3)) * 3, rowH: toyRowH, gap: 3, size: 'body',
      rowBg: COLORS.toyBg, radius: RADII.card, items: [] }));
    ky += (toyRowH + px(3)) * 3 + px(4);
    W.strip = [];
    const slots = Math.floor((KW - PAD * 2 + px(4)) / (stripIcon + px(4)));
    for (let i = 0; i < slots; i++) {
      W.strip.push(P.kit.add(icon({ x: PAD + i * (stripIcon + px(4)), y: ky, w: stripIcon, h: stripIcon, visible: false,
        size: 'body', radius: RADII.chip })));
    }

    // ---- toasts (right, low): up to four quiet lines, newest at the bottom ----
    const TW = px(200), toastRowH = Math.round(T('body') * 1.35);
    P.toasts = createPanel(panelOpts({ name: 'xr-hud-toasts', width: TW, height: (toastRowH + px(2)) * 4, maxHz: 30 }));
    W.toasts = P.toasts.add(list({ x: 0, y: 0, w: TW, h: (toastRowH + px(2)) * 4, rowH: toastRowH, gap: 2, size: 'body',
      color: COLORS.toast, items: [] }));

    // ---- toy wake chip (low centre) ----
    const wakeW = px(170), wakeH = Math.round(T('body') * 1.7);
    P.wake = createPanel(panelOpts({ name: 'xr-hud-wake', width: wakeW, height: wakeH }));
    W.wake = P.wake.add(text({ x: 0, y: 0, w: wakeW, h: wakeH, text: '', size: 'body', weight: 600, align: 'center',
      color: COLORS.wakeText, bg: COLORS.wakeBg, ring: COLORS.wakeRing, radius: RADII.pill, padX: 14, letterSpacing: 0.04 }));

    // ---- announcer (above the line of sight) ----
    const AW = px(460);   // wide enough for the longest stage name at banner size with its letter spacing (wave 10: it was cut)
    const artBox = px(70);
    const annH = PAD + artBox + Math.round(T('banner') * 1.35) + Math.round(T('body') * 1.3) + Math.round(T('small') * 1.4) + PAD;
    P.announce = createPanel(panelOpts({ name: 'xr-hud-announce', width: AW, height: annH }));
    W.annArt = P.announce.add(icon({ x: (AW - artBox) / 2, y: PAD, w: artBox, h: artBox, visible: false, fit: 'contain', radius: RADII.chip }));
    W.annText = P.announce.add(text({ x: PAD, y: PAD + artBox, w: AW - PAD * 2, h: Math.round(T('banner') * 1.35), text: '',
      size: 'banner', weight: 900, align: 'center', letterSpacing: 0.12 }));
    W.annSub = P.announce.add(text({ x: PAD, y: PAD + artBox + Math.round(T('banner') * 1.35), w: AW - PAD * 2,
      h: Math.round(T('body') * 1.3), text: '', size: 'body', weight: 600, align: 'center', alpha: 0.85, letterSpacing: 0.14 }));
    W.annHint = P.announce.add(text({ x: PAD, y: PAD + artBox + Math.round(T('banner') * 1.35) + Math.round(T('body') * 1.3),
      w: AW - PAD * 2, h: Math.round(T('small') * 1.4), text: '', size: 'small', weight: 500, align: 'center',
      color: '#b9b3c2', alpha: 0.9 }));

    // ---- countdown ----
    const CW = px(170), CH = Math.round(T('countdown') * 1.3);
    P.countdown = createPanel(panelOpts({ name: 'xr-hud-countdown', width: CW, height: CH }));
    W.count = P.countdown.add(text({ x: 0, y: 0, w: CW, h: CH, text: '', size: 'countdown', weight: 900, align: 'center',
      color: COLORS.countdown, glow: COLORS.countdownGlow, glowBlur: 40 }));

    Object.assign(placeNow, wantPlace());   // a fresh mount lands where the player wants it, no ease
    placeVel.k = placeVel.kEl = placeVel.distanceM = 0;
    for (const [name, p] of Object.entries(P)) {
      p.placeAt(hudPlace(name, placeNow));
      p.setOpacity(0);
    }
    return { P, W };
  }

  // the three-face emote mark (chaosHud EMOTE_STACK: glyph, CSS filter tint, x offset in em, tilt)
  function drawEmoteMark(ctx, b) {
    const em = T('hero') * 0.86;
    for (const layer of EMOTE_STACK) {
      ctx.save();
      if ('filter' in ctx) ctx.filter = layer.tint;
      ctx.translate(b.x + b.w / 2 + layer.x * em, b.y + b.h / 2);
      ctx.rotate((layer.r * Math.PI) / 180);
      ctx.font = `400 ${Math.round(em)}px ${kit.FONT}`;
      ctx.textAlign = 'center';
      ctx.textBaseline = 'middle';
      ctx.shadowColor = 'rgba(0, 0, 0, 0.55)';
      ctx.shadowBlur = 2 * CSS_PX;
      ctx.fillText(layer.glyph, 0, 0);
      ctx.restore();
    }
  }

  // ---------------- apply state to widgets ----------------
  function applyStats() {
    if (!w) return;
    const st = state.st;
    if (!st) return;
    w.pts.set({ text: `${Math.floor(st.score || 0).toLocaleString()} pts` });
    const combo = st.combo | 0;
    const tier = MULT_TIERS[tierOf(combo)];
    w.mult.set({ text: `×${Number(st.totalMult || 1).toFixed(1)}`, color: tier.color, glow: tier.blur ? tier.glow : null,
      glowBlur: tier.blur * 0.8 });
    w.streak.set({ text: combo > 1 ? `STREAK ${combo}` : '' });
    w.hearts.set({ text: heartsLine(st) });
    const focus = Number(st.focus) || 0;
    w.focus.set({ value: focus / 100, fill: focus < DEFUSE_COST ? COLORS.focusLowFill : COLORS.focusFill });
    w.heat.set({ value: Number(st.heat) || 0 });
    const loop = `LOOP ${st.waveIndex}/${st.waveCount}`;
    w.clock.set(state.clock
      ? { text: `${fmtClock(st.elapsedSec || 0)} / ${fmtClock(st.runDurationSec || 0)} · ${loop}`, color: COLORS.clockWatch, alpha: 1, weight: 600 }
      : { text: loop, color: COLORS.hudText, alpha: 0.9, weight: 700 });
    const cost = st.rippleCost || RIPPLE_COST;
    const ready = focus >= cost;
    // the DOM line adds the mouse verb ("right-click"); a headset has no right button, so the verb is left off
    w.ripple.set(ready
      ? { text: '\u{1F30A} ripple READY', color: COLORS.rippleReady, alpha: 1 }
      : { text: `\u{1F30A} ${cost} focus`, color: COLORS.hudText, alpha: 0.75 });
  }

  function applyEmotes() {
    if (w) w.emoteNum.set({ text: Math.round(state.emoteShown).toLocaleString() });
  }

  function applyKit() {
    if (!w) return;
    const b = state.biome;
    for (const k of ['biomePlate', 'biomeArt', 'biomeName', 'biomeFx']) w[k].set({ visible: !!b });
    w.biomeHint.set({ visible: !!(b && b.mechHint) });
    if (b) {
      const artUrl = b.id ? url(`${ART}biomes/${b.id}.png`) : null;
      const img = artUrl ? loadImage(artUrl, () => w && w.biomeArt.panel && w.biomeArt.panel.invalidate()) : null;
      w.biomeArt.set({ image: img, glyph: b.glyph || '◈' });
      w.biomeName.set({ text: `${b.glyph || ''} ${b.name || ''}`.trim() });
      w.biomeFx.set({ text: b.tagline || '' });
      w.biomeHint.set({ text: b.mechHint || '' });
    }
    const wx = state.weather;
    w.weather.set({ visible: !!wx, enabled: !!(wx && wx.rerollable),
      label: wx ? `${wx.glyph} ${wx.name}` + (wx.forecast ? ` → ${wx.forecast}` : '') : '' });
    w.toys.set({ items: state.toys.slice(0, 3).map((toy) => {
      const ready = toy.cooldownLeft <= 0 && toy.chargesLeft !== 0;
      const color = toy.effectActive ? COLORS.toyActiveText : ready ? COLORS.toyReadyText : COLORS.toyText;
      const ring = toy.effectActive ? COLORS.toyActiveRing : ready ? COLORS.toyReadyRing : COLORS.toyRing;
      return { key: toy.id, glyph: toy.glyph, text: `${toy.name} · ${toyStatus(toy)}`, color, ring };
    }) });
    const cells = [];
    for (const p of state.picks) {
      cells.push({ image: url(`${ART}boons/${p.id}.png`), glyph: p.glyph || (p.curse ? '☠' : '◈'),
        ring: p.curse ? COLORS.pickSinRing : p.toy ? COLORS.pickToyRing : COLORS.pickRing,
        bg: p.curse ? COLORS.pickSinBg : p.toy ? COLORS.pickToyBg : COLORS.pickBg, alpha: p.spent ? 0.45 : 1 });
    }
    for (const it of state.loadout) {
      cells.push({ image: it.art ? url(it.art) : null, glyph: it.glyph || '◈',
        ring: it.curse ? COLORS.pickSinRing : 'rgba(255, 138, 194, 0.6)', bg: COLORS.toyBg, alpha: 1 });
    }
    for (const h of state.habits) cells.push({ image: null, glyph: h.glyph || '✦', ring: COLORS.pickRing, bg: COLORS.toyBg, alpha: 1 });
    w.strip.forEach((slot, i) => {
      const c = cells[i];
      if (!c) { slot.set({ visible: false }); return; }
      const img = c.image ? loadImage(c.image, () => slot.panel && slot.panel.invalidate()) : null;
      slot.set({ visible: true, image: img, glyph: c.glyph, ring: c.ring, bg: c.bg, alpha: c.alpha });
    });
  }

  function applyAnnounce() {
    if (!w || !state.ann) return;
    const a = state.ann;
    const k = ANNOUNCE_KINDS[a.kind] || ANNOUNCE_KINDS.default;
    w.annText.set({ text: a.text || '', color: k.color, glow: k.glow, glowBlur: 20 });
    const hasArt = !!(a.artUrl || a.artKey);
    w.annSub.set({ text: hasArt && a.subText ? a.subText : '' });
    w.annHint.set({ text: a.hint || '' });
    const banner = a.artKey ? url(`${ART}announce/${a.artKey}.png`) : null;
    const first = a.artUrl ? url(a.artUrl) : banner;
    if (!first) { w.annArt.set({ visible: false, image: null }); return; }
    const settle = (ok) => {
      if (state.ann !== a || !w) return;
      if (!ok && a.artUrl && banner && first !== banner) {
        w.annArt.set({ image: loadImage(banner, (ok2) => { if (state.ann === a && w) w.annArt.panel.invalidate(); if (!ok2 && w) w.annArt.set({ visible: false }); }) });
        return;
      }
      if (!ok) w.annArt.set({ visible: false });
      else if (w.annArt.panel) w.annArt.panel.invalidate();
    };
    w.annArt.set({ visible: true, image: loadImage(first, settle) });
  }

  function applyToasts() {
    if (!w) return;
    w.toasts.set({ items: state.toasts.map((x) => ({ key: x.id, text: x.text,
      alpha: lifeAlpha(t - x.born, TIMING.toastHoldMs + TIMING.toastFadeMs, TIMING.toastInMs, TIMING.toastFadeMs) })) });
  }

  // ---------------- the seam ----------------
  let toastSeq = 0;
  function handle(type, data) {
    switch (type) {
      case 'update':
        state.st = data || null;
        if (data && typeof data.emotes === 'number') state.emoteTarget = Math.max(0, data.emotes | 0);
        applyStats();
        break;
      case 'visible':
        state.visible = !!data;
        if (!data) state.hidden = false;
        if (data) {   // a fresh run: counters from zero, chips gone (chaosHud resetTickers)
          state.emoteTarget = 0; state.emoteShown = 0; state.gold = null; state.bag = null;
          applyEmotes();
        }
        break;
      case 'hidden': state.hidden = !!data; break;
      case 'clock': state.clock = !!data; applyStats(); break;
      case 'toys': state.toys = Array.isArray(data) ? data : []; applyKit(); break;
      case 'picks': state.picks = Array.isArray(data) ? data : []; applyKit(); break;
      case 'habits': state.habits = Array.isArray(data) ? data : []; applyKit(); break;
      case 'loadout': state.loadout = Array.isArray(data) ? data : []; applyKit(); break;
      case 'weather': state.weather = data || null; applyKit(); break;
      case 'biome': state.biome = data || null; applyKit(); break;
      case 'gold':
        if (!data) break;
        state.gold = { total: Math.max(0, data.total | 0), delta: data.delta | 0, born: t };
        if (w) { w.gold.set({ text: `\u{1FA99} ${state.gold.total.toLocaleString()}` }); w.goldDelta.set({ text: state.gold.delta > 0 ? `+${state.gold.delta}` : '' }); }
        break;
      case 'bag':
        if (!data) break;
        state.bag = { glyph: (data.mat && data.mat.glyph) || '❔', total: Math.max(0, data.runTotal | 0), delta: data.delta | 0, born: t };
        if (w) { w.bag.set({ text: `\u{1F45C} ${state.bag.glyph} ×${state.bag.total}` }); w.bagDelta.set({ text: state.bag.delta > 0 ? `+${state.bag.delta}` : '' }); }
        break;
      case 'announce':
        if (!data) break;
        // wave 12: the headset's gesture words (engine/xr/ui/words.js), on the copy the headset draws only
        state.ann = { ...data, text: hw(data.text), subText: hw(data.subText), hint: hw(data.hint),
          holdMs: Math.max(300, Number(data.holdMs) || 2000), born: t };
        applyAnnounce();
        break;
      case 'toast':
        state.toasts.push({ id: ++toastSeq, text: hw(String(data == null ? '' : data)), born: t });
        while (state.toasts.length > 4) state.toasts.shift();
        applyToasts();
        break;
      case 'toyWake':
        state.wake = { text: `${(data && data.glyph) || '◈'} ${(data && data.name) || 'a toy'} wakes`, born: t };
        if (w) w.wake.set({ text: state.wake.text });
        break;
      default: break;
    }
  }

  function onFeel(e) {
    const d = e && e.detail;
    if (!d) return;
    if (d.kind === 'count') {
      state.count = { text: d.go ? 'GO!' : String(d.n), go: !!d.go, born: t };
      if (w) w.count.set({ text: state.count.text, color: d.go ? COLORS.countdownGo : COLORS.countdown, letterSpacing: d.go ? 0.08 : 0 });
    } else if (d.kind === 'phase' && d.state !== 'countdown') {
      state.count = null;
    }
  }

  function prime(src) {
    if (!src || typeof src.snapshot !== 'function') return;
    const s = src.snapshot() || {};
    state.visible = !!s.visible; state.hidden = !!s.hidden; state.clock = !!s.clock;
    state.picks = s.picks || []; state.habits = s.habits || []; state.loadout = s.loadout || [];
    state.toys = s.toys || []; state.weather = s.weather || null; state.biome = s.biome || null;
    if (s.st) {
      state.st = s.st;
      state.emoteTarget = state.emoteShown = Math.max(0, (s.st.emotes | 0));   // a late attach starts settled
    }
    applyStats(); applyEmotes(); applyKit();
  }

  function setSource(src) {
    if (offSource) { try { offSource(); } catch (e) { /* ignore */ } offSource = null; }
    source = src || null;
    if (!mounted || !source) return;
    prime(source);
    if (typeof source.observe === 'function') offSource = source.observe(handle);
  }

  // ---------------- lifecycle ----------------
  function mount(into) {
    if (mounted) return;
    const built = build();
    panels = built.P; w = built.W;
    parent = into || (xr && xr.headLocked) || null;
    for (const [name, p] of Object.entries(panels)) { const at = parentFor(name); if (at) at.add(p.mesh); }
    if (xr) panels.kit.bindRays(xr);
    mounted = true;
    if (win && win.addEventListener) win.addEventListener('dtrh:feel', onFeel);
    setSource(source);
    if (state.ann) applyAnnounce();
    applyToasts();
    tick(0);
  }

  function unmount() {
    if (!mounted) return;
    mounted = false;
    if (offSource) { try { offSource(); } catch (e) { /* ignore */ } offSource = null; }
    if (win && win.removeEventListener) win.removeEventListener('dtrh:feel', onFeel);
    for (const p of Object.values(panels)) p.dispose();
    panels = null; w = null; parent = null;
    state.count = null;
  }

  /** One session frame: dt in seconds (the xr 'frame' event). Eases counters, runs fades, redraws dirty panels. */
  function tick(dt) {
    const step = Math.max(0, Math.min(0.1, Number(dt) || 0));
    t += step * 1000;
    if (!mounted) return;
    easePlace(step);   // wave 12: the player's placement, eased
    const hudOn = state.visible && !state.hidden;

    // emotes ease up toward the target like the DOM ticker
    const goal = state.emoteTarget;
    if (Math.abs(goal - state.emoteShown) > 0.5) {
      state.emoteShown += (goal - state.emoteShown) * (1 - Math.exp(-EMOTE_EASE_PER_S * step));
      if (Math.abs(goal - state.emoteShown) < 0.5) state.emoteShown = goal;
      applyEmotes();
    }
    panels.stats.setOpacity(hudOn && state.st ? 1 : 0);
    panels.kit.setOpacity(hudOn ? 1 : 0);

    // gold + bag: show, hold past the last bump, fade
    for (const [key, chip, delta] of [['gold', panels.gold, w.goldDelta], ['bag', panels.bag, w.bagDelta]]) {
      const c = state[key];
      if (!c) { chip.setOpacity(0); continue; }
      const age = t - c.born;
      const life = TIMING.chipHoldMs + TIMING.chipFadeMs;
      if (age >= life) { state[key] = null; chip.setOpacity(0); continue; }
      chip.setOpacity(hudOn ? lifeAlpha(age, life, 1, TIMING.chipFadeMs) : 0);
      if (age > TIMING.deltaMs) delta.set({ text: '' });
    }

    // toasts age out (they live outside the hideable HUD block, like the DOM's)
    if (state.toasts.length) {
      state.toasts = state.toasts.filter((x) => t - x.born < TIMING.toastHoldMs + TIMING.toastFadeMs);
      applyToasts();
    }
    panels.toasts.setOpacity(state.toasts.length ? 1 : 0);

    // toy wake chip: in over 14 %, held to 75 %, out by the end (cfWake)
    if (state.wake) {
      const age = t - state.wake.born;
      if (age >= TIMING.wakeMs) state.wake = null;
      panels.wake.setOpacity(state.wake ? lifeAlpha(age, TIMING.wakeMs, TIMING.wakeMs * 0.14, TIMING.wakeMs * 0.25) : 0);
    } else panels.wake.setOpacity(0);

    // announcer: in over 8 % of the hold, out from 82 % (cfAnnounce), gone at hold + 900
    if (state.ann) {
      const a = state.ann;
      const age = t - a.born;
      if (age >= a.holdMs + TIMING.announceTailMs) { state.ann = null; panels.announce.setOpacity(0); }
      else panels.announce.setOpacity(lifeAlpha(age, a.holdMs, a.holdMs * 0.08, a.holdMs * 0.18));
    } else panels.announce.setOpacity(0);

    // countdown: each beat eases in; GO leaves after 650 ms; a lone number leaves on its own
    if (state.count) {
      const c = state.count;
      const age = t - c.born;
      const life = c.go ? TIMING.countGoMs : TIMING.countIdleMs;
      if (age >= life) { state.count = null; panels.countdown.setOpacity(0); }
      else panels.countdown.setOpacity(lifeAlpha(age, life, TIMING.countBeatInMs, c.go ? 200 : 300));
    } else panels.countdown.setOpacity(0);

    for (const p of Object.values(panels)) if (p.mesh.visible) p.update(t);
  }

  return {
    mount, unmount, tick, handle, setSource, onFeel,
    /** wave 12: the placement drawn now (eased numbers) */
    placement: () => ({ ...placeNow }),
    get panels() { return panels; },
    get widgets() { return w; },
    get mounted() { return mounted; },
    state,
  };
}

/**
 * Wave 12: register the two placement options with the headset's switches (engine/xr/switches.js) and return the
 * live placement reader the HUD eases to. No switches (a test, a missing module): the default placement.
 */
export function registerHudOptions(sw) {
  if (!sw || typeof sw.option !== 'function') return () => hudPlacement();
  sw.option('huddist', HUD_DIST_CHOICES, 'default', { label: 'hud distance' });
  sw.option('hudspread', HUD_SPREAD_CHOICES, 'default', { label: 'hud spread' });
  sw.option('hudspot', HUD_SPOT_CHOICES, 'head', { label: 'hud place' });   // lane DESCENT: head or world
  return () => hudPlacement({ distance: sw.optionValue('huddist'), spread: sw.optionValue('hudspread'), spot: sw.optionValue('hudspot') });
}

/**
 * Wire an xr session (the engine/xr/session.js contract) to the live chaos HUD: mount on 'start', tick on
 * 'frame', unmount on 'end'. Returns { dispose, hud() }. switches (wave 12) carries the placement options.
 */
export function installXrHud({ THREE, kit, xr, onHud = onChaosHud, win, loadImage, resolveUrl, createCanvas, switches = null } = {}) {
  if (!xr || typeof xr.on !== 'function') return null;
  let source = null;
  let hud = null;
  let offFrame = null;
  const offHud = onHud((h) => { source = h; if (hud) hud.setSource(h); });
  // wave 12: the player's HUD placement, two headset options (engine/xr/switches.js: saved on the device, ?opt=)
  const placement = registerHudOptions(switches);
  const onStart = () => {
    if (!hud) hud = createXrHud({ THREE, kit, xr, source, win, loadImage, resolveUrl, createCanvas, placement });
    hud.setSource(source);
    hud.mount(xr.headLocked);
    if (!offFrame) offFrame = xr.on('frame', (dt) => hud.tick(dt));
  };
  const onEnd = () => {
    if (offFrame) { try { offFrame(); } catch (e) { /* ignore */ } offFrame = null; }
    if (hud) hud.unmount();
  };
  const offStart = xr.on('start', onStart);
  const offEnd = xr.on('end', onEnd);
  if (xr.presenting) onStart();
  return {
    hud: () => hud,
    dispose() {
      onEnd();
      for (const off of [offHud, offStart, offEnd]) { try { if (typeof off === 'function') off(); } catch (e) { /* ignore */ } }
    },
  };
}

let installed = null;
/** Loaded by chaosHud.js when the page is not hosted: bring in three, the session and the kit, then wait for 'start'. */
export async function autoInstall() {
  if (installed) return installed;
  installed = (async () => {
    const [THREE, session, kit, switches] = await Promise.all([
      import('three'),
      import('../engine/xr/session.js'),
      import('../engine/xr/ui/index.js'),
      import('../engine/xr/switches.js'),
    ]);
    const xr = session && session.xr;
    if (!xr) return null;
    return installXrHud({ THREE, kit, xr, switches });
  })().catch(() => null);
  return installed;
}
