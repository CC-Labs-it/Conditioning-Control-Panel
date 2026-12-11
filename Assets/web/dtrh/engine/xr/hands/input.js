/* ============================================================================
 * engine/xr/hands/input.js - the controller buttons, read from the WebXR
 * gamepad of each hand (VR wave 9, lane H). Pure logic, no three.js, so node
 * tests can drive it with plain objects.
 *
 * The mapping is the WebXR Gamepads Module's 'xr-standard' layout as the
 * WebXR input profiles registry gives it for the Meta Quest Touch Plus
 * controllers (packages/registry/profiles/meta/meta-quest-touch-plus.json,
 * read 2026-12-06): buttons [0] xr-standard-trigger, [1] xr-standard-squeeze,
 * [2] a placeholder (the Touch Plus has no touchpad), [3] xr-standard-thumbstick
 * (the stick press), [4] x-button on the left and a-button on the right (the
 * lower face button), [5] y-button / b-button (the upper face button), [6]
 * thumbrest, [7] menu on the left only; axes [2] and [3] are the thumbstick's
 * x and y. The Gamepads Module itself names only indices 0 to 3 and says extra
 * buttons follow "in order of decreasing importance", so 4 and 5 come from the
 * registry profile, not the spec. The trigger is not reported here: it stays
 * the select ray (session.js) and keeps popping and holding.
 *
 * Edge events only: a button held down reports pressed once and released once.
 * ==========================================================================*/

/** xr-standard button indices on the Quest Touch Plus, by the names the 'button' event uses. */
export const BUTTON_INDEX = Object.freeze({ grip: 1, stick: 3, a: 4, b: 5 });
/** The names in the order they are polled. */
export const BUTTON_NAMES = Object.freeze(['grip', 'a', 'b', 'stick']);
/** xr-standard thumbstick axes. */
export const STICK_AXES = Object.freeze({ x: 2, y: 3 });

/** True when the gamepad button at index i is down (a missing or placeholder button is never down). */
export function buttonDown(gamepad, i) {
  const bs = gamepad && gamepad.buttons;
  const b = bs && bs[i];
  return !!(b && b.pressed);
}

/** The thumbstick of a gamepad as { x, y } (a gamepad with only two axes reads them as the stick). */
export function stickOf(gamepad, out = { x: 0, y: 0 }) {
  const ax = (gamepad && gamepad.axes) || [];
  if (ax.length >= 4) { out.x = +ax[STICK_AXES.x] || 0; out.y = +ax[STICK_AXES.y] || 0; }
  else { out.x = +ax[0] || 0; out.y = +ax[1] || 0; }
  return out;
}

/**
 * createButtonEdges() -> { poll(hand, gamepad, emit), forget(hand), reset(), isDown(hand, name) }
 * poll reads one hand's gamepad and calls emit({ hand, name, pressed }) for each button whose state changed
 * since that hand was last polled. A hand seen for the first time with a button already down reports it as
 * a press (the controller woke up with it held), and forget() drops a hand without reporting releases.
 */
export function createButtonEdges() {
  const state = new Map();   // hand -> { grip, a, b, stick } booleans
  function poll(hand, gamepad, emit) {
    if (!hand || !gamepad) return 0;
    let s = state.get(hand);
    if (!s) { s = { grip: false, a: false, b: false, stick: false }; state.set(hand, s); }
    let n = 0;
    for (const name of BUTTON_NAMES) {
      const down = buttonDown(gamepad, BUTTON_INDEX[name]);
      if (down === s[name]) continue;
      s[name] = down;
      n++;
      if (emit) emit({ hand, name, pressed: down });
    }
    return n;
  }
  return {
    poll,
    forget(hand) { state.delete(hand); },
    reset() { state.clear(); },
    isDown(hand, name) { const s = state.get(hand); return !!(s && s[name]); },
  };
}

/**
 * A stick turned into steps: one push past `on` is one step, holding repeats after `delay` then every
 * `repeat` seconds, and it re-arms once the stick falls under `off` (hysteresis), the session's own
 * speed-stick rule. step(value, dt) returns -1, 0 or +1.
 */
export function createStepper({ on = 0.6, off = 0.3, delay = 0.4, repeat = 0.3 } = {}) {
  let dir = 0, t = 0;
  return {
    step(v, dt) {
      let want = dir;
      if (v >= on) want = 1;
      else if (v <= -on) want = -1;
      else if (Math.abs(v) < off || Math.sign(v) !== dir) want = 0;
      if (want !== dir) {
        dir = want;
        if (dir !== 0) { t = delay; return dir; }
        return 0;
      }
      if (dir !== 0) {
        t -= dt;
        if (t <= 0) { t = repeat; return dir; }
      }
      return 0;
    },
    reset() { dir = 0; t = 0; },
  };
}
