/* ============================================================================
 * dome/cut/show/bolt.js - neon lightning in the seams of the collage (lane
 * BOLT, round 7). Pure: no three.js, no DOM; node tests read it bare. It
 * replaces the motes that ran along the straight seams (the owner: "too
 * regular"); show/boltDraw.js draws what it writes in one instanced draw.
 *
 * A bolt is a jagged path along the round edges of the pictures
 * (show/boltPath.js: it follows a tile's edge ring, crosses to the next
 * picture where the ring passes under it, and fractures at every scale), with
 * branches that leave it, lean into the gap and die out. Every strike has its
 * own seed, so two strikes on the same seam never take the same path, and the
 * same field seed and the same calls give the same bolts.
 *
 * With the music, one voice per kind of strike, from the sync lane's one
 * reading (the 'onset' and 'drop' events show/index.js routes here):
 *   crackle  a hat: a small spark a few degrees long, now and then
 *   fork     a snare: a bolt of twenty or thirty degrees that forks
 *   strike   a kick: a big branching strike that runs far round the pictures,
 *            closer together and longer as the section's energy rises
 *   storm    a drop: several big strikes at once round the front
 * Between strikes the seams are dark but for the embers a strike leaves.
 * Each strike's leader runs out from its root in a few tens of milliseconds,
 * then the channel flashes, decays over a few hundred milliseconds and leaves
 * a faint afterglow (all in the draw's shader, from the times written here).
 *
 * Colour: every segment carries a share 0..1 between the two ends of the
 * room's neon gradient, cut.tone.a and cut.tone.b (contract round 6): along a
 * bolt from its root to its tips, and (in the shader) further toward b as it
 * ages. A new tone is crossed over as cut.tone.k runs, never cut.
 *
 * The dome's low motion (core/motion.js, handed in as `motion`, 1 full .. 0.5
 * low) halves the strikes and their reach; the draw softens the flash's rise
 * and drops the restroke flicker under it.
 *
 * Nothing allocates per frame or per strike: the segments live in fixed typed
 * arrays (a ring of SEAMS.max), which the draw hands to the GPU as they are.
 *
 * The calling shape of the old seam flow is kept, so show/index.js calls it as
 * it did (trickle = a hat, pulse = a snare, flood = a drop) plus kick; their t
 * argument stays for that shape, and the gaps between strikes run on the
 * field's own clock:
 *   createSeamFlow({ max, seed, cut }) -> { setGraph, graph, trickle, pulse, flood, kick, step, stats, count,
 *     arrays: { head, tail, look }, used, dirty, now, lit, colours }
 * ==========================================================================*/

import { createWalker, patchOf, pointOn, deepest, domePoint, EDGE, DEG, wrap } from './boltPath.js';

const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);

/** Where the bolts are drawn: just inside the nearest tiles (5.5 m), as the motes were. */
export const SEAM_R = 5.32;

