/* ui/loop-sweep.js - phone heat (2026-11-29): an endless loop on an element nobody can see still costs a style pass
 * and a composite every frame (a dock chip's shine under a minimised window, a ready pulse scrolled out of the shop,
 * twinkling SVG stars off the page; SVG children never run on the compositor). Every `every` ms this pauses each
 * running infinite animation, CSS or WAAPI, whose element draws nothing on screen, and plays again the ones it paused
 * once their element shows. A loop the game plays again by itself while it is still unseen (fx.js spiralCanvas keeps
 * its turn going every second) is left to the game from then on, and nothing is woken while the game holds itself.
 * Only on CAPS (ui/perf.js HEAT.cssSweepMs); a desktop never starts it. One forced layout a sweep, never per frame. */

/** Pure: does a box this size and place draw anything inside a w x h viewport? */
export const boxSeen = (r, w, h) => !!r && r.width > 0 && r.height > 0 && r.right > 0 && r.bottom > 0 && r.left < w && r.top < h;

/** Pure: an animation this sweep may pause: it loops for ever. */
export const sweepable = (a) => !!a && a.effect?.getTiming?.().iterations === Infinity;

export function startLoopSweep({ doc, win = doc.defaultView, every = 1000, held = () => false }) {
  if (!(every > 0) || typeof doc?.getAnimations !== 'function') return null;
  const mine = new Set(), contested = new WeakSet();
  const seen = (el) => {
    if (!el?.isConnected) return false;
    const r = el.getBoundingClientRect();
    if (!boxSeen(r, win.innerWidth, win.innerHeight)) return false;
    const s = win.getComputedStyle(el);
    return s.visibility !== 'hidden' && s.opacity !== '0';
  };
  function sweep() {
    if (doc.hidden || held()) return;
    for (const a of [...mine]) {
      if (a.playState !== 'paused') { mine.delete(a); if (a.playState === 'running') contested.add(a); continue; }   // the game moved it on: its own from now
      const el = a.effect?.target;
      if (!el?.isConnected) { mine.delete(a); continue; }
      if (seen(el)) { mine.delete(a); a.play(); }
    }
    for (const a of doc.getAnimations()) {
      if (a.playState !== 'running' || mine.has(a) || contested.has(a) || !sweepable(a)) continue;
      if (!seen(a.effect?.target)) { a.pause(); mine.add(a); }
    }
  }
  const id = win.setInterval(sweep, every);
  return { sweep, stop() { win.clearInterval(id); for (const a of mine) { if (a.playState === 'paused') a.play(); } mine.clear(); }, get paused() { return mine.size; } };
}
