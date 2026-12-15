// Long hair rests on what she wears (lane HAIRCLIP, avwear-1215).
//
// The hair spring (hairsim.js) keeps its joints out of her body and the built-in pink dress (build/hair/index.json
// "colliders"), but a bought piece with a fur collar, shoulder ruffles, straps or a high neck sits outside those, and the
// hair's own points went through it (collar patches showing through the locks, ruffles cutting the curtain from
// behind). This module moves the hair's points off what she wears, once per change of hair or clothes:
//   1. she is put in her rest pose for a moment (pose_relaxed, the spring's chains at rest) and every worn cloth mesh
//      above her waist is sampled as posed (vertices, plus points inside large triangles), each sample with its
//      outward normal (turned away from her chest); her bones go back as they were right after
//   2. a hair point that lies behind a cloth surface (within 4 cm of it and close to the sample across the surface)
//      needs a push along that surface's normal to MARGIN in front of it
//   3. the pushes are gathered on a coarse grid (largest push wins per cell), widened by one cell and blurred, so whole
//      locks move together with their neighbours and drape over the collar or shoulder instead of single points
//      jumping out; three rounds, each on the points as the last one left them
//   4. the hair's positions become the built positions plus that smooth offset, taken back through each point's own
//      skinning into the hair mesh's space, so the offset rides with the hair bones (spring included) when she moves
// Pure function of the files, her shape and what she wears (her rest pose, never the pose of the moment, no clock):
// the room and the tube bake get the same hair, and
// a look with nothing that crosses the hair keeps its hair exactly as built (no offset at all).
//
// The built-in pink dress is left out (the colliders were fitted to it) and so are head pieces (a hat over the hair is
// WEAR's hat_hair.py placement, not a push). Body sliders are not followed (the push is worked out at her base shape).

export const HAIR_WEAR = {
  margin: 0.004,      // m in front of the cloth a pushed point ends
  trigger: 0.0015,    // m behind the cloth before a point counts as inside (so a look that does not clip stays as built)
  reach: 0.04,        // m: deepest a point may lie behind a surface and still be pushed out of it
  across: 0.012,      // m: how far across the surface from a sample a point may be
  cell: 0.04,         // m: sample hash cell (at least reach, so the 3 x 3 x 3 block round a point covers the search)
  grid: 0.015,        // m: smoothing grid
  rounds: 3,
  widen: 1,           // cells the largest push spreads to before the blur
  maxPush: 0.06,      // m: never move a point further than this
};

// Points of a skinned mesh as posed now, in world space (every vertex).
export function posedPoints(THREE, mesh) {
  const v = new THREE.Vector3(), n = mesh.geometry.attributes.position.count, out = new Float32Array(n * 3);
  for (let i = 0; i < n; i++) { mesh.getVertexPosition(i, v); v.applyMatrix4(mesh.matrixWorld); out[i * 3] = v.x; out[i * 3 + 1] = v.y; out[i * 3 + 2] = v.z; }
  return out;
}

