/* ui/juice.js - the press and spawn feel (owner 2026-11-30, phone beta: "pressing the bubble button is quite bad, its like
 * a 2 frame animation ... some elasticity and tweening is needed - same when we unlock something").
 *
 * One spring language for the whole page:
 *  - a PRESS is a damped spring on a depth p (0 = at rest, 1 = pressed). The finger going down drives p to 1 on a stiff,
 *    critically damped spring (squash in about 70 ms); the finger lifting lets it go on a soft one that overshoots past
 *    rest (the stretch) and settles in about 350 ms. Every new press or lift starts from where the spring IS at that
 *    moment, worked out from the maths, never from rest and never queued, so a fast burst blends into one wobble.
 *  - a SPAWN is the same spring from 0 to 1 mapped to scale .6 -> 1 with a fade: a thing with a place pops into it;
 *    a full-screen backdrop only fades. An OUT is a short shrink and fade.
 *
 * Cost: every motion here is one finite Web Animation on `scale`, `translate` or `opacity` (the individual transform
 * properties, so they compose with whatever `transform` the element already wears). Keyframes are sampled once per
 * press from the closed form; nothing runs per frame on the main thread and nothing reads layout.
 *
 * Gentle Visuals and reduced motion (body.gentle covers both): no spring, no overshoot, no ring, no scale. A press dims
 * a little and comes back; a spawn fades in over at least 300 ms. Pinned by tests/juice.test.mjs. */

/** Spring settings. omega in rad/s, zeta the damping ratio (1 = no overshoot). */
import { isLighter, isShmPaced } from './perf.js';

export const PRESS_DOWN = Object.freeze({ omega: 56, zeta: 1 });
export const PRESS_UP = Object.freeze({ omega: 24, zeta: 0.4 });
export const SPAWN_SPRING = Object.freeze({ omega: 17, zeta: 0.5 });
/** Gentle: the dim a press makes and how long a fade takes (never under the 300 ms rise floor for a spawn). */
export const GENTLE_DIM = 0.82;
export const GENTLE_PRESS_MS = 140;
export const GENTLE_SPAWN_MS = 320;
const STEP_S = 1 / 60;
const EPS = 0.008;

/** Where a spring is at time t (seconds since it started): { x, v }. s = { from, v0, to, omega, zeta }. */
export function springAt(s, t) {
  const w = s.omega, z = Math.min(1, Math.max(0.01, s.zeta)), A = s.from - s.to, v0 = s.v0 || 0;
  if (!(t > 0)) return { x: s.from, v: v0 };
  if (z >= 1) {
    const B = v0 + w * A, e = Math.exp(-w * t);
    return { x: s.to + (A + B * t) * e, v: e * (B - w * (A + B * t)) };
  }
  const wd = w * Math.sqrt(1 - z * z), B = (v0 + z * w * A) / wd, e = Math.exp(-z * w * t), c = Math.cos(wd * t), sn = Math.sin(wd * t);
  return { x: s.to + e * (A * c + B * sn), v: e * ((B * wd - z * w * A) * c - (A * wd + z * w * B) * sn) };
}

/** Seconds until the spring is still (within EPS of its target and nearly stopped), capped at max. */
export function settleTime(s, max = 1.2) {
  for (let t = STEP_S; t < max; t += STEP_S) {
    const { x, v } = springAt(s, t);
    if (Math.abs(x - s.to) < EPS && Math.abs(v) < EPS * s.omega) return t;
  }
  return max;
}

/** The spring sampled at 60 per second from 0 to its settle, the last sample exactly on target. */
export function springSamples(s, max = 1.2) {
  const end = settleTime(s, max), out = [];
  for (let t = 0; t < end; t += STEP_S) out.push(springAt(s, t).x);
  out.push(s.to);
  return { xs: out, ms: Math.round(end * 1000) };
}

/** A press depth p as a look. amount: { sx, sy, ty } per unit of depth (sx widens, sy squashes, ty drops in px). */
export const MAIN_PRESS = Object.freeze({ sx: 0.05, sy: 0.1, ty: 2 });
export const SMALL_PRESS = Object.freeze({ sx: 0.045, sy: 0.045, ty: 0 });
const r4 = (n) => Math.round(n * 10000) / 10000;
export function pressLook(p, amount = MAIN_PRESS) {
  const f = { scale: `${r4(1 + amount.sx * p)} ${r4(1 - amount.sy * p)}` };
  if (amount.ty) f.translate = `0px ${r4(amount.ty * p)}px`;
  return f;
}
/** Gentle: depth (clamped to 0..1, so nothing bounces) is a dim, nothing else. */
export const gentleLook = (p) => ({ opacity: r4(1 - (1 - GENTLE_DIM) * Math.min(1, Math.max(0, p))) });

