/* ui/main-menu.js - the main menu's surface (lane M, owner 2026-11-22; look, motion and timings from the approved mockup,
 * C:/wt-tce/notes/menu-mockup/src.html). The sticker sheet: a slow two-colour crayon spiral, the logo and a column of
 * die-cut sticker rows. Which rows and what they say is ui/menu-model.js; what a press does is the caller's (main.js
 * hands one function per row id, and asks for leave() / flash() itself). This file draws, moves and sounds.
 *
 *   Motion, every piece with an IN and an OUT:
 *     enter   the logo pops in, the rows slap down one by one from alternating sides (replayed on every return)
 *     idle    the logo's slow wiggle, the rows' small drift, the spiral turning (drawn once, then only rotated)
 *     select  the sticker lifts, straightens, its corner peels; press squashes it
 *     leave   the picked sticker bursts the game's star and heart sprites, the others peel off to the sides
 *     rattle  the sealed row shakes
 *   Gentle (body.gentle) and prefers-reduced-motion: fades only. No drift, no turn, no burst.
 *   Idle motion holds (animation-play-state) while the page is hidden or anything covers the menu.
 *   Sounds: the game's own files on its sfx bus (ui hands `sound(name)`), so its mute holds.
 *   Keyboard: arrows move, Home/End jump, Enter or Space presses. Escape is never handled here.
 *   A row that slides in under a resting mouse never selects itself: only a pointer that really moved does.
 *   Phone width: one column, no sideways scroll. */

import { menuKey, sheetScale } from './menu-model.js';
import { llamaSvg } from './llama-pen.js';   // the pen's own drawing; its .lp-ic / .lp-spit rules in styles.css reach the menu
import { BRAND } from '../data/brand.js';
import { isSmall } from './edition.js';
import { EDITION_TAG_COPY } from '../data/content/small-funnel.js';

/**
 * A worn layer (the season's menu snow, wear() below) under the menu's still state: on = the menu is covered or the page
 * hidden, so the layer stops; off again, with the menu open and not away, the layer starts once more. Answers the layer's
 * stop handle, or null. Never two layers: a running layer is kept as it is. Off season there is no worn layer and nothing
 * is called.
 */
export function holdLayer(on, worn, stop, live) {
  if (on) { if (stop) stop(); return null; }
  if (stop || !worn || !live) return stop || null;
  return worn() || null;
}

const THUD = 'cubic-bezier(.2,1.5,.4,1)';
/** The radio corner's fade in and out (ms): Gentle Visuals' floor, never shorter. */
export const RADIO_FADE_MS = 360;
const STAR = 'assets/adcard/sprite-star.webp', HEART = 'assets/adcard/sprite-heart.webp';
const TINTS = ['#ff4fa8', '#7b5cff', '#ffd23f', '#1b1a17'];

