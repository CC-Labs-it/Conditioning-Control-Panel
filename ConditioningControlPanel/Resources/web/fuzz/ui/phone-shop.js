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
import { sheetSlide } from './phone-shell.js';

/** The small edition's locked tile (ui/shop-locked.js) stands last in the shop's own grid; it has no row id. */
export const SHOP_TAIL = '#rows > #locked-tile, #rows > .row.et-guest';
/** EMI's guest tile (ui/unlocks/themes-b/emi-swarm.js, the Takeover set) has no row id either: without it the phone sheet
 *  stood empty while she shopped toward the ending. Hers, never for sale: a tap reaches the tile's own read-only tip. */
export const GUEST_KEY = 'et-guest';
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

/* ---- feedback round 1, item 2 (2026-12-01, owner: "a little mini notif that pops up from the top of the shop when
 * something is available, that shows the actual power up unlocked (the tile, slides up and slides back down, small on
 * top of the shop - clicking it opens the buy page, not the shop"): on the phone cockpit, when a shop tile turns
 * buyable (the shop's own .buyable mark, ui/shop.js readyStep), a copy of that tile rises from behind the Shop button,
 * holds, and slides back down; a tap on it opens that item's own card with its Buy button (the shop's tip, through
 * shopDoor.tap as a finger), never the sheet. One at a time, the newest waiting; never while the sheet is open. ---- */
export const PEEK = Object.freeze({ w: 84, h: 108, gap: 6, holdMs: 2400, minK: 0.6 });
export const PEEK_CSS = `${SHOP_GRID_CSS.replaceAll('#ck-shopgrid', '#ck-peek')}
#ck-peek { position: fixed; z-index: 63; display: block; box-sizing: border-box; width: ${PEEK.w}px; padding: 0 0 ${PEEK.gap}px; overflow: visible;
  transform-origin: 0 100%; touch-action: manipulation; }
#ck-peek[hidden], html[data-phone-sheet] #ck-peek, body[data-tc-ending] #ck-peek { display: none; }
#ck-peek > .row { box-shadow: 0 6px 16px #0008; }
`;
/** Which tile the peek tells of now. now: Map key -> buyable, in the shop's order; told: the keys already told (or quietly
 *  seen) this run; quiet: a first read, the open sheet or a card, which mark what they see without telling it. Item 6
 *  (owner: "max 1 time per notif"): a key is told at most once a run, whatever its buyable mark does after (it flickers
 *  as the counter rises and is spent). Several at once: the newest (last) is told, the rest count as told. Pure; returns
 *  { key, told } with a new set. */
export function peekPick({ now = new Map(), told = new Set(), quiet = false } = {}) {
  const next = new Set(told);
  let key = null;
  for (const [k, b] of now) {
    if (!b || next.has(k)) continue;
    next.add(k);
    if (!quiet) key = k;
  }
  return { key, told: next };
}
/** Item 6: the told keys kept with the run (ui/app.js, phoneLayouts 'cockpit:peek', { seed, told }), so a reload tells
 *  none of them again; another run's list (its seed differs) is none. Pure; answers the keys. */
export const PEEK_KEY = 'cockpit:peek';
export function peekSaved(value, seed) {
  if (!value || typeof value !== 'object' || !Array.isArray(value.told)) return [];
  if (seed != null && value.seed != null && value.seed !== seed) return [];
  return value.told.filter((k) => typeof k === 'string' && k.length < 200).slice(0, 600);
}
/** Where the peek stands: centred over the Shop button (shop), its foot on the strip's top, inside the width, never on the
 *  main button (main); squeezed down to minK to stay clear of it, else nowhere (null). Rects are { x, y, w, h }. Pure. */
export function peekSpot({ shop, main = null, strip, W }, { w = PEEK.w, h = PEEK.h, gap = PEEK.gap, minK = PEEK.minK } = {}) {
  if (!shop || !strip || !W) return null;
  const clash = (r) => !!main && r.x < main.x + main.w && main.x < r.x + r.w && r.y < main.y + main.h && main.y < r.y + r.h;
  for (let k = 1; k >= minK - 1e-9; k -= 0.05) {
    const kw = Math.round(w * k), kh = Math.round(h * k);
    const x = Math.round(Math.max(gap, Math.min(W - kw - gap, shop.x + shop.w / 2 - kw / 2)));
    const r = { x, y: strip.y - kh, w: kw, h: kh, k: Math.round(k * 100) / 100 };
    if (!clash(r)) return r;
  }
  return null;
}

/** Starts the grid. host(): the element the tiles go in (ui/phone-shell.js upsHost); door(): the shop's door
 *  (ui/shop.js shopDoor); open(): the sheet is open now; count(key): the owned count for a stacking tile. Reads the shop
 *  four times a second; the copies are rebuilt only on a change. layout(): the cockpit's layout (ui/cockpit.js), which
 *  turns the peek on; calm(): reduced motion (the peek fades instead of sliding). */
