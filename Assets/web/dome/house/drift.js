/* ============================================================================
 * dome/house/drift.js - Drift, the Hypnodrome on its own, as a mode of the
 * house (lane HOUSE).
 *
 * The body of dome/main.js after the room is up (the room itself, the shell,
 * the dealer and the feed, is the house's and stays): the watched tile
 * (dome/focus), then the lanes air, sound and menu by dynamic import, each in
 * its own try/catch, then the niche card (dome/presets/card.js, which asks once
 * on a first Drift when nothing ever chose a niche), then the one 'preset' with
 * first: true, as dome/main.js does after its lanes. dome/main.js and the live
 * page at /vr/dome are not changed by any of this.
 *
 * Mounted ONCE per page and then put to sleep and woken (the director's note:
 * the dome's sound lane ends for good on dispose and no lane here was ever
 * mounted twice). Asleep: the watched tile lets its clip go (its decoder is
 * free for a Session or Play video), the A menu closes, the lanes' frames,
 * session events, ray targets and dome buttons stop (scope.js), every object
 * they put in the room is hidden (keeper.js), their media elements are held
 * (hush.js) and the sound's own context is suspended. Awake: all of it back, the
 * niche picked meanwhile passed on.
 *
 * Lane SMOOTH: with the house's pause clock (still, house/still.js) the lanes
 * slow to a stop with the room instead of freezing at once: their frames get
 * dt x the room's speed and their xr.now() runs at that speed (the spirals and
 * effects of the air lane animate on it).
 *
 * mountDrift({ THREE, renderer, scene, world, xr, dome, media, boot, house, getTiles, dealer, dfeed, switches, keeper, hush, swallowed, still })
 *   -> { frame(dt), bubbles(), focusReset(), sleep(), wake(), asleep, api, stats(), dispose() }
 * ==========================================================================*/

import { mountFocus } from '../focus/index.js';
import { mountCard } from '../presets/card.js';
import { createScope } from './scope.js';

export const DRIFT_LANES = Object.freeze(['air', 'sound', 'menu']);
const OWNER = 'drift';

