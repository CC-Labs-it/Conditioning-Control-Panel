/* ============================================================================
 * engine/xr/world/ribs.js - real rings of geometry inside the bore (VR wave 9,
 * lane P, family `ribs`). Headset only: loaded by engine/xr/world/index.js,
 * which the desktop app never reaches.
 *
 * The painted rings of engine/tunnel.js are lines in a fragment shader 5.5 m
 * away, and in a headset they read as a picture of a pipe. These ribs are solid
 * objects: one instanced, OPAQUE torus mesh, one rib every RIBS.spacing metres of
 * fall depth, RIBS.ahead of them ahead of the player and RIBS.behind just passed,
 * each placed and oriented by the tunnel's own layout.frameAtDepth so they
 * follow every bend, sitting just inside the painted wall.
 *
 *   - Look: unlit. The colour comes from the live tunnel uniforms (the very
 *     uniform objects of the tube material are shared, so every biome, chamber
 *     grade, warmth and prism scramble carries over with no CPU work), a lighter
 *     top-left and a darker bottom-right are baked in the vertex shader from one
 *     fixed lamp, and the colour falls into the live fog colour with distance
 *     exactly as the wall does (exp2, same density).
 *   - In and out: a rib is opaque, so it cannot fade by alpha. Instead it sinks
 *     into the wall: its fade (per instance, eased on the CPU, at least 300 ms
 *     each way) moves its ring out behind the painted wall and thins its tube,
 *     and the wall's depth hides it. A rib that recycles far ahead rises out of
 *     the fog like that; ribs inside a junction chamber and all ribs during a
 *     vein dive sink away and rise again after.
 *   - Cost: one draw call per eye, RIBS.tubular x RIBS.radial x 2 triangles per
 *     rib. Nothing is allocated per frame; frameAtDepth (which makes four small
 *     vectors) runs only when a rib recycles to the front, about once per
 *     spacing of travel, never per frame.
 *
 * The pure helpers (ribSlots, ribDepths, placeRib) are exported for the node
 * tests. Nothing here can say how a rib looks or feels inside a headset.
 * ==========================================================================*/

export const RIBS = Object.freeze({
  spacing: 8,          // m of fall depth between two ribs
  ahead: 14,           // ribs ahead of the player (the plan's "about 14 in sight"; XR_BUDGET.spectacle.ribs wins when it exists)
  behind: 2,           // ribs just passed, so they pass AROUND the player and out behind
  wallR: 5.5,          // engine/tunnel.js RADIUS
  inset: 0.34,         // m from the painted wall to the centre of the rib's tube when fully risen
  tube: 0.15,          // m, the rib's tube radius
  radial: 6,           // segments round the rib's tube
  tubular: 40,         // segments round the bore
  riseS: 1.2,          // s for a rib to rise out of the wall
  sinkS: 0.5,          // s for a rib to sink back into it (the comfort floor is 0.3)
  farStart: 70,        // m: from here the rib eases into the fog colour on top of the fog itself
  farEnd: 104,         // m: fully fog coloured (a rib recycles at ahead x spacing = 112 m)
});

/** The rib indices k (rib k sits at depth k * spacing) around a fall depth, oldest first. */
export function ribSlots(camDepth, spacing = RIBS.spacing, ahead = RIBS.ahead, behind = RIBS.behind) {
  const out = [];
  ribDepths(camDepth, spacing, ahead, behind, out);
  return out;
}

/** Same as ribSlots, written into `out` (no allocation when out is reused); returns the count. */
export function ribDepths(camDepth, spacing, ahead, behind, out) {
  const n = ahead + behind;
  const first = Math.floor((Number(camDepth) || 0) / spacing) - behind + 1;
  for (let i = 0; i < n; i++) out[i] = first + i;
  out.length = n;
  return n;
}

/** The instance slot a rib index lives in: a ring buffer, stable while the rib is in range. */
export function slotOf(k, n) {
  return ((k % n) + n) % n;
}

/** Write rib k's placement into a Matrix4: origin on the spine at its depth, x = binormal (right), y = normal (up),
 *  z = tangent (down the tube). Uses the tunnel's own frameAtDepth, so it follows every bend. */
export function placeRib(layout, depth, m4) {
  const f = layout.frameAtDepth(depth);
  m4.makeBasis(f.binormal, f.normal, f.tangent);
  m4.setPosition(f.pos);
  return m4;
}

/** One step of a rib's fade toward its target: rises over riseS, sinks over sinkS (linear; the shader eases it). */
export function stepFade(cur, target, dt, riseS = RIBS.riseS, sinkS = RIBS.sinkS) {
  if (target > cur) return Math.min(target, cur + dt / Math.max(0.3, riseS));
  if (target < cur) return Math.max(target, cur - dt / Math.max(0.3, sinkS));
  return cur;
}

