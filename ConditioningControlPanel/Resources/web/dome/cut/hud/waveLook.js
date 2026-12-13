/* ============================================================================
 * dome/cut/hud/waveLook.js - the waveform under the video, drawn (lane WAVE,
 * round 4): one shader quad for the band and one instanced draw for its
 * particles. The numbers it draws are hud/wave.js's; hud/index.js hands them
 * in every frame.
 *
 *   THE BAND   a neon line of light, mirrored about its middle like a sound
 *              wave, whose body swells where the bass swells (read ahead from
 *              the level, so the swell flows in from both ends), with the mids
 *              and highs rippling its top. The ripples are anchored on song
 *              time, so they too flow inward to the now line.
 *   THE KICKS  tall bright peaks that travel inward from both ends and meet on
 *              the now line exactly on the kick; a kick a target ripens on
 *              (a bubble, a card, a word) is the tallest, with a white tip.
 *   NOW        a thin upright line of light in the middle. A kick arriving
 *              blooms there (rising a hair before it, falling after), a shot
 *              on the beat lights a small gold diamond above it, and every
 *              shot that hit leaves a dot for half a second where it fell
 *              against the beat (early to the left, late to the right).
 *   COLOUR     three neon hues from the preset's palette (middle, body, ends)
 *              that walk to the next section's over about a second and drift
 *              slowly along the band; a drop blooms the whole band over 0.35 s.
 *   PARTICLES  motes that lift off the travelling peaks, off the crest where
 *              the highs are, and in a soft burst on each kick and each drop,
 *              drifting up toward the video and back into the room, fading.
 *
 * Zen, not a disco: nothing flashes (every brightness change eases over a
 * tenth of a second or more and the band is a small part of the view), and at
 * motion low the ripples, the bloom and the particles are about half. It
 * blends as premultiplied light over a faint dark underlay, so it reads over
 * the bright floor and the fog without a box round it. It tests depth, so a
 * card flying in front covers it as a real object would.
 *
 * THREE is handed in. Nothing allocates per frame.
 * ==========================================================================*/

import { WAVE, WAVE_LOOKS, WAVE_DEFAULT, peakX, peakH } from './wave.js';

const DEG = Math.PI / 180;
export const PARTICLES = Object.freeze({
  pool: 96,
  lifeS: Object.freeze([1.3, 2.2]),
  rise: Object.freeze([2.2, 4.4]),       // degrees a second, upward
  spreadX: 1.6,                          // degrees a second, sideways at most
  back: Object.freeze([0.15, 0.45]),     // metres a second, back toward the video
  size: Object.freeze([0.2, 0.46]),      // degrees across
  peakRate: 4,                           // motes a second off each tall travelling peak
  crestRate: Object.freeze([1.5, 9]),    // motes a second off the crest, quiet .. all highs
  kickBurst: Object.freeze([5, 12]),     // motes on a kick's arrival, weak .. strong
  dropBurst: 26,
});
/** The quad's size about the band's middle, degrees: the band's ends and the glow above the tallest peak. */
export const QUAD = Object.freeze({ halfW: WAVE.halfW + 1.2, halfH: WAVE.halfH * 2.4 + 1.1 });

const VERT = /* glsl */`
varying vec2 vUv;
void main() {
  vUv = uv;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;

const FRAG = /* glsl */`
#define S ${WAVE.samples}
#define K ${WAVE.kicks}
#define M ${WAVE.marks}
uniform vec2 uSize;
uniform vec4 uL;                 // halfW, halfH, windowS, low (0..1)
uniform vec4 uP;                 // a kick's peak (base, slope) and a target's (base, slope), in halfH
uniform float uAlpha, uGlow, uBloom, uHit, uSongT, uMorph, uPerfect;
uniform float uHold, uWarm;      // pass 20 (lane ROOM): the Stillness's held line, the multiplier's warmth
uniform vec4 uLights;            // the hold's four lights, 1 lit .. 0 out
uniform vec2 uFlour;             // a phrase's flourish: where along the band (0 middle .. 1 ends), how strong
uniform vec4 uCurve[S];          // level, bass, mid, high across the window
uniform vec4 uKick[K];           // seconds ahead, strength, target, 0
uniform vec4 uMark[M];           // x degrees, life 1..0, gold, 0
uniform vec3 uCm, uCb, uCe, uGold;
varying vec2 vUv;

