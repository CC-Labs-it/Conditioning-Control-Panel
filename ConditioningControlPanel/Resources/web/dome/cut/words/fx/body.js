/* ============================================================================
 * dome/cut/words/fx/body.js - the 3D words' bodies, every word in one draw
 * (lane WORDFX). Browser only.
 *
 * A word is extruded letters: copies of its signed distance field (atlas.js)
 * stacked back along its normal, from its lit face to its dark back, so seen
 * from the side the letters show solid sides lit by the edge's direction (the
 * kit's text3d `stack` look, taken much further). Every copy of every word is
 * one instance of a single quad in one InstancedMesh, so all the words on
 * screen, their cut pieces, the imprint a word leaves on the video and the
 * traces of cut words are ONE draw call. Instances are written far to near
 * and back to front, blended, with depth written, so a word hides what is
 * behind it and glass shows its own sides through its face.
 *
 * Per instance: iRect (its row of the atlas), iClip and iClip2 (a piece of a
 * shot word keeps the inside of two lines through the hit point, a wedge or a
 * band, and the fresh faces along them are lit), iLook
 * (material, depth of this copy 0 front .. 1 back, opacity, mode 0 solid /
 * 2 hollow outline), iTint (material colour, glow), iFx (melt, printed ink,
 * seed, aspect), iInk (the printed ink colour on the video).
 *
 * The materials (materials.js MAT_ID) are written fresh after Afterimage's
 * optical surfaces: gel, glass, chrome, ember, neon, hologram, plastic, and a
 * plain matte for the option `words` = plain. One lamp, top left.
 * ==========================================================================*/

export const BODY = Object.freeze({ max: 420, renderOrder: 12, bevelPx: 5.5 });
const NO_CLIP2 = Object.freeze([0, 0, 0, 0]);

const VERT = /* glsl */`
attribute vec4 iRect;
attribute vec4 iClip;
attribute vec4 iClip2;
attribute vec4 iLook;
attribute vec4 iTint;
attribute vec4 iFx;
attribute vec4 iInk;
varying vec2 vUv;
varying vec2 vQ;
varying vec4 vRect;
varying vec4 vClip;
varying vec4 vClip2;
varying vec4 vLook;
varying vec4 vTint;
varying vec4 vFx;
varying vec3 vInk;
varying float vFacing;
void main() {
  vec2 q = position.xy;
  vQ = vec2(q.x * iFx.w, q.y);
  vUv = vec2(mix(iRect.x, iRect.z, q.x + 0.5), mix(iRect.y, iRect.w, q.y + 0.5));
  vRect = iRect; vClip = iClip; vClip2 = iClip2; vLook = iLook; vTint = iTint; vFx = iFx; vInk = iInk.rgb;
  vec4 mv = modelViewMatrix * instanceMatrix * vec4(position, 1.0);
  vec3 nrm = normalize(mat3(modelViewMatrix) * mat3(instanceMatrix) * vec3(0.0, 0.0, 1.0));
  vFacing = dot(nrm, normalize(-mv.xyz));
  gl_Position = projectionMatrix * mv;
}`;

