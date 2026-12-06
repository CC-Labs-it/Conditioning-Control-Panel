/* ============================================================================
 * engine/xr/cards/slab.js - every picture card a solid object, in the headset
 * only (VR wave 9, lane O, "cards are objects").
 *
 * The owner, after four sessions in the Quest 3: "the cards might wobble when
 * we hold them ... and be actual 3d cards with some thickness". Wave 7 hung a
 * 9 cm back plate behind each card and it still read as a sticker. Here one
 * shared builder makes the body of every picture card the headset shows (the
 * wall cards and the held card through engine/xr/cards/wallCards.js, the
 * power-up and doorway cards through engine/xr/depth/cardDepth.js): a framed
 * slab with rounded corners, a front frame the picture sits a little behind,
 * side faces that catch one lamp from the top left (lighter top and left,
 * darker bottom and right, the app's depth law, baked into vertex colours, no
 * real lights), and a plain back so a card seen from behind is still a card.
 *
 * Three finishes the owner cycles live in the headset (option `card`):
 *   glass  a deep frame, the picture set back behind a faint glossy front
 *          whose gloss is one fixed soft highlight band (no reflection);
 *   gilt   a thin stiff playing card, 1.5 cm, with a bright bevelled edge;
 *   block  a chunky toy block, 17 cm, with well rounded edges.
 *
 * Cost: one geometry per finish and mode shared by every card, one opaque draw
 * per card for the body (its own small material, one shader program for all,
 * because each body follows its own card's fade and frame colour), plus one
 * small additive draw for the glass band. The geometry is laid out in metres
 * round an anchor: a vertex sits at aAnchor * uHalf + position.xy, so the
 * frame width, the corner radius and the edge rounding stay true in metres
 * whatever the picture's aspect, and the picture's own rounded corners (18 %
 * of each side, spawner.js makeRoundedMask) are matched by an opening that
 * scales with the picture.
 *
 * Headset tier only: imported dynamically by wallCards.js and cardDepth.js,
 * which the desktop app never reaches (bridge.isHosted). Family `slabs` (?off=
 * slabs gives back wave 7's flat cards with the old plate). Nothing in the
 * frame loop allocates; the kit frees its shared geometry and texture when the
 * last slab is gone.
 * ==========================================================================*/

import { familyOff, option, onOption, optionValue } from '../switches.js';

export const FINISHES = Object.freeze(['glass', 'gilt', 'block']);

/** The three finishes, metres at wall-card size (a headset wall card is 3.2 m wide). */
export const SLAB = Object.freeze({
  glass: Object.freeze({
    border: 0.10,       // the frame round the picture
    depth: 0.14,        // front of the frame to the back face
    recess: 0.02,       // the picture sits this far behind the front, under the glass
    corner: 0.07,       // outer corner radius, face on
    edgeR: 0.014,       // front and back edges eased by this radius ...
    edgeSegs: 1,        // ... in this many facets (one: a crisp chamfer)
    edgeTint: Object.freeze([1, 1, 1]),
    gloss: 0.16,        // the highlight band's strength (additive)
  }),
  gilt: Object.freeze({
    border: 0.06,
    depth: 0.015,       // a playing card: thin and stiff
    recess: 0.002,
    corner: 0.16,       // playing-card corners
    edgeR: 0.006,
    edgeSegs: 1,        // one bright 45 degree bevel
    edgeTint: Object.freeze([1.45, 1.22, 0.72]),   // the bevel and the sides read as gilt
    gloss: 0,
  }),
  block: Object.freeze({
    border: 0.12,
    depth: 0.17,        // a chunky toy block
    recess: 0.012,
    corner: 0.11,
    edgeR: 0.05,        // well rounded edges ...
    edgeSegs: 4,        // ... in four facets each
    edgeTint: Object.freeze([1, 1, 1]),
    gloss: 0,
  }),
});

