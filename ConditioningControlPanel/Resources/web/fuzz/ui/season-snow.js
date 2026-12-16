/* ui/season-snow.js - a little settled snow on the counter and the shop tiles (lane S, Christmas update 2026-12-16, item 4,
 * seasonal; brief handoff-1216/tc-christmas/BRIEF.md). main.js loads this file ONLY in season (sim/season.js isChristmas),
 * so off season there is no element, no timer and no download.
 *
 * What it does: one small cap of snow sits on the top edge of each shop tile (inside it, under the tile's own clip) and on
 * the counter (on top of it). The caps build up in a few slow steps, unevenly, one shared timer every STEP_MS; a tap on a
 * tile or on the counter knocks that one off with a small puff, and it builds again. No falling snow anywhere: on a phone the
 * brief forbids it, and on a desktop it would be the only thing here that works while nothing changes.
 *
 * Cost: no frame loop and no layout read while nothing changes. A cap is a child of its tile, so it moves and appears with
 * the tile for free; the phone's Shop sheet and strip copy the shop's own tiles (ui/phone-shop.js, ui/phone-ups.js), so the
 * copies carry the cap too, and the cap's key (data-k) keeps every copy of one tile in step. New tiles are found by a
 * childList MutationObserver on the shop's three tile boxes. One rect read per puff, on a tap only.
 *
 * Gentle visuals and reduced motion: the caps only fade (no growth, no puff), 400 ms or longer. A hidden page, the pause
 * card, a suspend and the end freeze the build. No sound. */

/** One build step every STEP_MS of visible, unpaused play; MAX steps make a full cap. */
export const SNOW_STEP_MS = 15000;
export const SNOW_MAX = 4;
/** Each step, a cap grows with this chance, so the tiles never fill in lockstep. */
export const SNOW_GROW_CHANCE = 0.6;
/** The shop's tile boxes (index.html #shop). */
export const SNOW_BOXES = Object.freeze(['goal', 'rows', 'more']);
export const COUNTER_KEY = 'counter';

/** The key a tile's cap is kept under: the same one the phone copies use (ui/phone-shop.js keyOf). '' = no stable key. */
export function snowKey(el) {
  const d = el?.dataset || {};
  return d.id || d.next || (el?.id === 'locked-tile' ? 'locked-tile' : '');
}

/** One build step over `levels` (key -> 0..SNOW_MAX), in place. rand() in [0,1). Answers the keys that changed. */
export function stepLevels(levels, rand = Math.random) {
  const changed = [];
  for (const [k, v] of levels) {
    if (v >= SNOW_MAX || rand() >= SNOW_GROW_CHANCE) continue;
    levels.set(k, v + 1);
    changed.push(k);
  }
  return changed;
}

/** Is anything still to build? */
export const stillBuilding = (levels) => [...levels.values()].some((v) => v < SNOW_MAX);

/* Hand-drawn caps: white with a blue shade (deeper on the tiles, so the cap keeps an edge on a yellow tile), lumps of uneven size. TILE hangs down from a tile's top edge; TOP sits on
   the counter's top edge. Both repeat along the edge; each cap starts its pattern at its own offset. */
