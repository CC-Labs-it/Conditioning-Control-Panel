/* ============================================================================
 * dome/shell/fog.js - the steam (lane A, wave 3; option `fog`, family `fog`).
 *
 * The owner, after wave 2: "we should have a fuzzy/ethereal feel, like some
 * pink 3d fog around the edges, blurring them, between images and expecially
 * on the one we are focussing on". He turned down three flat looks (haze,
 * veils, deep): "the pink fog you are making is 2d, i meant a real fog,
 * particles, like the steam eff we got in the CCP - also the edges are still
 * there of the cutout for the image, we should have fuzzy edges".
 *
 * So this is CCP's own Steam (CCP.Core/Super/SteamField.cs and
 * Services/Super/Draw/SteamDraw.cs in the desktop app) carried into the
 * headset as a VOLUME: many small soft pink puffs spread through depth, behind
 * the tiles, between them and in front of them, and gathered round the watched
 * tile most of all, so the head's own movement gives parallax and the eye
 * reads a cloud with depth instead of a painted sheet. What is carried over:
 *
 *   - the billow: Steam's five standing swirls (its Modes table, their speeds,
 *     periods and phases), a stream function whose strengths swell and fade out
 *     of step over tens of seconds. Here it runs on the dome's band in (az,
 *     sin el), so it never squeezes the fog, never blows it out of the band, and
 *     neighbouring puffs roll together the way Steam's cells do (billow());
 *   - the cloud: each puff is shaded with SteamDraw's three noise layers (big
 *     slow banks bending two finer layers that slide the other ways, each at its
 *     own slant), and thin fog breaks into wisps more than thick fog does;
 *   - the creep: the fog comes in toward its level rather than switching on
 *     (puffs fade in by rank as the amount's level eases, and round a newly
 *     watched tile the outer puffs come first and the fog creeps inward);
 *   - the momentum: the puffs that wrap the watched tile follow it with Steam's
 *     MomentumTime (1.8 s), so when the gaze moves on, the fog is seen to travel
 *     and settle, not to jump;
 *   - the colour: Steam wears the pink filter's colour (FogLooks' pink #FF5FA8)
 *     and is never opaque.
 *
 * The amount (`light`, `medium`, `thick`, `off`; default medium) sets how many
 * puffs, how thick they are, and how far the tile edges dissolve into them (the
 * steam edge in tileMaterial.js). Three instanced draws ordered by depth (the
 * puffs behind the tiles, those among and in front of them, and those wrapping
 * the watched tile), so pictures cover the steam behind them and no depth
 * buffer ever cuts a puff along a line (createFog).
 * A puff stands down by 1 - 0.6 * dome.dim except near the watched tile, fades
 * as it nears the eye so nothing pops through the near plane, and a puff with
 * nothing to show is collapsed in the vertex shader so it costs no fill.
 * ==========================================================================*/

export const FOG_CHOICES = Object.freeze(['light', 'medium', 'thick', 'off']);
export const FOG_DEFAULT = 'medium';

/** What each amount sets: count (share of puffs), alpha (their thickness), rim (the fog round the watched tile),
 *  edge (how far the tile edges dissolve, tileMaterial steamEdge), overlap (resting tiles drawn bigger so
 *  neighbours meet in fog), sky (the shell's pink lift behind everything). */
export const FOG_AMOUNTS = Object.freeze({
  off: Object.freeze({ count: 0, alpha: 0, rim: 0, edge: 0, overlap: 0, sky: 0 }),
  light: Object.freeze({ count: 0.45, alpha: 0.7, rim: 0.7, edge: 0.7, overlap: 0.35, sky: 0.25 }),
  medium: Object.freeze({ count: 0.72, alpha: 0.85, rim: 0.88, edge: 0.88, overlap: 0.65, sky: 0.4 }),
  thick: Object.freeze({ count: 1, alpha: 1, rim: 1, edge: 1, overlap: 1, sky: 0.55 }),
});
export const amountOf = (v) => FOG_AMOUNTS[v] || FOG_AMOUNTS[FOG_DEFAULT];
export const LEVEL_KEYS = Object.freeze(['count', 'alpha', 'rim', 'edge', 'overlap', 'sky']);

const DEG = Math.PI / 180;

