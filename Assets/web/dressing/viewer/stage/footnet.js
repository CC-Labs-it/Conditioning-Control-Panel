// Her fishnets reach her feet, and her pink heels no longer bring them (avwear-1215 lane WEAR, owner: "the shoes here
// carry the fishnets, fishnets should also cover the feet. decouple those").
// - The pink heels carry a copy of her foot in net beside the skin foot inside the shoe: that net shows only while the
//   fishnets show, so the heels alone stand on a bare foot.
// - A bare foot, and the skin foot an open shoe carries (sandals, flats, the dakota shoes: SKIN_BODY), gets a net shell
//   made here from that foot's own mesh: pushed out along its normals, running up under the leg net's lower edge, with
//   net UVs scaled from her skin UVs to the leg net's mesh size (the foot is one unbroken chart in her skin
//   map, so the pattern runs on without a seam). It is a child of the foot, so it hides with it (closed boots, a set),
//   bends with her skeleton and follows her body sliders through the same morph values.
// - Every piece of net wears the fishnets' own material, so a colour on the fishnets colours the feet too and a colour
//   on a shoe never reaches the net (./dye.js leaves the shells alone).
// Used by ./parts.js (the room and the tube bake share it) and by ../addons/addons.js for bought shoes.

export const NET_PIECE = 'outfit_pinup_stockings';
export const NET_MATERIAL = 'M_Pinup_Fishnet';
// offset: metres off the skin (the heels' own net sits 0.9 mm off); uScale and vScale: net repeats per skin UV unit,
// so the foot net has the leg net's mesh size (about 35 across and 24 along a metre of leg, her skin map about 0.43 a
// metre on the foot). The whole foot is covered: its top runs up under the leg net's lower edge (0.082 to 0.089 in bind
// space, the foot mesh goes to 0.1), so no bare ring opens between the two when her ankle bends.
export const NET = { offset: 0.0009, uScale: 82, vScale: 57 };

/** Whether the net shows: the fishnets are on and not covered by a piece that brings its own stocking. */
export function netShows(isShown) {
  return !!isShown(NET_PIECE);
}

/** Whether a mesh is the net the pink heels carry over the foot (by its material). */
export function isHeelNet(mesh) {
  const m = Array.isArray(mesh?.material) ? mesh.material[0] : mesh?.material;
  return !!mesh?.isMesh && !mesh.userData?.netShell && m?.name === NET_MATERIAL;
}

/** The shell's arrays from a foot's own: positions pushed out along normals averaged over welded corners (so the shell
 *  never opens at a seam) and net UVs. The toenails are their own small pieces with their own corner of the skin map:
 *  their net takes the UVs of the foot under them (the closest point of the nearest foot triangle), so the pattern runs
 *  over a nail unbroken. Plain arrays in, typed arrays out. */
export function netShellData(position, normal, uv, index, opt = NET) {
  const n = position.length / 3;
  const tri = index ? Array.from(index) : Array.from({ length: n }, (_, i) => i);
  const key = (i) => `${Math.round(position[i * 3] * 1e5)},${Math.round(position[i * 3 + 1] * 1e5)},${Math.round(position[i * 3 + 2] * 1e5)}`;
  const sum = new Map();
  const first = new Map();
  for (let i = 0; i < n; i++) {
    const k = key(i);
    const s = sum.get(k) || [0, 0, 0];
    s[0] += normal[i * 3]; s[1] += normal[i * 3 + 1]; s[2] += normal[i * 3 + 2];
    sum.set(k, s);
    if (!first.has(k)) first.set(k, i);
  }
  const pos = new Float32Array(n * 3);
  for (let i = 0; i < n; i++) {
    const s = sum.get(key(i));
    const l = Math.hypot(s[0], s[1], s[2]) || 1;
    for (let c = 0; c < 3; c++) pos[i * 3 + c] = position[i * 3 + c] + (s[c] / l) * opt.offset;
  }
  const tex = new Float32Array(n * 2);
  for (let i = 0; i < n; i++) { tex[i * 2] = uv[i * 2] * opt.uScale; tex[i * 2 + 1] = uv[i * 2 + 1] * opt.vScale; }

  // pieces: corners joined by triangles or by sharing a place
  const root = Int32Array.from({ length: n }, (_, i) => i);
  const find = (i) => { while (root[i] !== i) { root[i] = root[root[i]]; i = root[i]; } return i; };
  const join = (a, b) => { a = find(a); b = find(b); if (a !== b) root[a] = b; };
  for (let i = 0; i < n; i++) join(i, first.get(key(i)));
  for (let t = 0; t + 2 < tri.length; t += 3) { join(tri[t], tri[t + 1]); join(tri[t], tri[t + 2]); }
  const size = new Map();
  for (let i = 0; i < n; i++) { const r = find(i); size.set(r, (size.get(r) || 0) + 1); }
  const biggest = Math.max(0, ...size.values());
  const big = (i) => size.get(find(i)) >= biggest * 0.25;
  const footTris = [];
  const touching = new Map();   // foot corner -> its foot triangles
  for (let t = 0; t + 2 < tri.length; t += 3) {
    if (!big(tri[t])) continue;
    footTris.push(t);
    for (let c = 0; c < 3; c++) { const v = tri[t + c]; if (!touching.has(v)) touching.set(v, []); touching.get(v).push(t); }
  }
  const footCorners = [...touching.keys()];
  const P = (i) => [position[i * 3], position[i * 3 + 1], position[i * 3 + 2]];
  for (let i = 0; i < n; i++) {
    if (big(i) || !footCorners.length) continue;
    const p = P(i);
    let near = -1, nd = Infinity;
    for (const v of footCorners) {
      const d = (position[v * 3] - p[0]) ** 2 + (position[v * 3 + 1] - p[1]) ** 2 + (position[v * 3 + 2] - p[2]) ** 2;
      if (d < nd) { nd = d; near = v; }
    }
    let best = null;
    for (const t of touching.get(near)) {
      const w = closestBary(p, P(tri[t]), P(tri[t + 1]), P(tri[t + 2]));
      if (!best || w.d < best.d) best = { ...w, t };
    }
    for (let c = 0; c < 2; c++) {
      tex[i * 2 + c] = best.w.reduce((acc, wk, k) => acc + wk * tex[tri[best.t + k] * 2 + c], 0);
    }
  }
  return { position: pos, uv: tex, index: Uint32Array.from(tri) };
}

