/* ============================================================================
 * dome/cut/play/wild.js - pass 25 (lane TARGETS): the wild card's darts. Pure:
 * no three.js, no DOM (the node tests import it bare).
 *
 * The owner: "cards that act wild, changing direction quickly and
 * unpredictably while they come down toward us (with a different card
 * appearence, lets say those have a deep purple color and a hue around them,
 * and a small trail made of particles when they zig zag around, rapid
 * movements, biref pauses".
 *
 * A wild card flies the way any lone card flies; on top of that way it wears
 * an OFFSET in degrees (to the side and up, as the player sees it) that
 * changes in darts: a quick eased move to a new place (WILD.dartS), a brief
 * pause (WILD.pauseS), then another. The darts are dealt once when the card
 * is born, from a seed made of the plan entry alone, so the same card darts
 * the same way on every run, and the offset is a pure function of the field's
 * time: in a slow-mo the field's time slows and the card holds still with
 * everything else.
 *
 * Rules: no dart is under way in the WILD.quietS before the card's ripening
 * beat nor before its edge (an on-beat shot is fair); a dart's landing place
 * must be inside the plan's limits (the caller's test); the play lane refuses
 * a landing nearer than the spread's gap to another target (wildGo's ok).
 * ==========================================================================*/

export const WILD = Object.freeze({
  dartS: Object.freeze([0.12, 0.2]),     // a dart lasts this long (s), eased
  pauseS: Object.freeze([0.25, 0.6]),    // the pause between darts
  quietS: 0.35,                          // no dart ends later than this before the ripening beat or the edge
  stepDeg: Object.freeze([6, 12]),       // a dart moves the card this far (degrees as the player sees it)
  reachAz: 15, reachEl: 9,               // the offset never leaves this box round the card's own way
  max: 24,                               // the most darts one card is dealt
  frame: 0x5a1fc4,                       // the deep purple of its frame
  rim: 0xc38bff,                         // the light on its frame's outer edge
  aura: Object.freeze([150, 70, 255]),   // its aura (the card's own aura recoloured)
  trail: Object.freeze([196, 140, 255]), // the particles a dart leaves
  spark: Object.freeze([236, 214, 255]), // and the pale ones among them
  trailLifeS: 0.42,                      // a trail particle is gone inside this long
  trailStepM: 0.03,                      // one particle about every this far along a dart (at 2 m; nearer is denser)
  auraK: 2.1,                            // its aura reaches this much further than a plain card's
});

