/* ui/season-snow.js - the game's Christmas snow (lane SNOW2, Christmas update round 2, 2026-12-16; brief
 * handoff-1216/tc-christmas/BRIEF-2.md, owner: "snow ... that settles on things like the CCP", "the snow lane should copy
 * the mechanics of the snow in the CCP"). main.js loads this file ONLY in season (sim/season.js isChristmas), so off
 * season there is no element, no timer, no frame and no download.
 *
 * It copies CCP's winter snow (Services/Season, release 7.4.7): settled snow on the top edges of things as a height map
 * that flakes melt into and that slumps (ui/season-snow-ledge.js), falling snow in three layers with curl-noise air, gust
 * fronts and the pointer's wake (ui/season-snow-fall.js), the hover furrow, the press knock with chunks that bounce onto
 * the ledge below, puffs, dust and a wobble (ui/season-snow-scene.js), drawn on the page and the counter (ui/season-snow-paint.js).
 *
 * Where it sits: inside #world at z-index 64, so it leans with Page Tilt like everything it lands on; over the docked toys
 * (rails 62, l-over 60/63), the stage and the shop; under the effects layer (65), toasts (70), the ending fade (80), the
 * endings (85), and the cards, pause card and Sticker Book (fixed outside the world, 90 to 96). While the phone's Shop
 * sheet is open it lifts to 87, just over that sheet, and then carries only the sheet's own tiles and no snowfall.
 *
 * What takes snow (the walk, like CCP SnowEdges): the counter (on its Score Heat card when there is one), the shop tiles
 * (desktop rows and the phone sheet and strip), and the docked things with a clear top edge (pictures, ad cards, the radio
 * and podcast pills, toy windows): the outermost child of a dock body with a visible face, never a round one. An edge
 * leaves when its element leaves or hides; an edge covered by something else stands down. A phone keeps PHONE_EDGES.
 * Every pile stays ABOVE its edge (heights are never negative) and never reaches into the thing above it (room cap).
 *
 * Cost: one 30 fps frame clock (requestAnimationFrame, skipping frames), stopped on a hidden page, while paused,
 * suspended, stopped or in an ending, and never run under gentle visuals or reduced motion (there the caps are still,
 * re-drawn once every 4 s as they build, and a press fades the snow off over 0.6 s). No layout read per frame: edges are
 * measured on a walk every 1.2 s (0.4 s after the shop changes), on a resize and on a scroll (one scrollTop read).
 * Presses are passive listeners and never swallow the press: the thing pressed still does its own job.
 *
 * The seam for other lanes (director, 2026-12-16): every knock (a press or the hover furrow) that moves snow off sends ONE
 * window event 'tc:snow-knocked' { amount, press, x, y }: amount = the snow that fell as a share of one full pile (summed
 * when it is more), press true for a tap or click, x and y the viewport point in CSS px. Nothing is paid or counted here.
 * No sound. */

import { canvasDpr, viewSize, worldTurn, unturn, untiltRect, frameRect, tuneHost, PHONE_SHELL, LITE } from './perf.js';
import { seeded, fullSum, place } from './season-snow-ledge.js';
import * as Sc from './season-snow-scene.js';
import { buildAtlas, paintFrame, CAP_PAD, SCORE_TOP, SCORE_HEIGHT } from './season-snow-paint.js';

export const SNOW_EVENT = 'tc:snow-knocked';
/** The frame clock: at most this many frames a second. */
export const SNOW_FPS = 30;
/** CCP WinterLayer.WalkEvery: how often the page is walked for edges (s); a layout hint brings it within LAYOUT_WALK. */
export const WALK_EVERY = 1.2, LAYOUT_WALK = 0.4;
/** Calm (gentle visuals, reduced motion): the still caps are stepped and re-drawn this often (CCP QuietWalkEvery). */
export const CALM_EVERY = 4;
/** Calm: a scroll or a layout hint brings the next calm repaint this close (ms), once per burst, so the caps follow. */
export const CALM_SOON_MS = 100;
/** A press fades the snow off over this long when calm (300 ms or longer by the house rule). */
export const CALM_FADE = 0.6;
/** Live edges at most: a phone, everything else (CCP SnowEdges.MaxEdges is 160 for a whole window). */
export const PHONE_EDGES = 12, DESK_EDGES = 40;
/** Smallest thing that carries snow by itself (CCP SnowEdges.MinWidth 40); the counter always does. */
export const MIN_W = 40, MIN_H = 24;
/** Falling snow per band on a phone, against CCP's per-megapixel counts (1 = CCP's own). Set by the bench, see BRIEF-2 notes. */
export const PHONE_BANDS = Object.freeze({ dust: 1, plane: 1, close: 1 });
export const DESK_BANDS = Object.freeze({ dust: 1, plane: 1, close: 1 });
/** The phone Shop sheet's z-index (ui/phone-shell.js: sheet 85, #shop 86); the canvas goes just over it. */
export const Z_PAGE = 64, Z_SHEET = 87;

