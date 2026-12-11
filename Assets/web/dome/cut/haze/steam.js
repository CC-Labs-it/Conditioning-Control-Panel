/* ============================================================================
 * dome/cut/haze/steam.js - the field of steam puffs and the light in it (lane
 * HAZE, points 1, 2 and 5). ONE instanced draw: every puff is a camera-facing
 * quad placed and lit in the vertex shader, so the CPU uploads nothing per
 * frame but a few uniforms (the field's homes are written once).
 *
 * The cloud on each puff is the dome's own Steam shading (dome/shell/fog.js,
 * itself CCP's SteamDraw): big slow banks bending a finer layer, thin at the
 * rim, pinker and paler where the cloud gathers. The cheap step (`steam: thin`)
 * reads one noise layer instead of two.
 *
 * COST (point 5). One draw, two triangles a puff (at most FIELD.n = 600, 1,200
 * triangles), no depth write, no texture of its own (the picture's tint is the
 * heart's video texture at its smallest copies). A puff the clear window or
 * the eye fade leaves with nothing to show is collapsed in the vertex shader,
 * so it costs no fill. The layers over any pixel are capped by the layout
 * (field.js CAP: the middle of the view at most 2 faint ones, anywhere 12).
 * Premultiplied blending (one, one minus alpha), so the unsorted order of
 * soft, like-coloured puffs never shows.
 * ==========================================================================*/

import { FIELD, CORE, NEAR_CORE, amountOf } from './field.js';
import { PULSE, SECTOR, ROOM_GLOW, ROOM_SWELL_ALPHA, ROOM_PINK } from './light.js';

const f3 = (v) => Number(v).toFixed(4);
export const PARTS = 11;          // 3 blades and up to 8 cards the steam parts round

