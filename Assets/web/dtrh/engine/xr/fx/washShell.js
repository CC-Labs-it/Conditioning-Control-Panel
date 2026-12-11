/* ============================================================================
 * engine/xr/fx/washShell.js - a full-view wash for the headset: a small sphere
 * round the eyes (child of xr.head), drawn from the inside after the scene,
 * with no depth test, so it tints everything the player sees the way the DOM
 * payload layer's fixed, inset:0 holds tint the whole flat screen.
 *
 * One shader serves every wash kind (game/xrPayload.js picks the numbers):
 *   - a radial or elliptical gradient of up to three stops, centred where the
 *     CSS gradient is centred (styles.css .sf-pfx-pink, .is-melting, .sf-pfx-freeze),
 *     laid out over the patch of view that stands in for the screen (ease.js
 *     SCREEN) and carried on past its edges, so the wash fills the headset's
 *     wider view instead of ending in a rectangle;
 *   - sag and drip for the melt (the CSS sag and drip keyframes, as uniforms);
 *   - a slow colour-split drift for the glitch (the flat page's 6 Hz shudder is
 *     not carried over: the split drifts over seconds);
 *   - an optional picture, mapped onto the screen patch (or a patch `scale`
 *     times it) and feathered out past it, either at full colour (the gif wash,
 *     the glitch veil's faded picture) or as faint luminosity only (the
 *     braindrain's washed image).
 *
 * THREE is passed in. Colours are THREE.Color values (linear), and the fragment
 * ends in three's colorspace_fragment, so the output matches the rest of the
 * scene in an sRGB session.
 * ==========================================================================*/

import { SCREEN } from './ease.js';

