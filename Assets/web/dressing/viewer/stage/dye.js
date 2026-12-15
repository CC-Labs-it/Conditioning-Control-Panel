// Piece colours (lane COLOUR, avwear-1215): a garment, shoe or accessory takes a colour the way dyed cloth does. Every
// texel is recoloured around the fabric's own average colour: its light and dark against that average are kept (folds,
// lace, gloss and worn edges stay), its hue becomes the chosen colour. Plain multiplication did nothing on black and
// turned baked colours to mud; this works from black to white and back.
//   - Metal stays (the metalness map, or a metal material), so buckles, zips and studs keep their shine.
//   - mode 'main' recolours only the texels near the fabric's main colour, so a clear second colour stays (white fur on
//     red, an apron, a trim); mode 'all' recolours every texel of the coloured materials.
//   - What a piece colours, keeps or leaves out is data: ./dyes.js, read by the room and by the tube bake.
// Nothing is patched until a piece is first coloured, so a look with no colours draws exactly as before.
// The GLSL and the JS mirror below (dyeTexel, dyeWeight) are the same formulas; the node tests run the JS one.
import { DYES } from './dyes.js';

export const LUMA = [0.2126, 0.7152, 0.0722];
const luma = (c) => LUMA[0] * c[0] + LUMA[1] * c[1] + LUMA[2] * c[2];
const clamp = (x, a, b) => Math.min(b, Math.max(a, x));
const smooth = (a, b, x) => { const t = clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); };

// ---------- the rule for one piece
const words = (list) => (Array.isArray(list) ? list : list ? [list] : []).map((w) => String(w).toLowerCase());
/** The rule for a room id (built-in part id or 'w:<wear id>'): null when the piece takes no colour. */
export function dyeRule(id, data = DYES) {
  const r = data[id];
  if (!r || r.off) return null;
  return { mode: r.mode === 'main' ? 'main' : 'all', tol: Number.isFinite(r.tol) ? r.tol : 0.16, soft: Number.isFinite(r.soft) ? r.soft : 0.08,
    only: words(r.only), skip: words(r.skip), keepMetal: r.keepMetal !== false, pick: r.pick || 'largest',
    keepBelow: Number.isFinite(r.keepBelow) ? r.keepBelow : 0, mask: typeof r.mask === 'string' ? r.mask : null };
}
/** Whether a material of that piece is coloured (her skin never is; `only` and `skip` name words of the material's own
 *  name: the source name a bought piece's file keeps in its extras, or the name with the 'M_Wear_<piece>_' part cut). */
export function dyesMaterial(rule, name, kind, source) {
  if (!rule || kind === 'skin' || /^SKIN_BODY/.test(name || '')) return false;
  const n = String(source || String(name || '').replace(/^M_Wear_.+?_(?=MI_|M_)/, '')).toLowerCase();
  if (rule.only.length && !rule.only.some((w) => n.includes(w))) return false;
  return !rule.skip.some((w) => n.includes(w));
}
/** Every room id the data names, coloured or not, with the reason for those left out. */
export function dyeList(data = DYES) {
  return Object.entries(data).map(([id, r]) => ({ id, on: !r.off, why: r.off || null }));
}

// ---------- the colour of one texel (linear rgb), the JS mirror of DYE_GLSL
const chroma = (c) => { const s = c[0] + c[1] + c[2] + 0.03; return [(c[0] + 0.01) / s, (c[1] + 0.01) / s, (c[2] + 0.01) / s]; };
/** How far a texel is from the fabric's main colour: log brightness and chromaticity. */
export function dyeDistance(c, ref) {
  const a = chroma(c), b = chroma(ref);
  const dc = Math.hypot(a[0] - b[0], a[1] - b[1], a[2] - b[2]);
  return 0.12 * Math.abs(Math.log2((luma(c) + 0.02) / (luma(ref) + 0.02))) + dc;
}
/** How much of the colour a texel takes (0..1). */
export function dyeWeight(c, ref, rule, metal = 0, sole = 0) {
  let w = rule.mode === 'main' ? 1 - smooth(rule.tol, rule.tol + rule.soft, dyeDistance(c, ref)) : 1;
  if (rule.keepMetal) w *= 1 - smooth(0.4, 0.75, metal);
  return w * (1 - sole);
}
/** How much of a vertex is sole (kept): 1 within keepBelow metres of the piece's lowest point, fading over 6 mm. */
export function soleWeight(y, minY, keepBelow) {
  return keepBelow > 0 ? 1 - smooth(keepBelow, keepBelow + 0.006, y - minY) : 0;
}
/** The dyed texel: the chosen colour times the texel's light against the fabric's average, softened when the colour is
 *  much lighter than the fabric (a black cloth's grain would turn to blotches on white). */
