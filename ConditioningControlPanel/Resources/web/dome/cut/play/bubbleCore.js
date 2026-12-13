/* ============================================================================
 * dome/cut/play/bubbleCore.js - pass 23, lane BUBBLE: what a bubble carries,
 * as a real object inside its ball, and the ring its pop lets go.
 *
 * PASS 24 (lane BUBBLE), the owner in the headset: "the gliphs inside are big
 * too and honestly pretty basic, we might wanna have some flair on those".
 * The charms are small jewels now (at most CORE.charmMax of the ball's width,
 * air all round them), each in two colours, each with its own life:
 *   - a band of light crosses each charm every few seconds (the sheen);
 *   - the rim of each charm shifts hue with the view angle, as the film does;
 *   - the heart and the star sway from side to side (never edge on), the slabs
 *     turn, the coil winds; each charm bobs a little, floating in its ball;
 *   - three small motes circle each charm on a tilted orbit, twinkling slowly;
 *   - the charm brightens a little with the breath on the beat.
 * All of it is shader math on two uniforms (uSpin, uBreath): no instance array
 * changes for it, nothing is allocated, and the draw is still ONE.
 *
 * ONE instanced draw for every kind: the shapes are built once from geometry
 * (no texture, nothing generated) and merged into one buffer, each vertex
 * marked with its part; an instance says which part it shows and the vertex
 * shader folds every other part's vertices away (off the view, no fill):
 *   0 subliminal  a puffed heart, rounded at its edge (pink into violet)
 *   1 spiral      a spiral tube rising to a cone at its middle so it has
 *                 depth; it turns in its own plane (cyan into violet)
 *   2 glitch      a cube cut into four slabs, each slid sideways from the
 *                 next, blue and magenta by turns
 *   3 flash       a cut star: eight points (four long, four short between
 *                 them) with a raised middle, so every face is a facet that
 *                 catches the lamp (gold tips, a pale rose middle); the
 *                 flash's cards still ride round it (bubbleLook.js)
 *   4 ring        the pop's ring: a hair-thin torus facing the eye
 *   5 motes       three small diamonds on a circle: they ride with every
 *                 charm (parts 0 to 3) in the charm's own instance
 * Each object faces the player's head (the same for both eyes), lit by the
 * same lamp as the film (up and to the left).
 *
 * Per instance: aCoreA (centre in the field, size m), aCoreB (part, opacity,
 * phase rad, flare: the turn is the phase plus uSpin times the kind's rate, in
 * the shader), aCoreC (tint). An array uploads only when a value in it changed. bubbleLook.js writes them in fill() and sets
 * the instance count to what it wrote; nothing is allocated per frame.
 * ==========================================================================*/

export const PART = Object.freeze({ subliminal: 0, spiral: 1, glitch: 2, flash: 3, ring: 4, motes: 5 });
export const CORE = Object.freeze({
  sizeK: 0.36,       // an object's half size as a share of its film's radius (pass 24: was 0.5)
  starK: 0.34,       // the flash's star is smaller: its cards ride round it
  charmMax: 0.45,    // the widest a charm may be, as a share of the ball's width (the owner, pass 24)
  spinHz: { subliminal: 0.07, spiral: 0.16, glitch: 0.06, flash: 0.09 },
  swayRad: 0.6,      // the heart and the star sway this far each way about their up (never edge on)
  bobK: 0.1,         // a charm bobs by this share of its own size, floating in its ball
  moteOrbit: 1.7,    // the motes' circle, in the charm's own size (about 0.6 of the film's radius)
  moteR: 0.13,       // a mote's half width, in the charm's own size
  moteHz: 0.11,      // one turn of the motes in about 9 s
  sheenHz: 0.2,      // the band of light crosses a charm once in 5 s
  cap: 64,           // instances (the live bubbles, a few still popping, the rings)
  rings: 6,
  ringS: 0.26,       // a ring's life (s): gone in under 0.3 s (pass 24: was 0.5)
  ringFrom: 0.92,    // it starts at the film's radius times this
  ringEnd: 1.28,     // and ends no wider than the ball times this (pass 24: was 2.65)
  ringTube: 0.018,   // the ring's own thickness, a share of its radius (pass 24: was 0.035)
  ringMaxR: 0.45,    // the film radius a ring starts from is capped here (m): a swollen bubble's ring never spans the view
  popFadeS: 0.18,    // the object inside is gone this soon after the hit, swelling as it goes
  // each charm wears its kind's own saturated colour (the director, pass 23): the heart hot pink, the coil cyan, the slabs
  // electric blue, the star gold; the film round it keeps the preset's tone
  charm: Object.freeze({ subliminal: Object.freeze([1.0, 0.27, 0.6]), spiral: Object.freeze([0.18, 0.86, 1.0]), glitch: Object.freeze([0.38, 0.44, 1.0]), flash: Object.freeze([1.0, 0.8, 0.3]) }),
  // pass 24: and a second colour it shades into (sRGB): the heart into violet at its point, the coil into violet at its
  // foot, every other slab magenta, the star's middle a pale rose
  charm2: Object.freeze({ subliminal: Object.freeze([0.66, 0.24, 1.0]), spiral: Object.freeze([0.62, 0.4, 1.0]), glitch: Object.freeze([1.0, 0.32, 0.86]), flash: Object.freeze([1.0, 0.86, 0.9]) }),
});

