/* ============================================================================
 * dome/cut/haze/field.js - where the pink steam stands round the seated player
 * (lane HAZE, point 1 and the cost rules of point 5). Pure: no three.js and no
 * DOM, so node tests read it bare; steam.js mirrors the same numbers in its
 * shader.
 *
 * The owner: "pink fog/steam (actual particles, allaround us, like a dense
 * field of puffs or clouds, where we can play with shimmers, and light effects
 * on the music)". The dome's own steam (dome/shell/fog.js) lives out at the
 * tiles; this field fills the room between arm's length and the wall, so the
 * head and the hands move THROUGH it and near puffs slide against far ones.
 *
 * THE LAYOUT. Every puff has a home (az, el, r) about the seated eye in the
 * field group (-Z ahead, +Y up, the floor 1.2 m down), a size that grows with
 * its distance (so a near puff and a far one look about the same size and the
 * head's movement tells them apart), a rank (low ranks show first when the
 * amount is low) and its own slow bob round the home (a few degrees, tens of
 * seconds), so the field drifts without ever leaving its shape.
 *
 * THE CLEAR WINDOW. The middle of the view holds the video, the bubbles, the
 * cards and the words, and the steam must never hide them. densityAt() is 0 in
 * an ellipse round the picture and the play window (CORE), rises over a
 * feather to the sides, and is fuller still toward the floor, overhead and far
 * to the sides. Near puffs keep out of a wider window (NEAR_CORE), the whole
 * flight path of the cards. Only a thin veil of mid-depth wisps (CORE.veil) is
 * allowed in the middle. The shader applies guardAt() to each puff's CURRENT
 * place, widened by the puff's own angular radius, so a puff that bobs toward
 * the middle fades before its edge reaches it.
 *
 * THE CAP. overlapAt() counts the puffs whose disc covers a direction; the
 * tests hold the middle of the view at or under CAP.mid layers and every
 * direction at or under CAP.any, for every amount, over a minute of drift.
 * ==========================================================================*/

const DEG = Math.PI / 180;

export const STEAM_CHOICES = Object.freeze(['thin', 'lush', 'dense']);
export const STEAM_DEFAULT = 'lush';

/** Each amount: count (share of FIELD.n drawn), alpha (thickness), size (scale), cheap (the cheaper cloud shader). */
export const AMOUNTS = Object.freeze({
  thin: Object.freeze({ count: 0.42, alpha: 0.8, size: 0.85, cheap: 1 }),
  lush: Object.freeze({ count: 0.7, alpha: 1, size: 1, cheap: 0 }),
  dense: Object.freeze({ count: 1, alpha: 1.12, size: 1.06, cheap: 0 }),
});
export const amountOf = (v) => AMOUNTS[v] || AMOUNTS[STEAM_DEFAULT];

export const FIELD = Object.freeze({
  n: 600,                       // puffs at most (dense); one instanced draw, two triangles each
  seed: 0x4a2e,
  r: [0.62, 4.6],               // metres from the eye: arm's length to inside the lights' shell (5.3) and the picture (5)
  rPow: 0.85,                   // how depth is shared out (below 1 leans toward the near puffs a little)
  floorY: -1.12,                // no puff home under this (the floor is 1.2 m under the eye)
  topY: 4.4,                    // nor above this (the shell's crown)
  sizeA: 0.14, sizeB: 0.25,     // a puff's size across (m) = (sizeA + sizeB * r) * a random 0.8 .. 1.25
  sizeJit: [0.8, 1.25],
  bobAz: 5 * DEG, bobEl: 3 * DEG, bobR: 0.12,  // the slow bob round the home
  bobS: [19, 53],               // its periods, seconds
  breath: 0.1,                  // a puff breathes its size by this share
  alpha: 0.14,                  // a full puff's thickness at its core
  eyeIn: 0.28, eyeFull: 0.62,   // gone at eyeIn metres from the eye, whole from eyeFull: the head passes through
  behind: 0.45,                 // density behind the player (seated, rarely seen)
  stack: 6,                     // a home is refused where this many puffs already cover its centre
});