const TILE_SVG = `<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 156 9' preserveAspectRatio='none'><path fill='%238fb0d8' d='M0 0H156V4.4C153.83 4.43 147.33 4.2 143 4.6C138.67 5 134.33 6.9 130 6.8C125.67 6.7 121.33 4.23 117 4C112.67 3.77 108.33 4.67 104 5.4C99.67 6.13 95.33 8.47 91 8.4C86.67 8.33 82.33 5.77 78 5C73.67 4.23 69.33 3.57 65 3.8C60.67 4.03 56.33 5.77 52 6.4C47.67 7.03 43.33 7.97 39 7.6C34.67 7.23 30.33 4.5 26 4.2C21.67 3.9 17.33 5.77 13 5.8C8.67 5.83 2.17 4.63 0 4.4Z'/><path fill='%23fbfdff' d='M0 0H156V3C153.83 3.03 147.33 2.8 143 3.2C138.67 3.6 134.33 5.5 130 5.4C125.67 5.3 121.33 2.83 117 2.6C112.67 2.37 108.33 3.27 104 4C99.67 4.73 95.33 7.07 91 7C86.67 6.93 82.33 4.37 78 3.6C73.67 2.83 69.33 2.17 65 2.4C60.67 2.63 56.33 4.37 52 5C47.67 5.63 43.33 6.57 39 6.2C34.67 5.83 30.33 3.1 26 2.8C21.67 2.5 17.33 4.37 13 4.4C8.67 4.43 2.17 3.23 0 3Z'/></svg>`;
const TOP_SVG = `<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 156 9' preserveAspectRatio='none'><path fill='%23c4d8ee' d='M0 9V6C2.17 5.77 8.67 4.57 13 4.6C17.33 4.63 21.67 6.5 26 6.2C30.33 5.9 34.67 3.17 39 2.8C43.33 2.43 47.67 3.37 52 4C56.33 4.63 60.67 6.37 65 6.6C69.33 6.83 73.67 6.17 78 5.4C82.33 4.63 86.67 2.07 91 2C95.33 1.93 99.67 4.27 104 5C108.33 5.73 112.67 6.63 117 6.4C121.33 6.17 125.67 3.7 130 3.6C134.33 3.5 138.67 5.4 143 5.8C147.33 6.2 153.83 5.97 156 6V9Z'/><path fill='%23fbfdff' d='M0 7.2V6C2.17 5.77 8.67 4.57 13 4.6C17.33 4.63 21.67 6.5 26 6.2C30.33 5.9 34.67 3.17 39 2.8C43.33 2.43 47.67 3.37 52 4C56.33 4.63 60.67 6.37 65 6.6C69.33 6.83 73.67 6.17 78 5.4C82.33 4.63 86.67 2.07 91 2C95.33 1.93 99.67 4.27 104 5C108.33 5.73 112.67 6.63 117 6.4C121.33 6.17 125.67 3.7 130 3.6C134.33 3.5 138.67 5.4 143 5.8C147.33 6.2 153.83 5.97 156 6V7.2Z'/></svg>`;
const url = (svg) => `url("data:image/svg+xml;charset=utf-8,${svg.replace(/"/g, "'")}")`;

export const SNOW_CSS = `
/* lane S, Christmas update item 4 (ui/season-snow.js): settled snow, in season only */
.tc-snow { position: absolute; left: 0; right: 0; top: 0; height: 7px; z-index: 2; pointer-events: none; background: ${url(TILE_SVG)} repeat-x 0 0 / 156px 100%;
  transform-origin: 50% 0; transform: scaleY(0); opacity: 0; transition: transform 1.8s ease-out, opacity 1.8s ease-out; }
.tc-snow[data-snow="1"] { transform: scaleY(.45); opacity: 1; }
.tc-snow[data-snow="2"] { transform: scaleY(.65); opacity: 1; }
.tc-snow[data-snow="3"] { transform: scaleY(.85); opacity: 1; }
.tc-snow[data-snow="4"] { transform: none; opacity: 1; }
.tc-snow.knocked { transition: transform .32s ease-in, opacity .36s ease-in; }
#counter > .tc-snow { top: auto; bottom: calc(100% - 2px); left: 8px; right: 8px; height: 7px; transform-origin: 50% 100%; background-image: ${url(TOP_SVG)}; }
:where(#counter) { position: relative; }
body.gentle .tc-snow, body.gentle .tc-snow.knocked { transform: none; transition: opacity .6s ease-in-out; }
@media (prefers-reduced-motion: reduce) { .tc-snow, .tc-snow.knocked { transform: none; transition: opacity .6s ease-in-out; } }
.tc-snow-puff { position: fixed; z-index: 120; width: var(--s); height: var(--s); margin: calc(var(--s) / -2) 0 0 calc(var(--s) / -2); border-radius: 50%;
  background: #fbfdff; box-shadow: 0 1px 0 #c4d8ee; pointer-events: none; }
`;

/**
 * Starts the snow. gentle(): the game's gentle visuals; frozen(): paused, suspended or stopped. Answers { stop } (a dev
 * door and the tests), or null without a document.
 */
