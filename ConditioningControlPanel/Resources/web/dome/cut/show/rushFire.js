/* ============================================================================
 * dome/cut/show/rushFire.js - the room says a Rush is on (pass 27, lane
 * CHAIN): tongues of flame along the dome's floor rim, all the way round, and
 * the numbers for the lightning that runs the collage seams while it lasts.
 *
 * The owner: "we need cues , visually, we can play with the dome and the ui ,
 * meaby adding flames and lightnings all around ... make this visually
 * appealing". The fire comes in at the Rush's start (eased, never a jump),
 * thins over its last two bars (lower, and some tongues drop out) and goes
 * out at its end. It is STRONGER for Chain: taller, and in the chain's own
 * violet (play/buff.js CHAIN_RGB) where the other buffs burn rose and pale
 * gold, so the room itself says which Rush this is. Never the blue of the
 * slow-mo or the orange of the Laser.
 *
 * NEVER ACROSS THE VIDEO: on the picture's side of the room the tongues are
 * held under the picture's foot (as the seat sees it), with a soft shoulder
 * to either side; everywhere else they stand their full height.
 *
 * THE PERFORMANCE LAW: one draw (show/tongues.js), none at rest, no texture,
 * nothing written per frame but uniforms. The seams' lightning is the seams'
 * own draw (show/bolt.js), only asked for more often.
 *
 * Comfort: the fire rises over BUFF.inS (0.45 s) and falls over BUFF.outS;
 * the seams get at most FIRE.seamHz[1] forks a second (under 3 Hz); at low
 * motion the fire stands still and the forks are halved by the seams' own rule.
 * ==========================================================================*/

import { BUFF, CHAIN_RGB, rushTarget, approach, ease } from '../play/buff.js';
import { createTongues, tongueSeed } from './tongues.js';

const DEG = Math.PI / 180;
const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);

export const FIRE = Object.freeze({
  r: 5.2,                    // the ring of fire, metres from the room's middle: just inside the nearest pictures (5.5)
  y: -0.03,                  // its roots, just under the floor's level
  n: 236,                    // tongues all the way round (one every 1.5 degrees, 0.14 m apart)
  segs: 6,
  hM: 1.45,                  // the tallest tongue's full height in a Chain, metres (the middling one about 0.8 m, 9 degrees from the seat) ...
  rushK: 0.62,               // ... and the share of it for the other buffs
  hVar: Object.freeze([0.45, 1]),      // each tongue's own share of the height
  wM: Object.freeze([0.085, 0.15]),    // its half width at the root, the taller the wider: slender (a fat cone read as a spike), and wider than half the gap to the next, so the roots meet
  lean: 0.1,                 // the tongues lean this much toward the room's middle (they rise up the dome's curve)
  gapPadDeg: Object.freeze([2, 9]),    // held low inside the picture's half width + this, full height past + this
  footClearDeg: 2,           // on the picture's side a tip stays this far under the picture's foot
  lowMinM: 0.06,
  thinFill: 0.5,             // through the last two bars this share of the tongues still stands tall
  // colours (0..255 sRGB): [core, body, tip, ink] for a Rush and for a Chain
  rush: Object.freeze({ core: [255, 242, 205], body: [255, 58, 118], tip: [214, 44, 150], ink: [34, 4, 22] }),
  chain: Object.freeze({ core: CHAIN_RGB.core, body: [178, 66, 255], tip: [232, 70, 214], ink: CHAIN_RGB.ink }),
  // the seams while a Rush runs: forks a second [rush, chain], every strikeEvery-th one in a Chain is a big strike,
  // and the embers they leave this much brighter
  seamHz: Object.freeze([0.55, 1.3]), strikeEvery: 3, seamStrength: 0.85, ember: 2.2,
  // ... and every bolt in the seams this much brighter and wider while the Rush is in [rush, chain] (the seams' bolts
  // are thin lines of light: over a bright wall they needed both to be seen)
  seamGain: Object.freeze([0, 0]), seamWide: Object.freeze([0, 0]), seamInk: Object.freeze([0, 0]),   /* pass 28 (the owner: the lightning "perfect before", thick and flat now): a bolt keeps its rest look in a Rush; [0.5, 0.9], [0.6, 1.3], [0.45, 0.62] before */
});

