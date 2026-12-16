/* ui/season-antler.js - the antler llama (lane X, the small Christmas update, owner go 2026-12-16).
 *
 * Now and then one of the game's llamas runs across the page wearing antlers, and a tap on it pays Fuzz. A surprise: no
 * note, post or changelog line names it, and the element carries no words (aria-hidden and out of the tab order, like
 * the shop llama in ui/llama-drops.js).
 *
 *   when   about once every 4 to 6 minutes of active play (a minute counts only while the player pressed something in
 *          the last CONFIG.GOLD_PRESENT_S, the Golden Button's own rule), never while a Golden Button is up, a card is
 *          open, the phone's sheet is up, the Sticker Book is open or an ending runs. If one of those comes up while it
 *          runs, it hurries out without paying and comes back about a minute later.
 *   pay    what a Mystery Box pays at that moment (ui/unlocks/basics/side.js boxes: twelve seconds of the better of
 *          per-second and two taps, times the prize boosts, with the phone pace ctx.pay gives a box), through the same
 *          engine.pay call a box makes (source and owner 'boxes'), once per crossing.
 *   look   the pen's own drawing (ui/llama-pen.js llamaSvg) with antlers in the same hand: brown ink first, a tan fill on
 *          top. It runs with a small hop under 3 Hz, fades in at one edge and out at the other. Gentle visuals or reduced
 *          motion: it never moves, it fades in where it stands, waits, and fades out (fades of 400 ms and more).
 *   count  every tap adds one to the lifetime counter `antler` (sim/stickers.js noteLife through ctx.stickers.note), which
 *          the Christmas sticker reads (data/content/stickers.js x_antler, three taps). The Achievements row writes the
 *          sticker into the book, as it does every lifetime sticker.
 *
 * It never draws from ctx.rng (Math.random only, so every prize roll, harness and Journey pin sees the same numbers),
 * never joins the herd, never counts as a found llama and never touches the pen. It lives in its own engine scope, so it
 * runs on the game clock, stops on pause, panic and a hidden page, and goes with everything else at an ending. Mounted
 * from main.js, and only in season: off season this file is never fetched. */

import { llamaSvg } from './llama-pen.js';
import { makeContext } from './context.js';
import { burst, sfx } from './unlocks/basics/fx.js';
import { prizeMult } from './unlocks/prestige/boosts.js';
import { popupPace, popupPay, toyPaceFor, toyPay } from './cockpit-rules.js';
import { PHONE_SHELL } from './perf.js';
import { CONFIG } from '../data/config.js';
import { isChristmas } from '../sim/season.js';

export const ANTLER_SCOPE = 'season_antler';
/** Active play between two crossings, in ms: a pick in this range each time. */
export const ANTLER_GAP_MS = Object.freeze([4 * 60000, 6 * 60000]);
/** After a crossing cut short by a Golden Button, a card or a sheet: back after about this much active play. */
export const ANTLER_RETRY_MS = 60000;
/** Crossing time in ms for a page this wide: about 150 px a second, between 5 and 10 seconds. */
export const crossMs = (w) => Math.round(Math.min(10000, Math.max(5000, (Number(w) || 0) / 150 * 1000)));
/** Gentle visuals: it stands this long between its fades. */
export const STAND_MS = 7000;
export const FADE_MS = 400;
/** The hop while it runs, in Hz (under the 3 Hz rule) and px. */
export const HOP_HZ = 1.6, HOP_PX = 3;
export const nextGap = (r) => ANTLER_GAP_MS[0] + Math.min(1, Math.max(0, Number(r) || 0)) * (ANTLER_GAP_MS[1] - ANTLER_GAP_MS[0]);

/** What a Mystery Box pays right now: side.js `worth(ctx, 12) * prizeMult(ctx.prestige)`, then the phone pace ctx.pay
 *  gives the row `boxes` (ui/context.js pay). rates = ctx.rates(). */
export function boxPay(rates, prestige, phone = PHONE_SHELL) {
  const r = rates || {};
  const base = Math.max(Number(r.fps) || 0, (Number(r.click) || 0) * 2, 2) * 12 * prizeMult(prestige);
  return popupPay(toyPay(base, 'boxes', toyPaceFor('boxes', phone)), popupPace('boxes', phone));
}

