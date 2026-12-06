/* ============================================================================
 * engine/xr/cards/wallCards.js - the wall pictures in the headset (VR wave 7, lane K).
 *
 * On the flat page a wall card (engine/spawner.js) sits still on the tube's
 * spine and the camera streams past it: at the game's own pace that is a few
 * seconds of looking. In the headset the fall runs at the player's speed scale
 * (2.5 times the pace by default, up to 4), and a card measured in the
 * emulated Quest 3 was bigger than 12 degrees for under a second, so in a
 * whole descent the owner saw no picture worth the name. While a headset
 * presents, this module carries the conveyor cards instead:
 *
 *   - a card DRIFTS down the tube with the fall, so it closes on the player at
 *     a gentle, nearly constant speed (closingSpeed below) whatever the speed
 *     scale; the walls still stream at the full speed, only the pictures float
 *     alongside for long enough to be looked at, and they still pass;
 *   - it sits on a fixed seat a comfortable step off the centreline, left and
 *     right in turn, and is a little larger than the flat card;
 *   - it stands upright in the tube and turns most of the way toward the head
 *     as it nears, never all of the way, so its edge shows (no screen-glued
 *     billboard that rolls with the head);
 *   - it gains presence through engine/xr/depth/cardDepth.js, the parts the
 *     power-up cards got in wave 6: a back plate in its frame colour that gives
 *     it thickness, and its glow set a real depth behind it;
 *   - it eases in over about a second instead of appearing.
 *
 * When the session ends every dressed card is given back exactly as the flat
 * spawner built it (glow at its flat depth, no plate, the camera billboard),
 * and nothing here runs again. Loaded only by engine/spawner.js through a
 * dynamic import that the desktop app never reaches (bridge.isHosted).
 * Nothing in the frame loop allocates.
 * ==========================================================================*/

import * as THREE from 'three';
import { addCardDepth, CARD_DEPTH } from '../depth/cardDepth.js';
import { XR_BUDGET } from '../../../shared/quality.js';

const C = XR_BUDGET.cards;
const FLAT_GLOW_Z = -0.06;   // spawner.js dressCard puts the glow here

/** How fast a card closes on the player (units a second) when the fall travels at v. The pace itself up to
 *  closeBase, then only a small part of anything faster, so a card is in view about as long at any speed. */
export function closingSpeed(v) {
  const s = Math.max(0, Number(v) || 0);
  return s <= C.closeBase ? s : C.closeBase + C.closeGain * (s - C.closeBase);
}

/** How fast a card rides down the tube with the fall (units a second) at travelled speed v. */
export function driftSpeed(v) {
  const s = Math.max(0, Number(v) || 0);
  return s - closingSpeed(s);
}

/** The depth between two cards in the card's own frame: wide early (heat 0), tighter deep (heat 1). */
export function cardGap(heat) {
  const h = Math.min(1, Math.max(0, Number(heat) || 0));
  return C.gapFar + (C.gapNear - C.gapFar) * h;
}

/** Seconds a card spends at or above `deg` degrees of view while it closes, for a card `w` wide on a seat
 *  `off` units off the line of sight, a half field of view `halfFov` (degrees), at travelled speed v. The
 *  model the numbers above were chosen with; the probe measures the real thing. */
export function secondsAbove(deg, v, { w = C.cardW, off = Math.hypot(C.lat, C.vert * 0.5), halfFov = 50 } = {}) {
  const far = w / (2 * Math.tan((deg * Math.PI / 180) / 2));
  const near = off / Math.tan(halfFov * Math.PI / 180);
  const close = closingSpeed(v);
  return close > 0 ? Math.max(0, far - near) / close : Infinity;
}

/**
 * The headset carrier for one spawner. layout = the tube layout (spine, loopDepth); xr = the session object
 * (presenting is read live). Returns the verbs the spawner calls; every one is a no-op on a card it did not seat.
 */
