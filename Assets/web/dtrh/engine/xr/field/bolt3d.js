/* ============================================================================
 * engine/xr/field/bolt3d.js - an E-Stim bolt as a path in the play volume
 * (VR wave 7, effects with depth).
 *
 * On the flat page fieldFx.js draws a bolt as a jagged 2D polyline between two
 * px points. In the headset the bubbles float at their own depths, so a bolt
 * here runs from its source's real position to its target's real position in
 * the volume (rig-locked space, metres), and its jags and forks leave the
 * straight line along both axes square to it, so the path wanders in depth as
 * well as across. Ends stay exactly on the two positions.
 *
 * Calm by the trance rules: the jaggedness re-seeds at most BOLT.reseedHz
 * times a second and each new shape is MORPHED into over the whole interval
 * (smoothstep), so the current crawls instead of snapping; a bolt eases in over
 * BOLT.inS and out over BOLT.outS (both above the 120 ms floor) and its light
 * never passes the caps below. This module is pure and allocation free after a
 * record is made: no THREE, no DOM.
 * ==========================================================================*/

/** The numbers of a bolt. Change them here and nothing else. */
export const BOLT = Object.freeze({
  cap: 16,               // bolts drawn at once (the oldest fading one gives way)
  maxMids: 10,           // jag points between the two ends
  segM: 0.14,            // about one jag every this many metres of bolt
  jagK: 0.3,             // a jag leaves the line by up to this part of its segment...
  jagMaxM: 0.07,         // ...and never more than this
  forksMax: 2,           // 0 to 2 forks, as on the flat page
  forkMids: 3,
  forkLenM: [0.08, 0.24],
  reseedHz: 10,          // new jaggedness at most 10 times a second (the brief's ceiling is 12)
  inS: 0.14,             // ease in (floor 0.12)
  outS: 0.18,            // ease out (floor 0.12)
  holdMaxS: 0.6,         // a bolt the field keeps longer than this starts its ease out anyway
  // the brightness cap: the most a bolt adds of its colour, per strand
  coreA: 0.6,            // core and glow together add at most 0.88 of the bolt colour on its centre line
  glowA: 0.28,
  strikeA: 0.22,
  coreM: 0.007,          // ribbon widths, metres (the flat 1.8 px core and 6.5 px glow at the 2.2 m reference)
  glowM: 0.028,
  // the sparks that fly off the strike point and fall away in depth
  sparks: 5,
  sparkLifeS: [0.45, 0.8],
  sparkMps: [0.25, 0.55],
  sparkG: 0.9,
  sparkM: [0.008, 0.014],
  sparkA: 0.55,
});

const PTS = BOLT.maxMids + 2;
const FPTS = BOLT.forkMids + 2;
const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
const smooth = (u) => u * u * (3 - 2 * u);

/** An end of a bolt: where it sits (rig-locked metres) and what it is pinned to (filled by the presenter). */
export function newAnchor() {
  return { ref: null, b: null, ok: false, x: 0, y: 0, z: 0 };
}

/** One pooled bolt record; every array it will ever need is made here. */
export function newBoltRec() {
  return {
    live: false, src: null, seen: false, age: 0, dyingAt: -1, born: 0, sparked: false,
    a: newAnchor(), b: newAnchor(),
    mids: 0, seedT: 0, reseeds: 0,
    offP: new Float32Array(BOLT.maxMids * 2), offN: new Float32Array(BOLT.maxMids * 2),
    nForks: 0, forkAt: new Int8Array(BOLT.forksMax), forkDir: new Float32Array(BOLT.forksMax * 3),
    forkLen: new Float32Array(BOLT.forksMax),
    fOffP: new Float32Array(BOLT.forksMax * BOLT.forkMids * 2), fOffN: new Float32Array(BOLT.forksMax * BOLT.forkMids * 2),
    pts: new Float32Array(PTS * 3), npts: 0,
    forkPts: new Float32Array(BOLT.forksMax * FPTS * 3),
  };
}

function fillRandom(arr, n, rand) { for (let i = 0; i < n; i++) arr[i] = rand() * 2 - 1; }

