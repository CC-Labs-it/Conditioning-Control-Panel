/* ui/season-snow-scene.js - everything snow on the page, with no DOM in it (lane SNOW2, Christmas update round 2,
 * 2026-12-16). A port of CCP's Services/Season/SnowScene.cs (release 7.4.7) with its numbers: the settled caps and their
 * bookkeeping, the falling flakes that land and melt in, the hover furrow (Plow), and the knock juice: a powder puff that
 * drifts with the wind, chunks with gravity (980 px/s2) that bounce on the next ledge below and settle into it, fine dust
 * that lingers, and a little settle wobble of what stays. ui/season-snow.js feeds it the edges its walk finds and paints
 * it; the tests drive it over a fixed fake layout.
 *
 * Edge rule carried over from CCP's flicker fix: an edge is shown while the LAST WALK found it, never by a timer against
 * the walk (CCP once hid every cap seen more than 1.0 s ago while walking every 1.2 s, and all snow blinked). */

import * as Ld from './season-snow-ledge.js';
import { createFall, stepFall, pointer as windPointer, windAt, local, CHUNK0 } from './season-snow-fall.js';

const BUCKET_W = 64;
/** How long an edge nobody has seen is kept before its snow is forgotten (s). */
export const FORGET_S = 30;
/** A press knocks off a section this wide around the pointer (CCP: about 90 DIP, half width 45). */
export const KNOCK_HALF_W = 45;
/** Juice caps (CCP's array sizes); a phone keeps fewer of the fine ones. */
export const JUICE_CAPS = Object.freeze({ chunks: 256, puffs: 128, motes: 512, melts: 256 });
export const JUICE_CAPS_PHONE = Object.freeze({ chunks: 64, puffs: 48, motes: 140, melts: 64 });

export function createScene({ rand, now = 0, bands, caps = JUICE_CAPS } = {}) {
  const r = rand;
  return {
    r, ledges: [], byKey: new Map(), memory: new Map(), fall: createFall(r, now, bands || { dust: 1, plane: 1, close: 1 }),
    fallA: 0, seeded: false, now: 0, caps,
    chunks: [], puffs: [], motes: [], melts: [], takes: new Float32Array(64),
    buckets: [], plowUntil: 0, plowLedge: null, plowPrevX: 0, sprayAcc: 0, nextSeed: 17,
  };
}
const R = (S, a, b) => a + S.r() * (b - a);

export const busy = (S) => S.fallA > 0 || S.now < S.plowUntil || S.fall.flakes.length > 0 || S.chunks.length > 0 || S.puffs.length > 0
  || S.motes.length > 0 || S.melts.length > 0 || S.ledges.some((l) => S.now - l.wobbleAt < 1.2 || (l.alpha > 0 && l.alpha < 1));
export const particles = (S) => S.fall.flakes.length + S.chunks.length + S.puffs.length + S.motes.length + S.melts.length;

/* ---------------- edges ---------------- */

/** A walk started: every edge is unfound until saw() says otherwise. */
export function beginWalk(S) { for (const l of S.ledges) l.found = false; }

/**
 * The walk found an edge: b = { left, right, top, height } in page px, clip = { left, top, right, bottom } or null,
 * radius = its top corner radius, room = free px above it. Creates its snow the first time (seeded by its key, so the
 * same tile always gets the same snow; a tile seen before gets the snow it had).
 */
export function saw(S, key, b, { clip = null, occluded = false, now = 0, radius = 0, room = Infinity } = {}) {
  let l = S.byKey.get(key);
  if (!l) {
    l = Ld.createLedge({ x0: b.left, x1: b.right, y: b.top, rh: b.height, seed: Ld.stableHash(String(key)), radius, room });
    l.key = key;
    const snap = S.memory.get(key);
    if (snap) Ld.restore(l, snap);
    l.alpha = 0;   // fades in (0.25 s) the first time it is seen
    S.byKey.set(key, l);
    S.ledges.push(l);
  } else {
    Ld.place(l, b.left, b.right, b.top, b.height, radius, room);
  }
  l.found = true;
  l.lastSeen = now;
  l.clip = clip;
  l.occluded = occluded;
  l.shown = !clip || (b.top >= clip.top - 2 && b.top <= clip.bottom);
  return l;
}

