/* ui/phone-shell.js - the phone shell, step 1 (2026-11-29, handoff-1129/tc-phone-ux PROPOSAL direction A "Push": the
 * frame and the live budget together). The game, the sim, the saves and the unlocks stay ONE thing; only the shell
 * around them changes, and only where ui/perf.js PHONE_SHELL says this is a phone (touch only, short side under 600).
 * Every iPad and every desktop never builds any of this.
 *
 * The frame, top to bottom: the controls in ONE row; the counter, scaled down to fit the width (the number and its
 * format never change); the picture strip (the theme's three screens); the page; the main button in the thumb zone,
 * always visible and never covered by anything but a card the player must answer; a bottom bar of four named tabs.
 * Each tab opens a sheet holding its objects: Shop (the shop tiles), Toys, Pictures, Sound (the objects that make
 * sound, and the mixer). One object is open in a sheet at a time; a folded object is not on screen and paints nothing.
 *
 * The reserved bottom: the old dock strip (#dock-strip) stays in the page as an invisible spacer as tall as the tabs and
 * the button zone, so everything that already keeps clear of the strip (EMI, her quiz, routes, picture screens) keeps
 * clear of the button too, with no change of its own.
 *
 * Phone positions never touch a desktop layout: ui/app.js keeps them in extras.phoneLayouts, not extras.windowLayouts.
 * Pure rules first, so tests need no page. */

import { BY_ID } from '../data/items.js';
import { iconFor } from './icons.js';
import { customShopOpen, customShopDot, setVar } from './cockpit-rules.js';
import { untilt, viewSize } from './perf.js';

/** The four tabs (owner approved the names 2026-11-29). icon = the item whose clip art the tab wears (as the mockup). */
export const TABS = Object.freeze([
  Object.freeze({ id: 'shop', label: 'Shop', icon: 'overlay' }),
  Object.freeze({ id: 'toys', label: 'Toys', icon: 'wheel' }),
  Object.freeze({ id: 'pics', label: 'Pictures', icon: 'v_frame' }),
  Object.freeze({ id: 'sound', label: 'Sound', icon: 'lofi_radio' }),
]);

/** The one-time notice, the first time the shell starts on a device. Wording approved by the owner 2026-11-30 and
 *  frozen: never change it without his word. It lives here and only here. */
export const PHONE_NOTICE = Object.freeze({
  title: 'Phone edition',
  body: 'The same game, rearranged for one thumb, so a few things take turns instead of piling up.',
  button: 'Fine',
});
/** Remembered per device, outside the save: a desktop save opened here still shows it once, a save carried away is untouched. */
export const PHONE_NOTICE_KEY = 'fuzz:phone-notice';
export const PHONE_NOTICE_DELAY_MS = 4000;

const SOUND_IDS = new Set(['lofi_radio', 's_lull', 'opinions', 'x_audio', 'x_drill', 'x_listener', 'b_radio']);
/** Which tab holds a dock object. info = { owner, title, lane }. */
export function tabOf({ owner = '', title = '', lane = '' } = {}) {
  if (lane === 'ears' || SOUND_IDS.has(owner) || /_pod$|_radio$/.test(owner)) return 'sound';
  if (lane === 'slides' || /^Picture \d+$/.test(title) || /_feed$|_head$|^d_scroll$/.test(owner)) return 'pics';
  return 'toys';
}

/** A theme screen ("Picture 1" to "Picture 3", asked open): it stands in the picture strip instead of folding. */
export const stripSlot = ({ title = '', wantOpen = false } = {}) => wantOpen && /^Picture [1-3]$/.test(title);
export const STRIP_MAX = 3;
/** A strip cell's height for its width, about (a screen at ratio 1.1 plus its credit). */
export const STRIP_RATIO = 1.25;

/** Pure geometry. W x H viewport; top = the sheet's top edge (under the counter); reserve = the height kept for the
 *  button zone and the tabs. Strip cells, the sheet body and where an open object sits. */
export function stripCell(i, { W, top, gap = 8, side = 12, n = STRIP_MAX }) {
  const w = (W - side * 2 - gap * (n - 1)) / n;
  return { x: Math.round(side + i * (w + gap)), y: Math.round(top), w: Math.floor(w) };
}
/** An object open in the sheet is shown WHOLE (step 2, owner 2026-11-29: "we shouldnt water down games"): its natural
 *  size defaultW x natH is scaled to fit the sheet body, never cropped, grown up to `grow`, centred. natH 0 = not known
 *  yet: fit the width only. */
export function sheetSpot(defaultW, { W, H, body, reserve, side = 12, grow = 1.6, natH = 0 }) {
  const availW = Math.max(96, W - side * 2), availH = Math.max(80, Math.round(H - reserve - body - 8));
  const k = Math.max(0.2, Math.min(grow, availW / defaultW, natH > 0 ? availH / natH : grow));
  const w = defaultW * k, h = natH > 0 ? natH * k : 0;
  return { x: Math.round((W - w) / 2), y: Math.round(body + (h ? Math.max(0, (availH - h) / 2) : 0)), w: Math.round(w), scale: k, maxH: natH > 0 ? 0 : availH, fits: !natH || h <= availH + 1 };
}
/** The pile's slot: under the picture strip (or the HUD strip), above the button zone, never over it. */
export function slotRect({ W, H, top, reserve, side = 12, gap = 8 }) {
  const y = Math.round(top + gap), bottom = Math.round(H - reserve - gap);
  return { x: side, y, w: W - side * 2, h: Math.max(60, bottom - y) };
}
/** The main button's scale on the phone: obviously the thing to tap, at least about minW x minH, never smaller. */
export const buttonScale = (w, h, minW = 230, minH = 84) => (w > 0 && h > 0 ? Math.round(Math.min(2.2, Math.max(1, minW / w, minH / h)) * 100) / 100 : 1);
/** The meters the HUD strip keeps on the main screen (what the player acts on during play); the rest go to the Shop sheet. */
export const HUD_KEEP = Object.freeze(['fpsv', 'levels']);
/** The counter's type scale so the whole line fits: never larger than 1, never under .45. */
export const counterScale = (scrollW, availW) => (scrollW > availW && scrollW > 0 ? Math.max(0.45, Math.floor((availW / scrollW) * 100) / 100) : 1);