export function startShopGrid({ doc, win = doc.defaultView, host, door, open = () => false, count = null, everyMs = 250, layout = null, calm = () => false, peekStore = null }) {
  if (!doc.getElementById('ck-shopgrid-css')) { const st = doc.createElement('style'); st.id = 'ck-shopgrid-css'; st.textContent = SHOP_GRID_CSS; doc.head.appendChild(st); }
  const copies = new Map();   // key -> { el, stamp, src }
  let order = [];
  const keyOf = (el) => el.dataset.id || el.dataset.next || (el.id === 'locked-tile' ? 'locked-tile' : el.classList.contains(GUEST_KEY) ? GUEST_KEY : '');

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
      if (key === 'locked-tile' || key === GUEST_KEY) { now.click(); return; }   // the door card / EMI's tip, through the tile's own press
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
    if (layout && live) peekTick(byKey);   // feedback round 1, item 2
  }

  /* ---- feedback round 1, item 2: the peek (PEEK above) ---- */
  let told = null, peekKey = '', peekWant = '', peekSlide = null, peekOut = false, peekTimer = 0, peekBox = null;
  const sellable = (el) => el.classList.contains('buyable') && !el.classList.contains('short') && !el.classList.contains('ghost') && el.id !== 'locked-tile';
  let toldSeed, peekFirst = true;   // item 6: the run the told keys belong to; its first read is quiet
  function peekTick(byKey) {
    const now = new Map([...byKey].map(([k, el]) => [k, sellable(el)]));
    /* item 6: the told keys come from the run's save on the first read and again when a new run starts */
    const seed = peekStore?.seed?.() ?? null;
    if (told === null || seed !== toldSeed) { toldSeed = seed; told = new Set(peekSaved(peekStore?.read?.(), seed)); peekWant = ''; peekFirst = true; }
    const quiet = peekFirst || !!open() || doc.body.hasAttribute('data-card-open') || doc.body.hasAttribute('data-tc-ending');
    const pick = peekPick({ now, told, quiet });
    const grew = pick.told.size !== told.size;
    told = pick.told; peekFirst = false;
    if (grew) peekStore?.write?.({ seed, told: [...told] });
    if (pick.key) peekWant = pick.key;   // the newest waits for the one showing (one slot: a key is picked once a run)
    if (peekWant && !byKey.has(peekWant)) peekWant = '';   // bought, or out of the shop
    if (peekKey && (open() || !byKey.has(peekKey))) peekHide();   // the sheet came up, or it was bought
    if (!peekKey && peekWant && !quiet && now.get(peekWant)) { const k = peekWant; peekWant = ''; peekShow(k, byKey.get(k)); }
  }
  function peekShow(key, src) {
    const lay = layout?.(), b = doc.getElementById('ck-shop');
    if (!lay?.rects || !src || !b || b.hidden) return;
    const r = b.getBoundingClientRect();   // only when a peek rises, a few times a run
    const spot = peekSpot({ shop: { x: r.left, y: r.top, w: r.width, h: r.height }, main: lay.rects.main, strip: lay.rects.strip, W: win.innerWidth });
    if (!spot) return;
    if (!peekBox) {
      if (!doc.getElementById('ck-peek-css')) { const st = doc.createElement('style'); st.id = 'ck-peek-css'; st.textContent = PEEK_CSS; doc.head.appendChild(st); }
      peekBox = doc.createElement('div'); peekBox.id = 'ck-peek'; peekBox.hidden = true;
      peekBox.addEventListener('pointerdown', (e) => e.stopPropagation());
      peekBox.addEventListener('click', (e) => {
        e.preventDefault(); e.stopPropagation();
        const el = peekBox.firstElementChild, k = peekKey;
        if (!el || !k || peekOut) return;
        door?.()?.tap?.(k, el, true);   // its own card with Buy (or its terms card), never the sheet
        peekLater();   // it stays while its card is open (the tip marks it .peek)
      });
      doc.body.appendChild(peekBox);
    }
    const el = src.cloneNode(true);
    dress(el, src);
    el.removeAttribute('tabindex');
    peekBox.replaceChildren(el);
    peekBox.style.left = `${spot.x}px`;
    peekBox.style.bottom = `${Math.round(win.innerHeight - lay.rects.strip.y)}px`;
    peekBox.style.scale = spot.k < 1 ? String(spot.k) : '';
    peekBox.hidden = false;
    peekKey = key; peekOut = false;
    peekRun(false);
    peekLater();
  }
  /** Down again after the hold, unless its card is open on it. */
  function peekLater() {
    win.clearTimeout(peekTimer);
    peekTimer = win.setTimeout(() => { if (peekBox?.firstElementChild?.classList.contains('peek')) peekLater(); else peekHide(); }, PEEK.holdMs);
  }
  /** Up (out false) or down (out true), the sheet's own motion; one in flight turns back from where it is. */
  function peekRun(out) {
    peekOut = out;
    if (peekSlide) { peekSlide.reverse(); return; }
    const { keyframes, options } = sheetSlide({ calm: !!calm(), close: out });
    let a = null;
    try { a = peekBox.animate?.(keyframes, options) || null; } catch { a = null; }
    if (!a) { if (out) peekGone(); return; }
    peekSlide = a;
    a.onfinish = () => { if (peekSlide !== a) return; peekSlide = null; a.cancel(); if (peekOut) peekGone(); };
  }
  function peekHide() { win.clearTimeout(peekTimer); peekTimer = 0; if (peekKey && !peekOut) peekRun(true); }
  function peekGone() { peekOut = false; peekKey = ''; if (peekBox) { peekBox.hidden = true; peekBox.replaceChildren(); } }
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
    stop() { win.clearInterval(id); for (const c of copies.values()) c.el.remove(); copies.clear(); win.clearTimeout(peekTimer); peekSlide?.cancel(); peekBox?.remove(); },
  };
}