/** The one lamp, top left and toward the viewer, and how the baked shade answers it. */
export const LAMP = Object.freeze({
  dir: Object.freeze([-0.55, 0.62, 0.56]),   // normalised below
  ambient: 0.42,       // a face turned away from the lamp
  diffuse: 0.68,       // added at full facing (the front reads about 0.9)
  back: 0.34,          // the plain back face
  floor: 0.2,          // the well behind the picture (shows only in its rounded corners)
  frameTint: 0.82,     // the body's colour as a part of the card's frame colour
});
const LD = (() => { const d = LAMP.dir; const l = Math.hypot(d[0], d[1], d[2]); return [d[0] / l, d[1] / l, d[2] / l]; })();

const ARC = 4;                 // segments per outer corner
const WIN_ARC = 6;             // segments per corner of the picture opening
const WIN_K = 0.36;            // the opening's corner radius as a part of the half size (46 / 256 of the side)
const FLOOR_Z = -0.004;        // the well floor, just behind the picture plane
const SOLID_Z = -0.002;        // a solid slab's front, just behind a power-up card's own frame quad
const CACHE_KEY = 'xr-slab-v1';
/** Wave 10: how far back the body is drawn in depth (glPolygonOffset): `units` depth steps, the same at any distance. */
export const SLAB_GAP = Object.freeze({ factor: 1, units: 4 });
const GLOSS_KEY = 'xr-slab-gloss-v1';

/** True unless ?off=slabs: the headset's solid cards are on. */
export function slabsOn() { return !familyOff('slabs'); }

/** The finish now chosen (registers option `card` on first use). */
export function currentFinish() {
  return option('card', FINISHES, 'glass') || 'glass';
}

function shadeOf(nx, ny, nz) {
  const d = nx * LD[0] + ny * LD[1] + nz * LD[2];
  return LAMP.ambient + LAMP.diffuse * Math.max(0, d);
}

// ---- the geometry, in plain arrays first (pure; the tests read these) ----------------------

/**
 * One closed ring round the card at depth z: per point its anchor (in half sizes), its metric offset and its
 * outward direction in the face plane. kind 'outer' = the rounded rectangle `outset` metres past the picture's
 * edge with corner radius r; kind 'window' = the picture's own opening (corners a part of the half size).
 */
function ring(kind, outset, r, z) {
  const pts = [];
  const corners = [[1, 1, 0], [-1, 1, 1], [-1, -1, 2], [1, -1, 3]];
  const segs = kind === 'window' ? WIN_ARC : ARC;
  for (const [sx, sy, q] of corners) {
    for (let i = 0; i <= segs; i++) {
      const a = (q + i / segs) * Math.PI / 2;
      const c = Math.cos(a), s = Math.sin(a);
      if (kind === 'window') {
        pts.push({ ax: sx * (1 - WIN_K) + WIN_K * c, ay: sy * (1 - WIN_K) + WIN_K * s, ox: 0, oy: 0, z, nx: c, ny: s });
      } else {
        pts.push({ ax: sx, ay: sy, ox: sx * (outset - r) + r * c, oy: sy * (outset - r) + r * s, z, nx: c, ny: s });
      }
    }
  }
  return pts;
}

/**
 * The body of one finish as plain arrays: { position, anchor, color, index, tris }. mode 'window' = a wall card
 * (picture plane at z 0, the frame raised round it); mode 'solid' = a power-up card (a closed front just behind
 * its own frame quad, the half size being that frame's).
 */