const CSS = `
/* The game's own faces: ShopRound (styles.css, Fredoka) and RrMono (ui/recap/recap.css, Courier Prime), same files. */
@font-face { font-family: RrMono; src: url("assets/fonts/courier-prime-700-latin.woff2") format("woff2"); font-weight: 700; font-display: swap; }
body.mm-on #game-controls { visibility: hidden; pointer-events: none; }   /* lock, Depth badge, audio, Wake Up: not on the menu */
#main-menu { position: fixed; inset: 0; z-index: 88; overflow: hidden; background: #f7f5ef; color: #1b1a17; user-select: none; -webkit-user-select: none; isolation: isolate; }
#main-menu[hidden] { display: none; }
#main-menu .mm-bg, #main-menu .mm-fx { position: absolute; inset: 0; pointer-events: none; }
#main-menu .mm-bg { z-index: 0; }
/* The collection either side: the Sticker Book's own cut-out look (ui/sticker-book.js .sb-stk), loose on the sheet. A place
   is clamped inside the screen; one that would sit under the logo or the rows is left out (fit()). */
#main-menu { --mm-k: 1; }
#main-menu .mm-flock { position: absolute; inset: 0; z-index: 1; pointer-events: none; overflow: hidden; }
#main-menu .mm-fly { position: absolute; left: 0; top: 0; will-change: transform; }
#main-menu .mm-fly > span, #main-menu .mm-fly .mm-turn, #main-menu .mm-fly .mm-face { display: block; }
#main-menu .mm-fly .mm-face { animation: mm-hop .62s ease-in-out infinite alternate; }
#main-menu .mm-fly .lp-ic { width: calc(46px * var(--mm-k)); height: calc(50px * var(--mm-k)); filter: drop-shadow(1.5px 0 0 #fff) drop-shadow(-1.5px 0 0 #fff) drop-shadow(0 1.5px 0 #fff) drop-shadow(0 -1.5px 0 #fff); }
#main-menu .mm-fly.back .mm-turn { transform: scaleX(-1); }
#main-menu .mm-spk { position: absolute; left: 0; top: 0; width: var(--s); height: var(--s); margin: calc(var(--s) / -2) 0 0 calc(var(--s) / -2); background: var(--c); clip-path: polygon(50% 0, 63% 37%, 100% 50%, 63% 63%, 50% 100%, 37% 63%, 0 50%, 37% 37%); }
#main-menu .mm-spk.dot { clip-path: none; border-radius: 50%; }
@keyframes mm-hop { to { translate: 0 -5px; } }
@media (prefers-reduced-motion: reduce) { #main-menu .mm-flock { display: none; } }
body.gentle #main-menu .mm-flock { display: none; }
#main-menu .mm-sides { position: absolute; inset: 0; z-index: 2; pointer-events: none; }
#main-menu .sd { --k: 1; --w: calc(var(--s) * var(--k) * var(--mm-k) * 1px); position: absolute; width: var(--w); aspect-ratio: 1; translate: -50% -50%; rotate: calc(var(--r) * 1deg); pointer-events: auto;
  left: clamp(calc(var(--w) / 2), calc(var(--x) * 1%), calc(100% - var(--w) / 2)); top: clamp(calc(var(--w) / 2), calc(var(--y) * 1%), calc(100% - var(--w) / 2));
  transition: scale .2s ${THUD}, rotate .25s ${THUD}; }
#main-menu .sd[hidden] { display: none; }
#main-menu .sd:hover { scale: 1.1; rotate: calc(var(--r) * -.35deg); z-index: 1; }
#main-menu .sd > span { display: grid; place-items: center; width: 100%; height: 100%; animation: mm-drift 6s ease-in-out infinite; animation-delay: calc(var(--i) * -.83s); }
#main-menu .sd img { max-width: 92%; max-height: 92%; object-fit: contain; filter: drop-shadow(2.5px 0 0 #fff) drop-shadow(-2.5px 0 0 #fff) drop-shadow(0 2.5px 0 #fff) drop-shadow(0 -2.5px 0 #fff) drop-shadow(2px 4px 0 rgba(0, 0, 0, .15)); }
#main-menu .sd.round img, #main-menu .sd.ticket img { width: 88%; height: 88%; max-width: none; max-height: none; object-fit: cover; border: 4px solid #fff; background: #fff; filter: drop-shadow(2px 4px 0 rgba(0, 0, 0, .2)); }
#main-menu .sd.round img { border-radius: 50%; object-position: 50% 28%; }
#main-menu .sd.ticket img { border-radius: 8px; }
#main-menu .sd.slot > span { border: 2px dashed #b9ae9a; border-radius: 14px; background: rgba(247, 245, 239, .8); animation: none; }
#main-menu .sd.slot img { max-width: 66%; max-height: 66%; width: auto; height: auto; border: 0; background: transparent; filter: brightness(0); opacity: .13; }
#main-menu .sd.slot:hover { scale: 1.04; }
#main-menu .mm-fx { z-index: 5; }
#main-menu .mm-spiral { display: block; position: absolute; left: 50%; top: 50%; width: max(140%, 900px); aspect-ratio: 1; translate: -50% -50%; opacity: .62; animation: mm-spin 140s linear infinite; }
#main-menu .mm-sheet { position: absolute; inset: 0; z-index: 3; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 14px; padding: 16px; overflow-x: hidden; overflow-y: auto; }
#main-menu .mm-logo, #main-menu .mm-rows { zoom: var(--mm-k); }   /* the whole column, gaps included, from one number */
#main-menu .mm-logo { display: block; width: min(440px, 88%); height: auto; aspect-ratio: 15 / 4; margin: 0 auto; filter: drop-shadow(2px 4px 0 rgba(0, 0, 0, .22)); animation: mm-wig 4.6s ease-in-out infinite; }
/* small edition only: the Courier tag under the title (the recap's .rr-cap look); the full edition never builds it */
#main-menu .mm-edtag { zoom: var(--mm-k); margin: -2px 0 6px; translate: 88px 0; padding: 5px 10px 4px; border-radius: 4px; background: #1b1a17; color: #fff; font: 700 12px/1 RrMono, "Courier New", monospace; letter-spacing: .14em; text-transform: uppercase; white-space: nowrap; rotate: -2deg; box-shadow: 0 0 0 3px #fff, 2px 4px 0 3px rgba(0, 0, 0, .18); }
#main-menu .mm-rows { list-style: none; margin: 0; padding: 0; display: grid; gap: 9px; justify-items: center; }
#main-menu .mm-rows li { animation: mm-drift 5s ease-in-out infinite; animation-delay: calc(var(--i) * -.7s); }
#main-menu .mm-row { --tilt: -1.6deg; --dx: -24px; --fill: #1b1a17; --on: #fff; appearance: none; margin: 0; cursor: pointer; touch-action: manipulation; -webkit-tap-highlight-color: transparent;
  position: relative; display: flex; align-items: center; gap: 10px; min-height: 43px; padding: 6px 21px; border: 0; border-radius: 999px; background: var(--fill); color: var(--on);
  font: 600 20px/1.1 ShopRound, "Arial Rounded MT Bold", "Trebuchet MS", sans-serif; box-shadow: 0 0 0 4px #fff, 2px 5px 0 4px rgba(0, 0, 0, .22); translate: var(--dx) 0; rotate: var(--tilt);
  transition: translate .2s ${THUD}, rotate .2s ${THUD}, scale .2s ${THUD}, box-shadow .2s, filter .25s; }
#main-menu .mm-rows li:nth-child(even) .mm-row { --tilt: 1.4deg; --dx: 24px; }
#main-menu .mm-rows li:nth-child(4n+2) .mm-row { --fill: #ff4fa8; --on: #2a0a1c; }
#main-menu .mm-rows li:nth-child(4n+3) .mm-row { --fill: #7b5cff; }
#main-menu .mm-rows li:nth-child(4n) .mm-row { --fill: #fffdf7; --on: #1b1a17; }
#main-menu .mm-row:focus-visible { outline: 2px solid #d42f86; outline-offset: 2px; }
#main-menu .mm-rows:has(.sel) .mm-row:not(.sel) { filter: saturate(.9) brightness(.98); }
#main-menu .mm-row.sel { rotate: 0deg; scale: 1.09; translate: var(--dx) -3px; box-shadow: 0 0 0 4px #fff, 5px 11px 0 4px rgba(0, 0, 0, .18); z-index: 2; }
#main-menu .mm-row:active, #main-menu .mm-row.down { scale: .95; translate: var(--dx) 2px; box-shadow: 0 0 0 4px #fff, 1px 2px 0 4px rgba(0, 0, 0, .24); transition-duration: .06s; }
#main-menu .mm-peel { position: absolute; right: 3px; top: -4px; width: 20px; height: 20px; background: linear-gradient(225deg, transparent 50%, #fff 50%); border-radius: 0 0 0 7px; filter: drop-shadow(-1px 2px 1px rgba(0, 0, 0, .25)); scale: 0; transform-origin: top right; transition: scale .18s ${THUD}; pointer-events: none; }
#main-menu .mm-row.sel .mm-peel { scale: 1; }
#main-menu .mm-meta, #main-menu .mm-tag { white-space: nowrap; }
#main-menu .mm-meta { padding: 1px 8px; border-radius: 99px; background: color-mix(in srgb, var(--on) 16%, transparent); font: 600 12px ShopRound, "Trebuchet MS", sans-serif; font-variant-numeric: tabular-nums; }
#main-menu .mm-tag { padding: 2px 7px; border-radius: 4px; background: #fff; color: #a3232b; font: 700 10.5px RrMono, "Courier New", monospace; letter-spacing: .04em; rotate: -3deg; }
#main-menu .k-wait .mm-tag { animation: mm-wait 1.3s linear infinite; }
#main-menu .mm-rows li .mm-row.k-door { --fill: #b4b0a6; --on: #1b1a17; }
#main-menu .k-door .mm-tag { color: #444; rotate: 0deg; font: 600 11px ShopRound, "Trebuchet MS", sans-serif; }
#main-menu .mm-rows li .mm-row.k-ready { --fill: #ffd23f; --on: #1b1a17; }
#main-menu .mm-rows li .mm-row.k-sealed { min-width: 214px; justify-content: center; background: rgba(247, 245, 239, .78); color: #5c5a52; box-shadow: none; outline: 3px dashed #5c5a52; outline-offset: 1px; }
#main-menu .mm-rows li .mm-row.k-sealed:focus-visible { outline-color: #d42f86; }
#main-menu .k-sealed::before { content: "?"; font-size: 22px; }
#main-menu .k-sealed .mm-peel { display: none; }
#main-menu .mm-conf { position: absolute; left: 0; top: 0; width: 18px; height: 18px; margin: -9px 0 0 -9px; }
#main-menu i.mm-conf { width: 10px; height: 10px; margin: -5px 0 0 -5px; border-radius: 50%; }
#main-menu.mm-still *, #main-menu.mm-still { animation-play-state: paused !important; }
@keyframes mm-spin { to { rotate: 360deg; } }
@keyframes mm-wait { 0%, 55% { opacity: 1; } 56%, 100% { opacity: .15; } }
@keyframes mm-drift { 0%, 100% { rotate: -.6deg; translate: 0 0; } 50% { rotate: .6deg; translate: 0 -1.5px; } }
@keyframes mm-wig { 0%, 100% { rotate: -1.4deg; } 50% { rotate: 1.2deg; } }
@media (max-width: 900px) { #main-menu .sd { --k: .8; } }
@media (max-width: 620px) {
  #main-menu .mm-fly .lp-ic { width: 38px; height: 42px; }
  /* A phone: eight small ones, tucked half off the edges and behind the rows. */
  #main-menu .sd { --k: .62; left: calc(var(--mx) * 1%); top: calc(var(--my) * 1%); }
  #main-menu .sd:not(.ph) { display: none; }
  #main-menu .mm-row { --dx: -9px; font-size: 17px; padding-inline: 16px; min-height: 42px; }
  #main-menu .mm-rows li:nth-child(even) .mm-row { --dx: 9px; }
}
@media (prefers-reduced-motion: reduce) {
  #main-menu .mm-logo, #main-menu .mm-spiral, #main-menu .mm-rows li, #main-menu .mm-tag { animation: none !important; }
  #main-menu .mm-row, #main-menu .mm-peel { transition: opacity .15s linear, background-color .15s linear !important; }
}
#main-menu.mm-calm .sd > span { animation: none !important; }
#main-menu.mm-calm .sd { transition: none !important; }
body.gentle #main-menu .mm-logo, body.gentle #main-menu .mm-spiral, body.gentle #main-menu .mm-rows li, body.gentle #main-menu .mm-tag { animation: none !important; }
body.gentle #main-menu .mm-row, body.gentle #main-menu .mm-peel { transition: opacity .15s linear, background-color .15s linear !important; }
/* The changelog notepad (owner 2026-12-01, T&C 1.0): a paper pad bottom-left with a pink top band, three binding rings and
   ruled lines, in the stickers' white edge and soft drop shadow, with the version chip beside it. A pink dot hops on its
   corner while there are notes to read (still in Gentle and reduced motion). Never over the rows: on a phone the sheet
   keeps the band above the pad free, and fit() leaves out any side sticker under it. */
#main-menu .mm-note { position: absolute; z-index: 4; left: 16px; bottom: calc(16px + env(safe-area-inset-bottom, 0px)); display: flex; align-items: flex-end; gap: 8px; zoom: var(--mm-k); pointer-events: none; }
#main-menu .mm-pad { appearance: none; position: relative; display: block; margin: 0; padding: 6px; border: 0; background: none; cursor: pointer; pointer-events: auto; touch-action: manipulation; -webkit-tap-highlight-color: transparent; transition: scale .2s ${THUD}, rotate .2s ${THUD}; }
#main-menu .mm-pad:hover { scale: 1.08; rotate: 4deg; }
#main-menu .mm-pad:active { scale: .94; transition-duration: .06s; }
#main-menu .mm-pad:focus-visible { outline: 2px solid #d42f86; outline-offset: 2px; border-radius: 8px; }
#main-menu .mm-paper { position: relative; display: block; width: 46px; height: 56px; rotate: -7deg; border-radius: 4px;
  background: linear-gradient(#ff4fa8 0 12px, transparent 12px), repeating-linear-gradient(transparent 0 8px, #b9cbee 8px 9px) 0 15px / 100% calc(100% - 19px) no-repeat, #fffdf7;
  box-shadow: 0 0 0 3px #fff, 2px 5px 0 3px rgba(0, 0, 0, .18); }
#main-menu .mm-paper::after { content: ""; position: absolute; left: 9px; top: 12px; bottom: 0; width: 1.5px; background: rgba(255, 79, 168, .45); }
#main-menu .mm-ring { position: absolute; top: -5px; width: 6px; height: 11px; border: 2px solid #1b1a17; border-radius: 4px; background: #fffdf7; }
#main-menu .mm-ring:nth-child(1) { left: 8px; } #main-menu .mm-ring:nth-child(2) { left: 19px; } #main-menu .mm-ring:nth-child(3) { left: 30px; }
#main-menu .mm-dot { position: absolute; right: -1px; top: -1px; width: 13px; height: 13px; border-radius: 50%; background: #ff4fa8; box-shadow: 0 0 0 2.5px #fff, 1px 2px 0 2px rgba(0, 0, 0, .2); transform-origin: 50% 100%; scale: 0; transition: scale .2s ${THUD}; }
#main-menu .mm-note.unread .mm-dot { scale: 1; animation: mm-dot-hop 1.8s ease-in-out infinite; }
#main-menu .mm-ver { margin-bottom: 4px; padding: 4px 7px 3px; border-radius: 4px; background: #1b1a17; color: #fff; font: 700 11px/1 RrMono, "Courier New", monospace; letter-spacing: .06em; white-space: nowrap; rotate: 3deg; box-shadow: 0 0 0 2.5px #fff, 2px 3px 0 2.5px rgba(0, 0, 0, .16); }
@keyframes mm-dot-hop { 0%, 46%, 100% { translate: 0 0; scale: 1 1; } 14% { translate: 0 -10px; scale: .9 1.12; } 28% { translate: 0 0; scale: 1.28 .74; } 36% { translate: 0 -2px; scale: .94 1.06; } }
@media (max-width: 620px) {
  #main-menu .mm-note { left: 10px; bottom: calc(10px + env(safe-area-inset-bottom, 0px)); }
  #main-menu.mm-has-note .mm-sheet { padding-bottom: calc(88px + env(safe-area-inset-bottom, 0px)); }
}
#main-menu.mm-phone .mm-pad { min-width: 44px; min-height: 44px; }
#main-menu.mm-phone.mm-has-note .mm-sheet { padding-bottom: calc(88px + env(safe-area-inset-bottom, 0px)); }
@media (prefers-reduced-motion: reduce) { #main-menu .mm-note.unread .mm-dot { animation: none !important; } #main-menu .mm-pad, #main-menu .mm-dot { transition: none !important; } }
#main-menu.mm-calm .mm-note.unread .mm-dot, body.gentle #main-menu .mm-note.unread .mm-dot { animation: none !important; }
body.gentle #main-menu .mm-pad, body.gentle #main-menu .mm-dot { transition: none !important; }
/* The lo-fi radio bottom-right (owner 2026-12-17, ui/menu-radio.js): the in-game radio's own pill (assets/lofi/player.css),
   no desk art, mirrored on the notepad's corner. Never over the rows (the phone keeps the same bottom band free as for the
   pad) and fit() leaves out any side sticker under it. It comes and goes with fades only, 300 ms or longer. */
#main-menu .mm-radio { position: absolute; z-index: 4; right: 16px; bottom: calc(16px + env(safe-area-inset-bottom, 0px)); width: 216px; zoom: var(--mm-k); }
#main-menu .mm-radio .fm-object .fm-pill { width: 100%; margin: 0; font-size: 13px; box-shadow: 0 0 0 3px #fff, 2px 5px 0 3px rgba(0, 0, 0, .18); }
/* A paused title stays on one line, as the in-game phone pill's (ui/unlocks/lofi-player.js), so the pill never grows past the band. */
#main-menu .mm-radio .fm-object.fm-still .fm-entry { white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
@media (max-width: 620px) {
  #main-menu .mm-radio { right: 10px; bottom: calc(10px + env(safe-area-inset-bottom, 0px)); width: 188px; }
  #main-menu.mm-has-radio .mm-sheet { padding-bottom: calc(88px + env(safe-area-inset-bottom, 0px)); }
}
/* The phone's tap pads, as the in-game radio's on the phone cockpit (ui/unlocks/lofi-player.js, lane T): 44 px buttons
   with an 8 px gap, standing on the waveform. */
@media (max-width: 620px) { #main-menu .mm-radio .fm-object .fm-controls { position: relative; gap: 8px; justify-content: flex-start; min-height: 44px; }
  #main-menu .mm-radio .fm-object .fm-pill .fm-controls :is(.fm-toggle, .fm-next, .fm-prev) { z-index: 1; width: 44px; height: 44px; font-size: 21px; }
  #main-menu .mm-radio .fm-object .fm-pill .fm-controls :is(.fm-next, .fm-prev) { background: #ece4dae6; color: var(--fm-ink, #39303a); }
  #main-menu .mm-radio .fm-object .fm-wave { position: absolute; inset: 0; width: 100%; height: 100%; margin: 0; } }
#main-menu.mm-phone .mm-radio .fm-object .fm-pill button { min-width: 44px; min-height: 44px; }
`;

