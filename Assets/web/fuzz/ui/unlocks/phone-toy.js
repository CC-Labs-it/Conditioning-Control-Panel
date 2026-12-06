/* ui/unlocks/phone-toy.js - the toys' side of the phone cockpit (handoff-1129/tc-phone-cockpit/BRIEF.md, "Fixed contract").
 *
 * A toy passes a `phone` descriptor in its ctx.dock({...}) call; the dock (lane A) reads it and sets `body.phone-cockpit`,
 * `data-phone-kind` and `data-phone-state` on the object's root. Everything here only reads those hooks: off the phone the
 * attributes never exist, so every check below is false and every rule scoped under `body.phone-cockpit` never matches.
 *
 *   timedPhone({ aspect, minW, progress, ready, count }) -> { phone, played }   play, then wait (folds to a tag while
 *                                                     recharging); count: only a toy with a real stock of plays
 *   playLatch({ played, busy, show, settleMs, showCapMs }) -> arm(now) when the sim says a play ended, step(now) every frame:
 *                                                     `played` fires once, after the payout show (busy) has finished
 *   phoneStateOf(body) / phoneTag(body)            -> '' off the phone, else the root's data-phone-state
 *   watchPhoneState(ctx, body, fn)                 -> fn(state, previous) whenever the dock changes the state
 *   phoneFit(ctx, body, inner, naturalW, opts)     -> a fixed-pixel toy drawn whole at the width the dock gives it (CSS zoom);
 *                                                     naturalW is its whole outer width; setWidth:false when it has one
 *   growRequest(body)                              -> a skill toy asks the dock to grow it (event `fz-phone-grow`)
 *   phoneToyCss(ctx)                               -> the shared rules: `.ph-hit` gives a control a 44 px tap area
 *                                                     (the control must be positioned itself: relative or absolute)
 *
 * Nothing here runs at import time and nothing keeps a second clock: progress and ready read the toy's own machine. */

export const PHONE_KINDS = Object.freeze(['alive', 'timed', 'skill', 'passive']);
export const PHONE_STATES = Object.freeze(['prop', 'tag', 'open', 'small', 'grown']);
export const GROW_EVENT = 'fz-phone-grow';
export const FIT_EVENT = 'fz-phone-fit';   // phoneFit marks the root data-phone-fit and says so once

const clamp01 = (n) => (Number.isFinite(n) ? Math.max(0, Math.min(1, n)) : 0);
const safe = (fn, fallback) => { try { return fn(); } catch { return fallback; } };

/** A list of listeners for one play: subscribe answers its own unsubscribe, fire calls each listener once. */
export function playedSignal() {
  const fns = new Set();
  return {
    subscribe(fn) {
      if (typeof fn !== 'function') return () => {};
      const own = () => fn();   // the same fn subscribed twice is two subscriptions, each with its own way out
      fns.add(own);
      return () => { fns.delete(own); };
    },
    fire() { for (const f of [...fns]) { try { f(); } catch (e) { console.error('[phone onPlayed]', e); } } },
    get size() { return fns.size; },
  };
}

/** The descriptor of a timed toy. `progress` and `ready` read the toy's real machine; `played()` is called by the toy.
 *  `count` (fix round three, 2026-11-29) only for a toy that holds a real stock of plays: how many it holds now, for the
 *  number on the tag's red badge. A toy without one keeps a plain dot, so never pass one that is not a real stock. */
export function timedPhone({ aspect = 1, minW = 96, progress, ready, count, grown }) {
  const sig = playedSignal();
  const isReady = () => !!safe(ready, false);
  const phone = Object.freeze({
    kind: 'timed', aspect, minW,
    ...(grown?.w > 0 ? { grown } : {}),   // feedback round 1, item 9: its own opened box (reference px), else OPEN_BOX
    progress: () => (isReady() ? 1 : clamp01(safe(progress, 0))),
    ready: isReady,
    onPlayed: (fn) => sig.subscribe(fn),
    ...(typeof count === 'function' ? { count: () => { const n = Math.floor(Number(safe(count, 0))); return Number.isFinite(n) && n > 0 ? n : 0; } } : {}),
  });
  return { phone, played: sig.fire, signal: sig };
}

/** One play, once: arm(now) when the play itself has ended in the sim; step(now) fires `played` the first frame after
 *  `settleMs` in which the payout show is no longer `busy`. A second arm before it fired keeps the first.
 *  `show` (feedback round 2, item A): the payout show, waited for only until `showCapMs` after the arm (cockpit-rules
 *  showCapMs: the whole show off the phone); `busy` is always waited for. */
export function playLatch({ played, busy = () => false, show = () => false, settleMs = 0, showCapMs = Infinity }) {
  let at = null;
  return {
    arm(now) { if (at === null) at = Number.isFinite(now) ? now : 0; },
    get armed() { return at !== null; },
    cancel() { at = null; },
    step(now) {
      if (at === null || now - at < settleMs || safe(busy, false) || (now - at < showCapMs && safe(show, false))) return false;
      at = null;
      played();
      return true;
    },
  };
}