// Cloth samples, posed, world space: { p, n (outward normals), count, hash }. cloth: [{ p: posed points, index }],
// chest: a world point inside her upper body (normals are turned away from it).
export function clothField(cloth, chest, P = HAIR_WEAR) {
  const ps = [], ns = [];
  const outward = (x, y, z, nv) => {
    const ry = Math.min(y, chest.y + 0.3) - 0.2;
    if (nv[0] * (x - chest.x) + nv[1] * (y - ry) + nv[2] * (z - chest.z) < 0) { nv[0] = -nv[0]; nv[1] = -nv[1]; nv[2] = -nv[2]; }
  };
  const yMin = chest.y - 0.35;
  for (const { p, index } of cloth) {
    const nv = new Float32Array(p.length);
    const tri = index ? index.count / 3 : p.length / 9;
    const face = [0, 0, 0];
    const big = [];
    for (let t = 0; t < tri; t++) {
      const a = index ? index.getX(t * 3) : t * 3, b = index ? index.getX(t * 3 + 1) : t * 3 + 1, c = index ? index.getX(t * 3 + 2) : t * 3 + 2;
      if (p[a * 3 + 1] < yMin && p[b * 3 + 1] < yMin && p[c * 3 + 1] < yMin) continue;
      const e1x = p[b * 3] - p[a * 3], e1y = p[b * 3 + 1] - p[a * 3 + 1], e1z = p[b * 3 + 2] - p[a * 3 + 2];
      const e2x = p[c * 3] - p[a * 3], e2y = p[c * 3 + 1] - p[a * 3 + 1], e2z = p[c * 3 + 2] - p[a * 3 + 2];
      face[0] = e1y * e2z - e1z * e2y; face[1] = e1z * e2x - e1x * e2z; face[2] = e1x * e2y - e1y * e2x;
      for (const v of [a, b, c]) { nv[v * 3] += face[0]; nv[v * 3 + 1] += face[1]; nv[v * 3 + 2] += face[2]; }
      const l2 = Math.max(e1x * e1x + e1y * e1y + e1z * e1z, e2x * e2x + e2y * e2y + e2z * e2z);
      if (l2 > P.across * P.across) big.push(a, b, c);
    }
    for (let i = 0; i < p.length / 3; i++) {
      if (p[i * 3 + 1] < yMin) continue;
      const l = Math.hypot(nv[i * 3], nv[i * 3 + 1], nv[i * 3 + 2]);
      if (!l) continue;
      const n3 = [nv[i * 3] / l, nv[i * 3 + 1] / l, nv[i * 3 + 2] / l];
      outward(p[i * 3], p[i * 3 + 1], p[i * 3 + 2], n3);
      ps.push(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]); ns.push(...n3);
    }
    // inside large triangles: its centre and three points toward its corners, so a coarse piece has no holes
    for (let t = 0; t < big.length; t += 3) {
      const a = big[t], b = big[t + 1], c = big[t + 2];
      const e1 = [p[b * 3] - p[a * 3], p[b * 3 + 1] - p[a * 3 + 1], p[b * 3 + 2] - p[a * 3 + 2]];
      const e2 = [p[c * 3] - p[a * 3], p[c * 3 + 1] - p[a * 3 + 1], p[c * 3 + 2] - p[a * 3 + 2]];
      const f = [e1[1] * e2[2] - e1[2] * e2[1], e1[2] * e2[0] - e1[0] * e2[2], e1[0] * e2[1] - e1[1] * e2[0]];
      const l = Math.hypot(...f);
      if (!l) continue;
      for (const [u, w] of [[1 / 3, 1 / 3], [2 / 3, 1 / 6], [1 / 6, 2 / 3], [1 / 6, 1 / 6]]) {
        const x = p[a * 3] + e1[0] * u + e2[0] * w, y = p[a * 3 + 1] + e1[1] * u + e2[1] * w, z = p[a * 3 + 2] + e1[2] * u + e2[2] * w;
        const n3 = [f[0] / l, f[1] / l, f[2] / l];
        outward(x, y, z, n3);
        ps.push(x, y, z); ns.push(...n3);
      }
    }
  }
  const p = Float32Array.from(ps), n = Float32Array.from(ns), count = p.length / 3;
  const hash = new Map();
  const C = Math.max(P.cell, P.reach);
  for (let i = 0; i < count; i++) {
    const k = key(Math.floor(p[i * 3] / C), Math.floor(p[i * 3 + 1] / C), Math.floor(p[i * 3 + 2] / C));
    let l = hash.get(k);
    if (!l) hash.set(k, (l = []));
    l.push(i);
  }
  return { p, n, count, hash, C };
}

const key = (x, y, z) => ((x + 512) * 1024 + (y + 512)) * 1024 + (z + 512);

