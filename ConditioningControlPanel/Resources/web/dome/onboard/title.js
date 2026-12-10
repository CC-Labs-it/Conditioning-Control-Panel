/* ============================================================================
 * dome/onboard/title.js - the title while the dome fills, in the headset
 * (wave 9, step 2).
 *
 * At each session start the dome is held dark (boot.setHold, key 'load', at
 * the niche card's own level, so the card's look is unchanged) and one panel
 * shows the title and a fill row built with the kit's bar. On a first visit
 * the niche card is up as well: the title sits just above the card's top edge
 * and the bar shows the deal filling behind it. A returning player, whom no
 * card asks, sees the title and the bar alone, a little above straight ahead.
 *
 * When the hold lets go is dome/onboard/load.js: per deal, so a niche pick
 * starts the count again, and on whichever comes first of "full enough" and
 * the time cap. Then the panel fades out, the dark eases off over a second and
 * onLift() is called once (the welcome card, dome/onboard/welcome.js).
 *
 * One canvas quad in the rig (never the world group: neither the tilt nor the
 * turn moves it), facing the way the head faced at the start, drawn over the
 * hold and under the card (renderOrder between the dip's 1001 and the card's
 * 1010), no depth test, never a ray target. Opacity only, over 300 ms.
 * ==========================================================================*/

import { createLoadHold } from './load.js';
import { CARD } from '../presets/card.js';
import { paletteFor, rgba } from '../core/palette.js';

export const TITLE_COPY = Object.freeze({ title: 'hypnodrome', caption: 'filling the dome' });
export const TITLE = Object.freeze({
  distanceM: 1.4,
  aloneEl: 3,          // the centre's elevation when no card is up
  gapDeg: 1.5,         // from the card's top edge to the panel's bottom edge
  fadeS: 0.3,
  renderOrder: 1005,
  W: 1100,
});

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
const smooth = (u) => { const x = clamp01(u); return x * x * (3 - 2 * x); };

/** The panel: the title (the kit's hero step, letter-spaced, a glow in the palette), the bar and its caption. */
export function buildTitlePanel({ THREE, kit, createCanvas = null, palette = null } = {}) {
  const pal = palette || paletteFor();
  const T = kit.textPx;
  const W = TITLE.W;
  const titleH = Math.round(T('hero') * 1.5);
  const barH = Math.round(T('small') * 0.42);
  const capH = Math.round(T('small') * 1.6);
  const gap = Math.round(T('small') * 0.5);
  const H = titleH + gap + barH + capH;
  const panel = kit.createPanel({ THREE, width: W, height: H, name: 'dome-load-title', background: null, overlay: true,
    renderOrder: TITLE.renderOrder, ...(createCanvas ? { createCanvas } : {}) });
  const title = panel.add(kit.text({ x: 0, y: 0, w: W, h: titleH, text: TITLE_COPY.title, size: 'hero', weight: 800,
    color: pal.pale, glow: rgba(pal.accent, 0.85), glowBlur: 18, align: 'center', letterSpacing: 0.12 }));
  const barW = Math.round(W * 0.56);
  const bar = panel.add(kit.bar({ x: Math.round((W - barW) / 2), y: titleH + gap, w: barW, h: barH, value: 0,
    fill: pal.accent, track: 'rgba(255, 255, 255, 0.1)', ring: rgba(pal.accent, 0.35) }));
  const caption = panel.add(kit.text({ x: 0, y: titleH + gap + barH, w: W, h: capH, text: TITLE_COPY.caption, size: 'small',
    weight: 500, color: pal.pale, alpha: 0.7, align: 'center' }));
  for (const w of [title, bar, caption]) w.hit = () => null;
  function setPalette(p) {
    const q = p || paletteFor();
    title.set({ color: q.pale, glow: rgba(q.accent, 0.85) });
    bar.set({ fill: q.accent, ring: rgba(q.accent, 0.35) });
    caption.set({ color: q.pale });
  }
  return { panel, title, bar, caption, height: H, setPalette };
}

/**
 * mountTitle({ THREE, kit, xr, dome, boot, card, getDeal, onLift?, now?, createCanvas? })
 * getDeal() -> { dealt, total, sw } | null (main.js: the dealer in hand; sw is dealer.switchStats()).
 * card: dome/presets/card.js's api (isOpen, panel) or null.
 */
