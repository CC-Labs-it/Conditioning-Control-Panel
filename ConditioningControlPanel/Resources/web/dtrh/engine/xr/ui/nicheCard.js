/* ============================================================================
 * engine/xr/ui/nicheCard.js - the "pick your niche" card of the headset menu
 * (VR wave 10, lane M).
 *
 * One canvas-texture panel (one draw call): the title, a short line under it,
 * and one cell per niche pack (webhost/packs.js PACKS) showing the pack's name
 * and its blurb. A ray press on a cell is the one press that chooses: onPick
 * gets the pack id. Laid out for six packs (two columns of three), one column
 * up to three; the cell height follows the longest blurb (wrapped, at most
 * four lines since preview bug 11, never under the kit's 1.1 degree text floor). The pack in force
 * wears the Warren's picked-segment look, so a reopened card shows what is set.
 *
 * Built by game/xrWarren.js, which is loaded only on the web page with the
 * browser host; THREE, the kit and the Warren text helpers are handed in, so
 * this file imports nothing and runs in node tests on fakes.
 * ==========================================================================*/

/** The copy on the card (lower case, dry, gender neutral). */
export const NICHE_COPY = Object.freeze({
  title: 'pick your niche',
  sub: 'one press. it sets the words, the pictures and the sound. change it later from the menu.',
  now: 'in force',
});

/** Columns and rows for n packs: one column up to three, then two. */
export function nicheGrid(n) {
  const count = Math.max(0, n | 0);
  const cols = count <= 3 ? 1 : 2;
  return { cols, rows: Math.max(1, Math.ceil(count / cols)) };
}

// preview bug 11 (ccp-bugs #1878): every blurb takes three lines at most in the PC's fonts; a fourth is kept for a
// headset browser whose font runs wider, where the third line used to be cut (the cell follows the longest blurb)
export const MAX_BLURB_LINES = 4;

/**
 * createNicheCard({ THREE, kit, WR, packs, currentId?, onPick, createCanvas?, width? })
 * packs = [{ id, name, blurb }]; kit = engine/xr/ui exports; WR = engine/xr/warren exports.
 * Returns { panel, cells: [{ id, button }], height }.
 */
export function createNicheCard({ THREE, kit, WR, packs, currentId = null, onPick, createCanvas, width = 1800, renderOrder = 32 } = {}) {
  const { createPanel, button, paint, textPx, CSS_PX, plate } = kit;
  const L = WR.WARREN_LOOK;
  const list = (packs || []).filter((p) => p && p.id);
  const px = (css) => Math.round(css * CSS_PX);
  const W = width;
  const PADX = px(22), PADY = px(18);
  const gap = px(12);
  const { cols, rows } = nicheGrid(list.length);
  const cellW = Math.floor((W - PADX * 2 - gap * (cols - 1)) / cols);
  const cellPad = px(14);
  const nameH = Math.round(textPx('title') * 1.3);
  const blurbPx = textPx('small');
  const blurbLine = Math.round(blurbPx * 1.35);
  const titleH = Math.round(textPx('title') * 1.5);
  const subPx = textPx('small');
  const subLine = Math.round(subPx * 1.4);

  // measure on a scratch canvas: the title's sub line and every blurb, wrapped to their boxes
  const scratch = createCanvas(16, 16).getContext('2d');
  const subLines = WR.wrapRuns(scratch, [{ text: NICHE_COPY.sub }], { px: subPx, weight: 500, italic: true, maxW: W - PADX * 2 });
  const blurbs = list.map((p) => {
    const lines = WR.wrapRuns(scratch, [{ text: String(p.blurb || '') }], { px: blurbPx, weight: 500, maxW: cellW - cellPad * 2 });
    if (lines.length > MAX_BLURB_LINES) {
      const kept = lines.slice(0, MAX_BLURB_LINES);
      const last = kept[MAX_BLURB_LINES - 1];
      const text = last.parts.map((x) => x.text).join('');
      const cut = WR.clipText(scratch, text + ' …', WR.fontStr(blurbPx, 500), cellW - cellPad * 2);
      kept[MAX_BLURB_LINES - 1] = { parts: [{ text: cut, bold: false, x: 0, w: WR.measure(scratch, cut, WR.fontStr(blurbPx, 500)) }], w: 0 };
      return kept;
    }
    return lines;
  });
  const maxLines = Math.max(1, ...blurbs.map((b) => b.length));
  const cellH = cellPad * 2 + nameH + maxLines * blurbLine;
  const gridTop = PADY + titleH + subLines.length * subLine + px(12);
  const H = gridTop + rows * cellH + (rows - 1) * gap + PADY;

  const panel = createPanel({ THREE, createCanvas, width: W, height: H, name: 'xr-warren-niche', renderOrder });
  panel.add(paint({ x: 0, y: 0, w: W, h: H, key: 'niche-bg', draw: (c) => {
    plate(c, 0, 0, W, H, { radius: L.modal.radius * CSS_PX, fill: L.modal.bg, ring: L.modal.ring, ringWidth: L.modal.ringW * CSS_PX });
    WR.drawLine(c, NICHE_COPY.title, W / 2, PADY + titleH / 2, { px: textPx('title'), weight: 800, color: L.introTitle.color,
      glow: L.introTitle.glow, glowBlur: 18 * CSS_PX, align: 'center', maxW: W - PADX * 2 });
    WR.drawLines(c, subLines, PADX, PADY + titleH, { px: subPx, lineH: subLine, weight: 500, italic: true, color: L.introSub.color,
      alpha: L.introSub.alpha, align: 'center', maxW: W - PADX * 2 });
  } }));

  const cells = list.map((p, i) => {
    const col = i % cols, row = Math.floor(i / cols);
    const x = PADX + col * (cellW + gap);
    const y = gridTop + row * (cellH + gap);
    const on = p.id === currentId;
    // the cell: a pill-less plate that takes the press (the kit button), with the name and blurb painted over it
    const b = panel.add(button({ x, y, w: cellW, h: cellH, label: '', radius: 14, weight: 600,
      bg: on ? L.segOn.bg : L.seg.bg, ring: on ? L.segOn.ring : L.seg.ring, hoverBg: L.seg.hoverBg, hoverRing: L.seg.hoverRing,
      onPress: () => { if (typeof onPick === 'function') onPick(p.id); } }));
    b.packId = p.id;
    const lines = blurbs[i];
    const text = panel.add(paint({ x, y, w: cellW, h: cellH, key: `${p.id}:${on}`, draw: (c) => {
      WR.drawLine(c, String(p.name || p.id), x + cellPad, y + cellPad + nameH / 2, { px: textPx('title'), weight: 800,
        color: on ? L.segOn.color : '#ffffff', maxW: cellW - cellPad * 2 - (on ? px(90) : 0) });
      if (on) WR.drawLine(c, NICHE_COPY.now, x + cellW - cellPad, y + cellPad + nameH / 2, { px: textPx('small'), weight: 700,
        color: L.segOn.ring, align: 'right' });
      WR.drawLines(c, lines, x + cellPad, y + cellPad + nameH, { px: blurbPx, lineH: blurbLine, weight: 500, color: L.introText.color });
    } }));
    text.hit = () => null;   // the words never take the ray: the press reaches the cell under them
    return { id: p.id, button: b };
  });
  return { panel, cells, height: H, grid: { cols, rows, cellW, cellH } };
}