/** The notice is due: never shown on this device. Storage that throws counts as shown. */
export function noticeDue(storage) {
  try { return !storage?.getItem?.(PHONE_NOTICE_KEY); } catch { return false; }
}
/** Shows the notice through the card queue, once per device; `force` (from Options) shows it again. */
export function showPhoneNotice({ cards, storage, force = false }) {
  if (!cards || (!force && !noticeDue(storage))) return null;
  try { storage?.setItem?.(PHONE_NOTICE_KEY, '1'); } catch { /* shown once this visit either way */ }
  // asked again from Options, it shows over the pause card that asked for it (ui/cards.js overPause)
  return cards.open({ title: PHONE_NOTICE.title, body: PHONE_NOTICE.body, buttons: [{ label: PHONE_NOTICE.button }], ...(force ? { overPause: true } : {}) });
}

const CSS = `
html[data-phone-shell] { --ps-tabs-h: 64px; }
html[data-phone-shell] #dock-strip { visibility: hidden !important; pointer-events: none !important; height: var(--ps-reserve, 170px); padding: 0; }
html[data-phone-shell] #dock-strip > * { display: none !important; }
html[data-phone-shell] #page { padding-bottom: var(--ps-reserve, 170px); }
html[data-phone-shell] #stage { z-index: 64; }
html[data-phone-shell] #counter { white-space: nowrap; font-size: calc(34px * var(--ps-count, 1)); }
html[data-phone-shell] #btn-zone { position: fixed; left: 0; right: 0; bottom: calc(var(--ps-tabs-h) + env(safe-area-inset-bottom, 0px) + 6px); }
html[data-phone-shell] #game-controls { flex-wrap: nowrap; gap: 4px; }
html[data-phone-shell]:not([data-phone-cockpit]) #audio-toggle { display: none !important; }
/* the cockpit (owner 2026-11-29: "the mute button should have the v button next that opens the drop down scrollable audio
   manager"): the desktop's own arrow beside mute (44 px wide on touch) opens the desktop's own mixer as a drop-down under
   the controls row, whole inside the screen, scrolling inside itself, and short enough to leave the main button and the
   strip below it free, so a tap outside closes it; #game-controls sits above every cockpit object */
html[data-phone-cockpit] #audio-controls > #audio-toggle { display: grid !important; min-width: 44px; }
html[data-phone-cockpit] #audio-controls > .audio-mixer { position: fixed; top: calc(var(--ps-top0, 56px) + 4px); left: 10px; right: 10px; width: auto;
  max-height: min(440px, calc(100dvh - var(--ps-top0, 56px) - 180px - env(safe-area-inset-bottom, 0px))); overflow-y: auto; overscroll-behavior: contain; touch-action: pan-y; }
html[data-phone-shell] .dk-resize { display: none !important; }
html[data-phone-shell] #shop { position: fixed; left: 10px; right: 10px; top: var(--ps-body, 200px); bottom: var(--ps-bottom, 180px); max-width: none; min-height: 0;
  margin: 0; visibility: hidden; pointer-events: none !important; }
html[data-phone-shell] #shop * { pointer-events: none !important; }
html[data-phone-shell][data-phone-sheet=shop] #shop { visibility: visible; z-index: 86; pointer-events: auto !important; bottom: calc(var(--ps-bottom, 180px) + var(--ps-looks-h, 0px)); margin-top: 0; padding-top: 12px; }
html[data-phone-shell][data-phone-sheet=shop] #shop :where(.row, #more, button) { pointer-events: auto !important; }
/* round six (owner: "we still have the powerups in the shop"): on the cockpit the power-ups are bought from the strip
   under the counter only, so the power-up shop never shows in the sheet; the sheet is the customisation shop: the looks
   row (#fz-tools: the Button Shop and Cursor Shop doors, the colour themes, Dark), its doors opening the desktop's own
   shop cards over the sheet's frame */
html[data-phone-cockpit][data-phone-shell][data-phone-sheet=shop] #shop, html[data-phone-cockpit][data-phone-shell][data-phone-sheet=shop] #shop * { visibility: hidden !important; pointer-events: none !important; }
#phone-sheet .ps-looks { order: 1; flex: 1 1 auto; min-height: 0; overflow-y: auto; overscroll-behavior: contain; padding: 6px 12px 12px; }
#phone-sheet .ps-looks:empty { display: none; }
#phone-sheet .ps-looks #fz-tools { display: flex; flex-wrap: wrap; align-items: stretch; gap: 10px; margin: 0; padding: 0; position: static; }
#phone-sheet .ps-looks #fz-tools > * { min-height: 44px; min-width: 44px; margin: 0; }
#phone-sheet .ps-looks #fz-tools > [hidden] { display: none; }
#phone-sheet .ps-looks #fz-tools .fz-door { width: auto !important; min-width: 150px; height: 58px !important; padding: 0 14px 0 8px !important; display: inline-flex !important; align-items: center; gap: 8px; font: 700 15px/1.1 var(--font); color: var(--ink); text-align: left; }
#phone-sheet .ps-looks #fz-tools .fz-door svg.ico { flex: none; }
#phone-sheet .ps-looks .ps-door-name { pointer-events: none; white-space: nowrap; }
#phone-sheet .ps-looks #fz-tools .fz-chip { padding: 0 14px; font-size: 15px; }
html[data-phone-cockpit][data-phone-sheet=shop] #cards .card.cursor-shop-window { position: fixed; left: 6px; right: 6px; top: var(--ps-top, 140px); bottom: var(--ps-bottom, 60px);
  width: auto; max-width: none; max-height: none; margin: 0; overflow-y: auto; box-sizing: border-box; }
html[data-phone-shell][data-phone-sheet] #l-side { z-index: 67; }
html[data-phone-shell][data-phone-sheet] .dk.ps-strip:not(.ps-in), html[data-phone-shell][data-phone-nostrip] .dk.ps-strip:not(.ps-in) { visibility: hidden; }
html[data-phone-shell][data-phone-sheet=sound] .audio-mixer { position: fixed; top: var(--ps-body, 200px); bottom: var(--ps-bottom, 180px); left: 10px; right: 10px; width: auto; max-height: none; z-index: 1; }
html[data-phone-shell] .dk.ps-in > .dk-b { overflow: auto; }
#phone-tabs { position: fixed; left: 0; right: 0; bottom: 0; z-index: 64; display: grid; grid-template-columns: repeat(4, 1fr); gap: 4px; height: calc(var(--ps-tabs-h) + env(safe-area-inset-bottom, 0px));
  padding: 4px max(6px, env(safe-area-inset-right)) calc(6px + env(safe-area-inset-bottom, 0px)) max(6px, env(safe-area-inset-left)); background: color-mix(in srgb, var(--panel) 92%, transparent); border-top: 1px solid var(--line); }
#phone-tabs button { position: relative; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 1px; min-width: 0; min-height: 44px; padding: 0;
  background: var(--panel-short); color: var(--ink); border: 1px solid var(--line); border-radius: 12px; font: 600 12px/1.1 var(--font); touch-action: manipulation; }
#phone-tabs button svg { width: 30px; height: 30px; pointer-events: none; }
#phone-tabs button[aria-pressed=true] { background: color-mix(in srgb, var(--niche) 30%, var(--panel)); border-color: var(--niche); }
#phone-tabs .ps-dot { position: absolute; top: 3px; right: 6px; min-width: 10px; height: 10px; border-radius: 10px; background: var(--stamp); box-shadow: 0 0 0 1.5px #fff; color: #fff; font: 700 11px/18px system-ui, sans-serif; text-align: center; }
#phone-tabs .ps-dot.n { min-width: 18px; height: 18px; padding: 0 4px; top: 1px; right: 3px; }
#phone-sheet { position: absolute; left: 0; right: 0; top: var(--ps-top, 140px); bottom: var(--ps-bottom, 180px); z-index: 66; display: flex; flex-direction: column; pointer-events: auto;
  background: var(--panel); color: var(--ink); border-top: 3px solid var(--niche); border-bottom: 3px solid var(--niche); box-shadow: 0 0 22px #000a; font-family: var(--font); }
#phone-sheet .ps-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; padding: 4px 6px 4px 14px; font-size: 18px; font-weight: 700; }
#phone-sheet .ps-x { min-width: 44px; min-height: 44px; background: #d4d0c8; color: #111; border: 2px outset #fff; font: 800 17px/1 system-ui, sans-serif; touch-action: manipulation; }
#phone-sheet .ps-list { display: flex; flex-wrap: wrap; gap: 5px; padding: 0 10px 6px; }
#phone-sheet .ps-list[hidden] { display: none; }
/* round five (2026-11-29): the Shop sheet is UI, above every cockpit object (props, tags, an opened toy and its glass,
   EMI and her bubble, popups, the bouncing copy all live in #world under z 70), and its items come first: the looks
   (cursor shop, colours, Dark) sit at its foot, under the scrolling items */
html[data-phone-shell][data-phone-sheet=shop] #phone-sheet { z-index: 85; }
#phone-sheet .ps-list[data-tab=shop] { order: 2; margin-top: auto; padding-top: 8px; border-top: 1px solid var(--line); }
#phone-sheet .ps-list[data-tab=shop]:empty { display: none; }
#phone-sheet .ps-foot { order: 3; flex: none; max-height: 34vh; overflow-y: auto; display: flex; flex-direction: column; align-items: center; row-gap: 2px; padding: 6px 8px 8px; zoom: .86;
  color: var(--ink-soft); text-align: center; border-top: 1px solid var(--line); }
#phone-sheet .ps-list[data-tab=shop]:empty + .ps-foot { margin-top: auto; }
#phone-sheet .ps-foot:empty { display: none; }
#phone-sheet .ps-foot > * { flex: none; max-width: 100%; pointer-events: auto; }
#phone-sheet .ps-list .dk-chip { flex: 0 1 auto; height: 44px; max-width: 100%; border: 1px solid var(--line); border-radius: 10px; padding: 0 10px 0 6px; font-size: 13px; touch-action: manipulation; }
#phone-sheet .ps-list .dk-chip.on { background: color-mix(in srgb, var(--niche) 28%, var(--panel)); border-color: var(--niche); }
body[data-tc-ending] #phone-tabs, body[data-tc-ending] #phone-sheet { visibility: hidden; pointer-events: none; }
/* step 2: the main screen holds the controls, the counter, the HUD strip, the pictures, the pile's slot and the button */
html[data-phone-shell] #stage { padding-top: calc(var(--ps-ctl-h, 52px) + 2px) !important; }
html[data-phone-shell] #l-ticker { visibility: hidden !important; }
html[data-phone-shell] #l-meters { flex-direction: column; flex-wrap: nowrap; align-items: center; row-gap: 2px; }
html[data-phone-shell] #l-meters > :not(${HUD_KEEP.map((id) => `[data-fz-owner="${id}"]`).join(',')}) { display: none !important; }
html[data-phone-shell] #btn-wrap { scale: var(--ps-btn-k, 1); }
html[data-phone-shell] #btn-zone { --zone-h: var(--ps-zone-h, 108px) !important; }
html[data-phone-shell][data-phone-sheet=sound] #stage { z-index: 68; }
html[data-phone-shell][data-phone-sheet=sound] #l-ticker { visibility: visible !important; position: fixed; left: 10px; right: 10px; top: var(--ps-body, 200px); z-index: 1; height: 34px; line-height: 34px; }
html[data-phone-shell][data-phone-sheet=sound] .audio-mixer { top: calc(var(--ps-body, 200px) + 40px); }
html[data-phone-shell][data-phone-sheet] [data-pile-on], html[data-phone-shell][data-phone-sheet] #ps-pile, html[data-phone-shell][data-phone-sheet] #ps-more { visibility: hidden !important; }
/* a toy open in the sheet is the star: the sheet takes the screen from the controls row down to the button zone, its
   chips fold into one row, and everything behind it stops drawing (the button stays, the thumb keeps pressing it) */
html[data-phone-toy] #phone-sheet { top: var(--ps-top0, 56px); }
html[data-phone-toy] #phone-sheet .ps-list { flex-wrap: nowrap; overflow-x: auto; scrollbar-width: none; padding-bottom: 4px; }
html[data-phone-toy] #phone-sheet .ps-list .dk-chip { flex: none; }
html[data-phone-toy] #world > :not(#phone-sheet):not(#l-side), html[data-phone-toy] #l-side .dk:not(.ps-in), html[data-phone-toy] #stk-notes, html[data-phone-toy] #tc-tips { visibility: hidden !important; }
html[data-phone-toy] #btn-zone { visibility: visible !important; }
html[data-phone-toy] .dk.ps-in > .dk-b { overflow: visible; }
`;