const VERT = /* glsl */`
attribute vec4 home;    // az, el, r, seed
attribute vec4 bob;     // three bob speeds (rad/s), size (m)
attribute float rank;
uniform float uTime, uMotion, uCount, uAlpha, uSize;
uniform vec3 uHeart, uHeartDir;
uniform vec2 uHeartHalf;
uniform float uHeartEl;
uniform vec3 uPulseR, uPulseA;
uniform float uK, uBright, uDark, uGather, uBloom, uSector, uSectorAz, uWarm, uHeat, uTint, uHasVid;
uniform float uPink, uSwell, uGlow;
uniform vec3 uColCool, uColBody, uColHot;
uniform vec4 uPart[${PARTS}];
uniform sampler2D uVid;
varying vec2 vSheet;
varying float vSeed, vAlpha, vLight;
varying vec3 vCol;
const float PI = 3.14159265;
vec3 toLinear(vec3 c) { return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(0.04045, c)); }
float sstep(float a, float b, float x) { float t = clamp((x - a) / (b - a), 0.0, 1.0); return t * t * (3.0 - 2.0 * t); }
float ellQ(float az, float el, float A, float E, float H, float P) { vec2 q = abs(vec2(az / A, (el - E) / H)); return pow(pow(q.x, P) + pow(q.y, P), 1.0 / P); }
// field.js guardAt, line for line
float guardAt(float az, float el, float r, float rho) {
  float q = ellQ(az, el, ${f3(CORE.az)}, ${f3(CORE.el)}, ${f3(CORE.elHalf)}, ${f3(CORE.p)}) - rho / ${f3(Math.min(CORE.az, CORE.elHalf))};
  float g = sstep(1.0, ${f3(1 + CORE.feather)}, q);
  if (r > ${f3(CORE.veilR[0])} && r < ${f3(CORE.veilR[1])}) g = max(g, ${f3(CORE.veil)} * sstep(0.3, 0.7, q));
  if (r < ${f3(NEAR_CORE.r)}) {
    float qn = ellQ(az, el, ${f3(NEAR_CORE.az)}, ${f3(NEAR_CORE.el)}, ${f3(NEAR_CORE.elHalf)}, ${f3(NEAR_CORE.p)}) - rho / ${f3(Math.min(NEAR_CORE.az, NEAR_CORE.elHalf))};
    g *= sstep(1.0, ${f3(1 + NEAR_CORE.feather)}, qn);
  }
  return g;
}
void main() {
  vSeed = home.w;
  float t = uTime;
  float az = home.x + ${f3(FIELD.bobAz)} * uMotion * sin(t * bob.x + home.w);
  az = mod(az + PI, 2.0 * PI) - PI;
  float el = home.y + ${f3(FIELD.bobEl)} * uMotion * sin(t * bob.y + home.w * 1.7);
  float r = home.z + ${f3(FIELD.bobR)} * uMotion * sin(t * bob.z + home.w * 2.3);
  float size = bob.w * uSize * (1.0 + ${f3(FIELD.breath)} * sin(t * 0.11 + home.w * 3.1));
  float rho = atan(size * 0.5, max(0.05, r));
  float w = clamp((uCount - rank) / 0.06, 0.0, 1.0);
  float a = uAlpha * ${f3(FIELD.alpha)} * guardAt(az, el, r, rho) * w * w * (3.0 - 2.0 * w) * (1.0 + ${f3(ROOM_SWELL_ALPHA)} * uSwell * uK);
  if (a < 0.003) { gl_Position = vec4(0.0, 0.0, 2.0, 1.0); vSheet = vec2(0.0); vAlpha = 0.0; vLight = 0.0; vCol = vec3(0.0); return; }
  vec3 dir = vec3(sin(az) * cos(el), sin(el), -cos(az) * cos(el));
  vec3 p = dir * r;
  // the steam parts round the hands and the flying cards
  for (int i = 0; i < ${PARTS}; i++) {
    vec4 q = uPart[i];
    if (q.w <= 0.0) continue;
    vec3 dv = p - q.xyz;
    float d2 = dot(dv, dv);
    p += dv * inversesqrt(d2 + 1e-4) * q.w * 0.85 * exp(-d2 / (q.w * q.w));
  }
  // the light (light.js lightAt, line for line)
  float dV = length(p - uHeart);
  float near = exp(-(dV / 2.2) * (dV / 2.2));
  vec3 x = (vec3(dV) - uPulseR) / ${f3(PULSE.width)};
  float pulse = dot(uPulseA, exp(-x * x));
  float sx = (az - uSectorAz) / ${f3(SECTOR.width)};
  float base = 1.0 + uK * (0.45 * uBright - 0.3 * uDark);
  float gather = 1.0 + uK * uGather * (0.9 * near - 0.5 * (1.0 - near));
  vLight = (base * gather + pulse * 0.9 * uK + uK * (0.85 * uBloom + 0.5 * uSector * exp(-sx * sx) + ${f3(ROOM_GLOW)} * uGlow)) * (1.0 + 0.3 * uK * uSwell);
  // the colour: the section's heat, warmer with the bass, the picture's own colours on the nearest puffs
  float heat = clamp(uHeat + 0.3 * uWarm * uK, 0.0, 1.0);
  vec3 col = heat < 0.5 ? mix(mix(uColBody, uColCool, 0.5), uColBody, heat * 2.0) : mix(uColBody, uColHot, (heat - 0.5) * 0.9);
  if (uHasVid > 0.5 && uTint > 0.0) {
    float ang = acos(clamp(dot(normalize(p), uHeartDir), -1.0, 1.0));
    vec2 puv = vec2(0.5 + 0.42 * clamp(az / (uHeartHalf.x * 2.6), -1.0, 1.0), 0.5 + 0.42 * clamp((el - uHeartEl) / (uHeartHalf.y * 2.2), -1.0, 1.0));
    vec3 pic = toLinear(textureLod(uVid, puv, 5.5).rgb);
    // the picture's light falls on the nearest steam, kept pink: its brightness and a share of its hue
    float lum = dot(pic, vec3(0.3, 0.55, 0.15));
    col = mix(col, mix(col * (0.65 + 1.1 * lum), pic * 1.3, 0.15), uTint * exp(-(ang / 0.5) * (ang / 0.5)));
  }
  // round 9 (lane HOUSE): a pink cue leans the steam to the pink pair
  col = mix(col, vec3(${f3(ROOM_PINK[0])}, ${f3(ROOM_PINK[1])}, ${f3(ROOM_PINK[2])}), clamp(uPink, 0.0, 1.0));
  vCol = col;
  vec4 eye = modelViewMatrix * vec4(p, 1.0);
  vAlpha = a * sstep(${f3(FIELD.eyeIn)}, ${f3(FIELD.eyeFull)}, length(eye.xyz));
  vSheet = uv * 2.0 - 1.0;
  eye.xy += position.xy * size;
  gl_Position = projectionMatrix * eye;
}`;