export const TILE_SEL = '#goal > .row, #rows > .row, #more > .row, #ck-shopgrid > .row, #ck-ups > .row';
export const SHEET_TILE_SEL = '#ck-shopgrid > .row, #ck-ups > .row';
export const DOCK_SEL = '.dk:not(.min):not(.door) > .dk-b';
/** Where a press is never a knock: cards, the pause card, the Sticker Book, the controls and the tab bars. */
const NOT_A_KNOCK = '#cards, .backdrop, #pause, #sticker-book, #game-controls, #phone-tabs, #dock-strip, #ck-strip';
/** Hits that do not cover an edge: the page's own backgrounds. */
const BACKGROUND = '#l-back, #l-wash, #l-screens, #page, #stage, #shop';

/** The share of one full pile that `removed` (height summed over cells) is. Pure. */
export const knockShare = (l, removed) => Math.max(0, removed) / fullSum(l);

/** The detail of one knock event: the four fields of the contract, or null when no snow fell. Pure. */
export function knockDetail(amount, press, x, y) {
  if (!(amount > 0.0005)) return null;
  return { amount: Math.round(amount * 10000) / 10000, press: !!press, x: Math.round(x * 10) / 10, y: Math.round(y * 10) / 10 };
}

/** Free room above an edge: the gap to the nearest other edge box above that overlaps it sideways. Pure. */
export function roomAbove(box, others, cap = 64) {
  let room = cap;
  for (const o of others) {
    if (o === box || o.bottom > box.top + 2 || o.bottom < box.top - cap) continue;
    const ov = Math.min(o.right, box.right) - Math.max(o.left, box.left);
    if (ov < Math.min(o.right - o.left, box.right - box.left) * 0.3) continue;
    room = Math.min(room, box.top - o.bottom - 2);
  }
  return Math.max(0, room);
}

/** Which edges stay when there are more than `max`: the counter, then shop tiles, then the biggest things. Pure. */
export function pickEdges(cands, max) {
  const rank = (c) => (c.kind === 'counter' ? 0 : c.kind === 'tile' ? 1 : 2);
  return [...cands].sort((a, b) => rank(a) - rank(b) || (b.w * b.h) - (a.w * a.h)).slice(0, max);
}

/** The key a tile's snow is kept under (the same one the phone copies use, ui/phone-shop.js keyOf). '' = no stable key. */
export function snowKey(el) {
  const d = el?.dataset || {};
  return d.id || d.next || (el?.id === 'locked-tile' ? 'locked-tile' : '');
}

/** A 30-a-second gate over a 60 Hz (or faster) frame clock. Pure. */
export const frameDue = (t, last, fps = SNOW_FPS) => !last || t - last >= 1000 / fps - 2;

const CSS = `
/* lane SNOW2, Christmas update round 2 (ui/season-snow.js): the snow's one canvas, in season only */
#tc-snow { position: absolute; left: 0; top: 0; z-index: ${Z_PAGE}; pointer-events: none; opacity: 1; transition: opacity 1s ease-in-out; }
#tc-snow.tc-snow-sheet { z-index: ${Z_SHEET}; }
#tc-snow.tc-snow-off, #counter > .tc-score-snow.tc-snow-off { opacity: 0; }
:where(#counter) { position: relative; }
/* The phone ticker otherwise leaves 2px above the counter. Reserve space for snow and the upward heat bounce. */
html[data-phone-shell] body.phone-cockpit #stage[data-ticker] > #counter { margin-top: clamp(14px, 2.4vh, 18px) !important; }
html[data-phone-shell] body.phone-cockpit #stage[data-ticker] > #counter[data-score-heat] { margin-top: clamp(20px, 4vh, 32px) !important; }
/* The cap rides the same bounce, tilt and digit changes as the score. The extra .06em is the card rim. */
#counter > .tc-score-snow {
  position: absolute; z-index: 1; pointer-events: none; max-width: none; font-size: inherit; transition: opacity 1s ease-in-out;
  left: -${CAP_PAD}px; top: -${SCORE_TOP}px; width: calc(100% + ${2 * CAP_PAD}px); height: ${SCORE_HEIGHT}px;
}
#counter[data-score-heat] > .tc-score-snow {
  left: calc(-${CAP_PAD}px - .28em); top: calc(-${SCORE_TOP}px - .1em); width: calc(100% + ${2 * CAP_PAD}px + .56em);
}
`;

/**
 * Starts the snow. gentle(): the game's gentle visuals; frozen(): paused, suspended or stopped. Answers
 * { stop, scene, walk, running } (a dev door and the tests), or null without a document.
 */