/* ---- the drawing: the pen's llama, antlers added in the same hand (ink outline, then the fill on top) ---- */
const ANTLER_INK = '#6b4a2b', ANTLER_FAR = '#c49a6c', ANTLER_NEAR = '#ddb88c';
const FAR = 'M16.9 5.2C16.4 2.6 15.2 .6 13.4 -1.8M15.9 2Q14.6 1.9 13.6 2.8M14.6 0Q14.8 -2 14.2 -3.6';
const NEAR = 'M19.6 4.9C20 2.4 21.2 .2 23 -2.2M20.4 2.2Q21.8 2 22.8 2.8M21.6 0Q21.4 -2.2 22.2 -4';
const horn = (d, fill) => `<path d="${d}" fill="none" stroke="${ANTLER_INK}" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"/>`
  + `<path d="${d}" fill="none" stroke="${fill}" stroke-width=".75" stroke-linecap="round" stroke-linejoin="round"/>`;
export const ANTLERS = `<g class="lp-antlers">${horn(FAR, ANTLER_FAR)}${horn(NEAR, ANTLER_NEAR)}</g>`;
/** The pen's llama with antlers, in a box tall enough for them (the head group draws them first, behind the ears). */
export function antlerLlamaSvg() {
  return llamaSvg()
    .replace('viewBox="0 0 26 28" width="20" height="22"', 'viewBox="0 -5 26 33" width="26" height="33"')
    .replace('<g class="lp-head">', `<g class="lp-head">${ANTLERS}`);
}

/** Something the llama must never cross with or run under: a Golden Button, a card, the phone sheet, the Sticker Book,
 *  an ending. Attribute and class reads only, no layout. */
export function antlerBlocked(doc) {
  if (!doc) return true;
  const html = doc.documentElement, body = doc.body;
  return !!(body?.hasAttribute('data-card-open') || body?.hasAttribute('data-tc-ending') || html?.hasAttribute('data-phone-sheet')
    || html?.hasAttribute('data-ck-open')   // a toy opened on the phone glass, under its dim
    || doc.querySelector('.fz-gold, #sticker-book:not([hidden])'));
}

const CSS = `
.tc-antler { position: absolute; left: 0; top: 0; width: 58px; height: 74px; padding: 0; margin: 0; border: 0; background: none;
  pointer-events: auto; touch-action: manipulation; cursor: pointer; -webkit-tap-highlight-color: transparent; opacity: 0; will-change: transform, opacity; }
.tc-antler svg { display: block; width: 100%; height: 100%; pointer-events: none; overflow: visible; }
.tc-antler .lp-drop { display: none; }
html[data-phone-shell] .tc-antler { width: 48px; height: 61px; }
`;

/** Mounts the antler llama in its own engine scope. Answers the scope's ctx, or null off season (nothing is made). */
export function mountAntler({ engine, on = isChristmas(), random = Math.random } = {}) {
  if (!on || !engine || engine.scopes.has(ANTLER_SCOPE) || engine.stopped) return null;
  const item = Object.freeze({ id: ANTLER_SCOPE, name: 'Antler llama', group: 'season', lane: 'season', kind: 'season', req: [], cost: 0 });
  const scope = { item, ctx: null, ret: null, els: new Set(), timers: new Set(), frames: new Set(), anims: new Set(), mods: [], subs: new Set(), loops: new Set(), cleanups: new Set(), errors: 0, dead: false, restored: true };
  engine.scopes.set(ANTLER_SCOPE, scope);
  const ctx = makeContext(engine, scope);
  scope.ctx = ctx;
  try { scope.ret = run(ctx, engine, random) || {}; } catch (e) { console.error('antler llama:', e); engine.unmount(ANTLER_SCOPE); return null; }
  return ctx;
}