/** The walk ended: edges it did not find hide (they fade), and those unseen for FORGET_S are forgotten. */
export function endWalk(S, now) {
  for (let i = S.ledges.length - 1; i >= 0; i--) {
    const l = S.ledges[i];
    if (!l.found) l.shown = false;
    if (now - l.lastSeen > FORGET_S) {
      if (S.memory.size > 800) S.memory.clear();
      S.memory.set(l.key, Ld.snapshot(l));
      S.byKey.delete(l.key);
      S.ledges.splice(i, 1);
    }
  }
}

/** Shift every edge inside a scrolled box by dy (a scroll needs no fresh layout read). */
export function shiftEdges(S, test, dy) {
  for (const l of S.ledges) if (test(l)) { l.y += dy; if (l.clip) l.shown = l.found && l.y >= l.clip.top - 2 && l.y <= l.clip.bottom; }
}

const live = (l) => l.shown && !l.occluded && l.alpha > 0.5;

/** The edge a press lands on: inside the edge's span, from 24 px above it down through the element (smallest wins). */
export function ledgeAt(S, x, y) {
  let best = null, area = Infinity;
  for (const l of S.ledges) {
    if (!live(l)) continue;
    if (x >= l.x0 && x <= l.x1 && y >= l.y - 24 && y <= l.y + l.rh) {
      const a = Ld.widthOf(l) * l.rh;
      if (a < area) { area = a; best = l; }
    }
  }
  return best;
}

/** The live cap the pointer is over or just above (its snow band, a little below the edge). */
export function capNear(S, x, y) {
  let best = null, bd = Infinity;
  for (const l of S.ledges) {
    if (!live(l) || x < l.x0 - 2 || x > l.x1 + 2) continue;
    const s = Ld.surfaceY(l, Math.min(l.x1, Math.max(l.x0, x)));
    if (y < s - 16 || y > s + 30) continue;
    const d = Math.abs(y - l.y);
    if (d < bd) { bd = d; best = l; }
  }
  return best;
}

function bucket(S, w) {
  const n = Math.max(1, Math.ceil((w + 2 * BUCKET_W) / BUCKET_W));
  if (S.buckets.length !== n) S.buckets = Array.from({ length: n }, () => []);
  for (const b of S.buckets) b.length = 0;
  for (const l of S.ledges) {
    if (!live(l)) continue;
    const a = Math.min(n - 1, Math.max(0, Math.floor((Math.max(l.x0, l.clip ? l.clip.left : -1e9) + BUCKET_W) / BUCKET_W)));
    const z = Math.min(n - 1, Math.max(0, Math.floor((Math.min(l.x1, l.clip ? l.clip.right : 1e9) + BUCKET_W) / BUCKET_W)));
    for (let i = a; i <= z; i++) S.buckets[i].push(l);
  }
}

/** The first live cap surface crossed going down from py to y at x (skip = the edge a chunk fell from). */
export function crossed(S, x, py, y, skip) {
  const i = Math.floor((x + BUCKET_W) / BUCKET_W);
  const col = i < 0 || i >= S.buckets.length ? null : S.buckets[i];
  if (!col) return null;
  let hit = null, best = Infinity;
  for (const l of col) {
    if (l === skip || x <= l.x0 + 0.5 || x >= l.x1 - 0.5) continue;
    if (l.clip && (x < l.clip.left || x > l.clip.right)) continue;
    const s = Ld.surfaceY(l, x);
    if (py < s && y >= s && py > l.y - 70 && s < best) { best = s; hit = l; }
  }
  return hit ? { l: hit, s: best } : null;
}

/* ---------------- step ---------------- */

/**
 * One step. falling: snow falls (fades in over 1.6 s, out over 1.4 s); calm: gentle visuals (no spray, no chunks);
 * capsA: how strongly the caps show (0..1); ptr = { inside, x, y } in page px. Answers the snow the hover furrow
 * moved off this step (height summed over cells), so the caller can announce it.
 */