/** A pop ring at u (0..1 of its life), motion share m: { scale (of the film radius), alpha }. Pure. */
export function ringLook(u, m = 1, out = { scale: 1, alpha: 0 }) {
  const x = u < 0 ? 0 : u > 1 ? 1 : u;
  const e = 1 - (1 - x) * (1 - x) * (1 - x);
  out.scale = CORE.ringFrom + (CORE.ringEnd - CORE.ringFrom) * (0.5 + 0.5 * Math.min(1, Math.max(0, m))) * e;
  out.alpha = x < 0.1 ? x / 0.1 : (1 - x) * (1 - x) / 0.81;
  out.alpha = Math.max(0, Math.min(1, out.alpha));
  return out;
}

/** How wide a charm of unit reach `reach` is, as a share of its ball's width, at the size share k. Pure. */
export function charmShare(reach, k = CORE.sizeK) { return reach * k; }

// ---- the shapes (unit size: each fits a ball of radius 1) -------------------------------------------------------------
function heartShape(THREE) {
  const s = new THREE.Shape();
  s.moveTo(0, -0.95);
  s.bezierCurveTo(-0.35, -0.6, -1.0, -0.25, -1.0, 0.25);
  s.bezierCurveTo(-1.0, 0.7, -0.6, 0.95, -0.32, 0.95);
  s.bezierCurveTo(-0.12, 0.95, 0, 0.8, 0, 0.62);
  s.bezierCurveTo(0, 0.8, 0.12, 0.95, 0.32, 0.95);
  s.bezierCurveTo(0.6, 0.95, 1.0, 0.7, 1.0, 0.25);
  s.bezierCurveTo(1.0, -0.25, 0.35, -0.6, 0, -0.95);
  return s;
}
function extruded(THREE, shape, depth, bevelT, bevelS, bevelSegments, curveSegments) {
  const g = new THREE.ExtrudeGeometry(shape, { depth, bevelEnabled: true, bevelThickness: bevelT, bevelSize: bevelS, bevelSegments, curveSegments });
  g.translate(0, 0, -depth / 2);
  return g;
}
/**
 * A cut star: `n` long points of radius 1 with `n` short ones between them (radius `mid`), a notch of radius `inner`
 * between each pair, and a raised middle (`h` toward the eye and away), so each face is a flat facet. Non-indexed.
 */