export function slabArrays(spec, mode = 'window') {
  const P = [], A = [], C = [], I = [];
  const win = mode === 'window';
  const border = win ? spec.border : 0;
  const zf = win ? spec.recess : SOLID_Z;
  const zb = zf - spec.depth;
  const er = Math.min(spec.edgeR, spec.depth / 2 - 1e-4, spec.corner - 1e-4);
  const tint = spec.edgeTint;

  const vert = (p, shade, t) => {
    P.push(p.ox, p.oy, p.z);
    A.push(p.ax, p.ay);
    C.push(shade * t[0], shade * t[1], shade * t[2]);
    return P.length / 3 - 1;
  };
  // a band between two rings of equal length; normals by facet (the profile direction) and point (round the ring)
  const band = (r0, r1, cosPhi, sinPhi, flip, t, inward = false) => {
    const n = r0.length, base0 = P.length / 3;
    for (let k = 0; k < n; k++) {
      const p = r0[k];
      const sx = inward ? -p.nx : p.nx, sy = inward ? -p.ny : p.ny;
      vert(p, shadeOf(sx * sinPhi, sy * sinPhi, cosPhi), t);
    }
    const base1 = P.length / 3;
    for (let k = 0; k < n; k++) {
      const p = r1[k];
      const sx = inward ? -p.nx : p.nx, sy = inward ? -p.ny : p.ny;
      vert(p, shadeOf(sx * sinPhi, sy * sinPhi, cosPhi), t);
    }
    for (let k = 0; k < n; k++) {
      const a = base0 + k, b = base0 + (k + 1) % n, c = base1 + k, d = base1 + (k + 1) % n;
      if (flip) I.push(a, c, b, b, c, d); else I.push(a, b, c, b, d, c);
    }
  };
  const fan = (r, z, shade, facing, t) => {
    const centre = vert({ ax: 0, ay: 0, ox: 0, oy: 0, z }, shade, t);
    const base = P.length / 3;
    for (const p of r) vert({ ...p, z }, shade, t);
    const n = r.length;
    for (let k = 0; k < n; k++) {
      const a = base + k, b = base + (k + 1) % n;
      if (facing > 0) I.push(centre, a, b); else I.push(centre, b, a);
    }
  };
  const one = [1, 1, 1];

  // the edge profile, front to back: a quarter round (or chamfer) into the side, the side, a quarter round out
  const prof = [];
  const segs = Math.max(1, spec.edgeSegs | 0);
  for (let j = 0; j <= segs; j++) {
    const phi = (j / segs) * Math.PI / 2;
    prof.push({ out: border - er + er * Math.sin(phi), r: spec.corner - er + er * Math.sin(phi), z: zf - er + er * Math.cos(phi), phi });
  }
  for (let j = 0; j <= segs; j++) {
    const phi = Math.PI / 2 + (j / segs) * Math.PI / 2;
    prof.push({ out: border - er + er * Math.sin(phi), r: spec.corner - er + er * Math.sin(phi), z: zb + er + er * Math.cos(phi), phi });
  }
  const rings = prof.map((q) => ring('outer', q.out, q.r, q.z));
  for (let j = 0; j + 1 < rings.length; j++) {
    const phi = (prof[j].phi + prof[j + 1].phi) / 2;   // the facet's own direction
    if (Math.abs(prof[j].z - prof[j + 1].z) < 1e-9 && Math.abs(prof[j].out - prof[j + 1].out) < 1e-9) continue;
    // the bevels and the sides wear the finish's edge tint (gilt), the faces stay the frame colour
    band(rings[j], rings[j + 1], Math.cos(phi), Math.sin(phi), true, tint);
  }
  // the back: plain, facing away
  fan(ring('outer', border - er, spec.corner - er, zb), zb, LAMP.back, -1, one);

  if (win) {
    // the front of the frame, from its eased outer edge in to the picture's opening
    const front = ring('outer', border - er, spec.corner - er, zf);
    const open = ring('window', 0, 0, zf);
    // the two rings differ in length (outer corners have ARC segments, the opening WIN_ARC): resample the
    // opening's corners onto the outer ring's count by angle, so the frame face is one clean band
    const openN = resample(open, front.length);
    band(front, openN, 1, 0, false, one);
    // the well: the opening's walls from the front back to the picture plane, facing inward
    const back = ring('window', 0, 0, 0);
    band(open, back, 0, 1, false, one, true);
    // its floor just behind the picture (it shows only where the picture's corners are rounded)
    fan(ring('window', 0, 0, FLOOR_Z), FLOOR_Z, LAMP.floor, 1, one);
  } else {
    fan(ring('outer', border - er, spec.corner - er, zf), zf, shadeOf(0, 0, 1), 1, one);
  }
  return { position: P, anchor: A, color: C, index: I, tris: I.length / 3 };
}

