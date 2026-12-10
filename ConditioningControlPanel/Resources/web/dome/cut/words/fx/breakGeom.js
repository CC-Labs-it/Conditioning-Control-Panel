/* ============================================================================
 * dome/cut/words/fx/breakGeom.js - how a shot word comes apart (lane WORDFX,
 * round 2; lane WORDSHOT, round 4: an impact, not a slice). Pure: plain
 * numbers, no three.js, node tested.
 *
 * A shot word SHATTERS FROM THE HIT POINT: the point where the shot met it
 * (the contract's 'wordcut' / 'cut' point), laid into the word's own plane and
 * held inside its letters, is the centre the pieces break away from. Each
 * material breaks in its own way (shatterOf):
 *   glass     many thin wedges that spin away fast           (and shards)
 *   chrome    a few heavy wedges, slow, that ring              (and a ring)
 *   ember     wedges that glow and burn off upward             (and sparks)
 *   gel       a few soft lumps that sag and drip as they fall  (and drips)
 *   neon      wedges that flicker out                          (and motes)
 *   hologram  horizontal bands that slide apart sideways       (and bands)
 *   plastic   chunky wedges with a bounce                      (and bubbles)
 * A piece is a copy of the word that the body shader clips to a wedge (two
 * lines through the hit point) or a band (two level lines). Every piece flies
 * outward from the hit point in the word's plane and AWAY from the player
 * (along the word's back), tumbles outward about its own middle and falls
 * with weight. A perfect hit (on the beat) breaks into more pieces that fly
 * faster.
 *
 * Local coordinates are metres in the word's plane: x along its right, y along
 * its up, origin at its centre.
 * ==========================================================================*/

export const BREAK = Object.freeze({
  lifeS: 1.25,            // the pieces live this long, the last meltS melting
  meltS: 0.5,
  contactFit: 0.8,        // a hit found outside the letters is pulled inside this part of the box
  beatPieces: 2,          // a perfect hit breaks into this many more pieces
  beatK: 1.3,             // and they fly this much faster
  maxPieces: 9,
  carryMps: 0.25,         // the part of the shot's way the pieces carry (they go where the shot went)
  burstK: 1.8,            // the impact: pieces burst out this much faster than they drift ...
  dragPerS: 1.6,          // ... and slow by this share a second, so the break reads at once and then floats
  gapK: 0.05,             // they start this part of a letter height apart: the cracks show in the first frame
  screenM: 4.35,          // the video's face: nothing flies behind it (the screen would hide it)
  roomM: 1.2,             // a word this far or more in front of it throws its pieces fully back
  offScreenMps: 0.2,      // a word shot on the video breaks off the picture instead: its pieces come this fast off it
});

/** How far back a shot word's pieces may fly, 0..1, from its distance to the eye: none from a word on the video. */
export function roomBehind(dist) {
  const k = (BREAK.screenM - dist) / BREAK.roomM;
  return k <= 0 ? 0 : k >= 1 ? 1 : k;
}

const dot = (a, b) => a.x * b.x + a.y * b.y + a.z * b.z;

/** A field direction laid into the word's plane, as a unit local 2D vector; horizontal when it has no part there. */
export function projectDir(dir, pose, out = { x: 1, y: 0 }) {
  const x = dot(dir, pose.right), y = dot(dir, pose.up);
  const L = Math.hypot(x, y);
  if (L < 1e-6) { out.x = 1; out.y = 0; return out; }
  out.x = x / L; out.y = y / L;
  return out;
}

/**
 * Where a shot hit the word, local 2D: the hit point (field coordinates) laid into the word's plane, held inside the
 * letters (pose.hw, pose.hh pulled in by contactFit). With no point, the middle.
 */