export function mountSeasonSnow({ doc = globalThis.document, win = doc?.defaultView, gentle = () => false, frozen = () => false, rand = Math.random } = {}) {
  if (!doc?.body || doc.getElementById('tc-snow')) return null;
  const world = doc.getElementById('world') || doc.body;
  const style = doc.createElement('style');
  style.id = 'tc-snow-css';
  style.textContent = CSS;
  doc.head.appendChild(style);
  const canvas = doc.createElement('canvas');
  canvas.id = 'tc-snow';
  canvas.className = 'tc-snow-off';   // fades in (1 s) once the first frame is drawn
  canvas.setAttribute('aria-hidden', 'true');
  canvas.setAttribute('data-seat-free', '');   // ui/live-budget.js: its cost is gated here (and benched), never held mid-air
  world.insertBefore(canvas, doc.getElementById('l-fx') || null);
  const g = canvas.getContext('2d');
  const score = doc.createElement('canvas');
  score.className = 'tc-score-snow tc-snow-off';
  score.setAttribute('aria-hidden', 'true');
  score.setAttribute('data-seat-free', '');
  // Attach before the first style pass so even a prefilled calm pile gets the page's fade.
  doc.getElementById('counter')?.appendChild(score);
  const scorePen = score.getContext('2d');
  function fade(out) {
    canvas.classList.toggle('tc-snow-off', out);
    score.classList.toggle('tc-snow-off', out);
  }
  const atlas = buildAtlas(doc);
  const phone = PHONE_SHELL || LITE;
  const r = seeded(Math.floor(rand() * 2 ** 31) + 1);
  const scene = Sc.createScene({ rand: r, now: 0, bands: phone ? PHONE_BANDS : DESK_BANDS, caps: phone ? Sc.JUICE_CAPS_PHONE : Sc.JUICE_CAPS });
  const reducedQ = win.matchMedia?.('(prefers-reduced-motion: reduce)');
  const calm = () => !!(gentle() || reducedQ?.matches);
  const ending = () => doc.body.hasAttribute('data-tc-ending') || doc.body.hasAttribute('data-expo');
  const sheetOpen = () => doc.documentElement.getAttribute('data-phone-sheet') === 'shop';
  const clock = () => win.performance.now() / 1000;

  let stopped = false, raf = 0, last = 0, poll = 0, calmTimer = 0, calmSoonDue = false, burstUntil = 0, lastCalmAt = -1;
  let w = 0, h = 0, dpr = 1, capsA = 0, lastWalk = -10, walkSoonAt = Infinity, turn = null, sheet = false;
  const els = new Map();          // edge key -> element (the press target test and the drag test)
  const clipEls = new WeakMap();  // a tile box -> its scrolling box
  const scrollAt = new Map();     // a scrolling box -> its scrollTop at the last walk
  const ptr = { inside: false, x: 0, y: 0, cx: 0, cy: 0, seq: 0, sent: 0, acc: 0 };
  const drag = { el: null, x: 0, y: 0, moved: false };
  /* the counter moves with the stage between walks (its digits grow, the meters above it come and go): it is followed
     every frame through frameRect, the rect app.js already reads at the start of each frame (ui/perf.js), so following it
     costs no layout of its own */
  const follow = { el: null, heat: 0, radius: 0 };
  function followCounter() {
    const l = scene.byKey.get('counter');
    if (!l || !l.found || !follow.el?.isConnected) return;
    const r0 = frameRect(follow.el), fs = follow.heat;
    const raw = fs ? { left: r0.left - 0.28 * fs, top: r0.top - 0.04 * fs, width: r0.width + 0.56 * fs, height: r0.height + 0.08 * fs } : r0;
    const b = turn ? unturn(raw, turn) : raw;
    if (Math.abs(b.left - l.x0) > 0.5 || Math.abs(b.top - l.y) > 0.5 || Math.abs(b.left + b.width - l.x1) > 0.5) place(l, b.left, b.left + b.width, b.top, b.height, follow.radius, l.room);
  }

  function size() {
    const v = viewSize();
    const d = canvasDpr(2);
    if (v.w === w && v.h === h && d === dpr) return;
    w = v.w; h = v.h; dpr = d;
    canvas.width = Math.max(1, Math.round(w * dpr)); canvas.height = Math.max(1, Math.round(h * dpr));
    canvas.style.width = `${w}px`; canvas.style.height = `${h}px`;
    for (const l of scene.ledges) l.capVersion = -1;
  }

  /* ---- the edge registry (CCP SnowEdges.Find): found by a walk, dropped when the element leaves, hides or is covered ---- */
  function clipOf(el) {
    const box = el.parentElement;
    if (!box) return null;
    if (clipEls.has(box)) return clipEls.get(box);
    let a = box, found = null;
    for (let k = 0; a && a !== world && a !== doc.body && k < 8; k++, a = a.parentElement) {
      const cs = win.getComputedStyle(a);
      if (cs.overflowY !== 'visible' || cs.overflowX !== 'visible') { found = a; break; }
    }
    clipEls.set(box, found);
    return found;
  }
  function visible(el) {
    try { return el.checkVisibility ? el.checkVisibility({ opacityProperty: true, visibilityProperty: true }) : true; } catch { return true; }
  }
  /** The outermost face in a dock body: a visible background, border or picture, wide enough, not round. */
  function faceOf(body) {
    // Daily Daze uses a transparent rectangular image around a round cabinet.
    if (body.querySelector('.tc-prize-wheel')) return null;
    const q = [[body, 0]];
    for (let i = 0; i < q.length && i < 30; i++) {
      const [el, depth] = q[i];
      if (el.tagName === 'CANVAS') continue;
      const rr = el.getBoundingClientRect();
      if (rr.width >= MIN_W && rr.height >= MIN_H) {
        const cs = win.getComputedStyle(el);
        const bg = /rgba?\(([^)]+)\)/.exec(cs.backgroundColor);
        const parts = bg ? bg[1].split(',') : [];
        const bgA = bg ? (parts.length > 3 ? parseFloat(parts[3]) : 1) : 0;
        const bd = parseFloat(cs.borderTopWidth) >= 1 && cs.borderTopStyle !== 'none';
        const pic = el.tagName === 'IMG' || el.tagName === 'VIDEO';
        const face = pic || bgA >= 0.5 || (cs.backgroundImage && cs.backgroundImage !== 'none') || bd;
        if (face) {
          const rad = parseFloat(cs.borderTopLeftRadius) || 0, small = Math.min(rr.width, rr.height);
          const round = rad >= small * 0.45 && Math.abs(rr.width - rr.height) < Math.max(rr.width, rr.height) * 0.2;
          if (!round) return { el, raw: rr, radius: rad };
        }
      }
      if (depth < 4) for (const c of el.children) q.push([c, depth + 1]);
    }
    return null;
  }
  /* a picture a power-up pops over the page takes no clicks (styles.css [data-pop-picture]), so the hit test below never
     sees it: its box, read once a walk, covers the edges under it too */
  let pops = [];
  function coveredAt(el, x, y) {
    if (x < 0 || y < 0 || x > w || y > h) return false;
    for (const p of pops) if (x >= p.left && x <= p.right && y >= p.top && y <= p.bottom && !p.el.contains(el)) return true;
    const hit = doc.elementFromPoint?.(x, y);
    if (!hit || hit === canvas) return false;
    if (el.contains(hit) || hit.contains(el)) return false;
    return !hit.closest?.(BACKGROUND) && hit !== doc.body && hit !== doc.documentElement && hit !== world;
  }
  /* three points along the top edge, covered when two are: a small passing float over one point no longer hides a pile */
  function covered(el, raw) {
    const y = raw.top + Math.min(4, raw.height / 2);
    let n = 0;
    for (const f of [0.25, 0.5, 0.75]) if (coveredAt(el, raw.left + raw.width * f, y) && ++n >= 2) return true;
    return false;
  }

  function walk(now) {
    lastWalk = now; walkSoonAt = Infinity;
    sheet = sheetOpen();
    canvas.classList.toggle('tc-snow-sheet', sheet);
    turn = world.id === 'world' ? worldTurn(world) : null;
    pops = [];
    if (!sheet) for (const el of doc.querySelectorAll('[data-pop-picture]')) { const r = el.getBoundingClientRect(); if (r.width > 0 && r.height > 0) pops.push({ el, left: r.left, right: r.right, top: r.top, bottom: r.bottom }); }
    const cands = [];
    const add = (kind, key, el, raw, radius) => {
      if (!raw || raw.width < 20 || raw.bottom < 0 || raw.top > h || raw.right < 0 || raw.left > w) return;
      if (!visible(el)) return;
      const b = untiltRect(el, raw);
      cands.push({ kind, key, el, raw, b: { left: b.left, right: b.right, top: b.top, bottom: b.bottom, height: b.height }, w: b.width, h: b.height, radius });
    };
    if (!sheet) {
      const counter = doc.getElementById('counter');
      if (counter) {
        if (score.parentElement !== counter) counter.appendChild(score);
        const raw = counter.getBoundingClientRect();
        const cs = win.getComputedStyle(counter);
        let radius = parseFloat(cs.borderTopLeftRadius) || 0, box = raw;
        if (counter.hasAttribute('data-score-heat')) {
          // lane P's Score Heat card is #counter::after at inset -.04em -.28em, radius .2em: the snow sits on the card
          const fs = parseFloat(cs.fontSize) || 16;
          box = { left: raw.left - 0.28 * fs, right: raw.right + 0.28 * fs, top: raw.top - 0.04 * fs, bottom: raw.bottom + 0.04 * fs, width: raw.width + 0.56 * fs, height: raw.height + 0.08 * fs };
          radius = 0.2 * fs;
        }
        add('counter', 'counter', counter, box, radius);
        follow.el = counter; follow.heat = counter.hasAttribute('data-score-heat') ? (parseFloat(cs.fontSize) || 16) : 0; follow.radius = radius;
      }
    }
    for (const el of doc.querySelectorAll(sheet ? SHEET_TILE_SEL : TILE_SEL)) {
      const raw = el.getBoundingClientRect();
      if (raw.width < MIN_W || raw.height < MIN_H) continue;
      add('tile', `tile:${snowKey(el) || el.textContent.slice(0, 24)}`, el, raw, parseFloat(win.getComputedStyle(el).borderTopLeftRadius) || 0);
    }
    if (!sheet) {
      for (const body of doc.querySelectorAll(DOCK_SEL)) {
        const f = faceOf(body);
        if (f) add('dock', `dock:${body.parentElement?.getAttribute('aria-label') || ''}`, f.el, f.raw, f.radius);
      }
    }
    const keep = pickEdges(cands, phone ? PHONE_EDGES : DESK_EDGES);
    const boxes = cands.map((c) => c.b);
    Sc.beginWalk(scene);
    els.clear();
    scrollAt.clear();
    const seen = new Set();
    for (const c of keep) {
      if (seen.has(c.key)) continue;   // two copies of one tile (the phone strip and the sheet): the first wins
      seen.add(c.key);
      const box = c.kind === 'tile' ? clipOf(c.el) : null;
      let clip = null;
      if (box) {
        const cr = untiltRect(box, box.getBoundingClientRect());
        clip = { left: cr.left, top: cr.top, right: cr.right, bottom: cr.bottom };
        if (!scrollAt.has(box)) scrollAt.set(box, box.scrollTop);
      }
      const l = Sc.saw(scene, c.key, c.b, { clip, occluded: covered(c.el, c.raw), now, radius: c.radius, room: roomAbove(c.b, boxes) });
      l.clipEl = box;
      if (drag.moved && drag.el?.contains(c.el)) l.shown = false;   // a thing being dragged sheds no snow mid-air
      els.set(c.key, c.el);
    }
    Sc.endWalk(scene, now);
  }
  const walkSoon = (now = clock()) => { walkSoonAt = Math.min(walkSoonAt, Math.max(now + 0.1, lastWalk + LAYOUT_WALK)); calmSoon(); };

  /* ---- the clock ---- */
  const standingDown = () => stopped || doc.hidden || frozen() || ending();
  function startLoop() {
    if (stopped || raf || standingDown()) return;
    last = 0;
    raf = win.requestAnimationFrame(frame);
  }
  function stopLoop() { if (raf) win.cancelAnimationFrame(raf); raf = 0; }
  function wakeLater() {
    if (stopped || poll) return;
    poll = win.setTimeout(() => { poll = 0; resume(); }, 500);
  }
  function resume() {
    if (stopped) return;
    if (standingDown()) {
      if (ending()) fade(true);
      if (!doc.hidden) wakeLater();
      return;
    }
    fade(false);
    if (calm()) startCalm(); else { stopCalm(); startLoop(); }
  }

  function frame(tms) {
    raf = 0;
    if (stopped) return;
    if (standingDown()) {
      Sc.still(scene);
      if (ending()) fade(true);
      paint(clock());
      wakeLater();
      return;
    }
    if (calm() && clock() > burstUntil) { Sc.still(scene); paint(clock()); startCalm(); return; }
    raf = win.requestAnimationFrame(frame);
    if (!frameDue(tms, last)) return;
    const dt = last ? Math.min(0.1, (tms - last) / 1000) : 1 / SNOW_FPS;
    last = tms;
    const now = clock();
    size();
    if (sheet !== sheetOpen() || now - lastWalk >= WALK_EVERY || now >= walkSoonAt) walk(now);
    if (!sheet) followCounter();
    capsA = Math.min(1, capsA + dt / 0.6);
    const ploughed = Sc.step(scene, now, dt, w, h, { falling: !sheet, calm: false, capsA, ptr: ptr.inside ? ptr : null });
    if (ploughed) ptr.acc += knockShare(ploughed.l, ploughed.removed);
    if (ptr.acc > 0 && ptr.seq !== ptr.sent) {
      // the hover furrow: at most one event per pointer event, with what fell since the last one
      const d = knockDetail(ptr.acc, false, ptr.cx, ptr.cy);
      if (d) { ptr.sent = ptr.seq; ptr.acc = 0; send(d); }
    }
    paint(now);
  }
  function paint(now) {
    paintFrame(g, doc, atlas, scene, { scorePen, dpr, capsA, calm: calm(), now, w, h, blur: !phone, ink: sheet });
  }

  /* gentle visuals / reduced motion: no frame clock; the caps are stepped and drawn once every CALM_EVERY seconds */
  function calmStep() {
    calmTimer = 0; calmSoonDue = false;
    if (stopped) return;
    if (standingDown()) { wakeLater(); return; }
    if (!calm()) { startLoop(); return; }
    const now = clock();
    size();
    walk(now);
    capsA = 1;   // the canvas itself fades in and out (CSS opacity, 1 s); the caps are simply there
    /* the caps grow by the time that really passed since the last calm step, at most CALM_EVERY: a repaint brought
       sooner by a scroll or a layout hint steps only its own share, never a whole CALM_EVERY (the first step after a
       start steps CALM_EVERY) */
    const dt = lastCalmAt < 0 ? CALM_EVERY : Math.min(CALM_EVERY, Math.max(0, now - lastCalmAt));
    lastCalmAt = now;
    Sc.step(scene, now, dt, w, h, { falling: false, calm: true, capsA, ptr: null });
    Sc.still(scene);
    paint(now);
    calmTimer = win.setTimeout(calmStep, CALM_EVERY * 1000);
  }
  function startCalm() {
    stopLoop();
    if (!calmTimer) { lastCalmAt = -1; calmTimer = win.setTimeout(calmStep, 0); }
  }
  function stopCalm() { if (calmTimer) win.clearTimeout(calmTimer); calmTimer = 0; calmSoonDue = false; }
  /** Calm only: a scroll or a layout hint brings the waiting calm repaint to within CALM_SOON_MS, once per burst (the
   *  events after the first wait for that one repaint). Nothing new moves: it is the same calmStep, sooner. */
  function calmSoon() {
    if (stopped || !calmTimer || calmSoonDue || !calm()) return;
    win.clearTimeout(calmTimer);
    calmSoonDue = true;
    calmTimer = win.setTimeout(calmStep, CALM_SOON_MS);
  }
  /** A short burst of frames for a calm knock's fade (no clock otherwise). */
  function burst(now) {
    burstUntil = now + CALM_FADE + 0.05;
    const run = () => {
      if (stopped) return;
      const t = clock();
      paint(t);
      if (t < burstUntil) win.requestAnimationFrame(run);
    };
    win.requestAnimationFrame(run);
  }

  function send(detail) {
    try { win.dispatchEvent(new win.CustomEvent(SNOW_EVENT, { detail })); } catch { /* an old browser: no seam */ }
  }

  /* ---- input: passive, never handled, the page gets every press as before ---- */
  const toPage = (cx, cy) => {
    if (!turn) return { x: cx, y: cy };
    const p = unturn({ left: cx, top: cy, width: 0, height: 0 }, turn);
    return { x: p.left, y: p.top };
  };
  function dragStart() {
    drag.moved = true;
    for (const [k, el] of els) if (drag.el.contains(el)) { const l = scene.byKey.get(k); if (l) l.shown = false; }
  }
  function onMove(e) {
    if (drag.el && !drag.moved && Math.hypot(e.clientX - drag.x, e.clientY - drag.y) > 8) dragStart();
    if (e.pointerType && e.pointerType !== 'mouse' && e.pointerType !== 'pen') return;
    const p = toPage(e.clientX, e.clientY);
    ptr.inside = true; ptr.x = p.x; ptr.y = p.y; ptr.cx = e.clientX; ptr.cy = e.clientY; ptr.seq++;
  }
  function onOut(e) { if (!e.relatedTarget) ptr.inside = false; }
  function onDown(e) {
    const t = e.target;
    drag.el = t?.closest?.('.dk') || null; drag.x = e.clientX; drag.y = e.clientY; drag.moved = false;
    if (stopped || standingDown() || !scene.ledges.length) return;
    if (t?.closest?.(NOT_A_KNOCK) && !t.closest('#ck-shopgrid, #ck-ups')) return;
    const p = toPage(e.clientX, e.clientY);
    // A calm pile stretches with the digits between the four-second walks.
    if (!sheetOpen()) followCounter();
    const l = Sc.ledgeAt(scene, p.x, p.y);
    if (!l) return;
    const el = els.get(l.key);
    if (el && t && !el.contains(t) && !t.contains?.(el) && t.closest?.('.dk, .row, #counter')) return;   // another thing was pressed
    const now = clock();
    const isCalm = calm();
    if (isCalm && l.cap && l.capShow) {
      // calm: the knocked part only fades (the old picture over the new one), no puff, no chunks
      const old = doc.createElement('canvas'); old.width = l.cap.width; old.height = l.cap.height; old.getContext('2d').drawImage(l.cap, 0, 0);
      l.capOld = old; l.capOldTop = l.capTop; l.capOldH = l.capH; l.capOldLeft = l.capLeft; l.capSwapAt = now;
    }
    const removed = Sc.knockLedge(scene, l, 1, { calm: isCalm, now, cx: p.x, halfWidth: Sc.KNOCK_HALF_W });
    if (isCalm) { scene.puffs.length = 0; scene.motes.length = 0; }
    const d = knockDetail(knockShare(l, removed), true, e.clientX, e.clientY);
    if (d) send(d);
    if (isCalm) burst(now); else startLoop();
  }
  function onUp() {
    if (drag.moved) walkSoon();
    drag.el = null; drag.moved = false;
  }
  function onScroll(e) {
    const box = e.target;
    if (!scrollAt.has(box)) return;
    const was = scrollAt.get(box), at = box.scrollTop;   // one read, on a scroll only
    scrollAt.set(box, at);
    if (at !== was) Sc.shiftEdges(scene, (l) => l.clipEl === box, was - at);
    walkSoon();
  }
  const onVis = () => { if (doc.hidden) stopLoop(); else resume(); };
  const onResize = () => walkSoon();
  doc.addEventListener('pointermove', onMove, { capture: true, passive: true });
  doc.addEventListener('pointerout', onOut, { capture: true, passive: true });
  doc.addEventListener('pointerdown', onDown, { capture: true, passive: true });
  doc.addEventListener('pointerup', onUp, { capture: true, passive: true });
  doc.addEventListener('pointercancel', onUp, { capture: true, passive: true });
  doc.addEventListener('scroll', onScroll, { capture: true, passive: true });
  doc.addEventListener('visibilitychange', onVis);
  win.addEventListener('resize', onResize, { passive: true });
  /* the shop's tiles arriving, the phone sheet opening: the next walk comes within LAYOUT_WALK */
  const watch = win.MutationObserver ? new win.MutationObserver(() => walkSoon()) : null;
  if (watch) {
    for (const id of ['goal', 'rows', 'more']) { const el = doc.getElementById(id); if (el) watch.observe(el, { childList: true }); }
    watch.observe(doc.documentElement, { attributes: true, attributeFilter: ['data-phone-sheet'] });
  }

  size();
  const first = win.setTimeout(resume, 30);   // after one style pass, so the canvas's fade in runs

  const api = {
    stop() {
      stopped = true;
      win.clearTimeout(first);
      stopLoop(); stopCalm();
      if (poll) win.clearTimeout(poll);
      watch?.disconnect();
      doc.removeEventListener('pointermove', onMove, { capture: true });
      doc.removeEventListener('pointerout', onOut, { capture: true });
      doc.removeEventListener('pointerdown', onDown, { capture: true });
      doc.removeEventListener('pointerup', onUp, { capture: true });
      doc.removeEventListener('pointercancel', onUp, { capture: true });
      doc.removeEventListener('scroll', onScroll, { capture: true });
      doc.removeEventListener('visibilitychange', onVis);
      win.removeEventListener('resize', onResize);
      canvas.remove();
      score.remove();
      style.remove();
    },
    scene,
    walk: () => walk(clock()),
    get running() { return !!raf; },
  };
  /* dev door on local and preview addresses only (captures read the edges from it); the live site never has it */
  try { if (tuneHost(win.location?.hostname)) win.__tcSnow = api; } catch { /* no address */ }
  return api;
}