/** The dock root of a ctx.dock body, or null. */
const rootOf = (body) => body?.dock?.root || null;
/** '' off the phone (no cockpit), else the state the dock gave this object. */
export const phoneStateOf = (body) => rootOf(body)?.getAttribute?.('data-phone-state') || '';
/** Folded to a tag: the dock hides the body. Loops that only draw stop; the machine keeps paying. */
export const phoneTag = (body) => phoneStateOf(body) === 'tag';

/** fn(state, previous) whenever the dock changes this object's state. Answers the stop. */
export function watchPhoneState(ctx, body, fn) {
  const root = rootOf(body), win = root?.ownerDocument?.defaultView;
  if (!root || !win?.MutationObserver) return () => {};
  let last = phoneStateOf(body);
  const mo = new win.MutationObserver(() => {
    const next = phoneStateOf(body);
    if (next === last) return;
    const prev = last; last = next;
    try { fn(next, prev); } catch (e) { console.error('[phone state]', e); }
  });
  mo.observe(root, { attributes: true, attributeFilter: ['data-phone-state'] });
  const stop = () => mo.disconnect();
  ctx.cleanup?.(stop);
  return stop;
}

/** Pure: the zoom that draws a toy `naturalW` wide whole inside `width`. */
export const fitZoom = (width, naturalW) => (width > 0 && naturalW > 0 ? Math.round((width / naturalW) * 1000) / 1000 : 1);

/** A toy laid out in fixed pixels, drawn whole at the width the dock gives its root (prop, tag, open, small, grown).
 *  Off the phone nothing is set. `--pfi` (1 / zoom) lets a rule keep a control a real 44 px under the zoom. */
export function phoneFit(ctx, body, inner, naturalW, { setWidth = true } = {}) {
  const win = inner?.ownerDocument?.defaultView;
  if (!win) return { refit() {} };
  // tell the dock this toy fits itself (data-phone-fit on its root): only such a toy is laid out by width alone; any
  // other object keeps the dock's own zoom, so a toy drawn in fixed pixels never spills out of its slot
  const root = rootOf(body);
  if (root?.dataset && !('phoneFit' in root.dataset)) {
    root.dataset.phoneFit = '';
    if (win.CustomEvent) root.dispatchEvent(new win.CustomEvent(FIT_EVENT, { bubbles: true, detail: { root } }));
  }
  const refit = () => {
    const on = !!phoneStateOf(body) && inner.ownerDocument.body?.classList.contains('phone-cockpit');
    if (!on) {
      if (inner.style.zoom) { inner.style.zoom = ''; inner.style.width = ''; inner.style.removeProperty('--pfi'); }
      return;
    }
    const z = fitZoom(body.clientWidth, naturalW);
    if (setWidth) inner.style.width = `${naturalW}px`;
    // a change under 0.002 is not written, so no engine's rounding can keep the observer and the zoom feeding each other
    // (crash lane, 2026-11-29: precaution; it reads only the body's width, which the zoom on `inner` never changes)
    const cur = parseFloat(inner.style.zoom);
    if (cur > 0 && Math.abs(cur - z) <= 0.002) return;
    inner.style.zoom = String(z);
    inner.style.setProperty('--pfi', String(Math.round((1 / z) * 1000) / 1000));
  };
  const ro = win.ResizeObserver ? new win.ResizeObserver(refit) : null;
  ro?.observe(body);
  const stop = watchPhoneState(ctx, body, refit);
  ctx.cleanup?.(() => { ro?.disconnect(); stop(); });
  refit();
  return { refit };
}

/** A skill toy at rest asks the dock to grow it. The press also bubbles on, for a dock that grows on any tap. */
export function growRequest(body) {
  const root = rootOf(body), win = root?.ownerDocument?.defaultView;
  if (!root || !win?.CustomEvent) return false;
  root.dispatchEvent(new win.CustomEvent(GROW_EVENT, { bubbles: true, detail: { root } }));
  return true;
}

/** The rules every toy shares, scoped to the cockpit. A `.ph-hit` control keeps a 44 px tap area (counting the zoom a
 *  fixed-pixel toy is drawn at) even where its drawn button is smaller. */
export const PHONE_TOY_CSS = `
body.phone-cockpit .dk[data-phone-state] .ph-hit::after{content:"";position:absolute;left:50%;top:50%;width:max(100%,calc(44px * var(--pfi,1)));height:max(100%,calc(44px * var(--pfi,1)));transform:translate(-50%,-50%);background:transparent}
body.phone-cockpit .dk[data-phone-state] .ph-only{display:revert}
.ph-only{display:none}
`;
export function phoneToyCss(ctx) { return ctx.css(PHONE_TOY_CSS); }
