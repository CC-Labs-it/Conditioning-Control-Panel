/* ui/season-snow-ledge.js - settled snow on one top edge (lane SNOW2, Christmas update round 2, 2026-12-16; brief
 * handoff-1216/tc-christmas/BRIEF-2.md). A port of CCP's Services/Season/SnowLedge.cs (release 7.4.7) with its numbers:
 * a 1D height map that falling flakes melt into, that slumps toward its neighbours, that builds toward a full cap at its
 * own pace, and that a hover or a press knocks off. Pure: no DOM, no clock, its own seeded random (never the sim's rng).
 * Units are CSS px (CCP's are DIP, the same size on a 100 % screen).
 *
 * Two changes for a web page, both named where they are made: CCP measures each element's real top contour from its
 * pixels (SnowSilhouette); here the contour is the rounded rectangle the walk reads from the element's corner radius, and
 * the same slope rule turns it into how much snow each cell can hold. And the height ceiling is also capped by the free
 * room above the edge (setRoom), so a pile never reaches down over the price or the name of the tile above it. */

/** Mockup pixels to DIP in CCP (its mockups were shot at 125 %); kept so the cell size and the slump angle match. */
export const P = 0.8;
export const CELL = 3 * P;
/** Slump: a step steeper than this spills a quarter of the excess sideways (CCP Relax). */
export const REPOSE = 1.5 * P;
export const MOUND = 0, TWO_HUMPS = 1, BANK = 2, DUSTING = 3, PATCHY = 4, CORNICE = 5;
const DEPOSIT_W = [0.12, 0.22, 0.32, 0.22, 0.12];

