/* ============================================================================
 * engine/xr/field/fxSprites.js - soft dots and thin rings in the play volume,
 * every one of them an instance of ONE camera-facing quad: a whole family of
 * effects costs one draw call (VR wave 7, effects with depth).
 *
 * A dot is the flat page's soft radial sprite (fieldFx.js spriteFor: alpha
 * 1 / 0.62 / 0 at radius 0 / 0.32 / 1), so a glow in the headset has the same
 * falloff it has on the page. A ring is a thin soft line at a radius with a
 * faint wider glow under it (the fxLayer ring the headset drew before). Both
 * are additive (the flat 'lighter' blend), square to the eye at their own
 * position, sized in metres. The instance buffers are made once at `cap`;
 * begin() / dot() / ring() / end() refill them each frame without allocating,
 * and anything past the cap is dropped, never grown.
 * ==========================================================================*/

import { range } from './fxRibbons.js';

const VERT = /* glsl */`
attribute vec3 aPos;
attribute vec4 aCol;
attribute float aSize;
attribute vec2 aShape;
uniform float uLight;
varying vec2 vUv;
varying vec4 vCol;
varying vec2 vShape;
void main() {
  vUv = uv;
  vCol = vec4(pow(aCol.rgb, vec3(2.2)) * uLight, aCol.a);   // CSS colours are sRGB: light adds in linear
  vShape = aShape;
  vec4 c = modelViewMatrix * vec4(aPos, 1.0);
  c.xy += position.xy * aSize * 2.0;
  gl_Position = projectionMatrix * c;
}`;

const FRAG = /* glsl */`
varying vec2 vUv;
varying vec4 vCol;
varying vec2 vShape;
void main() {
  float r = length(vUv - 0.5) * 2.0;
  float a;
  if (vShape.y > 0.0) {
    float d = abs(r - vShape.x);
    a = min(1.0, (1.0 - smoothstep(0.0, vShape.y, d)) + 0.35 * (1.0 - smoothstep(0.0, vShape.y * 3.0, d)));
  } else {
    a = r < 0.32 ? mix(1.0, 0.62, r / 0.32) : mix(0.62, 0.0, clamp((r - 0.32) / 0.68, 0.0, 1.0));
  }
  a *= vCol.a;
  if (a < 0.003) discard;
  gl_FragColor = vec4(vCol.rgb, a);
  #include <colorspace_fragment>
}`;

export const SPRITE_SHADERS = Object.freeze({ VERT, FRAG });

/**
 * createSprites({ THREE, cap, renderOrder, name, light }) -> { mesh, begin, dot, ring, end, count, dispose }.
 * light = a shared uniform object { value } (the field-wide dim).
 */
export function createSprites({ THREE, cap = 256, renderOrder = 10, name = 'xr-field-sprites', light = { value: 1 } } = {}) {
  const quad = new THREE.PlaneGeometry(1, 1);
  const geometry = new THREE.InstancedBufferGeometry();
  geometry.setIndex(quad.index);
  geometry.setAttribute('position', quad.getAttribute('position'));
  geometry.setAttribute('uv', quad.getAttribute('uv'));
  const pos = new Float32Array(cap * 3), col = new Float32Array(cap * 4), size = new Float32Array(cap), shape = new Float32Array(cap * 2);
  const aPos = new THREE.InstancedBufferAttribute(pos, 3);
  const aCol = new THREE.InstancedBufferAttribute(col, 4);
  const aSize = new THREE.InstancedBufferAttribute(size, 1);
  const aShape = new THREE.InstancedBufferAttribute(shape, 2);
  for (const a of [aPos, aCol, aSize, aShape]) if (THREE.DynamicDrawUsage != null) a.setUsage(THREE.DynamicDrawUsage);
  geometry.setAttribute('aPos', aPos);
  geometry.setAttribute('aCol', aCol);
  geometry.setAttribute('aSize', aSize);
  geometry.setAttribute('aShape', aShape);
  geometry.instanceCount = 0;
  const material = new THREE.ShaderMaterial({
    vertexShader: VERT, fragmentShader: FRAG, uniforms: { uLight: light },
    transparent: true, depthTest: false, depthWrite: false, blending: THREE.AdditiveBlending,
  });
  material.toneMapped = false;
  const mesh = new THREE.Mesh(geometry, material);
  mesh.name = name;
  mesh.frustumCulled = false;
  mesh.renderOrder = renderOrder;
  mesh.visible = false;

  let n = 0, uploads = 0, dropped = 0;

  function begin() { n = 0; }

  function put(x, y, z, half, r, g, b, a, rc, w) {
    if (n >= cap) { dropped++; return false; }
    const i3 = n * 3, i4 = n * 4, i2 = n * 2;
    pos[i3] = x; pos[i3 + 1] = y; pos[i3 + 2] = z;
    col[i4] = r / 255; col[i4 + 1] = g / 255; col[i4 + 2] = b / 255; col[i4 + 3] = a > 1 ? 1 : a;
    size[n] = half;
    shape[i2] = rc; shape[i2 + 1] = w;
    n++;
    return true;
  }

  /** A soft dot of radius rM metres at (x, y, z) in the parent's space; colour 0..255, alpha capped at 1. */
  function dot(x, y, z, rM, r, g, b, a) {
    if (!(rM > 1e-5) || !(a > 0.003)) return false;
    return put(x, y, z, rM, r, g, b, a, 0, 0);
  }

  /** A thin soft ring of radius rM and line width wM metres at (x, y, z), square to the eye. */
  function ring(x, y, z, rM, wM, r, g, b, a) {
    if (!(rM > 1e-5) || !(a > 0.003)) return false;
    const w = Math.max(1e-5, wM);
    const half = rM + 3 * w;
    return put(x, y, z, half, r, g, b, a, rM / half, w / half);
  }

  /** Close the frame: hand the filled part to the GPU (only when something shows). Returns the count. */
  function end() {
    geometry.instanceCount = n;
    mesh.visible = n > 0;
    if (n > 0) {
      range(aPos, n * 3); range(aCol, n * 4); range(aSize, n); range(aShape, n * 2);
      uploads++;
    }
    return n;
  }

  return {
    mesh, begin, dot, ring, end,
    get count() { return n; }, get uploads() { return uploads; }, get dropped() { return dropped; }, cap,
    dispose() { n = 0; geometry.instanceCount = 0; mesh.visible = false; geometry.dispose(); quad.dispose(); material.dispose(); },
  };
}