function gemStar(THREE, n, mid, inner, h) {
  const rim = [];
  for (let i = 0; i < n * 4; i++) {
    const a = Math.PI / 2 + (i * Math.PI * 2) / (n * 4);
    const r = i % 4 === 0 ? 1 : i % 2 === 1 ? inner : mid;
    rim.push([Math.cos(a) * r, Math.sin(a) * r, 0]);
  }
  const pos = [];
  for (let i = 0; i < rim.length; i++) {
    const p = rim[i], q = rim[(i + 1) % rim.length];
    pos.push(0, 0, h, p[0], p[1], p[2], q[0], q[1], q[2]);      // the face toward the eye (counter-clockwise from +z)
    pos.push(0, 0, -h, q[0], q[1], q[2], p[0], p[1], p[2]);     // and the far one
  }
  const g = new THREE.BufferGeometry();
  g.setAttribute('position', new THREE.BufferAttribute(new Float32Array(pos), 3));
  g.computeVertexNormals();                                     // non-indexed: each face keeps its own normal (a facet)
  return g;
}
function spiralGeo(THREE) {
  const pts = [];
  // a coil like a cone spring: narrow at its tip, which comes toward the eye, wide at its foot, so stereo shows its depth
  const turns = 1.9, n = 44;
  for (let i = 0; i <= n; i++) {
    const u = i / n;
    const a = u * turns * Math.PI * 2;
    const r = 0.1 + 0.72 * Math.pow(u, 0.85);
    pts.push(new THREE.Vector3(Math.cos(a) * r, Math.sin(a) * r, 0.6 - 1.05 * u));
  }
  const curve = new THREE.CatmullRomCurve3(pts);
  return new THREE.TubeGeometry(curve, 40, 0.125, 5, false);   // pass 24: a thicker tube, the coil is smaller in the ball
}
function glitchGeo(THREE) {
  const parts = [];
  const shifts = [0.22, -0.16, 0.08, -0.24];
  for (let i = 0; i < 4; i++) {
    const b = new THREE.BoxGeometry(1.05, 0.24, 1.05);
    b.translate(shifts[i], -0.42 + i * 0.28, shifts[(i + 2) % 4] * 0.5);
    parts.push(b);
  }
  return parts;
}
const SLAB_K = 0.96;   // the slabs' scale in the unit ball (pass 24: was 0.78, they read as thin stripes at the new size)
function moteGeos(THREE) {
  const out = [];
  for (let i = 0; i < 3; i++) {
    const a = (i / 3) * Math.PI * 2;
    const g = new THREE.OctahedronGeometry(CORE.moteR, 0);
    g.scale(1, 1.5, 1);                                          // a small diamond
    g.translate(Math.cos(a) * CORE.moteOrbit, (i - 1) * 0.16, Math.sin(a) * CORE.moteOrbit);
    out.push(g);
  }
  return out;
}

/** Every part's geometry, unit size, non-indexed: [{ part, geo }]. Built once. */
export function coreParts(THREE) {
  const out = [];
  const heart = extruded(THREE, heartShape(THREE), 0.26, 0.2, 0.13, 2, 5);   // puffed: a deep, rounded edge
  heart.scale(0.84, 0.84, 1);
  out.push({ part: PART.subliminal, geo: heart });
  out.push({ part: PART.spiral, geo: spiralGeo(THREE) });
  for (const b of glitchGeo(THREE)) { b.scale(SLAB_K, SLAB_K, SLAB_K); out.push({ part: PART.glitch, geo: b }); }
  out.push({ part: PART.flash, geo: gemStar(THREE, 4, 0.5, 0.24, 0.34) });
  out.push({ part: PART.ring, geo: new THREE.TorusGeometry(1, CORE.ringTube, 3, 36) });
  for (const g of moteGeos(THREE)) out.push({ part: PART.motes, geo: g });
  return out.map(({ part, geo }) => {
    const g = geo.index ? geo.toNonIndexed() : geo;
    if (g !== geo) geo.dispose();
    if (!g.getAttribute('normal')) g.computeVertexNormals();
    return { part, geo: g };
  });
}

/** The merged buffer: { position, normal, part (Float32Array each), count, triangles, perPart: { part: triangles } }. */
export function mergeParts(list) {
  let count = 0;
  for (const { geo } of list) count += geo.getAttribute('position').count;
  const position = new Float32Array(count * 3), normal = new Float32Array(count * 3), part = new Float32Array(count);
  const perPart = {};
  let o = 0;
  for (const { part: p, geo } of list) {
    const P = geo.getAttribute('position'), N = geo.getAttribute('normal');
    for (let i = 0; i < P.count; i++, o++) {
      position[o * 3] = P.getX(i); position[o * 3 + 1] = P.getY(i); position[o * 3 + 2] = P.getZ(i);
      normal[o * 3] = N.getX(i); normal[o * 3 + 1] = N.getY(i); normal[o * 3 + 2] = N.getZ(i);
      part[o] = p;
    }
    perPart[p] = (perPart[p] || 0) + P.count / 3;
  }
  return { position, normal, part, count, triangles: count / 3, perPart };
}