export function mountSeasonSnow({ doc = globalThis.document, win = doc?.defaultView, gentle = () => false, frozen = () => false, rand = Math.random } = {}) {
  if (!doc?.body || doc.getElementById('tc-snow-css')) return null;
  const style = doc.createElement('style');
  style.id = 'tc-snow-css';
  style.textContent = SNOW_CSS;
  doc.head.appendChild(style);

  const levels = new Map();   // key -> 0..SNOW_MAX
  let unkeyed = 0, timer = 0, stopped = false;
  const calm = () => gentle() || !!win?.matchMedia?.('(prefers-reduced-motion: reduce)').matches;

  function capFor(host, key) {
    const cap = doc.createElement('span');
    cap.className = 'tc-snow';
    cap.setAttribute('aria-hidden', 'true');
    cap.dataset.k = key;
    cap.dataset.snow = String(levels.get(key) || 0);
    cap.style.backgroundPositionX = `${-Math.floor(rand() * 156)}px`;   // uneven: each cap starts its lumps somewhere else
    host.appendChild(cap);
    return cap;
  }
  function decorate() {
    for (const id of SNOW_BOXES) {
      const box = doc.getElementById(id);
      if (!box) continue;
      for (const row of box.children) {
        if (!row.classList?.contains('row') || row.querySelector(':scope > .tc-snow')) continue;
        const key = snowKey(row) || `tile-${++unkeyed}`;
        if (!levels.has(key)) levels.set(key, 0);
        capFor(row, key);
      }
    }
    const counter = doc.getElementById('counter');
    if (counter && !counter.querySelector(':scope > .tc-snow')) {
      if (!levels.has(COUNTER_KEY)) levels.set(COUNTER_KEY, 0);
      capFor(counter, COUNTER_KEY);
    }
    wake();
  }
  const caps = (key) => doc.querySelectorAll(`.tc-snow[data-k="${CSS.escape ? CSS.escape(key) : key}"]`);
  function paint(key) {
    const v = String(levels.get(key) || 0);
    for (const c of caps(key)) { if (c.dataset.snow !== v) { c.classList.remove('knocked'); c.dataset.snow = v; } }
  }

  function step() {
    timer = 0;
    if (stopped) return;
    if (!doc.hidden && !frozen() && !doc.body.hasAttribute('data-tc-ending')) {
      /* a tile that left the shop takes its key with it, so the map never grows past the shop */
      const live = new Set([...doc.querySelectorAll('.tc-snow')].map((c) => c.dataset.k));
      for (const k of [...levels.keys()]) if (!live.has(k)) levels.delete(k);
      for (const k of stepLevels(levels, rand)) paint(k);
    }
    wake();
  }
  /** One timer while anything is still building; none once every cap is full. */
  function wake() {
    if (stopped || timer || !stillBuilding(levels)) return;
    timer = win.setTimeout(step, SNOW_STEP_MS);
  }

  function puff(cap) {
    if (calm()) return;
    const r = cap.getBoundingClientRect();   // the one rect read, on a tap
    if (!(r.width > 4)) return;
    const n = Math.max(4, Math.min(7, Math.round(r.width / 16)));
    for (let i = 0; i < n; i++) {
      const p = doc.createElement('i');
      p.className = 'tc-snow-puff';
      p.setAttribute('aria-hidden', 'true');
      const x = r.left + r.width * ((i + 0.5) / n) + (rand() - 0.5) * 8;
      p.style.cssText = `--s:${(3 + rand() * 3).toFixed(1)}px;left:${x.toFixed(1)}px;top:${(r.top + r.height / 2).toFixed(1)}px;`;
      doc.body.appendChild(p);
      const dx = (rand() - 0.5) * 16, dy = 12 + rand() * 14;
      const a = p.animate?.([{ transform: 'translate(0,0)', opacity: 1 }, { transform: `translate(${dx.toFixed(1)}px,${dy.toFixed(1)}px) scale(.6)`, opacity: 0 }],
        { duration: 480 + rand() * 160, easing: 'cubic-bezier(.3,.6,.6,1)', fill: 'forwards' });
      if (a) a.onfinish = () => p.remove(); else p.remove();
      win.setTimeout(() => p.remove(), 900);
    }
  }
  function knock(key, cap) {
    if (!(levels.get(key) > 0)) return;
    levels.set(key, 0);
    for (const c of caps(key)) { c.classList.add('knocked'); c.dataset.snow = '0'; }
    puff(cap);
    wake();
  }
  function onDown(e) {
    const host = e.target?.closest?.('.row, #counter');
    const cap = host?.querySelector?.(':scope > .tc-snow');
    if (cap) knock(cap.dataset.k, cap);
  }
  doc.addEventListener('pointerdown', onDown, { capture: true, passive: true });

  const watch = new win.MutationObserver(decorate);
  for (const id of SNOW_BOXES) { const box = doc.getElementById(id); if (box) watch.observe(box, { childList: true }); }
  /* a counter that is put back, or whose children an unlock swaps, gets its cap again */
  for (const id of ['stage', 'counter']) { const el = doc.getElementById(id); if (el) watch.observe(el, { childList: true }); }
  decorate();

  return {
    stop() {
      stopped = true;
      win.clearTimeout(timer);
      watch.disconnect();
      doc.removeEventListener('pointerdown', onDown, { capture: true });
      for (const c of doc.querySelectorAll('.tc-snow, .tc-snow-puff')) c.remove();
      style.remove();
    },
    levels,
  };
}
