/* ============================================================================
 * dome/house/help/hud.js - what lane HELP shows over the whole view: the grey
 * down while the room is paused, the "paused" pill at the top of the view,
 * and the Y chip low on the right in every mode.
 *
 * THE GREY DOWN. The mockup greys the paused room with a CSS filter
 * (saturate .45, brightness .62). A headset frame has no filter pass to spare,
 * so the same look is made the way the dome's own dip to dark is made: one
 * sphere round the head, drawn over the room (no depth test) and under every
 * panel that must stay bright. Its colour is a dark neutral grey at GREY.alpha:
 * every pixel becomes (1 - a) x the room + a x grey, which darkens the room by
 * about the mockup's amount and pulls its colours toward grey (the bright pinks
 * lose most of their punch, the darks lift a little). It is eased over
 * GREY.fadeS both ways. Anything that stays live while the room is paused (a
 * card, the options menu, the niche list of the doors) draws above
 * ORDER.grey.
 *
 * THE PILL and THE CHIP are kit panels in the head locked group (in the
 * headset) or on the flat camera (the flat page), so they ride with the view.
 * ==========================================================================*/

import { COPY, PAUSE } from '../contract.js';
import { fontStr, measure } from '../../../dtrh/engine/xr/warren/index.js';
import { HELP_LOOK, drawYLine, measureYLine, Y_DEG } from './look.js';

/** Draw order of what HELP shows (the boot's dip to dark is 1001, the kit's cards and the title 1010). */
export const ORDER = Object.freeze({ grey: 1002, hud: 1006, card: 1012, options: 1016 });
export const GREY = Object.freeze({ color: 0x2a2730, alpha: 0.56, fadeS: PAUSE.slowS, radiusM: 0.3 });   // lane SMOOTH: the grey comes in as the room slows (PAUSE.slowS)

/** Where the pill and the chip sit, in degrees from straight ahead (az + to the right, el + up) and metres. */
// pass 32 (lane SHOW): in Play the chip sits just clear of the waveform's right end (the waveform under the picture
// spans 17 degrees either side, hud/wave.js WAVE.halfW; the chip covered its right end at chip's place), at the same
// height; Drift, a Session and the doors keep chip
export const PLACE = Object.freeze({
  vr: Object.freeze({ pill: { az: 0, el: 25, distanceM: 1.3 }, chip: { az: 28, el: -27, distanceM: 1.2 },
    chipPlay: { az: 32, el: -27, distanceM: 1.2 },   // its left edge about 2 degrees clear of the waveform (seen 14 Dec)
    card: { az: 0, el: 1, distanceM: 1.15, scale: 1.3 }, options: { az: 0, el: 0, distanceM: 1.05, scale: 1.3 } }),
  flat: Object.freeze({ pill: { az: 0, el: 27, distanceM: 1.3 }, chip: { az: 33, el: -25, distanceM: 1.2 },
    chipPlay: { az: 33, el: -25, distanceM: 1.2 },
    card: { az: 0, el: 0, distanceM: 1.2 }, options: { az: 0, el: 0, distanceM: 1.1 } }),
});

/** The grey sphere (three.js passed in). Hidden at alpha 0. */
export function buildGrey(THREE) {
  const mat = new THREE.MeshBasicMaterial({ color: GREY.color, transparent: true, opacity: 0, side: THREE.BackSide,
    depthTest: false, depthWrite: false, fog: false, toneMapped: false });
  const mesh = new THREE.Mesh(new THREE.SphereGeometry(GREY.radiusM, 16, 12), mat);
  mesh.name = 'house-help-grey';
  mesh.renderOrder = ORDER.grey;
  mesh.frustumCulled = false;
  mesh.visible = false;
  return {
    mesh,
    set(a) { const v = Math.max(0, Math.min(1, a)) * GREY.alpha; mat.opacity = v; mesh.visible = v > 0.002; },
    dispose() { if (mesh.parent) mesh.parent.remove(mesh); mesh.geometry.dispose(); mat.dispose(); },
  };
}

