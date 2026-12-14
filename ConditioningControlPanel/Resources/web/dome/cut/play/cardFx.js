/* ============================================================================
 * dome/cut/play/cardFx.js - the light round the picture cards and the bubbles
 * (round 3, lane CARDS; round 4, lane TARGETS): the aura of a flying card, its
 * trail, the soft light of an edge pop, and the light of a HIT: a card's cracks
 * of light running out from the hit point, its ring and sparks in the
 * picture's own colour, the embers of its burning pieces; a bubble's burst in
 * its kind's colour, different per kind (targetLook.js burstPlan); and the
 * flourish of the cards a flash bubble throws.
 *
 * Two draws for all of it:
 *   aura    one instanced quad per flying card, a soft rounded-rectangle glow
 *           in the preset's accent just behind the card (depth tested, so the
 *           card hides its middle and only the glowing edge shows round it)
 *   sprites the Descent's fxSprites (dtrh/engine/xr/field/fxSprites.js): soft
 *           dots and thin rings, additive, one instanced quad
 * The particles live in the Descent's fixed pool (fxPool.js): the oldest gives
 * way when it is full, nothing grows, nothing is allocated in a frame.
 *
 * A PERFECT hit (on the beat) is clearly richer for cards and bubbles alike:
 * gold, a second ring, more sparks, brighter cracks. Nothing here is a
 * full-view flash: every bloom is sized to the thing that was hit.
 *
 * cards.js owns this layer: it puts the meshes beside the deck in the deck's
 * parent (the play field) the first time it ends a frame there, and feeds it.
 * Animation runs on the deck's visual clock (frame time), never on gameplay
 * time; nothing here changes a rule.
 * ==========================================================================*/

import { createSprites } from '../../../dtrh/engine/xr/field/fxSprites.js';
import { createParticlePool, envelope } from '../../../dtrh/engine/xr/field/fxPool.js';
import { JUICE, hitPlan, seamGlow } from './cardJuice.js';
import { burstPlan } from './targetLook.js';
import { ASPECT } from './targetShatter.js';
import { sparkDot } from './shotFx.js';   // pass 23 (FLAIR)

export const FX = Object.freeze({ sprites: 1100, parts: 640, aura: 32, rings: 24, seams: 24, renderOrder: 11, auraOrder: 9 });

const AURA_VERT = /* glsl */`
attribute vec4 aC;      // centre, depth offset behind the card
attribute vec3 aR;      // unit right
attribute vec3 aU;      // unit up
attribute vec4 aHalf;   // card half width, half height, the glow's reach, corner radius (metres)
attribute vec4 aCol;    // sRGB colour, alpha
varying vec2 vP;
varying vec4 vHalf;
varying vec4 vCol;
void main() {
  vec3 r = normalize(aR), u = normalize(aU);
  vec3 f = cross(r, u);
  vec2 q = position.xy * 2.0;
  vec2 ext = aHalf.xy + vec2(aHalf.z);
  vP = q * ext;
  vHalf = aHalf;
  vCol = vec4(pow(aCol.rgb, vec3(2.2)), aCol.a);
  vec3 p = aC.xyz + r * vP.x + u * vP.y - f * aC.w;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(p, 1.0);
}`;

const AURA_FRAG = /* glsl */`
varying vec2 vP;
varying vec4 vHalf;
varying vec4 vCol;
void main() {
  vec2 b = vHalf.xy - vec2(vHalf.w);
  vec2 q = abs(vP) - b;
  float d = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - vHalf.w;
  float reach = max(1e-4, vHalf.z);
  // inside the card's outline the card itself hides it, but for an edge pop dissolving from its middle: a softer fill
  float a = d <= 0.0 ? 0.45 + 0.55 * smoothstep(-0.02, 0.0, d) : exp(-d / (reach * 0.32)) * (1.0 - smoothstep(0.7 * reach, reach, d));
  a *= vCol.a;
  if (a < 0.003) discard;
  gl_FragColor = vec4(vCol.rgb, a);   // additive: the blend multiplies by alpha
  #include <colorspace_fragment>
}`;

