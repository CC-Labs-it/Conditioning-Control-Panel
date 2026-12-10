/* ============================================================================
 * dome/house/keeper.js - which mode put what into the room, so a sleeping mode
 * can be set aside whole and woken again (lane HOUSE).
 *
 * The house keeps Drift and the cut game alive side by side, one asleep (the
 * director's note: sleep and wake, never dispose and remount; the dome's sound
 * lane ends for good on dispose and no lane was ever mounted twice). A sleeping
 * mode must draw nothing, and its lanes add their objects to the shared
 * containers (the scene, the dome's world, the rig, the play field) on their
 * own, at mount and later. So the keeper watches the containers' add() and
 * reads the caller from the call stack: a call from dome/air, dome/sound,
 * dome/menu, dome/focus, dome/presets/card or dome/onboard is Drift's, a call
 * from dome/cut is the cut game's, anything else (the room, the help lane, this
 * house) belongs to nobody and is never hidden.
 *
 *   const keeper = createKeeper();
 *   keeper.watch(scene); keeper.watch(world); keeper.watch(xr.rig); ...
 *   keeper.sleep('drift')   every object Drift added is hidden (its own visible
 *                           flag remembered)
 *   keeper.wake('drift')    each is given its flag back
 *   keeper.owner()          the mode calling now (hush.js asks it at play())
 *
 * ownerFromStack is pure and exported for the tests.
 * ==========================================================================*/

export const OWNER_DIRS = Object.freeze({
  cut: Object.freeze(['/dome/cut/']),
  drift: Object.freeze(['/dome/air/', '/dome/sound/', '/dome/menu/', '/dome/focus/', '/dome/presets/card', '/dome/onboard/']),
});
const HUSH = '/dome/house/hush.js';
const SELF = ['/dome/house/keeper.js', HUSH, '/dome/house/scope.js'];

/** The mode a call stack comes from: the first frame that names a mode's folder ('cut' | 'drift'), or null. */
export function ownerFromStack(stack) {
  let lines = String(stack || '').replace(/\\/g, '/').split('\n');
  // lane QUIET: a play() reaches the hush, which asks through the house's owner closure (a house/main.js frame above
  // hush.js, read as "nobody", so no element was ever Drift's and the lo-fi played on under a Session): only the frames
  // under the hush's own name the caller
  const hushed = lines.map((l) => l.includes(HUSH)).lastIndexOf(true);
  if (hushed >= 0) lines = lines.slice(hushed + 1);
  for (const line of lines) {
    if (SELF.some((s) => line.includes(s))) continue;
    for (const o of ['cut', 'drift']) if (OWNER_DIRS[o].some((d) => line.includes(d))) return o;
    if (line.includes('/dome/house/')) return null;
  }
  return null;
}

export function createKeeper({ classify = () => ownerFromStack(new Error().stack) } = {}) {
  const owned = new Map();     // owner -> Set(object)
  const saved = new Map();     // owner -> Map(object -> visible)
  const watched = new Map();   // container -> its own add
  const counts = { adds: 0, owned: 0, sleeps: 0, wakes: 0 };
  function own(o, obj) {
    if (!owned.has(o)) owned.set(o, new Set());
    const set = owned.get(o);
    if (set.has(obj)) return;
    set.add(obj);
    counts.owned++;
    // an object added while its mode sleeps (a late load) starts hidden too
    const m = saved.get(o);
    if (m && !m.has(obj)) { m.set(obj, obj.visible !== false); obj.visible = false; }
  }
  return {
    watch(container) {
      if (!container || typeof container.add !== 'function' || watched.has(container)) return;
      const add0 = container.add;
      watched.set(container, add0);
      container.add = function keeperAdd(...objs) {
        const r = add0.apply(this, objs);
        counts.adds++;
        let o = null;
        try { o = classify(); } catch (e) { o = null; }
        if (o) for (const obj of objs) if (obj) own(o, obj);
        return r;
      };
    },
    owner() { try { return classify(); } catch (e) { return null; } },
    /** Count an object as a mode's by hand (a lane object the stack cannot name). */
    own,
    sleep(o) {
      if (saved.has(o)) return;
      counts.sleeps++;
      const m = new Map();
      const set = owned.get(o) || new Set();
      for (const obj of [...set]) {
        if (!obj.parent) { set.delete(obj); continue; }   // taken out by its lane: let it go
        m.set(obj, obj.visible !== false);
        obj.visible = false;
      }
      saved.set(o, m);
    },
    wake(o) {
      const m = saved.get(o);
      if (!m) return;
      counts.wakes++;
      saved.delete(o);
      for (const [obj, v] of m) obj.visible = v;
    },
    asleep: (o) => saved.has(o),
    count: (o) => (owned.get(o) ? owned.get(o).size : 0),
    stats: () => ({ ...counts, drift: owned.get('drift') ? owned.get('drift').size : 0, cut: owned.get('cut') ? owned.get('cut').size : 0, asleep: [...saved.keys()] }),
    dispose() { for (const [c, add0] of watched) c.add = add0; watched.clear(); owned.clear(); saved.clear(); },
  };
}
