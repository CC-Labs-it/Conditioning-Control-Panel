/* ui/pile.js - the phone shell's pile, step 2 (2026-11-29, handoff-1129/tc-phone-ux PROPOSAL direction A "Push").
 * Only where ui/perf.js PHONE_SHELL is on: ui/app.js starts it inside its `if (shell)` block, so a desktop and every
 * iPad never run a line of it.
 *
 * Everything that interrupts the main screen comes through ONE slot above the button zone, one at a time: EMI's quiz
 * and her speech, pop-up and video ads, the ad strip, mystery boxes, toasts, sticker cards, tips,
 * thought lines. A surface keeps its own code, its own timers and its own pay; the pile only decides where it shows:
 *   - waiting: it is a row in this list, and its element is display:none (no layout, no paint, no CSS animation);
 *   - in the slot: it is placed (scaled down to fit if it must) inside the slot rectangle;
 *   - gone: its own code removed it, as it would have on a desktop (a toast that ran out, an ad timed out). Nothing is
 *     thrown away here: an item leaves the list only when its own code takes it off the page.
 * When the slot empties the next one opens by itself after a short breath, and a count of what is waiting shows on the
 * slot. A passive item (a toast, a line, an ad strip) has a turn in the slot; when its turn is over and something else
 * waits, it goes to the back of the line. A card the player answers (a quiz, a pop-up ad, a box) keeps the slot until
 * it is answered or its own code takes it away. Cards in ui/cards.js keep their own rules and never come here.
 * Pure rules first, so tests need no page. */

import { countCorner, pileCounts, pileCountShown } from './cockpit-rules.js';

/* Round seven (owner on his iPhone: the gold buttons "fliker and sre almost invisible most of the time (we see the shadow
 * tho)"): the golden button no longer comes through the pile. Waiting in the line it was display:none while its glint and
 * trail flew on (the shadow he saw), and its short flight often ended before its turn; placed, its own flight wrote its
 * transform every frame over the pile's. It is caught on the fly, so it flies over the page as on a desktop. */

export const PILE_BREATH_MS = 650;
/** A passive item's turn in the slot before it goes to the back of the line (only when something else waits). */
export const PILE_TURN_MS = 9000;
export const PILE_WAIT = 'data-pile-wait';
export const PILE_ON = 'data-pile-on';

/** The surfaces that go through the pile. kind: 'card' keeps the slot until it is gone or done, 'pass' has a turn.
 *  inline: shown where its own code puts it (EMI's speech, which hangs on EMI, and EMI is pinned to the slot).
 *  ready(el): it is showing something now (an idle quiz or an empty ad strip is not in the line). */
const shown = (el) => !el.hidden && el.style?.display !== 'none';
/* Round sixteen: the Mystery Boxes left the pile. On the phone cockpit they lie on the page in their own layer
 * (#ck-boxes, ui/unlocks/basics/side.js), with no slot, no turn and no red count. */
export const PILE_SOURCES = Object.freeze([
  { sel: '.xq-dock', kind: 'card', ready: (el) => !!el.querySelector('.xq') },
  { sel: '.xe > .xe-s', kind: 'pass', inline: true },
  { sel: '#l-over > [data-fz-owner^="o_"]', kind: 'card' },
  { sel: '#l-banner > *', kind: 'pass', ready: (el) => shown(el) && el.childElementCount > 0 },
  { sel: '#l-toast > .toast', kind: 'pass' },
  { sel: '#stk-notes > .stk-note', kind: 'pass' },
  { sel: '#tc-tips > *', kind: 'pass', ready: shown },
  { sel: '#l-floaters > .fz-line', kind: 'pass' },
  { sel: '#l-floaters > :is([data-fz-owner="e_flash"],[data-fz-owner="tr_still"],[data-fz-owner="tr_deep"],[data-fz-owner="tr_count"],[data-fz-owner="s_rest"])', kind: 'pass' },
].map(Object.freeze));
export const PILE_SELECTOR = PILE_SOURCES.map((s) => s.sel).join(',');