/** The opening ring resampled to n points (the outer ring's count), keeping each corner's sweep. */
function resample(open, n) {
  const per = n / 4, src = open.length / 4;
  const out = [];
  for (let q = 0; q < 4; q++) {
    for (let i = 0; i < per; i++) {
      const u = per > 1 ? i / (per - 1) : 0;
      const f = u * (src - 1);
      const i0 = Math.floor(f), i1 = Math.min(src - 1, i0 + 1), w = f - i0;
      const a = open[q * src + i0], b = open[q * src + i1];
      const ax = a.ax + (b.ax - a.ax) * w, ay = a.ay + (b.ay - a.ay) * w;
      const nx = a.nx + (b.nx - a.nx) * w, ny = a.ny + (b.ny - a.ny) * w, nl = Math.hypot(nx, ny) || 1;
      out.push({ ax, ay, ox: 0, oy: 0, z: a.z, nx: nx / nl, ny: ny / nl });
    }
  }
  return out;
}

/** The glass band's quad over the opening (window) or the face (solid), as plain arrays. */
export function glossArrays(spec, mode = 'window') {
  const win = mode === 'window';
  const z = win ? spec.recess - 0.004 : 0.03;
  const r = ring('window', 0, 0, z);
  const P = [0, 0, z], A = [0, 0], U = [0.5, 0.5], I = [];
  for (const p of r) { P.push(0, 0, z); A.push(p.ax, p.ay); U.push((p.ax + 1) / 2, (p.ay + 1) / 2); }
  const n = r.length;
  for (let k = 0; k < n; k++) I.push(0, 1 + k, 1 + (k + 1) % n);
  return { position: P, anchor: A, uv: U, index: I };
}

// ---- the kit: shared geometry per finish and mode, the band texture, every live slab ----------

const kits = new Map();   // THREE namespace -> kit

function anchorShader(mat, uHalf, key) {
  mat.onBeforeCompile = (sh) => {
    sh.uniforms.uHalf = uHalf;
    sh.vertexShader = 'attribute vec2 aAnchor;\nuniform vec2 uHalf;\n' + sh.vertexShader.replace(
      '#include <begin_vertex>',
      'vec3 transformed = vec3( aAnchor * uHalf + position.xy, position.z );');
  };
  mat.customProgramCacheKey = () => key;
}

function buildGeometry(THREE, arrays, withColor) {
  const g = new THREE.BufferGeometry();
  g.setAttribute('position', new THREE.Float32BufferAttribute(arrays.position, 3));
  g.setAttribute('aAnchor', new THREE.Float32BufferAttribute(arrays.anchor, 2));
  if (withColor) g.setAttribute('color', new THREE.Float32BufferAttribute(arrays.color, 3));
  if (arrays.uv) g.setAttribute('uv', new THREE.Float32BufferAttribute(arrays.uv, 2));
  g.setIndex(arrays.index);
  // the shader moves every vertex out by the card's half size, so the bounds are the biggest card's
  g.boundingSphere = new THREE.Sphere(new THREE.Vector3(0, 0, 0), 3.2);
  g.boundingBox = new THREE.Box3(new THREE.Vector3(-2.6, -2.6, -0.4), new THREE.Vector3(2.6, 2.6, 0.2));
  return g;
}

/** A soft diagonal highlight band, built in code (64 x 64, no picture asset). */
function makeGlossTexture(THREE) {
  const N = 64;
  const data = new Uint8Array(N * N * 4);
  for (let y = 0; y < N; y++) {
    for (let x = 0; x < N; x++) {
      const u = x / (N - 1), v = y / (N - 1);   // v 1 = the top of the card
      const along = (u - v) * 0.7071;             // across the band (it runs from the top left down to the right)
      const band = Math.exp(-((along + 0.24) ** 2) / (2 * 0.07 * 0.07));
      const soft = 0.35 * Math.exp(-((along + 0.05) ** 2) / (2 * 0.16 * 0.16));
      const fall = Math.min(1, 0.25 + 1.1 * v);   // stronger toward the top, where the lamp is
      const k = Math.round(255 * Math.min(1, (band + soft) * fall));
      const i = (y * N + x) * 4;
      data[i] = k; data[i + 1] = k; data[i + 2] = k; data[i + 3] = 255;
    }
  }
  const t = new THREE.DataTexture(data, N, N, THREE.RGBAFormat);
  t.magFilter = THREE.LinearFilter; t.minFilter = THREE.LinearFilter; t.generateMipmaps = false;
  t.needsUpdate = true;
  return t;
}

