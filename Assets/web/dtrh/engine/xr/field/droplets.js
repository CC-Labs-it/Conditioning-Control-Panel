/* ============================================================================
 * engine/xr/field/droplets.js - what a popped soap film lets go into.
 *
 * When a bubble pops in the headset its film thins (looks.js exitLook) and a
 * few soft droplets leave its rim and fall away from the player, slowly, in
 * the bubble's own tint: no burst, no white core, nothing toward the face. A
 * detonation never makes any (it only subtracts). Every droplet of the whole
 * field is one instance of ONE instanced quad, so all of them together cost a
 * single draw call; the pool is fixed (CAP) and the oldest gives way when it
 * is full. Positions live in the field root's space (the rig-locked volume).
 * ==========================================================================*/

export const DROPLETS = Object.freeze({
  cap: 48,             // droplets alive at once, the whole field
  perPop: 5,           // full motion (reduced: 3, off: none)
  lifeS: 0.8,
  outMps: 0.22,        // off the rim, outward in the bubble's plane
  awayMps: 0.3,        // away from the player, along the bubble's direction
  gravity: 0.7,        // m/s/s, gently down
  sizeK: 0.1,          // droplet diameter as a part of the film's diameter
  alpha: 0.5,
});

const VERT = /* glsl */`
attribute vec3 aPos;
attribute vec4 aCol;
attribute float aSize;
varying vec2 vUv;
varying vec4 vCol;
void main() {
  vUv = uv;
  vCol = aCol;
  vec4 c = modelViewMatrix * vec4(aPos, 1.0);   // the droplet's centre in view space
  c.xy += position.xy * aSize;                  // a quad square to the eye
  gl_Position = projectionMatrix * c;
}`;

const FRAG = /* glsl */`
varying vec2 vUv;
varying vec4 vCol;
void main() {
  float r = length(vUv - 0.5) * 2.0;
  float a = (1.0 - smoothstep(0.35, 1.0, r)) * vCol.a;
  if (a < 0.003) discard;
  vec3 c = mix(vCol.rgb, vec3(1.0, 0.97, 0.92), 0.35 * (1.0 - smoothstep(0.0, 0.5, r)));
  gl_FragColor = vec4(c, a);
  #include <colorspace_fragment>
}`;

