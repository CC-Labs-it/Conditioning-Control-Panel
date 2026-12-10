/* ============================================================================
 * dome/cut/show/boltPath.js - where lightning may run on the collage, and the
 * jagged walk it takes there (lane BOLT, round 7). Pure: no three.js, no DOM;
 * node tests read it bare.
 *
 * The owner, of the motes that ran along the straight lines between the
 * tiles: "too regular ... what i want is kind of lightning of neon bright
 * color ranging between two gradients - that irregularly fracture, among the
 * seams of the collage (so not following the straight lines, but more the
 * round edges we are trying to mask)".
 *
 * So the seams here are not lines between boxes. Every tile of the dome draws
 * its picture through a ROUND mask (shell/tileMaterial.js: the alpha is a
 * function of the radius r of the patch point p in [-1, 1]^2, the Bambi
 * feather, the steam edge and the round guard), and the vertex shader lays the
 * patch out linearly in azimuth and elevation (TILE_VERT). In (az, el) a
 * tile's picture is therefore an ellipse round its centre with half spans
 * w / 2 and h / 2, and its soft round edge is the ring r = EDGE.r. That ring
 * is what a bolt follows.
 *
 * The walk has two scales, as lightning does. The coarse walk steps along one
 * tile's edge ring a few degrees at a time; when the ring passes under another
 * picture (that picture's r drops under EDGE.jump) the visible edge there is
 * the other picture's, so the walk crosses to that tile's ring and goes on
 * along it, the way that leads out of the tile it left. That is how it curls
 * round the rounded corners and crosses at the crossings. Then every coarse
 * step is broken by midpoint displacement (three levels, each kink pushed to a
 * random side by at least FRACTURE.min of its share, the share halving at
 * each level), so the line fractures irregularly at every scale and no two
 * of its pieces run straight on. No step is ever laid along a band or a lane:
 * the path reads as the organic outline of the pictures, never as the grid.
 *
 * Angles are layout.js's: az 0 straight ahead (-Z), positive az toward -X, el
 * up, radians. The bands turn slowly (shell/drift.js); every reading takes
 * the band's turn from off(b), the same bandOff the old seams read.
 * ==========================================================================*/

import { dirOf } from '../../shell/layout.js';

const DEG = Math.PI / 180;
const TAU = Math.PI * 2;
const wrap = (a) => Math.atan2(Math.sin(a), Math.cos(a));

export const EDGE = Object.freeze({
  r: 0.8,            // the ring a bolt follows: where a picture's soft edge melts (Bambi feather 0.86 -> 0.37 over 0.59 .. 0.81)
  jump: 0.7,         // another picture this deep over the ring hides it: the walk crosses to that picture's ring
  bandLo: 0.6,       // the seam band: no vertex sits deeper than this inside any picture
  bandHi: 1.25,      // and none farther than this from every picture (empty sky)
  scale: 1.04,       // tiles breathe and the steam grows them a little: their mean drawn size
  coarse: 0.24,      // a coarse step is this share of its tile's half height ...
  coarseDeg: Object.freeze([1.6, 4.2]),  // ... kept between these, degrees
  elDeg: Object.freeze([-13, 74]),       // the dome's tiled span, a little past it
  cooldown: 2,       // coarse steps before the walk may cross back to a tile it just left
  jitter: 0.07,      // each coarse vertex sits this much in or out of the ring at most, so the large kinks are uneven too
});

/** A bolt runs somewhere: it keeps a heading, and where a ring curls back against it the bolt leaps the gap. */
export const HEAD = Object.freeze({
  turn: -0.15,       // a ring step this far against the heading (cosine) has rounded the corner: leap
  sweep: 1.9,        // or after this much of one ring (radians, about 110 degrees) without a crossing
  ease: 0.12,        // how much each step turns the heading toward itself
  pull: 0.08,        // and back toward the way it first set out, so it runs far and never circles one picture
  wobble: 0.22,      // and a random turn of up to this (radians) at each step
});

