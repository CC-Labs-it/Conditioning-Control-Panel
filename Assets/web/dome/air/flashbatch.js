/* ============================================================================
 * dome/air/flashbatch.js - what a popped flash bubble puts up (lane B, wave 4,
 * family `effects`, option `flashcount`).
 *
 * The owner after wearing wave 4's first cut: "the flashes from the flash
 * bubbles should vary in number, like a random amount from 3 to 5, and be
 * bigger and actually drift briefly on the screen, even a bit tilted and then
 * fading - they can dismiss them by clicking them". Until now the pop sent the
 * DtRH payload layer one picture (two when deep), 14 degrees on its long side.
 *
 * One pop now puts up a batch: a random 3 to 5 real stills from the pool, each
 * about 30 degrees on its long side when three share the view and 25 when five
 * do, laid out on a ring round the line of sight
 * so that no two lie on top of each other and none covers the middle of the
 * view (or the middle of the watched tile), each a little tilted, born a
 * fraction of a second after the one before, drifting outward and round for
 * its life and fading out by itself. The batch is fixed in the room where he
 * was looking when it appeared (in the session's rig, like the hands), never on
 * the face: a picture that stays put is one a pointer can be aimed at, and a
 * trigger press with the ray on a picture sends that one away at once. The
 * press is claimed the way a bubble's is (a ray target that answers true), and
 * the pictures stand nearer than any tile, so the tile behind never sees it.
 *
 * A picture is the picture and nothing round it (the director, on the first
 * frames): one that comes inside black bars or on a black card is cut to the
 * picture itself, found the way the feed trims a clip's poster (feed/bars.js,
 * imported), the quad takes that picture's own shape, and its edge is only
 * slightly soft, enough that a tilted rectangle does not alias.
 *
 * Comfort: engine/xr/comfort.js allowFlash is asked once for the whole batch
 * with the share of the view it covers, and a refused batch does not show;
 * every picture rises over 320 ms and leaves over 900 ms (a dismissed one over
 * 300 ms, the kit's floor for any ease), nothing sits nearer than 1.9 m, the
 * drift is four to six degrees over the whole life (about two degrees a second
 * at its fastest for a picture 25 degrees out, slowing all the way to rest), and
 * under a reduced motion level the pictures appear and fade where they are with
 * no drift and no swell.
 *
 * Cost: ONE draw call for the whole batch (instanced quads), two triangles a
 * picture, and at most a third of a layer of overdraw while a batch is up
 * (batchCover below; the pictures never overlap). The pictures live in one array texture, a layer each,
 * allocated and uploaded once at mount; a picture's layer is written one a
 * frame, in the frames before it is born, so no frame uploads more than one
 * 512 px picture. Nothing is drawn while no batch is up.
 *
 * The pure half (counts, layout, a picture's path, the hit test) carries no
 * three.js and no DOM, so the node tests import it bare.
 * ==========================================================================*/

import { allowFlash, easeMs } from '../../dtrh/engine/xr/comfort.js';
import { findInner } from '../feed/bars.js';
import { capLongDeg, capNearM } from './fit.js';

// ---- the two numbers to tune first --------------------------------------------
/** How many pictures one pop puts up, by the option `flashcount`: [fewest, most], drawn evenly. */
export const FLASH_COUNTS = Object.freeze({ few: Object.freeze([1, 2]), some: Object.freeze([3, 5]), many: Object.freeze([5, 7]) });
/** How long one picture is on screen, its rise and its fade included (ms). */
export const ON_SCREEN_MS = 3600;

export const COUNT_CHOICES = Object.freeze(['few', 'some', 'many']);
export const COUNT_DEFAULT = 'some';
export const BATCH = Object.freeze({
  max: 7,                   // pictures (and layers of the array texture)
  cellPx: 512,              // a layer's side
  staggerMs: [140, 260],    // each picture is born this long after the one before
  inMs: 320,                // the rise
  outMs: 900,               // the fade at the end of its life
  dismissMs: easeMs(180),   // a clicked picture's quick out: the comfort floor for any ease (300 ms)
  longDeg: 27,              // a picture's long side in a batch of five (the kit's flash picture is 14.4); see longFor
  sizeJitter: [0.9, 1.1],
  ring: Object.freeze({ a: 28, b: 18 }),   // degrees: where the centres sit round the line of sight, wider than tall
  slotJitter: 0.4,          // of a slot's angle
  keepOutDeg: 8,            // no picture comes this near the middle of the view or of the watched tile
  gapDeg: 1.2,              // the least air between two pictures
  field: Object.freeze({ x: 42, up: 33, down: 31 }),   // degrees: no picture's edge starts outside this
  tiltDeg: [3, 9],          // either way
  distM: [1.9, 2.3],        // nearer than the watched tile (3 m), further than the spiral's rim
  // over the whole life, most of it early: the batch spreads by this share of each picture's distance from the
  // middle, turns this far round the line of sight (either way), and each picture turns up to this much of its own
  drift: Object.freeze({ spread: 0.12, roundDeg: 6, turnDeg: 2 }),
  grow: 0.9,                // a picture swells in from this share of its size
  dismissShrink: 0.12,
  cornerShare: 0.06,        // of the short side: the round of the corners
  featherShare: 0.035,      // of the short side: a very slight soft edge, so a tilted rectangle does not alias (no card outline)
  greyPx: 160,              // the small grey copy a picture's own bars are looked for in (feed/bars.js)
  minInner: 0.2,            // a picture inside bars smaller than this share of the frame is not believed
  // a still's black backing: a line is backing when this share of it is at most this grey (0..255); a margin thinner
  // than `least` of the frame is left alone, and no side loses more than `most`
  backing: Object.freeze({ lum: 16, share: 0.97, least: 0.025, most: 0.45 }),
  hitAlpha: 0.05,           // a picture fainter than this cannot be clicked
  // lane CLICK: a picture at least this solid hides, for a press, the bubble it is drawn over as the eye sees it; a
  // fainter one (rising, fading, sent away) lets the bubble that shows through it take the press
  coverAlpha: 0.5,
  shrink: 0.94,             // the layout shrinks every picture by this until none touch
});