// The push a bind space point needs out of the cloth (writes into out[o..o+2]); returns its length (0 = clear).
export function pushOf(F, x, y, z, out, o, P = HAIR_WEAR) {
  const C = F.C;
  const cx = Math.floor(x / C), cy = Math.floor(y / C), cz = Math.floor(z / C);
  let best = 0, bx = 0, by = 0, bz = 0;
  for (let i = 0; i < 27; i++) {
    const l = F.hash.get(key(cx + (i % 3) - 1, cy + ((i / 3 | 0) % 3) - 1, cz + (i / 9 | 0) - 1));
    if (!l) continue;
    for (let j = 0; j < l.length; j++) {
      const k = l[j] * 3;
      const dx = x - F.p[k], dy = y - F.p[k + 1], dz = z - F.p[k + 2];
      const nx = F.n[k], ny = F.n[k + 1], nz = F.n[k + 2];
      const s = dx * nx + dy * ny + dz * nz;
      if (s > -P.trigger || s < -P.reach) continue;
      const ax = dx - s * nx, ay = dy - s * ny, az = dz - s * nz;
      if (ax * ax + ay * ay + az * az > P.across * P.across) continue;
      const need = P.margin - s;
      if (need > best) { best = need; bx = nx; by = ny; bz = nz; }
    }
  }
  if (best > P.maxPush) best = P.maxPush;
  out[o] = bx * best; out[o + 1] = by * best; out[o + 2] = bz * best;
  return best;
}

