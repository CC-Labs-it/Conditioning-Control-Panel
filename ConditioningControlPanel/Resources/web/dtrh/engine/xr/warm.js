/* ============================================================================
 * engine/xr/warm.js - compile the headset's shader programs before they are needed (VR wave 12, lane A).
 *
 * A Quest 3S admin: "Some small stuttering when the e-stim goes off and the screen is really busy." Measured in the
 * emulator (tmp-12/a, the estim probe): the first e-stim of a session links three programs inside one frame (the
 * tunnel's lightning line from engine/fx.js strike(), and the two additive ribbon and spark draws of the headset's
 * field fx, which stay hidden until the first bolt), and every later strike links the lightning program again,
 * because each bolt makes its own LineBasicMaterial and disposing the last one releases the program, so the next
 * strike compiles it afresh. Compiling is a synchronous wait inside the frame (three reads the link status and the
 * logs), which is the hitch.
 *
 * warmScene() runs once, a few frames into a session (after every 'start' listener has mounted its meshes), under
 * the entry fade:
 *  - it adds a KEEPER: a hidden line wearing the same material settings as a strike (engine/fx.js), which holds that
 *    program in three's cache for the whole session, so no strike compiles it again;
 *  - it compiles every material in the scene, hidden meshes included (each hidden one is made visible only for the
 *    synchronous compile call and put straight back, so nothing ever draws it).
 * release() takes the keeper away again at the session's end. Nothing here runs outside a headset session: only
 * engine/xr/session.js calls it, and that file is never loaded inside the desktop app.
 * ==========================================================================*/

/** The strike's material settings (engine/fx.js strike(): the colour and opacity do not change the program). */
export const STRIKE_KEEPER = Object.freeze({ transparent: true, opacity: 1, depthWrite: false, blending: 'additive' });

/**
 * warmScene({ THREE, renderer, scene, camera }) -> { compiled, hiddenWarmed, programsBefore, programsAfter, ms, release() }
 */
export function warmScene({ THREE, renderer, scene, camera, now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now()) } = {}) {
  const t0 = now();
  const info = renderer && renderer.info;
  const programsBefore = info && info.programs ? info.programs.length : null;
  // the keeper: a two-point line, hidden, never drawn
  const geo = new THREE.BufferGeometry();
  geo.setAttribute('position', new THREE.BufferAttribute(new Float32Array([0, 0, 0, 0, 0, -1]), 3));
  const mat = new THREE.LineBasicMaterial({ color: 0xffffff, transparent: STRIKE_KEEPER.transparent, opacity: STRIKE_KEEPER.opacity,
    blending: THREE.AdditiveBlending, depthWrite: STRIKE_KEEPER.depthWrite });
  const keeper = new THREE.Line(geo, mat);
  keeper.name = 'xr-warm-strike-keeper';
  keeper.frustumCulled = false;
  keeper.visible = false;
  scene.add(keeper);

  // every hidden object whose parents are shown, made visible for the compile call only; never a light, whose count
  // is part of every program's key (a hidden light counted here would compile programs no frame ever asks for)
  const flipped = [];
  const walk = (o, parentShown) => {
    if (!parentShown || o.isLight) return;
    if (o.visible === false) { o.visible = true; flipped.push(o); }
    const ch = o.children;
    for (let i = 0; i < ch.length; i++) walk(ch[i], true);
  };
  let compiled = false;
  try {
    walk(scene, true);
    if (renderer && typeof renderer.compile === 'function') { renderer.compile(scene, camera); compiled = true; }
  } catch (e) {
    compiled = false;
  } finally {
    for (let i = 0; i < flipped.length; i++) flipped[i].visible = false;
  }
  const programsAfter = info && info.programs ? info.programs.length : null;
  let released = false;
  return {
    compiled, hiddenWarmed: flipped.length, programsBefore, programsAfter, ms: Math.round((now() - t0) * 10) / 10,
    keeper,
    release() {
      if (released) return;
      released = true;
      if (keeper.parent) keeper.parent.remove(keeper);
      geo.dispose(); mat.dispose();
    },
  };
}
