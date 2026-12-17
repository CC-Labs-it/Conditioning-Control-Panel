/* ============================================================================
 * dome/cut/play/targetShatter.js - how a shot picture card breaks (round 4,
 * lane TARGETS). Pure: no three.js, no DOM, so the node tests import it bare.
 *
 * The owner turned the game into a shooter: a card that is hit no longer
 * splits along a blade, it SHATTERS FROM THE HIT POINT. The Descent's door
 * shatter (dtrh/engine/xr/shatter.js) breaks a flat card into a grid of quads;
 * the cut game's cards are solid slabs (deck.js), so here a card breaks into
 * radial pieces round the point the shot met it: a few wedges (more on a
 * perfect hit), each split once more by a jagged ring, so small pieces sit
 * round the hit and bigger ones reach the frame. Each piece is the deck's own
 * card body, drawn by cards.js as one more instance of the same mesh with a
 * region test in its shader (the wedge's two angles round the hit point and
 * its band of radius, both edges jagged by a noise shared by every piece of
 * the card, so the pieces tile the card exactly), so the whole shatter costs
 * no draw call of its own and the broken edges show the solid core.
 *
 * The region lives in the card's face coordinates, X = x / hw, Y = y / hh,
 * both -1..1 over the face with its frame; angles and radii are measured in
 * the face's true proportion (X times hw / hh), so wedges look even on the
 * portrait card. Each piece carries a box round it (padded for the jag) that
 * the vertex shader collapses the card onto, so a piece rasterises little more
 * than its own area.
 *
 * Motion: a piece holds still for SHATTER.holdS (a local hit-stop, the music
 * never stops), then flies outward from the hit point in the card's plane and
 * AWAY from the player, never toward the face, tumbling about an axis in the
 * plane, falling with weight, and burns away into embers from SHATTER.burnFromS
 * to SHATTER.lifeS. A far card's pieces fly a little wider than in proportion
 * (viewScale), so the break reads from four metres. Low motion halves the
 * throw and the spin.
 * ==========================================================================*/

export const SHATTER = Object.freeze({
  wedges: Object.freeze({ off: 6, on: 8, busy: 5 }),   // wedges round the hit; busy = many pieces already in the air
  ringR: Object.freeze([0.3, 0.52]),   // each wedge's inner piece reaches this far (in card half heights), varied per wedge
  jagA: 0.34,             // the wedge edges wander this much in angle (radians, peak to peak) along their length
  jagR: 0.1,              // the ring wanders this much in radius (card half heights, peak to peak)
  holdS: 0.045,           // the pieces hold still this long (a local hit-stop)
  lifeS: 0.9,             // and are gone by this long after the hit
  burnFromS: 0.3,         // they start burning away into embers here (first stills: at 0.22 s a card still nearly
                          // whole read as a card burning with holes, not one breaking, so the throw comes first)
  outK: 3.0,              // outward speed in the card's plane, card half heights a second (inner pieces faster): a
  innerK: 1.4,            // quick burst apart that slows (drag), about one and a half card heights in all
  awayMps: 0.38,          // away from the player, metres a second (never toward the face)
  upMps: 0.1,
  gravity: 1.3,           // metres a second squared: weight (a card high up still ends its pieces farther from the eye)
  drag: 2.2,              // the throw outward slows (1/s)
  awayDrag: 0.6,          // the drift away slows much less, so it always outruns the fall
  spin: Object.freeze([4, 10]),   // tumble rate, radians a second
  spinDrag: 1.2,
  cap: 56,                // pieces in the air at most (the deck's room)
  busyAt: 32,             // past this many, a new shatter uses SHATTER.wedges.busy
  edgeHeatS: 0.42,        // a fresh broken edge glows and cools over this long
});

const TAU = Math.PI * 2;
const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);

/** The face's proportion: x is measured in units of hh, so a unit X step is ASPECT of a unit Y step. */
export const ASPECT = 0.75;

/** A small seeded generator (no Math.random in the plan, so a test can repeat it). */
export function seeded(seed) {
  let s = (seed >>> 0) || 0x9e3779b9;
  return () => { s = (s * 1664525 + 1013904223) >>> 0; return s / 4294967296; };
}