const N = (v) => Number(v).toFixed(4);
const LIN = (c) => `vec3(${c.map((v) => N(Math.pow(Math.min(1, v), 2.2))).join(', ')})`;   // sRGB to linear, in the source
export const CORE_VERT = /* glsl */`
attribute float aPart;
attribute vec4 aCoreA;   // centre (field), half size (m)
attribute vec4 aCoreB;   // part, opacity, phase (rad), flare
attribute vec3 aCoreC;   // tint
uniform vec3 uOrigin;
uniform vec3 uUpW;
uniform float uSpin;     // the turning clock (s at the motion share), so the turn is shader math
varying vec3 vN;
varying vec3 vCol;
varying vec3 vCol2;
varying vec3 vToEye;
varying vec3 vObj;
varying float vA;
varying float vFlare;
varying float vRing;
varying float vMix;
varying float vMote;
varying float vPh;
void main() {
  float part = aCoreB.x;
  bool mote = aPart > 4.5;
  // an instance shows its own part, and a charm (parts 0 to 3) also carries the motes
  if ((abs(aPart - part) > 0.5 && !(mote && part < 3.5)) || aCoreB.y <= 0.002) { gl_Position = vec4(2.0, 2.0, 2.0, 1.0); return; }
  vec3 C = (modelMatrix * vec4(aCoreA.xyz, 1.0)).xyz;
  vec3 up = normalize(uUpW);
  vec3 f = normalize(uOrigin - C);                 // toward the head: the same for both eyes
  vec3 r = normalize(cross(up, f));
  vec3 u = cross(f, r);
  float hz = part < 0.5 ? ${N(CORE.spinHz.subliminal)} : part < 1.5 ? ${N(CORE.spinHz.spiral)} : part < 2.5 ? ${N(CORE.spinHz.glitch)} : part < 3.5 ? ${N(CORE.spinHz.flash)} : 0.0;
  float turn = aCoreB.z + uSpin * hz * 6.2831853;
  vec3 p = position, n = normal;
  vObj = p;
  vMix = 0.0;
  if (mote) {
    // the motes circle the charm on a tilted orbit
    float oa = aCoreB.z * 1.7 + uSpin * ${N(CORE.moteHz)} * 6.2831853;
    float co = cos(oa), so = sin(oa);
    p = vec3(p.x * co + p.z * so, p.y, -p.x * so + p.z * co);
    n = vec3(n.x * co + n.z * so, n.y, -n.x * so + n.z * co);
    float tc = 0.9, ts = 0.436;
    p = vec3(p.x, p.y * tc - p.z * ts, p.y * ts + p.z * tc);
    n = vec3(n.x, n.y * tc - n.z * ts, n.y * ts + n.z * tc);
    vMix = 0.5;
  } else if (part > 0.5 && part < 1.5) {
    // the spiral turns in its own plane, tilted a little toward the lamp
    float ca = cos(turn), sa = sin(turn);
    vMix = smoothstep(0.2, 0.85, length(p.xy));
    p = vec3(p.x * ca - p.y * sa, p.x * sa + p.y * ca, p.z);
    n = vec3(n.x * ca - n.y * sa, n.x * sa + n.y * ca, n.z);
    float tc = 0.97, ts = 0.25;
    p = vec3(p.x, p.y * tc - p.z * ts, p.y * ts + p.z * tc);
    n = vec3(n.x, n.y * tc - n.z * ts, n.y * ts + n.z * tc);
  } else if (part < 3.5) {
    // the slabs turn about their up; the heart and the star sway from side to side, so they never show edge on
    float a = part > 1.5 && part < 2.5 ? turn : ${N(CORE.swayRad)} * sin(turn);
    float ca = cos(a), sa = sin(a);
    if (part < 0.5) vMix = 1.0 - smoothstep(-0.75, 0.55, p.y);                                  // the heart: violet at its point
    else if (part < 2.5) vMix = mod(floor((p.y / ${N(SLAB_K)} + 0.56) / 0.28), 2.0);                    // the slabs: by turns
    else vMix = 1.0 - smoothstep(0.08, 0.7, length(p.xy));                                      // the star: a pale middle
    p = vec3(p.x * ca + p.z * sa, p.y, -p.x * sa + p.z * ca);
    n = vec3(n.x * ca + n.z * sa, n.y, -n.x * sa + n.z * ca);
  }
  // a charm floats: a slow bob on its up (never the ring)
  float bob = part < 3.5 ? ${N(CORE.bobK)} * sin(uSpin * 0.7 + aCoreB.z) : 0.0;
  vec3 wp = C + (r * p.x + u * (p.y + bob) + f * p.z) * aCoreA.w;
  vN = normalize(r * n.x + u * n.y + f * n.z);
  vToEye = f;
  vCol = aCoreC;
  vCol2 = part < 0.5 ? ${LIN(CORE.charm2.subliminal)} : part < 1.5 ? ${LIN(CORE.charm2.spiral)} : part < 2.5 ? ${LIN(CORE.charm2.glitch)} : ${LIN(CORE.charm2.flash)};
  vA = aCoreB.y;
  vFlare = aCoreB.w;
  vRing = part > 3.5 ? 1.0 : 0.0;
  vMote = mote ? 1.0 : 0.0;
  vPh = aCoreB.z * 0.1591549;
  gl_Position = projectionMatrix * viewMatrix * vec4(wp, 1.0);
}`;