/** Start a record whose two anchors are placed: its jag count, its forks and its first two shapes. */
export function seedBolt(rec, rand = Math.random) {
  const len = Math.hypot(rec.b.x - rec.a.x, rec.b.y - rec.a.y, rec.b.z - rec.a.z);
  rec.mids = Math.max(2, Math.min(BOLT.maxMids, Math.round(len / BOLT.segM)));
  rec.age = 0; rec.dyingAt = -1; rec.seedT = 0; rec.reseeds = 0; rec.sparked = false;
  fillRandom(rec.offP, rec.mids * 2, rand);
  fillRandom(rec.offN, rec.mids * 2, rand);
  rec.nForks = Math.min(BOLT.forksMax, (rand() * 3) | 0);
  for (let k = 0; k < rec.nForks; k++) {
    rec.forkAt[k] = 1 + ((rand() * rec.mids) | 0);
    // a direction anywhere in the sphere, so a fork leaves the path along all three axes
    let dx = rand() * 2 - 1, dy = rand() * 2 - 1, dz = rand() * 2 - 1;
    const l = Math.hypot(dx, dy, dz) || 1;
    dx /= l; dy /= l; dz /= l;
    rec.forkDir[k * 3] = dx; rec.forkDir[k * 3 + 1] = dy; rec.forkDir[k * 3 + 2] = dz;
    rec.forkLen[k] = BOLT.forkLenM[0] + rand() * (BOLT.forkLenM[1] - BOLT.forkLenM[0]);
  }
  fillRandom(rec.fOffP, BOLT.forksMax * BOLT.forkMids * 2, rand);
  fillRandom(rec.fOffN, BOLT.forksMax * BOLT.forkMids * 2, rand);
  return rec;
}

/**
 * Age a bolt by dt and, at most reseedHz times a second (slower under reduced motion, never with motion off),
 * hand the next shape over: the old target becomes the start and a new target is drawn. Returns the reseeds done.
 */
export function stepBolt(rec, dt, m = 1, rand = Math.random) {
  rec.age += dt;
  if (!(m > 0)) return 0;
  const period = 1 / (BOLT.reseedHz * Math.min(1, m));
  rec.seedT += dt;
  let n = 0;
  if (rec.seedT >= period) {
    rec.seedT -= period;
    if (rec.seedT >= period) rec.seedT = 0;   // a long frame never re-seeds twice in it
    rec.offP.set(rec.offN);
    fillRandom(rec.offN, rec.mids * 2, rand);
    rec.fOffP.set(rec.fOffN);
    fillRandom(rec.fOffN, rec.nForks * BOLT.forkMids * 2, rand);
    rec.reseeds++;
    n = 1;
  }
  return n;
}

/** How bright a bolt is now, 0..1: eased in from birth, eased out from the moment it began dying. */
export function boltLevel(rec) {
  const inU = clamp01(rec.age / BOLT.inS);
  const outU = rec.dyingAt < 0 ? 1 : clamp01(1 - (rec.age - rec.dyingAt) / BOLT.outS);
  return smooth(Math.min(inU, outU));
}

/** Is the bolt's ease out over? */
export function boltDone(rec) {
  return rec.dyingAt >= 0 && rec.age - rec.dyingAt >= BOLT.outS;
}

// a unit vector square to (dx, dy, dz) and a second square to both, into f[0..5]
function frame(dx, dy, dz, f) {
  let ux, uy, uz;
  if (Math.abs(dy) < 0.9) { ux = -dz; uy = 0; uz = dx; } else { ux = 0; uy = dz; uz = -dy; }   // d x up, or d x right
  const ul = Math.hypot(ux, uy, uz) || 1;
  ux /= ul; uy /= ul; uz /= ul;
  f[0] = ux; f[1] = uy; f[2] = uz;
  f[3] = dy * uz - dz * uy; f[4] = dz * ux - dx * uz; f[5] = dx * uy - dy * ux;
}
const _f = new Float64Array(6);