/** One piece record (pooled by the caller). */
export function makePiece() {
  return { live: false, wedge: 0, a0: 0, w: 0, r0: 0, r1: 0, gx: 0, gy: 0, bx0: -1, by0: -1, bx1: 1, by1: 1, inner: false, area: 0,
    dx: 0, dy: 0, out: 0, away: 0, ax: 0, ay: 0, az: 0, spin: 0, seed: 0 };
}

/** Which wedge an angle (radians, about the hit) falls in, for wedges starting at a0 list with widths w list. */
function wedgeOf(ang, starts, widths, n) {
  for (let i = 0; i < n; i++) {
    let d = (ang - starts[i]) % TAU; if (d < 0) d += TAU;
    if (d < widths[i]) return i;
  }
  return n - 1;
}

const _starts = new Float64Array(16), _widths = new Float64Array(16), _ring = new Float64Array(16);
const _acc = new Float64Array(32 * 7);
const GRID_X = 24, GRID_Y = 32;
/** A piece's box reaches this many fine cells (1/48 of the face's width, 1/64 of its height) past its widened region. */
export const BOX_PAD = 3;

/**
 * Lay out the pieces of one card hit at face point (hx, hy) (unit coordinates, clamped inside the face): fills
 * `out` (an array of makePiece() records) and returns how many it used. wedges is the count round the hit, rand a
 * seeded generator, m the motion share. Each piece gets its wedge (a0, w), its band (r0, r1, card half heights in
 * the face's true proportion), its centroid (gx, gy, unit), a padded box (bx0..by1, unit) and its throw.
 */
export function shardPlan(hx, hy, wedges, rand, m, out) {
  hx = Math.max(-0.98, Math.min(0.98, hx)); hy = Math.max(-0.98, Math.min(0.98, hy));
  const n = Math.max(3, Math.min(16, wedges | 0));
  // the wedge widths: even, each varied by a quarter, then scaled to close the turn
  const turn = rand() * TAU;
  let sum = 0;
  for (let i = 0; i < n; i++) { _widths[i] = 0.75 + 0.5 * rand(); sum += _widths[i]; }
  let a = turn;
  for (let i = 0; i < n; i++) { _widths[i] *= TAU / sum; _starts[i] = a; a += _widths[i]; _ring[i] = SHATTER.ringR[0] + (SHATTER.ringR[1] - SHATTER.ringR[0]) * rand(); }
  // the pieces' areas, centroids and boxes, sampled on a grid over the face (no jag: the shader's jag is padded for)
  _acc.fill(0);
  for (let i = 0; i < n * 2; i++) { _acc[i * 7 + 3] = 9; _acc[i * 7 + 4] = 9; _acc[i * 7 + 5] = -9; _acc[i * 7 + 6] = -9; }
  const cx = 2 / GRID_X, cy = 2 / GRID_Y;
  for (let j = 0; j < GRID_Y; j++) {
    const Y = -1 + (j + 0.5) * cy;
    for (let i = 0; i < GRID_X; i++) {
      const X = -1 + (i + 0.5) * cx;
      const qx = (X - hx) * ASPECT, qy = Y - hy;
      const rad = Math.hypot(qx, qy);
      const w = wedgeOf(Math.atan2(qy, qx), _starts, _widths, n);
      const k = (w * 2 + (rad < _ring[w] ? 0 : 1)) * 7;
      _acc[k] += 1; _acc[k + 1] += X; _acc[k + 2] += Y;
      if (X < _acc[k + 3]) _acc[k + 3] = X; if (Y < _acc[k + 4]) _acc[k + 4] = Y;
      if (X > _acc[k + 5]) _acc[k + 5] = X; if (Y > _acc[k + 6]) _acc[k + 6] = Y;
    }
  }
  const mk = Math.min(1, Math.max(0, m));
  // every wedge's two pieces, so no sliver of the card is left without one; a piece whose region the grid missed
  // takes its middle on the wedge's middle line
  let used = 0;
  for (let w = 0; w < n; w++) {
    for (let band = 0; band < 2; band++) {
      if (used >= out.length) break;
      const k = (w * 2 + band) * 7;
      const cnt = _acc[k];
      const p = out[used++];
      p.live = true;
      p.a0 = _starts[w] % TAU; p.w = _widths[w];
      p.r0 = band === 0 ? 0 : _ring[w]; p.r1 = band === 0 ? _ring[w] : 99;
      p.inner = band === 0;
      const mid = p.a0 + p.w / 2, rm = band === 0 ? _ring[w] * 0.5 : _ring[w] + 0.1;
      p.gx = cnt >= 1 ? _acc[k + 1] / cnt : hx + Math.cos(mid) * rm / ASPECT;
      p.gy = cnt >= 1 ? _acc[k + 2] / cnt : hy + Math.sin(mid) * rm;
      p.area = cnt * cx * cy * ASPECT;
      p.wedge = w;
      // the throw: outward from the hit through the piece's middle (the wedge's middle angle for a piece on the hit)
      let dx = (p.gx - hx) * ASPECT, dy = p.gy - hy;
      let L = Math.hypot(dx, dy);
      if (L < 1e-3) { dx = Math.cos(mid); dy = Math.sin(mid); L = 1; }
      p.dx = dx / L; p.dy = dy / L;
      p.out = SHATTER.outK * (p.inner ? SHATTER.innerK : 1) * (0.8 + 0.4 * rand()) * mk;
      p.away = SHATTER.awayMps * (0.75 + 0.5 * rand()) * (0.5 + 0.5 * mk);
      // tumble about an axis in the plane, across the throw (a piece flips outward), a little off it
      const tilt = (rand() - 0.5) * 0.8;
      p.ax = -p.dy * Math.cos(tilt) + p.dx * Math.sin(tilt); p.ay = p.dx * Math.cos(tilt) + p.dy * Math.sin(tilt); p.az = (rand() - 0.5) * 0.6;
      const al = Math.hypot(p.ax, p.ay, p.az) || 1; p.ax /= al; p.ay /= al; p.az /= al;
      p.spin = (SHATTER.spin[0] + (SHATTER.spin[1] - SHATTER.spin[0]) * rand()) * (p.inner ? 1.3 : 1) * (rand() < 0.5 ? -1 : 1) * mk;
      p.seed = rand();
    }
  }
  // the boxes: the extent of each piece WIDENED by half the jag in angle and in radius (the shader's jag moves a
  // piece's edges by at most that), sampled on a grid twice as fine, plus BOX_PAD of its cells; an inner piece always
  // holds the hit point, its apex. An outer piece whose widened region holds no sample at all lies off the card
  // (a hit near a corner): it is dropped, so it costs nothing. The pad is wide because collapsing the card onto a
  // box moves the line between the picture's rim and the frame's inner edge (sampled with different vertices) right
  // at the box's edge, which can open a sliver a millimetre or two wide there: the piece stays clear of it.
  return fitBoxes(out, used, hx, hy);
}

