/* ============================================================================
 * dome/air/hands.js - the hands in the dome (lane B, families `trails` and
 * `haptics`).
 *
 * trails: each hand leaves a soft light trail as it moves (a ribbon through
 * its last 24 grip positions, wide and bright at the hand, thin and gone after
 * 0.7 s, brighter the faster the hand moves), and each controller's plain
 * white ray (drawn by engine/xr/session.js) is hidden and drawn instead as a
 * soft beam that fades along its length to where the ray rests. Only the look
 * changes: the session still casts the ray, sets its length and hands every
 * hit to the ray targets. Both trails and both beams are ONE additive draw in
 * the rig, rebuilt each frame in place (no allocation), dimmed by
 * 1 - 0.3 * dome.dim. Wave 5: the trail's two colours (bright at the hand,
 * lilac at the tail) are tones of the preset's palette (tones.js), eased over
 * about a second on setPalette().
 *
 * haptics (through xr.haptic, behind an existence check; engine/xr/hands/
 * haptics.js already caps the rate): a tick in the hand that popped a bubble, a
 * softer tick on 'swap' and 'page' in the hand whose stick asked for it, and a
 * gentle beat in both hands on dome 'beat' while dome.depth is above 0.6.
 * ==========================================================================*/

import { dimFactor, DIM_K, clamp01 } from './curves.js';
import { toneLinear, easeK, easeTriple } from './tones.js';

/** The trails' and beams' two colours (linear vertex colours) as tones: the hand's end and the tail's. */
export const TRAIL_TONES = Object.freeze({ hand: [[1.0, 0.62, 0.86], 'accent'], tail: [[0.72, 0.6, 1.0], 'second'] });
export const TRAIL =Object.freeze({ points: 24, lifeS: 0.7, sampleS: 1 / 45, widthM: 0.008, tailM: 0.001, fullSpeed: 1.2, peak: 0.7 });
export const BEAM = Object.freeze({ maxM: 3.5, widthM: 0.006, tipM: 0.0015, alpha: 0.5 });
export const HAPTIC = Object.freeze({
  pop: { intensity: 0.55, ms: 32 },
  nav: { intensity: 0.22, ms: 18 },   // swap and page
  beat: { intensity: 0.16, ms: 50, depth: 0.6 },
});
const SIDES = ['left', 'right'];
const BEAM_PTS = 3;

/** The haptic call for one event, or null (pure, tests). */
export function hapticFor(event, data, depth) {
  if (event === 'pop') return data && data.hand ? { hand: data.hand, ...HAPTIC.pop } : null;
  if (event === 'swap' || event === 'page') return { hand: (data && data.hand) || 'both', ...HAPTIC.nav };
  if (event === 'beat') {
    if (!(depth > HAPTIC.beat.depth)) return null;
    const s = data && Number.isFinite(data.strength) ? clamp01(data.strength) : 1;
    return { hand: 'both', intensity: HAPTIC.beat.intensity * (0.6 + 0.4 * s), ms: HAPTIC.beat.ms };
  }
  return null;
}

/** A trail point's alpha: fresh and fast is bright, old or still is gone. */
export function trailAlpha(ageS, speed) {
  const life = 1 - clamp01(ageS / TRAIL.lifeS);
  const sp = clamp01(speed / TRAIL.fullSpeed);
  return TRAIL.peak * life * life * (0.12 + 0.88 * sp);
}

