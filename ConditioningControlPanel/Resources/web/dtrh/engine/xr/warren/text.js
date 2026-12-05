/* ============================================================================
 * engine/xr/warren/text.js - the text the kit's one-line widgets cannot set:
 * wrapped paragraphs with the DOM's **bold** spans, italic lines and lines in
 * the monospace face, all at full size (a line that does not fit is cut with
 * an ellipsis rather than shrunk, so nothing drops under the kit's floor).
 * Everything draws into a plain 2D context, so a stub context in a node test
 * can measure and record it.
 * ==========================================================================*/

import { FONT, CSS_PX } from '../ui/theme.js';

/** A CSS font string: weight, size in canvas px, italic, family. */
export function fontStr(px, weight = 700, italic = false, family = FONT) {
  return `${italic ? 'italic ' : ''}${weight} ${Math.round(px)}px ${family}`;
}

/** Split a string on the DOM's ** markers into runs [{ text, bold }] (the how-to cards' idiom). */
export function parseBold(s) {
  const out = [];
  let bold = false;
  for (const part of String(s == null ? '' : s).split('**')) {
    if (part) out.push({ text: part, bold });
    bold = !bold;
  }
  return out;
}

/** Cut a string to fit maxW at its full size, with an ellipsis. */
export function clipText(ctx, s, font, maxW) {
  let t = String(s == null ? '' : s);
  ctx.font = font;
  if (!(maxW > 0) || ctx.measureText(t).width <= maxW) return t;
  while (t.length > 1 && ctx.measureText(t + '…').width > maxW) t = t.slice(0, -1);
  return t + '…';
}

/** Width of a string in a font. */
export function measure(ctx, s, font) {
  ctx.font = font;
  return ctx.measureText(String(s == null ? '' : s)).width;
}

/**
 * Wrap runs [{ text, bold, color? }] into lines no wider than maxW. Each line is
 * { parts: [{ text, bold, color, x, w }], w }. Words keep their spaces; a word wider than a
 * whole line is broken by characters.
 */
export function wrapRuns(ctx, runs, { px, weight = 500, boldWeight = 700, maxW, italic = false, family = FONT }) {
  const lines = [];
  let line = { parts: [], w: 0 };
  const fontFor = (bold) => fontStr(px, bold ? boldWeight : weight, italic, family);
  const push = (text, bold, color) => {
    const w = measure(ctx, text, fontFor(bold));
    const last = line.parts[line.parts.length - 1];
    if (last && last.bold === bold && last.color === color) { last.text += text; last.w += w; }
    else line.parts.push({ text, bold, color, x: line.w, w });
    line.w += w;
  };
  const breakLine = () => {
    // a line never ends in a space it cannot show
    const last = line.parts[line.parts.length - 1];
    if (last && / +$/.test(last.text)) {
      const trimmed = last.text.replace(/ +$/, '');
      const cut = last.w - measure(ctx, trimmed, fontFor(last.bold));
      last.text = trimmed; last.w -= cut; line.w -= cut;
    }
    lines.push(line);
    line = { parts: [], w: 0 };
  };
  for (const run of runs || []) {
    const words = String(run.text || '').split(/(\s+)/).filter((x) => x.length);
    for (const word of words) {
      if (/^\s+$/.test(word)) {
        if (line.parts.length) push(' ', run.bold, run.color);
        continue;
      }
      const ww = measure(ctx, word, fontFor(run.bold));
      if (line.w + ww <= maxW || !line.parts.length) {
        if (ww <= maxW) { push(word, run.bold, run.color); continue; }
        // a single word wider than the line: break it by characters
        let piece = '';
        for (const ch of word) {
          if (line.w + measure(ctx, piece + ch, fontFor(run.bold)) > maxW && piece) {
            push(piece, run.bold, run.color); breakLine(); piece = '';
          }
          piece += ch;
        }
        if (piece) push(piece, run.bold, run.color);
        continue;
      }
      breakLine();
      push(word, run.bold, run.color);
    }
  }
  if (line.parts.length) breakLine();
  return lines;
}

/**
 * Draw wrapped lines from (x, y) (y is the top of the first line). align: left | center.
 * colors: { color, bold } fall back per part; the HUD's soft text shadow keeps text off busy art.
 */
export function drawLines(ctx, lines, x, y, { px, lineH, weight = 500, boldWeight = 700, color = '#fff', boldColor = null,
  align = 'left', maxW = 0, italic = false, family = FONT, alpha = 1, glow = null, glowBlur = 0 }) {
  ctx.save();
  ctx.globalAlpha = alpha;
  ctx.textBaseline = 'middle';
  ctx.textAlign = 'left';
  lines.forEach((ln, i) => {
    const cy = y + i * lineH + lineH / 2;
    const x0 = align === 'center' ? x + (maxW - ln.w) / 2 : x;
    for (const p of ln.parts) {
      ctx.font = fontStr(px, p.bold ? boldWeight : weight, italic, family);
      ctx.fillStyle = p.color || (p.bold && boldColor) || color;
      if (glow && glowBlur > 0) {
        ctx.shadowColor = glow; ctx.shadowBlur = glowBlur; ctx.shadowOffsetY = 0;
        ctx.fillText(p.text, x0 + p.x, cy);
      }
      ctx.shadowColor = 'rgba(0, 0, 0, 0.8)';
      ctx.shadowBlur = 3 * CSS_PX;
      ctx.shadowOffsetY = 1 * CSS_PX;
      ctx.fillText(p.text, x0 + p.x, cy);
    }
  });
  ctx.restore();
}

/** One line of text at full size (cut with an ellipsis to maxW), y is its middle. */
export function drawLine(ctx, s, x, y, { px, weight = 600, color = '#fff', align = 'left', maxW = 0, italic = false,
  family = FONT, alpha = 1, glow = null, glowBlur = 0, letterSpacing = 0 }) {
  if (!s || alpha <= 0) return;
  const font = fontStr(px, weight, italic, family);
  ctx.save();
  if (letterSpacing && 'letterSpacing' in ctx) ctx.letterSpacing = `${Math.round(letterSpacing * px)}px`;
  const t = clipText(ctx, s, font, maxW);
  ctx.globalAlpha = alpha;
  ctx.font = font;
  ctx.textAlign = align;
  ctx.textBaseline = 'middle';
  ctx.fillStyle = color;
  if (glow && glowBlur > 0) {
    ctx.shadowColor = glow; ctx.shadowBlur = glowBlur; ctx.shadowOffsetY = 0;
    ctx.fillText(t, x, y);
  }
  ctx.shadowColor = 'rgba(0, 0, 0, 0.8)';
  ctx.shadowBlur = 3 * CSS_PX;
  ctx.shadowOffsetY = 1 * CSS_PX;
  ctx.fillText(t, x, y);
  ctx.restore();
}
