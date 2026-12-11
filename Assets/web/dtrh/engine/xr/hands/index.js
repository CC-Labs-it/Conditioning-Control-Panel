/* ============================================================================
 * engine/xr/hands/index.js - the controllers as hands (VR wave 9, lane H).
 *
 * Built by engine/xr/session.js, which is itself only ever loaded when the
 * page is not inside the desktop app. It adds three things to the session's
 * per-frame work and nothing else:
 *
 *   poll(dt)    first in a session frame: reads each controller's gamepad,
 *               reports button edges (grip, a, b, stick; input.js has the
 *               mapping) through emit, opens and closes the option picker on
 *               a stick press and hands it the opener's stick while open.
 *   track(dt)   after the rays: copies each controller's grip pose into
 *               xr.hands.left / right (rig space), hidden at the origin while
 *               untracked, with userData.speed in metres a second.
 *   haptic(hand, intensity01, ms)   the rate-limited buzz (haptics.js), off
 *               altogether when the page was opened with ?off=haptics.
 *
 * end() closes and frees the picker, forgets every button, hides both hands
 * and stops any buzz; nothing it made outlives the session.
 * ==========================================================================*/

import { createButtonEdges, stickOf } from './input.js';
import { createHaptics, actuatorOf } from './haptics.js';
import { createPicker } from './picker.js';

const SPEED_EASE_S = 0.08;   // the hand speed is smoothed a little so one jittery frame does not spike it

/**
 * createHands({ THREE, renderer, xr, pointers, emit, kit, switches, note?, createCanvas?, now? })
 * pointers: session.js's controller records ({ i, connected, hand, src, ray }).
 */
export function createHands({ THREE, renderer, xr, pointers, emit, kit, switches, note = null, createCanvas, now } = {}) {
  const edges = createButtonEdges();
  const acts = new WeakMap();   // gamepad -> actuator call (made once per gamepad)
  const grips = new Map();      // controller index -> three.js grip space Group
  const prev = { left: new THREE.Vector3(), right: new THREE.Vector3() };
  const had = { left: false, right: false };
  const _stick = { x: 0, y: 0 };
  const hapticsOff = !!(switches && switches.familyOff && switches.familyOff('haptics'));

  function pointerOf(hand) {
    for (const p of pointers) if (p.connected && p.hand === hand) return p;
    return null;
  }
  function actuatorFor(hand) {
    const p = pointerOf(hand);
    const gp = p && p.src ? p.src.gamepad : null;
    if (!gp) return null;
    let a = acts.get(gp);
    if (a === undefined) { a = actuatorOf(gp); acts.set(gp, a); }
    return a;
  }
  const haptics = createHaptics({ actuatorFor, enabled: !hapticsOff, now });
  const picker = createPicker({ THREE, xr, kit, switches, createCanvas });

  function safeEmit(e) { try { emit(e); } catch (err) { if (note) note(err); } }

  function poll(dt) {
    for (const p of pointers) {
      if (!p.connected || !p.hand || !p.src) continue;
      const gp = p.src.gamepad;
      if (!gp) continue;
      edges.poll(p.hand, gp, (e) => {
        e.pointerId = p.i;
        e.ray = p.ray;   // that controller's own ray (world space), for a cast at its field point
        if (e.name === 'stick' && e.pressed) picker.toggle(p.hand);
        safeEmit(e);
      });
    }
    if (picker.isOpen) {
      const p = pointerOf(picker.owner) || pointers.find((q) => q.connected && q.hand && q.src && q.src.gamepad);
      if (p && p.src && p.src.gamepad) {
        stickOf(p.src.gamepad, _stick);
        picker.stick(p.hand === picker.owner ? p.hand : null, _stick.x, _stick.y, dt);   // null: the opener left, any stick drives
      }
    }
  }

  function gripOf(i) {
    let g = grips.get(i);
    if (!g) {
      try { g = renderer.xr.getControllerGrip(i); } catch (e) { g = null; }
      grips.set(i, g);
    }
    return g;
  }

  function track(dt, nowMs) {
    for (const hand of ['left', 'right']) {
      const group = xr.hands[hand];
      const p = pointerOf(hand);
      const g = p ? gripOf(p.i) : null;
      if (!g || !g.visible) {
        if (group.visible || had[hand]) {
          group.visible = false;
          group.position.set(0, 0, 0);
          group.quaternion.set(0, 0, 0, 1);
        }
        group.userData.speed = 0;
        group.userData.tracked = false;
        group.userData.ray = null;
        had[hand] = false;
        continue;
      }
      group.position.copy(g.position);
      group.quaternion.copy(g.quaternion);
      group.visible = true;
      let v;
      if (g.hasLinearVelocity && g.linearVelocity) v = g.linearVelocity.length();
      else v = had[hand] && dt > 0 ? g.position.distanceTo(prev[hand]) / dt : 0;
      prev[hand].copy(g.position);
      const k = had[hand] ? 1 - Math.exp(-Math.max(0, dt) / SPEED_EASE_S) : 1;
      const s = group.userData.speed || 0;
      group.userData.speed = s + (v - s) * k;
      group.userData.tracked = true;
      group.userData.ray = p.ray;
      had[hand] = true;
    }
    picker.tick(dt, nowMs);
  }

  function forget(hand) { if (hand) edges.forget(hand); }

  function end() {
    picker.dispose();
    edges.reset();
    haptics.stop('both');
    haptics.reset();
    for (const hand of ['left', 'right']) {
      const group = xr.hands[hand];
      group.visible = false;
      group.position.set(0, 0, 0);
      group.quaternion.set(0, 0, 0, 1);
      group.userData.speed = 0;
      group.userData.tracked = false;
      group.userData.ray = null;
      had[hand] = false;
    }
  }

  return {
    poll, track, forget, end,
    haptic: (hand, intensity, ms) => haptics.pulse(hand, intensity, ms),
    stickClaimed: () => picker.isOpen,
    picker, haptics,
  };
}