const VERT = `
varying vec3 vDir;
void main() {
  vDir = position;
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;

const FRAG = `
uniform vec3 uColA;
uniform vec3 uColB;
uniform vec3 uColC;
uniform float uAlphaA;
uniform float uAlphaB;
uniform float uAlphaC;
uniform float uMid;
uniform vec2 uCentre;
uniform vec2 uRadius;
uniform float uOpacity;
uniform float uSag;
uniform float uDrip;
uniform float uSplit;
uniform float uPhase;
uniform sampler2D uMap;
uniform float uMapOn;
uniform float uMapMix;
uniform float uLuma;
uniform vec2 uMapFeather;
uniform float uMapScale;
uniform vec2 uHalfTan;
varying vec3 vDir;
void main() {
  vec3 d = normalize(vDir);
  float fw = max(-d.z, 0.06);
  // the view plane one unit ahead, in screen units: -1..1 across the screen patch
  vec2 s = (d.xy / fw) / uHalfTan;
  // CSS-style coordinates: u right, v down, 0..1 over the screen patch
  vec2 uv = vec2(s.x * 0.5 + 0.5, 0.5 - s.y * 0.5);
  vec2 c = uCentre + vec2(0.0, 0.04 * uSag + (uDrip - 0.5) * 0.08);
  vec2 rr = uRadius * vec2(1.0, 1.0 + 0.075 * uSag);
  float r = length((uv - c) / rr);
  vec3 col;
  float a;
  if (r < uMid) {
    float k = clamp(r / max(uMid, 0.001), 0.0, 1.0);
    col = mix(uColA, uColB, k);
    a = mix(uAlphaA, uAlphaB, k);
  } else {
    float k = clamp((r - uMid) / max(1.0 - uMid, 0.001), 0.0, 1.0);
    col = mix(uColB, uColC, k);
    a = mix(uAlphaB, uAlphaC, k);
  }
  if (uSplit > 0.001) {
    float sw = 0.55 * sin(uPhase);
    float m1 = 1.0 - smoothstep(0.0, 0.45, abs(s.x - sw));
    float m2 = 1.0 - smoothstep(0.0, 0.45, abs(s.x + 0.55 * sin(uPhase + 1.3)));
    col += uSplit * (vec3(0.30, 0.0, 0.22) * m1 + vec3(0.0, 0.20, 0.30) * m2);
    a = min(1.0, a + uSplit * 0.10 * (m1 + m2));
  }
  if (uMapOn > 0.5) {
    vec2 sm = s / uMapScale;
    vec2 muv = vec2(sm.x * 0.5 + 0.5, 0.5 - sm.y * 0.5);
    float edge = max(abs(sm.x), abs(sm.y));
    float fade = 1.0 - smoothstep(uMapFeather.x, uMapFeather.y, edge);
    vec4 tex = texture2D(uMap, vec2(clamp(muv.x, 0.0, 1.0), 1.0 - clamp(muv.y, 0.0, 1.0)));
    float lum = dot(tex.rgb, vec3(0.299, 0.587, 0.114));
    vec3 pic = mix(tex.rgb, uColA + vec3(lum) * 0.55, uLuma);
    float m = uMapMix * fade * tex.a;
    col = mix(col, pic, m);
    a = mix(a, 1.0, m * (1.0 - uLuma));
  }
  gl_FragColor = vec4(col, a * uOpacity);
  #include <colorspace_fragment>
}`;

/**
 * createWashShell({ THREE, name, radius, renderOrder, additive, geometry? })
 * Returns { mesh, material, uniforms, setGradient(stops), setMap(texture|null, mix, luma), setOpacity(v), dispose() }.
 * `geometry` may be shared between shells (it is not disposed here when it was passed in).
 */
export function createWashShell({ THREE, name = 'xr-wash', radius = 0.5, renderOrder = 10, additive = false, geometry = null } = {}) {
  const ownGeo = !geometry;
  const geo = geometry || new THREE.SphereGeometry(radius, 32, 16);
  const col = (v) => new THREE.Color(v);
  const uniforms = {
    uColA: { value: col('#ffffff') }, uColB: { value: col('#ffffff') }, uColC: { value: col('#ffffff') },
    uAlphaA: { value: 0 }, uAlphaB: { value: 0 }, uAlphaC: { value: 0 }, uMid: { value: 1 },
    uCentre: { value: new THREE.Vector2(0.5, 0.5) }, uRadius: { value: new THREE.Vector2(0.75, 0.75) },
    uOpacity: { value: 0 }, uSag: { value: 0 }, uDrip: { value: 0.5 }, uSplit: { value: 0 }, uPhase: { value: 0 },
    uMap: { value: null }, uMapOn: { value: 0 }, uMapMix: { value: 0 }, uLuma: { value: 0 },
    uMapFeather: { value: new THREE.Vector2(0.85, 1.15) }, uMapScale: { value: 1 },
    uHalfTan: { value: new THREE.Vector2(Math.tan((SCREEN.hSpanDeg / 2) * Math.PI / 180), Math.tan((SCREEN.vSpanDeg / 2) * Math.PI / 180)) },
  };
  const material = new THREE.ShaderMaterial({
    uniforms, vertexShader: VERT, fragmentShader: FRAG,
    side: THREE.BackSide, transparent: true, depthTest: false, depthWrite: false,
    blending: additive ? THREE.AdditiveBlending : THREE.NormalBlending,
  });
  const mesh = new THREE.Mesh(geo, material);
  mesh.name = name;
  mesh.renderOrder = renderOrder;
  mesh.frustumCulled = false;
  mesh.visible = false;

  return {
    mesh, material, uniforms,
    /** stops: { a:[css, alpha], b:[css, alpha], c?:[css, alpha], mid?, centre:[u, v], radius:[ru, rv] } */
    setGradient(st) {
      uniforms.uColA.value.set(st.a[0]); uniforms.uAlphaA.value = st.a[1];
      uniforms.uColB.value.set(st.b[0]); uniforms.uAlphaB.value = st.b[1];
      const c = st.c || st.b;
      uniforms.uColC.value.set(c[0]); uniforms.uAlphaC.value = c[1];
      uniforms.uMid.value = st.c ? (st.mid == null ? 0.62 : st.mid) : 1;
      uniforms.uCentre.value.set(st.centre[0], st.centre[1]);
      uniforms.uRadius.value.set(st.radius[0], st.radius[1]);
    },
    /** scale > 1 lays the picture over a patch that many times the screen patch (the glitch picture fills the view). */
    setMap(texture, mix = 1, luma = 0, feather = null, scale = 1) {
      uniforms.uMap.value = texture || null;
      uniforms.uMapOn.value = texture ? 1 : 0;
      uniforms.uMapMix.value = mix;
      uniforms.uLuma.value = luma;
      if (feather) uniforms.uMapFeather.value.set(feather[0], feather[1]);
      uniforms.uMapScale.value = scale > 0 ? scale : 1;
    },
    setOpacity(v) {
      const o = v > 0 ? (v < 1 ? v : 1) : 0;
      uniforms.uOpacity.value = o;
      mesh.visible = o > 0.002;
    },
    dispose() {
      if (mesh.parent) mesh.parent.remove(mesh);
      uniforms.uMap.value = null;
      try { material.dispose(); } catch (e) { /* ignore */ }
      if (ownGeo) { try { geo.dispose(); } catch (e) { /* ignore */ } }
    },
  };
}