const DEG = Math.PI / 180;
const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : (v === v ? v : 0));
const sstep = (a, b, x) => { if (!(b > a)) return x >= b ? 1 : 0; const t = clamp01((x - a) / (b - a)); return t * t * (3 - 2 * t); };

/** How many pictures a pop puts up for an option value. */
export function batchCount(choice, rand = Math.random) {
  const [lo, hi] = FLASH_COUNTS[choice] || FLASH_COUNTS[COUNT_DEFAULT];
  return Math.min(BATCH.max, lo + Math.floor(clamp01(rand()) * (hi - lo + 1) * 0.999999));
}

/** A picture's long side (degrees) in a batch of n: the fewer share the view, the bigger each one comes. */
const LONG_SHARE = [1.18, 1.18, 1.18, 1.18, 1.09, 1, 0.86, 0.78];
export function longFor(n) { return BATCH.longDeg * LONG_SHARE[Math.max(0, Math.min(7, n | 0))]; }

/** Half the width and height (degrees) of the upright box a tilted picture fits in. */
export function boxOf(p) {
  const c = Math.abs(Math.cos(p.tilt * DEG)), s = Math.abs(Math.sin(p.tilt * DEG));
  return { hx: (p.w * c + p.h * s) / 2, hy: (p.w * s + p.h * c) / 2 };
}
/** The air between two pictures' boxes (degrees; negative when they overlap). */
export function airBetween(a, b) {
  const A = boxOf(a), B = boxOf(b);
  return Math.max(Math.abs(a.x - b.x) - A.hx - B.hx, Math.abs(a.y - b.y) - A.hy - B.hy);
}
/** The air between a picture's box and a point (degrees; negative when the point is inside). */
export function airToPoint(p, k) {
  const B = boxOf(p);
  return Math.max(Math.abs(p.x - k[0]) - B.hx, Math.abs(p.y - k[1]) - B.hy);
}

/**
 * Lay a batch out round the line of sight. aspects: each picture's width over height. keepOuts: points (degrees
 * right and up of the line of sight) no picture may come near: the middle of the view, and the watched tile's middle.
 * Returns one entry a picture: { x, y (degrees right and up, the centre), w, h (degrees), tilt (degrees,
 * counter-clockwise as seen), dist (m), out, rot, turn (the drift over its whole life), delayMs (after the batch
 * begins) }. Coordinates are angles on the plane that touches the view sphere at the line of sight.
 *
 * How: the centres start on an ellipse, one to a slot. Then, pass after pass, a picture too near a keep-out is
 * pushed straight away from it, two pictures with too little air between them are pushed apart, and a picture
 * whose box leaves the field is pulled back in; when a dozen passes have not made room, the pictures still in each
 * other's way come a little smaller. It never drops a picture.
 */
export function layoutBatch(aspects, rand = Math.random, { keepOuts = [[0, 0]], motion = 'full' } = {}) {
  const n = Math.min(BATCH.max, aspects.length);
  const out = [];
  if (!n) return out;
  const R = BATCH.ring, th0 = rand() * Math.PI * 2, sense = rand() < 0.5 ? -1 : 1;
  const moving = motion === 'full';
  let delay = 0;
  for (let i = 0; i < n; i++) {
    const a = Math.max(0.5, Math.min(2, Number(aspects[i]) > 0 ? Number(aspects[i]) : 1));
    // wave 12 (fit.js): never past the comfortable view on its long side, never nearer than the rule's nearest
    const long = capLongDeg(longFor(n) * (BATCH.sizeJitter[0] + (BATCH.sizeJitter[1] - BATCH.sizeJitter[0]) * rand()));
    const th = th0 + (Math.PI * 2 * (i + (rand() - 0.5) * BATCH.slotJitter)) / n;
    const tilt = (rand() < 0.5 ? -1 : 1) * (BATCH.tiltDeg[0] + (BATCH.tiltDeg[1] - BATCH.tiltDeg[0]) * rand());
    const dist = capNearM(BATCH.distM[0] + (BATCH.distM[1] - BATCH.distM[0]) * rand());
    const p = { x: R.a * Math.cos(th), y: R.b * Math.sin(th), w: a >= 1 ? long : long * a, h: a >= 1 ? long / a : long, tilt, dist,
      out: 0, rot: 0, turn: 0, delayMs: Math.round(delay) };
    delay += BATCH.staggerMs[0] + (BATCH.staggerMs[1] - BATCH.staggerMs[0]) * rand();
    if (moving) p.turn = (rand() < 0.5 ? -1 : 1) * BATCH.drift.turnDeg * (0.5 + 0.5 * rand());
    out.push(p);
  }
  const F = BATCH.field, keep = BATCH.keepOutDeg, gap = BATCH.gapDeg;
  const inField = (p) => {
    const B = boxOf(p);
    p.x = Math.max(-F.x + B.hx, Math.min(F.x - B.hx, p.x));
    p.y = Math.max(-F.down + B.hy, Math.min(F.up - B.hy, p.y));
  };
  const tight = new Array(n).fill(false);
  for (let pass = 0; pass < 400; pass++) {
    // away from the keep-outs, apart from each other (along the side with the least to go), back inside the field
    for (const p of out) {
      for (const k of keepOuts) {
        for (let step = 0; step < 60 && airToPoint(p, k) < keep; step++) {
          let ux = p.x - k[0], uy = p.y - k[1];
          const L = Math.hypot(ux, uy);
          if (L < 1e-6) { ux = 1; uy = 0; } else { ux /= L; uy /= L; }
          p.x += ux * 0.5; p.y += uy * 0.5;
        }
      }
    }
    for (let i = 0; i < n; i++) {
      for (let j = i + 1; j < n; j++) {
        const a = out[i], b = out[j], A = boxOf(a), B = boxOf(b);
        const ax = Math.abs(a.x - b.x) - A.hx - B.hx, ay = Math.abs(a.y - b.y) - A.hy - B.hy;
        if (Math.max(ax, ay) >= gap) continue;
        const need = (gap - Math.max(ax, ay)) / 2 + 0.02;
        if (ax >= ay) { const s = a.x >= b.x ? 1 : -1; a.x += s * need; b.x -= s * need; }
        else { const s = a.y >= b.y ? 1 : -1; a.y += s * need; b.y -= s * need; }
      }
    }
    for (const p of out) inField(p);
    let bad = false;
    tight.fill(false);
    for (let i = 0; i < n; i++) {
      for (const k of keepOuts) if (airToPoint(out[i], k) < keep - 1e-9) { bad = true; tight[i] = true; }
      for (let j = i + 1; j < n; j++) if (airBetween(out[i], out[j]) < gap - 1e-9) { bad = true; tight[i] = true; tight[j] = true; }
    }
    if (!bad) break;
    // no room after a dozen tries: the pictures still in each other's way come a little smaller, and it goes on
    if (pass % 12 === 11) for (let i = 0; i < n; i++) if (tight[i]) { out[i].w *= BATCH.shrink; out[i].h *= BATCH.shrink; }
  }
  // the drift: the whole batch opens outward from the middle of the view and turns a little round it, as one, so
  // the pictures only ever part (a spread and a rigid turn cannot bring two of them together)
  if (moving) for (const p of out) { p.out = BATCH.drift.spread; p.rot = BATCH.drift.roundDeg * sense; }
  return out;
}

