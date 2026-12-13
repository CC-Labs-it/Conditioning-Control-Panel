/* ============================================================================
 * dome/house/help/cards.js - the four pause cards (owner 2026-12-10: "Pause +
 * cards ... we pause whatever we got in there ... and present a card
 * explaining what this is ... max 4 cards in total, dont overwhelm them, at
 * different times").
 *
 * Built like dome/onboard/welcome.js: one canvas panel from the kit, the
 * title, a verb on a monospace chip beside each rule, the foot line, all in
 * the approved mockup's look (help/look.js): the lede under the title when
 * the card has one, the foot line naming what starts again (COPY.cardFoot
 * with the card's resume noun), the got it pill, and the Y line closing the
 * card under its thin yellow rule. Every word is COPY's, verbatim.
 *
 * The card takes three presses: got it closes it, the Y line opens the
 * options menu, and a press anywhere else on the card closes it too (the
 * fewest presses: the trigger aimed at the card is enough).
 *
 *   cardLayout(ctx, id, { kit })   -> the pure layout in canvas pixels (node tests read it)
 *   buildCardPanel({ THREE, kit, id, createCanvas, onGotIt, onY, onBody })
 *                                  -> { panel, layout, widgets: { got, y, body } }
 * ==========================================================================*/

import { COPY, CARD_IDS } from '../contract.js';
import { fontStr, wrapRuns } from '../../../dtrh/engine/xr/warren/index.js';
import { HELP_LOOK, yLine, yLineHeight, Y_DEG } from './look.js';
import { device, runsOf, plainOf, glyphOf, colorOf } from './device.js';
import { drawGlyph } from './glyphs.js';

// Lane ONBOARD (2026-12-10): each rule is one action, led by the glyph of its control (the real button, trigger or
// stick, in the control's own colour) with the control's word in that colour, worded for the device the player holds
// (device.js). The foot is the trigger's line: the card teaches the trigger by waiting for it (index.js closes the
// card on a trigger press anywhere). A rule whose control the device does not have is left out.
export const CARD_W = 1900;
const CARD_NUMBER = Object.freeze({ c1: 1, c2: 2, c3: 3, c4: 4 });

/** The card's count line ("2 of 4" in the mockup) only when the director adds its words to COPY (an ask). */
export function countLine(id) {
  const t = COPY.cardCount;
  if (typeof t !== 'string' || !CARD_IDS.includes(id)) return null;
  return t.replace('{n}', String(CARD_NUMBER[id])).replace('{total}', String(CARD_IDS.length));
}

const footRuns = (c, foot, dev) => runsOf(foot != null ? foot : (c.carryOn ? COPY.cardFootOn : COPY.cardFoot).replace('{resume}', c.resume || ''), 'trigger', dev) || [];
export function footLine(id, dev = device()) {
  const c = COPY.cards[id];
  return c ? plainOf(footRuns(c, null, dev)) : '';
}

const T = (kit, step) => kit.textPx(step);

/**
 * The layout of card id in canvas pixels, with the lines already wrapped (ctx measures the text). Pure apart from
 * the measuring. Returns { W, H, m, pad, count, title, lede, rules: [{ verb, lines, y, h }], foot, got, y }.
 * Lane LISTEN, additive: card = { title, lede, rules } and foot = a whole foot line draw a card that is not one of the
 * four (the PC's stop card, COPY.remote.stop) in the same look.
 */
