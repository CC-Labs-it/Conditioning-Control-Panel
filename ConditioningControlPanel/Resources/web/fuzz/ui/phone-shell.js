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

/** The four tabs (owner approved the names 2026-11-29). icon = the item whose clip art the tab wears (as the mockup). */
export const TABS = Object.freeze([
  Object.freeze({ id: 'shop', label: 'Shop', icon: 'overlay' }),
  Object.freeze({ id: 'toys', label: 'Toys', icon: 'wheel' }),
  Object.freeze({ id: 'pics', label: 'Pictures', icon: 'v_frame' }),
  Object.freeze({ id: 'sound', label: 'Sound', icon: 'lofi_radio' }),
]);

/** The one-time notice, the first time the shell starts on a device. DRAFT wording (2026-11-29), not approved yet:
 *  change it here and only here. */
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
export function sheetSpot(defaultW, { W, H, body, reserve, side = 12, grow = 1.6 }) {
  const w = Math.max(96, Math.min(W - side * 2, defaultW * grow));
  return { x: Math.round((W - w) / 2), y: Math.round(body), w: Math.round(w), scale: w / defaultW, maxH: Math.max(80, Math.round(H - reserve - body - 8)) };
}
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
html[data-phone-shell] #dock-lock, html[data-phone-shell] #audio-toggle { display: none !important; }
html[data-phone-shell] .dk-resize { display: none !important; }
html[data-phone-shell] #shop { position: fixed; left: 10px; right: 10px; top: var(--ps-body, 200px); bottom: var(--ps-bottom, 180px); max-width: none; min-height: 0;
  margin: 0; visibility: hidden; pointer-events: none !important; }