export const CORE_FRAG = /* glsl */`
uniform vec3 uUpW;
uniform vec3 uOrigin;
uniform float uSpin;
uniform float uBreath;
varying vec3 vN;
varying vec3 vCol;
varying vec3 vCol2;
varying vec3 vToEye;
varying vec3 vObj;
varying float vA;
varying float vFlare;
varying float vRing;
varying float vMix;
varying float vMote;
varying float vPh;
void main() {
  vec3 N = normalize(vN);
  vec3 V = normalize(vToEye);
  vec3 up = normalize(uUpW);
  vec3 side = normalize(cross(up, V));
  vec3 L = normalize(up * 0.75 - side * 0.55 + V * 0.45);   // the film's lamp, up and to the left
  vec3 t1 = pow(min(vCol, vec3(1.0)), vec3(2.2));   // the charm colours are sRGB: linear here, saturated on screen
  vec3 tint = mix(t1, vCol2, vMix * (1.0 - vRing));  // two colours a charm
  // two tones (lit and shade, a soft step), a darker underside, a hard white highlight
  float dif = dot(N, L);
  float lit = smoothstep(-0.05, 0.3, dif);
  float under = 0.62 + 0.38 * smoothstep(-0.6, 0.4, dot(N, up));
  vec3 col = mix(tint * 0.4, tint, lit) * under;
  // the rim shifts hue with the view angle, as the film round it does
  float ndv = clamp(abs(dot(N, V)), 0.0, 1.0);
  float rim = pow(1.0 - ndv, 2.5);
  vec3 irid = 0.55 + 0.45 * cos(6.2831853 * (ndv * 0.9 + vPh + vec3(0.0, 0.33, 0.67)));
  col = mix(col, mix(tint * 0.5 + 0.55, irid, 0.4), rim * 0.65);
  float spec = smoothstep(0.84, 0.93, max(dot(reflect(-L, N), V), 0.0));
  col = mix(col, vec3(1.0, 0.98, 0.95), spec * 0.9);
  // the sheen: a band of light crosses the charm, slowly, once in a few seconds
  float sw = fract(uSpin * ${N(CORE.sheenHz)} + vPh);
  float sd = (vObj.x + vObj.y) * 0.62 - mix(-2.2, 2.2, sw);
  float sheen = exp(-sd * sd / 0.035) * (1.0 - vRing) * (1.0 - vMote);
  col += vec3(1.0, 0.97, 0.92) * sheen * 0.5;
  // the breath on the beat: the charm glows a little, and settles
  col *= 1.0 + 0.2 * uBreath * (1.0 - vRing);
  // a mote is a small light of its own, twinkling slowly
  float tw = 0.8 + 0.35 * sin(uSpin * 2.0 + vObj.x * 3.0 + vPh * 6.2831853);
  col = mix(col, (tint * 0.45 + 0.6) * tw, vMote * 0.8);
  col = mix(col, tint * 0.3 + 0.8, vRing);   // the pop's ring: a pale line in the kind's tone, never shaded dark
  col *= 1.0 + vFlare;
  gl_FragColor = vec4(min(col, vec3(1.6)), vA);
  #include <colorspace_fragment>
}`;

/**
 * createCores({ THREE, uniforms }) -> { mesh, begin(), put(x, y, z, size, part, alpha, turn, flare, tint), end(), stats, dispose }.
 * uniforms: the kit's uOrigin and uUpW value objects (index.js writes them each frame).
 */