export function cardLayout(ctx, id, { kit, card = null, foot = null, dev = device() } = {}) {
  const c = card || COPY.cards[id];
  if (!c) throw new Error('help: no card ' + id);
  const css = kit.CSS_PX;
  const px = (v) => Math.round(v * css);
  const W = CARD_W;
  const m = px(14);                       // room round the plate for its glow
  const padX = px(24), padY = px(22);
  const inner = W - 2 * m - 2 * padX;
  const x0 = m + padX;
  let y = m + padY;
  const out = { W, m, padX, padY, x0, inner, id, dev };

  const count = countLine(id);
  if (count) { const h = Math.round(T(kit, 'small') * 1.3); out.count = { text: count, y, h, px: T(kit, 'small') }; y += h; }
  else out.count = null;

  const titlePx = T(kit, 'title');
  out.title = { text: c.title, y, h: Math.round(titlePx * 1.45), px: titlePx };
  y += out.title.h + px(4);

  if (c.lede) {
    const ledePx = T(kit, 1.25);
    const lines = wrapRuns(ctx, [{ text: c.lede }], { px: ledePx, weight: 500, maxW: inner });
    const lineH = Math.round(ledePx * 1.3);
    out.lede = { lines, y, h: lines.length * lineH, lineH, px: ledePx };
    y += out.lede.h + px(10);
  } else out.lede = null;

  const bodyPx = T(kit, 'body');
  const glyph = Math.round(bodyPx * 2.1);   // the square each rule's glyph is drawn in
  const gap = px(16);
  const lineH = Math.round(bodyPx * 1.28);
  const textW = inner - glyph - gap;
  out.glyph = glyph;
  out.body = { px: bodyPx, lineH, x: x0 + glyph + gap, w: textW };
  out.rules = [];
  for (const [control, text] of c.rules) {
    const runs = runsOf(text, control, dev);
    if (!runs) continue;
    const lines = wrapRuns(ctx, runs, { px: bodyPx, weight: 500, boldWeight: 800, maxW: textW });
    const h = Math.max(glyph, lines.length * lineH);
    out.rules.push({ control, text: plainOf(runs), lines, y, h });
    y += h + px(9);
  }
  y += px(6);

  // the foot: the trigger's glyph and the line naming what starts again on the left, the got it pill on the right
  const footPx = T(kit, 1.25), footGlyph = Math.round(footPx * 1.6);
  const gotPx = T(kit, 1.3);
  const gotW = Math.round(measureW(ctx, COPY.gotIt, fontStr(gotPx, 700)) + gotPx * 1.8);
  const gotH = Math.round(gotPx * 1.7);
  const footW = inner - gotW - px(12) - footGlyph - px(10);
  const footLines = wrapRuns(ctx, footRuns(c, foot, dev), { px: footPx, weight: 500, boldWeight: 800, maxW: footW });
  const footLineH = Math.round(footPx * 1.3);
  const footH = Math.max(gotH, footGlyph, footLines.length * footLineH);
  out.foot = { lines: footLines, y, h: footH, lineH: footLineH, px: footPx, w: footW, glyph: footGlyph, x: x0 + footGlyph + px(10) };
  out.got = { x: x0 + inner - gotW, y: y + (footH - gotH) / 2, w: gotW, h: gotH, px: gotPx };
  y += footH + px(12);

  const yh = yLineHeight(kit, { bar: true });
  out.y = { x: x0, y, w: inner, h: yh, px: kit.textPx(Y_DEG) };
  y += yh + padY - px(6);
  out.H = Math.round(y + m);
  return out;
}

function measureW(ctx, s, font) { ctx.font = font; return ctx.measureText(String(s)).width; }

/** Draw the plate, the words and the chips of a laid-out card (the buttons draw themselves). */
function drawCard(c, L, kit) {
  const css = kit.CSS_PX;
  const { W, H, m } = L;
  // the plate, with the pink edge's glow
  c.save();
  c.shadowColor = HELP_LOOK.edgeGlow;
  c.shadowBlur = 22 * css;
  kit.plate(c, m, m, W - 2 * m, H - 2 * m, { radius: 16 * css, fill: HELP_LOOK.panelBg });
  c.restore();
  kit.plate(c, m, m, W - 2 * m, H - 2 * m, { radius: 16 * css, ring: HELP_LOOK.edge, ringWidth: 2.2 * css });

  c.save();
  c.textBaseline = 'middle';
  c.textAlign = 'center';
  const cx = W / 2;
  if (L.count) {
    c.font = fontStr(L.count.px, 500);
    c.fillStyle = HELP_LOOK.sub;
    c.fillText(L.count.text, cx, L.count.y + L.count.h / 2);
  }
  c.font = fontStr(L.title.px, 800);
  c.fillStyle = HELP_LOOK.title;
  c.shadowColor = HELP_LOOK.titleGlow; c.shadowBlur = 14 * css;
  c.fillText(L.title.text, cx, L.title.y + L.title.h / 2);
  c.shadowBlur = 0;
  if (L.lede) {
    c.font = fontStr(L.lede.px, 500);
    c.fillStyle = HELP_LOOK.lede;
    L.lede.lines.forEach((ln, i) => c.fillText(ln.parts.map((p) => p.text).join(''), cx, L.lede.y + i * L.lede.lineH + L.lede.lineH / 2));
  }
  c.textAlign = 'left';
  // a wrapped line part by part: the control's word bold in the control's colour, the rest in the plain colour
  const runs = (lines, x, top, lineH, px, color) => lines.forEach((ln, i) => {
    for (const p of ln.parts) { c.font = fontStr(px, p.bold ? 800 : 500); c.fillStyle = p.color || color; c.fillText(p.text, x + p.x, top + i * lineH + lineH / 2); }
  });
  c.shadowColor = 'rgba(0, 0, 0, 0.6)'; c.shadowBlur = 2 * css;
  for (const r of L.rules) {
    drawGlyph(c, glyphOf(r.control, L.dev), L.x0, r.y + (r.h - L.glyph) / 2, L.glyph, colorOf(r.control));
    runs(r.lines, L.body.x, r.y + (r.h - r.lines.length * L.body.lineH) / 2, L.body.lineH, L.body.px, HELP_LOOK.text);
  }
  const f = L.foot;
  kit.plate(c, L.x0, f.y - 4 * css, L.inner, Math.max(1, Math.round(css)), { radius: 0, fill: HELP_LOOK.verbRing });
  drawGlyph(c, glyphOf('trigger', L.dev), L.x0, f.y + (f.h - f.glyph) / 2 + 3 * css, f.glyph, colorOf('trigger'));
  runs(f.lines, f.x, f.y + (f.h - f.lines.length * f.lineH) / 2 + 3 * css, f.lineH, f.px, HELP_LOOK.lede);
  c.restore();
}

