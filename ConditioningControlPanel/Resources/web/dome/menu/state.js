/* ============================================================================
 * dome/menu/state.js - the audio menu's state machine (lane C point 7). Pure:
 * no three.js, no DOM, so node tests drive it with a real dome and fake
 * controls.
 *
 *   The lower face button ('a', which is X on the left hand) of either hand
 *   opens the menu on that hand's side and makes it dome.menuHand; the same
 *   button, or the other hand's 'a', closes it. While open, only that hand's
 *   stick flicks reach the menu (the feed ignores that hand, lane A): up and
 *   down move the row, left and right change the row's value. The trigger
 *   (through the panel's ray target) switches the row's layer on or off. The
 *   ray can also pick a row and press the panel's own buttons.
 *
 *   Holding BOTH grips for GRIP_HOLD_S calls dome.surface(), menu open or not.
 *
 * Rows and what left / right and the trigger do on each:
 *   niche     preset back / next (wave 5: shown at once, picked after a
 *             moment of quiet or when the menu closes)   opens the niche card
 *   lofi      track back / next         layer on / off
 *   speech    voice back / next         layer on / off
 *   binaural  preset back / next        layer on / off
 *   clip      mode under / duck / solo  Clip sound on / off (saved)
 *   clipvol   5 percent down / up       Clip sound on / off (saved; the panel draws a bar)
 *   depth     a tenth down / up (setDepth holds the arc)   back to the arc
 *   tilt      a step down / up (setTilt; wave 12: left past  level (step 0)
 *             level tips it up toward the top of the dome)
 *   motion    full / low (wave 6, core/motion.js: the two  flips it, the same as a flick
 *             choices in a ring, so either way changes it;
 *             stored at once, eased over about a second)
 *   howto     nothing (wave 9)               shows the welcome card again
 *                                            (dome/onboard), the menu closes
 *   leave     nothing (wave 10)              closes the menu and surfaces the
 *                                            dome, the same way out as the
 *                                            grip hold; only the trigger leaves,
 *                                            never a stick push or arriving on it
 *
 * Wave 9: with firstOpen = { storage }, the first open on a device lands on
 * the Tilt row (FIRST_ROW) with its own value line under it, and says so under
 * MENU_FIRST_KEY; later opens keep the row they had.
 * ==========================================================================*/

import { TILT_STEPS, TILT_UP_STEPS } from '../core/state.js';
import { domeMotion } from '../core/motion.js';

export const ROWS = Object.freeze([
  Object.freeze({ id: 'niche', label: 'Niche' }),
  Object.freeze({ id: 'lofi', label: 'Lo-fi' }),
  Object.freeze({ id: 'speech', label: 'Speech' }),
  Object.freeze({ id: 'binaural', label: 'Binaural' }),
  Object.freeze({ id: 'clip', label: 'Clip sound' }),
  Object.freeze({ id: 'clipvol', label: 'Clip volume' }),
  Object.freeze({ id: 'depth', label: 'Depth' }),
  Object.freeze({ id: 'tilt', label: 'Tilt' }),
  Object.freeze({ id: 'motion', label: 'Motion' }),
  Object.freeze({ id: 'howto', label: 'How it works' }),   // wave 9: the trigger shows the welcome card again
  Object.freeze({ id: 'leave', label: 'Leave' }),   // wave 10: the trigger leaves the dome; always the last row
]);
/** Wave 10: the Leave row's line, which also names the grip hold that leaves from anywhere. */
export const LEAVE_HINT = 'trigger to leave, or hold both grips anywhere';
/** Wave 9: the first time the menu opens on a device it lands on this row, kept under MENU_FIRST_KEY. */
export const FIRST_ROW = 'tilt';
export const MENU_FIRST_KEY = 'dome.menuFirst.v1';
export const LAYER_ROWS = Object.freeze(['lofi', 'speech', 'binaural']);
export const GRIP_HOLD_S = 1.2;
export const DEPTH_MIN_TENTHS = 1;   // the dial runs 0.1 .. 1.0 in tenths

const HANDS = ['left', 'right'];

/** The depth dial's next value: dome.depth to the nearest tenth, one tenth up or down, kept in 0.1 .. 1. */
export function nextDepth(depth, dir) {
  const t = Math.round((Number(depth) || 0) * 10) + (dir < 0 ? -1 : 1);
  return Math.max(DEPTH_MIN_TENTHS, Math.min(10, t)) / 10;
}

