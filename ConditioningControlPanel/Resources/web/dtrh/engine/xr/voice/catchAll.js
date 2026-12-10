/* ============================================================================
 * engine/xr/voice/catchAll.js - "a trigger press anywhere moves the line on".
 *
 * On the flat page a line that holds the run covers the whole screen, so a
 * click anywhere reaches it. In the headset the same is one ray target
 * (engine/xr/session.js addRayTarget) shaped as a sphere round the rig origin,
 * just inside the bubble shell. It answers a raycast only while isActive() is
 * true, and then every ray meets it, whichever way it points.
 *
 * Ordering. session.js hands a press to the targets under the ray nearest
 * first, and the first that returns true from 'down' keeps it. The sphere sits
 * at SHELL.radiusM - CATCH_INSET_M from the rig origin, so along any ray from
 * the player it comes after the narration cards (1.6 m), the HUD panels (1 m,
 * head-locked) and before the bubble shell of game/xrField.js (2.2 m). A press
 * on a card's button is taken by the card; a press anywhere else falls through
 * to here, onPress() runs once, and 'down' returns true, so the shell and the
 * page never see that press.
 *
 * THREE is passed in (the page's vendored three.js, or a fake in node tests).
 * ==========================================================================*/

import { SHELL, raySphere } from '../field/shell.js';
import { CATCH_INSET_M } from './look.js';

/**
 * createCatchAll({ THREE, isActive, onPress, radius? }) -> { object3D, onRay, presses }
 * onPress() runs on a press ('down'); its return value is ignored and the press is always kept while active.
 */
export function createCatchAll({ THREE, isActive, onPress, radius = SHELL.radiusM - CATCH_INSET_M }) {
  const object3D = new THREE.Object3D();
  object3D.name = 'xr-voice-catch-all';
  const inv = new THREE.Matrix4();
  const local = new THREE.Ray();
  const point = new THREE.Vector3();
  const hit = { distance: 0, point, object: object3D, uv: null };
  let presses = 0;
  const held = new Set();   // pointers whose press this target kept

  object3D.raycast = (raycaster, intersects) => {
    if (!isActive()) return;
    inv.copy(object3D.matrixWorld).invert();
    local.copy(raycaster.ray).applyMatrix4(inv);
    const o = local.origin, d = local.direction;
    const t = raySphere(o.x, o.y, o.z, d.x, d.y, d.z, radius);
    if (t < 0) return;
    point.set(o.x + d.x * t, o.y + d.y * t, o.z + d.z * t).applyMatrix4(object3D.matrixWorld);
    const distance = raycaster.ray.origin.distanceTo(point);
    if (distance < (raycaster.near || 0) || distance > (raycaster.far == null ? Infinity : raycaster.far)) return;
    hit.distance = distance;
    intersects.push(hit);
  };

  function onRay(evt) {
    if (!evt) return false;
    const id = evt.pointerId == null ? 0 : evt.pointerId;
    if (evt.phase === 'down') {
      if (!isActive()) return false;
      held.add(id);
      presses++;
      try { onPress(); } catch (e) { /* a broken verb must not leave the press loose in the game */ }
      return true;
    }
    if (evt.phase === 'up') {
      const mine = held.delete(id);
      return mine;
    }
    return false;
  }

  return { object3D, onRay, get presses() { return presses; } };
}