export const STEAM = Object.freeze({
  back: 300, front: 420, rim: 110,                 // puffs: behind the tiles, among and in front of them, round the watched tile
  elLo: -10 * DEG, elHi: 76 * DEG,                 // the band the tiles stand in, with a margin
  rBack: [6.5, 6.95], rFront: [4.4, 6.3],          // metres from the dome centre (tiles 5.5 to 6.8, the shell at 7)
  sizeBack: [0.95, 1.35], sizeFront: [0.4, 0.72], sizeRim: [0.3, 0.52],   // metres across
  alphaBack: 0.2, alphaFront: 0.17, alphaRim: 0.3,
  nearGain: 0.9,                                   // puffs near the watched tile thicken by up to this share
  rimK: [0.75, 1.15],                              // where round the watched tile: share of its half-spans (over its fade band;
                                                   // polish round 2026-12-10: pushed out from 0.55..1.05 with the steam edge)
  rimWander: 0.1,                                  // and how far that share wanders, slowly, puff by puff
  rimDepth: [-0.45, -0.05],                        // metres in front of the watched tile (never behind it, see createFog)
  momentumS: 1.8,                                  // SteamField.MomentumTime: pushed fog keeps going this long
  inS: 2.4, outS: 1.6,                             // the creep in and the clearing out of an amount (time constants)
  nearSigmaDeg: 34,                                // how far round the watched tile the steam gathers
  dimK: 0.35,                                      // the steam stays to blend the dimmed tiles, it never goes dark with them
  eyeIn: 0.6, eyeFull: 1.8,                        // a puff is gone at eyeIn metres from the eye, whole from eyeFull
  degPerCell: 0.55,                                // a Steam cell's speed (cells a second) as degrees a second here
});

/** SteamField's billow: (m, n) = half waves across and down, speed in cells a second, period in s, phase. */
export const MODES = Object.freeze([
  [2, 1, 1.3, 47, 0.6], [3, 2, 1.5, 31, 2.1], [1, 2, 1.0, 59, 4.0], [5, 3, 1.4, 23, 5.2], [4, 2, 1.2, 37, 1.3],
]);
const Y_LO = Math.sin(STEAM.elLo), Y_HI = Math.sin(STEAM.elHi), Y_SPAN = Y_HI - Y_LO;
// Steam's m half waves span a monitor; a monitor is about a quarter of the way round, so 2m full waves round here
const MODE_K = MODES.map(([m, n, speed]) => {
  const M = 2 * m, N = n * Math.PI / Y_SPAN;
  const v = speed * STEAM.degPerCell * DEG;          // the mode's steepest speed in radians a second
  return { M, N, amp: v / Math.max(M, N) };
});

/**
 * The billow's velocity at (az, el) at time t, in (az, sin el) per second, into out = { daz, dy }. A stream
 * function psi = sum A_k(t) sin(M az + phase) sin(N (sin el - Ylo)): divergence-free in (az, sin el), which is
 * the sphere's own area measure, so the puffs never bunch or thin out, and dy is zero on the band's edges, so
 * none leaves it. Pure.
 */
export function billow(az, el, t, out = { daz: 0, dy: 0 }) {
  const y = Math.sin(el) - Y_LO;
  let daz = 0, dy = 0;
  for (let k = 0; k < MODES.length; k++) {
    const [, , , period, phase] = MODES[k];
    const { M, N, amp } = MODE_K[k];
    const A = amp * Math.sin((t * 2 * Math.PI) / period + phase);
    const ca = Math.cos(M * az + phase * 1.7), sa = Math.sin(M * az + phase * 1.7);
    const sy = Math.sin(N * y), cy = Math.cos(N * y);
    daz += A * sa * N * cy;      // d psi / d y
    dy -= A * M * ca * sy;       // - d psi / d az
  }
  out.daz = daz; out.dy = dy;
  return out;
}

/** How much the steam gathers at a place `angle` radians from the watched tile, with the tile's hold 0..1. Pure. */
export function fogNear(angle, hold) {
  const h = hold > 0 ? (hold > 1 ? 1 : hold) : 0;
  if (!h) return 0;
  const s = STEAM.nearSigmaDeg * DEG;
  return h * Math.exp(-(angle / s) * (angle / s));
}

/** One frame of a level toward its target: the creep in with STEAM.inS, the clearing with STEAM.outS. Pure. */
export function stepLevel(cur, target, dt) {
  const tau = target > cur ? STEAM.inS : STEAM.outS;
  const next = cur + (target - cur) * (1 - Math.exp(-Math.max(0, dt || 0) / tau));
  return Math.abs(next - target) < 1e-4 ? target : next;
}