/**
 * createMenuState({ dome, controls: () => controlsObject | null })
 * Returns { onButton(e), onStick(e), select(i), trigger(i?), change(dir, i?), toggle(i?), tick(dt), close(),
 *   get open, get hand, get row, get version, view(), get gripHold }.
 * `version` grows on every visible change so the panel redraws only then.
 */
export function createMenuState({ dome, controls = () => null, presets = () => null, motion = domeMotion, onboard = () => null,
  firstOpen = null } = {}) {
  let hand = null;
  let row = 0;
  let version = 0;
  let gripHold = 0;
  let lastChange = { row: -1, at: 0 };
  let clock = 0;
  const grips = { left: false, right: false };
  const bump = () => { version++; };
  const ctl = () => { try { return controls() || null; } catch (e) { return null; } };
  const pre = () => { try { return presets() || null; } catch (e) { return null; } };
  const mot = () => { try { return motion() || null; } catch (e) { return null; } };
  const onb = () => { try { return onboard() || null; } catch (e) { return null; } };
  // wave 9: firstOpen = { storage } (the page's localStorage): the first open on a device lands on FIRST_ROW
  const firstSeen = () => { const st = firstOpen && firstOpen.storage; if (!st) return true; try { return st.getItem(MENU_FIRST_KEY) === '1'; } catch (e) { return true; } };

  function openOn(h) {
    if (dome.surfacing) return false;
    hand = h;
    if (firstOpen && !firstSeen()) {
      const i = ROWS.findIndex((r) => r.id === FIRST_ROW);
      if (i >= 0) row = i;
      try { firstOpen.storage.setItem(MENU_FIRST_KEY, '1'); } catch (e) { /* the session keeps its row */ }
    }
    dome.setMenuHand(h);
    bump();
    return true;
  }
  function close() {
    if (!hand) return false;
    const p = pre();
    if (p && p.pending && typeof p.commit === 'function') p.commit();   // a preset stepped to is picked as the menu goes
    hand = null;
    dome.setMenuHand(null);
    bump();
    return true;
  }

  function onButton(e) {
    if (!e || !HANDS.includes(e.hand)) return false;
    if (e.name === 'grip') {
      grips[e.hand] = !!e.pressed;
      if (!(grips.left && grips.right)) gripHold = 0;
      return false;
    }
    if (e.name !== 'a' || !e.pressed) return false;
    if (!hand) return openOn(e.hand);
    close();   // the same hand's 'a' or the other hand's 'a'
    return true;
  }

  function select(i) {
    const n = Math.max(0, Math.min(ROWS.length - 1, i | 0));
    if (n !== row) { row = n; bump(); }
    return row;
  }

  function markChanged(i) { lastChange = { row: i, at: clock }; bump(); }

  function change(dir, i = row) {
    if (!hand) return false;
    const id = ROWS[i] && ROWS[i].id;
    const c = ctl();
    const d = dir < 0 ? -1 : 1;
    if (id === 'niche') { const p = pre(); if (!p || typeof p.step !== 'function') return false; p.step(d); }
    else if (LAYER_ROWS.includes(id)) { if (!c || typeof c.step !== 'function') return false; c.step(id, d); }
    else if (id === 'clip') { if (!c || typeof c.stepClip !== 'function') return false; c.stepClip(d); }
    else if (id === 'clipvol') { if (!c || typeof c.stepClipLevel !== 'function') return false; c.stepClipLevel(d); }
    else if (id === 'depth') dome.setDepth(nextDepth(dome.depth, d));
    else if (id === 'tilt') dome.setTilt(Math.max(-TILT_UP_STEPS, Math.min(TILT_STEPS, dome.tiltStep + d)));
    else if (id === 'motion') { const m = mot(); if (!m || typeof m.step !== 'function') return false; m.step(d, 'menu'); }
    else return false;   // howto and leave: left and right do nothing
    markChanged(i);
    return true;
  }

  function toggle(i = row) {
    if (!hand) return false;
    const id = ROWS[i] && ROWS[i].id;
    const c = ctl();
    if (id === 'niche') {
      // the trigger opens the niche card; the menu closes so the card stands alone
      const p = pre();
      if (!p || typeof p.openCard !== 'function') return false;
      close();
      return p.openCard('menu');
    }
    if (LAYER_ROWS.includes(id)) { if (!c || typeof c.toggle !== 'function') return false; c.toggle(id); }
    else if (id === 'clip' || id === 'clipvol') { if (!c || typeof c.toggleClip !== 'function') return false; c.toggleClip(); }
    else if (id === 'depth') { if (dome.arcRunning) dome.setDepth(Math.round(dome.depth * 10) / 10 || DEPTH_MIN_TENTHS / 10); else dome.resumeArc(); }
    else if (id === 'tilt') dome.setTilt(0);
    else if (id === 'motion') { const m = mot(); if (!m || typeof m.toggle !== 'function') return false; m.toggle('menu'); }
    else if (id === 'howto') {
      // wave 9: the welcome card again; the menu closes so the card stands alone
      const o = onb();
      if (!o || typeof o.replay !== 'function') return false;
      close();
      return !!o.replay();
    }
    else if (id === 'leave') {
      // wave 10: the same way out as the grip hold; the menu closes first so it fades with the dome
      if (dome.surfacing) return false;
      close();
      dome.surface();
      return true;
    }
    else return false;
    markChanged(i);
    return true;
  }

  function onStick(e) {
    if (!hand || !e || e.hand !== hand) return false;
    if (e.dir === 'up') select(row - 1);
    else if (e.dir === 'down') select(row + 1);
    else if (e.dir === 'left') change(-1);
    else if (e.dir === 'right') change(1);
    else return false;
    return true;
  }

  /** The trigger on the panel: a row under the ray is picked first, then its layer goes on or off. */
  function trigger(i) {
    if (!hand) return false;
    if (i != null && i >= 0) select(i);
    return toggle(row);
  }

  function tick(dt) {
    const s = Math.max(0, Number(dt) || 0);
    clock += s;
    if (grips.left && grips.right && !dome.surfacing) {
      gripHold += s;
      if (gripHold >= GRIP_HOLD_S) { gripHold = 0; close(); dome.surface(); }
    } else if (gripHold) gripHold = 0;
    if (dome.surfacing && hand) close();
  }

  function valueOf(id) {
    const c = ctl();
    if (id === 'niche') {
      const p = pre();
      if (!p || !p.preset) return { value: 'not here', on: false, has: false };
      const pendingId = p.pending;
      const name = pendingId ? (p.list().find((x) => x.id === pendingId) || { name: pendingId }).name : p.preset.name;
      return { value: String(name), on: true, has: true, pending: !!pendingId };
    }
    if (LAYER_ROWS.includes(id)) {
      const l = c && typeof c.layer === 'function' ? c.layer(id) : null;
      return l ? { value: String(l.value || ''), on: !!l.on, level: l.level, has: true } : { value: 'not here', on: false, has: false };
    }
    if (id === 'clip' || id === 'clipvol') {
      const k = c && typeof c.clip === 'function' ? c.clip() : null;
      if (!k) return { value: 'not here', on: false, has: false };
      const on = k.on == null ? k.mode !== 'off' : !!k.on;
      if (id === 'clip') return { value: String(k.label || k.mode), on, has: true };
      const level = Number(k.level) || 0;
      return { value: `${Math.round(level * 100)} %`, on, level, has: true };
    }
    if (id === 'depth') {
      const t = Math.round(dome.depth * 10);
      return { value: `${t} of 10${dome.arcRunning ? '  rising' : '  held'}`, on: true, has: true };
    }
    if (id === 'tilt') {
      const t = dome.tiltStep;
      // wave 12: below level it tips up toward the top of the dome
      return { value: t > 0 ? `back ${t} of ${TILT_STEPS}` : t < 0 ? `up ${-t} of ${TILT_UP_STEPS}` : 'upright', on: true, has: true };
    }
    if (id === 'motion') {
      const m = mot();
      return m ? { value: String(m.level), on: true, has: true } : { value: 'not here', on: false, has: false };
    }
    if (id === 'howto') {
      const o = onb();
      return o ? { value: 'the trigger shows the welcome card', on: true, has: true, plain: true } : { value: 'not here', on: false, has: false };
    }
    if (id === 'leave') return { value: LEAVE_HINT, on: true, has: true, plain: true };
    return { value: '', on: false, has: false };
  }

  /** What the panel draws: one entry per row. */
  function view() {
    return ROWS.map((r, i) => ({ id: r.id, label: r.label, selected: i === row, layer: LAYER_ROWS.includes(r.id) || r.id === 'clip',
      slider: r.id === 'clipvol', ...valueOf(r.id) }));
  }

  return {
    onButton, onStick, select, trigger, change, toggle, tick, close, view,
    get open() { return !!hand; },
    get hand() { return hand; },
    get row() { return row; },
    get version() { return version; },
    get gripHold() { return gripHold; },
    get lastChange() { return lastChange; },
    get clock() { return clock; },
  };
}
