/* ui/press-feel.js - round ten (owner: "if I spam it i dont see the rapid clicks on time"). The main button's pressed look
 * (#btn.down) went on at the finger going down and came off 90 ms later on a timer, so at 12 presses a second (83 ms
 * apart) it never came off: a burst read as one long hold. Now it comes off when the finger lifts, held at least
 * PRESS_MIN_MS so a quick tap still shows; with no finger to lift (keyboard, auto) the 90 ms timer stays. */
export const PRESS_MIN_MS = 40;
export const PRESS_TIMER_MS = 90;
/** How long after the finger lifts the pressed look comes off. downAt and upAt on one clock (ms). */
export const pressUpDelay = (downAt, upAt, min = PRESS_MIN_MS) => (Number.isFinite(downAt) && Number.isFinite(upAt) ? Math.max(0, Math.round(downAt + min - upAt)) : 0);