/* ---- lane S (2026-12-01, handoff-1130/tc-playtest/FIX-BRIEF.md call 2): the Shop sheet on the phone cockpit ----
 * The owner: "Shop opens the upgrades". The cockpit's Shop button opens a bottom sheet over the strip, in reach of the
 * thumb, with two tabs: Shop (the shop's tiles with their names, ui/phone-shop.js) and Looks (the looks row that was the
 * whole sheet before: the Button Shop and Cursor Shop doors, the colours, Dark, and the meter lines under them). The
 * counter stays in view above it. Only html[data-phone-cockpit] ever matches these rules. */
export const SHOP_TABS = Object.freeze([Object.freeze({ id: 'ups', label: 'Shop' }), Object.freeze({ id: 'looks', label: 'Looks' })]);
/** Which tab the Shop button opens: the tiles while there are any, else the looks. Pure. */
export const shopTabFor = ({ ups = false, looks = false } = {}) => (ups || !looks ? 'ups' : 'looks');
/** The Shop button's state: it stands while the tiles or the looks have something, and wears its dot while a tile can be
 *  bought now or a look is new or ready. Pure. */
export const shopButtonState = ({ ups = 0, buyable = 0, looks = false, looksDot = false } = {}) => ({ exists: ups > 0 || !!looks, dot: buyable > 0 || !!looksDot });
export const SHOP_SHEET_CSS = `
#phone-sheet .ps-tabs, #phone-sheet .ps-ups { display: none; }
html[data-phone-cockpit] #phone-sheet .ps-tabs { display: flex; gap: 8px; align-items: center; }
html[data-phone-cockpit] #phone-sheet .ps-head > .ps-title { display: none; }
html[data-phone-cockpit] #phone-sheet .ps-head { padding: 6px 8px 4px 12px; }
html[data-phone-cockpit] #phone-sheet .ps-tabs button { min-height: 44px; min-width: 92px; padding: 0 16px; border-radius: 22px; border: 2px solid #3a2a12; background: var(--panel-short, #e9e3d6);
  color: var(--ink); font: 700 15px/1 var(--font); touch-action: manipulation; }
html[data-phone-cockpit] #phone-sheet .ps-tabs button[aria-selected=true] { background: linear-gradient(#ffe39b, #ffd27a); color: #2a1c06; }
html[data-phone-cockpit] #phone-sheet .ps-tabs button[hidden] { display: none; }
html[data-phone-cockpit] #phone-sheet[data-ck-tab=ups] .ps-ups { display: grid; order: 1; flex: 1 1 auto; min-height: 0; }
html[data-phone-cockpit] #phone-sheet[data-ck-tab=ups] :is(.ps-looks, .ps-foot) { display: none; }
/* the bottom sheet: it rests on the strip, as tall as what it holds, never taller than the room under the counter */
html[data-phone-cockpit][data-phone-sheet=shop] #phone-sheet { top: auto; bottom: var(--ps-bottom, 60px); max-height: calc(100% - var(--ps-top, 140px) - var(--ps-bottom, 60px));
  border-bottom: 0; border-radius: 18px 18px 0 0; }
/* feedback round 1 (2026-12-01): the press-catcher behind the open Shop sheet, and a closing sheet takes no presses */
#ps-scrim { display: none; }
html[data-phone-cockpit][data-phone-sheet=shop] #ps-scrim:not([hidden]) { display: block; position: absolute; inset: -200vh -100vw -100vh; z-index: -1; background: transparent;
  touch-action: none; -webkit-tap-highlight-color: transparent; }
html[data-phone-cockpit] #phone-sheet.ps-closing > :not(#ps-scrim), html[data-phone-cockpit] #phone-sheet.ps-closing > :not(#ps-scrim) * { pointer-events: none !important; }
`;

