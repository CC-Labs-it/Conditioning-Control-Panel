/* ============================================================================
 * dome/core/host.js - the dome as a host for Quest windows (wave 8, "cozy
 * screens", route A of dome/research/COZY-SCREENS.md in the kit).
 *
 * On a Quest the player can press the Meta button inside the dome and open the
 * Browser (YouTube, Discord on the web) or the Discord app as a flat system
 * window over the running dome. While such a window has focus the WebXR session
 * is told 'visible-blurred' (no input, frames may be slowed) and the dome keeps
 * drawing behind it; 'hidden' means the dome is not shown at all. Nobody has
 * measured what Quest Browser really reports, so this module first of all
 * WRITES IT DOWN: every state the session goes through, when, and how the
 * frames ran in each one (count, mean and worst step), for
 * window.__dome.host() on the headset.
 *
 * It also tells the dome: dome.emit('away', { away, state }) on every change,
 * away = the state is not 'visible'. The sound lane dips the dome's whole mix
 * while away (option `window`, dome/sound/index.js), so the window's own sound
 * is heard over it. The hands and beams need nothing here: three.js hides a
 * controller whose pose is null, which is what a blurred session gives.
 *
 * Pure apart from the session it is attached to; the node tests drive it with
 * a fake session (tests/h-w8-host.test.mjs).
 * ==========================================================================*/

export const HOST = Object.freeze({ logMax: 40, states: Object.freeze(['visible', 'visible-blurred', 'hidden']) });

const round = (v, d = 1) => { const k = 10 ** d; return Math.round(v * k) / k; };

/**
 * createHostWatch({ now?, onChange? }) -> { attach(session), detach(), frame(dt, session?), state, away, stats(), dispose() }
 * now() in ms (performance.now by default). onChange({ away, state, from }) on every change of state.
 */
export function createHostWatch({ now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now()), onChange = null } = {}) {
  let state = 'none';
  let since = now();
  let session = null, handler = null;
  const log = [];
  const per = {};   // state -> { frames, sumS, maxS, timeS }
  const counts = { changes: 0, events: 0, polled: 0, attaches: 0 };

  const bucket = (s) => (per[s] || (per[s] = { frames: 0, sumS: 0, maxS: 0, timeS: 0 }));

  function note(next, how) {
    const s = typeof next === 'string' && next ? next : 'none';
    if (s === state) return false;
    const t = now();
    bucket(state).timeS += Math.max(0, (t - since) / 1000);
    const from = state;
    state = s; since = t;
    counts.changes++;
    if (how === 'poll') counts.polled++;
    log.push({ state: s, atS: round(t / 1000, 2), how });
    if (log.length > HOST.logMax) log.splice(0, log.length - HOST.logMax);
    if (onChange) { try { onChange({ away: s !== 'visible', state: s, from }); } catch (e) { /* the log stands */ } }
    return true;
  }

  function detach() {
    if (session && handler && typeof session.removeEventListener === 'function') {
      try { session.removeEventListener('visibilitychange', handler); } catch (e) { /* ignore */ }
    }
    session = null; handler = null;
  }

  return {
    /** Listen to this session's visibility (once per session start). */
    attach(s) {
      if (!s || s === session) return;
      detach();
      session = s;
      counts.attaches++;
      handler = () => { counts.events++; note(session && session.visibilityState, 'event'); };
      if (typeof s.addEventListener === 'function') s.addEventListener('visibilitychange', handler);
      note(s.visibilityState || 'visible', 'attach');
    },
    /** The session ended: the dome is back on the flat page, not away. */
    detach() { detach(); note('none', 'end'); },
    /** One drawn frame of dt seconds; the session's state is read again in case an event was missed. */
    frame(dt, s = session) {
      if (s && typeof s.visibilityState === 'string' && s.visibilityState !== state) note(s.visibilityState, 'poll');
      const b = bucket(state), d = Math.max(0, Number(dt) || 0);
      b.frames++; b.sumS += d; if (d > b.maxS) b.maxS = d;
    },
    get state() { return state; },
    get away() { return state !== 'visible' && state !== 'none'; },
    /** Numbers only: the state now, how long in it, the change log, and per state the frames and the time spent. */
    stats() {
      const t = now();
      const out = {};
      for (const [k, b] of Object.entries(per)) {
        const time = b.timeS + (k === state ? Math.max(0, (t - since) / 1000) : 0);
        out[k] = { frames: b.frames, timeS: round(time), meanMs: b.frames ? round((b.sumS / b.frames) * 1000) : null,
          worstMs: round(b.maxS * 1000), fps: time > 0 ? round(b.frames / time) : null };
      }
      return { state, forS: round((t - since) / 1000), away: this.away, ...counts, per: out, log: log.slice() };
    },
    dispose() { detach(); },
  };
}
