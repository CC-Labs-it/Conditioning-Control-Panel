/* ============================================================================
 * dome/cut/words/fx/sparks.js - the words' particles in one draw (lane
 * WORDFX). Browser only.
 *
 * Debris of a cut (glass shards, ember streaks, gel drops, a chrome ring and
 * its glints, neon motes, hologram bands, plastic bubbles), the motes a
 * trigger sheds from its own letters while it flies, and the soft halo behind
 * a trigger. One pool of SPARKS.max particles made once, simulated on the CPU
 * in typed arrays, drawn as camera-facing quads of one InstancedBufferGeometry
 * with additive light and no depth write (they glow, they never hide). The
 * halos are written fresh every frame in front of the simulated ones (sticky:
 * they follow their word, they have no life of their own).
 * ==========================================================================*/

export const SPARKS = Object.freeze({ max: 640, halos: 8, renderOrder: 13 });

const VERT = /* glsl */`
attribute vec4 aPos;
attribute vec4 aVel;
attribute vec4 aCol;
varying vec2 vUv;
varying vec4 vCol;
varying float vShape;
void main() {
  vec4 c = modelViewMatrix * vec4(aPos.xyz, 1.0);
  vec2 q = position.xy * 2.0;
  // every shard and glint turned its own way (round shapes do not care)
  float ang = fract(sin(float(gl_InstanceID) * 12.9898) * 43758.5453) * 6.2832;
  vUv = (aVel.w > 1.5 && aVel.w < 2.5) || aVel.w > 4.5 ? mat2(cos(ang), sin(ang), -sin(ang), cos(ang)) * q : q; vCol = aCol; vShape = aVel.w;
  float s = aPos.w;
  vec2 off = q * s;
  if (aVel.w > 0.5 && aVel.w < 1.5) {
    vec3 vv = mat3(modelViewMatrix) * aVel.xyz;
    float L = length(vv.xy);
    if (L > 1e-4) {
      vec2 d = vv.xy / L;
      vec2 nn = vec2(-d.y, d.x);
      off = d * q.x * (s + L * 0.05) + nn * q.y * s * 0.45;
    }
  }
  c.xy += off;
  gl_Position = projectionMatrix * c;
}`;

const FRAG = /* glsl */`
varying vec2 vUv;
varying vec4 vCol;
varying float vShape;
void main() {
  float r = length(vUv);
  float a;
  int s = int(vShape + 0.5);
  if (s == 0 || s == 1) { a = exp(-r * r * 3.2); }
  else if (s == 2) {                       // a shard: a sharp splinter with a bright edge
    // a long thin triangle, brighter at its edges
    float d = max(abs(vUv.y) - (1.0 - vUv.x) * 0.32, abs(vUv.x) - 0.95);
    a = (1.0 - smoothstep(-0.04, 0.04, d)) * (0.55 + 0.45 * smoothstep(-0.25, -0.02, d));
  }
  else if (s == 3) { a = exp(-pow((r - 0.78) / 0.09, 2.0)) * (1.0 - smoothstep(0.92, 1.0, r)); }
  else if (s == 4) { a = exp(-pow((r - 0.75) / 0.1, 2.0)) + exp(-dot(vUv - vec2(-0.3, 0.32), vUv - vec2(-0.3, 0.32)) * 40.0) * 0.8; }
  else if (s == 5) { vec2 p = abs(vUv); a = (1.0 - smoothstep(0.75, 1.0, p.x)) * (1.0 - smoothstep(0.12, 0.3, p.y)); }
  else { vec2 p = abs(vUv); a = exp(-p.x * 9.0) * exp(-p.y * 1.6) + exp(-p.y * 9.0) * exp(-p.x * 1.6) + exp(-r * r * 6.0) * 0.6; }
  a *= vCol.a;
  if (a < 0.003) discard;
  gl_FragColor = vec4(vCol.rgb * a, a);
}`;