html[data-phone-shell] #shop * { pointer-events: none !important; }
html[data-phone-shell][data-phone-sheet=shop] #shop { visibility: visible; z-index: 67; pointer-events: auto !important; }
html[data-phone-shell][data-phone-sheet=shop] #shop :where(.row, #more, button) { pointer-events: auto !important; }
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
#phone-sheet .ps-list .dk-chip { flex: 0 1 auto; height: 44px; max-width: 100%; border: 1px solid var(--line); border-radius: 10px; padding: 0 10px 0 6px; font-size: 13px; touch-action: manipulation; }
#phone-sheet .ps-list .dk-chip.on { background: color-mix(in srgb, var(--niche) 28%, var(--panel)); border-color: var(--niche); }
body[data-tc-ending] #phone-tabs, body[data-tc-ending] #phone-sheet { visibility: hidden; pointer-events: none; }
`;

/** Builds the shell on the page. Returns the hooks ui/dock.js and ui/live-budget.js use. */
export function createPhoneShell({ doc, win = doc.defaultView }) {
  const root = doc.documentElement;
  root.setAttribute('data-phone-shell', '');
  if (!doc.getElementById('phone-shell-css')) { const st = doc.createElement('style'); st.id = 'phone-shell-css'; st.textContent = CSS; doc.head.appendChild(st); }
  const $ = (id) => doc.getElementById(id);
  const strip = $('dock-strip');
  if (strip) strip.hidden = false;

  /* ---- the tabs and the sheet ---- */
  const nav = doc.createElement('nav'); nav.id = 'phone-tabs'; nav.setAttribute('aria-label', 'Features');
  const sheet = doc.createElement('div'); sheet.id = 'phone-sheet'; sheet.hidden = true; sheet.setAttribute('role', 'dialog');
  const head = doc.createElement('div'); head.className = 'ps-head';
  const title = doc.createElement('span');
  const x = doc.createElement('button'); x.type = 'button'; x.className = 'ps-x'; x.textContent = 'X'; x.setAttribute('aria-label', 'Close');
  head.append(title, x); sheet.appendChild(head);
  const lists = {}, buttons = {}, dots = {};
  for (const t of TABS) {
    const b = doc.createElement('button'); b.type = 'button'; b.dataset.tab = t.id; b.setAttribute('aria-pressed', 'false');
    try { if (BY_ID[t.icon]) b.appendChild(iconFor(doc, BY_ID[t.icon])); } catch { /* no art: the name alone */ }
    const n = doc.createElement('span'); n.textContent = t.label; b.appendChild(n);
    const d = doc.createElement('span'); d.className = 'ps-dot'; d.hidden = true; d.setAttribute('aria-hidden', 'true'); b.appendChild(d);
    nav.appendChild(b); buttons[t.id] = b; dots[t.id] = d;
    const l = doc.createElement('div'); l.className = 'ps-list'; l.dataset.tab = t.id; l.hidden = true; sheet.appendChild(l); lists[t.id] = l;
  }
  doc.body.appendChild(nav);
  ($('world') || doc.body).appendChild(sheet);

  let open = null;          // the tab whose sheet is open
  const inSheet = new Set();   // dock slots open in the sheet (one at most)
  let dock = null;          // the dock's own hooks, handed over by ui/dock.js
  let geo = { W: win.innerWidth, H: win.innerHeight, top: 140, body: 190, reserve: 170 };

  const mixer = () => $('audio-mixer');
  const mixerToggle = () => $('audio-toggle');
  function setOpen(tab) {
    const was = open;
    open = tab;
    if (was === 'sound' && tab !== 'sound' && mixer() && !mixer().hidden) mixerToggle()?.click();
    for (const t of TABS) { buttons[t.id].setAttribute('aria-pressed', String(t.id === tab)); lists[t.id].hidden = t.id !== tab; }
    if (tab) root.setAttribute('data-phone-sheet', tab); else root.removeAttribute('data-phone-sheet');
    sheet.hidden = !tab;
    title.textContent = tab ? TABS.find((t) => t.id === tab).label : '';
    // what was open in another tab folds
    for (const s of [...inSheet]) if (s.tab !== tab) dock?.sheetFold(s);
    measure();
    if (tab === 'sound' && !inSheet.size && mixer()?.hidden) mixerToggle()?.click();
    if (tab === 'shop') dock?.onShop?.();
  }
  nav.addEventListener('click', (ev) => {
    const b = ev.target.closest?.('[data-tab]');
    if (!b) return;
    setOpen(open === b.dataset.tab ? null : b.dataset.tab);
  });
  x.addEventListener('click', () => setOpen(null));
  /* A sheet stays open until its tab or its X closes it: the thumb keeps pressing the button under it. */

  /* ---- geometry: one read a second at most, and on resize ---- */
  function measure() {
    const W = win.innerWidth, H = win.innerHeight;
    const zone = $('btn-zone')?.getBoundingClientRect?.();
    const reserve = zone && zone.height ? Math.max(120, Math.round(H - zone.top + 6)) : 170;
    const c = $('counter')?.getBoundingClientRect?.();
    const top = Math.max(96, Math.round((c?.bottom || 120) + 6));
    root.style.setProperty('--ps-reserve', reserve + 'px');
    root.style.setProperty('--ps-bottom', reserve + 'px');
    root.style.setProperty('--ps-top', top + 'px');
    root.style.setProperty('--dock-h', reserve + 'px');
    /* The strip stands under the counter and its meters; with no room above the button zone it waits (Pictures tab). */
    const m = $('l-meters')?.getBoundingClientRect?.();
    const stripTop = Math.round(Math.max(top, (m && m.height ? m.bottom : 0) + 6));
    const cell = stripCell(0, { W, top: stripTop });
    const room = stripTop + cell.w * STRIP_RATIO <= H - reserve - 8;
    root.toggleAttribute('data-phone-nostrip', !room);
    let body = top + 120;
    if (open) {
      const l = lists[open].getBoundingClientRect();
      body = Math.round((l.height ? l.bottom : head.getBoundingClientRect().bottom) + 4);
    }
    root.style.setProperty('--ps-body', body + 'px');
    const changed = geo.W !== W || geo.H !== H || geo.top !== top || geo.body !== body || geo.reserve !== reserve || geo.stripTop !== stripTop;
    geo = { W, H, top, body, reserve, stripTop };
    if (changed) dock?.repaint?.();
  }
  win.addEventListener('resize', () => { measure(); fitCounter(); });

  /* ---- the counter fits the width ---- */
  let countLen = -1;
  function fitCounter(force = false) {
    const c = $('counter');
    if (!c) return;
    const len = (c.textContent || '').length;
    if (!force && len === countLen) return;
    countLen = len;
    root.style.setProperty('--ps-count', '1');
    // room for the score flame's own swell (--score-scale reaches about 1.1 on a hot streak)
    root.style.setProperty('--ps-count', String(counterScale(c.scrollWidth, (win.innerWidth - 24) / 1.1)));
  }

  /* ---- tab dots: the shop has a tile you can buy, a list has a ready or new object ---- */
  function paintDots() {
    const shopReady = !!doc.querySelector('#shop .row.ready:not(.short)');
    dots.shop.hidden = !shopReady; dots.shop.classList.remove('n'); dots.shop.textContent = '';
    for (const id of ['toys', 'pics', 'sound']) {
      const n = lists[id].querySelectorAll('.dk-chip[data-ready=true], .dk-chip.dk-new').length;
      dots[id].hidden = !n; dots[id].classList.toggle('n', n > 0); dots[id].textContent = n ? String(n) : '';
    }
  }
  const tick = () => { measure(); fitCounter(); paintDots(); };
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
    sheetSpot: (defaultW) => sheetSpot(defaultW, { W: geo.W, H: geo.H, body: geo.body, reserve: geo.reserve }),
    /** A slot opened in the sheet (its tab's sheet opens too). */
    shown(s) { inSheet.add(s); if (open !== s.tab) setOpen(s.tab); else measure(); if (s.tab === 'sound' && mixer() && !mixer().hidden) mixerToggle()?.click(); },
    folded(s) { inSheet.delete(s); },
    get inSheet() { return [...inSheet]; },
    /* ---- ui/live-budget.js ---- */
    sheetState() {
      if (!open) return { open: false, root: null };
      if (open === 'shop') return { open: true, root: $('shop') };
      const s = [...inSheet][0];
      return { open: true, root: s?.root || (open === 'sound' ? mixer() : null) };
    },
    fitCounter,
    close() { setOpen(null); },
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