export function mountTitle({ THREE, kit, xr, dome, boot, card = null, getDeal = () => null, onLift = null, now, createCanvas = null } = {}) {
  if (!THREE || !kit || !xr || !dome) return { stats: () => ({ off: true }), dispose() {} };
  const hold = createLoadHold(now ? { now } : {});
  const root = new THREE.Group();
  root.name = 'dome-load-root';
  let built = null, alpha = 0, want = 0, placedFor = null, pendingPlace = null;
  let sw0 = null;
  const counts = { shown: 0, lifts: 0, picksCounted: 0 };
  const offs = [];
  const setHold = (v, at = false) => { if (boot && typeof boot.setHold === 'function') boot.setHold(v, at, 'load'); };
  const cardUp = () => !!(card && card.isOpen);
  const deal = () => { try { return getDeal() || null; } catch (e) { return null; } };

  function ensure() {
    if (built) return built;
    built = buildTitlePanel({ THREE, kit, createCanvas, palette: dome.preset && dome.preset.palette });
    built.panel.setOpacity(0);
    root.add(built.panel.mesh);
    return built;
  }

  /** Where the panel goes: just above the card's top edge while it is up, else a little above straight ahead. */
  function place(where) {
    const b = ensure();
    const hDeg = kit.degOfPx(b.height);
    const el = where === 'card' ? CARD.topEl + TITLE.gapDeg + hDeg / 2 : TITLE.aloneEl;
    b.panel.placeAt({ az: 0, el, distanceM: TITLE.distanceM });
    placedFor = where;
  }
  function faceHead() {
    const h = xr.head;
    const f = new THREE.Vector3(0, 0, -1).applyQuaternion(h.quaternion);
    let yaw = Math.atan2(-f.x, -f.z);
    if (!isFinite(yaw)) yaw = 0;
    root.position.copy(h.position);
    root.rotation.set(0, yaw, 0);
  }

  function start() {
    if (!xr.presenting) return;
    ensure();
    if (!root.parent) (xr.rig || xr.rigLocked).add(root);
    faceHead();
    if (cardUp()) { hold.begin(0, 'start'); hold.wait(); } else hold.begin(0, 'start');   // the first deal counts from nothing
    // the page's own first 'preset' also answers "same" to the dealer (its pool already asked for those niches), which
    // says nothing about how full the dome is: only a pick's answer can make a deal full at once
    sw0 = null;
    place(cardUp() ? 'card' : 'alone');
    alpha = 0; want = 1; pendingPlace = null;
    built.panel.setOpacity(0);
    setHold(CARD.hold);
    counts.shown++;
  }

  function end() {
    hold.reset();
    setHold(0, true);
    want = 0; alpha = 0;
    if (built) built.panel.setOpacity(0);
    if (root.parent) root.parent.remove(root);
  }

  offs.push(xr.on('start', start));
  offs.push(xr.on('end', end));
  offs.push(dome.on('surface', () => { if (hold.holding) { hold.reset(); setHold(0); want = 0; } }));
  // a pick while the title holds begins a new deal: the count and the cap start again from now
  offs.push(dome.on('preset', (p, meta) => {
    if (built && p && p.palette) built.setPalette(p.palette);
    if (!meta || !meta.pick || !hold.holding) return;
    const d = deal();
    hold.begin(d ? d.dealt : 0, 'pick');
    sw0 = d && d.sw ? { ...d.sw } : null;
    counts.picksCounted++;
  }));

  offs.push(xr.on('frame', (dt) => {
    const s = Math.max(0, Math.min(0.1, Number(dt) || 0));
    if (hold.holding) {
      const d = deal();
      // a pick of the niche already on the dome deals nothing new: the switch answers "same"
      if (d && d.sw && sw0 && d.sw.same > sw0.same && d.sw.switches === sw0.switches) hold.full();
      const lifted = hold.step({ dealt: d ? d.dealt : 0, total: d ? d.total : 0 });
      if (built) built.bar.set({ value: hold.progress });
      // the card went (a pick): the title moves to the alone place, faded out and in again, never slid
      const where = cardUp() ? 'card' : 'alone';
      if (built && where !== placedFor) pendingPlace = where;
      if (lifted) {
        counts.lifts++;
        setHold(0);
        want = 0;
        if (typeof onLift === 'function') { try { onLift(hold.stats()); } catch (e) { /* the hold has gone either way */ } }
      }
    }
    if (!built) return;
    const target = pendingPlace ? 0 : want;
    if (alpha !== target) alpha = target > alpha ? Math.min(target, alpha + s / TITLE.fadeS) : Math.max(target, alpha - s / TITLE.fadeS);
    if (pendingPlace && alpha <= 0) { place(pendingPlace); pendingPlace = null; }
    built.panel.setOpacity(smooth(alpha));
    if (built.panel.mesh.visible) built.panel.update(typeof performance !== 'undefined' ? performance.now() : 0);
    if (alpha <= 0 && want === 0 && !pendingPlace && root.parent) root.parent.remove(root);
  }));
  if (xr.presenting) start();

  return {
    hold,
    get panel() { return built ? built.panel : null; },
    stats: () => ({ ...hold.stats(), alpha: Math.round(alpha * 100) / 100, place: placedFor, ...counts }),
    dispose() {
      for (const off of offs) { try { off(); } catch (e) { /* ignore */ } }
      offs.length = 0;
      setHold(0, true);
      if (built) { built.panel.dispose(); built = null; }
      if (root.parent) root.parent.remove(root);
    },
  };
}
