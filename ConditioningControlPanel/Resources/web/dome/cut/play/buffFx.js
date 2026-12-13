/* ============================================================================
 * dome/cut/play/buffFx.js - what Rush's shots look like beyond the shot itself
 * (pass 20, lane BUFF): the chain's lightning arcs, each hand's glow, the solid
 * aim line's numbers and the buff's name at the hand.
 *
 * THE PERFORMANCE LAW (the owner's one condition: "provided we dont fuck up the
 * performances"). The arcs are the only new draw: ONE mesh for every arc, a
 * pooled ribbon of BUFF.arcs arcs written on the CPU each frame they live
 * (about a hundred vertices), thin and additive, depth tested, writing no
 * depth. With no arc alive its draw range is empty, so it costs no draw call,
 * yet it stays in the scene so main.js warmScene compiles its program before
 * play (the first chain never hitches). The hands' glow rides the play lane's
 * sprite layer (fxSprites, already drawn), the name rides its text layer (one
 * atlas, already drawn) and the solid line is two uniforms of the aim lines.
 * Nothing is allocated in a frame.
 *
 * Pass 27 (lane CHAIN; the owner: "we should also sho an indicator on why the cards chain togheter"; the arcs of
 * pass 20 "fire but read faint"). A chain's arc is now its own kind in the same mesh and the same draw: electric
 * violet (buff.js CHAIN_RGB, never the slow-mo's blue or the Laser's orange), about five times as wide, with a dark
 * edge under its light so it reads over a bright picture card (the mesh blends premultiplied: light is added, the
 * dark edge covers; the older thin arcs come out exactly as they did). It RUNS from the target the player shot to
 * the target it pops, arriving as that one pops (CHAIN.hopS), then holds and fades. The Stillness ready's arcs
 * (a shape of their own) keep the old thin white gold look.
 *
 * Comfort: nothing flashes. A chain's arc brings its light up over BUFF.chainInS (0.3 s) while it runs, twitches at
 * BUFF.twitchHz and at low motion neither runs nor twitches. An older arc rises over BUFF.arcInS and is gone in
 * BUFF.arcS (slower at low motion, Gentle Visuals), twitching at BUFF.twitchHz
 * (under 3 Hz; steady at low motion); the hands breathe at BUFF.breathHz.
 * ==========================================================================*/

import { BUFF, BUFF_NAMES, CHAIN_RGB, arcAlpha, arcJag, nameLook, chainAlpha, chainHead, chainFront, chainLife } from './buff.js';
import { shapeAlpha } from './readyFx.js';   // pass 22 (lane READY): the Stillness ready's slower arc

