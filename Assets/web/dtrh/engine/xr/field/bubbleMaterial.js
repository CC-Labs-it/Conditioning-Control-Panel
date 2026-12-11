/* ============================================================================
 * engine/xr/field/bubbleMaterial.js - one bubble, one sphere, one draw call.
 *
 * The flat page builds a bubble from a stack of DOM parts: the wrap, the body
 * with its sprite or living canvas and its label, the tint drop-shadow, the
 * fuse ring, the channel ring, the ::before halos, the shield ring and the
 * discovery spotlight. Wave 2 drew all of it on one flat quad, which in
 * stereo read as a sticker. Wave 6 draws it on one shared low-poly SPHERE
 * (HULL: 16 x 12 segments, a hull just big enough for the widest halo) whose
 * fragment shader traces the eye's own ray, so each eye sees true volume:
 *
 *  - mode 0, a soap bubble: a thin film on an analytic sphere (pixel-round,
 *    whatever the hull's facets), its fresnel rim, one soft highlight from a
 *    lamp up and to the left (the app's depth law: one lamp top-left), and a
 *    slow iridescent drift tinted by the variant's colours; the bubble's face
 *    (living canvas, sprite or the CSS gradient) and its label sit INSIDE it
 *    on a smaller billboard through the centre, so film and highlight slide
 *    over the picture as the head moves;
 *  - mode 1, a sprite thing (the darter rabbit, hearts, gold droplets,
 *    materials, the bouncing logos): three layers traced in the same pass, a
 *    soft shadow-glow a few centimetres behind, the sprite, and a highlight a
 *    little in front, the plane turned a few degrees toward the viewer and
 *    wobbling slowly, so it is seen slightly from the side as the head moves.
 *
 * The fuse ring, the hold ring, the halos, the glows, the shield ring and the
 * spotlight stay camera-facing rings round the sphere at its centre, with the
 * CSS proportions (looks.js LOOK_GEOM). Lengths in the shader are in units of
 * the bubble's size (the wrap's width); uUnit is metres per unit and uPx one
 * CSS px in units. No second pass, no extra target: the face, the film and the
 * rings are all one draw.
 *
 * All bubble materials share one program (the same source), the label atlas,
 * the field-wide filter (detonation dim, the held field), the clock, the rig's
 * origin and up through shared uniform objects, so each costs one write a
 * frame for the whole field.
 * ==========================================================================*/

/** The hull: a shared unit sphere, scaled per bubble to HULL.radius size units. */
export const HULL = Object.freeze({
  widthSegments: 16,
  heightSegments: 12,
  contentR: 0.82,      // the widest thing drawn (halo tails fade out by here), size units
  // the facets' inner radius is cos(pi/16) * cos(pi/24) of the vertex radius; grow so the content disc always fits
  radius: 0.82 / (Math.cos(Math.PI / 16) * Math.cos(Math.PI / 24)) * 1.01,
  filmR: 0.47,         // the soap film's radius (the body disc is 0.44: the picture sits inside it)
  faceIn: 0.92,        // the face billboard's scale inside the film
});

export const BUBBLE_VERT = /* glsl */`
varying vec3 vWorld;
varying vec3 vCentre;
void main() {
  vec4 wp = modelMatrix * vec4(position, 1.0);
  vWorld = wp.xyz;
  vCentre = modelMatrix[3].xyz;
  gl_Position = projectionMatrix * viewMatrix * wp;
}`;

