/* ui/cockpit.js - the phone cockpit, the page side (2026-11-29, handoff-1129/tc-phone-cockpit/BRIEF.md). Only where
 * ui/perf.js PHONE_SHELL is on; ui/app.js builds it, ui/dock.js hands it every object. Rules live in ui/cockpit-rules.js.
 *
 * The game's own objects stand on the page as whole props in the mockup's slots, with no window chrome. Six interactive
 * things at most; a seventh docks the least recently touched one into the strip at the bottom (a fixed Shop button, then
 * a scrolling row of named pills, one per owned object). Everything on screen moves with the dock's hold-to-drag; Tidy
 * sends it all home; the layout lock stops it. A timed toy (descriptor kind 'timed') folds to a 40 px tag with a ring
 * while it recharges and opens on a faint glass window when it is ready, one at a time. A skill toy rests small and grows
 * in place on a tap. Passive things fill the gaps and never count. A docked toy keeps paying exactly as before: docking
 * only hides it, as minimizing does on a desktop.
 *
 * Styling hooks (the contract): body.phone-cockpit; each object root carries data-phone-kind and data-phone-state
 * (prop, tag, open, small, grown; 'docked' while it waits in the strip). The dock never reaches inside a toy. */

import { spawnIn, spawnFrames } from './juice.js';
import { untilt, viewSize } from './perf.js';
import { BY_ID } from '../data/items.js';   // feedback round 1, item 5: a sound row's picture is its unlock's own
import { iconFor } from './icons.js';
import { soundOwners } from './dock-volume.js';
import { LIMIT, TAG, OPEN_BOX, layoutFor, tagHome, fitWhole, admit, kindOf, counts, timedView, skillView, createOpenQueue,
  popupPlace, toRef, fromRef, clampBox, homeOf, TAG_ORDER, EMI_PHONE_LAYOUT_KEY, badgeText, tweensOn, flipFrom,
  PINCH, isExpanded, pinchable, rubber, ROW_STEPS, rowStep, rowLeftOf, pinchTransform, pinchDecision, pinchVelocity, pinchTarget, bigBox, onScreenShift, emiBubbleAt, bannerTurn, BANNER_FADE_MS, TICKER_ROW_H, TICKER_ROW_GAP, freeSizes, pinchRelease, dragTransform, pinchOwner, refuseSafariZoom, SAFARI_PINCH_MODES, canEnlarge, freeCap, freeOnLoad, floaterTier, sameMirror, setVar, setImportant, BTN_SCALE, mainButtonK, denseGlassCss } from './cockpit-rules.js';
import { ARRANGE_HOLD_MS, ARRANGE_LONG_MS, ARRANGE_DRAG_SLOP, ARRANGE_IDLE_MS, ARRANGE_BUZZ_MS, NEAR_PX, stripOrder, mergeOrder, savedOrderFor, stripCalm, dropIndex, holdStep } from './cockpit-strip.js';   // lane T
import { foldMsFor } from './cockpit-rules.js';   // feedback round 1, item 8
import { PLAYED_FOLD_MS } from './cockpit-rules.js';   // feedback round 2, item A
import { quizSpotFor, quizBack, quizDrop } from './cockpit-rules.js';   // feedback round 1, item 10
import { freeSpot } from './cockpit-rules.js';   // feedback round 1, item 11
import { quizRoom, quizAvoids, deckRect, litBadge, COPY_BACK_OPACITY } from './cockpit-rules.js';   // lane P, Christmas update: decluttering
import { inMapPinch } from './map-zoom.js';   // 2026-12-01: a map that zooms itself (the Renewal Sky, the Guide) keeps two fingers
import { autoGate } from './auto-gate.js';   // feedback round 2, item D: one auto open at a time, AUTO_GAP_MS apart
import { glassGesture, canMoveFrom } from './dock.js';   // feedback round 1, item 10
import { DRIFT_ON, DRIFT_MS, DECK_TILT, deckParts, deckTagHome, deckTilt, openBand, bigCardPlace, driftTarget, driftMay, awayScale, awayNext, emiHome, buttonTop, tweenFrom } from './cockpit-rules.js';   // lane S

/** The cockpit's motion (fix round three, 2026-11-29), in ms: ask for faster or slower here. Every tween is one-shot, on
 *  transform and opacity only, never delays a tap, and is an instant change under reduced motion and gentle mode. */
export const TWEEN = Object.freeze({
  tagIn: 220,        // a tag arriving pops from 0.6 to 1 with a small overshoot
  open: 260,         // a timed toy grows out of its tag (a skill toy out of its small rectangle), content fading in over the last half
  close: 200,        // back into the tag (or the small rectangle)
  settle: 200,       // the tag's small bounce as the closing glass lands in it
  ready: 260,        // "I open it": one short bounce as a tag's red badge appears
  pulse: 1600,       // the red badge's slow pulse, one shared keyframe
});
export const PULSE_SCALE = 1.12;
const OVERSHOOT = 'cubic-bezier(.34,1.4,.64,1)';
/** EMI on the phone: her size in px (the desktop's small 66 at 0.7, as the old pinned scale drew her). */
export const EMI_PHONE_SIZE = 46;
/** The dock's zoom on an object's body: a change smaller than this is not written; a fit is rewritten at most this often a
 *  second (crash lane, 2026-11-29: the Trance frames were refitted every frame in both engines). */
export const FIT_EPS = 0.002;
export const FIT_MAX = 4;
/** Pure: whether to write a fit's zoom. cur = the zoom on the body now (NaN or 0 = none), k = the fit's answer, log = the
 *  times of this fit's earlier writes (kept for windowMs). Answers { write, k (the zoom in force), log }. */
export function fitWrite({ cur, k, log = [], t = 0, max = FIT_MAX, eps = FIT_EPS, windowMs = 1000 }) {
  const recent = log.filter((x) => t - x < windowMs);
  if (cur > 0 && Math.abs(cur - k) <= eps) return { write: false, k: cur, log: recent };
  if (cur > 0 && recent.length >= max) return { write: false, k: cur, log: recent };
  return { write: true, k, log: [...recent, t] };
}

/** Words a player reads, changed here and only here. APPROVED by the owner on 2026-11-29 in the question dialog and FROZEN:
 *  show the old words against the new and ask before any change ("Back to size" replaced the draft "Shrink it back").
 *  The one exception is tidyTitle, the Tidy button's title text, which was not in front of him: still a DRAFT. */
export const COCKPIT_COPY = Object.freeze({
  tidy: 'Tidy', tidyTitle: 'Put everything back in its place',   // tidyTitle: DRAFT, not approved
  shop: 'Shop',
  headsUp: 'Heads Up', headsUpLine: 'It comes to you when it is ready.',
  auto: 'Opens by itself', manual: 'I open it', when: 'When it is ready',
  fold: 'Fold it back', shrink: 'Back to size',
});
export const COCKPIT_PREFS = Object.freeze({ headsUp: true, mode: 'auto' });
/** Reads the saved preferences: anything odd falls back to the defaults. */
export const cockpitPrefs = (v) => ({ headsUp: v?.headsUp !== false, mode: v?.mode === 'manual' ? 'manual' : 'auto' });

const RING = 169.6;
const ringSvg = '<svg class="ck-ring" viewBox="0 0 60 60" aria-hidden="true"><circle cx="30" cy="30" r="27" fill="none" stroke="#ffffff22" stroke-width="5"/>'
  + `<circle class="ck-arc" cx="30" cy="30" r="27" fill="none" stroke="#ffd27a" stroke-width="5" stroke-linecap="round" stroke-dasharray="0 170" transform="rotate(-90 30 30)"/></svg>`;
const X_SVG = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 6l12 12M18 6 6 18" stroke="#2a2031" stroke-width="3.2" stroke-linecap="round"/></svg>';

/* ---- lane T (2026-12-01, handoff-1130/tc-playtest/FIX-BRIEF.md calls 1, 4, 5, 6 and 7): touch and chrome ----
 * The top row keeps the llama pen, sound (mute and the chevron) and Wake Up; these fold into the chevron's dropdown, where
 * a stand-in for each presses the real button (the real ones stay in the row, hidden, so every module that inserts beside
 * them keeps working). */
export const FOLD_IDS = Object.freeze(['ck-tidy', 'dock-lock', 'sticker-top', 'guide-btn', 'ctl-panel-btn']);
/** The fixed X of whatever toy is open: its size and its gap to the screen's right edge, in px. */
export const XFIX = Object.freeze({ size: 34, right: 8, wait: 320 });   // wait: ms after a toy opens before its X shows (the open tween is 260)
/** The bottom strip's sideways scroll (#ck-pills): one row that the finger drags sideways with the platform's own momentum,
 *  no scrollbar, the edges fading out. Every row that scrolls like the strip takes these same rules (the dropdown's top row,
 *  #ck-fold, feedback round 2). */
export const STRIP_SCROLL = 'overflow-x: auto; overflow-y: hidden; scrollbar-width: none; overscroll-behavior-x: contain; touch-action: pan-x; -webkit-overflow-scrolling: touch; '
  + '-webkit-mask-image: linear-gradient(to right, transparent 0, #000 14px, #000 86%, transparent); mask-image: linear-gradient(to right, transparent 0, #000 14px, #000 86%, transparent);';
const LANE_T_CSS = `
/* lane T call 1: a one-finger drag down never reloads the page (Chrome's pull to refresh, Safari 16 and later honour it too) */
html[data-phone-cockpit], html[data-phone-cockpit] body { overscroll-behavior: none; }
/* lane T call 6: the top row is the llama pen, sound and Wake Up at full contrast; the rest are in the chevron's dropdown */
html[data-phone-cockpit] body.phone-cockpit #game-controls > :is(${FOLD_IDS.map((id) => '#' + id).join(', ')}) { display: none !important; }
html[data-phone-cockpit] body.phone-cockpit #game-controls #wake { background: #fff !important; color: #14102b !important; border: 2px solid #14102b !important; opacity: 1 !important; filter: none !important; text-shadow: none !important; font-weight: 700; }
html[data-phone-cockpit] #audio-toggle { position: relative; }
html[data-phone-cockpit] #audio-toggle.ck-fold-dot::after { content: ''; position: absolute; top: 2px; right: 2px; width: 10px; height: 10px; border-radius: 50%; background: #e33d49; box-shadow: 0 0 0 2px #fff; pointer-events: none; }
#ck-fold { display: flex; flex-wrap: wrap; gap: 6px; margin: 0 0 8px; padding: 0 0 8px; border-bottom: 1px solid var(--line); }
#ck-fold > button { position: relative; flex: 1 1 64px; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 2px; min-width: 64px; min-height: 56px; padding: 4px 6px; box-sizing: border-box;
  background: var(--btn, #d4d0c8); color: var(--ink, #171717); border: 1px solid var(--line); border-radius: 8px; font: 600 12px/1.1 var(--font); touch-action: manipulation; }
#ck-fold > button[hidden] { display: none; }
#ck-fold > button[aria-pressed=true] { background: var(--fill, #c1bdb6); }
#ck-fold > button:disabled { opacity: .55; }
#ck-fold .ck-fold-i { display: grid; place-items: center; width: 28px; height: 28px; pointer-events: none; }
#ck-fold .ck-fold-i:empty { display: none; }
#ck-fold .ck-fold-i > :is(svg, img) { max-width: 28px; max-height: 28px; }
#ck-fold .ck-fold-i .sb-new { position: absolute; top: 3px; right: 3px; width: 10px; height: 10px; border-radius: 50%; background: #e33d49; box-shadow: 0 0 0 2px #fff; }
#ck-fold .ck-fold-w { pointer-events: none; white-space: nowrap; }
body[data-tc-ending] #ck-fold > :is([data-for=ck-tidy], [data-for=sticker-top], [data-for=guide-btn], [data-for=ctl-panel-btn]), body[data-expo~="worm"] #ck-fold > [data-for=ck-tidy] { display: none; }
#game-controls[data-expo-compact] #ck-fold, body:is([data-expo~="root"], [data-expo~="ticket"]) #ck-fold { display: none; }   /* the Expo keeps its own short row (ui/expo/music-controls.js) */
/* feedback round 1, item 5 (2026-12-01): every row of the dropdown wears a small picture left of its word */
#ck-fold > button { flex-direction: row; justify-content: flex-start; gap: 6px; min-height: 44px; padding: 4px 10px; }
#ck-fold .ck-fold-i { flex: none; width: 18px; height: 18px; font: 16px/1 "Segoe UI Emoji", "Apple Color Emoji", "Noto Color Emoji", var(--font); }
#ck-fold .ck-fold-i > :is(svg, img) { width: 18px; height: 18px; max-width: 18px; max-height: 18px; }
/* feedback round 2 (2026-12-01, owner: "The top row of the drop down menu ... should work like the bottom row with the tags,
   same behaviour with the scrolling"): on a phone the five buttons were squeezed onto the panel's width and their words cut
   ("Lock lay", "Sticker E"); they now stand in ONE row at their full width and the row scrolls sideways as the strip does
   (STRIP_SCROLL, the strip's own rules, with its padding). One difference: the row sits in the mixer, which scrolls up and
   down, so a vertical drag that starts on the row still scrolls the mixer (pan-y kept beside pan-x). */
#ck-fold { flex-wrap: nowrap; padding: 0 12px 8px 8px; ${STRIP_SCROLL} touch-action: pan-x pan-y; }
#ck-fold::-webkit-scrollbar { display: none; }
#ck-fold > button { flex: none; }
.ck-mix-row { position: relative; }
.ck-mix-row > label { padding-left: 24px; }
.ck-mix-row > .ck-mix-i { position: absolute; left: 0; top: 8px; width: 18px; height: 1.25em; display: grid; place-items: center; pointer-events: none;
  font: 16px/1 "Segoe UI Emoji", "Apple Color Emoji", "Noto Color Emoji", var(--font); }
.ck-mix-row > .ck-mix-i > :is(svg, img) { width: 18px; height: 18px; }
/* lane T call 6: the strip's rearrange mode (a long press on a tile): the tiles wiggle, the held one lifts and follows the
   finger, a tap anywhere else ends it. Gentle visuals and reduced motion: no wiggle, a dashed edge says the same */
@keyframes ck-wiggle { 0%, 100% { transform: rotate(-1.8deg); } 50% { transform: rotate(1.8deg); } }
html[data-ck-arrange] #ck-pills .dk-chip { animation: ck-wiggle 280ms ease-in-out infinite; touch-action: none; }
html[data-ck-arrange] #ck-pills .dk-chip:nth-child(2n) { animation-delay: -140ms; }
html[data-ck-arrange] #ck-pills .dk-chip:nth-child(3n) { animation-duration: 310ms; }
html[data-ck-arrange] #ck-pills .dk-chip.ck-lift { position: relative; z-index: 2; animation: none; box-shadow: 0 6px 14px #000a; }
html[data-ck-arrange] #dock-vol { display: none !important; }
html[data-ck-arrange] body.gentle #ck-pills .dk-chip { animation: none !important; outline: 2px dashed #ffd27a; outline-offset: 1px; }
@media (prefers-reduced-motion: reduce) { html[data-ck-arrange] #ck-pills .dk-chip { animation: none !important; outline: 2px dashed #ffd27a; outline-offset: 1px; } }
/* lane T call 4: one X for whatever toy is open, on the top right corner where the toy lands: it never travels with the
   toy's open or fold tween, and goes the moment the toy folds */
#ck-xfix { position: fixed; left: var(--ck-x-left, auto); top: var(--ck-x-top, 0px); right: auto; z-index: 2147480002; display: none; width: ${XFIX.size}px; height: ${XFIX.size}px; }
html[data-ck-open]:not([data-ck-x-wait]) #ck-xfix { display: grid; }
/* lane T call 7: a 12 px floor for text a player reads in the cockpit's own chrome, and the "via Scrolller" credit at a
   fixed 11 px whatever the zoom of its picture (--ck-inv: 1 / the dock's zoom on the object; --pfi: 1 / a toy's own fit) */
html[data-phone-cockpit] :is(.scr-credit, .mde-credit, .mini-slot-credit, .tb-credit, .et-credit, .fz-credit) { font-size: calc(11px * var(--ck-inv, 1) * var(--pfi, 1)) !important; line-height: 1.2 !important; white-space: normal; max-width: calc(100% - 4px); box-sizing: border-box; text-align: right; }
html[data-phone-cockpit] .mbo-credit { font-size: max(11px, calc(11px * var(--pfi, 1))) !important; }
html[data-phone-cockpit] #dock-vol :is(.dv-src, .dv-val) { font-size: 12px; }
/* the Level line and its Collect button under the counter: drawn at #l-meters' .86, so 14 px reads 12 */
html[data-phone-cockpit] body.phone-cockpit #l-meters > [data-fz-owner="levels"], html[data-phone-cockpit] body.phone-cockpit #l-meters > [data-fz-owner="levels"] button { font-size: 14px !important; }
`;

