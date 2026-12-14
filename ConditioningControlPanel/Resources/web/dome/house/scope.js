/* ============================================================================
 * dome/house/scope.js - what one mode of the house is handed as its `xr`, and
 * how its dome listeners are kept (lane HOUSE).
 *
 * The house mounts the dome's lanes (Drift) and the cut game's lanes (a
 * Session, Play) once each in one page, because a page load would end the
 * immersive session, and keeps both alive, one asleep (sleep and wake, never
 * a second mount). Each mode gets its own scope over the page's one session
 * object:
 *   - every xr.on(...) and xr.addRayTarget(...) a lane makes is remembered, and
 *     dispose() takes back whatever the lane's own dispose left behind
 *   - while held() is true (the house is paused, or this mode sleeps), the
 *     lane's 'frame' listeners are not called, so the lane stands still where
 *     it was, and `presenting` reads false to the lane, so a trigger press that
 *     lands while a card or the options are up is not taken as a shot by a lane
 *     that checks it (the cut game's shooter does)
 *   - lane SMOOTH: with rate() (the house's pause clock, house/still.js) the
 *     frames go on while the room slows: each 'frame' listener is handed
 *     dt x rate(), and is held only once rate() is 0 (or the mode sleeps);
 *     inside a frame `presenting` reads the session's own, so a lane keeps
 *     drawing for the headset while it slows; outside a frame (a press, a
 *     select) it reads false while frozen() as before. With now() the lanes'
 *     xr.now() is that clock (Drift's: its spirals and effects slow too).
 *   - while the mode sleeps its ray targets answer no ray and its session
 *     events (buttons, start, end) are not passed on
 *   - domeOn is dome.on for the mode's lanes (the house puts it in place while
 *     the mode mounts): a 'button' is not passed on while the mode sleeps, the
 *     house is paused, or the press is one the house swallowed (the press that
 *     closed a card: it never opens the dome's A menu); any other dome event
 *     that comes while the mode sleeps is kept, the last of each name, and
 *     passed on at wake (a niche picked at the doors reaches Drift's sound when
 *     Drift wakes)
 * Everything else reads straight through. Pure: no three.js, no DOM.
 *
 *   const scope = createScope({ xr, domeOn0: (n, f) => on0.call(dome, n, f), frozen: () => house.paused, swallowed: (e) => ... });
 *   lane.mount({ ..., xr: scope.xr }); scope.sleep(); scope.wake(); scope.dispose();
 * ==========================================================================*/

export function createScope({ xr, domeOn0 = null, frozen = () => false, swallowed = () => false, gate = {}, rate = null, now = null } = {}) {
  const gateFrames = gate.frames !== false;
  const gatePresenting = gate.presenting !== false;
  const offs = new Set();
  let live = true;
  let asleep = false;
  const kept = new Map();      // dome event -> last args while asleep
  const domeFns = new Map();   // dome event -> Set(fn) of this mode's lanes
  const counts = { on: 0, rays: 0, frozenFrames: 0, leftOver: 0, refusedRays: 0, heldButtons: 0, sleeps: 0, wakes: 0, keptEvents: 0 };
  const held = () => asleep || !!frozen();
  const speed = () => { if (typeof rate !== 'function') return frozen() ? 0 : 1; const r = Number(rate()); return r > 0 ? Math.min(1, r) : 0; };
  let inFrame = 0;
  const take = (off) => {
    let done = false;
    const once = () => { if (done) return; done = true; offs.delete(once); try { off(); } catch (e) { /* ignore */ } };
    offs.add(once);
    return once;
  };
  const on = (event, fn) => {
    if (!live || typeof fn !== 'function') return () => {};
    counts.on++;
    let wrapped;
    if (event === 'frame' && gateFrames) {
      // pass 31 (lane HOUSE): the session's 'frame' carries dt alone (dtrh/engine/xr/session.js emit('frame', dt)), so the
      // wrapper takes one argument and builds no rest array each frame
      wrapped = (dt) => {
        const r = asleep ? 0 : speed();
        if (r <= 0) { counts.frozenFrames++; return undefined; }
        inFrame++;
        try { return fn(r === 1 ? dt : (Number(dt) || 0) * r); } finally { inFrame--; }
      };
    }
    else wrapped = (...a) => { if (asleep) return undefined; return fn(...a); };
    return take(xr.on(event, wrapped));
  };
  const addRayTarget = (target) => {
    if (!live || typeof xr.addRayTarget !== 'function' || !target) return () => {};
    counts.rays++;
    const wrapped = { ...target, object3D: target.object3D, onRay(e) { if (asleep) { counts.refusedRays++; return false; } return target.onRay(e); } };
    return take(xr.addRayTarget(wrapped));
  };
  const proxy = new Proxy(xr, {
    get(t, k) {
      if (k === 'on') return on;
      if (k === 'addRayTarget') return addRayTarget;
      if (k === 'presenting' && gatePresenting) return !!t.presenting && !asleep && (inFrame > 0 || !frozen());
      if (k === 'now' && typeof now === 'function') return now;
      return t[k];
    },
  });
  function domeOn(name, fn) {
    if (!domeOn0 || typeof fn !== 'function') return () => {};
    if (!domeFns.has(name)) domeFns.set(name, new Set());
    domeFns.get(name).add(fn);
    const wrapped = (...a) => {
      if (name === 'button') {
        if (asleep || frozen() || swallowed(a[0])) { counts.heldButtons++; return undefined; }
        return fn(...a);
      }
      if (asleep) { kept.set(name, a); counts.keptEvents++; return undefined; }
      return fn(...a);
    };
    const off = domeOn0(name, wrapped);
    const done = take(off || (() => {}));
    return () => { const s = domeFns.get(name); if (s) s.delete(fn); done(); };
  }
  return {
    xr: proxy,
    domeOn,
    get asleep() { return asleep; },
    get held() { return offs.size; },
    /** Lane SMOOTH: run fn as a frame of this mode (presenting reads the session's own inside it). */
    within(fn) { inFrame++; try { return fn(); } finally { inFrame--; } },
    sleep() { if (asleep || !live) return; asleep = true; counts.sleeps++; },
    wake() {
      if (!asleep || !live) return;
      asleep = false;
      counts.wakes++;
      const list = [...kept];
      kept.clear();
      for (const [name, a] of list) for (const fn of [...(domeFns.get(name) || [])]) { try { fn(...a); } catch (e) { /* one lane never stops the rest */ } }
    },
    stats: () => ({ live, asleep, held: offs.size, ...counts }),
    dispose() {
      if (!live) return;
      live = false;
      counts.leftOver = offs.size;
      for (const off of [...offs]) off();
      offs.clear();
      domeFns.clear();
      kept.clear();
    },
  };
}