export const BUBBLE_FRAG = /* glsl */`
uniform sampler2D uMap;
uniform sampler2D uAtlas;
uniform float uHasMap, uFace, uGrad, uPx, uOpacity;
uniform vec2 uBody, uFaceAR;
uniform vec3 uTint, uFilmCol;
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
uniform float uUnit, uMode, uFilm, uYaw, uPhase;
uniform float uTime;
uniform vec3 uOrigin, uUpW;
varying vec3 vWorld;
varying vec3 vCentre;

const float TAU = 6.28318530718;
const vec3 LUM = vec3(0.2126, 0.7152, 0.0722);
const float FILM_R = ${HULL.filmR.toFixed(4)};
const float FACE_IN = ${HULL.faceIn.toFixed(4)};
const float CONTENT_R = ${HULL.contentR.toFixed(4)};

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
// Where the eye ray (ro, rd) crosses the plane through pc with normal n (n faces the viewer), in that
// plane's own right / up axes (metres). up is the rig's up.
vec2 planeAt(vec3 ro, vec3 rd, vec3 pc, vec3 n, vec3 up) {
  float dn = dot(rd, n);
  dn = abs(dn) < 0.0001 ? -0.0001 : dn;
  float t = dot(pc - ro, n) / dn;
  vec3 d = ro + rd * t - pc;
  vec3 rt = normalize(cross(up, n));
  vec3 u2 = cross(n, rt);
  return vec2(dot(d, rt), dot(d, u2));
}
// The face picture (or the CSS gradient) at body-space point q; faceWH = its width and height in size units.
vec4 facePic(vec2 q, vec2 faceWH, float rb, float aa) {
  vec4 body = vec4(0.0);
  if (uHasMap > 0.5) {
    vec2 fuv = q / faceWH + 0.5;
    if (fuv.x >= 0.0 && fuv.x <= 1.0 && fuv.y >= 0.0 && fuv.y <= 1.0) {
      vec4 tx = texture2D(uMap, fuv);
      body = overP(body, tx.rgb, tx.a);
    }
  } else if (uGrad > 0.5) {
    // radial-gradient(circle at 32% 30%, rgba(255,255,255,.75), tint 58%, rgba(0,0,0,.35)), clipped round
    float rq = length(q);
    if (rq <= rb + aa) {
      vec2 c0 = vec2(-0.18, 0.20) * (2.0 * rb);
      float g = length(q - c0) / (0.976 * 2.0 * rb);
      vec4 col = g < 0.58 ? mix(vec4(1.0, 1.0, 1.0, 0.75), vec4(uTint, 1.0), g / 0.58)
                          : mix(vec4(uTint, 1.0), vec4(0.0, 0.0, 0.0, 0.35), clamp((g - 0.58) / 0.42, 0.0, 1.0));
      body = overP(body, col.rgb, col.a * (1.0 - smoothstep(rb - aa, rb, rq)));
    }
  }
  return body;
}
// The face's alpha only, softened by five taps (the shadow-glow layer of a sprite thing).
float faceAlphaSoft(vec2 q, vec2 faceWH) {
  if (uHasMap < 0.5) return 1.0 - smoothstep(0.40, 0.46, length(q));
  vec2 fuv = q / faceWH + 0.5;
  float s = 0.035;
  float a = 0.0;
  vec2 o[5];
  o[0] = vec2(0.0); o[1] = vec2(s, 0.0); o[2] = vec2(-s, 0.0); o[3] = vec2(0.0, s); o[4] = vec2(0.0, -s);
  for (int i = 0; i < 5; i++) {
    vec2 u = fuv + o[i];
    if (u.x >= 0.0 && u.x <= 1.0 && u.y >= 0.0 && u.y <= 1.0) a += texture2D(uMap, u).a;
  }
  return a / 5.0;
}

void main() {
  vec3 ro = cameraPosition;
  vec3 rd = normalize(vWorld - ro);
  vec3 C = vCentre;
  float S = max(uUnit, 0.00001);
  vec3 upW = normalize(uUpW);
  vec3 toEye = normalize(ro - C);
  vec3 toOrg = normalize(uOrigin - C);
  vec3 sideO = normalize(cross(upW, toOrg));
  float aa = uPx * 1.2;
  float rb = 0.44;                       // .cf-bubble-body inset 6 %: the body disc
  float sprite = step(0.5, uMode);

  // the plane the face and the rings lie in: square to each eye for a bubble; for a sprite thing turned
  // only part way toward the eye from facing the rig origin, plus its slow wobble
  vec3 nF = toEye;
  if (sprite > 0.5) {
    nF = normalize(mix(toOrg, toEye, 0.35));
    vec3 sd = normalize(cross(upW, nF));
    nF = normalize(nF * cos(uYaw) + sd * sin(uYaw));
  }
  vec2 p = planeAt(ro, rd, C, nF, upW) / S;   // size units, +y up
  float r = length(p);
  vec2 q = p / uBody;                    // the body's own space (it breathes, squeezes and shrinks)
  float rq = length(q);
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

  vec2 faceWH = uFace * uFaceAR;
  vec4 body = vec4(0.0);
  if (sprite > 0.5) {
    // the shadow-glow layer, a few centimetres behind the sprite
    vec2 qg = planeAt(ro, rd, C - nF * (0.12 * S), nF, upW) / S / uBody;
    float ga = faceAlphaSoft(qg / 1.08, faceWH);
    acc = overP(acc, uTint, clamp(ga * 0.42 * hov, 0.0, 1.0));
    body = facePic(q, faceWH, rb, aa);
  } else {
    // the face billboard, a little smaller than the film round it
    body = facePic(q / FACE_IN, faceWH, rb, aa);
  }
  if (uLabelA > 0.001) {
    vec2 luv = q / max(0.001, uLabelSize * (sprite > 0.5 ? 1.0 : FACE_IN)) + 0.5;
    if (luv.x >= 0.0 && luv.x <= 1.0 && luv.y >= 0.0 && luv.y <= 1.0) {
      vec4 g = texture2D(uAtlas, uLabel.xy + luv * uLabel.zw);
      body = overP(body, g.rgb * uLabelCol, g.a * uLabelA);
    }
  }
  if (body.a > 0.0001) {
    vec3 sc = filt(body.rgb / body.a, uSat, uBright, uHue);
    acc = overPM(acc, vec4(sc * body.a, body.a));
  }

  vec3 L = normalize(upW * 0.75 - sideO * 0.55 + toOrg * 0.45);   // one lamp, up and to the left
  if (sprite > 0.5) {
    // the highlight layer, a little in front: a soft sheen top-left, only where the sprite is
    vec2 qh = planeAt(ro, rd, C + nF * (0.08 * S), nF, upW) / S / uBody;
    float ma = 0.0;
    if (uHasMap > 0.5) {
      vec2 hu = qh / faceWH + 0.5;
      if (hu.x >= 0.0 && hu.x <= 1.0 && hu.y >= 0.0 && hu.y <= 1.0) ma = texture2D(uMap, hu).a;
    } else ma = 1.0 - smoothstep(rb - aa, rb, length(qh));
    vec2 dh = (qh - vec2(-0.16, 0.18) * faceWH) / max(0.001, 0.26 * max(faceWH.x, faceWH.y));
    float sheen = exp(-dot(dh, dh) * 1.6) * ma * 0.26;
    acc = overP(acc, vec3(1.0, 0.97, 0.92), clamp(sheen, 0.0, 1.0));
  } else if (uFilm > 0.001) {
    // the soap film: an analytic sphere round the centre, its rim, its drift of colour, one highlight
    // its radius: the sphere's silhouette, seen from the rig origin, spans exactly the flat body's angle
    float Rp = FILM_R * 0.5 * (uBody.x + uBody.y) * S;
    float dO = max(length(C - uOrigin), 0.0001);
    float R = Rp / sqrt(1.0 + (Rp / dO) * (Rp / dO));
    vec3 oc = ro - C;
    float b = dot(oc, rd);
    float disc = b * b - (dot(oc, oc) - R * R);
    if (disc > 0.0) {
      float t = -b - sqrt(disc);
      if (t > 0.0) {
        vec3 N = normalize(oc + rd * t);
        vec3 V = -rd;
        float ndv = clamp(dot(N, V), 0.0, 1.0);
        float fres = pow(1.0 - ndv, 3.0);
        float sw = dot(N, upW) * 1.7 + dot(N, sideO) * 1.3 + uTime * 0.06 + uPhase;
        vec3 irid = 0.5 + 0.5 * cos(TAU * (sw * 0.35 + (1.0 - ndv) * 0.9 + vec3(0.0, 0.33, 0.67)));
        vec3 filmCol = filt(mix(mix(uTint, uFilmCol, 0.25), irid, 0.45), min(uSat, 1.2), min(uBright, 1.1), 0.0);   // a detonation's drain greys the film too
        float soft = clamp(disc / max(1e-9, 2.0 * R * aa * S), 0.0, 1.0);   // the silhouette, anti-aliased
        acc = overP(acc, filmCol, clamp((0.05 + 0.5 * fres) * uFilm * soft, 0.0, 1.0));
        vec3 H = normalize(L + V);
        float nh = max(dot(N, H), 0.0);
        float spec = pow(nh, 64.0) * 0.7 + pow(nh, 10.0) * 0.06;
        acc = overP(acc, vec3(1.0, 0.97, 0.92), clamp(spec * uFilm * soft, 0.0, 1.0));
      }
    }
  }

  // round the sphere, camera-facing: the shield ring, the fuse ring, the channel ring, the spotlight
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

  // the layer's own filters (the held field, the detonation dim), the wrap's opacity, the hull's soft edge
  float a = acc.a * uOpacity * (1.0 - smoothstep(CONTENT_R - 0.08, CONTENT_R, r));
  if (a < 0.002) discard;
  vec3 col = filt(acc.rgb / max(acc.a, 0.0001), uField.x, uField.y, 0.0);
  gl_FragColor = vec4(col, a);
  #include <colorspace_fragment>
}`;