/** Keyframes for one leg of a press, from the spring state to `to` (1 down, 0 up). */
export function pressFrames({ from = 0, v0 = 0, to, gentle = false, amount = MAIN_PRESS }) {
  if (gentle) {
    const a = gentleLook(from), b = gentleLook(to);
    return { frames: [a, b], ms: GENTLE_PRESS_MS, easing: 'ease-out' };
  }
  const spring = { from, v0, to, ...(to > from ? PRESS_DOWN : PRESS_UP) };
  const { xs, ms } = springSamples(spring);
  return { frames: xs.map((x) => pressLook(x, amount)), ms, easing: 'linear', spring };
}

/** A spawn's keyframes. kind 'pop' (a thing with a place), 'fade' (a backdrop), 'rise' (a row: a short lift and fade). */
export function spawnFrames(kind = 'pop', { gentle = false } = {}) {
  if (gentle) return { frames: [{ opacity: 0 }, { opacity: 1 }], ms: GENTLE_SPAWN_MS, easing: 'ease-out' };
  if (kind === 'fade') return { frames: [{ opacity: 0 }, { opacity: 1 }], ms: 520, easing: 'cubic-bezier(.25,.6,.35,1)' };
  const { xs, ms } = springSamples({ from: 0, v0: 0, to: 1, ...SPAWN_SPRING });
  const n = xs.length - 1;
  if (kind === 'rise') return { frames: xs.map((x, i) => ({ translate: `0px ${r4((1 - x) * 14)}px`, opacity: r4(Math.min(1, (i / n) * 3)) })), ms, easing: 'linear' };
  return { frames: xs.map((x, i) => ({ scale: String(r4(0.6 + 0.4 * x)), opacity: r4(Math.min(1, (i / n) * 3)) })), ms, easing: 'linear' };
}
/** An OUT: a short shrink and fade (gentle: a fade). */
export function outFrames({ gentle = false } = {}) {
  if (gentle) return { frames: [{ opacity: 1 }, { opacity: 0 }], ms: 220, easing: 'ease-in' };
  return { frames: [{ scale: '1', opacity: 1 }, { scale: '1.06', opacity: 1, offset: 0.25 }, { scale: '.55', opacity: 0 }], ms: 240, easing: 'cubic-bezier(.5,0,.75,.4)' };
}

/** Old engines without the individual transform properties get the same look as one `transform`. */
let individualSeen = null;
const individual = () => individualSeen ?? (individualSeen = (() => { try { return !!globalThis.CSS?.supports?.('scale', '1'); } catch { return false; } })());
function toTransform(f) {
  if (individual() || !(f.scale || f.translate)) return f;
  const { scale, translate, ...rest } = f;
  const [sx, sy = sx] = String(scale || '1').split(' ');
  const [tx = '0px', ty = '0px'] = String(translate || '').split(' ');
  return { ...rest, transform: `translate(${tx},${ty}) scale(${sx},${sy})` };
}
const play = (el, { frames, ms, easing }, opts = {}) => {
  if (typeof el?.animate !== 'function' || isLighter() || isShmPaced()) return null;
  try { return el.animate(frames.map(toTransform), { duration: ms, easing, iterations: 1, ...opts }); } catch { return null; }
};

/** A spring press on one element. gentle() is read at every press. Returns { down(), up(), depth() }. */
export function createPress(el, { gentle = () => false, amount = MAIN_PRESS, now = () => globalThis.performance?.now?.() ?? Date.now() } = {}) {
  let anim = null, leg = null, at = 0;   // leg: the spring now playing, started at `at` (ms)
  function state() {
    if (!leg?.spring) return { x: leg ? leg.to : 0, v: 0 };
    return springAt(leg.spring, (now() - at) / 1000);
  }
  function go(to) {
    const g = !!gentle();
    const { x, v } = g ? { x: leg && leg.to != null ? leg.to : 0, v: 0 } : state();
    const spec = pressFrames({ from: x, v0: v, to, gentle: g, amount });
    const old = anim;
    anim = play(el, spec, { fill: 'forwards' });
    old?.cancel?.();   // after the new one starts, so no frame shows the element at rest between them
    leg = { to, spring: spec.spring || null };
    at = now();
    const mine = anim;
    if (to === 0 && mine) mine.onfinish = () => { if (anim === mine) { mine.cancel(); anim = null; } };   // at rest: leave nothing filled
  }
  return { down: () => go(1), up: () => go(0), depth: () => state().x, cancel: () => { anim?.cancel?.(); anim = null; leg = null; } };
}