/* ---- the main menu's snow (lane TC-MENU, owner 2026-12-17: Christmas on the opening menu) ----
 * The same falling snow, falling only: no caps, no edges, no knocking, no pay, no input listeners. ui/season-menu.js mounts
 * it in the menu's own layer, over the paper and the spiral and under the stickers, the logo and the rows, with its own id
 * so it never meets the run's #tc-snow. The flakes carry a cool rim (season-snow-paint.js buildAtlas ink), or white snow
 * would vanish into the menu's cream paper. One 30 fps frame clock, stopped while the page is hidden. Calm (gentle visuals,
 * reduced motion): nothing falls, as in the run's calm stepping, and the canvas is faded out (1 s); it looks again every
 * CALM_EVERY s, so switching Gentle off in Options brings the snow back. */
export const MENU_SNOW_ID = 'tc-menu-snow';
/** The menu draws the same snow MENU_SNOW_SCALE times larger (the scene runs on a page that much smaller, drawn at that much
 *  more pixels a px, so it stays sharp), and denser by MENU_BANDS, or the fine powder is lost on the pale paper. The
 *  FALL_CEILING still holds on the smaller page. */
/* Owner 2026-12-17 ("make the menu snow stronger too"): about double what it was (scale 2, bands 2.5 / 2.5 / 1, close
 * flakes as the run draws them), with the flakes filled and shadowed in the menu's own sprite (season-snow-paint.js ink). */