const FRAG = /* glsl */`
uniform float uTime, uCheap, uGlint, uGlintSeed;
uniform vec3 uColPale;
varying vec2 vSheet;
varying float vSeed, vAlpha, vLight;
varying vec3 vCol;
float hash(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
float vnoise(vec2 p) {
  vec2 i = floor(p), f = fract(p);
  vec2 u = f * f * (3.0 - 2.0 * f);
  return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), u.x), mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), u.x), u.y);
}
void main() {
  float r2 = dot(vSheet, vSheet);
  if (r2 > 1.0 || vAlpha < 0.002) discard;
  float t = uTime;
  float ang = vSeed * 2.4 + t * 0.012 * (fract(vSeed) > 0.5 ? 1.0 : -1.0);
  vec2 q = mat2(cos(ang), -sin(ang), sin(ang), cos(ang)) * vSheet * 1.7 + vec2(vSeed * 3.1, vSeed * 1.3);
  float bank = vnoise(q * 0.9 + vec2(t * 0.036, -t * 0.022));
  float cloud;
  if (uCheap > 0.5) cloud = bank;
  else {
    float bend = (bank - 0.5) * 1.4;
    float mid = vnoise(vec2(q.x * 0.788 - q.y * 0.616 + bend, q.y * 0.788 + q.x * 0.616 - bend * 0.6) * 2.1 + vec2(-t * 0.11, t * 0.06));
    cloud = 0.62 * bank + 0.38 * mid;
  }
  // the cloud's body is the noise less the distance from the middle, so every puff has its own torn outline and
  // its own thin places, and neighbours run into each other as one steam instead of reading as round discs
  float body = cloud * 0.95 - r2 * 0.9 + 0.12;
  float dens = smoothstep(0.0, 0.85, body);
  dens *= sqrt(dens) * (1.0 - smoothstep(0.55, 1.0, r2));
  float a = vAlpha * dens;
  if (a < 0.002) discard;
  // steam is pale where it is thick: the body colour at the torn edges, the pale cores inside, a touch lighter on top
  vec3 col = mix(vCol, uColPale, clamp(0.18 + body * 0.45 + vSheet.y * 0.08, 0.0, 0.55)) * vLight;
  // the hats' glints: a few small sparks inside the cloud, a new set lit by every hat
  if (uGlint > 0.01) {
    vec2 g = q * 4.0;
    vec2 cell = floor(g);
    vec2 f = fract(g) - 0.5;
    float h = hash(cell + vec2(uGlintSeed * 1.37, vSeed));
    float spark = step(0.94, h) * exp(-dot(f, f) * 46.0);
    col += uColPale * spark * uGlint * 2.4 * dens;
  }
  // steam is lit: it gives a little more light than it hides (premultiplied, so this is a glow, never a cut-out)
  gl_FragColor = vec4(min(col, vec3(2.0)) * a * 1.35, a * 0.85);
  #include <colorspace_fragment>
}`;

/**
 * createSteam({ THREE, parent, homes, tone, colors }) -> { mesh, uniforms, setAmount(v), frame(dt, s), counts(), dispose() }.
 * homes: field.js puffHomes(); tone: the shell's tone objects (steam, steamPale, accent), shared by reference so a
 * preset's ease reaches the steam; colors: { cool, hot } THREE.Colors the lane keeps on the preset's palette (soft
 * and hot roles), the section's heat moving the body toward them. frame's s: { time, motion, light (light.js L), heart (bus), video (bus), parts }.
 */
