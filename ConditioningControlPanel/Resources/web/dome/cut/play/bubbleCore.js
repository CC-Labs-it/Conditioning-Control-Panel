/* ============================================================================
 * dome/cut/play/bubbleCore.js - pass 23, lane BUBBLE: what a bubble carries,
 * as a real object inside its ball, and the ring its pop lets go.
 *
 * ONE instanced draw for every kind: the five shapes are built once from
 * geometry (no texture, nothing generated) and merged into one buffer, each
 * vertex marked with its part; an instance says which part it shows and the
 * vertex shader folds every other part's vertices away (off the view, no fill):
 *   0 subliminal  an extruded heart, rounded at its edge
 *   1 spiral      a spiral tube, nearly two turns, rising to a cone at its
 *                 middle so it has depth; it turns in its own plane
 *   2 glitch      a cube cut into four slabs, each slid sideways from the next
 *   3 flash       a four-point star, extruded (the flash's cards still ride
 *                 round it on their carousel, bubbleLook.js)
 *   4 ring        the pop's ring: a thin torus facing the eye, swelling out
 * Each object faces the player's head (the same for both eyes) and turns
 * slowly about its up (the spiral about its middle), lit by the same lamp as
 * the film (up and to the left) with a soft rim in its kind's tone.
 *
 * Per instance: aCoreA (centre in the field, size m), aCoreB (part, opacity,
 * phase rad, flare: the turn is the phase plus uSpin times the kind's rate, in
 * the shader), aCoreC (tint). An array uploads only when a value in it changed. bubbleLook.js writes them in fill() and sets
 * the instance count to what it wrote; nothing is allocated per frame.
 * ==========================================================================*/

export const PART = Object.freeze({ subliminal: 0, spiral: 1, glitch: 2, flash: 3, ring: 4 });
export const CORE = Object.freeze({
  sizeK: 0.5,        // an object's half size as a share of its film's radius
  starK: 0.42,       // the flash's star is smaller: its cards ride round it
  spinHz: { subliminal: 0.07, spiral: 0.16, glitch: 0.06, flash: 0.09 },
  cap: 64,           // instances (the live bubbles, a few still popping, the rings)
  rings: 6,
  ringS: 0.5,        // a ring's life (s)
  ringGrow: 1.7,     // it grows to the film's radius times 1 + this
  ringMaxR: 0.45,    // the film radius a ring starts from is capped here (m): a swollen bubble's ring never spans the view
  popFadeS: 0.18,    // the object inside is gone this soon after the hit, swelling as it goes
  // each charm wears its kind's own saturated colour (the director, pass 23): the heart hot pink, the coil cyan, the slabs
  // electric blue, the star gold; the film round it keeps the preset's tone
  charm: Object.freeze({ subliminal: Object.freeze([1.0, 0.27, 0.6]), spiral: Object.freeze([0.18, 0.86, 1.0]), glitch: Object.freeze([0.38, 0.44, 1.0]), flash: Object.freeze([1.0, 0.8, 0.3]) }),
});

/** A pop ring at u (0..1 of its life), motion share m: { scale (of the film radius), alpha }. Pure. */
export function ringLook(u, m = 1, out = { scale: 1, alpha: 0 }) {
  const x = u < 0 ? 0 : u > 1 ? 1 : u;
  const e = 1 - (1 - x) * (1 - x) * (1 - x);
  out.scale = 0.95 + CORE.ringGrow * (0.5 + 0.5 * Math.min(1, Math.max(0, m))) * e;
  out.alpha = x < 0.1 ? x / 0.1 : (1 - x) * (1 - x) / 0.81;
  out.alpha = Math.max(0, Math.min(1, out.alpha));
  return out;
}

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
function starShape(THREE) {
  const s = new THREE.Shape();
  for (let i = 0; i < 8; i++) {
    const a = Math.PI / 2 + (i * Math.PI) / 4;
    const r = i % 2 === 0 ? 1 : 0.3;
    if (i === 0) s.moveTo(Math.cos(a) * r, Math.sin(a) * r); else s.lineTo(Math.cos(a) * r, Math.sin(a) * r);
  }
  s.closePath();
  return s;
}
function extruded(THREE, shape, depth, bevel, curveSegments) {
  const g = new THREE.ExtrudeGeometry(shape, { depth, bevelEnabled: true, bevelThickness: bevel, bevelSize: bevel, bevelSegments: 1, curveSegments });
  g.translate(0, 0, -depth / 2);
  return g;
}
function spiralGeo(THREE) {
  const pts = [];
  // a coil like a cone spring: narrow at its tip, which comes toward the eye, wide at its foot, so stereo shows its depth
  const turns = 2.25, n = 48;
  for (let i = 0; i <= n; i++) {
    const u = i / n;
    const a = u * turns * Math.PI * 2;
    const r = 0.12 + 0.72 * Math.pow(u, 0.85);
    pts.push(new THREE.Vector3(Math.cos(a) * r, Math.sin(a) * r, 0.62 - 1.1 * u));
  }
  const curve = new THREE.CatmullRomCurve3(pts);
  return new THREE.TubeGeometry(curve, 44, 0.085, 4, false);
}
function glitchGeo(THREE) {
  const parts = [];
  const shifts = [0.22, -0.16, 0.08, -0.24];
  for (let i = 0; i < 4; i++) {
    const b = new THREE.BoxGeometry(1.05, 0.26, 1.05);
    b.translate(shifts[i], -0.42 + i * 0.28, shifts[(i + 2) % 4] * 0.5);
    parts.push(b);
  }
  return parts;
}