export const SEAMS = Object.freeze({
  max: 480,                  // segments in the ring (the draw's instance count): the motes' own budget
  kinds: Object.freeze({
    // arcDeg: the main channel's length on the dome; forks: branches off it [least, most]; pieceDeg: its longest
    // straight piece (degrees); halfW: the quad's half width in metres at SEAM_R (the core is about a fifth of it); decay: the
    // flash's fall (s); life: until its afterglow is gone (s); leader: the time the strike takes to run out (s)
    crackle: Object.freeze({ arcDeg: [3, 7], forks: [0, 1], pieceDeg: 0.35, halfW: 0.016, bright: 0.75, decay: 0.07, life: 0.36, leader: 0.025, restroke: false }),
    fork: Object.freeze({ arcDeg: [16, 30], forks: [2, 3], pieceDeg: 0.45, halfW: 0.021, bright: 1, decay: 0.12, life: 0.62, leader: 0.05, restroke: false }),
    strike: Object.freeze({ arcDeg: [42, 80], forks: [3, 6], pieceDeg: 0.75, halfW: 0.026, bright: 1.2, decay: 0.18, life: 0.9, leader: 0.085, restroke: true }),
  }),
  branchArc: Object.freeze([0.22, 0.5]),   // a branch's length as a share of the main channel
  branchLean: Object.freeze([0.05, 0.14]), // a branch follows a ring this much farther out (into the gap)
  branchBright: 0.6, branchWidth: 0.65,
  subBranch: 0.5,            // a strike's branch forks again this often
  hue: 0.8,                  // a main channel's colour share runs 0 -> this from root to tip
  frontDeg: 85,              // strikes start within this much of where the player looks ...
  clearDeg: 12,              // ... and not in the middle, where the video covers the wall
  lowBands: 4,               // and on the lower bands, where the eye is
  // the music
  crackleChance: Object.freeze([0.3, 0.75]),   // a hat sparks this often, calm .. intense section
  forkMin: 0.3,              // a snare weaker than this crackles instead
  forkGapS: 0.28,            // two forks at least this far apart (else a crackle)
  strikeMin: 0.45,           // a kick weaker than this crackles
  strikeGapS: Object.freeze([1.1, 0.42]),      // two strikes at least this far apart, calm .. intense section
  storm: Object.freeze([2, 4]),                // big strikes a drop sends, by its strength ...
  stormGapS: 0.07,           // ... this far apart
  section: Object.freeze([0.5, 0.95]),         // cut.energy.section mapped onto 0 (calm) .. 1 (intense)
});

const KIND_CODE = Object.freeze({ crackle: 0, fork: 1, strike: 2 });

/** How intense a section reads, 0..1, from cut.energy.section. */
export function intensity(section) {
  const s = Number(section);
  if (!Number.isFinite(s)) return 0.6;
  return clamp((s - SEAMS.section[0]) / (SEAMS.section[1] - SEAMS.section[0]), 0, 1);
}

/**
 * The bolts' two colours from the room's tone: { a, b } of { r, g, b } (linear), crossing over from the colours
 * shown before as tone.k runs 0 -> 1 when tone.index changes. state = { index, fromA, fromB, a, b, ready } is kept
 * by the caller; pure, no allocation.
 */
export function toneColours(state, tone) {
  if (!tone || !tone.a || !tone.b) return state;
  const idx = tone.index;
  if (!state.ready) { cp(state.a, tone.a); cp(state.b, tone.b); cp(state.fromA, tone.a); cp(state.fromB, tone.b); state.index = idx; state.ready = true; return state; }
  if (idx !== state.index) { cp(state.fromA, state.a); cp(state.fromB, state.b); state.index = idx; }
  const k = Number.isFinite(Number(tone.k)) ? clamp(Number(tone.k), 0, 1) : 1;
  const s = k * k * (3 - 2 * k);
  mixInto(state.a, state.fromA, tone.a, s);
  mixInto(state.b, state.fromB, tone.b, s);
  return state;
}
function cp(o, c) { o.r = +c.r || 0; o.g = +c.g || 0; o.b = +c.b || 0; }
function mixInto(o, f, t, s) { o.r = f.r + ((+t.r || 0) - f.r) * s; o.g = f.g + ((+t.g || 0) - f.g) * s; o.b = f.b + ((+t.b || 0) - f.b) * s; }
export function makeToneState() {
  return { index: null, ready: false, fromA: { r: 1, g: 0.41, b: 0.71 }, fromB: { r: 0.62, g: 0.36, b: 1 }, a: { r: 1, g: 0.41, b: 0.71 }, b: { r: 0.62, g: 0.36, b: 1 } };
}

/** A strike's own seed: the field's seed and the strike's number. */
export function strikeSeed(seed, n) {
  let h = Math.imul((seed | 0) ^ 0x9e3779b9, 0x85ebca6b) ^ Math.imul(n + 1, 0xc2b2ae35);
  h ^= h >>> 13; h = Math.imul(h, 0x27d4eb2f); h ^= h >>> 16;
  return h >>> 0;
}