function getKit(THREE) {
  let kit = kits.get(THREE);
  if (kit) return kit;
  const geos = new Map();   // 'finish:mode' -> geometry
  const glossGeos = new Map();
  kit = {
    live: new Set(),
    finish: currentFinish(),
    glossTex: null,
    geometry(finish, mode) {
      const key = finish + ':' + mode;
      let g = geos.get(key);
      if (!g) { g = buildGeometry(THREE, slabArrays(SLAB[finish], mode), true); geos.set(key, g); }
      return g;
    },
    glossGeometry(finish, mode) {
      const key = finish + ':' + mode;
      let g = glossGeos.get(key);
      if (!g) { g = buildGeometry(THREE, glossArrays(SLAB[finish], mode), false); glossGeos.set(key, g); }
      return g;
    },
    texture() {
      if (!kit.glossTex) kit.glossTex = makeGlossTexture(THREE);
      return kit.glossTex;
    },
    offFinish: null,
    free() {
      for (const g of geos.values()) g.dispose();
      for (const g of glossGeos.values()) g.dispose();
      geos.clear(); glossGeos.clear();
      if (kit.glossTex) { kit.glossTex.dispose(); kit.glossTex = null; }
      if (kit.offFinish) { kit.offFinish(); kit.offFinish = null; }
      kits.delete(THREE);
    },
  };
  // the owner cycles the finish live: every slab up now changes with it
  kit.offFinish = onOption('card', (v) => {
    if (!SLAB[v]) return;
    kit.finish = v;
    for (const s of kit.live) s.setFinish(v);
  });
  kits.set(THREE, kit);
  return kit;
}

/**
 * Give one card its body. THREE injected; group = the card's group; mode 'window' (a wall card: w, h are the
 * picture's size, the body frames it) or 'solid' (a power-up card: w, h are its frame quad's size);
 * frameColor = the card's frame colour (hex); follow = a material the body copies each draw (its opacity and
 * its light, the red of its colour), so whatever fades the picture fades the body with it; null = driven by
 * show() and light().
 * Returns { body, gloss, size(w, h), show(vis), light(e), setFinish(name), face(out), dispose(), finish }.
 */
