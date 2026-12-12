/* ============================================================================
 * engine/rewardCaption.js - the caption plate under a doorway prize card
 * (engine/junctions.js buildRewardCard): the bold name in the kind's colour
 * and the description in white, on a soft dark plate.
 *
 * Preview bug 11 (12 December 2026, ccp-bugs #1878): the description used to
 * be wrapped at 42 characters a line and cut after two lines, which cut 34 of
 * the 46 boon descriptions and nearly every power-up prize in the headset. It
 * now wraps by measured width and is never cut. The plate keeps its old size
 * for one or two lines and grows by whole lines past that; the card above it
 * gives up the same height (cardFit), so card and plate together keep the
 * footprint that fills the round doorway. A long description steps its size
 * down once (DESC_SIZES) before the plate grows further. Nothing moves or
 * flashes: the plate is drawn once, when the doorway is built.
 *
 * No three and no DOM here: a node test measures it on a stub 2D context.
 * ==========================================================================*/

export const CAPTION = Object.freeze({
  w: 640,                  // canvas width (the plate is 2.75 card units wide)
  baseH: 200,              // canvas height for a name and two lines: the old fixed plate, 0.86 card units tall
  baseUnits: 0.86,
  textW: 600,              // the widest a line may be
  nameY: 44, namePx: 44, nameMinPx: 30,
  descSizes: Object.freeze([27, 24]),   // px tried in turn: 27 while the text takes at most stepAt lines, then 24
  stepAt: 4,
  lineH: 1.4,              // line pitch as a share of the size (27 px -> 38 px, the old pitch)
  firstY: 106,             // the first line's middle when there are two or more (the old layout)
  oneY: 122,               // a lone line's middle (the old layout)
  padBottom: 37,           // below the last line's middle plus half a line
});

const FONT = '"Segoe UI", sans-serif';
export const descFont = (px) => `${px}px ${FONT}`;
export const nameFont = (px) => `bold ${px}px ${FONT}`;

/** Greedy word wrap by measured width. A word wider than the line is cut by characters, never dropped. */
export function wrapByWidth(ctx, text, font, maxW) {
  const words = String(text == null ? '' : text).split(/\s+/).filter(Boolean);
  ctx.font = font;
  const fits = (s) => ctx.measureText(s).width <= maxW;
  const lines = [];
  let cur = '';
  for (const word of words) {
    const next = cur ? cur + ' ' + word : word;
    if (fits(next)) { cur = next; continue; }
    if (cur) lines.push(cur);
    if (fits(word)) { cur = word; continue; }
    // one word wider than the line: cut it by characters
    let rest = Array.from(word);
    while (rest.length) {
      let n = rest.length;
      while (n > 1 && !fits(rest.slice(0, n).join(''))) n--;
      const part = rest.slice(0, n).join('');
      rest = rest.slice(n);
      if (rest.length) lines.push(part); else cur = part;
    }
  }
  if (cur) lines.push(cur);
  return lines;
}

/**
 * The plate's layout for a reward ({ glyph, name, desc }), measured on ctx (a 2D context; its font is set here).
 * -> { title, namePx, px, lineH, lines, h, ys }: h is the canvas height, ys the middle of each description line.
 */
export function rewardCaptionLayout(ctx, reward) {
  const C = CAPTION;
  const title = `${(reward && reward.glyph) || '◈'} ${(reward && reward.name) || ''}`.trim();
  let namePx = C.namePx;
  ctx.font = nameFont(namePx);
  while (namePx > C.nameMinPx && ctx.measureText(title).width > C.textW) { namePx -= 2; ctx.font = nameFont(namePx); }
  const desc = (reward && reward.desc) || '';
  let px = C.descSizes[0], lines = [];
  for (let i = 0; i < C.descSizes.length; i++) {
    px = C.descSizes[i];
    lines = wrapByWidth(ctx, desc, descFont(px), C.textW);
    if (lines.length <= C.stepAt) break;
  }
  const lineH = Math.round(px * C.lineH);
  const y0 = lines.length > 1 ? C.firstY : C.oneY;
  const ys = lines.map((_, i) => y0 + i * lineH);
  const h = lines.length > 1 ? Math.max(C.baseH, Math.ceil(C.firstY + (lines.length - 0.5) * lineH + C.padBottom)) : C.baseH;
  return { title, namePx, px, lineH, lines, h, ys };
}

/**
 * Card and plate sizes in card units for a layout: the plate grows by its extra height and the card above shrinks by
 * the same, keeping its top and its shape, so the pair keeps the old footprint. card = { w, h, y } (y its middle),
 * plate = { w, h, y }. w, h, yOff: the card as junctions.js builds it (2.4, 3.05, 0.35).
 */
export function cardFit(layout, { w = 2.4, h = 3.05, yOff = 0.35, plateW = 2.75, gap = 0.5 } = {}) {
  const plateH = CAPTION.baseUnits * (layout ? layout.h : CAPTION.baseH) / CAPTION.baseH;
  const grow = plateH - CAPTION.baseUnits;
  const ch = h - grow;
  const plateBottom = yOff - h / 2 - gap - CAPTION.baseUnits / 2;
  return {
    grow,
    card: { w: w * ch / h, h: ch, y: yOff + grow / 2 },
    plate: { w: plateW, h: plateH, y: plateBottom + plateH / 2 },
  };
}

/** Draw the plate onto a 2D context sized layout.h tall and CAPTION.w wide. col: the name and ring colour. */
export function drawRewardCaption(x, layout, col) {
  const w = CAPTION.w, h = layout.h, r = 26;
  x.beginPath();
  x.moveTo(r, 4);
  x.arcTo(w - 4, 4, w - 4, h - 4, r);
  x.arcTo(w - 4, h - 4, 4, h - 4, r);
  x.arcTo(4, h - 4, 4, 4, r);
  x.arcTo(4, 4, w - 4, 4, r);
  x.closePath();
  x.fillStyle = 'rgba(12,7,18,0.78)'; x.fill();
  x.strokeStyle = col; x.globalAlpha = 0.55; x.lineWidth = 3; x.stroke(); x.globalAlpha = 1;
  x.textAlign = 'center'; x.textBaseline = 'middle';
  x.font = nameFont(layout.namePx);
  x.fillStyle = col;
  x.fillText(layout.title, w / 2, CAPTION.nameY);
  x.font = descFont(layout.px);
  x.fillStyle = 'rgba(255,255,255,0.88)';
  layout.lines.forEach((l, i) => x.fillText(l, w / 2, layout.ys[i]));
}
