/* ============================================================================
 * dome/cut/stream/panels.js - the stream lane's in-scene panels, built on the
 * DtRH headset UI kit (dtrh/engine/xr/ui/, imported where it sits): the
 * picker, the loading card, the countdown and the result card. Each is one
 * canvas-texture quad (one draw call) that redraws only on a change; a press
 * is a kit button, so the trigger (the kit's ray targets) and the flat page's
 * mouse (stream/pointer.js) press the same widgets.
 *
 * The picker (owner: "fewest clicks"): three rolled video cards (poster,
 * title, length, beat mark, a mark on the hand-picked ones), a length row
 * (5 min, 10 min, 20 min, full: a length no shown video reaches is not
 * offered) and "roll again". ONE press on a card picks it and starts.
 * Copy is lower case, dry, gender neutral.
 *
 * THREE, the kit and the canvas factory are handed in, so this file imports
 * only the pure flow rules and runs in node tests on fakes.
 * ==========================================================================*/

import { lenLabel, cardLine, beatWords, clockLabel, trackLine, MODE_PILLS, DIFF_PILLS, cardShow, POOL_WORDS, PAGE, pageLine } from './flow.js';
import { WORDS as SCORE_WORDS, scoreLabel, drawStar, drawStarRow } from '../score/look.js';   // pass 15 (lane SCORE)
// pass 31 (lane HOUSE, the stale tab trap): this lane is loaded lazily and core/bridge.js at the house's boot, so the
// line is read through the module's namespace: a tab whose bridge.js predates the export still mounts the picker (the
// blocked card then says needApp's words) instead of failing to load the whole stream lane
import * as bridgeModule from '../../core/bridge.js';

/** Lane LINK: a line longer than max characters split at the space nearest its middle, else null. */
export function splitLine(t, max = 70) {
  const s = String(t || '');
  if (s.length <= max) return null;
  const mid = s.length / 2;
  let at = -1;
  for (let i = 0; i < s.length; i++) if (s[i] === ' ' && (at < 0 || Math.abs(i - mid) < Math.abs(at - mid))) at = i;
  return at > 0 ? [s.slice(0, at), s.slice(at + 1)] : null;
}

const NEED_APP = 'Sessions and Play need the CCP app on your PC: open CCP on your PC, go to its VR page, and keep the PC and this headset on the same Wi-Fi';
export const COPY = Object.freeze({
  pickTitle: 'pick a video',
  pickSub: 'one press on a card starts it. the video is the music and the room.',
  length: 'length',
  roll: 'roll again',
  picked: 'picked',
  noPool: 'no video list here. start the page from serve-cut.mjs, or play without a video.',
  free: 'play without a video',
  loading: 'loading',
  fetching: 'asking the site for the video',
  buffering: 'filling the first seconds',
  failed: 'that video would not load',
  // lane PAGE (PROPOSAL, waiting on the owner): the site with no CCP app connected
  // lane LINK (2026-12-11): what to do in plain words
  needApp: NEED_APP,
  // preview bug 2 (owner's pick A): the website says the CCP app runs and the trusted PC does not answer
  blocked: bridgeModule.BLOCKED_LINE || NEED_APP,
  retry: 'try again',
  another: 'another',
  again: 'again',
  start: 'press to start',
  startWhy: 'the browser wants one press before the sound can play',
  done: 'done',
  best: 'best combo',
  // round 5 (lane TAKE): the way into record mode from the picker
  record: 'record a level',
  recordOff: 'play instead',
  pickRecord: 'pick a video to record',
  pickRecordSub: 'press when something should be there to shoot. the video plays, nothing comes.',
  // round 8 (lane OVER): recording over a catalogue level, and the pill that switches it
  pickOverSub: 'press when something should be there. the level plays itself, your presses join it.',
  overOn: 'over the level',
  overOff: 'blank',
  // round 9 (lane HOUSE): theater mode, the row of four pills under the length row, and its end card
  mode: 'mode',
  modeSub: Object.freeze({
    play: 'one press on a card starts it. the video is the music and the room.',
    watch: 'one press starts it. the video and the room only. both grips leave.',
    bubbles: 'look at a bubble or shoot it to pop it. both grips leave.',
    deeper: 'the room performs the catalogue track. both grips leave.',
  }),
  watched: 'watched',
  // round 10 (lane LEVELS): the difficulty row, shown when the mode is play
  difficulty: 'difficulty',
});

const GAP = 40;

/**
 * createPickPanel({ THREE, kit, createCanvas, onPick(i), onLen(len), onRoll(), onFree(), onRecord?(), recording? })
 * -> { panel, show({ cards, lengths, len, noPool }), setPoster(i, img) }
 * cards = [{ id, title, duration, mark, picked }]; lengths = the offered LENGTHS values. Round 5 (lane TAKE): with
 * onRecord a small button at the top right switches record mode (the owner makes a level by pressing while the video
 * plays); recording says which mode the page is in (the title and that button follow it).
 *
 * Doors fold-in (lane HOUSE, 2026-12-10): with house = { kind: 'session' | 'play', copy, pills, onHouse(v), onBack(),
 * yLine?(panel, x, y, w, h), maxPills? } the picker is the Hypnodrome house's (dome/house/): the title, sub line, row label and
 * hint are the house's words (copy = { title, sub, row, back, hint(v) }), the record button, the length row, roll
 * again and the mode row are gone, one row of pills (the house's `pills`: plain / deeper, or easy / medium / hard)
 * stands where the length row stood with a hint line under it, and the bottom row holds a back button and the Y line
 * (yLine, the help lane's helper, draws it). The house's kind, words and pills are read again at each show (one
 * picker serves both doors: maxPills buttons are made and each takes its label from the pills in force). Without
 * house nothing here changes.
 *
 * Lane PICKER (2026-12-10, the owner: "in the level picker I got no way to scroll or select other levels"): the
 * house's picker is a page of every level, PAGE.cols cards across (the cards as wide as before) and PAGE.rows down,
 * and at the right end of the pills row two arrows with "page n of m" between them (up: the page before, down: the
 * next, dim at the ends; house.onPage(step)). show() takes page and pages (and the page's posters when they are
 * already loaded, so a page turn draws once); setPosters() hands a page's posters over together.
 */