/** The spiral: two crayon arms in the logo's pink and violet, drawn once. */
function drawSpiral(c) {
  const n = 900, g = c.getContext?.('2d');
  c.width = c.height = n;
  if (!g) return;
  g.translate(n / 2, n / 2); g.lineCap = 'round'; g.lineJoin = 'round';
  ['#ff69b4', '#7b5cff'].forEach((col, k) => {
    for (let pass = 0; pass < 3; pass++) {
      g.beginPath();
      for (let t = 0; t <= Math.PI * 2 * 5.4; t += .04) {
        const r = 4 + t * 13.2 + (pass ? Math.sin(t * 9 + pass * 2) * 2.2 : 0), a = t + k * Math.PI;
        if (t) g.lineTo(Math.cos(a) * r, Math.sin(a) * r); else g.moveTo(Math.cos(a) * r, Math.sin(a) * r);
      }
      g.strokeStyle = col; g.globalAlpha = pass ? .4 : .85; g.lineWidth = pass ? 15 - pass * 3 : 11; g.stroke();
    }
  });
}

/**
 * Opens the menu. rows: () => the model's rows (asked again on every entrance). actions: { [rowId]: (ev, el, row) }.
 * gentle: () => bool. sound: (name) => void, names 'land' | 'tick' | 'press' | 'burst' | 'denied'.
 * llamas: () => the herd's props (ui/llama-pen.js PROPS) once the llama ending is reached, else null: the flying llamas.
 * sides: () => [{ kind: 'got'|'slot'|'portrait', src, cls, spot, side }] (ui/menu-model.js sideStickers, art resolved).
 * notepad: the changelog notepad bottom-left (owner 2026-12-01), or null for none: { version: '1.0', dot: () => bool (notes
 * to read, or a newer build), open: (ev) => void (the notes card, ui/notes-card.js), label: (dot) => accessible name,
 * phone: bool (the phone shell: same corner, at least 44 px) }.
 * radio: the lo-fi radio bottom-right (owner 2026-12-17, ui/menu-radio.js menuRadio), or null for none: { mount(slot, { win,
 * calm, still, ready }) -> { stop() } }, mounted while the menu shows, stopped when it hides for a visit and when it closes.
 * Answers { el, open, refresh(), rattle(id), flash(id), leave(id, { back }), hide(), show(), focus(), close(), paintNotepad() }.
 */
