/* ============================================================================
 * dome/cut/play/shotTrail.js - the shot's trail of particles (pass 18, lane TRAIL).
 *
 * The owner, after playing pass 16 in his Quest 3: "works nicely, tho the
 * shoots are meaby a smidge too big and they lac trail, we need a real dense
 * trail made of particles, flair and colors".
 *
 * ONE draw for every trail particle of every shot: an instanced quad whose
 * vertex shader moves, shrinks, cools and fades each particle from its birth
 * on a shared clock (uTime), so the CPU only writes a particle once, when it is
 * shed (shotFx.js decides where, how many and in what colour), and uploads
 * only the slots written that frame. The slots are a ring of `cap`: a new
 * particle takes the oldest slot, so the live count can never pass the cap and
 * nothing is allocated after start.
 *
 * The look, per particle over its life u (0 born .. 1 gone): white-pink hot at
 * birth (next to the ball), cooling through its own colour (the shot's, a
 * little hue apart from its neighbours) to a deeper tint of it (the colour
 * squared: more saturated and darker), shrinking and fading at the end. A
 * glint is whiter and bigger and twinkles; a steady glint (Gentle Visuals)
 * never changes brightness. Drawn premultiplied: the core adds light (a glow
 * on the dark room) while the darker rim covers what is behind it, so the
 * trail stays readable on a pale pink picture instead of turning into a white
 * blob. Depth tested (the ball hides what is behind it), writing no depth.
 *
 * Pass 19 (lane COMET), after he played pass 18: "trail: shorter by about a
 * third, also slightly smaller in size of the particles, so the head of the
 * shoot is more visible, in general they should be denser around the shot and
 * fading gradually on the rest of the trail, like a real trail form a comet".
 * So the look runs on w, the particle's age over the tail's length (uTail, the
 * longest life): its colour cools, its size shrinks and its alpha falls
 * (to the power uFall) with w, the same for every particle, so the trail is
 * brightest and biggest right behind the ball and thins smoothly behind it.
 * The lives are spread (shotFx.js sheds most short and a few long), so the
 * density falls along the tail too and it ends in sparse faint motes. A
 * particle's own end (u, its age over its own life) only fades it out, so
 * none pops away.
 *
 * Without THREE (node tests) the same ring is kept with no mesh.
 * ==========================================================================*/

const VERT = /* glsl */`
attribute vec4 aP;   // where it was shed (field space), its birth time
attribute vec4 aV;   // its drift (m/s), its life (s)
attribute vec4 aC;   // its colour (sRGB 0..1), its radius at birth (m)
attribute vec3 aK;   // glint (0 none, 1 twinkling, 2 steady), a seed 0..1, its alpha
uniform float uTime;
uniform float uDrag;
uniform float uShrink;
uniform float uHot;
uniform float uTail;
uniform float uFall;
varying vec2 vUv;
varying vec3 vCol;
varying float vA;
varying float vRim;
void main() {
  float age = uTime - aP.w;
  float u = age / max(aV.w, 0.001);
  if (u < 0.0 || u >= 1.0) { gl_Position = vec4(2.0, 2.0, 2.0, 1.0); vA = 0.0; return; }
  vUv = uv;
  vec3 p = aP.xyz + aV.xyz * ((1.0 - exp(-uDrag * age)) / uDrag);
  vec3 base = aC.rgb;
  vec3 hot = mix(base, vec3(1.0, 0.9, 0.96), 0.78);
  vec3 deep = base * base * 0.82;
  float w = clamp(age / uTail, 0.0, 1.0);
  vec3 c = w < uHot ? mix(hot, base, w / uHot) : mix(base, deep, (w - uHot) / (1.0 - uHot));
  float size = aC.w * (1.0 - uShrink * w);
  float a = aK.z * pow(1.0 - w, uFall) * (1.0 - smoothstep(0.6, 1.0, u));
  vRim = 0.6;
  if (aK.x > 0.5) {
    c = mix(c, vec3(1.0, 0.97, 0.93), 0.55);
    size *= 1.5;
    vRim = 0.35;
    if (aK.x < 1.5) a *= 0.6 + 0.4 * sin(uTime * 31.0 + aK.y * 6.2832);
  }
  vCol = pow(c, vec3(2.2));
  vA = a;
  vec4 mv = modelViewMatrix * vec4(p, 1.0);
  mv.xy += position.xy * size * 2.0;
  gl_Position = projectionMatrix * mv;
}`;

const FRAG = /* glsl */`
uniform float uGlow;
varying vec2 vUv;
varying vec3 vCol;
varying float vA;
varying float vRim;
void main() {
  float r = length(vUv - 0.5) * 2.0;
  if (r > 1.0) discard;
  float cover = 1.0 - smoothstep(0.7, 1.0, r);
  float rim = smoothstep(0.4, 0.78, r);
  float a = cover * vA;
  if (a < 0.004) discard;
  gl_FragColor = vec4(vCol * (1.0 - vRim * rim), 1.0);
  #include <colorspace_fragment>
  gl_FragColor.rgb *= a;
  gl_FragColor.a = a * mix(1.0 - uGlow, 1.0, rim);
}`;