export function step(S, now, dt, w, h, { falling = true, calm = false, capsA = 1, ptr = null } = {}) {
  S.now = now;
  windPointer(S.fall.wind, !!ptr?.inside, ptr?.x || 0, ptr?.y || 0, dt, now);
  // per-edge fades (0.25 s): an edge leaving, being covered or coming back never pops
  for (const l of S.ledges) {
    const t = l.shown && !l.occluded ? 1 : 0;
    const d = dt / 0.25;
    l.alpha = t > l.alpha ? Math.min(t, l.alpha + d) : Math.max(t, l.alpha - d);
    if (capsA > 0 && l.shown) { Ld.relax(l); Ld.grow(l, dt); }
  }
  bucket(S, w);
  const target = falling ? 1 : 0;
  S.fallA = target > S.fallA ? Math.min(1, S.fallA + dt / 1.6) : Math.max(target, S.fallA - dt / 1.4);
  if (S.fallA <= 0 && !falling) { S.fall.flakes.length = 0; S.seeded = false; }
  if (falling || S.fall.flakes.length > 0) {
    const start = !S.seeded; S.seeded = true;
    stepFall(S.fall, now, dt, w, h, falling, start, capsA > 0.5 ? (x, py, y, f) => land(S, x, py, y, f) : null);
  }
  const ploughed = capsA > 0.5 && ptr?.inside ? plow(S, dt, calm, now) : (S.plowLedge = null, null);
  stepJuice(S, now, dt, w, h);
  return ploughed;
}

function land(S, x, py, y, f) {
  const hit = crossed(S, x, py, y, null);
  if (!hit) return false;
  const l = hit.l, c = Ld.cellAt(l, x);
  if (c < 0) return false;
  Ld.deposit(l, c, f.size * 2.2);
  if (S.melts.length < S.caps.melts) {
    S.melts.push({ l, frac: (x - l.x0) / Math.max(1, Ld.widthOf(l)), size: f.size, rot: f.rot, sprite: f.sprite, age: 0, life: 0.6 + S.r() * 0.5, a0: f.a });
  }
  return true;
}

const W2 = [0, 0], W3 = [0, 0];
function stepJuice(S, now, dt, w, h) {
  const wind = S.fall.wind;
  for (let i = S.chunks.length - 1; i >= 0; i--) {
    const c = S.chunks[i];
    c.age += dt;
    windAt(wind, c.x, c.y, now, W2);
    c.vy += 980 * dt;
    c.vx += (W2[0] * 0.3 - c.vx) * Math.min(1, dt * 0.9);
    const py = c.y;
    c.x += c.vx * dt; c.y += c.vy * dt; c.rot += c.spin * dt;
    let gone = c.y > h + 20 || c.age > 6;
    if (!gone && c.vy > 0) {
      // a chunk falls in front of its own edge (never lands back on it), and can hit the next one below
      const hit = crossed(S, c.x, py, c.y, c.from);
      if (hit) {
        if (c.bounces === 0 && c.vy > 140) {
          // a little bounce on the ledge below, and the lump breaks
          c.y = hit.s - 0.5; c.vy = -c.vy * 0.26; c.vx *= 0.55; c.spin *= -0.6; c.bounces = 1;
          addMotes(S, c.x, hit.s, 3, 1.2);
          if (c.size > 5 && S.chunks.length < S.caps.chunks) {
            const half = c.size * 0.55; c.size *= 0.78;
            S.chunks.push({ x: c.x + 2, y: c.y, vx: -c.vx + R(S, -30, 30), vy: c.vy * 0.8, size: half, rot: c.rot + 1, spin: R(S, -6, 6), a: c.a, sprite: c.sprite, bounces: 1, age: 0, from: c.from });
          }
        } else {
          // it settles into the snow on that ledge
          const cell = Ld.cellAt(hit.l, c.x);
          if (cell >= 0) { Ld.deposit(hit.l, cell, c.size * 0.9); hit.l.urgent = true; }
          addPuff(S, c.x, hit.s - 1, c.size * 1.3, 0.16);
          gone = true;
        }
      }
    }
    if (gone) { S.chunks[i] = S.chunks[S.chunks.length - 1]; S.chunks.pop(); }
  }
  for (let i = S.puffs.length - 1; i >= 0; i--) {
    const p = S.puffs[i];
    p.age += dt;
    windAt(wind, p.x, p.y, now, W2);
    const k = Math.min(1, dt * 1.6);
    p.vx += (W2[0] * 0.8 - p.vx) * k;
    p.vy += (W2[1] * 0.6 + 5 - p.vy) * k;
    local(wind, p.x, p.y, W3);
    p.x += (p.vx + W3[0] * 0.5) * dt; p.y += (p.vy + W3[1] * 0.5) * dt;
    p.size += p.grow * dt; p.grow *= Math.exp(-dt * 1.4);
    if (p.age >= p.life) { S.puffs[i] = S.puffs[S.puffs.length - 1]; S.puffs.pop(); }
  }
  for (let i = S.motes.length - 1; i >= 0; i--) {
    const m = S.motes[i];
    m.age += dt;
    windAt(wind, m.x, m.y, now, W2);
    const k = Math.min(1, dt * 2.2);
    m.vx += (W2[0] - m.vx) * k;
    m.vy += (W2[1] + 11 - m.vy) * Math.min(1, dt * 0.9);
    local(wind, m.x, m.y, W3);
    m.vx += W3[0] * dt * 1.5;
    m.x += (m.vx + W3[0]) * dt; m.y += (m.vy + W3[1]) * dt;
    if (m.age >= m.life || m.y > h + 10) { S.motes[i] = S.motes[S.motes.length - 1]; S.motes.pop(); }
  }
  for (let i = S.melts.length - 1; i >= 0; i--) {
    const m = S.melts[i];
    m.age += dt;
    if (m.age >= m.life || !m.l.shown) { S.melts[i] = S.melts[S.melts.length - 1]; S.melts.pop(); }
  }
}