const VERT = /* glsl */`
attribute vec4 aCol;
varying vec4 vCol;
void main() {
  vCol = aCol;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;
const FRAG = /* glsl */`
uniform float uK;
varying vec4 vCol;
void main() {
  float a = vCol.a * uK;
  gl_FragColor = vec4(vCol.rgb * a, a);
  #include <colorspace_fragment>
}`;

/**
 * createTrails({ THREE, xr, renderer }) -> { mesh, update(dt, { dim, fade }), dispose, stats }
 * The mesh lives in xr.rig (hands, controllers and the head are all rig children).
 */
export function createTrails({ THREE, xr, renderer, palette = null }) {
  const NT = TRAIL.points;
  const vertsTrail = NT * 2, vertsBeam = BEAM_PTS * 2;
  const total = SIDES.length * vertsTrail + 2 * vertsBeam;
  const pos = new Float32Array(total * 3), col = new Float32Array(total * 4);
  const idx = [];
  const strip = (start, n) => { for (let k = 0; k < n - 1; k++) { const a = start + k * 2; idx.push(a, a + 1, a + 2, a + 1, a + 3, a + 2); } };
  for (let h = 0; h < SIDES.length; h++) strip(h * vertsTrail, NT);
  for (let b = 0; b < 2; b++) strip(SIDES.length * vertsTrail + b * vertsBeam, BEAM_PTS);
  const geo = new THREE.BufferGeometry();
  const aPos = new THREE.BufferAttribute(pos, 3).setUsage(THREE.DynamicDrawUsage);
  const aCol = new THREE.BufferAttribute(col, 4).setUsage(THREE.DynamicDrawUsage);
  geo.setAttribute('position', aPos);
  geo.setAttribute('aCol', aCol);
  geo.setIndex(idx);
  const U = { uK: { value: 1 } };
  const mat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: VERT, fragmentShader: FRAG, transparent: true,
    depthTest: true, depthWrite: false, side: THREE.DoubleSide, blending: THREE.CustomBlending,
    blendSrc: THREE.OneFactor, blendDst: THREE.OneFactor });
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'dome-trails';
  mesh.frustumCulled = false;
  mesh.renderOrder = 30;

  // ring buffers of the hands' past points (rig space) and their times
  const hist = {};
  for (const s of SIDES) hist[s] = { x: new Float32Array(NT), y: new Float32Array(NT), z: new Float32Array(NT), t: new Float32Array(NT).fill(-1e6), sp: new Float32Array(NT), head: 0, n: 0, last: -1e6 };
  let clock = 0, fadeNow = 0;
  const _e = new THREE.Vector3(), _a = new THREE.Vector3(), _b = new THREE.Vector3(), _s = new THREE.Vector3(), _d = new THREE.Vector3(), _p = new THREE.Vector3();
  const COL_HAND = toneLinear(palette, TRAIL_TONES.hand[0], TRAIL_TONES.hand[1]);
  const COL_TAIL = toneLinear(palette, TRAIL_TONES.tail[0], TRAIL_TONES.tail[1]);
  const wantHand = COL_HAND.slice(), wantTail = COL_TAIL.slice();
  function setPalette(pal, instant = false) {
    const h = toneLinear(pal, TRAIL_TONES.hand[0], TRAIL_TONES.hand[1]), t = toneLinear(pal, TRAIL_TONES.tail[0], TRAIL_TONES.tail[1]);
    for (let i = 0; i < 3; i++) { wantHand[i] = h[i]; wantTail[i] = t[i]; if (instant) { COL_HAND[i] = h[i]; COL_TAIL[i] = t[i]; } }
  }

  function hideSessionRays(len) {
    len[0] = 0; len[1] = 0;
    if (!renderer || !renderer.xr) return len;
    for (let i = 0; i < 2; i++) {
      const c = renderer.xr.getController(i);
      if (!c) continue;
      const ch = c.children;
      for (let j = 0; j < ch.length; j++) {
        if (ch[j].isLine) { ch[j].visible = false; len[i] = ch[j].scale.z; }
      }
    }
    return len;
  }
  function showSessionRays() {
    if (!renderer || !renderer.xr) return;
    for (let i = 0; i < 2; i++) {
      const c = renderer.xr.getController(i);
      if (c) for (const ch of c.children) if (ch.isLine) ch.visible = true;
    }
  }

  // scratch for one strip at a time: its points (k = 0 is the head of the strip), widths and alphas
  const P = new Float32Array(NT * 3), Wd = new Float32Array(NT), Al = new Float32Array(NT);
  /** A camera-facing ribbon through the first n scratch points. */
  function writeStrip(vStart, n, cA, cB) {
    const eye = xr.head.position;
    _p.set(0, 1, 0);   // the last good side direction: a still hand (two points in one place) keeps it
    for (let k = 0; k < n; k++) {
      const k2 = k < n - 1 ? k + 1 : k, k1 = k < n - 1 ? k : k - 1;
      _a.set(P[k1 * 3], P[k1 * 3 + 1], P[k1 * 3 + 2]); _b.set(P[k2 * 3], P[k2 * 3 + 1], P[k2 * 3 + 2]);
      _d.subVectors(_b, _a);
      _e.set(P[k * 3], P[k * 3 + 1], P[k * 3 + 2]);
      _s.subVectors(eye, _e).cross(_d);
      const L = _s.length();
      if (L > 1e-7) { _s.multiplyScalar(1 / L); _p.copy(_s); } else _s.copy(_p);
      _s.multiplyScalar(Wd[k]);
      const v = vStart + k * 2;
      pos[v * 3] = _e.x + _s.x; pos[v * 3 + 1] = _e.y + _s.y; pos[v * 3 + 2] = _e.z + _s.z;
      pos[v * 3 + 3] = _e.x - _s.x; pos[v * 3 + 4] = _e.y - _s.y; pos[v * 3 + 5] = _e.z - _s.z;
      const u = n > 1 ? k / (n - 1) : 0;
      for (let w = 0; w < 2; w++) {
        const c = (v + w) * 4;
        col[c] = cA[0] + (cB[0] - cA[0]) * u; col[c + 1] = cA[1] + (cB[1] - cA[1]) * u; col[c + 2] = cA[2] + (cB[2] - cA[2]) * u;
        col[c + 3] = Al[k];
      }
    }
  }

  const rayLen = new Float32Array(2);
  function update(dt, s) {
    const step = Math.max(0, Math.min(0.1, Number(dt) || 0));
    clock += step;
    fadeNow += ((s.fade == null ? 1 : s.fade) - fadeNow) * (1 - Math.exp(-step / 0.4));
    U.uK.value = dimFactor(DIM_K.trails, s.dim) * fadeNow;
    const kc = easeK(step);
    easeTriple(COL_HAND, wantHand, kc); easeTriple(COL_TAIL, wantTail, kc);
    hideSessionRays(rayLen);
    // trails
    for (let h = 0; h < SIDES.length; h++) {
      const side = SIDES[h];
      const g = xr.hands && xr.hands[side];
      const H = hist[side];
      const tracked = !!(g && g.visible && (g.userData.tracked !== false));
      if (tracked && clock - H.last >= TRAIL.sampleS) {
        H.head = (H.head + 1) % NT;
        H.x[H.head] = g.position.x; H.y[H.head] = g.position.y; H.z[H.head] = g.position.z;
        H.t[H.head] = clock; H.sp[H.head] = Number(g.userData.speed) || 0;
        H.n = Math.min(NT, H.n + 1);
        H.last = clock;
      }
      for (let k = 0; k < NT; k++) {
        const i = (H.head - k + NT) % NT;
        P[k * 3] = H.x[i]; P[k * 3 + 1] = H.y[i]; P[k * 3 + 2] = H.z[i];
        Wd[k] = TRAIL.widthM + (TRAIL.tailM - TRAIL.widthM) * (k / (NT - 1));
        Al[k] = k < H.n ? trailAlpha(clock - H.t[i], H.sp[i]) : 0;
      }
      writeStrip(h * vertsTrail, NT, COL_HAND, COL_TAIL);
    }
    // beams: from each controller along its pointing line to where the ray rests
    for (let b = 0; b < 2; b++) {
      const c = renderer && renderer.xr ? renderer.xr.getController(b) : null;
      const live = !!(c && c.visible !== false && rayLen[b] > 0.04 && xr.presenting);
      const len = Math.min(BEAM.maxM, rayLen[b] || 0);
      if (c) _d.set(0, 0, -1).applyQuaternion(c.quaternion); else _d.set(0, 0, -1);
      const ox = c ? c.position.x : 0, oy = c ? c.position.y : 0, oz = c ? c.position.z : 0;
      for (let k = 0; k < BEAM_PTS; k++) {
        const u = k / (BEAM_PTS - 1);
        P[k * 3] = ox + _d.x * len * u; P[k * 3 + 1] = oy + _d.y * len * u; P[k * 3 + 2] = oz + _d.z * len * u;
        Wd[k] = BEAM.widthM + (BEAM.tipM - BEAM.widthM) * u;
        Al[k] = live ? BEAM.alpha * (k === 0 ? 0.55 : k === BEAM_PTS - 1 ? 0 : 0.8) : 0;
      }
      writeStrip(SIDES.length * vertsTrail + b * vertsBeam, BEAM_PTS, COL_HAND, COL_TAIL);
    }
    aPos.needsUpdate = true;
    aCol.needsUpdate = true;
  }

  function dispose() {
    showSessionRays();
    if (mesh.parent) mesh.parent.remove(mesh);
    geo.dispose(); mat.dispose();
  }

  return {
    mesh, update, setPalette, dispose, trianglesPerEye: idx.length / 3,
    colours: () => ({ hand: COL_HAND.slice(), tail: COL_TAIL.slice() }),
    stats: () => ({ left: hist.left.n, right: hist.right.n }),
  };
}

/**
 * createHaptics({ xr, dome }) -> { lastStickHand(hand), onPop(data), dispose(), stats() }
 * Listens to dome 'swap', 'page', 'beat' and 'stick' itself; pops are handed in by the air.
 */
export function createHaptics({ xr, dome }) {
  let stickHand = null;
  const sent = { pop: 0, nav: 0, beat: 0 };
  const buzz = (h) => {
    if (!h || !xr || typeof xr.haptic !== 'function') return 0;
    try { return xr.haptic(h.hand, h.intensity, h.ms) || 0; } catch (e) { return 0; }
  };
  const offs = [
    dome.on('stick', (e) => { if (e && (e.hand === 'left' || e.hand === 'right')) stickHand = e.hand; }),
    dome.on('swap', () => { if (buzz(hapticFor('swap', { hand: stickHand }, dome.depth)) >= 0) sent.nav++; }),
    dome.on('page', () => { if (buzz(hapticFor('page', { hand: stickHand }, dome.depth)) >= 0) sent.nav++; }),
    dome.on('beat', (d) => { const h = hapticFor('beat', d, dome.depth); if (h) { buzz(h); sent.beat++; } }),
  ];
  return {
    onPop(data) { const h = hapticFor('pop', data, dome.depth); if (h) { buzz(h); sent.pop++; } },
    dispose() { for (const o of offs) { try { o(); } catch (e) { /* ignore */ } } },
    stats: () => ({ ...sent, stickHand }),
  };
}
