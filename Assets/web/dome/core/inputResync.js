/* ============================================================================
 * dome/core/inputResync.js - the hands and their aim come back after an app
 * switch (wave 12, lane C item 8).
 *
 * An admin on a Quest 3S: "You can open other apps but if you do you cant see
 * your aim in dome space". The cause found in the code: three.js r169 (the
 * vendored WebXRManager) keeps one input source per controller slot, and the
 * dome asks for two slots (getController(0) and (1)). Its 'inputsourceschange'
 * handler frees a slot only for a source named in `removed`, and gives a source
 * named in `added` the first free slot, but when both slots are still taken it
 * DROPS the new source for good ("If all controllers do currently receive input
 * we ignore new ones"), and nothing looks again later. When the headset shows
 * another app, the session goes 'visible-blurred' or 'hidden' and the browser
 * can take the controllers away and hand them back as new XRInputSource
 * objects (and, with hand tracking on, the hands as more sources). If the new
 * ones are announced before the old ones are taken away, or more than two come
 * at once, three.js drops them; the old ones then leave and both slots stay
 * empty: no ray, no beam, no hand, while session.inputSources does list the
 * controllers. The kit (engine/xr/session.js) and the dome only ever learn of a
 * controller through three's 'connected' event, so they wait forever.
 *
 * This module watches what each slot holds (the same 'connected' and
 * 'disconnected' events) and, while the session is 'visible', compares that
 * with session.inputSources at most twice a second. When a slot holds a source
 * the session no longer lists, or a slot is free while a pointing source is not
 * held, it hands three.js's own handler one 'inputsourceschange' event naming
 * exactly that difference (removed: the stale ones, added: the missing ones,
 * controllers with a handedness first), so three connects them as it would
 * have, the kit's 'connected' listener rebuilds the ray, and the dome's beams
 * and trails follow. The event is dispatched on the session object only, which
 * calls the page's own listeners; nothing reaches the browser. It is never sent
 * while the session is blurred or hidden (no poses then: there is nothing to
 * aim with), and it never touches a slot that holds a source the session
 * still lists.
 * ==========================================================================*/

export const RESYNC = Object.freeze({ everyS: 0.5, slots: 2 });

/** Which sources to add first: tracked pointers with a hand, then other tracked pointers, then the rest. */
export function rankSource(s) {
  if (!s) return 9;
  const tp = s.targetRayMode === 'tracked-pointer';
  const handed = s.handedness === 'left' || s.handedness === 'right';
  return tp && handed ? (s.hand ? 1 : 0) : tp ? 2 : 3;
}

/**
 * The difference between what the slots hold and what the session lists (pure, tests):
 * { removed: [stale held sources], added: [missing sources, best first, no more than the slots free after removal] }.
 */
export function resyncPlan(held, listed) {
  const live = Array.from(listed || []).filter(Boolean);
  const removed = held.filter((s) => s && !live.includes(s));
  const free = held.filter((s) => !s).length + removed.length;
  const missing = live.filter((s) => !held.includes(s) && s.targetRayMode !== 'screen' && s.targetRayMode !== 'transient-pointer')
    .sort((a, b) => rankSource(a) - rankSource(b));
  return { removed, added: missing.slice(0, free) };
}

/**
 * createInputResync({ controllers, getSession, makeEvent? }) -> { check(dt), held, stats(), dispose() }
 * controllers: the controller spaces (renderer.xr.getController(i)), one a slot, in slot order.
 */
export function createInputResync({ controllers, getSession, makeEvent = defaultEvent }) {
  const held = controllers.map(() => null);
  const st = { resyncs: 0, removed: 0, added: 0, checks: 0, lastAt: null };
  const offs = [];
  controllers.forEach((c, i) => {
    if (!c || typeof c.addEventListener !== 'function') return;
    const on = (e) => { held[i] = (e && e.data) || null; };
    const off = (e) => { if (!e || !e.data || held[i] === e.data) held[i] = null; };
    c.addEventListener('connected', on);
    c.addEventListener('disconnected', off);
    offs.push(() => { c.removeEventListener('connected', on); c.removeEventListener('disconnected', off); });
  });
  let since = 0, clock = 0;

  function check(dt = RESYNC.everyS) {
    const step = Math.max(0, Number(dt) || 0);
    clock += step; since += step;
    if (since < RESYNC.everyS) return false;
    since = 0;
    const s = getSession && getSession();
    if (!s || !s.inputSources || typeof s.dispatchEvent !== 'function') return false;
    if (s.visibilityState && s.visibilityState !== 'visible') return false;
    st.checks++;
    const plan = resyncPlan(held, s.inputSources);
    if (!plan.removed.length && !plan.added.length) return false;
    let ev;
    try { ev = makeEvent(s, plan); s.dispatchEvent(ev); } catch (e) { return false; }
    st.resyncs++; st.removed += plan.removed.length; st.added += plan.added.length; st.lastAt = clock;
    return true;
  }

  return {
    check,
    get held() { return held.slice(); },
    /** Numbers only: how often the slots were put right, and how many sources that took away and brought back. */
    stats() { return { ...st, held: held.map((h) => (h ? (h.handedness || 'none') : null)) }; },
    dispose() { for (const f of offs) { try { f(); } catch (e) { /* ignore */ } } offs.length = 0; },
  };
}

function defaultEvent(session, plan) {
  const ev = new Event('inputsourceschange');
  ev.session = session; ev.added = plan.added; ev.removed = plan.removed;
  return ev;
}