export async function mountDrift({ THREE, renderer, scene, world, xr, dome, media, boot, house, getTiles, dealer, dfeed, switches,
  keeper = null, hush = null, swallowed = () => false, still = null, lanes = DRIFT_LANES, importLane = (a) => import(`../${a}/index.js`) } = {}) {
  const on0 = dome.on;
  const speed = () => (still ? still.rate() : (house.paused ? 0 : 1));
  const scope = createScope({ xr, domeOn0: (n, f) => on0.call(dome, n, f), frozen: () => !!house.paused, swallowed,
    rate: still ? () => still.rate() : null, now: still ? () => still.vnow() : null });
  const sx = scope.xr;
  const dbg = { lanes: {} };
  const handles = [];
  const apis = {};
  const unpause = [];
  let soundCtx = null;
  let disposed = false;
  let asleep = false;

  function quiet(on) {
    const c = soundCtx;
    if (!c) return;
    try { if (on && c.state === 'running') c.suspend(); else if (!on && c.state === 'suspended') c.resume(); } catch (e) { /* ignore */ }
  }
  function closeMenu() {
    try { const m = apis.menu; if (m && m.state && m.state.open && typeof m.state.close === 'function') m.state.close(); } catch (e) { /* ignore */ }
  }

  // the lanes' dome listeners go through the scope while they mount (dome stays the real object: the presets registry
  // is keyed on it)
  dome.on = scope.domeOn;
  let focus = null;
  try {
    if (!(switches && switches.familyOff && switches.familyOff('focus'))) {
      try { focus = mountFocus({ THREE, xr: sx, dome, world, boot, getTiles, dealer, dfeed }); dbg.lanes.focus = 'mounted'; } catch (e) { focus = null; dbg.lanes.focus = 'skipped'; }
    }
    for (const area of lanes) {
      try {
        const m = await importLane(area);
        if (disposed) break;
        if (!m || typeof m.mount !== 'function') { dbg.lanes[area] = 'no mount'; continue; }
        const h = await m.mount({ THREE, renderer, scene, world, xr: sx, dome, media });
        handles.push(h);
        apis[area] = h && h.api ? h.api : h;
        dbg.lanes[area] = 'mounted';
        // the sound's own context: still while the house is paused or Drift sleeps, running again after
        if (area === 'sound' && h && h.ctx && typeof h.ctx.suspend === 'function') {
          soundCtx = h.ctx;
          // lane QUIET: whatever wakes the context while Drift sleeps (the sound lane's own resume on a gesture), it
          // goes still again: no Drift sound under a Session or Play
          if (typeof h.ctx.addEventListener === 'function') h.ctx.addEventListener('statechange', () => { if (asleep && !disposed) quiet(true); });
          unpause.push(house.addPausable({ pause: () => quiet(true), resume: () => { if (!asleep) quiet(false); } }));
        }
      } catch (e) { dbg.lanes[area] = 'skipped'; dbg['error_' + area] = String(e && e.message || e).slice(0, 120); }
    }
    if (!disposed) {
      try { const card = mountCard({ THREE, xr: sx, dome, boot }); handles.push(card); dbg.lanes.card = 'mounted'; } catch (e) { dbg.lanes.card = 'skipped'; }
    }
  } finally {
    if (dome.on === scope.domeOn) dome.on = on0;
  }
  // the one first 'preset', heard by every lane that mounted above (dome/main.js's presets.start())
  if (!disposed) { try { dome.emit('preset', dome.preset, { first: true, pick: false, by: 'house' }); } catch (e) { /* ignore */ } }

  return {
    api: apis,
    frame(dt) {
      const r = speed();
      if (focus && r > 0 && !asleep) scope.within(() => focus.frame(r === 1 ? dt : dt * r));
    },
    /** A rebuild of the tiles (density): the watched tile is let go (dome/main.js onRebuild). */
    focusReset() { if (focus) { try { focus.reset(); } catch (e) { /* ignore */ } } },
    /** How many bubbles float now (the air lane's count), for the Drift moment. */
    bubbles() { try { const s = apis.air && apis.air.stats ? apis.air.stats() : null; return s && s.bubbles ? s.bubbles.live | 0 : 0; } catch (e) { return 0; } },
    get asleep() { return asleep; },
    sleep() {
      if (asleep || disposed) return;
      asleep = true;
      closeMenu();
      if (focus) { try { focus.reset(); } catch (e) { /* ignore */ } }   // the watched clip lets its decoder go
      try { dome.setFocus(null); } catch (e) { /* ignore */ }
      try { dome.setDim(0); } catch (e) { /* ignore */ }
      scope.sleep();
      if (keeper) keeper.sleep(OWNER);
      if (hush) hush.sleep(OWNER);
      quiet(true);
    },
    wake() {
      if (!asleep || disposed) return;
      asleep = false;
      if (keeper) keeper.wake(OWNER);
      if (hush) hush.wake(OWNER);
      if (!house.paused) quiet(false);
      scope.wake();
    },
    stats: () => ({ asleep, lanes: { ...dbg.lanes }, errors: Object.fromEntries(Object.entries(dbg).filter(([k]) => k.startsWith('error_'))), scope: scope.stats(),
      focus: focus ? { ...focus.state } : null, sound: soundCtx ? soundCtx.state : null, objects: keeper ? keeper.count(OWNER) : null }),
    dispose() {
      if (disposed) return;
      disposed = true;
      for (const off of unpause) { try { off(); } catch (e) { /* ignore */ } }
      if (focus) { try { focus.reset(); } catch (e) { /* ignore */ } try { focus.dispose(); } catch (e) { /* ignore */ } }
      for (const h of handles) { try { if (h && h.dispose) h.dispose(); } catch (e) { /* ignore */ } }
      scope.dispose();
      try { dome.setDim(0); } catch (e) { /* ignore */ }
    },
  };
}