export const GRID = Object.freeze({ rowGap: 28, arrowW: 170 });
export function createPickPanel({ THREE, kit, createCanvas, onPick, onLen, onRoll, onFree, onRecord = null, recording = false, onOver = null, onMode = null, onDiff = null, width = 2100, renderOrder = 1012, house = null }) {
  const { createPanel, button, paint, textPx, CSS_PX, COLORS, plate, drawText, drawCover, imageReady } = kit;
  const W = width, PAD = 60;
  const grid = !!house;
  const nCells = grid ? PAGE.size : 3;
  const cols = 3;
  const cardW = Math.floor((W - PAD * 2 - GAP * 2) / 3);
  const posterH = Math.round(cardW * 9 / 16);
  const inset = Math.round(10 * CSS_PX);
  const cardsTop = PAD + 120 + 80;
  const cardH = inset + posterH + 24 + Math.round(textPx('body') * 1.3) + Math.round(textPx('small') * 1.3) * (house ? 1 : 2) + 30;
  const gridH = grid ? PAGE.rows * cardH + (PAGE.rows - 1) * GRID.rowGap : cardH;
  const rowTop = cardsTop + gridH + 50;
  const rowH = Math.round(textPx('body') * 1.7);
  // the house's rows: its pills, the hint line under them, then the back button and the Y line
  const hintLineH = Math.round(textPx('small') * 1.3);
  const hintH = hintLineH * 2 + Math.round(textPx('small') * 0.3);   // two lines: the hints are long sentences
  const houseBottom = rowTop + rowH + 16 + hintH + 40;
  if (house) { onMode = null; onDiff = null; onRecord = null; }
  // round 9 (lane HOUSE): with onMode, a second row under the length row: play, watch, deeper (round 11)
  const modeRow = typeof onMode === 'function';
  const modeTop = rowTop + rowH + 30;
  // round 10 (lane LEVELS): with onDiff (and the mode row), a third row: easy, medium, hard, shown when the mode is play
  const diffRow = modeRow && typeof onDiff === 'function';
  const diffTop = modeTop + rowH + 30;
  const H = house ? houseBottom + rowH + PAD : (diffRow ? diffTop : modeRow ? modeTop : rowTop) + rowH + PAD;
  const panel = createPanel({ THREE, createCanvas, width: W, height: H, background: 'card', name: 'cut-pick', renderOrder });

  const noPosters = () => new Array(nCells).fill(null);
  const state = { cards: [], lengths: [], len: 300, noPool: false, posters: noPosters(), canRoll: true, lineMode: 'play', over: null,
    mode: 'play', lit: { play: true, watch: true, bubbles: true, deeper: true }, diff: 'easy', diffOn: false, house: null, houseLit: null, totals: null,
    page: 0, pages: 1 };

  const head = panel.add(paint({ x: 0, y: 0, w: W, h: cardsTop, key: 'head', draw: (c) => {
    if (house) {
      // pass 15 (lane SCORE): the Play picker's totals in the title's corners: the stars earned of the stars there are at
      // the left, the time played at the right
      if (state.totals) {
        const tw = (W - PAD * 2) * 0.3;
        drawStar(c, PAD + 26, PAD + 55, 22, true, { glow: 8 * CSS_PX });
        drawText(c, state.totals.stars, PAD + 62, PAD + 55, { px: textPx('small'), weight: 800, color: COLORS.gold, align: 'left', maxW: tw - 62 });
        drawText(c, state.totals.played, W - PAD, PAD + 55, { px: textPx('small'), weight: 700, color: COLORS.hudText, alpha: 0.85, align: 'right', maxW: tw });
      }
      drawText(c, house.copy.title, W / 2, PAD + 55, { px: textPx('title'), weight: 800, color: COLORS.hudText, align: 'center', glow: COLORS.countdownGlow, glowBlur: 16 * CSS_PX });
      drawText(c, house.copy.sub, W / 2, PAD + 150, { px: textPx('small'), weight: 500, color: COLORS.hudText, alpha: 0.8, align: 'center', maxW: W - PAD * 2 });
      return;
    }
    drawText(c, recording ? COPY.pickRecord : COPY.pickTitle, W / 2, PAD + 55, { px: textPx('title'), weight: 800, color: COLORS.hudText, align: 'center', glow: COLORS.countdownGlow, glowBlur: 16 * CSS_PX });
    const sub = recording ? (state.over ? COPY.pickOverSub : COPY.pickRecordSub) : modeRow ? (COPY.modeSub[state.mode] || COPY.pickSub) : COPY.pickSub;
    drawText(c, sub, W / 2, PAD + 150, { px: textPx('small'), weight: 500, color: COLORS.hudText, alpha: 0.8, align: 'center', maxW: W - PAD * 2 });
  } }));
  const recW = Math.round(textPx('small') * 7.2), recH = Math.round(textPx('small') * 1.8);
  const rec = panel.add(button({ x: W - PAD - recW, y: PAD - 20, w: recW, h: recH, size: 'small', label: recording ? COPY.recordOff : COPY.record,
    primary: !!recording, visible: typeof onRecord === 'function', onPress: () => { if (typeof onRecord === 'function') onRecord(); } }));

  const cells = Array.from({ length: nCells }, (_, i) => {
    const x = PAD + (i % cols) * (cardW + GAP), y = cardsTop + Math.floor(i / cols) * (cardH + GRID.rowGap);
    const b = panel.add(button({ x, y, w: cardW, h: cardH, label: '', radius: 14, onPress: () => { if (typeof onPick === 'function') onPick(i); } }));
    const art = panel.add(paint({ x, y, w: cardW, h: cardH, key: null, draw: (c) => {
      const v = state.cards[i];
      if (!v) return;
      const img = state.posters[i];
      const px = x + inset, pw = cardW - inset * 2;
      if (imageReady(img)) drawCover(c, img, px, y + inset, pw, posterH, 10 * CSS_PX);
      else plate(c, px, y + inset, pw, posterH, { radius: 10 * CSS_PX, fill: 'rgba(255, 105, 180, 0.08)' });
      if (v.picked) {
        const tw = Math.round(textPx('small') * 3.4), th = Math.round(textPx('small') * 1.4);
        plate(c, px + 14, y + inset + 14, tw, th, { radius: 999, fill: 'rgba(20, 8, 20, 0.78)', ring: COLORS.pink });
        drawText(c, COPY.picked, px + 14 + tw / 2, y + inset + 14 + th / 2, { px: textPx('small'), weight: 700, color: COLORS.hudText, align: 'center' });
      }
      // pass 15 (lane SCORE): on a level in Play, a strip along the poster's foot with the three stars (easy, medium,
      // hard, lit once passed), and the best score on the difficulty in force on a line under the title, at its right
      const best = v.rec && v.rec.best != null ? SCORE_WORDS.best(scoreLabel(v.rec.best)) : null;
      if (v.rec) {
        const sh = Math.round(textPx('title') * 1.2), sy = y + inset + posterH - sh;
        plate(c, px, sy, pw, sh, { radius: 10 * CSS_PX, fill: 'rgba(9, 4, 15, 0.84)' });
        const r = sh * 0.36;
        drawStarRow(c, px + 24 + r, sy + sh / 2, r, v.rec.stars, { step: r * 2.5, glow: 10 * CSS_PX, line: 1.5 * CSS_PX });
      }
      const ty = y + inset + posterH + 24;
      const tl = Math.round(textPx('body') * 1.3), sl = Math.round(textPx('small') * 1.3);
      drawText(c, String(v.title || v.id), px, ty + tl / 2, { px: textPx('body'), weight: 700, color: '#ffffff', maxW: pw });
      // the house's card: one small line, the video's length (every house card plays its catalogue track, so the line
      // says nothing more, and the track's author is never named)
      // round 14 (lane POOL-A): in the session picker a video with no Deeper show says so after its length, before the pick
      if (house) {
        const noShow = house.kind === 'session' && !!v.track && !cardShow(v.track);
        drawText(c, [clockLabel(v.duration) || '', noShow ? POOL_WORDS.noShow : ''].filter(Boolean).join('  ·  '), px, ty + tl + sl / 2,
          { px: textPx('small'), weight: 600, color: COLORS.hudText, alpha: 0.85, maxW: best ? pw * 0.3 : pw });
        if (best) drawText(c, best, px + pw, ty + tl + sl / 2, { px: textPx('small'), weight: 800, color: COLORS.gold, align: 'right', maxW: pw * 0.68 });
        return;
      }
      drawText(c, cardLine(v, state.len), px, ty + tl + sl / 2, { px: textPx('small'), weight: 600, color: COLORS.hudText, alpha: 0.85, maxW: pw });
      // round 6 (lane TRACKS): a level made from a catalogue track says whose track it is in place of the beat line;
      // round 8 (lane OVER): the line the stream lane gives a card (lineMode: his take on it, or in record mode what a
      // press records) in its place
      if (v.track || state.lineMode !== 'play') {
        const line = trackLine(v, state.lineMode);
        const k = line.length > 26 ? 0.75 : line.length > 20 ? 0.85 : 1;   // a longer line is drawn a little smaller, never cut
        drawText(c, line, px, ty + tl + sl + sl / 2, { px: textPx('small') * k, weight: 600, color: COLORS.hudText, alpha: 0.75, maxW: best ? pw * 0.5 : pw });
      }
      else {
        const beat = beatWords(v.mark) + (v.bpm ? `  ·  ${Math.round(v.bpm)} bpm` : '');
        drawText(c, beat, px, ty + tl + sl + sl / 2, { px: textPx('small'), weight: 600, color: v.mark === 'strong' ? COLORS.streak : COLORS.hudText, alpha: v.mark === 'none' ? 0.55 : 0.85, maxW: best ? pw * 0.5 : pw });
      }
      if (best) drawText(c, best, px + pw, ty + tl + sl + sl / 2, { px: textPx('small'), weight: 800, color: COLORS.gold, align: 'right', maxW: pw * 0.48 });
    } }));
    art.hit = () => null;   // the art never takes the ray: the press reaches the card under it
    return { b, art };
  });

  // the length row: a label, the offered lengths as pills, roll again at the right
  const labelW = Math.round(textPx('small') * 4.2);
  const lenRowLabel = panel.add(paint({ x: PAD, y: rowTop, w: labelW, h: rowH, key: 'len-label', visible: !house, draw: (c) => {
    drawText(c, COPY.length, PAD, rowTop + rowH / 2, { px: textPx('small'), weight: 700, color: COLORS.hudText, alpha: 0.75 });
  } }));
  const pillW = Math.round(textPx('body') * 4.1);
  const pills = [300, 600, 1200, null].map((len, k) => panel.add(button({ x: PAD + labelW + k * (pillW + 24), y: rowTop, w: pillW, h: rowH,
    label: lenLabel(len), onPress: () => { if (typeof onLen === 'function') onLen(len); } })));
  const rollW = Math.round(textPx('body') * 6.4);
  const roll = panel.add(button({ x: W - PAD - rollW, y: rowTop, w: rollW, h: rowH, label: COPY.roll, onPress: () => { if (typeof onRoll === 'function') onRoll(); } }));
  // round 8 (lane OVER): in record mode, one small two-state pill beside the length pills: over the level or blank
  const overW = Math.round(textPx('small') * 9.4);
  const overPill = panel.add(button({ x: PAD + labelW, y: rowTop, w: overW, h: rowH, size: 'small', label: COPY.overOn, visible: false,
    onPress: () => { if (typeof onOver === 'function') onOver(!state.over); } }));
  // round 9 (lane HOUSE): the mode row (hidden while recording a take, which is its own way in); round 11: play, watch, deeper
  const MODES_ROW = MODE_PILLS;
  const modeLabel = modeRow ? panel.add(paint({ x: PAD, y: modeTop, w: labelW, h: rowH, key: 'mode-label', visible: !recording, draw: (c) => {
    drawText(c, COPY.mode, PAD, modeTop + rowH / 2, { px: textPx('small'), weight: 700, color: COLORS.hudText, alpha: 0.75 });
  } })) : null;
  const modeW = Math.round(pillW * 1.3);   // "deeper" is longer than the lengths
  const modePills = modeRow ? MODES_ROW.map((m, k) => panel.add(button({ x: PAD + labelW + k * (modeW + 24), y: modeTop, w: modeW, h: rowH,
    label: m, visible: !recording, onPress: () => { if (state.lit[m]) onMode(m); } }))) : [];
  // round 10 (lane LEVELS): the difficulty row (its label is wider than the others, so the pills start after it)
  const diffLabelW = Math.round(textPx('small') * 5.8);
  const diffLabel = diffRow ? panel.add(paint({ x: PAD, y: diffTop, w: diffLabelW, h: rowH, key: 'diff-label', visible: false, draw: (c) => {
    drawText(c, COPY.difficulty, PAD, diffTop + rowH / 2, { px: textPx('small'), weight: 700, color: COLORS.hudText, alpha: 0.75 });
  } })) : null;
  const diffPills = diffRow ? DIFF_PILLS.map((d, k) => panel.add(button({ x: PAD + diffLabelW + k * (modeW + 24), y: diffTop, w: modeW, h: rowH,
    label: d, visible: false, onPress: () => { if (state.diffOn) onDiff(d); } }))) : [];
  // with no pool: one line and one button in place of the cards
  const none = panel.add(paint({ x: PAD, y: cardsTop, w: W - PAD * 2, h: gridH, key: 'none', visible: false, draw: (c) => {
    drawText(c, COPY.noPool, W / 2, cardsTop + cardH * 0.35, { px: textPx('body'), weight: 600, color: COLORS.hudText, align: 'center', maxW: W - PAD * 2 });
  } }));
  none.hit = () => null;
  const freeW = Math.round(textPx('body') * 8);
  const free = panel.add(button({ x: (W - freeW) / 2, y: cardsTop + cardH * 0.6, w: freeW, h: rowH, label: COPY.free, primary: true, visible: false,
    onPress: () => { if (typeof onFree === 'function') onFree(); } }));

  // the house's rows (doors fold-in): its label and pills where the length row stood, the hint under them, then back
  // and the Y line
  let housePills = [], houseLabel = null, houseHint = null, houseBack = null, houseY = null, arrows = [], pageText = null;
  if (house) {
    const hl = Math.round(textPx('small') * 5.8);
    houseLabel = panel.add(paint({ x: PAD, y: rowTop, w: hl, h: rowH, key: 'house-label', draw: (c) => {
      drawText(c, house.copy.row, PAD, rowTop + rowH / 2, { px: textPx('small'), weight: 700, color: COLORS.hudText, alpha: 0.75 });
    } }));
    const pw = Math.round(pillW * 1.3);
    const nPills = Math.max(house.pills.length, house.maxPills | 0);
    housePills = Array.from({ length: nPills }, (_, k) => panel.add(button({ x: PAD + hl + k * (pw + 24), y: rowTop, w: pw, h: rowH, label: house.pills[k] || '',
      onPress: () => { const v = house.pills[k]; if (v && (!state.houseLit || state.houseLit[v] !== false)) { if (typeof house.onHouse === 'function') house.onHouse(v); } } })));
    const hy = rowTop + rowH + 16;
    houseHint = panel.add(paint({ x: PAD, y: hy, w: W - PAD * 2, h: hintH, key: 'house-hint', draw: (c) => {
      const line = typeof house.copy.hint === 'function' ? house.copy.hint(state.house) : house.copy.hint;
      const px = textPx('small'), maxW = W - PAD * 2 - hl - GRID.arrowW - 24;   // lane PICKER: the arrow down stands at its right
      c.font = kit.fontOf ? kit.fontOf(px, 500) : `500 ${px}px sans-serif`;
      const lines = [];
      for (const word of String(line || '').split(' ').filter(Boolean)) {
        const last = lines.length ? lines[lines.length - 1] : null;
        if (last != null && c.measureText(last + ' ' + word).width <= maxW) lines[lines.length - 1] = last + ' ' + word; else lines.push(word);
      }
      const y0 = hy + hintH / 2 - (Math.min(2, lines.length) - 1) * hintLineH / 2;
      lines.slice(0, 2).forEach((l, k) => drawText(c, l, PAD + hl, y0 + k * hintLineH, { px, weight: 500, color: COLORS.hudText, alpha: 0.78, maxW }));
    } }));
    houseHint.hit = () => null;
    const bw = Math.round(textPx('body') * 3.6);
    houseBack = panel.add(button({ x: PAD, y: houseBottom, w: bw, h: rowH, size: 'small', label: house.copy.back,
      onPress: () => { if (typeof house.onBack === 'function') house.onBack(); } }));
    // the Y line, centred on the bottom row: the help lane's helper when it is handed in
    if (typeof house.yLine === 'function') { try { houseY = house.yLine(panel, PAD + bw + 40, houseBottom, W - (PAD + bw + 40) * 2, rowH) || null; } catch (e) { houseY = null; } }
    // lane PICKER: at the right end, the arrow up (the page before) in the pills row and the arrow down (the next page)
    // under it, beside the hint, as the stick moves; "page n of m" just left of the arrow up. Each arrow is a pill-high
    // button drawn as a triangle, so no font is needed.
    const ah = rowH, aw = GRID.arrowW, ax = W - PAD - aw;
    const pillsEnd = PAD + hl + nPills * (pw + 24);
    arrows = [-1, 1].map((step) => {
      const y = step < 0 ? rowTop : hy;
      const b = panel.add(button({ x: ax, y, w: aw, h: ah, label: '', radius: 999,
        onPress: () => { if (typeof house.onPage === 'function') house.onPage(step); } }));
      const art = panel.add(paint({ x: ax, y, w: aw, h: ah, key: null, draw: (c) => {
        const s = ah * 0.28, cx = ax + aw / 2, cy = y + ah / 2, d = step < 0 ? -1 : 1;
        c.save();
        c.globalAlpha = b.props.enabled ? 1 : 0.28;
        c.fillStyle = COLORS.hudText;
        c.beginPath();
        c.moveTo(cx - s, cy - d * s * 0.55); c.lineTo(cx + s, cy - d * s * 0.55); c.lineTo(cx, cy + d * s * 0.75);
        c.closePath(); c.fill();
        c.restore();
      } }));
      art.hit = () => null;   // the art never takes the ray: the press reaches the arrow under it
      return { b, art, step };
    });
    const lx = pillsEnd + 16, lw = ax - 20 - lx;
    pageText = panel.add(paint({ x: lx, y: rowTop, w: lw, h: ah, key: 'page', draw: (c) => {
      drawText(c, pageLine(state.page, state.pages), lx + lw, rowTop + ah / 2, { px: textPx('small'), weight: 700, color: COLORS.hudText, alpha: 0.9, align: 'right', maxW: lw });
    } }));
    pageText.hit = () => null;
  }

  function sync() {
    const n = state.cards.length;
    cells.forEach((cell, i) => {
      const v = state.cards[i];
      cell.b.set({ visible: !state.noPool && !!v });
      cell.art.set({ visible: !state.noPool && !!v, key: v ? `${v.id}:${state.len}:${state.posters[i] ? 1 : 0}:${state.lineMode}:${v.take ? v.take.n + (v.take.over ? 'o' : 'b') : ''}${house ? ':' + house.kind : ''}${v.rec ? ':' + JSON.stringify(v.rec) : ''}` : null });
    });
    let slot = 0;
    pills.forEach((p, k) => {
      const len = [300, 600, 1200, null][k];
      const offered = state.lengths.includes(len);
      p.set({ visible: !state.noPool && offered, primary: offered && len === state.len, x: PAD + labelW + slot * (pillW + 24) });
      if (offered) slot++;
    });
    head.set({ key: 'head:' + state.over + ':' + state.mode });
    modePills.forEach((p, k) => {
      const m = MODES_ROW[k];
      p.set({ visible: !recording && !state.noPool, primary: m === state.mode, enabled: !!state.lit[m] });
    });
    if (modeLabel) modeLabel.set({ visible: !recording && !state.noPool });
    const diffVisible = !recording && !state.noPool && state.diffOn;
    diffPills.forEach((p, k) => p.set({ visible: diffVisible, primary: DIFF_PILLS[k] === state.diff }));
    if (diffLabel) diffLabel.set({ visible: diffVisible });
    overPill.set({ visible: !state.noPool && state.over != null, label: state.over ? COPY.overOn : COPY.overOff, primary: !!state.over,
      x: PAD + labelW + slot * (pillW + 24) + 24 });
    roll.set({ visible: !state.noPool && n > 0 && state.canRoll });   // round 6: hidden when there is nothing else to roll
    none.set({ visible: state.noPool });
    free.set({ visible: state.noPool });
    if (house) {
      // the house's picker: no length row, no roll, no over pill, no record; its own row of pills and its hint
      for (const p of pills) p.set({ visible: false });
      lenRowLabel.set({ visible: false });
      roll.set({ visible: false });
      overPill.set({ visible: false });
      rec.set({ visible: false });
      free.set({ visible: false });
      head.set({ key: 'house-head:' + house.kind + ':' + (state.totals ? state.totals.stars + state.totals.played : '') });
      housePills.forEach((p, k) => {
        const v = house.pills[k];
        p.set({ label: v || '', visible: !!v && !state.noPool, primary: v === state.house, enabled: !state.houseLit || state.houseLit[v] !== false });
      });
      if (houseLabel) houseLabel.set({ visible: !state.noPool, key: 'house-label:' + house.kind });
      if (houseHint) houseHint.set({ visible: !state.noPool, key: 'hint:' + house.kind + ':' + state.house });
      // lane PICKER: the arrows and the page line show when there is more than one page; an arrow at an end is dim
      const paged = !state.noPool && state.pages > 1;
      for (const a of arrows) {
        const on = a.step < 0 ? state.page > 0 : state.page < state.pages - 1;
        a.b.set({ visible: paged, enabled: on });
        a.art.set({ visible: paged, key: 'arrow:' + a.step + ':' + on });
      }
      if (pageText) pageText.set({ visible: paged, key: 'page:' + state.page + ':' + state.pages });
    }
  }

  return {
    panel,
    height: H,
    /**
     * Round 8 (lane OVER): over (null: no pill; true or false: the pill shows and says "over the level" or "blank") and
     * lineMode ('play' | 'over' | 'blank': the small line each card shows, flow.js trackLine).
     */
    show({ cards = [], lengths = [], len = 300, noPool = false, canRoll = true, over = null, lineMode = 'play', mode = 'play', lit = null, diff = 'easy', diffOn = null,
      houseValue = null, houseLit = null, totals = null, page = 0, pages = 1, posters = null } = {}) {
      state.totals = totals && totals.stars ? { stars: String(totals.stars), played: String(totals.played || '') } : null;   // pass 15 (lane SCORE): the house's totals, or none
      const same = cards.length === state.cards.length && cards.every((v, i) => state.cards[i] && state.cards[i].id === v.id);
      if (!same) state.posters = noPosters();
      // lane PICKER: the page in force, and the page's posters already loaded (a page turn then draws once)
      state.pages = Math.max(1, pages | 0); state.page = Math.max(0, Math.min(state.pages - 1, page | 0));
      if (Array.isArray(posters)) posters.slice(0, nCells).forEach((img, i) => { if (img) state.posters[i] = img; });
      // doors fold-in: the house's pill in force, and which of its pills can be pressed (deeper needs a catalogue level)
      if (house) { state.house = house.pills.includes(houseValue) ? houseValue : house.pills[0]; state.houseLit = houseLit || null; }
      state.cards = cards.slice(0, nCells); state.lengths = lengths.slice(); state.len = len; state.noPool = !!noPool; state.canRoll = canRoll !== false;
      state.over = over == null ? null : !!over; state.lineMode = lineMode === 'over' || lineMode === 'blank' ? lineMode : 'play';
      // round 9 (lane HOUSE): the mode in force lights its pill; lit says which pills can be pressed (deeper needs a track)
      state.mode = MODES_ROW.includes(mode) ? mode : 'play';
      if (lit) for (const m of MODES_ROW) state.lit[m] = lit[m] !== false;
      // round 10 (lane LEVELS): the difficulty in force lights its pill; the row shows in mode play (diffOn, else the mode)
      state.diff = DIFF_PILLS.includes(diff) ? diff : 'easy';
      state.diffOn = diffOn == null ? state.mode === 'play' : !!diffOn;
      sync();
    },
    setPoster(i, img) { state.posters[i] = img; sync(); },
    /** Lane PICKER: several posters at once ([i, img] pairs), one change to draw. */
    setPosters(pairs) { for (const [i, img] of pairs || []) if (i >= 0 && i < nCells) state.posters[i] = img; sync(); },
    get state() { return state; },
    cells, pills, roll, free, rec, overPill, modePills, diffPills,
    /** Doors fold-in: the house's pills, back button and Y line (empty or null without house). */
    housePills, houseBack, houseY,
    /** Lane PICKER: the house's arrows ([{ b, art, step }], up then down; empty without house) and its page line. */
    arrows, pageText,
  };
}

