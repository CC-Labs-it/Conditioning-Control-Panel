/* ============================================================================
 * dome/onboard/welcome.js - the welcome card in the headset (wave 9, step 3).
 *
 * One card on the kit's createPanel that names the five controls: look to
 * watch, trigger pins, stick swaps, A opens the menu, and (wave 10) both
 * grips held leave. It opens when the
 * title's hold lets go (dome/onboard/title.js), so right after the niche pick
 * on a first visit and after the hold for a returning player who has never
 * seen it, and only once per device: the first showing is kept under
 * WELCOME_KEY in localStorage. The menu's "How it works" row shows it again
 * (replay(), whatever the key says). Any button press closes it.
 *
 * The look is the Descent's own: the Warren modal card (engine/xr/warren
 * look.js modal, introTitle, introText) that the niche card wears too, with
 * each control's name on a monospace chip as the Descent's intro card draws
 * its verbs (game/xrWarren.js layoutModal, which lives inside the Descent's
 * Warren and is not exported, so its look tokens are reused here rather than
 * the function). Nothing in the shared kit is changed.
 *
 * It sits in the rig facing the way the head faced when it opened, a little
 * above straight ahead at 1.4 m, drawn over everything (renderOrder 1010, no
 * depth test), never a ray target. Opacity only, over 300 ms.
 * ==========================================================================*/

export const WELCOME_KEY = 'dome.welcome.v1';
export const WELCOME_COPY = Object.freeze({
  title: 'how the hypnodrome works',
  rules: Object.freeze([
    Object.freeze({ verb: 'look', text: 'look at a picture to watch it' }),
    Object.freeze({ verb: 'trigger', text: 'the trigger pins the one you watch' }),
    Object.freeze({ verb: 'stick', text: 'the stick swaps it for the next one' }),
    Object.freeze({ verb: 'A', text: 'A opens the menu' }),
    Object.freeze({ verb: 'grips', text: 'hold both grips to leave' }),   // wave 10: the way out, said once
  ]),
  foot: 'any button closes this',
});
export const WELCOME = Object.freeze({ az: 0, el: 2, distanceM: 1.4, fadeS: 0.3, renderOrder: 1010, W: 1900, graceS: 0.25 });

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
const smooth = (u) => { const x = clamp01(u); return x * x * (3 - 2 * x); };

/** Has this device seen the card. Any storage fault reads as seen, so a broken store never shows it every time. */
export function welcomeSeen(storage) {
  if (!storage) return false;
  try { return storage.getItem(WELCOME_KEY) === '1'; } catch (e) { return true; }
}
function markSeen(storage) { try { if (storage) storage.setItem(WELCOME_KEY, '1'); } catch (e) { /* the session keeps it */ } }

/** The card: the Warren modal plate, the title, one row per control (a verb chip and a line), the foot line. */
export function buildWelcomePanel({ THREE, kit, WR, createCanvas = null } = {}) {
  const L = WR.WARREN_LOOK;
  const { CSS_PX } = kit;
  const T = kit.textPx;
  const px = (css) => Math.round(css * CSS_PX);
  const W = WELCOME.W;
  const PADX = px(24), PADY = px(20);
  const titleH = Math.round(T('title') * 1.6);
  const rowH = Math.round(T('body') * 1.9);
  const footH = Math.round(T('small') * 1.8);
  const H = PADY + titleH + px(6) + WELCOME_COPY.rules.length * rowH + px(8) + footH + PADY;
  const chipW = Math.round(T('small') * 5.4);
  const chipH = Math.round(T('small') * 1.5);
  const panel = kit.createPanel({ THREE, width: W, height: H, name: 'dome-welcome', background: null, overlay: true,
    renderOrder: WELCOME.renderOrder, ...(createCanvas ? { createCanvas } : {}) });
  const body = panel.add(kit.paint({ x: 0, y: 0, w: W, h: H, key: 'welcome', draw: (c) => {
    kit.plate(c, 0, 0, W, H, { radius: L.modal.radius * CSS_PX, fill: L.modal.bg, ring: L.modal.ring, ringWidth: L.modal.ringW * CSS_PX });
    WR.drawLine(c, WELCOME_COPY.title, W / 2, PADY + titleH / 2, { px: T('title'), weight: 800, color: L.introTitle.color,
      glow: L.introTitle.glow, glowBlur: 18 * CSS_PX, align: 'center', maxW: W - PADX * 2 });
    let y = PADY + titleH + px(6);
    for (const r of WELCOME_COPY.rules) {
      const cy = y + rowH / 2;
      kit.plate(c, PADX, cy - chipH / 2, chipW, chipH, { radius: 6 * CSS_PX, fill: 'rgba(232,67,147,0.2)', ring: 'rgba(232,67,147,0.6)', ringWidth: 1 * CSS_PX });
      WR.drawLine(c, r.verb, PADX + chipW / 2, cy, { px: T('small'), weight: 700, family: WR.MONO, color: '#ff9fcf', align: 'center', maxW: chipW - px(8) });
      WR.drawLine(c, r.text, PADX + chipW + px(14), cy, { px: T('body'), weight: 500, color: L.introText.bold, maxW: W - PADX * 2 - chipW - px(14) });
      y += rowH;
    }
    WR.drawLine(c, WELCOME_COPY.foot, W / 2, y + px(8) + footH / 2, { px: T('small'), weight: 500, italic: true,
      color: L.introSub.color, alpha: L.introSub.alpha, align: 'center', maxW: W - PADX * 2 });
  } }));
  body.hit = () => null;
  return { panel, height: H };
}