/** Ease every level toward the amount's targets (into `levels`). Pure. */
export function stepLevels(levels, amount, dt) {
  const target = amountOf(amount);
  for (const k of LEVEL_KEYS) levels[k] = stepLevel(levels[k] || 0, target[k], dt);
  return levels;
}

const sstep = (a, b, x) => { const t = Math.max(0, Math.min(1, (x - a) / (b - a))); return t * t * (3 - 2 * t); };

/** A puff of rank 0..1 at the count level 0..1: the low ranks come first and each fades in softly (the creep). */
export const puffWeight = (rank, count) => sstep(rank, rank + 0.2, count * 1.2);
/** How many of n puffs (sorted by rank) can show at the count level: the rest are not drawn at all. */
export const puffsDrawn = (n, count) => Math.min(n, Math.ceil(n * Math.max(0, Math.min(1, count * 1.2))));
/** A puff nears the eye: gone at STEAM.eyeIn metres, whole from STEAM.eyeFull. */
export const eyeFade = (d) => sstep(STEAM.eyeIn, STEAM.eyeFull, d);
/** A puff round the watched tile, kn = 0 innermost .. 1 outermost: the outer ones come first as the hold grows. */
export const rimCreep = (kn, hold) => sstep((1 - kn) * 0.6, (1 - kn) * 0.6 + 0.4, hold);

/** One step of a critically damped follow with SteamField's momentum time: x and v move toward target. Pure.
 *  Returns the new [x, v] in out. */
export function follow(x, v, target, dt, tau = STEAM.momentumS, out = [0, 0]) {
  const w = 2 / tau, e = Math.exp(-w * dt), d = x - target, k = (v + w * d) * dt;
  out[0] = target + (d + k) * e;
  out[1] = (v - w * k) * e;
  return out;
}

/** A small seeded random source (mulberry32), so every run lays the same puffs. */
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
 * Where the puffs start (pure): { back: [...], front: [...], rim: [...] }. An ambient puff is { az, y, r, size,
 * rank, seed } with y = sin el spread evenly over the band's area; a rim puff is { th, k, kn, depth, size, rank,
 * seed }. Ranks rise with the index, so the first puffs are the ones a low amount shows.
 */
export function puffHomes(seed = 0x5eed) {
  const rnd = seeded(seed);
  const lerp = ([a, b], u) => a + (b - a) * u;
  const ambient = (n, rr, ss) => Array.from({ length: n }, (_, i) => ({
    az: rnd() * 2 * Math.PI, y: Y_LO + rnd() * Y_SPAN, r: lerp(rr, rnd()), size: lerp(ss, rnd()), rank: i / n, seed: rnd() * 100,
  }));
  const back = ambient(STEAM.back, STEAM.rBack, STEAM.sizeBack);
  const front = ambient(STEAM.front, STEAM.rFront, STEAM.sizeFront);
  // round the watched tile: unevenly spaced (they gather in a few banks, never an even ring), at their own shares
  // of the half-spans, and some nearer than others
  const rim = Array.from({ length: STEAM.rim }, (_, i) => {
    const kn = rnd(), u = i / STEAM.rim;
    return { th: u * 2 * Math.PI + 0.55 * Math.sin(3 * u * 2 * Math.PI + 1.3) + rnd() * 0.5, k: lerp(STEAM.rimK, kn), kn,
      depth: lerp(STEAM.rimDepth, rnd()), size: lerp(STEAM.sizeRim, rnd()), rank: u, seed: rnd() * 100,
      spin: (rnd() - 0.5) * 0.05 };
  });
  return { back, front, rim };
}

const NOISE = /* glsl */`
float hash(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
float vnoise(vec2 p) {
  vec2 i = floor(p), f = fract(p);
  vec2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
  return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), u.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), u.x), u.y);
}`;