/** Lane DOME (2026-12-11): a sentence wrapped into lines no wider than maxW at the measure's font (greedy, by words;
 *  a single word wider than maxW keeps a line of its own). Pure but for measure.measureText. */
export function wrapWords(measure, text, maxW) {
  const words = String(text || '').split(/\s+/).filter(Boolean);
  const lines = [];
  let cur = '';
  for (const w of words) {
    const next = cur ? cur + ' ' + w : w;
    if (cur && measure.measureText(next).width > maxW) { lines.push(cur); cur = w; } else cur = next;
  }
  if (cur) lines.push(cur);
  return lines;
}

/** Lane DOME: the failure card's explanation block holds this many lines at the title's size (the need-the-CCP-app
 *  words take four); a longer text steps down to the body size, never to the small size LINK's still showed. */
export const FAIL_LINES = 4;

/**
 * The failure card's lines for a text: at the title's size when they fit in FAIL_LINES, else at the body size, cut to
 * what the block holds. -> { px, lineH, lines }. kit gives textPx and fontOf; measure is a 2D context.
 */
export function failLines(kit, measure, text, maxW) {
  const blockH = FAIL_LINES * Math.round(kit.textPx('title') * 1.25);
  for (const step of ['title', 'body']) {
    const px = kit.textPx(step), lineH = Math.round(px * 1.25);
    measure.font = kit.fontOf ? kit.fontOf(px, 600) : `600 ${px}px sans-serif`;
    const lines = wrapWords(measure, text, maxW);
    if (lines.length * lineH <= blockH || step === 'body') return { px, lineH, lines: lines.slice(0, Math.max(1, Math.floor(blockH / lineH))) };
  }
  return { px: kit.textPx('body'), lineH: Math.round(kit.textPx('body') * 1.25), lines: [] };
}