/**
 * The pointer over a cap ploughs a furrow that follows it: snow under it is pushed aside into small berms and a little
 * powder sprays up (owner 2026-12-01: "visibly disturbs the cap"). Resting still it only dents. Answers
 * { l, removed } or null.
 */
export function plow(S, dt, calm, now) {
  const wd = S.fall.wind;
  if (!wd.ptrOn || dt <= 0) return null;
  const l = capNear(S, wd.px, wd.py);
  if (!l) { S.plowLedge = null; return null; }
  const sp = Math.hypot(wd.pvx, wd.pvy);
  // sweep the whole stretch the pointer crossed since the last step, so a fast stroke leaves one smooth furrow
  const a = S.plowLedge === l ? Math.min(l.x1, Math.max(l.x0, S.plowPrevX)) : wd.px, b = wd.px;
  S.plowLedge = l; S.plowPrevX = wd.px;
  const lo = Math.min(a, b), hi = Math.max(a, b);
  const moving = hi - lo > 0.5 || sp > 40;
  const pass = moving ? Math.min(0.7, Math.max(0.25, 0.25 + sp / 900)) : 0.5 * dt;   // resting only dents
  const rad = 8, cw = Ld.cellW(l);
  const c0 = Ld.cellAt(l, Math.max(l.x0, lo - rad * 2.2)), c1 = Ld.cellAt(l, Math.min(l.x1, hi + rad * 2.2));
  if (c0 < 0 || c1 < 0) return null;
  let removed = 0;
  for (let c = c0; c <= c1; c++) {
    const x = l.x0 + c * cw;
    const d = x < lo ? lo - x : x > hi ? x - hi : 0;
    const take = l.h[c] * pass * Math.exp(-(d / rad) * (d / rad));
    l.h[c] -= take; removed += take;
  }
  if (removed < 0.01) return null;
  // the snow is pushed ahead of the pointer like a little plough, so a stroke carries a soft ridge along
  const dir = b >= a ? 1 : -1;
  let kept = 0;
  if (moving) {
    for (let k = 0; k < 3; k++) {
      const front = Ld.cellAt(l, Math.min(l.x1, Math.max(l.x0, b + dir * rad * (0.9 + k * 0.8))));
      if (front >= 0) { const amt = removed * (k === 0 ? 0.16 : 0.1); Ld.deposit(l, front, amt); kept += amt; }
    }
  }
  l.version++; l.urgent = true;
  S.plowUntil = now + 0.35;
  const off = Math.max(0, removed - kept);
  if (calm) return { l, removed: off };
  // a little powder lifts off and drifts with the pointer
  S.sprayAcc += removed * 0.5;
  while (S.sprayAcc >= 1 && S.motes.length < S.caps.motes) {
    S.sprayAcc -= 1;
    const x = wd.px + R(S, -rad, rad);
    S.motes.push({ x, y: Ld.surfaceY(l, Math.min(l.x1, Math.max(l.x0, x))) - 1, vx: wd.pvx * 0.25 + R(S, -35, 35), vy: R(S, -95, -30), size: R(S, 1, 2.2), a0: R(S, 0.5, 0.9), age: 0, life: R(S, 1.2, 2.6) });
  }
  if (S.sprayAcc > 1) S.sprayAcc = 1;
  if (removed > 1.2 && S.r() < dt * 6) addPuff(S, wd.px, wd.py - 2, R(S, 8, 14), 0.22);
  // where the furrow bites deep, a little lump slides off right there
  if (removed > 2.5 && S.chunks.length < S.caps.chunks && S.r() < dt * 5) {
    S.chunks.push({ x: wd.px + R(S, -6, 6), y: Ld.surfaceY(l, Math.min(l.x1, Math.max(l.x0, wd.px))), vx: wd.pvx * 0.15 + R(S, -15, 15), vy: R(S, -30, 5),
      size: R(S, 2.2, 4.2), rot: R(S, 0, 6.28), spin: R(S, -5, 5), a: 1, sprite: CHUNK0 + S.r.int(2), bounces: 0, age: 0, from: l });
  }
  return { l, removed: off };
}

