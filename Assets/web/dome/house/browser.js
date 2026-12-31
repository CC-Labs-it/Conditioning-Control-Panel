/* ============================================================================
 * dome/house/browser.js - which browser the headset page runs in, for the
 * one-time cards before a video from the CCP app (lane HSUX, owner
 * 2026-12-10: "yes add them"; house/bridgeDoor.js shows the cards).
 *
 * The cards show only the steps that browser really asks for, in its own words:
 *   - the local network card only where the Local Network Access permission
 *     exists (the Permissions API answers 'local-network-access'; that is read
 *     live by core/bridge.js permission(), not from the user agent);
 *   - the certificate card names that browser's buttons: Chromium (Meta Quest
 *     Browser, Pico Browser, Chrome on Android XR and on the PC) "Advanced,
 *     then Proceed", Edge "Advanced, then Continue", Gecko (Wolvic, Firefox)
 *     "Advanced, then Accept the Risk and Continue", Safari on visionOS "Show
 *     Details, then visit this website, then Visit Website", and the plain
 *     "the button that lets you continue" when unsure;
 *   - PC VR (the page runs in a browser on the PC itself, the headset on a
 *     cable or Link): the cards say the warning shows in the browser window on
 *     the PC's screen.
 * Safari on visionOS reports a Mac user agent; a Mac user agent with touch
 * points or WebXR is read as visionOS (no Mac browser has either).
 * Pure: node tests feed it real user agent strings.
 * ==========================================================================*/

/** PROPOSAL (lane HSUX, waiting on the owner): the certificate warning's buttons, per browser engine. */
export const CERT_STEPS = Object.freeze({
  chromium: 'Press Advanced, then Proceed',
  edge: 'Press Advanced, then Continue',
  gecko: 'Press Advanced, then Accept the Risk and Continue',
  safari: 'Press Show Details, then visit this website, then Visit Website',
  unknown: 'Press the button that lets you continue to the page of your PC',
});
/** PROPOSAL: the extra line on a card when the page runs on the PC itself (PC VR). */
export const PC_NOTE = 'This page runs on your PC, so this step shows in the browser window on the screen of your PC.';

/**
 * browserOf(userAgent, { touchPoints, xr }) -> { id, engine, pc }
 *   id: quest | pico | wolvic | androidxr | chrome-android | visionos | pc-chrome | pc-edge | pc-firefox | other
 *   engine: chromium | edge | gecko | safari | unknown (the key of CERT_STEPS); pc: the page runs on a desktop computer
 */
export function browserOf(userAgent = '', { touchPoints = 0, xr = false } = {}) {
  const ua = String(userAgent || '');
  const b = (id, engine, pc = false) => Object.freeze({ id, engine, pc });
  if (/OculusBrowser/i.test(ua)) return b('quest', 'chromium');
  if (/PicoBrowser/i.test(ua)) return b('pico', 'chromium');
  if (/Wolvic/i.test(ua)) return b('wolvic', 'gecko');
  if (/Android/i.test(ua)) {
    if (/Firefox\//.test(ua)) return b('other', 'gecko');
    if (/Chrome\//.test(ua)) return b(/Android XR|SM-I610/i.test(ua) ? 'androidxr' : 'chrome-android', 'chromium');
    return b('other', 'unknown');
  }
  if (/Macintosh/i.test(ua) && /Safari\//.test(ua) && !/Chrome\/|Firefox\//.test(ua)) {
    return (touchPoints > 0 || xr) ? b('visionos', 'safari') : b('other', 'safari', true);
  }
  if (/Windows NT|X11; Linux|Macintosh|CrOS/i.test(ua)) {
    if (/Edg\//.test(ua)) return b('pc-edge', 'edge', true);
    if (/Firefox\//.test(ua)) return b('pc-firefox', 'gecko', true);
    if (/Chrome\//.test(ua)) return b('pc-chrome', 'chromium', true);
    return b('other', 'unknown', true);
  }
  return b('other', 'unknown');
}

/** The browser this page runs in (navigator), or an unknown one in node. */
export function currentBrowser(nav = (typeof navigator !== 'undefined' ? navigator : null)) {
  if (!nav) return browserOf('');
  return browserOf(nav.userAgent || '', { touchPoints: Number(nav.maxTouchPoints) || 0, xr: !!nav.xr });
}

/** The certificate card's steps for a browser: "Press Advanced, then Proceed". */
export const certStepsOf = (br) => CERT_STEPS[(br && br.engine) || 'unknown'] || CERT_STEPS.unknown;