/** Write the bolt's path (rec.pts, rec.npts) and its forks (rec.forkPts) from its anchors and its morphing shape. */
export function buildBolt(rec) {
  const ax = rec.a.x, ay = rec.a.y, az = rec.a.z;
  const vx = rec.b.x - ax, vy = rec.b.y - ay, vz = rec.b.z - az;
  const len = Math.hypot(vx, vy, vz);
  const pts = rec.pts;
  const mids = rec.mids;
  const k = smooth(clamp01(rec.seedT * BOLT.reseedHz));   // how far into the next shape
  if (len < 1e-6) {
    for (let i = 0; i < mids + 2; i++) { pts[i * 3] = ax; pts[i * 3 + 1] = ay; pts[i * 3 + 2] = az; }
    rec.npts = mids + 2;
  } else {
    frame(vx / len, vy / len, vz / len, _f);
    const amp = Math.min(BOLT.jagMaxM, BOLT.jagK * len / (mids + 1));
    pts[0] = ax; pts[1] = ay; pts[2] = az;
    for (let m = 1; m <= mids; m++) {
      const t = m / (mids + 1);
      const taper = Math.min(1, 4 * t * (1 - t) * 1.6);
      let su = rec.offP[(m - 1) * 2] * (1 - k) + rec.offN[(m - 1) * 2] * k;
      let sw = rec.offP[(m - 1) * 2 + 1] * (1 - k) + rec.offN[(m - 1) * 2 + 1] * k;
      const sl = Math.hypot(su, sw);
      if (sl > 1) { su /= sl; sw /= sl; }   // the jag's reach off the line, whichever way, is capped at amp
      const ou = su * amp * taper, ow = sw * amp * taper;
      pts[m * 3] = ax + vx * t + _f[0] * ou + _f[3] * ow;
      pts[m * 3 + 1] = ay + vy * t + _f[1] * ou + _f[4] * ow;
      pts[m * 3 + 2] = az + vz * t + _f[2] * ou + _f[5] * ow;
    }
    const e = (mids + 1) * 3;
    pts[e] = rec.b.x; pts[e + 1] = rec.b.y; pts[e + 2] = rec.b.z;
    rec.npts = mids + 2;
  }
  // forks: from a jag point, out along their own direction, jagging square to it, free at the tip
  const fp = rec.forkPts;
  for (let q = 0; q < rec.nForks; q++) {
    const o = Math.min(rec.forkAt[q], rec.npts - 2) * 3;
    const ox = pts[o], oy = pts[o + 1], oz = pts[o + 2];
    const dx = rec.forkDir[q * 3], dy = rec.forkDir[q * 3 + 1], dz = rec.forkDir[q * 3 + 2];
    const fl = rec.forkLen[q];
    frame(dx, dy, dz, _f);
    const amp = Math.min(BOLT.jagMaxM, BOLT.jagK * fl / (BOLT.forkMids + 1));
    const base = q * FPTS * 3;
    fp[base] = ox; fp[base + 1] = oy; fp[base + 2] = oz;
    for (let m = 1; m <= BOLT.forkMids + 1; m++) {
      const t = m / (BOLT.forkMids + 1);
      let ou = 0, ow = 0;
      if (m <= BOLT.forkMids) {
        const j = (q * BOLT.forkMids + m - 1) * 2;
        ou = rec.fOffP[j] * (1 - k) + rec.fOffN[j] * k;
        ow = rec.fOffP[j + 1] * (1 - k) + rec.fOffN[j + 1] * k;
        const sl = Math.hypot(ou, ow);
        if (sl > 1) { ou /= sl; ow /= sl; }
        ou *= amp * t; ow *= amp * t;
      }
      fp[base + m * 3] = ox + dx * fl * t + _f[0] * ou + _f[3] * ow;
      fp[base + m * 3 + 1] = oy + dy * fl * t + _f[1] * ou + _f[4] * ow;
      fp[base + m * 3 + 2] = oz + dz * fl * t + _f[2] * ou + _f[5] * ow;
    }
  }
  return rec.npts;
}

/** Points in one fork (they start at rec.forkPts[q * forkPoints * 3]). */
export const forkPoints = FPTS;