export function dyeTexel(c, ref, target) {
  const lc = luma(c), lr = Math.max(luma(ref), 1e-4), lt = luma(target);
  const up = clamp(Math.log2((lt + 0.02) / (lr + 0.02)) / 4, 0, 1);
  const k = 1 - 0.7 * up;
  const f = Math.pow((lc + 0.003) / (lr + 0.003), k);
  return target.map((t) => Math.min(1, t * f));
}

const GLSL_HEAD = `
varying float vDyeKeep;\nuniform float dyeOn;\nuniform vec3 dyeCol;\nuniform vec3 dyeRef;\nuniform float dyeTol;\nuniform float dyeSoft;\nuniform float dyeMain;\nuniform float dyeKeepMetal;\nuniform sampler2D dyeMask;\nuniform float dyeMaskOn;
vec3 dyeChroma( vec3 c ) { return ( c + 0.01 ) / ( c.r + c.g + c.b + 0.03 ); }
`;
const GLSL_BODY = `
  if ( dyeOn > 0.5 ) {
    vec3 dc0 = diffuseColor.rgb;
    float dLc = dot( dc0, vec3( 0.2126, 0.7152, 0.0722 ) );
    float dLr = max( dot( dyeRef, vec3( 0.2126, 0.7152, 0.0722 ) ), 1e-4 );
    float dLt = dot( dyeCol, vec3( 0.2126, 0.7152, 0.0722 ) );
    float dDist = 0.12 * abs( log2( ( dLc + 0.02 ) / ( dLr + 0.02 ) ) ) + length( dyeChroma( dc0 ) - dyeChroma( dyeRef ) );
    float dW = mix( 1.0, 1.0 - smoothstep( dyeTol, dyeTol + dyeSoft, dDist ), dyeMain );
#ifdef USE_MAP
    if ( dyeMaskOn > 0.5 ) dW = texture2D( dyeMask, vMapUv ).r;   // a painted mask says what is the cloth (rule mask)
#endif
    dW *= ( 1.0 - dyeKeepMetal * smoothstep( 0.4, 0.75, metalnessFactor ) ) * ( 1.0 - vDyeKeep );
    float dUp = clamp( log2( ( dLt + 0.02 ) / ( dLr + 0.02 ) ) / 4.0, 0.0, 1.0 );
    float dF = pow( ( dLc + 0.003 ) / ( dLr + 0.003 ), 1.0 - 0.7 * dUp );
    diffuseColor.rgb = mix( dc0, min( dyeCol * dF, vec3( 1.0 ) ), dW );
  }`;

// ---------- the fabric's own colour, read from the texels her meshes use
function srgbToLin(x) { return x <= 0.04045 ? x / 12.92 : Math.pow((x + 0.055) / 1.055, 2.4); }
const pixelCache = new WeakMap();   // texture image -> { w, h, d }
function pixelsOf(tex, size = 256) {
  const img = tex?.image;
  if (!img || !img.width || typeof document === 'undefined') return null;
  if (pixelCache.has(img)) return pixelCache.get(img);
  try {
    const c = document.createElement('canvas');
    c.width = c.height = size;
    const g = c.getContext('2d', { willReadFrequently: true });
    g.drawImage(img, 0, 0, size, size);
    const out = { w: size, h: size, d: g.getImageData(0, 0, size, size).data };
    pixelCache.set(img, out);
    return out;
  } catch (e) { console.warn('[dye] texture read failed', e); return null; }
}
/** Samples (linear rgb, metalness) of a material at the UVs of the meshes that wear it. */
export function sampleMaterial(mat, meshes) {
  const col = mat.color ? [mat.color.r, mat.color.g, mat.color.b] : [1, 1, 1];
  const map = pixelsOf(mat.map), met = mat.metalnessMap ? pixelsOf(mat.metalnessMap) : null;
  const metal0 = Number.isFinite(mat.metalness) ? mat.metalness : 0;
  if (!map) return [{ c: col, m: met ? metal0 : metal0 }];
  const cut = mat.alphaTest > 0 || mat.transparent ? 0.4 : -1;
  const out = [];
  for (const mesh of meshes) {
    const uv = mesh.geometry?.attributes?.uv;
    if (!uv) continue;
    const step = Math.max(1, Math.floor(uv.count / 6000));
    for (let i = 0; i < uv.count; i += step) {
      const u = uv.getX(i) - Math.floor(uv.getX(i)), v = uv.getY(i) - Math.floor(uv.getY(i));
      const x = Math.min(map.w - 1, Math.floor(u * map.w)), y = Math.min(map.h - 1, Math.floor(v * map.h));
      const k = (y * map.w + x) * 4;
      if (cut > 0 && map.d[k + 3] / 255 < cut) continue;
      const c = [0, 1, 2].map((j) => srgbToLin(map.d[k + j] / 255) * col[j]);
      let m = metal0;
      if (met) { const mk = (Math.min(met.h - 1, Math.floor(v * met.h)) * met.w + Math.min(met.w - 1, Math.floor(u * met.w))) * 4; m = metal0 * met.d[mk + 2] / 255; }
      out.push({ c, m });
    }
  }
  return out.length ? out : [{ c: col, m: metal0 }];
}
/** The fabric's own colour from samples: the average of its non-metal texels ('all'), or the centre of the largest
 *  group of like colours ('main', a small k-means in chromaticity and log brightness). */