export function openMainMenu({ doc = document, rows, actions = {}, gentle = () => false, sound = () => {}, sides = () => [], llamas = () => null, logo = 'assets/adcard/logo.webp', edTag = isSmall() ? EDITION_TAG_COPY.tag : null, notepad = null, radio = null }) {
  const win = doc.defaultView;
  if (!doc.getElementById('main-menu-css')) { const st = doc.createElement('style'); st.id = 'main-menu-css'; st.textContent = CSS; doc.head.appendChild(st); }
  const calm = () => !!gentle() || !!win?.matchMedia?.('(prefers-reduced-motion: reduce)').matches;
  const mk = (tag, cls, parent) => { const e = doc.createElement(tag); if (cls) e.className = cls; parent?.appendChild(e); return e; };

  const root = mk('nav'); root.id = 'main-menu';
  const bg = mk('div', 'mm-bg', root); bg.setAttribute('aria-hidden', 'true');
  const spiral = mk('canvas', 'mm-spiral', bg);
  const sheet = mk('div', 'mm-sheet', root);
  const img = mk('img', 'mm-logo', sheet); img.src = logo; img.alt = BRAND.game; img.width = 904; img.height = 240;
  /* What moves as the logo: the picture itself, or in season the box wear() put it in (ui/season-menu.js). */
  let logoBox = img, wornLayer = null, layerStop = null;
  /* The small edition's tag beside the title (in flow under it, never over the logo). Full: nothing is built. */
  const tag = edTag ? mk('span', 'mm-edtag', sheet) : null;
  if (tag) tag.textContent = edTag;
  const list = mk('ul', 'mm-rows', sheet);
  const fx = mk('div', 'mm-fx', root); fx.setAttribute('aria-hidden', 'true');
  const sideLayer = mk('div', 'mm-sides'); sideLayer.setAttribute('aria-hidden', 'true');
  root.insertBefore(sideLayer, sheet);
  const flock = mk('div', 'mm-flock'); flock.setAttribute('aria-hidden', 'true');
  root.insertBefore(flock, sideLayer);
  /* The changelog notepad: the pad (a button: a tap, Enter or Space opens the notes) and the version chip beside it. */
  let note = null, pad = null;
  if (notepad) {
    note = mk('div', 'mm-note', root);
    pad = mk('button', 'mm-pad', note); pad.type = 'button';
    const paper = mk('span', 'mm-paper', pad); paper.setAttribute('aria-hidden', 'true');
    for (let i = 0; i < 3; i++) mk('i', 'mm-ring', paper);
    mk('span', 'mm-dot', pad).setAttribute('aria-hidden', 'true');
    const chip = mk('span', 'mm-ver', note); chip.textContent = 'v' + notepad.version; chip.setAttribute('aria-hidden', 'true');
    root.classList.add('mm-has-note');
    if (notepad.phone) root.classList.add('mm-phone');
    pad.addEventListener('click', (ev) => { if (open && !away) notepad.open?.(ev); });
  }
  /* The radio's corner: after the notepad, so the keyboard reaches it after the rows and the pad. */
  let radioSlot = null, radioNow = null;
  if (radio) { radioSlot = mk('div', 'mm-radio', root); root.classList.add('mm-has-radio'); }
  const paintNotepad = () => {
    if (!note) return;
    const dot = !!notepad.dot?.();
    note.classList.toggle('unread', dot);
    pad.setAttribute('aria-label', `${notepad.label?.(dot) ?? ''} v${notepad.version}`.trim());
  };
  const setScale = () => root.style.setProperty('--mm-k', String(sheetScale(win.innerWidth, win.innerHeight)));
  setScale();
  let sideEls = [];
  doc.body.appendChild(root);
  doc.body.classList.add('mm-on');
  drawSpiral(spiral);

  let model = [], els = [], sel = 0, open = true, away = false, busy = false, token = 0, anims = [], timers = [];
  let px = -1, py = -1, moved = false;
  const onMove = (e) => { moved = e.clientX !== px || e.clientY !== py; px = e.clientX; py = e.clientY; };
  doc.addEventListener('pointermove', onMove, true);

  /* ---- motion helpers: calm keeps only the fades ---- */
  function an(el, frames, o) {
    if (!el?.animate) return null;
    if (calm()) {
      const a = frames[0].opacity, b = frames[frames.length - 1].opacity;
      if (a === undefined && b === undefined) return null;
      frames = [{ opacity: a ?? 1 }, { opacity: b ?? 1 }];
      o = { ...o, duration: Math.min(o.duration || 200, 220), delay: Math.min(o.delay || 0, 160), easing: 'linear' };
    }
    const x = el.animate(frames, o); anims.push(x); return x;
  }
  const done = (x) => (x ? x.finished.then(() => {}, () => {}) : Promise.resolve());
  const later = (ms, fn) => { timers.push(win.setTimeout(fn, calm() ? Math.min(ms, 160) : ms)); };
  function clearFx() {
    for (const x of anims) { try { x.cancel(); } catch { /* gone */ } }
    anims = [];
    for (const t of timers) win.clearTimeout(t);
    timers = [];
    fx.replaceChildren();
  }
  const quiet = (name) => { if (!busy) sound(name); };

  /* ---- the rows ---- */
  function select(i, silent = false) {
    if (i === sel && els[i]?.classList.contains('sel')) return;
    els[sel]?.classList.remove('sel'); sel = i; els[sel]?.classList.add('sel');
    if (!silent) quiet('tick');
  }
  /* ---- the collection: not a door, not focusable; it wiggles and nothing else ---- */
  function wiggle(d) { an(d.firstChild, [{ transform: 'rotate(0deg)' }, { transform: 'rotate(-8deg)' }, { transform: 'rotate(6deg)' }, { transform: 'rotate(-3deg)' }, { transform: 'rotate(0deg)' }], { duration: 340, easing: 'ease-out' }); }
  function drawSides() {
    sideLayer.replaceChildren(); sideEls = [];
    sides().forEach((it, i) => {
      const d = mk('div', `sd ${it.side}${it.kind === 'slot' ? ' slot' : ''}${it.cls ? ' ' + it.cls : ''}${it.spot.m ? ' ph' : ''}`, sideLayer);
      const p = it.spot;
      d.style.cssText = `--x:${p.x};--y:${p.y};--s:${p.s};--r:${p.r};--i:${i}` + (p.m ? `;--mx:${p.m[0]};--my:${p.m[1]}` : '');
      const im = mk('img', '', mk('span', '', d));
      im.alt = ''; im.decoding = 'async'; im.loading = 'lazy'; im.draggable = false; im.src = it.src;
      d.addEventListener('pointerenter', () => { if (moved && !busy) wiggle(d); });
      d.addEventListener('click', () => { if (!busy) { wiggle(d); sound('tick'); } });
      sideEls.push(d);
    });
    fit();
  }
  /* The bottom band: the radio pill never covers a row or the notepad's version chip. Measured on the real layout, never a
     fixed width: the list's own box (the rows' slap-in and drift are transforms, which never move it) widened by a row's
     sideways set and its lift, and the pill's (it only fades). A phone too narrow for both corners lifts the pill just
     above the part of the notepad it would lie over, the version chip or the pad (k is 1 there, so their layout offsets
     are screen pixels, free of the notepad's entrance);
     the sheet then keeps the rows above the pill's real top. With no pill on the page (mounting, or stopped for a visit)
     the last clearance stands, so a return never shifts the rows. */
  function clearBand() {
    if (!radioSlot || !radioSlot.getBoundingClientRect().height) return;
    radioSlot.style.bottom = ''; sheet.style.paddingBottom = '';
    const k = parseFloat(root.style.getPropertyValue('--mm-k')) || 1, H = root.clientHeight;
    if (note && win.innerWidth <= 620) {
      const left = radioSlot.getBoundingClientRect().left;
      const tops = [pad, note.querySelector('.mm-ver')].filter((e) => e && left < note.offsetLeft + e.offsetLeft + e.offsetWidth + 6).map((e) => note.offsetTop + e.offsetTop);
      if (tops.length) radioSlot.style.bottom = `${(H - Math.min(...tops) + 6) / k}px`;
    }
    const p = radioSlot.getBoundingClientRect(), l = list.getBoundingClientRect(), mx = 30 * k + l.width * 0.05;
    if (l.right + mx > p.left && l.left - mx < p.right && l.bottom + 8 > p.top) {
      const need = H - p.top + 8;
      if (need > (parseFloat(win.getComputedStyle(sheet).paddingBottom) || 0)) sheet.style.paddingBottom = `${need}px`;
    }
  }
  /* Leave out any place that would sit under the logo or the rows (a narrow window). Read once per draw and resize. */
  function fit() {
    clearBand();
    /* A phone keeps its stickers tucked behind the rows on purpose; only the notepad's corner is kept clear there. */
    const narrow = win.innerWidth <= 620;
    if (!sideEls.length || (narrow && !note && !radioSlot)) { for (const d of sideEls) d.hidden = false; return; }
    const boxes = (narrow ? [note, radioSlot] : [logoBox, tag, list, note, radioSlot]).filter(Boolean).map((e) => e.getBoundingClientRect()).map((r) => ({ l: r.left - 34, r: r.right + 34, t: r.top - 8, b: r.bottom + 8 }));
    for (const d of sideEls) {
      d.hidden = false;
      const r = d.getBoundingClientRect();
      d.hidden = boxes.some((q) => r.left < q.r && r.right > q.l && r.top < q.b && r.bottom > q.t);
    }
  }
  let fitTimer = 0;
  const onResize = () => { win.clearTimeout(fitTimer); fitTimer = win.setTimeout(() => { setScale(); fit(); }, 150); };
  win.addEventListener('resize', onResize);
  /* The pill's own size changes (its stylesheet arriving after the mount, a title): the band is read again. */
  const bandWatch = radioSlot && win.ResizeObserver ? new win.ResizeObserver(() => fit()) : null;
  bandWatch?.observe(radioSlot);

  function draw() {
    model = rows();
    list.replaceChildren(); els = [];
    model.forEach((r, i) => {
      const li = mk('li', '', list), b = mk('button', 'mm-row' + (r.kind ? ` k-${r.kind}` : ''), li);
      li.style.setProperty('--i', i);
      b.type = 'button'; b.dataset.row = r.id;
      if (r.label) mk('span', 'mm-lab', b).textContent = r.label;
      if (r.meta) mk('span', 'mm-meta', b).textContent = r.meta;
      if (r.tag) mk('span', 'mm-tag', b).textContent = r.tag;
      mk('span', 'mm-peel', b).setAttribute('aria-hidden', 'true');
      if (r.aria) b.setAttribute('aria-label', r.aria);
      /* Only a pointer that really moved selects: a row sliding in under a resting mouse never steals the keyboard's place. */
      b.addEventListener('pointermove', () => { if (moved && !busy) select(i); });
      b.addEventListener('focus', () => select(i, true));
      b.addEventListener('click', (ev) => press(i, ev));
      els.push(b);
    });
    sel = Math.max(0, Math.min(sel, els.length - 1));
    els[sel]?.classList.add('sel');
    root.classList.toggle('mm-calm', calm());
    paintNotepad();
    drawSides();
  }
  function press(i, ev) {
    if (!open || away || busy) return;
    const r = model[i];
    select(i, true);
    const fn = actions[r?.id];
    if (fn) fn(ev, els[i], r); else rattle(r?.id);
  }
  const rowOf = (id) => els[model.findIndex((r) => r.id === id)];
  function flash(id) {
    const el = rowOf(id); if (!el) return;
    sound('press');
    el.classList.add('down'); win.setTimeout(() => el.classList.remove('down'), 120);
  }
  function rattle(id) {
    const el = rowOf(id); if (!el) return;
    sound('denied');
    if (calm()) an(el, [{ opacity: .4 }, { opacity: 1 }], { duration: 200 });
    else an(el, [{ transform: 'translateX(0)' }, { transform: 'translateX(-7px)' }, { transform: 'translateX(6px)' }, { transform: 'translateX(-3px)' }, { transform: 'translateX(0)' }], { duration: 280, easing: 'ease-out' });
  }

  /* ---- the radio's corner: fades only, never shorter than RADIO_FADE_MS, in calm and full motion alike ---- */
  function fadeRadio(on) {
    if (!radioSlot?.animate) return;
    const x = radioSlot.animate([{ opacity: on ? 0 : 1 }, { opacity: on ? 1 : 0 }], { duration: RADIO_FADE_MS, delay: on && !calm() ? 420 : 0, easing: 'linear', fill: on ? 'backwards' : 'forwards' });
    anims.push(x);
  }
  function mountRadio() {
    if (!radioSlot || radioNow) return;
    radioNow = radio.mount(radioSlot, { win, calm, still: () => !!doc.hidden || covered() || away || !open, ready: () => fit() }) || null;
  }
  function stopRadio() { radioNow?.stop?.(); radioNow = null; }

  /* ---- arrive: the logo pops, the rows slap down one by one from alternating sides ---- */
  async function enter() {
    const my = ++token;
    busy = true;
    clearFx();
    let last = an(logoBox, [{ transform: 'scale(0) rotate(-16deg)', opacity: 0 }, { transform: 'scale(1) rotate(0deg)', opacity: 1 }], { duration: 430, easing: THUD, fill: 'backwards' });
    later(140, () => sound('land'));
    if (tag) an(tag, [{ transform: 'scale(1.7) rotate(-9deg)', opacity: 0 }, { transform: 'scale(1) rotate(0deg)', opacity: 1 }], { duration: 260, delay: 300, easing: THUD, fill: 'backwards' });
    if (note) an(note, [{ transform: 'translate(-40px,30px) scale(1.6) rotate(-18deg)', opacity: 0 }, { transform: 'translate(0,0) scale(1) rotate(0deg)', opacity: 1 }], { duration: 280, delay: 420, easing: THUD, fill: 'backwards' });
    fadeRadio(true);
    els.forEach((r, i) => {
      const g = i % 2 ? 1 : -1;
      last = an(r, [{ transform: `translate(${g * 130}px,-46px) scale(1.55) rotate(${g * 19}deg)`, opacity: 0 }, { transform: 'translate(0,0) scale(1) rotate(0deg)', opacity: 1 }],
        { duration: 300, delay: 300 + i * 70, easing: THUD, fill: 'backwards' }) || last;
      later(430 + i * 70, () => sound('land'));
    });
    sideEls.forEach((d, i) => {
      if (d.hidden) return;
      const g = d.classList.contains('lf') ? -1 : 1;
      const x = an(d, [{ transform: `translate(${-g * 60}px,-30px) scale(1.8) rotate(${g * 26}deg)`, opacity: 0 }, { transform: 'translate(0,0) scale(1) rotate(0deg)', opacity: 1 }],
        { duration: 260, delay: 480 + i * 30, easing: THUD, fill: 'backwards' });
      if (i % 3 === 0) later(600 + i * 30, () => sound('land'));
      if (i > 12) last = x || last;
    });
    await done(last);
    if (my === token) busy = false;
  }

  /* ---- leave: the picked sticker bursts, everything else peels off toward its own side ---- */
  function burst(el, n = 18) {
    if (calm()) return;
    const a = el.getBoundingClientRect(), s = root.getBoundingClientRect(), cx = a.left - s.left + a.width / 2, cy = a.top - s.top + a.height / 2;
    for (let i = 0; i < n; i++) {
      let p;
      if (i % 3 === 2) { p = mk('i', 'mm-conf', fx); p.style.background = TINTS[i % 4]; } else { p = mk('img', 'mm-conf', fx); p.alt = ''; p.src = i % 3 ? HEART : STAR; }
      const ang = Math.random() * Math.PI * 2, d = 60 + Math.random() * 90, dx = Math.cos(ang) * d, dy = Math.sin(ang) * d * .7 - 30, rz = (Math.random() - .5) * 320;
      const x = p.animate([{ transform: `translate(${cx}px,${cy}px) scale(.3)`, opacity: 1 }, { transform: `translate(${cx + dx * .8}px,${cy + dy}px) scale(1.1) rotate(${rz / 2}deg)`, opacity: 1, offset: .5 },
        { transform: `translate(${cx + dx}px,${cy + dy + 70}px) scale(.7) rotate(${rz}deg)`, opacity: 0 }], { duration: 620 + Math.random() * 280, easing: 'cubic-bezier(.15,.7,.3,1)' });
      anims.push(x);
      x.onfinish = () => p.remove();
    }
  }
  /** The leave, then the door. back: the door is a sheet or card over the menu, so the entrance replays when it goes. */
  async function leave(id, { back = false } = {}) {
    const el = rowOf(id);
    if (!el || busy) return;
    const my = ++token;
    busy = true;
    el.classList.add('down'); win.setTimeout(() => el.classList.remove('down'), 120);
    sound('burst'); burst(el);
    an(logoBox, [{ transform: 'scale(1)', opacity: 1 }, { transform: 'scale(.4) rotate(12deg)', opacity: 0 }], { duration: 260, delay: 120, easing: 'ease-in', fill: 'forwards' });
    if (tag) an(tag, [{ transform: 'scale(1)', opacity: 1 }, { transform: 'scale(.5) rotate(-10deg)', opacity: 0 }], { duration: 220, delay: 100, easing: 'ease-in', fill: 'forwards' });
    if (note) an(note, [{ transform: 'translate(0,0) rotate(0deg)', opacity: 1 }, { transform: 'translate(-180px,60px) rotate(-40deg)', opacity: 0 }], { duration: 300, delay: 40, easing: 'cubic-bezier(.5,0,.9,.5)', fill: 'forwards' });
    fadeRadio(false);
    els.forEach((r, i) => {
      if (r === el) return;
      const g = i % 2 ? 1 : -1;
      an(r, [{ transform: 'translate(0,0) rotate(0deg)', opacity: 1 }, { transform: `translate(${g * (180 + Math.random() * 140)}px,${(Math.random() - .5) * 240}px) rotate(${(Math.random() - .5) * 100}deg)`, opacity: 0 }],
        { duration: 300, delay: 60 + i * 28, easing: 'cubic-bezier(.5,0,.9,.5)', fill: 'forwards' });
    });
    sideEls.forEach((d, i) => {
      if (d.hidden) return;
      const g = d.classList.contains('lf') ? -1 : 1;
      an(d, [{ transform: 'translate(0,0) rotate(0deg)', opacity: 1 }, { transform: `translate(${g * (240 + Math.random() * 160)}px,${(Math.random() - .5) * 180}px) rotate(${g * (20 + Math.random() * 40)}deg)`, opacity: 0 }],
        { duration: 300, delay: i * 12, easing: 'cubic-bezier(.5,0,.9,.5)', fill: 'forwards' });
    });
    await done(an(el, [{ transform: 'scale(1)', opacity: 1 }, { transform: 'scale(1.28)', opacity: 1, offset: .45 }, { transform: 'scale(.2)', opacity: 0 }], { duration: 420, delay: 160, easing: 'ease-in-out', fill: 'forwards' }));
    if (my !== token) return;
    /* A leave that does not come back (New run, Continue): the radio ends here, the same full stop as hide(), so nothing
       the door opens next (the Renewal Sky over a New run) plays over it. */
    if (back) returnWhenUncovered(my); else stopRadio();
  }
  /* A sheet or card the door opened: wait to see it (up to 1.5 s, the book loads its art first), then for it to go. */
  function returnWhenUncovered(my) {
    const t0 = win.performance.now();
    let seen = false;
    const look = () => {
      if (my !== token || !open || away) return;
      if (covered()) seen = true;
      else if (seen || win.performance.now() - t0 > 1500) { enter().then(() => els[sel]?.focus({ preventScroll: true })); mountRadio(); return; }
      timers.push(win.setTimeout(look, 150));
    };
    look();
  }

  /* ---- cover and hidden: keys stand down, idle motion holds ---- */
  const covered = () => !!doc.querySelector('.backdrop:not([hidden]):not(.clear), #sticker-book:not([hidden]), #renewal-menu:not([hidden]), #ps-sky');
  /* The Renewal Sky over the menu (a New run's nudge, or the Renewal row's door) has its own sound: the radio stops in full
     while it is there, and mounts again only when the menu is really back (show(), or the door's return above). */
  const still = () => {
    const on = !!doc.hidden || covered();
    if (doc.querySelector('#ps-sky')) stopRadio();
    root.classList.toggle('mm-still', on);
    for (const f of flying) f.hold(on);
    layerStop = holdLayer(on, wornLayer, layerStop, open && !away);
  };

  /* ---- the flying llamas (the approved mockup's sendLlama / flockLoop): only once the llama ending is reached, never in
     Gentle or reduced motion. One every 7 to 12 s, now and then a second, each on its own lazy arc behind the collection
     and the rows, spitting once (the pen's own .lp-spit; the pen has no spit sound, so this is silent) and leaving a
     small sparkly trail. No layout is read: the trail follows the flight's own numbers. ---- */
  const flying = new Set();
  let flockTimer = 0;
  const FLY_TINTS = ['#ff4fa8', '#7b5cff', '#ff69b4', '#1b1a17'];
  const flockOn = () => !!llamas()?.length && !calm();
  function sendLlama() {
    const props = llamas();
    if (!props?.length || calm() || flying.size >= 5 || doc.hidden || covered() || away || !open) return;
    const W = root.clientWidth, H = root.clientHeight, back = Math.random() < .5, dur = 9000 + Math.random() * 4000;
    const top = (.1 + Math.random() * .68) * H, sway = (34 + Math.random() * 50) * (Math.random() < .5 ? -1 : 1), spitAt = dur * (.3 + Math.random() * .32);
    const f = mk('div', 'mm-fly' + (back ? ' back' : ''), flock);
    f.style.top = top + 'px';
    const arc = mk('span', '', f), turn = mk('span', 'mm-turn', arc), face = mk('span', 'mm-face', turn);
    face.innerHTML = llamaSvg(props[Math.floor(Math.random() * props.length)]);
    const x0 = back ? W + 70 : -70, x1 = back ? -70 : W + 70;
    const a = f.animate([{ transform: `translateX(${x0}px)` }, { transform: `translateX(${x1}px)` }], { duration: dur, easing: 'linear' });
    const b = arc.animate([{ transform: 'translateY(0) rotate(-5deg)' }, { transform: `translateY(${sway}px) rotate(4deg)`, offset: .5 }, { transform: 'translateY(0) rotate(-5deg)' }], { duration: dur, easing: 'ease-in-out' });
    let spat = false, held = false;
    const trail = win.setInterval(() => {
      if (held) return;
      const t = Number(a.currentTime) || 0, q = Math.min(1, t / dur);
      if (!spat && t >= spitAt) { spat = true; face.classList.add('lp-spit'); win.setTimeout(() => face.classList.remove('lp-spit'), 1050); }
      const x = x0 + (x1 - x0) * q, y = top + sway * Math.sin(Math.PI * q) + 28;
      if (x < -40 || x > W + 40) return;
      const dot = Math.random() < .3, sp = mk('i', 'mm-spk' + (dot ? ' dot' : ''));
      sp.style.cssText = `--s:${dot ? 3 + Math.random() * 2 : 6 + Math.random() * 5}px;--c:${FLY_TINTS[Math.floor(Math.random() * 4)]}`;
      flock.insertBefore(sp, flock.firstChild);
      const ox = x + (back ? 20 : -20) + (Math.random() - .5) * 10, oy = y + (Math.random() - .5) * 18;
      sp.animate([{ transform: `translate(${ox}px,${oy}px) scale(.3) rotate(0deg)`, opacity: 0 }, { transform: `translate(${ox}px,${oy}px) scale(1) rotate(40deg)`, opacity: 1, offset: .25 },
        { transform: `translate(${ox + (back ? 1 : -1) * (6 + Math.random() * 10)}px,${oy + 4 + Math.random() * 10}px) scale(.2) rotate(120deg)`, opacity: 0 }],
        { duration: 700 + Math.random() * 300, easing: 'ease-out' }).onfinish = () => sp.remove();
    }, 100);
    const me = {
      hold(on) { held = on; if (on) { a.pause(); b.pause(); } else { a.play(); b.play(); } },
      stop() { a.cancel(); },
    };
    const end = () => { win.clearInterval(trail); f.remove(); flying.delete(me); };
    a.onfinish = end; a.oncancel = end;
    flying.add(me);
  }
  function flockLoop(first) {
    win.clearTimeout(flockTimer);
    if (!open) return;
    if (!flockOn()) { for (const f of [...flying]) f.stop(); flockTimer = win.setTimeout(() => flockLoop(true), 2000); return; }   // Gentle may be switched off
    flockTimer = win.setTimeout(() => { sendLlama(); if (Math.random() < .25) win.setTimeout(sendLlama, 1500); flockLoop(); }, first ? 1800 : 7000 + Math.random() * 5000);
  }
  const grounded = () => { for (const f of [...flying]) f.stop(); flock.replaceChildren(); };
  const holdTimer = win.setInterval(still, 400);
  doc.addEventListener('visibilitychange', still);

  function onKey(e) {
    if (!open || away || busy || e.altKey || e.ctrlKey || e.metaKey || covered()) return;
    const n = menuKey(e.key, sel, els.length);
    if (n !== null) { e.preventDefault(); select(n); els[n].focus({ preventScroll: true }); return; }
    if ((e.key === 'Enter' || e.key === ' ') && !e.target?.closest?.('#main-menu button')) { e.preventDefault(); press(sel, e); }
  }
  doc.addEventListener('keydown', onKey);

  draw();
  enter();
  mountRadio();
  flockLoop(true);
  els[sel]?.focus({ preventScroll: true });

  return {
    el: root,
    get open() { return open; },
    get busy() { return busy; },
    refresh() { if (open && !away) { draw(); els[sel]?.focus({ preventScroll: true }); } },
    rattle,
    flash,
    leave,
    /** Out of the way for a visit: hidden, the game's controls back (the Expo uses Wake Up and the pause card). */
    hide() { if (!open) return; ++token; clearFx(); grounded(); stopRadio(); if (layerStop) { layerStop(); layerStop = null; } away = true; busy = false; root.hidden = true; doc.body.classList.remove('mm-on'); },
    /** Back after the visit: the rows asked again and the entrance replayed, the keyboard's place kept. */
    show() {
      if (!open) return;
      away = false; root.hidden = false; doc.body.classList.add('mm-on');
      if (wornLayer && !layerStop) layerStop = wornLayer() || null;
      draw(); enter(); mountRadio(); els[sel]?.focus({ preventScroll: true });
    },
    /**
     * In season only (ui/season-menu.js, which main.js loads behind sim/season.js isChristmas): dressing that rides the
     * menu. box: an element the logo goes into; from then on the box is what moves as the logo (the entrance in flight
     * moves over to it, same frames, same moment), so what the box carries pops, wiggles and leaves with the logo.
     * layer: () => stop, started now and on every return from a visit, stopped when the menu hides and when it is gone.
     * Answers whether the menu took it. Off season nothing calls it and the menu is as it always was.
     */
    wear({ box = null, layer = null } = {}) {
      if (!open) return false;
      if (box && logoBox === img) {
        sheet.insertBefore(box, img);
        box.appendChild(img);
        for (const a of anims.filter((x) => x.effect?.target === img)) {
          const b = box.animate?.(a.effect.getKeyframes(), a.effect.getTiming());
          if (b) { b.currentTime = a.currentTime; anims.push(b); }
          a.cancel();
        }
        logoBox = box;
      }
      if (layer && !wornLayer) { wornLayer = layer; if (!away) layerStop = layer() || null; }
      return true;
    },
    focus() { els[sel]?.focus({ preventScroll: true }); },
    /** The notepad's dot again (the notes were read, or the website found a newer build). */
    paintNotepad,
    /** The menu goes for good (Continue, New run): whatever leave() left is faded out, then removed. */
    close() {
      if (!open) return Promise.resolve();
      open = false;
      ++token;
      stopRadio();   // the run's own radio, if it has one, is the only one from here
      win.clearInterval(holdTimer);
      win.removeEventListener('resize', onResize);
      bandWatch?.disconnect();
      win.clearTimeout(flockTimer);
      grounded();
      doc.removeEventListener('visibilitychange', still);
      doc.body.classList.remove('mm-on');
      doc.removeEventListener('keydown', onKey);
      doc.removeEventListener('pointermove', onMove, true);
      const a = root.animate?.([{ opacity: 1 }, { opacity: 0 }], { duration: calm() ? 160 : 200, easing: 'ease-in', fill: 'forwards' });
      const gone = () => { clearFx(); if (layerStop) { layerStop(); layerStop = null; } root.remove(); };
      return (a?.finished || Promise.resolve()).then(gone, gone);
    },
  };
}