export function createCores({ THREE, uniforms }) {
  const merged = mergeParts(coreParts(THREE));
  const geo = new THREE.InstancedBufferGeometry();
  geo.setAttribute('position', new THREE.BufferAttribute(merged.position, 3));
  geo.setAttribute('normal', new THREE.BufferAttribute(merged.normal, 3));
  geo.setAttribute('aPart', new THREE.BufferAttribute(merged.part, 1));
  const a = new Float32Array(CORE.cap * 4), b = new Float32Array(CORE.cap * 4), c = new Float32Array(CORE.cap * 3);
  const aA = new THREE.InstancedBufferAttribute(a, 4).setUsage(THREE.DynamicDrawUsage);
  const aB = new THREE.InstancedBufferAttribute(b, 4).setUsage(THREE.DynamicDrawUsage);
  const aC = new THREE.InstancedBufferAttribute(c, 3).setUsage(THREE.DynamicDrawUsage);
  geo.setAttribute('aCoreA', aA); geo.setAttribute('aCoreB', aB); geo.setAttribute('aCoreC', aC);
  geo.instanceCount = 0;
  const mat = new THREE.ShaderMaterial({
    uniforms: { uOrigin: uniforms.uOrigin, uUpW: uniforms.uUpW, uSpin: { value: 0 }, uBreath: { value: 0 } },
    vertexShader: CORE_VERT, fragmentShader: CORE_FRAG,
    transparent: true, depthTest: true, depthWrite: true, side: THREE.FrontSide,
  });
  mat.toneMapped = false;
  mat.name = 'cut-bubble-core';
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'cut-bubble-cores';
  mesh.frustumCulled = false;
  mesh.renderOrder = 5;                       // before the films (6): the film's front wall lies over it
  mesh.raycast = function raycast() { /* never a target of the session's ray */ };
  let n = 0, lastN = 0;
  // what the GPU holds: an array is flagged for upload only when a value in it changed
  const sa = new Float32Array(a.length), sb = new Float32Array(b.length), sc = new Float32Array(c.length);
  const differs = (cur, shadow, len) => { let d = false; for (let i = 0; i < len; i++) if (cur[i] !== shadow[i]) { shadow[i] = cur[i]; d = true; } return d; };
  const st = { written: 0, peak: 0, triangles: merged.triangles, perPart: merged.perPart, uploads: 0 };
  return {
    mesh,
    begin() { n = 0; },
    put(x, y, z, size, part, alpha, phase, flare, tint) {
      if (n >= CORE.cap) return false;
      const o4 = n * 4, o3 = n * 3;
      a[o4] = x; a[o4 + 1] = y; a[o4 + 2] = z; a[o4 + 3] = size;
      b[o4] = part; b[o4 + 1] = alpha; b[o4 + 2] = phase; b[o4 + 3] = flare;
      c[o3] = tint[0]; c[o3 + 1] = tint[1]; c[o3 + 2] = tint[2];
      n++;
      return true;
    },
    end() {
      geo.instanceCount = n;
      st.written = n; if (n > st.peak) st.peak = n;
      if (n) {
        const grew = n > lastN;
        if (differs(a, sa, n * 4) || grew) { aA.needsUpdate = true; st.uploads++; }
        if (differs(b, sb, n * 4) || grew) { aB.needsUpdate = true; st.uploads++; }
        if (differs(c, sc, n * 3) || grew) { aC.needsUpdate = true; st.uploads++; }
      }
      lastN = n;
    },
    /** Link the program now (a probe or the mount), so no level compiles it in a frame. */
    compile(renderer, camera, scene) {
      if (!renderer || typeof renderer.compile !== 'function' || !camera || !scene) return false;
      try { renderer.compile(scene, camera); return true; } catch (e) { return false; }
    },
    /** The turning clock (s at the motion share). */
    set spin(v) { mat.uniforms.uSpin.value = v; }, get spin() { return mat.uniforms.uSpin.value; },
    /** The breath on the beat (0..1, bubbleShell.js breathAt). */
    set breath(v) { mat.uniforms.uBreath.value = v; }, get breath() { return mat.uniforms.uBreath.value; },
    stats: () => ({ ...st }),
    dispose() { if (mesh.parent) mesh.parent.remove(mesh); geo.dispose(); mat.dispose(); },
  };
}
