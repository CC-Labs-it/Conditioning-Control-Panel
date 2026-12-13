/* ============================================================================
 * dome/cut/show/tongues.js - tongues of flame as geometry, in ONE draw (pass
 * 27, lane CHAIN). Used by the dome's floor rim while a Rush runs
 * (show/rushFire.js) and by the board's flames (hud/boardFlames.js).
 *
 * The owner: "meaby adding flames and lightnings all around ... make this
 * visually appealing"; and twice before he was shown fire that was too faint
 * to see ("a dim pink band"). So a tongue here is a SHAPE, not a glow: a
 * slender strip of a few triangles that tapers to a long point and bends in
 * an S that travels up it, hot and pale at its root (where the neighbours
 * melt into one band of fire), coloured through its body, dark at the edge of
 * its upper half. Drawn premultiplied: its body covers what is behind it and
 * its heart adds light, so it reads over a bright picture as well as over a
 * dark floor. (The first try, a fat cone with a dark edge all the way down,
 * read as a row of crystal spikes in the still: hence slender, bent, and no
 * edge at the root.)
 *
 * THE PERFORMANCE LAW. One mesh, one draw call, no texture, no render target.
 * Every tongue's height, bend and taper are worked out in the vertex shader
 * from a clock and the tongue's own seed, so the CPU writes nothing in a
 * frame but a handful of uniforms; the fragment shader is a few lines with no
 * noise. The triangles cover only the tongues themselves (no see-through band
 * round the room). Hidden, it costs no draw (it is shown once before play so
 * its program compiles then).
 *
 * Comfort: nothing flashes. A tongue's height wanders under 1 Hz and its bend
 * runs under half a hertz; the whole fire comes and goes through uK, which
 * the caller eases (0.3 s or more). With the clock held (low motion) the fire
 * stands still.
 *
 *   createTongues({ THREE, count, segs, name, renderOrder }) ->
 *     { mesh, U, put(i, root, right, up, seed), done(), show(on), dispose() }
 *   put: tongue i stands at root, its half width the vector right (metres), its full height the vector up.
 *   U: uK (height share 0..1), uA (strength 0..1), uTime, uCore, uBody, uTip, uInk (colours, linear),
 *      uGap (x, z: a level unit direction; cosIn, cosOut: tongues inside the cone round it are held to uLow of their
 *      height, eased between the two cosines; cosIn 3 and cosOut 2 switch the gap off), uLow, uFill (the share of
 *      the tongues that stands tall: 1.2 all, less as a fire thins).
 * ==========================================================================*/

const VERT = /* glsl */`
attribute vec3 aRight;
attribute vec3 aUp;
attribute vec2 aUV;
attribute float aSeed;
uniform float uK;
uniform float uTime;
uniform float uLow;
uniform float uFill;
uniform vec4 uGap;
varying vec2 vUV;
varying float vH;
float hash(float n) { return fract(sin(n) * 43758.5453); }
float noise(float x) { float i = floor(x), f = fract(x); f = f * f * (3.0 - 2.0 * f); return mix(hash(i), hash(i + 1.0), f); }
void main() {
  // held low inside the gap's cone (the video's side of the room): never across the picture
  vec2 dir = position.xz / max(1e-4, length(position.xz));
  float g = mix(1.0, uLow, smoothstep(uGap.w, uGap.z, dot(dir, uGap.xy)));
  // each tongue's own slow height (under 1 Hz), two neighbours never alike
  float hN = 0.5 + 0.5 * noise(aSeed * 37.0 + uTime * 0.85);
  // thinning: the tongues whose own number is over uFill sink to embers (all stand at uFill over 1)
  float keep = mix(0.25, 1.0, 1.0 - smoothstep(uFill - 0.12, uFill + 0.12, hash(aSeed * 91.7 + 3.1)));
  float h = uK * g * hN * keep;
  float v = aUV.y;
  // the outline: full at the root, a low belly, then a long thin point
  float w = pow(max(0.0, 1.0 - v), 1.45) * (1.0 + 0.55 * sin(3.14159 * min(1.0, v * 1.7)));
  // the bend: the tip leans (0.27 Hz) and an S travels up the tongue (0.4 Hz), as far as the tongue is tall
  float ph = aSeed * 40.0;
  float bend = 0.2 * pow(v, 1.3) * sin(uTime * 1.7 + ph + v * 2.2) + 0.085 * v * sin(uTime * 2.5 - v * 7.0 + ph * 2.3);
  float tall = length(aUp) * h / max(1e-5, length(aRight));
  vec3 p = position + aUp * (h * v) + aRight * (aUV.x * w * (0.6 + 0.4 * min(1.0, h)) + bend * tall);
  vUV = aUV;
  vH = h;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(p, 1.0);
}`;
const FRAG = /* glsl */`
uniform float uA;
uniform vec3 uCore;
uniform vec3 uBody;
uniform vec3 uTip;
uniform vec3 uInk;
varying vec2 vUV;
varying float vH;
void main() {
  if (vH < 0.004) discard;
  float x = abs(vUV.x), v = vUV.y;
  float heat = 1.0 - v;
  float body = 1.0 - smoothstep(0.74, 1.0, x);                                   // the tongue's outline, a soft edge
  float core = (1.0 - smoothstep(0.0, 0.62, x)) * smoothstep(0.5, 1.0, heat);    // the hot heart, low and in the middle
  float rim = smoothstep(0.55, 0.95, x) * smoothstep(0.08, 0.4, v);              // a dark edge, only above the root
  vec3 col = mix(uTip, uBody, smoothstep(0.05, 0.6, heat));
  col = mix(col, uCore, core);
  col = mix(col, uInk, rim * 0.78);
  float a = body * (1.0 - 0.7 * smoothstep(0.62, 1.0, v)) * uA;
  if (a < 0.004) discard;
  gl_FragColor = vec4(col, 1.0);
  #include <colorspace_fragment>
  // premultiplied: the body covers what is behind it, the heart adds light of its own (and covers less, so the
  // roots melt into one band)
  gl_FragColor = vec4(gl_FragColor.rgb * a * (1.0 + 0.45 * core), a * mix(0.92, 0.6, core));
}`;

