/* ui/season-dress.js - classic Christmas dressing (lane DRESS, Christmas update round 2, 2026-12-16; owner: "some classic
 * candy canes and whisteltoe somewhere"; brief handoff-1216/tc-christmas/BRIEF-2.md). Free for every player, decoration
 * only. main.js loads this file ONLY in season (sim/season.js isChristmas), so off season there is no element, no timer and
 * no download.
 *
 * What it puts up, three pieces, the phone's cap (DRESS_PHONE_CAP):
 *   candy canes  one hooked over each top corner of the counter card (#counter, the Score Heat card is its ::after with an
 *                inset of -.04em -.28em): the shaft stands just outside the card's side, the hook curls over the corner and
 *                stops in the card's side margin, so it never reaches a digit. Sized in em, so they follow the counter's
 *                size on the phone and the desktop. The middle of the top edge stays free for lane SNOW2's piles.
 *   mistletoe    a sprig on a red bow, hanging just above the main button (#btn-wrap), centred, so it moves and scales with
 *                the button, the Big Button and the phone cockpit. Its size is the free room above the button in its own
 *                column (up to the lowest meter, toggle, phrase or counter there), measured on mount, on a resize and when
 *                the button or the meters change size (never per frame); with less room than DRESS_MISTLETOE_MIN px it is
 *                not shown, so it never sits on a meter, a toggle or the button's face.
 *
 * Every piece is a plain <img> of art in assets/season/ (drawn in the clip art's hand: dark ink outline, flat fills, an opaque
 * grey shadow), aria-hidden, takes no presses (pointer-events: none), carries no badge and no sound, is still, and fades in
 * once when it mounts (a fade only, so gentle visuals and reduced motion keep it as it is). They sit inside the page under
 * every toy, card, sheet and ending, so they can be covered but never cover. */

import { PHONE_SHELL } from './perf.js';

/** The spots, in the order they are put up. host = the element id the piece hangs on. */
export const DRESS_SPOTS = Object.freeze([
  Object.freeze({ id: 'cane-left', host: 'counter', art: 'assets/season/candy-cane.svg' }),
  Object.freeze({ id: 'cane-right', host: 'counter', art: 'assets/season/candy-cane.svg' }),
  Object.freeze({ id: 'mistletoe', host: 'btn-wrap', art: 'assets/season/mistletoe.svg' }),
]);
/** A phone shows at most this many decoration spots (the declutter rule). */
export const DRESS_PHONE_CAP = 3;
/** The mistletoe's height range in px; under the minimum it is not shown. Its art is 60 x 50. */
export const DRESS_MISTLETOE_MIN = 22, DRESS_MISTLETOE_MAX = 46;
/** The one fade in, ms (a fade only: 300 ms or longer). */
export const DRESS_FADE_MS = 700;

/** The spots for this screen: every spot on a desktop, the first DRESS_PHONE_CAP on a phone. */
export const dressSpots = (phone = false) => (phone ? DRESS_SPOTS.slice(0, DRESS_PHONE_CAP) : DRESS_SPOTS.slice());

/** The mistletoe's height for `room` px of free space above the button: 2 px clear of what is above it, capped, or 0 (not
 *  shown) under the minimum. Pure. */
export function mistletoeHeight(room) {
  const h = Math.floor((Number(room) || 0) - 2);
  return h >= DRESS_MISTLETOE_MIN ? Math.min(DRESS_MISTLETOE_MAX, h) : 0;
}

export const DRESS_CSS = `
/* lane DRESS, Christmas update round 2 (ui/season-dress.js): classic dressing, in season only */
:where(#counter) { position: relative; }
.tc-dress { position: absolute; display: block; pointer-events: none; user-select: none; -webkit-user-select: none; -webkit-user-drag: none;
  max-width: none; margin: 0; padding: 0; border: 0; animation: tc-dress-in ${DRESS_FADE_MS}ms ease-out both; }
.tc-dress[data-back] { animation: none; }
@keyframes tc-dress-in { from { opacity: 0; } to { opacity: 1; } }
#counter > .tc-dress { z-index: 2; top: -.2em; width: .55em; height: 1.06em; }
#counter > .tc-dress[data-dress="cane-left"] { left: -.52em; }
#counter > .tc-dress[data-dress="cane-right"] { right: -.52em; transform: scaleX(-1); }
#btn-wrap > .tc-dress[data-dress="mistletoe"] { z-index: 2; left: 50%; bottom: calc(100% + 1px); height: var(--tc-dress-h, ${DRESS_MISTLETOE_MAX}px); width: auto; aspect-ratio: 60 / 50; transform: translateX(-50%); }
#btn-wrap > .tc-dress[data-dress="mistletoe"][data-room="0"] { display: none; }
`;

