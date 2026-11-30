/* ui/phone-ups.js - the phone cockpit's power-up strip (fix round five, 2026-11-29, handoff-1129/tc-phone-cockpit/
 * FIX5-BRIEF.md part 2). One row right under the counter block holding at most five of the shop's own tiles: the buyable
 * ones first in shop order, then the next one coming. Nothing here decides what is on offer or what it costs: every
 * entry is a copy of a tile the shop (ui/shop.js) drew, taken again whenever that tile changes, so the icon, the price,
 * the lit gold look of a buyable tile (ui/shop-ready.js, the same rules under #ck-ups), the repeat badge and a tile
 * that waits for EMI read exactly as in the Shop sheet. A tap goes through the shop's own door (shopDoor.tap), so it
 * does what a tap on that tile does there: a finger reads first (the tile's card with its Buy button), a second tap or
 * Buy buys through the same press, terms card and guards. A Next up ghost is only read, as on the desktop. */

import { stickUps, UPS_MAX, UPS_MIN } from './cockpit-rules.js';
import { SHOP_READY_CSS } from './shop-ready.js';
import { standingBadges } from './repeat-badge.js';

/** Round seven (owner: "the bouncing logos should not have the multi on card, rather on the icon. A little x2 or more on the
 *  bottom of the tile"): a stacking power-up (a growing item, ui/repeat-badge.js 'plus') shows how many the player owns on
 *  its strip tile, from two owned, the same x2 sticker the guide map already prints (standingBadges). null: nothing to show. */
export function upCount(item, run) {
  const b = standingBadges(item, run).find((x) => x.kind === 'plus');
  return b ? { text: b.text, label: b.label } : null;
}

/** Round seven: the strip's saved places (kept with the phone layouts, never in the run's save) are this run's only
 *  while the run's seed matches and it has not bought less than when they were saved; a new run starts a fresh strip. */
export function upsHeld(saved, run) {
  if (!saved || !Array.isArray(saved.keys) || !run) return null;
  if ((saved.seed ?? null) !== (run.seed ?? null) || (run.buys ?? 0) < (saved.buys ?? 0)) return null;
  return { keys: saved.keys, coming: saved.coming || null };
}

/** The shop's tiles in the order the Shop sheet shows them: the seed shelf, the goal, the window, then Next up. */
export const UPS_SOURCES = '#shop .fs-cards > .row[data-id], #goal > .row[data-id], #rows > .row[data-id], #next > .row.ghost[data-next]';

export const UPS_CSS = `
#ck-ups { position: absolute; z-index: 66; left: var(--ck-ups-x, 12px); top: var(--ck-ups-y, 131px); width: var(--ck-ups-w, 404px); height: var(--ck-ups-h, 48px);
  display: flex; align-items: center; justify-content: center; gap: 8px; pointer-events: none; font-family: var(--shop-font); }
#ck-ups[hidden], html[data-phone-sheet] #ck-ups, body[data-tc-ending] #ck-ups { display: none; }
#ck-ups > .row { flex: none; width: 62px; height: max(${UPS_MIN}px, calc(var(--ck-ups-h, 48px) - 2px)); aspect-ratio: auto; padding: 2px 3px; gap: 1px; pointer-events: auto; position: relative;
  border-radius: 8px; animation: none; -webkit-tap-highlight-color: transparent; }
#ck-ups > .row .rep-ico, #ck-ups > .row > .ico { width: 26px; height: 26px; display: flex; align-items: center; justify-content: center; font-size: 24px; }
#ck-ups > .row .rep-ico .ico { width: 100%; height: 100%; font-size: 24px; }
#ck-ups > .row img.ico, #ck-ups > .row img.shop-sample { width: 100%; height: 24px; object-fit: cover; }
/* owner 2026-11-29 ("the x multi clips onto the image of the paddle, make it smaller and on the corner, same for the + one"):
   both badges hang on the TILE's top corners, small, and no longer ride on the icon */
#ck-ups > .row .rep-ico, #ck-ups > .row .ck-count-at { position: static; }
#ck-ups > .row .rep-ico > .rep-badge { top: 1px; right: 1px; bottom: auto; left: auto; min-width: 13px; height: 13px; padding: 0 2px; font-size: 9px; line-height: 13px; }
#ck-ups > .row .rep-ico > .rep-badge.second { top: auto; right: auto; bottom: 1px; left: 1px; }
#ck-ups > .row .rep-badge.ck-count { top: 1px; left: 1px; right: auto; bottom: auto; min-width: 13px; height: 13px; padding: 0 2px; font-size: 8.5px; line-height: 13px; }   /* the owned count: the tile's top left corner */
#ck-ups > .row .cost { font-size: 11px; line-height: 1.1; }
/* lane FULL (2026-11-30): a tile whose price line is words ("Wait for EMI" on the full edition's EMI fate row, 62 px wide)
   was cut to "Wait for EN"; such a line wraps to two short lines at a smaller size, under a slightly smaller icon */
#ck-ups > .row[data-ck-long] .cost { white-space: normal; overflow-wrap: normal; font-size: 9.5px; line-height: 1.05; text-align: center; }
#ck-ups > .row[data-ck-long] .rep-ico, #ck-ups > .row[data-ck-long] > .ico { width: 22px; height: 22px; font-size: 20px; }
#ck-ups > .row .tag, #ck-ups > .row .bar, #ck-ups > .row .fate-no, #ck-ups > .row .fate-mark { display: none; }
#ck-ups > .row.ghost { background: color-mix(in srgb, var(--panel) 35%, transparent); border: 1.5px dashed color-mix(in srgb, var(--ink) 38%, transparent); }
#ck-ups > .row.ghost .rep-ico, #ck-ups > .row.ghost > .ico { opacity: .45; }
#ck-ups > .row.ghost .nx-q { font-size: 22px; font-weight: 700; line-height: 1; color: var(--ink); }
${SHOP_READY_CSS.split('\n').filter((l) => !/^#shop \{/.test(l)).join('\n').replaceAll('#shop #goal .row', '#ck-ups > .row.up-goal').replaceAll('#shop .row', '#ck-ups > .row')}
`;

