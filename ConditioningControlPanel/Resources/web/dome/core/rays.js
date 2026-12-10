/* ============================================================================
 * dome/core/rays.js - the controllers' pointer lines as the dome shows them:
 * dashed, faint, fading toward the far end (lane RAYHUM, pass 16, 2026-12-10).
 *
 * The owner, after pass 15 in the headset: "make the line pointer tratteggiato
 * (dashed) and less noticeable". The line itself is the kit's
 * (dtrh/engine/xr/session.js makes a THREE.Line on each controller when it
 * connects, sets its scale.z to the length each frame, the panel the ray rests
 * on or 6 m, and the Descent shares that file), so it is never changed there:
 * the dome swaps the MATERIAL of that same line for its own. The line object
 * stays the kit's, so every place that shows, hides, lengthens or lifts it
 * (air/hands.js, cut/play, house/still.js, house/cutMode.js) works as before,
 * and the kit's hover and press feedback on panels never depended on the look.
 *
 * The look, in metres along the line: dashes RAY_LOOK.dashM long with
 * RAY_LOOK.gapM between them, measured from the hand whatever the length, so
 * a short ray to a near panel keeps the same dashes; opacity RAY_LOOK.nearAlpha
 * at the hand easing to RAY_LOOK.farAlpha at the far end (the kit's was a solid
 * 0.5 everywhere). A WebGL line is one pixel wide whatever is asked, so "thinner"
 * is fainter. The length comes from the line's own world matrix in the vertex
 * shader, so nothing runs per frame for the look.
 *
 *   installDomeRays({ THREE, renderer, xr }) -> { stats(), dispose() }
 *     swaps the material on 'connected' (after the kit made the line) and once
 *     a frame for any kit line it missed (a controller handed back by
 *     core/inputResync.js); one material per line, because the kit disposes
 *     the line's material on 'disconnected'
 *   rayMaterial(THREE) -> a fresh ShaderMaterial with the look; every one
 *     shares one compiled program, which house/warm.js keeps linked
 *   isDomeRay(material)
 * ==========================================================================*/

export const RAY_LOOK = Object.freeze({
  color: 0xf4ecf8,   // a warm white, a touch of the dome's pale
  nearAlpha: 0.32,   // at the hand (the kit's solid line: 0.5)
  farAlpha: 0.12,    // at the far end of the line, the panel it rests on or 6 m away
  dashM: 0.03,       // one dash, metres along the line
  gapM: 0.03,        // the gap after it
});

const VERT = `
varying float vT;
varying float vM;
void main() {
  vT = clamp(-position.z, 0.0, 1.0);
  vM = vT * length((modelMatrix * vec4(0.0, 0.0, 1.0, 0.0)).xyz);
  gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
}`;
const FRAG = `
uniform vec3 color;
uniform float nearAlpha;
uniform float farAlpha;
uniform float dashM;
uniform float gapM;
varying float vT;
varying float vM;
void main() {
  if (mod(vM, dashM + gapM) > dashM) discard;
  gl_FragColor = vec4(color, mix(nearAlpha, farAlpha, vT));
}`;

const MARK = 'domeRay';

export function rayMaterial(THREE, look = RAY_LOOK) {
  const m = new THREE.ShaderMaterial({
    uniforms: {
      color: { value: new THREE.Color(look.color) },
      nearAlpha: { value: look.nearAlpha }, farAlpha: { value: look.farAlpha },
      dashM: { value: look.dashM }, gapM: { value: look.gapM },
    },
    vertexShader: VERT, fragmentShader: FRAG,
    transparent: true, depthWrite: false, fog: false,
  });
  m.name = 'dome-ray';
  m.userData = { ...(m.userData || {}), [MARK]: true };
  return m;
}

export const isDomeRay = (m) => !!(m && m.userData && m.userData[MARK]);

export function installDomeRays({ THREE, renderer, xr } = {}) {
  const xrm = renderer && renderer.xr;
  if (!THREE || !xrm || typeof xrm.getController !== 'function') return { stats: () => ({ off: true }), dispose() {} };
  const counts = { swapped: 0, late: 0 };
  const controllers = [0, 1].map((i) => { try { return xrm.getController(i); } catch (e) { return null; } }).filter(Boolean);

  /** Every kit line on the controllers that still wears another material gets the dome's. */
  function restyle() {
    let n = 0;
    for (const c of controllers) {
      for (const ch of c.children || []) {
        if (!ch || !ch.isLine || isDomeRay(ch.material)) continue;
        const old = ch.material;
        ch.material = rayMaterial(THREE);
        if (old && typeof old.dispose === 'function') { try { old.dispose(); } catch (e) { /* never drawn */ } }
        n++;
      }
    }
    counts.swapped += n;
    return n;
  }
  const onConnected = () => { try { restyle(); } catch (e) { /* the frame check tries again */ } };
  for (const c of controllers) if (typeof c.addEventListener === 'function') c.addEventListener('connected', onConnected);
  const offFrame = xr && typeof xr.on === 'function' ? xr.on('frame', () => { const n = restyle(); if (n) counts.late += n; }) : () => {};
  restyle();

  return {
    stats: () => ({ ...counts }),
    dispose() {
      for (const c of controllers) if (typeof c.removeEventListener === 'function') c.removeEventListener('connected', onConnected);
      try { offFrame(); } catch (e) { /* fine */ }
    },
  };
}
