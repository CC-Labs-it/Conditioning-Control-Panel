/* ============================================================================
 * dome/cut/play/buffFx.js - what Rush's shots look like beyond the shot itself
 * (pass 20, lane BUFF): the chain's lightning arcs, each hand's glow, the solid
 * aim line's numbers and the buff's name at the hand.
 *
 * THE PERFORMANCE LAW (the owner's one condition: "provided we dont fuck up the
 * performances"). The arcs are the only new draw: ONE mesh for every arc, a
 * pooled ribbon of BUFF.arcs arcs written on the CPU each frame they live
 * (a few hundred vertices), thin and additive, depth tested, writing no
 * depth. With no arc alive its draw range is empty, so it costs no draw call,
 * yet it stays in the scene so main.js warmScene compiles its program before
 * play (the first chain never hitches). The hands' glow rides the play lane's
 * sprite layer (fxSprites, already drawn), the name rides its text layer (one
 * atlas, already drawn) and the solid line is two uniforms of the aim lines.
 * Nothing is allocated in a frame.
 *
 * Pass 27 (lane CHAIN) made a chain's arc a wide violet kind with a dark edge; pass 28 took that back (the owner:
 * "they were perfect before, rn they read as a cardboard and are super thick"). The dark edge is gone from the shader
 * for good: this mesh adds light and covers nothing.
 *
 * Pass 33 (lane ARC; the owner: "the lightnings look kinda flat tbh, can we improve them?", and of the chain arc he
 * picked "Off the wall", "Round, not ribbon", "Light where it lands"). Still the thin white gold arc, in the same
 * mesh and the same one draw:
 *   OFF THE WALL        its path has depth (buff.js chainPath): it bows toward the eye between its two ends and its
 *                       kinks sit nearer and farther, turn about, so two eyes see a bolt hanging in the air.
 *   ROUND, NOT RIBBON   shaded across its width as a glowing tube (a hot centre, a round fall-off to nothing at its
 *                       edge), full at the shot target and a hair at the popped one, brighter knots at its kinks, and
 *                       two or three thin branches that leave it at a kink and die out. Never wider than before.
 *   LIGHT WHERE IT LANDS a small soft glow on the target the arc pops (one quad of this mesh, BUFF.chainBloomDeg
 *                       across), up as the arc runs in and down over BUFF.chainBloomOutS; onLand tells the play lane
 *                       the moment the arc lands, for the few sparks that fall (its sprite layer, none at low motion).
 * The Stillness ready's arcs (a shape of their own) keep the old flat thin look.
 *
 * Comfort: nothing flashes. A chain's arc brings its light up over BUFF.chainInS (0.3 s) while it runs, twitches at
 * BUFF.twitchHz and at low motion neither runs nor twitches. An older arc rises over BUFF.arcInS and is gone in
 * BUFF.arcS (slower at low motion, Gentle Visuals), twitching at BUFF.twitchHz
 * (under 3 Hz; steady at low motion); the hands breathe at BUFF.breathHz.
 * ==========================================================================*/

import { BUFF, BUFF_NAMES, arcAlpha, arcJag, nameLook, chainAlpha, chainHead, chainFront, chainLife,
  chainPath, chainPathNew, chainTaper, chainBranch, chainBloom } from './buff.js';
import { shapeAlpha } from './readyFx.js';   // pass 22 (lane READY): the Stillness ready's slower arc

/** What a strip of the arcs' mesh is (the vertex attribute aK): the old thin arc, a chain's tube, the glow where it lands. */
export const ARC_KIND = Object.freeze({ thin: 0, tube: 1, bloom: 2 });

