/* ============================================================================
 * dome/presets/card.js - the "pick your niche" card in the headset (wave 5,
 * lane P). DtRH's own card (dtrh/engine/xr/ui/nicheCard.js, imported where it
 * sits, unedited: its grid already lays seven out as two columns of four) with
 * the dome's seven presets.
 *
 * It opens on the session's start when nothing chose a preset yet (no stored
 * choice, no ?preset=, no host pick), and again when the menu's Niche row is
 * pressed. While it is up the dome is held dark behind it (boot.js setHold), so
 * the card comes before the dome's content takes over; one ray press on a cell
 * picks (presets.pick(id, 'card')), the card fades out over 300 ms and the hold
 * lets go over a second, by which time the lanes are repainting into the pick.
 *
 * It sits in the rig (never the world group, so neither the tilt nor the turn
 * moves it), facing the way the head faced when it opened, its top edge 20
 * degrees up at 1.4 m: DtRH's MENU_LAYOUT.niche. One canvas quad, one draw call,
 * two triangles per eye while it shows; drawn over the hold (renderOrder above
 * the dip's 1001, no depth test).
 * ==========================================================================*/

import * as kit from '../../dtrh/engine/xr/ui/index.js';
import * as WRkit from '../../dtrh/engine/xr/warren/index.js';
import { createNicheCard, NICHE_COPY } from '../../dtrh/engine/xr/ui/nicheCard.js';
import { getPresets } from './index.js';

/**
 * Wave 12: the dome is called the Hypnodrome, and its card's title says so. The kit's card (nicheCard.js, shared with
 * the Descent and left unedited) draws its title through the drawing helpers it is handed, so the dome hands it the
 * kit's own helpers with one change: the line that is the kit's title is drawn as CARD_TITLE.
 */
export const CARD_TITLE = 'Hypnodrome: ' + NICHE_COPY.title;
export const WR = Object.freeze({
  ...WRkit,
  drawLine(c, text, ...rest) { return WRkit.drawLine(c, text === NICHE_COPY.title ? CARD_TITLE : text, ...rest); },
});

export const CARD = Object.freeze({
  az: 0, topEl: 20, distanceM: 1.4,   // dtrh/game/xrWarren.js MENU_LAYOUT.niche
  fadeS: 0.3,
  hold: 0.72,                         // how dark the dome is held behind the card (shown eased: about 0.82)
  renderOrder: 1010,
});

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
const smooth = (u) => { const x = clamp01(u); return x * x * (3 - 2 * x); };

/** mountCard({ THREE, xr, dome, boot }) -> { open(why), close(), get open, stats(), dispose() } */
export function mountCard({ THREE, xr, dome, boot, createCanvas = null } = {}) {
  const presets = getPresets(dome);
  if (!THREE || !xr || !presets) return { open() { return false; }, close() {}, get isOpen() { return false; }, stats: () => ({ off: true }), dispose() {} };
  const root = new THREE.Group();
  root.name = 'dome-niche-root';
  const canvasFn = createCanvas || ((w, h) => { const c = document.createElement('canvas'); c.width = w; c.height = h; return c; });
  let panel = null, out = [];
  let alpha = 0, isOpen = false, why = null;
  const counts = { opened: 0, picked: 0, firstAsk: 0 };
  const offs = [];

  function place() {
    const h = xr.head;
    const f = new THREE.Vector3(0, 0, -1).applyQuaternion(h.quaternion);
    let yaw = Math.atan2(-f.x, -f.z);
    if (!isFinite(yaw)) yaw = 0;
    root.position.copy(h.position);
    root.rotation.set(0, yaw, 0);
    const hDeg = kit.degOfPx(panel.height);
    panel.placeAt({ az: CARD.az, el: CARD.topEl - hDeg / 2, distanceM: CARD.distanceM });
  }

  function open(reason = 'menu') {
    if (!xr.presenting || dome.surfacing) return false;
    if (panel) { out.push({ panel, a: alpha }); panel.unbindRays(); panel = null; }
    const first = reason === 'first';
    const built = createNicheCard({ THREE, kit, WR, packs: presets.list(), currentId: first ? null : presets.preset.id,
      onPick: onPick, createCanvas: canvasFn, renderOrder: CARD.renderOrder });
    panel = built.panel;
    if (!root.parent) (xr.rig || xr.rigLocked).add(root);
    root.add(panel.mesh);
    place();
    panel.setOpacity(0);
    panel.bindRays(xr);
    alpha = 0; isOpen = true; why = reason;
    counts.opened++;
    if (first) counts.firstAsk++;
    if (boot && typeof boot.setHold === 'function') boot.setHold(CARD.hold);
    // the menu closes so the two panels never stand in each other's way
    if (dome.menuHand && typeof window !== 'undefined' && window.__domeMenu && window.__domeMenu.state) window.__domeMenu.state.close();
    return true;
  }

  function close() {
    if (boot && typeof boot.setHold === 'function') boot.setHold(0);
    if (!panel) { isOpen = false; return; }
    out.push({ panel, a: alpha });
    panel.unbindRays();
    panel = null;
    isOpen = false;
  }

  function onPick(id) {
    if (!isOpen) return;
    counts.picked++;
    presets.pick(id, 'card');
    close();
  }

  offs.push(presets.onCardWanted((reason) => open(reason)));
  offs.push(xr.on('start', () => { if (presets.needCard) open('first'); }));
  offs.push(xr.on('frame', (dt) => {
    const s = Math.max(0, Math.min(0.1, Number(dt) || 0));
    const now = typeof performance !== 'undefined' ? performance.now() : 0;
    if (panel) {
      alpha = clamp01(alpha + (isOpen ? 1 : -1) * s / CARD.fadeS);
      panel.setOpacity(smooth(alpha));
      if (panel.mesh.visible) panel.update(now);
    }
    out = out.filter((o) => {
      o.a = clamp01(o.a - s / CARD.fadeS);
      o.panel.setOpacity(smooth(o.a));
      if (o.a <= 0) { o.panel.dispose(); return false; }
      o.panel.update(now);
      return true;
    });
    if (!panel && !out.length && root.parent) root.parent.remove(root);
  }));
  // a choice made elsewhere while the card is up (the app's own picker through the host message, the menu) answers
  // the card's question, so it steps aside; its own press already closed it
  offs.push(dome.on('preset', (p, meta) => {
    if (!isOpen || !meta || meta.first || meta.by === 'card') return;
    if (meta.pick || meta.by === 'host') { counts.answeredElsewhere = (counts.answeredElsewhere || 0) + 1; close(); }
  }));
  offs.push(dome.on('surface', () => close()));
  offs.push(xr.on('end', () => {
    if (boot && typeof boot.setHold === 'function') boot.setHold(0, true);
    if (panel) { panel.dispose(); panel = null; }
    for (const o of out) o.panel.dispose();
    out = []; isOpen = false; alpha = 0;
    if (root.parent) root.parent.remove(root);
  }));
  // a session already running when the card mounts (a slow lane): ask now
  if (xr.presenting && presets.needCard) open('first');

  const api = {
    open, close,
    get isOpen() { return isOpen; },
    get panel() { return panel; },
    stats: () => ({ open: isOpen, why, alpha: +alpha.toFixed(2), ...counts }),
    dispose() {
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      offs.length = 0;
      if (panel) panel.dispose();
      for (const o of out) o.panel.dispose();
      out = []; panel = null;
      if (root.parent) root.parent.remove(root);
    },
  };
  if (typeof window !== 'undefined') window.__domeCard = api;
  return api;
}
