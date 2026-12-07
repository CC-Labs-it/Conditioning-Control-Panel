/* ============================================================================
 * engine/xr/warm.js - compile the headset's shader programs before they are needed (VR wave 12, lane A).
 *
 * A Quest 3S admin: "Some small stuttering when the e-stim goes off and the screen is really busy." Measured in the
 * emulator (tmp-12/a, the estim probe): the first e-stim of a session compiles three programs inside one frame (the
 * tunnel's lightning line from engine/fx.js strike(), and the additive ribbon and spark draws of the headset's field
 * fx, which stay hidden until the first bolt), and later strikes compile the lightning program again, because each
 * bolt makes its own LineBasicMaterial and disposing the last one releases the program, so the next strike builds it
 * afresh. three waits for the compile inside the frame (it reads the link status and the logs), which is the hitch.
 *
 * warmScene() runs once, a few frames into a session, under the entry fade (session.js):
 *  - it adds a KEEPER, a hidden line wearing a strike's material settings, which holds that program in three's cache
 *    for the whole session, so no strike compiles it again;
 *  - it hands the scene to renderer.compile, which (three r169) builds the program of every material in the scene,
 *    hidden objects included, without drawing anything.
 * release() takes the keeper away at the session's end. Nothing here runs outside a headset session: only
 * engine/xr/session.js calls it, and that file is never loaded inside the desktop app.
 * ==========================================================================*/

/** The strike's material settings (engine/fx.js strike(): the colour and opacity do not change the program). */
export const STRIKE_KEEPER = Object.freeze({ transparent: true, opacity: 1, depthWrite: false, blending: 'additive' });

/** One keeper line for the strike program, hidden; add it to the scene the strikes use. */
export function strikeKeeper(THREE) {
  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.BufferAttribute(new Float32Array([0, 0, 0, 0, 0, -1]), 3));
  const mat = new THREE.LineBasicMaterial({ color: 0xffffff, transparent: STRIKE_KEEPER.transparent, opacity: STRIKE_KEEPER.opacity,
    blending: THREE.AdditiveBlending, depthWrite: STRIKE_KEEPER.depthWrite });
  const line = new THREE.Line(geo, mat);
  line.name = 'xr-warm-strike-keeper';
  line.frustumCulled = false;
  line.visible = false;
  return line;
}

/**
 * warmScene({ THREE, renderer, scene, camera, keeper? }) -> { compiled, materials, programsBefore, programsAfter, ms, keeper, release() }
 * keeper: an existing keeper to reuse (a second warm in the same session); otherwise one is made and added.
 */
export function warmScene({ THREE, renderer, scene, camera, keeper = null,
  now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now()) } = {}) {
  const t0 = now();
  const info = renderer && renderer.info;
  const programsBefore = info && info.programs ? info.programs.length : null;
  const k = keeper || strikeKeeper(THREE);
  if (!k.parent) scene.add(k);
  let compiled = false, materials = 0;
  try {
    if (renderer && typeof renderer.compile === 'function') {
      const set = renderer.compile(scene, camera);
      materials = set && typeof set.size === 'number' ? set.size : 0;
      compiled = true;
    }
  } catch (e) {
    compiled = false;
  }
  const programsAfter = info && info.programs ? info.programs.length : null;
  let released = false;
  return {
    compiled, materials, programsBefore, programsAfter, ms: Math.round((now() - t0) * 10) / 10, keeper: k,
    release() {
      if (released) return;
      released = true;
      if (k.parent) k.parent.remove(k);
      k.geometry.dispose(); k.material.dispose();
    },
  };
}
