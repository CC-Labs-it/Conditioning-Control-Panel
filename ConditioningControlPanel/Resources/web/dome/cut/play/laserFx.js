/* ============================================================================
 * dome/cut/play/laserFx.js - pass 22 (lane BLADE), the Laser's look. The beam
 * itself rides the aim lines' draw (index.js LINE, uBeam for hand 1); here are
 * the parts that are not the beam:
 *   - the afterimages: three thin ghosts of the beam behind a swing, ONE merged
 *     ribbon mesh (the laser's only draw of its own, +1 while it runs, none at
 *     rest), compiled at mount;
 *   - the ring at the right hand: ten ticks in the laser's colour, a steady
 *     glow when full, and the pilot beam (6 cm, breathing at 0.5 Hz);
 *   - the motes along the beam.
 * The ring, the pilot and the motes go on the sprite layer that already draws
 * (fxSprites), so they cost no draw. Motion low drops the ghosts and the motes.
 * ==========================================================================*/

import { BEAM, pilotBreath } from './laser.js';

export const LASER_RING = Object.freeze({
  ticks: 10,            // one per picture card or word (LASER.chargeCuts)
  r: 0.028,             // as the Stillness ring at the other hand (still.js CHARGE.r)
  rFlat: 0.016,
  tickR: 0.0048,
  offA: 0.3,            // an unlit tick
  trackA: 0.3,
  readyA: 0.2,
  forward: 0.025,
  flatM: 0.6,
  flatOff: 0.02,        // the flat page: left of and below the pointer (the Stillness ring is right of it)
});

const ROWS = 8;
const GHOST_VERT = /* glsl */`
attribute float aS;
attribute float aSide;
attribute float aG;
uniform vec3 uB[${BEAM.ghosts}];
uniform vec3 uT[${BEAM.ghosts}];
uniform float uA[${BEAM.ghosts}];
uniform vec2 uW;
varying float vX; varying float vA; varying float vS;
void main() {
  int g = int(aG + 0.5);
  vec3 b = uB[0]; vec3 t = uT[0]; float a = uA[0];
  if (g == 1) { b = uB[1]; t = uT[1]; a = uA[1]; }
  if (g == 2) { b = uB[2]; t = uT[2]; a = uA[2]; }
  vec4 wp = modelMatrix * vec4(mix(b, t, aS), 1.0);
  vec3 wd = normalize(mat3(modelMatrix) * (t - b) + vec3(0.0, 1e-6, 0.0));
  vec3 side = cross(wd, wp.xyz - cameraPosition);
  float sl = length(side);
  side = sl > 1e-6 ? side / sl : vec3(1.0, 0.0, 0.0);
  wp.xyz += side * aSide * mix(uW.x, uW.y, aS) * (a > 0.0 ? 1.0 : 0.0);
  vX = aSide; vA = a; vS = aS;
  gl_Position = projectionMatrix * viewMatrix * wp;
}`;
const GHOST_FRAG = /* glsl */`
uniform vec3 uCol;
varying float vX; varying float vA; varying float vS;
void main() {
  float x = abs(vX);
  float a = exp(-x * x * 6.0) * vA * smoothstep(0.0, 0.08, vS) * (1.0 - 0.5 * vS);
  if (a < 0.003) discard;
  gl_FragColor = vec4(uCol, clamp(a, 0.0, 1.0));
  #include <colorspace_fragment>
}`;

