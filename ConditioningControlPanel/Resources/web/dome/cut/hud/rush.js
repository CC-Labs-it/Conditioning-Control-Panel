/* ============================================================================
 * dome/cut/hud/rush.js - the streak mode's look (lane HUD, round 3): the rush
 * of speed Racing Thoughts gives on acceleration, drawn IN THE ROOM, in three
 * draws.
 *
 * Studied first, read from origin/main without a checkout and ported by hand
 * (this page cannot import that tree): glassroad/render/speedlines.js (each
 * element born far ahead outside the centre, streaming toward the eye so it
 * only ever moves outward in view, a bright head and a thin tail, glitter and
 * soft orbs in the same draw, a density that switches elements on by seed so
 * none ever flickers), render/boostRim.js and boostRimMath.js (soft rainbow
 * streaks skewed toward the course palette coming in from the edges over a
 * faint wash, the centre never touched, dashes flowing inward under 3 Hz a
 * pixel, a critically damped rise and fall) and render/boostArches.js (the
 * drive-through arches of a boost run).
 *
 *   LINES  streaks and motes of light born round the video (the vanishing
 *          point, AXIS) and streaming past the seated player, faster and
 *          longer as the mode deepens, and surging a little on every kick.
 *   RIM    a band of light round the view (in the field, never head-locked):
 *          the boost rim's palette-skewed streaks flowing inward over a faint
 *          wash, from RIM.theta[0] degrees off the axis outward; the middle of
 *          the view is never touched.
 *   RINGS  on each bar (soft) or each beat (strong), a thin ring of light is
 *          born round the video and comes toward the player, widening, and
 *          fades before it reaches arm's length: the boost arches, in time.
 *
 * Comfort (the brief and the dome's rules): the camera, the rig and the field
 * of view are never touched; everything is drawn in the field group, so it
 * stays with the body and the room, not with the head. Nothing flashes: every
 * level rises over the settle in streak.js (at least 0.9 s) and the flow of the
 * rim stays under 3 Hz a pixel. Motion low leaves only a calm glow: no lines,
 * no rings, no flow, the rim's wash alone at half. Option `rush`: soft
 * (default: sparser, slower, fainter), strong, off.
 * ==========================================================================*/

export const RUSH_CHOICES = Object.freeze(['soft', 'strong', 'off']);
export const RUSH_DEFAULT = 'soft';
/** Per choice: how much of the look (alpha), how many lines (density), how fast (speed), rings on every beat. */
export const RUSH_LOOKS = Object.freeze({
  soft: Object.freeze({ alpha: 0.6, density: 0.6, speed: 0.7, everyBeat: false }),
  strong: Object.freeze({ alpha: 1, density: 1, speed: 1, everyBeat: true }),
  off: Object.freeze({ alpha: 0, density: 0, speed: 0, everyBeat: false }),
});

/** The vanishing point: straight ahead, a little up, at the video's lower middle. */
export const AXIS = Object.freeze({ azDeg: 0, elDeg: 8 });

export const LINES = Object.freeze({
  streaks: 84, motes: 20,
  far: 5.3, near: 0.6,                 // metres along the axis: born at the video, gone before arm's length
  radius: Object.freeze([1.0, 2.7]),   // metres off the axis (born outside the video's middle)
  bottomGapDeg: 34,                    // no line in this wedge straight down (the floor and the UI)
  lenM: Object.freeze([0.5, 1.5]), widthM: Object.freeze([0.008, 0.022]), taper: 0.7,
  moteM: Object.freeze([0.02, 0.05]),
  speed: Object.freeze([3, 12]),       // metres a second at the opening level and at level 1
  kickSurge: 0.9,                      // the flow surges this much on a kick
  lenGrow: 1.6,                        // and the streaks lengthen with the level
  alpha: 0.75,
});