/**
 * The picture inside a frame's own bars (a tall picture padded out to a wide frame, a wide one letterboxed, a card on
 * black): the window to show as shares of the frame { x, y, w, h } with y down, or null when the frame has no bars.
 * lum: a small grey copy of the frame (w x h, 0..255 row major). Two lookers, and the window is what both leave: the
 * feed's (feed/bars.js findInner, imported, the same one that trims a clip's poster: matched padding either side,
 * black or blurred) and darkMargins below (a black backing on any side). One grey pixel more is taken off each cut
 * side so the bar's edge never shows.
 */
export function innerWindow(lum, w, h) {
  if (!lum || w < 16 || h < 16) return null;
  const r = findInner(lum, w, h), d = darkMargins(lum, w, h);
  if (!r && !d) return null;
  let x0 = 0, y0 = 0, x1 = w, y1 = h;
  for (const q of [r, d]) if (q) { x0 = Math.max(x0, q.x0); y0 = Math.max(y0, q.y0); x1 = Math.min(x1, q.x1); y1 = Math.min(y1, q.y1); }
  if (x0 > 0) x0++;
  if (y0 > 0) y0++;
  if (x1 < w) x1--;
  if (y1 < h) y1--;
  if (x1 - x0 < w * BATCH.minInner || y1 - y0 < h * BATCH.minInner) return null;
  return { x: x0 / w, y: y0 / h, w: (x1 - x0) / w, h: (y1 - y0) / h };
}

/**
 * A still's black backing: lines at the frame's edges that are black nearly all the way across, each side on its own
 * (a card on black is seldom centred, which the feed's symmetric padding test does not look for). Returns
 * { x0, y0, x1, y1 } in grey pixels (x1, y1 exclusive) or null when no side has a margin worth cutting.
 */
export function darkMargins(lum, w, h) {
  const B = BATCH.backing;
  const rowDark = (y, xa, xb) => { let n = 0; for (let x = xa; x < xb; x++) if (lum[y * w + x] <= B.lum) n++; return n >= (xb - xa) * B.share; };
  const colDark = (x, ya, yb) => { let n = 0; for (let y = ya; y < yb; y++) if (lum[y * w + x] <= B.lum) n++; return n >= (yb - ya) * B.share; };
  let y0 = 0, y1 = h, x0 = 0, x1 = w;
  while (y0 < h * B.most && rowDark(y0, 0, w)) y0++;
  while (h - y1 < h * B.most && rowDark(y1 - 1, 0, w)) y1--;
  if (y1 - y0 < 4) return null;
  while (x0 < w * B.most && colDark(x0, y0, y1)) x0++;
  while (w - x1 < w * B.most && colDark(x1 - 1, y0, y1)) x1--;
  if (x1 - x0 < 4) return null;
  // with the side margins gone, a card that does not span the frame may show more black above and below
  while (y0 < h * B.most && rowDark(y0, x0, x1)) y0++;
  while (h - y1 < h * B.most && rowDark(y1 - 1, x0, x1)) y1--;
  if (y0 < h * B.least) y0 = 0;
  if (h - y1 < h * B.least) y1 = h;
  if (x0 < w * B.least) x0 = 0;
  if (w - x1 < w * B.least) x1 = w;
  if (!x0 && !y0 && x1 === w && y1 === h) return null;
  return { x0, y0, x1, y1 };
}

/**
 * The part of a natW x natH frame a picture of the given aspect (width over height) is drawn from: [sx, sy, sw, sh]
 * in the frame's pixels. It is the window (the whole frame when null), cut about its middle to the aspect, so a
 * picture is never squeezed: one too tall or too wide for the layout loses its ends instead.
 */
export function sourceRect(natW, natH, win, aspect) {
  let sx = (win ? win.x : 0) * natW, sy = (win ? win.y : 0) * natH, sw = (win ? win.w : 1) * natW, sh = (win ? win.h : 1) * natH;
  const a = sw / (sh || 1), want = aspect > 0 ? aspect : a;
  if (a > want * 1.001) { const nw = sh * want; sx += (sw - nw) / 2; sw = nw; }
  else if (a < want / 1.001) { const nh = sw / want; sy += (sh - nh) / 2; sh = nh; }
  return [sx, sy, sw, sh];
}