export function hitLocal(point, pose, out = { x: 0, y: 0 }) {
  if (!point || !Number.isFinite(point.x)) { out.x = 0; out.y = 0; return out; }
  const d = { x: point.x - pose.pos.x, y: point.y - pose.pos.y, z: point.z - pose.pos.z };
  const hw = Math.max(1e-4, (pose.hw || 0.05) * BREAK.contactFit), hh = Math.max(1e-4, (pose.hh || 0.03) * BREAK.contactFit);
  const lx = dot(d, pose.right), ly = dot(d, pose.up);
  out.x = lx < -hw ? -hw : lx > hw ? hw : lx;
  out.y = ly < -hh ? -hh : ly > hh ? hh : ly;
  return out;
}

/**
 * How each material breaks: { pattern 'wedge' | 'band', pieces, speed (m/s outward), back (m/s away from the eye),
 * spin (rad/s tumbling outward), twist (rad/s about the word's normal), gravity (m/s2), drip (melt per second: gel
 * sags), flicker (s: neon flickers out), heat (glow at the start: ember) }.
 */
export function shatterOf(brk) {
  switch (brk) {
    case 'shards': return { pattern: 'wedge', pieces: 7, speed: 0.55, back: 0.75, spin: 2.4, twist: 0.9, gravity: 1.4, drip: 0, flicker: 0, heat: 0.15 };
    case 'ring': return { pattern: 'wedge', pieces: 4, speed: 0.3, back: 0.5, spin: 0.9, twist: 0.35, gravity: 1.6, drip: 0, flicker: 0, heat: 0.25 };
    case 'sparks': return { pattern: 'wedge', pieces: 5, speed: 0.4, back: 0.6, spin: 1.4, twist: 0.6, gravity: -0.15, drip: 0, flicker: 0, heat: 0.9 };
    case 'drips': return { pattern: 'wedge', pieces: 4, speed: 0.2, back: 0.35, spin: 0.5, twist: 0.25, gravity: 1.9, drip: 0.55, flicker: 0, heat: 0.1 };
    case 'flicker': return { pattern: 'wedge', pieces: 5, speed: 0.35, back: 0.5, spin: 1.2, twist: 0.5, gravity: 0.5, drip: 0, flicker: 0.6, heat: 0.35 };
    case 'scan': return { pattern: 'band', pieces: 4, speed: 0.5, back: 0.45, spin: 0.25, twist: 0.1, gravity: 0, drip: 0, flicker: 0, heat: 0.2 };
    case 'bubbles': return { pattern: 'wedge', pieces: 4, speed: 0.45, back: 0.55, spin: 1.7, twist: 0.7, gravity: 1.0, drip: 0, flicker: 0, heat: 0.2 };
    case 'plain': default: return { pattern: 'wedge', pieces: 5, speed: 0.35, back: 0.5, spin: 1.2, twist: 0.5, gravity: 1.0, drip: 0, flicker: 0, heat: 0.15 };
  }
}

const TAU = Math.PI * 2;

/** The piece records shatterPieces writes (make them once). */
export function makePieceRec() {
  return { cx: 0, cy: 0, c1: [0, 0, 0, 0], c2: [0, 0, 0, 0], vx: 0, vy: 0, vz: 0, ax: 1, ay: 0, spin: 0, twist: 0, gravity: 0 };
}

/** Where a ray from (hx, hy) along (bx, by) leaves the box [-hw, hw] x [-hh, hh]. */
function toEdge(hx, hy, bx, by, hw, hh) {
  let t = Infinity;
  if (bx > 1e-9) t = Math.min(t, (hw - hx) / bx); else if (bx < -1e-9) t = Math.min(t, (-hw - hx) / bx);
  if (by > 1e-9) t = Math.min(t, (hh - hy) / by); else if (by < -1e-9) t = Math.min(t, (-hh - hy) / by);
  return Number.isFinite(t) && t > 0 ? t : 0;
}

/**
 * Break a word: brk its material's break, hit the local hit point, box { hw, hh } its letters (metres), onBeat a
 * perfect hit, motion the dome's motion scale (1 full, about 0.5 low), rand a 0..1 source, out an array of piece
 * records (makePieceRec). Writes each piece: its middle (cx, cy), its two clip lines c1 and c2 ([nx, ny, c, side]
 * in metres: a local point q stays when (n . q - c) * side >= 0 for both), its velocity (vx, vy in the plane, vz
 * along the word's normal, negative = away from the eye), its tumble axis (ax, ay in the plane) and spin, its
 * twist and its gravity. Returns the number of pieces.
 */
