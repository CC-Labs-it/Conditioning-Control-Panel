/* ui/phone-shop.js - the phone cockpit's Shop sheet grid (lane S, 2026-12-01, handoff-1130/tc-playtest/FIX-BRIEF.md
 * calls 2 and 4). The owner: "Shop opens the upgrades". The bottom Shop button opens the shop's tiles in a bottom sheet,
 * each with its name under it (the item's own name from data/items.js, as the tile already carries it), in reach of the
 * thumb; the looks have their own tab. It replaces the power-up strip under the counter (ui/phone-ups.js) on the phone.
 *
 * Nothing here decides what is on offer or what it costs: every entry is a copy of a tile the shop (ui/shop.js) drew,
 * taken again whenever that tile changes, so the icon, the price, the lit look of a buyable tile, the repeat badge and a
 * tile that waits for EMI read as in the shop. A tap goes through the shop's own door (shopDoor.tap): a finger reads
 * first (the tile's card with its Buy button), a second tap or Buy buys through the same press, terms card and guards.
 *
 * The tiles keep their places (call 4, cockpit-rules shopOrder): a new tile joins at the end, a bought one leaves a
 * hole while the sheet is open and the holes close when it is shut. Only the phone cockpit starts this (ui/app.js). */

import { shopOrder } from './cockpit-rules.js';
import { SHOP_READY_CSS } from './shop-ready.js';
import { UPS_SOURCES, tileStamp, longCost } from './phone-ups.js';

/** The small edition's locked tile (ui/shop-locked.js) stands last in the shop's own grid; it has no row id. */
export const SHOP_TAIL = '#rows > #locked-tile';
export const SHOP_GRID_SOURCES = `${UPS_SOURCES}, ${SHOP_TAIL}`;

/** The word under a tile: the name the tile already carries (the shop keeps it in the tile, hidden, for the tip). Pure
 *  over a { name, label } read from the tile. */
export const tileWord = ({ name = '', label = '' } = {}) => String(name || label || '').replace(/\s+/g, ' ').trim();

export const SHOP_GRID_CSS = `
/* lane S (2026-12-01): the Shop sheet's tiles, phone cockpit only (#ck-shopgrid exists nowhere else) */
#ck-shopgrid { display: grid; grid-template-columns: repeat(auto-fill, minmax(78px, 1fr)); align-content: start; gap: 10px 8px; padding: 6px 12px 14px;
  overflow-y: auto; overscroll-behavior: contain; touch-action: pan-y; font-family: var(--shop-font); }
#ck-shopgrid > .ck-hole { visibility: hidden; pointer-events: none; min-height: 96px; }
#ck-shopgrid > .row { width: 100%; height: auto; min-height: 96px; aspect-ratio: auto; justify-content: flex-start; padding: 6px 4px 5px; gap: 2px; border-radius: 10px;
  animation: none; -webkit-tap-highlight-color: transparent; pointer-events: auto; }
#ck-shopgrid > .row .rep-ico, #ck-shopgrid > .row > .ico { width: 34px; height: 34px; display: flex; align-items: center; justify-content: center; font-size: 30px; flex: none; }
#ck-shopgrid > .row .rep-ico .ico { width: 100%; height: 100%; font-size: 30px; }
#ck-shopgrid > .row img.ico, #ck-shopgrid > .row img.shop-sample { width: 100%; height: 30px; object-fit: cover; flex: none; }
#ck-shopgrid > .row .rep-ico > .rep-badge { top: 2px; right: 2px; bottom: auto; left: auto; min-width: 16px; height: 16px; padding: 0 3px; font-size: 12px; line-height: 16px; }
#ck-shopgrid > .row .rep-ico > .rep-badge.second { top: auto; right: auto; bottom: 2px; left: 2px; }
#ck-shopgrid > .row .rep-ico, #ck-shopgrid > .row .ck-count-at { position: static; }
#ck-shopgrid > .row .rep-badge.ck-count { top: 2px; left: 2px; right: auto; bottom: auto; min-width: 16px; height: 16px; padding: 0 3px; font-size: 12px; line-height: 16px; }
#ck-shopgrid > .row .cost { font-size: 13px; line-height: 1.15; flex: none; }
#ck-shopgrid > .row[data-ck-long] .cost { white-space: normal; overflow-wrap: normal; font-size: 12px; line-height: 1.1; }
#ck-shopgrid > .row .tag, #ck-shopgrid > .row .bar, #ck-shopgrid > .row .fate-no, #ck-shopgrid > .row .fate-mark { display: none; }
#ck-shopgrid > .row .ck-word { display: block; width: 100%; max-height: 2.4em; overflow: hidden; overflow-wrap: anywhere; font: 600 12px/1.2 var(--font); color: inherit; pointer-events: none; }
#ck-shopgrid > .row.ghost { background: color-mix(in srgb, var(--panel) 35%, transparent); border: 1.5px dashed color-mix(in srgb, var(--ink) 38%, transparent); }
#ck-shopgrid > .row.ghost .rep-ico, #ck-shopgrid > .row.ghost > .ico { opacity: .45; }
#ck-shopgrid > .row.ghost .nx-q { font-size: 26px; font-weight: 700; line-height: 1; color: var(--ink); }
${SHOP_READY_CSS.split('\n').filter((l) => !/^#shop \{/.test(l)).join('\n').replaceAll('#shop #goal .row', '#ck-shopgrid > .row.up-goal').replaceAll('#shop .row', '#ck-shopgrid > .row')}
`;