/** How far a point is from a picture's own tilted rectangle (degrees; 0 when it lies on the picture). */
export function clearOf(p, k) {
  const c = Math.cos(p.tilt * DEG), s = Math.sin(p.tilt * DEG);
  const dx = k[0] - p.x, dy = k[1] - p.y;
  const lx = Math.abs(dx * c + dy * s) - p.w / 2, ly = Math.abs(-dx * s + dy * c) - p.h / 2;
  return Math.hypot(Math.max(lx, 0), Math.max(ly, 0));
}

/** True when two laid-out pictures really overlap (their tilted rectangles, not their upright boxes). */
export function picturesOverlap(a, b) {
  const axes = [a.tilt * DEG, a.tilt * DEG + Math.PI / 2, b.tilt * DEG, b.tilt * DEG + Math.PI / 2];
  const reach = (p, cx, cy) => {
    const c = Math.cos(p.tilt * DEG), s = Math.sin(p.tilt * DEG);
    return (p.w / 2) * Math.abs(c * cx + s * cy) + (p.h / 2) * Math.abs(-s * cx + c * cy);
  };
  for (const th of axes) {
    const cx = Math.cos(th), cy = Math.sin(th);
    if (Math.abs((a.x - b.x) * cx + (a.y - b.y) * cy) >= reach(a, cx, cy) + reach(b, cx, cy)) return false;
  }
  return true;
}

/**
 * Where one picture is tMs after it was born: { x, y, tilt, scale, alpha, done }. dismissedAt: tMs at which it was
 * clicked away (null: never). Under a motion level other than 'full' it holds its place and its size.
 */
export function pictureAt(p, tMs, { motion = 'full', lifeMs = ON_SCREEN_MS, dismissedAt = null } = {}, out = {}) {
  return pathInto(out, p, tMs, motion === 'full', lifeMs, dismissedAt);
}
function pathInto(out, p, tMs, moving, lifeMs, dismissedAt) {
  const t = Math.max(0, Number(tMs) || 0);
  const u = clamp01(t / lifeMs);
  // (a picture clicked while it is still rising stops rising there: it never brightens on its way out)
  let alpha = sstep(0, BATCH.inMs, dismissedAt != null ? Math.min(t, dismissedAt) : t) * (1 - sstep(lifeMs - BATCH.outMs, lifeMs, t));
  let scale = moving ? BATCH.grow + (1 - BATCH.grow) * (1 - Math.pow(1 - clamp01(t / BATCH.inMs), 3)) : 1;
  let done = t >= lifeMs;
  if (dismissedAt != null) {
    const g = sstep(0, BATCH.dismissMs, t - dismissedAt);
    alpha *= 1 - g;
    if (moving) scale *= 1 - BATCH.dismissShrink * g;
    if (t - dismissedAt >= BATCH.dismissMs) done = true;
  }
  const e = moving ? 1 - (1 - u) * (1 - u) : 0;   // most of the drift early, at rest by the end
  const ang = p.rot * e, k = 1 + p.out * e, c = Math.cos(ang * DEG), s = Math.sin(ang * DEG);
  out.x = (p.x * c - p.y * s) * k; out.y = (p.x * s + p.y * c) * k; out.tilt = p.tilt + ang + p.turn * e;
  out.scale = scale; out.alpha = done ? 0 : alpha; out.done = done;
  return out;
}

/** The fastest a picture's centre moves across the view (degrees a second) when it sits rDeg from the middle: at its birth. */
export function driftPeakDegPerS(rDeg = 25, lifeMs = ON_SCREEN_MS) {
  return (2 * rDeg * Math.hypot(BATCH.drift.spread, BATCH.drift.roundDeg * DEG)) / (lifeMs / 1000);
}

/** How much of one eye's view a laid-out batch covers, 0..1 (also its overdraw in layers: the pictures never overlap). */
export function batchCover(layout, hDeg = 52, vDeg = 48) {
  let area = 0;
  for (const p of layout) area += p.w * p.h;
  return area / (4 * hDeg * vDeg);
}

/**
 * The picture's frame in space: out = { c: centre, r: half-width vector, u: half-height vector } (plain arrays, the
 * batch's space). frame = { o, f, r, u }: where the head was and its forward, right and up when the batch appeared.
 */
export function quadOf(frame, s, p, out = { c: [0, 0, 0], r: [0, 0, 0], u: [0, 0, 0] }) {
  const tx = Math.tan(s.x * DEG), ty = Math.tan(s.y * DEG);
  let dx = frame.f[0] + frame.r[0] * tx + frame.u[0] * ty, dy = frame.f[1] + frame.r[1] * tx + frame.u[1] * ty, dz = frame.f[2] + frame.r[2] * tx + frame.u[2] * ty;
  const L = Math.hypot(dx, dy, dz) || 1;
  dx /= L; dy /= L; dz /= L;
  // the picture faces where the head was: right = d x up, up = right x d, then the tilt about d
  let rx = dy * frame.u[2] - dz * frame.u[1], ry = dz * frame.u[0] - dx * frame.u[2], rz = dx * frame.u[1] - dy * frame.u[0];
  const RL = Math.hypot(rx, ry, rz) || 1;
  rx /= RL; ry /= RL; rz /= RL;
  const ux = ry * dz - rz * dy, uy = rz * dx - rx * dz, uz = rx * dy - ry * dx;
  const c = Math.cos(s.tilt * DEG), sn = Math.sin(s.tilt * DEG);
  const hw = p.dist * Math.tan((p.w / 2) * DEG) * s.scale, hh = p.dist * Math.tan((p.h / 2) * DEG) * s.scale;
  out.c[0] = frame.o[0] + dx * p.dist; out.c[1] = frame.o[1] + dy * p.dist; out.c[2] = frame.o[2] + dz * p.dist;
  out.r[0] = (rx * c + ux * sn) * hw; out.r[1] = (ry * c + uy * sn) * hw; out.r[2] = (rz * c + uz * sn) * hw;
  out.u[0] = (ux * c - rx * sn) * hh; out.u[1] = (uy * c - ry * sn) * hh; out.u[2] = (uz * c - rz * sn) * hh;
  return out;
}