const VERT = /* glsl */`
attribute vec4 spot;     // x, y, z in the world group (moved on the CPU), seed
attribute vec4 info;     // kind (0 behind, 1 among and in front, 2 round the watched tile), size (m), rank, kn (rim)
uniform float uClock, uCount, uAlpha, uRim, uHold, uDim;
uniform vec3 uCentre, uWatchDir;
varying vec2 vSheet;
varying float vSeed, vAlpha, vKind;
const float SIGMA = ${(STEAM.nearSigmaDeg * DEG).toFixed(4)};
void main() {
  vSeed = spot.w; vKind = info.x;
  vec3 p = spot.xyz;
  vec3 d = normalize(p - uCentre);
  float a;
  if (info.x > 1.5) {
    // round the watched tile: the outer puffs come first and the fog creeps inward as the tile comes forward
    float c = clamp((uHold - (1.0 - info.w) * 0.6) / 0.4, 0.0, 1.0);
    a = uRim * ${STEAM.alphaRim.toFixed(3)} * c * c * (3.0 - 2.0 * c);
  } else {
    float w = clamp((uCount * 1.2 - info.z) / 0.2, 0.0, 1.0);
    w = w * w * (3.0 - 2.0 * w);
    float ang = acos(clamp(dot(d, uWatchDir), -1.0, 1.0));
    float near = uHold * exp(-(ang / SIGMA) * (ang / SIGMA));
    float base = info.x < 0.5 ? ${STEAM.alphaBack.toFixed(3)} : ${STEAM.alphaFront.toFixed(3)};
    a = uAlpha * base * w * (1.0 - ${STEAM.dimK.toFixed(3)} * uDim * (1.0 - near)) * (1.0 + ${STEAM.nearGain.toFixed(3)} * near);
  }
  if (a < 0.003) { gl_Position = vec4(0.0, 0.0, 2.0, 1.0); vSheet = vec2(0.0); vAlpha = 0.0; return; }
  // each puff's own slow life: it bobs in and out along its ray and breathes
  float t = uClock;
  p += d * 0.12 * sin(t * 0.05 + spot.w * 1.7);
  float size = info.y * (1.0 + 0.12 * sin(t * 0.07 + spot.w * 3.1));
  vec4 eye = modelViewMatrix * vec4(p, 1.0);
  vAlpha = a * smoothstep(${STEAM.eyeIn.toFixed(3)}, ${STEAM.eyeFull.toFixed(3)}, -eye.z);
  vSheet = uv * 2.0 - 1.0;
  eye.xy += position.xy * size;
  gl_Position = projectionMatrix * eye;
}`;

// SteamDraw's cloud on each puff: big slow banks bend a middle and a fine layer that slide the other ways, each
// read at its own slant, and thin fog breaks into wisps more than thick fog does
const FRAG = /* glsl */`
uniform float uClock;
uniform vec3 uTintA, uTintB, uTintDeep;
varying vec2 vSheet;
varying float vSeed, vAlpha, vKind;
${NOISE}
void main() {
  float r2 = dot(vSheet, vSheet);
  if (r2 > 1.0 || vAlpha < 0.002) discard;
  float t = uClock;
  float ang = vSeed * 2.4 + t * 0.012 * (fract(vSeed) > 0.5 ? 1.0 : -1.0);
  vec2 q = mat2(cos(ang), -sin(ang), sin(ang), cos(ang)) * vSheet * 1.7 + vec2(vSeed * 3.1, vSeed * 1.3);
  float bank = vnoise(vec2(q.x * 0.914 + q.y * 0.407, q.y * 0.914 - q.x * 0.407) * 0.8 + vec2(t * 0.036, -t * 0.022));
  float bend = (bank - 0.5) * 1.2;
  float mid = vnoise(vec2(q.x * 0.788 - q.y * 0.616 + bend, q.y * 0.788 + q.x * 0.616 - bend * 0.6) * 1.9 + vec2(-t * 0.11, t * 0.06));
  float fine = vnoise(vec2(q.x * 0.530 + q.y * 0.848 - bend * 0.5, q.y * 0.530 - q.x * 0.848 + bend) * 3.9 + vec2(t * 0.18, -t * 0.1));
  float cloud = 0.56 + 0.26 * bank + 0.36 * mid + 0.17 * fine;
  float fall = exp(-r2 * 2.6) * (1.0 - smoothstep(0.55, 1.0, r2));
  cloud += (mid - 0.5) * 0.9 * (1.0 - fall);
  float a = vAlpha * fall * max(0.0, cloud);
  // pinker and paler where the cloud gathers, a touch lighter on top (the one lamp is up and to the left);
  // the puffs behind the tiles are deeper, so the depth reads in the colour too
  vec3 base = vKind < 0.5 ? uTintDeep : uTintA;
  vec3 col = mix(base, uTintB, clamp((cloud - 0.75) * 0.9 + vSheet.y * 0.1 - vSheet.x * 0.05, 0.0, 0.6));
  gl_FragColor = vec4(col, a);
  #include <colorspace_fragment>
}`;