/** The pill: a pause sign and COPY.paused on a dark rounded plate. With text (and icon: false) the same pill says a
 * line of another lane in the same look (lane LISTEN's "the CCP app sent: ..."). */
export function buildPill({ THREE, kit, createCanvas = null, text = COPY.paused, icon: withIcon = true, deg = 1.3, name = 'house-help-pill' }) {
  const make = createCanvas || ((w, h) => { const cv = document.createElement('canvas'); cv.width = w; cv.height = h; return cv; });
  const css = kit.CSS_PX;
  const px = kit.textPx(deg);
  const ctx = make(8, 8).getContext('2d');
  const tw = measure(ctx, text, fontStr(px, 600));
  const icon = withIcon ? Math.round(px * 0.8) : 0, gap = withIcon ? Math.round(px * 0.5) : 0, padX = Math.round(px * 0.8), m = Math.round(6 * css);
  const W = Math.round(2 * m + 2 * padX + icon + gap + tw), H = Math.round(2 * m + px * 1.75);
  const panel = kit.createPanel({ THREE, width: W, height: H, name, background: null, overlay: true,
    renderOrder: ORDER.hud, ...(createCanvas ? { createCanvas } : {}) });
  const w = panel.add(kit.paint({ x: 0, y: 0, w: W, h: H, key: 'pill', draw: (c) => {
    kit.plate(c, m, m, W - 2 * m, H - 2 * m, { radius: (H - 2 * m) / 2, fill: HELP_LOOK.pillBg, ring: HELP_LOOK.pillRing, ringWidth: 1.4 * css });
    const cy = H / 2, x = m + padX;
    const bw = icon * 0.3;
    c.save();
    c.fillStyle = '#ffffff';
    if (withIcon) { kit.plate(c, x, cy - icon / 2, bw, icon, { radius: bw * 0.3, fill: '#ffffff' }); kit.plate(c, x + icon - bw, cy - icon / 2, bw, icon, { radius: bw * 0.3, fill: '#ffffff' }); }
    c.textAlign = 'left'; c.textBaseline = 'middle';
    c.font = fontStr(px, 600);
    c.fillStyle = HELP_LOOK.pillText;
    c.fillText(text, x + icon + gap, cy);
    c.restore();
  } }));
  w.hit = () => null;
  return { panel, W, H };
}

/** The Y chip: the Y line in a dark pill with a yellow ring; a press on it (ray or mouse) opens the options menu. */
export function buildChip({ THREE, kit, createCanvas = null, onPress = null }) {
  const make = createCanvas || ((w, h) => { const cv = document.createElement('canvas'); cv.width = w; cv.height = h; return cv; });
  const css = kit.CSS_PX;
  const px = kit.textPx(Y_DEG);
  const ctx = make(8, 8).getContext('2d');
  const yl = measureYLine(ctx, { px });
  const padL = Math.round(px * 0.35), padR = Math.round(px * 0.75), m = Math.round(8 * css);
  const W = Math.round(2 * m + padL + padR + yl.w), H = Math.round(2 * m + yl.h + px * 0.55);
  const panel = kit.createPanel({ THREE, width: W, height: H, name: 'house-help-chip', background: null, overlay: true,
    renderOrder: ORDER.hud, ...(createCanvas ? { createCanvas } : {}) });
  const wd = kit.button({ x: m, y: m, w: W - 2 * m, h: H - 2 * m, label: '', onPress, dimDisabled: false });
  wd.kind = 'ychip';
  wd.draw = (c) => {
    const hot = wd.interactive && (wd.state.hover || wd.state.pressed);
    c.save();
    if (hot) { c.shadowColor = HELP_LOOK.yellowGlow; c.shadowBlur = 16 * css; }
    kit.plate(c, m, m, W - 2 * m, H - 2 * m, { radius: (H - 2 * m) / 2, fill: HELP_LOOK.pillBg, ring: HELP_LOOK.yellow, ringWidth: (hot ? 3 : 2.2) * css });
    c.restore();
    drawYLine(c, m + padL, H / 2, { px, align: 'left', hot });
  };
  panel.add(wd);
  return { panel, W, H, widget: wd };
}
