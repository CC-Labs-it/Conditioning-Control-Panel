/* ============================================================================
 * engine/xr/cards/heldCard.js - the held card on a soft wrist, in the headset
 * only (VR wave 9, lane O).
 *
 * The owner: "the cards might wobble when we hold them for instance (so we
 * give the depth eff)". On the flat page a grabbed card is lerped to a point on
 * the cursor ray (engine/spawner.js update(), isGrabbed). In the headset the
 * card follows the controller that grabbed it on a damped spring: it lags the
 * hand a little, overshoots once and settles, tilts into its own motion (yaw
 * and pitch from its velocity, capped at 25 degrees, a trace of roll capped at
 * 3), and breathes with a slow sway of a degree or two when the hand is still.
 * Calmer and richer, never louder: nothing fast, nothing that reads as shake.
 *
 * Pure numbers, no THREE: engine/xr/cards/wallCards.js turns them into the
 * card's pose in the rig's frame, so the fall itself never enters the spring.
 * The spring is stepped exactly (the closed form of a damped oscillator toward
 * the target held over the step), so it is stable at any frame time, the
 * emulator's 10 frames a second included. Nothing here allocates per frame.
 * ==========================================================================*/

const D2R = Math.PI / 180;

/** The three feels the owner cycles in the headset (option `spring`), soft first. */
export const SPRING = Object.freeze({
  // the default: a soft wrist, one small overshoot (about 12 %), settled to 2 % in about 0.6 s
  soft: Object.freeze({ hz: 2.0, zeta: 0.55 }),
  // stiffer and better damped: a 4 % overshoot, settled in about 0.35 s, closest to the hand
  firm: Object.freeze({ hz: 2.6, zeta: 0.72 }),
  // slower and swingier: about a 23 % overshoot and a second swing, settled in about 1 s
  loose: Object.freeze({ hz: 1.45, zeta: 0.42 }),
});
export const SPRINGS = Object.freeze(['soft', 'firm', 'loose']);

/** Everything else about the held card's motion, frozen in one place. */
export const HOLD = Object.freeze({
  maxSpeed: 14,         // m/s the card itself may move: a pickup from across the tube glides in, never whips
  tiltPerMps: 6,        // degrees of yaw or pitch per m/s of the card's own sideways or vertical speed
  tiltCapDeg: 25,       // the tilt approaches this and never passes it (a soft tanh limit)
  rollPerMps: 1.2,      // degrees of bank per m/s of sideways speed (a trace, never a roll)
  rollCapDeg: 3,        // the bank never passes this
  swayYawDeg: 1.5,      // the idle breath: yaw this many degrees each way ...
  swayYawHz: 0.13,      // ... about eight times a minute
  swayPitchDeg: 1.0,    // and pitch this many ...
  swayPitchHz: 0.09,    // ... a little slower, so the two never line up into a nod
  distance: 4.6,        // metres out along the controller's ray (the flat card's GRAB_DIST, so its size in view is today's)
});

/** One axis of the damped spring stepped exactly over dt toward a target held still for the step. Writes out.x, out.v. */
export function springAxis(x, v, target, dt, p, out) {
  const w = 2 * Math.PI * p.hz, z = p.zeta;
  const x0 = x - target;
  if (!(dt > 0)) { out.x = x; out.v = v; return out; }
  const wd = w * Math.sqrt(Math.max(1e-6, 1 - z * z));
  const e = Math.exp(-z * w * dt), c = Math.cos(wd * dt), s = Math.sin(wd * dt);
  out.x = target + e * (x0 * c + ((v + z * w * x0) / wd) * s);
  out.v = e * (v * c - ((z * w * v + w * w * x0) / wd) * s);
  return out;
}

const softCap = (v, cap) => cap * Math.tanh(v / cap);

/**
 * The held card's body: a point on a spring in the rig's frame plus the tilt its velocity gives it.
 * reset(x, y, z) seeds it where the card is; step(dt, tx, ty, tz, preset, rigid) moves it toward the target;
 * tilt(rx, ry, rz, ux, uy, uz, t, out) gives yaw, pitch and roll (radians) for a card whose right and up axes
 * are (rx, ry, rz) and (ux, uy, uz).
 */
export function createHoldBody() {
  const b = { x: 0, y: 0, z: 0, vx: 0, vy: 0, vz: 0 };
  const o = { x: 0, v: 0 };
  b.reset = (x, y, z) => { b.x = x; b.y = y; b.z = z; b.vx = 0; b.vy = 0; b.vz = 0; };
  b.step = (dt, tx, ty, tz, preset, rigid) => {
    if (rigid || !preset) { b.x = tx; b.y = ty; b.z = tz; b.vx = 0; b.vy = 0; b.vz = 0; return b; }
    const px = b.x, py = b.y, pz = b.z;
    springAxis(b.x, b.vx, tx, dt, preset, o); b.x = o.x; b.vx = o.v;
    springAxis(b.y, b.vy, ty, dt, preset, o); b.y = o.x; b.vy = o.v;
    springAxis(b.z, b.vz, tz, dt, preset, o); b.z = o.x; b.vz = o.v;
    // the speed limit: neither the step nor the velocity may pass HOLD.maxSpeed
    const dx = b.x - px, dy = b.y - py, dz = b.z - pz;
    const step = Math.hypot(dx, dy, dz), cap = HOLD.maxSpeed * dt;
    if (dt > 0 && step > cap) { const k = cap / step; b.x = px + dx * k; b.y = py + dy * k; b.z = pz + dz * k; }
    const sp = Math.hypot(b.vx, b.vy, b.vz);
    if (sp > HOLD.maxSpeed) { const k = HOLD.maxSpeed / sp; b.vx *= k; b.vy *= k; b.vz *= k; }
    return b;
  };
  b.tilt = (rx, ry, rz, ux, uy, uz, t, out, rigid) => {
    if (rigid) { out.yaw = 0; out.pitch = 0; out.roll = 0; return out; }
    const vr = b.vx * rx + b.vy * ry + b.vz * rz;   // sideways speed, + to the card's right
    const vu = b.vx * ux + b.vy * uy + b.vz * uz;   // vertical speed, + up
    // into its motion: moving right the face turns right, moving up it turns up, and it banks a trace into a turn
    out.yaw = softCap(HOLD.tiltPerMps * vr, HOLD.tiltCapDeg) * D2R
      + HOLD.swayYawDeg * D2R * Math.sin(t * HOLD.swayYawHz * 2 * Math.PI);
    out.pitch = -softCap(HOLD.tiltPerMps * vu, HOLD.tiltCapDeg) * D2R
      + HOLD.swayPitchDeg * D2R * Math.sin(t * HOLD.swayPitchHz * 2 * Math.PI + 1.1);
    out.roll = -softCap(HOLD.rollPerMps * vr, HOLD.rollCapDeg) * D2R;
    // the sway rides on top of the capped tilt, so keep the sum under the cap too
    const cap = HOLD.tiltCapDeg * D2R;
    if (out.yaw > cap) out.yaw = cap; else if (out.yaw < -cap) out.yaw = -cap;
    if (out.pitch > cap) out.pitch = cap; else if (out.pitch < -cap) out.pitch = -cap;
    return out;
  };
  return b;
}