// The closest point of triangle abc to p, as barycentric weights (clamped into the triangle) and its squared distance.
function closestBary(p, a, b, c) {
  const sub = (x, y) => [x[0] - y[0], x[1] - y[1], x[2] - y[2]];
  const dot = (x, y) => x[0] * y[0] + x[1] * y[1] + x[2] * y[2];
  const ab = sub(b, a), ac = sub(c, a), ap = sub(p, a);
  const d00 = dot(ab, ab), d01 = dot(ab, ac), d11 = dot(ac, ac), d20 = dot(ap, ab), d21 = dot(ap, ac);
  const den = d00 * d11 - d01 * d01 || 1e-18;
  let v = (d11 * d20 - d01 * d21) / den, w = (d00 * d21 - d01 * d20) / den;
  v = Math.max(0, v); w = Math.max(0, w);
  const s = v + w; if (s > 1) { v /= s; w /= s; }
  const u = 1 - v - w;
  const q = [a[0] + v * ab[0] + w * ac[0], a[1] + v * ab[1] + w * ac[1], a[2] + v * ab[2] + w * ac[2]];
  const e = sub(p, q);
  return { w: [u, v, w], d: dot(e, e) };
}

/** A net shell for one skinned foot mesh, added as its child: same skeleton, bind matrix, skin weights and morph
 *  targets (the influences array is the foot's own, so sliders move both). Returns null for a mesh without UVs. */
export function makeNetShell(THREE, foot, material, opt = NET) {
  const g = foot?.geometry;
  const P = g?.attributes?.position, N = g?.attributes?.normal, U = g?.attributes?.uv;
  if (!foot?.isSkinnedMesh || !P || !N || !U) return null;
  const read = (a) => { const out = new Float32Array(a.count * a.itemSize); for (let i = 0; i < a.count; i++) for (let c = 0; c < a.itemSize; c++) out[i * a.itemSize + c] = a.getComponent(i, c); return out; };
  const d = netShellData(read(P), read(N), read(U), g.index ? Array.from(g.index.array) : null, opt);
  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.BufferAttribute(d.position, 3));
  geo.setAttribute('normal', N);
  geo.setAttribute('uv', new THREE.BufferAttribute(d.uv, 2));
  if (g.attributes.skinIndex) geo.setAttribute('skinIndex', g.attributes.skinIndex);
  if (g.attributes.skinWeight) geo.setAttribute('skinWeight', g.attributes.skinWeight);
  for (const [k, list] of Object.entries(g.morphAttributes || {})) geo.morphAttributes[k] = list;
  geo.morphTargetsRelative = g.morphTargetsRelative;
  geo.setIndex(new THREE.BufferAttribute(d.index, 1));
  const shell = new THREE.SkinnedMesh(geo, material);
  shell.name = (foot.name || 'foot') + '_net';
  shell.userData.netShell = true;
  if (foot.morphTargetInfluences) {
    shell.morphTargetInfluences = foot.morphTargetInfluences;
    shell.morphTargetDictionary = foot.morphTargetDictionary;
  }
  shell.bind(foot.skeleton, foot.bindMatrix);
  shell.frustumCulled = false;
  shell.castShadow = false;
  shell.receiveShadow = true;
  shell.renderOrder = foot.renderOrder;
  foot.add(shell);
  return shell;
}
