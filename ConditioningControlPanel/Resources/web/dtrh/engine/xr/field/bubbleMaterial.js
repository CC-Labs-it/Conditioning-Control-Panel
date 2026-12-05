/* ============================================================================
 * engine/xr/field/bubbleMaterial.js - one bubble, one quad, one draw call.
 *
 * The flat page builds a bubble from a stack of DOM parts: the wrap, the body
 * with its sprite or living canvas and its label, the tint drop-shadow, the
 * fuse ring, the channel ring, the ::before halos, the shield ring and the
 * discovery spotlight. In the headset all of it is drawn by this one shader
 * on one quad that faces the rig origin, so a bubble costs one draw call
 * however many of those parts it wears. Every shape keeps the CSS proportions
 * (looks.js LOOK_GEOM); lengths in the shader are in units of the bubble's
 * size (the wrap's width), with uPx = one CSS px in those units.
 *
 * All bubble materials share one program (the same source), the label atlas
 * and the field-wide filter (detonation dim, the held field) through shared
 * uniform objects, so a change to either costs one write for the whole field.
 * ==========================================================================*/

export const BUBBLE_VERT = /* glsl */`
varying vec2 vUv;
void main() {
  vUv = uv;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;

export const BUBBLE_FRAG = /* glsl */`
uniform sampler2D uMap;
uniform sampler2D uAtlas;
uniform float uHasMap, uFace, uGrad, uSpan, uPx, uOpacity;
uniform vec2 uBody;
uniform vec3 uTint;
uniform float uSat, uBright, uHue;
uniform float uGlowA, uGlowW;
uniform vec3 uGlow2; uniform float uGlow2A, uGlow2W;
uniform float uFuse, uFuseA; uniform vec3 uFuseCol;
uniform float uChan; uniform vec3 uChanCol;
uniform vec3 uHalo; uniform float uHaloA, uHaloR; uniform vec4 uHaloStops;
uniform vec3 uRingCol; uniform float uRingA;
uniform vec3 uSpotCol; uniform float uSpotA, uSpotScale;
uniform vec4 uLabel; uniform vec3 uLabelCol; uniform float uLabelA, uLabelSize;
uniform vec2 uField;
uniform float uHover;
varying vec2 vUv;

const float TAU = 6.28318530718;
const vec3 LUM = vec3(0.2126, 0.7152, 0.0722);

// premultiplied accumulator, straight colour in
vec4 overP(vec4 acc, vec3 c, float a) { return vec4(c * a + acc.rgb * (1.0 - a), a + acc.a * (1.0 - a)); }
vec4 overPM(vec4 acc, vec4 s) { return vec4(s.rgb + acc.rgb * (1.0 - s.a), s.a + acc.a * (1.0 - s.a)); }
float ringBand(float r, float r0, float r1, float aa) { return smoothstep(r0 - aa, r0, r) * (1.0 - smoothstep(r1, r1 + aa, r)); }
float arc(vec2 p, float frac) {
  float a = atan(p.x, p.y);
  a = a < 0.0 ? a + TAU : a;
  return 1.0 - smoothstep(frac * TAU - 0.02, frac * TAU, a);
}
vec3 filt(vec3 c, float sat, float bright, float hue) {
  if (hue != 0.0) {
    float cs = cos(hue), sn = sin(hue);
    mat3 m = mat3(
      0.213 + cs * 0.787 - sn * 0.213, 0.213 - cs * 0.213 + sn * 0.143, 0.213 - cs * 0.213 - sn * 0.787,
      0.715 - cs * 0.715 - sn * 0.715, 0.715 + cs * 0.285 + sn * 0.140, 0.715 - cs * 0.715 + sn * 0.715,
      0.072 - cs * 0.072 + sn * 0.928, 0.072 - cs * 0.072 - sn * 0.283, 0.072 + cs * 0.928 + sn * 0.072);
    c = max(m * c, 0.0);
  }
  float l = dot(c, LUM);
  return max(mix(vec3(l), c, sat), 0.0) * bright;
}