export const FRACTURE = Object.freeze({
  levels: 4,         // a coarse step breaks into at most 2^levels pieces (a long leap into the most) ...
  pieceDeg: 0.5,     // ... each about this long at most, degrees (a walk may ask for finer or coarser)
  amp: 0.3,          // a midpoint is pushed across by up to this share of its piece's length
  min: 0.35,         // and by at least this share of that, so every vertex turns
  along: 0.18,       // and slid along it by up to this share, so the pieces are uneven
});

/**
 * The seam geometry of a layout (shell/layout.js computeLayout's list, radians): the tiles' outlines.
 * -> { tiles: [{ i, band, az, el, a, b }], bands, outlines, vertical, ringCount }. a and b are the half spans of
 * the drawn patch in az and el (radians), the ellipse's semi axes at r = 1. vertical and ringCount are kept for
 * the show's state readout (one outline per tile, no rings any more).
 */
export function seamGraph(layout, bandsDeg = null) {
  const tiles = layout.map((t, k) => ({ i: k, band: t.band | 0, az: t.az, el: t.el, a: (t.w * EDGE.scale) / 2, b: (t.h * EDGE.scale) / 2 }));
  const bands = 1 + tiles.reduce((m, t) => Math.max(m, t.band), -1);
  return { tiles, bands, outlines: tiles.length, vertical: tiles.length, ringCount: 0, bandsDeg };
}

const noOff = () => 0;

/** Patch coordinates (px, py) of the point (az, el) in tile t, written into out; returns its radius r. */
export function patchOf(t, az, el, off = noOff, out = null) {
  const px = -wrap(az - (t.az + off(t.band))) / t.a;
  const py = (el - t.el) / t.b;
  if (out) { out.px = px; out.py = py; }
  return Math.hypot(px, py);
}

/** The point at polar angle th and radius r of tile t's patch, written into out { az, el }. */
export function pointOn(t, th, r, off = noOff, out = { az: 0, el: 0 }) {
  out.az = wrap(t.az + off(t.band) - r * Math.cos(th) * t.a);
  out.el = t.el + r * Math.sin(th) * t.b;
  return out;
}

/** The smallest patch radius of (az, el) over every tile (but skip), and which tile: { r, i } into out. */
export function deepest(graph, az, el, off = noOff, out = { r: Infinity, i: -1 }, skip = -1) {
  let best = Infinity, bi = -1;
  const T = graph.tiles;
  for (let k = 0; k < T.length; k++) {
    if (k === skip) continue;
    const t = T[k];
    // a cheap reject before the hypot: farther than its whole span in either angle
    const dEl = Math.abs(el - t.el);
    if (dEl > t.b * EDGE.bandHi) continue;
    const dAz = Math.abs(wrap(az - (t.az + off(t.band))));
    if (dAz > t.a * EDGE.bandHi) continue;
    const r = Math.hypot(dAz / t.a, dEl / t.b);
    if (r < best) { best = r; bi = k; }
  }
  out.r = best; out.i = bi;
  return out;
}

/** The angle on the dome between two (az, el) points, radians. */
export function arcBetween(az1, el1, az2, el2) {
  const s = Math.sin((el2 - el1) / 2), c = Math.sin(wrap(az2 - az1) / 2);
  const h = s * s + Math.cos(el1) * Math.cos(el2) * c * c;
  return 2 * Math.asin(Math.min(1, Math.sqrt(h)));
}

/**
 * A walker with its own fixed buffers (no allocation while it walks).
 *   createWalker(cap) -> { az, el, tile, arc, n, crossings, cross, walk(graph, off, start, arcDeg, rnd, outward, levels) }
 * walk() writes the fractured path into az / el (radians), the tile each point follows and the arc from the
 * start (radians), the start point first; n is how many. start = { tile, th, dir } (dir +1 or -1 round the
 * ring); rnd() -> 0..1; outward shifts the ring followed (a branch leaning into the gap); pieceDeg the longest piece a coarse step fractures into (degrees). cross holds the
 * indices of the points where the walk crossed to another picture. Returns n.
 */
