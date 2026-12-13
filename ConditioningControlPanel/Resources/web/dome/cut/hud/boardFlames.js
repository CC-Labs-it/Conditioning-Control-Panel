/* ============================================================================
 * dome/cut/hud/boardFlames.js - the board's flames at x7 and x8 as tongues
 * that rise above the plate (pass 27, lane CHAIN, handed to lane STREAK, who
 * owns hud/board.js and mounts this with the lines at the foot of this note).
 *
 * The flames behind the board's tiles "read as a dim pink band": they are
 * painted in the plate's own shader, normal blended and capped at the room's
 * luminance, so over a bright dome they are a soft smear. Here they are
 * SHAPES: a row of tongues standing on the plate's top edge (show/tongues.js,
 * the same tongues that ring the floor in a Rush), each with a pale gold
 * heart, a hot rose body and a dark edge, drawn premultiplied so they read
 * over any picture. They stand above the plate, which hangs above the video,
 * so they never cross it.
 *
 * THE PERFORMANCE LAW: one draw while the board burns (x6 and up, or a Rush),
 * none below that; no texture; nothing written in a frame but four uniforms.
 * Comfort: the board already eases its flame (0.3 s or more) and holds its
 * clock at low motion; this follows both.
 *
 * Mounting (hud/board.js, lane STREAK):
 *   import { createBoardFlames } from './boardFlames.js';
 *   // in createBoard, after group.add(plate):
 *   const tongues = createBoardFlames({ THREE, parent: group, renderOrder: renderOrder - 1, read: () => flameView });
 *   // in frame(), after st.flame and st.time are stepped (flameView is one object kept by the board):
 *   flameView.flame = st.flame; flameView.time = st.time; flameView.alpha = U.uAlpha.value; tongues.frame();
 *   // and the plate's own painted flames go: the shader's `if (uFlame > 0.01 ...)` block, or U.uFlame.value = 0.
 * ==========================================================================*/

import { createTongues, tongueSeed } from '../show/tongues.js';

const DEG = Math.PI / 180;
const MPD = 2 * Math.tan(DEG / 2);   // metres a degree spans at 1 m (hud/board.js' own measure)

export const BOARD_FLAMES = Object.freeze({
  n: 30,                       // tongues along the plate's top
  segs: 6,
  wDeg: 12.6,                  // the row's width (the plate is 14 wide)
  baseDeg: 2.45,               // their roots over the board's middle: just under the plate's top edge (2.85)
  tallDeg: 6.6,                // the tallest tongue's height at the board's full flame (x8, or a Rush): well over the plate
  fullDeg: 4.8,                // the board's own flame number at full (BOARD.flameDeg[4]); 3.4 at x6-7
  halfWDeg: Object.freeze([0.3, 0.52]),   // slender; wider than half the gap to the next (0.42), so the roots meet
  hVar: Object.freeze([0.5, 1]),
  endK: 0.45,                  // the tongues at the plate's two ends are this share as tall
  backM: 0.002,                // behind the plate (metres at 1 m)
  colours: Object.freeze({ core: [255, 240, 200], body: [255, 52, 116], tip: [222, 46, 160], ink: [36, 4, 22] }),
});

/**
 * createBoardFlames({ THREE, parent, read, renderOrder }) -> { mesh, frame(), uniforms, stats(), dispose() }
 * parent: the board's group (a metre from the eye in its own units; the board scales it to its distance).
 * read: () => { flame (the board's flame, degrees, 0 .. BOARD.flameDeg[4]), time (the board's own clock, held at low
 * motion), alpha (the board's strength 0..1) }; frame() reads it once.
 */
export function createBoardFlames({ THREE, parent = null, read = null, renderOrder = 60 } = {}) {
  const B = BOARD_FLAMES;
  const T = createTongues({ THREE, count: B.n, segs: B.segs, name: 'cut-hud-board-flames', renderOrder });
  const root = { x: 0, y: 0, z: 0 }, right = { x: 0, y: 0, z: 0 }, up = { x: 0, y: 0, z: 0 };
  for (let i = 0; i < B.n; i++) {
    const s = tongueSeed(i, 61), s2 = tongueSeed(i, 17);
    const u = (i + 0.5 + (s2 - 0.5) * 0.5) / B.n;   // 0..1 along the plate
    const xDeg = (u - 0.5) * B.wDeg;
    const end = 1 - (1 - B.endK) * Math.pow(Math.abs(u - 0.5) * 2, 2.2);
    root.x = xDeg * MPD; root.y = B.baseDeg * MPD; root.z = -B.backM;
    right.x = (B.halfWDeg[0] + (B.halfWDeg[1] - B.halfWDeg[0]) * (0.75 * s + 0.25 * s2)) * MPD; right.y = 0; right.z = 0;   // the taller the wider
    up.x = 0; up.y = B.tallDeg * (B.hVar[0] + (B.hVar[1] - B.hVar[0]) * s) * end * MPD; up.z = 0;
    T.put(i, root, right, up, s);
  }
  T.done();
  const U = T.U;
  const set = (u, c) => u.value.setRGB(c[0] / 255, c[1] / 255, c[2] / 255, THREE.SRGBColorSpace);
  set(U.uCore, B.colours.core); set(U.uBody, B.colours.body); set(U.uTip, B.colours.tip); set(U.uInk, B.colours.ink);
  if (parent) parent.add(T.mesh);
  T.show(false);

  function frame() {
    const v = typeof read === 'function' ? read() : null;
    const flame = v ? Math.max(0, Number(v.flame) || 0) : 0, alpha = v ? Math.max(0, Math.min(1, Number(v.alpha) || 0)) : 0;
    const k = Math.min(1, flame / B.fullDeg);
    if (!T.show(k > 0.01 && alpha > 0.01)) return false;
    U.uK.value = k; U.uA.value = alpha; U.uTime.value = v ? Number(v.time) || 0 : 0;
    return true;
  }

  return { mesh: T.mesh, frame, uniforms: U, stats: () => T.stats(), dispose() { T.dispose(); } };
}