// Smooth offsets (bind space, xyz per point) for points pts (bind space xyz) against field F.
export function hairOffsets(F, pts, P = HAIR_WEAR) {
  const N = pts.length / 3;
  const off = new Float32Array(pts.length);
  if (!F.count || !N) return { off, moved: 0, inside: 0 };
  const cur = new Float32Array(pts.length);
  const raw = new Float32Array(pts.length);
  let inside0 = 0;
  // the grid over the points' box
  let x0 = Infinity, y0 = Infinity, z0 = Infinity, x1 = -Infinity, y1 = -Infinity, z1 = -Infinity;
  for (let i = 0; i < N; i++) {
    const x = pts[i * 3], y = pts[i * 3 + 1], z = pts[i * 3 + 2];
    if (x < x0) x0 = x; if (y < y0) y0 = y; if (z < z0) z0 = z;
    if (x > x1) x1 = x; if (y > y1) y1 = y; if (z > z1) z1 = z;
  }
  const G = P.grid, pad = 3;
  x0 -= pad * G; y0 -= pad * G; z0 -= pad * G;
  const nx = Math.ceil((x1 - x0) / G) + pad + 1, ny = Math.ceil((y1 - y0) / G) + pad + 1, nz = Math.ceil((z1 - z0) / G) + pad + 1;
  const cells = nx * ny * nz;
  if (cells > 4e6) return { off, moved: 0, inside: 0 };
  let A = new Float32Array(cells * 3), B = new Float32Array(cells * 3);
  const mag = new Float32Array(cells);
  const at = (i, j, k) => (k * ny + j) * nx + i;
  for (let round = 0; round < P.rounds; round++) {
    for (let i = 0; i < pts.length; i++) cur[i] = pts[i] + off[i];
    let inside = 0;
    for (let i = 0; i < N; i++) if (pushOf(F, cur[i * 3], cur[i * 3 + 1], cur[i * 3 + 2], raw, i * 3, P) > 0) inside++;
    if (round === 0) inside0 = inside;
    if (!inside) break;
    // largest push per cell
    A.fill(0); mag.fill(0);
    for (let i = 0; i < N; i++) {
      const rx = raw[i * 3], ry = raw[i * 3 + 1], rz = raw[i * 3 + 2];
      const m = rx * rx + ry * ry + rz * rz;
      if (!m) continue;
      const c = at(Math.floor((cur[i * 3] - x0) / G), Math.floor((cur[i * 3 + 1] - y0) / G), Math.floor((cur[i * 3 + 2] - z0) / G));
      if (m > mag[c]) { mag[c] = m; A[c * 3] = rx; A[c * 3 + 1] = ry; A[c * 3 + 2] = rz; }
    }
    // widen by one cell (largest neighbour), then two box blurs: neighbours move together
    for (let w = 0; w < P.widen; w++) { dilate(A, B, mag, nx, ny, nz); [A, B] = [B, A]; }
    blur(A, B, nx, ny, nz); blur(B, A, nx, ny, nz);
    // trilinear at each point
    for (let i = 0; i < N; i++) {
      const gx = (cur[i * 3] - x0) / G - 0.5, gy = (cur[i * 3 + 1] - y0) / G - 0.5, gz = (cur[i * 3 + 2] - z0) / G - 0.5;
      const ix = Math.floor(gx), iy = Math.floor(gy), iz = Math.floor(gz);
      const u = gx - ix, w = gy - iy, t = gz - iz;
      let ox = 0, oy = 0, oz = 0;
      for (let q = 0; q < 8; q++) {
        const ci = ix + (q & 1), cj = iy + ((q >> 1) & 1), ck = iz + ((q >> 2) & 1);
        if (ci < 0 || cj < 0 || ck < 0 || ci >= nx || cj >= ny || ck >= nz) continue;
        const wt = (q & 1 ? u : 1 - u) * ((q >> 1) & 1 ? w : 1 - w) * ((q >> 2) & 1 ? t : 1 - t);
        const c = at(ci, cj, ck) * 3;
        ox += A[c] * wt; oy += A[c + 1] * wt; oz += A[c + 2] * wt;
      }
      // a point that still needs more than the smooth field gives keeps its own push on top, scaled down so it blends
      const rx = raw[i * 3], ry = raw[i * 3 + 1], rz = raw[i * 3 + 2];
      const rm = Math.hypot(rx, ry, rz), sm = Math.hypot(ox, oy, oz);
      if (rm > sm && round === P.rounds - 1) { const k = (rm - sm) / rm; ox += rx * k; oy += ry * k; oz += rz * k; }
      off[i * 3] += ox; off[i * 3 + 1] += oy; off[i * 3 + 2] += oz;
    }
  }
  let moved = 0;
  for (let i = 0; i < N; i++) {
    let m = Math.hypot(off[i * 3], off[i * 3 + 1], off[i * 3 + 2]);
    if (m > P.maxPush) { const k = P.maxPush / m; off[i * 3] *= k; off[i * 3 + 1] *= k; off[i * 3 + 2] *= k; m = P.maxPush; }
    if (m > 1e-4) moved++;
  }
  return { off, moved, inside: inside0 };

  function dilate(src, dst, mg, X, Y, Z) {
    dst.set(src);
    const m2 = new Float32Array(mg);
    for (let k = 0; k < Z; k++) for (let j = 0; j < Y; j++) for (let i = 0; i < X; i++) {
      const c = at(i, j, k);
      let best = m2[c], bc = -1;
      for (let d = 0; d < 6; d++) {
        const ii = i + (d === 0 ? 1 : d === 1 ? -1 : 0), jj = j + (d === 2 ? 1 : d === 3 ? -1 : 0), kk = k + (d === 4 ? 1 : d === 5 ? -1 : 0);
        if (ii < 0 || jj < 0 || kk < 0 || ii >= X || jj >= Y || kk >= Z) continue;
        const cc = at(ii, jj, kk);
        if (m2[cc] > best) { best = m2[cc]; bc = cc; }
      }
      if (bc >= 0) { dst[c * 3] = src[bc * 3]; dst[c * 3 + 1] = src[bc * 3 + 1]; dst[c * 3 + 2] = src[bc * 3 + 2]; mg[c] = best; }
    }
  }
  function blur(src, dst, X, Y, Z) {
    // separable 1-2-1 along each axis
    const tmp = new Float32Array(src.length);
    pass(src, tmp, 1, 0, 0); pass(tmp, dst, 0, 1, 0); pass(dst, tmp, 0, 0, 1); dst.set(tmp);
    function pass(s, d, ax, ay, az) {
      for (let k = 0; k < Z; k++) for (let j = 0; j < Y; j++) for (let i = 0; i < X; i++) {
        const c = at(i, j, k) * 3;
        const ia = i - ax, ja = j - ay, ka = k - az, ib = i + ax, jb = j + ay, kb = k + az;
        const ca = ia >= 0 && ja >= 0 && ka >= 0 ? at(ia, ja, ka) * 3 : -1;
        const cb = ib < X && jb < Y && kb < Z ? at(ib, jb, kb) * 3 : -1;
        for (let e = 0; e < 3; e++) d[c + e] = (2 * s[c + e] + (ca >= 0 ? s[ca + e] : 0) + (cb >= 0 ? s[cb + e] : 0)) / 4;
      }
    }
  }
}