/** A small seeded random (mulberry32): the same edge always gets the same shape, drips and glints. */
export function seeded(seed) {
  let a = (seed >>> 0) || 1;
  const next = () => {
    a = (a + 0x6D2B79F5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
  next.int = (n) => Math.floor(next() * n);
  return next;
}
export const rnd = (r, a, b) => a + r() * (b - a);
/** The stable hash CCP seeds a ledge with (SnowScene.StableHash). */
export function stableHash(s) {
  let h = 17;
  for (const ch of String(s)) h = (Math.imul(h, 31) + ch.charCodeAt(0)) | 0;
  return h & 0x7FFFFFFF;
}

/** Cap height ceiling: wider edges carry deeper snow (CCP: 8 + 6.5 % of the width, 8 to 32). */
export const maxHeightFor = (width) => Math.min(32, Math.max(8, 8 + width * 0.065));
export const cellsFor = (width) => Math.max(3, Math.ceil(width / CELL) + 1);

function pickFamily(r, w) {
  const u = r();
  if (w < 170) return u < 0.62 ? DUSTING : u < 0.78 ? PATCHY : u < 0.9 ? MOUND : BANK;
  return u < 0.17 ? MOUND : u < 0.34 ? TWO_HUMPS : u < 0.5 ? BANK : u < 0.67 ? DUSTING : u < 0.84 ? PATCHY : CORNICE;
}
const G = (x, c, w) => { const q = (x - c) / w; return Math.exp(-q * q); };

/** Fill v with the family's shape (0..1 along the edge); answers the share of the ceiling the tallest point reaches. */
function profile(l, r, v, n) {
  l.side = r() < 0.5 ? -1 : 1;
  const f1 = rnd(r, 7, 13), f2 = rnd(r, 17, 29), p1 = rnd(r, 0, 6.28), p2 = rnd(r, 0, 6.28);
  const rip = rnd(r, 0.02, 0.07);
  const c1 = rnd(r, 0.25, 0.75), c2 = rnd(r, 0.15, 0.4), c3 = rnd(r, 0.6, 0.88);
  const w1 = rnd(r, 0.18, 0.34), w2 = rnd(r, 0.08, 0.16), w3 = rnd(r, 0.08, 0.16), a3 = rnd(r, 0.5, 1);
  const gaps = 2 + r.int(3), gc = [], gw = [];
  for (let g = 0; g < gaps; g++) { gc.push(rnd(r, 0.08, 0.92)); gw.push(rnd(r, 0.04, 0.1)); }
  for (let i = 0; i < n; i++) {
    const x = n > 1 ? i / (n - 1) : 0.5;
    const e = l.side > 0 ? x : 1 - x;
    const ripple = rip * (Math.sin(x * f1 + p1) + 0.6 * Math.sin(x * f2 + p2));
    let y;
    switch (l.family) {
      case MOUND: y = 0.12 + G(x, c1, w1) + ripple; break;
      case TWO_HUMPS: y = 0.12 + G(x, c2, w2 + 0.04) + a3 * G(x, c3, w3 + 0.04) + ripple; break;
      case BANK: y = 0.08 + Math.pow(e, 2.2) + ripple; break;
      case DUSTING: y = 0.75 + ripple * 2.2; break;
      case PATCHY: y = 0.55 + 0.45 * G(x, c1, w1) + ripple * 2; break;
      default: y = 0.06 + Math.pow(e, 3) * (e > 0.94 ? 1 - (e - 0.94) * 4 : 1) + ripple;   // cornice
    }
    if (l.family === PATCHY) for (let g = 0; g < gaps; g++) { const q = Math.abs(x - gc[g]) / gw[g]; if (q < 1) y *= Math.min(1, Math.max(0, q * 1.6 - 0.6)); }
    v[i] = y;
  }
  switch (l.family) {
    case DUSTING: return rnd(r, 0.12, 0.24);
    case PATCHY: return rnd(r, 0.2, 0.4);
    case MOUND: return rnd(r, 0.4, 0.75);
    case TWO_HUMPS: return rnd(r, 0.35, 0.65);
    case BANK: return rnd(r, 0.45, 0.8);
    default: return rnd(r, 0.55, 0.85);
  }
}

function resample(a, n) {
  if (a.length === n) return a;
  const o = new Float32Array(n), on = a.length;
  if (!on) return o;
  for (let i = 0; i < n; i++) {
    const src = on <= 1 ? 0 : i * (on - 1) / Math.max(1, n - 1);
    const x = Math.min(on - 1, Math.floor(src)), y = Math.min(on - 1, x + 1), t = src - x;
    o[i] = a[x] * (1 - t) + a[y] * t;
  }
  return o;
}

/**
 * The ground of a rounded top edge, per cell: how far below the edge's top the surface is (gnd) and how much of the
 * ceiling the cell can hold (sup). The slope rule is CCP's SetGround: capacity 1.15 - 1.25 x slope, so the steep sides of
 * a rounded corner hold nothing and the flat top holds it all. radius 0 = a square edge.
 */
export function roundGround(n, width, radius) {
  const gnd = new Float32Array(n), sup = new Float32Array(n).fill(1);
  const r = Math.max(0, Math.min(radius || 0, width / 2));
  if (r < 0.5) return { gnd, sup };
  for (let i = 0; i < n; i++) {
    const x = n > 1 ? i * width / (n - 1) : width / 2;
    const d = Math.min(x, width - x);
    if (d >= r) continue;
    const q = r - d, root = Math.sqrt(Math.max(0, r * r - q * q));
    gnd[i] = r - root;
    const slope = root > 0.01 ? q / root : 99;
    sup[i] = Math.min(1, Math.max(0, 1.15 - slope * 1.25));
  }
  return { gnd, sup };
}

/** A new ledge over [x0, x1] at top y (rh = the element's height). Seeded: the same seed gives the same snow. */
export function createLedge({ x0, x1, y, rh = 40, seed = 1, radius = 0, room = Infinity }) {
  const l = {
    x0, x1, y, rh, seed, radius, room, n: 0, h: new Float32Array(0), tBase: new Float32Array(0), t: new Float32Array(0),
    gnd: new Float32Array(0), sup: new Float32Array(0), maxH: 8, family: DUSTING, side: 1, buildSecs: 180,
    drips: [], glints: [], madeWidth: 0, version: 0, urgent: true, wobbleAt: -10, wobbleAmp: 0, pending: 0, grown: 0,
    alpha: 1, fade: 1, shown: true, occluded: false, found: true, lastSeen: 0, key: null, clip: null, restored: false,
  };
  shape(l, seeded(seed), true);
  return l;
}

export const widthOf = (l) => l.x1 - l.x0;
export const cellW = (l) => (l.n > 1 ? widthOf(l) / (l.n - 1) : widthOf(l));
const ceilingFor = (l) => Math.min(maxHeightFor(widthOf(l)), Math.max(0, l.room));

function shape(l, r, fresh) {
  const w = widthOf(l);
  l.madeWidth = w;
  const n = cellsFor(w);
  const oldMax = l.maxH;
  l.maxH = ceilingFor(l);
  if (fresh || !l.h.length) {
    l.n = n;
    l.h = new Float32Array(n);
    // no two caps alike (owner 2026-12-01, "the piles all look samey"): each edge draws a family from its own seed
    l.family = pickFamily(r, w);
    const v = new Float32Array(n);
    const fill = profile(l, r, v, n);
    // one side of a page catches more than the other
    const side = 0.75 + 0.25 * Math.sin(l.x0 * 0.0029 + 1.7);
    let top = 0;
    for (let i = 0; i < n; i++) top = Math.max(top, v[i]);
    l.tBase = new Float32Array(n);
    for (let i = 0; i < n; i++) l.tBase[i] = top <= 0 ? 0 : Math.max(0, v[i]) / top * fill * side * 0.85 * l.maxH;
    // coverage on arrival (owner 2026-12-01): about half the edges full, a quarter half covered, a quarter a dusting
    const u = r();
    const cov = u < 0.5 ? 1 : u < 0.75 ? rnd(r, 0.42, 0.58) : rnd(r, 0.18, 0.28);
    l.buildSecs = rnd(r, 40, 90);
    l.t = new Float32Array(l.tBase);
    for (let i = 0; i < n; i++) l.h[i] = l.tBase[i] * cov;
  } else if (n !== l.n) {
    const h = resample(l.h, n);
    for (let i = 0; i < n; i++) h[i] = Math.min(l.maxH, h[i]);
    l.h = h; l.n = n;
    l.tBase = resample(l.tBase, n); l.t = resample(l.t, n);
  } else if (oldMax > 0 && l.maxH < oldMax) {
    const k = l.maxH / oldMax;
    for (let i = 0; i < n; i++) { l.tBase[i] *= k; l.t[i] *= k; l.h[i] = Math.min(l.h[i], l.maxH); }
  }
  ground(l, fresh);
  // decor from the ledge's own seed: the same drips every time this edge is shaped
  const dr = seeded(Math.imul(l.seed, 31) + 7);
  const drips = [];
  const icicles = w > 60 && dr() < 0.3;
  const k = icicles ? Math.max(2, Math.floor(w / 26)) : dr.int(3);
  for (let j = 0; j < k; j++) {
    if (w > 24 && (icicles || dr() < 0.6)) {
      drips.push({ frac: (6 + dr() * (w - 12)) / w, len: icicles ? rnd(dr, 2.5, 8.5) : rnd(dr, 0.8, 2.6), wd: icicles ? rnd(dr, 1.2, 2.4) : rnd(dr, 1.8, 3.6) });
    }
  }
  drips.sort((a, b) => b.frac - a.frac);
  l.drips = drips;
  const g = Math.max(1, Math.floor(w / 64));
  l.glints = [];
  for (let j = 0; j < g; j++) l.glints.push({ frac: dr(), ph: dr() * 6.28, sp: rnd(dr, 0.5, 1.4) });
  l.version++; l.urgent = true;
}

/** Rest the snow on the edge's rounded contour; the first time, the starting profile is shaped by what each cell holds. */
function ground(l, first) {
  const { gnd, sup } = roundGround(l.n, widthOf(l), l.radius);
  l.gnd = gnd; l.sup = sup;
  for (let c = 0; c < l.n; c++) {
    l.t[c] = l.tBase[c] * sup[c];
    l.h[c] = first && !l.restored ? l.h[c] * sup[c] : Math.min(l.h[c], sup[c] * l.maxH);
  }
}

/** How much of the ceiling a cell can hold (0 on a steep corner, 1 on the flat top). */
export const hold = (l, c) => (l.sup.length ? l.sup[c] : 1);
/** The cap's surface over a cell, in page px. */
export const topAt = (l, c) => l.y + (l.gnd[c] || 0) - l.h[c];

/** The element moved or resized: follow it. Inside a quarter of the width it was shaped at the profile only stretches
 *  (a hover scale never touches it); past that it is resampled once. A new corner radius or room re-grounds it. */
export function place(l, x0, x1, y, rh, radius = l.radius, room = l.room) {
  l.x0 = x0; l.x1 = x1; l.y = y; l.rh = rh;
  const w = x1 - x0;
  const reshape = !(l.madeWidth > 0 && Math.abs(w - l.madeWidth) <= l.madeWidth * 0.25);
  const reground = Math.abs(radius - l.radius) > 0.5 || Math.abs(Math.min(room, 64) - Math.min(l.room, 64)) > 0.5;
  l.radius = radius; l.room = room;
  if (reshape) shape(l, seeded(l.seed), false);
  else if (reground) {
    const oldMax = l.maxH;
    l.maxH = ceilingFor(l);
    if (oldMax > 0 && l.maxH !== oldMax) { const k = l.maxH / oldMax; for (let i = 0; i < l.n; i++) l.tBase[i] *= k; }
    ground(l, false);
    l.version++; l.urgent = true;
  }
}

/** Build up toward the full cap while on screen: bare to full in buildSecs (40 to 90 s, per edge). */
export function grow(l, dt) {
  const k = dt / Math.max(1, l.buildSecs);
  let added = 0;
  for (let i = 0; i < l.n; i++) {
    if (l.h[i] >= l.t[i]) continue;
    const add = Math.min(l.t[i] - l.h[i], l.t[i] * k);
    l.h[i] += add; added += add;
  }
  l.grown += added;
  if (l.grown > 0.5) { l.grown = 0; l.version++; }
  return added;
}

/** How far along toward the full cap (0 bare, 1 full). */
export function coverage(l) {
  let h = 0, t = 0;
  for (let i = 0; i < l.n; i++) { h += Math.min(l.h[i], l.t[i]); t += l.t[i]; }
  return t <= 0 ? 1 : h / t;
}
/** The snow a full cap holds (the sum of the full profile): what a knock is measured against. */
export function fullSum(l) {
  let t = 0;
  for (let i = 0; i < l.n; i++) t += l.t[i];
  return t > 0 ? t : l.maxH * l.n * 0.5;
}
export function mean(l) {
  if (!l.n) return 0;
  let s = 0;
  for (let i = 0; i < l.n; i++) s += l.h[i];
  return s / l.n;
}

export function cellAt(l, x) {
  if (x < l.x0 || x > l.x1 || l.n < 2) return -1;
  return Math.min(l.n - 1, Math.max(0, Math.round((x - l.x0) / cellW(l))));
}
/** The cap's surface at a page x (the edge's top when off the edge). */
export function surfaceY(l, x) {
  const c = cellAt(l, x);
  return c < 0 ? l.y : topAt(l, c);
}

/**
 * Knock a share of the snow off; takes[i] gets the height removed per cell. With cx and halfWidth only a section around
 * the press: full inside 70 % of the half width, easing out to its edge (CCP: a click clears about 90 DIP around it).
 */
export function knock(l, frac, takes, cx = NaN, halfWidth = 0) {
  let total = 0;
  const local = !Number.isNaN(cx) && halfWidth > 0, cw = cellW(l);
  for (let i = 0; i < l.n; i++) {
    let m = 1;
    if (local) {
      const d = Math.abs(l.x0 + i * cw - cx) / halfWidth;
      m = d <= 0.7 ? 1 : d >= 1 ? 0 : 1 - (d - 0.7) / 0.3;
    }
    const take = l.h[i] * frac * m;
    if (i < takes.length) takes[i] = take;
    total += take;
    l.h[i] -= take;
  }
  l.version++; l.urgent = true;
  return total;
}

/** A flake or a chunk lands at cell c: spread over five cells, less where the cell is near full. */
export function deposit(l, c, amt) {
  for (let j = -2; j <= 2; j++) {
    const i = c + j;
    if (i < 0 || i >= l.n) continue;
    const capH = l.maxH * hold(l, i);
    if (capH < 0.3) continue;
    const room = 1 - l.h[i] / capH;
    if (room > 0) l.h[i] += amt * DEPOSIT_W[j + 2] * room * (1.4 - room * 0.4);
  }
  l.pending += amt;
  if (l.pending > 0.4) { l.pending = 0; l.version++; }
}

/** Slump: a step steeper than the angle of repose spills a quarter of the excess sideways. */
export function relax(l) {
  const h = l.h;
  let moved = 0;
  for (let i = 0; i < l.n - 1; i++) {
    if (hold(l, i) <= 0 || hold(l, i + 1) <= 0) continue;   // never slump onto empty air
    const d = h[i] - h[i + 1];
    if (d > REPOSE) { const m = (d - REPOSE) * 0.25; h[i] -= m; h[i + 1] += m; moved += m; }
    else if (d < -REPOSE) { const m = (-d - REPOSE) * 0.25; h[i] += m; h[i + 1] -= m; moved += m; }
  }
  if (moved > 0.3) l.version++;
  return moved;
}

/** The highest point of the pile above its edge (never below it: every height is 0 or more). */
export function peak(l) {
  let m = 0;
  for (let i = 0; i < l.n; i++) m = Math.max(m, l.h[i] - (l.gnd[i] || 0));
  return m;
}
export const snapshot = (l) => Float32Array.from(l.h);
export function restore(l, h) {
  if (!h || h.length !== l.n) return;
  for (let i = 0; i < l.n; i++) l.h[i] = Math.min(h[i], l.maxH * hold(l, i));
  l.restored = true; l.version++; l.urgent = true;
}