/** Every part's geometry, unit size, non-indexed: [{ part, geo }]. Built once. */
export function coreParts(THREE) {
  const out = [];
  const heart = extruded(THREE, heartShape(THREE), 0.36, 0.1, 4);
  heart.scale(0.95, 0.95, 1);
  out.push({ part: PART.subliminal, geo: heart });
  out.push({ part: PART.spiral, geo: spiralGeo(THREE) });
  for (const b of glitchGeo(THREE)) { b.scale(0.78, 0.78, 0.78); out.push({ part: PART.glitch, geo: b }); }
  out.push({ part: PART.flash, geo: extruded(THREE, starShape(THREE), 0.28, 0.06, 1) });
  out.push({ part: PART.ring, geo: new THREE.TorusGeometry(1, 0.035, 3, 32) });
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
varying vec3 vToEye;
varying float vA;
varying float vFlare;
varying float vRing;
void main() {
  if (abs(aPart - aCoreB.x) > 0.5 || aCoreB.y <= 0.002) { gl_Position = vec4(2.0, 2.0, 2.0, 1.0); return; }
  vec3 C = (modelMatrix * vec4(aCoreA.xyz, 1.0)).xyz;
  vec3 up = normalize(uUpW);
  vec3 f = normalize(uOrigin - C);                 // toward the head: the same for both eyes
  vec3 r = normalize(cross(up, f));
  vec3 u = cross(f, r);
  float part = aCoreB.x;
  float hz = part < 0.5 ? ${N(CORE.spinHz.subliminal)} : part < 1.5 ? ${N(CORE.spinHz.spiral)} : part < 2.5 ? ${N(CORE.spinHz.glitch)} : part < 3.5 ? ${N(CORE.spinHz.flash)} : 0.0;
  float turn = aCoreB.z + uSpin * hz * 6.2831853;
  float ca = cos(turn), sa = sin(turn);
  vec3 p = position, n = normal;
  if (aCoreB.x > 0.5 && aCoreB.x < 1.5) {
    // the spiral turns in its own plane, tilted a little toward the lamp
    p = vec3(p.x * ca - p.y * sa, p.x * sa + p.y * ca, p.z);
    n = vec3(n.x * ca - n.y * sa, n.x * sa + n.y * ca, n.z);
    float tc = 0.97, ts = 0.25;
    p = vec3(p.x, p.y * tc - p.z * ts, p.y * ts + p.z * tc);
    n = vec3(n.x, n.y * tc - n.z * ts, n.y * ts + n.z * tc);
  } else if (aCoreB.x < 3.5 || aCoreB.x > 4.5) {
    // the others turn about their up, so their sides and their depth show
    p = vec3(p.x * ca + p.z * sa, p.y, -p.x * sa + p.z * ca);
    n = vec3(n.x * ca + n.z * sa, n.y, -n.x * sa + n.z * ca);
  }
  vec3 wp = C + (r * p.x + u * p.y + f * p.z) * aCoreA.w;
  vN = normalize(r * n.x + u * n.y + f * n.z);
  vToEye = f;
  vCol = aCoreC;
  vA = aCoreB.y;
  vFlare = aCoreB.w;
  vRing = aCoreB.x > 3.5 ? 1.0 : 0.0;
  gl_Position = projectionMatrix * viewMatrix * vec4(wp, 1.0);
}`;

export const CORE_FRAG = /* glsl */`
uniform vec3 uUpW;
uniform vec3 uOrigin;
varying vec3 vN;
varying vec3 vCol;
varying vec3 vToEye;
varying float vA;
varying float vFlare;
varying float vRing;
void main() {
  vec3 N = normalize(vN);
  vec3 V = normalize(vToEye);
  vec3 up = normalize(uUpW);
  vec3 side = normalize(cross(up, V));
  vec3 L = normalize(up * 0.75 - side * 0.55 + V * 0.45);   // the film's lamp, up and to the left
  vec3 tint = pow(min(vCol, vec3(1.0)), vec3(2.2));   // the charm colours are sRGB: linear here, saturated on screen
  // two tones (lit and shade, a soft step), a darker underside, a hard white highlight, a rim in a lighter tint
  float dif = dot(N, L);
  float lit = smoothstep(-0.05, 0.25, dif);
  float under = 0.6 + 0.4 * smoothstep(-0.6, 0.4, dot(N, up));
  vec3 col = mix(tint * 0.42, tint, lit) * under;
  float rim = pow(1.0 - clamp(abs(dot(N, V)), 0.0, 1.0), 2.5);
  col = mix(col, tint * 0.5 + 0.55, rim * 0.6);
  float spec = smoothstep(0.86, 0.93, max(dot(reflect(-L, N), V), 0.0));
  col = mix(col, vec3(1.0, 0.98, 0.95), spec * 0.9);
  col = mix(col, tint * 0.6 + 0.5, vRing * 0.6);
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
    uniforms: { uOrigin: uniforms.uOrigin, uUpW: uniforms.uUpW, uSpin: { value: 0 } },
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
    stats: () => ({ ...st }),
    dispose() { if (mesh.parent) mesh.parent.remove(mesh); geo.dispose(); mat.dispose(); },
  };
}