/* ---- feedback round 1 (2026-12-01, owner: "clicking out from the shop anywhere should slide it down (also we slide it up
 * when we open it)"): on the phone cockpit the Shop sheet slides up from behind the strip when it opens and back down
 * when it closes, by its X, by the Shop button, or by a press anywhere outside it (the scrim behind it takes that press,
 * so nothing under it is pressed). The close plays the open motion backwards, so the two read as one motion, and a
 * press on Shop mid-close turns it back from where it is. Reduced motion: a short fade instead. ---- */
export const SHEET_SLIDE = Object.freeze({ ms: 280, calmMs: 160, easing: 'cubic-bezier(.22, .8, .3, 1)' });
/** The sheet's motion: the open keyframes and timing, and for a close the same keyframes played in reverse. Pure. */
export function sheetSlide({ calm = false, close = false } = {}) {
  const keyframes = calm ? [{ opacity: 0 }, { opacity: 1 }] : [{ transform: 'translateY(100%)' }, { transform: 'translateY(0)' }];
  return { keyframes, options: { duration: calm ? SHEET_SLIDE.calmMs : SHEET_SLIDE.ms, easing: SHEET_SLIDE.easing, fill: 'both', direction: close ? 'reverse' : 'normal' } };
}
/** A press closes the sheet only when it goes down outside the sheet's box (r: its client rect). Pure. */
export const outsideSheet = ({ x, y }, r) => !r || !r.width || x < r.left || x > r.right || y < r.top || y > r.bottom;