/**
 * Puts the dressing up. gentle(): the game's gentle visuals (kept for the door; a fade is all there is). phone: the phone
 * shell. Answers { stop } (a dev door and the tests), or null without a document or when it is already up.
 */
export function mountSeasonDress({ doc = globalThis.document, win = doc?.defaultView, gentle = () => false, phone = PHONE_SHELL } = {}) {
  void gentle;
  if (!doc?.body || doc.getElementById('tc-dress-css')) return null;
  const style = doc.createElement('style');
  style.id = 'tc-dress-css';
  style.textContent = DRESS_CSS;
  doc.head.appendChild(style);

  const pieces = new Map();   // spot id -> img
  let stopped = false;
  function piece(spot) {
    let img = pieces.get(spot.id);
    if (!img) {
      img = doc.createElement('img');
      img.className = 'tc-dress';
      img.dataset.dress = spot.id;
      img.alt = '';
      img.setAttribute('aria-hidden', 'true');
      img.draggable = false;
      img.decoding = 'async';
      img.src = spot.art;
      pieces.set(spot.id, img);
    } else img.dataset.back = '';   // put back after an unlock swapped the host's children: no second fade
    return img;
  }
  const spots = dressSpots(phone);
  /** Every piece on its host (a host that lost it, or a new host, gets it back). Answers whether one moved. */
  function hang() {
    let moved = false;
    for (const spot of spots) {
      const host = doc.getElementById(spot.host);
      if (!host) continue;
      const img = pieces.get(spot.id);
      if (img && img.parentNode === host) continue;
      host.appendChild(piece(spot));
      moved = true;
    }
    return moved;
  }

  /* the mistletoe's room: the gap between the button's top and the lowest thing above it in the mistletoe's own column
     (a meter or toggle of #l-meters, the phrase, the counter, the grass strip), read on mount, on a resize, on a size
     change and when the grass strip comes or goes, never per frame */
  const ABOVE = ['l-meters', 'phrase', 'counter'];
  /* the grass strip crosses the phone page just above the button, and a tall face (the Bauble) lifts the sprig into it */
  const grass = () => doc.querySelector('#l-floaters > [data-fate="grass"]');
  const above = () => {
    const out = [];
    for (const id of ABOVE) {
      const el = doc.getElementById(id);
      if (!el || el.hidden) continue;
      if (id === 'l-meters') out.push(...el.children); else out.push(el);
    }
    const strip = grass();
    if (strip) out.push(strip);
    return out;
  };
  function fit() {
    const img = pieces.get('mistletoe');
    const wrap = doc.getElementById('btn-wrap');
    if (!img || !wrap || stopped) return;
    const b = wrap.getBoundingClientRect();
    if (!(b.width > 0)) return;
    const scale = wrap.offsetHeight > 0 && b.height > 0 ? b.height / wrap.offsetHeight : 1;   // the cockpit and Big Button scale the wrap
    const cx = (b.left + b.right) / 2, half = DRESS_MISTLETOE_MAX * 0.7 * scale;
    let floor = 0;
    for (const el of above()) {
      const r = el.getBoundingClientRect();
      if (r.height > 0 && r.bottom <= b.top + 1 && r.right > cx - half && r.left < cx + half) floor = Math.max(floor, r.bottom);
    }
    const h = mistletoeHeight((b.top - floor) / scale);
    img.dataset.room = h ? '1' : '0';
    if (h) img.style.setProperty('--tc-dress-h', `${h}px`);
  }

  hang();
  fit();
  const watch = new win.MutationObserver(() => { if (hang()) fit(); });
  for (const spot of spots) { const host = doc.getElementById(spot.host); if (host) watch.observe(host, { childList: true }); }
  const stage = doc.getElementById('stage');
  if (stage) watch.observe(stage, { childList: true });
  let fitTimer = 0;
  const refit = () => { if (!fitTimer && !stopped) fitTimer = win.setTimeout(() => { fitTimer = 0; fit(); }, 250); };
  const sizes = typeof win.ResizeObserver === 'function' ? new win.ResizeObserver(refit) : null;
  for (const id of ['btn-wrap', ...ABOVE]) { const el = doc.getElementById(id); if (el) sizes?.observe(el); }
  win.addEventListener('resize', refit, { passive: true });
  let hadGrass = !!grass();
  const floaters = doc.getElementById('l-floaters');
  const strips = floaters ? new win.MutationObserver(() => { const has = !!grass(); if (has !== hadGrass) { hadGrass = has; refit(); } }) : null;
  strips?.observe(floaters, { childList: true });

  return {
    stop() {
      stopped = true;
      win.clearTimeout(fitTimer);
      watch.disconnect();
      strips?.disconnect();
      sizes?.disconnect();
      win.removeEventListener('resize', refit);
      for (const img of pieces.values()) img.remove();
      pieces.clear();
      style.remove();
    },
    pieces,
  };
}