export function fabricRef(samples, rule) {
  const cloth = samples.filter((s) => !(rule?.keepMetal !== false && s.m > 0.55));
  const list = (cloth.length ? cloth : samples).map((s) => s.c);
  const mean = (l) => { const a = [0, 0, 0]; for (const c of l) { a[0] += c[0]; a[1] += c[1]; a[2] += c[2]; } return a.map((x) => x / Math.max(1, l.length)); };
  if (!list.length) return [0.5, 0.5, 0.5];
  if (!rule || rule.mode !== 'main' || list.length < 12) return mean(list);
  // k-means, k = 3, seeded at the darkest, the median and the lightest texel
  const sorted = [...list].sort((a, b) => luma(a) - luma(b));
  let cents = [sorted[0], sorted[Math.floor(sorted.length / 2)], sorted[sorted.length - 1]];
  let groups = [];
  for (let it = 0; it < 12; it++) {
    groups = cents.map(() => []);
    for (const c of list) {
      let best = 0, bd = Infinity;
      cents.forEach((r, i) => { const d = dyeDistance(c, r); if (d < bd) { bd = d; best = i; } });
      groups[best].push(c);
    }
    cents = groups.map((g, i) => (g.length ? mean(g) : cents[i]));
  }
  let pick = 0;
  if (rule.pick === 'dark' || rule.pick === 'light') {
    const live = groups.map((g, i) => [g.length, i]).filter(([n]) => n > list.length * 0.12).map(([, i]) => i);
    pick = live.reduce((a, i) => ((rule.pick === 'dark' ? luma(cents[i]) < luma(cents[a]) : luma(cents[i]) > luma(cents[a])) ? i : a), live[0] ?? 0);
  } else if (rule.pick === 'vivid') {
    const sat = (c) => { const mx = Math.max(...c), mn = Math.min(...c); return (mx - mn) / Math.max(mx, 1e-3); };
    const live = groups.map((g, i) => [g.length, i]).filter(([n]) => n > list.length * 0.12).map(([, i]) => i);
    pick = live.reduce((a, i) => (sat(cents[i]) > sat(cents[a]) ? i : a), live[0] ?? 0);
  } else pick = groups.reduce((a, g, i) => (g.length > groups[a].length ? i : a), 0);
  return cents[pick];
}

// ---------- painted masks (rule mask: a PNG beside the piece's own textures, R = the part that takes the colour, on the
// piece's own UVs). Loaded with the piece, before it shows, so the room and the bake colour it in the same frame.
const MASKS = new Map();   // rule mask path -> texture
/** Loads a piece's mask once (base: the folder the path is relative to, build/wear/). */
export async function loadDyeMask(THREE, path, base) {
  if (!path || MASKS.has(path)) return MASKS.get(path) || null;
  const t = await new THREE.TextureLoader().loadAsync(new URL(path, base).href);
  t.flipY = false;                       // glTF UVs
  t.colorSpace = THREE.NoColorSpace;
  t.needsUpdate = true;
  MASKS.set(path, t);
  return t;
}

