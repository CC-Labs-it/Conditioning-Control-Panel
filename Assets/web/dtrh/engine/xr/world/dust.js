/* ============================================================================
 * engine/xr/world/dust.js - fine dust hanging round the head (VR wave 9, lane P,
 * family `dust`, option `near`). Headset only: loaded by engine/xr/world/index.js,
 * which the desktop app never reaches.
 *
 * About 1,500 small soft motes in a cylinder round the head, from half a metre
 * out to the wall and a long way down the tube, in ONE instanced draw. The motes
 * live in rig space (a child of xr.rig, whose -Z is the way the fall travels),
 * so when the head moves inside the rig the near motes shift against the far
 * ones, the ribs and the wall. All the motion is in the vertex shader: every mote
 * keeps its seed, and one uniform (uTravel, how far the dust has closed on the
 * player) wraps the whole cloud along the fall axis, so the CPU does nothing per
 * mote.
 *
 *   - The dust closes on the player SLOWER than the walls stream, at a capped
 *     speed that barely grows with the fall speed (closingFor(), the idea of
 *     closingSpeed in engine/xr/cards/wallCards.js), so dust, ribs and wall
 *     slide at different rates.
 *   - Density falls as the headset speed scale rises (densityFor()).
 *   - Nothing is ever drawn nearer than NEAR_FLOOR to the head: the cylinder's
 *     inner radius starts there, a mote the head comes close to is pushed out to
 *     the floor and faded away below floor + 0.25 m.
 *   - Each mote is a few pixels, additive but dim, depth tested and never depth
 *     written; both ends of the cylinder fade, so nothing pops at the wrap.
 *   - Option `near`: stream (the default: from 0.5 m, gentle closing), drift
 *     (sparser, from 1 m, slower) and rush (denser, each mote a short streak
 *     along the fall). A switch eases every value over about a second.
 *   - The pop boost (option `boost` = streak, see index.js) lengthens the motes
 *     into streaks instead of speeding the rig.
 *   - Reserved for wave 10, present now: uHandL / uHandR (rig-space point, and
 *     a radius that is 0 when no hand is tracked) push motes within the radius
 *     aside by up to PUSH_M; uPull (rig-space point, strength 0 = off) draws
 *     motes toward a point.
 *
 * moteAt() is the shader's placement written again in JavaScript for the node
 * tests (the wrap, the cylinder, the head floor). Nothing here can say how the
 * dust looks or feels inside a headset.
 * ==========================================================================*/

export const DUST = Object.freeze({
  count: 1500,         // XR_BUDGET.spectacle.dust wins when it exists
  rMax: 5.05,          // m from the fall axis: just inside the ribs and the painted wall (5.5)
  front: 26,           // m ahead of the head where a mote is born (inside the fog's haze)
  back: 1.5,           // m behind the head where it wraps
  nearFloor: 0.5,      // m: nothing nearer the head than this
  size: 0.008,         // m, a mote's soft core at the base size
  minAngle: 0.0022,    // rad: a far mote never shrinks under about two pixels of the Quest 3 eye buffer
  pushM: 0.05,         // m, the most a hand pushes a mote aside (wave 10)
  handR: 0.25,         // m, the radius a tracked hand pushes within
  easeS: 1.1,          // s, how long an option change takes to settle
});

// The three near-field choices. closing = min(cap, base + gain * max(0, v - base)) metres a second when the fall
// travels at v; dens = the share of the motes shown at speed scale 1; stretch = streak length (1 = round).
export const NEAR = Object.freeze({
  stream: Object.freeze({ rMin: 0.5, dens: 0.7, base: 1.8, gain: 0.03, cap: 3.0, stretch: 1, alpha: 0.55 }),
  drift: Object.freeze({ rMin: 1.0, dens: 0.42, base: 1.0, gain: 0.015, cap: 1.8, stretch: 1, alpha: 0.45 }),
  rush: Object.freeze({ rMin: 0.5, dens: 1.0, base: 2.8, gain: 0.05, cap: 4.5, stretch: 4.5, alpha: 0.42 }),
});
export const NEAR_CHOICES = Object.freeze(['stream', 'drift', 'rush']);

const nearOf = (name) => NEAR[name] || NEAR.stream;