export function createCardFx({ THREE }) {
  // ---- the aura: one quad per flying card ------------------------------------------------------------------------
  const quad = new THREE.PlaneGeometry(1, 1);
  const ag = new THREE.InstancedBufferGeometry();
  ag.setIndex(quad.index);
  ag.setAttribute('position', quad.getAttribute('position'));
  const NA = FX.aura;
  const mk = (k) => new THREE.InstancedBufferAttribute(new Float32Array(NA * k), k).setUsage(THREE.DynamicDrawUsage);
  const A = { aC: mk(4), aR: mk(3), aU: mk(3), aHalf: mk(4), aCol: mk(4) };
  for (const k of Object.keys(A)) ag.setAttribute(k, A[k]);
  ag.instanceCount = 0;
  const amat = new THREE.ShaderMaterial({ vertexShader: AURA_VERT, fragmentShader: AURA_FRAG, transparent: true,
    depthTest: true, depthWrite: false, blending: THREE.AdditiveBlending, side: THREE.DoubleSide });
  amat.toneMapped = false;
  const aura = new THREE.Mesh(ag, amat);
  aura.name = 'cut-card-aura';
  aura.frustumCulled = false;
  aura.renderOrder = FX.auraOrder;
  aura.visible = false;
  let na = 0;

  // ---- sprites and the pools -------------------------------------------------------------------------------------
  const sprites = createSprites({ THREE, cap: FX.sprites, renderOrder: FX.renderOrder, name: 'cut-card-fx' });
  const parts = createParticlePool(FX.parts);
  const rings = [];
  for (let i = 0; i < FX.rings; i++) rings.push({ live: false, age: 0, delay: 0, life: 0.4, x: 0, y: 0, z: 0, r0: 0, r1: 0, w: 0.004, c: [255, 255, 255], a: 1 });
  // the cracks of light: a line from the hit point toward the card's edge, brightest at the hit
  const seams = [];
  for (let i = 0; i < FX.seams; i++) seams.push({ live: false, age: 0, x0: 0, y0: 0, z0: 0, x1: 0, y1: 0, z1: 0, w: 1, gold: false, s: 1 });
  const C = { accent: [255, 105, 180], pale: [255, 214, 234], gold: [255, 222, 150], warm: [255, 244, 228] };
  const st = { hits: 0, beatHits: 0, cracks: 0, bursts: 0, beatBursts: 0, flourishes: 0, puffs: 0, pops: 0, sparks: 0, motes: 0, embers: 0, auras: 0, peakSprites: 0 };
  const kindsSeen = { subliminal: 0, spiral: 0, glitch: 0, flash: 0 };
  let seed = 0x2468ace;
  const rand = () => { seed = (seed * 1664525 + 1013904223) >>> 0; return seed / 4294967296; };

  function setPalette(pal) {
    const rgb = (h, out) => { if (typeof h !== 'string') return; const v = parseInt(h.replace('#', ''), 16); if (Number.isFinite(v)) { out[0] = (v >> 16) & 255; out[1] = (v >> 8) & 255; out[2] = v & 255; } };
    if (!pal) return;
    rgb(pal.accent, C.accent); rgb(pal.pale, C.pale);
  }

  function attach(parent) {
    if (!parent) return;
    if (aura.parent !== parent) parent.add(aura);
    if (sprites.mesh.parent !== parent) parent.add(sprites.mesh);
  }

  // ---- emitting --------------------------------------------------------------------------------------------------
  function mote(x, y, z, vx, vy, vz, size, c, a, life, drag = 2.2, g = 0.2, env = 0) {
    const p = parts.take();
    p.x = x; p.y = y; p.z = z; p.vx = vx; p.vy = vy; p.vz = vz; p.size = size;
    p.cr = c[0]; p.cg = c[1]; p.cb = c[2]; p.a = a; p.life = life; p.drag = drag; p.g = g; p.env = env;
    return p;
  }
  function ring(x, y, z, r0, r1, w, life, c, a, delay = 0) {
    let k = null;
    for (const q of rings) { if (!q.live) { k = q; break; } if (!k || q.age > k.age) k = q; }
    k.live = true; k.age = 0; k.delay = delay; k.life = life; k.x = x; k.y = y; k.z = z; k.r0 = r0; k.r1 = r1; k.w = w; k.a = a;
    k.c = c;
  }
  function crack(x0, y0, z0, x1, y1, z1, w, gold, s) {
    let q = null;
    for (const k of seams) { if (!k.live) { q = k; break; } if (!q || k.age > q.age) q = k; }
    q.live = true; q.age = 0; q.x0 = x0; q.y0 = y0; q.z0 = z0; q.x1 = x1; q.y1 = y1; q.z1 = z1; q.w = w; q.gold = gold; q.s = s;
    st.cracks++;
  }
  const lift = (c, out) => { out[0] = Math.min(255, c[0] * 255); out[1] = Math.min(255, c[1] * 255); out[2] = Math.min(255, c[2] * 255); return out; };

  /**
   * A card hit: it shatters from (hx, hy) on its face (unit coordinates). The cracks of light run from the hit out
   * along the pieces' wedge edges, a ring (two and gold on a PERFECT) opens at the hit in the picture's own colour,
   * sparks fly out in the card's plane and away from the player, a soft bloom of the picture's colour sits on it.
   * hit = { c, r, u, f, hw, hh (metres, at the card's scale), hx, hy, colour (0..1), onBeat, streak, m, view,
   *         angles (wedge start angles about the hit, in the face's true proportion), n (how many) }
   */
  const _own = [0, 0, 0];
  function hit(h) {
    const plan = hitPlan(h.onBeat, h.streak, h.m);
    const view = h.view > 1 ? h.view : 1;
    st.hits++; if (h.onBeat) st.beatHits++;
    const { c, r, u, f, hw, hh } = h;
    const px = c.x + r.x * h.hx * hw + u.x * h.hy * hh, py = c.y + r.y * h.hx * hw + u.y * h.hy * hh, pz = c.z + r.z * h.hx * hw + u.z * h.hy * hh;
    const col = h.colour || [1, 0.7, 0.85];
    const own = lift(col, _own).slice();
    const hot = plan.gold ? C.gold : own;
    // the cracks: from the hit point out along each wedge's start edge to the face's border
    if (h.angles && h.m > 0) {
      for (let i = 0; i < h.n; i++) {
        const a = h.angles[i];
        const dx = Math.cos(a) / ASPECT, dy = Math.sin(a);   // a unit face step along the edge
        let t = 9;
        if (dx > 1e-6) t = Math.min(t, (1 - h.hx) / dx); else if (dx < -1e-6) t = Math.min(t, (-1 - h.hx) / dx);
        if (dy > 1e-6) t = Math.min(t, (1 - h.hy) / dy); else if (dy < -1e-6) t = Math.min(t, (-1 - h.hy) / dy);
        const ex = h.hx + dx * t * 0.92, ey = h.hy + dy * t * 0.92;
        const x1 = c.x + r.x * ex * hw + u.x * ey * hh, y1 = c.y + r.y * ex * hw + u.y * ey * hh, z1 = c.z + r.z * ex * hw + u.z * ey * hh;
        // a hair in front of the face, so the light is not hidden in the break
        crack(px + f.x * 0.004, py + f.y * 0.004, pz + f.z * 0.004, x1 + f.x * 0.004, y1 + f.y * 0.004, z1 + f.z * 0.004, plan.crackW * (hh / 0.21), plan.gold, view);
      }
    }
    if (h.seam) return plan;   // pass 22 (BLADE): a laser cut is one seam of light along the stroke, no hit flash
    const R = hh * plan.ringR;
    ring(px, py, pz, R * 0.12, R, (0.01 * (hh / 0.21) + 0.003) * view, 0.45, hot, plan.gold ? 0.62 : 0.46);
    if (plan.rings > 1) ring(px, py, pz, R * 0.3, R * 1.6, (0.007 * (hh / 0.21) + 0.002) * view, 0.62, C.gold, 0.36, 0.07);
    // the sparks: out in the card's plane from the hit and away from the eye, in the picture's colour with a few warm ones
    for (let k = 0; k < plan.sparks; k++) {
      const a = rand() * Math.PI * 2;
      const ca = Math.cos(a), sa = Math.sin(a);
      const sp = (0.5 + 1.1 * rand()) * (0.6 + 0.4 * (hh / 0.21)) * Math.pow(view, 0.8);
      const away = 0.15 + 0.35 * rand();
      const vx = (r.x * ca + u.x * sa) * sp - f.x * away, vy = (r.y * ca + u.y * sa) * sp - f.y * away + 0.12, vz = (r.z * ca + u.z * sa) * sp - f.z * away;
      const which = rand();
      const c2 = which < 0.22 ? C.warm : which < 0.5 && plan.gold ? C.gold : own;
      mote(px, py, pz, vx, vy, vz, (0.0035 + 0.0045 * rand()) * view, c2, 1, 0.35 + 0.4 * rand(), 2.6, 0.9 * view);
      st.sparks++;
    }
    // a soft bloom of the picture's colour where it was hit (gold on a PERFECT), quick in, slow out
    mote(px, py, pz, 0, 0.02, 0, hh * (plan.gold ? 0.34 : 0.24) * view, hot, plan.gold ? 0.24 : 0.15, 0.4, 1, 0, 1);
    return plan;
  }

  /** The bubble's pop seen from afar (round 3): a soft flash in its tint, a ring and a puff of motes thrown off its film. */
  function puff(x, y, z, R, tint, m = 1) {
    st.puffs++;
    const c = [Math.min(255, tint[0] * 255 * 0.6 + C.pale[0] * 0.4), Math.min(255, tint[1] * 255 * 0.6 + C.pale[1] * 0.4), Math.min(255, tint[2] * 255 * 0.6 + C.pale[2] * 0.4)];
    mote(x, y, z, 0, 0.03, 0, R * 1.5, c, 0.4, 0.42, 1, 0, 1);
    ring(x, y, z, R * 0.9, R * 2.5, 0.012, 0.5, C.pale, 0.55);
    const n = Math.round(JUICE.puffMotes * (m > 0 ? Math.min(1, m) : 0));
    for (let k = 0; k < n; k++) {
      const a = rand() * Math.PI * 2, b = (rand() - 0.5) * 1.2;
      const ux = Math.cos(a) * Math.cos(b), uy = Math.sin(b), uz = Math.sin(a) * Math.cos(b);
      const sp = 0.5 + 0.6 * rand();
      mote(x + ux * R, y + uy * R, z + uz * R, ux * sp, uy * sp + 0.12, uz * sp, 0.018 + 0.018 * rand(), k % 3 === 0 ? C.accent : c, 0.75, 0.5 + 0.4 * rand(), 2, 0.3);
      st.motes++;
    }
  }

  /**
   * A bubble hit, its burst by kind (targetLook.js burstPlan). b = { x, y, z (its middle), R (film radius, metres),
   * px, py, pz (the hit point), kind, tint (0..1, the kind's tone), onBeat, m, eye { x, y, z } }. The face flares in
   * the kind's colour (a bloom on the middle), a ring opens from the hit point (and a gold one on a PERFECT), and
   * the motes move as the kind does. Nothing comes toward the face.
   */
  const _kc = [0, 0, 0], _kl = [0, 0, 0];
  function burst(b) {
    const plan = burstPlan(b.kind, b.onBeat, b.m);
    st.bursts++; if (b.onBeat) st.beatBursts++;
    if (kindsSeen[plan.kind] != null) kindsSeen[plan.kind]++;
    const kc = lift(b.tint || [1, 0.8, 0.9], _kc).slice();
    // a lighter tone of the kind for the motes, so they read as light against the room
    // (85 percent the kind's own: at 65 the four washed toward pink over the pink room in the flat stills)
    _kl[0] = Math.min(255, kc[0] * 0.85 + 255 * 0.15); _kl[1] = Math.min(255, kc[1] * 0.85 + 255 * 0.15); _kl[2] = Math.min(255, kc[2] * 0.85 + 255 * 0.15);
    const kl = _kl.slice();
    const { x, y, z, R } = b;
    const ex = b.eye ? b.eye.x : 0, ey = b.eye ? b.eye.y : 0, ez = b.eye ? b.eye.z : 0;
    let fx = ex - x, fy = ey - y, fz = ez - z;
    const fl = Math.hypot(fx, fy, fz) || 1; fx /= fl; fy /= fl; fz /= fl;   // toward the eye
    // the bubble's own frame facing the eye: right, up
    let rx = fz, rz = -fx; const rl = Math.hypot(rx, rz) || 1; rx /= rl; rz /= rl;
    const ux = fy * rz, uy = fz * rx - fx * rz, uz = -fy * rx;
    const px = b.px != null ? b.px : x + fx * R, py = b.py != null ? b.py : y + fy * R, pz = b.pz != null ? b.pz : z + fz * R;
    const far = Math.max(1, Math.pow(fl / 1.2, 0.5));   // a far bubble's light a little bigger, so it reads from four metres
    // every mote of a burst keeps a little away from the eye along the view, whatever its pattern and the bubble's height
    const am = (...a) => { const p = mote(...a); const t = p.vx * fx + p.vy * fy + p.vz * fz + 0.02; if (t > 0) { p.vx -= fx * t; p.vy -= fy * t; p.vz -= fz * t; } return p; };
    // the face flares in its colour: a bloom on the middle, then the ring from the hit point
    // (sized to the bubble, never a wash: in the first stills a bloom of 1.3 film radii at 0.5 read as a white flash)
    am(x, y, z, 0, 0.02, 0, R * 0.85 * plan.bloom, kc, plan.kind === 'flash' ? 0.3 : 0.26, 0.42, 1, 0, 1);
    // pass 24 (director, the bubble lane's request): a 3D bubble asks for no ring here (b.noRing), its own fine pop ring is enough
    if (!b.noRing) ring(px, py, pz, R * 0.25, R * 2.1, 0.012 * far, 0.48, plan.gold ? C.gold : kc, 0.6);
    if (plan.rings > 1 && !b.noRing) ring(x, y, z, R * 0.9, R * 3.0, 0.009 * far, 0.66, C.gold, 0.42, 0.07);
    const gold = plan.gold;
    const pick = (i) => (gold && i % 3 === 0 ? C.gold : i % 4 === 1 ? C.warm : kl);
    const n = plan.motes;
    if (plan.pattern === 'rise') {
      // the whisper: a soft second ring, and motes that drift up slowly, long and quiet
      if (!b.noRing) ring(x, y, z, R * 0.6, R * 1.6, 0.006 * far, 0.9, kl, 0.4, 0.12);
      for (let i = 0; i < n; i++) {
        const a = rand() * Math.PI * 2, rr = R * (0.4 + 0.7 * rand());
        const ox = rx * Math.cos(a) * rr + ux * Math.sin(a) * rr, oy = uy * Math.sin(a) * rr, oz = rz * Math.cos(a) * rr + uz * Math.sin(a) * rr;
        am(x + ox, y + oy, z + oz, ox * 0.4 - fx * 0.05, 0.12 + 0.18 * rand(), oz * 0.4 - fz * 0.05, (0.012 + 0.012 * rand()) * far, pick(i), 0.7, plan.life * (0.7 + 0.5 * rand()), 0.8, -0.04, 1);
        st.motes++;
      }
    } else if (plan.pattern === 'arms') {
      // the spiral: three arms flung out turning, in the plane facing the eye
      const turn = rand() * Math.PI * 2;
      for (let i = 0; i < n; i++) {
        const arm = i % 3, k = (Math.floor(i / 3) + rand() * 0.5) / Math.max(1, Math.ceil(n / 3));
        const a = turn + arm * (Math.PI * 2 / 3) + k * 2.4;
        const rr = R * (0.3 + 1.1 * k);
        const ca = Math.cos(a), sa = Math.sin(a);
        const ox = rx * ca + ux * sa, oy = uy * sa, oz = rz * ca + uz * sa;
        const tx = -rx * sa + ux * ca, ty = uy * ca, tz = -rz * sa + uz * ca;   // along the turn
        const sp = (0.45 + 0.5 * k) * far;
        am(x + ox * rr, y + oy * rr, z + oz * rr, (ox * 0.5 + tx) * sp - fx * 0.1, (oy * 0.5 + ty) * sp, (oz * 0.5 + tz) * sp - fz * 0.1, (0.01 + 0.01 * rand()) * far, pick(i), 0.85, plan.life * (0.7 + 0.5 * rand()), 2.4, 0.05, 0);
        st.motes++;
      }
    } else if (plan.pattern === 'streaks') {
      // the glitch: it tears into short sideways streaks, row by row, quick and gone
      const rows = Math.max(3, Math.round(n / 4));
      for (let i = 0; i < n; i++) {
        const row = i % rows, j = Math.floor(i / rows);
        const yy = (row / Math.max(1, rows - 1) - 0.5) * 1.8 * R + (rand() - 0.5) * 0.02;
        const dir = row % 2 === 0 ? 1 : -1;
        const sp = (0.9 + 0.9 * rand()) * dir * far;
        const xx = (rand() - 0.5) * R + j * 0.018 * dir;
        am(x + rx * xx + ux * yy, y + uy * yy, z + rz * xx + uz * yy, rx * sp - fx * 0.05, 0, rz * sp - fz * 0.05, (0.007 + 0.006 * rand()) * far, pick(i), 0.95, plan.life * (0.6 + 0.6 * rand()), 4, 0, 0);
        st.motes++;
      }
    } else {
      // the flash: a bright star, rays of motes straight out
      const rays = 8;
      for (let i = 0; i < n; i++) {
        const a = ((i % rays) / rays) * Math.PI * 2 + (rand() - 0.5) * 0.12;
        const ca = Math.cos(a), sa = Math.sin(a);
        const ox = rx * ca + ux * sa, oy = uy * sa, oz = rz * ca + uz * sa;
        const sp = (0.6 + 1.1 * rand()) * far;
        am(x + ox * R * 0.6, y + oy * R * 0.6, z + oz * R * 0.6, ox * sp - fx * 0.08, oy * sp + 0.04, oz * sp - fz * 0.08, (0.008 + 0.008 * rand()) * far, pick(i), 0.95, plan.life * (0.6 + 0.5 * rand()), 2.8, 0.15, 0);
        st.motes++;
      }
    }
    return plan;
  }

  /** The flourish of a card a flash bubble throws, at its birth: a small ring and a puff of the picture's colour. */
  function flourish(x, y, z, size, colour, m = 1) {
    st.flourishes++;
    const own = lift(colour || [1, 0.8, 0.9], _own).slice();
    ring(x, y, z, size * 0.4, size * 1.8, 0.008, 0.4, C.pale, 0.5);
    const n = Math.round(10 * (m > 0 ? Math.min(1, m) : 0));
    for (let k = 0; k < n; k++) {
      const a = rand() * Math.PI * 2, b = (rand() - 0.5) * 1.4;
      const ux = Math.cos(a) * Math.cos(b), uy = Math.sin(b), uz = Math.sin(a) * Math.cos(b);
      const sp = 0.35 + 0.45 * rand();
      mote(x, y, z, ux * sp, uy * sp + 0.1, uz * sp, 0.008 + 0.008 * rand(), k % 2 ? own : C.pale, 0.85, 0.45 + 0.3 * rand(), 2.4, 0.2);
      st.motes++;
    }
  }

  // ---- the frame -------------------------------------------------------------------------------------------------
  function begin(dt) {
    parts.step(dt);
    sprites.begin();
    na = 0;
    for (const k of rings) { if (k.live) { if (k.delay > 0) k.delay -= dt; else k.age += dt; if (k.age >= k.life) k.live = false; } }
    for (const q of seams) { if (q.live) { q.age += dt; if (q.age >= JUICE.seamS) q.live = false; } }
  }
  /** A soft dot now (the trails, the edge motes drawn in place). */
  function dot(x, y, z, rM, c, a) { return sprites.dot(x, y, z, rM, c[0], c[1], c[2], a); }
  /** One card's aura: centre c, its (tumbled) unit right and up, its half sizes, the glow's reach, colour, alpha. */
  function putAura(c, r, u, hw, hh, reach, col, a, behind = 0.006) {
    if (na >= NA || !(a > 0.003)) return false;
    A.aC.setXYZW(na, c.x, c.y, c.z, behind);
    A.aR.setXYZ(na, r.x, r.y, r.z);
    A.aU.setXYZ(na, u.x, u.y, u.z);
    A.aHalf.setXYZW(na, hw, hh, reach, Math.min(hw, hh) * 0.1);
    A.aCol.setXYZW(na, col[0] / 255, col[1] / 255, col[2] / 255, Math.min(1, a));
    na++; st.auras++;
    return true;
  }
  function end() {
    // the cracks of light: a bright warm core with a wider glow round it, brightest at the hit, thinning outward
    for (const q of seams) {
      if (!q.live) continue;
      const g = seamGlow(q.age);
      if (g <= 0.003) continue;
      const len = Math.hypot(q.x1 - q.x0, q.y1 - q.y0, q.z1 - q.z0);
      const n = Math.max(6, Math.min(JUICE.crackDots, Math.ceil(len / 0.012)));
      const core = q.gold ? C.gold : C.warm;
      for (let i = 0; i <= n; i++) {
        const t = i / n;
        // the crack runs out from the hit over its first few frames
        if (t > Math.min(1, q.age / 0.05)) break;
        const taper = 1 - 0.65 * t;
        const x = q.x0 + (q.x1 - q.x0) * t, y = q.y0 + (q.y1 - q.y0) * t, z = q.z0 + (q.z1 - q.z0) * t;
        sprites.dot(x, y, z, (0.004 + 0.004 * taper) * q.w * q.s, core[0], core[1], core[2], g * (0.35 + 0.65 * taper));
        if (i % 3 === 0) sprites.dot(x, y, z, 0.018 * q.w * taper * q.s, C.accent[0], C.accent[1], C.accent[2], 0.3 * g * taper);
      }
    }
    for (const k of rings) {
      if (!k.live || k.delay > 0) continue;
      const u = k.age / k.life;
      const e = 1 - (1 - u) * (1 - u);
      sprites.ring(k.x, k.y, k.z, k.r0 + (k.r1 - k.r0) * e, k.w * (1 - 0.5 * u), k.c[0], k.c[1], k.c[2], k.a * (1 - u) * (1 - u * 0.4));
    }
    for (const p of parts.parts) {
      if (!p.live) continue;
      const a = p.a * envelope(p.env, p.age / p.life);
      sparkDot(sprites, p, a, C.pale || C.accent);   // pass 23 (FLAIR): size and colour over its life, a tail while it flies
    }
    const n = sprites.end();
    if (n > st.peakSprites) st.peakSprites = n;
    ag.instanceCount = na;
    aura.visible = na > 0;
    if (na) for (const k of Object.keys(A)) A[k].needsUpdate = true;
    return n;
  }

  return {
    meshes: [aura, sprites.mesh], aura, sprites, parts, C,
    attach, setPalette, begin, end, hit, puff, burst, flourish, mote, ring, dot, putAura, rand,
    /** Pass 31 (FX, review): the run is over, every mote, ring and crack goes now (nothing of Play draws on). */
    clear() {
      for (const p of parts.parts) p.live = false;
      for (const k of rings) k.live = false;
      for (const k of seams) k.live = false;
    },
    stats:() => ({ ...st, kinds: { ...kindsSeen }, sprites: sprites.count, auraNow: na, partsLive: parts.live }),
    dispose() {
      for (const m of [aura, sprites.mesh]) if (m.parent) m.parent.remove(m);
      ag.dispose(); quad.dispose(); amat.dispose(); sprites.dispose();
    },
  };
}