const FRAG = /* glsl */`
uniform sampler2D uMap;
uniform vec2 uTexel;
uniform float uSpread;
uniform float uBevel;
uniform float uTime;
uniform float uHat;
varying vec2 vUv;
varying vec2 vQ;
varying vec4 vRect;
varying vec4 vClip;
varying vec4 vClip2;
varying vec4 vLook;
varying vec4 vTint;
varying vec4 vFx;
varying vec3 vInk;
varying float vFacing;

float sdAt(vec2 uv) { return (texture2D(uMap, uv).r * 255.0 - 128.0) / 127.0 * uSpread; }
vec3 hue3(float h) { return clamp(abs(mod(h * 6.0 + vec3(0.0, 4.0, 2.0), 6.0) - 3.0) - 1.0, 0.0, 1.0); }
float hash2(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
float noise2(vec2 p) {
  vec2 i = floor(p), f = fract(p);
  vec2 u = f * f * (3.0 - 2.0 * f);
  return mix(mix(hash2(i), hash2(i + vec2(1.0, 0.0)), u.x), mix(hash2(i + vec2(0.0, 1.0)), hash2(i + vec2(1.0, 1.0)), u.x), u.y);
}

void main() {
  float k = vLook.y;
  float side = step(0.001, k);
  float mode = vLook.w;
  float melt = vFx.x;
  float seed = vFx.z;
  vec2 uv = vUv;
  // a passing word melts: columns of its letters slide down at their own pace
  if (melt > 0.0) {
    float col = 0.5 + 0.5 * sin(vQ.x * 6.3 + seed * 5.0) * sin(vQ.x * 2.1 + seed);
    uv.y += (vRect.w - vRect.y) * melt * (0.12 + 0.38 * col);
  }
  float sd = sdAt(uv);
  float aa = max(fwidth(sd), 0.3);
  float cov = 1.0 - smoothstep(-aa, aa, sd);

  // a piece of a shot word keeps its wedge (or band): the inside of two lines through the hit point
  float cutEdge = 100.0;
  if (vClip.w != 0.0) {
    float s = (dot(vClip.xy, vQ) - vClip.z) * vClip.w;
    float sa = max(fwidth(s), 1e-4);
    if (s < -sa) discard;
    cov *= smoothstep(-sa, sa, s);
    cutEdge = s;
  }
  if (vClip2.w != 0.0) {
    float s2 = (dot(vClip2.xy, vQ) - vClip2.z) * vClip2.w;
    float sa2 = max(fwidth(s2), 1e-4);
    if (s2 < -sa2) discard;
    cov *= smoothstep(-sa2, sa2, s2);
    cutEdge = min(cutEdge, s2);
  }

  if (mode > 1.5) {
    // a trace: only the outline of the letters, and a breath of their fill
    float band = 1.0 - smoothstep(0.5, 1.9, abs(sd));
    float a = (band * 0.85 + cov * 0.1) * vLook.z;
    if (a < 0.004) discard;
    gl_FragColor = vec4(vTint.rgb * (0.7 + 0.7 * band) + vTint.a * 0.3, a);
    return;
  }
  float pr = vFx.y;
  if (cov < 0.004) {
    // printed ink keeps a soft shadow round its letters, so it reads on a bright picture
    float sh = pr * 0.42 * (1.0 - smoothstep(0.0, uSpread * 0.85, sd)) * vLook.z;
    if (sh < 0.004 || vClip.w != 0.0 || vClip2.w != 0.0 || k > 0.001) discard;
    gl_FragColor = vec4(0.07, 0.02, 0.06, sh);
    return;
  }

  // the edge's direction from the field (the canvas runs downward, so v is flipped against up)
  float gx = sdAt(uv + vec2(uTexel.x, 0.0)) - sdAt(uv - vec2(uTexel.x, 0.0));
  float gy = -(sdAt(uv + vec2(0.0, uTexel.y)) - sdAt(uv - vec2(0.0, uTexel.y)));
  vec2 g = vec2(gx, gy);
  float gl = length(g);
  vec2 gd = gl > 1e-4 ? g / gl : vec2(0.0, 1.0);
  float inside = clamp(-sd / uBevel, 0.0, 1.0);
  vec3 L = normalize(vec3(-0.45, 0.62, 0.64));
  vec3 n = side > 0.5 ? normalize(vec3(gd, 0.12)) : normalize(vec3(gd * (1.0 - inside) * 1.1, 1.0));
  float lam = clamp(dot(n, L), 0.0, 1.0);
  float spec = pow(clamp(dot(reflect(-L, n), vec3(0.0, 0.0, 1.0)), 0.0, 1.0), 16.0);
  float rim = 1.0 - inside;
  vec3 base = vTint.rgb;
  vec3 c;
  float a = cov;
  int id = int(vLook.x + 0.5);

  if (id == 1) {            // gel: soft rounded ink, a wet highlight
    c = base * (0.32 + 0.8 * lam) + vec3(1.0, 0.97, 1.0) * spec * 0.85;
    c += base * 0.18 * inside;
  } else if (id == 2) {     // glass: a dark tinted core, a bright rim, a streak
    // clear: a light tinted core the picture shows through, a bright cut rim, lit sides, a travelling streak
    float streak = pow(clamp(1.0 - abs(fract(vQ.x * 0.55 + vQ.y * 0.8 + seed) - 0.5) * 7.0, 0.0, 1.0), 3.0);
    c = mix(base * 0.85, vec3(0.94, 0.99, 1.0), clamp(rim * 0.9 + spec + streak * 0.45 * (1.0 - side), 0.0, 1.0));
    c = side > 0.5 ? base * (0.5 + 0.6 * lam) : c;
    a *= side > 0.5 ? 0.42 : clamp(0.16 + rim * 0.8 + spec * 0.5 + streak * 0.3, 0.0, 1.0);
  } else if (id == 3) {     // chrome: mirror bands that slide with the turn
    float y = n.y * 0.55 + vQ.y * 0.65 + (1.0 - vFacing) * 0.8;
    vec3 sky = vec3(0.93, 0.97, 1.0), horizon = vec3(0.12, 0.14, 0.22), ground = vec3(0.55, 0.6, 0.72);
    vec3 env = y > 0.05 ? mix(vec3(0.6, 0.7, 0.85), sky, smoothstep(0.05, 0.5, y)) : mix(ground, horizon, smoothstep(-0.4, 0.05, y));
    c = mix(env, base, 0.18) * (0.55 + 0.6 * lam) + vec3(1.0) * spec * 0.9;
  } else if (id == 4) {     // ember: a dark crust, glowing seams, a hot rim
    float crack = noise2(vQ * 9.0 + seed * 7.0);
    float seam = 1.0 - smoothstep(0.03, 0.12, abs(crack - 0.5));
    float hot = clamp(rim * 0.75 + seam * 0.8 + vTint.a * 0.5, 0.0, 1.0);
    vec3 crust = vec3(0.09, 0.045, 0.05) * (0.5 + lam);
    c = mix(crust, mix(vec3(1.0, 0.28, 0.04), vec3(1.0, 0.86, 0.5), hot * hot), hot);
  } else if (id == 5) {     // neon: a hollow tube of light
    float tube = exp(-pow((-sd - uBevel * 0.55) / (uBevel * 0.45), 2.0));
    c = base * (0.55 + 1.3 * tube) + vec3(1.0) * tube * tube * 0.55;
    a *= side > 0.5 ? 0.25 : clamp(0.1 + tube * 0.95, 0.0, 1.0);
  } else if (id == 6) {     // hologram: a spectrum that turns with the view, fine scan lines
    float h = fract(vQ.x * 0.32 + vQ.y * 0.22 + vFacing * 1.4 + seed);
    c = mix(base, hue3(h), 0.6) * (0.6 + 0.55 * lam) + vec3(0.85, 1.0, 1.0) * (spec * 0.6 + rim * 0.2);
    c *= 0.86 + 0.14 * sin(vQ.y * 90.0);
    a *= 0.84;
  } else if (id == 7) {     // plastic: heavy pink, a pearly gloss band near the top
    c = base * (0.3 + 0.85 * lam);
    float gloss = smoothstep(0.08, 0.22, vQ.y) * (1.0 - smoothstep(0.24, 0.4, vQ.y));
    c += vec3(1.0, 0.95, 1.0) * (gloss * 0.5 * inside * (1.0 - side) + spec * 0.75);
    c += hue3(fract(n.x * 0.3 + n.y * 0.2 + 0.85)) * 0.08;
  } else {                  // plain: a matte ink with lit sides
    c = base * (0.42 + 0.66 * lam) + vec3(1.0) * spec * 0.25;
  }
  // the sides darken toward the back
  c *= mix(1.0, 0.42, side * (0.35 + 0.65 * k));
  // the fresh face along a cut
  float fresh = 1.0 - smoothstep(0.0, 0.035, cutEdge);
  c = mix(c, mix(base, vec3(1.0), 0.55), fresh * 0.8);
  // a sheen across the face, carried by the hats
  float sp = mod(uTime * 0.55 + seed * 3.0, 2.6) - 1.3;
  float sheen = exp(-pow(vQ.x * 0.35 + vQ.y * 0.7 - sp, 2.0) * 30.0);
  c += vec3(1.0) * sheen * uHat * 0.4 * (1.0 - side) * cov;
  // glow (a hit, more on the beat; ember heat); a glowing piece keeps some body whatever its material, so even clear
  // glass shot over a bright picture reads for its first moment
  c += base * vTint.a * 0.5;
  a = max(a, min(1.0, vTint.a) * 0.55 * cov);
  // the printed ink on the video, flat and plain
  if (pr > 0.0) { c = mix(c, vInk, pr); a = mix(a, cov, pr); }
  a *= vLook.z;
  // a stack of copies seen edge on shows the gaps between them: a piece turning edge on fades instead
  a *= smoothstep(0.1, 0.32, abs(vFacing));
  if (a < 0.004) discard;
  gl_FragColor = vec4(c, a);
}`;