export function makeSlab(THREE, { group, mode = 'window', w = 1, h = 1, frameColor = 0xffffff, follow = null }) {
  const kit = getKit(THREE);
  const uHalf = { value: new THREE.Vector2(w / 2, h / 2) };
  const gHalf = { value: new THREE.Vector2(w / 2, h / 2) };
  const base = new THREE.Color(frameColor).multiplyScalar(LAMP.frameTint);
  const mat = new THREE.MeshBasicMaterial({ color: base.clone(), vertexColors: true });
  anchorShader(mat, uHalf, CACHE_KEY);
  // Wave 10 (lane F), two fixes, each with its switch:
  //  - flashfix: a fixed pair of materials, one opaque and one blended, made once; a fade swaps which one the body
  //    wears instead of flipping `transparent` / `depthWrite` with needsUpdate inside onBeforeRender, which changed
  //    a material's program in the middle of a frame (?off=flashfix: the old flip on one material).
  //  - slabgap: the body sits a few depth steps further back (polygon offset: no geometry, no draw), so the picture
  //    plane 4 mm in front of the well floor, and a power-up card's frame quad in front of its solid face, never
  //    fight it for the same depth at 50 m (?off=slabgap: the bare 4 mm).
  const fixedMats = !familyOff('flashfix');
  const fade = fixedMats ? new THREE.MeshBasicMaterial({ color: base.clone(), vertexColors: true, transparent: true, depthWrite: false }) : null;
  if (fade) anchorShader(fade, uHalf, CACHE_KEY);
  if (!familyOff('slabgap')) {
    for (const m of fade ? [mat, fade] : [mat]) { m.polygonOffset = true; m.polygonOffsetFactor = SLAB_GAP.factor; m.polygonOffsetUnits = SLAB_GAP.units; }
  }
  const body = new THREE.Mesh(kit.geometry(kit.finish, mode), mat);
  body.name = 'xr-slab';
  body.raycast = () => {};   // picks stay exactly the flat card's planes
  const gmat = new THREE.MeshBasicMaterial({ map: kit.texture(), transparent: true, depthWrite: false,
    blending: THREE.AdditiveBlending, opacity: 0 });
  anchorShader(gmat, gHalf, GLOSS_KEY);
  const gloss = new THREE.Mesh(kit.glossGeometry(kit.finish, mode), gmat);
  gloss.name = 'xr-slab-gloss';
  gloss.raycast = () => {};
  group.add(body, gloss);

  let vis = 1, lit = 1, finish = kit.finish, dead = false;
  function apply() {
    const spec = SLAB[finish];
    mat.color.copy(base).multiplyScalar(lit);
    const solid = vis >= 0.999;
    // opaque when whole (fill rate, early depth), blended only while it fades
    if (fade) {
      // wave 10: wear the fixed material for the state (called from onBeforeRender, the swap shows from the next
      // frame's draw lists on, one frame late at most, as the follow always was)
      fade.color.copy(mat.color);
      fade.opacity = solid ? 1 : vis;
      const want = solid ? mat : fade;
      if (body.material !== want) body.material = want;
    } else if (mat.transparent === solid) {
      // needsUpdate: three keys the program on `transparent`, so without it the body kept its opaque program while fading
      mat.transparent = !solid; mat.depthWrite = solid; mat.needsUpdate = true;
    }
    mat.opacity = solid ? 1 : vis;
    body.visible = vis > 0.002;
    gmat.opacity = spec.gloss * vis * lit;
    // the band only over a wall card's picture: a power-up card keeps its own frame quad, so a band there would
    // be one draw more than the plate it replaces
    gloss.visible = spec.gloss > 0 && body.visible && mode === 'window';
  }
  // a body that follows its picture copies that picture's fade and light at each draw (so a stage clip, a melt
  // or a cull fade takes the body with it, whoever runs it); one frame late at most, never allocating
  if (follow) {
    body.onBeforeRender = () => {
      const o = follow.opacity == null ? 1 : follow.opacity;
      const l = follow.color ? Math.max(0, Math.min(1, follow.color.r)) : 1;
      if (o !== vis || l !== lit) { vis = o; lit = l; apply(); }
    };
  }
  // while it fades it draws with the transparent things: first of them, so the picture lands over its well
  body.renderOrder = -0.5;

  const slab = {
    body, gloss, mode,
    get finish() { return finish; },
    size(sw, sh) {
      if (mode === 'window') {
        uHalf.value.set(sw / 2, sh / 2);
        gHalf.value.set(sw / 2, sh / 2);
      } else {
        uHalf.value.set(sw / 2, sh / 2);
        gHalf.value.set(sw / 2 / 1.08, sh / 2 / 1.08);   // the band covers the power-up's art, inside its frame
      }
    },
    show(v) { vis = Math.max(0, Math.min(1, v)); apply(); },
    light(e) { lit = Math.max(0, Math.min(1, e)); apply(); },
    setFinish(name) {
      if (!SLAB[name] || name === finish) return;
      finish = name;
      body.geometry = kit.geometry(name, mode);
      gloss.geometry = kit.glossGeometry(name, mode);
      apply();
    },
    /** The slab's face in metres: half width and height of what the player sees head on (the frame included). */
    face(out) {
      const b = mode === 'window' ? SLAB[finish].border : 0;
      out.x = uHalf.value.x + b; out.y = uHalf.value.y + b;
      return out;
    },
    dispose() {
      if (dead) return;
      dead = true;
      group.remove(body, gloss);
      mat.dispose(); gmat.dispose();
      if (fade) fade.dispose();
      kit.live.delete(slab);
      if (!kit.live.size) kit.free();
    },
  };
  slab.size(w, h);
  kit.live.add(slab);
  apply();
  return slab;
}

/** Tests and debug: how many slabs are up, and whether the shared kit is held. */
export function slabStats(THREE) {
  const kit = kits.get(THREE);
  return { live: kit ? kit.live.size : 0, kit: !!kit, finish: optionValue('card') };
}
