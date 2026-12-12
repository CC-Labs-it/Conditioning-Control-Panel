/* ============================================================================
 * engine/deviceProfile.js - a lighter first sharpness on a Quest 2 (lane DESCENT, 2026-12-11).
 *
 * Tester reports this round: on a Quest 2 the Descent stopped working after about 15 minutes, and the clicks got
 * in each other's way. The Quest 2 has about half the GPU of a Quest 3, so the Descent hands the headset session
 * (engine/xr/session.js installXR({ sharp })) its own sharpness table whose FIRST choice is `softer` (the framebuffer
 * at 0.72) when the browser says it runs on a Quest 2, and the kit's `soft` (0.85) everywhere else, a Quest 3
 * included. It only moves the starting choice: the player's own pick in the headset menu (saved on the device)
 * still wins, and the scales are the kit's own. The Quest browser names the device in its user agent
 * ("... Quest 2) ..."); a browser that does not (Wolvic) keeps the kit's choice.
 * ==========================================================================*/

/** True when a user agent says it is a Quest 2 (the Quest browser writes "Quest 2" in it; never a Quest 3 or 3S). */
export function isQuest2(ua = '') {
  return /\bQuest 2\b/.test(String(ua || ''));
}

/**
 * The sharpness table for the session: the kit's scales (SHARP_SCALE) with `softer` first on a Quest 2, else null
 * (the session's own table and choice). Never lowers anything but the Quest 2's starting pick.
 */
export function sharpForDevice(ua, scales) {
  if (!isQuest2(ua) || !scales || typeof scales !== 'object' || !(Number(scales.softer) > 0)) return null;
  return { scales, fallback: 'softer' };
}