export const COCKPIT_CSS = `
body.phone-cockpit #dock-strip { pointer-events: none !important; }
/* The top controls row, round seven (2026-11-29): one line beside the llama count late in a run, every target at least
   40 px wide and 44 tall. Bevel buttons are 40 wide, the gap is 2, Tidy and Wake Up keep their words on tighter padding,
   and the Depth badge (Renewal players only) leaves the row on the phone: its Depth number and bonuses are on the pause
   card's Renewal sheet. Desktop and tablet rows are untouched (phone cockpit only). */
html body.phone-cockpit #game-controls { display: flex !important; left: max(12px, env(safe-area-inset-left, 0px)); right: max(12px, env(safe-area-inset-right, 0px)); flex-wrap: nowrap !important; justify-content: flex-end; gap: 2px; }
html body.phone-cockpit #game-controls :is(#dock-lock, #sticker-top, #ctl-panel-btn, #guide-btn, #audio-mute, #audio-toggle) { box-sizing: border-box; width: 40px !important; min-width: 40px !important; height: 44px; min-height: 44px; padding: 0; }
html body.phone-cockpit #game-controls #ck-tidy { min-width: 40px; padding: 0 5px; }
html body.phone-cockpit #game-controls #wake { min-height: 44px; padding: 0 5px; font-size: 14px; white-space: nowrap; }
html body.phone-cockpit #game-controls #depth-badge { display: none !important; }
/* lane FULL (2026-11-30): the row never covers the llama pen. Signed in on the web host the account chip and the usage ring
   made the row 30 to 70 px wider, and on a 390 or 375 px phone it reached past the left edge (the chip at x -34, Tidy at
   -2) with the pen under it, so the pen read as a green dot. The chip and the ring move to the pause card (seatAccount),
   the row starts just right of the pen (--ck-row-left, fitRow), and on a narrow phone it tightens in steps (data-ck-row)
   until it fits: 1 = 1 px gaps and slimmer Tidy and Wake Up, 2 = 36 px buttons, 3 = a slimmer pen chip. */
html[data-phone-cockpit] body.phone-cockpit #game-controls { left: max(12px, env(safe-area-inset-left, 0px), var(--ck-row-left, 0px)); }
html:is([data-ck-row="1"],[data-ck-row="2"],[data-ck-row="3"],[data-ck-row="4"]) body.phone-cockpit #game-controls { gap: 1px; right: max(8px, env(safe-area-inset-right, 0px)); }
html:is([data-ck-row="1"],[data-ck-row="2"],[data-ck-row="3"],[data-ck-row="4"]) body.phone-cockpit #game-controls :is(#ck-tidy, #wake) { padding: 0 3px; }
html:is([data-ck-row="2"],[data-ck-row="3"],[data-ck-row="4"]) body.phone-cockpit #game-controls :is(#dock-lock, #sticker-top, #ctl-panel-btn, #guide-btn, #audio-mute, #audio-toggle) { width: 36px !important; min-width: 36px !important; }
html:is([data-ck-row="2"],[data-ck-row="3"],[data-ck-row="4"]) body.phone-cockpit #game-controls #wake { font-size: 13px; }
html:is([data-ck-row="3"],[data-ck-row="4"]) body.phone-cockpit #llama-pen { left: max(4px, env(safe-area-inset-left, 0px)); }
html:is([data-ck-row="3"],[data-ck-row="4"]) body.phone-cockpit #game-controls #wake { font-size: 12px; padding: 0 2px; }
html[data-ck-row="4"] body.phone-cockpit #game-controls :is(#dock-lock, #sticker-top, #ctl-panel-btn, #guide-btn, #audio-mute, #audio-toggle) { width: 34px !important; min-width: 34px !important; }
/* fix1 (2026-11-30): nothing in the row ever sits over the llama pen. Past the last step the row wraps onto a second line
   on the right instead of spilling left; the row's own box takes no taps (only its buttons do), so a pen that a theme
   moves under the row's empty edge still answers its tap; the account chip and meter never show in the phone row. */
html[data-ck-row-wrap] body.phone-cockpit #game-controls { flex-wrap: wrap !important; row-gap: 2px; }
html[data-phone-cockpit] body.phone-cockpit #game-controls { pointer-events: none; }
html[data-phone-cockpit] body.phone-cockpit #game-controls > * { pointer-events: auto; }
html[data-phone-cockpit] body.phone-cockpit #game-controls > :is(#account-chip, #usage-ring) { display: none !important; }
html:is([data-ck-row="3"],[data-ck-row="4"]) body.phone-cockpit #llama-pen .lp-chip { padding: 2px 3px; gap: 1px; font-size: 14px; }
/* lane FULL (2026-11-30): the fake desktop's icons (Wallpaper) stood in a column at the left edge, cut at x -9 ("W", "Taxe",
   "Not this") behind The Deep End and the toy tags; on the phone the fake desktop keeps its wallpaper and taskbar only */
html[data-phone-cockpit] .wp-icons { display: none !important; }
#ck-account { display: flex; flex-wrap: wrap; align-items: center; justify-content: center; gap: 8px; margin: 12px 0 4px; position: relative; }
#ck-account[hidden] { display: none; }
#ck-account #account-chip { max-width: min(240px, 70vw); min-height: 44px; }
#ck-account #account-chip span { display: inline !important; }
#ck-account #usage-ring { position: relative; }
#ck-account #usage-ring .ur-ring { width: 44px; height: 44px; }
#ck-account .ur-card { right: auto; left: 50%; transform: translateX(-50%); z-index: 2; text-align: left; }
html body.phone-cockpit #phrase { position: fixed; left: var(--ck-main-x, 120px); top: var(--ck-main-y, 469px); width: var(--ck-main-w, 188px); margin: 0; font-size: 13px; line-height: 1.15; text-align: center; z-index: 3; }
html body.phone-cockpit #btn-zone { position: fixed !important; left: var(--ck-main-x, 120px) !important; top: var(--ck-main-y, 469px) !important; right: auto !important; bottom: auto !important;
  width: var(--ck-main-w, 188px) !important; height: var(--ck-main-h, 190px) !important; --zone-h: var(--ck-main-h, 190px) !important; }
body.phone-cockpit #l-banner { position: fixed; left: 0; top: 0; width: 0; height: 0; max-height: none; overflow: visible; z-index: 30; }
body.phone-cockpit #l-banner > [data-ck-ban] { position: fixed !important; left: 0 !important; top: 0 !important; margin: 0 !important; transform-origin: 0 0 !important; }
body.phone-cockpit #l-banner > [data-ck-ban-wait] { display: none !important; }
/* round five follow-up: the two banners take turns in the bottom spot, a short cross-fade on opacity */
body.phone-cockpit #l-banner > [data-ck-ban] { transition: opacity ${BANNER_FADE_MS}ms ease-in-out; }
body.phone-cockpit #l-banner > [data-ck-ban-off] { opacity: 0 !important; }
body.phone-cockpit #l-banner > [data-ck-ban-off], body.phone-cockpit #l-banner > [data-ck-ban-off] * { pointer-events: none !important; }
body.gentle.phone-cockpit #l-banner > [data-ck-ban] { transition: none; }
@media (prefers-reduced-motion: reduce) { body.phone-cockpit #l-banner > [data-ck-ban] { transition: none; } }
body.phone-cockpit .dk[data-phone-state] > .dk-b { overflow: visible; }
body.phone-cockpit .dk[data-phone-state=tag] > .dk-b { display: none !important; }
body.phone-cockpit .dk > .dk-resize { display: none !important; }
body.phone-cockpit .dk[data-phone-state=small] > .dk-b { cursor: pointer; }
/* round eight (owner: moving an image "leaves those marks on the screen"): no filter on a dragged object. Safari repainted the
   moved box and left the drop shadow's overflow behind in steps. The object rides its own layer and moves by transform while
   it is dragged (put below); the lift is a small scale that cannot leave anything behind. */
body.phone-cockpit .dk.dragging { will-change: transform; }
.ck-tag { position: absolute; inset: 0; display: grid; place-items: center; padding: 0; margin: 0; border: 0; border-radius: 50%; pointer-events: auto; touch-action: none; cursor: grab;
  background: radial-gradient(circle at 40% 35%, #2e2868, #1f1b3d); box-shadow: 0 0 0 1.5px #4d4688, 0 3px 6px #0009; -webkit-tap-highlight-color: transparent; -webkit-touch-callout: none; user-select: none; }
.ck-tag::before { content: ''; position: absolute; inset: -2px; }
.ck-tag > .ck-ring { position: absolute; inset: -3px; width: calc(100% + 6px); height: calc(100% + 6px); pointer-events: none; }
.ck-tag > .ck-ico { display: grid; place-items: center; width: 64%; height: 64%; pointer-events: none; }
.ck-tag > .ck-ico > * { width: 100%; height: 100%; }
.ck-badge { position: absolute; top: -5px; right: -5px; display: none; place-items: center; box-sizing: border-box; min-width: 18px; height: 18px; padding: 0 4px; border-radius: 9px; background: #e33d49;
  color: #fff; font: 700 12px/1 var(--font, system-ui), system-ui, sans-serif; box-shadow: 0 0 0 2px #fff, 0 2px 4px #0008; pointer-events: none; }
.ck-badge:empty { top: -4px; right: -4px; min-width: 0; width: 13px; height: 13px; padding: 0; border-radius: 50%; }
.ck-tag.ready > .ck-badge { display: grid; animation: ck-pulse ${TWEEN.pulse}ms ease-in-out infinite; }
body.phone-cockpit #ps-more:not([hidden]) { animation: ck-pulse ${TWEEN.pulse}ms ease-in-out infinite; }
@keyframes ck-pulse { 0%, 100% { transform: scale(1); } 50% { transform: scale(${PULSE_SCALE}); } }
body.gentle .ck-tag.ready > .ck-badge, body.gentle #ps-more { animation: none !important; }
.ck-ghost { position: fixed; z-index: 2147480001; pointer-events: none; box-sizing: border-box; border-radius: 22px; background: #140f3259; border: 1px solid #ffffff4d; box-shadow: 0 12px 28px #0009; }
.ck-glass { position: absolute; inset: -12px; z-index: -1; border-radius: 22px; pointer-events: auto; touch-action: none; background: #140f3259;
  border: 1px solid #ffffff4d; box-shadow: 0 12px 28px #0009, inset 0 1px 0 #ffffff26; }
${denseGlassCss()}
/* the dim behind an opened toy: one fixed full-screen layer just under it (it was a 9999 px spread shadow on the glass,
   which made the glass a 20,252 px square layer, 410 Mpx at scale 1, crash lane 2026-11-29) */
.ck-dim { position: fixed; inset: 0; z-index: 2147479999; display: none; pointer-events: none; background: #0b09241a; }
html[data-ck-open] .ck-dim { display: block; }
.ck-x { position: absolute; z-index: 4; left: -10px; top: -10px; width: 34px; height: 34px; padding: 0; display: grid; place-items: center; border-radius: 50%; background: #fff; border: 2px solid #2a2031;
  box-shadow: 0 2px 6px #0008; pointer-events: auto; touch-action: manipulation; }
.ck-x::before { content: ''; position: absolute; inset: -5px; }
.ck-x svg { width: 14px; height: 14px; }
.ck-new { position: absolute; z-index: 3; left: -4px; top: -4px; width: 12px; height: 12px; border-radius: 50%; background: #ff6fb5; box-shadow: 0 0 0 2px #fff; pointer-events: none; }
html[data-ck-open] #l-side { z-index: 69; }
html[data-phone-cockpit] #ck-boxes { z-index: 71; }   /* round sixteen: Mystery Boxes, over everything a player arranges */
html[data-phone-cockpit][data-ck-open] #ck-boxes { z-index: 68; }   /* 2026-11-30: but under a toy opened on the glass (a "Heavy box" lay over the Toy Box's pieces) */
html[data-phone-cockpit] #l-over { z-index: 66; }   /* round five: EMI and her bubble draw above the main button (#stage 64) */
/* round eight (owner: "clicking on the fake ads doesnt seem to do anything"): a tap's answer (the +time and NOPE floats,
   ui/app.js float, drawn in #l-fx) was hidden under #l-over since round five, so a pop-up ad's own floats stood behind it */
/* round nine (owner: "images from the slot should come from the slot and stay on top"): the slot's and the dispenser's
   prints (ui/unlocks/arcade/*-effects.js, canvases in #l-fx) draw over the objects and over an opened toy (#l-side 69),
   still under the toasts (70, later in the page), the cards, the pause card and the top row */
html[data-phone-cockpit] #l-fx { z-index: 70; }
/* round nine (owner: "Those phrases should be on top of the features"): the floating words and lines (#l-floaters: the
   routes' lines and flashes, praise, whispers, lucky words) over the objects in their slots (#l-side 62), under the stage
   (64: counter, main button), the pop-ups and EMI (#l-over 66) and an opened toy (#l-side 69 while one is open) */
/* round thirteen (owner: "Only phrases on top"): only the phrases stay there. The layer stops being a stacking context
   (z auto) so each child takes its own z in #world: a phrase 63, anything that answers a tap back to the layer's old 20
   (21 for one that set its own z, so the ending panel stays over the stray words). The tier is set by watchFloaters */
html[data-phone-cockpit] #l-floaters { z-index: auto; }
html[data-phone-cockpit] #l-floaters > * { z-index: 63 !important; }
html[data-phone-cockpit] #l-floaters > [data-ck-tier="tap"] { z-index: 20 !important; }
html[data-phone-cockpit] #l-floaters > [data-ck-tier="tapUp"] { z-index: 21 !important; }
html[data-ck-open] #ps-more { visibility: hidden; }
#ck-strip { position: fixed; left: 0; right: 0; bottom: 0; z-index: 64; display: flex; align-items: center; gap: 4px; box-sizing: border-box; height: calc(52px + env(safe-area-inset-bottom, 0px));
  padding: 0 0 env(safe-area-inset-bottom, 0px) max(12px, env(safe-area-inset-left, 0px)); background: #120e28; border-top: 1px solid #4d4688; font-family: var(--font); }
body[data-tc-ending] #ck-strip { visibility: hidden; pointer-events: none; }
body[data-tc-ending] #ck-tidy, body[data-expo~="worm"] #ck-tidy { display: none; }   /* lane FULL (2026-11-30): nothing on the page to tidy during an ending show */
/* lane FULL (2026-11-30): the Llama ending's Expo (and its ticket) sets no data-tc-ending, so the strip (z 64) stood over the
   Expo's touch stick and thumb button, and took their touches; it steps aside as the desktop's dock strip does (ENTRY_CSS).
   Perf round (2026-11-30): body[data-expo] is held by ui/expo/scene.js and ui/unlocks/fate/llama/ending.js (ui/state-marks.js) */
body:is([data-expo~="root"], [data-expo~="ticket"]) :is(#ck-strip, #ck-ups, #ck-tidy) { visibility: hidden !important; pointer-events: none !important; }
#ck-shop { position: relative; z-index: 1; flex: none; display: flex; align-items: center; gap: 4px; height: 44px; padding: 0 12px 0 6px; border-radius: 22px; background: linear-gradient(#ffe39b, #ffd27a);
  border: 2px solid #3a2a12; color: #2a1c06; font: 700 15px/1 var(--font); box-shadow: 6px 0 8px -2px #120e28; touch-action: manipulation; }
#ck-shop svg { width: 32px; height: 32px; pointer-events: none; }
#ck-shop[aria-expanded=true] { background: #fff; }
#ck-shop[hidden] { display: none; }
#ck-shop .ck-shop-dot { position: absolute; top: -3px; right: -3px; width: 12px; height: 12px; border-radius: 50%; background: #e33d49; box-shadow: 0 0 0 2px #fff; pointer-events: none; }
#ck-shop .ck-shop-dot[hidden] { display: none; }
/* round six: the iPhone home-screen tip (ui/phone.js) stands just above the bottom strip, clear of the popup spot, and steps aside while a sheet or card is up */
html[data-phone-cockpit] #home-tip { bottom: calc(60px + env(safe-area-inset-bottom, 0px)) !important; }
/* round six: the pile's paper peek drew a grey and a purple bar under the centre picture, read as a broken level bar; on the cockpit the count on the card says it alone */
html[data-phone-cockpit] #ps-pile .pk { display: none !important; }
html[data-phone-cockpit][data-phone-sheet] #home-tip, html[data-phone-cockpit] body[data-card-open] #home-tip { visibility: hidden; }   /* data-card-open: ui/cards.js, while a card is in #cards */
#ck-pills { flex: 1; min-width: 0; display: flex; gap: 6px; height: 52px; align-items: center; padding: 0 12px 0 8px; ${STRIP_SCROLL} }
#ck-pills::-webkit-scrollbar { display: none; }
#ck-pills .dk-chip { flex: none; display: flex; align-items: center; gap: 4px; height: 40px; max-width: none; min-width: 0; padding: 0 11px 0 4px; border-radius: 20px; background: #e6e0ff; border: 2px solid #a58bff;
  color: #15123a; font: 600 13px/1 var(--font); white-space: nowrap; touch-action: pan-x; overflow: visible; }
#ck-pills .dk-chip .dk-i { width: 30px; height: 30px; }
#ck-pills .dk-chip .dk-i > * { width: 100%; height: 100%; }
#ck-pills .dk-chip:not(.on) { background: #1f1b3d; border: 1px solid #4d4688; color: #a9a3cf; font-weight: 500; }
#ck-pills .dk-chip:not(.on) .dk-i { opacity: .6; }
#ck-pills .dk-ready { top: 1px; right: 3px; width: 10px; height: 10px; }
#ck-pills .dk-chip.ck-ready::before { content: ''; position: absolute; top: 1px; right: 3px; width: 10px; height: 10px; border-radius: 50%; background: #e33d49; box-shadow: 0 0 0 1.5px #fff; }
#ck-pills .dk-new-tag { top: -4px; left: 4px; }
#ck-tidy { flex: none; min-width: 44px; height: 44px; padding: 0 9px; background: #d4d0c8; color: #171717; border: 2px outset #fff; font: 600 15px/1 var(--font); touch-action: manipulation; }
#ck-tidy:active { border-style: inset; }
html body.phone-cockpit #l-meters { zoom: .86; }
html body.phone-cockpit #counter { margin-top: 0 !important; }   /* the ticker's room above it is gone on the phone: the counter sits under the controls, as the mockup has it */
html body.phone-cockpit #l-ticker:not(.on) { position: absolute !important; height: 0 !important; overflow: hidden !important; }
/* round seven (owner: "I dont see the scrolling thoughts I just bought"): once Scrolling Thoughts is owned (its strip is
   .on, ui/unlocks/basics/trunk.js) it is a slim row of its own between the controls row and the counter, the game's own
   strip and motion (ui/phone.js), one line ${TICKER_ROW_H} px tall; the counter block moves down by the row and its gap only */
html[data-phone-shell] body.phone-cockpit #stage > #l-ticker.on { visibility: visible !important; position: absolute !important; top: var(--ps-ctl-h, 56px) !important; left: 0 !important; right: 0 !important; box-sizing: border-box !important; padding-top: 0 !important; padding-bottom: 0 !important; border-top-width: 0 !important; border-bottom-width: 0 !important;
  height: ${TICKER_ROW_H}px !important; line-height: ${TICKER_ROW_H}px !important; font-size: 14px !important; overflow: hidden !important; }
html[data-phone-shell] body.phone-cockpit #stage[data-ticker] { padding-top: calc(var(--ps-ctl-h, 52px) + ${TICKER_ROW_H + TICKER_ROW_GAP}px) !important; }
html[data-phone-cockpit], html[data-phone-cockpit] body { touch-action: pan-x pan-y; }
/* round eight: Safari's own pinch (the tab overview) needs pinch-zoom allowed on the page (cockpit-rules safariPinchTouchAction).
   The pause pair tests its #pause condition only in the pause pinch mode (a tune-host switch, never the default), so it
   is not tested in play and stays (perf round 2026-11-30, allowed in tests/page-has.test.mjs) */
html[data-phone-cockpit][data-safari-pinch=always], html[data-phone-cockpit][data-safari-pinch=always] body,
html[data-phone-cockpit][data-safari-pinch=pause]:has(#pause:not([hidden])), html[data-phone-cockpit][data-safari-pinch=pause]:has(#pause:not([hidden])) body { touch-action: manipulation; }
html[data-ck-open][data-ck-card-big] [data-pile-on] { visibility: hidden !important; }   /* round four: a pinched-open toy over a big pile card */   /* round four: no page pinch zoom on the phone */
#ck-scrim { position: fixed; inset: 0; z-index: 8; pointer-events: none; background: radial-gradient(ellipse at 50% 55%, #0b092426, #0b092466 75%); }   /* owner 2026-11-30: the spiral read as barely there under the old 70% centre; light middle, darker rim behind the tags */
#ck-scrim[hidden] { display: none; }
body.phone-cockpit.ck-busy .ck-tag { box-shadow: 0 0 0 1.5px #4d4688, 0 0 0 3px #000a, 0 3px 6px #000c; }
body.phone-cockpit.ck-busy #counter { text-shadow: 0 0 3px #000, 0 2px 4px #000; }
/* EMI's buttons (Pet EMI, Hat) only for a few seconds after she is tapped (guess, 2026-11-29 integration) */
html[data-phone-shell] body.phone-cockpit .xe:not([data-ck-awake]) .xe-b { visibility: hidden !important; }
.ck-opt small { display: block; font-size: 12px; opacity: .8; margin: 2px 0 0 26px; }
.ck-seg { display: flex; gap: 4px; margin: 4px 0 8px 26px; }
.ck-seg button { min-height: 38px; padding: 0 12px; border-radius: 999px; }
.ck-seg button[aria-pressed=true] { font-weight: 700; outline: 2px solid currentColor; }
@media (prefers-reduced-motion: reduce) { .ck-tag, .ck-glass { transition: none !important; } .ck-badge, #ps-more { animation: none !important; } }
${LANE_T_CSS}
`;

/* lane S (2026-12-01, handoff-1130/tc-playtest/FIX-BRIEF.md calls 2 and 3): the deck under the counter. Its two toy tags
   lean like stickers (the tag leans, its object does not, so a tween or a drag on the object is untouched); #ck-deck marks
   the band for the Mystery Boxes' landing (ui/unlocks/basics/side.js) and draws nothing. Phone cockpit only. */
export const LANE_S_CSS = `
body.phone-cockpit .dk[data-ck-lean=l] > .ck-tag { rotate: ${DECK_TILT.l}deg; }
body.phone-cockpit .dk[data-ck-lean=r] > .ck-tag { rotate: ${DECK_TILT.r}deg; }
#ck-deck { position: fixed; left: var(--ck-deck-x, 12px); top: var(--ck-deck-y, 131px); width: var(--ck-deck-w, 404px); height: var(--ck-deck-h, 54px); visibility: hidden; pointer-events: none; }
`;

/* Lane P (Christmas update, 2026-12-16, handoff-1216/tc-christmas/BRIEF.md item 6, decluttering; permanent). Phone cockpit
   only. One badge lit: every red badge is a quiet lilac mark in its own place (no pulse) unless it wears data-ck-lit, which
   the cockpit gives the most useful one shown (paintBadges); the change is a 320 ms colour fade, in and out. The bouncing
   copies of the main button sit back at COPY_BACK_OPACITY (they already draw under it and smaller); they bounce, press and
   pay as before. */
