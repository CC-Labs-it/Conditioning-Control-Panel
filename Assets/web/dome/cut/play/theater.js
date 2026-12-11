/* ============================================================================
 * dome/cut/play/theater.js - theater mode 'bubbles' and the gaze (round 9,
 * lane STAGE, contract ROUND 9). Pure: no three.js, no DOM.
 *
 * The owner: "videos + the effect bubbles (that you can pop with the gaze or
 * shooting at them) limiting to glitchbubble, subliminal, spiral, so no flash
 * bubble", and of a bubble nobody pops: "Go off softly".
 *
 *   thinPlan   the plan in force cut down to THEATER.kinds, one bubble every
 *              THEATER.everyBeats beats (half that in a drop); with no plan
 *              ownTheater deals the same from the live beat.
 *   placeClear a theater bubble's place moved so its whole way (from the
 *              video's face to the edge) stays out of the rest cone
 *              (THEATER.restConeDeg) round where the head has been resting:
 *              looking at the video never pops anything.
 *   gazeStep   the dwell: the head's forward ray (the pointer on the flat
 *              page) on a bubble's own disc for THEATER.gazeDwellS pops it;
 *              a dwell arms only when the head MOVED onto the bubble (by
 *              THEATER.gazeArmDeg in the last GAZE.armS), never when a bubble
 *              slid under a still head; it reopens when the head leaves; no
 *              dwell counts while an effect covers the view.
 *   createAim  the head's (or pointer's) direction over the last moments: how
 *              far it moved, and where it has been resting.
 * ==========================================================================*/

import { THEATER, PLAY, beatCount, beatTime } from '../core/contract.js';

const DEG = Math.PI / 180;
const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);
export const GAZE = Object.freeze({
  armS: 0.5,           // the head's move onto a bubble is measured over this long
  restTauS: 1.6,       // where the head rests: its direction eased over this long
  reopenK: 2,          // a dwell empties this many times faster than it fills when the head leaves
  dotDeg: 10,          // the soft head dot shows only while a bubble is this near the head's line
  ringOpen: 2.2,       // the ring's size (a share of the bubble's) with nothing dwelt, closing to 1 when full
});
/** The most a theater bubble's effect may play at (its strength), so it stays under THEATER.bandCap of the view. */
export const THEATER_CAP = THEATER.bandCap / 0.8;

/** Whether t falls in a drop of the grid's sections (kind 'drop'). */
export function inDrop(grid, t) {
  const s = grid && Array.isArray(grid.sections) ? grid.sections : [];
  let hit = null;
  for (const x of s) { if (x && x.t <= t + 1e-6) hit = x; else break; }
  return !!(hit && hit.kind === 'drop');
}
/** The beats a theater bubble waits after the last one at t: THEATER.everyBeats, half that in a drop. */
export const gapBeats = (grid, t) => (inDrop(grid, t) ? Math.max(1, THEATER.everyBeats / 2) : THEATER.everyBeats);

/**
 * The plan in force thinned for 'bubbles': bubbles of THEATER.kinds only (cards, flash bubbles and anything else
 * dropped), one every gapBeats beats, measured on the grid by each entry's popAt. Returns new entries sorted by at,
 * each with its kind. Pure.
 */
export function thinPlan(plan, grid) {
  const out = [];
  if (!Array.isArray(plan)) return out;
  const list = plan.filter((e) => e && e.type !== 'card' && THEATER.kinds.includes(e.kind) && Number.isFinite(Number(e.popAt)))
    .slice().sort((a, b) => a.popAt - b.popAt);
  let last = -Infinity;
  for (const e of list) {
    const n = beatCount(grid, Number(e.popAt) + 1e-3) - 1;
    if (n - last < gapBeats(grid, e.popAt)) continue;
    last = n;
    out.push({ ...e, cards: [] });
  }
  return out.sort((a, b) => a.at - b.at);
}

/** The next theater bubble from the live beat when there is no plan: the beat gapBeats after B, the kinds in turn. */
export function ownTheater(grid, B, i = 0) {
  const popAt = beatTime(grid, B);
  if (popAt == null) return null;
  const kind = THEATER.kinds[((i % THEATER.kinds.length) + THEATER.kinds.length) % THEATER.kinds.length];
  const side = i % 2 ? -1 : 1;
  return { type: 'bubble', kind, at: popAt - PLAY.leadS, popAt, az: side * (16 + 10 * ((i * 7) % 3)), el: 6 + 6 * ((i * 5) % 3), cards: [],
    beat: B, next: B + gapBeats(grid, popAt) };
}

/** Degrees between two directions given as { az, el } (great circle). */
export function angleBetween(a, b) {
  const ca = Math.cos(a.el * DEG), cb = Math.cos(b.el * DEG);
  const ax = ca * Math.sin(a.az * DEG), ay = Math.sin(a.el * DEG), az = -ca * Math.cos(a.az * DEG);
  const bx = cb * Math.sin(b.az * DEG), by = Math.sin(b.el * DEG), bz = -cb * Math.cos(b.az * DEG);
  return Math.acos(clamp(ax * bx + ay * by + az * bz, -1, 1)) / DEG;
}
/** A direction { x, y, z } (field, -Z ahead) as { az, el } in degrees. */
export function dirDeg(d) {
  const L = Math.hypot(d.x, d.y, d.z) || 1;
  return { az: Math.atan2(d.x, -d.z) / DEG, el: Math.asin(clamp(d.y / L, -1, 1)) / DEG };
}

