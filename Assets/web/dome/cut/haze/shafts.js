/* ============================================================================
 * dome/cut/haze/shafts.js - a few soft beams of light from the video out
 * through the steam (lane HAZE, point 3). ONE instanced additive draw of
 * SHAFTS.n quads, each a ribbon that turns about its own axis to face the eye
 * (built in view space in the vertex shader), so a beam reads as a volume of
 * lit steam from every side and never as a flat card.
 *
 * Each beam leaves the picture just outside its rim as a point and fans
 * outward through the far steam, a little toward the player (god rays seen
 * from the side, never a beam pointed at the eye, whose fade would squeeze
 * into a hard cap), and fades out before its end, so it never crosses the
 * middle of the picture and never ends on a line. A beam the head comes to see
 * end-on fades with how short it looks (its axis against the line of sight).
 * The beams stand to the sides and overhead only (SHAFTS.angles): one that ran
 * down from the picture's lower rim would pour light over the strike zone,
 * where the cards arrive. Each sways slowly about its own angle (SHAFTS.sway,
 * SHAFTS.turn; halved at low motion) and the set breathes with the bar (light.js breath: fuller on the one); the build draws
 * them brighter and the drop opens them wide. Their colour is the steam's.
 * ==========================================================================*/

export const SHAFTS = Object.freeze({
  n: 5,
  angles: [0.25, 1.2, 1.95, 2.85, 3.55],   // round the picture from its right (0) through up (pi / 2): sides and overhead
  sway: 0.3,              // how far each sways about its angle, radians
  turn: 0.05,             // the sway's pace, radians a second
  rimK: 1.08,             // where a beam starts, as a share of the picture's half spans
  endK: [4.2, 2.6],       // where it ends, as a share of the half spans (across, up) ...
  endR: 3.4,              // ... at this distance from the eye
  w0: 0.05, w1: 0.95,     // half widths at the start (a point at the picture) and the end, metres
  amp: 0.32,              // the light a beam adds at its brightest, at rest
});

const f3 = (v) => Number(v).toFixed(4);

const VERT = /* glsl */`
attribute vec4 shaft;   // angle round the picture, length share, width share, seed
uniform float uTurn, uBreath, uWide;
uniform vec3 uHeart;
uniform vec2 uHeartHalf;
uniform float uHeartEl, uHeartR;
varying vec2 vUv;
varying float vSeed, vSide;
vec3 at(float az, float el, float r) { return vec3(sin(az) * cos(el), sin(el), -cos(az) * cos(el)) * r; }
void main() {
  vUv = uv;
  vSeed = shaft.w;
  float th = shaft.x + ${f3(SHAFTS.sway)} * sin(uTurn + shaft.w);
  vec2 c = vec2(cos(th), sin(th));
  vec3 o = at(uHeartHalf.x * ${f3(SHAFTS.rimK)} * c.x, uHeartEl + uHeartHalf.y * ${f3(SHAFTS.rimK)} * c.y, uHeartR - 0.15);
  vec3 e = at(uHeartHalf.x * ${f3(SHAFTS.endK[0])} * c.x * shaft.y, min(1.35, uHeartEl + uHeartHalf.y * ${f3(SHAFTS.endK[1])} * c.y * shaft.y), ${f3(SHAFTS.endR)});
  vec3 ov = (modelViewMatrix * vec4(o, 1.0)).xyz;
  vec3 ev = (modelViewMatrix * vec4(e, 1.0)).xyz;
  vec3 axis = ev - ov;
  vec3 mid = mix(ov, ev, uv.y);
  vec3 cr = cross(normalize(axis), normalize(mid));
  vSide = smoothstep(0.25, 0.6, length(cr));
  vec3 side = normalize(cr);
  float w = mix(${f3(SHAFTS.w0)}, ${f3(SHAFTS.w1)}, uv.y) * shaft.z * (0.85 + 0.15 * uBreath) * (1.0 + 0.35 * uWide);
  vec3 p = mid + side * (uv.x * 2.0 - 1.0) * w;
  gl_Position = projectionMatrix * vec4(p, 1.0);
}`;