export function createWordBody(THREE, { map, texel, spreadPx, parent, max = BODY.max }) {
  const geo = new THREE.PlaneGeometry(1, 1);
  const names = ['iRect', 'iClip', 'iClip2', 'iLook', 'iTint', 'iFx', 'iInk'];
  const arr = {};
  for (const n of names) {
    const a = new THREE.InstancedBufferAttribute(new Float32Array(max * 4), 4);
    a.setUsage(THREE.DynamicDrawUsage);
    geo.setAttribute(n, a);
    arr[n] = a;
  }
  const uniforms = {
    uMap: { value: map }, uTexel: { value: new THREE.Vector2(texel[0], texel[1]) }, uSpread: { value: spreadPx },
    uBevel: { value: BODY.bevelPx }, uTime: { value: 0 }, uHat: { value: 0 },
  };
  const mat = new THREE.ShaderMaterial({ vertexShader: VERT, fragmentShader: FRAG, uniforms, transparent: true, depthWrite: true, depthTest: true, side: THREE.DoubleSide });
  const mesh = new THREE.InstancedMesh(geo, mat, max);
  mesh.name = 'cut-wordfx-body';
  mesh.frustumCulled = false;
  mesh.renderOrder = BODY.renderOrder;
  mesh.count = 0;
  mesh.instanceMatrix.setUsage(THREE.DynamicDrawUsage);
  parent.add(mesh);
  let n = 0;
  const set4 = (a, i, x, y, z, w) => { const o = i * 4, b = a.array; b[o] = x; b[o + 1] = y; b[o + 2] = z; b[o + 3] = w; };
  return {
    mesh, uniforms,
    begin() { n = 0; },
    /** One copy; returns false when the pool is full. rect: [u0, vb, u1, vt]; clip and clip2: [nx, ny, c, side] (side 0: none). */
    push(m4, rect, clip, mat, k, alpha, mode, tint, glow, melt, print, seed, aspect, ink, clip2 = NO_CLIP2) {
      if (n >= max) return false;
      mesh.setMatrixAt(n, m4);
      set4(arr.iRect, n, rect[0], rect[1], rect[2], rect[3]);
      set4(arr.iClip, n, clip[0], clip[1], clip[2], clip[3]);
      set4(arr.iClip2, n, clip2[0], clip2[1], clip2[2], clip2[3]);
      set4(arr.iLook, n, mat, k, alpha, mode);
      set4(arr.iTint, n, tint[0], tint[1], tint[2], glow);
      set4(arr.iFx, n, melt, print, seed, aspect);
      set4(arr.iInk, n, ink[0], ink[1], ink[2], 1);
      n++;
      return true;
    },
    end() {
      mesh.count = n;
      if (n) {
        mesh.instanceMatrix.needsUpdate = true;
        for (const k of names) { arr[k].needsUpdate = true; }
      }
    },
    count() { return n; },
    dispose() { if (mesh.parent) mesh.parent.remove(mesh); geo.dispose(); mat.dispose(); },
  };
}