export function createLaserFx({ THREE }) {
  const G = BEAM.ghosts, per = (ROWS + 1) * 2, n = per * G;
  let mesh = null, geo = null, mat = null, U = null;
  if (THREE) {
    const aS = new Float32Array(n), aSide = new Float32Array(n), aG = new Float32Array(n);
    const index = [];
    for (let g = 0; g < G; g++) {
      for (let r = 0; r <= ROWS; r++) {
        const v = g * per + r * 2;
        aS[v] = aS[v + 1] = r / ROWS; aSide[v] = -1; aSide[v + 1] = 1; aG[v] = aG[v + 1] = g;
        if (r < ROWS) index.push(v, v + 1, v + 2, v + 1, v + 3, v + 2);
      }
    }
    geo = new THREE.BufferGeometry();
    geo.setAttribute('position', new THREE.BufferAttribute(new Float32Array(n * 3), 3));
    geo.setAttribute('aS', new THREE.BufferAttribute(aS, 1));
    geo.setAttribute('aSide', new THREE.BufferAttribute(aSide, 1));
    geo.setAttribute('aG', new THREE.BufferAttribute(aG, 1));
    geo.setIndex(index);
    U = {
      uB: { value: [0, 1, 2].map(() => new THREE.Vector3()) }, uT: { value: [0, 1, 2].map(() => new THREE.Vector3(0, 0, -1)) },
      uA: { value: [0, 0, 0] }, uW: { value: new THREE.Vector2(BEAM.w0 * 0.6, BEAM.w1 * 0.5) },
      uCol: { value: new THREE.Color(1, 0.6, 0.9) },
    };
    mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: GHOST_VERT, fragmentShader: GHOST_FRAG, transparent: true,
      depthTest: true, depthWrite: false, blending: THREE.AdditiveBlending, side: THREE.DoubleSide });
    mat.toneMapped = false;
    mesh = new THREE.Mesh(geo, mat);
    mesh.name = 'cut-laser-ghosts';
    mesh.frustumCulled = false;
    mesh.renderOrder = 9;
    mesh.visible = false;
  }

  // the beam's recent poses, to draw the ghosts from (a ring buffer, no allocation in a frame)
  const HN = 32;
  const hist = [];
  for (let i = 0; i < HN; i++) hist.push({ t: -1e9, b: { x: 0, y: 0, z: 0 }, e: { x: 0, y: 0, z: -1 } });
  let head = 0, drawn = 0, peakGhosts = 0, maxDeg = 0, noPose = 0, calls = 0;
  const st = { ghostFrames: 0, motes: 0, pilots: 0, rings: 0 };

  function note(t, b, e) {
    head = (head + 1) % HN;
    const h = hist[head];
    h.t = t; h.b.x = b.x; h.b.y = b.y; h.b.z = b.z; h.e.x = e.x; h.e.y = e.y; h.e.z = e.z;
  }
  function forget() { for (const h of hist) h.t = -1e9; if (mesh) mesh.visible = false; if (U) U.uA.value.fill(0); drawn = 0; }
  function at(t) {
    let bestH = null;
    for (let k = 0; k < HN; k++) { const h = hist[(head - k + HN) % HN]; if (h.t <= t) { bestH = h; break; } }
    return bestH && bestH.t > -1e8 ? bestH : null;
  }
  const ang = (a, b) => {
    const la = Math.hypot(a.x, a.y, a.z) || 1, lb = Math.hypot(b.x, b.y, b.z) || 1;
    const c = (a.x * b.x + a.y * b.y + a.z * b.z) / (la * lb);
    return Math.acos(Math.max(-1, Math.min(1, c))) * 180 / Math.PI;
  };
  const _d0 = { x: 0, y: 0, z: 0 }, _d1 = { x: 0, y: 0, z: 0 };
  /** Each frame while the beam shows: its ghosts from the poses gone by, k the beam's strength now (0..1). */
  function ghosts(t, k, low) {
    if (!mesh) return;
    if (low || !(k > 0.01)) { mesh.visible = false; U.uA.value.fill(0); drawn = 0; return; }
    calls++;
    const now = hist[head];
    _d1.x = now.e.x - now.b.x; _d1.y = now.e.y - now.b.y; _d1.z = now.e.z - now.b.z;
    let any = 0;
    for (let g = 0; g < G; g++) {
      const h = at(t - (g + 1) * BEAM.ghostS);
      let a = 0;
      if (h) {
        _d0.x = h.e.x - h.b.x; _d0.y = h.e.y - h.b.y; _d0.z = h.e.z - h.b.z;
        const deg = ang(_d0, _d1); if (deg > maxDeg) maxDeg = deg;
        if (deg > BEAM.ghostMinDeg) a = BEAM.ghostA * (1 - g / G) * k * Math.min(1, (deg - BEAM.ghostMinDeg) / 4);
        U.uB.value[g].set(h.b.x, h.b.y, h.b.z); U.uT.value[g].set(h.e.x, h.e.y, h.e.z);
      }
      else noPose++;
      U.uA.value[g] = a;
      if (a > 0.003) any++;
    }
    mesh.visible = any > 0;
    drawn = any; if (any > peakGhosts) peakGhosts = any;
    if (any) st.ghostFrames++;
  }

  // ---- the sprite parts ------------------------------------------------------------------------------------------
  const R_ = { x: 1, y: 0, z: 0 }, U_ = { x: 0, y: 1, z: 0 };
  function faceAxes(p, eye) {
    let fx = eye.x - p.x, fz = eye.z - p.z;
    const L = Math.hypot(fx, fz) || 1; fx /= L; fz /= L;
    R_.x = -fz; R_.y = 0; R_.z = fx;
    U_.x = 0; U_.y = 1; U_.z = 0;
  }
  /**
   * The ring at p (facing the eye): ten ticks, lit by k (0..1), a steady glow and a stronger tick colour when ready
   * (g 0..1), all times a. cols { tick, ready, track } 0..255.
   */
  function ring(sprites, p, eye, r, k, g, cols, a = 1) {
    if (!sprites || !(a > 0.003)) return;
    faceAxes(p, eye);
    st.rings++;
    sprites.ring(p.x, p.y, p.z, r, r * 0.06, cols.track[0], cols.track[1], cols.track[2], LASER_RING.trackA * a);
    if (g > 0.003) sprites.dot(p.x, p.y, p.z, r * 1.8, cols.ready[0], cols.ready[1], cols.ready[2], LASER_RING.readyA * g * a);
    const T = LASER_RING.ticks, lit = k * T, tr = LASER_RING.tickR * (r / LASER_RING.r);
    for (let q = 0; q < T; q++) {
      const an = Math.PI / 2 + (q / T) * Math.PI * 2;   // from the top, the other way round from the Stillness ring
      const ca = Math.cos(an) * r, sa = Math.sin(an) * r;
      const on = Math.max(0, Math.min(1, lit - q));
      const al = (LASER_RING.offA + (0.9 - LASER_RING.offA) * on) * a;
      sprites.dot(p.x + R_.x * ca + U_.x * sa, p.y + U_.y * sa, p.z + R_.z * ca + U_.z * sa, tr * (0.6 + 0.6 * on), cols.tick[0], cols.tick[1], cols.tick[2], al);
      if (on > 0.5) sprites.dot(p.x + R_.x * ca + U_.x * sa, p.y + U_.y * sa, p.z + R_.z * ca + U_.z * sa, tr * 0.45, 255, 250, 245, 0.8 * on * a);   // a lit tick's white heart
    }
  }
  /** The pilot beam: a short breathing line of light out of the hand along its aim (o, d), strength a. */
  function pilot(sprites, o, d, t, a, col, white) {
    if (!sprites || !(a > 0.003)) return;
    st.pilots++;
    const br = pilotBreath(t) * a, N = 7;
    for (let i = 1; i <= N; i++) {
      const s = (i / N) * BEAM.pilotM;
      sprites.dot(o.x + d.x * s, o.y + d.y * s, o.z + d.z * s, 0.006, col[0], col[1], col[2], 0.5 * br);
      sprites.dot(o.x + d.x * s, o.y + d.y * s, o.z + d.z * s, 0.002, white[0], white[1], white[2], 0.75 * br);
    }
  }
  /** Motes drifting out along the beam b -> e (its length share grown), strength k. */
  function motes(sprites, b, e, t, k, col, low) {
    if (!sprites || low || !(k > 0.01)) return;
    for (let i = 0; i < BEAM.motes; i++) {
      const s = ((t * 0.35 + i / BEAM.motes) % 1);
      const w = Math.sin(t * 1.7 + i * 2.1) * 0.006;
      const x = b.x + (e.x - b.x) * s, y = b.y + (e.y - b.y) * s + w, z = b.z + (e.z - b.z) * s;
      sprites.dot(x, y, z, 0.006 + 0.018 * s, col[0], col[1], col[2], 0.55 * k * Math.sin(Math.PI * s));
      st.motes++;
    }
  }

  return {
    mesh, note, forget, ghosts, ring, pilot, motes,
    setColour(c) { if (U && c) U.uCol.value.setRGB(c[0] / 255, c[1] / 255, c[2] / 255, THREE.SRGBColorSpace); },
    /** Link the ghosts' program now, so the first laser never compiles in a frame. */
    compile(renderer, camera, scene) {
      if (!mesh || !renderer || typeof renderer.compile !== 'function' || !camera) return false;
      const v = mesh.visible; mesh.visible = true;
      try { renderer.compile(mesh, camera, scene || null); return true; } catch (e) { return false; } finally { mesh.visible = v; }
    },
    stats: () => ({ ...st, ghosts: drawn, peakGhosts, maxDeg: Math.round(maxDeg * 100) / 100, noPose, calls, visible: !!(mesh && mesh.visible), tris: geo ? geo.index.count / 3 : 0 }),
    dispose() { if (mesh) { if (mesh.parent) mesh.parent.remove(mesh); geo.dispose(); mat.dispose(); } },
  };
}