// Move the hair off the cloth. Works on her rest pose (the page's own pose_relaxed clip, the spring's chains at rest),
// whatever she is doing now, and puts every bone back after: { model, hair: [SkinnedMesh], cloth: [SkinnedMesh],
// restClip, chest: Bone, hairRest() }. Returns { points, moved, inside, ms }.
export function applyHairWear(THREE, { model, hair, cloth, restClip = null, chest = null, hairRest = null }, P = HAIR_WEAR) {
  const t0 = typeof performance !== 'undefined' ? performance.now() : 0;
  const geos = [];
  const seen = new Set();
  for (const m of hair) {
    const g = m.geometry;
    if (!g?.attributes?.position || seen.has(g)) continue;
    seen.add(g);
    geos.push({ g, m });
  }
  // back to the built positions first, so a change never stacks on the last one
  for (const { g } of geos) {
    const pos = g.attributes.position;
    if (g.userData.wearBuilt) { pos.array.set(g.userData.wearBuilt); pos.needsUpdate = true; }
  }
  let points = 0, moved = 0, inside = 0;
  if (cloth.length && geos.length) {
    // her rest pose, then everything back as it was
    const saved = [];
    model.traverse((o) => { if (o.isBone) saved.push([o, o.position.clone(), o.quaternion.clone(), o.scale.clone()]); });
    let mixer = null;
    try {
      if (restClip) { mixer = new THREE.AnimationMixer(model); mixer.clipAction(restClip).play(); mixer.update(0); }
      hairRest?.();
      model.updateMatrixWorld(true);
      const c0 = chest ? chest.getWorldPosition(new THREE.Vector3()) : new THREE.Vector3(0, 1.2, 0).applyMatrix4(model.matrixWorld);
      const F = clothField(cloth.map((m) => ({ p: posedPoints(THREE, m), index: m.geometry.index })), c0, P);
      if (F.count) {
        const S = new THREE.Matrix4(), L = new THREE.Matrix4(), Bm = new THREE.Matrix4(), v = new THREE.Vector3();
        for (const { g, m } of geos) {
          const pos = g.attributes.position, si = g.attributes.skinIndex, sw = g.attributes.skinWeight;
          const pts = posedPoints(THREE, m);
          const r = hairOffsets(F, pts, P);
          points += pos.count; inside += r.inside;
          if (!r.moved) continue;
          moved += r.moved;
          g.userData.wearBuilt ??= pos.array.slice();
          // each bone's skinning matrix once, then per point the blend, and the offset taken back into the mesh's space
          const bones = m.skeleton.bones, inv = m.skeleton.boneInverses;
          const BM = bones.map((b, j) => new THREE.Matrix4().multiplyMatrices(b.matrixWorld, inv[j]));
          const pre = new THREE.Matrix4().multiplyMatrices(m.matrixWorld, m.bindMatrixInverse);
          const e = S.elements;
          for (let i = 0; i < pos.count; i++) {
            const ox = r.off[i * 3], oy = r.off[i * 3 + 1], oz = r.off[i * 3 + 2];
            if (!ox && !oy && !oz) continue;
            e.fill(0);
            for (let k = 0; k < 4; k++) {
              const w = sw.getComponent(i, k);
              if (!w) continue;
              const be = BM[si.getComponent(i, k)].elements;
              for (let q = 0; q < 16; q++) e[q] += be[q] * w;
            }
            L.multiplyMatrices(pre, S).multiply(m.bindMatrix);
            Bm.copy(L).setPosition(0, 0, 0).invert();
            v.set(ox, oy, oz).applyMatrix4(Bm);
            pos.setXYZ(i, pos.getX(i) + v.x, pos.getY(i) + v.y, pos.getZ(i) + v.z);
          }
          pos.needsUpdate = true;
        }
      }
    } finally {
      if (mixer) { mixer.stopAllAction(); mixer.uncacheRoot(model); }
      for (const [o, p, q, s] of saved) { o.position.copy(p); o.quaternion.copy(q); o.scale.copy(s); }
      model.updateMatrixWorld(true);
    }
  }
  return { points, moved, inside, ms: typeof performance !== 'undefined' ? +(performance.now() - t0).toFixed(1) : 0 };
}