/**
 * createFog({ THREE, parent, tiles, centreY, colors }) -> { meshes, frame(dt, levels, dim, time), rebind(tiles),
 * counts(), dispose() }. colors: { a: the steam's body, b: its pale cores, deep: the puffs behind the tiles }, each
 * a colour string or (wave 5) a THREE.Color the shell eases to the preset's palette, used by reference.
 * levels: the eased amount levels (shell/index.js). Nothing allocates per frame.
 */
export function createFog({ THREE, parent, tiles, centreY, colors }) {
  const homes = puffHomes();
  const tint = (c) => (c && c.isColor ? c : new THREE.Color(c));
  const U = {
    uClock: { value: 0 }, uCount: { value: 0 }, uAlpha: { value: 0 }, uRim: { value: 0 }, uHold: { value: 0 }, uDim: { value: 0 },
    uCentre: { value: new THREE.Vector3(0, centreY, 0) }, uWatchDir: { value: new THREE.Vector3(0, 0, -1) },
    uTintA: { value: tint(colors.a) }, uTintB: { value: tint(colors.b) }, uTintDeep: { value: tint(colors.deep) },
  };
  const quad = new THREE.PlaneGeometry(1, 1);
  function layer(name, n, order, depthTest = true) {
    const geo = new THREE.InstancedBufferGeometry().copy(quad);
    const spot = new THREE.InstancedBufferAttribute(new Float32Array(n * 4), 4);
    const info = new THREE.InstancedBufferAttribute(new Float32Array(n * 4), 4);
    spot.setUsage(THREE.DynamicDrawUsage);
    geo.setAttribute('spot', spot);
    geo.setAttribute('info', info);
    geo.instanceCount = 0;
    const mat = new THREE.ShaderMaterial({ vertexShader: VERT, fragmentShader: FRAG, uniforms: U,
      transparent: true, depthWrite: false, depthTest, side: THREE.FrontSide });
    mat.toneMapped = false;
    const mesh = new THREE.Mesh(geo, mat);
    mesh.name = name;
    mesh.frustumCulled = false;   // placed on the CPU and in the shader
    mesh.renderOrder = order;
    mesh.visible = false;
    parent.add(mesh);
    return { geo, spot, info, mat, mesh, n };
  }
  // Three draws, by depth. Behind the tiles: before them (tiles go from -100), so a picture covers the steam
  // behind it. Among and in front of the resting tiles: after them but before the watched tile (-40), so the
  // watched picture lies over that steam with its own soft alpha; were they drawn after it, its depth copy would
  // cut the steam behind it along a line. Round the watched tile: after it, all in front of it, with no depth
  // test, so nothing can cut them either.
  const back = layer('dome-fog-back', homes.back.length, -110);
  const front = layer('dome-fog', homes.front.length, -45);
  const rimL = layer('dome-fog-rim', homes.rim.length, -20, false);
  quad.dispose();

  // the ambient puffs move with the billow; their (az, sin el) and their ray length live here
  const amb = [...homes.back.map((h, i) => ({ ...h, layer: back, idx: i })), ...homes.front.map((h, i) => ({ ...h, layer: front, idx: i }))];
  homes.back.forEach((h, i) => { back.info.setXYZW(i, 0, h.size, h.rank, 0); });
  homes.front.forEach((h, i) => { front.info.setXYZW(i, 1, h.size, h.rank, 0); });
  const R0 = homes.rim.length;
  homes.rim.forEach((h, i) => { rimL.info.setXYZW(i, 2, h.size, h.rank, h.kn); });
  for (const a of amb) place(a);
  for (const L of [back, front, rimL]) { L.info.needsUpdate = true; L.spot.needsUpdate = true; }

  // the puffs round the watched tile follow it with momentum (xyz and velocity per puff)
  const rimPos = new Float32Array(R0 * 3), rimVel = new Float32Array(R0 * 3);
  let rimSet = false;
  const fol = [0, 0];
  const vel = { daz: 0, dy: 0 };
  let set = tiles, phase = 0, clock = 0;

  function place(a) {
    const c = Math.sqrt(Math.max(0, 1 - a.y * a.y));
    a.layer.spot.setXYZW(a.idx, -Math.sin(a.az) * c * a.r, centreY + a.y * a.r, -Math.cos(a.az) * c * a.r, a.seed);
  }

  function rimTargets(w, time) {
    for (let i = 0; i < R0; i++) {
      const h = homes.rim[i];
      const th = h.th + time * h.spin;
      const k = h.k + STEAM.rimWander * Math.sin(time * 0.06 + h.seed);
      const ks = k * (w.scale || 1) * 0.5;
      const az = w.az - Math.cos(th) * ks * w.w;
      const el = w.el + Math.sin(th) * ks * w.h;
      const c = Math.cos(el), r = w.r + h.depth;
      const tx = -Math.sin(az) * c * r, ty = centreY + Math.sin(el) * r, tz = -Math.cos(az) * c * r;
      const o = i * 3;
      if (!rimSet) { rimPos[o] = tx; rimPos[o + 1] = ty; rimPos[o + 2] = tz; continue; }
      follow(rimPos[o], rimVel[o], tx, rimDt, STEAM.momentumS, fol); rimPos[o] = fol[0]; rimVel[o] = fol[1];
      follow(rimPos[o + 1], rimVel[o + 1], ty, rimDt, STEAM.momentumS, fol); rimPos[o + 1] = fol[0]; rimVel[o + 1] = fol[1];
      follow(rimPos[o + 2], rimVel[o + 2], tz, rimDt, STEAM.momentumS, fol); rimPos[o + 2] = fol[0]; rimVel[o + 2] = fol[1];
    }
    rimSet = true;
    for (let i = 0; i < R0; i++) rimL.spot.setXYZW(i, rimPos[i * 3], rimPos[i * 3 + 1], rimPos[i * 3 + 2], homes.rim[i].seed);
  }
  let rimDt = 0;

  return {
    meshes: [back.mesh, front.mesh, rimL.mesh],
    get mesh() { return front.mesh; },
    rebind(tileSet) { set = tileSet; },
    /** levels: { count, alpha, rim } eased by shell/index.js; dim = dome.dim. */
    frame(dt, levels, dim, time) {
      clock = time;
      U.uClock.value = time % 4096;
      U.uCount.value = levels.count;
      U.uAlpha.value = levels.alpha;
      U.uRim.value = levels.rim;
      U.uDim.value = dim;
      const on = levels.alpha > 0.01;
      back.geo.instanceCount = on ? puffsDrawn(back.n, levels.count) : 0;
      front.geo.instanceCount = on ? puffsDrawn(front.n, levels.count) : 0;
      const w = set && set.watched;
      const hold = w && w.tile >= 0 ? w.hold : 0;
      // the fog round the watched tile is drawn while a tile is watched (or easing back) and the amount is on
      rimL.geo.instanceCount = on && levels.rim > 0.01 && hold > 0.003 ? R0 : 0;
      for (const L of [back, front, rimL]) L.mesh.visible = L.geo.instanceCount > 0;
      if (!on) return;
      // the billow, a third of the puffs each frame (the fog moves well under a centimetre a frame)
      phase = (phase + 1) % 3;
      const step = Math.min(0.1, dt) * 3;
      for (let i = phase; i < amb.length; i += 3) {
        const a = amb[i];
        if (a.layer.geo.instanceCount <= a.idx) continue;
        billow(a.az, Math.asin(a.y), time, vel);
        a.az = (a.az + vel.daz * step) % (2 * Math.PI);
        a.y = Math.max(Y_LO, Math.min(Y_HI, a.y + vel.dy * step));
        place(a);
      }
      back.spot.needsUpdate = true;
      front.spot.needsUpdate = true;
      // round the watched tile
      U.uHold.value = hold;
      if (w && w.tile >= 0) {
        const c = Math.cos(w.el);
        U.uWatchDir.value.set(-Math.sin(w.az) * c, Math.sin(w.el), -Math.cos(w.az) * c);
        rimDt = Math.min(0.1, dt);
        rimTargets(w, time);
        rimL.spot.needsUpdate = true;
      }
    },
    /** Puffs drawn and what they cost: triangles per eye and draw calls. */
    counts() {
      const n = (L) => (L.mesh.visible ? L.geo.instanceCount : 0);
      const b = n(back), f = n(front), r = n(rimL);
      return { puffs: b + f + r, back: b, front: f, rim: r, max: back.n + front.n + rimL.n, trianglesPerEye: 2 * (b + f + r),
        calls: (b ? 1 : 0) + (f ? 1 : 0) + (r ? 1 : 0), clock };
    },
    dispose() {
      for (const L of [back, front, rimL]) { parent.remove(L.mesh); L.geo.dispose(); L.mat.dispose(); }
    },
  };
}
