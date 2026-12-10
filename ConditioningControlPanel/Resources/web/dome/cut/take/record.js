/* ============================================================================
 * dome/cut/take/record.js - the record page's pure rules (lane TAKE, round 5):
 * where a press aimed, what it records, when both grips have been held long
 * enough to stop, what the take sent to the PC holds, and the two addresses
 * the page offers once it is saved. No three.js, no DOM: node tests import it.
 * ==========================================================================*/

import { TAKE_FORMAT, kindOf } from './level.js';

export const RECORD = Object.freeze({
  aimR: 4.2,          // a press's aim is read where its ray meets this sphere round the seated eye (where targets appear)
  stopHoldS: 1,       // both grips held this long stop the take early
  markS: 0.6,         // a press's mark of light fades over this
});

const DEG = 180 / Math.PI;
const round = (v, d = 3) => { const m = 10 ** d; return Math.round(v * m) / m; };

/**
 * Where a ray from o along d (field metres, d need not be unit) meets the sphere of radius r round the seated eye,
 * as { az, el } in degrees about straight ahead (+az right, +el up) and the point { x, y, z }. null for a ray that
 * starts outside the sphere and misses it.
 */
export function aimOf(o, d, r = RECORD.aimR, out = { az: 0, el: 0, point: { x: 0, y: 0, z: 0 } }) {
  const L = Math.hypot(d.x, d.y, d.z) || 1;
  const dx = d.x / L, dy = d.y / L, dz = d.z / L;
  const b = o.x * dx + o.y * dy + o.z * dz;
  const c = o.x * o.x + o.y * o.y + o.z * o.z - r * r;
  const disc = b * b - c;
  if (disc < 0) return null;
  const s = -b + Math.sqrt(disc);
  if (s < 0) return null;
  const x = o.x + dx * s, y = o.y + dy * s, z = o.z + dz * s;
  out.point.x = x; out.point.y = y; out.point.z = z;
  out.az = Math.atan2(x, -z) * DEG;
  out.el = Math.atan2(y, Math.hypot(x, z)) * DEG;
  return out;
}

/** The button name a take records for the session's 'button' event: the left hand's face buttons are X and Y. */
export function faceButton(hand, name) {
  if (name !== 'a' && name !== 'b') return null;
  return hand === 'left' ? (name === 'a' ? 'x' : 'y') : name;
}

/** One press as the take records it: { t, hand, button, az, el }, or null for a button nobody mapped. */
export function makeTap(t, hand, button, aim) {
  const tap = { t: round(t), hand, button, az: aim ? round(aim.az, 2) : null, el: aim ? round(aim.el, 2) : null };
  return kindOf(tap) ? tap : null;
}

/** The counts per kind of a list of presses. */
export function countTaps(taps) {
  const c = { bubble: 0, card: 0, word: 0 };
  for (const p of taps || []) { const k = kindOf(p); if (k) c[k]++; }
  return c;
}

/**
 * The take the page posts: `cut-take/1` { format, video, length, taps, grid: { bpm, offset } }, and round 8 (lane
 * OVER) over: { level: 'track', catalogue } when it was recorded over a catalogue level (overOfLevel).
 */
export function buildTake({ video, length, taps, grid, over = null }) {
  const g = grid || {};
  const take = {
    format: TAKE_FORMAT, video: String(video), length: round(Math.max(0, Number(length) || 0)),
    taps: (taps || []).slice(),
    grid: { bpm: Number(g.bpm) || 100, offset: g.beats && g.beats.length ? g.beats[0] : (Number(g.offset) || 0) },
  };
  if (over && over.level) take.over = { level: over.level, catalogue: over.catalogue || null };
  return take;
}

/**
 * Round 8 (lane OVER): what a take is recorded over. overdub: cut.overdub; level: cut.level as loaded. A catalogue
 * level (a hand level whose handInfo says from 'track') under overdub: { level: 'track', catalogue }; else null (the
 * take works as any take).
 */
export function overOfLevel(overdub, level) {
  if (!overdub || !level || !level.hand || !level.handInfo || level.handInfo.from !== 'track') return null;
  const c = level.handInfo.catalogue;
  return { level: 'track', catalogue: typeof c === 'string' && /^[0-9a-zA-Z-]{1,48}$/.test(c) ? c : null };
}

/** Both grips held: step(dt, leftDown, rightDown) returns true once, the frame the hold reaches RECORD.stopHoldS. */
export function createGripStop(holdS = RECORD.stopHoldS) {
  let held = 0, fired = false;
  return {
    step(dt, left, right) {
      if (!(left && right)) { held = 0; fired = false; return false; }
      held += Math.max(0, Number(dt) || 0);
      if (!fired && held >= holdS) { fired = true; return true; }
      return false;
    },
    get held() { return held; },
  };
}

/**
 * Round 6 (lane TUNE): where the count card hangs when a portrait video, and the hud at its foot, came down dropDeg
 * degrees (haze/bus.js heartDropDeg): as much lower, and nearer by what keeps it as high over the floor as it was, so
 * it never sinks into it. base { el, d } is its place with nothing lowered. Answers { el, d }. Pure.
 */
export function countSpot(base, dropDeg) {
  const drop = Number.isFinite(dropDeg) && dropDeg > 0 ? dropDeg : 0;
  const el = base.el - drop;
  if (!drop || base.el >= 0) return { el, d: base.d };
  const under = base.d * Math.sin(-base.el / DEG);           // how far under the eye it hung, metres
  return { el, d: Math.min(base.d, under / Math.sin(-el / DEG)) };
}

/** The length knob for a track's cap: null (the whole video) is 'full'. */
const lenOf = (capS) => (capS == null ? 'full' : String(capS));

/**
 * The address of "play it": the same page and video with the take's level (hand=1), no longer recording. Round 8: a
 * take over a catalogue level was merged into it, so hand=1 plays the merged level; over and level=track go.
 */
export function playItSearch(search, id, capS) {
  const q = new URLSearchParams(search || '');
  q.delete('record');
  q.delete('over');
  if (q.get('level') === 'track') q.delete('level');
  q.set('hand', '1');
  q.set('v', String(id));
  if (!q.has('len')) q.set('len', lenOf(capS));
  return '?' + q.toString();
}

/**
 * The address of "again": the same page and video, recording a fresh take. Round 8: over (a take recorded over a
 * catalogue level) records the next one over the same catalogue level (over=1&level=track, the catalogue file, never
 * his last merge); without it a blank take (both knobs go, since the picker sets them on the page's own knobs and
 * not always on the address).
 */
export function againSearch(search, id, capS, over = false) {
  const q = new URLSearchParams(search || '');
  q.delete('hand');
  q.set('record', '1');
  if (over) { q.set('over', '1'); q.set('level', 'track'); }
  else { q.delete('over'); if (q.get('level') === 'track') q.delete('level'); }
  q.set('v', String(id));
  if (!q.has('len')) q.set('len', lenOf(capS));
  return '?' + q.toString();
}