export const RIM = Object.freeze({
  radius: 1.6, theta: Object.freeze([22, 82]), fadeDeg: 14, segPhi: 72, segTheta: 10,
  maxAlpha: 0.5, washAlpha: 0.14,     // Racing Thoughts' own numbers
  cells: Object.freeze([46, 73]), dashFreq: Object.freeze([1.6, 2.3]), dashFreqVar: Object.freeze([0.75, 1.25]),
  flowUps: 0.85, hueStops: 6, hueSpread: 1, paletteSkew: 0.62, satMin: 0.72, lightMix: 0.45, lightMin: 0.5, lightMax: 0.8,
});

export const RINGS = Object.freeze({
  count: 6, seg: 72, radius: 1.45, widthM: 0.035,
  far: 5.1, fadeFrom: 2.7, fadeTo: 1.9, alpha: 0.42, riseS: 0.25,
});

/** The highest temporal rate (Hz) of the rim's flow on one pixel: under 3 (no flicker). Pure. */
export function rimFlowHz(R = RIM) { return Math.max(...R.dashFreq) * R.dashFreqVar[1] * R.flowUps; }

// ---- colour: Racing Thoughts' rainbow skewed toward the palette (boostRimMath.js rimHues, ported) ----
const hex6 = (h) => (/^#?[a-f\d]{6}$/i.test(h || '') ? h.replace('#', '') : null);
export function hexToHsl(hex) {
  const m = hex6(hex);
  if (!m) return [0, 0, 1];
  const r = parseInt(m.slice(0, 2), 16) / 255, g = parseInt(m.slice(2, 4), 16) / 255, b = parseInt(m.slice(4, 6), 16) / 255;
  const max = Math.max(r, g, b), min = Math.min(r, g, b), l = (max + min) / 2, d = max - min;
  if (d < 1e-6) return [0, 0, l];
  const s = d / (1 - Math.abs(2 * l - 1));
  const h = max === r ? ((g - b) / d + (g < b ? 6 : 0)) / 6 : max === g ? ((b - r) / d + 2) / 6 : ((r - g) / d + 4) / 6;
  return [h, s, l];
}
function hslToRgb(h, s, l, out, o) {
  const k = (n) => (n + h * 12) % 12, a = s * Math.min(l, 1 - l);
  for (let i = 0; i < 3; i++) { const n = [0, 8, 4][i], kk = k(n); out[o + i] = l - a * Math.max(-1, Math.min(kk - 3, 9 - kk, 1)); }
}
function hueDelta(a, b) { let d = ((b - a) % 1 + 1.5) % 1 - 0.5; if (d === -0.5) d = 0.5; return d; }
const clamp = (v, a, b) => (v < a ? a : v > b ? b : v);
/** The rim's hue stops (sRGB 0..1, stops * 3) for a palette's accent and second colour. Pure. */
export function rimHues(primaryHex, accentHex, out = new Float32Array(RIM.hueStops * 3), R = RIM) {
  const P = hexToHsl(primaryHex), A = hexToHsl(accentHex || primaryHex), n = R.hueStops;
  for (let i = 0; i < n; i++) {
    const anchor = i % 2 ? A : P;
    const rainbow = P[0] + (i / n) * R.hueSpread;
    const h = ((rainbow + hueDelta(rainbow, anchor[0]) * R.paletteSkew) % 1 + 1) % 1;
    const s = Math.max(R.satMin, anchor[1]);
    const l = clamp(0.6 + (anchor[2] - 0.6) * R.lightMix, R.lightMin, R.lightMax);
    hslToRgb(h, s, l, out, i * 3);
  }
  return out;
}

/** A line's place round the axis from three seeds: { phi, r }, never in the bottom wedge. Pure. */
export function lineBirth(u1, u2, L = LINES) {
  const gap = L.bottomGapDeg * Math.PI / 180;
  // phi measured from straight down (-U), so the wedge round it is skipped
  const phi = -Math.PI / 2 + gap + u1 * (2 * Math.PI - 2 * gap);
  return { phi, r: L.radius[0] + (L.radius[1] - L.radius[0]) * Math.sqrt(u2) };
}

/** The flow speed in metres a second for a level, a look and the kick. Pure. */
export function flowSpeed(level, look, kick = 0, L = LINES) {
  if (!(level > 0) || !look) return 0;
  return (L.speed[0] + (L.speed[1] - L.speed[0]) * level) * look.speed * (1 + L.kickSurge * (kick || 0));
}

// ------------------------------------------------------------------ shaders --
const BASIS = /* glsl */`
uniform vec3 uF, uR, uU;`;

const LINES_VERT = /* glsl */`${BASIS}
attribute vec4 aSeed;   // phi, r, phase, show
attribute vec4 aKind;   // kind (0 streak, 1 mote), length, width, tint
attribute vec2 aCorner;
uniform float uDist, uLen, uDensity, uNear, uFar;
varying vec2 vC;
varying float vKind, vFade, vTint;
void main() {
  float travel = uFar - uNear;
  float t = fract(aSeed.z + uDist / travel);
  float s = uFar - t * travel;
  vec3 lat = aSeed.y * (cos(aSeed.x) * uR + sin(aSeed.x) * uU);
  float mote = step(0.5, aKind.x);
  float len = mix(${LINES.lenM[0].toFixed(3)}, ${LINES.lenM[1].toFixed(3)}, aKind.y) * uLen;
  vec4 vh = modelViewMatrix * vec4(uF * s + lat, 1.0);
  vec4 vt = modelViewMatrix * vec4(uF * (s + len) + lat, 1.0);
  vec4 P;
  if (mote < 0.5) {
    P = mix(vh, vt, aCorner.y);
    vec3 side = normalize(cross(vt.xyz - vh.xyz, P.xyz));
    float w = mix(${LINES.widthM[0].toFixed(3)}, ${LINES.widthM[1].toFixed(3)}, aKind.z) * (1.0 - aCorner.y * ${LINES.taper.toFixed(2)});
    P.xyz += side * aCorner.x * w;
  } else {
    float sz = mix(${LINES.moteM[0].toFixed(3)}, ${LINES.moteM[1].toFixed(3)}, aKind.z);
    P = vh + vec4(aCorner.x * sz, (aCorner.y * 2.0 - 1.0) * sz, 0.0, 0.0);
  }
  gl_Position = projectionMatrix * P;
  vC = aCorner; vKind = mote; vTint = aKind.w;
  vFade = step(aSeed.w, uDensity) * smoothstep(0.0, 0.14, t) * smoothstep(uNear, uNear + 1.3, s);
}`;

const LINES_FRAG = /* glsl */`
uniform float uAlpha, uKick;
uniform vec3 uColA, uColB, uPale;
varying vec2 vC;
varying float vKind, vFade, vTint;
void main() {
  float streak = smoothstep(0.0, 0.12, vC.y) * pow(1.0 - vC.y, 1.6) * (1.0 - abs(vC.x)) * 1.6;
  float r = length(vec2(vC.x, vC.y * 2.0 - 1.0));
  float mote = pow(1.0 - smoothstep(0.0, 1.0, r), 2.0) * 0.6;
  float a = mix(streak, mote, vKind) * vFade * uAlpha * (1.0 + 0.4 * uKick);
  if (a < 0.003) discard;
  vec3 c = mix(mix(uColA, uColB, vTint), uPale, 0.3 + 0.4 * (1.0 - abs(vC.x)) * (1.0 - vKind));
  gl_FragColor = vec4(c, clamp(a, 0.0, 1.0));
  #include <colorspace_fragment>
}`;

const RIM_VERT = /* glsl */`${BASIS}
attribute vec2 aPolar;   // phi 0..1, theta in degrees
uniform float uRadius;
varying vec2 vPolar;
void main() {
  float phi = aPolar.x * 6.28318530718, th = radians(aPolar.y);
  vec3 dir = cos(th) * uF + sin(th) * (cos(phi) * uR + sin(phi) * uU);
  vPolar = aPolar;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(dir * uRadius, 1.0);
}`;

const RIM_FRAG = /* glsl */`
uniform float uLevel, uFlow, uStreaks, uKick;
uniform vec3 uHue[${RIM.hueStops}];
varying vec2 vPolar;
float hash1(float x, float salt) { return fract(sin(x * 12.9898 + salt) * 43758.5453); }
vec3 ramp(float t) {
  float k = fract(t) * ${RIM.hueStops.toFixed(1)};
  vec3 c = uHue[0];
  for (int i = 1; i < ${RIM.hueStops}; i++) c = mix(c, uHue[i], clamp(k - float(i - 1), 0.0, 1.0));
  return mix(c, uHue[0], clamp(k - ${(RIM.hueStops - 1).toFixed(1)}, 0.0, 1.0));
}
vec4 layer(float ang01, float r, float cells, float freq0, float salt, float level) {
  float ac = ang01 * cells, cell = floor(ac), f = fract(ac);
  float h1 = hash1(cell, 3.1 + salt), h2 = hash1(cell, 41.3 + salt * 0.3), h3 = hash1(cell, 77.9 + salt * 0.5);
  float prof = 1.0 - smoothstep(0.0, mix(0.16, 0.42, h2), abs(f - 0.5));
  float freq = freq0 * (h1 * ${(RIM.dashFreqVar[1] - RIM.dashFreqVar[0]).toFixed(3)} + ${RIM.dashFreqVar[0].toFixed(3)});
  float q = fract((r + uFlow) * freq + h1 * 7.0);
  float dash = pow(q * (1.0 - q) * 4.0, 1.5);
  float thr = 0.92 - level * 0.82;
  float show = smoothstep(thr, thr + 0.08, h3);
  return vec4(ramp(ang01 + h3 * 0.12), prof * dash * show);
}
void main() {
  float th = vPolar.y;
  float mask = smoothstep(${RIM.theta[0].toFixed(1)}, ${(RIM.theta[0] + RIM.fadeDeg).toFixed(1)}, th)
             * (1.0 - smoothstep(${(RIM.theta[1] - RIM.fadeDeg).toFixed(1)}, ${RIM.theta[1].toFixed(1)}, th));
  float k = mask * uLevel;
  if (k < 0.002) discard;
  float r = th / ${RIM.theta[1].toFixed(1)};
  vec3 C = ramp(vPolar.x);
  float A = k * ${RIM.washAlpha.toFixed(3)} * (1.0 + 0.5 * uKick);
  if (uStreaks > 0.5) {
    vec4 s0 = layer(vPolar.x, r, ${RIM.cells[0].toFixed(1)}, ${RIM.dashFreq[0].toFixed(2)}, 0.0, uLevel);
    float a0 = clamp(s0.a * k * ${RIM.maxAlpha.toFixed(2)}, 0.0, 1.0);
    C = mix(C, s0.rgb, a0 / max(1e-4, A + a0 * (1.0 - A))); A = A + a0 * (1.0 - A);
    vec4 s1 = layer(vPolar.x, r, ${RIM.cells[1].toFixed(1)}, ${RIM.dashFreq[1].toFixed(2)}, 17.7, uLevel);
    float a1 = clamp(s1.a * k * ${(RIM.maxAlpha * 0.8).toFixed(2)}, 0.0, 1.0);
    C = mix(C, s1.rgb, a1 / max(1e-4, A + a1 * (1.0 - A))); A = A + a1 * (1.0 - A);
  }
  if (A < 0.003) discard;
  gl_FragColor = vec4(C, A);
  #include <colorspace_fragment>
}`;

const RINGS_VERT = /* glsl */`${BASIS}
attribute vec3 aRing;    // ring index, phi 0..1, across -1..1
uniform float uS[${RINGS.count}];
uniform float uA[${RINGS.count}];
uniform float uRadius, uWidth;
varying float vAcross, vA;
void main() {
  int i = int(aRing.x + 0.5);
  float s = uS[i];
  float phi = aRing.y * 6.28318530718;
  vec3 p = uF * s + (uRadius + aRing.z * uWidth * (0.6 + 0.4 * s / ${RINGS.far.toFixed(2)})) * (cos(phi) * uR + sin(phi) * uU);
  vAcross = aRing.z;
  vA = uA[i] * smoothstep(${RINGS.fadeTo.toFixed(2)}, ${RINGS.fadeFrom.toFixed(2)}, s);
  gl_Position = projectionMatrix * modelViewMatrix * vec4(p, 1.0);
}`;

const RINGS_FRAG = /* glsl */`
uniform vec3 uCol, uPale;
varying float vAcross, vA;
void main() {
  float b = 1.0 - vAcross * vAcross;
  float a = vA * b * b;
  if (a < 0.003) discard;
  gl_FragColor = vec4(mix(uCol, uPale, b * 0.6), a);
  #include <colorspace_fragment>
}`;

// ---------------------------------------------------------------- geometry --
function rand(seed) { let s = seed >>> 0; return () => { s = (s + 0x6d2b79f5) >>> 0; let t = s; t = Math.imul(t ^ (t >>> 15), t | 1); t ^= t + Math.imul(t ^ (t >>> 7), t | 61); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; }; }

/** The lines' static buffers: N quads, four corners each. Pure (seeded). */
export function buildLineBuffers(L = LINES, seed = 7) {
  const N = L.streaks + L.motes, R = rand(seed);
  const seedA = new Float32Array(N * 16), kindA = new Float32Array(N * 16), corner = new Float32Array(N * 8), idx = new Uint16Array(N * 6);
  for (let i = 0; i < N; i++) {
    const mote = i >= L.streaks;
    const b = lineBirth(R(), R(), L);
    // the show seed is the element's rank (shuffled a little), so density switches lines on in a fixed order
    const rank = mote ? (i - L.streaks + 0.5) / L.motes : (i + 0.5) / L.streaks;
    const a = [b.phi, b.r, R(), Math.min(0.999, rank * 0.9 + R() * 0.1)], k = [mote ? 1 : 0, R(), R(), R()];
    for (let c = 0; c < 4; c++) {
      const v = i * 4 + c;
      seedA.set(a, v * 4); kindA.set(k, v * 4);
      corner[v * 2] = c & 1 ? 1 : -1; corner[v * 2 + 1] = c >> 1;
    }
    const o = i * 4;
    idx.set([o, o + 1, o + 2, o + 2, o + 1, o + 3], i * 6);
  }
  return { N, seed: seedA, kind: kindA, corner, index: idx };
}

/** The rim's band: phi round the axis, theta from RIM.theta[0] to [1] degrees. Pure. */
export function buildRimBuffers(R = RIM) {
  const P = R.segPhi, T = R.segTheta;
  const polar = new Float32Array((P + 1) * (T + 1) * 2), idx = new Uint16Array(P * T * 6);
  let v = 0;
  for (let j = 0; j <= T; j++) for (let i = 0; i <= P; i++) { polar[v++] = i / P; polar[v++] = R.theta[0] + (R.theta[1] - R.theta[0]) * (j / T); }
  let n = 0;
  for (let j = 0; j < T; j++) for (let i = 0; i < P; i++) {
    const a = j * (P + 1) + i, b = a + 1, c = a + (P + 1), d = c + 1;
    idx[n++] = a; idx[n++] = c; idx[n++] = b; idx[n++] = b; idx[n++] = c; idx[n++] = d;
  }
  return { polar, index: idx, vertices: (P + 1) * (T + 1), triangles: P * T * 2 };
}

/** The rings: count strips of seg quads, two vertices across. Pure. */
export function buildRingBuffers(G = RINGS) {
  const per = (G.seg + 1) * 2, ring = new Float32Array(G.count * per * 3), idx = new Uint16Array(G.count * G.seg * 6);
  let v = 0, n = 0;
  for (let r = 0; r < G.count; r++) {
    const base = r * per;
    for (let i = 0; i <= G.seg; i++) for (let s = 0; s < 2; s++) { ring[v++] = r; ring[v++] = i / G.seg; ring[v++] = s ? 1 : -1; }
    for (let i = 0; i < G.seg; i++) {
      const a = base + i * 2, b = a + 1, c = a + 2, d = a + 3;
      idx[n++] = a; idx[n++] = c; idx[n++] = b; idx[n++] = b; idx[n++] = c; idx[n++] = d;
    }
  }
  return { ring, index: idx, triangles: G.count * G.seg * 2 };
}

/**
 * createRush({ THREE, field }) -> { frame(dt, v), beat(downbeat), setPalette(pal), setChoice(c), dispose(), stats() }
 * v (read, never kept): { level 0..1 (the settled level), kick 0..1, low 0..1 (the dome's eased low-motion share) }.
 */
export function createRush({ THREE, field, renderOrder = -20 }) {
  const DEG = Math.PI / 180;
  const e = AXIS.elDeg * DEG, a = AXIS.azDeg * DEG;
  const F = new THREE.Vector3(Math.cos(e) * Math.sin(a), Math.sin(e), -Math.cos(e) * Math.cos(a));
  const Rv = new THREE.Vector3(Math.cos(a), 0, Math.sin(a));
  const Uv = new THREE.Vector3().crossVectors(Rv, F).normalize();
  if (Uv.y < 0) Uv.negate();
  const basis = { uF: { value: F }, uR: { value: Rv }, uU: { value: Uv } };
  const additive = { transparent: true, depthWrite: false, depthTest: true, blending: THREE.AdditiveBlending, side: THREE.DoubleSide };

  // ---- lines (one draw)
  const lb = buildLineBuffers();
  const lg = new THREE.BufferGeometry();
  lg.setAttribute('position', new THREE.BufferAttribute(new Float32Array(lb.N * 12), 3));
  lg.setAttribute('aSeed', new THREE.BufferAttribute(lb.seed, 4));
  lg.setAttribute('aKind', new THREE.BufferAttribute(lb.kind, 4));
  lg.setAttribute('aCorner', new THREE.BufferAttribute(lb.corner, 2));
  lg.setIndex(new THREE.BufferAttribute(lb.index, 1));
  const LU = { ...basis, uDist: { value: 0 }, uLen: { value: 1 }, uDensity: { value: 0 }, uNear: { value: LINES.near }, uFar: { value: LINES.far },
    uAlpha: { value: 0 }, uKick: { value: 0 }, uColA: { value: new THREE.Color('#ff69b4') }, uColB: { value: new THREE.Color('#8a5cff') }, uPale: { value: new THREE.Color('#ffe4f1') } };
  const lm = new THREE.ShaderMaterial({ uniforms: LU, vertexShader: LINES_VERT, fragmentShader: LINES_FRAG, ...additive });
  lm.toneMapped = false;
  const lines = new THREE.Mesh(lg, lm);
  lines.name = 'cut-rush-lines'; lines.frustumCulled = false; lines.renderOrder = renderOrder; lines.visible = false;

  // ---- rim (one draw)
  const rb = buildRimBuffers();
  const rg = new THREE.BufferGeometry();
  rg.setAttribute('position', new THREE.BufferAttribute(new Float32Array(rb.vertices * 3), 3));
  rg.setAttribute('aPolar', new THREE.BufferAttribute(rb.polar, 2));
  rg.setIndex(new THREE.BufferAttribute(rb.index, 1));
  const hues = rimHues('#ff69b4', '#8a5cff'), shown = Float32Array.from(hues);
  const RU = { ...basis, uRadius: { value: RIM.radius }, uLevel: { value: 0 }, uFlow: { value: 0 }, uStreaks: { value: 1 }, uKick: { value: 0 },
    uHue: { value: Array.from({ length: RIM.hueStops }, (_, i) => new THREE.Color().setRGB(shown[i * 3], shown[i * 3 + 1], shown[i * 3 + 2], THREE.SRGBColorSpace)) } };
  const rm = new THREE.ShaderMaterial({ uniforms: RU, vertexShader: RIM_VERT, fragmentShader: RIM_FRAG, transparent: true, depthWrite: false, depthTest: true, side: THREE.DoubleSide });
  rm.toneMapped = false;
  const rim = new THREE.Mesh(rg, rm);
  rim.name = 'cut-rush-rim'; rim.frustumCulled = false; rim.renderOrder = renderOrder + 1; rim.visible = false;

  // ---- rings (one draw)
  const gb = buildRingBuffers();
  const gg = new THREE.BufferGeometry();
  gg.setAttribute('position', new THREE.BufferAttribute(new Float32Array(gb.ring.length), 3));
  gg.setAttribute('aRing', new THREE.BufferAttribute(gb.ring, 3));
  gg.setIndex(new THREE.BufferAttribute(gb.index, 1));
  const GU = { ...basis, uS: { value: new Array(RINGS.count).fill(RINGS.far) }, uA: { value: new Array(RINGS.count).fill(0) },
    uRadius: { value: RINGS.radius }, uWidth: { value: RINGS.widthM }, uCol: { value: new THREE.Color('#ff69b4') }, uPale: { value: new THREE.Color('#ffe4f1') } };
  const gm = new THREE.ShaderMaterial({ uniforms: GU, vertexShader: RINGS_VERT, fragmentShader: RINGS_FRAG, ...additive });
  gm.toneMapped = false;
  const rings = new THREE.Mesh(gg, gm);
  rings.name = 'cut-rush-rings'; rings.frustumCulled = false; rings.renderOrder = renderOrder + 2; rings.visible = false;

  field.add(lines); field.add(rim); field.add(rings);

  const ring = Array.from({ length: RINGS.count }, () => ({ live: false, s: RINGS.far, age: 0 }));
  const st = { choice: RUSH_DEFAULT, level: 0, kick: 0, low: 0, speed: 0, born: 0, flowS: 0, warm: false };

  function setPalette(pal) {
    if (!pal) return;
    rimHues(pal.accent || '#ff69b4', pal.second || pal.soft || pal.accent, hues);
    if (!st.warm) { shown.set(hues); st.warm = true; }
    if (pal.accent) LU.uColA.value.set(pal.accent);
    if (pal.second) LU.uColB.value.set(pal.second);
    if (pal.pale) { LU.uPale.value.set(pal.pale); GU.uPale.value.set(pal.pale); }
    if (pal.hot || pal.accent) GU.uCol.value.set(pal.hot || pal.accent);
  }
  function setChoice(c) { st.choice = RUSH_CHOICES.includes(c) ? c : RUSH_DEFAULT; }

  /** A beat of the grid while the mode runs: a ring is born round the video (each bar when soft, each beat when strong). */
  function beat(downbeat) {
    const look = RUSH_LOOKS[st.choice];
    if (!(st.level > 0.05) || !look || look.alpha <= 0 || st.low > 0.5) return false;
    if (!look.everyBeat && !downbeat) return false;
    // pass 31 (lane HUD): a free ring, else the nearest one, found without a closure (the beat lands inside a frame)
    let r = null;
    for (let i = 0; i < ring.length && !r; i++) if (!ring[i].live) r = ring[i];
    if (!r) { r = ring[0]; for (let i = 1; i < ring.length; i++) if (ring[i].s < r.s) r = ring[i]; }
    r.live = true; r.s = RINGS.far; r.age = 0;
    st.born++;
    return true;
  }

  function frame(dt, v) {
    const look = RUSH_LOOKS[st.choice] || RUSH_LOOKS.off;
    st.level = Math.max(0, Math.min(1, v.level || 0));
    st.kick = Math.max(0, Math.min(1, v.kick || 0));
    st.low = Math.max(0, Math.min(1, v.low || 0));
    const moving = 1 - st.low;            // lines, rings and the rim's flow go with the low share; the calm glow stays
    const lvl = st.level * look.alpha;
    const on = lvl > 0.002;
    // lines
    st.speed = flowSpeed(st.level, look, st.kick) * moving;
    if (dt > 0) LU.uDist.value = (LU.uDist.value + st.speed * Math.min(dt, 0.1)) % 10000;
    LU.uLen.value = 1 + LINES.lenGrow * st.level;
    LU.uDensity.value = st.level * look.density;
    LU.uAlpha.value = LINES.alpha * lvl * moving;
    LU.uKick.value = st.kick * moving;
    lines.visible = on && moving > 0.01 && LU.uDensity.value > 0.002;
    // rim: the calm glow stays at low motion (half), its streaks and flow go
    st.flowS = on ? (st.flowS + Math.min(dt, 0.2) * moving) % 1000 : 0;
    RU.uFlow.value = st.flowS * RIM.flowUps;
    RU.uLevel.value = lvl * (1 - 0.5 * st.low);
    RU.uStreaks.value = moving > 0.5 ? 1 : 0;
    RU.uKick.value = st.kick * moving;
    rim.visible = on;
    if (on && dt > 0) {
      const k = 1 - Math.exp(-dt / 0.3);
      for (let i = 0; i < RIM.hueStops; i++) {
        for (let j = 0; j < 3; j++) shown[i * 3 + j] += (hues[i * 3 + j] - shown[i * 3 + j]) * k;
        RU.uHue.value[i].setRGB(shown[i * 3], shown[i * 3 + 1], shown[i * 3 + 2], THREE.SRGBColorSpace);
      }
    }
    // rings travel with the lines' flow (never slower than a calm drift), born on the beat
    let any = false;
    const rs = Math.max(2.2, st.speed);
    for (let i = 0; i < ring.length; i++) {
      const r = ring[i];
      if (r.live && dt > 0) {
        r.s -= rs * Math.min(dt, 0.1); r.age += dt;
        if (r.s < RINGS.fadeTo) r.live = false;
      }
      GU.uS.value[i] = r.s;
      GU.uA.value[i] = r.live ? RINGS.alpha * lvl * moving * Math.min(1, r.age / RINGS.riseS) : 0;
      any = any || GU.uA.value[i] > 0.003;
    }
    rings.visible = any;
  }

  /** Round 6 (lane TUNE): the vanishing point comes down with a lowered (portrait) video, degrees (haze/bus.js). */
  let dropSet = 0;
  function setDrop(deg) {
    const d = Number.isFinite(deg) ? deg : 0;
    if (Math.abs(d - dropSet) < 1e-4) return;
    dropSet = d;
    const e2 = (AXIS.elDeg - d) * DEG;
    F.set(Math.cos(e2) * Math.sin(a), Math.sin(e2), -Math.cos(e2) * Math.cos(a));
    Uv.crossVectors(Rv, F).normalize();
    if (Uv.y < 0) Uv.negate();
  }

  return {
    lines, rim, rings, frame, beat, setPalette, setChoice, setDrop,
    get choice() { return st.choice; },
    stats() {
      return { choice: st.choice, level: +st.level.toFixed(3), speed: +st.speed.toFixed(2), rings: ring.filter((r) => r.live).length, born: st.born,
        draws: (lines.visible ? 1 : 0) + (rim.visible ? 1 : 0) + (rings.visible ? 1 : 0),
        triangles: { lines: lb.N * 2, rim: rb.triangles, rings: gb.triangles } };
    },
    dispose() { for (const m of [lines, rim, rings]) { field.remove(m); m.geometry.dispose(); m.material.dispose(); } },
  };
}