const ARC_VERT = /* glsl */`
attribute float aX;
attribute float aA;
attribute float aK;
varying float vX;
varying float vA;
varying float vK;
void main() {
  vX = aX; vA = aA; vK = aK;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;
const ARC_FRAG = /* glsl */`
uniform vec3 uCore;
uniform vec3 uGlow;
uniform vec3 uChainCore;
uniform vec3 uChainGlow;
varying float vX;
varying float vA;
varying float vK;
void main() {
  float x = abs(vX);
  vec3 col;
  float light;
  float cover = 0.0;
  if (vK < 0.5) {
    // the older thin arc: light only
    float core = exp(-x * x * 26.0);
    float glow = exp(-x * x * 3.0) * 0.45;
    light = (core + glow) * vA;
    col = mix(uGlow, uCore, clamp(core, 0.0, 1.0));
  } else {
    // pass 27: a chain's arc: a hot line, a violet glow round it and a dark edge under both (cover), so it reads
    // over a bright picture as well as over a dark one
    float core = exp(-x * x * 60.0);
    float glow = exp(-x * x * 4.5);
    float ink = 1.0 - smoothstep(0.62, 1.0, x);
    light = (core + glow * 0.95) * vA;
    col = mix(uChainGlow, uChainCore, clamp(core, 0.0, 1.0));
    cover = clamp(max(ink * 0.72, glow) * vA, 0.0, 1.0);   // the violet covers too: over a white picture it stays violet
  }
  if (light + cover < 0.003) discard;
  gl_FragColor = vec4(col, 1.0);
  #include <colorspace_fragment>
  gl_FragColor = vec4(gl_FragColor.rgb * clamp(light, 0.0, 1.0), cover);   // premultiplied: light added, cover darkens
}`;

/**
 * createArcs({ THREE }) -> { mesh, fire(from, to, seed, low), aim(arc, x, y, z), step(dt, eye), live(), stats(), clear(), dispose() }
 * from and to are field points ({ x, y, z }); an arc's `to` may be moved every frame (aim) while its target flies.
 * Without THREE (node tests) the arcs are kept with no mesh.
 */
export function createArcs({ THREE = null, cap = BUFF.arcs, segs = BUFF.arcSegs } = {}) {
  const per = (segs + 1) * 2;
  const recs = [];
  for (let i = 0; i < cap; i++) recs.push({ live: false, age: 0, seed: 0, low: false, chain: false, shape: null, from: { x: 0, y: 0, z: 0 }, to: { x: 0, y: 0, z: 0 } });
  const P = new Float32Array(cap * per * 3), X = new Float32Array(cap * per), Al = new Float32Array(cap * per), Kd = new Float32Array(cap * per);
  for (let a = 0; a < cap; a++) for (let i = 0; i <= segs; i++) { X[a * per + i * 2] = -1; X[a * per + i * 2 + 1] = 1; }
  const index = [];
  for (let a = 0; a < cap; a++) for (let i = 0; i < segs; i++) { const v = a * per + i * 2; index.push(v, v + 1, v + 2, v + 1, v + 3, v + 2); }
  let mesh = null, geo = null, aPos = null, aA = null, aK = null, U = null;
  if (THREE) {
    geo = new THREE.BufferGeometry();
    aPos = new THREE.BufferAttribute(P, 3); aA = new THREE.BufferAttribute(Al, 1); aK = new THREE.BufferAttribute(Kd, 1);
    if (THREE.DynamicDrawUsage != null) { aPos.setUsage(THREE.DynamicDrawUsage); aA.setUsage(THREE.DynamicDrawUsage); aK.setUsage(THREE.DynamicDrawUsage); }
    geo.setAttribute('position', aPos);
    geo.setAttribute('aX', new THREE.BufferAttribute(X, 1));
    geo.setAttribute('aA', aA);
    geo.setAttribute('aK', aK);
    geo.setIndex(index);
    geo.setDrawRange(0, 0);
    const srgb = (c) => new THREE.Color().setRGB(c[0] / 255, c[1] / 255, c[2] / 255, THREE.SRGBColorSpace);
    U = { uCore: { value: new THREE.Color(1, 0.98, 0.93) }, uGlow: { value: new THREE.Color(1, 0.78, 0.38) },
      uChainCore: { value: srgb(CHAIN_RGB.core) }, uChainGlow: { value: srgb(CHAIN_RGB.glow) } };
    // pass 27: premultiplied (one, one minus source alpha): an arc's light is added as before (its alpha is 0), and a
    // chain's dark edge covers what is behind it
    const mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: ARC_VERT, fragmentShader: ARC_FRAG, transparent: true,
      depthTest: false, depthWrite: false, blending: THREE.CustomBlending, blendSrc: THREE.OneFactor, blendDst: THREE.OneMinusSrcAlphaFactor,
      side: THREE.DoubleSide });   // light over the cards it jumps between
    mat.toneMapped = false;
    mesh = new THREE.Mesh(geo, mat);
    mesh.name = 'cut-buff-arcs';
    mesh.frustumCulled = false;
    mesh.renderOrder = 9;    // pass 28: where it was before pass 27;   // pass 27 (lane CHAIN): over the cards (8), the cards' burst (11) and the word targets (12, 13): the first house still had the arc under a word
    // visible until drawn once, so warmScene compiles it before play; after that it shows only while an arc lives (three
    // r169 still issues a draw for an empty draw range, so hiding it is what keeps the draw calls at rest unchanged)
    mesh.onAfterRender = () => { drawn = true; };
  }
  let drawn = false;
  let fired = 0, peak = 0, liveN = 0, chainFired = 0;

  /** shape (pass 22, lane READY): { inS, lifeS } for a slower arc of its own (the Stillness ready), else the chain's. */
  function fire(from, to, seed = 0, low = false, shape = null) {
    let k = recs.find((q) => !q.live);
    if (!k) k = recs.reduce((m, q) => (q.age > m.age ? q : m));
    k.live = true; k.age = 0; k.seed = seed | 0; k.low = !!low; k.shape = shape && shape.lifeS > 0 ? shape : null;
    k.chain = !k.shape;   // pass 27: an arc with no shape of its own is a chain's (the wide violet one that runs)
    if (k.chain) chainFired++;
    k.from.x = from.x; k.from.y = from.y; k.from.z = from.z;
    k.to.x = to.x; k.to.y = to.y; k.to.z = to.z;
    fired++;
    return k;
  }
  function aim(k, x, y, z) { if (k && k.live) { k.to.x = x; k.to.y = y; k.to.z = z; } }

  // scratch: the path's points, written in place
  const px = new Float32Array(segs + 1), py = new Float32Array(segs + 1), pz = new Float32Array(segs + 1);
  function step(dt, eye) {
    let n = 0;
    for (const k of recs) {
      if (!k.live) continue;
      k.age += Math.max(0, dt);
      const a = k.shape ? shapeAlpha(k.age, k.shape) : k.chain ? chainAlpha(k.age, k.low) : arcAlpha(k.age, k.low);
      if (k.chain ? k.age >= chainLife(k.low) : (!(a > 0) && k.age > (k.shape ? k.shape.inS : BUFF.arcInS))) { k.live = false; continue; }
      const head = k.chain ? chainHead(k.age, k.low) : 1;
      // the straight line, and two ways square to it (one facing the eye) for the jag
      let dx = k.to.x - k.from.x, dy = k.to.y - k.from.y, dz = k.to.z - k.from.z;
      const len = Math.hypot(dx, dy, dz) || 1e-3;
      dx /= len; dy /= len; dz /= len;
      const ex = (k.from.x + k.to.x) / 2 - eye.x, ey = (k.from.y + k.to.y) / 2 - eye.y, ez = (k.from.z + k.to.z) / 2 - eye.z;
      let ux = dy * ez - dz * ey, uy = dz * ex - dx * ez, uz = dx * ey - dy * ex;
      const ul = Math.hypot(ux, uy, uz) || 1; ux /= ul; uy /= ul; uz /= ul;
      const vx = dy * uz - dz * uy, vy = dz * ux - dx * uz, vz = dx * uy - dy * ux;
      const twitch = k.low ? 0 : Math.floor(k.age * BUFF.twitchHz);
      const J = (k.chain ? BUFF.chainJag : BUFF.jag) * len;
      for (let i = 0; i <= segs; i++) {
        const s = i / segs, env = Math.sin(Math.PI * s);
        const ju = (arcJag(k.seed + twitch * 977, i) - 0.5) * 2 * J * env, jv = (arcJag(k.seed + 31 + twitch * 977, i) - 0.5) * J * env;
        px[i] = k.from.x + dx * len * s + ux * ju + vx * jv;
        py[i] = k.from.y + dy * len * s + uy * ju + vy * jv;
        pz[i] = k.from.z + dz * len * s + uz * ju + vz * jv;
      }
      // the ribbon: each point pushed square to its line and to the eye, about as wide to the eye near or far
      const base = n * per;
      for (let i = 0; i <= segs; i++) {
        const i0 = i > 0 ? i - 1 : i, i1 = i < segs ? i + 1 : i;
        const tx = px[i1] - px[i0], ty = py[i1] - py[i0], tz = pz[i1] - pz[i0];
        const qx = px[i] - eye.x, qy = py[i] - eye.y, qz = pz[i] - eye.z;
        let sx = ty * qz - tz * qy, sy = tz * qx - tx * qz, sz = tx * qy - ty * qx;
        const sl = Math.hypot(sx, sy, sz) || 1;
        const sI = i / segs;
        let w = (k.chain ? BUFF.chainW : BUFF.arcW) * Math.max(0.5, Math.hypot(qx, qy, qz));
        if (k.chain && head < 1) { const hd = (sI - head) / 0.14; w *= 1 + BUFF.chainHeadK * Math.exp(-hd * hd); }   // the running head is wider
        sx *= w / sl; sy *= w / sl; sz *= w / sl;
        const v = base + i * 2, o = v * 3;
        P[o] = px[i] - sx; P[o + 1] = py[i] - sy; P[o + 2] = pz[i] - sz;
        P[o + 3] = px[i] + sx; P[o + 4] = py[i] + sy; P[o + 5] = pz[i] + sz;
        const al = k.chain ? a * chainFront(sI, head) : a * (0.55 + 0.45 * Math.sin(Math.PI * i / segs));
        Al[v] = al; Al[v + 1] = al;
        Kd[v] = 0; Kd[v + 1] = 0;   // pass 28: every arc is the thin light-only kind again (the wide violet kind read "as a cardboard")
      }
      n++;
    }
    liveN = n;
    if (n > peak) peak = n;
    if (geo) {
      geo.setDrawRange(0, n * segs * 6);
      mesh.visible = n > 0 || !drawn;
      if (n) { aPos.needsUpdate = true; aA.needsUpdate = true; aK.needsUpdate = true; }
    }
    return n;
  }
  return {
    mesh, fire, aim, step,
    live: () => liveN,
    stats: () => ({ fired, live: liveN, peak, chain: chainFired, ages: recs.filter((q) => q.live && q.chain).map((q) => Math.round(q.age * 1000) / 1000) }),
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