export const TRAIL_SHADERS = Object.freeze({ VERT, FRAG });

/**
 * Pass 19: the vertex shader's size and alpha shares for a particle at w (its age over the tail's length) and u (its age
 * over its own life), in JS (the shader's twin): { size, alpha } of its radius and alpha at birth.
 */
export function cometAt(w, u, shrink = 0.6, fall = 1, out = { size: 1, alpha: 1 }) {
  const W = w < 0 ? 0 : w > 1 ? 1 : w;
  const x = u <= 0.6 ? 0 : u >= 1 ? 1 : (u - 0.6) / 0.4;
  out.size = 1 - shrink * W;
  out.alpha = Math.pow(1 - W, fall) * (1 - x * x * (3 - 2 * x));
  return out;
}

/**
 * The vertex shader's colour for a particle of colour `base` (sRGB 0..1) at w (pass 18: its life u), in JS (the tests and a probe
 * read it; keep it the shader's twin): white-pink hot at birth, its own colour at `hot`, the colour squared (deeper,
 * more saturated) at the end; a glint is mixed halfway to warm white.
 */
export function trailColour(base, u, hot = 0.22, glint = 0, out = [0, 0, 0]) {
  const H = [1.0, 0.9, 0.96];
  for (let i = 0; i < 3; i++) {
    const h = base[i] + (H[i] - base[i]) * 0.78, d = base[i] * base[i] * 0.82;
    out[i] = u < hot ? h + (base[i] - h) * (u / hot) : base[i] + (d - base[i]) * ((u - hot) / (1 - hot));
  }
  if (glint > 0.5) { const W = [1.0, 0.97, 0.93]; for (let i = 0; i < 3; i++) out[i] += (W[i] - out[i]) * 0.55; }
  return out;
}

/**
 * createTrail({ THREE, cap, drag, shrink, hot, glow, tail, fall, renderOrder }) -> { mesh, emit, tick, clear, each, live, stats, dispose, time }
 * drag: how fast a particle's drift dies (1/s); tail: the tail's length on the clock (s, the longest life); shrink: the
 * share of its radius lost at the tail's end; fall: its alpha falls as (1 - w) to this power; hot: the share of the tail
 * spent cooling from white-pink to its colour; glow: the share of the core that adds light rather than covering (0
 * covers like paint, 1 adds like light).
 */
