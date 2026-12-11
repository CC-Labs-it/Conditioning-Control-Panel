/* ============================================================================
 * engine/xr/field/shell.js - the headset's play shell: where the bubble field's
 * screen rectangle sits in the world.
 *
 * The field (game/chaosField.js) runs in screen pixels, 0..innerWidth by
 * 0..innerHeight. In a headset that rectangle is laid on a patch of a sphere
 * centred on the rig origin (it lives in xr.rigLocked, so it rides the fall and
 * never follows the head; the player looks round the field with their own
 * neck). x maps to azimuth, y to elevation, one scale for both so a round
 * bubble stays round and every size keeps its proportion to the flat game.
 * The patch is as large as fits inside SHELL.widthDeg by SHELL.heightDeg,
 * centred SHELL.centreElevDeg below the horizon so the arms can rest.
 *
 * Frame: rigLocked local space, -Z ahead, +Y up, +X right; azimuth + to the
 * right, elevation + up. Every function here is pure and allocation free when
 * handed an `out` object.
 * ==========================================================================*/

/** The four numbers of the play shell. Change them here and nothing else. */
export const SHELL = Object.freeze({
  radiusM: 2.2,          // metres from the rig origin
  widthDeg: 110,         // the most the field may span across
  heightDeg: 70,         // the most it may span up and down
  centreElevDeg: -10,    // the patch centre, a little below the horizon
});

const D2R = Math.PI / 180;

/** Degrees of view one field pixel spans (one scale for x and y). */
export function degPerPx(w, h, shell = SHELL) {
  const ww = Math.max(1, w), hh = Math.max(1, h);
  return Math.min(shell.widthDeg / ww, shell.heightDeg / hh);
}

/** Field px -> { az, el } in radians. */
export function pxToAngles(x, y, w, h, out = {}, shell = SHELL) {
  const k = degPerPx(w, h, shell) * D2R;
  out.az = (x - w / 2) * k;
  out.el = shell.centreElevDeg * D2R - (y - h / 2) * k;
  return out;
}

/** { az, el } in radians -> field px. */
export function anglesToPx(az, el, w, h, out = {}, shell = SHELL) {
  const k = degPerPx(w, h, shell) * D2R;
  out.x = w / 2 + az / k;
  out.y = h / 2 - (el - shell.centreElevDeg * D2R) / k;
  return out;
}

/** A direction (az, el) at radius r -> a point in rigLocked space ({x, y, z} or a THREE.Vector3). */
export function anglesToLocal(az, el, r, out = {}) {
  const ce = Math.cos(el);
  out.x = r * ce * Math.sin(az);
  out.y = r * Math.sin(el);
  out.z = -r * ce * Math.cos(az);
  return out;
}

const _a = { az: 0, el: 0 };
/** Field px -> the point on the shell (rigLocked space); r defaults to the shell radius. */
export function pxToLocal(x, y, w, h, out = {}, r = SHELL.radiusM, shell = SHELL) {
  pxToAngles(x, y, w, h, _a, shell);
  return anglesToLocal(_a.az, _a.el, r, out);
}

/** A point in rigLocked space (any distance from the origin) -> field px along its direction. */
export function localToPx(px, py, pz, w, h, out = {}, shell = SHELL) {
  const len = Math.hypot(px, py, pz) || 1;
  const el = Math.asin(Math.max(-1, Math.min(1, py / len)));
  const az = Math.atan2(px, -pz);
  return anglesToPx(az, el, w, h, out, shell);
}

/**
 * Where a ray (origin o, unit direction d, both in rigLocked space) leaves the
 * sphere of radius r round the origin: the distance along the ray, or -1 when
 * it misses (an origin outside the sphere pointing away). From inside the
 * sphere (the player always is) this is the one forward hit.
 */
export function raySphere(ox, oy, oz, dx, dy, dz, r = SHELL.radiusM) {
  const b = ox * dx + oy * dy + oz * dz;
  const c = ox * ox + oy * oy + oz * oz - r * r;
  const disc = b * b - c;
  if (disc < 0) return -1;
  const s = Math.sqrt(disc);
  const t1 = -b - s, t2 = -b + s;
  if (t1 > 1e-6) return t1;
  if (t2 > 1e-6) return t2;
  return -1;
}

/** Metres a run of field px spans on the shell (the chord of its angle at radius r). */
export function pxToMetres(px, w, h, r = SHELL.radiusM, shell = SHELL) {
  const ang = px * degPerPx(w, h, shell) * D2R;
  return 2 * r * Math.sin(Math.min(Math.PI / 2, ang / 2));
}

/** Field px a text needs so it is at least minDeg tall on the shell. */
export function pxForDeg(minDeg, w, h, shell = SHELL) {
  return minDeg / degPerPx(w, h, shell);
}

/**
 * The rotation that turns a plane (normal +Z) at (az, el) to face the rig
 * origin with its up kept upright: Euler (el, -az, 0) in 'YXZ' order. Writes
 * into a THREE.Euler (or any object with set(x, y, z, order)).
 */
export function faceOrigin(az, el, euler) {
  euler.set(el, -az, 0, 'YXZ');
  return euler;
}
