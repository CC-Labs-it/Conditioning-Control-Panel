/* ============================================================================
 * engine/xr/cards/stand.js - cards that stand in the world (VR wave 10, lane F).
 *
 * The flat page billboards a power-up card, a pickup and the spotlight stage by
 * copying the camera's quaternion every frame. In a headset that camera is the
 * head, so those cards turned and rolled with every head movement instead of
 * standing where they are (the owner saw "flickering assets, especially moving
 * the gaze"). Here a card faces the player's head POSITION with the player's up
 * kept (the rig's up, the way the floor of the fall is up), so it never rolls
 * and never follows the head's rotation, and the facing eases (STAND.easeSec)
 * so a card never snaps when the head or the card moves.
 *
 * Headset tier only: imported dynamically by engine/powerupDrops.js and by
 * engine/xr/cards/wallCards.js (the spawner's headset parts), which the desktop
 * app never reaches. ?off=billboard gives back the old copy of the head's
 * quaternion. Nothing in the frame loop allocates: each card keeps one small
 * state object (its eased quaternion) made the first time it is faced.
 * ==========================================================================*/

import { familyOff } from '../switches.js';

export const STAND = Object.freeze({
  easeSec: 0.18,      // time constant of the facing's ease (about 0.4 s to settle, never a snap)
  stateKey: 'xrStand',
});

/** True unless ?off=billboard: cards stand in the world instead of copying the head's rotation. */
export function standOn() { return !familyOff('billboard'); }

/**
 * standQuat(THREE, out, pos, head, up, m4) -> out: the rotation that points an object's +Z (a plane's front) from
 * `pos` toward `head`, with its +Y as close to `up` as the facing allows (no roll). m4 is a scratch Matrix4.
 * Pure maths, exported for tests.
 */
export function standQuat(THREE, out, pos, head, up, m4) {
  // Matrix4.lookAt(eye, target, up) makes z = eye - target: eye = the head, target = the card, so +Z faces the head
  m4.lookAt(head, pos, up);
  return out.setFromRotationMatrix(m4);
}

/**
 * createStand(THREE) -> { face(obj, head, up, dt) -> Quaternion, reset(obj) }.
 * face eases obj's own facing state toward standQuat and returns it (the caller copies it into obj.quaternion and
 * may add its own sway after). The first call for an object snaps, every later one eases. obj is a direct child of
 * the scene (a power-up card, a pickup, a spawner card), so its position and quaternion are world values.
 */
export function createStand(THREE, { easeSec = STAND.easeSec } = {}) {
  const _m4 = new THREE.Matrix4(), _q = new THREE.Quaternion(), _p = new THREE.Vector3();
  return {
    face(obj, head, up, dt) {
      let st = obj.userData[STAND.stateKey];
      if (!st) { st = { q: new THREE.Quaternion(), seeded: false }; obj.userData[STAND.stateKey] = st; }
      // the cards this serves hang straight off the scene, so their position is their world position this frame
      _p.copy(obj.position);
      if (_p.distanceToSquared(head) < 1e-6) return st.q;   // at the eye: keep what it has
      standQuat(THREE, _q, _p, head, up, _m4);
      if (!st.seeded) {
        // a card that already wears a turn (a seated card promoted to the stage) eases on from it; a fresh one (still
        // the identity it was built with) starts facing the head, under its own fade in
        const q0 = obj.quaternion;
        const fresh = Math.abs(q0.w) > 0.999999 && Math.abs(q0.x) + Math.abs(q0.y) + Math.abs(q0.z) < 1e-6;
        st.seeded = true;
        if (fresh) { st.q.copy(_q); return st.q; }
        st.q.copy(q0);
      }
      const k = 1 - Math.exp(-Math.max(0, Number(dt) || 0) / easeSec);
      st.q.slerp(_q, k);
      return st.q;
    },
    reset(obj) { const st = obj && obj.userData && obj.userData[STAND.stateKey]; if (st) st.seeded = false; },
  };
}

/** The player's up in the world: the rig's +Y (the fall turns the rig without rolling it). */
export function rigUp(rig, out) {
  if (rig && rig.matrixWorld) {
    out.setFromMatrixColumn(rig.matrixWorld, 1);
    if (out.lengthSq() > 1e-12) return out.normalize();
  }
  return out.set(0, 1, 0);
}