/** How fast the dust closes on the player (m/s) at fall speed v under a near choice: the fall itself up to base,
 *  then only gain of anything faster, never above cap. Always at most v. */
export function closingFor(v, name = 'stream') {
  const p = nearOf(name);
  const s = Math.max(0, Number(v) || 0);
  const c = s <= p.base ? s : p.base + p.gain * (s - p.base);
  return Math.min(c, p.cap);
}

/** The share of the motes shown under a near choice at a headset speed scale: falls as the scale rises. */
export function densityFor(name = 'stream', speedScale = 1) {
  const p = nearOf(name);
  const u = Math.min(1, Math.max(0, ((Number(speedScale) || 1) - 1) / 3));
  return p.dens * (1 - 0.45 * u * u * (3 - 2 * u));
}

/** Streak length for a near choice plus a pop boost (boost = the director's gated boost, units a second). */
export function stretchFor(name = 'stream', boost = 0) {
  const b = Math.min(1, Math.max(0, (Number(boost) || 0) / 6));
  return nearOf(name).stretch + 5 * b * b * (3 - 2 * b);
}

/** A seeded mote: [radius share, angle, axial share, rank], each in [0, 1) except the angle (radians). */
export function seedMotes(n, rand = Math.random) {
  const seeds = new Float32Array(n * 4);
  const jit = new Float32Array(n * 2);
  for (let i = 0; i < n; i++) {
    seeds[i * 4] = rand();                      // radius share: uniform in radius, so more motes sit near the head
    seeds[i * 4 + 1] = rand() * Math.PI * 2;    // angle round the axis
    seeds[i * 4 + 2] = rand();                  // where along the cylinder
    seeds[i * 4 + 3] = (i + rand()) / n;        // rank: shown when rank < density (spread evenly so thinning is even)
    jit[i * 2] = 0.6 + rand() * 0.8;            // size jitter
    jit[i * 2 + 1] = rand() * Math.PI * 2;      // twinkle phase
  }
  return { seeds, jit };
}

/**
 * The shader's placement in JavaScript (tests). seed = [r, angle, z, rank]; p = { rMin, rMax, front, back,
 * travel, head:{x,y,z}, nearFloor, density }. Returns { x, y, z, along, alpha } in rig space (-z = ahead).
 */
export function moteAt(seed, p) {
  const W = p.front + p.back;
  const r = p.rMin + (p.rMax - p.rMin) * seed[0];
  let x = r * Math.cos(seed[1]), y = r * Math.sin(seed[1]);
  const s = (((seed[2] * W + p.travel) % W) + W) % W;
  const along = p.front - s;
  let z = -along;
  let alpha = (1 - smoothstepJs(p.front - 4, p.front, along)) * smoothstepJs(-p.back, -p.back + 1, along);
  const h = p.head || { x: 0, y: 0, z: 0 };
  let dx = x - h.x, dy = y - h.y, dz = z - h.z;
  const L = Math.hypot(dx, dy, dz);
  if (L < p.nearFloor) {
    const k = L > 1e-4 ? p.nearFloor / L : 0;
    if (k) { x = h.x + dx * k; y = h.y + dy * k; z = h.z + dz * k; }
    else { x = h.x + p.nearFloor; y = h.y; z = h.z; }
  }
  dx = x - h.x; dy = y - h.y; dz = z - h.z;
  alpha *= smoothstepJs(p.nearFloor, p.nearFloor + 0.25, Math.hypot(dx, dy, dz));
  if (p.density != null) alpha *= 1 - smoothstepJs(p.density - 0.05, p.density, seed[3]);
  return { x, y, z, along, alpha };
}

function smoothstepJs(a, b, x) {
  const t = Math.min(1, Math.max(0, (x - a) / (b - a)));
  return t * t * (3 - 2 * t);
}

