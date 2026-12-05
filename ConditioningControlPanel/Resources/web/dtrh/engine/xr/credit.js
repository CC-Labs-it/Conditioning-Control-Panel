/* ============================================================================
 * engine/xr/credit.js - the "via Scrolller" mark in the headset (VR wave 3).
 *
 * Owner rule (2026-10-17): wherever a Scrolller picture is on screen the player
 * can see it came "via Scrolller". The page's one mark (shared/sourceCredit.js)
 * is DOM, and in an immersive session only the WebGL canvas reaches the eyes,
 * so this module draws the same words in the world: one small line in
 * xr.headLocked, low in the view and a little left of centre (the DOM mark sits
 * bottom-left), under the HUD's lowest row, never in the line of sight.
 *
 * It follows the DOM mark's own clock rather than keeping a second one: every
 * session frame it asks sourceCredit.visible(), which is true while a Scrolller
 * picture was acquired for the screen in the last 12 seconds or a surface holds
 * the mark, and false otherwise. So the two marks rise and fall together, and the
 * headset line can never be up while no Scrolller picture is in the scene for
 * longer than the DOM mark would be.
 *
 * Calm, as everything in this game: opacity only, eased over 300 ms in and out
 * (the app's Gentle Visuals floor), 75 % at most like the DOM mark, no glow, no
 * pulse, never a ray target. The text uses the wave 1 kit (engine/xr/ui) at its
 * 'small' step, 1.1 degrees of view, the kit's smallest legible size.
 *
 * Loaded only by the web stand-in (webhost/host.js) when its manifest carried a
 * Scrolller entry; the desktop app never imports it.
 * ==========================================================================*/

import { sourceCredit, CREDIT_TEXT } from '../../shared/sourceCredit.js';

export const CREDIT_LAYOUT = Object.freeze({ az: -8, el: -37, distanceM: 1.0 });
export const CREDIT_FADE_MS = 300;
export const CREDIT_OPACITY = 0.75;

/**
 * createXrCredit({ THREE, kit, credit?, createCanvas? }) -> { mount(parent), unmount(), tick(dt), state() }
 * `credit` is anything with visible() (the page's sourceCredit by default).
 */
export function createXrCredit({ THREE, kit, credit = sourceCredit, createCanvas } = {}) {
  const T = kit.textPx('small');
  const W = Math.round(T * 7.5);
  const H = Math.round(T * 1.6);
  let panel = null;
  let line = null;
  let opacity = 0;
  let shownFrames = 0;

  function mount(parent) {
    if (panel || !parent) return;
    panel = kit.createPanel({ THREE, width: W, height: H, name: 'xr-credit', background: null, overlay: true,
      ...(createCanvas ? { createCanvas } : {}) });
    line = panel.add(kit.text({ x: 0, y: 0, w: W, h: H, text: CREDIT_TEXT, size: 'small', weight: 500, color: '#fff',
      align: 'center', letterSpacing: 0.02 }));
    panel.placeAt(CREDIT_LAYOUT);
    opacity = 0;
    panel.setOpacity(0);
    panel.update(0);
    parent.add(panel.mesh);
  }

  function unmount() {
    if (!panel) return;
    panel.dispose();
    panel = null;
    line = null;
    opacity = 0;
  }

  /** One session frame: ease toward the DOM mark's state. dt in seconds. */
  function tick(dt) {
    if (!panel) return;
    let want = false;
    try { want = !!credit.visible(); } catch (e) { want = false; }
    const target = want ? CREDIT_OPACITY : 0;
    const step = (Math.max(0, Number(dt) || 0) * 1000 / CREDIT_FADE_MS) * CREDIT_OPACITY;
    if (opacity < target) opacity = Math.min(target, opacity + step);
    else if (opacity > target) opacity = Math.max(target, opacity - step);
    panel.setOpacity(opacity);
    if (opacity > 0) shownFrames++;
  }

  return {
    mount, unmount, tick,
    get panel() { return panel; },
    get line() { return line; },
    state: () => ({ mounted: !!panel, opacity, shownFrames }),
  };
}

/** Wire a session (engine/xr/session.js contract): mount on 'start', tick on 'frame', free everything on 'end'. */
export function installXrCredit({ THREE, kit, xr, credit, createCanvas } = {}) {
  if (!xr || typeof xr.on !== 'function') return null;
  const mark = createXrCredit({ THREE, kit, credit, createCanvas });
  let offFrame = null;
  const onStart = () => {
    mark.mount(xr.headLocked);
    if (!offFrame) offFrame = xr.on('frame', (dt) => mark.tick(dt));
  };
  const onEnd = () => {
    if (offFrame) { try { offFrame(); } catch (e) { /* ignore */ } offFrame = null; }
    mark.unmount();
  };
  const offStart = xr.on('start', onStart);
  const offEnd = xr.on('end', onEnd);
  if (xr.presenting) onStart();
  return {
    mark,
    state: () => mark.state(),
    dispose() {
      onEnd();
      for (const off of [offStart, offEnd]) { try { if (typeof off === 'function') off(); } catch (e) { /* ignore */ } }
    },
  };
}

let installed = null;
/** Bring in three, the session and the kit, then wait for 'start'. Safe to call more than once. */
export function autoInstall() {
  if (installed) return installed;
  installed = (async () => {
    const [THREE, session, kit] = await Promise.all([
      import('three'),
      import('./session.js'),
      import('./ui/index.js'),
    ]);
    const xr = session && session.xr;
    if (!xr) return null;
    return installXrCredit({ THREE, kit, xr });
  })().catch(() => null);
  return installed;
}