export function createWalker(cap = 256) {
  const CC = Math.max(8, cap >> 1);
  const W = {
    az: new Float64Array(cap), el: new Float64Array(cap), tile: new Int16Array(cap), arc: new Float64Array(cap),
    cross: new Int16Array(64), crossings: 0, n: 0, cap,
  };
  // the coarse walk
  const cAz = new Float64Array(CC), cEl = new Float64Array(CC), cTile = new Int16Array(CC), cCross = new Uint8Array(CC);
  const P = { az: 0, el: 0 }, Q = { az: 0, el: 0 }, D = { r: 0, i: -1 }, pp = { px: 0, py: 0 }, V = { x: 0, y: 0 };
  const elLo = EDGE.elDeg[0] * DEG, elHi = EDGE.elDeg[1] * DEG;
  const SUBMAX = 1 << FRACTURE.levels;
  // one coarse step's fractured pieces, in a local flat frame (x = az * cos el, y = el)
  const fx = new Float64Array(SUBMAX + 1), fy = new Float64Array(SUBMAX + 1);

  /** The flat step (x along az shrunk by cos el, y up) from the last coarse point to (az, el), into V; its length. */
  function stepVec(n, az, el) {
    const ce = Math.max(0.2, Math.cos(cEl[n - 1]));
    V.x = wrap(az - cAz[n - 1]) * ce; V.y = el - cEl[n - 1];
    return Math.hypot(V.x, V.y);
  }
  /** Which way round tile tj's ring from polar angle th goes most along the heading (hx, hy): +1 or -1. */
  function dirAlong(tj, th, base, off, n, hx, hy) {
    pointOn(tj, th + 0.2, base, off, Q);
    stepVec(n, Q.az, Q.el); const a = V.x * hx + V.y * hy;
    pointOn(tj, th - 0.2, base, off, Q);
    stepVec(n, Q.az, Q.el); const b = V.x * hx + V.y * hy;
    return a >= b ? 1 : -1;
  }

  /**
   * A leap from the last coarse point across the gap along (ux, uy): the picture found about a hop that way, and
   * the point of its ring that carries the bolt furthest ahead without going behind it, along a line that keeps
   * to the gap (never over a picture's solid middle). Into L { j, th }; false when there is none.
   */
  const L = { j: -1, th: 0 };
  function leap(graph, off, from, n, ce, hop, ux, uy, base) {
    const xAz = wrap(cAz[n - 1] + (ux * hop) / ce), xEl = cEl[n - 1] + uy * hop;
    deepest(graph, xAz, xEl, off, D, from);
    if (D.i < 0 || D.r > EDGE.bandHi) return false;
    const j = D.i, tj = graph.tiles[j];
    let bestTh = 0, bestS = -Infinity;
    for (let s = 0; s < 12; s++) {
      const ths = (s / 12) * Math.PI * 2;
      pointOn(tj, ths, base, off, Q);
      const l = stepVec(n, Q.az, Q.el);
      if (l > 1.8 * hop || l < 1e-6) continue;
      const vx = V.x, vy = V.y;
      const fwd = vx * ux + vy * uy;
      if (fwd <= 0.2 * l) continue;
      let solid = false;
      for (let q = 1; q <= 3 && !solid; q++) {
        const u = q / 4;
        deepest(graph, wrap(cAz[n - 1] + (u * vx) / ce), cEl[n - 1] + u * vy, off, D);
        solid = D.r < EDGE.bandLo;
      }
      if (solid) continue;
      const sc = fwd - 0.6 * Math.abs(vx * uy - vy * ux);
      if (sc > bestS) { bestS = sc; bestTh = ths; }
    }
    if (bestS === -Infinity) return false;
    L.j = j; L.th = bestTh;
    return true;
  }

  function coarse(graph, off, start, want, rnd, base) {
    const T = graph.tiles;
    let i = start.tile | 0, th = start.th, dir = start.dir < 0 ? -1 : 1;
    let left = -1, cool = 0, n = 0, arc = 0;
    let hx = 0, hy = 0, swept = 0, ax = 0, ay = 0;
    pointOn(T[i], th, base, off, P);
    // a branch starts at its parent's point and reaches its own ring on its first step
    if (Number.isFinite(start.az) && Number.isFinite(start.el)) { P.az = start.az; P.el = start.el; }
    cAz[0] = P.az; cEl[0] = P.el; cTile[0] = i; cCross[0] = 0; n = 1;
    while (arc < want && n < CC) {
      const t = T[i];
      const ds = Math.max(EDGE.coarseDeg[0] * DEG, Math.min(EDGE.coarseDeg[1] * DEG, EDGE.coarse * t.b)) * (0.7 + 0.6 * rnd());
      const ce = Math.max(0.2, Math.cos(cEl[n - 1]));
      const sp = base * Math.hypot(t.a * ce * Math.sin(th), t.b * Math.cos(th));
      const dth = (dir * ds) / Math.max(1e-4, sp);
      th += dth; swept += Math.abs(dth);
      const rj = base + (rnd() - 0.5) * 2 * EDGE.jitter;
      pointOn(t, th, rj, off, P);
      let crossed = 0;
      deepest(graph, P.az, P.el, off, D, i);
      if (D.i >= 0 && D.r < EDGE.jump && !(D.i === left && cool > 0)) {
        // the ring passes under another picture: cross to that picture's ring, leading out of this one
        const j = D.i, tj = T[j];
        patchOf(tj, P.az, P.el, off, pp);
        const thj = Math.atan2(pp.py, pp.px);
        pointOn(tj, thj + 0.2, base, off, Q);
        const rPlus = patchOf(t, Q.az, Q.el, off);
        pointOn(tj, thj - 0.2, base, off, Q);
        const rMinus = patchOf(t, Q.az, Q.el, off);
        left = i; cool = EDGE.cooldown;
        // out of the tile it leaves, unless that turns the bolt back on itself: then the way it was running
        const outDir = rPlus >= rMinus ? 1 : -1;
        const aheadDir = n > 1 ? dirAlong(tj, thj, base, off, n, hx, hy) : outDir;
        i = j; th = thj; dir = outDir === aheadDir || Math.abs(rPlus - rMinus) < 0.05 ? aheadDir : outDir; swept = 0;
        pointOn(tj, th, base, off, P);
        crossed = 1;
      } else {
        if (cool > 0) cool--;
        // the ring curls back against the way the bolt runs (or it has gone far round one picture): it has rounded
        // the corner, so it leaps across the gap to the picture ahead and runs on along that one's ring
        const len = stepVec(n, P.az, P.el);
        const back = n > 1 && len > 1e-6 && ((V.x * hx + V.y * hy) / len < HEAD.turn || (V.x * ax + V.y * ay) / len < HEAD.turn);
        if (back || swept > HEAD.sweep) {
          // look ahead, then a little to either side (the side first chosen at random), for a picture to leap to
          const hop = Math.max(EDGE.coarseDeg[1] * DEG, 0.4 * t.b);
          const side = rnd() < 0.5 ? 1 : -1;
          let found = false;
          for (let pr = 0; pr < 3 && !found; pr++) {
            const ang = pr === 0 ? 0 : (pr === 1 ? side : -side) * 0.6;
            const ca = Math.cos(ang), sa = Math.sin(ang);
            const ux = hx * ca - hy * sa, uy = hx * sa + hy * ca;
            found = leap(graph, off, i, n, ce, hop, ux, uy, base);
          }
          if (!found) break;
          left = i; cool = EDGE.cooldown;
          i = L.j; th = L.th; dir = dirAlong(T[i], th, base, off, n, hx, hy); swept = 0;
          pointOn(T[i], th, base + (rnd() - 0.5) * 2 * EDGE.jitter, off, P);
          crossed = 1;
        }
      }
      if (P.el < elLo || P.el > elHi) break;
      deepest(graph, P.az, P.el, off, D);
      if (D.r < EDGE.bandLo || D.r > EDGE.bandHi) break;
      // the heading: where the bolt has been running, eased toward each step and turned a little at random
      const len = stepVec(n, P.az, P.el);
      if (len > 1e-6) {
        const vx = V.x / len, vy = V.y / len;
        if (n === 1) { hx = vx; hy = vy; ax = vx; ay = vy; }
        else { hx = hx * (1 - HEAD.ease) + vx * HEAD.ease + ax * HEAD.pull; hy = hy * (1 - HEAD.ease) + vy * HEAD.ease + ay * HEAD.pull; }
        const turn = (rnd() - 0.5) * 2 * HEAD.wobble, c = Math.cos(turn), s = Math.sin(turn);
        const nx = hx * c - hy * s, ny = hx * s + hy * c, hl = Math.hypot(nx, ny) || 1;
        hx = nx / hl; hy = ny / hl;
      }
      arc += arcBetween(cAz[n - 1], cEl[n - 1], P.az, P.el);
      cAz[n] = P.az; cEl[n] = P.el; cTile[n] = i; cCross[n] = crossed;
      n++;
    }
    return n;
  }

  /**
   * Break one coarse step (from the frame's origin to bx, by) into SUB pieces by midpoint displacement, into
   * fx / fy. The frame is flat about (az0, el0): x along az shrunk by ce, y up. A kink that would land deep in a
   * picture (or out in empty sky) kinks the other way, or less far; the finer levels kink it again either way.
   */
  function fracture(graph, off, az0, el0, ce, bx, by, rnd, SUB) {
    fx[0] = 0; fy[0] = 0; fx[SUB] = bx; fy[SUB] = by;
    for (let step = SUB; step > 1; step >>= 1) {
      const h = step >> 1;
      for (let k = 0; k < SUB; k += step) {
        const x0 = fx[k], y0 = fy[k], x1 = fx[k + step], y1 = fy[k + step];
        const dx = x1 - x0, dy = y1 - y0;
        const side = rnd() < 0.5 ? -1 : 1;
        const push = side * FRACTURE.amp * (FRACTURE.min + (1 - FRACTURE.min) * rnd());
        const slide = 0.5 + (rnd() - 0.5) * 2 * FRACTURE.along;
        const mx = x0 + dx * slide, my = y0 + dy * slide;
        for (let q = 0; q < 4; q++) {
          const p = q === 0 ? push : q === 1 ? -push : q === 2 ? -0.35 * push : 0;
          fx[k + h] = mx - dy * p; fy[k + h] = my + dx * p;
          deepest(graph, wrap(az0 + fx[k + h] / ce), el0 + fy[k + h], off, D);
          if (D.r >= EDGE.bandLo && D.r <= EDGE.bandHi) break;
        }
      }
    }
  }

  W.walk = (graph, off, start, arcDeg, rnd, outward = 0, pieceDeg = FRACTURE.pieceDeg) => {
    const piece = Math.max(0.05, pieceDeg) * DEG;
    W.n = 0; W.crossings = 0;
    if (!graph || !graph.tiles.length || !graph.tiles[start.tile | 0]) return 0;
    off = off || noOff;
    const nc = coarse(graph, off, start, arcDeg * DEG, rnd, EDGE.r + outward);
    if (nc < 2) return 0;
    W.az[0] = cAz[0]; W.el[0] = cEl[0]; W.tile[0] = cTile[0]; W.arc[0] = 0;
    let n = 1, arc = 0;
    for (let c = 1; c < nc; c++) {
      // a local flat frame about the step's start: x east along az (shrunk by cos el), y up
      const az0 = cAz[c - 1], el0 = cEl[c - 1], ce = Math.max(0.2, Math.cos(el0));
      const len = Math.hypot(wrap(cAz[c] - az0) * ce, cEl[c] - el0);
      let SUB = 2;
      while (SUB < SUBMAX && len / SUB > piece) SUB <<= 1;
      if (n + SUB > cap) break;
      fracture(graph, off, az0, el0, ce, wrap(cAz[c] - az0) * ce, cEl[c] - el0, rnd, SUB);
      if (cCross[c] && W.crossings < W.cross.length) W.cross[W.crossings++] = n + (SUB >> 1);
      for (let k = 1; k <= SUB; k++) {
        const az = wrap(az0 + fx[k] / ce), el = el0 + fy[k];
        arc += arcBetween(W.az[n - 1], W.el[n - 1], az, el);
        W.az[n] = az; W.el[n] = el; W.tile[n] = k < SUB >> 1 ? cTile[c - 1] : cTile[c]; W.arc[n] = arc;
        n++;
      }
    }
    W.n = n;
    return n;
  };
  return W;
}

/** A point on the dome at radius R about the room's centre (y up), into out { x, y, z }. */
export function domePoint(az, el, R, centreY, out) {
  dirOf(az, el, out);
  out.x *= R; out.y = centreY + out.y * R; out.z *= R;
  return out;
}

export { DEG, TAU, wrap };