export function createWallCardsXR({ layout, xr }) {
  const spine = layout && layout.spine;
  const loop = (layout && (layout.loopDepth || layout.totalDepth)) || 1000;
  const UP = new THREE.Vector3(0, 1, 0);
  const pos = new THREE.Vector3(), tan = new THREE.Vector3(), bin = new THREE.Vector3(), nor = new THREE.Vector3();
  const pa = new THREE.Vector3(), pb = new THREE.Vector3();
  const head = new THREE.Vector3(), toHead = new THREE.Vector3(), face = new THREE.Vector3();
  const ax = new THREE.Vector3(), ay = new THREE.Vector3(), m4 = new THREE.Matrix4();
  const F = { pos, tangent: tan, normal: nor, binormal: bin };
  let side = 1;
  let v = 0, lastDepth = null;

  // The spine frame at a depth, written into the scratch above (tunnel.js frameAt allocates four vectors a call).
  function frameAt(depth) {
    if (!spine) {
      const f = layout.frameAtDepth(depth);
      pos.copy(f.pos); tan.copy(f.tangent); nor.copy(f.normal); bin.copy(f.binormal);
      return F;
    }
    const u = (((depth / loop) % 1) + 1) % 1;
    const d = 0.0001;
    spine.getPoint(u, pos);
    spine.getPoint((u + 1 - d) % 1, pa);
    spine.getPoint((u + d) % 1, pb);
    tan.subVectors(pb, pa).normalize();
    bin.crossVectors(tan, UP);
    if (bin.lengthSq() < 1e-5) bin.set(1, 0, 0);
    bin.normalize();
    nor.crossVectors(bin, tan).normalize();
    return F;
  }

  /** Feed the fall's depth once a frame; returns how far a seated card drifts this frame. A jump (a rebase,
   *  a teleport) keeps the last speed instead of reading as a burst. */
  function step(camDepth, dt) {
    if (lastDepth != null && dt > 0) {
      const dd = camDepth - lastDepth;
      if (dd >= 0 && dd < 150 * dt) v += (dd / dt - v) * Math.min(1, dt * 4);
    }
    lastDepth = camDepth;
    return driftSpeed(v) * dt;
  }

  /** Give a freshly spawned conveyor card its headset seat, its size and its depth parts. */
  function seat(rec) {
    if (!rec || rec.xrSeat || !rec.group) return;
    side = -side;
    rec.xrSeat = {
      side,
      lat: C.lat + (Math.random() * 2 - 1) * C.latJitter,
      vert: (Math.random() * 2 - 1) * C.vert,
      fade: 0, depthParts: null,
    };
    if (rec.contentMat || rec.kind === 'video' || rec.kind === 'image') dress(rec);
    place(rec);
  }

  function dress(rec) {
    const g = rec.group, s = rec.xrSeat;
    if (!s || s.depthParts || g.children.length < 3) return;
    const glow = g.children[0], frame = g.children[1];
    const frameColor = frame && frame.material && frame.material.color ? frame.material.color.getHex() : 0xffffff;
    s.depthParts = addCardDepth(THREE, { group: g, w: 1, h: 1, frameColor, glow });
    s.depthParts.show(true, 0);
  }

  /** Put a seated card on its seat at its (drifting) depth. */
  function place(rec) {
    const s = rec.xrSeat;
    if (!s) return;
    const f = frameAt(rec.depth);
    rec.group.position.copy(f.pos).addScaledVector(f.binormal, s.side * s.lat).addScaledVector(f.normal, s.vert);
  }

  /** Upright in the tube, turned most of the way toward the head: k of the way from facing straight back up the
   *  tube to facing the head, k growing from turnFar to turnNear as the card closes in. */
  function turn(rec, camera) {
    const s = rec.xrSeat;
    if (!s) return;
    const f = frameAt(rec.depth);
    head.setFromMatrixPosition(camera.matrixWorld);
    toHead.subVectors(head, rec.group.position);
    const dist = toHead.length();
    if (dist < 1e-4) return;
    toHead.multiplyScalar(1 / dist);
    const near = Math.min(1, Math.max(0, (C.turnFarDist - dist) / (C.turnFarDist - C.turnNearDist)));
    const k = C.turnFar + (C.turnNear - C.turnFar) * near;
    face.copy(f.tangent).multiplyScalar(-(1 - k)).addScaledVector(toHead, k).normalize();
    ax.crossVectors(f.normal, face);
    if (ax.lengthSq() < 1e-6) return;
    ax.normalize();
    ay.crossVectors(face, ax);
    m4.makeBasis(ax, ay, face);
    rec.group.quaternion.setFromRotationMatrix(m4);
  }

  /** Per frame on a seated card: the ease-in once it has pixels, and the plate following the picture's size. */
  function tick(rec, dt) {
    const s = rec.xrSeat;
    if (!s) return;
    if (!s.depthParts && (rec.contentMat || rec.kind === 'image' || rec.kind === 'video')) dress(rec);
    const g = rec.group;
    const content = g.children[2];
    if (s.depthParts && content) s.depthParts.plate.scale.set(content.scale.x, content.scale.y, 1);
    if (!g.visible) return;
    const owned = !rec.fadeMats && !rec.melting && !rec.isSpotlight && rec.contentMat;
    if (s.fade < 1 && !owned && rec.contentMat) {
      // taken over mid ease-in (the stage, a melt): end the ease-in at once, the new owner fades it from full
      rec.contentMat.color.setScalar(1);
      s.fade = 1;
      if (s.depthParts) s.depthParts.show(true, 1);
      return;
    }
    if (s.fade < 1) {
      // The picture lights up from dark (its colour, not its opacity: the content plane keeps its alpha test,
      // so no shader is swapped and nothing re-sorts mid-fall) while its frame and glow fade in.
      s.fade = Math.min(1, s.fade + dt / C.fadeIn);
      const e = s.fade * s.fade * (3 - 2 * s.fade);
      if (owned) {
        rec.contentMat.color.setScalar(e);
        for (const m of rec.dressedMats || []) m.opacity = e;
      }
      if (s.depthParts) s.depthParts.show(true, e);
    } else if (s.depthParts && !owned && rec.fadeMats) {
      // another fade (spotlight end, melt) owns the card now: the plate follows it
      s.depthParts.show(true, rec.fadeMats[0] ? rec.fadeMats[0].opacity : 1);
    }
  }

  /** Hand a card back to the flat spawner exactly as it built it. */
  function release(rec) {
    const s = rec && rec.xrSeat;
    if (!s) return;
    rec.xrSeat = null;
    const g = rec.group;
    if (s.depthParts) {
      s.depthParts.show(false, 0);
      s.depthParts.dispose();
      if (g.children[0]) g.children[0].position.z = FLAT_GLOW_Z;
    }
    if (s.fade < 1 && rec.contentMat) {
      rec.contentMat.color.setScalar(1);
      if (!rec.fadeMats) for (const m of rec.dressedMats || []) m.opacity = 1;
    }
  }

  return {
    presenting: () => !!(xr && xr.presenting),
    step, seat, place, turn, tick, release,
    speed: () => v,
    resetSpeed: () => { lastDepth = null; },
  };
}

export { CARD_DEPTH };