/**
 * mountWelcome({ THREE, kit, WR, xr, dome, storage?, now?, createCanvas? })
 * -> { maybeShow(why), replay(), close(), get isOpen, get seen, stats(), dispose() }
 */
export function mountWelcome({ THREE, kit, WR, xr, dome, storage = (typeof localStorage !== 'undefined' ? localStorage : null),
  now = () => (typeof performance !== 'undefined' ? performance.now() / 1000 : 0), createCanvas = null } = {}) {
  const root = THREE ? new THREE.Group() : null;
  if (root) root.name = 'dome-welcome-root';
  let built = null, alpha = 0, isOpen = false, openedAt = 0, why = null;
  const counts = { shown: 0, replays: 0, closedByPress: 0 };
  const offs = [];

  function show(reason) {
    if (!xr || !xr.presenting || !THREE || (dome && dome.surfacing)) return false;
    if (!built) { built = buildWelcomePanel({ THREE, kit, WR, createCanvas }); built.panel.setOpacity(0); root.add(built.panel.mesh); }
    if (!root.parent) (xr.rig || xr.rigLocked).add(root);
    const h = xr.head;
    const f = new THREE.Vector3(0, 0, -1).applyQuaternion(h.quaternion);
    let yaw = Math.atan2(-f.x, -f.z);
    if (!isFinite(yaw)) yaw = 0;
    root.position.copy(h.position);
    root.rotation.set(0, yaw, 0);
    built.panel.placeAt({ az: WELCOME.az, el: WELCOME.el, distanceM: WELCOME.distanceM });
    isOpen = true; openedAt = now(); why = reason;
    counts.shown++;
    markSeen(storage);
    return true;
  }
  function close() { isOpen = false; }

  if (dome && typeof dome.on === 'function') {
    // any press closes it (a press in the first moment after it opened is the one that asked for it: kept)
    offs.push(dome.on('button', (e) => {
      if (!isOpen || !e || !e.pressed) return;
      if (now() - openedAt < WELCOME.graceS) return;
      counts.closedByPress++;
      close();
    }));
    offs.push(dome.on('surface', () => close()));
  }
  if (xr && typeof xr.on === 'function') {
    offs.push(xr.on('frame', (dt) => {
      if (!built) return;
      const s = Math.max(0, Math.min(0.1, Number(dt) || 0));
      const want = isOpen ? 1 : 0;
      if (alpha !== want) alpha = want > alpha ? Math.min(1, alpha + s / WELCOME.fadeS) : Math.max(0, alpha - s / WELCOME.fadeS);
      built.panel.setOpacity(smooth(alpha));
      if (built.panel.mesh.visible) built.panel.update(typeof performance !== 'undefined' ? performance.now() : 0);
      if (alpha <= 0 && !isOpen && root.parent) root.parent.remove(root);
    }));
    offs.push(xr.on('end', () => { isOpen = false; alpha = 0; if (built) built.panel.setOpacity(0); if (root && root.parent) root.parent.remove(root); }));
  }

  const api = {
    /** The hold let go: show it if this device has never seen it. */
    maybeShow(reason = 'hold') { return welcomeSeen(storage) ? false : show(reason); },
    /** The menu's "How it works" row: show it again. */
    replay() { counts.replays++; return show('menu'); },
    close,
    get isOpen() { return isOpen; },
    get seen() { return welcomeSeen(storage); },
    get panel() { return built ? built.panel : null; },
    stats: () => ({ open: isOpen, why, alpha: Math.round(alpha * 100) / 100, seen: welcomeSeen(storage), ...counts }),
    dispose() {
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      offs.length = 0;
      if (built) { built.panel.dispose(); built = null; }
      if (root && root.parent) root.parent.remove(root);
    },
  };
  return api;
}