/** The padded boxes of the `used` pieces of a card hit at (hx, hy) (shardPlan's, shared with slicePlan); answers how many are kept. */
function fitBoxes(out, used, hx, hy) {
  for (let q = 0; q < used; q++) { const p = out[q]; p.bx0 = 9; p.by0 = 9; p.bx1 = -9; p.by1 = -9; }
  const ja = SHATTER.jagA * 0.5, jr = SHATTER.jagR * 0.5;
  const FX2 = GRID_X * 2, FY2 = GRID_Y * 2, fx2 = 2 / FX2, fy2 = 2 / FY2;
  for (let j = 0; j <= FY2; j++) {
    const Y = -1 + j * fy2;
    for (let i = 0; i <= FX2; i++) {
      const X = -1 + i * fx2;
      const qx = (X - hx) * ASPECT, qy = Y - hy;
      const rad = Math.hypot(qx, qy), ang = Math.atan2(qy, qx);
      for (let q = 0; q < used; q++) {
        const p = out[q];
        if (rad < p.r0 - jr || rad >= p.r1 + jr) continue;
        let d = (ang - p.a0 + ja) % TAU; if (d < 0) d += TAU;
        if (d >= p.w + 2 * ja) continue;
        if (X < p.bx0) p.bx0 = X; if (X > p.bx1) p.bx1 = X;
        if (Y < p.by0) p.by0 = Y; if (Y > p.by1) p.by1 = Y;
      }
    }
  }
  let kept = 0;
  for (let q = 0; q < used; q++) {
    const p = out[q];
    if (p.inner) { p.bx0 = Math.min(p.bx0, hx); p.bx1 = Math.max(p.bx1, hx); p.by0 = Math.min(p.by0, hy); p.by1 = Math.max(p.by1, hy); }
    if (p.bx0 > p.bx1) { p.live = false; continue; }
    p.bx0 = Math.max(-1, p.bx0 - BOX_PAD * fx2); p.bx1 = Math.min(1, p.bx1 + BOX_PAD * fx2);
    p.by0 = Math.max(-1, p.by0 - BOX_PAD * fy2); p.by1 = Math.min(1, p.by1 + BOX_PAD * fy2);
    if (kept !== q) { const t = out[kept]; out[kept] = p; out[q] = t; }
    kept++;
  }
  for (let i = kept; i < out.length; i++) out[i].live = false;
  return kept;
}