const QUIET = '#6f68a0', QUIET_RING = '0 0 0 1.5px #c9c3e6';
export const LANE_P_CSS = `
html[data-phone-cockpit] .ck-badge, html[data-phone-cockpit] #ps-more, html[data-phone-cockpit] #ck-pills .dk-ready, html[data-phone-cockpit] #ck-shop .ck-shop-dot, html[data-phone-cockpit] .ck-new,
html[data-phone-cockpit] #ck-pills .dk-chip.ck-ready::before, html[data-phone-cockpit] #audio-toggle.ck-fold-dot::after { transition: background-color 320ms ease, box-shadow 320ms ease; }
html[data-phone-cockpit] .ck-tag.ready:not([data-ck-lit]) > .ck-badge { background: ${QUIET}; box-shadow: ${QUIET_RING}; animation: none; }
html[data-phone-cockpit] #ps-more:not([data-ck-lit]) { background: ${QUIET}; box-shadow: ${QUIET_RING}, 0 2px 4px #0006; animation: none; }
html[data-phone-cockpit] #ck-pills .dk-chip:not([data-ck-lit]) .dk-ready, html[data-phone-cockpit] #ck-pills .dk-chip.ck-ready:not([data-ck-lit])::before { background: ${QUIET}; box-shadow: ${QUIET_RING}; }
html[data-phone-cockpit] #ck-shop:not([data-ck-lit]) .ck-shop-dot { background: ${QUIET}; box-shadow: ${QUIET_RING}; }
html[data-phone-cockpit] #audio-toggle.ck-fold-dot:not([data-ck-lit])::after { background: ${QUIET}; box-shadow: ${QUIET_RING}; }
html[data-phone-cockpit] .ck-new:not([data-ck-lit]) { background: ${QUIET}; box-shadow: ${QUIET_RING}; }
html[data-phone-cockpit] [data-stray] { opacity: ${COPY_BACK_OPACITY}; }
`;

/** Builds the cockpit on the page. shell: ui/phone-shell.js (the Shop sheet, the counter fit); prefs: { read(), write(v) }
 *  for Heads Up and the open mode; blur: the glass's backdrop blur in px (ui/perf.js heat-glassBlur, 0 = none).
 *  glass, autoOpen, fitOnce, tweens: the bench's switches (ui/perf.js heat-ckGlass, -ckAutoOpen, -ckFitOnce, -ckTweens). */