/** A soft ring from the touch point, on a fixed layer above the page. Pooled; costs one animation per press. */
export function createRings(doc, { size = 132, pool = 4 } = {}) {
  let layer = null, i = 0;
  const rings = [];
  function ensure() {
    if (layer?.isConnected) return true;
    if (!doc?.body) return false;
    layer = doc.createElement('div');
    layer.id = 'juice-rings';
    layer.setAttribute('aria-hidden', 'true');
    layer.style.cssText = 'position:fixed;left:0;top:0;width:0;height:0;overflow:visible;pointer-events:none;z-index:70;';
    rings.length = 0;
    for (let k = 0; k < pool; k++) {
      const r = doc.createElement('div');
      r.style.cssText = `position:absolute;left:0;top:0;width:${size}px;height:${size}px;border-radius:50%;box-sizing:border-box;border:3px solid var(--accent, #ff7ab8);opacity:0;pointer-events:none;`;
      layer.appendChild(r);
      rings.push({ el: r, anim: null });
    }
    doc.body.appendChild(layer);
    return true;
  }
  return {
    at(x, y, k = 1) {
      if (!Number.isFinite(x) || !Number.isFinite(y) || !ensure()) return;
      const r = rings[i++ % rings.length];
      r.anim?.cancel?.();
      const t = `${Math.round(x - size / 2)}px ${Math.round(y - size / 2)}px`;
      r.anim = play(r.el, { frames: [{ translate: t, scale: String(0.22 * k), opacity: 0.5 }, { translate: t, scale: String(k), opacity: 0 }], ms: 440, easing: 'cubic-bezier(.15,.7,.3,1)' });
    },
  };
}

/** The IN for something that just arrived. kind: 'pop' | 'fade' | 'rise'. */
export function spawnIn(el, kind = 'pop', { gentle = false, delay = 0 } = {}) {
  if (!el || el.nodeType !== 1) return null;
  return play(el, spawnFrames(kind, { gentle }), { delay, fill: delay ? 'backwards' : 'none' });
}
/** The OUT: plays, then calls done (also when no animation can play). */
export function spawnOut(el, { gentle = false, done = null } = {}) {
  const a = play(el, outFrames({ gentle }), { fill: 'forwards' });
  if (!a) { done?.(); return null; }
  let called = false;
  const fin = () => { if (!called) { called = true; done?.(); } };
  a.onfinish = fin; a.oncancel = fin;
  return a;
}

/** Which IN a freshly mounted unlock element gets, from its own inline style (no layout read): a full-screen layer
 *  fades, anything placed pops, and something already transformed (placed by its transform) fades so the scale never
 *  pulls it off its spot. Tags that draw nothing get none. */
const SILENT = new Set(['STYLE', 'SCRIPT', 'LINK', 'AUDIO', 'TEMPLATE', 'META']);
export function spawnKindFor(tagName, cssText = '') {
  if (SILENT.has(String(tagName || '').toUpperCase())) return null;
  const css = String(cssText || '').replace(/\s+/g, '').toLowerCase();
  if (/(^|;)inset:0(px)?(;|$)/.test(css) || (/width:100(%|vw)/.test(css) && /height:100(%|vh)/.test(css))) return 'fade';
  if (/(^|;)transform:(?!none)/.test(css) || /(^|;)(scale|translate):/.test(css)) return 'fade';
  return 'pop';
}

/** Elements that get the small press by delegation (one listener on the document). */
export const SMALL_PRESS_SEL = [
  '#shop .row', '#shop button', '.ck-tag', '#ck-shop', '#ck-tidy', '.ck-x', '#ck-pills > *', '#game-controls button',
  '#pause', '#wake', '#resume', '.dk-chip', '.card button', '.ps-tab', '[data-ck-grip]',
].join(',');

/** Wires the small press on every matching element. Returns an off(). */
export function wireSmallPresses(doc, { gentle = () => false, sel = SMALL_PRESS_SEL, skip = '#btn, #btn *' } = {}) {
  const presses = new WeakMap();
  const held = new Set();
  const down = (ev) => {
    if (ev.button > 0) return;
    const t = ev.target?.closest?.(sel);
    if (!t || t.matches?.(skip) || t.disabled) return;
    let p = presses.get(t);
    if (!p) { p = createPress(t, { gentle, amount: SMALL_PRESS }); presses.set(t, p); }
    p.down();
    held.add(p);
  };
  const up = () => { for (const p of held) p.up(); held.clear(); };
  doc.addEventListener('pointerdown', down, { capture: true, passive: true });
  for (const type of ['pointerup', 'pointercancel']) doc.addEventListener(type, up, { capture: true, passive: true });
  return () => {
    doc.removeEventListener('pointerdown', down, { capture: true });
    for (const type of ['pointerup', 'pointercancel']) doc.removeEventListener(type, up, { capture: true });
  };
}

/** CSS that hands the main button's pressed movement to the spring: the old `.down` transforms (scale .95 at 70 ms, the
 *  bubble's 1.06/.91 snap) go, the non-moving parts of the pressed look (border, shadow, the bubble's dim) stay and ease. */
export const PRESS_CSS = `
html[data-press-spring] #btn { transition: none; }
html[data-press-spring] #btn.down, html[data-press-spring] #btn.down .fz-bubble { transform: none !important; }
html[data-press-spring] #btn .fz-bubble { transition: opacity .2s ease-out; }
html[data-press-spring] #btn.down .fz-bubble { opacity: .8; transition-duration: .06s; }
`;