const FRAG = /* glsl */`
uniform float uAmp, uTime;
uniform vec3 uCol, uColPale;
varying vec2 vUv;
varying float vSeed, vSide;
void main() {
  float x = vUv.x * 2.0 - 1.0;
  float y = vUv.y;
  float across = (1.0 - x * x) * (1.0 - x * x) * exp(-x * x * 1.5);   // exactly 0 at the ribbon's edges: no line
  float along = smoothstep(0.0, 0.3, y) * (1.0 - smoothstep(0.45, 0.9, y));
  // a few slow streaks down the beam, so it reads as light through moving steam
  float streak = 0.72 + 0.28 * sin(x * 7.0 + vSeed * 5.0 + uTime * 0.21) * sin(y * 5.0 - uTime * 0.13 + vSeed);
  float a = across * along * streak * uAmp * vSide;
  if (a < 0.001) discard;
  gl_FragColor = vec4(mix(uCol, uColPale, 0.45) * a, 0.0);
  #include <colorspace_fragment>
}`;

/**
 * createShafts({ THREE, parent, tone }) -> { mesh, uniforms, frame(dt, s), counts(), dispose() }.
 * frame's s: { time, motion, light (light.js L), heart (bus heart), on (0..1) }.
 */
export function createShafts({ THREE, parent, tone = null }) {
  const col = (o, hex) => (o && o.isColor ? o : new THREE.Color(hex));
  const U = {
    uTurn: { value: 0 }, uBreath: { value: 1 }, uWide: { value: 0 }, uAmp: { value: 0 }, uTime: { value: 0 },
    uHeart: { value: new THREE.Vector3() }, uHeartHalf: { value: new THREE.Vector2(0.3, 0.52) }, uHeartEl: { value: 0.314 }, uHeartR: { value: 5 },
    uCol: { value: col(tone && tone.steam, '#ff5fa8') }, uColPale: { value: col(tone && tone.steamPale, '#ffc4de') },
  };
  const quad = new THREE.PlaneGeometry(1, 1, 1, 4);
  quad.translate(0.5, 0.5, 0);
  const geo = new THREE.InstancedBufferGeometry().copy(quad);
  quad.dispose();
  const data = new Float32Array(SHAFTS.n * 4);
  for (let i = 0; i < SHAFTS.n; i++) {
    // uneven round the picture (an even star reads as a logo), each its own length and width
    const th = SHAFTS.angles[i % SHAFTS.angles.length];
    data.set([th, 0.8 + 0.25 * ((i * 0.618) % 1), 0.75 + 0.4 * ((i * 0.382 + 0.2) % 1), i * 1.91 + 0.3], i * 4);
  }
  geo.setAttribute('shaft', new THREE.InstancedBufferAttribute(data, 4));
  geo.instanceCount = SHAFTS.n;
  const mat = new THREE.ShaderMaterial({
    uniforms: U, vertexShader: VERT, fragmentShader: FRAG, transparent: true, depthWrite: false, depthTest: true,
    side: THREE.DoubleSide, blending: THREE.CustomBlending, blendSrc: THREE.OneFactor, blendDst: THREE.OneFactor,
  });
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = 'cut-haze-shafts';
  mesh.frustumCulled = false;
  mesh.renderOrder = 6;
  mesh.visible = false;
  parent.add(mesh);
  let turn = 0;

  return {
    mesh, uniforms: U,
    frame(dt, s) {
      const step = Math.max(0, Math.min(0.1, dt || 0));
      const L = s.light;
      turn = (turn + step * SHAFTS.turn * s.motion) % 4096;
      U.uTurn.value = turn;
      U.uTime.value = s.time % 4096;
      U.uBreath.value = L.breath;
      U.uWide.value = L.bloom * L.k;
      const k = L.k * L.gain;
      U.uAmp.value = SHAFTS.amp * (s.on == null ? 1 : s.on) * (0.6 + 0.4 * L.breath * k) * (1 + k * (1.6 * L.bloom + 0.9 * L.gather + 0.3 * L.bright - 0.35 * L.dark)) * (0.7 + 0.3 * L.gain);
      const h = s.heart;
      U.uHeart.value.set(s.heartP.x, s.heartP.y, s.heartP.z);
      U.uHeartHalf.value.set(h.halfAz, h.halfEl);
      U.uHeartEl.value = h.el;
      U.uHeartR.value = h.r;
      mesh.visible = U.uAmp.value > 0.002;
    },
    counts() { return { shafts: mesh.visible ? SHAFTS.n : 0, calls: mesh.visible ? 1 : 0, triangles: mesh.visible ? SHAFTS.n * 8 : 0 }; },
    dispose() { parent.remove(mesh); geo.dispose(); mat.dispose(); },
  };
}