/** The got it pill: the mockup's pink gradient, white bold words; a ray or the mouse on it lights its ring. */
export function gotButton({ kit, x, y, w, h, px, onPress }) {
  const css = kit.CSS_PX;
  const wd = kit.button({ x, y, w, h, label: COPY.gotIt, onPress });
  wd.kind = 'got';
  wd.draw = (c) => {
    if (!wd.visible) return;
    const hot = wd.state.hover || wd.state.pressed;
    c.save();
    const g = c.createLinearGradient(0, wd.y, 0, wd.y + wd.h);
    g.addColorStop(0, HELP_LOOK.got[0]); g.addColorStop(1, HELP_LOOK.got[1]);
    if (hot) { c.shadowColor = HELP_LOOK.rowHotGlow; c.shadowBlur = 16 * css; }
    kit.plate(c, wd.x, wd.y, wd.w, wd.h, { radius: wd.h / 2, fill: g, ring: hot ? HELP_LOOK.rowHot : HELP_LOOK.gotRing, ringWidth: (hot ? 2.4 : 1.2) * css });
    c.shadowBlur = 0;
    c.textAlign = 'center'; c.textBaseline = 'middle';
    c.font = fontStr(px, 700);
    c.fillStyle = '#ffffff';
    c.fillText(COPY.gotIt, wd.x + wd.w / 2, wd.y + wd.h / 2);
    c.restore();
  };
  return wd;
}

/**
 * The card as a kit panel (overlay, never depth tested). onGotIt: the got it pill; onY: the Y line (the options menu);
 * onBody: a press anywhere else on the card. A press on the glow margin outside the plate is not taken.
 */
export function buildCardPanel({ THREE, kit, id, createCanvas = null, renderOrder = 1012, onGotIt = null, onY = null, onBody = null, card = null, foot = null } = {}) {
  const make = createCanvas || ((w, h) => { const cv = document.createElement('canvas'); cv.width = w; cv.height = h; return cv; });
  const measureCtx = make(8, 8).getContext('2d');
  const L = cardLayout(measureCtx, id, { kit, card, foot });
  const panel = kit.createPanel({ THREE, width: L.W, height: L.H, name: 'house-help-card-' + id, background: null, overlay: true,
    renderOrder, ...(createCanvas ? { createCanvas } : {}) });
  // the body first, so the buttons over it take their own presses (the panel asks the topmost widget)
  const body = kit.button({ x: L.m, y: L.m, w: L.W - 2 * L.m, h: L.H - 2 * L.m, label: '', onPress: onBody });
  body.kind = 'card-body';
  body.draw = (c) => drawCard(c, L, kit);
  panel.add(body);
  const got = panel.add(gotButton({ kit, ...L.got, onPress: onGotIt }));
  const y = panel.add(yLine({ kit, x: L.y.x, y: L.y.y, w: L.y.w, h: L.y.h, px: L.y.px, bar: true, onPress: onY }));
  return { panel, layout: L, widgets: { body, got, y } };
}