const VERT = `
  attribute vec4 aSeed;   // radius share, angle, axial share, rank
  attribute vec2 aJit;    // size jitter, twinkle phase
  uniform vec2 uR;        // rMin, rMax
  uniform vec2 uLen;      // front, back
  uniform float uTravel, uDensity, uStretch, uSize, uMinAng, uAlpha, uNear, uTime, uPushM;
  uniform vec3 uHead;
  uniform vec4 uHandL, uHandR, uPull;
  uniform float uFogDensity;
  varying vec2 vUv;
  varying float vA;

  vec3 pushAside(vec3 p, vec4 hand) {
    if (hand.w <= 0.0) return p;
    vec3 d = p - hand.xyz;
    float l = length(d);
    if (l >= hand.w || l < 1e-4) return p;
    float k = 1.0 - l / hand.w;
    return p + d / l * uPushM * k * k;
  }

  void main() {
    float W = uLen.x + uLen.y;
    float r = mix(uR.x, uR.y, aSeed.x);
    // a slow wander of a few centimetres so the dust hangs rather than sits
    float wob = 0.03 * sin(uTime * 0.31 + aJit.y * 3.0);
    vec3 p = vec3((r + wob) * cos(aSeed.y), (r + wob) * sin(aSeed.y), 0.0);
    float s = mod(aSeed.z * W + uTravel, W);
    float along = uLen.x - s;
    p.z = -along;
    // (GLSL leaves smoothstep with its edges reversed undefined, so every fade-down is written as 1 - smoothstep)
    float a = (1.0 - smoothstep(uLen.x - 4.0, uLen.x, along)) * smoothstep(-uLen.y, -uLen.y + 1.0, along);
    // wave 10: hands push motes aside, a pull point draws them in (all neutral until something feeds them)
    p = pushAside(p, uHandL);
    p = pushAside(p, uHandR);
    if (uPull.w > 0.0) {
      vec3 d = uPull.xyz - p;
      float k = uPull.w * clamp(1.0 - length(d) / 1.5, 0.0, 1.0);
      p += d * k * 0.6;
    }
    // the head floor: never nearer than uNear, faded away below uNear + 0.25
    vec3 dh = p - uHead;
    float lh = length(dh);
    if (lh < uNear) p = uHead + (lh > 1e-4 ? dh / lh : vec3(1.0, 0.0, 0.0)) * uNear;
    a *= smoothstep(uNear, uNear + 0.25, length(p - uHead));
    // thinning: a mote shows while its rank is under the density
    a *= 1.0 - smoothstep(uDensity - 0.05, uDensity, aSeed.w);
    a *= 0.78 + 0.22 * sin(uTime * 0.8 + aJit.y);
    vec4 mv = modelViewMatrix * vec4(p, 1.0);
    float dist = length(mv.xyz);
    a *= exp(-uFogDensity * uFogDensity * dist * dist * 0.6);
    vA = a * uAlpha;
    vUv = position.xy;
    if (vA < 0.003) { gl_Position = vec4(2.0, 2.0, 2.0, 1.0); return; }   // shown nowhere, costs no fill
    // a view-facing quad whose long side follows the fall axis as seen from here
    vec3 n = mv.xyz / dist;
    vec3 D = normalize(mat3(modelViewMatrix) * vec3(0.0, 0.0, -1.0));
    vec3 side = cross(D, n);
    float sl = length(side);
    side = sl > 1e-3 ? side / sl : vec3(1.0, 0.0, 0.0);
    vec3 up = cross(n, side);
    float size = max(uSize * aJit.x, dist * uMinAng);
    float tall = size * (1.0 + (uStretch - 1.0) * sl);
    mv.xyz += side * position.x * size + up * position.y * tall;
    gl_Position = projectionMatrix * mv;
  }`;

const FRAG = `
  uniform vec3 uLineColor;
  varying vec2 vUv;
  varying float vA;
  void main() {
    float r2 = dot(vUv, vUv);
    float a = exp(-r2 * 3.2) * vA;
    vec3 col = mix(uLineColor, vec3(1.0, 0.93, 0.85), 0.55);
    gl_FragColor = vec4(col, a);
  }`;

/**
 * Build the dust. THREE = the three.js namespace; uniforms = the tunnel material's uniforms (shared: the line
 * colour and the fog density); count = motes; near = the starting choice; rand = a seeded random for tests.
 * Returns { mesh, update(dt, s), setNear(name), setHands(left, right), setPull(x, y, z, strength), dispose, stats }.
 */
