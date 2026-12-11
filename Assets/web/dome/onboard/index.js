/* ============================================================================
 * dome/onboard/index.js - the first minutes in the Hypnodrome (wave 9).
 *
 *   title.js    the title and a fill bar over the dark hold while the dome
 *               fills, per deal (load.js says when it lets go)
 *   welcome.js  the welcome card, once per device, when the hold lets go; the
 *               menu's "How it works" row replays it (getOnboard(dome))
 *   away.js     the line under a Quest window while dome 'away' is up
 *   page        the 2D entry page's title and fill line (index.html #note),
 *               fed by main.js's fill marks; nothing here waits for it
 *
 * mountOnboard is called by main.js after the niche card has mounted, so the
 * card's own 'start' listener has run (the card is up) before the title asks.
 * ==========================================================================*/

import * as kit from '../../dtrh/engine/xr/ui/index.js';
import { mountTitle } from './title.js';
import { mountWelcome } from './welcome.js';
import { installAwayLine } from './away.js';
import { fillLine } from './load.js';
import { WR } from '../presets/card.js';

const registry = new WeakMap();
/** The onboarding api from any lane (the menu's "How it works" row), mount order free. */
export function getOnboard(dome) { return (dome && typeof dome === 'object' && registry.get(dome)) || null; }

/** mountOnboard({ THREE, xr, dome, boot, card, getDeal, storage?, now?, createCanvas? }) -> { title, welcome, away, replay(), stats(), dispose() } */
export function mountOnboard({ THREE, xr, dome, boot, card = null, getDeal = () => null, storage, now, createCanvas = null } = {}) {
  const welcome = mountWelcome({ THREE, kit, WR, xr, dome, createCanvas, ...(storage !== undefined ? { storage } : {}), ...(now ? { now } : {}) });
  const title = mountTitle({ THREE, kit, xr, dome, boot, card, getDeal, createCanvas, ...(now ? { now } : {}), onLift: () => welcome.maybeShow('hold') });
  const away = installAwayLine({ THREE, kit, xr, dome, createCanvas });
  const api = {
    title, welcome, away,
    /** Show the welcome card again (the menu's row). */
    replay() { if (card && card.isOpen) return false; return welcome.replay(); },
    stats: () => ({ title: title.stats(), welcome: welcome.stats(), away: away ? away.state() : null }),
    dispose() {
      for (const h of [title, welcome, away]) { try { if (h && h.dispose) h.dispose(); } catch (e) { /* ignore */ } }
      registry.delete(dome);
    },
  };
  registry.set(dome, api);
  if (typeof window !== 'undefined') window.__domeOnboard = api;
  return api;
}

/**
 * The 2D entry page (index.html #note-fill): the fill line follows the fill marks, read a few times a second.
 * read() -> { fill, dealt, total, pictures }. Returns a stop function. Never touches the Enter VR button.
 */
export function followFillLine({ el, read, everyMs = 250 } = {}) {
  if (!el || typeof read !== 'function' || typeof setInterval !== 'function') return () => {};
  let last = '';
  const tick = () => {
    let s = null;
    try { s = read(); } catch (e) { s = null; }
    if (!s) return;
    const line = fillLine(s.fill, s);
    if (line !== last) { last = line; el.textContent = line; }
    if (s.fill && s.fill.allTiles != null) stop();
  };
  const id = setInterval(tick, everyMs);
  function stop() { clearInterval(id); }
  tick();
  return stop;
}