/**
 * Pass 22 (lane BLADE): a laser cut. The card parts in TWO along the stroke through face point (hx, hy) at angle ang
 * (radians, in the face's true proportion, as the wedges): two half-turn wedges with no ring split, each thrown
 * sideways off the line and away from the player, with a slow tumble. Fills out, answers how many pieces (2, fewer
 * when a half lies off the card).
 */
export function slicePlan(hx, hy, ang, rand, m, out) {
  hx = Math.max(-0.98, Math.min(0.98, hx)); hy = Math.max(-0.98, Math.min(0.98, hy));
  const mk = Math.min(1, Math.max(0, m));
  let a0 = (Number(ang) || 0) % TAU; if (a0 < 0) a0 += TAU;
  let used = 0;
  for (let w = 0; w < 2 && used < out.length; w++) {
    const p = out[used++];
    p.live = true; p.wedge = w;
    p.a0 = (a0 + w * Math.PI) % TAU; p.w = Math.PI;
    p.r0 = 0; p.r1 = 99; p.inner = false;
    const mid = p.a0 + Math.PI / 2;
    p.dx = Math.cos(mid); p.dy = Math.sin(mid);
    p.gx = hx + p.dx * 0.5 / ASPECT; p.gy = hy + p.dy * 0.5;
    p.area = 2 * ASPECT;
    p.out = SHATTER.outK * 0.55 * (0.9 + 0.2 * rand()) * mk;
    p.away = SHATTER.awayMps * (0.9 + 0.2 * rand()) * (0.5 + 0.5 * mk);
    p.ax = -p.dy; p.ay = p.dx; p.az = (rand() - 0.5) * 0.3;
    const al = Math.hypot(p.ax, p.ay, p.az) || 1; p.ax /= al; p.ay /= al; p.az /= al;
    p.spin = (SHATTER.spin[0] * 0.5) * (w === 0 ? 1 : -1) * mk;
    p.seed = rand();
  }
  return fitBoxes(out, used, hx, hy);
}

/** Whether face point (X, Y) lies in piece p of a card hit at (hx, hy), without the jag (the JS side's own test). */
export function inPiece(X, Y, hx, hy, p) {
  const qx = (X - hx) * ASPECT, qy = Y - hy;
  const rad = Math.hypot(qx, qy);
  if (rad < p.r0 || rad >= p.r1) return false;
  let d = (Math.atan2(qy, qx) - p.a0) % TAU; if (d < 0) d += TAU;
  return d < p.w;
}

/** How far into its life a piece is: { t (the flying time after the hold), fade 1..0, heat 1..0 } at age s. */
export function pieceLife(age, out = { t: 0, fade: 1, heat: 0 }) {
  const a = age > 0 ? age : 0;
  out.t = Math.max(0, a - SHATTER.holdS);
  const u = clamp01((a - SHATTER.burnFromS) / (SHATTER.lifeS - SHATTER.burnFromS));
  out.fade = a >= SHATTER.lifeS ? 0 : 1 - u * (0.6 + 0.4 * u);
  const h = clamp01(a / SHATTER.edgeHeatS);
  out.heat = (1 - h) * (1 - h);
  return out;
}

const _life = { t: 0, fade: 1, heat: 0 };
/**
 * Where piece p is at age s, for a card that was at centre c with unit right r, up u, facing f (toward the eye),
 * scale s, half sizes hw x hh at scale 1, hit at (hx, hy): writes the instance's centre `oc` and its turned right
 * `orr` and up `ou` (the piece turns about its own middle), returns its fade (0 when gone). view widens the throw
 * of a far card (cardJuice.js viewScale). Allocation free.
 */