export function createDust({ THREE, uniforms, count = DUST.count, near = 'stream', rand = Math.random }) {
  const n = Math.max(1, count | 0);
  const geo = new THREE.InstancedBufferGeometry();
  geo.setAttribute('position', new THREE.Float32BufferAttribute([-1, -1, 0, 1, -1, 0, 1, 1, 0, -1, 1, 0], 3));
  geo.setIndex([0, 1, 2, 0, 2, 3]);
  const { seeds, jit } = seedMotes(n, rand);
  geo.setAttribute('aSeed', new THREE.InstancedBufferAttribute(seeds, 4));
  geo.setAttribute('aJit', new THREE.InstancedBufferAttribute(jit, 2));
  geo.instanceCount = n;
  const u = uniforms || {};
  let cur = nearOf(near), name = NEAR[near] ? near : 'stream';
  const U = {
    uR: { value: new THREE.Vector2(cur.rMin, DUST.rMax) },
    uLen: { value: new THREE.Vector2(DUST.front, DUST.back) },
    uTravel: { value: 0 },
    uDensity: { value: densityFor(name, 1) },
    uStretch: { value: cur.stretch },
    uSize: { value: DUST.size },
    uMinAng: { value: DUST.minAngle },
    uAlpha: { value: 0 },                 // eases up on the first frames: the dust fades in, never appears
    uNear: { value: DUST.nearFloor },
    uTime: { value: 0 },
    uPushM: { value: DUST.pushM },
    uHead: { value: new THREE.Vector3() },
    uHandL: { value: new THREE.Vector4(0, 0, 0, 0) },
    uHandR: { value: new THREE.Vector4(0, 0, 0, 0) },
    uPull: { value: new THREE.Vector4(0, 0, 0, 0) },
    uFogDensity: u.uFogDensity || { value: 0.02 },
    uLineColor: u.uLineColor || { value: new THREE.Color(0xff69b4) },
  };
  const mat = new THREE.ShaderMaterial({
    uniforms: U, vertexShader: VERT, fragmentShader: FRAG,
    transparent: true, depthTest: true, depthWrite: false, blending: THREE.AdditiveBlending,
  });
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'xr-dust';
  mesh.frustumCulled = false;   // the motes are placed in the shader
  mesh.renderOrder = 2;

  let closing = 0, alphaNow = 0, fadeOut = false;

  /** s = { v: fall speed (m/s), speedScale, boost, head: Vector3 (rig space), dt } */
  function update(dt, s) {
    const k = 1 - Math.exp(-Math.max(0, dt) / (DUST.easeS / 3));   // about easeS to settle
    closing = closingFor(s.v, name);
    const W = DUST.front + DUST.back;
    U.uTravel.value = (U.uTravel.value + closing * dt) % W;
    U.uTime.value = (U.uTime.value + dt) % 1000;
    U.uR.value.x += (cur.rMin - U.uR.value.x) * k;
    U.uDensity.value += (densityFor(name, s.speedScale) - U.uDensity.value) * k;
    U.uStretch.value += (stretchFor(name, s.boost) - U.uStretch.value) * k;
    const aim = fadeOut ? 0 : cur.alpha;
    alphaNow += (aim - alphaNow) * k;
    U.uAlpha.value = alphaNow;
    if (s.head) U.uHead.value.copy(s.head);
  }

  function setNear(next) {
    if (!NEAR[next]) return name;
    name = next;
    cur = NEAR[next];
    return name;
  }

  /** Hand points in rig space (Vector3 or null when untracked). */
  function setHands(left, right) {
    const put = (u4, p) => { if (p) u4.set(p.x, p.y, p.z, DUST.handR); else u4.w = 0; };
    put(U.uHandL.value, left);
    put(U.uHandR.value, right);
  }

  function setPull(x, y, z, strength) {
    U.uPull.value.set(+x || 0, +y || 0, +z || 0, Math.min(1, Math.max(0, +strength || 0)));
  }

  function dispose() {
    if (mesh.parent) mesh.parent.remove(mesh);
    geo.dispose();
    mat.dispose();
  }

  return {
    mesh, update, setNear, setHands, setPull, dispose,
    count: n,
    trianglesPerEye: n * 2,
    near: () => name,
    uniforms: U,
    setFadeOut(v) { fadeOut = !!v; },
    stats: () => ({
      motes: n, near: name, closing: Math.round(closing * 100) / 100,
      density: Math.round(U.uDensity.value * 1000) / 1000, stretch: Math.round(U.uStretch.value * 100) / 100,
      shown: Math.round(n * U.uDensity.value), rMin: Math.round(U.uR.value.x * 100) / 100,
    }),
  };
}