/**
 * A ray against one picture: the distance along the ray (dir a unit vector) to where it crosses the picture, or -1
 * when it misses. q = { c, r, u } from quadOf.
 */
export function rayQuad(origin, dir, q) {
  const nx = q.r[1] * q.u[2] - q.r[2] * q.u[1], ny = q.r[2] * q.u[0] - q.r[0] * q.u[2], nz = q.r[0] * q.u[1] - q.r[1] * q.u[0];
  const den = dir[0] * nx + dir[1] * ny + dir[2] * nz;
  if (Math.abs(den) < 1e-12) return -1;
  const t = ((q.c[0] - origin[0]) * nx + (q.c[1] - origin[1]) * ny + (q.c[2] - origin[2]) * nz) / den;
  if (!(t > 0)) return -1;
  const px = origin[0] + dir[0] * t - q.c[0], py = origin[1] + dir[1] * t - q.c[1], pz = origin[2] + dir[2] * t - q.c[2];
  const a = (px * q.r[0] + py * q.r[1] + pz * q.r[2]) / (q.r[0] * q.r[0] + q.r[1] * q.r[1] + q.r[2] * q.r[2] || 1);
  const b = (px * q.u[0] + py * q.u[1] + pz * q.u[2]) / (q.u[0] * q.u[0] + q.u[1] * q.u[1] + q.u[2] * q.u[2] || 1);
  return Math.abs(a) <= 1 && Math.abs(b) <= 1 ? t : -1;
}

/**
 * Lane CLICK: the live picture drawn over a direction as seen from origin (the eye), or null. The pictures are drawn
 * over everything whatever its distance (no depth test), so any crossing ahead of the eye counts, nearer or farther
 * than what lies on that line. Only a picture at least minAlpha solid counts (BATCH.coverAlpha), and only one that
 * also(slot) accepts when that is given.
 */
export function coveringSlot(slots, origin, dir, minAlpha = BATCH.coverAlpha, also = null) {
  let best = null;
  for (const s of slots) {
    // a picture already sent away (its 300 ms quick out) hides nothing from the next press: it cannot leave twice
    if (!s || !s.live || s.dismissedAt != null || !(s.alpha >= minAlpha) || (also && !also(s))) continue;
    if (rayQuad(origin, dir, s.quad) > 0 && (!best || s.alpha > best.alpha)) best = s;
  }
  return best;
}

/** A direction (the batch's space) as degrees right and up of the frame's line of sight, or null when it is behind or far aside. */
export function planePoint(frame, d) {
  const f = d[0] * frame.f[0] + d[1] * frame.f[1] + d[2] * frame.f[2];
  if (!(f > 0.5)) return null;
  const r = d[0] * frame.r[0] + d[1] * frame.r[1] + d[2] * frame.r[2], u = d[0] * frame.u[0] + d[1] * frame.u[1] + d[2] * frame.u[2];
  return [Math.atan2(r, f) / DEG, Math.atan2(u, f) / DEG];
}

const VERT = /* glsl */`
attribute vec3 aCentre;
attribute vec3 aRight;
attribute vec3 aUp;
attribute vec3 aLook;     // layer, alpha, width over height
varying vec2 vUv;
varying vec3 vLook;
void main() {
  vUv = uv;
  vLook = aLook;
  vec3 p = aCentre + position.x * aRight + position.y * aUp;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(p, 1.0);
}`;
const FRAG = /* glsl */`
precision highp sampler2DArray;
uniform sampler2DArray uPics;
uniform float uCorner;
uniform float uFeather;
varying vec2 vUv;
varying vec3 vLook;
void main() {
  vec4 c = texture(uPics, vec3(vUv.x, 1.0 - vUv.y, vLook.x));
  // a soft rounded rectangle measured in short sides, so a tall picture loses its edges as softly as a wide one
  vec2 size = vLook.z >= 1.0 ? vec2(vLook.z, 1.0) : vec2(1.0, 1.0 / vLook.z);
  vec2 q = abs((vUv - 0.5) * size) - 0.5 * size + uCorner;
  float d = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - uCorner;
  float a = (1.0 - smoothstep(-uFeather, 0.0, d)) * vLook.y;
  gl_FragColor = vec4(c.rgb, a);
  #include <colorspace_fragment>
}`;

function defaultCanvas(w, h) {
  if (typeof document !== 'undefined' && document.createElement) {
    const c = document.createElement('canvas');
    c.width = w; c.height = h;
    return c;
  }
  if (typeof OffscreenCanvas !== 'undefined') return new OffscreenCanvas(w, h);
  throw new Error('dome flash batch: no canvas available');
}

/**
 * createFlashBatch({ THREE, renderer, xr, motion?, now?, rand?, createCanvas?, allow?, onDismiss? }) ->
 *   { mesh, warm(scene), prepare(image), show(images, { keepDirs? }), tick(mul), onRay(evt), dismiss(slot, hand?),
 *     live(), stats(), trianglesPerEye(), dispose() }
 * show(): images are decoded pictures (anything a 2D canvas draws) or what prepare() gave back for them; a picture
 * is shown without its own bars or backing (prepare reads them); keepDirs are directions in the rig (the watched
 * tile's middle) to keep clear beside the middle of the view. Returns the number of pictures the batch will put up,
 * or 0 when the comfort guard refuses it. onDismiss({ point (world), hand, slot }) runs when a click sends one away.
 * Lane CLICK: yieldRay(worldRay), when given, is asked whenever a pointer's ray crosses a picture; true means a bubble
 * the eye sees uncovered lies on that ray, and the picture then lets the ray pass (it is not a hit, for the hover or
 * the press). covers(eyeWorld, pointWorld) answers the picture drawn over that point as the eye sees it, or null.
 */