/** The loading card: the video's title, a bar for the first seconds, a status line; on a failure, two buttons.
 *  Lane DOME (2026-12-11, LINK's still of the need-the-CCP-app card): on a failure the explanation is wrapped at the
 *  title's size (failLines) in a block of FAIL_LINES lines, so every line reads at headset distance; the card is
 *  wider and taller to hold it, and while loading the bar and its line sit in the middle of that block. */
export function createLoadPanel({ THREE, kit, createCanvas, onRetry, onAnother, onStart, width = 1800, renderOrder = 1012 }) {
  const { createPanel, button, paint, bar, textPx, COLORS, drawText } = kit;
  const W = width, PAD = 56;
  const rowH = Math.round(textPx('body') * 1.7);
  const blockTop = PAD + 200, blockH = FAIL_LINES * Math.round(textPx('title') * 1.25);
  const H = blockTop + blockH + 40 + rowH + PAD;
  const panel = createPanel({ THREE, createCanvas, width: W, height: H, background: 'card', name: 'cut-load', renderOrder });
  const st = { title: '', line: COPY.fetching, failed: false, waitStart: false, heading: '' };   // pass 30 (lane LIVE): heading, the waiting card's own title
  const meterY = blockTop + Math.round(blockH / 2) - 60;
  const head = panel.add(paint({ x: 0, y: 0, w: W, h: H - rowH - PAD - 20, key: '', draw: (c) => {
    drawText(c, st.failed ? COPY.failed : st.waitStart ? COPY.start : st.heading || COPY.loading, W / 2, PAD + 50, { px: textPx('title'), weight: 800, color: COLORS.hudText, align: 'center', maxW: W - PAD * 2 });
    drawText(c, st.title, W / 2, PAD + 140, { px: textPx('body'), weight: 600, color: '#ffffff', align: 'center', maxW: W - PAD * 2 });
    if (st.failed) {
      c.save();
      const f = failLines(kit, c, st.line, W - PAD * 2);
      c.restore();
      const top = blockTop + Math.round((blockH - f.lines.length * f.lineH) / 2);
      f.lines.forEach((t, i) => drawText(c, t, W / 2, top + i * f.lineH + f.lineH / 2, { px: f.px, weight: 600, color: COLORS.hudText, align: 'center', maxW: W - PAD * 2 }));
      return;
    }
    // loading: the status line under the bar, at the body size
    drawText(c, st.line, W / 2, meterY + 36 + 70, { px: textPx('body'), weight: 500, color: COLORS.hudText, alpha: 0.85, align: 'center', maxW: W - PAD * 2 });
  } }));
  const meter = panel.add(bar({ x: PAD * 2, y: meterY, w: W - PAD * 4, h: 36, value: 0 }));
  const bw = Math.round(textPx('body') * 5);
  const retry = panel.add(button({ x: W / 2 - bw - 20, y: H - PAD - rowH, w: bw, h: rowH, label: COPY.retry, visible: false, onPress: () => onRetry && onRetry() }));
  const other = panel.add(button({ x: W / 2 + 20, y: H - PAD - rowH, w: bw, h: rowH, label: COPY.another, visible: false, onPress: () => onAnother && onAnother() }));
  const start = panel.add(button({ x: (W - bw * 1.4) / 2, y: H - PAD - rowH, w: bw * 1.4, h: rowH, label: COPY.start, primary: true, visible: false, onPress: () => onStart && onStart() }));
  function sync() {
    head.set({ key: `${st.title}|${st.line}|${st.failed}|${st.waitStart}|${st.heading}` });
    meter.set({ visible: !st.failed && !st.waitStart });
    retry.set({ visible: st.failed }); other.set({ visible: st.failed });
    start.set({ visible: st.waitStart });
  }
  return {
    panel,
    set({ title, line, progress, failed, waitStart, heading } = {}) {
      if (title !== undefined) st.title = String(title || '');
      if (line !== undefined) st.line = String(line || '');
      if (failed !== undefined) st.failed = !!failed;
      if (waitStart !== undefined) st.waitStart = !!waitStart;
      if (heading !== undefined) st.heading = String(heading || '');
      if (progress !== undefined) meter.set({ value: progress });
      sync();
    },
    get state() { return { ...st, progress: meter.props.value }; },
    retry, other, start,
  };
}