void main() {
  vec2 p = (vUv - 0.5) * uSpan;          // size units, +y up
  float r = length(p);
  vec2 q = p / uBody;                    // the body's own space (it squashes, breathes and shrinks)
  float rq = length(q);
  float aa = uPx * 1.2;
  float rb = 0.44;                       // .cf-bubble-body inset 6 %: the body disc
  vec4 acc = vec4(0.0);

  // behind the body: the variant or channel halo (::before), radial band
  if (uHaloA > 0.001) {
    float u = r / max(0.001, uHaloR);
    float a = smoothstep(uHaloStops.x, uHaloStops.y, u) * (1.0 - smoothstep(uHaloStops.y, uHaloStops.z, u))
            + uHaloStops.w * smoothstep(uHaloStops.y, uHaloStops.z, u) * (1.0 - smoothstep(uHaloStops.z, 1.0, u));
    acc = overP(acc, uHalo, clamp(a * uHaloA, 0.0, 1.0));
  }
  // the state glow (box-shadow: outward from the body's edge)
  float hov = 1.0 + 0.15 * uHover;
  if (uGlow2A > 0.001 && rq > rb) {
    acc = overP(acc, uGlow2, clamp(uGlow2A * hov * exp(-3.0 * (rq - rb) / max(0.001, uGlow2W)), 0.0, 1.0));
  }
  // the tint drop-shadow, round the rim
  if (uGlowA > 0.001) {
    float d = (rq - rb) / max(0.001, uGlowW);
    acc = overP(acc, uTint, clamp(uGlowA * 0.55 * hov * exp(-2.5 * d * d), 0.0, 1.0));
  }

  // the body: its picture (living canvas or sprite) or the gradient, then the label; the body's filters apply to both
  vec4 body = vec4(0.0);
  if (uHasMap > 0.5) {
    vec2 fuv = q / uFace + 0.5;
    if (fuv.x >= 0.0 && fuv.x <= 1.0 && fuv.y >= 0.0 && fuv.y <= 1.0) {
      vec4 tx = texture2D(uMap, fuv);
      body = overP(body, tx.rgb, tx.a);
    }
  } else if (uGrad > 0.5 && rq <= rb + aa) {
    // radial-gradient(circle at 32% 30%, rgba(255,255,255,.75), tint 58%, rgba(0,0,0,.35)), clipped round
    vec2 c0 = vec2(-0.18, 0.20) * (2.0 * rb);
    float g = length(q - c0) / (0.976 * 2.0 * rb);
    vec4 col = g < 0.58 ? mix(vec4(1.0, 1.0, 1.0, 0.75), vec4(uTint, 1.0), g / 0.58)
                        : mix(vec4(uTint, 1.0), vec4(0.0, 0.0, 0.0, 0.35), clamp((g - 0.58) / 0.42, 0.0, 1.0));
    body = overP(body, col.rgb, col.a * (1.0 - smoothstep(rb - aa, rb, rq)));
  }
  if (uLabelA > 0.001) {
    vec2 luv = q / max(0.001, uLabelSize) + 0.5;
    if (luv.x >= 0.0 && luv.x <= 1.0 && luv.y >= 0.0 && luv.y <= 1.0) {
      vec4 g = texture2D(uAtlas, uLabel.xy + luv * uLabel.zw);
      body = overP(body, g.rgb * uLabelCol, g.a * uLabelA);
    }
  }
  if (body.a > 0.0001) {
    vec3 sc = filt(body.rgb / body.a, uSat, uBright, uHue);
    acc = overPM(acc, vec4(sc * body.a, body.a));
  }

  // over the body: the shield ring, the fuse ring, the channel ring, the spotlight
  float rbS = rb * max(uBody.x, uBody.y);
  if (uRingA > 0.001) acc = overP(acc, uRingCol, uRingA * ringBand(r, rbS, rbS + 3.0 * uPx, aa));
  if (uFuse >= 0.0 && uFuseA > 0.001) {
    float m = ringBand(r, 0.54 - 7.0 * uPx, 0.54, aa) * arc(p, uFuse);
    acc = overP(acc, uFuseCol, uFuseA * m);
  }
  if (uChan >= 0.0) {
    float m = ringBand(r, 0.59 - 6.0 * uPx, 0.59, aa) * arc(p, uChan);
    acc = overP(acc, uChanCol, 0.9 * m);
  }
  if (uSpotA > 0.001) {
    float sr = 0.70 * uSpotScale;
    float m = ringBand(r, sr - 3.0 * uPx, sr, aa);
    float z = (r - sr) / (18.0 * uPx);
    float halo = exp(-z * z) * 0.45;
    acc = overP(acc, uSpotCol, uSpotA * clamp(m * 0.95 + halo, 0.0, 1.0));
  }

  // the layer's own filters (the held field, the detonation dim) and the wrap's opacity
  float a = acc.a * uOpacity;
  if (a < 0.002) discard;
  vec3 col = filt(acc.rgb / max(acc.a, 0.0001), uField.x, uField.y, 0.0);
  gl_FragColor = vec4(col, a);
  #include <colorspace_fragment>
}`;

/**
 * The uniforms every bubble material shares: the label atlas texture and the field-wide filter.
 * Hand the same object to every makeBubbleMaterial() call.
 */
export function makeSharedUniforms(THREE) {
  return {
    uAtlas: { value: null },
    uField: { value: new THREE.Vector2(1, 1) },
  };
}

/** One bubble's material (pooled with its mesh; the program is shared by source). */
export function makeBubbleMaterial(THREE, shared) {
  const col = () => new THREE.Color(1, 1, 1);
  const uniforms = {
    uMap: { value: null }, uHasMap: { value: 0 }, uFace: { value: 0.88 }, uGrad: { value: 0 },
    uSpan: { value: 1.6 }, uPx: { value: 0.01 }, uOpacity: { value: 1 },
    uBody: { value: new THREE.Vector2(1, 1) }, uTint: { value: col() },
    uSat: { value: 1 }, uBright: { value: 1 }, uHue: { value: 0 },
    uGlowA: { value: 0 }, uGlowW: { value: 0.1 },
    uGlow2: { value: col() }, uGlow2A: { value: 0 }, uGlow2W: { value: 0.1 },
    uFuse: { value: -1 }, uFuseA: { value: 0 }, uFuseCol: { value: col() },
    uChan: { value: -1 }, uChanCol: { value: col() },
    uHalo: { value: col() }, uHaloA: { value: 0 }, uHaloR: { value: 0.62 }, uHaloStops: { value: new THREE.Vector4(0.6, 0.76, 1, 0) },
    uRingCol: { value: col() }, uRingA: { value: 0 },
    uSpotCol: { value: col() }, uSpotA: { value: 0 }, uSpotScale: { value: 1 },
    uLabel: { value: new THREE.Vector4(0, 0, 0, 0) }, uLabelCol: { value: col() }, uLabelA: { value: 0 }, uLabelSize: { value: 0.2 },
    uHover: { value: 0 },
    uAtlas: shared.uAtlas,
    uField: shared.uField,
  };
  const mat = new THREE.ShaderMaterial({
    uniforms,
    vertexShader: BUBBLE_VERT,
    fragmentShader: BUBBLE_FRAG,
    transparent: true,
    depthTest: false,
    depthWrite: false,
  });
  mat.toneMapped = false;
  return mat;
}