export function createTrail({ THREE = null, cap = 1024, drag = 3, shrink = 0.6, hot = 0.22, glow = 0.5, tail = 0.5, fall = 1, renderOrder = 9 } = {}) {
  const P = new Float32Array(cap * 4), Vl = new Float32Array(cap * 4), Cl = new Float32Array(cap * 4), K = new Float32Array(cap * 3);
  for (let i = 0; i < cap; i++) { P[i * 4 + 3] = -1e6; Vl[i * 4 + 3] = 0.001; }
  let head = 0, time = 0, lastEnd = -1, emitted = 0, peak = 0, liveN = 0, lo = cap, hi = -1, uploads = 0;
  let mesh = null, aP = null, aV = null, aC = null, aK = null, uniforms = null;

  if (THREE) {
    const quad = new THREE.PlaneGeometry(1, 1);
    const geometry = new THREE.InstancedBufferGeometry();
    geometry.setIndex(quad.index);
    geometry.setAttribute('position', quad.getAttribute('position'));
    geometry.setAttribute('uv', quad.getAttribute('uv'));
    aP = new THREE.InstancedBufferAttribute(P, 4);
    aV = new THREE.InstancedBufferAttribute(Vl, 4);
    aC = new THREE.InstancedBufferAttribute(Cl, 4);
    aK = new THREE.InstancedBufferAttribute(K, 3);
    for (const a of [aP, aV, aC, aK]) if (THREE.DynamicDrawUsage != null) a.setUsage(THREE.DynamicDrawUsage);
    geometry.setAttribute('aP', aP); geometry.setAttribute('aV', aV); geometry.setAttribute('aC', aC); geometry.setAttribute('aK', aK);
    geometry.instanceCount = cap;
    uniforms = { uTime: { value: 0 }, uDrag: { value: drag }, uShrink: { value: shrink }, uHot: { value: hot }, uGlow: { value: glow },
      uTail: { value: tail }, uFall: { value: fall } };
    const material = new THREE.ShaderMaterial({
      vertexShader: VERT, fragmentShader: FRAG, uniforms,
      transparent: true, depthTest: true, depthWrite: false, blending: THREE.NormalBlending, premultipliedAlpha: true,
    });
    material.toneMapped = false;
    mesh = new THREE.Mesh(geometry, material);
    mesh.name = 'cut-shot-trail';
    mesh.frustumCulled = false;
    mesh.renderOrder = renderOrder;
    mesh.visible = false;
    mesh.userData.each = each;   // for a probe's fill meter
    mesh.userData.quad = quad;
  }

  /**
   * Shed one particle at (x, y, z) drifting at (vx, vy, vz) m/s, living `life` s, colour 0..255, radius rM at birth,
   * glint 0 | 1 (twinkling) | 2 (steady), alpha 0..1, and `ago` s old already (shed between two frames).
   */
  function emit(x, y, z, vx, vy, vz, life, r, g, b, rM, glint, alpha, seed, ago = 0) {
    const i = head;
    head = (head + 1) % cap;
    const i4 = i * 4, i3 = i * 3;
    const born = time - Math.max(0, ago);
    P[i4] = x; P[i4 + 1] = y; P[i4 + 2] = z; P[i4 + 3] = born;
    Vl[i4] = vx; Vl[i4 + 1] = vy; Vl[i4 + 2] = vz; Vl[i4 + 3] = Math.max(0.001, life);
    Cl[i4] = r / 255; Cl[i4 + 1] = g / 255; Cl[i4 + 2] = b / 255; Cl[i4 + 3] = rM;
    K[i3] = glint; K[i3 + 1] = seed; K[i3 + 2] = alpha > 1 ? 1 : alpha;
    if (born + life > lastEnd) lastEnd = born + life;
    if (i < lo) lo = i;
    if (i > hi) hi = i;
    emitted++;
  }

  function mark(attr, size) {
    if (typeof attr.clearUpdateRanges === 'function' && typeof attr.addUpdateRange === 'function') {
      attr.clearUpdateRanges();
      attr.addUpdateRange(lo * size, (hi - lo + 1) * size);
    }
    attr.needsUpdate = true;
  }

  /** Advance the shared clock by dt (s) before this frame's particles are shed. */
  function tick(dt) { time += Math.max(0, Number(dt) || 0); }

  /** Close the frame: upload what was written since the last one, set the clock, show only while a particle lives. */
  function flush() {
    if (hi >= lo) {
      if (aP) { mark(aP, 4); mark(aV, 4); mark(aC, 4); mark(aK, 3); uploads++; }
      lo = cap; hi = -1;
    }
    liveN = 0;
    if (time < lastEnd) for (let i = 0; i < cap; i++) { const u = (time - P[i * 4 + 3]) / Vl[i * 4 + 3]; if (u >= 0 && u < 1) liveN++; }
    if (liveN > peak) peak = liveN;
    if (mesh) { uniforms.uTime.value = time; mesh.visible = liveN > 0; }
    return liveN;
  }

  /** Every live particle as it is drawn now: fn(x, y, z, radius m, u, glint, alpha drawn, w). For a probe and the tests. */
  const look = { size: 1, alpha: 1 };
  function each(fn) {
    for (let i = 0; i < cap; i++) {
      const i4 = i * 4, age = time - P[i4 + 3], u = age / Vl[i4 + 3];
      if (!(u >= 0 && u < 1)) continue;
      const k = (1 - Math.exp(-drag * age)) / drag, w = Math.min(1, age / tail);
      cometAt(w, u, shrink, fall, look);
      const r = Cl[i4 + 3] * look.size * (K[i * 3] > 0.5 ? 1.5 : 1);
      fn(P[i4] + Vl[i4] * k, P[i4 + 1] + Vl[i4 + 1] * k, P[i4 + 2] + Vl[i4 + 2] * k, r, u, K[i * 3], K[i * 3 + 2] * look.alpha, w);
    }
  }

  function clear() {
    for (let i = 0; i < cap; i++) P[i * 4 + 3] = -1e6;
    lastEnd = -1; liveN = 0; lo = 0; hi = cap - 1;
    if (aP) { mark(aP, 4); lo = cap; hi = -1; }
    if (mesh) mesh.visible = false;
  }

  /** Pass 20 (BUFF): the tail's length on the clock (s), for every particle in the air (a Rush runs it longer). */
  function setTail(s) { tail = Math.max(0.01, Number(s) || tail); if (uniforms) uniforms.uTail.value = tail; }

  return {
    mesh, emit, tick, flush, each, clear, cap, setTail,
    get time() { return time; },
    live: () => liveN,
    stats: () => ({ live: liveN, peak, emitted, uploads, cap }),
    dispose() {
      if (!mesh) return;
      if (mesh.parent) mesh.parent.remove(mesh);
      mesh.geometry.dispose(); mesh.material.dispose(); mesh.userData.quad.dispose();
    },
  };
}