vec4 curve(float a) {
  float f = a * float(S - 1);
  int i = int(clamp(floor(f), 0.0, float(S - 2)));
  return mix(uCurve[i], uCurve[i + 1], f - float(i));
}
float inside(float d, float soft) { return 1.0 - smoothstep(-soft, soft, d); }
float light(vec2 p, float x, float on) { float r = length(p - vec2(x, 0.0)); return on * (inside(r - 0.2, 0.05) * 0.9 + 0.35 * exp(-max(r - 0.2, 0.0) / 0.4)); }

void main() {
  vec2 p = (vUv - 0.5) * uSize;
  float HW = uL.x, HH = uL.y, WIN = uL.z, LOW = uL.w;
  float ax = abs(p.x);
  float a = clamp(ax / HW, 0.0, 1.0);
  float ends = 1.0 - smoothstep(0.74, 1.0, a);
  vec4 cv = curve(a);
  float tau = uSongT + a * WIN;                       // the song time this point shows

  // the body: the bass (and the level) ahead, a soft lens toward the ends, the drop's bloom
  float body = HH * (0.06 + 0.3 * cv.y + 0.08 * cv.x) * (0.5 + 0.5 * ends) * (1.0 + 0.2 * uBloom);
  float rip = HH * (1.0 - 0.5 * LOW) * (0.1 * cv.z * sin(tau * 8.5) + 0.055 * cv.w * sin(tau * 16.0 + 1.3));
  float env = max(0.04, body + rip);
  // pass 20: the multiplier warms and thickens the band; a Stillness holds it to a thin line that still twitches
  env *= 1.0 + 0.35 * uWarm;
  env = mix(env, HH * 0.05 + 0.3 * abs(rip) + 0.06 * HH * uHit, uHold);

  // the kicks: peaks travelling inward on both sides, meeting on the now line exactly on their time
  // (a target's: far taller, a pillar of light under it and a small diamond on its tip, brightening as it nears)
  float pk = 0.0, tip = 0.0, pillar = 0.0, crown = 0.0;
  float yy = p.y >= 0.0 ? p.y : -p.y / ${WAVE.reflect.toFixed(3)};   // the lower half is the band's reflection, shorter
  for (int k = 0; k < K; k++) {
    vec4 q = uKick[k];
    if (q.x > 50.0) break;
    if (q.x < 0.0) continue;
    float xk = q.x / WIN * HW;
    float tg = step(0.5, q.z);
    float w = 0.3 + 0.3 * q.x / WIN;
    float dx = ax - xk;
    float g = exp(-(dx * dx) / (w * w));
    float full = HH * mix(uP.x + uP.y * q.y, uP.z + uP.w * q.y, tg) * (0.35 + 0.65 * ends);
    float h = full * g;
    if (h > pk) { pk = h; tip = mix(0.3 * q.y, 1.0, tg) * g; }
    float near = 1.0 - q.x / WIN;
    pillar += tg * exp(-abs(dx) / 0.09) * (1.0 - smoothstep(full - 0.1, full + 0.35, yy)) * (0.35 + 0.65 * near);
    float dd = abs(dx) + abs(p.y - full - 0.38);
    crown += tg * (inside(dd - 0.2, 0.05) + 0.35 * exp(-max(dd - 0.2, 0.0) / 0.3)) * (0.4 + 0.6 * near);
  }
  pk *= 1.0 - 0.85 * uHold; pillar *= 1.0 - uHold; crown *= 1.0 - uHold;
  float top = max(env, pk);
  float d = yy - top;
  float side = p.y >= 0.0 ? 1.0 : 0.5;

  // the neon hues: middle, body, ends, drifting slowly along the band with the song
  float m = clamp(a + 0.12 * sin(uMorph + tau * 0.35), 0.0, 1.0);
  vec3 c = mix(uCm, uCb, smoothstep(0.0, 0.4, m));
  c = mix(c, uCe, smoothstep(0.45, 1.0, m));
  c = mix(c, uGold, 0.35 * uWarm);
  vec3 hotc = mix(c, vec3(1.0), 0.45 * tip + 0.25 * uBloom);

  vec3 L = vec3(0.0);
  float inkA = 0.0;
  // the underlay: a faint dark breath under the band so it reads over the bright floor
  inkA = 0.34 * exp(-max(d, 0.0) / 1.1) * ends;
  // fill, the tube of light on the edge, the glow outside it
  L += c * 0.32 * inside(d, 0.07) * (0.55 + 0.45 * cv.x) * side;
  L += hotc * 0.95 * exp(-abs(d) / (0.06 + 0.03 * tip + 0.03 * uWarm)) * side;
  L += mix(c, vec3(1.0), 0.4) * uFlour.y * exp(-abs(a - uFlour.x) / 0.05) * exp(-max(d, 0.0) / 0.3) * side;
  L += c * uGlow * (0.3 + 0.25 * uBloom) * exp(-max(d, 0.0) / (0.5 + 0.45 * uBloom)) * side;
  // the band's string, a hair along its middle
  L += c * 0.18 * exp(-abs(p.y) / 0.04);
  // the target's pillar and crown
  L += mix(hotc, vec3(1.0), 0.35) * 0.5 * min(pillar, 1.0) * side;
  L += mix(uGold, vec3(1.0), 0.35) * min(crown, 1.2);
  L *= ends;

  // pass 20: the hold's four lights on the line, the rightmost going out first, one a beat
  vec3 lc = mix(uCm, vec3(1.0), 0.6);
  L += lc * light(p, -3.6, uLights.x) + lc * light(p, -1.2, uLights.y) + lc * light(p, 1.2, uLights.z) + lc * light(p, 3.6, uLights.w);
  // the now line, a kick's bloom on it, a gold diamond for a shot on the beat
  float hb = uHit * (1.0 - 0.5 * LOW);
  float nl = exp(-ax / 0.07) * (1.0 - smoothstep(HH * 1.7, HH * 2.1, yy));
  L += mix(uCm, vec3(1.0), 0.4) * nl * (0.4 + 0.6 * hb);
  L += mix(uCm, vec3(1.0), 0.3) * hb * 0.75 * exp(-length(p * vec2(1.0, 1.5)) / (0.45 + 1.1 * hb));
  float dd = ax + abs(p.y - HH * 2.3);
  L += uGold * uPerfect * (inside(dd - 0.4, 0.05) * 0.95 + 0.4 * exp(-max(dd - 0.4, 0.0) / 0.45));
  // the shot marks: a dot where each hit fell against the beat
  for (int j = 0; j < M; j++) {
    vec4 s = uMark[j];
    if (s.y <= 0.0) continue;
    float r = length(p - vec2(s.x, 0.0));
    vec3 mc = s.z > 0.5 ? uGold : mix(uCm, vec3(1.0), 0.5);
    L += mc * s.y * (inside(r - 0.22, 0.05) * 0.9 + 0.3 * exp(-max(r - 0.22, 0.0) / 0.35));
  }

  L = min(L, vec3(1.25));
  float lum = max(L.r, max(L.g, L.b));
  float aOut = clamp(inkA + lum * 0.6, 0.0, 1.0) * uAlpha;
  if (aOut < 0.003 && lum < 0.003) discard;
  // premultiplied: the light adds, and what is behind is dimmed by the underlay (and a little under the light)
  gl_FragColor = vec4(L * uAlpha, aOut);
  #include <colorspace_fragment>
}`;

const PVERT = /* glsl */`
attribute vec3 iPos;
attribute vec4 iData;            // size (m), alpha, hue (0 middle .. 1 ends), gold
varying vec2 vUv;
varying vec4 vD;
void main() {
  vUv = uv; vD = iData;
  vec3 pos = iPos + vec3(position.xy * iData.x, 0.0);
  gl_Position = projectionMatrix * modelViewMatrix * vec4(pos, 1.0);
}`;
const PFRAG = /* glsl */`
uniform vec3 uCm, uCb, uCe, uGold;
uniform float uAlpha;
varying vec2 vUv;
varying vec4 vD;
void main() {
  float r = length(vUv - 0.5) * 2.0;
  float k = exp(-r * r * 3.2) * (1.0 - smoothstep(0.8, 1.0, r)) * vD.y * uAlpha;
  if (k < 0.004) discard;
  vec3 c = mix(mix(uCm, uCb, smoothstep(0.0, 0.5, vD.z)), uCe, smoothstep(0.5, 1.0, vD.z));
  c = mix(c, uGold, vD.w);
  c = mix(c, vec3(1.0), 0.3 * exp(-r * r * 9.0));
  gl_FragColor = vec4(c * k, k);
  #include <colorspace_fragment>
}`;

/** A small seeded random (an LCG), so a test can replay the particles. */
export function makeRandom(seed = 7) {
  let s = (seed >>> 0) || 1;
  return () => { s = (Math.imul(s, 1664525) + 1013904223) >>> 0; return s / 4294967296; };
}

/**
 * createWaveLook({ THREE, parent, dist, renderOrder, random }) -> { group, band, motes, frame(dt, v), setColours(cm,
 * cb, ce), setChoice(c), burst(n, gold), stats(), dispose() }. v (read, never kept): { show 0..1, songT (eye time),
 * kicks (Float32Array, kicksAhead's), kickN, curves (Float32Array, curvesAhead's), hit, bloom, perfect, marks
 * (Float32Array of WAVE.marks * 4), low 0..1, morph }. Colours are [r, g, b] 0..1 in sRGB (wave.js neon()).
 */
export function createWaveLook({ THREE, parent, dist = 2.2, renderOrder = 60, random = makeRandom(11) }) {
  const mpd = dist * Math.tan(DEG);
  const group = new THREE.Group();
  group.name = 'cut-wave';
  parent.add(group);
  const col = (r, g, b) => new THREE.Color().setRGB(r, g, b, THREE.SRGBColorSpace);

  // ---- the band (one draw)
  const U = {
    uSize: { value: new THREE.Vector2(QUAD.halfW * 2, QUAD.halfH * 2) },
    uL: { value: new THREE.Vector4(WAVE.halfW, WAVE.halfH, WAVE.windowS, 0) },
    uP: { value: new THREE.Vector4(WAVE.peak.kick[0], WAVE.peak.kick[1], WAVE.peak.target[0], WAVE.peak.target[1]) },
    uAlpha: { value: 0 }, uGlow: { value: 1 }, uBloom: { value: 0 }, uHit: { value: 0 }, uSongT: { value: 0 }, uMorph: { value: 0 }, uPerfect: { value: 0 },
    uCurve: { value: Array.from({ length: WAVE.samples }, () => new THREE.Vector4()) },
    uKick: { value: Array.from({ length: WAVE.kicks }, () => new THREE.Vector4(99, 0, 0, 0)) },
    uMark: { value: Array.from({ length: WAVE.marks }, () => new THREE.Vector4()) },
    uCm: { value: col(1, 0.85, 0.95) }, uCb: { value: col(1, 0.3, 0.7) }, uCe: { value: col(0.6, 0.4, 1) },
    uGold: { value: col(1, 0.82, 0.48) },
    uHold: { value: 0 }, uWarm: { value: 0 }, uLights: { value: new THREE.Vector4() }, uFlour: { value: new THREE.Vector2() },   // pass 20 (lane ROOM)
  };
  const bandGeo = new THREE.PlaneGeometry(QUAD.halfW * 2 * mpd, QUAD.halfH * 2 * mpd);
  const bandMat = new THREE.ShaderMaterial({ uniforms: U, vertexShader: VERT, fragmentShader: FRAG, transparent: true, depthWrite: false, depthTest: true, premultipliedAlpha: true });
  bandMat.blending = THREE.CustomBlending;
  bandMat.blendSrc = THREE.OneFactor; bandMat.blendDst = THREE.OneMinusSrcAlphaFactor;
  bandMat.blendSrcAlpha = THREE.OneFactor; bandMat.blendDstAlpha = THREE.OneMinusSrcAlphaFactor;
  bandMat.toneMapped = false;
  const band = new THREE.Mesh(bandGeo, bandMat);
  band.name = 'cut-wave-band';
  band.renderOrder = renderOrder;
  band.frustumCulled = false;
  group.add(band);

  // ---- the particles (one instanced draw)
  const P = PARTICLES.pool;
  const pGeo = new THREE.InstancedBufferGeometry();
  const quad = new THREE.PlaneGeometry(1, 1);
  pGeo.index = quad.index;
  pGeo.setAttribute('position', quad.getAttribute('position'));
  pGeo.setAttribute('uv', quad.getAttribute('uv'));
  const iPos = new Float32Array(P * 3), iData = new Float32Array(P * 4);
  const aPos = new THREE.InstancedBufferAttribute(iPos, 3); aPos.setUsage(THREE.DynamicDrawUsage);
  const aData = new THREE.InstancedBufferAttribute(iData, 4); aData.setUsage(THREE.DynamicDrawUsage);
  pGeo.setAttribute('iPos', aPos);
  pGeo.setAttribute('iData', aData);
  pGeo.instanceCount = P;
  const PU = { uCm: U.uCm, uCb: U.uCb, uCe: U.uCe, uGold: U.uGold, uAlpha: { value: 0 } };
  const pMat = new THREE.ShaderMaterial({ uniforms: PU, vertexShader: PVERT, fragmentShader: PFRAG, transparent: true, depthWrite: false, depthTest: true, premultipliedAlpha: true });
  pMat.blending = THREE.CustomBlending;
  pMat.blendSrc = THREE.OneFactor; pMat.blendDst = THREE.OneMinusSrcAlphaFactor;
  pMat.blendSrcAlpha = THREE.OneFactor; pMat.blendDstAlpha = THREE.OneMinusSrcAlphaFactor;
  pMat.toneMapped = false;
  const motes = new THREE.Mesh(pGeo, pMat);
  motes.name = 'cut-wave-motes';
  motes.renderOrder = renderOrder + 1;
  motes.frustumCulled = false;
  group.add(motes);

  // particle state, in degrees on the band's plane (x, y) and metres off it (z)
  const px = new Float32Array(P), py = new Float32Array(P), pz = new Float32Array(P);
  const vx = new Float32Array(P), vy = new Float32Array(P), vz = new Float32Array(P);
  const age = new Float32Array(P), life = new Float32Array(P), size = new Float32Array(P), hue = new Float32Array(P), gold = new Float32Array(P);
  const st = { choice: WAVE_DEFAULT, next: 0, live: 0, born: 0, low: 0, acc: 0 };
  const rr = (a, b) => a + (b - a) * random();

  function spawn(x, y, goldK, upK = 1) {
    if (WAVE_LOOKS[st.choice].particles <= 0) return false;
    // the cap: soft keeps half the pool, low motion half again
    const cap = Math.max(4, Math.floor(P * WAVE_LOOKS[st.choice].particles * (1 - 0.5 * st.low)));
    if (st.live >= cap) return false;
    let i = -1;
    for (let k = 0; k < P; k++) { const j = (st.next + k) % P; if (age[j] >= life[j]) { i = j; break; } }
    if (i < 0) return false;
    st.next = (i + 1) % P;
    const slow = 1 - 0.5 * st.low;
    px[i] = x; py[i] = y; pz[i] = 0.01;
    vx[i] = rr(-1, 1) * PARTICLES.spreadX * slow;
    vy[i] = rr(PARTICLES.rise[0], PARTICLES.rise[1]) * upK * slow;
    vz[i] = -rr(PARTICLES.back[0], PARTICLES.back[1]) * slow;
    age[i] = 0; life[i] = rr(PARTICLES.lifeS[0], PARTICLES.lifeS[1]);
    size[i] = rr(PARTICLES.size[0], PARTICLES.size[1]);
    hue[i] = Math.min(1, Math.abs(x) / WAVE.halfW); gold[i] = goldK;
    st.live++; st.born++;
    return true;
  }
  function burst(n, goldK = 0, spreadDeg = 1.2, y0 = 0.3) {
    for (let k = 0; k < n; k++) spawn(rr(-spreadDeg, spreadDeg), y0 + rr(0, 0.6), goldK, 1.15);
  }

  function setColours(cm, cb, ce) {
    U.uCm.value.setRGB(cm[0], cm[1], cm[2], THREE.SRGBColorSpace);
    U.uCb.value.setRGB(cb[0], cb[1], cb[2], THREE.SRGBColorSpace);
    U.uCe.value.setRGB(ce[0], ce[1], ce[2], THREE.SRGBColorSpace);
  }
  function setGold(c) { U.uGold.value.setRGB(c[0], c[1], c[2], THREE.SRGBColorSpace); }
  function setChoice(c) { st.choice = WAVE_LOOKS[c] ? c : WAVE_DEFAULT; }

  function frame(dt, v) {
    const look = WAVE_LOOKS[st.choice];
    const alpha = (v.show || 0) * look.alpha;
    st.low = v.low || 0;
    const on = alpha > 0.003;
    group.visible = on;
    if (!on) return;
    U.uAlpha.value = alpha; U.uGlow.value = look.glow;
    U.uL.value.w = st.low;
    U.uBloom.value = v.bloom || 0; U.uHit.value = v.hit || 0; U.uPerfect.value = v.perfect || 0;
    U.uSongT.value = v.songT || 0; U.uMorph.value = v.morph || 0;
    U.uHold.value = v.hold || 0; U.uWarm.value = v.warm || 0; U.uFlour.value.set(v.flourPos || 0, v.flourAmp || 0);   // pass 20
    if (v.lights) U.uLights.value.set(v.lights[0], v.lights[1], v.lights[2], v.lights[3]); else U.uLights.value.set(0, 0, 0, 0);
    const C = U.uCurve.value, Kk = U.uKick.value, Mk = U.uMark.value;
    for (let i = 0; i < WAVE.samples; i++) C[i].set(v.curves[i * 4], v.curves[i * 4 + 1], v.curves[i * 4 + 2], v.curves[i * 4 + 3]);
    for (let i = 0; i < WAVE.kicks; i++) Kk[i].set(v.kicks[i * 4], v.kicks[i * 4 + 1], v.kicks[i * 4 + 2], v.kicks[i * 4 + 3]);
    for (let i = 0; i < WAVE.marks; i++) Mk[i].set(v.marks[i * 4], v.marks[i * 4 + 1], v.marks[i * 4 + 2], 0);

    // emitters: the tall travelling peaks shed motes from their tips, the crest sheds with the highs
    if (dt > 0 && dt < 0.25) {
      for (let k = 0; k < v.kickN; k++) {
        const ahead = v.kicks[k * 4], s = v.kicks[k * 4 + 1], tg = v.kicks[k * 4 + 2];
        if (ahead < 0.15 || !(tg > 0.5 || s > 0.75)) continue;
        if (random() < PARTICLES.peakRate * dt) {
          const x = peakX(ahead) * (random() < 0.5 ? -1 : 1);
          spawn(x, peakH(s, tg > 0.5) * 0.9, tg > 0.5 ? 0.35 : 0);
        }
      }
      const hi = v.curves[3], lvl = v.curves[0];
      const rate = PARTICLES.crestRate[0] + (PARTICLES.crestRate[1] - PARTICLES.crestRate[0]) * hi * (0.5 + 0.5 * lvl);
      st.acc += rate * dt;
      while (st.acc >= 1) {
        st.acc -= 1;
        const x = rr(-0.8, 0.8) * WAVE.halfW;
        const j = Math.min(WAVE.samples - 1, Math.round(Math.abs(x) / WAVE.halfW * (WAVE.samples - 1)));
        spawn(x, WAVE.halfH * (0.08 + 0.4 * v.curves[j * 4 + 1]), 0);
      }
    }

    // the particles move, age and fade (in over a tenth of a second, out over the last two fifths)
    let live = 0;
    for (let i = 0; i < P; i++) {
      if (age[i] >= life[i]) { iData[i * 4 + 1] = 0; continue; }
      age[i] += dt > 0 ? Math.min(dt, 0.1) : 0;
      if (age[i] >= life[i]) { iData[i * 4 + 1] = 0; continue; }
      live++;
      const h = dt > 0 ? Math.min(dt, 0.1) : 0;
      px[i] += vx[i] * h; py[i] += vy[i] * h; pz[i] += vz[i] * h;
      vx[i] *= 1 - 0.6 * h;
      const u = age[i] / life[i];
      const fade = Math.min(1, age[i] / 0.12) * (u > 0.6 ? 1 - (u - 0.6) / 0.4 : 1);
      iPos[i * 3] = px[i] * mpd; iPos[i * 3 + 1] = py[i] * mpd; iPos[i * 3 + 2] = pz[i];
      iData[i * 4] = size[i] * mpd * (1 + 0.4 * u); iData[i * 4 + 1] = 0.85 * fade; iData[i * 4 + 2] = hue[i]; iData[i * 4 + 3] = gold[i];
    }
    st.live = live;
    aPos.needsUpdate = true; aData.needsUpdate = true;
    PU.uAlpha.value = alpha;
  }

  return {
    group, band, motes, frame, setColours, setGold, setChoice, burst, spawn,
    get choice() { return st.choice; },
    stats() { return { choice: st.choice, visible: group.visible, draws: group.visible ? 2 : 0, live: st.live, born: st.born, pool: P, triangles: 2 + 2 * P }; },
    dispose() { parent.remove(group); bandGeo.dispose(); bandMat.dispose(); pGeo.dispose(); quad.dispose(); pMat.dispose(); },
  };
}
