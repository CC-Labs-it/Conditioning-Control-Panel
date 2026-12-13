/* ============================================================================
 * dome/cut/play/markFx.js - pass 20, lane STILL: the look of the Stillness in
 * the play field (contract ROUND 12).
 *
 * The owner's picture, approved: "the shot hangs in the air beside the target
 * as a mark (the comet stops just short with its trail frozen, so after five
 * shots there is a fan of light lines from the hand to five sealed targets)".
 *
 *   - THE LIGHT LINES. Each marked shot leaves a thin line of light from where
 *     it left the hand to its comet's head, brightest at the head and faint by
 *     the hand. All of them are ONE draw: one merged ribbon geometry made once
 *     with a slot per mark (STILL.maxMarks), each turned to face the eye in the
 *     vertex shader, additive, depth tested, writing no depth. Hidden (no draw)
 *     whenever no slot shows. Its program is linked at mount (compile()).
 *   - THE SEALS. A thin ring that tightens onto the marked target, with as
 *     many small pips at its top as the mark's place in the order, and a soft
 *     glow on the hanging comet's head: drawn into the play lane's one sprite
 *     layer (fxSprites), so they cost no draw of their own.
 *   - THE CHARGE RING. A thin ring at each controller (on the flat page by the
 *     pointer) whose dots light with cut.still.charge and that holds a steady
 *     glow when it is full: the same sprite layer, no draw of its own.
 * A pop or a cancel lets a slot go over MARK.fadeS (never in one frame).
 * Nothing here is allocated in a frame.
 * ==========================================================================*/

import { STILL } from '../core/contract.js';
import { MARK, CHARGE, sealRadius, chargeDots } from './still.js';

const ROWS = 12;

const VERT = /* glsl */`
attribute float aS;
attribute float aSide;
attribute float aSlot;
uniform vec3 uB[${STILL.maxMarks}];
uniform vec3 uT[${STILL.maxMarks}];
uniform float uA[${STILL.maxMarks}];
uniform vec2 uW;
varying float vS; varying float vX; varying float vA;
void main() {
  int i = int(aSlot + 0.5);
  vec3 b = uB[i]; vec3 t = uT[i];
  vec4 wp = modelMatrix * vec4(mix(b, t, aS), 1.0);
  vec3 wd = mat3(modelMatrix) * (t - b);
  float dl = length(wd);
  wd = dl > 1e-6 ? wd / dl : vec3(0.0, 0.0, -1.0);
  vec3 toEye = wp.xyz - cameraPosition;
  vec3 side = cross(wd, toEye);
  float sl = length(side);
  side = sl > 1e-6 ? side / sl : vec3(1.0, 0.0, 0.0);
  float w = uW.x + uW.y * length(toEye);
  wp.xyz += side * aSide * w * step(0.002, uA[i]);
  vS = aS; vX = aSide; vA = uA[i];
  gl_Position = projectionMatrix * viewMatrix * wp;
}`;
const FRAG = /* glsl */`
uniform vec3 uCore;
uniform vec3 uGlow;
varying float vS; varying float vX; varying float vA;
void main() {
  float x = abs(vX);
  float core = exp(-x * x * 26.0);
  float glow = exp(-x * x * 3.0) * 0.4;
  float along = mix(0.12, 1.0, pow(vS, 1.6)) * smoothstep(0.0, 0.06, vS);
  float a = (core + glow) * along * vA;
  if (a < 0.003) discard;
  gl_FragColor = vec4(mix(uGlow, uCore, clamp(core, 0.0, 1.0)), clamp(a, 0.0, 1.0));
  #include <colorspace_fragment>
}`;

/**
 * createMarkFx({ THREE }) -> { mesh, put, let, clear, draw, charge, setColours, compile, stats, dispose }
 * put(i, { o, head, c, R, pips, hr }) each frame for each mark that hangs (o where its shot left the hand, head its
 * comet's head, c the target's centre, R its drawn radius, pips its place in the order, hr the head's radius);
 * let(i) lets slot i go (a pop or a cancel). draw(sprites, eye, dt, low) draws the seals and heads into the sprite
 * layer and readies the one line draw.
 */
