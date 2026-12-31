/* ============================================================================
 * engine/xr/shatter.js - the headset's one-draw card shatter (VR wave 9b, lane C).
 *
 * The desktop shatter (engine/junctions.js spawnShatter) draws a chosen door
 * card as 16 shard meshes, each with its own material at the same opacity:
 * 16 draws per eye, 32 with three r169's second pass for a blended
 * double-sided plane. On the headset the shards are one geometry with one
 * material, 16 quads in a single draw, written from the shards' transforms
 * every tick. Same texture, same blending, same opacity, so the pixels match
 * the desktop shatter except where two shards overlap (they then draw in grid
 * order instead of sorted by depth, which at one shared opacity does not show).
 * Takes THREE by injection so node tests can prove the geometry.
 * ==========================================================================*/

export const SHARD_SHRINK = 0.92;   // the desktop shard is PlaneGeometry(sw * 0.92, sh * 0.92)

// PlaneGeometry's corner order (top-left, top-right, bottom-left, bottom-right)
const CORNERS = [[-1, 1], [1, 1], [-1, -1], [1, -1]];

/** One mesh for an N x N shatter of `tex`, shards sw x sh apart. Write it with writeMergedShatter before drawing. */
export function buildMergedShatter(THREE, tex, N, sw, sh) {
  const n = N * N;
  const pos = new Float32Array(n * 4 * 3);
  const uv = new Float32Array(n * 4 * 2);
  const index = [];
  for (let iy = 0, q = 0; iy < N; iy++) {
    for (let ix = 0; ix < N; ix++, q++) {
      const u0 = ix / N, u1 = (ix + 1) / N, v0 = iy / N, v1 = (iy + 1) / N;
      uv.set([u0, v1, u1, v1, u0, v0, u1, v0], q * 8);
      const b = q * 4;
      index.push(b, b + 2, b + 1, b + 2, b + 3, b + 1);   // PlaneGeometry's two triangles
    }
  }
  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.BufferAttribute(pos, 3).setUsage(THREE.DynamicDrawUsage));
  geo.setAttribute('uv', new THREE.BufferAttribute(uv, 2));
  geo.setIndex(index);
  const mat = new THREE.MeshBasicMaterial({ map: tex, transparent: true, side: THREE.DoubleSide, depthWrite: false });
  mat.forceSinglePass = true;   // a basic material draws both faces alike in one pass
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'junction-shatter';
  mesh.frustumCulled = false;   // the shards fly outside any bound taken at birth; it lives 0.6 s
  return { mesh, geo, mat, hw: sw * SHARD_SHRINK / 2, hh: sh * SHARD_SHRINK / 2, _v: new THREE.Vector3() };
}

/** Writes every shard's four corners (its pivot's position and spin, `shards[i].mesh`) into the merged geometry. */
export function writeMergedShatter(merged, shards) {
  const attr = merged.geo.getAttribute('position');
  const a = attr.array;
  const v = merged._v;
  for (let q = 0; q < shards.length; q++) {
    const p = shards[q].mesh;
    p.updateMatrix();
    for (let c = 0; c < 4; c++) {
      v.set(CORNERS[c][0] * merged.hw, CORNERS[c][1] * merged.hh, 0).applyMatrix4(p.matrix);
      const k = (q * 4 + c) * 3;
      a[k] = v.x; a[k + 1] = v.y; a[k + 2] = v.z;
    }
  }
  attr.needsUpdate = true;
}