/** One string per tile, so a copy is taken again only when the tile changed (its classes, words or price). */
/** A tile's price line that is words, not a number ("Wait for EMI", "at 1.5M", "Choose" stays short): it wraps small. Pure. */
export const longCost = (text) => /[A-Za-z]/.test(String(text || '')) && String(text).trim().length > 7;
const markLong = (el) => el.toggleAttribute('data-ck-long', longCost(el.querySelector('.cost')?.textContent));

export const tileStamp = (el) => `${el.className}|${el.innerHTML.length}|${el.querySelector('.cost')?.textContent || ''}|${el.querySelector('.rep')?.textContent || ''}`;

/** Starts the strip. door(): the shop's door (ui/shop.js shopDoor, null before a shop); rect(): the layout's `ups`
 *  rectangle in CSS px (ui/cockpit.js). Reads the shop four times a second; the copies are rebuilt only on a change. */
export function startUps({ doc, win = doc.defaultView, door, rect, count = null, store = null, everyMs = 250 }) {
  if (!doc.getElementById('ck-ups-css')) { const st = doc.createElement('style'); st.id = 'ck-ups-css'; st.textContent = UPS_CSS; doc.head.appendChild(st); }
  const box = doc.createElement('div'); box.id = 'ck-ups'; box.setAttribute('role', 'toolbar'); box.setAttribute('aria-label', 'Shop');
  (doc.getElementById('world') || doc.body).appendChild(box);
  const root = doc.documentElement;
  const copies = new Map();   // key -> { el, stamp, src }
  let lastRect = '', shown = [];
  // round seven: the places it shows, kept with the phone layout (store) so a reload shows the same tiles
  let held = null, first = true, epoch;
  const readHeld = () => {
    try { const v = store?.read?.(); return v && Array.isArray(v.keys) ? { keys: v.keys.map(String), coming: v.coming ? String(v.coming) : null } : null; } catch { return null; }
  };
  // a new run (store.epoch() answers the run object) starts from what the store gives it, which is nothing for a new run
  const fresh = () => { const e = store?.epoch?.(); if (e === epoch && held !== undefined) return; epoch = e; held = readHeld(); first = true; };
  const calm = () => !!win.matchMedia?.('(prefers-reduced-motion: reduce)')?.matches || !!doc.body?.classList?.contains('gentle');
  const keyOf = (el) => el.dataset.id || el.dataset.next || '';

  function copy(src, key) {
    const el = src.cloneNode(true);
    el.removeAttribute('id');
    delete el.dataset.id; delete el.dataset.next;
    el.dataset.up = key;
    el.classList.remove('in', 'out', 'peek');
    if (src.parentElement?.id === 'goal') el.classList.add('up-goal');
    for (const n of el.querySelectorAll('[id]')) n.removeAttribute('id');
    el.tabIndex = 0;
    markLong(el);
    return el;
  }
  function entry(src, stamp = tileStamp(src)) {
    const key = keyOf(src);
    let c = copies.get(key);
    if (c && c.stamp === stamp && c.src === src) return c;
    if (c) {
      // the same element takes the new look, so a card open on it (the shop's tip) stays with it
      const fresh = copy(src, key), peek = c.el.classList.contains('peek');
      c.el.className = fresh.className; c.el.classList.toggle('peek', peek);
      c.el.replaceChildren(...fresh.childNodes);
      markLong(c.el);
      c.stamp = stamp; c.src = src;
      return c;
    }
    const el = copy(src, key);
    let pointer = '';
    el.addEventListener('pointerdown', (e) => { pointer = e.pointerType; });
    el.addEventListener('click', () => {
      const finger = pointer === 'touch' || pointer === 'pen';
      pointer = '';
      const d = door?.();
      if (!d?.tap) return;
      const now = copies.get(key)?.src || src;
      d.tap(now.classList.contains('ghost') ? { ghost: key } : key, el, finger);
    });
    c = { el, stamp, src };
    copies.set(key, c);
    return c;
  }

  /* Hectic-run round (2026-11-30, PLAN.md lane B point 3): the tick reads everything (the layout's rectangle, the shop's
   * tiles and their stamps, the motion setting) before it writes anything. None of it is a layout read. */
  function tick() {
    fresh();
    const r = rect?.();
    const shop = doc.getElementById('shop');
    const tiles = shop && !shop.hidden ? [...doc.querySelectorAll(UPS_SOURCES)].filter((el) => !el.classList.contains('out') && !el.classList.contains('fate-out')) : [];
    const info = tiles.map((el) => ({ key: keyOf(el), buyable: el.classList.contains('buyable'), ghost: el.classList.contains('ghost'), el }));
    const byKey = new Map(info.map((t) => [t.key, t]));
    // before the shop exists, while it is hidden or before its rows are built (a reload) the strip keeps what it held
    const live = !!shop && !shop.hidden && info.length > 0;
    const st = live ? stickUps(held, info, UPS_MAX) : { keys: held?.keys || [], coming: held?.coming || null, added: [] };
    const pick = st.keys.map((k) => byKey.get(k)).filter(Boolean);
    const stamps = pick.map((p) => tileStamp(p.el));
    const still = calm();
    /* the writes */
    if (r) {
      const k = `${r.x},${r.y},${r.w},${r.h}`;
      if (k !== lastRect) {
        lastRect = k;
        root.style.setProperty('--ck-ups-x', r.x + 'px'); root.style.setProperty('--ck-ups-y', r.y + 'px');
        root.style.setProperty('--ck-ups-w', r.w + 'px'); root.style.setProperty('--ck-ups-h', r.h + 'px');
      }
    }
    const changed = !held || held.keys.join() !== st.keys.join() || held.coming !== st.coming;
    if (live) {
      held = { keys: st.keys, coming: st.coming };
      if (changed) { try { store?.write?.(held); } catch { /* saved next change */ } }
    }
    const want = pick.map((p, i) => entry(p.el, stamps[i]));
    const keys = new Set(pick.map((p) => p.key));
    for (const k of [...copies.keys()]) if (!keys.has(k)) { copies.get(k).el.remove(); copies.delete(k); }
    want.forEach((c, i) => { if (box.children[i] !== c.el) box.insertBefore(c.el, box.children[i] || null); });
    shown = pick.map((p) => p.key);
    // a tile taking a freed place arrives with the tag's pop (ui/cockpit.js TWEEN.tagIn); none on the first fill or a reload
    if (!first && !still) for (const k of st.added) copies.get(k)?.el.animate?.([{ transform: 'scale(.6)', opacity: 0 }, { transform: 'scale(1.06)', opacity: 1, offset: 0.7 }, { transform: 'none', opacity: 1 }], { duration: 220, easing: 'ease-out' });
    if (pick.length) first = false;
    // the owned count rides at the foot of the tile's icon, never over the price; a tile not on the strip shows none
    if (count) for (const p of pick) { const c = copies.get(p.key); if (c) paintCount(c.el, p.ghost ? null : count(p.key)); }
  }
  function paintCount(el, n) {
    const at = el.querySelector('.rep-ico') || el.querySelector('.ico');
    let b = el.querySelector('.ck-count');
    if (!n || !at) { b?.remove(); return; }
    if (!b || b.parentElement !== at) { b?.remove(); b = doc.createElement('span'); b.className = 'rep-badge plus ck-count'; b.setAttribute('aria-hidden', 'true'); at.classList.add('ck-count-at'); at.appendChild(b); }
    if (b.textContent !== n.text) b.textContent = n.text;
    if (el.getAttribute('aria-description') !== n.label) el.setAttribute('aria-description', n.label);
  }
  const id = win.setInterval(tick, everyMs);
  tick();
  return {
    el: box,
    tick,
    /** Proof and the bench: what the strip shows, in order. */
    get shown() { return [...shown]; },
    stop() { win.clearInterval(id); box.remove(); copies.clear(); },
  };
}