/** A small seeded generator (mulberry32). */
function rng(seed) {
  let a = (seed >>> 0) || 0x9e3779b9;
  return () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

/** The seed of a plan entry's darts: its times and its place, nothing of the run. */
export function wildSeed(e) {
  const q = (v) => Math.round((Number(v) || 0) * 1000) | 0;
  let h = 0x811c9dc5;
  for (const v of [q(e && e.at), q(e && e.popAt), q(e && e.az), q(e && e.el)]) { h ^= v; h = Math.imul(h, 0x01000193) >>> 0; }
  return h >>> 0;
}

/** A dart list with room for WILD.max darts: [start, length, az, el] each, the offset the dart lands on. */
export function makeDarts() { return { n: 0, d: new Float64Array(WILD.max * 4), i: 0, az0: 0, el0: 0, az1: 0, el1: 0, t0: -1e9, dur: 1, az: 0, el: 0, k: 1, moving: false }; }

/**
 * Deal a card's darts into W (makeDarts): from its appearing `at`, through its ripening beat `popAt`, to its edge
 * `t1`. inLimit(az, el) answers whether a place (degrees) is one the plan accepts; az and el are the card's own
 * place. Answers the count. Deterministic in seed.
 */
export function wildPlan(W, seed, at, popAt, t1, az, el, inLimit = null) {
  const r = rng(seed);
  const D = W.d;
  let n = 0, t = at + 0.3 + 0.3 * r(), oa = 0, oe = 0;
  W.i = 0; W.az0 = 0; W.el0 = 0; W.az1 = 0; W.el1 = 0; W.t0 = -1e9; W.dur = 1; W.az = 0; W.el = 0; W.k = 1; W.moving = false;
  const lerp = (p, x) => p[0] + (p[1] - p[0]) * x;
  let guard = 0;
  while (n < WILD.max && guard++ < 200) {
    const dur = lerp(WILD.dartS, r());
    // never under way in the quiet before the ripening beat: wait until the beat has passed
    if (t < popAt && t + dur > popAt - WILD.quietS) { t = popAt + 0.06 + 0.2 * r(); continue; }
    if (t + dur > t1 - WILD.quietS) break;
    // a new place: a step in a direction nobody can guess, turned back in when it would leave the box
    let na = oa, ne = oe, ok = false;
    for (let tr = 0; tr < 6 && !ok; tr++) {
      const ang = r() * Math.PI * 2, step = lerp(WILD.stepDeg, r());
      na = oa + Math.cos(ang) * step; ne = oe + Math.sin(ang) * step * 0.7;
      ok = Math.abs(na) <= WILD.reachAz && Math.abs(ne) <= WILD.reachEl && (!inLimit || inLimit(az + na, el + ne));
    }
    if (!ok) { na = oa * 0.3; ne = oe * 0.3; if (inLimit && !inLimit(az + na, el + ne)) { na = 0; ne = 0; } }   // home again
    D[n * 4] = t; D[n * 4 + 1] = dur; D[n * 4 + 2] = na; D[n * 4 + 3] = ne;
    n++;
    oa = na; oe = ne;
    t += dur + lerp(WILD.pauseS, r());
  }
  W.n = n;
  return n;
}

/**
 * Pass 32 (PLAY; the owner's pick "wild cards obey low motion"): whether a wild card darts at all. In low motion it
 * glides its own way with no darts and no trail; its purple look, its points and its still window are unchanged.
 */
export function wildDarts(low) { return !low; }

/** Pass 32: low motion switched on while a card is in the air: no dart starts any more (the one under way lands). */
export function wildCalm(W) { if (W && W.i < W.n) W.i = W.n; return W; }

/** The ease of a dart: off at once, landing softly (a quick move, eased). */
export function dartEase(u) { const x = u <= 0 ? 0 : u >= 1 ? 1 : u; const y = 1 - x; return 1 - y * y * y; }

/**
 * Step a card's darts to field time t. ok(az, el), when given, answers whether the dart may land on that offset now
 * (the play lane's test of the gap to other targets); a refused dart tries its mirror, else the card stays for that
 * dart. Writes W.az, W.el (the offset now), W.moving, W.k (the dart's progress 0..1); answers true in the frame a
 * dart begins.
 */
export function wildGo(W, t, ok = null) {
  let began = false;
  while (W.i < W.n && t >= W.d[W.i * 4]) {
    const o = W.i * 4;
    let ta = W.d[o + 2], te = W.d[o + 3];
    W.az0 = W.az1; W.el0 = W.el1;
    if (ok && !ok(ta, te)) {
      const ma = 2 * W.az0 - ta, me = 2 * W.el0 - te;   // the mirror of the same step
      if (Math.abs(ma) <= WILD.reachAz && Math.abs(me) <= WILD.reachEl && ok(ma, me)) { ta = ma; te = me; } else { ta = W.az0; te = W.el0; }
    }
    W.az1 = ta; W.el1 = te; W.t0 = W.d[o]; W.dur = W.d[o + 1];
    W.i++;
    began = ta !== W.az0 || te !== W.el0;
  }
  const u = (t - W.t0) / W.dur;
  const e = dartEase(u);
  W.k = u >= 1 ? 1 : u <= 0 ? 0 : u;
  W.az = W.az0 + (W.az1 - W.az0) * e;
  W.el = W.el0 + (W.el1 - W.el0) * e;
  W.moving = u < 1 && (W.az1 !== W.az0 || W.el1 !== W.el0);
  return began;
}