export const MENU_SNOW_SCALE = 3;
/** A phone-wide menu (the menu's own 620 px line) keeps the same flakes and takes more of them: with the desktop bands a
 *  390 px page held only about 150, which read sparse. The fall reads its bands every step, so a turned phone follows. */
export const MENU_BANDS_PHONE = Object.freeze({ dust: 9, plane: 13, close: 6 });
export const MENU_SNOW_PHONE_W = 620;
export const menuSnowBands = (w) => (w <= MENU_SNOW_PHONE_W ? MENU_BANDS_PHONE : MENU_BANDS);
export const MENU_BANDS = Object.freeze({ dust: 5, plane: 7, close: 6 });
/** The menu's close, out-of-focus flakes drawn this much stronger than the run's (paintFrame near). */
export const MENU_NEAR = 3.5;
const MENU_CSS = `
/* lane TC-MENU (ui/season-snow.js mountMenuSnow): the main menu's falling snow, in season only */
#${MENU_SNOW_ID} { position: absolute; left: 0; top: 0; pointer-events: none; opacity: 1; transition: opacity 1s ease-in-out; }
#${MENU_SNOW_ID}.tc-snow-off { opacity: 0; }
`;

/** One step of the menu's snow: falling, no caps (so no landing, no edges), no pointer. Pure over the scene. */
export const stepMenuSnow = (scene, now, dt, w, h) => Sc.step(scene, now, dt, w, h, { falling: true, calm: false, capsA: 0, ptr: null });

