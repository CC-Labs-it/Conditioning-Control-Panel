/* ui/loop-sweep.js - phone heat (2026-11-29): an endless loop on an element nobody can see still costs a style pass
 * and a composite every frame (a dock chip's shine under a minimised window, a ready pulse scrolled out of the shop,
 * twinkling SVG stars off the page; SVG children never run on the compositor). Every `every` ms this pauses each
 * running infinite animation, CSS or WAAPI, whose element draws nothing on screen, and plays again the ones it paused
 * once their element shows. A loop the game plays again by itself while it is still unseen (fx.js spiralCanvas keeps
 * its turn going every second) is left to the game from then on, and nothing is woken while the game holds itself.
 * Only on CAPS (ui/perf.js HEAT.cssSweepMs); a desktop never starts it. One forced layout a sweep, never per frame. */

import { viewSize } from './perf.js';

/** Pure: does a box this size and place draw anything inside a w x h viewport? */
export const boxSeen = (r, w, h) => !!r && r.width > 0 && r.height > 0 && r.right > 0 && r.bottom > 0 && r.left < w && r.top < h;

/** Pure: an animation this sweep may pause: it loops for ever. */
export const sweepable = (a) => !!a && a.effect?.getTiming?.().iterations === Infinity;

/** Round seven (the golden button "almost invisible most of the time (we see the shadow tho)"): a loop that drives its
 *  element's own opacity reads opacity 0 in its dark frames, so judging it by that opacity paused it there, and a
 *  line boil (four layers taking turns, ui/unlocks/basics/gold-fx.js) stuck with every layer dark. Such a loop is judged
 *  by its box only. Pure. */
export const drivesOpacity = (a) => { try { return (a?.effect?.getKeyframes?.() || []).some((k) => k.opacity != null); } catch { return false; } };
/** A thing marked data-seat-free (the golden button: a thing to catch now) is never swept, nor anything inside it. */
export const sweepFree = (el) => !!el?.closest?.('[data-seat-free]');

export function startLoopSweep({ doc, win = doc.defaultView, every = 1000, held = () => false }) {
  if (!(every > 0) || typeof doc?.getAnimations !== 'function') return null;
  const mine = new Set(), contested = new WeakSet();
  /* the viewport from ui/perf.js viewSize() (no layout read), or the given window's own numbers when it is not this page's */
  const view = () => (typeof window !== 'undefined' && win === window ? viewSize() : { w: win.innerWidth || 0, h: win.innerHeight || 0 });
  const seen = (el, a = null) => {
    if (!el?.isConnected) return false;
    const r = el.getBoundingClientRect();
    const { w, h } = view();
    if (!boxSeen(r, w, h)) return false;
    const s = win.getComputedStyle(el);
    return s.visibility !== 'hidden' && (s.opacity !== '0' || drivesOpacity(a));
  };
  /* Hectic-run round (2026-11-30, PLAN.md lane B point 3): every read first (play states, boxes, computed styles), then
   * the plays and pauses. A play or a pause dirties style, and the next play state or box read after it paid for a
   * fresh style pass: the sweep used to pay one per loop it touched, now one per sweep at most. */
  function sweep() {
    if (doc.hidden || held()) return;
    const wake = [], rest = [];
    for (const a of [...mine]) {
      if (a.playState !== 'paused') { mine.delete(a); if (a.playState === 'running') contested.add(a); continue; }   // the game moved it on: its own from now
      const el = a.effect?.target;
      if (!el?.isConnected) { mine.delete(a); continue; }
      if (seen(el, a)) wake.push(a);
    }
    for (const a of doc.getAnimations()) {
      if (a.playState !== 'running' || mine.has(a) || contested.has(a) || !sweepable(a) || sweepFree(a.effect?.target)) continue;
      if (!seen(a.effect?.target, a)) rest.push(a);
    }
    for (const a of wake) { mine.delete(a); a.play(); }
    for (const a of rest) { a.pause(); mine.add(a); }
  }
  const id = win.setInterval(sweep, every);
  return { sweep, stop() { win.clearInterval(id); for (const a of mine) { if (a.playState === 'paused') a.play(); } mine.clear(); }, get paused() { return mine.size; } };
}
