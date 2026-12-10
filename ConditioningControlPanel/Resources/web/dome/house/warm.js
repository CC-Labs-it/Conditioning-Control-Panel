/* ============================================================================
 * dome/house/warm.js - what the first frame in the headset would otherwise
 * compile, made ahead (lane DOORS, pass 15, 2026-12-10).
 *
 * Measured in the emulated headset: the first frame after Enter VR linked one
 * shader program inside the frame, the one of the controllers' ray lines. The
 * kit makes a ray line when a controller connects
 * (dtrh/engine/xr/session.js, the 'connected' listener), which is only ever in
 * the headset, so the scene compile the house runs before VR (main.js
 * warmScene) never saw that material. A hidden line wearing the same material
 * sits in the scene from the start: warmScene links its program on the flat
 * page, and while the line lives the program stays linked, so a controller
 * that connects again later (after the headset slept) links nothing either.
 *
 * Lane RAYHUM (pass 16): the dome draws the kit's line in its own dashed
 * material (dome/core/rays.js swaps it in on 'connected', before the line is
 * ever drawn), so the twin wears that material now, and the kit's own solid
 * material is never linked in the dome.
 *
 *   scene.add(warmRayLine(THREE))
 * ==========================================================================*/

import { rayMaterial } from '../core/rays.js';

export function warmRayLine(THREE) {
  const g = new THREE.BufferGeometry().setFromPoints([new THREE.Vector3(0, 0, 0), new THREE.Vector3(0, 0, -1)]);
  const line = new THREE.Line(g, rayMaterial(THREE));
  line.name = 'house-warm-ray';
  line.visible = false;
  line.frustumCulled = false;
  return line;
}