/** The window kept clear for the picture and the play: an ellipse in (az, el) about straight ahead. */
export const CORE = Object.freeze({
  az: 27 * DEG, el: 18 * DEG, elHalf: 32 * DEG,   // -14 .. 50 degrees up, 27 left and right
  p: 2.5,                                         // the shape: 2 an ellipse, higher a rounder box (the picture is one)
  feather: 0.42,                                  // in units of the ellipse: clear inside 1, full by 1 + feather
  veil: 0.1, veilR: [1.7, 3.5],                   // the thin veil of mid-depth wisps allowed in the middle
});
/** Near puffs keep out of the whole flight of the cards and the strike zone (contract PLAY: az 42, el -22 .. 28; -25 .. 31 here). */
export const NEAR_CORE = Object.freeze({ az: 47 * DEG, el: 3 * DEG, elHalf: 28 * DEG, p: 4, feather: 0.3, r: 1.7 });
/** The layers a direction may be covered by: the middle of the view (only the faint veil reaches it: measured 0 thin, 1 lush,
 *  3 dense) and anywhere (measured 8, 10, 11). */
export const CAP = Object.freeze({ mid: 3, any: 12 });

const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);
export const sstep = (a, b, x) => { const t = clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); };
const wrapAz = (a) => { let x = (a + Math.PI) % (2 * Math.PI); if (x < 0) x += 2 * Math.PI; return x - Math.PI; };

/** How far (az, el) lies out of a window (an ellipse at E.p = 2, a rounder box above), 1 on its rim. Pure. */
export function ellipseQ(az, el, E) {
  const p = E.p || 2;
  const a = Math.abs(wrapAz(az) / E.az), e = Math.abs((el - E.el) / E.elHalf);
  return Math.pow(Math.pow(a, p) + Math.pow(e, p), 1 / p);
}

/** The puff's angular radius (radians) for its size (m) at r (m). Pure. */
export const angRadius = (size, r) => Math.atan2(size * 0.5, Math.max(0.05, r));
/** A puff's size across at r, before its own jitter and the amount's scale. Pure. */
export const sizeAt = (r) => FIELD.sizeA + FIELD.sizeB * r;

/**
 * The guard for a puff at (az, el, r) with angular radius rho: 0 where it would cover the clear window, 1 where it
 * is free. rho widens the window by the puff's own size, so its EDGE stays out, not only its centre. Pure; the
 * shader in steam.js mirrors it line for line.
 */
export function guardAt(az, el, r, rho = 0) {
  const k = rho / Math.min(CORE.az, CORE.elHalf);
  const q = ellipseQ(az, el, CORE) - k;
  let g = sstep(1, 1 + CORE.feather, q);
  if (r > CORE.veilR[0] && r < CORE.veilR[1]) g = Math.max(g, CORE.veil * sstep(0.3, 0.7, q));
  if (r < NEAR_CORE.r) {
    const kn = rho / Math.min(NEAR_CORE.az, NEAR_CORE.elHalf);
    g *= sstep(1, 1 + NEAR_CORE.feather, ellipseQ(az, el, NEAR_CORE) - kn);
  }
  return g;
}

/** How much steam a place wants (0..1): the guard, then fuller toward the floor, overhead and the far sides. Pure. */
export function densityAt(az, el, r) {
  const g = guardAt(az, el, r, 0);
  if (g <= 0) return 0;
  const a = Math.abs(wrapAz(az));
  const side = sstep(45 * DEG, 85 * DEG, a);
  const low = sstep(-8 * DEG, -30 * DEG, el);
  const high = sstep(48 * DEG, 70 * DEG, el);
  const back = a > 120 * DEG ? FIELD.behind : 1;
  return g * (0.55 + 0.45 * Math.max(side, low, high)) * back;
}

