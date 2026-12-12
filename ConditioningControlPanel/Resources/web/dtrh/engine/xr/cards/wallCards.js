/* ============================================================================
 * engine/xr/cards/wallCards.js - the wall pictures in the headset (VR wave 7, lane K;
 * bodies, the held card and the paddle added in wave 9, lane O).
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
 *   - wave 9: it is a solid object (engine/xr/cards/slab.js: a framed slab
 *     with lit sides and a back, in the finish the owner picks), and it
 *     arrives yawed 20 to 35 degrees off the line of sight, turning slowly as
 *     it passes, so its side face is in view for most of its life (family
 *     `slabs`; off it gets wave 7's back plate from engine/xr/depth/cardDepth.js
 *     and the plain turn);
 *   - it eases in over about a second instead of appearing.
 *
 * Wave 9 also carries the HELD card (engine/xr/cards/heldCard.js): it follows
 * the controller that grabbed it on a damped spring in the rig's frame, faces
 * the head, tilts into its motion and breathes (family `wobble`, option
 * `spring`), and it pops with its whole face (engine/xr/cards/paddle.js):
 * sweepHeld judges every bubble where the player sees the card cover it and
 * hands each one to the field's own paddleSweep. Let go, it stays where it was
 * let go (a parked seat: no drift, no seat) and the fall passes it.
 *
 * When the session ends every dressed card is given back exactly as the flat
 * spawner built it (glow at its flat depth, its frame quad, no body, the
 * camera billboard), and nothing here runs again. Loaded only by
 * engine/spawner.js through a dynamic import that the desktop app never
 * reaches (bridge.isHosted). Nothing in the frame loop allocates.
 * ==========================================================================*/

import * as THREE from 'three';
import { addCardDepth, CARD_DEPTH } from '../depth/cardDepth.js';
import { XR_BUDGET } from '../../../shared/quality.js';
import { makeSlab, slabsOn, currentFinish } from './slab.js';
import { createHoldBody, SPRING, SPRINGS, HOLD } from './heldCard.js';
import { PADDLE, coversFromHead, nudgeRect, outlineHalf } from './paddle.js';
import { familyOff, option, onOption } from '../switches.js';
import { localToPx } from '../field/shell.js';
import { createStand, standOn, rigUp } from './stand.js';

const C = XR_BUDGET.cards;
const FLAT_GLOW_Z = -0.06;   // spawner.js dressCard puts the glow here
const D2R = Math.PI / 180;

/** How a solid wall card turns so its thickness shows (wave 9; only while slabs are on). */
export const TURN = Object.freeze({
  yawMinDeg: 20,      // each card arrives yawed off the line of sight by at least this ...
  yawMaxDeg: 35,      // ... and at most this (picked once per card)
  swingDeg: 5,        // then turns slowly through this much each way as it passes ...
  swingHz: 0.045,     // ... over about 22 seconds a swing, so it never reads as a wobble
});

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
 * (presenting is read live); fieldOf = tests only, () => the headset field presenter (game/xrField.js), which
 * the page reaches by its own dynamic import. Returns the verbs the spawner calls; every one is a no-op on a
 * card it did not seat.
 */
