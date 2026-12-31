/* ============================================================================
 * dome/house/still.js - the house's pause clock: the room comes to rest
 * gently behind a card or the options menu and comes back the same way (lane
 * SMOOTH, 2026-12-10).
 *
 * The owner, after his first look in the headset: "the pause card work, but we
 * should prob duck the audio and slow to stop the rest of the things, instead
 * of cutting the audio and freezing like we do rn - lets smooth this out,
 * because atm feels like a jumpscare". And from the same look: "when the card
 * popped up (the 20 sec in explanatory card) the lasers got stuck too".
 *
 * createPauseClock({ house, now, hush }) listens to the house's own pause and
 * resume edges (contract.js) and keeps one number, the room's speed rate()
 * (1 runs, 0 stands still), on a clock that needs no stepping: on the pause
 * edge it eases from where it is to 0 over PAUSE.slowS, on the resume edge
 * back to 1 over PAUSE.wakeS (smoothstep, a reversal mid-way starts from where
 * the room is). The page multiplies every dt it hands the room by rate(): the
 * walls, the dealer, the depth arc, the awake mode's lanes, the cut clock. The
 * hush is asked each frame (frame()) for the sound at duckOf(rate) and the
 * video pictures at videoRateOf(rate).
 *
 * wrap(p) is what the house registers instead of a pausable p: p.pause() runs
 * only once the room stands still (frame(), or a timer if no frame comes), so
 * the media pause on silence and the sound contexts are suspended at rest;
 * p.resume() runs at once on the resume edge, if p.pause() ran (else the
 * pending pause is dropped), so the media start again silent and slow and the
 * clock brings them up.
 *
 * vnow() is a millisecond clock that runs at the room's speed (real time less
 * the time the room stood still or slowed): Drift's lanes animate their
 * effects and spirals on xr.now(), so their scope hands them this clock and
 * the spirals slow with the rest.
 *
 * createPointerKeeper({ renderer, scene }): while on (the room is held), every
 * frame after the lanes ran, the session's own pointer lines on both
 * controllers are shown (dtrh/engine/xr/session.js draws them as children of
 * the controllers, so they follow the hands at full speed every frame, and the
 * session sets their length to the panel they rest on) and drawn above the
 * pause grey (LINE_ORDER, under the cards), so the ray to a card or the
 * options reads at full strength; and the lanes' own
 * drawings of the controllers' rays, which a still lane no longer moves
 * (Drift's soft beams and hand trails 'dome-trails', Play's aim lines
 * 'cut-aims'), are set aside on a layer no camera draws. Off again: the layers
 * and the lines' own draw order given back; the lanes hide the session's lines
 * themselves on their next frame, as they always do.
 *
 * Pure: no three.js import, no DOM; node tests drive both with fakes.
 * ==========================================================================*/

import { PAUSE } from './contract.js';

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
const smooth = (u) => { const x = clamp01(u); return x * x * (3 - 2 * x); };

/** The room's speed s seconds after an edge that eases from `from` to `to` over dur seconds. */
export function rampAt(from, to, dur, s) {
  if (!(dur > 0) || s >= dur) return to;
  if (!(s > 0)) return from;
  return from + (to - from) * smooth(s / dur);
}
/** The sound's level at room speed r: gone a little before the room stops (PAUSE.quietAt), so the media pause on silence. */
export function duckOf(r) { return smooth((r - PAUSE.quietAt) / (1 - PAUSE.quietAt)); }
/** A video picture's rate at room speed r: from its own rate down to PAUSE.videoFloor of it, then it holds still. */
export function videoRateOf(r) { return PAUSE.videoFloor + (1 - PAUSE.videoFloor) * clamp01(r); }

/** The names of the lanes' own drawings of the controllers' rays (air/hands.js, cut/play/index.js). */
export const POINTER_DRAWINGS = Object.freeze(['dome-trails', 'cut-aims']);
/** The session's pointer lines while the room is held: above the help lane's grey (1002), under its pill and cards (1006+). */
export const LINE_ORDER = 1004;