/** The picture's face before the light shell has said, degrees. */
const FACE_FALLBACK = Object.freeze({ halfAz: 32, lo: -9 });

/**
 * The Rush as the room shows it, eased: st { k, chain } stepped by dt from the contract's cut.buff. k is the raw share
 * (ease() it for the look), chain 0..1 how much of it is Chain's (it holds while the fire goes out). Pure.
 */
export function rushRoomStep(st, cut, dt, playing = true) {
  const B = (cut && cut.buff) || null;
  const on = !!(B && B.on && playing && !cut.theater && !cut.recording);
  st.k = approach(st.k, on ? rushTarget(true, B.left) : 0, dt);
  if (on) st.chain = approach(st.chain, B.kind === 'chain' ? 1 : 0, dt);
  st.thin = on ? clamp((1 - st.k) / (1 - BUFF.thinTo), 0, 1) : st.thin;   // 0 full .. 1 through the last two bars
  return st;
}
export const rushRoomState = () => ({ k: 0, chain: 0, thin: 0 });

/** The fire's height share for a look k (eased) and a chain share c: the Rush's own, more for Chain. Pure. */
export function fireHeight(k, c) { return clamp(k, 0, 1) * (FIRE.rushK + (1 - FIRE.rushK) * clamp(c, 0, 1)); }

/** The share of a tongue's height allowed on the picture's side: its tip footClearDeg under the picture's foot. Pure. */
export function lowShare(eyeY, loDeg, r = FIRE.r) {
  const tipY = eyeY + r * Math.tan((loDeg - FIRE.footClearDeg) * DEG);
  // a foot at or under the rim leaves the fire no room there: nothing at all is drawn on the picture's side (the
  // first lab still showed a dashed line of embers across the video's foot)
  const room = tipY - FIRE.y;
  return room < FIRE.lowMinM ? 0 : clamp(room / (FIRE.hM * FIRE.hVar[1]), 0, 1);
}

/** How much brighter (gain) and wider (wide) the seams' bolts are for a look k and a chain share c: 1 at rest. Pure. */
export function seamBoost(k, c, out = { gain: 1, wide: 1, ink: 0 }) {
  const kk = clamp(k, 0, 1), cc = clamp(c, 0, 1);
  out.gain = 1 + kk * (FIRE.seamGain[0] + (FIRE.seamGain[1] - FIRE.seamGain[0]) * cc);
  out.wide = 1 + kk * (FIRE.seamWide[0] + (FIRE.seamWide[1] - FIRE.seamWide[0]) * cc);
  out.ink = kk * (FIRE.seamInk[0] + (FIRE.seamInk[1] - FIRE.seamInk[0]) * cc);   // the dark band under a bolt, so it reads over a flooded wall
  return out;
}

/** The seams' forks a second for a look k and a chain share c. Pure. */
export function seamRate(k, c) { return clamp(k, 0, 1) * (FIRE.seamHz[0] + (FIRE.seamHz[1] - FIRE.seamHz[0]) * clamp(c, 0, 1)); }

const lerp3 = (a, b, t, out) => { out[0] = a[0] + (b[0] - a[0]) * t; out[1] = a[1] + (b[1] - a[1]) * t; out[2] = a[2] + (b[2] - a[2]) * t; return out; };

/**
 * createRushFire({ THREE, parent }) -> { mesh, set(v), stats(), dispose() }
 * parent: the dome's world group (the fire is part of the room: it rides the room's nudge, never the view).
 * set each frame with { k (eased look 0..1), chain 0..1, thin 0..1, dt (the room's clock step, 0 at low motion),
 * dirX, dirZ (the picture's side, a level unit direction in the parent's frame), halfAzDeg, loDeg (the picture's
 * face from the seat), eyeY (the eye's height in the parent's frame) }.
 */