// ---------- three.js side
/** Makes a material dyeable (once): uniforms in material.userData.dye. Keeps an onBeforeCompile already there. */
export function dyeable(mat) {
  if (mat.userData.dye) return mat.userData.dye;
  const u = { dyeOn: { value: 0 }, dyeCol: { value: [1, 1, 1] }, dyeRef: { value: [0.5, 0.5, 0.5] }, dyeTol: { value: 0.16 }, dyeSoft: { value: 0.08 },
    dyeMain: { value: 0 }, dyeKeepMetal: { value: 1 }, dyeMask: { value: null }, dyeMaskOn: { value: 0 } };
  const before = mat.onBeforeCompile;
  const key = mat.customProgramCacheKey?.bind(mat);
  mat.onBeforeCompile = (shader, r) => {
    before?.call(mat, shader, r);
    for (const [k, v] of Object.entries(u)) shader.uniforms[k] = v;
    if (!shader.fragmentShader.includes('#include <metalnessmap_fragment>')) return;
    // soles (rule keepBelow): a per-vertex weight, 0 where a mesh has none
    shader.vertexShader = shader.vertexShader
      .replace('#include <common>', '#include <common>\nattribute float dyeKeep;\nvarying float vDyeKeep;')
      .replace('#include <begin_vertex>', '#include <begin_vertex>\n  vDyeKeep = dyeKeep;');
    shader.fragmentShader = shader.fragmentShader
      .replace('#include <common>', '#include <common>\n' + GLSL_HEAD)
      .replace('#include <metalnessmap_fragment>', '#include <metalnessmap_fragment>\n' + GLSL_BODY);
  };
  mat.customProgramCacheKey = () => (key ? key() : '') + '|dye-v1';
  mat.userData.dye = u;
  mat.needsUpdate = true;
  return u;
}
/** Colours a material (hex '#rrggbb' or null for as made). `rule` from dyeRule, `meshes` the meshes wearing it. */
export function setDye(THREE, mat, hex, rule, meshes) {
  if (!hex && !mat.userData.dye) return;          // never coloured: left exactly as it is
  const u = dyeable(mat);
  if (!hex) { u.dyeOn.value = 0; return; }
  if (!mat.userData.dyeRef) mat.userData.dyeRef = fabricRef(sampleMaterial(mat, meshes), rule);
  const c = new THREE.Color(hex);                  // linear working colour
  u.dyeCol.value = [c.r, c.g, c.b];
  u.dyeRef.value = mat.userData.dyeRef;
  u.dyeTol.value = rule.tol; u.dyeSoft.value = rule.soft; u.dyeMain.value = rule.mode === 'main' ? 1 : 0;
  u.dyeKeepMetal.value = rule.keepMetal ? 1 : 0;
  const mask = rule.mask ? MASKS.get(rule.mask) : null;
  u.dyeMask.value = mask || null; u.dyeMaskOn.value = mask ? 1 : 0;
  u.dyeOn.value = 1;
}
/** Colours every coloured material of one piece (a part's node or a wear piece's group). Materials shared with another
 *  piece are copied for this one the first time, so colouring one piece never colours another. */
export function dyePiece(THREE, root, id, hex, data = DYES, ready = false) {
  const rule = dyeRule(id, data);
  if (!root || !rule) return false;
  const byMat = new Map();
  root.traverse((o) => {
    if (!o.isMesh || o.userData?.netShell) return;   // the fishnet shell on a shoe's skin foot keeps the fishnets' colour
    const mats = Array.isArray(o.material) ? o.material : [o.material];
    const out = mats.map((m) => {
      if (!m || !dyesMaterial(rule, m.name, m.userData?.stageKind, m.userData?.sourceMaterial)) return m;
      if (m.userData.dyePiece !== id) {
        if (!hex && !ready) return m;                         // as made on a material never coloured for this piece: nothing to do
        // cloth materials carry no shader patch of their own; a copy of one coloured for another piece starts clean
        const n = m.clone();
        n.onBeforeCompile = () => {};
        n.customProgramCacheKey = () => '';
        const { dye, dyeRef, ...rest } = n.userData;
        n.userData = { ...rest, dyePiece: id };
        m = n;
      }
      if (!byMat.has(m)) byMat.set(m, []);
      byMat.get(m).push(o);
      return m;
    });
    o.material = Array.isArray(o.material) ? out : out[0];
  });
  if (hex && rule.keepBelow > 0) for (const meshes of byMat.values()) for (const o of meshes) markSoles(THREE, o.geometry, rule.keepBelow);
  for (const [m, meshes] of byMat) { if (ready) dyeable(m); setDye(THREE, m, hex, rule, meshes); }
  return byMat.size > 0;
}
/** Gives a piece its colour shaders while it still shows as made, so they are built with the rest of it and the first
 *  colour picked only sets numbers. */
export const readyDye = (THREE, root, id, data = DYES) => dyePiece(THREE, root, id, null, data, true);
// The sole weight of every vertex of a shoe's mesh (its own space: metres, y up, as her files are), once.
function markSoles(THREE, geo, keepBelow) {
  const pos = geo?.attributes?.position;
  if (!pos || geo.attributes.dyeKeep) return;
  let minY = Infinity;
  for (let i = 0; i < pos.count; i++) minY = Math.min(minY, pos.getY(i));
  const a = new Float32Array(pos.count);
  for (let i = 0; i < pos.count; i++) a[i] = soleWeight(pos.getY(i), minY, keepBelow);
  geo.setAttribute('dyeKeep', new THREE.BufferAttribute(a, 1));
}