export function createMarkFx({ THREE }) {
  const N = STILL.maxMarks;
  const V = () => ({ x: 0, y: 0, z: 0 });
  const slots = [];
  for (let i = 0; i < N; i++) slots.push({ on: false, held: false, age: 0, gone: 0, o: V(), head: V(), c: V(), R: 0.1, pips: 1, hr: 0.02, a: 0 });
  let mesh = null, U = null, geo = null, mat = null;
  if (THREE) {
    const per = (ROWS + 1) * 2, n = per * N;
    const aS = new Float32Array(n), aSide = new Float32Array(n), aSlot = new Float32Array(n);
    const index = [];
    for (let h = 0; h < N; h++) {
      for (let r = 0; r <= ROWS; r++) {
        const v = h * per + r * 2;
        aS[v] = aS[v + 1] = r / ROWS; aSide[v] = -1; aSide[v + 1] = 1; aSlot[v] = aSlot[v + 1] = h;
        if (r < ROWS) index.push(v, v + 1, v + 2, v + 1, v + 3, v + 2);
      }
    }
    geo = new THREE.BufferGeometry();
    geo.setAttribute('position', new THREE.BufferAttribute(new Float32Array(n * 3), 3));
    geo.setAttribute('aS', new THREE.BufferAttribute(aS, 1));
    geo.setAttribute('aSide', new THREE.BufferAttribute(aSide, 1));
    geo.setAttribute('aSlot', new THREE.BufferAttribute(aSlot, 1));
    geo.setIndex(index);
    U = {
      uB: { value: slots.map(() => new THREE.Vector3()) }, uT: { value: slots.map(() => new THREE.Vector3(0, 0, -1)) },
      uA: { value: new Float32Array(N) }, uW: { value: new THREE.Vector2(MARK.lineW, MARK.linePerM) },
      uCore: { value: new THREE.Color(1, 0.97, 0.95) }, uGlow: { value: new THREE.Color(0.75, 0.82, 1) },
    };
    mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: VERT, fragmentShader: FRAG, transparent: true,
      depthTest: true, depthWrite: false, blending: THREE.AdditiveBlending, side: THREE.DoubleSide });
    mat.toneMapped = false;
    mesh = new THREE.Mesh(geo, mat);
    mesh.name = 'cut-mark-lines';
    mesh.frustumCulled = false;
    mesh.renderOrder = 9;
    mesh.visible = false;
  }
  let puts = 0, drawn = 0, peak = 0;
  const cp = (a, b) => { a.x = b.x; a.y = b.y; a.z = b.z; };

  function put(i, m) {
    const s = slots[i];
    if (!s) return;
    if (!s.on || !s.held) { s.on = true; s.held = true; s.age = 0; s.gone = 0; }
    cp(s.o, m.o); cp(s.head, m.head); cp(s.c, m.c);
    s.R = m.R > 0 ? m.R : 0.1; s.pips = Math.max(1, m.pips | 0); s.hr = m.hr > 0 ? m.hr : 0.02;
    puts++;
  }
  function letGo(i) { const s = slots[i]; if (s && s.on && s.held) { s.held = false; s.gone = 0; } }
  function clear() { for (const s of slots) { s.on = false; s.held = false; s.a = 0; } if (mesh) mesh.visible = false; if (U) U.uA.value.fill(0); }

  // the plane square to the eye at a point: right and up (scratch)
  const R_ = V(), U_ = V();
  function faceAxes(p, eye) {
    let fx = eye.x - p.x, fy = eye.y - p.y, fz = eye.z - p.z;
    const fl = Math.hypot(fx, fy, fz) || 1; fx /= fl; fy /= fl; fz /= fl;
    let rx = fz, rz = -fx; const rl = Math.hypot(rx, rz) || 1; rx /= rl; rz /= rl;
    R_.x = rx; R_.y = 0; R_.z = rz;
    U_.x = fy * rz; U_.y = fz * rx - fx * rz; U_.z = -fy * rx;
    return fl;
  }

  /**
   * The seals and the hanging heads into the sprite layer, and the light lines' uniforms. dt is real time (the seal is
   * the player's own answer and never slows). cols: { seal, pip, head } 0..255 arrays.
   */
  function draw(sprites, eye, dt, low, cols) {
    let any = 0;
    for (let i = 0; i < N; i++) {
      const s = slots[i];
      if (!s.on) { if (U) U.uA.value[i] = 0; continue; }
      s.age += dt;
      if (!s.held) { s.gone += dt; if (s.gone >= MARK.fadeS) { s.on = false; if (U) U.uA.value[i] = 0; continue; } }
      // in over the fade's length, out over it: never a flash
      const a = Math.min(1, s.age / MARK.fadeS) * (s.held ? 1 : 1 - s.gone / MARK.fadeS);
      s.a = a;
      any++;
      const d = faceAxes(s.c, eye);
      const k = Math.max(1, d);
      const R = sealRadius(s.age, s.R, low);
      if (sprites) {
        sprites.ring(s.c.x, s.c.y, s.c.z, R, MARK.sealW * k, cols.seal[0], cols.seal[1], cols.seal[2], 0.7 * a);
        const pr = MARK.pipR * Math.max(1, d / 0.65) * 0.5;
        const n = s.pips, gap = MARK.pipGap;
        for (let q = 0; q < n; q++) {
          const ang = Math.PI / 2 + (q - (n - 1) / 2) * gap;
          const ca = Math.cos(ang) * R, sa = Math.sin(ang) * R;
          sprites.dot(s.c.x + R_.x * ca + U_.x * sa, s.c.y + U_.y * sa, s.c.z + R_.z * ca + U_.z * sa, pr, cols.pip[0], cols.pip[1], cols.pip[2], 0.9 * a);
        }
        // the comet's head, hanging: a small soft glow (the ball itself is the shot's own, shotFx.js)
        sprites.dot(s.head.x, s.head.y, s.head.z, s.hr * MARK.headGlow, cols.head[0], cols.head[1], cols.head[2], MARK.headA * a);
      }
      if (U) { U.uB.value[i].set(s.o.x, s.o.y, s.o.z); U.uT.value[i].set(s.head.x, s.head.y, s.head.z); U.uA.value[i] = MARK.lineA * a; }
    }
    if (mesh) mesh.visible = any > 0;
    drawn = any; if (any > peak) peak = any;
    return any;
  }

  /**
   * The charge ring at p (field metres), radius r, the shown charge k 0..1, ready glow g 0..1 (eased by the caller).
   * cols: { track, dot, ready } 0..255 arrays. Into the sprite layer.
   */
  const dots = { lit: 0, frac: 0 };
  function charge(sprites, p, eye, r, k, g, cols, a = 1) {
    if (!sprites || !(a > 0.003)) return;
    faceAxes(p, eye);
    sprites.ring(p.x, p.y, p.z, r, r * 0.07, cols.track[0], cols.track[1], cols.track[2], CHARGE.trackA * a);
    if (g > 0.003) sprites.dot(p.x, p.y, p.z, r * 1.7, cols.ready[0], cols.ready[1], cols.ready[2], CHARGE.readyA * g * a);
    chargeDots(k, CHARGE.dots, dots);
    const n = CHARGE.dots, dr = CHARGE.dotR * (r / CHARGE.r);
    const lit = dots.lit + (dots.frac > 0.003 ? 1 : 0);
    for (let q = 0; q < lit; q++) {
      // from the top, clockwise to the eye
      const ang = Math.PI / 2 - (q / n) * Math.PI * 2;
      const ca = Math.cos(ang) * r, sa = Math.sin(ang) * r;
      const da = q < dots.lit ? 1 : dots.frac;
      sprites.dot(p.x + R_.x * ca + U_.x * sa, p.y + U_.y * sa, p.z + R_.z * ca + U_.z * sa, dr, cols.dot[0], cols.dot[1], cols.dot[2], 0.85 * da * a);
    }
  }

  return {
    mesh, put, let: letGo, clear, draw, charge,
    /** The lines' colours: core and glow, 0..255 sRGB arrays. */
    setColours(core, glow) {
      if (!U) return;
      if (core) U.uCore.value.setRGB(core[0] / 255, core[1] / 255, core[2] / 255, THREE.SRGBColorSpace);
      if (glow) U.uGlow.value.setRGB(glow[0] / 255, glow[1] / 255, glow[2] / 255, THREE.SRGBColorSpace);
    },
    /** Link the lines' program now, so the first Stillness never compiles in a frame. */
    compile(renderer, camera, scene) {
      if (!mesh || !renderer || typeof renderer.compile !== 'function' || !camera) return false;
      try { renderer.compile(mesh, camera, scene || null); return true; } catch (e) { return false; }
    },
    stats: () => ({ shown: drawn, peak, puts, held: slots.filter((s) => s.on && s.held).length, fading: slots.filter((s) => s.on && !s.held).length,
      tris: mesh ? geo.index.count / 3 : 0, visible: !!(mesh && mesh.visible) }),
    /** For a probe: each slot shown now, numbers only. */
    now: () => slots.map((s, i) => (s.on ? { i, held: s.held, a: Math.round(s.a * 1000) / 1000, pips: s.pips, R: Math.round(s.R * 1000) / 1000,
      head: { ...s.head }, c: { ...s.c } } : null)).filter(Boolean),
    dispose() { if (mesh) { if (mesh.parent) mesh.parent.remove(mesh); geo.dispose(); mat.dispose(); } },
  };
}