export function shatterPieces(brk, hit, box, onBeat, motion, rand, out) {
  const s = shatterOf(brk);
  const k = (onBeat ? BREAK.beatK : 1) * motion;
  const n = Math.min(out.length, BREAK.maxPieces, s.pieces + (onBeat ? BREAK.beatPieces : 0));
  const hw = Math.max(1e-3, box.hw), hh = Math.max(1e-3, box.hh);
  if (s.pattern === 'band') {
    // level bands across the letters, cut at jittered heights; each slides sideways away from the hit, in turn
    const cuts = [];
    for (let i = 1; i < n; i++) cuts.push(-hh + (2 * hh * (i + (rand() - 0.5) * 0.5)) / n);
    for (let i = 0; i < n; i++) {
      const p = out[i];
      const y0 = i === 0 ? -1e3 : cuts[i - 1], y1 = i === n - 1 ? 1e3 : cuts[i];
      p.c1[0] = 0; p.c1[1] = 1; p.c1[2] = y0; p.c1[3] = 1;
      p.c2[0] = 0; p.c2[1] = -1; p.c2[2] = -y1; p.c2[3] = 1;
      const ya = Math.max(-hh, y0), yb = Math.min(hh, y1);
      p.cx = 0; p.cy = (ya + yb) / 2;
      const away = (i % 2 ? 1 : -1) * (hit.x >= 0 ? -1 : 1);
      p.vx = away * s.speed * k * (0.7 + 0.6 * rand());
      p.vy = (p.cy - hit.y) * 1.2 * k;
      p.vz = -s.back * k * (0.8 + 0.4 * rand());
      p.ax = 0; p.ay = 1;
      p.spin = s.spin * k * (rand() - 0.5) * 2;
      p.twist = s.twist * k * (rand() - 0.5) * 2;
      p.gravity = s.gravity;
    }
    return n;
  }
  // wedges round the hit point, of jittered widths that add up to a turn (each well under half a turn)
  const widths = [];
  let sum = 0;
  for (let i = 0; i < n; i++) { const w = 0.65 + 0.7 * rand(); widths.push(w); sum += w; }
  let a = rand() * TAU;
  for (let i = 0; i < n; i++) {
    const p = out[i];
    const a0 = a, a1 = a + (widths[i] / sum) * TAU;
    a = a1;
    // left of the ray at a0, right of the ray at a1, both through the hit point
    p.c1[0] = -Math.sin(a0); p.c1[1] = Math.cos(a0); p.c1[2] = p.c1[0] * hit.x + p.c1[1] * hit.y; p.c1[3] = 1;
    p.c2[0] = Math.sin(a1); p.c2[1] = -Math.cos(a1); p.c2[2] = p.c2[0] * hit.x + p.c2[1] * hit.y; p.c2[3] = 1;
    const bm = (a0 + a1) / 2, bx = Math.cos(bm), by = Math.sin(bm);
    const reach = toEdge(hit.x, hit.y, bx, by, hw, hh);
    p.cx = hit.x + bx * reach * 0.5; p.cy = hit.y + by * reach * 0.5;
    const sp = s.speed * k * (0.75 + 0.5 * rand());
    p.vx = bx * sp; p.vy = by * sp;
    p.vz = -s.back * k * (0.8 + 0.4 * rand());
    // tumble outward: about the line square to its way out, so its outer edge turns away from the eye
    p.ax = -by; p.ay = bx;
    p.spin = s.spin * k * (0.7 + 0.6 * rand());
    p.twist = s.twist * k * (rand() - 0.5) * 2;
    p.gravity = s.gravity;
  }
  return n;
}

/** Does a local point stay with this piece (both its clip lines keep it)? For tests. */
export function pieceKeeps(p, x, y) {
  const s1 = (p.c1[0] * x + p.c1[1] * y - p.c1[2]) * p.c1[3];
  const s2 = (p.c2[0] * x + p.c2[1] * y - p.c2[2]) * p.c2[3];
  return s1 >= 0 && s2 >= 0;
}