/** Starts the grid. host(): the element the tiles go in (ui/phone-shell.js upsHost); door(): the shop's door
 *  (ui/shop.js shopDoor); open(): the sheet is open now; count(key): the owned count for a stacking tile. Reads the shop
 *  four times a second; the copies are rebuilt only on a change. */
export function startShopGrid({ doc, win = doc.defaultView, host, door, open = () => false, count = null, everyMs = 250 }) {
  if (!doc.getElementById('ck-shopgrid-css')) { const st = doc.createElement('style'); st.id = 'ck-shopgrid-css'; st.textContent = SHOP_GRID_CSS; doc.head.appendChild(st); }
  const copies = new Map();   // key -> { el, stamp, src }
  let order = [];
  const keyOf = (el) => el.dataset.id || el.dataset.next || (el.id === 'locked-tile' ? 'locked-tile' : '');

  function word(src) {
    const name = src.querySelector('.body > b')?.textContent || '';
    return tileWord({ name, label: src.getAttribute('aria-label') || src.querySelector('.cost')?.textContent || '' });
  }
  function dress(el, src) {
    el.removeAttribute('id');
    delete el.dataset.id; delete el.dataset.next; delete el.dataset.lockedTile;
    el.classList.remove('in', 'out');
    if (src.parentElement?.id === 'goal') el.classList.add('up-goal');
    for (const n of el.querySelectorAll('[id]')) n.removeAttribute('id');
    el.toggleAttribute('data-ck-long', longCost(el.querySelector('.cost')?.textContent));
    // the locked tile prints its own label as its price line: no second word under it
    if (src.id !== 'locked-tile') { const w = doc.createElement('span'); w.className = 'ck-word'; w.setAttribute('aria-hidden', 'true'); w.textContent = word(src); el.appendChild(w); }
    el.tabIndex = 0;
  }
  function entry(src, key, stamp) {
    let c = copies.get(key);
    if (c && c.stamp === stamp && c.src === src) return c;
    if (c) {
      // the same element takes the new look, so a card open on it (the shop's tip) stays with it
      const fresh = src.cloneNode(true), peek = c.el.classList.contains('peek');
      dress(fresh, src);
      c.el.className = fresh.className; c.el.classList.toggle('peek', peek);
      c.el.toggleAttribute('data-ck-long', fresh.hasAttribute('data-ck-long'));
      c.el.replaceChildren(...fresh.childNodes);
      c.stamp = stamp; c.src = src;
      return c;
    }
    const el = src.cloneNode(true);
    dress(el, src);
    el.dataset.up = key;
    let pointer = '';
    el.addEventListener('pointerdown', (e) => { pointer = e.pointerType; });
    el.addEventListener('click', () => {
      const finger = pointer === 'touch' || pointer === 'pen';
      pointer = '';
      const now = copies.get(key)?.src || src;
      if (key === 'locked-tile') { now.click(); return; }   // the small edition's door card, through the tile's own press
      const d = door?.();
      if (!d?.tap) return;
      d.tap(now.classList.contains('ghost') ? { ghost: key } : key, el, finger);
    });
    c = { el, stamp, src };
    copies.set(key, c);
    return c;
  }
  const holes = [];
  const hole = (i) => { while (holes.length <= i) { const h = doc.createElement('span'); h.className = 'ck-hole'; h.setAttribute('aria-hidden', 'true'); holes.push(h); } return holes[i]; };

  /* every read first (the shop's tiles and their stamps), then the writes; none of the reads is a layout read */
  function tick() {
    const box = host?.();
    if (!box) return;
    const shop = doc.getElementById('shop');
    const live = !!shop && !shop.hidden;
    const tiles = live ? [...doc.querySelectorAll(SHOP_GRID_SOURCES)].filter((el) => !el.classList.contains('out') && !el.classList.contains('fate-out')) : [];
    const byKey = new Map();
    for (const el of tiles) { const k = keyOf(el); if (k && !byKey.has(k)) byKey.set(k, el); }
    const next = live ? shopOrder(order, [...byKey.keys()], { open: !!open() }) : order;
    const stamps = new Map([...byKey].map(([k, el]) => [k, tileStamp(el)]));
    /* the writes */
    order = next;
    let holeN = 0;
    const want = order.map((k) => (k && byKey.has(k) ? entry(byKey.get(k), k, stamps.get(k)).el : hole(holeN++)));
    for (const k of [...copies.keys()]) if (!byKey.has(k)) { copies.get(k).el.remove(); copies.delete(k); }
    want.forEach((el, i) => { if (box.children[i] !== el) box.insertBefore(el, box.children[i] || null); });
    while (box.children.length > want.length) box.lastElementChild.remove();
    // the owned count rides on the tile's icon, never over the price
    if (count) for (const k of order) { const c = k && copies.get(k); if (c) paintCount(c.el, c.src.classList.contains('ghost') ? null : count(k)); }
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
    tick,
    /** Proof, tests and the bench: the keys in their places ('' = a hole). */
    get shown() { return [...order]; },
    stop() { win.clearInterval(id); for (const c of copies.values()) c.el.remove(); copies.clear(); },
  };
}