export function pieceAt(p, age, base, hx, hy, view, oc, orr, ou) {
  const L = pieceLife(age, _life);
  const { c, r, u, f, s, hw, hh } = base;
  const gxm = p.gx * hw * s, gym = p.gy * hh * s;
  const t = L.t;
  const k = SHATTER.drag, ka = SHATTER.awayDrag, ks = SHATTER.spinDrag;
  const travel = t > 0 ? (1 - Math.exp(-k * t)) / k : 0;
  const drift = t > 0 ? (1 - Math.exp(-ka * t)) / ka : 0;
  const turn = t > 0 ? (1 - Math.exp(-ks * t)) / ks : 0;
  const scale = hh * s * Math.sqrt(Math.max(1, view || 1));   // the throw in card half heights, wider for a far card
  const out = p.out * scale * travel, away = p.away * Math.sqrt(Math.max(1, view || 1)) * drift;
  // the way it has gone: in the plane outward (r, u) + away from the eye (-f) + a little up, and the fall
  const dx = (r.x * p.dx + u.x * p.dy) * out - f.x * away, dy = (r.y * p.dx + u.y * p.dy) * out - f.y * away + SHATTER.upMps * drift, dz = (r.z * p.dx + u.z * p.dy) * out - f.z * away;
  const drop = 0.5 * SHATTER.gravity * t * t;
  const Px = c.x + r.x * gxm + u.x * gym + dx, Py = c.y + r.y * gxm + u.y * gym + dy - drop, Pz = c.z + r.z * gxm + u.z * gym + dz;
  // the turn: Rodrigues about the piece's axis (in the card's frame)
  const ax = r.x * p.ax + u.x * p.ay + f.x * p.az, ay = r.y * p.ax + u.y * p.ay + f.y * p.az, az = r.z * p.ax + u.z * p.ay + f.z * p.az;
  const th = p.spin * turn, cs = Math.cos(th), sn = Math.sin(th);
  rot(r, ax, ay, az, cs, sn, orr);
  rot(u, ax, ay, az, cs, sn, ou);
  oc.x = Px - (orr.x * gxm + ou.x * gym); oc.y = Py - (orr.y * gxm + ou.y * gym); oc.z = Pz - (orr.z * gxm + ou.z * gym);
  void hx; void hy;
  return L.fade;
}
function rot(v, ax, ay, az, cs, sn, o) {
  const d = v.x * ax + v.y * ay + v.z * az;
  const cx = ay * v.z - az * v.y, cy = az * v.x - ax * v.z, cz = ax * v.y - ay * v.x;
  o.x = v.x * cs + cx * sn + ax * d * (1 - cs);
  o.y = v.y * cs + cy * sn + ay * d * (1 - cs);
  o.z = v.z * cs + cz * sn + az * d * (1 - cs);
}

/** The wedge count for a hit: more on the beat, fewer when the air is already full of pieces. */
export function wedgesFor(onBeat, piecesLive) {
  if (piecesLive >= SHATTER.busyAt) return SHATTER.wedges.busy;
  return onBeat ? SHATTER.wedges.on : SHATTER.wedges.off;
}

/**
 * Where a shot's point lands on a card face: the point projected onto the plane through c with unit r and u,
 * in unit face coordinates (clamped to the face), and how far off the face it was (metres, 0 when on it).
 * { X, Y, off }.
 */
export function facePointOf(point, c, r, u, hw, hh, out = { X: 0, Y: 0, off: 0 }) {
  const dx = point.x - c.x, dy = point.y - c.y, dz = point.z - c.z;
  const x = (dx * r.x + dy * r.y + dz * r.z) / hw, y = (dx * u.x + dy * u.y + dz * u.z) / hh;
  const X = Math.max(-1, Math.min(1, x)), Y = Math.max(-1, Math.min(1, y));
  const fx = r.y * u.z - r.z * u.y, fy = r.z * u.x - r.x * u.z, fz = r.x * u.y - r.y * u.x;
  const n = dx * fx + dy * fy + dz * fz;
  out.X = X; out.Y = Y;
  out.off = Math.hypot((x - X) * hw, (y - Y) * hh, n);
  return out;
}
