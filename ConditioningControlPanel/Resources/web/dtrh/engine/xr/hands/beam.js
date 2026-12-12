/* ============================================================================
 * engine/xr/hands/beam.js - the controllers' pointers as soft cone beams (VR wave 12, lane A).
 *
 * The admins asked for the dome's thicker pointer in the Descent. This is the dome's beam
 * (dome/air/hands.js createTrails, the beam half: BEAM, VERT, FRAG, writeStrip and the
 * session-ray hiding), carried into the kit because the Descent cannot import from ../dome
 * (the website syncs the two pages to different paths). The numbers, shader, colours and
 * strip are the dome's; only three things differ: the beam reaches the Descent's own ray
 * length (6 m, session.js RAY_LEN) instead of the dome's 3.5 m, it draws at renderOrder 45
 * like the line it replaces (over the HUD at 20, the voice cards to 32 and the picker at 40,
 * the owner's wave 10 rule), and it reads its length straight from the pointer records
 * instead of walking the controllers' children.
 *
 * Only the look changes. session.js still casts each ray, still sets the hidden line's
 * scale.z to where the ray rests and still hands every hit to the ray targets, so a press
 * lands exactly where it did. The beam is one additive draw in the rig, rebuilt in place
 * each frame (no allocation), hidden while nothing is presenting or connected.
 * ==========================================================================*/

/** The dome's beam numbers; maxM is the Descent's ray length (the dome stops at 3.5 m). */
export const BEAM = Object.freeze({ maxM: 6, widthM: 0.006, tipM: 0.0015, alpha: 0.5 });
/** The dome's trail colours at their defaults (linear): bright pink at the hand, lilac at the tip. */
export const BEAM_COLORS = Object.freeze({ hand: Object.freeze([1.0, 0.62, 0.86]), tip: Object.freeze([0.72, 0.6, 1.0]) });
export const BEAM_ORDER = 45;
const BEAM_PTS = 3;

/** A beam point's alpha (k = 0 at the hand, BEAM_PTS - 1 at the tip): the dome's 0.55, 0.8, 0 times BEAM.alpha. */
export function beamAlpha(k, live) {
  if (!live) return 0;
  return BEAM.alpha * (k === 0 ? 0.55 : k === BEAM_PTS - 1 ? 0 : 0.8);
}