export function createSteam({ THREE, parent, homes, tone = null, colors = null }) {
  const n = homes.length;
  const col = (o, hex) => (o && o.isColor ? o : new THREE.Color(hex));
  const U = {
    uTime: { value: 0 }, uMotion: { value: 1 }, uCount: { value: 0 }, uAlpha: { value: 1 }, uSize: { value: 1 }, uCheap: { value: 0 },
    uHeart: { value: new THREE.Vector3(0, 1.545, -4.755) }, uHeartDir: { value: new THREE.Vector3(0, 0.309, -0.951) },
    uHeartHalf: { value: new THREE.Vector2(0.3, 0.52) }, uHeartEl: { value: 0.314 },
    uPulseR: { value: new THREE.Vector3(99, 99, 99) }, uPulseA: { value: new THREE.Vector3() },
    uK: { value: 1 }, uBright: { value: 0 }, uDark: { value: 0 }, uGather: { value: 0 }, uBloom: { value: 0 },
    uSector: { value: 0 }, uSectorAz: { value: 0 }, uWarm: { value: 0 }, uHeat: { value: 0.4 }, uTint: { value: 0.5 }, uHasVid: { value: 0 },
    uGlint: { value: 0 }, uGlintSeed: { value: 0 }, uPink: { value: 0 }, uSwell: { value: 0 }, uGlow: { value: 0 },
    uColBody: { value: col(tone && tone.steam, '#ff5fa8') }, uColCool: { value: col(colors && colors.cool, '#e8c9ff') },
    uColHot: { value: col(colors && colors.hot, '#ff1493') },
    uColPale: { value: col(tone && tone.steamPale, '#ffc4de') },
    uPart: { value: Array.from({ length: PARTS }, () => new THREE.Vector4(0, 0, 0, 0)) },
    uVid: { value: null },
  };
  const quad = new THREE.PlaneGeometry(1, 1);
  const geo = new THREE.InstancedBufferGeometry().copy(quad);
  quad.dispose();
  const home = new Float32Array(n * 4), bob = new Float32Array(n * 4), rank = new Float32Array(n);
  homes.forEach((p, i) => {
    home.set([p.az, p.el, p.r, p.seed], i * 4);
    bob.set([p.w0, p.w1, p.w2, p.size], i * 4);
    rank[i] = p.rank;
  });
  geo.setAttribute('home', new THREE.InstancedBufferAttribute(home, 4));
  geo.setAttribute('bob', new THREE.InstancedBufferAttribute(bob, 4));
  geo.setAttribute('rank', new THREE.InstancedBufferAttribute(rank, 1));
  geo.instanceCount = 0;
  const mat = new THREE.ShaderMaterial({
    uniforms: U, vertexShader: VERT, fragmentShader: FRAG, transparent: true, depthWrite: false, depthTest: true,
    blending: THREE.CustomBlending, blendSrc: THREE.OneFactor, blendDst: THREE.OneMinusSrcAlphaFactor,
  });
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'cut-haze-steam';
  mesh.frustumCulled = false;   // placed in the shader
  mesh.renderOrder = 5;         // after the dome's mist (3) and dust (4); before the cards' see-through parts
  mesh.visible = false;
  parent.add(mesh);

  let amount = amountOf(null), countEased = 0;

  return {
    mesh, uniforms: U,
    setAmount(v) { amount = amountOf(v); },
    /** s: { time, motion, light, heart, heartP, heartDir, video, parts: Float32Array(PARTS * 4) } */
    frame(dt, s) {
      const step = Math.max(0, Math.min(0.1, dt || 0));
      // the amount creeps in and out (the dome's steam: in about 2.4 s), never switching on in one frame
      countEased += (amount.count - countEased) * (1 - Math.exp(-step / 1.6));
      U.uCount.value = countEased * 1.06;
      U.uAlpha.value = amount.alpha;
      U.uSize.value = amount.size;
      U.uCheap.value = amount.cheap;
      U.uTime.value = s.time % 4096;
      U.uMotion.value = s.motion;
      const drawn = Math.min(n, Math.ceil(n * Math.min(1, Math.max(countEased, amount.count) * 1.06 + 0.01)));
      geo.instanceCount = drawn;
      mesh.visible = drawn > 0;
      const L = s.light;
      U.uK.value = L.k * L.gain;
      U.uBright.value = L.bright; U.uDark.value = L.dark; U.uGather.value = L.gather; U.uBloom.value = L.bloom;
      U.uSector.value = L.sector; U.uSectorAz.value = L.sectorAz; U.uWarm.value = L.warm; U.uHeat.value = L.heat;
      U.uGlint.value = L.glint * L.k * L.gain; U.uGlintSeed.value = L.glintSeed;
      U.uPink.value = L.pink || 0; U.uSwell.value = L.swell || 0; U.uGlow.value = L.glow || 0;   // round 9 (lane HOUSE)
      for (let i = 0; i < 3; i++) {
        const a = L.pulseAge[i];
        const live = a < PULSE.life && L.pulseAmp[i] > 0;
        U.uPulseR.value.setComponent(i, live ? a * PULSE.speed : 99);
        U.uPulseA.value.setComponent(i, live ? L.pulseAmp[i] * (1 - a / PULSE.life) : 0);
      }
      const h = s.heart;
      U.uHeart.value.set(s.heartP.x, s.heartP.y, s.heartP.z);
      U.uHeartDir.value.set(s.heartP.x / h.r, s.heartP.y / h.r, s.heartP.z / h.r);
      U.uHeartHalf.value.set(h.halfAz, h.halfEl);
      U.uHeartEl.value = h.el;
      U.uVid.value = s.video.tex;
      U.uHasVid.value = s.video.has && s.video.tex ? 1 : 0;
      const P = s.parts, V = U.uPart.value;
      for (let i = 0; i < PARTS; i++) V[i].set(P[i * 4], P[i * 4 + 1], P[i * 4 + 2], P[i * 4 + 3]);
    },
    counts() {
      const d = mesh.visible ? geo.instanceCount : 0;
      return { puffs: d, max: n, calls: d ? 1 : 0, triangles: 2 * d, eased: Math.round(countEased * 1000) / 1000 };
    },
    dispose() { parent.remove(mesh); geo.dispose(); mat.dispose(); },
  };
}