/** Builds the shell on the page. Returns the hooks ui/cockpit.js and ui/live-budget.js use.
 *  2026-11-29 cockpit: the owner turned the tabs and their drawers down ("to see something I gotta open a drawer - its
 *  bad"), so no tab bar is built any more and only the Shop sheet is left, opened by the cockpit's Shop button. The game's
 *  objects stand on the page (ui/cockpit.js). cockpit(): the cockpit once it exists. */
export function createPhoneShell({ doc, win = doc.defaultView, cockpit = () => null }) {
  const root = doc.documentElement;
  root.setAttribute('data-phone-shell', '');
  if (!doc.getElementById('phone-shell-css')) { const st = doc.createElement('style'); st.id = 'phone-shell-css'; st.textContent = CSS; doc.head.appendChild(st); }
  if (!doc.getElementById('phone-shell-s-css')) { const st = doc.createElement('style'); st.id = 'phone-shell-s-css'; st.textContent = SHOP_SHEET_CSS; doc.head.appendChild(st); }
  const $ = (id) => doc.getElementById(id);
  const strip = $('dock-strip');
  if (strip) strip.hidden = false;

  /* ---- the tabs and the sheet ---- */
  const nav = doc.createElement('nav'); nav.id = 'phone-tabs'; nav.setAttribute('aria-label', 'Features');
  const sheet = doc.createElement('div'); sheet.id = 'phone-sheet'; sheet.hidden = true; sheet.setAttribute('role', 'dialog');
  const head = doc.createElement('div'); head.className = 'ps-head';
  const title = doc.createElement('span'); title.className = 'ps-title';
  const x = doc.createElement('button'); x.type = 'button'; x.className = 'ps-x'; x.textContent = 'X'; x.setAttribute('aria-label', 'Close');
  head.append(title, x); sheet.appendChild(head);
  const shopTabs = seatShopTabs();
  const lists = {}, buttons = {}, dots = {};
  for (const t of TABS.filter((x) => x.id === 'shop')) {
    const b = doc.createElement('button'); b.type = 'button'; b.dataset.tab = t.id; b.setAttribute('aria-pressed', 'false');
    try { if (BY_ID[t.icon]) b.appendChild(iconFor(doc, BY_ID[t.icon])); } catch { /* no art: the name alone */ }
    const n = doc.createElement('span'); n.textContent = t.label; b.appendChild(n);
    const d = doc.createElement('span'); d.className = 'ps-dot'; d.hidden = true; d.setAttribute('aria-hidden', 'true'); b.appendChild(d);
    nav.appendChild(b); buttons[t.id] = b; dots[t.id] = d;
    const l = doc.createElement('div'); l.className = 'ps-list'; l.dataset.tab = t.id; l.hidden = true; sheet.appendChild(l); lists[t.id] = l;
  }
  ($('world') || doc.body).appendChild(sheet);
  const scrim = doc.createElement('div'); scrim.id = 'ps-scrim'; scrim.hidden = true; scrim.setAttribute('aria-hidden', 'true'); sheet.prepend(scrim);   // feedback round 1

  /* ---- lane S: the Shop sheet's two tabs, and the host of the shop's tiles (ui/phone-shop.js fills it) ---- */
  function seatShopTabs() {
    const bar = doc.createElement('div'); bar.className = 'ps-tabs'; bar.setAttribute('role', 'tablist');
    const btns = {};
    for (const t of SHOP_TABS) {
      const b = doc.createElement('button'); b.type = 'button'; b.setAttribute('role', 'tab'); b.dataset.ckTab = t.id; b.textContent = t.label; b.setAttribute('aria-selected', 'false');
      bar.appendChild(b); btns[t.id] = b;
    }
    head.insertBefore(bar, head.firstChild);
    const host = doc.createElement('div'); host.className = 'ps-ups'; host.id = 'ck-shopgrid'; host.setAttribute('role', 'tabpanel'); sheet.appendChild(host);
    let tab = 'ups';
    const pick = (id) => { tab = id; sheet.dataset.ckTab = id; for (const [k, b] of Object.entries(btns)) b.setAttribute('aria-selected', String(k === id)); };
    bar.addEventListener('click', (ev) => { const b = ev.target.closest?.('[data-ck-tab]'); if (b && !b.hidden) pick(b.dataset.ckTab); });
    pick('ups');
    /** What the tiles and the looks hold now (read from the page, no layout). */
    const read = () => {
      const tiles = host.querySelectorAll(':scope > .row');
      return { ups: tiles.length, buyable: host.querySelectorAll(':scope > .row.buyable:not(.short):not(.ghost)').length };
    };
    return { host, pick, read, btns, get tab() { return tab; } };
  }

  let open = null;          // the tab whose sheet is open
  let slide = null, slideDir = '', closing = false;   // feedback round 1: the cockpit Shop sheet's slide, and a close in flight
  const inSheet = new Set();   // dock slots open in the sheet (one at most)
  let dock = null;          // the dock's own hooks, handed over by ui/dock.js
  let geo = { W: win.innerWidth, H: win.innerHeight, top: 140, body: 190, reserve: 170 };
  let slot = { x: 12, y: 300, w: win.innerWidth - 24, h: 300 };
  /* The open toy owns the screen: its own elements outside its casing (a wheel's flash canvas in #l-fx) stay drawn. */
  const toyCss = doc.createElement('style'); toyCss.id = 'phone-toy-css'; doc.head.appendChild(toyCss);
  let toy = null;
  function paintToy() {
    const s = open && open !== 'shop' ? [...inSheet][0] : null;
    const id = s ? (s.root.dataset.fzOwner || 'toy') : null;
    if (id === toy) return;
    toy = id;
    if (id) root.setAttribute('data-phone-toy', id); else root.removeAttribute('data-phone-toy');
    const q = id ? String(id).replace(/["\\]/g, '') : '';
    toyCss.textContent = id ? `html[data-phone-toy="${q}"] [data-fz-owner="${q}"]:not(.dk-chip) { visibility: visible !important; }` : '';
  }

  const mixer = () => $('audio-mixer');
  const mixerToggle = () => $('audio-toggle');
  /* Round five: the Shop sheet's foot. The meter lines the main screen hides (the looks: cursor shop, colours, Dark; the
     gauges; the book row) come into it while the sheet is open, after the items, each one back in its own place under
     the counter when it closes (a marker holds its place). The per second line and Level and Collect never move. */
  const foot = doc.createElement('div'); foot.className = 'ps-foot'; sheet.appendChild(foot);
  /* Round six: on the cockpit the looks row is the sheet's main, scrolling content; the other meter lines stay at the foot. */
  const looks = doc.createElement('div'); looks.className = 'ps-looks'; sheet.appendChild(looks);
  const moved = [];
  const keep = new Set(HUD_KEEP);
  function footIn() {
    const m = $('l-meters'); if (!m || moved.length) return;
    for (const el of [...m.children]) {
      if (keep.has(el.dataset?.fzOwner)) continue;
      const into = el.id === 'fz-tools' && cockpit() ? looks : foot;
      const mark = doc.createComment('ps-foot'); m.insertBefore(mark, el); into.appendChild(el); moved.push([el, mark]);
    }
    /* each door says its name in the sheet (a label of the sheet's own, taken off again when the row goes home) */
    for (const d of looks.querySelectorAll('.fz-door')) { if (d.querySelector('.ps-door-name')) continue; const n = doc.createElement('span'); n.className = 'ps-door-name'; n.textContent = d.title || ''; d.appendChild(n); }
  }
  function footOut() {
    for (const n of looks.querySelectorAll('.ps-door-name')) n.remove();
    for (const [el, mark] of moved.splice(0)) {
      if (el.parentNode !== foot && el.parentNode !== looks) { mark.remove(); continue; }   // its owner took it off the page meanwhile
      if (mark.parentNode) mark.replaceWith(el); else $('l-meters')?.appendChild(el);
    }
  }
  function setOpen(tab) {
    const was = open;
    if (slide && tab !== 'shop') { const a = slide; slide = null; closing = false; sheet.classList.remove('ps-closing'); a.cancel(); }   // feedback round 1
    open = tab;
    scrim.hidden = !(tab === 'shop' && cockpit());
    if (tab === 'shop') footIn(); else footOut();
    if (was === 'sound' && tab !== 'sound' && mixer() && !mixer().hidden) mixerToggle()?.click();
    for (const id of Object.keys(buttons)) { buttons[id].setAttribute('aria-pressed', String(id === tab)); lists[id].hidden = id !== tab; }
    if (tab) root.setAttribute('data-phone-sheet', tab); else root.removeAttribute('data-phone-sheet');
    sheet.hidden = !tab;
    title.textContent = tab ? TABS.find((t) => t.id === tab).label : '';
    // what was open in another tab folds
    for (const s of [...inSheet]) if (s.tab !== tab) dock?.sheetFold(s);
    paintToy();
    measure();
    if (tab === 'sound' && !inSheet.size && mixer()?.hidden) mixerToggle()?.click();
    if (tab === 'shop') { cockpit()?.foldOpen?.(); dock?.onShop?.(); }   // round five: an opened toy goes back first
  }
  nav.addEventListener('click', (ev) => {
    const b = ev.target.closest?.('[data-tab]');
    if (!b) return;
    setOpen(open === b.dataset.tab ? null : b.dataset.tab);
  });
  x.addEventListener('click', () => (slides() ? slideTo('out') : setOpen(null)));

  /* ---- feedback round 1 (2026-12-01): the cockpit's Shop sheet slides up and down (SHEET_SLIDE above) ---- */
  const slides = () => open === 'shop' && !!cockpit();
  const calm = () => !!win.matchMedia?.('(prefers-reduced-motion: reduce)')?.matches;
  function slideEnd() {
    const a = slide; slide = null;
    if (closing) { closing = false; sheet.classList.remove('ps-closing'); setOpen(null); }
    a?.cancel();   // the sheet back to its own place (a transform left on it would hold its fixed children)
    if (!sheet.hidden) measure();   // read where it rests, not where it slid from
  }
  /** 'in' or 'out'. A slide in flight turns back from where it is; a close ends with the sheet shut. */
  function slideTo(dir) {
    closing = dir === 'out';
    sheet.classList.toggle('ps-closing', closing);
    if (slide) { if (slideDir !== dir) { slideDir = dir; slide.reverse(); } return; }
    const { keyframes, options } = sheetSlide({ calm: calm(), close: closing });
    let a = null;
    try { a = sheet.animate?.(keyframes, options) || null; } catch { a = null; }
    if (!a) { slideEnd(); return; }
    slide = a; slideDir = dir;
    a.onfinish = () => { if (slide === a) slideEnd(); };
  }
  /* a press that goes down and comes up on the scrim, outside the sheet's box, closes it; the scrim keeps every part of it */
  let pressAt = null;
  scrim.addEventListener('pointerdown', (e) => {
    e.preventDefault(); e.stopPropagation();
    pressAt = !closing && outsideSheet({ x: e.clientX, y: e.clientY }, sheet.getBoundingClientRect()) ? e.pointerId : null;
  });
  scrim.addEventListener('pointerup', (e) => { e.stopPropagation(); if (pressAt !== null && e.pointerId === pressAt && slides() && !closing) slideTo('out'); pressAt = null; });
  scrim.addEventListener('pointercancel', () => { pressAt = null; });
  for (const t of ['click', 'mousedown', 'mouseup', 'contextmenu']) scrim.addEventListener(t, (e) => { e.preventDefault(); e.stopPropagation(); });
  /* the cockpit's strip stands over the page: a press on its pills closes the sheet and goes no further (Shop toggles) */
  doc.addEventListener('click', (e) => {
    if (!slides() || closing) return;
    const t = e.target;
    if (!t?.closest?.('#ck-strip') || t.closest('#ck-shop')) return;
    e.preventDefault(); e.stopPropagation(); slideTo('out');
  }, true);
  /* A sheet stays open until its tab or its X closes it: the thumb keeps pressing the button under it. */

  /* ---- geometry: one read a second at most, and on resize ----
   * Hectic-run round (2026-11-30, handoff-1130/tc-beta-perf PLAN.md lane B point 2): every read first, then the root
   * properties, each written only when its value changed (a changed one restyles the whole page; an unchanged one now
   * costs nothing). The sheet and the strip are read again after the writes only when a write moved something, the
   * rare case, so they still see where the new values put them. The tick reads the counter and the meters through
   * frameRect (the frame's own rect when it took one); a resize, a sheet opening and the first fit read them fresh. */
  /** The viewport from ui/perf.js viewSize() (no layout read), or the given window's own numbers when it is not this page's. */
  const view = () => (typeof window !== 'undefined' && win === window ? viewSize() : { w: win.innerWidth || 0, h: win.innerHeight || 0 });
  view();   // its resize hooks go in before the shell's own below
  function measure(fresh = true) {
    const { w: W, h: H } = view();
    /* slots inside the leaning world read the box as laid out (ui/perf.js untilt: Page Tilt moves no slot) */
    const rect = (el) => (el ? untilt(el, fresh) : null);
    const zone = untilt($('btn-zone'));
    const c = rect($('counter'));
    /* round five: the Shop sheet starts under the whole counter block (the per second line, Level and Collect stay
       outside it, as in play) */
    const m = rect($('l-meters'));
    const ctl = $('game-controls')?.getBoundingClientRect?.();
    const b = $('btn');
    const bw = b?.offsetWidth || 0, bh = b?.offsetHeight || 0;
    /* the strip's open screens and the open sheet: read now, and again after the writes if one of them moved things */
    const stripBottoms = () => [...doc.querySelectorAll('.dk.ps-strip.open')].map((e) => untilt(e)).filter((r) => r.height).map((r) => Math.round(r.bottom));
    const sheetReads = () => {
      if (open === 'shop' && lists.shop) {
        // the items start under the sheet's head; the looks keep their own height at the sheet's foot
        return { body: Math.round(untilt(head).bottom + 2), looks: Math.round((lists.shop.hidden ? 0 : untilt(lists.shop).height) + untilt(foot).height + 4) };
      }
      if (open && lists[open]) {
        const l = untilt(lists[open]);
        return { body: Math.round((l.height ? l.bottom : untilt(head).bottom) + 4), looks: 0 };
      }
      return null;
    };
    let strips = stripBottoms(), sheet = sheetReads();
    /* the writes */
    const st = root.style;
    const reserve = zone && zone.height ? Math.max(120, Math.round(H - zone.top + 6)) : 170;
    const top = Math.max(96, Math.round((c?.bottom || 120) + 6));
    const sheetTop = Math.max(top, m && m.height ? Math.round(m.bottom + 6) : 0);
    const top0 = Math.round((ctl && ctl.height ? ctl.bottom : 50) + 4);
    let moved = setVar(st, '--ps-ctl-h', top0 + 'px');
    moved = setVar(st, '--ps-top0', top0 + 'px') || moved;
    /* the main button: the cockpit sizes it to its zone (ui/cockpit.js) */
    if (b && bw && !cockpit()) {
      const k = buttonScale(bw, bh);
      moved = setVar(st, '--ps-btn-k', String(k)) || moved;
      moved = setVar(st, '--ps-zone-h', Math.max(96, Math.round(bh * k + 18)) + 'px') || moved;
    }
    moved = setVar(st, '--ps-reserve', reserve + 'px') || moved;
    // the Shop sheet runs down to the cockpit's strip
    moved = setVar(st, '--ps-bottom', (cockpit() ? Math.round(H - (cockpit().layout?.rects?.strip?.y ?? H - 52)) : reserve) + 'px') || moved;
    moved = setVar(st, '--ps-top', (cockpit() ? sheetTop : top) + 'px') || moved;
    moved = setVar(st, '--dock-h', reserve + 'px') || moved;
    /* The strip stands under the counter and its meters; with no room above the button zone it waits (Pictures tab). */
    const stripTop = Math.round(Math.max(top, (m && m.height ? m.bottom : 0) + 6));
    const cell = stripCell(0, { W, top: stripTop });
    const room = stripTop + cell.w * STRIP_RATIO <= H - reserve - 8;
    if (root.hasAttribute('data-phone-nostrip') !== !room) { root.toggleAttribute('data-phone-nostrip', !room); moved = true; }
    if (moved) { strips = stripBottoms(); sheet = sheetReads(); }   // the rare case: read where the new values put them
    /* the pile's slot starts under whatever the strip shows (the screens, else the HUD strip) */
    let under = Math.max(top, m && m.height ? Math.round(m.bottom) : 0);
    if (room) for (const bottom of strips) under = Math.max(under, bottom);
    slot = slotRect({ W, H, top: under, reserve });
    const body = sheet ? sheet.body : top + 120;
    const looks = sheet ? sheet.looks : 0;
    setVar(st, '--ps-body', body + 'px');
    setVar(st, '--ps-looks-h', looks + 'px');
    const changed = geo.W !== W || geo.H !== H || geo.top !== top || geo.body !== body || geo.reserve !== reserve || geo.stripTop !== stripTop;
    geo = { W, H, top, body, reserve, stripTop };
    if (changed) dock?.repaint?.();
  }
  win.addEventListener('resize', () => { measure(); fitCounter(); });

  /* ---- the counter fits the width ----
   * Its natural width is read at scale 1, so the scale goes back to 1 first only when it is not 1 already; the new
   * scale is written only when it changed. Called on every change of the counter's length, and once a second. */
  let countLen = -1;
  function fitCounter(force = false) {
    const c = $('counter');
    if (!c) return;
    const len = (c.textContent || '').length;
    if (!force && len === countLen) return;
    countLen = len;
    const st = root.style, now = st.getPropertyValue('--ps-count');
    if (now !== '' && now !== '1') st.setProperty('--ps-count', '1');
    // room for the score flame's own swell (--score-scale reaches about 1.1 on a hot streak)
    setVar(st, '--ps-count', String(counterScale(c.scrollWidth, (view().w - 24) / 1.1)));
  }

  /* ---- tab dots: the shop has a tile you can buy, a list has a ready or new object ---- */
  function paintDots() {
    if (!dots.toys) return;   // no tab bar any more
    const shopReady = !!doc.querySelector('#shop .row.ready:not(.short)');
    dots.shop.hidden = !shopReady; dots.shop.classList.remove('n'); dots.shop.textContent = '';
    for (const id of ['toys', 'pics', 'sound']) {
      const n = lists[id].querySelectorAll('.dk-chip[data-ready=true], .dk-chip.dk-new').length;
      dots[id].hidden = !n; dots[id].classList.toggle('n', n > 0); dots[id].textContent = n ? String(n) : '';
    }
  }
  const tick = () => { measure(false); fitCounter(); paintDots(); };
  win.setInterval(tick, 1000);
  win.requestAnimationFrame?.(tick);

  return {
    on: true,
    get open() { return open; },
    /* ---- ui/dock.js ---- */
    attach(hooks) { dock = hooks; },
    tabOf: (info) => tabOf(info),
    listFor: (tab) => lists[tab] || lists.toys,
    stripSlot,
    stripCell: (i) => stripCell(i, { W: geo.W, top: geo.stripTop ?? geo.top }),
    sheetSpot: (defaultW, natH = 0) => sheetSpot(defaultW, { W: geo.W, H: geo.H, body: geo.body, reserve: geo.reserve, natH }),
    /** The pile's slot rectangle (ui/pile.js). */
    slotRect: () => slot,
    /** A toy is open in a sheet: the page steps at full rate for it (ui/app.js), the budget never holds it. */
    get toyOpen() { return !!toy || !!cockpit()?.toyOpen; },
    /** A slot opened in the sheet (its tab's sheet opens too). */
    shown(s) { inSheet.add(s); if (open !== s.tab) setOpen(s.tab); else { paintToy(); measure(); } if (s.tab === 'sound' && mixer() && !mixer().hidden) mixerToggle()?.click(); },
    folded(s) { inSheet.delete(s); paintToy(); },
    get inSheet() { return [...inSheet]; },
    /* ---- ui/live-budget.js ---- */
    sheetState() {
      // a toy opened on the cockpit's glass is seated first and never held; the page around it keeps its own seats
      if (!open) { const c = cockpit(); const r = c?.openRoot; return { open: false, root: r || null, owner: r?.dataset?.fzOwner || null }; }
      if (open === 'shop') return { open: true, root: $('shop') };
      const s = [...inSheet][0];
      return { open: true, root: s?.root || (open === 'sound' ? mixer() : null), owner: s?.root?.dataset?.fzOwner || null };
    },
    fitCounter,
    close() { setOpen(null); },
    /** Round six: what the cockpit's Shop button shows. The Shop is the customisation shop, so it exists while the looks
     *  row has something in it, and wears its dot while a door is ready or new (the desktop's own marks on the doors,
     *  ui/unlocks/basics/look.js) or a chip is marked new. An open sheet whose shop went empty closes. */
    shopState() {
      const items = [...($('fz-tools')?.children || [])].map((c) => ({
        hidden: !!c.hidden || c.style?.display === 'none',
        ready: c.hasAttribute?.('data-ready'),
        fresh: c.hasAttribute?.('data-new') || !!c.classList?.contains('fz-new'),
      }));
      /* lane S: the Shop button now opens the shop's tiles too (the Shop tab), the looks are their own tab */
      const looks = customShopOpen(items), t = shopTabs.read();
      if (shopTabs.btns.looks.hidden !== !looks) shopTabs.btns.looks.hidden = !looks;
      if (!looks && shopTabs.tab === 'looks') shopTabs.pick('ups');
      const st = shopButtonState({ ups: t.ups, buyable: t.buyable, looks, looksDot: customShopDot(items) });
      if (!st.exists && open === 'shop') setOpen(null);
      return st;
    },
    /** Lane S: where ui/phone-shop.js puts the shop's tiles (the Shop tab of the sheet). */
    get upsHost() { return shopTabs.host; },
    /** The cockpit's Shop button: the sheet with the shop's tiles (the Looks tab beside them). */
    toggleShop() {
      // feedback round 1: on the cockpit it slides; a press mid-close turns it back up from where it is
      if (open === 'shop') { if (closing) slideTo('in'); else if (slides()) slideTo('out'); else setOpen(null); return; }
      shopTabs.pick(shopTabFor({ ups: shopTabs.read().ups > 0, looks: !shopTabs.btns.looks.hidden }));
      setOpen('shop');
      if (slides()) slideTo('in');
    },
    /** Options: the notice again, from the pause card's Options view. */
    mountNoticeRow({ cards, storage }) {
      const opts = $('options'); if (!opts || $('phone-notice-row')) return;
      const row = doc.createElement('div'); row.className = 'pics-row'; row.id = 'phone-notice-row';
      const b = doc.createElement('button'); b.type = 'button'; b.textContent = PHONE_NOTICE.title;
      b.addEventListener('click', () => showPhoneNotice({ cards, storage, force: true }));
      row.appendChild(b);
      const back = opts.querySelector('.card-buttons');
      opts.insertBefore(row, back || null);
    },
  };
}
