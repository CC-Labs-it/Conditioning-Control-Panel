/* ============================================================================
 * engine/xr/audio/whisper.js - the whisper's path round the head (VR wave 9).
 *
 * A drift line starts beside one ear, WHISPER.radiusM out, and moves slowly
 * round BEHIND the head to the other ear over the line's length; the next line
 * starts at the ear the last one ended at and travels back. The path is laid
 * in the frame of the head's facing (yaw only) at the moment the line starts
 * and centred on the head's position every frame, so the whisper stays close
 * while the player moves but turning the head turns the world, not the voice
 * (head-locked stereo is what Meta's guidance says to avoid).
 *
 * pose is the space's live head pose (engine/xr/audio/space.js `pose`, rig
 * space). Pure and allocation free per frame.
 * ==========================================================================*/

export const WHISPER = Object.freeze({
  radiusM: 0.35,       // the brief's 30 to 40 cm
  dropM: 0.02,         // a touch under ear height
  lineS: 4.5,          // the travel time when the line's own length is unknown (the live drift chain)
  minLineS: 1.5,
});

const smooth = (u) => { const x = u < 0 ? 0 : u > 1 ? 1 : u; return x * x * (3 - 2 * x); };

export function createWhisperPath(pose, opts = {}) {
  const r = opts.radiusM == null ? WHISPER.radiusM : opts.radiusM;
  const drop = opts.dropM == null ? WHISPER.dropM : opts.dropM;
  const st = { side: 1, t: 1e9, lineS: WHISPER.lineS, fx: 0, fz: -1, lines: 0 };

  /** A new line: flip the starting ear and take the head's facing now as the path's frame. */
  function newLine(lineS) {
    st.side = -st.side;
    st.t = 0;
    st.lineS = Math.max(WHISPER.minLineS, Number(lineS) || WHISPER.lineS);
    const l = Math.hypot(pose.fx, pose.fz);
    if (l > 0.05) { st.fx = pose.fx / l; st.fz = pose.fz / l; }
    st.lines++;
  }
  function tick(dt) { st.t += Math.max(0, Number(dt) || 0); }
  /** The angle from the facing, radians, + to the right: -pi/2 is the left ear, +-pi behind, +pi/2 the right ear. */
  function angle() {
    const u = smooth(st.t / st.lineS);
    return st.side * (Math.PI / 2 + Math.PI * u);
  }
  /** The whisper's rig-space point now, into out. */
  function point(out) {
    const th = angle();
    const s = Math.sin(th), c = Math.cos(th);
    const rx = -st.fz, rz = st.fx;   // right of the facing, level
    out.x = pose.x + r * (s * rx + c * st.fx);
    out.y = pose.y - drop;
    out.z = pose.z + r * (s * rz + c * st.fz);
    return out;
  }
  return { newLine, tick, point, angle, get side() { return st.side; }, get lines() { return st.lines; }, get t() { return st.t; } };
}