/** The list and the slot, with no page: items are { key, kind }. `ready(item)` says whether it shows something now. */
export function createPile({ breathMs = PILE_BREATH_MS, turnMs = PILE_TURN_MS } = {}) {
  const line = [];          // waiting, in arrival order
  let active = null, since = 0, freeAt = 0;
  const api = {
    get active() { return active; },
    get line() { return line.slice(); },
    /** Arrived (or woke up): to the back of the line. Already here: nothing. */
    add(item) { if (item && item !== active && !line.includes(item)) line.push(item); return api; },
    has: (item) => item === active || line.includes(item),
    /** Its own code took it away (or it went idle). Answers where it was. */
    drop(item, now) {
      if (item === active) { active = null; freeAt = now + breathMs; return 'active'; }
      const i = line.indexOf(item);
      if (i >= 0) { line.splice(i, 1); return 'waiting'; }
      return null;
    },
    /** One step of the rules at `now`. ready(item): it shows something. Answers { opened, closed } (items or null). */
    step(now, ready = () => true) {
      let opened = null, closed = null;
      if (active && active.kind === 'pass' && now - since >= turnMs && line.some(ready)) {
        closed = active; line.push(active); active = null; freeAt = now + breathMs;
      }
      if (!active && now >= freeAt) {
        const i = line.findIndex(ready);
        if (i >= 0) { active = line.splice(i, 1)[0]; since = now; opened = active; }
      }
      return { opened, closed };
    },
    /** The player asked for it (its tab chip): first in line, and at once when the slot holds only a passive item. */
    front(item, now) {
      if (!item || item === active) return null;
      const i = line.indexOf(item);
      if (i >= 0) line.splice(i, 1);
      line.unshift(item);
      if (active && active.kind === 'pass') { const was = active; line.push(was); active = null; freeAt = now; return was; }
      if (!active) freeAt = Math.min(freeAt, now);
      return null;
    },
    /** What the slot's count shows: everything waiting that has something to show. */
    waiting: (ready = () => true) => line.filter(ready).length,
  };
  return api;
}

/** Pure geometry: where an item of natural size w x h sits in the slot, scaled down only. */
export function placeIn(slot, w, h) {
  const k = w > 0 && h > 0 ? Math.min(1, slot.w / w, slot.h / h) : 1;
  return { k, x: Math.round(slot.x + (slot.w - w * k) / 2), y: Math.round(slot.y + Math.max(0, slot.h - h * k) / 2) };
}

export const PILE_CSS = `
[${PILE_WAIT}] { display: none !important; }
#ps-pile { position: fixed; z-index: 1; pointer-events: none; left: var(--pile-x, 12px); top: var(--pile-y, 300px); width: var(--pile-w, 300px); height: var(--pile-h, 300px); }
#ps-pile .pk { position: absolute; right: 26px; top: -4px; width: 90px; height: 12px; transform: rotate(-2deg); background: #bdb8b0; border: 2px outset #fff; box-shadow: 2px 2px 0 #0006; }
#ps-pile .pk.k2 { right: 38px; top: -10px; transform: rotate(3deg); background: #2a0f33; border-color: #5a3a66; }
#ps-pile .pk[hidden] { display: none; }
#ps-more { position: fixed; z-index: 89; pointer-events: none; left: calc(var(--pile-x, 12px) + var(--pile-w, 300px) - 46px); top: calc(var(--pile-y, 300px) - 12px); min-width: 44px; height: 30px; padding: 0 9px; box-sizing: border-box;
  border-radius: 15px; background: #e0245e; color: #fff; font: 700 17px/30px Fredoka, ShopRound, system-ui, sans-serif; text-align: center; box-shadow: 0 0 0 2px #fff, 0 3px 6px #0008; }
#ps-more[hidden] { display: none; }
html[data-phone-shell] body:not(.phone-cockpit) .xe { transform: translate(var(--pile-emi-x, 4px), var(--pile-emi-y, 260px)) !important; transition: none !important; }
`;

/** Starts the pile on the page. slot(): the slot rectangle { x, y, w, h }. Answers the hooks the live budget and the
 *  bench read. The cockpit (ui/cockpit.js, 2026-11-29) passes: fit(w, h) = where an item of that size sits ({ k, x, y }),
 *  so a card stays readable in its small popup spot; emi() = where EMI stands; skip = sources it places itself (the two
 *  banner spots). Without them the pile behaves as before. */