export const TONGUE_ORDER = 6;

export function createTongues({ THREE, count = 64, segs = 6, name = 'cut-tongues', renderOrder = TONGUE_ORDER, depthTest = true } = {}) {
  const per = (segs + 1) * 3;   // a row: left edge, middle, right edge
  const P = new Float32Array(count * per * 3), R = new Float32Array(count * per * 3), Up = new Float32Array(count * per * 3);
  const UV = new Float32Array(count * per * 2), S = new Float32Array(count * per);
  const index = [];
  for (let t = 0; t < count; t++) {
    for (let i = 0; i <= segs; i++) {
      const v = t * per + i * 3;
      const y = i / segs;
      UV[v * 2] = -1; UV[v * 2 + 1] = y; UV[v * 2 + 2] = 0; UV[v * 2 + 3] = y; UV[v * 2 + 4] = 1; UV[v * 2 + 5] = y;
      if (i < segs) index.push(v, v + 1, v + 3, v + 1, v + 4, v + 3, v + 1, v + 2, v + 4, v + 2, v + 5, v + 4);
    }
  }
  const geo = new THREE.BufferGeometry();
  const aP = new THREE.BufferAttribute(P, 3), aR = new THREE.BufferAttribute(R, 3), aU = new THREE.BufferAttribute(Up, 3), aS = new THREE.BufferAttribute(S, 1);
  geo.setAttribute('position', aP); geo.setAttribute('aRight', aR); geo.setAttribute('aUp', aU);
  geo.setAttribute('aUV', new THREE.BufferAttribute(UV, 2)); geo.setAttribute('aSeed', aS);
  geo.setIndex(index);
  const U = {
    uK: { value: 0 }, uA: { value: 1 }, uTime: { value: 0 }, uLow: { value: 1 }, uFill: { value: 1.2 }, uGap: { value: new THREE.Vector4(0, -1, 3, 2) },
    uCore: { value: new THREE.Color(1, 0.95, 0.8) }, uBody: { value: new THREE.Color(1, 0.2, 0.5) },
    uTip: { value: new THREE.Color(0.7, 0.1, 0.6) }, uInk: { value: new THREE.Color(0.03, 0.005, 0.05) },
  };
  const mat = new THREE.ShaderMaterial({
    uniforms: U, vertexShader: VERT, fragmentShader: FRAG, transparent: true, depthWrite: false, depthTest,
    blending: THREE.CustomBlending, blendSrc: THREE.OneFactor, blendDst: THREE.OneMinusSrcAlphaFactor, side: THREE.DoubleSide,
  });
  mat.toneMapped = false;
  const mesh = new THREE.Mesh(geo, mat);
  mesh.name = name;
  mesh.frustumCulled = false;
  mesh.renderOrder = renderOrder;
  // shown until drawn once (uK is 0 then: every triangle is a point, nothing is seen), so the program compiles before
  // play; after that it is in the scene only while its fire is up
  let drawn = false, want = false;
  mesh.onAfterRender = () => { drawn = true; };

  return {
    mesh, U, count, segs, per,
    /** Tongue i: root, half width vector, full height vector (each { x, y, z }), and its seed 0..1. */
    put(i, root, right, up, seed) {
      for (let k = 0; k < per; k++) {
        const o = (i * per + k) * 3;
        P[o] = root.x; P[o + 1] = root.y; P[o + 2] = root.z;
        R[o] = right.x; R[o + 1] = right.y; R[o + 2] = right.z;
        Up[o] = up.x; Up[o + 1] = up.y; Up[o + 2] = up.z;
        S[i * per + k] = seed;
      }
    },
    done() { aP.needsUpdate = true; aR.needsUpdate = true; aU.needsUpdate = true; aS.needsUpdate = true; },
    /** In the scene while on (or until it has been drawn once, for the warm-up). */
    show(on) { want = !!on; mesh.visible = want || !drawn; return mesh.visible; },
    get drawn() { return drawn; },
    stats: () => ({ tongues: count, triangles: count * segs * 4, visible: mesh.visible, k: Math.round(U.uK.value * 1000) / 1000 }),
    dispose() { if (mesh.parent) mesh.parent.remove(mesh); geo.dispose(); mat.dispose(); },
  };
}

/** A hash 0..1 of a whole number (a tongue's seed, the same on every run). */
export function tongueSeed(i, salt = 0) {
  let h = (Math.imul((i | 0) + 1, 0x9e3779b1) ^ Math.imul((salt | 0) + 101, 0x85ebca6b)) >>> 0;
  h = Math.imul(h ^ (h >>> 15), 0x2c1b3c6d) >>> 0;
  h = (h ^ (h >>> 12)) >>> 0;
  return h / 4294967296;
}