function addPuff(S, x, y, size, a0) {
  if (S.puffs.length >= S.caps.puffs) return;
  S.puffs.push({ x, y, vx: R(S, -22, 22), vy: R(S, -26, -6), size, grow: R(S, 18, 40), a0, age: 0, life: R(S, 1.3, 2.4) });
}
function addMotes(S, x, y, n, spread) {
  for (let k = 0; k < n && S.motes.length < S.caps.motes; k++) {
    S.motes.push({ x: x + R(S, -6, 6) * spread, y: y + R(S, -3, 2), vx: R(S, -30, 30), vy: R(S, -40, -8), size: R(S, 1.1, 2.4), a0: R(S, 0.45, 0.85), age: 0, life: R(S, 2.4, 4.6) });
  }
}
function pickByTake(S, n) {
  for (let tries = 0; tries < 6; tries++) {
    const c = S.r.int(n);
    if (S.takes[c] > 0.6 || tries === 5) return c;
  }
  return 0;
}

/**
 * Knock a share of an edge's snow off (frac 1 = all of it in the section around cx). Out of calm it bursts: puffs where
 * the most came off, chunks, dust, a wobble of what stays. Calm (gentle visuals) it only lets a soft puff fade, no
 * chunks. Answers the snow removed (height summed over cells).
 */
export function knockLedge(S, l, frac, { calm = false, now = S.now, cx = NaN, halfWidth = 0 } = {}) {
  if (S.takes.length < l.n) S.takes = new Float32Array(l.n + 16);
  S.takes.fill(0);
  const total = Ld.knock(l, frac, S.takes, cx, halfWidth);
  if (total < 0.5) return total;
  const cw = Ld.cellW(l);
  const puffs = Math.min(14, Math.max(3, Math.floor(total / 16)));
  for (let k = 0; k < puffs; k++) {
    const c = pickByTake(S, l.n);   // puffs start where the most snow came off
    addPuff(S, l.x0 + c * cw + R(S, -4, 4), Ld.topAt(l, c) - S.takes[c] * 0.5, R(S, 14, 28) + S.takes[c], calm ? 0.2 : R(S, 0.32, 0.5));
  }
  if (!calm) {
    const chunks = Math.min(22, Math.max(3, Math.floor(total / 9)));
    for (let k = 0; k < chunks && S.chunks.length < S.caps.chunks; k++) {
      const i = pickByTake(S, l.n), take = S.takes[i];
      S.chunks.push({ x: l.x0 + i * cw + R(S, -cw, cw), y: Ld.topAt(l, i) - take * R(S, 0.2, 0.8), vx: R(S, -55, 55), vy: R(S, -120, -10),
        size: Math.min(11, Math.max(2.5, R(S, 2.5, 6.5) + take * 0.45)), rot: R(S, 0, 6.28), spin: R(S, -7, 7), a: 1, sprite: CHUNK0 + S.r.int(2), bounces: 0, age: 0, from: l });
    }
    const motes = Math.min(70, Math.max(6, Math.floor(total / 4)));
    for (let k = 0; k < motes && S.motes.length < S.caps.motes; k++) {
      const c = pickByTake(S, l.n);
      addMotes(S, l.x0 + c * cw, Ld.topAt(l, c) - 1, 1, 0.6);
    }
    l.wobbleAt = now;
    l.wobbleAmp = Math.min(0.26, Math.max(0, 0.1 + 0.14 * frac));
  }
  return total;
}

/** Stood down (paused, hidden, an ending): everything in flight is gone and every edge sits at its end state. */
export function still(S) {
  S.fall.flakes.length = 0; S.fallA = 0; S.seeded = false;
  S.chunks.length = 0; S.puffs.length = 0; S.motes.length = 0; S.melts.length = 0;
  S.plowUntil = 0;
  for (const l of S.ledges) { l.alpha = l.shown && !l.occluded ? 1 : 0; l.wobbleAt = -10; }
}