/** The countdown: one big number (3, 2, 1) over the video's title, floating text with no card. */
export function createCountPanel({ THREE, kit, createCanvas, width = 1100, renderOrder = 1012 }) {
  const { createPanel, paint, textPx, CSS_PX, COLORS, drawText } = kit;
  const W = width, H = Math.round(textPx('countdown') * 1.5 + textPx('body') * 2.2);
  const panel = createPanel({ THREE, createCanvas, width: W, height: H, background: null, name: 'cut-count', renderOrder });
  const st = { n: 3, title: '' };
  const p = panel.add(paint({ x: 0, y: 0, w: W, h: H, key: '', draw: (c) => {
    drawText(c, String(st.n), W / 2, textPx('countdown') * 0.75, { px: textPx('countdown'), weight: 900, color: COLORS.countdown, align: 'center', glow: COLORS.countdownGlow, glowBlur: 28 * CSS_PX });
    drawText(c, st.title, W / 2, H - textPx('body') * 0.9, { px: textPx('body'), weight: 600, color: COLORS.hudText, alpha: 0.85, align: 'center', maxW: W - 40 });
  } }));
  p.hit = () => null;
  return {
    panel,
    set({ n, title } = {}) { if (n !== undefined) st.n = n; if (title !== undefined) st.title = String(title || ''); p.set({ key: `${st.n}|${st.title}` }); },
    get state() { return { ...st }; },
  };
}