export function createPauseClock({ house, hush = null, now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now()),
  setTimer = (fn, ms) => setTimeout(fn, ms), clearTimer = (id) => clearTimeout(id), settleAfterS = 0.25 } = {}) {
  let edge = { t: 0, from: 1, to: 1, dur: 0 };
  let lastT = null, lost = 0;
  let settled = true, endedAt = null;
  let timer = null;
  const pending = new Set();     // wrapped pausables whose pause waits for the room to stand still
  const done = new Set();        // wrapped pausables whose pause ran
  const counts = { pauses: 0, resumes: 0, stills: 0, flushed: 0, early: 0, dropped: 0, settles: 0 };

  const nowS = () => Number(now()) / 1000;
  const rate = () => rampAt(edge.from, edge.to, edge.dur, nowS() - edge.t);
  const still = () => !!house.paused && rate() <= 0;

  function flush() {
    if (!pending.size || !still()) return false;
    counts.stills++;
    for (const w of [...pending]) {
      pending.delete(w);
      done.add(w);
      counts.flushed++;
      try { w.p.pause && w.p.pause(); } catch (e) { /* keep pausing the rest */ }
    }
    return true;
  }
  function edgeTo(to, dur) {
    const r = rate();
    edge = { t: nowS(), from: r, to, dur: Math.abs(to - r) * dur };
    settled = false; endedAt = null;
    if (timer != null) { try { clearTimer(timer); } catch (e) { /* fine */ } timer = null; }
    if (to === 0) timer = setTimer(() => { timer = null; if (flush()) counts.early++; }, Math.round(edge.dur * 1000) + 150);
  }
  const offs = [
    house.on('pause', () => { counts.pauses++; edgeTo(0, PAUSE.slowS); }),
    house.on('resume', () => { counts.resumes++; edgeTo(1, PAUSE.wakeS); }),
  ];

  function frame() {
    const t = nowS();
    const r = rate();
    if (lastT != null && t > lastT) lost += (t - lastT) * (1 - r);
    lastT = t;
    if (hush) {
      try { hush.setDuck(duckOf(r)); hush.setSlow(videoRateOf(r)); } catch (e) { /* the clock never stops for the hush */ }
    }
    flush();
    if (!settled && t - edge.t >= edge.dur) {
      if (endedAt == null) endedAt = t;
      if (t - endedAt >= settleAfterS) { settled = true; counts.settles++; if (hush && hush.settleDuck) { try { hush.settleDuck(); } catch (e) { /* fine */ } } }
    }
    return r;
  }

  return {
    rate,
    get still() { return still(); },
    /** A millisecond clock that runs at the room's speed (for lanes that animate on xr.now()). */
    vnow: () => Number(now()) - lost * 1000,
    /** The pausable the house registers in place of p: its pause waits for the room to stand still. */
    wrap(p) {
      const w = { p };
      w.pause = () => { if (done.has(w)) return; pending.add(w); flush(); };
      w.resume = () => {
        if (pending.delete(w)) { counts.dropped++; return; }
        if (done.delete(w)) { try { p.resume && p.resume(); } catch (e) { /* keep resuming the rest */ } }
      };
      return w;
    },
    frame,
    stats: () => ({ rate: +rate().toFixed(3), still: still(), pending: pending.size, paused: done.size, lostS: +lost.toFixed(2), ...counts }),
    dispose() { offs.forEach((off) => { try { off(); } catch (e) { /* fine */ } }); if (timer != null) { try { clearTimer(timer); } catch (e) { /* fine */ } } },
  };
}

export function createPointerKeeper({ renderer, scene, names = POINTER_DRAWINGS, lookEvery = 60 } = {}) {
  const set = new Map();   // drawing -> its own layers mask, while set aside
  const lifted = new Map(); // session line -> its own renderOrder, while drawn above the grey
  let on = false, frames = 0;
  const counts = { shown: 0, setAside: 0, given: 0 };
  function controllers() {
    const xrm = renderer && renderer.xr;
    if (!xrm || typeof xrm.getController !== 'function') return [];
    const out = [];
    for (const i of [0, 1]) { let c = null; try { c = xrm.getController(i); } catch (e) { c = null; } if (c) out.push(c); }
    return out;
  }
  function look() {
    if (!scene || typeof scene.getObjectByName !== 'function') return;
    for (const n of names) {
      const o = scene.getObjectByName(n);
      if (!o || set.has(o) || !o.layers) continue;
      set.set(o, o.layers.mask);
      o.layers.mask = 0;
      counts.setAside++;
    }
  }
  function giveBack() {
    for (const [o, mask] of set) { o.layers.mask = mask; counts.given++; }
    set.clear();
    for (const [l, order] of lifted) l.renderOrder = order;
    lifted.clear();
  }
  return {
    /** Once a frame after the lanes: hold = the room is held (a card, the options, the niche list). */
    frame(hold) {
      hold = !!hold;
      if (hold) {
        if (!on || frames % lookEvery === 0) look();
        frames++;
        for (const c of controllers()) {
          for (const ch of c.children || []) {
            if (!ch || !ch.isLine) continue;
            if (!ch.visible) { ch.visible = true; counts.shown++; }
            if (!lifted.has(ch)) { lifted.set(ch, ch.renderOrder || 0); ch.renderOrder = LINE_ORDER; }
          }
        }
        // a lane may put its drawing back on a frame of its own: keep it aside
        for (const [o] of set) if (o.layers.mask !== 0) o.layers.mask = 0;
      } else if (on) {
        giveBack();
        frames = 0;
      }
      on = hold;
    },
    get on() { return on; },
    stats: () => ({ on, aside: set.size, ...counts }),
    dispose() { giveBack(); },
  };
}