/** Starts the menu's snow inside `host` (before `before`, at `z`). Answers { stop, scene, running, canvas }, or null without a
 *  document or host, or when the menu's snow is already up. */
export function mountMenuSnow({ doc = globalThis.document, win = doc?.defaultView, host = doc?.body, before = null, z = 1, gentle = () => false, rand = Math.random } = {}) {
  if (!doc?.body || !host || doc.getElementById(MENU_SNOW_ID)) return null;
  const style = doc.createElement('style');
  style.id = `${MENU_SNOW_ID}-css`;
  style.textContent = MENU_CSS;
  doc.head.appendChild(style);
  const canvas = doc.createElement('canvas');
  canvas.id = MENU_SNOW_ID;
  canvas.className = 'tc-snow-off';   // fades in (1 s) once the first frame is drawn
  canvas.setAttribute('aria-hidden', 'true');
  canvas.style.zIndex = String(z);
  host.insertBefore(canvas, before && before.parentNode === host ? before : null);
  const g = canvas.getContext('2d');
  const atlas = buildAtlas(doc, 1201, { ink: true });
  const scene = Sc.createScene({ rand: seeded(Math.floor(rand() * 2 ** 31) + 1), now: 0, bands: MENU_BANDS, caps: Sc.JUICE_CAPS_PHONE });
  const reducedQ = win.matchMedia?.('(prefers-reduced-motion: reduce)');
  const calm = () => !!(gentle() || reducedQ?.matches);
  const clock = () => win.performance.now() / 1000;
  let stopped = false, raf = 0, last = 0, wait = 0, w = 0, h = 0, dpr = 1;

  function size() {
    const v = viewSize(), d = canvasDpr(2);
    if (v.w === w && v.h === h && d === dpr) return;
    w = v.w; h = v.h; dpr = d;
    canvas.width = Math.max(1, Math.round(w * dpr)); canvas.height = Math.max(1, Math.round(h * dpr));
    canvas.style.width = `${w}px`; canvas.style.height = `${h}px`;
  }
  /* calm or hidden: nothing in flight, the canvas fades out; calm looks again later, a hidden page waits for its event */
  function rest() {
    Sc.still(scene);
    canvas.classList.add('tc-snow-off');
    if (!doc.hidden && !wait && !stopped) wait = win.setTimeout(() => { wait = 0; resume(); }, CALM_EVERY * 1000);
  }
  function resume() {
    if (stopped || raf) return;
    if (doc.hidden || calm()) { rest(); return; }
    last = 0;
    raf = win.requestAnimationFrame(frame);
  }
  function frame(tms) {
    raf = 0;
    if (stopped) return;
    if (doc.hidden || calm()) { rest(); return; }
    raf = win.requestAnimationFrame(frame);
    if (!frameDue(tms, last)) return;
    const dt = last ? Math.min(0.1, (tms - last) / 1000) : 1 / SNOW_FPS;
    last = tms;
    const now = clock();
    size();
    const k = MENU_SNOW_SCALE;
    scene.fall.bands = menuSnowBands(w);
    stepMenuSnow(scene, now, dt, w / k, h / k);
    paintFrame(g, doc, atlas, scene, { dpr: dpr * k, capsA: 0, calm: false, now, w: w / k, h: h / k, blur: false, near: MENU_NEAR });
    canvas.classList.remove('tc-snow-off');
  }
  const onVis = () => {
    if (!doc.hidden) { resume(); return; }
    if (raf) win.cancelAnimationFrame(raf);
    raf = 0;
  };
  doc.addEventListener('visibilitychange', onVis);
  size();
  resume();

  return {
    stop() {
      if (stopped) return;
      stopped = true;
      if (raf) win.cancelAnimationFrame(raf);
      raf = 0;
      if (wait) win.clearTimeout(wait);
      wait = 0;
      doc.removeEventListener('visibilitychange', onVis);
      canvas.remove();
      style.remove();
    },
    scene,
    canvas,
    get running() { return !!raf; },
  };
}
