/* ui/shop-tip.js - the card over a shop tile: live preview, name, what it does, price. It copies the tile's own hidden text,
 * so anything an unlock does to a row's words (censored, renamed, hidden, infected) shows here too. It sits outside the
 * world and the shop, under the cards and Wake Up. A mouse only looks through it; on a touch screen it holds the Buy button. */

import { _loadDemos } from './fork.js';
import { makeFace, SKIN_ITEMS } from './button-faces.js';

/* A fate card's own look (`fate`, `fate-end`, ui/fate-look.js) is copied so the card matches; its leaving stamp is not. */
const NOT_COPIED = new Set(['in', 'out', 'no', 'ready', 'peek', 'short', 'buyable', 'ghost', 'fate-out', 'fate-seed']);
const MARGIN = 8;

/** The same preview by mouse, keyboard or touch, with no purchase action. */
export function bindReadOnlyTip(el, item, tip) {
  const row = { el, item, ghost: true };
  const events = new el.ownerDocument.defaultView.AbortController();
  const on = (type, fn) => el.addEventListener(type, fn, { signal: events.signal });
  on('pointerenter', e => { if (e.pointerType !== 'touch') tip.show(row, false); });
  on('pointerleave', e => { if (e.pointerType !== 'touch' && tip.row === row) tip.hide(); });
  on('focus', () => { if (el.matches(':focus-visible')) tip.show(row, false); });
  on('blur', () => { if (tip.row === row && !tip.touch) tip.hide(); });
  on('click', () => { if (tip.row === row && tip.touch) tip.hide(); else tip.show(row, true); });
  return () => { events.abort(); if (tip.row === row) tip.hide(); };
}

const gone = (node) => {
  if (!node) return true;
  const s = getComputedStyle(node);
  return s.display === 'none' || s.visibility === 'hidden';
};

export function createTip({ doc, buyLabel, onBuy }) {
  const el = doc.createElement('div');
  el.id = 'tip';
  el.hidden = true;
  const demo = doc.createElement('div');
  demo.className = 'tip-demo';
  const words = doc.createElement('div');
  const buy = doc.createElement('button');
  buy.type = 'button';
  buy.className = 'tip-buy';
  el.append(demo, words, buy);
  doc.body.appendChild(el);

  let cur = null, touch = false, stop = null, token = 0, stamp = '', goneAt = -1e9, goneKey = '';

  function place() {
    const b = cur.el.getBoundingClientRect(), win = doc.defaultView;
    const w = el.offsetWidth, h = el.offsetHeight;
    const x = Math.max(MARGIN, Math.min(win.innerWidth - w - MARGIN, b.left + b.width / 2 - w / 2));
    let y = b.top - h - MARGIN;
    if (y < MARGIN) y = b.bottom + MARGIN;
    if (y + h > win.innerHeight - MARGIN) y = Math.max(MARGIN, win.innerHeight - h - MARGIN);
    el.style.left = `${Math.round(x)}px`;
    el.style.top = `${Math.round(y)}px`;
  }

  function sync() {
    const src = cur.el;
    const parts = ['.tag', 'b', '.rep', 'small', '.fate-pick', '.fate-seen', '.also', '.cost'].map((sel) => src.querySelector(sel));
    // T&C 1.0.1: pick = a seed's "decides how this run ends", seen = the "Already seen" sticker (hidden ones are left out)
    const [tag, name, rep, what, pick, seen, also, cost] = parts;
    // The shop redraws this several times a second. Computed visibility (a style pass per part) is re-read at most
    // twice a second; class, hidden and text changes are seen at once.
    const t = doc.defaultView.performance.now();
    if (t - goneAt > 500) { goneAt = t; goneKey = parts.map((p) => (p && gone(p) ? 1 : 0)).join(''); }
    const next = [src.className, doc.body.className, goneKey, ...parts.map((p) => (p ? `${p.hidden}${p.className}:${p.innerHTML}` : '')), buyLabel(cur)].join('|');
    if (next === stamp) return;
    stamp = next;
    el.className = `row tip${touch ? ' touch' : ''}${src.classList.contains('short') ? ' tip-short' : ''} ${[...src.classList].filter((c) => c !== 'row' && !NOT_COPIED.has(c)).join(' ')}`;
    words.replaceChildren(...[tag, name, rep, what, pick, seen, also, cost].filter((p) => p && !gone(p)).map((p) => p.cloneNode(true)));
    buy.hidden = !touch || !!cur.ghost;   // a Next up ghost (ui/shop.js) is only read, never bought
    buy.textContent = buyLabel(cur);
    buy.disabled = src.classList.contains('short');
    place();
  }

  function startDemo(id) {
    stop?.();
    stop = null;
    const art = makeFace(doc,SKIN_ITEMS[id]);
    demo.classList.toggle('wardrobe-tip', Boolean(art));
    if (art) {
      demo.classList.remove('sample-still');
      demo.hidden = false;
      demo.replaceChildren(art);
      return;
    }
    const still = cur.el.querySelector('.shop-sample');
    demo.classList.toggle('sample-still', Boolean(still));
    if (still) {
      const image = still.cloneNode();
      image.className = '';
      demo.replaceChildren(image);
    }
    // Gentle can show the same still as the tile without playing the demo.
    const gentle = doc.body.classList.contains('gentle') || doc.defaultView.matchMedia('(prefers-reduced-motion: reduce)').matches;
    demo.hidden = gentle && !still;
    if (gentle) return;
    const mine = ++token;
    _loadDemos().then((Demo) => {
      if (mine !== token || !cur) return;
      if (!Demo.has(id)) { demo.hidden = !still; place(); return; }
      demo.classList.remove('sample-still');
      demo.replaceChildren();
      stop = Demo.play(demo, id);
      place();
    }).catch((e) => console.error('demos failed', e));
  }

  function show(row, viaTouch) {
    if (cur === row && touch === viaTouch) return;
    hide();
    cur = row;
    touch = viaTouch;
    row.el.classList.toggle('peek', touch);
    el.hidden = false;
    sync();
    startDemo(row.item.id);
    place();
  }

  function hide() {
    if (!cur) return;
    token += 1;
    stop?.();
    stop = null;
    demo.innerHTML = '';
    cur.el.classList.remove('peek');
    cur = null;
    stamp = '';
    goneAt = -1e9;
    el.hidden = true;
  }

  buy.addEventListener('click', () => { if (cur && !cur.ghost) onBuy(cur); });
  /* A press anywhere but the card and its own tile closes it, a finger's or a mouse's (a card opened by keyboard focus too).
   * A press on another tile closes this one; that tile's own click (or hover) opens its card. */
  doc.addEventListener('pointerdown', (e) => {
    if (cur && !el.contains(e.target) && !cur.el.contains(e.target)) hide();
  }, true);

  return {
    show, hide,
    get row() { return cur; },
    get touch() { return touch; },
    /** Called from the shop's redraw: follows the tile's words and goes when the tile does. */
    refresh() {
      if (!cur) return;
      if (!cur.el.isConnected) hide();
      else sync();
    },
  };
}
