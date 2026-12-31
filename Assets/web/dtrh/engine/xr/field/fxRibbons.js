/* ============================================================================
 * engine/xr/field/fxRibbons.js - lines of light through the play volume
 * (VR wave 7, effects with depth): lightning and its forks, the Bound's
 * threads, the Wand's ink.
 *
 * A strand is a polyline of 3D points (rig-locked metres) drawn as a ribbon
 * that turns its flat face to the eye at every point (its width runs along
 * tangent x view), so a line that wanders in depth keeps its width from any
 * head position and reads as a thread in space, not a sticker. Across the
 * ribbon the light falls off softly (a glow strand) or stays solid to a soft
 * edge (a core strand), additive like the flat page's 'lighter' strokes.
 *
 * Every strand of every effect goes into ONE preallocated vertex buffer and
 * ONE index buffer, so the whole family is one draw call; the buffers are
 * sized once (maxVerts) and a strand that does not fit is dropped, never
 * grown. begin() / strand() / end() run each frame without allocating.
 * ==========================================================================*/

const VERT = /* glsl */`
attribute vec4 aCol;
attribute vec2 aV;
uniform float uLight;
varying vec4 vCol;
varying vec2 vV;
void main() {
  vCol = vec4(pow(aCol.rgb, vec3(2.2)) * uLight, aCol.a);
  vV = aV;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;

const FRAG = /* glsl */`
varying vec4 vCol;
varying vec2 vV;
void main() {
  float v = abs(vV.x);
  float soft = (1.0 - v) * (1.0 - v);
  float hard = 1.0 - smoothstep(0.45, 1.0, v);
  float a = mix(soft, hard, vV.y) * vCol.a;
  if (a < 0.003) discard;
  gl_FragColor = vec4(vCol.rgb, a);
  #include <colorspace_fragment>
}`;

export const RIBBON_SHADERS = Object.freeze({ VERT, FRAG });

/** Mark the first `count` values of an attribute for upload (the whole buffer on a three.js without ranges). */
export function range(attr, count) {
  if (typeof attr.clearUpdateRanges === 'function' && typeof attr.addUpdateRange === 'function') {
    attr.clearUpdateRanges();
    attr.addUpdateRange(0, count);
  }
  attr.needsUpdate = true;
}

/**
 * createRibbons({ THREE, maxVerts, renderOrder, name, light }) -> { mesh, begin, strand, end, verts, dispose }.
 */
export function createRibbons({ THREE, maxVerts = 4096, renderOrder = 10, name = 'xr-field-ribbons', light = { value: 1 } } = {}) {
  const pos = new Float32Array(maxVerts * 3), col = new Float32Array(maxVerts * 4), vv = new Float32Array(maxVerts * 2);
  const maxIdx = maxVerts * 3;
  const idx = maxVerts > 65535 ? new Uint32Array(maxIdx) : new Uint16Array(maxIdx);
  const geometry = new THREE.BufferGeometry();
  const aPos = new THREE.BufferAttribute(pos, 3);
  const aCol = new THREE.BufferAttribute(col, 4);
  const aV = new THREE.BufferAttribute(vv, 2);
  const aIdx = new THREE.BufferAttribute(idx, 1);
  for (const a of [aPos, aCol, aV, aIdx]) if (THREE.DynamicDrawUsage != null) a.setUsage(THREE.DynamicDrawUsage);
  geometry.setAttribute('position', aPos);
  geometry.setAttribute('aCol', aCol);
  geometry.setAttribute('aV', aV);
  geometry.setIndex(aIdx);
  geometry.setDrawRange(0, 0);
  const material = new THREE.ShaderMaterial({
    vertexShader: VERT, fragmentShader: FRAG, uniforms: { uLight: light },
    transparent: true, depthTest: false, depthWrite: false, blending: THREE.AdditiveBlending, side: THREE.DoubleSide,
  });
  material.toneMapped = false;
  const mesh = new THREE.Mesh(geometry, material);
  mesh.name = name;
  mesh.frustumCulled = false;
  mesh.renderOrder = renderOrder;
  mesh.visible = false;

  let nv = 0, ni = 0, uploads = 0, dropped = 0;
  let hx = 0, hy = 0, hz = 0;

  /** Start a frame; (x, y, z) = the eye in the same space as the strands' points. */
  function begin(x = 0, y = 0, z = 0) { nv = 0; ni = 0; hx = x; hy = y; hz = z; }

  /**
   * One strand: n points from pts (xyz triples, starting at float `off`), width wM metres, colour 0..255,
   * alpha a (times alphas[i] when given, per point), hard = 0 for a soft glow, 1 for a solid core.
   */
  function strand(pts, n, wM, r, g, b, a, alphas = null, hard = 0, off = 0) {
    if (n < 2 || !(a > 0.003) || !(wM > 0)) return false;
    if (nv + n * 2 > maxVerts || ni + (n - 1) * 6 > maxIdx) { dropped++; return false; }
    const half = wM / 2, cr = r / 255, cg = g / 255, cb = b / 255;
    const v0 = nv;
    let lsx = 0, lsy = 1, lsz = 0;
    for (let i = 0; i < n; i++) {
      const p = off + i * 3;
      const px = pts[p], py = pts[p + 1], pz = pts[p + 2];
      const pa = off + Math.max(0, i - 1) * 3, pb = off + Math.min(n - 1, i + 1) * 3;
      const tx = pts[pb] - pts[pa], ty = pts[pb + 1] - pts[pa + 1], tz = pts[pb + 2] - pts[pa + 2];
      const vx = px - hx, vy = py - hy, vz = pz - hz;
      // the side: tangent x view, so the flat face of the ribbon looks at the eye
      let sx = ty * vz - tz * vy, sy = tz * vx - tx * vz, sz = tx * vy - ty * vx;
      const sl = Math.hypot(sx, sy, sz);
      if (sl > 1e-9) { sx /= sl; sy /= sl; sz /= sl; lsx = sx; lsy = sy; lsz = sz; } else { sx = lsx; sy = lsy; sz = lsz; }
      const al = Math.min(1, a * (alphas ? alphas[i] : 1));
      for (let s = 0; s < 2; s++) {
        const sign = s === 0 ? -1 : 1;
        const k = nv * 3, c = nv * 4, q = nv * 2;
        pos[k] = px + sx * half * sign; pos[k + 1] = py + sy * half * sign; pos[k + 2] = pz + sz * half * sign;
        col[c] = cr; col[c + 1] = cg; col[c + 2] = cb; col[c + 3] = al;
        vv[q] = sign; vv[q + 1] = hard;
        nv++;
      }
    }
    for (let i = 0; i < n - 1; i++) {
      const a0 = v0 + i * 2, b0 = a0 + 1, a1 = a0 + 2, b1 = a0 + 3;
      idx[ni++] = a0; idx[ni++] = a1; idx[ni++] = b0;
      idx[ni++] = b0; idx[ni++] = a1; idx[ni++] = b1;
    }
    return true;
  }

  /** Close the frame: upload what was written (only when something shows). Returns the vertex count. */
  function end() {
    geometry.setDrawRange(0, ni);
    mesh.visible = ni > 0;
    if (ni > 0) {
      // upload only the filled part of each buffer
      range(aPos, nv * 3); range(aCol, nv * 4); range(aV, nv * 2); range(aIdx, ni);
      uploads++;
    }
    return nv;
  }

  return {
    mesh, begin, strand, end, maxVerts,
    get verts() { return nv; }, get uploads() { return uploads; }, get dropped() { return dropped; },
    dispose() { nv = 0; ni = 0; geometry.setDrawRange(0, 0); mesh.visible = false; geometry.dispose(); material.dispose(); },
  };
}