const VERT = /* glsl */`
attribute vec4 aCol;
varying vec4 vCol;
void main() {
  vCol = aCol;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;
const FRAG = /* glsl */`
varying vec4 vCol;
void main() {
  float a = vCol.a;
  gl_FragColor = vec4(vCol.rgb * a, a);
  #include <colorspace_fragment>
}`;

/**
 * createBeams({ THREE, xr, pointers, maxM? }) -> { mesh, update(), stats(), dispose() }
 * pointers: session.js's records ({ c, connected, line }); the line is hidden and its scale.z read as the length.
 * The mesh goes in xr.rig (the controllers and the head are rig children, so everything is in rig space).
 */
export function createBeams({ THREE, xr, pointers, maxM = BEAM.maxM } = {}) {
  const n = pointers.length;
  const verts = BEAM_PTS * 2;
  const pos = new Float32Array(n * verts * 3), col = new Float32Array(n * verts * 4);
  const idx = [];
  for (let b = 0; b < n; b++) {
    for (let k = 0; k < BEAM_PTS - 1; k++) { const a = b * verts + k * 2; idx.push(a, a + 1, a + 2, a + 1, a + 3, a + 2); }
  }
  const geo = new THREE.BufferGeometry();
  const aPos = new THREE.BufferAttribute(pos, 3).setUsage(THREE.DynamicDrawUsage);
  const aCol = new THREE.BufferAttribute(col, 4).setUsage(THREE.DynamicDrawUsage);
  geo.setAttribute('position', aPos);
  geo.setAttribute('aCol', aCol);
  geo.setIndex(idx);
  const mat = new THREE.ShaderMaterial({ vertexShader: VERT, fragmentShader: FRAG, transparent: true,
    depthTest: true, depthWrite: false, side: THREE.DoubleSide, blending: THREE.CustomBlending,
    blendSrc: THREE.OneFactor, blendDst: THREE.OneFactor, fog: false });
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'xr-pointer-beams';
  mesh.frustumCulled = false;
  mesh.renderOrder = BEAM_ORDER;
  mesh.visible = false;

  const _e = new THREE.Vector3(), _a = new THREE.Vector3(), _b = new THREE.Vector3(), _s = new THREE.Vector3(), _d = new THREE.Vector3(), _p = new THREE.Vector3();
  const P = new Float32Array(BEAM_PTS * 3), Wd = new Float32Array(BEAM_PTS), Al = new Float32Array(BEAM_PTS);
  const cA = BEAM_COLORS.hand, cB = BEAM_COLORS.tip;
  const lens = new Float32Array(n);
  let live = 0;

  /** The dome's camera-facing ribbon through the scratch points. */
  function writeStrip(vStart) {
    const eye = xr.head.position;
    _p.set(0, 1, 0);
    for (let k = 0; k < BEAM_PTS; k++) {
      const k2 = k < BEAM_PTS - 1 ? k + 1 : k, k1 = k < BEAM_PTS - 1 ? k : k - 1;
      _a.set(P[k1 * 3], P[k1 * 3 + 1], P[k1 * 3 + 2]); _b.set(P[k2 * 3], P[k2 * 3 + 1], P[k2 * 3 + 2]);
      _d.subVectors(_b, _a);
      _e.set(P[k * 3], P[k * 3 + 1], P[k * 3 + 2]);
      _s.subVectors(eye, _e).cross(_d);
      const L = _s.length();
      if (L > 1e-7) { _s.multiplyScalar(1 / L); _p.copy(_s); } else _s.copy(_p);
      _s.multiplyScalar(Wd[k]);
      const v = vStart + k * 2;
      pos[v * 3] = _e.x + _s.x; pos[v * 3 + 1] = _e.y + _s.y; pos[v * 3 + 2] = _e.z + _s.z;
      pos[v * 3 + 3] = _e.x - _s.x; pos[v * 3 + 4] = _e.y - _s.y; pos[v * 3 + 5] = _e.z - _s.z;
      const u = k / (BEAM_PTS - 1);
      for (let w = 0; w < 2; w++) {
        const c = (v + w) * 4;
        col[c] = cA[0] + (cB[0] - cA[0]) * u; col[c + 1] = cA[1] + (cB[1] - cA[1]) * u; col[c + 2] = cA[2] + (cB[2] - cA[2]) * u;
        col[c + 3] = Al[k];
      }
    }
  }

  /** After session.js updatePointers: hide each line, read its length, lay each beam along its controller. */
  function update() {
    live = 0;
    for (let b = 0; b < n; b++) {
      const p = pointers[b];
      const line = p && p.line;
      if (line) line.visible = false;
      const len = line ? Math.min(maxM, Number(line.scale.z) || 0) : 0;
      lens[b] = len;
      const c = p && p.c;
      const on = !!(xr.presenting && p && p.connected && line && c && c.visible !== false && len > 0.04);
      if (on) live++;
      if (c) _d.set(0, 0, -1).applyQuaternion(c.quaternion); else _d.set(0, 0, -1);
      const ox = c ? c.position.x : 0, oy = c ? c.position.y : 0, oz = c ? c.position.z : 0;
      for (let k = 0; k < BEAM_PTS; k++) {
        const u = k / (BEAM_PTS - 1);
        P[k * 3] = ox + _d.x * len * u; P[k * 3 + 1] = oy + _d.y * len * u; P[k * 3 + 2] = oz + _d.z * len * u;
        Wd[k] = BEAM.widthM + (BEAM.tipM - BEAM.widthM) * u;
        Al[k] = beamAlpha(k, on);
      }
      writeStrip(b * verts);
    }
    mesh.visible = live > 0;
    aPos.needsUpdate = true;
    aCol.needsUpdate = true;
  }

  function dispose() {
    for (const p of pointers) if (p && p.line) p.line.visible = true;
    if (mesh.parent) mesh.parent.remove(mesh);
    geo.dispose(); mat.dispose();
  }

  return { mesh, update, dispose, stats: () => ({ live, lengths: Array.from(lens), positions: pos, colors: col }) };
}