export function startPile({ doc, win = doc.defaultView, slot, now = () => win.performance.now(), scanMs = 250, fit = null, emi = null, skip = [], hold = null, gone = null, arrive = null }) {
  if (!doc.getElementById('ps-pile-css')) { const st = doc.createElement('style'); st.id = 'ps-pile-css'; st.textContent = PILE_CSS; doc.head.appendChild(st); }
  const root = doc.documentElement;
  const frame = doc.createElement('div'); frame.id = 'ps-pile'; frame.setAttribute('aria-hidden', 'true');
  const k1 = doc.createElement('span'); k1.className = 'pk k2'; const k2 = doc.createElement('span'); k2.className = 'pk';
  frame.append(k1, k2);
  const page = doc.getElementById('page');
  (page?.parentElement || doc.body).insertBefore(frame, page?.nextSibling || null);
  const more = doc.createElement('div'); more.id = 'ps-more'; more.hidden = true; more.setAttribute('aria-hidden', 'true');
  more.setAttribute('data-seat-free', '');   // its slow pulse (ui/cockpit.js) is never held by the live budget
  doc.body.appendChild(more);

  const pile = createPile();
  const items = new Map();      // element -> item
  const sources = PILE_SOURCES.filter((s) => !skip.includes(s.sel));
  const selector = sources.map((s) => s.sel).join(',');
  const sourceOf = (el) => (el.closest?.('[data-phone-kind]') ? undefined : sources.find((s) => el.matches?.(s.sel)));
  const ready = (it) => it.el.isConnected && (!it.src.ready || it.src.ready(it.el));
  let placed = null, placedAt = 0, rect = { x: 12, y: 300, w: 300, h: 300 };
  const stats = { arrived: 0, gone: 0, opened: 0, peak: 0 };

  function track(el) {
    if (items.has(el)) return items.get(el);
    const src = sourceOf(el);
    if (!src) return null;
    const it = { el, src, kind: src.kind, key: stats.arrived++ };
    items.set(el, it);
    el.setAttribute(PILE_WAIT, '');
    return it;
  }
  function unplace(el) {
    el.removeAttribute(PILE_ON);
    if (items.get(el)?.src.inline) return;
    for (const p of ['position', 'left', 'top', 'right', 'bottom', 'margin', 'transform', 'translate', 'rotate', 'scale', 'transform-origin', 'z-index']) el.style.removeProperty(p);
  }
  function place(it) {
    const el = it.el;
    el.removeAttribute(PILE_WAIT);
    el.setAttribute(PILE_ON, '');
    if (it.src.inline) return;
    const set = (p, v) => el.style.setProperty(p, v, 'important');
    set('position', 'fixed'); set('left', '0px'); set('top', '0px'); set('right', 'auto'); set('bottom', 'auto'); set('margin', '0px');
    set('transform', 'none'); set('translate', 'none'); set('rotate', 'none'); set('scale', 'none'); set('transform-origin', '0 0');
    const r = el.getBoundingClientRect();
    // a strip whose content overflows its own box (an ad wider than its host) is measured whole
    const w = Math.max(r.width, el.scrollWidth || 0), h = Math.max(r.height, el.scrollHeight || 0);
    const p = fit ? fit(w, h) : placeIn(rect, w, h);
    set('left', `${p.x - r.left}px`); set('top', `${p.y - r.top}px`);
    set('transform', `scale(${p.k})`);
    placed = it; placedAt = now();
  }

  function scan() {
    const t = now();
    rect = slot() || rect;
    root.style.setProperty('--pile-x', rect.x + 'px'); root.style.setProperty('--pile-y', rect.y + 'px');
    root.style.setProperty('--pile-w', rect.w + 'px'); root.style.setProperty('--pile-h', rect.h + 'px');
    /* EMI is pinned beside the main button, left of it in the button zone: her quiz and her speech come through the slot */
    const z = doc.getElementById('btn-zone')?.getBoundingClientRect?.();
    const at = emi?.();
    if (at) { root.style.setProperty('--pile-emi-x', Math.round(at.x) + 'px'); root.style.setProperty('--pile-emi-y', Math.round(at.y) + 'px'); }
    else if (z && z.height) { root.style.setProperty('--pile-emi-x', '4px'); root.style.setProperty('--pile-emi-y', Math.round(z.top + Math.max(0, (z.height - 66) / 2)) + 'px'); }
    for (const el of doc.querySelectorAll(selector)) track(el);
    for (const [el, it] of [...items]) {
      if (!el.isConnected) { items.delete(el); if (pile.drop(it, t)) stats.gone++; if (placed === it) placed = null; continue; }
      const on = ready(it);
      if (on && !pile.has(it)) pile.add(it);
      else if (!on && pile.has(it)) { pile.drop(it, t); el.setAttribute(PILE_WAIT, ''); unplace(el); if (placed === it) placed = null; }
    }
    // hold: the cockpit has a toy open on the glass, so nothing new opens until it folds (one overlay at a time)
    const { opened, closed } = hold?.() ? { opened: null, closed: null } : pile.step(t, ready);
    if (closed) { closed.el.setAttribute(PILE_WAIT, ''); unplace(closed.el); if (placed === closed) placed = null; }
    if (opened) { stats.opened++; place(opened); try { arrive?.(opened.el, opened.src); } catch { /* the guard is a nicety */ } }   // round eleven: ui/arrival-guard.js
    else if (placed && t - placedAt > 1000) place(placed);   // its size may have changed (a quiz grew a line)
    for (const it of pile.line) if (!it.el.hasAttribute(PILE_WAIT)) it.el.setAttribute(PILE_WAIT, '');
    // round six: the count and the paper peek stand for cards that wait to be answered; a toast, a buy line or a tip
    // waiting its turn never makes one (the owner read the peek as a glitchy level bar and the count as a notice)
    const n = pile.waiting((it) => pileCounts(it.kind) && ready(it));
    stats.peak = Math.max(stats.peak, n);
    const count = pileCountShown(n, placed?.el?.isConnected ? placed.kind : null);   // only while a card stands in the slot
    more.hidden = !count; more.textContent = count ? `+${n}` : '';
    /* round five (shots 1 and 5): the count sits on the shown card's top right corner, half outside it, wherever the
       card stands and whatever its size; with no card shown it keeps the slot's corner */
    const card = n && placed?.el?.isConnected ? placed.el.getBoundingClientRect() : null;
    if (card && card.width) {
      const at = countCorner({ x: card.left, y: card.top, w: card.width, h: card.height }, { w: more.offsetWidth || 44, h: more.offsetHeight || 30 }, { W: win.innerWidth, H: win.innerHeight });
      more.style.setProperty('left', at.x + 'px'); more.style.setProperty('top', at.y + 'px');
    } else { more.style.removeProperty('left'); more.style.removeProperty('top'); }
    k1.hidden = n < 2; k2.hidden = n < 1;
    if (!placed) gone?.();
  }
  /* A new surface never shows for a frame before the pile hides it. */
  const mo = new win.MutationObserver((ms) => {
    for (const m of ms) for (const n of m.addedNodes) {
      if (n.nodeType !== 1) continue;
      if (n.matches?.(selector)) track(n);
      else for (const c of n.querySelectorAll?.(selector) || []) track(c);
    }
  });
  for (const id of ['world', 'stk-notes', 'tc-tips']) { const h = doc.getElementById(id); if (h) mo.observe(h, { childList: true, subtree: true }); }
  const body = new win.MutationObserver((ms) => {
    for (const m of ms) for (const n of m.addedNodes) if (n.id === 'stk-notes' || n.id === 'tc-tips') mo.observe(n, { childList: true, subtree: true });
  });
  body.observe(doc.body, { childList: true });
  /* A chip asks for its object (ui/dock.js under the shell, an object anchored to EMI such as her quiz). */
  const onFront = (ev) => {
    const el = ev?.detail?.root;
    const it = el && (items.get(el) || track(el));
    if (!it || !ready(it)) return;
    const was = pile.front(it, now());
    if (was) { was.el.setAttribute(PILE_WAIT, ''); unplace(was.el); if (placed === was) placed = null; }
    scan();
  };
  doc.addEventListener('fz-pile-front', onFront);
  const id = win.setInterval(scan, scanMs);
  scan();
  return {
    scan, stats, pile,
    get waiting() { return pile.waiting((it) => pileCounts(it.kind) && ready(it)); },
    get queued() { return pile.waiting(ready); },
    get active() { return pile.active?.el || null; },
    stop() { win.clearInterval(id); mo.disconnect(); body.disconnect(); doc.removeEventListener('fz-pile-front', onFront); for (const el of items.keys()) { el.removeAttribute(PILE_WAIT); unplace(el); } items.clear(); frame.remove(); more.remove(); },
  };
}
