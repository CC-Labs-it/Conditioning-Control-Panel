/* The Bouncing Button rally on screen (owner pick 2026-11-29, handoff-1129/tc-phone-cockpit/bounce/NOTES.md). The sim
 * keeps the maths (sim/economy.js rallyStep, rallyRatio, wallHit `out`); this file draws it. Every number shown is the
 * honest one: what a hit paid against what it would have paid with no rally, one decimal, nothing under RALLY_TAG_MIN.
 * The badge rides on its copy (top left; the phone's stand-in count sits top right) and only ever plays one-shot
 * animations on transform and opacity, so it needs no seat in the live budget. Instant under reduced motion and Gentle. */

import { CONFIG } from '../../../data/config.js';

/** How long each one-shot badge move takes, ms. */
export const RALLY_MS = Object.freeze({ in: 220, climb: 180, jump: 300, sink: 160, out: 200 });
/** How far each move scales the badge before it settles at 1. */
export const RALLY_SCALE = Object.freeze({ from: 0.6, climb: 1.18, jump: 1.45, sink: 0.9 });

/** The text for an honest multi: '' under RALLY_TAG_MIN (or not a number), else '×2.5' (one decimal). */
export function rallyTag(ratio, min = CONFIG.RALLY_TAG_MIN) {
  if (!Number.isFinite(ratio) || ratio < min) return '';
  return '×' + (Math.round(ratio * 10) / 10).toFixed(1);
}

export const RALLY_CSS = `
[data-stray] > .stray-rally { position: absolute; left: -6px; top: -8px; padding: 0 5px; border-radius: 8px;
  background: var(--accent, #d6337f); color: #fff; font: 700 11px/16px system-ui; pointer-events: none; white-space: nowrap;
  transform-origin: 50% 100%; opacity: 0; }
[data-stray] > .stray-rally.on { opacity: 1; }
`;

/** One copy's badge. show(ratio, move) with move 'climb' | 'jump' | 'sink' | ''; keep() puts it back on its copy when
 *  the copy's art was redrawn (bouncing-art replaceChildren). */
export function createRallyBadge(ctx, host) {
  const doc = host.ownerDocument;
  const el = doc.createElement('span');
  el.className = 'stray-rally';
  el.setAttribute('aria-hidden', 'true');
  host.append(el);
  let shown = '';
  const still = () => ctx.gentle || ctx.reduced || !!doc.body?.classList?.contains('gentle') || typeof el.animate !== 'function';
  const play = (frames, ms) => { if (!still()) ctx.anim(el, frames, { duration: ms, easing: 'ease-out' }); };
  return {
    el,
    keep() { if (el.parentNode !== host) host.append(el); },
    show(ratio, move = '') {
      const text = rallyTag(ratio);
      if (!text) {
        if (!shown) return;
        shown = '';
        el.classList.remove('on');
        play([{ opacity: 1, transform: 'none' }, { opacity: 0, transform: `scale(${RALLY_SCALE.from})` }], RALLY_MS.out);
        return;
      }
      const fresh = !shown;
      if (text !== el.textContent) el.textContent = text;
      shown = text;
      el.classList.add('on');
      if (fresh) play([{ opacity: 0, transform: `scale(${RALLY_SCALE.from})` }, { opacity: 1, transform: `scale(${RALLY_SCALE.climb})`, offset: 0.6 }, { opacity: 1, transform: 'none' }], RALLY_MS.in);
      else if (move === 'jump') play([{ transform: `scale(${RALLY_SCALE.jump})` }, { transform: 'none' }], RALLY_MS.jump);
      else if (move === 'climb') play([{ transform: `scale(${RALLY_SCALE.climb})` }, { transform: 'none' }], RALLY_MS.climb);
      else if (move === 'sink') play([{ transform: `scale(${RALLY_SCALE.sink})` }, { transform: 'none' }], RALLY_MS.sink);
    },
  };
}