/** The result card: the score, the best combo and the counts, then "again" and "another". */
export function createDonePanel({ THREE, kit, createCanvas, onAgain, onAnother, width = 1400, renderOrder = 1012 }) {
  const { createPanel, button, paint, textPx, CSS_PX, COLORS, drawText } = kit;
  const W = width, PAD = 56;
  const rowH = Math.round(textPx('body') * 1.7);
  const H = PAD + 90 + textPx('hero') * 1.6 + 80 + 70 + 40 + rowH + PAD;
  const panel = createPanel({ THREE, createCanvas, width: W, height: Math.round(H), background: 'card', name: 'cut-done', renderOrder });
  const st = { title: '', score: 0, best: 0, pops: 0, cuts: 0, misses: 0, played: 0, theater: null, difficulty: null };
  const head = panel.add(paint({ x: 0, y: 0, w: W, h: H - rowH - PAD, key: '', draw: (c) => {
    drawText(c, st.title ? `${COPY.done}  ·  ${st.title}` : COPY.done, W / 2, PAD + 40, { px: textPx('body'), weight: 700, color: COLORS.hudText, align: 'center', maxW: W - PAD * 2 });
    // round 9 (lane HOUSE): a theater run ends with no score: what was watched, how long, and the two presses
    if (st.theater) {
      drawText(c, COPY.watched, W / 2, PAD + 90 + textPx('hero') * 0.7, { px: textPx('hero'), weight: 800, color: COLORS.hudText, align: 'center', glow: COLORS.countdownGlow, glowBlur: 16 * CSS_PX });
      drawText(c, `${st.theater}  ·  ${clockLabel(st.played)}`, W / 2, PAD + 90 + textPx('hero') * 1.6 + 40, { px: textPx('title'), weight: 700, color: COLORS.hudText, alpha: 0.85, align: 'center', maxW: W - PAD * 2 });
      return;
    }
    drawText(c, String(st.score), W / 2, PAD + 90 + textPx('hero') * 0.7, { px: textPx('hero') * 1.3, weight: 900, color: COLORS.gold, align: 'center', glow: COLORS.goldGlow, glowBlur: 20 * CSS_PX });
    // round 10 (lane LEVELS): the difficulty it was played on, in small letters beside the score
    if (st.difficulty) {
      const half = String(st.score).length * textPx('hero') * 1.3 * 0.31;
      drawText(c, st.difficulty, W / 2 + half + 28, PAD + 90 + textPx('hero') * 0.7 + textPx('hero') * 0.3, { px: textPx('small'), weight: 700, color: COLORS.hudText, alpha: 0.8, align: 'left' });
    }
    drawText(c, `${COPY.best} ${st.best}`, W / 2, PAD + 90 + textPx('hero') * 1.6 + 40, { px: textPx('title'), weight: 800, color: COLORS.streak, align: 'center' });
    drawText(c, `${st.pops} pops  ·  ${st.cuts} cuts  ·  ${st.misses} missed  ·  ${clockLabel(st.played)} played`, W / 2, PAD + 90 + textPx('hero') * 1.6 + 80 + 40,
      { px: textPx('small'), weight: 600, color: COLORS.hudText, alpha: 0.8, align: 'center', maxW: W - PAD * 2 });
  } }));
  const bw = Math.round(textPx('body') * 5);
  const again = panel.add(button({ x: W / 2 - bw - 20, y: H - PAD - rowH, w: bw, h: rowH, label: COPY.again, primary: true, onPress: () => onAgain && onAgain() }));
  const other = panel.add(button({ x: W / 2 + 20, y: H - PAD - rowH, w: bw, h: rowH, label: COPY.another, onPress: () => onAnother && onAnother() }));
  return {
    panel,
    set(v = {}) { Object.assign(st, v); head.set({ key: JSON.stringify(st) }); },
    get state() { return { ...st }; },
    again, other,
  };
}
