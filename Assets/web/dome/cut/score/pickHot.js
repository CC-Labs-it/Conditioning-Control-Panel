/* ============================================================================
 * dome/cut/score/pickHot.js - the picker's buttons and level cards light the
 * cheap way (lane SCORE, pass 15), lane TEAR's pattern (dome/house/help/hot.js,
 * reused as it is): the picker's canvas (2100 px wide) is drawn once with
 * nothing lit, and each button or card has a small lit picture on its own quad
 * just over the panel, shown while a ray rests on it. A ray coming onto a card
 * is a visible flag, never a redraw and re-upload of the whole picker.
 *
 * A level card is two kit widgets, a plain button under its art (poster, title,
 * stars); its lit picture is the button drawn lit with the art over it, and
 * the panel's own picture draws that button unlit. The picture of the picker
 * changes only when the picker is shown again or a poster arrives: then it is
 * drawn again (hot.invalidate).
 *
 *   const hot = createPickHot({ THREE, pick, createCanvas, upload });   hot.frame(ms) in place of pick.panel.update(ms)
 * ==========================================================================*/

import { createHot } from '../../house/help/hot.js';

/** A card as one widget for hot.js: the button's box and state, its lit look drawn with the art over it. */
function cardWidget(b, art) {
  const draw0 = b.draw;
  // the panel's own picture never shows the card's button lit: its lit look is the quad's
  b.draw = (c) => { const s = b.state, h = s.hover, p = s.pressed; s.hover = false; s.pressed = false; try { draw0(c); } finally { s.hover = h; s.pressed = p; } };
  return {
    get x() { return b.x; }, get y() { return b.y; }, get w() { return b.w; }, get h() { return b.h; },
    get state() { return b.state; }, get interactive() { return b.interactive; }, get visible() { return b.visible && art.visible; },
    draw: (c) => { draw0(c); art.draw(c); },
  };
}

export function createPickHot({ THREE, pick, createCanvas = null, upload = null, pad = 40 }) {
  const widgets = [
    ...pick.cells.map((cell) => cardWidget(cell.b, cell.art)),
    ...(pick.arrows || []).map((a) => cardWidget(a.b, a.art)),   // lane PICKER: the page arrows light the same way
    ...pick.pills, pick.roll, pick.free, pick.rec, pick.overPill, ...pick.modePills, ...pick.diffPills,
    ...pick.housePills, pick.houseBack, pick.houseY && pick.houseY.widget,
  ].filter(Boolean);
  const hot = createHot({ THREE, panel: pick.panel, widgets, pad, createCanvas, upload });
  const show0 = pick.show, poster0 = pick.setPoster, posters0 = pick.setPosters;
  pick.show = (...a) => { const r = show0(...a); hot.invalidate(); return r; };
  pick.setPoster = (...a) => { const r = poster0(...a); hot.invalidate(); return r; };
  if (typeof posters0 === 'function') pick.setPosters = (...a) => { const r = posters0(...a); hot.invalidate(); return r; };
  return hot;
}