/** The least angle (degrees) from rest to the way a bubble travels, from (az, el) to (to.az, to.el) as the eye sees it. */
export function pathGap(az, el, to, rest) {
  let best = Infinity;
  for (let i = 0; i <= 16; i++) {
    const u = i / 16;
    best = Math.min(best, angleBetween({ az: az + (to.az - az) * u, el: el + (to.el - el) * u }, rest));
  }
  return best;
}

/**
 * A theater bubble's place, moved so its whole way stays THEATER.restConeDeg (plus margin) from where the head rests.
 * edge(az, el) -> { az, el } is where the way ends (rules.js edgeOf). Tries the place itself, then sideways steps away
 * from the rest point, both sides, within limits; with none clear, the clearest. Returns { az, el, gap, moved }. Pure.
 */
export function placeClear(az, el, rest, edge, { cone = THEATER.restConeDeg, margin = 2, azMax = PLAY.spawnAzDeg, el0 = PLAY.spawnElDeg[0], el1 = PLAY.spawnElDeg[1] } = {}) {
  const need = cone + margin;
  const at = (a, e) => ({ az: clamp(a, -azMax, azMax), el: clamp(e, el0, el1) });
  const first = at(az, el);
  if (!rest) return { ...first, gap: Infinity, moved: false };
  let best = null;
  const tryOne = (p) => {
    const g = pathGap(p.az, p.el, edge(p.az, p.el), rest);
    if (!best || g > best.gap) best = { ...p, gap: g };
    return g >= need;
  };
  if (tryOne(first)) return { ...first, gap: best.gap, moved: false };
  const away = first.az >= rest.az ? 1 : -1;
  for (let s = 4; s <= 2 * azMax; s += 4) {
    for (const dir of [away, -away]) {
      for (const de of [0, 8, -8]) {
        const p = at(first.az + dir * s, first.el + de);
        if (tryOne(p)) return { ...p, gap: pathGap(p.az, p.el, edge(p.az, p.el), rest), moved: true };
      }
    }
  }
  return { az: best.az, el: best.el, gap: best.gap, moved: true };
}

/**
 * Whether a ray from o along unit d meets a ball of radius R at c: { hit, off } where off is how far (degrees, as seen
 * from o) the ray passes from the ball's edge (negative inside). Its own disc, with no forgiving cone. Pure.
 */
export function rayDisc(o, d, c, R) {
  const vx = c.x - o.x, vy = c.y - o.y, vz = c.z - o.z;
  const L = Math.hypot(vx, vy, vz) || 1e-6;
  const cos = clamp((vx * d.x + vy * d.y + vz * d.z) / L, -1, 1);
  const ang = Math.acos(cos) / DEG;
  const rad = Math.asin(clamp(R / L, 0, 1)) / DEG;
  return { hit: cos > 0 && ang <= rad, off: ang - rad, ang };
}

/** A fresh dwell record. */
export function makeGaze() { return { on: false, armed: false, dwell: 0, popped: false }; }
/**
 * One frame of a bubble's dwell. on: the head's ray is on its disc now; moved: degrees the head turned in the last
 * GAZE.armS; covered: an effect covers the view. Returns true the frame the dwell fills (pop it). Writes g. Pure.
 */
export function gazeStep(g, { on, moved, covered, dt }) {
  const step = Math.max(0, Number(dt) || 0);
  if (g.popped) return false;
  if (on) {
    if (!g.on) { g.on = true; g.armed = (Number(moved) || 0) >= THEATER.gazeArmDeg; }
    if (g.armed && !covered) g.dwell = Math.min(THEATER.gazeDwellS, g.dwell + step);
    if (g.dwell >= THEATER.gazeDwellS - 1e-9) { g.popped = true; return true; }
    return false;
  }
  g.on = false; g.armed = false;
  g.dwell = Math.max(0, g.dwell - step * GAZE.reopenK);
  return false;
}
/** How full a dwell is, 0..1 (the ring closes with it). */
export const gazeFill = (g) => clamp(g.dwell / THEATER.gazeDwellS, 0, 1);
/** The ring's size, a share of the bubble's: open with nothing dwelt, closed (1) when full. */
export const gazeRing = (g) => 1 + (GAZE.ringOpen - 1) * (1 - gazeFill(g));

/**
 * The head's (or the pointer's) direction over time: push({ az, el }, t) each frame; moved(t) the degrees it turned
 * over the last GAZE.armS; rest the direction eased over GAZE.restTauS (where it has been resting). Pure.
 */
export function createAim() {
  const hist = [];
  let rest = null;
  return {
    push(dir, t, dt = 0) {
      hist.push({ az: dir.az, el: dir.el, t });
      while (hist.length > 2 && hist[1].t <= t - GAZE.armS) hist.shift();
      if (!rest) rest = { az: dir.az, el: dir.el };
      else { const k = 1 - Math.exp(-Math.max(0, dt) / GAZE.restTauS); rest.az += (dir.az - rest.az) * k; rest.el += (dir.el - rest.el) * k; }
    },
    moved(t) {
      if (hist.length < 2) return 0;
      const now = hist[hist.length - 1];
      let m = 0;
      for (const h of hist) if (h.t >= t - GAZE.armS - 1e-6) m = Math.max(m, angleBetween(h, now));
      return m;
    },
    get rest() { return rest ? { ...rest } : null; },
    clear() { hist.length = 0; rest = null; },
  };
}
