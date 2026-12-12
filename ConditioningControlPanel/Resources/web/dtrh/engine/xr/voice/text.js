/* ============================================================================
 * engine/xr/voice/text.js - wrapped, typed paragraphs for the headset's
 * narration panels (game/xrVoice.js).
 *
 * The kit's text widget draws one line; a spoken line is a paragraph that the
 * page types out a character at a time. Here a paragraph is wrapped ONCE on its
 * full text, so the lines never reflow while the typewriter fills them, and a
 * draw shows only the first `typed` characters of it. The font shrinks from
 * its start size toward the legibility floor (theme.js) until the paragraph
 * fits its box; past the floor the last line is cut with an ellipsis.
 * Everything draws into a plain 2D context, so a stub context in a node test
 * can measure and record it.
 * ==========================================================================*/

import { fontOf, drawText } from '../ui/draw.js';
import { textPx } from '../ui/theme.js';

/**
 * Wrap text into lines no wider than maxW at px. Lines keep their character
 * span in the full text (start, end in Array.from units) so a typed prefix maps
 * onto them. Spaces collapse as the page's white-space: normal does.
 */
export function wrapLines(ctx, text, px, weight, maxW) {
  const chars = Array.from(String(text == null ? '' : text));
  ctx.font = fontOf(px, weight);
  const width = (a, b) => ctx.measureText(chars.slice(a, b).join('')).width;
  const lines = [];
  let i = 0;
  const n = chars.length;
  while (i < n) {
    if (chars[i] === '\n') { lines.push({ start: i, end: i }); i++; continue; }
    while (i < n && chars[i] === ' ') i++;
    if (i >= n) break;
    let end = i;          // end of the last whole word that fits on this line
    let j = i;
    while (j < n && chars[j] !== '\n') {
      let k = j;
      while (k < n && chars[k] !== ' ' && chars[k] !== '\n') k++;
      if (width(i, k) <= maxW) {
        end = k;
        j = k;
        while (j < n && chars[j] === ' ') j++;
        continue;
      }
      if (end === i) {
        // one word wider than the box: cut it by characters
        let c = i + 1;
        while (c < k && width(i, c + 1) <= maxW) c++;
        end = c;
      }
      break;
    }
    lines.push({ start: i, end });
    i = end;
    while (i < n && chars[i] === ' ') i++;
    if (i < n && chars[i] === '\n') i++;
  }
  return { chars, lines };
}

/**
 * Fit a paragraph into a box: shrink from startPx by steps toward minPx until
 * its lines fit maxH at lineHeight; at minPx the overflow is cut and the last
 * kept line ends in an ellipsis. Returns { px, lineH, chars, lines, cut }.
 */
export function fitParagraph(ctx, text, maxW, maxH, { startPx = textPx('body'), minPx = textPx('small'),
  weight = 600, lineHeight = 1.42 } = {}) {
  let px = Math.max(minPx, startPx);
  for (;;) {
    const w = wrapLines(ctx, text, px, weight, maxW);
    const lineH = Math.round(px * lineHeight);
    const room = Math.max(1, Math.floor(maxH / lineH));
    if (w.lines.length <= room) return { px, lineH, chars: w.chars, lines: w.lines, cut: false };
    if (px <= minPx) return { px, lineH, chars: w.chars, lines: w.lines.slice(0, room), cut: true };
    px = Math.max(minPx, Math.floor(px * 0.92));
  }
}

/**
 * Preview bug 11 (ccp-bugs #1878): the height a paragraph needs in a box that may grow from minH up to maxH. A text
 * that fits minH (shrinking toward minPx as fitParagraph does) keeps minH, so it looks as it always did; one that
 * would be cut there gets the lines it needs at minPx, never more than maxH. Returns { h, cut } (cut only past maxH).
 */
export function growParagraph(ctx, text, maxW, minH, maxH, { startPx = textPx('body'), minPx = textPx('small'),
  weight = 600, lineHeight = 1.42 } = {}) {
  const f = fitParagraph(ctx, text, maxW, minH, { startPx, minPx, weight, lineHeight });
  if (!f.cut) return { h: minH, cut: false };
  const g = fitParagraph(ctx, text, maxW, Math.max(minH, maxH), { startPx: minPx, minPx, weight, lineHeight });
  return { h: Math.max(minH, Math.min(Math.max(minH, maxH), g.lines.length * g.lineH)), cut: g.cut };
}

/**
 * Draw a fitted paragraph inside (x, y, w), showing only its first `typed`
 * characters (Infinity = all). align: left | center. Returns the height drawn.
 */
export function drawParagraph(ctx, fit, typed, x, y, w, { color = '#fdf1ff', weight = 600, align = 'left',
  glow = null, glowBlur = 0, alpha = 1, shadow } = {}) {
  if (!fit) return 0;
  const shown = typed === Infinity ? fit.chars.length : Math.max(0, typed | 0);
  const tx = align === 'center' ? x + w / 2 : x;
  fit.lines.forEach((ln, idx) => {
    if (shown <= ln.start) return;
    let s = fit.chars.slice(ln.start, Math.min(ln.end, shown)).join('');
    if (fit.cut && idx === fit.lines.length - 1 && shown >= ln.end) s += '…';
    if (!s) return;
    const opts = { px: fit.px, weight, color, align, glow, glowBlur, alpha, maxW: 0 };
    if (shadow !== undefined) opts.shadow = shadow;
    drawText(ctx, s, tx, y + idx * fit.lineH + fit.lineH / 2, opts);
  });
  return fit.lines.length * fit.lineH;
}

/** Characters in a typed string, counted the way the page's typewriter counts them. */
export function charCount(s) {
  return Array.from(String(s == null ? '' : s)).length;
}

/**
 * A paragraph widget for a kit panel (kit.paint underneath): set({ key: { text, typed, ... } }) redraws only on
 * a change. opts: { kit, x, y, w, h, startPx, minPx, weight, lineHeight, color, align, glow, glowBlur }.
 * key.text is the full line, key.typed the part the page shows (omit for all of it), key.color overrides.
 */
export function paragraph({ kit, x, y, w, h, startPx, minPx, weight = 600, lineHeight = 1.42, color = '#fdf1ff',
  align = 'left', glow = null, glowBlur = 0, visible = true }) {
  let cacheText = null, cacheFit = null, cacheW = 0, cacheH = 0;
  const widget = kit.paint({ x, y, w, h, visible, key: { text: '', typed: null, color: null },
    draw(ctx, b) {
      const k = b.props.key || {};
      const text = k.text || '';
      if (!text) return;
      if (text !== cacheText || b.w !== cacheW || b.h !== cacheH || !cacheFit) {
        cacheFit = fitParagraph(ctx, text, b.w, b.h, { startPx, minPx, weight, lineHeight });
        cacheText = text; cacheW = b.w; cacheH = b.h;
      }
      const typed = k.typed == null ? Infinity : charCount(k.typed);
      drawParagraph(ctx, cacheFit, typed, b.x, b.y, b.w, { color: k.color || color, weight, align, glow, glowBlur });
    } });
  return widget;
}