export function createSparks(THREE, { parent, max = SPARKS.max }) {
  const geo = new THREE.InstancedBufferGeometry();
  const plane = new THREE.PlaneGeometry(1, 1);
  geo.index = plane.index;
  geo.setAttribute('position', plane.getAttribute('position'));
  const mk = () => { const a = new THREE.InstancedBufferAttribute(new Float32Array(max * 4), 4); a.setUsage(THREE.DynamicDrawUsage); return a; };
  const aPos = mk(), aVel = mk(), aCol = mk();
  geo.setAttribute('aPos', aPos); geo.setAttribute('aVel', aVel); geo.setAttribute('aCol', aCol);
  geo.instanceCount = 0;
  const mat = new THREE.ShaderMaterial({ vertexShader: VERT, fragmentShader: FRAG, transparent: true, depthWrite: false, depthTest: true,
    blending: THREE.CustomBlending, blendSrc: THREE.OneFactor, blendDst: THREE.OneFactor, blendEquation: THREE.AddEquation });
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'cut-wordfx-sparks';
  mesh.frustumCulled = false;
  mesh.renderOrder = SPARKS.renderOrder;
  parent.add(mesh);

  // the simulation, struct of arrays
  const F = (k) => new Float32Array(max * k);
  const p = F(3), v = F(3), col = F(3), life = F(1), age = F(1), size = F(1), grow = F(1), grav = F(1), drag = F(1), shape = F(1), a0 = F(1), flick = F(1);
  let alive = 0;
  let extra = 0;   // sticky particles written this frame (halos)
  let spawned = 0;

  function spawn(x, y, z, vx, vy, vz, sz, lf, r, g, b, alpha, shp, gravity = 0, dragK = 0, growMps = 0, flickS = 0) {
    if (alive >= max - SPARKS.halos) return false;
    const i = alive++;
    p[i * 3] = x; p[i * 3 + 1] = y; p[i * 3 + 2] = z;
    v[i * 3] = vx; v[i * 3 + 1] = vy; v[i * 3 + 2] = vz;
    col[i * 3] = r; col[i * 3 + 1] = g; col[i * 3 + 2] = b;
    life[i] = Math.max(0.05, lf); age[i] = 0; size[i] = sz; grow[i] = growMps; grav[i] = gravity; drag[i] = dragK; shape[i] = shp; a0[i] = alpha; flick[i] = flickS;
    spawned++;
    return true;
  }

  function step(dt) {
    let j = 0;
    for (let i = 0; i < alive; i++) {
      const ag = age[i] + dt;
      if (ag >= life[i]) continue;
      if (j !== i) {
        p[j * 3] = p[i * 3]; p[j * 3 + 1] = p[i * 3 + 1]; p[j * 3 + 2] = p[i * 3 + 2];
        v[j * 3] = v[i * 3]; v[j * 3 + 1] = v[i * 3 + 1]; v[j * 3 + 2] = v[i * 3 + 2];
        col[j * 3] = col[i * 3]; col[j * 3 + 1] = col[i * 3 + 1]; col[j * 3 + 2] = col[i * 3 + 2];
        life[j] = life[i]; size[j] = size[i]; grow[j] = grow[i]; grav[j] = grav[i]; drag[j] = drag[i]; shape[j] = shape[i]; a0[j] = a0[i]; flick[j] = flick[i];
      }
      age[j] = ag;
      const d = Math.max(0, 1 - drag[j] * dt);
      v[j * 3] *= d; v[j * 3 + 2] *= d;
      v[j * 3 + 1] = v[j * 3 + 1] * d - grav[j] * dt;
      p[j * 3] += v[j * 3] * dt; p[j * 3 + 1] += v[j * 3 + 1] * dt; p[j * 3 + 2] += v[j * 3 + 2] * dt;
      size[j] += grow[j] * dt;
      j++;
    }
    alive = j;
  }

  function begin() { extra = 0; }
  /** A sticky particle for this frame only (a halo). */
  function sticky(x, y, z, sz, r, g, b, alpha, shp = 0) {
    if (extra >= SPARKS.halos) return;
    const o = extra * 4;
    aPos.array[o] = x; aPos.array[o + 1] = y; aPos.array[o + 2] = z; aPos.array[o + 3] = sz;
    aVel.array[o] = 0; aVel.array[o + 1] = 0; aVel.array[o + 2] = 0; aVel.array[o + 3] = shp;
    aCol.array[o] = r; aCol.array[o + 1] = g; aCol.array[o + 2] = b; aCol.array[o + 3] = alpha;
    extra++;
  }
  function end() {
    let n = extra;
    for (let i = 0; i < alive; i++, n++) {
      const o = n * 4;
      const u = age[i] / life[i];
      // in fast, out slow; a neon mote flickers its way out
      let al = a0[i] * Math.min(1, u * 8) * (1 - u) * (1 - u * 0.4);
      if (flick[i] > 0 && age[i] < flick[i]) al *= 0.55 + 0.45 * Math.sin(age[i] * 38 + i);
      aPos.array[o] = p[i * 3]; aPos.array[o + 1] = p[i * 3 + 1]; aPos.array[o + 2] = p[i * 3 + 2]; aPos.array[o + 3] = size[i];
      aVel.array[o] = v[i * 3]; aVel.array[o + 1] = v[i * 3 + 1]; aVel.array[o + 2] = v[i * 3 + 2]; aVel.array[o + 3] = shape[i];
      aCol.array[o] = col[i * 3]; aCol.array[o + 1] = col[i * 3 + 1]; aCol.array[o + 2] = col[i * 3 + 2]; aCol.array[o + 3] = al;
    }
    geo.instanceCount = n;
    mesh.visible = n > 0;
    if (n) { aPos.needsUpdate = true; aVel.needsUpdate = true; aCol.needsUpdate = true; }
  }
  return {
    mesh, spawn, step, begin, sticky, end,
    alive: () => alive, spawned: () => spawned, drawn: () => geo.instanceCount,
    clear() { alive = 0; },
    dispose() { if (mesh.parent) mesh.parent.remove(mesh); geo.dispose(); plane.dispose(); mat.dispose(); },
  };
}