/** Particle shapes the spark shader knows. */
export const SHAPE = Object.freeze({ dot: 0, streak: 1, shard: 2, ring: 3, bubble: 4, band: 5, star: 6 });

/**
 * The debris a material sheds when cut: { count, speed (m/s), life (s), size (m), gravity (m/s2), drag (1/s),
 * shape, up (m/s added upward), ring (true: one ring along the cut), flicker (s of the pieces' flicker, neon) }.
 * amount is the option's spark amount, motion the dome's motion scale; an on-beat cut sheds more and brighter.
 */
export function burstOf(brk, onBeat = false, amount = 1, motion = 1) {
  const beat = onBeat ? 1.7 : 1;
  const n = (base) => Math.max(0, Math.round(base * amount * beat * (0.5 + 0.5 * motion)));
  switch (brk) {
    case 'shards': return { count: n(22), speed: 0.55, life: 0.9, size: 0.012, gravity: 2.2, drag: 1.2, shape: SHAPE.shard, up: 0.1, ring: false, flicker: 0 };
    case 'sparks': return { count: n(30), speed: 0.8, life: 0.75, size: 0.006, gravity: -0.4, drag: 2.0, shape: SHAPE.streak, up: 0.35, ring: false, flicker: 0 };
    case 'drips': return { count: n(14), speed: 0.18, life: 1.2, size: 0.011, gravity: 1.8, drag: 0.6, shape: SHAPE.dot, up: 0, ring: false, flicker: 0 };
    case 'ring': return { count: n(12), speed: 0.4, life: 0.8, size: 0.006, gravity: 0, drag: 1.6, shape: SHAPE.star, up: 0, ring: true, flicker: 0 };
    case 'flicker': return { count: n(16), speed: 0.3, life: 0.7, size: 0.008, gravity: 0, drag: 2.2, shape: SHAPE.dot, up: 0.05, ring: false, flicker: 0.5 };
    case 'scan': return { count: n(18), speed: 0.35, life: 0.85, size: 0.014, gravity: -0.1, drag: 1.4, shape: SHAPE.band, up: 0.05, ring: false, flicker: 0 };
    case 'bubbles': return { count: n(16), speed: 0.25, life: 1.3, size: 0.013, gravity: -0.5, drag: 0.9, shape: SHAPE.bubble, up: 0.12, ring: false, flicker: 0 };
    case 'plain': default: return { count: n(10), speed: 0.3, life: 0.6, size: 0.007, gravity: 0.6, drag: 1.5, shape: SHAPE.dot, up: 0.05, ring: false, flicker: 0 };
  }
}

/** How the atmosphere of a word sheds motes from its letters while it flies (per second at full voice). */
export function atmosphereOf(kind) {
  switch (kind) {
    case 'ember': return { rate: 26, speed: 0.12, life: 0.9, size: 0.004, gravity: -0.25, shape: SHAPE.streak };
    case 'glass': return { rate: 12, speed: 0.05, life: 1.2, size: 0.004, gravity: 0.05, shape: SHAPE.star };
    case 'gel': return { rate: 9, speed: 0.03, life: 1.3, size: 0.007, gravity: 0.5, shape: SHAPE.dot };
    case 'neon': return { rate: 14, speed: 0.06, life: 0.8, size: 0.004, gravity: 0, shape: SHAPE.dot };
    case 'chrome': return { rate: 10, speed: 0.04, life: 1.0, size: 0.004, gravity: 0, shape: SHAPE.star };
    case 'hologram': return { rate: 14, speed: 0.06, life: 1.0, size: 0.006, gravity: -0.05, shape: SHAPE.band };
    case 'plastic': return { rate: 12, speed: 0.06, life: 1.5, size: 0.008, gravity: -0.18, shape: SHAPE.bubble };
    default: return { rate: 8, speed: 0.05, life: 1.0, size: 0.004, gravity: 0, shape: SHAPE.dot };
  }
}