const ARC_VERT = /* glsl */`
attribute float aX;
attribute float aA;
attribute float aK;
attribute float aN;
varying float vX;
varying float vA;
varying float vK;
varying float vN;
void main() {
  vX = aX; vA = aA; vK = aK; vN = aN;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;
const ARC_FRAG = /* glsl */`
uniform vec3 uCore;
uniform vec3 uGlow;
varying float vX;
varying float vA;
varying float vK;
varying float vN;
void main() {
  float x = abs(vX);
  vec3 col;
  float light;
  if (vK < 0.5) {
    // the older thin arc: light only
    float core = exp(-x * x * 26.0);
    float glow = exp(-x * x * 3.0) * 0.45;
    light = (core + glow) * vA;
    col = mix(uGlow, uCore, clamp(core, 0.0, 1.0));
  } else if (vK < 1.5) {
    // pass 33: a chain's arc, round: a glowing tube is deepest through its middle, so its light falls off as a
    // round thing does and is nothing at its edge; vN is the knot (1 at a sharp kink), hotter and fuller there
    float kn = vN * vN;
    float limb = max(0.0, 1.0 - x * x);
    float core = exp(-x * x * (34.0 - 16.0 * kn));
    float body = limb * sqrt(limb) * 0.42;
    light = (core * (0.55 + 0.65 * kn) + body * (0.75 + 0.6 * kn)) * vA;
    col = mix(uGlow, uCore, clamp(core * (0.8 + 0.2 * kn), 0.0, 1.0));
  } else {
    // pass 33: the glow where the arc lands: a soft round patch, nothing at its rim (vX, vN across and up it)
    float r2 = vX * vX + vN * vN;
    float g = exp(-r2 * 3.2) * max(0.0, 1.0 - r2);
    light = g * vA;
    col = mix(uGlow, uCore, g * 0.35);
  }
  if (light < 0.003) discard;
  gl_FragColor = vec4(col, 1.0);
  #include <colorspace_fragment>
  gl_FragColor = vec4(gl_FragColor.rgb * clamp(light, 0.0, 1.0), 0.0);   // light added, nothing covered
}`;
export const ARC_SHADERS = Object.freeze({ vert: ARC_VERT, frag: ARC_FRAG });

/** The kinks a chain's branches leave from (points of the path), nearest the root first. */
const BRANCH_AT = Object.freeze([3, 7, 5]);

/**
 * createArcs({ THREE, onLand }) -> { mesh, fire(from, to, seed, low), aim(arc, x, y, z), step(dt, eye), live(), stats(), layout, clear(), dispose() }
 * from and to are field points ({ x, y, z }); an arc's `to` may be moved every frame (aim) while its target flies.
 * onLand(to, seed) is called once as a chain's arc reaches its target (never at low motion): the play lane's sparks.
 * Without THREE (node tests) the arcs are kept with no mesh.
 *
 * Each arc owns one block of the mesh: its ribbon ((segs + 1) pairs), BUFF.chainBranches branches ((bsegs + 1) pairs
 * each) and one quad for the glow where it lands. A block's unused strips are written shut (no area, no light).
 */
export function createArcs({ THREE = null, cap = BUFF.arcs, segs = BUFF.arcSegs, onLand = null } = {}) {
  const NB = BUFF.chainBranches, bsegs = BUFF.chainBranchSegs;
  const main = (segs + 1) * 2, bper = (bsegs + 1) * 2;
  const per = main + NB * bper + 4;                        // vertices in an arc's block
  const iper = segs * 6 + NB * bsegs * 6 + 6;              // indices in an arc's block
  const bloomAt = main + NB * bper;
  const recs = [];
  for (let i = 0; i < cap; i++) recs.push({ live: false, age: 0, seed: 0, low: false, chain: false, landed: false, shape: null, from: { x: 0, y: 0, z: 0 }, to: { x: 0, y: 0, z: 0 } });
  const P = new Float32Array(cap * per * 3), X = new Float32Array(cap * per), Al = new Float32Array(cap * per), Kd = new Float32Array(cap * per), Kn = new Float32Array(cap * per);
  for (let a = 0; a < cap; a++) for (let v = 0; v < per; v += 2) { X[a * per + v] = -1; X[a * per + v + 1] = 1; }
  const index = [];
  for (let a = 0; a < cap; a++) {
    const b0 = a * per;
    for (let i = 0; i < segs; i++) { const v = b0 + i * 2; index.push(v, v + 1, v + 2, v + 1, v + 3, v + 2); }
    for (let b = 0; b < NB; b++) for (let i = 0; i < bsegs; i++) { const v = b0 + main + b * bper + i * 2; index.push(v, v + 1, v + 2, v + 1, v + 3, v + 2); }
    const q = b0 + bloomAt; index.push(q, q + 1, q + 2, q + 1, q + 3, q + 2);
  }
  let mesh = null, geo = null, aPos = null, aA = null, aK = null, aN = null, U = null;
  if (THREE) {
    geo = new THREE.BufferGeometry();
    aPos = new THREE.BufferAttribute(P, 3); aA = new THREE.BufferAttribute(Al, 1); aK = new THREE.BufferAttribute(Kd, 1); aN = new THREE.BufferAttribute(Kn, 1);
    if (THREE.DynamicDrawUsage != null) { aPos.setUsage(THREE.DynamicDrawUsage); aA.setUsage(THREE.DynamicDrawUsage); aK.setUsage(THREE.DynamicDrawUsage); aN.setUsage(THREE.DynamicDrawUsage); }
    geo.setAttribute('position', aPos);
    geo.setAttribute('aX', new THREE.BufferAttribute(X, 1));
    geo.setAttribute('aA', aA);
    geo.setAttribute('aK', aK);
    geo.setAttribute('aN', aN);
    geo.setIndex(index);
    geo.setDrawRange(0, 0);
    U = { uCore: { value: new THREE.Color(1, 0.98, 0.93) }, uGlow: { value: new THREE.Color(1, 0.78, 0.38) } };
    // premultiplied (one, one minus source alpha) with an alpha of 0 everywhere: every strip's light is added and
    // nothing is covered (pass 28 took the dark edge away; pass 33 took it out of the shader)
    const mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: ARC_VERT, fragmentShader: ARC_FRAG, transparent: true,
      depthTest: false, depthWrite: false, blending: THREE.CustomBlending, blendSrc: THREE.OneFactor, blendDst: THREE.OneMinusSrcAlphaFactor,
      side: THREE.DoubleSide });   // light over the cards it jumps between
    mat.toneMapped = false;
    mesh = new THREE.Mesh(geo, mat);
    mesh.name = 'cut-buff-arcs';
    mesh.frustumCulled = false;
    mesh.renderOrder = 9;    // pass 28: where it was before pass 27
    // visible until drawn once, so warmScene compiles it before play; after that it shows only while an arc lives (three
    // r169 still issues a draw for an empty draw range, so hiding it is what keeps the draw calls at rest unchanged)
    mesh.onAfterRender = () => { drawn = true; };
  }
  let drawn = false;
  let fired = 0, peak = 0, liveN = 0, chainFired = 0, landed = 0;

  /** shape (pass 22, lane READY): { inS, lifeS } for a slower arc of its own (the Stillness ready), else the chain's. */
  function fire(from, to, seed = 0, low = false, shape = null) {
    let k = recs.find((q) => !q.live);
    if (!k) k = recs.reduce((m, q) => (q.age > m.age ? q : m));
    k.live = true; k.age = 0; k.seed = seed | 0; k.low = !!low; k.shape = shape && shape.lifeS > 0 ? shape : null;
    k.chain = !k.shape;   // an arc with no shape of its own is a chain's (the one that runs, pass 33: with depth)
    k.landed = false;
    if (k.chain) chainFired++;
    k.from.x = from.x; k.from.y = from.y; k.from.z = from.z;
    k.to.x = to.x; k.to.y = to.y; k.to.z = to.z;
    fired++;
    return k;
  }
  function aim(k, x, y, z) { if (k && k.live) { k.to.x = x; k.to.y = y; k.to.z = z; } }

  // scratch: the path's points, written in place
  const path = chainPathNew(segs);
  const px = path.x, py = path.y, pz = path.z;
  const bx = new Float32Array(bsegs + 1), by = new Float32Array(bsegs + 1), bz = new Float32Array(bsegs + 1);
  const last = { bow: 0, deepMin: 0, deepMax: 0, len: 0, dist: 0, branches: 0, bloomR: 0, bloomA: 0 };   // the newest chain arc's numbers (probes, tests)

  /** One pair of a ribbon at vertex v: the point (x, y, z) pushed half a width w each way, square to its line (t) and to the eye. */
  function pair(v, x, y, z, tx, ty, tz, eye, w, al, kind, knot) {
    const qx = x - eye.x, qy = y - eye.y, qz = z - eye.z;
    let sx = ty * qz - tz * qy, sy = tz * qx - tx * qz, sz = tx * qy - ty * qx;
    const sl = Math.hypot(sx, sy, sz) || 1;
    const k = w * Math.max(0.5, Math.hypot(qx, qy, qz)) / sl;   // about as wide to the eye near or far
    sx *= k; sy *= k; sz *= k;
    const o = v * 3;
    P[o] = x - sx; P[o + 1] = y - sy; P[o + 2] = z - sz;
    P[o + 3] = x + sx; P[o + 4] = y + sy; P[o + 5] = z + sz;
    Al[v] = al; Al[v + 1] = al; Kd[v] = kind; Kd[v + 1] = kind; Kn[v] = knot; Kn[v + 1] = knot;
  }
  /** Shut n vertices from v: one point, no light. */
  function shut(v, n, x, y, z) {
    for (let i = 0; i < n; i++) { const o = (v + i) * 3; P[o] = x; P[o + 1] = y; P[o + 2] = z; Al[v + i] = 0; Kd[v + i] = 0; Kn[v + i] = 0; }
  }

  function step(dt, eye) {
    let n = 0;
    for (const k of recs) {
      if (!k.live) continue;
      k.age += Math.max(0, dt);
      const a = k.shape ? shapeAlpha(k.age, k.shape) : k.chain ? chainAlpha(k.age, k.low) : arcAlpha(k.age, k.low);
      if (k.chain ? k.age >= chainLife(k.low) : (!(a > 0) && k.age > (k.shape ? k.shape.inS : BUFF.arcInS))) { k.live = false; continue; }
      const head = k.chain ? chainHead(k.age, k.low) : 1;
      const twitch = k.low ? 0 : Math.floor(k.age * BUFF.twitchHz);
      const base = n * per;
      if (k.chain) {
        // ---- pass 33: the path with depth, the tube tapered from root to tip, its knots, its branches, its landing glow
        chainPath(k.from, k.to, eye, k.seed, twitch, path);
        for (let i = 0; i <= segs; i++) {
          const i0 = i > 0 ? i - 1 : i, i1 = i < segs ? i + 1 : i, s = i / segs;
          pair(base + i * 2, px[i], py[i], pz[i], px[i1] - px[i0], py[i1] - py[i0], pz[i1] - pz[i0], eye,
            BUFF.chainW * chainTaper(s), a * chainFront(s, head) * (1 - (1 - BUFF.chainTipA) * s), ARC_KIND.tube, path.knot[i]);
        }
        const sd = k.seed + twitch * 977;
        let shown = 0;
        for (let b = 0; b < NB; b++) {
          const v0 = base + main + b * bper, j = Math.min(segs - 1, BRANCH_AT[b % BRANCH_AT.length]), sJ = j / segs;
          const ba = b === 2 && arcJag(k.seed + 77, 2) < 0.5 ? 0 : a * chainFront(sJ, head) * chainBranch(k.age, sJ, k.low) * BUFF.chainBranchA;
          if (!(ba > 0.003)) { shut(v0, bper, px[j], py[j], pz[j]); continue; }
          shown++;
          // out of the kink's outer side, a little along the arc, nearer or farther as the kink itself sits
          const os = path.side[j] - (path.side[j - 1] + path.side[j + 1]) / 2 >= 0 ? 1 : -1, od = path.deep[j] - (path.deep[j - 1] + path.deep[j + 1]) / 2 >= 0 ? 1 : -1;
          const cu = os * (0.55 + 0.3 * arcJag(sd + 101, b)), cv = od * (0.25 + 0.45 * arcJag(sd + 103, b)), cd = 0.6;
          let gx = path.dx * cd + path.ux * cu + path.vx * cv, gy = path.dy * cd + path.uy * cu + path.vy * cv, gz = path.dz * cd + path.uz * cu + path.vz * cv;
          const gl = Math.hypot(gx, gy, gz) || 1;
          const L = (BUFF.chainBranchLen + BUFF.chainBranchLenK * arcJag(sd + 107, b)) * path.len / gl;
          gx *= L; gy *= L; gz *= L;
          for (let m = 0; m <= bsegs; m++) {
            const t = m / bsegs, e = Math.sin(Math.PI * t) * 0.3 * path.len * BUFF.chainBranchLen;
            const ju = (arcJag(sd + 211 + b, m) - 0.5) * 2 * e, jv = (arcJag(sd + 223 + b, m) - 0.5) * 2 * e;
            bx[m] = px[j] + gx * t + path.ux * ju + path.vx * jv;
            by[m] = py[j] + gy * t + path.uy * ju + path.vy * jv;
            bz[m] = pz[j] + gz * t + path.uz * ju + path.vz * jv;
          }
          const wJ = BUFF.chainW * chainTaper(sJ) * BUFF.chainBranchW;
          for (let m = 0; m <= bsegs; m++) {
            const m0 = m > 0 ? m - 1 : m, m1 = m < bsegs ? m + 1 : m, t = m / bsegs;
            pair(v0 + m * 2, bx[m], by[m], bz[m], bx[m1] - bx[m0], by[m1] - by[m0], bz[m1] - bz[m0], eye,
              wJ * (1 - 0.8 * t), ba * (1 - t) * (1 - t), ARC_KIND.tube, 0);   // thinner and dimmer to nothing at its end
          }
        }
        // the glow where it lands: a quad square to the eye at the target, BUFF.chainBloomDeg across
        const q = base + bloomAt, gA = chainBloom(k.age, k.low);
        const tx = k.to.x - eye.x, ty = k.to.y - eye.y, tz = k.to.z - eye.z, td = Math.hypot(tx, ty, tz) || 1;
        const R = Math.tan(BUFF.chainBloomDeg * Math.PI / 360) * td;
        if (!(gA > 0.003)) shut(q, 4, k.to.x, k.to.y, k.to.z);
        else {
          let rx = -tz, rz = tx;                                   // level, square to the way to the eye
          const rl = Math.hypot(rx, rz) || 1; rx *= R / rl; rz *= R / rl;
          let wx = -ty * rz, wy = rz * tx - rx * tz, wz = ty * rx;   // up the view: square to both
          const wl = Math.hypot(wx, wy, wz) || 1; wx *= R / wl; wy *= R / wl; wz *= R / wl;
          for (let c = 0; c < 4; c++) {
            const cx = c & 1 ? 1 : -1, cy = c & 2 ? 1 : -1, o = (q + c) * 3;
            P[o] = k.to.x + rx * cx + wx * cy; P[o + 1] = k.to.y + wy * cy; P[o + 2] = k.to.z + rz * cx + wz * cy;
            Al[q + c] = gA; Kd[q + c] = ARC_KIND.bloom; Kn[q + c] = cy;
          }
        }
        last.bow = path.bow; last.len = path.len; last.dist = path.dist; last.branches = shown; last.bloomR = R; last.bloomA = gA;
        last.deepMin = Infinity; last.deepMax = -Infinity;
        for (let i = 1; i < segs; i++) { const dd = path.deep[i] - path.bow * Math.sin(Math.PI * i / segs); if (dd < last.deepMin) last.deepMin = dd; if (dd > last.deepMax) last.deepMax = dd; }
        if (!k.landed && k.age >= BUFF.chainRunS) {
          k.landed = true; landed++;
          if (onLand && !k.low) onLand(k.to, k.seed);
        }
      } else {
        // ---- the Stillness ready's arc: the old flat thin path, as it was
        let dx = k.to.x - k.from.x, dy = k.to.y - k.from.y, dz = k.to.z - k.from.z;
        const len = Math.hypot(dx, dy, dz) || 1e-3;
        dx /= len; dy /= len; dz /= len;
        const ex = (k.from.x + k.to.x) / 2 - eye.x, ey = (k.from.y + k.to.y) / 2 - eye.y, ez = (k.from.z + k.to.z) / 2 - eye.z;
        let ux = dy * ez - dz * ey, uy = dz * ex - dx * ez, uz = dx * ey - dy * ex;
        const ul = Math.hypot(ux, uy, uz) || 1; ux /= ul; uy /= ul; uz /= ul;
        const vx = dy * uz - dz * uy, vy = dz * ux - dx * uz, vz = dx * uy - dy * ux;
        const J = BUFF.jag * len;
        for (let i = 0; i <= segs; i++) {
          const s = i / segs, env = Math.sin(Math.PI * s);
          const ju = (arcJag(k.seed + twitch * 977, i) - 0.5) * 2 * J * env, jv = (arcJag(k.seed + 31 + twitch * 977, i) - 0.5) * J * env;
          px[i] = k.from.x + dx * len * s + ux * ju + vx * jv;
          py[i] = k.from.y + dy * len * s + uy * ju + vy * jv;
          pz[i] = k.from.z + dz * len * s + uz * ju + vz * jv;
        }
        for (let i = 0; i <= segs; i++) {
          const i0 = i > 0 ? i - 1 : i, i1 = i < segs ? i + 1 : i;
          pair(base + i * 2, px[i], py[i], pz[i], px[i1] - px[i0], py[i1] - py[i0], pz[i1] - pz[i0], eye,
            BUFF.arcW, a * (0.55 + 0.45 * Math.sin(Math.PI * i / segs)), ARC_KIND.thin, 0);
        }
        shut(base + main, per - main, k.to.x, k.to.y, k.to.z);   // no branches, no landing glow
      }
      n++;
    }
    liveN = n;
    if (n > peak) peak = n;
    if (geo) {
      geo.setDrawRange(0, n * iper);
      mesh.visible = n > 0 || !drawn;
      if (n) { aPos.needsUpdate = true; aA.needsUpdate = true; aK.needsUpdate = true; aN.needsUpdate = true; }
    }
    return n;
  }
  return {
    mesh, fire, aim, step,
    layout: Object.freeze({ per, iper, main, bper, branches: NB, bloomAt }),
    live: () => liveN,
    stats: () => ({ fired, live: liveN, peak, chain: chainFired, landed, ages: recs.filter((q) => q.live && q.chain).map((q) => Math.round(q.age * 1000) / 1000),
      // pass 33: the newest chain arc's depth, in centimetres (the bow at its middle, how far its kinks sit from the bow), and its landing glow
      depth: { bowCm: Math.round(last.bow * 1000) / 10, kinkNearCm: Math.round(last.deepMax * 1000) / 10, kinkFarCm: Math.round(last.deepMin * 1000) / 10,
        lenCm: Math.round(last.len * 1000) / 10, eyeCm: Math.round(last.dist * 1000) / 10 },
      branches: last.branches, bloom: { a: Math.round(last.bloomA * 1000) / 1000, deg: BUFF.chainBloomDeg, radiusCm: Math.round(last.bloomR * 1000) / 10 } }),
    clear() { for (const k of recs) k.live = false; liveN = 0; if (geo) { geo.setDrawRange(0, 0); mesh.visible = !drawn; } },
    setColours(core, glow) {
      if (!U || !THREE) return;
      if (core) U.uCore.value.setRGB(core[0] / 255, core[1] / 255, core[2] / 255, THREE.SRGBColorSpace);
      if (glow) U.uGlow.value.setRGB(glow[0] / 255, glow[1] / 255, glow[2] / 255, THREE.SRGBColorSpace);
    },
    dispose() { if (!mesh) return; if (mesh.parent) mesh.parent.remove(mesh); geo.dispose(); mesh.material.dispose(); },
  };
}

/** The white gold of a Rush: the gold mixed toward white by w, into out (0..255). */
export function whiteGold(gold, white, w, out) { for (let i = 0; i < 3; i++) out[i] = gold[i] + (white[i] - gold[i]) * w; return out; }

/**
 * Each hand's glow on the sprite layer: a small soft dot of white gold and a thin ring round it, k 0..1 the Rush look
 * now, t the clock for the breath (steady when low).
 */
export function handGlow(sprites, p, k, t, low, gold, white) {
  if (!(k > 0.003) || !p) return;
  const breath = low ? 1 : 0.85 + 0.15 * Math.sin(t * Math.PI * 2 * BUFF.breathHz);
  sprites.dot(p.x, p.y, p.z, BUFF.handR * (0.8 + 0.2 * k), gold[0], gold[1], gold[2], BUFF.handA * k * breath);
  sprites.ring(p.x, p.y, p.z, BUFF.handRingR * (0.85 + 0.15 * breath), BUFF.handRingW, white[0], white[1], white[2], BUFF.handRingA * k * breath);
}

const _tok = [''];
const _look = { alpha: 0, rise: 0, done: true };
/** The buff's name, small, above the hand, turned to the eye; age its time since the Rush began. False once over. */
export function drawName(text, kind, age, p, eye, colour, k = 1) {
  const word = BUFF_NAMES[kind];
  if (!word || !p) return false;
  nameLook(age, _look);
  if (_look.done) return false;
  _tok[0] = word;
  let qx = eye.z - p.z, qz = -(eye.x - p.x);
  const L = Math.hypot(qx, qz) || 1; qx /= L; qz /= L;
  const y = p.y + BUFF.nameUpM + 0.012 * _look.rise;
  text.line(_tok, 1, p.x, y, p.z, qx, 0, qz, BUFF.nameH, colour[0] / 255, colour[1] / 255, colour[2] / 255, _look.alpha * Math.max(0.5, k));
  return true;
}