const VERT = `
  attribute float aFade;
  uniform vec3 uBg1, uLineColor, uSpiralColor;
  uniform float uR0, uSunk, uFarStart, uFarEnd;
  varying vec3 vCol;
  varying float vFogDepth;
  varying float vFar;
  void main() {
    // a fade below 1 sinks the rib into the wall: the ring moves out, the tube thins
    float e = aFade * aFade * (3.0 - 2.0 * aFade);
    vec2 dir = normalize(position.xy + vec2(1e-6, 0.0));
    vec3 tubeOff = position - vec3(dir * uR0, 0.0);
    float ringR = mix(uSunk, uR0, e);
    vec3 p = vec3(dir * ringR, 0.0) + tubeOff * max(e, 0.05);
    // one fixed lamp, top-left and a little toward the player (rib space: x right, y up, -z back up the tube)
    vec3 L = normalize(vec3(-0.55, 0.72, -0.42));
    float lam = 0.5 + 0.5 * dot(normalize(normal), L);
    vec3 body = mix(uBg1 * 1.7, mix(uLineColor, uSpiralColor, 0.3), 0.55);
    // a brightness floor that keeps the chamber's hue: in the dark chambers the ribs sank to near black and stopped
    // reading as objects (seen in the emulated headset on the merged wave 9 build)
    float peak = max(body.r, max(body.g, body.b));
    body *= max(1.0, 0.5 / max(peak, 0.02));
    vCol = body * (0.32 + 0.95 * lam) + uLineColor * 0.35 * lam * lam * lam * lam;
    vec4 mv = modelViewMatrix * instanceMatrix * vec4(p, 1.0);
    vFogDepth = -mv.z;
    vFar = smoothstep(uFarStart, uFarEnd, length(mv.xyz));
    gl_Position = projectionMatrix * mv;
  }`;

const FRAG = `
  uniform vec3 uFogColor;
  uniform float uFogDensity;
  varying vec3 vCol;
  varying float vFogDepth;
  varying float vFar;
  void main() {
    float f = 1.0 - exp(-uFogDensity * uFogDensity * vFogDepth * vFogDepth);
    gl_FragColor = vec4(mix(vCol, uFogColor, clamp(max(f, vFar), 0.0, 1.0)), 1.0);
  }`;

/**
 * Build the ribs. THREE = the three.js namespace; layout = the live tube layout (mutated in place on a rebase, so
 * it is read fresh every time); uniforms = the tunnel material's uniforms (shared, never copied); count = ribs
 * ahead. Returns { mesh, update(camDepth, dt, hideFn), dispose, stats() }.
 */
export function createRibs({ THREE, layout, uniforms, ahead = RIBS.ahead }) {
  const n = ahead + RIBS.behind;
  const R0 = RIBS.wallR - RIBS.inset;
  const geo = new THREE.TorusGeometry(R0, RIBS.tube, RIBS.radial, RIBS.tubular);
  const fadeArr = new Float32Array(n);
  const fadeAttr = new THREE.InstancedBufferAttribute(fadeArr, 1);
  fadeAttr.setUsage(THREE.DynamicDrawUsage);
  geo.setAttribute('aFade', fadeAttr);
  const u = uniforms || {};
  const mat = new THREE.ShaderMaterial({
    uniforms: {
      uBg1: u.uBg1 || { value: new THREE.Color(0x2b1024) },
      uLineColor: u.uLineColor || { value: new THREE.Color(0xff69b4) },
      uSpiralColor: u.uSpiralColor || { value: new THREE.Color(0xe56cc0) },
      uFogColor: u.uFogColor || { value: new THREE.Color(0x220d1e) },
      uFogDensity: u.uFogDensity || { value: 0.02 },
      uR0: { value: R0 },
      uSunk: { value: RIBS.wallR + RIBS.tube + 0.08 },
      uFarStart: { value: RIBS.farStart },
      uFarEnd: { value: RIBS.farEnd },
    },
    vertexShader: VERT,
    fragmentShader: FRAG,
  });
  const mesh = new THREE.InstancedMesh(geo, mat, n);
  mesh.name = 'xr-ribs';
  mesh.frustumCulled = false;            // the instance bounds would go stale as ribs recycle
  mesh.instanceMatrix.setUsage(THREE.DynamicDrawUsage);

  const slotK = new Array(n).fill(null);  // which rib index each slot holds
  const ks = new Array(n);
  const m4 = new THREE.Matrix4();
  let spine = null, shown = 0;

  /** hide(depth) -> true when the rib at that depth should sink into the wall (a vein dive, a junction chamber). */
  function update(camDepth, dt, hide) {
    const reseat = layout.spine !== spine;   // a rebase swapped the spine: every rib moves
    spine = layout.spine;
    ribDepths(camDepth, RIBS.spacing, ahead, RIBS.behind, ks);
    let moved = false;
    shown = 0;
    for (let i = 0; i < n; i++) {
      const k = ks[i];
      const s = slotOf(k, n);
      const depth = k * RIBS.spacing;
      if (reseat || slotK[s] !== k) {
        slotK[s] = k;
        placeRib(layout, depth, m4);
        mesh.setMatrixAt(s, m4);
        fadeArr[s] = 0;                      // a new rib rises out of the wall (far ahead, inside the fog)
        moved = true;
      }
      const target = (hide && hide(depth)) ? 0 : 1;
      fadeArr[s] = stepFade(fadeArr[s], target, dt);
      if (fadeArr[s] > 0.02) shown++;
    }
    if (moved) mesh.instanceMatrix.needsUpdate = true;
    fadeAttr.needsUpdate = true;
  }

  function dispose() {
    if (mesh.parent) mesh.parent.remove(mesh);
    geo.dispose();
    mat.dispose();
    if (typeof mesh.dispose === 'function') mesh.dispose();
  }

  return {
    mesh, update, dispose,
    count: n,
    trianglesPerEye: n * RIBS.radial * RIBS.tubular * 2,
    stats: () => ({ instances: n, shown, spacing: RIBS.spacing }),
    _fades: fadeArr, _slots: slotK,
  };
}