export function createDroplets({ THREE, renderOrder = 10.01 } = {}) {
  const N = DROPLETS.cap;
  const quad = new THREE.PlaneGeometry(1, 1);
  const geometry = new THREE.InstancedBufferGeometry();
  geometry.setIndex(quad.index);
  geometry.setAttribute('position', quad.getAttribute('position'));
  geometry.setAttribute('uv', quad.getAttribute('uv'));
  const pos = new Float32Array(N * 3), col = new Float32Array(N * 4), size = new Float32Array(N);
  const aPos = new THREE.InstancedBufferAttribute(pos, 3);
  const aCol = new THREE.InstancedBufferAttribute(col, 4);
  const aSize = new THREE.InstancedBufferAttribute(size, 1);
  if (THREE.DynamicDrawUsage != null) { aPos.setUsage(THREE.DynamicDrawUsage); aCol.setUsage(THREE.DynamicDrawUsage); aSize.setUsage(THREE.DynamicDrawUsage); }
  geometry.setAttribute('aPos', aPos);
  geometry.setAttribute('aCol', aCol);
  geometry.setAttribute('aSize', aSize);
  geometry.instanceCount = 0;
  const material = new THREE.ShaderMaterial({
    vertexShader: VERT, fragmentShader: FRAG, transparent: true, depthTest: false, depthWrite: false,
  });
  material.toneMapped = false;
  const mesh = new THREE.Mesh(geometry, material);
  mesh.name = 'xr-field-droplets';
  mesh.frustumCulled = false;
  mesh.renderOrder = renderOrder;
  mesh.visible = false;

  // the pool: plain records, reused
  const drops = [];
  for (let i = 0; i < N; i++) drops.push({ live: false, age: 0, x: 0, y: 0, z: 0, vx: 0, vy: 0, vz: 0, r: 1, g: 1, b: 1, size: 0.01, born: 0 });
  let seq = 0, emitted = 0;

  function slot() {
    let best = null;
    for (const d of drops) { if (!d.live) return d; if (!best || d.born < best.born) best = d; }
    return best;
  }

  /**
   * A film lets go at centre (cx, cy, cz) in the root's space: filmM = its radius in metres,
   * rgb = its tint (0..1), m = motion scale. The droplets leave the rim and fall away from the origin.
   */
  function emit(cx, cy, cz, filmM, rgb, m = 1) {
    if (!(m > 0)) return 0;
    const n = m >= 1 ? DROPLETS.perPop : Math.ceil(DROPLETS.perPop * 0.6);
    const len = Math.hypot(cx, cy, cz) || 1;
    const ax = cx / len, ay = cy / len, az = cz / len;   // away from the player
    // the bubble's plane: right = up x away, up' = away x right
    let rx = -az, rz = ax;                                // (0,1,0) x (ax,ay,az) = (az, 0, -ax), flipped to face the viewer
    const rl = Math.hypot(rx, rz) || 1; rx /= rl; rz /= rl;
    const ux = ay * rz, uy = az * rx - ax * rz, uz = -ay * rx;
    const k = Math.min(1, m);
    for (let i = 0; i < n; i++) {
      const d = slot();
      const ang = (i / n) * Math.PI * 2 + Math.random() * 0.8;
      const cs = Math.cos(ang), sn = Math.sin(ang);
      const ox = rx * cs + ux * sn, oy = uy * sn, oz = rz * cs + uz * sn;
      d.x = cx + ox * filmM; d.y = cy + oy * filmM; d.z = cz + oz * filmM;
      const out = DROPLETS.outMps * k * (0.7 + Math.random() * 0.6), away = DROPLETS.awayMps * k * (0.6 + Math.random() * 0.8);
      d.vx = ox * out + ax * away; d.vy = oy * out + ay * away; d.vz = oz * out + az * away;
      d.r = rgb[0]; d.g = rgb[1]; d.b = rgb[2];
      d.size = Math.max(0.004, filmM * 2 * DROPLETS.sizeK * (0.7 + Math.random() * 0.6));
      d.age = 0; d.live = true; d.born = ++seq;
    }
    emitted += n;
    return n;
  }

  /** Age, move and pack the live droplets into the instance buffers (no allocation). */
  function frame(dt, light = 1) {
    let n = 0;
    for (let i = 0; i < drops.length; i++) {
      const d = drops[i];
      if (!d.live) continue;
      d.age += dt;
      if (d.age >= DROPLETS.lifeS) { d.live = false; continue; }
      d.vy -= DROPLETS.gravity * dt;
      d.x += d.vx * dt; d.y += d.vy * dt; d.z += d.vz * dt;
      const u = d.age / DROPLETS.lifeS;
      const a = DROPLETS.alpha * (u < 0.15 ? u / 0.15 : 1 - (u - 0.15) / 0.85);
      pos[n * 3] = d.x; pos[n * 3 + 1] = d.y; pos[n * 3 + 2] = d.z;
      col[n * 4] = d.r * light; col[n * 4 + 1] = d.g * light; col[n * 4 + 2] = d.b * light; col[n * 4 + 3] = a;
      size[n] = d.size * (1 - 0.3 * u);
      n++;
    }
    geometry.instanceCount = n;
    mesh.visible = n > 0;
    if (n > 0) { aPos.needsUpdate = true; aCol.needsUpdate = true; aSize.needsUpdate = true; }
    return n;
  }

  function clear() { for (const d of drops) d.live = false; geometry.instanceCount = 0; mesh.visible = false; }

  return {
    mesh, emit, frame, clear,
    get live() { let n = 0; for (const d of drops) if (d.live) n++; return n; },
    get emitted() { return emitted; },
    dispose() { clear(); geometry.dispose(); quad.dispose(); material.dispose(); },
  };
}