export function createWallCardsXR({ layout, xr, fieldOf = null }) {
  const spine = layout && layout.spine;
  const loop = (layout && (layout.loopDepth || layout.totalDepth)) || 1000;
  const UP = new THREE.Vector3(0, 1, 0);
  const pos = new THREE.Vector3(), tan = new THREE.Vector3(), bin = new THREE.Vector3(), nor = new THREE.Vector3();
  const pa = new THREE.Vector3(), pb = new THREE.Vector3();
  const head = new THREE.Vector3(), toHead = new THREE.Vector3(), face = new THREE.Vector3();
  const ax = new THREE.Vector3(), ay = new THREE.Vector3(), m4 = new THREE.Matrix4(), rot = new THREE.Vector3();
  const F = { pos, tangent: tan, normal: nor, binormal: bin };
  let side = 1;
  let v = 0, lastDepth = null, lastDrift = 0, clock = 0;

  // wave 9: which families are on, and the owner's options (registered here, so the in-headset picker lists them
  // as soon as the page can present)
  const SLABS = slabsOn();
  const WOBBLE = !familyOff('wobble');
  if (SLABS) currentFinish();
  let preset = SPRING.soft;
  if (WOBBLE) {
    preset = SPRING[option('spring', SPRINGS, 'soft')] || SPRING.soft;
    onOption('spring', (val) => { if (SPRING[val]) preset = SPRING[val]; });
  }
  const dbg = (typeof window !== 'undefined' && window) ? (window.__dtrhSlab = {
    slabs: SLABS, wobble: WOBBLE, held: false, hand: null, source: null,
    covered: 0, sweeps: 0, popped: 0, defused: 0, flung: 0, haptics: 0,
    cmp: { frames: 0, both: 0, oldOnly: 0, newOnly: 0 },
  }) : null;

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
    if (dt > 0) clock += dt;
    lastDepth = camDepth;
    lastDrift = driftSpeed(v) * dt;
    return lastDrift;
  }

  /** A seat for a card, without moving it (the held card gets one where it is). */
  function makeSeat(rec) {
    side = -side;
    rec.xrSeat = {
      side,
      lat: C.lat + (Math.random() * 2 - 1) * C.latJitter,
      vert: (Math.random() * 2 - 1) * C.vert,
      fade: 0, depthParts: null, parked: false,
      // wave 9 (slabs only, so the wave 7 stream draws the same numbers when they are off)
      yaw: SLABS ? TURN.yawMinDeg + Math.random() * (TURN.yawMaxDeg - TURN.yawMinDeg) : 0,
      yawPh: SLABS ? Math.random() * Math.PI * 2 : 0,
    };
    if (rec.contentMat || rec.kind === 'video' || rec.kind === 'image') dress(rec);
  }

  /** Give a freshly spawned conveyor card its headset seat, its size and its depth parts. */
  function seat(rec) {
    if (!rec || rec.xrSeat || !rec.group) return;
    makeSeat(rec);
    place(rec);
  }

  function dress(rec) {
    const g = rec.group, s = rec.xrSeat;
    if (!s || s.depthParts || g.children.length < 3) return;
    const glow = g.children[0], frame = g.children[1], content = g.children[2];
    const frameColor = frame && frame.material && frame.material.color ? frame.material.color.getHex() : 0xffffff;
    if (SLABS) {
      // the body frames the picture and copies its fade and light at each draw; the flat frame quad stands down
      const slab = makeSlab(THREE, { group: g, mode: 'window', w: content.scale.x, h: content.scale.y, frameColor,
        follow: content.material || null });
      const frameWas = frame.visible;
      frame.visible = false;
      if (glow) glow.position.z = CARD_DEPTH.glowBackZ;
      s.depthParts = {
        slab, plate: slab.body,
        show() { /* the body follows its picture */ },
        size: (w, h) => slab.size(w, h),
        dispose() { slab.dispose(); frame.visible = frameWas; },
      };
      return;
    }
    const parts = addCardDepth(THREE, { group: g, w: 1, h: 1, frameColor, glow, slab: false });
    parts.size = (w, h) => parts.plate.scale.set(w, h, 1);
    s.depthParts = parts;
    s.depthParts.show(true, 0);
  }

  /** Put a seated card on its seat at its (drifting) depth. A parked card (let go from the hand) stays put. */
  function place(rec) {
    const s = rec.xrSeat;
    if (!s) return;
    if (s.parked) { rec.depth -= lastDrift; return; }   // undo the conveyor's drift: it hangs where it was let go
    const f = frameAt(rec.depth);
    rec.group.position.copy(f.pos).addScaledVector(f.binormal, s.side * s.lat).addScaledVector(f.normal, s.vert);
  }

  /** Upright in the tube, turned most of the way toward the head: k of the way from facing straight back up the
   *  tube to facing the head, k growing from turnFar to turnNear as the card closes in; a solid card then yaws
   *  TURN's few tens of degrees about its own upright so its side shows. */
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
    // wave 12: once the card is behind the head (falling away), it turns from facing back up the tube to facing
    // down it, so it still shows its picture to a player who turns round; a card ahead keeps its pose exactly
    const al = toHead.dot(f.tangent);
    const back = al <= -BEHIND.turnBand ? -1 : al >= BEHIND.turnBand ? 1 : smoothSign(al / BEHIND.turnBand);
    face.copy(f.tangent).multiplyScalar(back * (1 - k)).addScaledVector(toHead, k).normalize();
    if (SLABS && s.yaw) {
      // Rodrigues about the tube's up: mirrored left and right, so both walls show their inner side
      const psi = s.side * (s.yaw + TURN.swingDeg * Math.sin(clock * TURN.swingHz * 2 * Math.PI + s.yawPh)) * D2R;
      const c = Math.cos(psi), sn = Math.sin(psi), nd = f.normal.dot(face);
      rot.crossVectors(f.normal, face);
      face.multiplyScalar(c).addScaledVector(rot, sn).addScaledVector(f.normal, nd * (1 - c)).normalize();
    }
    ax.crossVectors(f.normal, face);
    if (ax.lengthSq() < 1e-6) return;
    ax.normalize();
    ay.crossVectors(face, ax);
    m4.makeBasis(ax, ay, face);
    rec.group.quaternion.setFromRotationMatrix(m4);
  }

  /** Per frame on a seated card: the ease-in once it has pixels, and the body following the picture's size. */
  function tick(rec, dt) {
    const s = rec.xrSeat;
    if (!s) return;
    if (!s.depthParts && (rec.contentMat || rec.kind === 'image' || rec.kind === 'video')) dress(rec);
    const g = rec.group;
    const content = g.children[2];
    if (s.depthParts && content) s.depthParts.size(content.scale.x, content.scale.y);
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

  // ---- the held card (wave 9) ---------------------------------------------------------------
  let held = null;                 // the card in the hand
  const body = createHoldBody();
  const hold = { src: null, hand: null, first: true, t: 0, source: null };
  const rigInv = new THREE.Matrix4(), rigPos = new THREE.Vector3(), rigQuat = new THREE.Quaternion(), rigScl = new THREE.Vector3();
  const ro = new THREE.Vector3(), rd = new THREE.Vector3(), tq = new THREE.Quaternion(), headL = new THREE.Vector3();
  const zA = new THREE.Vector3(), xA = new THREE.Vector3(), yA = new THREE.Vector3();
  const qL = new THREE.Quaternion(), qT = new THREE.Quaternion(), eul = new THREE.Euler();
  const tilt = { yaw: 0, pitch: 0, roll: 0 };
  const hp = new THREE.Vector3();

  /** The hand (xr.hands, when the session offers it) a pointer at world point p belongs to: the nearer tracked one. */
  function handNear(p) {
    const hands = xr && xr.hands;
    if (!hands) return null;
    let best = null, bd = Infinity;
    for (const name of ['left', 'right']) {
      const g = hands[name];
      if (!g || g.visible === false) continue;
      g.getWorldPosition(hp);
      const d = p ? hp.distanceToSquared(p) : (name === 'right' ? 0 : 1);
      if (d < bd) { bd = d; best = name; }
    }
    return best;
  }

  /** A grab began (spawner.js startGrab). grabCam = the camera the pick was cast from: the grabbing controller's
   *  own ray camera in the headset, or the game camera for a grab that came from no controller. */
  function holdStart(rec, grabCam) {
    if (!rec || !rec.group) return;
    held = rec;
    hold.src = grabCam || null; hold.hand = null; hold.first = true; hold.t = 0; hold.source = null;
    if (!rec.xrSeat) makeSeat(rec);
    else rec.xrSeat.parked = false;
    if (dbg) dbg.held = true;
  }

  /** Is this the card in the hand (the spawner then leaves its pose to hold())? */
  function isHeld(rec) { return !!rec && rec === held && !!rec.isGrabbed; }

  /**
   * Per frame on the held card (the spawner's isGrabbed branch): follow the grabbing controller's ray, else the
   * hand's grip, else the flat cursor ray (cursorRay, world), HOLD.distance out, on the spring; face the head;
   * tilt and breathe. camera = the game camera (the head's pose in the world). False = not ours (the flat lerp runs).
   */
  function holdStep(rec, dt, camera, cursorRay) {
    if (rec !== held || !xr || !xr.rig) return false;
    const rig = xr.rig;
    rig.matrixWorld.decompose(rigPos, rigQuat, rigScl);
    rigInv.copy(rig.matrixWorld).invert();
    // the source ray, in the world
    const handG = (xr.hands && hold.hand) ? xr.hands[hold.hand] : null;
    if (hold.src && hold.src !== camera) {
      ro.copy(hold.src.position); rd.set(0, 0, -1).applyQuaternion(hold.src.quaternion); hold.source = 'ray';
    } else if (xr.hands && (handG || handNear(null))) {
      const g = handG || xr.hands[handNear(null)];
      g.getWorldPosition(ro); g.getWorldQuaternion(tq); rd.set(0, 0, -1).applyQuaternion(tq); hold.source = 'hand';
    } else if (cursorRay) {
      ro.copy(cursorRay.origin); rd.copy(cursorRay.direction); hold.source = 'cursor';
    } else return false;
    if (hold.first && !hold.hand) hold.hand = handNear(hold.source === 'ray' ? ro : null);
    // into the rig's frame: the fall moves the rig, so the spring only ever feels the hand
    ro.applyMatrix4(rigInv);
    rd.transformDirection(rigInv);
    const tx = ro.x + rd.x * HOLD.distance, ty = ro.y + rd.y * HOLD.distance, tz = ro.z + rd.z * HOLD.distance;
    if (hold.first) {
      hp.copy(rec.group.position).applyMatrix4(rigInv);
      body.reset(hp.x, hp.y, hp.z);
      hold.first = false;
    }
    body.step(dt, tx, ty, tz, preset, !WOBBLE);
    hold.t += Math.max(0, dt);
    // face the head, upright in the rig, then tilt into the motion
    headL.copy(camera.position).applyMatrix4(rigInv);
    zA.set(headL.x - body.x, headL.y - body.y, headL.z - body.z);
    if (zA.lengthSq() < 1e-8) zA.set(0, 0, 1);
    zA.normalize();
    xA.crossVectors(UP, zA);
    if (xA.lengthSq() < 1e-6) xA.set(1, 0, 0);
    xA.normalize();
    yA.crossVectors(zA, xA);
    body.tilt(xA.x, xA.y, xA.z, yA.x, yA.y, yA.z, hold.t, tilt, !WOBBLE);
    m4.makeBasis(xA, yA, zA);
    qL.setFromRotationMatrix(m4);
    qT.setFromEuler(eul.set(tilt.pitch, tilt.yaw, tilt.roll, 'YXZ'));
    qL.multiply(qT);
    rec.group.position.set(body.x, body.y, body.z).applyMatrix4(rig.matrixWorld);
    rec.group.quaternion.copy(rigQuat).multiply(qL);
    tick(rec, dt);
    if (dbg) { dbg.held = true; dbg.hand = hold.hand; dbg.source = hold.source; }
    return true;
  }

  /** The hand let go (spawner.js releaseGrab): the card stays where it is, solid, and the fall passes it. */
  function letGo(rec) {
    if (rec === held) held = null;
    if (rec && rec.xrSeat) rec.xrSeat.parked = true;
    if (dbg) dbg.held = false;
  }

  // ---- the paddle (wave 9) --------------------------------------------------------------------
  let fieldHandle = null, fieldLoad = null;
  function fieldNow() {
    if (fieldOf) return fieldOf();
    if (!fieldLoad) {
      fieldLoad = import('../../../game/xrField.js').then((m) => m.autoInstall()).then((h) => { fieldHandle = h; }).catch(() => { /* no field: the flat rect stays */ });
    }
    return fieldHandle && typeof fieldHandle.field === 'function' ? fieldHandle.field() : null;
  }
  let meshField = null, meshCache = new WeakMap();
  function meshOf(f, b) {
    if (meshField !== f) { meshField = f; meshCache = new WeakMap(); }
    let m = meshCache.get(b);
    if (!m) {
      const pl = typeof f.placeOf === 'function' ? f.placeOf(b) : null;   // one small object a bubble, once
      m = pl && pl.mesh;
      if (m) meshCache.set(b, m);
    }
    return m || null;
  }
  const waitUntil = new WeakMap();
  let coveredNow = new Set(), coveredPrev = new Set();
  const inv = new THREE.Matrix4(), rootInv = new THREE.Matrix4();
  const hL = new THREE.Vector3(), pL = new THREE.Vector3(), cL = new THREE.Vector3();
  const faceM = { x: 0, y: 0 }, cpx = { x: 0, y: 0 }, view = { w: 0, h: 0 };
  const rect = { left: 0, right: 0, top: 0, bottom: 0 };
  const tally = { popped: 0, defused: 0, flung: 0 };

  /**
   * The held card's paddle in the headset. field = the run's chaos field (its paddleSweep), oldRect = the flat
   * rect (debug comparison only). Returns { popped, defused, flung } (one reused object), or null when the
   * headset cannot judge yet (no field presenter): the flat rect then answers as before.
   */
  function sweepHeld(rec, camera, field, oldRect) {
    if (rec !== held || !field || typeof field.paddleSweep !== 'function') return null;
    const f = fieldNow();
    if (!f || !f.mounted || !f.port || !f.root || !f.port.live) return null;
    const content = rec.group.children[2];
    if (!content) return null;
    content.updateWorldMatrix(true, false);
    inv.copy(content.matrixWorld).invert();
    const e = content.matrixWorld.elements;
    const sx = Math.hypot(e[0], e[1], e[2]), sy = Math.hypot(e[4], e[5], e[6]);
    const s = rec.xrSeat;
    const slab = s && s.depthParts && s.depthParts.slab;
    if (slab) slab.face(faceM); else { faceM.x = sx / 2; faceM.y = sy / 2; }
    const halfX = outlineHalf(faceM.x, sx), halfY = outlineHalf(faceM.y, sy);
    hL.copy(camera.position).applyMatrix4(inv);
    // the card's centre in field px (for the fling's direction): its direction from the field's origin
    f.root.updateWorldMatrix(true, false);
    rootInv.copy(f.root.matrixWorld).invert();
    cL.setFromMatrixPosition(content.matrixWorld).applyMatrix4(rootInv);
    const vw = f.port.view(view);
    localToPx(cL.x, cL.y, cL.z, vw.w, vw.h, cpx);
    tally.popped = 0; tally.defused = 0; tally.flung = 0;
    const swap = coveredPrev; coveredPrev = coveredNow; coveredNow = swap; coveredNow.clear();
    let covered = 0, calls = 0, brushed = false, both = 0, oldOnly = 0, newOnly = 0;
    for (const b of f.port.live) {
      if (!b || b.state !== 'live') continue;
      const m = meshOf(f, b);
      let hit = false;
      if (m && m.visible !== false) {
        pL.setFromMatrixPosition(m.matrixWorld).applyMatrix4(inv);
        hit = coversFromHead(hL.x, hL.y, hL.z, pL.x, pL.y, pL.z, halfX, halfY);
      }
      if (oldRect) {
        const inOld = b.x >= oldRect.left && b.x <= oldRect.right && b.y >= oldRect.top && b.y <= oldRect.bottom;
        if (inOld && hit) both++; else if (inOld) oldOnly++; else if (hit) newOnly++;
      }
      if (!hit) continue;
      covered++;
      coveredNow.add(b);
      if (!coveredPrev.has(b)) brushed = true;
      const next = waitUntil.get(b);
      if (next != null && clock < next) continue;
      if (calls >= PADDLE.maxCalls) continue;
      calls++;
      const r = field.paddleSweep(nudgeRect(b.x, b.y, cpx.x, cpx.y, rect));
      const n = r ? (r.popped || 0) + (r.defused || 0) + (r.flung || 0) : 0;
      if (r) { tally.popped += r.popped || 0; tally.defused += r.defused || 0; tally.flung += r.flung || 0; }
      waitUntil.set(b, clock + (n > 0 ? PADDLE.graceMs : PADDLE.retryMs) / 1000);
    }
    const acted = tally.popped + tally.defused + tally.flung;
    if ((acted > 0 || brushed) && xr && typeof xr.haptic === 'function') {
      try { xr.haptic(hold.hand || 'both', PADDLE.hapticIntensity, PADDLE.hapticMs); if (dbg) dbg.haptics++; } catch (err) { /* a pulse must never break the frame */ }
    }
    if (dbg) {
      dbg.covered = covered; dbg.sweeps++;
      dbg.popped += tally.popped; dbg.defused += tally.defused; dbg.flung += tally.flung;
      if (oldRect) { dbg.cmp.frames++; dbg.cmp.both += both; dbg.cmp.oldOnly += oldOnly; dbg.cmp.newOnly += newOnly; }
    }
    return tally;
  }

  /** Hand a card back to the flat spawner exactly as it built it. */
  // ---- wave 12: pictures fall away behind (an admin: "watch them fall away behind") ----
  const lingering = new Set();
  const fallAwayOn = !familyOff('fallaway');
  /** A seated still picture may linger behind; a clip or a loop keeps the old line (its decoder is wanted ahead). */
  const lingerable = (rec) => fallAwayOn && !!rec && rec.kind === 'image' && !rec.videoEl && !rec.loopEl && !rec.gifAnim
    && !rec.pickup && !rec.isSpotlight && !rec.melting && !!rec.contentMat;
  /**
   * How far behind the head this seated card may go before it leaves (the spawner's despawn line), in its own units.
   * A still that passes the old line while fewer than BEHIND.maxLinger linger keeps falling away to BEHIND.keepM.
   */
  function behindM(rec, camDepth) {
    if (lingering.has(rec)) return BEHIND.keepM;
    if (!lingerable(rec) || camDepth - rec.depth < C.despawnBehind || lingering.size >= BEHIND.maxLinger) return C.despawnBehind;
    lingering.add(rec);
    return BEHIND.keepM;
  }
  /** The opacity of a lingering card: full, then eased out over its last BEHIND.fadeM; null for a card not lingering. */
  function lingerFade(rec, camDepth) {
    if (!lingering.has(rec)) return null;
    return behindFade(camDepth - rec.depth);
  }

  function release(rec) {
    lingering.delete(rec);
    if (rec === held) { held = null; if (dbg) dbg.held = false; }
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

  // wave 10 (lane F): a veil plane (the spawner's full-bore wash the fall passes through) fades out over its last
  // metre and a half before the eye instead of being cut by the near plane; 1 with ?off=flashfix (the old layering)
  const _vn = new THREE.Vector3(), _vp = new THREE.Vector3();
  const veilFadeOn = !familyOff('flashfix');
  function veilFade(mesh, camera) {
    if (!veilFadeOn || !mesh || !camera) return 1;
    _vn.set(0, 0, 1).applyQuaternion(mesh.quaternion);            // the plane's normal (it faces down the tube)
    const d = Math.abs(_vp.subVectors(camera.position, mesh.position).dot(_vn));
    return veilNearFade(d);
  }

  // wave 10 (lane F): a card the spawner billboards outside a seat (a pickup, the spotlight stage) stands in the
  // world, facing the head's position with the player's up kept, eased (stand.js). False with ?off=billboard: the
  // spawner then copies the head's rotation as before.
  let stander = null;
  const _sUp = new THREE.Vector3();
  function stand(group, camera, dt) {
    if (!standOn()) return false;
    if (!stander) stander = createStand(THREE);
    group.quaternion.copy(stander.face(group, camera.position, rigUp(xr && xr.rig, _sUp), dt));
    return true;
  }

  return {
    presenting: () => !!(xr && xr.presenting),
    step, seat, place, turn, tick, release, stand, veilFade, behindM, lingerFade,
    get lingering() { return lingering.size; },
    holdStart, hold: holdStep, isHeld, letGo, sweepHeld,
    speed: () => v,
    resetSpeed: () => { lastDepth = null; },
  };
}

export { CARD_DEPTH };

/**
 * Wave 12: a still picture that passes the head keeps falling away behind it, seen if the player turns round, to
 * keepM units behind, fading over its last fadeM; at most maxLinger at once, and a lingering card never counts
 * against the live card budget (the spawner's gate), so the cards ahead come as before. A card is about three draws
 * (glow, picture, body), culled while out of view: at most nine more draws, only while the player looks back, and
 * a 3.2 m card spans 30 degrees at 6 m and under 13 at 15 m. turnBand is the width (in cos of the angle off the
 * tube) of the turn from facing up the tube to facing down it as the card goes by. ?off=fallaway: gone at 6 units.
 */
export const BEHIND = Object.freeze({ keepM: 24, fadeM: 8, maxLinger: 3, turnBand: 0.35 });
/** A lingering card's opacity `past` units behind the head (1 until keepM - fadeM, then eased to 0 at keepM). */
export function behindFade(past) {
  const u = (Number(past) - (BEHIND.keepM - BEHIND.fadeM)) / BEHIND.fadeM;
  if (!(u > 0)) return 1;
  if (u >= 1) return 0;
  return 1 - u * u * (3 - 2 * u);
}
/** -1 to 1, eased (a smoothstep of x from -1 to 1). */
function smoothSign(x) {
  const u = Math.max(0, Math.min(1, (x + 1) / 2));
  return 2 * (u * u * (3 - 2 * u)) - 1;
}

/** Wave 10: a veil plane's opacity factor at `d` metres from the eye: 1 from VEIL_NEAR.startM out, 0 at endM (just past the near plane), eased between. */
export const VEIL_NEAR = Object.freeze({ startM: 1.5, endM: 0.15 });
export function veilNearFade(d) {
  const u = (Number(d) - VEIL_NEAR.endM) / (VEIL_NEAR.startM - VEIL_NEAR.endM);
  if (!(u > 0)) return 0;
  if (u >= 1) return 1;
  return u * u * (3 - 2 * u);
}