function run(ctx, engine, random) {
  const doc = engine.ui.doc;
  ctx.css(CSS);
  let lastPress = -Infinity, active = 0, due = nextGap(random()), walker = null;
  const present = () => { lastPress = engine.now; };
  doc.addEventListener('pointerdown', present, true);
  doc.addEventListener('keydown', present, true);
  ctx.cleanup(() => { doc.removeEventListener('pointerdown', present, true); doc.removeEventListener('keydown', present, true); });

  ctx.every(1000, () => {
    if (walker) { if (antlerBlocked(doc)) walker.leave(false); return; }
    if (engine.now - lastPress < CONFIG.GOLD_PRESENT_S * 1000) active += 1000;
    if (active < due || antlerBlocked(doc)) return;   // a busy moment: ask again next second
    walker = launch();
  });

  function launch() {
    const { w, h } = ctx.bounds();
    const still = ctx.gentle || ctx.reduced;
    const el = ctx.el('button', '', null, 'over');
    el.type = 'button';
    el.className = 'tc-antler';
    el.setAttribute('aria-hidden', 'true');
    el.tabIndex = -1;
    el.innerHTML = antlerLlamaSvg();
    const size = el.offsetWidth || 58;   // one read, at launch
    const dir = random() < 0.5 ? 1 : -1;
    const y = Math.round(h * (0.28 + random() * 0.4));
    const x0 = still ? Math.round(w * 0.15 + random() * Math.max(0, w * 0.7 - size)) : dir > 0 ? -size : w;
    const x1 = still ? x0 : dir > 0 ? w : -size;
    const total = still ? STAND_MS + 2 * FADE_MS * 1.5 : crossMs(w);
    let t = 0, pace = 1, paid = false, out = null;
    const flip = dir < 0 ? ' scaleX(-1)' : '';
    const draw = () => {
      const k = Math.min(1, t / total);
      const x = x0 + (x1 - x0) * k;
      const hop = still ? 0 : -Math.abs(Math.sin(t / 1000 * Math.PI * HOP_HZ)) * HOP_PX;
      const fade = still ? FADE_MS * 1.5 : FADE_MS;
      let a = Math.min(1, t / fade, (total - t) / fade);
      if (out) a = Math.min(a, Math.max(0, 1 - (t - out.at) / out.ms));
      el.style.opacity = String(Math.max(0, a));
      el.style.transform = `translate(${Math.round(x)}px,${Math.round(y + hop)}px)${flip}`;
    };
    const done = () => {
      stopFrame();
      el.remove();
      walker = null;
      active = 0;
      due = paid || !out?.cut ? nextGap(random()) : ANTLER_RETRY_MS;
    };
    const stopFrame = ctx.frame((dt) => {
      t += dt * 1000 * pace;
      draw();
      if (t >= total || (out && t - out.at >= out.ms)) done();
    });
    draw();
    /** Leave now: a cut (something came up) fades out where it is; after a tap it runs off faster. */
    const leave = (afterTap) => {
      if (out) return;
      out = { at: t, ms: afterTap ? Math.max(FADE_MS, 900) : Math.max(300, FADE_MS), cut: !afterTap };
      if (afterTap && !still) pace = 2.4;
    };
    el.addEventListener('pointerdown', (e) => {
      e.preventDefault();
      if (paid || out || ctx.paused) return;
      paid = true;
      const r = el.getBoundingClientRect(), at = { x: r.left + r.width / 2, y: r.top + r.height / 2 };
      engine.pay(boxPay(ctx.rates(), ctx.prestige), 'boxes', at, 'boxes');   // the box's own pay call
      burst(ctx, at.x, at.y, { color: ANTLER_NEAR, n: 14, reach: 70 });
      sfx(ctx, 'sfx/chain_pop.mp3', 0.6);   // the box's own sound, only with Click Sound bought
      ctx.stickers.note('antler');
      if (!still) ctx.anim(el.firstElementChild, [{ transform: 'none' }, { transform: 'translateY(-10px)', offset: 0.45 }, { transform: 'none' }], { duration: 420, easing: 'ease-out' });
      leave(true);
    });
    return { leave, el };
  }

  /* Dev door (window.fuzz exists only where the debug door is on): run one across now. */
  const view = doc.defaultView;
  if (view?.fuzz) {
    view.fuzz.antler = { launch: () => { if (!walker && !antlerBlocked(doc)) walker = launch(); return !!walker; } };
    ctx.cleanup(() => { if (view.fuzz) delete view.fuzz.antler; });
  }
  return {};
}