export function createRushFire({ THREE, parent = null } = {}) {
  const T = createTongues({ THREE, count: FIRE.n, segs: FIRE.segs, name: 'cut-rush-fire' });
  const root = { x: 0, y: 0, z: 0 }, right = { x: 0, y: 0, z: 0 }, up = { x: 0, y: 0, z: 0 };
  for (let i = 0; i < FIRE.n; i++) {
    const s = tongueSeed(i, 27), s2 = tongueSeed(i, 91), s3 = tongueSeed(i, 5);
    const a = ((i + (s3 - 0.5) * 0.7) / FIRE.n) * Math.PI * 2;
    const rr = FIRE.r + (s2 - 0.5) * 0.24;   // two tongues are never quite on one line
    const sx = Math.sin(a), cz = Math.cos(a);
    root.x = sx * rr; root.y = FIRE.y; root.z = -cz * rr;
    const w = FIRE.wM[0] + (FIRE.wM[1] - FIRE.wM[0]) * (0.75 * s + 0.25 * s2);   // the taller the wider
    right.x = cz * w; right.y = 0; right.z = sx * w;   // along the rim
    const h = FIRE.hM * (FIRE.hVar[0] + (FIRE.hVar[1] - FIRE.hVar[0]) * s);
    up.x = -sx * h * FIRE.lean; up.y = h; up.z = cz * h * FIRE.lean;
    T.put(i, root, right, up, s);
  }
  T.done();
  if (parent) parent.add(T.mesh);
  const U = T.U;
  const c3 = [0, 0, 0];
  const colour = (u, a, b, t) => { lerp3(a, b, t, c3); u.value.setRGB(c3[0] / 255, c3[1] / 255, c3[2] / 255, THREE.SRGBColorSpace); };
  let time = 0, peak = 0;
  T.show(false);

  function set(v) {
    const k = clamp(Number(v.k) || 0, 0, 1), c = clamp(Number(v.chain) || 0, 0, 1);
    const h = fireHeight(k, c);
    if (h > peak) peak = h;
    const on = h > 0.004;
    if (!T.show(on)) return false;
    time += Math.max(0, Number(v.dt) || 0);
    if (time > 600) time -= 600;
    U.uTime.value = time;
    U.uK.value = on ? h : 0;
    U.uA.value = clamp(0.35 + 0.65 * k, 0, 1);
    U.uFill.value = 1.2 - (1.2 - FIRE.thinFill) * clamp(Number(v.thin) || 0, 0, 1);
    colour(U.uCore, FIRE.rush.core, FIRE.chain.core, c); colour(U.uBody, FIRE.rush.body, FIRE.chain.body, c);
    colour(U.uTip, FIRE.rush.tip, FIRE.chain.tip, c); colour(U.uInk, FIRE.rush.ink, FIRE.chain.ink, c);
    const half = Number.isFinite(v.halfAzDeg) ? v.halfAzDeg : FACE_FALLBACK.halfAz, lo = Number.isFinite(v.loDeg) ? v.loDeg : FACE_FALLBACK.lo;
    U.uGap.value.set(Number(v.dirX) || 0, Number.isFinite(v.dirZ) ? v.dirZ : -1,
      Math.cos(Math.min(170, half + FIRE.gapPadDeg[0]) * DEG), Math.cos(Math.min(175, half + FIRE.gapPadDeg[1]) * DEG));
    U.uLow.value = lowShare(Number.isFinite(v.eyeY) ? v.eyeY : 1.2, lo);
    return true;
  }

  return {
    mesh: T.mesh, set, uniforms: U,
    stats: () => ({ ...T.stats(), peak: Math.round(peak * 1000) / 1000, low: Math.round(U.uLow.value * 1000) / 1000, fill: Math.round(U.uFill.value * 100) / 100 }),
    dispose() { T.dispose(); },
  };
}