export function createFlashBatch({ THREE, renderer = null, xr, motion = () => 'full', rand = Math.random, createCanvas = defaultCanvas,
  now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now()), allow = allowFlash, onDismiss = null, yieldRay = null }) {
  const N = BATCH.max, CELL = BATCH.cellPx, LAYER = CELL * CELL * 4;
  const data = new Uint8Array(LAYER * N);
  const tex = new THREE.DataArrayTexture(data, CELL, CELL, N);
  tex.format = THREE.RGBAFormat;
  tex.type = THREE.UnsignedByteType;
  tex.minFilter = THREE.LinearFilter;
  tex.magFilter = THREE.LinearFilter;
  tex.generateMipmaps = false;
  if ('colorSpace' in tex && THREE.SRGBColorSpace) tex.colorSpace = THREE.SRGBColorSpace;
  tex.needsUpdate = true;
  const scratch = createCanvas(CELL, CELL);
  let ctx = null;
  try { ctx = scratch.getContext('2d', { willReadFrequently: true }); } catch (e) { ctx = null; }

  const geo = new THREE.InstancedBufferGeometry();
  geo.setAttribute('position', new THREE.BufferAttribute(new Float32Array([-1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0]), 3));
  geo.setAttribute('uv', new THREE.BufferAttribute(new Float32Array([0, 0, 1, 0, 1, 1, 0, 1]), 2));
  geo.setIndex([0, 1, 2, 0, 2, 3]);
  const inst = (size) => new THREE.InstancedBufferAttribute(new Float32Array(N * size), size).setUsage(THREE.DynamicDrawUsage);
  const aCentre = inst(3), aRight = inst(3), aUp = inst(3), aLook = inst(3);
  geo.setAttribute('aCentre', aCentre);
  geo.setAttribute('aRight', aRight);
  geo.setAttribute('aUp', aUp);
  geo.setAttribute('aLook', aLook);
  geo.instanceCount = 0;
  const U = { uPics: { value: tex }, uCorner: { value: BATCH.cornerShare }, uFeather: { value: BATCH.featherShare } };
  const material = new THREE.ShaderMaterial({ uniforms: U, vertexShader: VERT, fragmentShader: FRAG, transparent: true,
    depthTest: false, depthWrite: false, side: THREE.DoubleSide });
  material.toneMapped = false;
  const mesh = new THREE.Mesh(geo, material);
  mesh.name = 'dome-flash-batch';
  mesh.renderOrder = 12;          // over the washes and the spiral, under the subliminal's word (15)
  mesh.frustumCulled = false;
  mesh.visible = false;

  // one slot a layer: { live, p (its layout entry), bornAt, dismissedAt, quad, state }
  const slots = [];
  for (let i = 0; i < N; i++) slots.push({ i, live: false, p: null, bornAt: 0, dismissedAt: null, aspect: 1, alpha: 0, quad: { c: [0, 0, 0], r: [0, 0, 0], u: [0, 0, 0] } });
  const waiting = [];             // pictures of the current batch whose layer is not written yet: { img, p, at }
  const frame = { o: [0, 0, 0], f: [0, 0, -1], r: [1, 0, 0], u: [0, 1, 0] };
  const st = { batches: 0, shown: 0, dismissed: 0, refused: 0, failed: 0, lastCount: 0, lastCover: 0, uploads: 0, motion: 'full', read: 0, cropped: 0, yields: 0 };
  const _f = new THREE.Vector3(), _r = new THREE.Vector3(), _u = new THREE.Vector3(), _up = new THREE.Vector3(0, 1, 0);
  const _inv = new THREE.Matrix4(), _ray = new THREE.Ray(), _pt = new THREE.Vector3();
  const hitPts = [new THREE.Vector3(), new THREE.Vector3(), new THREE.Vector3(), new THREE.Vector3()];
  let hitCursor = 0;
  const _o3 = [0, 0, 0], _d3 = [0, 0, 0], _s = { x: 0, y: 0, tilt: 0, scale: 1, alpha: 0, done: false };

  function setFrame() {
    const h = xr.head;
    _f.set(0, 0, -1).applyQuaternion(h.quaternion);
    _r.crossVectors(_f, _up);
    if (_r.lengthSq() < 0.0025) _r.set(1, 0, 0).applyQuaternion(h.quaternion);   // looking straight up or down
    _r.normalize();
    _u.crossVectors(_r, _f).normalize();
    frame.o[0] = h.position.x; frame.o[1] = h.position.y; frame.o[2] = h.position.z;
    frame.f[0] = _f.x; frame.f[1] = _f.y; frame.f[2] = _f.z;
    frame.r[0] = _r.x; frame.r[1] = _r.y; frame.r[2] = _r.z;
    frame.u[0] = _u.x; frame.u[1] = _u.y; frame.u[2] = _u.z;
  }

  /**
   * Read a decoded picture once, before it is shown: its size and the picture inside its own bars, if it has any.
   * Returns { img, nw, nh, win, aspect }. The caller does this as each picture arrives, so the pop's own frame does
   * no reading; show() does it for any picture handed over bare.
   */
  let grey = null, gctx = null;
  function prepare(img) {
    if (!img) return null;
    if (img.img) return img;
    const nw = img.naturalWidth || img.videoWidth || img.width || 1, nh = img.naturalHeight || img.videoHeight || img.height || 1;
    let win = null;
    try {
      const w = BATCH.greyPx, h = Math.max(16, Math.min(BATCH.greyPx * 2, Math.round((BATCH.greyPx * nh) / nw)));
      if (!grey) { grey = createCanvas(w, h); gctx = grey.getContext('2d', { willReadFrequently: true }); }
      grey.width = w; grey.height = h;
      gctx.drawImage(img, 0, 0, w, h);
      const px = gctx.getImageData(0, 0, w, h).data;
      if (px && px.length >= w * h * 4) {
        const lum = new Uint8Array(w * h);
        for (let i = 0, j = 0; j < lum.length; i += 4, j++) lum[j] = (px[i] * 77 + px[i + 1] * 150 + px[i + 2] * 29) >> 8;
        win = innerWindow(lum, w, h);
      }
    } catch (e) { win = null; }
    st.read++;
    if (win) st.cropped++;
    return { img, nw, nh, win, aspect: (nw * (win ? win.w : 1)) / (nh * (win ? win.h : 1)) };
  }

  function show(images, { keepDirs = null } = {}) {
    const imgs = (images || []).filter(Boolean).slice(0, N).map(prepare);
    if (!imgs.length) return 0;
    const t = now();
    setFrame();
    const keepOuts = [[0, 0]];
    for (const d of keepDirs || []) { const k = d && planePoint(frame, d); if (k) keepOuts.push(k); }
    st.motion = motion();
    const aspects = imgs.map((it) => it.aspect);
    const layout = layoutBatch(aspects, rand, { keepOuts, motion: st.motion });
    const cover = batchCover(layout);
    if (!allow(cover, t)) { st.refused++; return 0; }
    // one batch at a time: what is still up from the pop before leaves with the quick out, and frees its layer
    for (const s of slots) {
      if (!s.live) continue;
      if (t < s.bornAt) s.live = false;                       // not yet born: it never shows
      else if (s.dismissedAt == null) s.dismissedAt = t - s.bornAt;
    }
    waiting.length = 0;
    for (let i = 0; i < layout.length; i++) waiting.push({ it: imgs[i], p: layout[i], at: t + layout[i].delayMs });
    if (mesh.parent !== xr.rig) xr.rig.add(mesh);
    st.batches++;
    st.lastCount = layout.length;
    st.lastCover = cover;
    return layout.length;
  }

  /** Write one waiting picture into a free layer (at most one a frame). Returns true when one was written. */
  function writeOne() {
    if (!waiting.length) return false;
    const s = slots.find((x) => !x.live);
    if (!s) return false;
    const w = waiting.shift();
    try {
      // the picture itself fills the layer: its own bars are left out, and it is cut to its quad's shape, never squeezed
      const src = sourceRect(w.it.nw, w.it.nh, w.it.win, w.p.w / w.p.h);
      ctx.clearRect(0, 0, CELL, CELL);
      ctx.drawImage(w.it.img, src[0], src[1], src[2], src[3], 0, 0, CELL, CELL);
      const px = ctx.getImageData(0, 0, CELL, CELL).data;
      if (px.length >= LAYER) data.set(px.length === LAYER ? px : px.subarray(0, LAYER), s.i * LAYER);
      if (typeof tex.addLayerUpdate === 'function') tex.addLayerUpdate(s.i);
      tex.needsUpdate = true;
      st.uploads++;
    } catch (e) { st.failed++; return true; }
    s.live = true; s.p = w.p; s.aspect = w.p.w / w.p.h; s.dismissedAt = null; s.alpha = 0; s.cut = !!w.it.win;
    s.bornAt = Math.max(w.at, now() + 12);   // never in the frame its layer is uploaded
    st.shown++;
    return true;
  }

  /** One rendered frame. mul = the pictures' cap (the watched-tile look and the dome's quiet). */
  function tick(mul = 1) {
    const m = mul > 0 ? (mul < 1 ? mul : 1) : 0;
    writeOne();
    const t = now();
    let n = 0;
    for (const s of slots) {
      if (!s.live) continue;
      const age = t - s.bornAt;
      if (age < 0) { s.alpha = 0; continue; }
      const a = pathInto(_s, s.p, age, st.motion === 'full', ON_SCREEN_MS, s.dismissedAt);
      if (a.done) { s.live = false; s.alpha = 0; continue; }
      s.alpha = a.alpha * m;
      quadOf(frame, a, s.p, s.quad);
      aCentre.setXYZ(n, s.quad.c[0], s.quad.c[1], s.quad.c[2]);
      aRight.setXYZ(n, s.quad.r[0], s.quad.r[1], s.quad.r[2]);
      aUp.setXYZ(n, s.quad.u[0], s.quad.u[1], s.quad.u[2]);
      aLook.setXYZ(n, s.i, s.alpha, s.aspect);
      n++;
    }
    geo.instanceCount = n;
    if (n) { aCentre.needsUpdate = true; aRight.needsUpdate = true; aUp.needsUpdate = true; aLook.needsUpdate = true; }
    mesh.visible = n > 0;
  }

  /** The live picture a ray (the batch's space) crosses first: { slot, t } or null. */
  function pick(origin, dir) {
    let best = null;
    for (const s of slots) {
      if (!s.live || s.alpha < BATCH.hitAlpha || now() < s.bornAt) continue;
      const t = rayQuad(origin, dir, s.quad);
      if (t > 0 && (!best || t < best.t)) best = { slot: s, t };
    }
    return best;
  }
  // the session casts every pointer at the ray targets and hands the press to the nearest
  mesh.raycast = function raycast(raycaster, intersects) {
    if (!mesh.visible) return;
    _inv.copy(mesh.matrixWorld).invert();
    _ray.copy(raycaster.ray).applyMatrix4(_inv);
    _o3[0] = _ray.origin.x; _o3[1] = _ray.origin.y; _o3[2] = _ray.origin.z;
    _d3[0] = _ray.direction.x; _d3[1] = _ray.direction.y; _d3[2] = _ray.direction.z;
    const hit = pick(_o3, _d3);
    if (!hit) return;
    // a bubble the eye sees uncovered on this very ray wins over the picture (lane CLICK: the hand's ray can cross a
    // picture that, from the eye, is not over the bubble, or a faint one the bubble shows through)
    if (yieldRay) { let y = false; try { y = !!yieldRay(raycaster.ray); } catch (e) { y = false; } if (y) { st.yields++; return; } }
    const pt = hitPts[hitCursor++ % hitPts.length];
    pt.copy(_ray.direction).multiplyScalar(hit.t).add(_ray.origin).applyMatrix4(mesh.matrixWorld);
    intersects.push({ distance: raycaster.ray.origin.distanceTo(pt), point: pt, object: mesh, instanceId: hit.slot.i });
  };

  function dismiss(i, hand = null, point = null) {
    const s = slots[i];
    if (!s || !s.live) return false;
    if (s.dismissedAt != null) return true;          // already on its way out: the press is still ours
    s.dismissedAt = Math.max(0, now() - s.bornAt);
    st.dismissed++;
    if (onDismiss) {
      if (point) _pt.copy(point); else { _pt.set(s.quad.c[0], s.quad.c[1], s.quad.c[2]); mesh.updateWorldMatrix(true, false); _pt.applyMatrix4(mesh.matrixWorld); }
      try { onDismiss({ point: _pt, hand, slot: i }); } catch (e) { /* a listener never stops the show */ }
    }
    return true;
  }

  /** A pointer on the batch (the session's ray target door): a press on a picture sends it away and is claimed. */
  function onRay(evt) {
    if (!evt || evt.phase !== 'down' || !evt.point) return false;
    // which picture: the one whose plane the point lies on, inside its edges
    mesh.updateWorldMatrix(true, false);
    _inv.copy(mesh.matrixWorld).invert();
    _pt.copy(evt.point).applyMatrix4(_inv);
    let best = null, bd = Infinity;
    for (const s of slots) {
      if (!s.live || s.alpha < BATCH.hitAlpha) continue;
      const q = s.quad;
      const px = _pt.x - q.c[0], py = _pt.y - q.c[1], pz = _pt.z - q.c[2];
      const a = (px * q.r[0] + py * q.r[1] + pz * q.r[2]) / (q.r[0] * q.r[0] + q.r[1] * q.r[1] + q.r[2] * q.r[2] || 1);
      const b = (px * q.u[0] + py * q.u[1] + pz * q.u[2]) / (q.u[0] * q.u[0] + q.u[1] * q.u[1] + q.u[2] * q.u[2] || 1);
      if (Math.abs(a) > 1.02 || Math.abs(b) > 1.02) continue;
      const off = Math.abs(px * (q.r[1] * q.u[2] - q.r[2] * q.u[1]) + py * (q.r[2] * q.u[0] - q.r[0] * q.u[2]) + pz * (q.r[0] * q.u[1] - q.r[1] * q.u[0]));
      if (off < bd) { bd = off; best = s; }
    }
    if (!best) return false;
    dismiss(best.i, evt.hand || null, evt.point);
    return true;
  }

  /**
   * The live picture drawn over pointW as seen from eyeW (both world), at least minAlpha solid, or null. With rayW (a
   * world THREE.Ray, the pointer's), only a picture that ray also crosses counts: a picture the eye sees over a bubble
   * hides it from the press only when the press could land on that picture instead.
   */
  const _ci = new THREE.Matrix4(), _ce = new THREE.Vector3(), _cp = new THREE.Vector3(), _ceA = [0, 0, 0], _cdA = [0, 0, 0];
  const _cr = new THREE.Ray(), _crO = [0, 0, 0], _crD = [0, 0, 0];
  const onRayToo = (s) => rayQuad(_crO, _crD, s.quad) > 0;
  function covers(eyeW, pointW, minAlpha = BATCH.coverAlpha, rayW = null) {
    if (!mesh.visible || !mesh.parent || !eyeW || !pointW) return null;
    mesh.updateWorldMatrix(true, false);
    _ci.copy(mesh.matrixWorld).invert();
    _ce.copy(eyeW).applyMatrix4(_ci);
    _cp.copy(pointW).applyMatrix4(_ci).sub(_ce);
    const L = _cp.length();
    if (!(L > 1e-6)) return null;
    _ceA[0] = _ce.x; _ceA[1] = _ce.y; _ceA[2] = _ce.z;
    _cdA[0] = _cp.x / L; _cdA[1] = _cp.y / L; _cdA[2] = _cp.z / L;
    if (rayW) {
      _cr.copy(rayW).applyMatrix4(_ci);
      _crO[0] = _cr.origin.x; _crO[1] = _cr.origin.y; _crO[2] = _cr.origin.z;
      _crD[0] = _cr.direction.x; _crD[1] = _cr.direction.y; _crD[2] = _cr.direction.z;
    }
    return coveringSlot(slots, _ceA, _cdA, minAlpha, rayW ? onRayToo : null);
  }

  function warm(scene) {
    try { if (renderer && renderer.initTexture) renderer.initTexture(tex); } catch (e) { /* uploaded with the first batch instead */ }
    try { if (renderer && renderer.compile && scene && xr.head) renderer.compile(mesh, xr.head, scene); } catch (e) { /* ignore */ }
  }

  return {
    mesh, material, texture: tex, slots, frame, warm, prepare, show, tick, onRay, dismiss, pick, covers,
    live: () => waiting.length > 0 || slots.some((s) => s.live),
    trianglesPerEye: () => 2 * geo.instanceCount,
    stats: () => ({ batches: st.batches, shown: st.shown, dismissed: st.dismissed, refused: st.refused, failed: st.failed, uploads: st.uploads,
      live: slots.filter((s) => s.live).length, waiting: waiting.length, drawn: geo.instanceCount, lastCount: st.lastCount,
      cover: Math.round(st.lastCover * 1000) / 1000, motion: st.motion, read: st.read, cropped: st.cropped, yields: st.yields }),
    dispose() {
      waiting.length = 0;
      for (const s of slots) s.live = false;
      if (mesh.parent) mesh.parent.remove(mesh);
      try { geo.dispose(); material.dispose(); tex.dispose(); } catch (e) { /* ignore */ }
    },
  };
}
