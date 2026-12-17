/* ui/sky-layout.js - where the Renewal Sky's stars sit and how big each one may be drawn (owner 2026-12-01, from his
 * iPhone: "The bigger icon overlap, we gotta space this better ... have a swirling spiral instead, faint, around each
 * one node"). ui/prestige-sky.js asks these pure numbers; it never places a star itself. Pure, no DOM.
 *
 * Lanes run from the outer tip (t = 0) to the core (t = 1), the approved mockup's eight lanes with the same tips, core
 * and sweep. The spread (2026-12-01) walks each lane at an even pace (the mockup bunched the inner steps, EXP 0.82) and
 * sets each ending star further off its lane, between the steps it sits beside; the whole sky keeps its size, so a
 * desktop's view still fits it. Ids, order and every rule stay where they were: only x and y move. On top of that,
 * starScale holds each star's drawn size inside its room (a share of the gap to its nearest star), so no two stars,
 * spiral included, ever cover each other at any zoom, the phone's bigger floors too. */

/** The sky's curve: the mockup's tips, core and sweep with the spread's even pace and ending offsets. */
export const SKY_GEOM = Object.freeze({ R_OUT: 1000, R_IN: 250, CORE_R: 100, SWEEP: Math.PI * 1.12, EXP: 1, END_OFF: 0.18, END_MIX: 0.3 });

/** A star's faint spiral reaches this share of its radius R (in world units at its drawn scale): the whole footprint. */
export const SKY_RING = 0.8;
/** Each star may fill this share of the gap to its nearest neighbour (two halves never meet). */
export const SKY_GAP_SHARE = 0.48;

/** The curve for one sky: armR(t), armTh(lane, t), pos(lane, t), rNode(step), ringEdge(depth), endPos(i). */
export function skyGeometry(steps = 10, maxDepth = 10) {
  const g = SKY_GEOM, { R_OUT, R_IN, CORE_R, SWEEP, EXP, END_OFF, END_MIX } = g;
  const armR = (t) => (t < 0 ? R_OUT + -t * 900 : Math.max(CORE_R + 8, R_OUT - (R_OUT - R_IN) * Math.pow(t, EXP)));
  const armTh = (a, t) => (a * Math.PI) / 4 + SWEEP * t - Math.PI / 2;
  const pos = (a, t) => { const r = armR(t), th = armTh(a, t); return [Math.cos(th) * r, Math.sin(th) * r]; };
  const rNode = (k) => armR(k / (steps - 1));
  const ringEdge = (d) => (d >= maxDepth ? 0 : (rNode(d - 1) + rNode(d)) / 2);   // fog radius with d depths open
  // ending i sits between steps k - 1 and k + 1 of lane i % 8, a little off the lane so it never sits on it
  const endPos = (i) => {
    const a = i % 8, k = i < 8 ? 2 : 5, t = (k + 1) / (steps - 1);
    const r = rNode(k + 1) * END_MIX + rNode(k - 1) * (1 - END_MIX), th = armTh(a, t) + END_OFF;
    return [Math.cos(th) * r, Math.sin(th) * r];
  };
  return { ...g, armR, armTh, pos, rNode, ringEdge, endPos };
}

/** Every star of a sky as { id, kind: 'big' | 'small' | 'end', x, y, R }, lanes first then endings (the sky's order). */
export function skyPoints(geom, lanes, endings, steps = 10) {
  const out = [];
  lanes.forEach((lane, a) => lane.stars.forEach((st, k) => {
    const [x, y] = geom.pos(a, k / (steps - 1)), big = k % 3 === 0;
    out.push({ id: st.id, kind: big ? 'big' : 'small', x, y, R: big ? 56 : 28 });
  }));
  endings.forEach((e, i) => { const [x, y] = geom.endPos(i); out.push({ id: e.id, kind: 'end', x, y, R: 32 }); });
  return out;
}

/** Each star's room (world units): the most its footprint radius may reach, a share of the gap to its nearest star and
 *  never into the core (drawn at about 1.4 CORE_R with its buy ring). Written onto the points as .room. */
export function roomOf(points, coreR = SKY_GEOM.CORE_R) {
  for (const p of points) {
    let room = Math.hypot(p.x, p.y) - coreR * 1.4;
    for (const q of points) if (q !== p) room = Math.min(room, Math.hypot(q.x - p.x, q.y - p.y) * SKY_GAP_SHARE);
    p.room = Math.max(1, room);
  }
  return points;
}

/** The scale a star is drawn at (world to screen): its floor (px radius, from skyFloor) or the camera's zoom, whichever
 *  is larger, then held so its spiral footprint (SKY_RING * R) stays inside its room at that zoom. */
export function starScale(R, room, floor, camZ) {
  const z = Math.max(camZ, floor / R);
  return Math.min(z, (room * camZ) / (SKY_RING * R));
}

/** A phone zoomed out under this many times the whole-sky fit shows no small star (owner 2026-12-01, "make the smaller
 *  star not visible"); owned and buyable ones always show, big stars and endings always show. */
export const SMALL_STAR_FROM = 2.4;
export const hideSmall = (n, zoomRatio, own, buyable) => !n.icon && n.kind === 'star' && !own && !buyable && zoomRatio < SMALL_STAR_FROM;

/* ---- what a press reaches (owner 2026-12-17: "they just got a terrible hitbox"); nothing here is drawn ---- */

/** How far (px) a press may wander from where it landed and still be a tap; a finger rolls more than a mouse. */
export const tapSlop = (pointerType) => (pointerType === 'mouse' ? 6 : 12);

/** A constellation star's press radius for its drawn radius sr: the whole star and a margin, never under a 44 px wide
 *  target (52 px for a finger). A star that is not drawn (sr 0) takes no press. */
export const starReach = (sr, touch = false) => (sr > 0 ? Math.max(sr + (touch ? 10 : 6), touch ? 26 : 22) : 0);

/** The star a press lands on: the nearest one whose reach holds the point, or null. nodes carry sx, sy, sr. */
export function starUnder(nodes, x, y, touch = false) {
  let best = null, bd = Infinity;
  for (const n of nodes) {
    if (n.sx === undefined) continue;
    const d = Math.hypot(n.sx - x, n.sy - y);
    if (d < starReach(n.sr, touch) && d < bd) { bd = d; best = n; }
  }
  return best;
}

/** A shooting Golden Star is caught anywhere in its glow (drawn at radius s) and a little past it. */
export const shooterReach = (s, touch = false) => s + (touch ? 16 : 8);
/** It crosses at 300 to 450 px a second, so a press also counts where the star was this many seconds ago. */
export const SHOOTER_LAG = 0.15;

/** The shooting star a press catches, or null. Each carries x, y, s (its size) and trail, [x, y, time] oldest first. */
export function shooterUnder(shooters, x, y, now, touch = false) {
  return shooters.find((o) => {
    if (o.x === undefined || o.caught) return false;
    const r = shooterReach(o.s, touch), near = (px, py) => Math.hypot(px - x, py - y) < r;
    return near(o.x, o.y) || o.trail.some(([tx, ty, t]) => now - t <= SHOOTER_LAG && near(tx, ty));
  }) || null;
}