/**
 * The uniforms every bubble material shares: the label atlas, the field-wide filter, the clock and
 * the rig's frame in the world. Hand the same object to every makeBubbleMaterial() call.
 */
export function makeSharedUniforms(THREE) {
  return {
    uAtlas: { value: null },
    uField: { value: new THREE.Vector2(1, 1) },
    uTime: { value: 0 },
    uOrigin: { value: new THREE.Vector3(0, 0, 0) },
    uUpW: { value: new THREE.Vector3(0, 1, 0) },
  };
}

/** The one hull geometry every bubble shares (a unit sphere; the mesh scale sets its size). */
export function makeHullGeometry(THREE) {
  return new THREE.SphereGeometry(1, HULL.widthSegments, HULL.heightSegments);
}

/** One bubble's material (pooled with its mesh; the program is shared by source). */
export function makeBubbleMaterial(THREE, shared) {
  const col = () => new THREE.Color(1, 1, 1);
  const uniforms = {
    uMap: { value: null }, uHasMap: { value: 0 }, uFace: { value: 0.88 }, uGrad: { value: 0 },
    uPx: { value: 0.01 }, uOpacity: { value: 1 },
    uBody: { value: new THREE.Vector2(1, 1) }, uFaceAR: { value: new THREE.Vector2(1, 1) },
    uTint: { value: col() }, uFilmCol: { value: col() },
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
    uUnit: { value: 0.1 }, uMode: { value: 0 }, uFilm: { value: 1 }, uYaw: { value: 0 }, uPhase: { value: 0 },
    uAtlas: shared.uAtlas,
    uField: shared.uField,
    uTime: shared.uTime,
    uOrigin: shared.uOrigin,
    uUpW: shared.uUpW,
  };
  const mat = new THREE.ShaderMaterial({
    uniforms,
    vertexShader: BUBBLE_VERT,
    fragmentShader: BUBBLE_FRAG,
    transparent: true,
    depthTest: false,
    depthWrite: false,
    side: THREE.FrontSide,
  });
  mat.toneMapped = false;
  return mat;
}