/** A small seeded random source (mulberry32, as dome/shell/fog.js seeded), so every run lays the same field. */
export function seeded(seed) {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

/**
 * The puffs' homes (pure): n of { az, el, r, size, rank, seed, w0, w1, w2 } in rank order, rejection-sampled by
 * densityAt so the field is dense where it is wanted and empty in the clear window. w0..w2 are the bob's angular
 * speeds (rad/s), seed a phase. Directions are spread evenly over the sphere's area before the rejection.
 */
export function puffHomes(n = FIELD.n, seed = FIELD.seed) {
  const rnd = seeded(seed);
  const out = [];
  const [r0, r1] = FIELD.r;
  // the stacking limit: a new home is refused where FIELD.stack puffs already cover its centre (a cheap spread, so
  // no direction piles up into a thick, costly stack while the field stays random)
  const ux = [], uy = [], uz = [], ur = [];
  const stacked = (az, el, rho) => {
    const c = Math.cos(el), x = Math.sin(az) * c, y = Math.sin(el), z = -Math.cos(az) * c;
    let k = 0;
    for (let i = 0; i < ux.length; i++) {
      const lim = Math.cos(Math.min(Math.PI, ur[i] + rho * 0.5));
      if (x * ux[i] + y * uy[i] + z * uz[i] > lim && ++k >= FIELD.stack) return true;
    }
    return false;
  };
  let guard = 0;
  while (out.length < n && guard++ < n * 400) {
    const az = (rnd() * 2 - 1) * Math.PI;
    const y = rnd() * 2 - 1;
    const el = Math.asin(y);
    const r = r0 + (r1 - r0) * Math.pow(rnd(), FIELD.rPow);
    const h = r * Math.sin(el);
    if (h < FIELD.floorY || h > FIELD.topY) continue;
    const size = sizeAt(r) * (FIELD.sizeJit[0] + (FIELD.sizeJit[1] - FIELD.sizeJit[0]) * rnd());
    // the home's own disc must be clear of the window too, at the largest the puff will breathe to
    const rho = angRadius(size * (1 + FIELD.breath), r) + FIELD.bobAz;
    const want = densityAt(az, el, r) * guardAt(az, el, r, rho);
    if (rnd() > want) continue;
    const rhoNow = angRadius(size, r);
    if (stacked(az, el, rhoNow)) continue;
    { const c = Math.cos(el); ux.push(Math.sin(az) * c); uy.push(Math.sin(el)); uz.push(-Math.cos(az) * c); ur.push(rhoNow); }
    const per = () => (2 * Math.PI) / (FIELD.bobS[0] + (FIELD.bobS[1] - FIELD.bobS[0]) * rnd()) * (rnd() < 0.5 ? -1 : 1);
    out.push({ az, el, r, size, rank: 0, seed: rnd() * 100, w0: per(), w1: per(), w2: per() });
  }
  out.forEach((p, i) => { p.rank = i / Math.max(1, out.length); });
  return out;
}

/** Where a puff is at time t (its bob round the home), into out = { az, el, r }. motion scales the bob. Pure. */
export function puffAt(p, t, motion = 1, out = { az: 0, el: 0, r: 0 }) {
  out.az = p.az + FIELD.bobAz * motion * Math.sin(t * p.w0 + p.seed);
  out.el = p.el + FIELD.bobEl * motion * Math.sin(t * p.w1 + p.seed * 1.7);
  out.r = p.r + FIELD.bobR * motion * Math.sin(t * p.w2 + p.seed * 2.3);
  return out;
}

/** How many of n puffs (sorted by rank) an amount draws. Pure. */
export const puffsDrawn = (n, amount) => Math.min(n, Math.ceil(n * clamp(amountOf(amount).count, 0, 1)));

/** A direction (az, el) to a unit vector in the field (-Z ahead, +Y up, +az to the right). Pure. */
export function dirOf(az, el, out = { x: 0, y: 0, z: 0 }) {
  const c = Math.cos(el);
  out.x = Math.sin(az) * c; out.y = Math.sin(el); out.z = -Math.cos(az) * c;
  return out;
}

/**
 * How many puffs cover the direction (az, el) at time t with a weight over minW: the layers a pixel there is drawn
 * through. homes: puffHomes(); count: how many are drawn; scale: the amount's size. Pure.
 */
export function overlapAt(homes, count, az, el, t = 0, scale = 1, minW = 0.04) {
  const d = dirOf(az, el), q = { x: 0, y: 0, z: 0 }, at = { az: 0, el: 0, r: 0 };
  let n = 0;
  for (let i = 0; i < count && i < homes.length; i++) {
    const p = puffAt(homes[i], t, 1, at);
    const size = homes[i].size * scale * (1 + FIELD.breath);
    const rho = angRadius(size, p.r);
    const w = guardAt(p.az, p.el, p.r, rho);
    if (w < minW) continue;
    dirOf(p.az, p.el, q);
    const ang = Math.acos(clamp(d.x * q.x + d.y * q.y + d.z * q.z, -1, 1));
    if (ang < rho) n++;
  }
  return n;
}