export function createSeamFlow({ max = SEAMS.max, seed = 7, cut = null, centreY = 1.2, radius = SEAM_R } = {}) {
  // ---- the segment ring, handed to the draw as it is ----
  const head = new Float32Array(max * 4);   // x, y, z at the segment's far end, half width (m)
  const tail = new Float32Array(max * 4);   // x, y, z at its near end, colour share 0..1
  const look = new Float32Array(max * 4);   // the time the leader reaches it, brightness, decay (negative: restroke), life
  let write = 0, written = 0, lastEnd = -1;
  const dirty = { lo: max, hi: 0 };
  const walker = createWalker(256);
  const tone = makeToneState();

  // the strike's random: mulberry32 on one number of state kept on the field (no closure made per strike)
  let rs = 1;
  // a field-level random for choices (which hat sparks), seeded once
  let fs = strikeSeed(seed, -1);
  const pick = () => { fs = (fs + 0x6d2b79f5) >>> 0; let t = fs; t = Math.imul(t ^ (t >>> 15), t | 1); t ^= t + Math.imul(t ^ (t >>> 7), t | 61); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
  const rndFast = () => { rs = (rs + 0x6d2b79f5) >>> 0; let t = rs; t = Math.imul(t ^ (t >>> 15), t | 1); t ^= t + Math.imul(t ^ (t >>> 7), t | 61); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };

  let graph = null;
  let off = () => 0;
  let mk = 1, amountNow = 1;
  let strikes = 0;
  let lastFork = -1e9, lastStrike = -1e9;
  let segCap = max;     // a storm shares the ring between its strikes
  const st = { crackle: 0, fork: 0, strike: 0, storm: 0, segments: 0, branches: 0, crossings: 0, refused: 0 };
  const P = { x: 0, y: 0, z: 0 }, Q = { x: 0, y: 0, z: 0 }, D = { r: 0, i: -1 }, pp = { px: 0, py: 0 }, A = { az: 0, el: 0 };
  // a main channel's fork points, copied out of the walker before the branches walk
  const FK = 8;
  const fAz = new Float64Array(FK), fEl = new Float64Array(FK), fTile = new Int16Array(FK), fArc = new Float64Array(FK), fHue = new Float64Array(FK);
  const sAz = new Float64Array(FK), sEl = new Float64Array(FK), sTile = new Int16Array(FK), sArc = new Float64Array(FK), sHue = new Float64Array(FK);

  const flow = {
    now: 0,
    holdAt: Infinity,      // a probe may stop the bolts' clock here for a still (with ?boltprobe=1); the game never sets it
    get lit() { return flow.now < lastEnd; },
    get used() { return Math.min(max, written); },
    arrays: { head, tail, look },
    dirty,
    colours: tone,
    max,
    setGraph(g) { graph = g; },
    get graph() { return graph; },
    count: () => flow.alive(),
    /** Segments drawn now (struck and not yet gone). */
    alive() {
      let n = 0;
      const used = Math.min(max, written);
      for (let s = 0; s < used; s++) { const a = flow.now - look[s * 4]; if (a >= 0 && a < look[s * 4 + 3]) n++; }
      return n;
    },
    /** The quads' area drawn now, square metres at SEAM_R (each segment's length plus its cap, by its width). */
    fill() {
      let m2 = 0;
      const used = Math.min(max, written);
      for (let s = 0; s < used; s++) {
        const i = s * 4, a = flow.now - look[i];
        if (!(a >= 0 && a < look[i + 3])) continue;
        const len = Math.hypot(head[i] - tail[i], head[i + 1] - tail[i + 1], head[i + 2] - tail[i + 2]), w = head[i + 3];
        m2 += (len + w) * 2 * w;
      }
      return m2;
    },
    stats: () => ({ ...st, strikes, alive: flow.alive(), used: Math.min(max, written), lit: flow.lit, fillM2: Math.round(flow.fill() * 1000) / 1000 }),
  };

  function seg(azA, elA, azB, elB, halfW, hue, start, bright, decay, life) {
    const i = write * 4;
    domePoint(azA, elA, radius, centreY, P);
    domePoint(azB, elB, radius, centreY, Q);
    tail[i] = P.x; tail[i + 1] = P.y; tail[i + 2] = P.z; tail[i + 3] = hue;
    head[i] = Q.x; head[i + 1] = Q.y; head[i + 2] = Q.z; head[i + 3] = halfW;
    look[i] = start; look[i + 1] = bright; look[i + 2] = decay; look[i + 3] = life;
    if (write < dirty.lo) dirty.lo = write;
    if (write + 1 > dirty.hi) dirty.hi = write + 1;
    write = (write + 1) % max;
    written++;
    st.segments++;
    if (start + life > lastEnd) lastEnd = start + life;
  }

  /** A start on the edge ring of a tile near frontAz that lies in the seam band, into the walker's start. */
  const startP = { tile: 0, th: 0, dir: 1, az: NaN, el: NaN };
  function findStart(frontAz, spreadDeg) {
    if (!graph || !graph.tiles.length) return false;
    const T = graph.tiles;
    for (let tries = 0; tries < 24; tries++) {
      const k = Math.floor(rndFast() * T.length);
      const t = T[k];
      if (t.band >= SEAMS.lowBands && tries < 18) continue;
      const az = wrap(t.az + off(t.band));
      const d = Math.abs(wrap(az - frontAz));
      if (tries < 18 && (d > spreadDeg * DEG || d < SEAMS.clearDeg * DEG * rndFast())) continue;
      for (let a = 0; a < 6; a++) {
        // on the lowest band, the upper part of the ring (the lower part runs along the floor's edge, out of the eye)
        const th = t.band === 0 ? Math.PI * (-0.15 + 1.3 * rndFast()) : rndFast() * Math.PI * 2;
        pointOn(t, th, EDGE.r, off, A);
        deepest(graph, A.az, A.el, off, D, k);
        if (D.i >= 0 && D.r < EDGE.jump) continue;
        deepest(graph, A.az, A.el, off, D);
        if (D.r < EDGE.bandLo || D.r > EDGE.bandHi) continue;
        if (A.el < EDGE.elDeg[0] * DEG || A.el > EDGE.elDeg[1] * DEG) continue;
        startP.tile = k; startP.th = th; startP.dir = rndFast() < 0.5 ? -1 : 1;
        return true;
      }
    }
    return false;
  }

  /**
   * Write the walker's path as segments. hue0 -> hue1 along it, brightness and width tapering toward the end by
   * taper (0 none, 1 to nothing), the leader reaching point k at t0 + arc_k * perRad.
   */
  function lay(kindName, t0, perRad, hue0, hue1, bright, halfW, taper, maxSegs) {
    const K = SEAMS.kinds[kindName];
    const n = walker.n;
    const total = Math.max(1e-6, walker.arc[n - 1]);
    let made = 0;
    for (let k = 1; k < n && made < maxSegs; k++) {
      const u = walker.arc[k] / total;
      const fall = taper > 0 ? Math.pow(1 - taper * u, 0.8) : 1;
      // the channel's brightness is uneven along it, as real lightning's is
      const grain = 0.82 + 0.36 * rndFast();
      const hue = hue0 + (hue1 - hue0) * u;
      seg(walker.az[k - 1], walker.el[k - 1], walker.az[k], walker.el[k], halfW * (0.55 + 0.45 * fall), hue,
        t0 + walker.arc[k - 1] * perRad, bright * fall * grain, K.restroke ? -K.decay : K.decay, K.life);
      made++;
    }
    return made;
  }

  /** One bolt of a kind from a start: a main channel, its branches (and theirs for a strike). Returns segments. */
  function bolt(kindName, strength, reach) {
    const K = SEAMS.kinds[kindName];
    const levels = K.pieceDeg;
    const arcDeg = (K.arcDeg[0] + (K.arcDeg[1] - K.arcDeg[0]) * rndFast()) * reach;
    const n = walker.walk(graph, off, startP, arcDeg, rndFast, 0, levels);
    if (n < 2) { st.refused++; return 0; }
    st.crossings += walker.crossings;
    const t0 = flow.now;
    const mainArc = Math.max(1e-6, walker.arc[n - 1]);
    const perRad = K.leader / mainArc;
    const bright = K.bright * (0.7 + 0.3 * clamp(strength, 0, 1));
    const budget = Math.min(segCap, kindName === 'strike' ? 200 : kindName === 'fork' ? 110 : 26);
    // where the branches leave, chosen before the walker is reused
    const nf = Math.min(FK, K.forks[0] + Math.floor(rndFast() * (K.forks[1] - K.forks[0] + 1)));
    for (let f = 0; f < nf; f++) {
      const k = Math.max(1, Math.min(n - 2, Math.floor(n * (0.12 + 0.76 * rndFast()))));
      fAz[f] = walker.az[k]; fEl[f] = walker.el[k]; fTile[f] = walker.tile[k]; fArc[f] = walker.arc[k];
      fHue[f] = SEAMS.hue * (walker.arc[k] / mainArc);
    }
    let made = lay(kindName, t0, perRad, 0, SEAMS.hue, bright, K.halfW, 0.55, budget);
    let subs = 0;
    for (let f = 0; f < nf && made < budget; f++) {
      const sb = branch(kindName, fAz[f], fEl[f], fTile[f], t0 + fArc[f] * perRad, perRad, fHue[f], bright * SEAMS.branchBright,
        K.halfW * SEAMS.branchWidth, mainArc, levels, budget - made);
      made += sb;
      // a strike's branch forks again: from its middle, copied out before the walker is reused
      if (sb > 2 && kindName === 'strike' && subs < FK && rndFast() < SEAMS.subBranch) {
        const k = Math.max(1, Math.floor(walker.n * (0.3 + 0.4 * rndFast())));
        sAz[subs] = walker.az[k]; sEl[subs] = walker.el[k]; sTile[subs] = walker.tile[k];
        sArc[subs] = fArc[f] + walker.arc[k]; sHue[subs] = fHue[f] + 0.3 * (walker.arc[k] / Math.max(1e-6, walker.arc[walker.n - 1]));
        subs++;
      }
    }
    for (let s = 0; s < subs && made < budget; s++) {
      made += branch(kindName, sAz[s], sEl[s], sTile[s], t0 + sArc[s] * perRad, perRad, sHue[s], bright * SEAMS.branchBright * 0.7,
        K.halfW * SEAMS.branchWidth * 0.75, mainArc * 0.6, levels, budget - made);
    }
    return made;
  }

  /** A branch leaving the point (az, el) along the ring of the picture whose edge passes nearest, a little
   *  farther out (into the gap), dying out as it goes. */
  function branch(kindName, az, el, ti, t0, perRad, hue0, bright, halfW, parentArc, levels, room) {
    if (room < 2) return 0;
    const lean = SEAMS.branchLean[0] + (SEAMS.branchLean[1] - SEAMS.branchLean[0]) * rndFast();
    // the ring that passes nearest the point (its own tile's, or a neighbour's where the main channel crossed)
    const T = graph.tiles;
    let best = ti, bestD = Infinity;
    for (let k = 0; k < T.length; k++) {
      const r = patchOf(T[k], az, el, off);
      const d = Math.abs(r - (EDGE.r + lean)) * T[k].b;
      if (r < 1.4 && d < bestD) { bestD = d; best = k; }
    }
    const t = T[best];
    if (!t) return 0;
    patchOf(t, az, el, off, pp);
    startP.tile = best; startP.th = Math.atan2(pp.py, pp.px); startP.dir = rndFast() < 0.5 ? -1 : 1;
    startP.az = az; startP.el = el;   // it leaves from the parent's own point
    const arcDeg = (parentArc / DEG) * (SEAMS.branchArc[0] + (SEAMS.branchArc[1] - SEAMS.branchArc[0]) * rndFast());
    const n = walker.walk(graph, off, startP, arcDeg, rndFast, lean, levels);
    startP.az = NaN; startP.el = NaN;
    if (n < 2) return 0;
    st.branches++;
    return lay(kindName, t0, perRad, hue0, Math.min(1, hue0 + 0.3), bright, halfW, 0.95, room);
  }

  function strikeOf(kindName, strength, frontAz, spreadDeg, reach) {
    if (!graph) return 0;
    rs = strikeSeed(seed, strikes++);
    if (!findStart(frontAz, spreadDeg)) { st.refused++; return 0; }
    const made = bolt(kindName, strength, reach);
    if (made) st[kindName]++;
    return made;
  }

  const sectionNow = () => intensity(cut && cut.energy ? cut.energy.section : NaN);

  /** A hat: now and then a small crackle somewhere in front. */
  flow.trickle = (strength = 0.6, frontAz = 0, amount = 1) => {
    if (!graph) return 0;
    const I = sectionNow();
    const p = (SEAMS.crackleChance[0] + (SEAMS.crackleChance[1] - SEAMS.crackleChance[0]) * I) * clamp(0.5 + strength, 0, 1.2) * amount * mk;
    if (pick() >= p) return 0;
    return strikeOf('crackle', strength, frontAz, SEAMS.frontDeg, 0.8 + 0.4 * mk);
  };
  /** A snare: a forking bolt near the front (too weak or too soon after the last: a crackle). */
  flow.pulse = (strength = 0.6, frontAz = 0, amount = 1, t = 0) => {
    if (!graph) return 0;
    if (strength < SEAMS.forkMin || flow.now - lastFork < SEAMS.forkGapS || pick() > clamp(amount * mk, 0, 1) + 0.15) return flow.trickle(strength, frontAz, amount);
    lastFork = flow.now;
    return strikeOf('fork', strength, frontAz, SEAMS.frontDeg, (0.75 + 0.25 * mk) * Math.min(1.3, 0.7 + 0.3 * amount));
  };
  /** A kick: a big branching strike that runs far, closer together in an intense section. */
  flow.kick = (strength = 0.7, frontAz = 0, amount = 1, t = 0) => {
    if (!graph) return 0;
    const I = sectionNow();
    const gap = (SEAMS.strikeGapS[0] + (SEAMS.strikeGapS[1] - SEAMS.strikeGapS[0]) * I) / Math.max(0.5, amount * mk);
    if (strength < SEAMS.strikeMin || flow.now - lastStrike < gap) return strength >= 0.3 ? flow.trickle(strength, frontAz, amount) : 0;
    lastStrike = flow.now;
    return strikeOf('strike', strength, frontAz, SEAMS.frontDeg, (0.7 + 0.3 * I) * (0.6 + 0.4 * mk) * Math.min(1.25, 0.75 + 0.25 * amount));
  };
  /**
   * A drop: several big strikes round the front, the first at once and the rest a few tens of milliseconds
   * apart (as a storm's strokes come, and so no one frame walks them all). Returns the first one's segments.
   */
  const QN = 6;
  const qDue = new Float64Array(QN), qAz = new Float64Array(QN), qS = new Float64Array(QN), qReach = new Float64Array(QN), qCap = new Int32Array(QN);
  let queued = 0;
  function stormStrike(k) {
    segCap = qCap[k];
    const made = strikeOf('strike', qS[k], qAz[k], 30, qReach[k]);
    segCap = max;
    return made;
  }
  flow.flood = (strength = 1, amount = 1) => {
    if (!graph) return 0;
    const n = Math.min(QN, Math.max(1, Math.round((SEAMS.storm[0] + (SEAMS.storm[1] - SEAMS.storm[0]) * clamp(strength, 0, 1)) * Math.min(1, amount) * mk)));
    queued = 0;
    for (let k = 0; k < n; k++) {
      // spread round the front: alternate sides, farther out each time
      const side = k % 2 ? -1 : 1;
      qAz[k] = lastFront + side * (20 + 25 * Math.floor((k + 1) / 2)) * DEG;
      qS[k] = strength; qReach[k] = (0.85 + 0.15 * clamp(strength, 0, 1)) * (0.6 + 0.4 * mk);
      qCap[k] = Math.floor((max * 0.92) / n);
      qDue[k] = flow.now + k * SEAMS.stormGapS;
      queued++;
    }
    lastStrike = Math.max(lastStrike, flow.now + (n - 1) * SEAMS.stormGapS);
    st.storm++;
    // the first stroke now
    qDue[0] = Infinity;
    return stormStrike(0);
  };
  /**
   * Round 9 (lane HOUSE): one large strike now, whatever the gap since the last (the Deeper performance's shake: the
   * room is pushed and the seams strike once with it). The kicks after it wait their usual gap from it.
   */
  flow.strike = (strength = 1, frontAz = 0, amount = 1) => {
    if (!graph) return 0;
    lastFront = frontAz;
    lastStrike = flow.now;
    return strikeOf('strike', Math.max(SEAMS.strikeMin, strength), frontAz, SEAMS.frontDeg, 1.15 * (0.6 + 0.4 * mk) * Math.min(1.25, 0.75 + 0.25 * amount));
  };
  /** Pass 20 (lane ROOM): one small forking bolt now, whatever the gap since the last (a phrase's answer). */
  flow.fork = (strength = 0.7, frontAz = 0, amount = 1) => {
    if (!graph) return 0;
    lastFront = frontAz;
    lastFork = flow.now;
    return strikeOf('fork', Math.max(SEAMS.forkMin, strength), frontAz, SEAMS.frontDeg, (0.75 + 0.25 * mk) * Math.min(1.3, 0.7 + 0.3 * amount));
  };
  let lastFront = 0;
  const _trickle = flow.trickle, _pulse = flow.pulse, _kick = flow.kick;
  flow.trickle = (s, f = 0, a) => { lastFront = f; return _trickle(s, f, a); };
  flow.pulse = (s, f = 0, a, t) => { lastFront = f; return _pulse(s, f, a, t); };
  flow.kick = (s, f = 0, a, t) => { lastFront = f; return _kick(s, f, a, t); };

  /** One frame: the field's own clock (the draw's shader times every flash on it), the bands' turn, the tone. */
  flow.step = (dt, inp = {}) => {
    const d = clamp(Number(dt) || 0, 0, 0.1);
    flow.now = Math.min(flow.holdAt, flow.now + d);
    if (inp.bandOff) off = inp.bandOff;
    mk = inp.motion == null ? 1 : clamp(inp.motion, 0, 1);
    amountNow = inp.amount == null ? 1 : inp.amount;
    if (cut && cut.tone) toneColours(tone, cut.tone);
    // a storm's later strokes, as they fall due
    for (let k = 0; k < queued; k++) if (qDue[k] <= flow.now) { qDue[k] = Infinity; stormStrike(k); }
    return flow;
  };
  flow.motionK = () => mk;
  flow.amount = () => amountNow;
  flow.kinds = KIND_CODE;
  // the probe's handle (numbers and the hold only), with ?boltprobe=1 on the address
  try { if (typeof location !== 'undefined' && /[?&]boltprobe=1(&|$)/.test(location.search)) globalThis.__cutBolts = flow; } catch (e) { /* no address */ }
  return flow;
}