export function createCockpit({ doc, win = doc.defaultView, shell = null, prefs = null, blur = 10, glass = true, autoOpen = true, fitOnce = false, tweens = true, safariPinch = 'always', btnScale = BTN_SCALE, now = () => win.performance.now(), stripStore = null, quizStore = null, gate = autoGate }) {
  /* stripStore (lane T): { read(), write(v), seed() } keeps the strip's order with the run (ui/app.js, phoneLayouts
     STRIP_ORDER_KEY); without it the order lives only as long as the page */
  const root = doc.documentElement, body = doc.body;
  body.classList.add('phone-cockpit');
  root.setAttribute('data-phone-cockpit', '');
  root.setAttribute('data-safari-pinch', SAFARI_PINCH_MODES.includes(safariPinch) ? safariPinch : 'always');
  if (!doc.getElementById('ck-css')) { const st = doc.createElement('style'); st.id = 'ck-css'; st.textContent = COCKPIT_CSS; doc.head.appendChild(st); }
  if (!doc.getElementById('ck-s-css')) { const st = doc.createElement('style'); st.id = 'ck-s-css'; st.textContent = LANE_S_CSS; doc.head.appendChild(st); }
  if (!doc.getElementById('ck-p-css')) { const st = doc.createElement('style'); st.id = 'ck-p-css'; st.textContent = LANE_P_CSS; doc.head.appendChild(st); }   // lane P
  const $ = (id) => doc.getElementById(id);
  let opts = cockpitPrefs(safe(() => prefs?.read?.()));
  function safe(fn) { try { return fn(); } catch { return null; } }

  /* ---- the strip: Shop fixed, the pills scroll ---- */
  const strip = doc.createElement('nav'); strip.id = 'ck-strip'; strip.setAttribute('aria-label', 'Your things');
  const shopBtn = doc.createElement('button'); shopBtn.type = 'button'; shopBtn.id = 'ck-shop'; shopBtn.setAttribute('aria-expanded', 'false');
  shopBtn.innerHTML = '<svg viewBox="0 0 64 64" aria-hidden="true"><circle cx="32" cy="32" r="26" fill="#fff4cc" stroke="#3a2a12" stroke-width="4"/><path d="M32 14a18 18 0 1 0 18 18" fill="none" stroke="#3a2a12" stroke-width="4" stroke-linecap="round"/><path d="M32 22a10 10 0 1 0 10 10" fill="none" stroke="#3a2a12" stroke-width="4" stroke-linecap="round"/></svg>';
  shopBtn.append(COCKPIT_COPY.shop);
  /* round six: the Shop is the customisation shop; it stands in the strip only once something is in it (shopState) */
  const shopDot = doc.createElement('span'); shopDot.className = 'ck-shop-dot'; shopDot.hidden = true; shopDot.setAttribute('aria-hidden', 'true');
  shopBtn.appendChild(shopDot);
  shopBtn.hidden = !!shell?.shopState;
  const pills = doc.createElement('div'); pills.id = 'ck-pills'; pills.setAttribute('data-dock-scroll', '');
  strip.append(shopBtn, pills);
  body.appendChild(strip);
  shopBtn.addEventListener('click', () => { shell?.toggleShop?.(); shopBtn.setAttribute('aria-expanded', String(shell?.open === 'shop')); });

  /* ---- Tidy in the controls row, beside the lock ---- */
  const controls = $('game-controls');
  const tidyBtn = doc.createElement('button'); tidyBtn.type = 'button'; tidyBtn.id = 'ck-tidy'; tidyBtn.textContent = COCKPIT_COPY.tidy; tidyBtn.title = COCKPIT_COPY.tidyTitle;
  if (controls) controls.insertBefore(tidyBtn, $('audio-controls') || null);
  tidyBtn.addEventListener('click', () => tidy());

  /* ---- lane T (2026-12-01, FIX-BRIEF call 6): the top row's other buttons, pressed from the chevron's dropdown ----
   * Each stand-in copies its button's picture, word, state and red dot, and presses the real button (which stays in the
   * row, hidden on the phone). The chevron wears a red dot while a folded button does. */
  let foldRow = null;
  /* feedback round 1, item 5: Tidy is a word with no picture of its own; it takes a glyph in the HUD's emoji face */
  const FOLD_GLYPH = { 'ck-tidy': '\u{1F9F9}' };
  const foldWord = (id, src) => (id === 'ck-tidy' ? src.textContent.trim() : id === 'dock-lock' ? src.getAttribute('aria-label') || '' : src.title || src.getAttribute('aria-label') || '');
  function syncFold() {
    const panel = $('audio-mixer'); if (!panel) return;
    if (!foldRow) {
      foldRow = doc.createElement('div'); foldRow.id = 'ck-fold'; foldRow.setAttribute('role', 'group');
      for (const id of FOLD_IDS) {
        const p = doc.createElement('button'); p.type = 'button'; p.dataset.for = id; p.hidden = true;
        p.innerHTML = '<span class="ck-fold-i"></span><span class="ck-fold-w"></span>';
        p.addEventListener('click', () => pressFolded(id));
        foldRow.appendChild(p);
      }
      panel.insertBefore(foldRow, panel.firstChild);
    }
    let dot = false;
    for (const p of foldRow.children) {
      const id = p.dataset.for, src = $(id);
      const off = !src || src.hidden;
      if (p.hidden !== off) p.hidden = off;
      if (off) continue;
      const art = src.firstElementChild ? src.innerHTML.replace(/\sid="[^"]*"/g, '') : (FOLD_GLYPH[id] || '');
      if (p.ckArt !== art) { p.ckArt = art; p.firstElementChild.innerHTML = art; }
      const word = foldWord(id, src);
      if (p.lastElementChild.textContent !== word) p.lastElementChild.textContent = word;
      const pressed = src.getAttribute('aria-pressed');
      if (pressed == null) { if (p.hasAttribute('aria-pressed')) p.removeAttribute('aria-pressed'); } else if (p.getAttribute('aria-pressed') !== pressed) p.setAttribute('aria-pressed', pressed);
      if (p.disabled !== !!src.disabled) p.disabled = !!src.disabled;
      const label = src.getAttribute('aria-label') || word;
      if (p.getAttribute('aria-label') !== label) p.setAttribute('aria-label', label);
      if (src.querySelector('.sb-new:not([hidden])')) dot = true;
    }
    const tg = $('audio-toggle');
    if (tg && tg.classList.contains('ck-fold-dot') !== dot) tg.classList.toggle('ck-fold-dot', dot);
    paintMixIcons(panel);
  }
  /* ---- feedback round 1, item 5 (2026-12-01, owner: "mini icons next to the drop down menu on the audio button on the
   * HUD, so its understandable at a glance"): the volume row takes the mute button's own speaker, each sound row the
   * picture of the unlock that plays it (the same art as its shop tile and strip pill), else a note glyph. The icon is
   * a sibling of the row's label (the mixer rewrites the label's text on every paint). ---- */
  const soundOwnerOf = (id) => { for (const [o, set] of soundOwners) if (set.has(id) && BY_ID[o]) return o; return BY_ID[id] ? id : ''; };
  function mixIcon(row, key, fill) {
    if (row.ckMixIcon === key) return;
    row.ckMixIcon = key;
    row.classList.add('ck-mix-row');
    let i = row.querySelector(':scope > .ck-mix-i');
    if (!i) { i = doc.createElement('span'); i.className = 'ck-mix-i'; i.setAttribute('aria-hidden', 'true'); row.insertBefore(i, row.firstChild); }
    i.replaceChildren();
    fill(i);
  }
  function paintMixIcons(panel) {
    const master = panel.querySelector('.mix-master'), speaker = $('audio-mute')?.innerHTML || '';
    if (master && speaker) mixIcon(master, speaker, (i) => { i.innerHTML = speaker; });
    for (const row of panel.querySelectorAll('#audio-sources > .mix-row')) {
      const owner = soundOwnerOf(row.dataset.audioSource || '');
      mixIcon(row, owner || '-', (i) => { try { if (owner) { i.appendChild(iconFor(doc, BY_ID[owner])); return; } } catch { /* no art: the note */ } i.textContent = '\u{1F3B5}'; });
    }
  }
  /** A stand-in pressed: the real button is pressed, and the dropdown closes unless it was the layout lock. */
  function pressFolded(id) {
    const src = $(id);
    if (!src || src.disabled) return;
    src.click();
    if (id !== 'dock-lock') { const tg = $('audio-toggle'); if (tg?.getAttribute('aria-expanded') === 'true') tg.click(); }
    syncFold();
  }
  $('audio-toggle')?.addEventListener('click', () => syncFold(), true);

  /* ---- lane T (2026-12-01, FIX-BRIEF calls 4 and 6): the strip's order ----
   * A new tile enters on the left, the most recent first; the player's order is kept with the run (stripStore) and comes
   * back on a reload; nothing in the strip changes order while a finger is on it or just above it (a change waits for
   * the tick after it lifts). A strip scrolled away from its start holds still on screen when a tile arrives. */
  const fingersNear = new Map();   // touch pointers down now: id -> { x, y }
  let lastNear = -Infinity, stripDirty = false, savedStrip = null, stripSeed, stripLoaded = false, arrivals = 0;
  const arrivalOf = new WeakMap();
  const chipsNow = () => [...pills.children].filter((c) => c.classList?.contains('dk-chip'));
  /** Each tile's key (its owner, numbered when one owner has two), counted in the order they arrived. */
  function stripKeys(list = chipsNow()) {
    for (const c of list) if (!arrivalOf.has(c)) arrivalOf.set(c, arrivals++);
    const byArrival = [...list].sort((a, b) => arrivalOf.get(a) - arrivalOf.get(b));
    const n = new Map(), keyOf = new Map();
    for (const c of byArrival) {
      const base = c.dataset.fzOwner || c.querySelector('.dk-label')?.textContent?.trim() || 'tile';
      const i = n.get(base) || 0; n.set(base, i + 1);
      keyOf.set(c, i ? `${base}#${i}` : base);
    }
    return { byArrival, keyOf };
  }
  function readStrip() {
    const seed = safe(() => stripStore?.seed?.());
    if (!stripLoaded || seed !== stripSeed) { stripLoaded = true; stripSeed = seed; savedStrip = savedOrderFor(safe(() => stripStore?.read?.()), seed); }
    return savedStrip;
  }
  function saveStrip(keyOf) {
    const next = mergeOrder(chipsNow().map((c) => keyOf.get(c)), readStrip());
    if (JSON.stringify(next) === JSON.stringify(savedStrip)) return;
    savedStrip = next;
    safe(() => stripStore?.write?.({ seed: stripSeed ?? null, order: next }));
  }
  /** Puts the tiles in `want` order with as few moves as it takes. */
  function placeChips(want) {
    let cur = chipsNow();
    for (let i = 0; i < want.length; i++) if (cur[i] !== want[i]) { pills.insertBefore(want[i], cur[i] || null); cur = chipsNow(); }
  }
  const stripQuiet = () => stripCalm({ fingers: [...fingersNear.values()], stripTop: lay.rects.strip.y, lastNear, t: now() });
  function sortStrip() {
    if (drag) return;   // a drag lays out its own order and saves it when it lands
    if (!stripQuiet()) { stripDirty = true; return; }
    stripDirty = false;
    const list = chipsNow(), { byArrival, keyOf } = stripKeys(list);
    const chipOf = new Map(byArrival.map((c) => [keyOf.get(c), c]));
    const want = stripOrder(byArrival.map((c) => keyOf.get(c)), readStrip()).map((k) => chipOf.get(k));
    if (want.some((c, i) => list[i] !== c)) {
      // a tile that is new to the strip shows: the strip goes back to its start, where it entered (never under a finger)
      const fresh = want.some((c) => !(savedStrip || []).includes(keyOf.get(c)));
      placeChips(want);
      if (fresh && pills.scrollLeft > 0) pills.scrollLeft = 0;
    }
    saveStrip(keyOf);
  }
  if (win.MutationObserver) new win.MutationObserver(() => sortStrip()).observe(pills, { childList: true });
  const nearStrip = (y) => y >= lay.rects.strip.y - NEAR_PX;
  const fingerSeen = (ev) => {
    if (ev.pointerType !== 'touch' && ev.pointerType !== 'pen') return;
    if (ev.type === 'pointerup' || ev.type === 'pointercancel') { if (fingersNear.has(ev.pointerId) || nearStrip(ev.clientY)) lastNear = now(); fingersNear.delete(ev.pointerId); return; }
    if (ev.type === 'pointermove' && !fingersNear.has(ev.pointerId)) return;
    fingersNear.set(ev.pointerId, { x: ev.clientX, y: ev.clientY });
    if (nearStrip(ev.clientY)) lastNear = now();
  };
  for (const type of ['pointerdown', 'pointermove', 'pointerup', 'pointercancel']) doc.addEventListener(type, fingerSeen, true);

  /* ---- lane T (2026-12-01, FIX-BRIEF call 6): the rearrange mode, like the iPhone home screen ----
   * A press held on a tile (ARRANGE_HOLD_MS) opens its volume card as before (ui/dock-volume.js, owner 2026-11-29); a tile
   * with no sound, a press held on past ARRANGE_LONG_MS, or a finger that moves after the hold enters the mode: the
   * tiles wiggle, the device buzzes where it can, and the held tile follows the finger to its new place. In the mode a
   * tile drags at once, a tap on a tile does nothing, and a tap anywhere else (or ARRANGE_IDLE_MS untouched) ends it.
   * A second finger (a pinch), the pause card and an opened sheet end it too. */
  let arranging = false, press = null, drag = null, arrangeTimer = 0, swallowAt = -1e9;
  const tileOf = (ev) => { const c = ev.target?.closest?.('.dk-chip'); return c && pills.contains(c) ? c : null; };
  const volumeUp = () => { const v = $('dock-vol'); return !!v && !v.hidden; };
  function enterArrange() {
    if (arranging) return;
    arranging = true; root.setAttribute('data-ck-arrange', '');
    const vol = $('dock-vol'); if (vol && !vol.hidden) vol.hidden = true;   // a volume card the hold opened goes; it never comes back by itself
    try { win.navigator?.vibrate?.(ARRANGE_BUZZ_MS); } catch { /* no vibration here */ }
    arrangeIdle();
  }
  function exitArrange() {
    if (!arranging && !drag) return;
    endDrag(true);
    arranging = false; root.removeAttribute('data-ck-arrange');
    win.clearTimeout(arrangeTimer);
    const vol = $('dock-vol'); if (vol && !vol.hidden) vol.hidden = true;   // a card a hold opened in the mode stays gone
  }
  function arrangeIdle() { win.clearTimeout(arrangeTimer); arrangeTimer = win.setTimeout(() => { if (drag) arrangeIdle(); else exitArrange(); }, ARRANGE_IDLE_MS); }
  function holdTick() {
    if (!press) return;
    const held = now() - press.t0, step = holdStep({ held, sound: volumeUp() });
    if (step === 'arrange') { press.fired = true; enterArrange(); return; }
    if (step === 'volume') press.fired = true;
    press.timer = win.setTimeout(holdTick, Math.max(10, (step === 'volume' ? ARRANGE_LONG_MS : ARRANGE_HOLD_MS + 40) - held));
  }
  function dropPress() { if (press) { win.clearTimeout(press.timer); press = null; } }
  function startDrag(c, ev, fromX = ev.clientX) {
    endDrag(true);
    const list = chipsNow(), r = c.getBoundingClientRect();
    drag = { chip: c, id: ev.pointerId, grab: fromX - r.left, order: list, idx: list.indexOf(c), tx: 0 };
    c.classList.add('ck-lift');
    try { c.setPointerCapture?.(ev.pointerId); } catch { /* a synthetic or lost pointer */ }
    list.forEach((el, i) => { el.style.order = String(i); });
    arrangeIdle();
  }
  function moveDrag(ev) {
    const d = drag; if (!d) return;
    if (ev.cancelable) ev.preventDefault();
    const pr = pills.getBoundingClientRect();
    if (ev.clientX < pr.left + 28) pills.scrollLeft -= 8; else if (ev.clientX > pr.right - 28) pills.scrollLeft += 8;
    const others = d.order.filter((el) => el !== d.chip);
    const i = dropIndex(others.map((el) => { const b = el.getBoundingClientRect(); return b.left + b.width / 2; }), ev.clientX);
    if (i !== d.idx) { d.idx = i; d.order = [...others.slice(0, i), d.chip, ...others.slice(i)]; d.order.forEach((el, k) => { el.style.order = String(k); }); }
    const slot = d.chip.getBoundingClientRect().left - d.tx;
    d.tx = Math.round(ev.clientX - d.grab - slot);
    d.chip.style.transform = `translateX(${d.tx}px)`;
    arrangeIdle();
  }
  function endDrag(cancelled = false) {
    const d = drag; if (!d) return;
    drag = null;
    d.chip.classList.remove('ck-lift'); d.chip.style.transform = '';
    try { if (d.chip.hasPointerCapture?.(d.id)) d.chip.releasePointerCapture(d.id); } catch { /* gone */ }
    const want = cancelled ? chipsNow() : d.order;
    for (const el of chipsNow()) el.style.order = '';
    placeChips(want);
    swallowAt = now();
    saveStrip(stripKeys().keyOf);
  }
  doc.addEventListener('pointerdown', (ev) => {
    if (ev.button > 0) return;
    const c = tileOf(ev);
    if (!c) { if (arranging && !ev.target?.closest?.('#ck-pills')) exitArrange(); return; }
    if (pinch) return;
    if (arranging) { startDrag(c, ev); return; }
    if (ev.pointerType !== 'touch' && ev.pointerType !== 'pen') return;
    dropPress();
    press = { chip: c, id: ev.pointerId, x: ev.clientX, y: ev.clientY, t0: now(), fired: false, timer: 0 };
    press.timer = win.setTimeout(holdTick, ARRANGE_HOLD_MS + 40);
  }, true);
  doc.addEventListener('pointermove', (ev) => {
    if (drag && ev.pointerId === drag.id) { moveDrag(ev); return; }
    if (!press || ev.pointerId !== press.id) return;
    const far = Math.hypot(ev.clientX - press.x, ev.clientY - press.y);
    if (!press.fired) { if (far > 10) dropPress(); return; }   // a swipe before the hold is the strip's own scroll
    if (far > ARRANGE_DRAG_SLOP) { const p = press; dropPress(); enterArrange(); startDrag(p.chip, ev, p.x); moveDrag(ev); }
  }, true);
  const pressUp = (ev) => {
    if (drag && ev.pointerId === drag.id) endDrag(ev.type !== 'pointerup');
    if (press && ev.pointerId === press.id) { if (press.fired) swallowAt = now(); dropPress(); }
  };
  doc.addEventListener('pointerup', pressUp, true);
  doc.addEventListener('pointercancel', pressUp, true);
  // after a hold or a drag, and on any tile in the mode, the tap that follows is not a show-or-hide
  pills.addEventListener('click', (ev) => { if (tileOf(ev) && (arranging || now() - swallowAt < 500)) { ev.preventDefault(); ev.stopImmediatePropagation(); } }, true);
  // a held or dragged tile never scrolls the strip under it
  pills.addEventListener('touchmove', (ev) => { if ((drag || press?.fired) && ev.cancelable) ev.preventDefault(); }, { passive: false });

  /* ---- the scrim under the cockpit on busy backgrounds ---- */
  const scrim = doc.createElement('div'); scrim.id = 'ck-scrim'; scrim.hidden = true; scrim.setAttribute('aria-hidden', 'true');
  ($('world') || body).appendChild(scrim);
  /* round sixteen: the Mystery Boxes lie on the page in a layer of their own, over the objects, the pile's card, the
     banners and an opened toy's dim (#l-side 69), under the toasts' cards, the tips, the pause card and the top row */
  const boxLayer = doc.createElement('div'); boxLayer.id = 'ck-boxes'; boxLayer.className = 'layer';
  ($('world') || body).appendChild(boxLayer);
  /* lane S: the deck's band, drawn nowhere (a box lands under it) */
  const deckMark = doc.createElement('div'); deckMark.id = 'ck-deck'; deckMark.setAttribute('aria-hidden', 'true');
  body.appendChild(deckMark);
  /* the dim under an opened toy, in the same stacking context as the toys (#l-side) */
  const dim = doc.createElement('div'); dim.className = 'ck-dim'; dim.setAttribute('aria-hidden', 'true');
  if (glass) ($('l-side') || body).appendChild(dim);   // after the two rails: app.js reads them as l-side's first two children
  /* lane T (FIX-BRIEF call 4): the one X of whatever is open, outside the toy (placeX puts it on the corner where the toy
     lands), so it never travels with the toy's open or fold tween */
  const xBtn = doc.createElement('button'); xBtn.type = 'button'; xBtn.id = 'ck-xfix'; xBtn.className = 'ck-x';
  xBtn.setAttribute('aria-label', COCKPIT_COPY.fold); xBtn.innerHTML = X_SVG;
  xBtn.addEventListener('click', (ev) => { ev.stopPropagation(); if (openS) closeOpen(openS, false); });
  ($('l-side') || body).appendChild(xBtn);

  /* ---- round thirteen: which floaters answer a tap (they go back under the objects; the phrases stay over them) ----
   * Hectic-run round (2026-11-30, handoff-1130/tc-beta-perf PLAN.md lane B point 1): the mutation callback reads no
   * style. It collects the top-level floaters that changed and sorts each once, in the next frame, every read first and
   * then the writes. A floater that already has its tier is sorted again only when something new was added under it:
   * a bouncing copy re-mirroring the button's face (the same element taken out and put back) asks for nothing. */
  watchFloaters();
  function watchFloaters() {
    const layer = $('l-floaters'); if (!layer || !win.MutationObserver) return;
    const taps = (el) => {
      const nodes = [el, ...el.querySelectorAll('*')].slice(0, 200);
      return nodes.some((n) => safe(() => win.getComputedStyle(n).pointerEvents) !== 'none');
    };
    const settled = (el) => el.parentNode !== layer || !!el.getAttribute('data-ck-tier')?.startsWith('tap');   // once a tap, always a tap
    const pending = new Set();
    let queued = false;
    function flush() {
      queued = false;
      const todo = [...pending].filter((el) => !settled(el));
      pending.clear();
      const tiers = todo.map((el) => floaterTier({ tappable: taps(el), z: parseInt(el.style.zIndex, 10) || 0 }));   // the reads
      todo.forEach((el, i) => { if (el.getAttribute('data-ck-tier') !== tiers[i]) el.setAttribute('data-ck-tier', tiers[i]); });
    }
    const later = () => { if (queued) return; queued = true; if (win.requestAnimationFrame) win.requestAnimationFrame(flush); else win.setTimeout(flush, 16); };
    for (const c of layer.children) pending.add(c);
    flush();
    const shape = (n) => n.tagName + '.' + (n.getAttribute('class') || '');
    new win.MutationObserver((list) => {
      const under = new Map();   // a top-level floater with a tier -> the shapes of the elements added and removed under it
      for (const m of list) {
        if (m.target === layer) { for (const a of m.addedNodes) if (a.nodeType === 1) pending.add(a); continue; }
        let n = m.target;
        while (n && n.parentNode !== layer) n = n.parentNode;
        if (!n || settled(n)) continue;
        if (!n.hasAttribute('data-ck-tier')) { pending.add(n); continue; }
        let c = under.get(n); if (!c) under.set(n, c = { added: [], removed: [] });
        for (const a of m.addedNodes) if (a.nodeType === 1) c.added.push(shape(a));
        for (const r of m.removedNodes) if (r.nodeType === 1) c.removed.push(shape(r));
      }
      for (const [el, c] of under) if (!sameMirror(c.added, c.removed)) pending.add(el);
      if (pending.size) later();
    }).observe(layer, { childList: true, subtree: true });
  }

  /* ---- EMI wakes her buttons for 4 s when tapped ---- */
  let emiTimer = 0;
  doc.addEventListener('pointerdown', (ev) => {
    const xe = ev.target?.closest?.('.xe'); if (!xe) return;
    xe.setAttribute('data-ck-awake', ''); win.clearTimeout(emiTimer);
    emiTimer = win.setTimeout(() => xe.removeAttribute('data-ck-awake'), 4000);
  }, true);

  /* ---- geometry ---- */
  const probe = doc.createElement('div'); probe.setAttribute('aria-hidden', 'true');
  probe.style.cssText = 'position:fixed;left:0;top:0;width:0;height:0;visibility:hidden;pointer-events:none;padding:env(safe-area-inset-top,0px) env(safe-area-inset-right,0px) env(safe-area-inset-bottom,0px) env(safe-area-inset-left,0px)';
  body.appendChild(probe);
  let banners = 0;
  /* the viewport from ui/perf.js viewSize() (no layout read), or the given window's own numbers when it is not this page's */
  const view = () => (typeof window !== 'undefined' && win === window ? viewSize() : { w: win.innerWidth || 0, h: win.innerHeight || 0 });
  view();   // its resize hooks go in before this cockpit's own, so a resize handler here reads the new size
  let lay = layoutFor({ W: view().w, H: view().h });
  /* Hectic-run round (2026-11-30): every read first (the safe-area probe, the counter block, the button), then the root
   * properties, each written only when it changed. The button is read again after the writes only when the main zone
   * moved, since its size follows the zone (#btn-zone takes --ck-main-w and -h): the rare case keeps the old order. */
  /* measure(): now, with fresh reads (a resize, the first fit); the slow tick reads through frameRect (this frame's rect
     when the frame already took one) */
  const measure = () => applyGeometry(readGeometry(true));
  function readGeometry(fresh = false) {
    const cs = win.getComputedStyle?.(probe);
    const px = (v) => parseFloat(v) || 0;
    const inset = cs ? { top: px(cs.paddingTop), right: px(cs.paddingRight), bottom: px(cs.paddingBottom), left: px(cs.paddingLeft) } : {};
    // the counter block's real bottom: the counter and the HUD lines under it (per second, Level and Collect)
    let hud = 0;
    for (const id of ['counter', 'l-meters']) { const el = $(id), r = el && safe(() => untilt(el, fresh)); if (r && r.height) hud = Math.max(hud, r.bottom); }   // as laid out: Page Tilt moves no slot (ui/perf.js untilt)
    const b = $('btn');
    return { inset, hud, b, bw: b?.offsetWidth || 0, bh: b?.offsetHeight || 0 };
  }
  /** Lane T (FIX-BRIEF call 4): the X's corner, the top right corner of the open toy where it LANDS (its laid-out box,
   *  written once per layout), never where a tween or a tag has it on the way: it appears there at once and stays while
   *  the toy stays; it goes the moment the toy folds. Kept on screen, XFIX.right in from the right edge at most. */
  let xFor = null, xSeq = 0, xWaitT = 0;
  function placeX(s) {
    if (openS !== s) return;
    // a fresh open: the X waits out the open motion and the toy's first settling layouts, then shows where it stays
    if (xFor !== s || xSeq !== s.ckXSeq) {
      xFor = s; xSeq = s.ckXSeq;
      root.setAttribute('data-ck-x-wait', ''); win.clearTimeout(xWaitT);
      xWaitT = win.setTimeout(() => root.removeAttribute('data-ck-x-wait'), XFIX.wait);
    }
    const w = parseFloat(s.root.style.width) || s.root.offsetWidth || 0;
    const left = Math.max(4, Math.min(win.innerWidth - XFIX.right - XFIX.size, Math.round(s.x + w - XFIX.size + 10)));
    setVar(root.style, '--ck-x-left', left + 'px');
    setVar(root.style, '--ck-x-top', Math.max(4, Math.round(s.y - 10)) + 'px');
  }
  function applyGeometry({ inset, hud, b, bw, bh }) {
    const { w: W, h: H } = view();
    // round five follow-up: the second banner has no row of its own (it takes turns with the first in the bottom spot,
    // placeBanners), so the slots always start right under the power-up strip and keep the props whole
    const next = layoutFor({ W, H, inset, secondBanner: false, hud });
    const changed = JSON.stringify(next.rects) !== JSON.stringify(lay.rects);
    lay = next;
    const m = lay.rects.main;
    const st = root.style;
    let moved = setVar(st, '--ck-main-x', m.x + 'px'); moved = setVar(st, '--ck-main-y', m.y + 'px') || moved;
    moved = setVar(st, '--ck-main-w', m.w + 'px') || moved; moved = setVar(st, '--ck-main-h', m.h + 'px') || moved;
    /* the main button: round fourteen filled its zone; round fifteen draws it at btnScale of that (heat-btnScale, 1 = the
       old size), never under BTN_MIN_PX. #btn-wrap scales about its centre, so the centre stays where it was */
    if (moved && b) { bw = b.offsetWidth; bh = b.offsetHeight; }
    if (b && bw) {
      const fill = Math.max(0.8, Math.min(2.2, (m.w - 10) / bw, (m.h - 20) / bh));
      const k = mainButtonK({ fill, scale: btnScale, w: bw, h: bh });
      setVar(st, '--ps-btn-k', String(k));
    }
    setVar(st, '--ck-strip-h', (H - lay.rects.strip.y) + 'px');
    markDeck(st);
    return changed;
  }
  measure();

  /* ---- objects ---- */
  const list = new Set();
  const queue = createOpenQueue({ foldMs: foldMsFor });   // feedback round 1, item 8: the Toy Box folds after its longer window
  let dock = null;          // the dock's hooks: { paint(s), save(s), hide(s, on), markNew(s), locked() }
  let cardBig = false;      // a big pile card shows where an opened toy would stand: no toy opens meanwhile
  let btnSeen = [];          // lane S: the main button's drawn top, the last three slow-tick readings (buttonTop)
  const mainY = () => buttonTop(lay, btnSeen);
  let deckBusy = false;     // lane S: a small pile card stands in the deck's centre, so the banners wait their turn
  let openS = null;         // the toy opened on the glass or the skill toy grown (one at a time)
  /* Feedback round 2, item D: the toy opened on the glass holds the page's spacing gate while it is open, however it
   * opened; the line opens a toy by itself only when the gate lets it. */
  let gateToy = null;
  const gateSync = () => {
    const cur = openS?.ckOpen ? 'toy:' + idOf(openS) : null;
    if (cur === gateToy) return;
    if (gateToy) gate?.closed(gateToy);
    if (cur) gate?.opened(cur);
    gateToy = cur;
  };
  const idOf = (s) => s.serial;
  const byId = (id) => [...list].find((s) => idOf(s) === id) || null;
  const touch = (s) => { s.ckTouched = now(); };
  const managed = (s) => !s.anchor && !s.door;
  function stateOf(s) {
    if (s.ck.docked) return 'docked';
    if (s.ckBig) return 'big';   // round four: an alive or passive object pinched open
    if (s.ck.freeW > 0 && freeSizes(s.ckKind)) return 'free';   // round seven: left at a size between rest and big
    if (s.ckKind === 'timed') return timedView({ headsUp: opts.headsUp, open: s.ckOpen });
    if (s.ckKind === 'skill') return skillView({ grown: s.ckGrown });
    return 'prop';
  }
  const ownerOf = (s) => s.owner || s.root?.dataset?.fzOwner || '';
  const roleOf = (s) => s.phone?.role || '';
  const onScreen = () => [...list].filter((s) => managed(s) && !s.ck.docked).map((s) => ({ id: idOf(s), kind: s.ckKind, state: stateOf(s), slot: s.ck.home, touched: s.ckTouched || 0, role: roleOf(s), home: homeOf({ owner: ownerOf(s), role: roleOf(s) }) }));
  const aspectOf = (s) => (s.phone?.aspect > 0 ? s.phone.aspect : s.ckNatH > 0 ? s.ckNatW / s.ckNatH : 0);

  /** Finds it a place: its slot (docking others to make room when the player asked for it), a tag, or the strip. */
  function place(s, { force = false, fresh = false } = {}) {
    if (s.ckKind === 'timed' && opts.headsUp) { s.ck.home = null; s.ck.docked = false; tagIndex(s); return true; }
    const others = onScreen().filter((i) => i.id !== idOf(s));
    const r = admit(others, { id: idOf(s), kind: s.ckKind, aspect: aspectOf(s), owner: ownerOf(s), role: roleOf(s) }, { rects: lay.rects, force, limit: LIMIT });
    for (const id of r.dock || []) { const o = byId(id); if (o) { dockIt(o, { quiet: true }); o.ckBumped = true; } }
    if (r.strip) {
      s.ck.home = null; s.ck.docked = true;
      if (fresh) dock?.markNew?.(s);
      return false;
    }
    s.ck.home = r.slot; s.ck.docked = false;
    spawnSpot(s);   // feedback round 1, item 11
    // NEW: one purchase of the last 30 s of play, gone on first touch; a burst of grants or a load shows none
    if (fresh) { s.ckNew = true; s.ckNewAt = now(); freshBurst.push(s); }
    return true;
  }
  const freshBurst = [];
  /** Feedback round 1, item 11: the boxes on the glass as last laid out (put caches each size; no layout read), opened
   *  toys aside (they fold back), and the clear spot a newcomer takes when its slot is not clear (cockpit-rules freeSpot).
   *  A spot already kept for it (the player's drag, or an earlier pick) wins; only the newcomer moves. */
  const takenBoxes = (but = null) => [...list].filter((o) => o !== but && managed(o) && o.ck && !o.ck.docked && o.ckWH && !isExpanded(stateOf(o)))
    .map((o) => ({ x: o.x, y: o.y, w: o.ckWH[0], h: o.ckWH[1] }));
  /** Lane P: the toys on the glass as last laid out (put caches each size; no layout read), the ones the quiz keeps clear of. */
  const quizToys = () => [...list].filter((o) => managed(o) && o.ck && !o.ck.docked && o.ckWH && quizAvoids({ kind: o.ckKind, role: roleOf(o), state: stateOf(o) }))
    .map((o) => ({ x: o.x, y: o.y, w: o.ckWH[0], h: o.ckWH[1] }));
  function spawnSpot(s) {
    const st = stateOf(s), key = posKey(st);
    if ((st !== 'prop' && st !== 'small') || s.ck.pos?.[key]) return;
    const rect = lay.rects[s.ck.home]; if (!rect) return;
    const a = aspectOf(s), natW = s.ckNatW || s.defaultW || 220, natH = s.ckNatH || (a > 0 ? natW / a : natW);
    const want = fitWhole(rect, natW, natH, { minW: s.phone?.minW > 0 ? s.phone.minW * lay.sx : 0 });
    const m = lay.rects.main, top = mainY();
    const spot = freeSpot(want, takenBoxes(s), { W: win.innerWidth, top: Math.min(lay.rects.L1.y, lay.rects.C1.y, lay.rects.R1.y), bottom: lay.rects.strip.y,
      avoid: [{ x: m.x, y: top, w: m.w, h: m.y + m.h - top }, deckParts(lay).deck] });
    if (spot) s.ck.pos = { ...s.ck.pos, [key]: toRef([spot.x, spot.y], lay) };
  }
  function tagIndex(s) {
    if (Number.isInteger(s.ckTag)) return s.ckTag;
    const fixed = TAG_ORDER.indexOf(ownerOf(s));
    if (fixed >= 0) { s.ckTag = fixed; return fixed; }
    const used = new Set([...list].filter((o) => o !== s && Number.isInteger(o.ckTag) && !o.ck.docked).map((o) => o.ckTag));
    let i = TAG_ORDER.length; while (used.has(i)) i++;
    s.ckTag = i; return i;
  }

  /* ---- painting one object ---- */
  function ensureTag(s) {
    if (!s.ckTagEl) {
      const t = doc.createElement('button'); t.type = 'button'; t.className = 'ck-tag'; t.setAttribute('data-ck-grip', '');
      t.setAttribute('aria-label', s.title || 'Toy');
      t.innerHTML = ringSvg + '<span class="ck-ico"></span><span class="ck-badge" data-seat-free aria-hidden="true"></span>';
      // the dock cancels touchstart on a surface it can move (a tag is one), so a finger tap brings no click: the release
      // that was no drag opens it, and the click a mouse still sends is not counted twice
      t.addEventListener('pointerup', (ev) => {
        if (ev.pointerType === 'mouse' || s.gesture?.held || s.gesture?.moved) return;
        s.ckTagAt = now(); tapTag(s);
      });
      t.addEventListener('click', (ev) => { if (ev.defaultPrevented || now() - (s.ckTagAt || -1e9) < 450) return; tapTag(s); });
      s.root.appendChild(t); s.ckTagEl = t;
    }
    // the item's clip art, from its pill (ui/context.js puts it there just after the dock adds the object)
    if (!s.ckIcon) {
      const ic = s.chip?.querySelector('.dk-i > *'), box = s.ckTagEl.querySelector('.ck-ico');
      if (ic) { box.replaceChildren(ic.cloneNode(true)); s.ckIcon = true; }
      else box.textContent = s.chip?.querySelector('.dk-i')?.textContent || '';
    }
    return s.ckTagEl;
  }
  function ensureGlass(s) {
    if (s.ckGlass || s.ckX) return;
    const g = glass ? doc.createElement('div') : null;   // heat-ckGlass=0: the toy stands with its X and no glass at all
    if (g) { g.className = 'ck-glass'; g.setAttribute('aria-hidden', 'true'); }
    const px = Number(blur) || 0;
    const f = px > 0 ? `blur(${px}px) saturate(1.1)` : 'none';
    if (g) { g.style.backdropFilter = f; g.style.webkitBackdropFilter = f; }
    // lane T (FIX-BRIEF call 4): no X of its own any more, the fixed one (#ck-xfix) says what it does for this toy
    xBtn.setAttribute('aria-label', s.ckKind === 'skill' ? COCKPIT_COPY.shrink : COCKPIT_COPY.fold);
    if (g) s.root.prepend(g);
    s.ckGlass = g; s.ckX = g ? null : xBtn;
  }
  function dropGlass(s) { s.ckGlass?.remove(); if (s.ckX && s.ckX !== xBtn) s.ckX.remove(); s.ckGlass = null; s.ckX = null; }
  /** How tall the body draws at zoom 1, children hanging below it included. Measured with the zoom taken off for the
   *  read (crash lane, 2026-11-29): WebKit and Chromium disagree about getBoundingClientRect under `zoom`, and dividing
   *  by the zoom fed every fit back into the next one. In WebKit the Trance frames shrank to zoom 0.00005 and were
   *  refitted every frame; in Chromium they swung between two sizes every frame. At zoom 1 both engines read the same. */
  function natural(s) {
    const z0 = s.body.style.zoom;
    if (z0) s.body.style.zoom = '';
    const a = s.body.getBoundingClientRect();
    let bottom = a.bottom, right = a.right;
    for (const c of s.body.children) { const r = c.getBoundingClientRect(); if (r.height) { bottom = Math.max(bottom, r.bottom); right = Math.max(right, r.right); } }
    if (z0) s.body.style.zoom = z0;
    return { w: Math.max(0, right - a.left), h: Math.max(0, bottom - a.top) };
  }
  /** Writes the dock's zoom on an object's body only when it really changes (more than FIT_EPS), and at most
   *  FIT_MAX times a second for one fit (state, slot, size): a fit that keeps moving whatever the engine reports holds
   *  its last zoom instead of refitting every frame. fitOnce (bench switch heat-ckFitOnce=1) holds it after the first
   *  write. Answers the zoom in force. */
  function fitZoom(s, k, key) {
    if (s.ckFitKey !== key) { s.ckFitKey = key; s.ckFitLog = []; }
    const f = fitWrite({ cur: parseFloat(s.body.style.zoom), k, log: s.ckFitLog, t: now(), max: fitOnce ? 1 : FIT_MAX, windowMs: fitOnce ? Infinity : 1000 });
    s.ckFitLog = f.log;
    if (f.write) s.body.style.zoom = String(f.k);
    setInv(s.body, f.k);
    return f.k;
  }
  /** Lane T (FIX-BRIEF call 7): 1 / the dock's zoom on an object's body as --ck-inv, so its "via Scrolller" credit draws
   *  at a fixed size whatever the zoom (COCKPIT_CSS); none at zoom 1. Written only when it changes. */
  function setInv(el, k) {
    const v = k > 0 && Math.abs(k - 1) > 0.001 ? String(Math.round(1000 / k) / 1000) : '';
    if (el.style.getPropertyValue('--ck-inv') === v) return;
    if (v) el.style.setProperty('--ck-inv', v); else el.style.removeProperty('--ck-inv');
  }
  const posKey = (st) => (st === 'small' ? 'prop' : st);
  // round seven: props in the slots stay at z 50 or under, a free-sized object draws at 55, an opened toy's glass far above
  const PROP_Z_MAX = 50, FREE_Z = '55';
  const GLASS_Z = '2147480000', GLASS_STATES = new Set(['open', 'grown', 'big']);   // feedback round 1, item 9: the z paint gives the glass

  /* ---- motion: one-shot tweens on transform and opacity (TWEEN at the top) ---- */
  const reducedQ = safe(() => win.matchMedia?.('(prefers-reduced-motion: reduce)'));
  const moving = () => tweens && tweensOn({ reduced: !!reducedQ?.matches, gentle: !!body.classList?.contains('gentle') });
  const running = new WeakMap();
  /** Starts one tween on el, cancelling the one it had. Finite and unfilled: the live budget never holds it (it holds only
   *  endless loops) and it leaves nothing behind. */
  function tween(el, frames, opts) {
    if (!el) return null;
    running.get(el)?.cancel?.(); running.delete(el);
    if (typeof el.animate !== 'function' || !moving()) return null;
    try {
      const a = el.animate(frames, { iterations: 1, fill: 'none', ...opts });
      running.set(el, a);
      a.addEventListener?.('finish', () => { if (running.get(el) === a) running.delete(el); });
      return a;
    } catch { return null; }
  }
  const rectOf = (el) => { const b = el.getBoundingClientRect(); return { x: b.left, y: b.top, w: b.width, h: b.height }; };
  const TWEENED = new Set(['tag', 'open', 'small', 'grown', 'prop', 'big', 'free']);
  /** A closing glass runs back into its tag: a light frame of the glass (the toy itself is already folded) shrinks onto
   *  the tag while the tag settles with a small bounce. */
  function ghostInto(from, to) {
    if (!moving()) return;
    const box = { x: from.x - 12, y: from.y - 12, w: from.w + 24, h: from.h + 24 };
    const g = doc.createElement('div'); g.className = 'ck-ghost'; g.setAttribute('aria-hidden', 'true');
    g.style.left = Math.round(box.x) + 'px'; g.style.top = Math.round(box.y) + 'px';
    g.style.width = Math.round(box.w) + 'px'; g.style.height = Math.round(box.h) + 'px';
    body.appendChild(g);
    const a = tween(g, [{ transform: 'none', opacity: 1 }, { transform: flipFrom(to, box), opacity: 0.15 }],
      { duration: TWEEN.close, easing: 'cubic-bezier(.5,0,.75,.4)' });
    const gone = () => g.remove();
    if (a) { a.addEventListener?.('finish', gone); a.addEventListener?.('cancel', gone); } else gone();
    win.setTimeout(gone, TWEEN.close + 400);
  }
  /** What the eye sees when an object changes state: IN for a tag, a toy opening or growing; OUT back to it. */
  function motion(s, prev, st, before) {
    const r = s.root;
    if (st === 'tag') {
      if (prev === 'open' && before) {
        ghostInto(before, rectOf(r));
        tween(r, [{ transform: 'scale(.6)', opacity: 0 }, { transform: 'scale(1.1)', opacity: 1, offset: 0.6 }, { transform: 'none', opacity: 1 }],
          { duration: TWEEN.settle, delay: Math.round(TWEEN.close * 0.75), fill: 'backwards', easing: 'ease-out' });
      } else {
        // the spring pop of ui/juice.js (0.6 to 1, one overshoot, settles): gentle and reduced motion get a fade
        const sp = spawnFrames('pop');
        if (!tween(r, sp.frames, { duration: sp.ms, easing: sp.easing })) spawnIn(r, 'fade', { gentle: true });
      }
      return;
    }
    /* A new object that arrives in any other state (a prop on the pile, a small toy) pops into its place as well. */
    if (prev == null) {
      const sp = spawnFrames('pop');
      if (!tween(r, sp.frames, { duration: sp.ms, easing: sp.easing })) spawnIn(r, 'fade', { gentle: true });
      return;
    }
    if (!before) return;
    // round four: any rest state into its expanded one and back (open, grown, big), from wherever a pinch left it
    const grows = isExpanded(st) && !isExpanded(prev);
    const shrinks = !isExpanded(st) && isExpanded(prev);
    if (!grows && !shrinks) return;
    const after = rectOf(r);
    // lane S (call 3): an opening toy or skill toy grows from its tag lifted above the main button, never across it
    const from = grows && (st === 'open' || st === 'grown') ? tweenFrom(before, awayBottom(st)) : before;
    tween(r, [{ transform: flipFrom(from, after) }, { transform: 'none' }], { duration: grows ? TWEEN.open : TWEEN.close, easing: OVERSHOOT });
    if (st === 'open') tween(s.body, [{ opacity: 0 }, { opacity: 0, offset: 0.5 }, { opacity: 1 }], { duration: TWEEN.open, easing: 'linear' });
  }

  function paint(s) {
    if (!managed(s)) return;
    const st = stateOf(s), prev = s.ckLastSt;
    const before = prev !== st && TWEENED.has(prev) && TWEENED.has(st) && !s.gesture?.held ? rectOf(s.root) : null;
    // a pinch let go: the snap starts from where the fingers left it (measured above), then the object is laid out for real
    if (s.ckPinchHold) { s.ckPinchHold = false; s.root.style.transform = ''; s.root.style.transformOrigin = ''; }
    if (before && isExpanded(st) && !isExpanded(prev) && !(s.ckRestW > 0)) s.ckRestW = before.w;
    s.ckLastSt = st;
    const opens = prev !== st && isExpanded(st) && !isExpanded(prev);
    if (opens) { running.get(s.root)?.cancel?.(); running.delete(s.root); }   // lane S: keepWhole measures it for real
    layout(s, st);
    // lane S (call 3): drawn taller than its band (a wheel's credit line hangs under its stage), the smaller draw at once,
    // before the open tween, so it never stands on the main button while the slow tick learns it
    if (opens && s.ckAwayDue) { s.ckAwayDue = false; layout(s, st); }
    if (prev !== st) motion(s, prev, st, before);
  }
  function layout(s, st) {
    const r = s.root;
    r.dataset.phoneKind = s.ckKind;
    r.dataset.phoneState = st;
    s.chip?.classList.toggle('on', st !== 'docked');
    s.chip?.setAttribute('aria-pressed', String(st !== 'docked'));
    const hidden = st === 'docked';
    s.min = hidden; r.classList.toggle('min', hidden);
    r.classList.toggle('open', !hidden);
    r.setAttribute('aria-hidden', String(hidden));
    const folded = st === 'tag';
    // docked or folded to its tag, the toy draws nothing: it hears onMin(true) as it would minimized on a desktop
    if (!!s.ckOff !== (hidden || folded)) { s.ckOff = hidden || folded; dock?.hide?.(s, s.ckOff); }
    if (hidden) { dropGlass(s); return; }
    if (folded) {
      dropGlass(s);
      const t = ensureTag(s); t.hidden = false;
      const home = deckTagHome(tagIndex(s), lay);
      leanTag(s, tagIndex(s));
      put(s, st, home.x, home.y, TAG, TAG);
      r.style.width = TAG + 'px'; r.style.height = TAG + 'px';
      return;
    }
    if (s.ckTagEl) s.ckTagEl.hidden = true;
    r.style.height = '';
    const natW = s.defaultW || 220;
    // only a toy that fits itself (ui/unlocks/phone-toy.js phoneFit marks its root) goes without the dock's zoom; a
    // described object drawn in fixed pixels (A Window, theme panels) is zoomed whole like one with no descriptor
    const selfFit = s.phone?.aspect > 0 && (s.phone.fits === true || s.root.hasAttribute('data-phone-fit'));
    let natH;
    if (selfFit) {
      // the toy fits itself inside the width the dock gives its root: no dock zoom, no desktop width on the body
      if (s.body.style.zoom) s.body.style.zoom = '';
      setInv(s.body, 1);
      s.body.style.width = '100%';
      natH = natW / s.phone.aspect;
    } else {
      s.body.style.width = natW + 'px';
      natH = natural(s).h;
    }
    s.ckNatW = natW; s.ckNatH = natH;
    let box;
    if (st === 'big') {
      // round four: the largest whole fit between the counter block and the strip, 12 px at the sides, on the same glass
      ensureGlass(s);
      const b = bigBox({ W: win.innerWidth, top: lay.rects.ban2.y, bottom: lay.rects.strip.y - 10, side: 12 }, natH > 0 ? natW / natH : 0, s.phone?.big || null, lay);
      box = { ...b, k: b.w / natW };
      r.style.zIndex = '2147480000';
    } else if (st === 'open' || st === 'grown') {
      ensureGlass(s);
      const g = s.phone?.grown?.w > 0 ? s.phone.grown : OPEN_BOX;
      // between the counter block and the main button (an opened timed toy) or the strip (a grown skill toy), with room
      // for the glass edge (12 px) and its X all round
      const { top, bottom } = openBand(lay, 14, mainY());   // lane S (call 3): under the deck's top, above the main button
      const room = { x: 0, y: 0, w: Math.min(g.w * lay.sx, win.innerWidth - 32), h: Math.max(80, Math.min(g.h * lay.sy, bottom - top)) };
      const f = awayScale(fitWhole(room, natW, natH), s.ckAway);
      // it grows from where it rested: its tag, its slot
      const from = s.ckFrom || { x: win.innerWidth / 2, y: lay.rects.pop.y };
      box = { ...f, x: from.x - f.w / 2, y: from.y - f.h / 2 };
      [box.x, box.y] = clampBox(box.x - 16, box.y, f.w + 32, f.h, { W: win.innerWidth, top, bottom: Math.max(top + f.h, bottom) });
      box.x += 16;
      r.style.zIndex = '2147480000';
    } else if (st === 'free') {
      // round seven: the width the fingers left it (reference px), laid out for real through its own fit so it stays
      // sharp; no glass, no dim, no X; above the props in the slots (z 1 to 50) and under an opened toy's glass
      dropGlass(s);
      // round nine: a thing that cannot enlarge (the Swipe Feed) stays under its cap; a saved size above it (an older
      // build's) comes back at rest once, when it is first laid out. Round fifteen (owner, on his iPhone: "have them be
      // able to put the images where they want, but the button stays on top"): round thirteen's cap for every other
      // middle size is gone again, so only the feed is capped; a size round thirteen pulled in stays as it is
      const cap = canEnlarge(s.phone) ? Infinity : capOf(s, natW, natH);
      if (cap < Infinity && !s.ckCapChecked) {
        s.ckCapChecked = true;
        if (!freeOnLoad(s.ck.freeW * lay.sx, cap)) { s.ck.freeW = 0; const { free, ...rest } = s.ck.pos || {}; s.ck.pos = rest; dock?.save?.(s); paint(s); return; }
      }
      const w = Math.max(40, Math.min(s.ck.freeW * lay.sx, win.innerWidth - 8, cap)), k = w / Math.max(1, natW);
      const rect = lay.rects[s.ck.home] || lay.rects.pop;
      box = { x: rect.x + rect.w / 2 - w / 2, y: rect.y + rect.h / 2 - (natH * k) / 2, w, h: natH * k, k };
      r.style.zIndex = FREE_Z;
    } else {
      dropGlass(s);
      const rect = lay.rects[s.ck.home];
      if (!rect) { place(s); paint(s); return; }
      const minW = s.phone?.minW > 0 ? s.phone.minW * lay.sx : 0;
      box = fitWhole(rect, natW, natH, { minW });
      r.style.zIndex = String(Math.min(s.z || 1, PROP_Z_MAX));
    }
    if (!selfFit) box.k = fitZoom(s, box.k, `${st}|${s.ck.home}|${natW}|${win.innerWidth}x${win.innerHeight}`);
    s.scale = box.k;
    r.style.width = Math.round(natW * box.k) + 'px';
    put(s, st, box.x, box.y, box.w, box.h);
    keepWhole(s, st);
    if (isExpanded(st)) placeX(s);   // lane T
  }
  /** Round five: an opened, grown or big object is whole on screen with its glass and X. The box maths above trusts the
   *  object's natural size; this reads what was really drawn (the root and every part inside it, some of which hang
   *  past its box) and moves it back in. Checked in WebKit too, where rects under zoom read differently (crash lane). */
  let keptMoves = 0;
  function keepWhole(s, st = stateOf(s)) { moveWhole(s, wholeShift(s, st)); }
  /** keepWhole's move. The slow tick reads the shift with its other reads and moves the toy with its other writes. */
  function moveWhole(s, shift) {
    if (!shift) return;
    s.x += shift.dx; s.y += shift.dy;
    s.root.style.left = s.x + 'px'; s.root.style.top = s.y + 'px';
    placeX(s);   // lane T: the X stays on the toy's corner when the toy itself is moved back on screen
    keptMoves += 1;
  }
  /** keepWhole's reads: how far the object must move to be whole on screen, or null. */
  function wholeShift(s, st = stateOf(s)) {
    if (!isExpanded(st) || s.gesture?.held || s.pinching || s.root.getAnimations?.().length) return null;   // a tween's rect is not where it lands
    const a = s.root.getBoundingClientRect();
    if (!a.width) return null;
    let x0 = a.left, y0 = a.top, x1 = a.right, y1 = a.bottom;
    // everything it draws: its glass and X, and parts that hang past its box (Mystery Boxes' paper tag, shot 4)
    const parts = s.root.querySelectorAll('*');
    for (let i = 0; i < parts.length && i < 400; i++) {
      const b = parts[i].getBoundingClientRect();
      if (!b.width || !b.height) continue;
      x0 = Math.min(x0, b.left); y0 = Math.min(y0, b.top); x1 = Math.max(x1, b.right); y1 = Math.max(y1, b.bottom);
    }
    const m = 4;
    // a part bigger than the screen (a full-screen effect inside a toy) says nothing about where the toy is: leave it
    if (x1 - x0 > win.innerWidth - m * 2 || y1 - y0 > lay.rects.strip.y - m * 2) return null;
    const bottom = awayBottom(st);   // lane S: an opened toy stays above the main button, every part of it
    const { dx, dy } = onScreenShift({ x: x0, y: y0, w: x1 - x0, h: y1 - y0 }, { W: win.innerWidth, top: 0, bottom, m });
    awayCheck(s, st, y1 - y0, bottom);
    return dx || dy ? { dx, dy } : null;
  }
  /** Where it stands: being dragged, where the player left it (reference px, per state), or its home. */
  function put(s, st, x, y, w, h) {
    const k = posKey(st);
    let at = [x, y];
    if (s.gesture?.held && s.gesture.kind === 'object') at = [s.x, s.y];
    else if (s.ck.pos?.[k]) at = fromRef(s.ck.pos[k], lay);
    // a window on the glass keeps its edge and its X on screen
    const m = st === 'open' || st === 'grown' ? 16 : st === 'big' ? 12 : 0;
    /* lane S (call 3): an opened or grown toy stays above the main button wherever it was saved or dragged, so it never
       opens over the button and is moved off it later (audit: a saved spot opened the wheel on the button) */
    const floor = st === 'open' || st === 'grown' ? awayBottom(st) - m : lay.rects.strip.y;
    let [cx0, cy] = clampBox(at[0] - m, at[1], (w || TAG) + m * 2, h || TAG, { W: win.innerWidth, top: m, bottom: floor });
    /* round fifteen (owner: "the auto move of the images to not make them clip with the button doesnt work for me"): no
       band any more, for any object, the feed included: a middle size stands where the player puts it, on screen and
       above the strip (clampBox above); the main button draws over it (#stage 64 over #l-side 62) */
    const cx = cx0 + m;
    s.x = cx; s.y = cy;
    s.ckWH = [w || TAG, h || TAG];   // feedback round 1, item 11: its size as laid out, for a newcomer's free spot
    const r = s.root;
    if (s.gesture?.held && s.gesture.kind === 'object') {
      // round eight: while dragged it stays laid out where the drag began and travels by transform, lifted by DRAG_LIFT
      if (!s.ckDragFrom) s.ckDragFrom = [parseFloat(r.style.left) || cx, parseFloat(r.style.top) || cy];
      const [fx, fy] = s.ckDragFrom;
      r.style.left = fx + 'px'; r.style.top = fy + 'px';
      r.style.transformOrigin = '50% 50%';
      r.style.transform = dragTransform(cx - fx, cy - fy);
    } else {
      if (s.ckDragFrom) { s.ckDragFrom = null; r.style.transform = ''; r.style.transformOrigin = ''; }
      r.style.left = cx + 'px'; r.style.top = cy + 'px';
    }
    r.style.maxHeight = '';
  }

  /* ---- what the player does ---- */
  function dockIt(s, { quiet = false } = {}) {
    if (s.ckOpen) fold(s, { quiet: true });
    if (s.ckGrown) shrink(s, { quiet: true });
    if (s.ckBig) unbig(s, { quiet: true });
    queue.forget(idOf(s));
    s.ck.docked = true; s.ck.home = null; s.ckNew = false; dropNew(s);
    if (s.ck.freeW || s.ck.pos?.free) { s.ck.freeW = 0; const { free, ...rest } = s.ck.pos || {}; s.ck.pos = rest; }   // round seven: back at rest next time
    if (Number.isInteger(s.ckTag)) s.ckTag = null;
    paint(s); dock?.save?.(s);
    if (!quiet) relayoutPassives();
  }
  function bringOut(s, { force = true } = {}) {
    touch(s); s.ckUserDocked = false;
    s.ck.docked = false;
    place(s, { force });
    paint(s); dock?.save?.(s);
  }
  /** A pill: tap to dock, tap again to bring it out. A pill with a ready timed toy brings it out opened. */
  function chipClick(s) {
    if (s.ck.docked) {
      bringOut(s);
      if (s.ckKind === 'timed' && opts.headsUp && safe(() => s.phone?.ready?.())) { s.ckReady = true; tapTag(s); }
    } else { s.ckUserDocked = true; dockIt(s); }
  }
  /** A tap on a tag opens it now: whatever stands on the glass folds (a ready timed toy it folded waits its turn again in
   *  "Opens by itself"). A tag still recharging opens too, so the tap always shows something: the toy's own clock. */
  function tapTag(s) {
    if (stateOf(s) !== 'tag') return;
    touch(s);
    const prev = openS;
    if (!queue.request(idOf(s), now())) return;
    openToy(s);
    if (prev && prev !== s && prev.ckKind === 'timed' && stateOf(prev) === 'tag' && safe(() => prev.phone?.ready?.()) === true) queue.ready(idOf(prev), opts.mode === 'auto' && autoOpen);
  }
  function openToy(s) {
    if (openS && openS !== s) closeOpen(openS);
    const t = s.root.getBoundingClientRect();
    s.ckFrom = { x: t.left + t.width / 2, y: t.top + t.height / 2 };
    s.ckOpen = true; openS = s; s.ckXSeq = (s.ckXSeq || 0) + 1; touch(s);
    try {
      s.ckUnplayed = s.phone?.onPlayed?.(() => win.setTimeout(() => {
        if (!s.ckOpen) return;
        if (safe(() => s.phone?.ready?.()) === true) { touch(s); queue.touch(idOf(s), now()); return; }
        fold(s);
      }, PLAYED_FOLD_MS)) || null;   // round 2, item A: half of the 600 ms it was
    } catch { s.ckUnplayed = null; }
    root.setAttribute('data-ck-open', '');
    gateSync();   // item D
    paint(s);
  }
  function fold(s, { quiet = false } = {}) {
    if (!s.ckOpen) return;
    s.ckOpen = false;   // lane S: ckAway (its learned smaller draw) is kept, so the next open is the right size at once
    try { s.ckUnplayed?.(); } catch { /* gone */ }
    s.ckUnplayed = null;
    queue.close(idOf(s), now());
    if (safe(() => s.phone?.ready?.()) !== true) { s.ckReady = false; s.ckTagEl?.classList.remove('ready'); }
    if (openS === s) { openS = null; root.removeAttribute('data-ck-open'); }
    gateSync();   // item D
    if (!quiet || !s.ck.docked) paint(s);
  }
  /** Round four: an alive or passive object (or a timed one standing as a prop) pinched open, on the glass, one at a time. */
  function bigIt(s, { asked = false } = {}) {
    if (s.ckBig) return true;
    if (!canEnlarge(s.phone)) return false;   // round nine: never big by any route (the Swipe Feed)
    if (cardBig && !asked) return false;
    if (openS && openS !== s) closeOpen(openS);
    s.ckFrom = null; s.ckBig = true; openS = s; s.ckXSeq = (s.ckXSeq || 0) + 1; touch(s);
    root.setAttribute('data-ck-open', '');
    paint(s);
    return true;
  }
  function unbig(s, { quiet = false } = {}) {
    if (!s.ckBig) return;
    s.ckBig = false; s.ckRestW = 0;
    if (openS === s) { openS = null; root.removeAttribute('data-ck-open'); }
    if (!quiet) paint(s);
  }
  /** Puts the object on the glass back: a skill toy shrinks, a big one goes back to its place, a timed toy folds. */
  function closeOpen(o, quiet = true) {
    if (o.ckKind === 'skill' && o.ckGrown) shrink(o, { quiet });
    else if (o.ckBig) unbig(o, { quiet });
    else fold(o, { quiet });
  }
  function grow(s) {
    if (s.ckGrown) return;
    if (openS && openS !== s) closeOpen(openS);
    const t = s.root.getBoundingClientRect();
    s.ckFrom = { x: t.left + t.width / 2, y: t.top + t.height / 2 };
    s.ckGrown = true; openS = s; s.ckXSeq = (s.ckXSeq || 0) + 1; touch(s);
    root.setAttribute('data-ck-open', '');
    paint(s);
  }
  function shrink(s, { quiet = false } = {}) {
    if (!s.ckGrown) return;
    s.ckGrown = false; s.ckRestW = 0;
    if (openS === s) { openS = null; root.removeAttribute('data-ck-open'); }
    if (!quiet) paint(s);
  }
  function dropNew(s) { s.ckNewEl?.remove(); s.ckNewEl = null; }
  function paintNew(s) {
    if (s.ckNew && !s.ck.docked) {
      if (!s.ckNewEl) { s.ckNewEl = doc.createElement('span'); s.ckNewEl.className = 'ck-new'; s.ckNewEl.setAttribute('aria-hidden', 'true'); }
      if (s.ckNewEl.parentElement !== s.root) s.root.appendChild(s.ckNewEl);
    } else dropNew(s);
  }
  /** A passive thing docked to make room comes back when a slot frees. */
  function relayoutPassives() {
    for (const s of list) {
      if (!managed(s) || !s.ck.docked || s.ckKind !== 'passive' || s.ckUserDocked) continue;
      if (place(s)) paint(s); else s.ck.docked = true;
    }
  }
  const tidyFns = new Set();
  function tidy() {
    for (const s of list) { if (!managed(s)) continue; s.ck.pos = {}; s.ck.freeW = 0; if (!s.ck.docked) paint(s); dock?.save?.(s); }
    for (const fn of [...tidyFns]) safe(fn);
  }
  /* ---- lane S (2026-12-01, calls 2 and 3): the deck, toys opening away from the button, the slow drift ---- */
  /** The deck's band on the root (only when it changed), for #ck-deck. */
  function markDeck(st) {
    const d = deckParts(lay).deck;
    setVar(st, '--ck-deck-x', d.x + 'px'); setVar(st, '--ck-deck-y', d.y + 'px'); setVar(st, '--ck-deck-w', d.w + 'px'); setVar(st, '--ck-deck-h', d.h + 'px');
  }
  /** A tag at home i leans like a sticker when its home is in the deck. */
  function leanTag(s, i) {
    const t = deckTilt(i);
    if ((s.root.dataset.ckLean || '') === t) return;
    if (t) s.root.dataset.ckLean = t; else delete s.root.dataset.ckLean;
  }
  /** Where an expanded object's drawn parts must end: an opened timed toy or a grown skill toy stays above the main
   *  button zone; a big object (the player pinched it open) keeps the strip as its floor, as before. */
  const awayBottom = (st) => (st === 'open' || st === 'grown' ? mainY() - 6 : lay.rects.strip.y);
  /** Read phase: an opened toy drawn taller than its band is due a smaller draw (applied by the slow tick). */
  function awayCheck(s, st, drawnH, bottom) {
    if (st !== 'open' && st !== 'grown') return;
    const next = awayNext(s.ckAway, drawnH + 8, bottom - deckParts(lay).deck.y);
    if (next != null) { s.ckAway = next; s.ckAwayDue = true; }
  }
  /* The drift (owner: "a slow drift away overtime, from the button"): an object resting on or touching the main button
   * moves off it over DRIFT_MS, the shortest way, by the CSS translate property alone (a tween or a drag on its
   * transform is untouched). Its new place is where it is laid out at once and is saved, so nothing else moves it back.
   * A finger landing on it mid-drift stops it where it stands that frame, with no jump; nothing starts drifting while a
   * finger is on it, while it is held or pinched, or before it has rested DRIFT_REST_MS. */
  const fingerDown = new Map();   // pointerId -> the object root the finger went down on
  const fingerOn = (r) => [...fingerDown.values()].includes(r);
  doc.addEventListener('pointerdown', (ev) => {
    const r = ev.target?.closest?.('.dk'); if (!r) return;
    fingerDown.set(ev.pointerId, r);
    const s = [...list].find((o) => o.root === r);
    if (s?.ckDrift) driftStop(s);
  }, true);
  for (const type of ['pointerup', 'pointercancel']) doc.addEventListener(type, (ev) => fingerDown.delete(ev.pointerId), true);
  /** Read phase: the main button as drawn (laid out, Page Tilt taken out) and every object that may drift now. */
  function driftRead() {
    const b = safe(() => untilt($('btn')));
    if (!b || !b.width) return null;
    btnSeen = [...btnSeen, b.top].slice(-3);   // the bands follow the button as drawn (buttonTop)
    const t = now(), items = [];
    for (const s of list) {
      if (!managed(s) || !s.ck || s.ck.docked || s.ckDrift) continue;
      const st = stateOf(s);
      if (isExpanded(st)) continue;
      if (!driftMay({ held: !!(s.gesture?.held || s.ckPinch), finger: fingerOn(s.root), touched: s.ckTouched || 0, now: t })) continue;
      if (s.root.getAnimations?.().length) continue;   // a tween's rect is not where it rests
      const r = safe(() => untilt(s.root));
      if (r && r.width) items.push({ s, st, box: { x: r.left, y: r.top, w: r.width, h: r.height } });
    }
    return { btn: { x: b.left, y: b.top, w: b.width, h: b.height }, items };
  }
  /** Write phase: each object found resting on the button starts its drift. */
  function driftOff(plan) {
    if (!plan) return;
    const top = deckParts(lay).deck.y, bottom = lay.rects.strip.y;
    for (const { s, st, box } of plan.items) {
      const to = driftTarget(box, plan.btn, { W: win.innerWidth, top, bottom });
      if (to) driftStart(s, st, to.x - box.x, to.y - box.y);
    }
  }
  function driftStart(s, st, dx, dy) {
    if (!dx && !dy) return;
    const r = s.root;
    s.x += dx; s.y += dy;
    s.ck.pos = { ...s.ck.pos, [posKey(st)]: toRef([s.x, s.y], lay) };
    r.style.left = s.x + 'px'; r.style.top = s.y + 'px';
    dock?.save?.(s);
    let a = null;
    try { a = r.animate?.([{ translate: `${-dx}px ${-dy}px` }, { translate: '0px 0px' }], { duration: DRIFT_MS, easing: 'ease-in-out' }) || null; } catch { a = null; }
    if (!a) return;
    const d = { a, st };
    s.ckDrift = d;
    a.addEventListener?.('finish', () => { if (s.ckDrift === d) s.ckDrift = null; });
    a.addEventListener?.('cancel', () => { if (s.ckDrift === d) s.ckDrift = null; });
  }
  /** A finger landed on a drifting object: it stays where it is drawn now. */
  function driftStop(s) {
    const d = s.ckDrift; if (!d) return;
    s.ckDrift = null;
    const m = /(-?[\d.]+)px(?:\s+(-?[\d.]+)px)?/.exec(safe(() => win.getComputedStyle(s.root).translate) || '');
    const ox = m ? parseFloat(m[1]) || 0 : 0, oy = m && m[2] ? parseFloat(m[2]) || 0 : 0;
    try { d.a.cancel(); } catch { /* gone */ }
    if (!ox && !oy) return;
    s.x += ox; s.y += oy;
    s.root.style.left = s.x + 'px'; s.root.style.top = s.y + 'px';
    s.ck.pos = { ...s.ck.pos, [posKey(d.st)]: toRef([s.x, s.y], lay) };
    dock?.save?.(s);
  }

  /** EMI stands small at the left foot of the main button zone, clear of the popup spot (guess, 2026-11-29). */
  /* lane S (2026-12-01, call 3): she stood on the main button zone's left foot and her Pet and Hat buttons lay over the
     button (lane A: 207 sightings); her home is now the tag home the deck freed, left of the button and clear of it */
  const emiAt = () => emiHome(lay, EMI_PHONE_SIZE);
  /** Heads Up or the mode changed: timed toys fold to tags or stand as whole props. */
  function applyPrefs() {
    if (opts.mode === 'manual') queue.clear();
    for (const s of list) {
      // a timed toy the player docked stays docked; one the cockpit docked comes back
      if (!managed(s) || s.ckKind !== 'timed' || (s.ck.docked && s.ckUserDocked)) continue;
      if (s.ckOpen) fold(s, { quiet: true });
      s.ckTag = null; s.ck.docked = false; place(s); paint(s); dock?.save?.(s);
    }
    // things docked to make room for whole timed props come back when the room is free again
    for (const s of list) {
      if (!managed(s) || !s.ck.docked || !s.ckBumped || s.ckUserDocked || s.ckKind === 'timed') continue;
      s.ck.docked = false;
      if (place(s)) { s.ckBumped = false; paint(s); dock?.save?.(s); } else s.ck.docked = true;
    }
    relayoutPassives();
  }
  function setPrefs(next) {
    opts = cockpitPrefs({ ...opts, ...next });
    try { prefs?.write?.(opts); } catch { /* saved next time */ }
    applyPrefs(); paintOptions();
  }

  /* ---- the tick: rings, ready, the queue, banners, the busy background ---- */
  let lastSlow = 0;
  function tick() {
    const t = now();
    gateSync();   // item D: a toy that left by another way (unregistered, grown over) lets the gate go
    // hectic-run round: the slow part reads geometry, so it goes first, before this tick writes anything
    if (t - lastSlow >= 1000) { lastSlow = t; slow(); }
    // NEW: three or more things arriving within 3 s are a grant or a load, not a purchase: none of them is marked;
    // a mark goes after 30 s
    if (freshBurst.length) {
      const recent = freshBurst.filter((o) => t - o.ckNewAt < 3000);
      if (recent.length >= 3) for (const o of recent) { o.ckNew = false; dropNew(o); }
      freshBurst.splice(0, freshBurst.length, ...recent);
    }
    for (const s of list) if (s.ckNew && t - (s.ckNewAt || 0) > 30000) { s.ckNew = false; dropNew(s); }
    // lane T: a strip order that waited for a finger to leave; the rearrange mode ends under the pause card or a sheet
    if (stripDirty) sortStrip();
    if (arranging && (pausedNow() || shell?.open)) exitArrange();
    for (const s of list) {
      if (!managed(s) || s.ckKind !== 'timed') continue;
      const ready = safe(() => s.phone?.ready?.()) === true;
      const st = stateOf(s);
      if (ready !== !!s.ckReady) {
        s.ckReady = ready;
        if (ready && st === 'tag') queue.ready(idOf(s), opts.mode === 'auto' && autoOpen);   // heat-ckAutoOpen=0: only a tap opens it
        if (!ready) queue.forget(idOf(s));
        // "I open it": one short bounce as the red badge appears
        if (ready && st === 'tag' && opts.mode === 'manual' && s.ckTagEl && !s.ckTagEl.classList.contains('ready')) {
          tween(s.ckTagEl, [{ transform: 'none' }, { transform: 'scale(1.18)', offset: 0.35 }, { transform: 'scale(.94)', offset: 0.7 }, { transform: 'none' }], { duration: TWEEN.ready, easing: 'ease-out' });
        }
      }
      if (st === 'tag' && s.ckTagEl) {
        // the badge carries the toy's own stock of plays when it has one (descriptor `count`), else a plain dot
        const badge = s.ckTagEl.querySelector('.ck-badge'), text = ready ? badgeText(s.phone) : '';
        if (badge && badge.textContent !== text) badge.textContent = text;
        s.ckTagEl.classList.toggle('ready', ready);
        const p = ready ? 1 : Math.max(0, Math.min(1, Number(safe(() => s.phone?.progress?.())) || 0));
        const arc = s.ckTagEl.querySelector('.ck-arc');
        const d = `${(RING * p).toFixed(1)} 170`;
        if (arc && arc.getAttribute('stroke-dasharray') !== d) arc.setAttribute('stroke-dasharray', d);
      }
      s.chip?.classList.toggle('ck-ready', st === 'docked' && ready);
    }
    const { opened, closed } = queue.step(t, { canOpen: (id) => { const s = byId(id); return !!s && stateOf(s) === 'tag' && !openS && !cardBig && shell?.open !== 'shop' && (!gate || gate.can()); } });   // item D: the gate
    if (closed) { const s = byId(closed); if (s) fold(s); }
    if (opened) { const s = byId(opened); if (s && !openS) openToy(s); else queue.close(opened, t); }
  }
  /* Hectic-run round (2026-11-30, PLAN.md lane B point 2): once a second, every read first, while the page is as the
   * last frame left it (the busy background, the controls row, an opened toy's reach, the geometry, the banners), then
   * the writes, each only when something changed. One style and layout pass a second at most, never one per read. */
  function slow() {
    const busy = busyRead();
    const refit = watchRow();
    const keep = openS ? wholeShift(openS) : null;
    const geo = readGeometry();
    const ban = readBanners();   // last of the reads: a banner arriving or leaving is marked before it is measured
    const drift = DRIFT_ON ? driftRead() : null;   // lane S (off since 2026-12-01): the main button as drawn and what rests on it, for the drift
    const seenChips = badgeRead();   // lane P: which strip tiles with a dot are in view, the last of the reads
    const changed = applyGeometry(geo);
    placeBanners(ban);
    if (changed) { for (const s of list) { s.ckAway = 0; paint(s); } if (openS) keepWhole(openS); }   // lane S: a new layout learns its draws again
    else if (openS) moveWhole(openS, keep);   // round five: a toy's own layout can grow after it opened
    if (refit) fitRow(true);
    if (drift) driftOff(drift);   // lane S (call 3, off since 2026-12-01): anything resting on the main button drifts off it
    if (openS?.ckAwayDue) { openS.ckAwayDue = false; paint(openS); }   // lane S: an opened toy drawn taller than its band
    paintBusy(busy);
    paintShopBtn();
    paintBadges(seenChips);   // lane P: after the Shop dot is painted
    const ex = String(shell?.open === 'shop');
    if (shopBtn.getAttribute('aria-expanded') !== ex) shopBtn.setAttribute('aria-expanded', ex);
  }
  /* ---- Lane P (Christmas update, 2026-12-16, BRIEF item 6): one red badge lit on the whole screen ----
   * Every badge keeps its own code and its own place; the CSS (LANE_P_CSS) draws each one as a quiet mark unless it wears
   * data-ck-lit, and once a second this marks the most useful one shown now (cockpit-rules BADGE_ORDER, litBadge). A badge
   * that appears between two ticks shows quiet until the next one, so two never stand red at once. */
  let litId = null, litEl = null;
  const chipDot = (s) => !!s.chip && (s.chip.classList.contains('ck-ready') || (!!s.dot && !s.dot.hidden));
  /** The reads: the strip tiles with a dot that are in the strip's view now (a tile scrolled out of sight is not shown). */
  function badgeRead() {
    const seen = new Set();
    const withDot = [...list].filter((s) => s.ck?.docked && chipDot(s) && s.chip.isConnected);
    if (!withDot.length) return seen;
    const p = pills.getBoundingClientRect();
    for (const s of withDot) { const r = s.chip.getBoundingClientRect(); if (r.width > 0 && r.right > p.left + 8 && r.left < p.right - 8) seen.add(s); }
    return seen;
  }
  /** The writes: which badge is lit, by the steady order tags, strip, NEW marks, then the Shop, the chevron, the pile. */
  function paintBadges(seenChips) {
    const cands = [];
    for (const s of list) {
      if (!managed(s) || !s.ck) continue;
      if (s.ckTagEl && !s.ck.docked && stateOf(s) === 'tag' && s.ckTagEl.classList.contains('ready')) cands.push({ id: 'tag:' + idOf(s), key: ownerOf(s), el: s.ckTagEl });
      else if (s.ck.docked && seenChips.has(s) && chipDot(s)) cands.push({ id: 'chip:' + idOf(s), key: ownerOf(s), el: s.chip });
      if (s.ckNewEl?.isConnected && !s.ck.docked) cands.push({ id: 'new:' + idOf(s), key: 'new', el: s.ckNewEl });
    }
    if (!shopBtn.hidden && !shopDot.hidden) cands.push({ id: 'shop', key: 'shop', el: shopBtn });
    const fold = $('audio-toggle');
    if (fold?.classList.contains('ck-fold-dot')) cands.push({ id: 'fold', key: 'fold', el: fold });
    const more = $('ps-more');
    if (more && !more.hidden && !root.hasAttribute('data-ck-open')) cands.push({ id: 'pile', key: 'pile', el: more });
    const id = litBadge(cands, litId);
    const el = id ? cands.find((c) => c.id === id).el : null;
    if (el !== litEl) { litEl?.removeAttribute('data-ck-lit'); if (el) el.setAttribute('data-ck-lit', ''); litEl = el; }
    litId = id;
  }
  /* round six: the Shop button arrives (with the tag's pop) the first time a part of the customisation shop opens, and
     wears the red dot while something in it is new or newly affordable. It never opens the sheet by itself. */
  function paintShopBtn() {
    const st = shell?.shopState?.();
    if (!st) return;
    const was = shopBtn.hidden;
    if (shopBtn.hidden !== !st.exists) shopBtn.hidden = !st.exists;
    if (shopDot.hidden !== !(st.exists && st.dot)) shopDot.hidden = !(st.exists && st.dot);
    const label = COCKPIT_COPY.shop + (st.exists && st.dot ? ', something new inside' : '');
    if (shopBtn.getAttribute('aria-label') !== label) shopBtn.setAttribute('aria-label', label);
    if (was && st.exists && moving()) shopBtn.animate?.([{ transform: 'scale(.6)', opacity: 0 }, { transform: 'scale(1.06)', opacity: 1, offset: 0.7 }, { transform: 'none', opacity: 1 }], { duration: TWEEN.tagIn, easing: 'ease-out' });
  }
  /* two banner spots at most: the first at the bottom, a second at the top; the rest wait hidden (their own code runs)
   * Hectic-run round: the sizes are read before anything is written (a transform changes neither offsetWidth nor
   * scrollWidth, so the old "transform: none, then measure" read the same numbers); only a banner arriving in or leaving
   * a spot (data-ck-ban sets it fixed, data-ck-ban-wait hides it) is marked first and measured after, as before. */
  const mark = (el, name, value) => {   // an attribute written only when it changes (null removes it)
    if (value == null) { if (el.hasAttribute(name)) el.removeAttribute(name); }
    else if (el.getAttribute(name) !== value) el.setAttribute(name, value);
  };
  function readBanners() {
    const host = $('l-banner');
    if (!host) return null;
    const shown = [...host.children].filter((el) => !el.hidden && el.style.display !== 'none' && el.childElementCount > 0);
    const n = Math.min(2, shown.length);
    // a spot changes hands (or a banner starts to wait): its marks go on now, before the sizes are read
    const moving = shown.some((el, i) => (i >= 2 ? !el.hasAttribute('data-ck-ban-wait') : el.getAttribute('data-ck-ban') !== String(i + 1) || el.hasAttribute('data-ck-ban-wait')));
    if (moving) shown.forEach((el, i) => {
      if (i >= 2) { mark(el, 'data-ck-ban-wait', ''); mark(el, 'data-ck-ban', null); mark(el, 'data-ck-ban-off', null); return; }
      mark(el, 'data-ck-ban-wait', null); mark(el, 'data-ck-ban', String(i + 1));
    });
    const sizes = shown.slice(0, 2).map((el) => ({ w: Math.max(el.offsetWidth, el.scrollWidth || 0), h: Math.max(el.offsetHeight, el.scrollHeight || 0) }));
    return { host, shown, n, sizes };
  }
  function placeBanners(plan) {
    if (!plan) return;
    const { host, shown, n, sizes } = plan;
    banners = n;
    // round five follow-up: both banners stand in the bottom spot and take turns (bannerTurn); the one waiting is
    // transparent and takes no touch, and keeps its own code, pay and badge running
    const on = bannerTurn(n, now());
    shown.forEach((el, i) => {
      if (i >= 2) { mark(el, 'data-ck-ban-wait', ''); mark(el, 'data-ck-ban', null); mark(el, 'data-ck-ban-off', null); return; }
      mark(el, 'data-ck-ban-wait', null);
      mark(el, 'data-ck-ban', String(i + 1));
      mark(el, 'data-ck-ban-off', i !== on || deckBusy ? '' : null);   // lane S: a small card in the deck takes its turn
      mark(el, 'aria-hidden', String(i !== on || deckBusy));
      const spot = deckParts(lay).center;   // lane S: the ads stand in the deck under the counter
      const w = sizes[i].w || spot.w, h = sizes[i].h || spot.h;
      const k = Math.min(1.4, spot.w / w, spot.h / h);
      const x = Math.round(spot.x + (spot.w - w * k) / 2), y = Math.round(spot.y + (spot.h - h * k) / 2);
      setImportant(el.style, 'transform', `translate(${x}px, ${y}px) scale(${k.toFixed(3)})`);
    });
    for (const el of host.children) if (!shown.includes(el)) { mark(el, 'data-ck-ban', null); mark(el, 'data-ck-ban-wait', null); mark(el, 'data-ck-ban-off', null); }
  }
  /* a spiral, a tunnel or a wall of pictures behind the cockpit: a soft dark scrim and a dark edge on what stands on it.
     Hectic-run round: read with the slow tick's other reads (busyRead), painted with its writes (paintBusy). */
  function paintBusy(busy) {
    if (body.classList.contains('ck-busy') !== busy) body.classList.toggle('ck-busy', busy);
    if (scrim.hidden !== !busy) scrim.hidden = !busy;
  }
  function busyRead() {
    const { w: W, h: H } = view();
    // busy = moving or picture surfaces behind the cockpit cover more than half the screen (a spiral, a tunnel, a wall of
    // pictures, or many tiles): a whole surface in the back layer, or its pictures added up
    let area = 0;
    for (const el of $('l-back')?.children || []) {
      const r = el.getBoundingClientRect();
      if (r.width * r.height < W * H * 0.5) continue;
      const cs = win.getComputedStyle(el);
      if (cs.visibility !== 'hidden' && cs.display !== 'none' && Number(cs.opacity) > 0.15 && el.querySelector('canvas, video, img, [style*="background-image"]')) { area = W * H; break; }
    }
    for (const id of ['l-back', 'l-wash', 'l-screens']) {
      const l = $(id); if (!l || area > W * H * 0.5) continue;
      for (const el of l.querySelectorAll('canvas, video, img')) {
        const r = el.getBoundingClientRect();
        const w = Math.max(0, Math.min(W, r.right) - Math.max(0, r.left)), h = Math.max(0, Math.min(H, r.bottom) - Math.max(0, r.top));
        if (w * h < 400) continue;
        const cs = win.getComputedStyle(el);
        if (cs.visibility !== 'hidden' && cs.display !== 'none' && Number(cs.opacity) > 0.15) area += w * h;
        if (area > W * H * 0.5) break;
      }
    }
    return area > W * H * 0.5;
  }
  const tickId = win.setInterval(tick, 250);
  win.addEventListener('resize', () => { if (measure()) for (const s of list) paint(s); fitRow(); });

  /* ---- lane FULL (2026-11-30): the controls row beside the llama pen, never over it ----
   * The row starts 2 px right of the pen and steps tighter (data-ck-row 1 to ROW_STEPS) until its buttons fit the room
   * left (cockpit-rules rowStep). Measured only when the screen, the pen or the row's buttons change, never per frame. */
  /* fix1 (2026-11-30, owner on the beta: something clipped over the llama counter): the pen lives in #world, and late
   * themes transform #world (tilt, sway, zoom) while the row stays outside it, so the pen's layout box said x 4 to 42 and
   * the pen stood at 14 to 53 on screen under Tidy. The row now starts right of the pen's ON-SCREEN box as well as its
   * layout box: the world's push (how far right of its layout box the pen stands on screen) is kept at the widest seen
   * (penPush) so a sway does not make it jitter, and added to the pen's layout box at every step, and a slow check
   * (watchRow, once a second, a few rect reads) refits when the pen or a button has grown past the room. If the last step
   * still does not fit, the row wraps to a second line on the right (data-ck-row-wrap) instead of spilling left over the
   * pen. The key below is read without layout, so a mutation that changes nothing the fit depends on costs no reflow. */
  let rowStepNow = -1, rowKey = '', penPush = 0, rowLeftNow = 0;
  /** The pen's layout box right edge (the herd's hops move children, never this) and how far right of it the pen stands
   *  on screen now (#world's transform), 0 when it does not. */
  const penBox = (pen) => {
    if (!pen || !pen.offsetWidth) return null;
    const box = pen.offsetLeft + pen.offsetWidth, r = safe(() => pen.getBoundingClientRect());
    return { box, push: r && r.width ? Math.max(0, r.right - box) : 0 };
  };
  function fitRow(force = false) {
    const row = $('game-controls');
    if (!row) return;
    const kids = () => [...row.children].filter((c) => c.offsetWidth > 0);
    // what the fit depends on, none of which its own steps change: the screen, the herd, which buttons are in the row
    const key = `${view().w}|${$('llama-pen')?.textContent || ''}|${[...row.children].filter((c) => !c.hidden).map((c) => c.id || c.className).join(',')}`;
    if (!force && key === rowKey) return;
    if (key !== rowKey) penPush = 0;   // a new screen, herd or button set measures the pen afresh
    rowKey = key;
    root.removeAttribute('data-ck-row-wrap');
    for (let k = 0; k <= ROW_STEPS; k++) {
      if (k) root.setAttribute('data-ck-row', String(k)); else root.removeAttribute('data-ck-row');
      const p = penBox($('llama-pen'));   // this step's pen (step 3 slims its chip)
      if (p) penPush = Math.max(penPush, p.push);
      rowLeftNow = p ? rowLeftOf({ box: p.box, screen: p.box + penPush }) : 0;
      root.style.setProperty('--ck-row-left', rowLeftNow + 'px');
      const gap = parseFloat(win.getComputedStyle(row).columnGap) || 0;
      const fits = rowStep({ avail: row.clientWidth, widths: kids().map((c) => c.offsetWidth), gap }) === 0;
      if (fits || k === ROW_STEPS) { rowStepNow = k; if (!fits) root.setAttribute('data-ck-row-wrap', ''); break; }
    }
  }
  /** Once a second: has the pen moved or grown past the row's start, or has a button grown so the row no longer fits?
   *  Hectic-run round: read with the slow tick's other reads (it was a timer of its own, a second forced layout every
   *  second); answers whether the row must refit, which the slow tick does with its writes. */
  function watchRow() {
    const row = $('game-controls');
    if (!row || !row.offsetWidth) return false;   // hidden (an ending, the Expo): nothing to fit
    const p = penBox($('llama-pen'));
    const first = [...row.children].find((c) => c.offsetWidth > 0);
    const spill = first ? first.getBoundingClientRect().left < row.getBoundingClientRect().left - 0.5 : false;
    return !!((p && p.push > penPush + 0.5) || spill);
  }
  if (win.MutationObserver) {
    // a button shown or hidden in the row, the pen mounted (a new run remounts it) or its herd grown; the web host's
    // account chip or picture meter landing in the row (any order of mounting) goes to the pause card
    const mo = new win.MutationObserver(() => {
      watchPen();
      syncFold();   // lane T: the dropdown's stand-ins follow their buttons
      if (controls && ($('account-chip')?.parentNode === controls || $('usage-ring')?.parentNode === controls)) seatAccount();
      fitRow();
    });
    let penSeen = null;
    const watchPen = () => { const pen = $('llama-pen'); if (pen && pen !== penSeen) { penSeen = pen; mo.observe(pen, { childList: true, subtree: true, characterData: true }); } };
    if (controls) mo.observe(controls, { childList: true, subtree: true, attributes: true, attributeFilter: ['hidden'] });
    mo.observe($('world') || body, { childList: true });
    watchPen();
  }
  win.setTimeout(() => fitRow(true), 0);
  win.setTimeout(() => { syncFold(); sortStrip(); }, 0);   // lane T
  win.setTimeout(() => fitRow(true), 1500);   // web fonts in: the words in Tidy and Wake Up take their real width

  /* ---- lane FULL (2026-11-30): on the phone the web host's account chip and picture meter live on the pause card ---- */
  function seatAccount() {
    const chip = $('account-chip'), ring = $('usage-ring'), card = $('pause')?.querySelector('.card');
    if (!card || (!chip && !ring)) return false;
    let seat = $('ck-account');
    if (!seat) {
      seat = doc.createElement('div'); seat.id = 'ck-account';
      card.insertBefore(seat, card.querySelector(':scope > .made-by') || null);   // above the credits, under every button row
    }
    if (chip && chip.parentNode !== seat) seat.prepend(chip);
    if (ring && ring.parentNode !== seat) seat.appendChild(ring);
    fitRow(true);
    return true;
  }

  /* ---- round four: pinch to expand (handoff-1129/tc-phone-cockpit/FIX4-BRIEF.md) ----
   * Two fingers on an object the cockpit manages: it follows them (transform only, rubber band at both ends) and on release
   * snaps open (a timed toy opens, a skill toy grows, anything else goes big) or back. Tracked with touch events; the
   * second finger cancels the dock's hold-to-drag and every tap, click and pointer event until all fingers are up, and
   * Safari's own gesture events and any two-finger page zoom are cancelled for the whole page. */
  let pinch = null, eatUntil = 0, lastPinch = null;
  const fingers = new Map();   // touch pointers down now: pointerId -> target, so a pinch can cancel what they began
  const pt = (t) => ({ x: t.clientX, y: t.clientY });
  const objAt = (p) => {
    const el = doc.elementFromPoint?.(p.x, p.y), r = el?.closest?.('.dk');
    const s = r && [...list].find((o) => o.root === r);
    return s && managed(s) && s.ck && !s.ck.docked && pinchable(s.phone) && (!openS || openS === s) ? s : null;
  };
  /** How wide the object is when expanded, for the top of the rubber band (an estimate from its last layout). */
  function expandedW(s) {
    const natW = s.ckNatW || s.defaultW || 220, natH = s.ckNatH || natW;
    if (s.ckKind === 'skill' || (s.ckKind === 'timed' && stateOf(s) === 'tag')) {
      const g = s.phone?.grown?.w > 0 ? s.phone.grown : OPEN_BOX;
      const { top, bottom } = openBand(lay, 14, mainY());   // lane S: the same band an opened toy is laid out in
      return fitWhole({ x: 0, y: 0, w: Math.min(g.w * lay.sx, win.innerWidth - 32), h: Math.max(80, Math.min(g.h * lay.sy, bottom - top)) }, natW, natH).w;
    }
    return bigBox({ W: win.innerWidth, top: lay.rects.ban2.y, bottom: lay.rects.strip.y - 10, side: 12 }, natW / natH, s.phone?.big || null, lay).w;
  }
  /** Round nine: the band a capped thing keeps to (under the power-up strip, above the main button) and its widest size. */
  const capBand = () => ({ top: lay.rects.ban2.y, bottom: lay.rects.main.y - 8 });
  function capOf(s, natW = s.ckNatW || s.defaultW || 220, natH = s.ckNatH || natW) {
    const b = capBand();
    return freeCap({ natW, natH, W: win.innerWidth, top: b.top, bottom: b.bottom });
  }
  /** Round seven: its resting width in its slot now, from the same fit the slot uses. */
  function restWidth(s) {
    const rect = lay.rects[s.ck.home]; if (!rect) return 0;
    const natW = s.ckNatW || s.defaultW || 220, natH = s.ckNatH || natW;
    return fitWhole(rect, natW, natH, { minW: s.phone?.minW > 0 ? s.phone.minW * lay.sx : 0 }).w;
  }
  /** Round seven: the release of an alive or passive object. It lands in its slot, big, or free at the width it was left. */
  function freeRelease(s, p) {
    const from = rectOf(s.root);   // the pinched picture, transform included
    let rel = pinchRelease({ startW: p.r0.w, restW: p.restW, bigW: p.bigW, endW: p.r0.w * rubber(p.ratio, p.lo, p.hi), velocity: pinchVelocity(p.samples) });
    if (rel.to === 'big' && !canEnlarge(s.phone)) rel = { to: 'free', w: Math.round(p.bigW) };   // round nine: its cap, never big
    p.decision = rel.to;
    lastPinch = { owner: ownerOf(s), from: p.st, ratio: Math.round(p.ratio * 100) / 100, decision: rel.to, w: rel.w || null };
    s.ckPinchHold = false;
    s.root.style.transform = ''; s.root.style.transformOrigin = '';
    touch(s);
    if (rel.to === 'big') { s.ck.freeW = 0; if (s.ckBig || !bigIt(s, { asked: true })) paint(s); }
    else if (rel.to === 'rest') { s.ck.freeW = 0; if (s.ckBig) unbig(s); else paint(s); }
    else {
      s.ck.freeW = rel.w / Math.max(1e-6, lay.sx);
      s.ck.pos = { ...s.ck.pos, free: toRef([from.x, from.y], lay) };
      if (s.ckBig) unbig(s); else paint(s);
    }
    dock?.save?.(s);
    lastPinch.landed = stateOf(s);
    // from where the fingers left it to where it lands (a free size lands where it was: next to no motion)
    tween(s.root, [{ transform: flipFrom(from, rectOf(s.root)) }, { transform: 'none' }], { duration: TWEEN.close, easing: OVERSHOOT });
  }
  function pinchStart(ev) {
    const [a, b] = [ev.touches[0], ev.touches[1]];
    const m0 = { x: (a.clientX + b.clientX) / 2, y: (a.clientY + b.clientY) / 2 };
    const s = pinchTarget(m0, pt(a), objAt);
    pinch = { s, d0: Math.max(10, Math.hypot(a.clientX - b.clientX, a.clientY - b.clientY)), m0, samples: [], ratio: 1, done: false };
    eatUntil = Infinity;
    // the second finger ends the dock's hold-to-drag and whatever the first finger began inside a toy
    dock?.cancelGesture?.();
    for (const [id, target] of fingers) { try { target.dispatchEvent(new win.PointerEvent('pointercancel', { bubbles: true, pointerId: id, pointerType: 'touch' })); } catch { /* no PointerEvent */ } }
    if (!s) return;
    running.get(s.root)?.cancel?.(); running.delete(s.root);
    if (s.gesture) paint(s);
    const r0 = rectOf(s.root), st = stateOf(s), expanded = isExpanded(st);
    if (freeSizes(s.ckKind) && st !== 'docked') {
      // round seven: anywhere between its resting width and big, the rubber band past both ends
      const restW = restWidth(s) || (st === 'prop' ? r0.w : s.ckRestW || r0.w * 0.5);
      const bigW = !canEnlarge(s.phone) ? Math.max(restW * 1.05, capOf(s)) : st === 'big' ? r0.w : Math.max(r0.w * 1.05, expandedW(s));
      s.ckRestW = restW;
      Object.assign(pinch, { r0, st, expanded, free: true, restW, bigW, lo: Math.min(1, restW / Math.max(1, r0.w)), hi: Math.max(1, bigW / Math.max(1, r0.w)) });
    } else {
      const big = expanded ? 1 : Math.max(1.05, expandedW(s) / Math.max(1, r0.w));
      if (!expanded) s.ckRestW = r0.w;
      const lo = expanded ? Math.min(0.95, Math.max(0.15, (s.ckRestW || r0.w * 0.5) / Math.max(1, r0.w))) : PINCH.restMin;
      Object.assign(pinch, { r0, st, expanded, lo, hi: big });
    }
    s.ckPinch = true;
    s.root.style.transformOrigin = '0 0';
  }
  function pinchMove(ev) {
    const p = pinch; if (!p?.s || ev.touches.length < 2) return;
    const [a, b] = [ev.touches[0], ev.touches[1]];
    const m = { x: (a.clientX + b.clientX) / 2, y: (a.clientY + b.clientY) / 2 };
    p.ratio = Math.hypot(a.clientX - b.clientX, a.clientY - b.clientY) / p.d0;
    const t = now(); p.samples.push({ t, r: p.ratio }); while (p.samples.length > 12) p.samples.shift();
    const k = rubber(p.ratio, p.lo, p.hi);
    p.s.root.style.transform = pinchTransform(p.r0, p.m0, m, k);
  }
  function pinchEnd() {
    const p = pinch; if (!p || p.done) return;
    p.done = true;
    const s = p.s; if (!s) return;
    s.ckPinch = false;
    if (p.free) { freeRelease(s, p); return; }
    const decision = pinchDecision({ expanded: p.expanded, ratio: p.ratio, velocity: pinchVelocity(p.samples) });
    p.decision = decision;
    lastPinch = { owner: ownerOf(s), from: p.st, ratio: Math.round(p.ratio * 100) / 100, decision };
    s.ckPinchHold = true;   // the next paint measures the pinched picture first, then lays it out for real
    let changed = false;
    if (decision === 'expand') {
      touch(s);
      if (s.ckKind === 'skill') { grow(s); changed = !!s.ckGrown; }
      // a pinch is the player asking: it opens even over a big pile card, which waits hidden under the glass until it folds
      else if (s.ckKind === 'timed' && stateOf(s) === 'tag') { openToy(s); changed = true; }
      else changed = bigIt(s, { asked: true });
    } else if (decision === 'close') { closeOpen(s, false); changed = true; }
    if (lastPinch) lastPinch.landed = changed ? stateOf(s) : 'back';
    if (changed && !s.ckPinchHold) return;
    // back where it was (or a refused open): spring from the pinched picture to its rest
    s.ckPinchHold = false;
    const from = rectOf(s.root);
    s.root.style.transform = ''; s.root.style.transformOrigin = '';
    const to = rectOf(s.root);
    tween(s.root, [{ transform: flipFrom(from, to) }, { transform: 'none' }], { duration: TWEEN.close, easing: OVERSHOOT });
  }
  const opt = { capture: true, passive: false };
  /* round eight: who owns a two-finger gesture (cockpit-rules pinchOwner). A gesture Safari owns is never cancelled here,
     so its own pinch (the tab overview) works; only its zoom-in is refused (gesturechange below). */
  const pinchMode = root.getAttribute('data-safari-pinch') || 'always';
  const pausedNow = () => { const p = doc.getElementById('pause'); return !!p && !p.hidden; };
  let safariOwns = false, mapOwns = false;
  /* 2026-12-01 (owner: "pinch to resize on phones, for this map and the power up maps"): two fingers that land on a map
     wearing data-map-pinch (ui/map-zoom.js) are that map's zoom: neither our object pinch nor Safari's takes them. */
  const onMap = (ev) => inMapPinch(ev.touches[0]?.target) && inMapPinch(ev.touches[1]?.target);
  function safariTakes(ev) {
    const [a, b] = [ev.touches[0], ev.touches[1]];
    const m0 = { x: (a.clientX + b.clientX) / 2, y: (a.clientY + b.clientY) / 2 };
    const own = !!pinchTarget(m0, pt(a), objAt);
    if (pinchOwner({ mode: pinchMode, paused: pausedNow(), own }) !== 'safari') return false;
    // the first finger's hold-to-drag or tap inside a toy ends, as under our own pinch
    dock?.cancelGesture?.();
    for (const [id, target] of fingers) { try { target.dispatchEvent(new win.PointerEvent('pointercancel', { bubbles: true, pointerId: id, pointerType: 'touch' })); } catch { /* no PointerEvent */ } }
    return true;
  }
  /* 2026-12-01 (owner, iPhone: walking while turning the camera in the Expo froze both): the stick and the camera drag
     are two fingers, which this pinch took as its own (eating every move) or handed to Safari (cancelling both). While
     the Expo is open its own controls own every finger, and Safari never zooms it. */
  const expoOpen = () => !!doc.querySelector('.expo-root');
  doc.addEventListener('touchstart', (ev) => {
    if (ev.touches.length < 2 || expoOpen()) return;
    exitArrange();   // lane T: a second finger ends the strip's rearrange mode
    if (!pinch && !safariOwns && (mapOwns || onMap(ev))) { mapOwns = true; return; }
    if (!pinch && !safariOwns) safariOwns = safariTakes(ev);
    if (safariOwns) return;
    ev.preventDefault(); if (!pinch) pinchStart(ev);
  }, opt);
  doc.addEventListener('touchmove', (ev) => {
    if (safariOwns || mapOwns) return;
    if (ev.touches.length >= 2 || pinch) ev.preventDefault();   // no page zoom, no scroll under a pinch
    if (pinch && !pinch.done) pinchMove(ev);
  }, opt);
  const touchUp = (ev) => {
    if (mapOwns) { if (ev.touches.length < 2) mapOwns = false; return; }
    if (safariOwns) { if (ev.touches.length === 0) safariOwns = false; return; }
    if (!pinch) return;
    ev.preventDefault();
    if (ev.touches.length < 2) pinchEnd();
    if (ev.touches.length === 0) { pinch = null; eatUntil = now() + 350; }
  };
  doc.addEventListener('touchend', touchUp, opt);
  doc.addEventListener('touchcancel', touchUp, opt);
  // Safari's own pinch: cancelled while ours runs (or with safari-pinch=off); otherwise only its zoom-in is refused
  for (const type of ['gesturestart', 'gesturechange', 'gestureend']) doc.addEventListener(type, (ev) => {
    if (mapOwns || inMapPinch(ev.target)) { ev.preventDefault(); return; } if (expoOpen()) { ev.preventDefault(); return; }   // the map zooms itself, Safari never; nor the Expo (its two fingers are the stick and the camera)
    if (pinchMode === 'off' || (pinch && !safariOwns)) { ev.preventDefault(); return; }
    if (type === 'gesturechange' && refuseSafariZoom(ev.scale)) ev.preventDefault();
  }, opt);
  // while a pinch lasts (and a moment after), no finger taps, opens, plays or drags anything
  const eat = (ev) => {
    if (ev.type === 'pointerdown' && ev.pointerType === 'touch' && !pinch) fingers.set(ev.pointerId, ev.target);
    if ((ev.type === 'pointerup' || ev.type === 'pointercancel') && ev.pointerType === 'touch') fingers.delete(ev.pointerId);
    if (ev.type === 'pointercancel' || !(pinch || now() < eatUntil)) return;
    if (ev.type !== 'click' && ev.pointerType !== 'touch') return;
    ev.preventDefault(); ev.stopImmediatePropagation();
  };
  for (const type of ['pointerdown', 'pointermove', 'pointerup', 'click', 'contextmenu']) win.addEventListener(type, eat, true);

  /* ---- feedback round 1, item 10: EMI's quiz card moves by its frame and comes back where it was left ----
   * The pile (ui/pile.js) places the card through popupPlace; for the quiz (.xq-dock) a spot the player chose this run
   * wins over the default while it still fits on screen and off the main button (cockpit-rules quizBack). A press on its
   * title or question (never its answers: ui/dock.js canMoveFrom) that travels past the slop drags it, no hold (item 12);
   * let go, it lands whole on screen and off the button (quizDrop) and the spot is kept with the run (quizStore). The
   * layout lock holds it still. Nothing else drifts it. */
  const QUIZ_SEL = '.xq-dock';
  let quizLast = null, quizDrag = null, quizSaved = null, quizSeed, quizLoaded = false;
  function readQuiz() {
    const seed = safe(() => quizStore?.seed?.());
    if (!quizLoaded || seed !== quizSeed) { quizLoaded = true; quizSeed = seed; quizSaved = quizSpotFor(safe(() => quizStore?.read?.()), seed); }
    return quizSaved;
  }
  const quizView = () => {
    const m = lay.rects.main, top = mainY();
    return { W: win.innerWidth, top: lay.rects.ctl.y, bottom: lay.rects.strip.y, btn: { x: m.x, y: top, w: m.w, h: m.y + m.h - top } };
  };
  /** Where a pile card stands (before item 10 this was popupPlace itself). */
  function cardPlace(w, h) {
    /* lane S (call 3): the deck's centre under the counter, where the ads stand; a card too big for it shows whole with
       its top at the deck's top, as far from the main button as it goes */
    const spot = deckParts(lay).center, k = w > 0 && h > 0 ? Math.min(1, spot.w / w, spot.h / h) : 1;
    if (k >= 0.75) { cardBig = false; deckBusy = true; root.removeAttribute('data-ck-card-big'); return popupPlace(spot, w, h, { W: win.innerWidth, floorY: mainY() - 8 }); }
    cardBig = true; deckBusy = false; root.setAttribute('data-ck-card-big', '');
    return bigCardPlace(lay, w, h, { W: win.innerWidth, mainY: mainY() });
  }
  /** The quiz card's spot: under the finger mid-drag, else the run's saved spot when it still fits, else p (default). */
  function quizAt(el, w, h, p, opening = null) {
    if (!el?.matches?.(QUIZ_SEL)) return p;
    const size = { w: w * p.k, h: h * p.k };
    let at = null;
    if (quizDrag?.el === el && quizDrag.at) at = quizDrag.at;   // a scan mid-drag keeps it under the finger
    else {
      const saved = readQuiz();
      if (saved) { const [x, y] = fromRef([saved.x, saved.y], lay); at = quizBack({ x, y, ...size }, quizView()); }
    }
    if (at) p = { ...p, x: at.x, y: at.y };
    /* Lane P (Christmas update, 2026-12-16): opening by itself, it keeps clear of the toys on the glass (cockpit-rules
     * quizRoom), or waits; asked from its chip, mid-drag or placed again while it stands, it goes where it always did */
    if (opening && !opening.asked && !quizDrag) {
      const m = lay.rects.main, top = mainY();
      const room = quizRoom({ x: p.x, y: p.y, ...size }, quizToys(), { W: win.innerWidth, top: deckRect(lay).y, bottom: lay.rects.strip.y, btn: { x: m.x, y: top, w: m.w, h: m.y + m.h - top } },
        { waited: opening.waited || 0 });
      if (room.wait) return { ...p, wait: true };
      p = { ...p, x: room.x, y: room.y };
    }
    quizLast = { el, x: p.x, y: p.y, ...size };
    return p;
  }
  function quizMoveTo(d, x, y) {
    d.at = { x, y };
    d.el.style.setProperty('left', `${d.left + x - d.from.x}px`, 'important');
    d.el.style.setProperty('top', `${d.top + y - d.from.y}px`, 'important');
    if (quizLast?.el === d.el) Object.assign(quizLast, { x, y });
  }
  doc.addEventListener('pointerdown', (ev) => {
    const card = ev.target?.closest?.(QUIZ_SEL);
    if (!card || quizDrag || pinch || ev.button > 0 || ev.isPrimary === false || quizLast?.el !== card) return;
    if (!card.hasAttribute('data-pile-on') || card.classList.contains('locked') || !canMoveFrom(ev.target, card)) return;
    quizDrag = { id: ev.pointerId, el: card, x0: ev.clientX, y0: ev.clientY, from: { x: quizLast.x, y: quizLast.y },
      left: parseFloat(card.style.left) || 0, top: parseFloat(card.style.top) || 0, moved: false, at: null };
  }, true);
  doc.addEventListener('pointermove', (ev) => {
    const d = quizDrag; if (!d || ev.pointerId !== d.id) return;
    const dx = ev.clientX - d.x0, dy = ev.clientY - d.y0;
    if (!d.moved) {
      if (glassGesture({ travel: Math.hypot(dx, dy) }) !== 'drag') return;
      d.moved = true;
      try { d.el.setPointerCapture?.(d.id); } catch { /* unsupported pointer */ }
    }
    ev.preventDefault();
    quizMoveTo(d, d.from.x + dx, d.from.y + dy);
  }, { capture: true, passive: false });
  const quizUp = (ev) => {
    const d = quizDrag; if (!d || ev.pointerId !== d.id) return;
    quizDrag = null;
    try { if (d.el.hasPointerCapture?.(d.id)) d.el.releasePointerCapture(d.id); } catch { /* detached capture */ }
    if (!d.moved || !d.at) return;
    const to = quizDrop({ ...d.at, w: quizLast?.w || 0, h: quizLast?.h || 0 }, quizView());
    quizMoveTo(d, to.x, to.y);
    const [x, y] = toRef([to.x, to.y], lay);
    quizSaved = { x, y };
    safe(() => quizStore?.write?.({ seed: quizSeed ?? null, x, y }));
    // the click a drag's release makes is never an answer
    const eatClick = (e) => { e.preventDefault(); e.stopImmediatePropagation(); };
    d.el.addEventListener('click', eatClick, { capture: true, once: true });
    win.setTimeout(() => d.el.removeEventListener('click', eatClick, true), 400);
  };
  for (const type of ['pointerup', 'pointercancel']) doc.addEventListener(type, quizUp, true);

  /* ---- Options: Heads Up and how a ready tag opens ---- */
  let optRow = null;
  function paintOptions() {
    if (!optRow) return;
    optRow.querySelector('input').checked = opts.headsUp;
    for (const b of optRow.querySelectorAll('[data-ck-mode]')) { b.setAttribute('aria-pressed', String(b.dataset.ckMode === opts.mode)); b.disabled = !opts.headsUp; }
  }
  function mountOptions() {
    const o = $('options'); if (!o || $('ck-options')) return;
    optRow = doc.createElement('div'); optRow.id = 'ck-options'; optRow.className = 'ck-opt';
    optRow.innerHTML = `<label class="check"><input type="checkbox"> ${COCKPIT_COPY.headsUp}</label><small>${COCKPIT_COPY.headsUpLine}</small>`
      + `<div class="ck-seg" role="group" aria-label="${COCKPIT_COPY.when}"><button type="button" data-ck-mode="auto">${COCKPIT_COPY.auto}</button><button type="button" data-ck-mode="manual">${COCKPIT_COPY.manual}</button></div>`;
    optRow.querySelector('input').addEventListener('change', (ev) => setPrefs({ headsUp: ev.target.checked }));
    for (const b of optRow.querySelectorAll('[data-ck-mode]')) b.addEventListener('click', () => setPrefs({ mode: b.dataset.ckMode }));
    o.insertBefore(optRow, o.querySelector('.card-buttons') || null);
    paintOptions();
  }

  return {
    on: true,
    pillHost: pills,
    seatAccount,
    fitRow,
    /** Lane T, proof and tests: the strip's rearrange mode, and its order now (tile keys, left to right). */
    get arranging() { return arranging; },
    exitArrange,
    get stripOrder() { const { keyOf } = stripKeys(); return chipsNow().map((c) => keyOf.get(c)); },
    /** Proof: the row's tightening step now (0 = none). */
    get rowStep() { return rowStepNow; },
    get layout() { return lay; },
    get prefs() { return { ...opts }; },
    setPrefs,
    /** ui/dock.js hands over its hooks. */
    attach(hooks) { dock = hooks; },
    /** Round five: the Shop sheet opens over everything, so the object on the glass goes back first (a timed toy folds,
     *  a grown skill toy shrinks, a big object goes back to its place). */
    foldOpen() { if (openS) { const o = openS; closeOpen(o, false); } },
    /** A new dock object. saved = its saved phone state ({ docked, home, pos }); fresh = bought just now. */
    register(s, { saved = null, fresh = false } = {}) {
      s.ckKind = kindOf(s.phone);
      s.ck = { docked: false, home: null, pos: {}, ...(saved && typeof saved === 'object' ? { docked: !!saved.docked, home: saved.home || null, pos: saved.pos && typeof saved.pos === 'object' ? saved.pos : {}, freeW: Number(saved.free) > 0 ? Number(saved.free) : 0 } : {}) };
      list.add(s);
      if (!managed(s)) return;
      // a tap on a resting skill toy grows it (its own controls wait until it is grown). The dock cancels touchstart on
      // a surface it can move, so no click follows a tap there: the release itself grows it, and the click after it is eaten.
      s.root.addEventListener('pointerup', (ev) => {
        if (stateOf(s) !== 'small' || s.gesture?.held || s.gesture?.moved || ev.target.closest?.('.ck-x')) return;
        s.ckGrewAt = now(); grow(s);
      }, true);
      s.root.addEventListener('click', (ev) => {
        if (stateOf(s) === 'small' || now() - (s.ckGrewAt || -1e9) < 450) { ev.preventDefault(); ev.stopPropagation(); }
      }, true);
      s.root.addEventListener('fz-phone-grow', () => { if (stateOf(s) === 'small') grow(s); });
      s.root.addEventListener('fz-phone-fit', () => { if (s.ck && !s.ck.docked) paint(s); });
      if (saved && typeof saved === 'object') {
        if (s.ck.docked) { paint(s); return; }
        const clash = s.ck.home && onScreen().some((i) => i.id !== idOf(s) && i.slot === s.ck.home);
        if (!s.ck.home || clash || (s.ckKind === 'timed' && opts.headsUp)) place(s);
      } else if (s.phone?.startDocked) s.ck.docked = true;
      else place(s, { fresh });
      paint(s); paintNew(s);
    },
    unregister(s) {
      if (openS === s) { openS = null; root.removeAttribute('data-ck-open'); }
      queue.forget(idOf(s)); list.delete(s);
      relayoutPassives();
    },
    paint(s) { paint(s); paintNew(s); },
    /** Saved with the phone layout: whether it waits in the strip, its home slot, where the player put it. */
    saved: (s) => (s.ck ? { docked: !!s.ck.docked, home: s.ck.home || null, pos: s.ck.pos || {}, ...(s.ck.freeW > 0 ? { free: Math.round(s.ck.freeW) } : {}) } : null),
    // a toy on the glass is the one thing in play: nothing behind the glass moves until it folds
    canDrag: (s) => managed(s) && !!s.ck && !s.ck.docked && (!openS || openS === s),
    /** Round seven: a passive thing moves on a plain drag, no hold (ui/dock.js FREE_DRAG_SLOP). Feedback round 1, item 12:
     *  every thing on the glass does, whatever its kind or size; its own drags inside it stay its own (ui/dock.js canMoveFrom). */
    freeDrag: (s) => managed(s) && !!s.ck && !s.ck.docked && (!openS || openS === s),
    /** A press on it: least recently touched docks first; NEW goes; an opened toy stays open while touched. */
    touched(s) { if (!s.ck) return; touch(s); queue.touch(idOf(s), now()); if (s.ckNew) { s.ckNew = false; dropNew(s); } },
    /** Feedback round 1, item 9: the z the dock's raise writes (ui/dock.js raise): an object opened on the glass (open,
     *  grown, big) keeps the glass z it was painted with, so nothing a tap raises comes over it; null leaves the raise. */
    zFor(s) { return s?.ck && managed(s) && GLASS_STATES.has(stateOf(s)) ? GLASS_Z : null; },
    /** A drag ended: remember where, per state, in reference px. */
    moved(s) { if (!s.ck) return; const st = stateOf(s); s.ck.pos = { ...s.ck.pos, [posKey(st)]: toRef([s.x, s.y], lay) }; if (s.ckDragFrom) paint(s); },   // round eight: the drag ended, so lay it out where it landed and drop the transform
    /** Any drag or hold on it ended (ui/dock.js finish), moved or not: the lift never outlives the finger. */
    dragEnd(s) { if (s.ck && s.ckDragFrom) paint(s); },
    chipClick,
    setVisible(s, on) { if (on) { if (s.ck.docked) bringOut(s, { force: false }); } else if (!s.ck.docked) { s.ckUserDocked = false; dockIt(s); } },
    /** The page steps at full rate while a toy is opened or grown (ui/app.js), and the budget seats it first. */
    get toyOpen() { return !!openS; },
    /** Round four, proof and tests: the pinch now, or null. */
    get pinch() { return pinch ? { owner: pinch.s ? ownerOf(pinch.s) : null, ratio: pinch.ratio, decision: pinch.decision || null, done: pinch.done } : null; },
    get lastPinch() { return lastPinch; },
    get openRoot() { return openS?.root || null; },
    /** The popup spot for the pile (ui/pile.js), and where an item of w x h sits in it. */
    popupRect: () => deckParts(lay).center,   // lane S: the pile's slot is the deck's centre
    /** One overlay at a time: a card that fits the spot at 0.75 or more shows there; a bigger one (the quiz, a fork card)
     *  shows whole and centred where an opened toy would stand, and no toy opens while it is up. */
    popupPlace: (w, h, el = null, opening = null) => {   // feedback round 1, item 10: the quiz's own spot
      const p = quizAt(el, w, h, cardPlace(w, h), opening);
      if (p.wait) { cardBig = false; deckBusy = false; root.removeAttribute('data-ck-card-big'); }   // lane P: it waits, so nothing is up
      return p;
    },
    /** Feedback round 1, item 11: the boxes on the glass as last laid out (screen px), so a Mystery Box lands clear of them. */
    taken: () => takenBoxes(),
    /** The pile cleared its card (or showed a small one): toys may open again. */
    popupGone: () => { cardBig = false; deckBusy = false; if (root.hasAttribute('data-ck-card-big')) root.removeAttribute('data-ck-card-big'); },
    emiAt,
    /** EMI's side of the cockpit (ui/unlocks/extras/emi.js): her size and home, her saved spot in reference px under a
     *  phone-only key, the floor above the strip, and Tidy. */
    emi: Object.freeze({
      key: EMI_PHONE_LAYOUT_KEY,
      size: EMI_PHONE_SIZE,
      home: () => emiAt(),
      toRef: (p) => { const [x, y] = toRef([p.x, p.y], lay); return { x, y }; },
      fromRef: (p) => { const [x, y] = fromRef([p.x, p.y], lay); return { x, y }; },
      bottom: () => lay.rects.strip.y,
      /** Round five: where her speech bubble of w x h goes (screen px) when she stands at rect: above her, inside the
       *  screen and off the main button zone (ui/cockpit-rules.js emiBubbleAt). */
      bubble: (rect, w, h) => emiBubbleAt({ emi: rect, w, h, W: win.innerWidth, main: lay.rects.main, top: lay.rects.ctl.y + lay.rects.ctl.h + 4 }),
      onTidy(fn) { tidyFns.add(fn); return () => tidyFns.delete(fn); },
    }),
    mountOptions,
    tidy,
    /** Dev and proof only: give the objects of one owner a descriptor (lane B adds the real ones). */
    describe(owner, phone) {
      for (const s of list) if (managed(s) && s.root.dataset.fzOwner === owner) {
        if (s.ckOpen) fold(s, { quiet: true });
        s.phone = phone || null; s.ckKind = kindOf(s.phone); s.ckTag = null; s.ckReady = false;
        if (!s.ck.docked) place(s, { force: true });
        paint(s);
      }
    },
    get stats() {
      const items = onScreen();
      return { onScreen: items.length, interactive: items.filter((i) => counts(i.kind, i.state)).length, tags: items.filter((i) => i.state === 'tag').length,
        docked: [...list].filter((s) => managed(s) && s.ck.docked).length, open: openS ? (openS.root.dataset.fzOwner || openS.title) : null, line: queue.line.length, cardBig, prefs: { ...opts }, keptMoves };
    },
    stop() { win.clearInterval(tickId); },
  };
}
