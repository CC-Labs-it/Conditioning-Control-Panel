/* ============================================================================
 * xrVoice.js - the game's narration in the headset (VR wave 4).
 *
 * An immersive WebXR session shows only the WebGL canvas, and every line the
 * game speaks is DOM: the Cheshire's full scene, her corner line and her
 * full-stop card (cheshireVn.js), the lesson card (lessonCard.js), the legacy
 * portrait beat (vnPortrait.js), the post-draft "Ready? :3 GO!" beat
 * (overlays.js), and the pause card and skip-video button (engine/scene.js).
 * Several of those hold the run until the player clicks, which in the headset
 * would leave the player in a still tube waiting on a line nobody can see.
 *
 * This module PRESENTS those surfaces in the world with the wave 1 kit
 * (engine/xr/ui) and feeds the trigger back; it never decides anything. It
 * reads each narration module through its observer seam (onCheshireVn,
 * onLessonCard, onVnPortrait, onOverlays: open, change, close, the content the
 * DOM gets, and the module's own advance verb), and reads the pause card and
 * the skip button from the page itself (engine/xr/voice/domSurfaces.js).
 *
 * Where things sit (engine/xr/voice/look.js): the corner line rides
 * xr.headLocked, low and to the left; the scene, the full-stop card, the
 * portrait beat, the lesson card and the pause card stand in xr.rigLocked about
 * 1.6 m ahead, a figure beside a text card; the skip button rides low centre
 * and the Ready beat above the line of sight, both head-locked.
 *
 * Input: every panel is a ray target. While a surface holds the run, a sphere
 * just inside the bubble shell (engine/xr/voice/catchAll.js) answers every
 * ray, so a trigger press anywhere runs the surface's own advance verb once,
 * exactly as a click on the page does, and is kept from the bubble shell and
 * the page. The pause card's buttons and the skip button press the page's own
 * buttons.
 *
 * Trance rules: every surface fades in and out over the DOM's own transition
 * time; nothing scales, shakes, flashes or snaps. All timing runs on the
 * session's frame clock.
 *
 * Lifecycle: autoInstall() is loaded by the narration modules only when the
 * page is not hosted by the desktop app; it waits for xr 'start', draws on
 * 'frame', and on 'end' removes every object and frees every texture, leaving
 * the page's own lines exactly as they are.
 *
 * The menu (wave 10, lane X): the presenter also follows the Warren's seam
 * (game/warren.js observe / snapshot, its 'visible' record only), which is up
 * while the headset's main menu is. While it is, the cards that stand ahead (the
 * Cheshire's scene, her figure, a hub lesson) ease to VOICE_HUB_LAYOUT, right of
 * the menu, so the welcome never covers the FALL IN sheet, the dock or the niche
 * card. And when a run hands back to the menu, a lesson card the run left up
 * (the last "discovered" explainer) is cleared through the card's own advance
 * verb, the very press a trigger would give it, so the page's card and its hold
 * on the field go too; a lesson the menu itself opens is left alone.
 * ==========================================================================*/

import { onCheshireVn } from './cheshireVn.js';
import { onLessonCard } from './lessonCard.js';
import { onVnPortrait } from './vnPortrait.js';
import { onOverlays } from './overlays.js';
import { VOICE_LAYOUT as KIT_VOICE_LAYOUT, VOICE_FADES, HOLD_ORDER, VOICE_HINTS, VOICE_COLORS as VC, VOICE_RADII, VOICE_HUB_LAYOUT, VOICE_HUB }
  from '../engine/xr/voice/look.js';
import { paragraph, fitParagraph, growParagraph } from '../engine/xr/voice/text.js';
import { degOfPx } from '../engine/xr/ui/theme.js';
import { createCatchAll } from '../engine/xr/voice/catchAll.js';
import { finder, readPause, readSkip } from '../engine/xr/voice/domSurfaces.js';
import { headsetWords as hw } from '../engine/xr/ui/words.js';   // wave 12: the headset names its own gestures

/*
 * Lane DESCENT (2026-12-11, a Quest 2 tester on Wolvic): the Cheshire's corner line sat too far off to the side and
 * the skip-video button "awkwardly close". The Descent places those two itself, over the kit's VOICE_LAYOUT (which
 * stays as it is for anything else that reads it): the corner line nearer the centre of view and a little higher,
 * still under the line of sight and inside the field's middle keep-out (engine/xr/field/volume.js HUD_KEEP_OUT, clear
 * to 1.6 m), and the skip button half a metre further out at the same angle, so it reads the same size and the ray
 * takes it just as easily.
 */
export const DESCENT_VOICE_PLACE = Object.freeze({
  say: Object.freeze({ az: -4, el: -31, distanceM: 1.3 }),
  skip: Object.freeze({ az: 0, el: -18, distanceM: 1.5 }),
});
export const VOICE_LAYOUT = Object.freeze({ ...KIT_VOICE_LAYOUT, ...DESCENT_VOICE_PLACE });

/*
 * Preview bug 11 (12 December 2026, ccp-bugs #1878): a Cheshire corner line or a lesson card description that did not
 * fit its box at the 1.1 degree floor was cut with an ellipsis (190 of the 211 lines of the Cheshire's script in the
 * corner line, 56 of the 66 codex, verb and power-up descriptions on the lesson card). Those two now grow to their
 * words instead, never under the floor: the canvases are this tall, a text that fits keeps the old card exactly, and
 * a longer one grows the card (the corner line upward from where it stands, the lesson card about its middle).
 * SAY_SHIFT_DEG raises the corner line's place by half of what its taller canvas adds, so its floor stays put.
 */
export const VOICE_GROW = Object.freeze({ sayH: 1000, lessonH: 1560 });
export const SAY_SHIFT_DEG = degOfPx(VOICE_GROW.sayH - 470) / 2;

/** Which source tells which surface. */
export const SURFACE_SOURCE = Object.freeze({
  scene: 'chesh', say: 'chesh', overlay: 'chesh', lesson: 'lesson', vn: 'vn', ready: 'overlays',
  pause: 'dom', skip: 'dom',
});
const STORY = ['scene', 'overlay', 'vn'];
const CUTAWAY_ALPHA = 0.35;   // a scene cut away to a demo stays faintly in view: the headset has no warren card to show

function defaultLoadImage() {
  const cache = new Map();
  return function loadImage(url, onSettle) {
    if (!url) return null;
    let e = cache.get(url);
    if (!e) {
      e = { img: null, ok: null, waiters: [] };
      cache.set(url, e);
      try {
        const img = new Image();
        img.crossOrigin = 'anonymous';   // the web host's service worker serves ccp.* and the game tree same-origin
        img.decoding = 'async';
        img.onload = () => { e.ok = true; for (const f of e.waiters.splice(0)) f(true); };
        img.onerror = () => { e.ok = false; for (const f of e.waiters.splice(0)) f(false); };
        img.src = url;
        e.img = img;
      } catch (err) { e.ok = false; }
    }
    if (onSettle) { if (e.ok == null) e.waiters.push(onSettle); else onSettle(e.ok); }
    return e.ok === false ? null : e.img;
  };
}

/**
 * createXrVoice({ THREE, kit, xr, sources?, doc?, loadImage?, resolveUrl?, createCanvas?, warren? })
 * sources = { chesh, lesson, vn, overlays }: each { observe(fn), snapshot() } (the seams). doc = where the pause card
 * and the skip button are looked up (the page's document). warren = the live Warren's seam (game/warren.js), or null.
 * Returns { mount(), unmount(), tick(dt), handle(type, data), setSource(name, src), setWarren(w), press(), panels,
 * widgets, catchAll, surfaces, topHold(), hub, mounted }.
 */
export function createXrVoice({ THREE, kit, xr, sources = {}, doc = (typeof document !== 'undefined' ? document : null),
  loadImage = defaultLoadImage(), resolveUrl = (u) => u, createCanvas, warren = null } = {}) {
  const { createPanel, text, button, paint, textPx, CSS_PX, COLORS, plate, drawText, drawContain, imageReady } = kit;
  const px = (cssPx) => Math.round(cssPx * CSS_PX);
  const T = (step) => textPx(step);
  const live = { chesh: null, lesson: null, vn: null, overlays: null, ...sources };
  const offs = {};
  const surfaces = new Map();   // surface id -> { c: content, alpha, closing, from }
  let panels = null, w = null, lay = null, catchAll = null, removeCatch = null, mounted = false, t = 0;
  const findPause = finder(doc, '.sf-pause');
  const findSkip = finder(doc, '.sf-skip');
  let pauseKey = null, skipLabel = null;
  const fig = { want: null, shown: undefined, alpha: 1, speaker: '' };
  const panelOpts = (o) => ({ THREE, createCanvas, ...o });
  const url = (u) => (u ? resolveUrl(u) : u);
  // wave 10 (lane X): the menu. shown = the Warren is up; mix eases 0 (the run's places) to 1 (VOICE_HUB_LAYOUT);
  // leftovers = run cards being cleared through their own verb; cleared counts them (for a probe)
  const hub = { shown: false, mix: 0, placed: -1, src: warren || null, off: null, cleared: 0, leftovers: [] };
  const HUB_PANELS = Object.keys(VOICE_HUB_LAYOUT);
  const spot = { az: 0, el: 0, distanceM: 1.6 };

  // ---------------- drawing helpers ----------------
  /** A portrait: the image fitted to the box and standing on its floor, or the speaker's name when it is missing. */
  function drawFigure(ctx, b) {
    const k = b.props.key || {};
    const img = k.url ? loadImage(url(k.url), () => { if (b.panel) b.panel.invalidate(); }) : null;
    if (imageReady(img)) {
      const iw = img.naturalWidth || img.width || 1, ih = img.naturalHeight || img.height || 1;
      const s = Math.min(b.w / iw, b.h / ih);
      const dw = iw * s, dh = ih * s;
      ctx.save();
      ctx.shadowColor = 'rgba(0, 0, 0, 0.55)'; ctx.shadowBlur = px(14);   // .ch-fig-img drop-shadow
      ctx.drawImage(img, b.x + (b.w - dw) / 2, b.y + b.h - dh, dw, dh);
      ctx.restore();
      return;
    }
    if (k.speaker) {
      drawText(ctx, k.speaker, b.x + b.w / 2, b.y + b.h * 0.6, { px: T('title'), weight: 800, color: VC.name,
        align: 'center', glow: VC.nameGlow, glowBlur: px(12), maxW: b.w - px(8), letterSpacing: 0.2 });
    }
  }
  /** The show-and-tell chip (.ch-prop): a pill with the sprite or the emoji. */
  function drawProp(ctx, b) {
    const p = (b.props.key || {}).prop;
    if (!p) return;
    plate(ctx, b.x, b.y, b.w, b.h, { radius: b.h / 2, fill: VC.propBg, ring: VC.propRing, ringWidth: px(2) });
    const img = p.img ? loadImage(url(p.img), () => { if (b.panel) b.panel.invalidate(); }) : null;
    const inset = b.h * 0.13;
    if (imageReady(img)) { drawContain(ctx, img, b.x + inset, b.y + inset, b.w - inset * 2, b.h - inset * 2); return; }
    if (p.emoji) drawText(ctx, p.emoji, b.x + b.w / 2, b.y + b.h / 2, { px: Math.round(b.h * 0.5), weight: 400, align: 'center', maxW: b.w - inset * 2 });
  }
  /** A card plate in the given look (fill, ring as an rgb triple or colour, ring width and radius in CSS px). */
  function drawCard(ctx, b) {
    const k = b.props.key || {};
    plate(ctx, b.x, b.y, b.w, b.h, { radius: px(k.radius || 22), fill: k.fill, ring: k.ring, ringWidth: px(k.ringW || 2.5) });
  }

  // ---------------- build ----------------
  // preview bug 11: one scratch context measures the words that decide how tall the corner line and the lesson card grow
  let mctx;
  function measureCtx() {
    if (mctx !== undefined) return mctx;
    try {
      const make = createCanvas || ((cw, ch) => { const c = globalThis.document.createElement('canvas'); c.width = cw; c.height = ch; return c; });
      mctx = make(16, 16).getContext('2d') || null;
    } catch (e) { mctx = null; }
    return mctx;
  }

  function build() {
    const P = {}, W = {}, lay = {};
    const PAD = px(12);

    // ---- the corner line (say): portrait at the left, compact bubble beside it ----
    // preview bug 11: the canvas is VOICE_GROW.sayH tall and the bubble stands on its floor; a line that would be cut
    // grows the bubble upward (sayLayout), and the panel's place is raised to match (EL_SHIFT), so a line that fits
    // looks and sits exactly as before
    const SAY_W = 1150, SAY_H = 470, sayFigW = 270, SAY_MAX = VOICE_GROW.sayH, sayTop = SAY_MAX - SAY_H;
    P.say = createPanel(panelOpts({ name: 'xr-voice-say', width: SAY_W, height: SAY_MAX, renderOrder: 22 }));
    W.sayFig = P.say.add(paint({ x: 0, y: sayTop, w: sayFigW, h: SAY_H, key: {}, draw: drawFigure }));
    const sbx = sayFigW - px(10), sby = px(26);
    W.sayCard = P.say.add(paint({ x: sbx, y: sayTop + sby, w: SAY_W - sbx, h: SAY_H - sby, key: { fill: VC.sayBg, ring: VC.sayRing,
      radius: VOICE_RADII.say, ringW: 2 }, draw: drawCard }));
    W.sayProp = P.say.add(paint({ x: SAY_W - px(46), y: sayTop, w: px(40), h: px(32), key: {}, draw: drawProp }));
    W.sayName = P.say.add(text({ x: sbx + px(18), y: sayTop + sby + px(10), w: SAY_W - sbx - px(80), h: Math.round(T('small') * 1.3),
      text: '', size: 'small', weight: 800, color: VC.name, glow: VC.nameGlow, glowBlur: 10, letterSpacing: 0.24 }));
    const sayTextY = sby + px(10) + Math.round(T('small') * 1.4);
    const sayFit = { startPx: T('body'), minPx: T('small'), weight: 600, lineHeight: 1.4 };
    W.sayText = P.say.add(paragraph({ kit, x: sbx + px(18), y: sayTop + sayTextY, w: SAY_W - sbx - px(36),
      h: SAY_H - sayTextY - px(12), ...sayFit, color: VC.text }));
    // where each part sits for a bubble `grow` pixels taller than the base (0 = the old layout)
    lay.say = (grow) => {
      const top = sayTop - grow;
      W.sayCard.set({ y: top + sby, h: SAY_H + grow - sby });
      W.sayProp.set({ y: top });
      W.sayName.set({ y: top + sby + px(10) });
      W.sayText.set({ y: top + sayTextY, h: SAY_H - sayTextY - px(12) + grow });
    };
    lay.sayGrow = (s) => {
      const base = SAY_H - sayTextY - px(12);
      const ctx = measureCtx();
      return ctx ? growParagraph(ctx, s, W.sayText.w, base, base + sayTop, sayFit).h - base : 0;
    };

    // ---- the story card (scene, full-stop card, portrait beat): a figure beside a text card ----
    const FIG_W = 560, FIG_H = 1000;
    P.storyFigure = createPanel(panelOpts({ name: 'xr-voice-story-figure', width: FIG_W, height: FIG_H, renderOrder: 30 }));
    W.storyFig = P.storyFigure.add(paint({ x: 0, y: 0, w: FIG_W, h: FIG_H, key: {}, draw: drawFigure }));
    const ST_W = 1250, ST_H = 880;
    P.story = createPanel(panelOpts({ name: 'xr-voice-story', width: ST_W, height: ST_H, renderOrder: 30, maxHz: 12 }));
    W.storyCard = P.story.add(paint({ x: 0, y: 0, w: ST_W, h: ST_H, key: {}, draw: drawCard }));
    W.storyProp = P.story.add(paint({ x: ST_W - px(66), y: px(8), w: px(56), h: px(44), key: {}, draw: drawProp }));
    W.storyName = P.story.add(text({ x: px(18), y: px(12), w: ST_W - px(100), h: Math.round(T('small') * 1.4), text: '',
      size: 'small', weight: 800, color: VC.name, glow: VC.nameGlow, glowBlur: 14, letterSpacing: 0.28 }));
    const stTextY = px(12) + Math.round(T('small') * 1.6);
    const hintH = Math.round(T('small') * 1.5);
    const stBodyH = ST_H - stTextY - hintH - px(14);
    W.storyText = P.story.add(paragraph({ kit, x: px(18), y: stTextY, w: ST_W - px(36), h: stBodyH,
      startPx: T(1.8), minPx: T(1.2), weight: 600, lineHeight: 1.42, color: VC.text, glow: VC.textGlow, glowBlur: px(18) }));
    W.storySub = P.story.add(paragraph({ kit, x: px(18), y: stTextY + Math.round(stBodyH * 0.64), w: ST_W - px(36),
      h: Math.round(stBodyH * 0.36), startPx: T('body'), minPx: T('small'), weight: 500, lineHeight: 1.5, color: VC.sub,
      visible: false }));
    W.storyHint = P.story.add(text({ x: px(18), y: ST_H - hintH - px(8), w: ST_W - px(36), h: hintH, text: '', size: 'small',
      weight: 600, align: 'right', color: VC.skip, letterSpacing: 0.16 }));

    // ---- the lesson card ----
    // preview bug 11: the canvas is VOICE_GROW.lessonH tall and the card sits in its middle; a description or a
    // flavour line that would be cut grows the card (lessonLayout), and one that fits looks as it always did
    const LC_W = 1250, LC_H = 980, LC_MAX = VOICE_GROW.lessonH;
    P.lesson = createPanel(panelOpts({ name: 'xr-voice-lesson', width: LC_W, height: LC_MAX, renderOrder: 31 }));
    W.lessonCard = P.lesson.add(paint({ x: 0, y: 0, w: LC_W, h: LC_H, key: {}, draw: drawCard }));
    let ly = px(16);
    const kickH = Math.round(T('small') * 1.5);
    W.lessonKicker = P.lesson.add(text({ x: PAD, y: ly, w: LC_W - PAD * 2, h: kickH, text: '', size: 'small', weight: 800,
      align: 'center', letterSpacing: 0.3 }));
    ly += kickH;
    const glyphH = Math.round(T(3.4) * 1.25);
    W.lessonGlyph = P.lesson.add(text({ x: PAD, y: ly, w: LC_W - PAD * 2, h: glyphH, text: '', size: 3.4, weight: 400,
      align: 'center' }));
    ly += glyphH;
    const nameH = Math.round(T(2.2) * 1.4);
    W.lessonName = P.lesson.add(text({ x: PAD, y: ly, w: LC_W - PAD * 2, h: nameH, text: '', size: 2.2, weight: 800,
      align: 'center', color: VC.lessonName, letterSpacing: 0.01 }));
    ly += nameH;
    const lHint = Math.round(T('small') * 1.6);
    const lRest = LC_H - ly - lHint - px(14);
    const descH0 = Math.round(lRest * 0.66), flavorGap = Math.round(lRest * 0.68) - descH0, flavorH0 = Math.round(lRest * 0.32);
    const descFit = { startPx: T('body'), minPx: T('small'), weight: 500, lineHeight: 1.5 };
    const flavorFit = { startPx: T('small'), minPx: T('small'), weight: 500, lineHeight: 1.45 };
    W.lessonDesc = P.lesson.add(paragraph({ kit, x: px(22), y: ly, w: LC_W - px(44), h: descH0,
      ...descFit, color: VC.lessonDesc, align: 'center' }));
    W.lessonFlavor = P.lesson.add(paragraph({ kit, x: px(22), y: ly + descH0 + flavorGap, w: LC_W - px(44),
      h: flavorH0, ...flavorFit, color: VC.lessonFlavor, align: 'center' }));
    W.lessonHint = P.lesson.add(text({ x: PAD, y: LC_H - lHint - px(6), w: LC_W - PAD * 2, h: lHint, text: VOICE_HINTS.lesson,
      size: 'small', weight: 600, align: 'center', color: VC.hint, letterSpacing: 0.18 }));
    // the card in the middle of the canvas: f = { desc, flavor } box heights and the card's height (the old: descH0,
    // flavorH0, LC_H)
    lay.lesson = (f) => {
      const top = Math.round((LC_MAX - f.cardH) / 2);
      W.lessonCard.set({ y: top, h: f.cardH });
      W.lessonKicker.set({ y: top + px(16) });
      W.lessonGlyph.set({ y: top + px(16) + kickH });
      W.lessonName.set({ y: top + px(16) + kickH + glyphH });
      W.lessonDesc.set({ y: top + ly, h: f.desc });
      W.lessonFlavor.set({ y: top + ly + f.desc + flavorGap, h: f.flavor });
      W.lessonHint.set({ y: top + f.cardH - lHint - px(6) });
    };
    lay.lessonBase = { desc: descH0, flavor: flavorH0, cardH: LC_H };
    lay.lessonFit = (desc, flavor) => {
      const ctx = measureCtx();
      const spare = LC_MAX - LC_H;
      if (!ctx) return lay.lessonBase;
      if (flavor) {
        const d = growParagraph(ctx, desc, W.lessonDesc.w, descH0, descH0 + spare, descFit).h;
        const fl = growParagraph(ctx, flavor, W.lessonFlavor.w, flavorH0, flavorH0 + spare - (d - descH0), flavorFit).h;
        return { desc: d, flavor: fl, cardH: LC_H + (d - descH0) + (fl - flavorH0) };
      }
      // no flavour line: a description that fits keeps its old box; a longer one may use the flavour's room before
      // the card grows (it used to be cut there)
      if (!fitParagraph(ctx, desc, W.lessonDesc.w, descH0, descFit).cut) return lay.lessonBase;
      const room = descH0 + flavorGap + flavorH0;
      const d = growParagraph(ctx, desc, W.lessonDesc.w, room, room + spare, descFit).h;
      return { desc: d, flavor: flavorH0, cardH: LC_H + (d - room) };
    };
    lay.lesson(lay.lessonBase);

    // ---- the pause card (.sf-results-card) with its real buttons ----
    const PZ_W = 1050, PZ_H = 640;
    P.pause = createPanel(panelOpts({ name: 'xr-voice-pause', width: PZ_W, height: PZ_H, renderOrder: 30 }));
    W.pauseCard = P.pause.add(paint({ x: 0, y: 0, w: PZ_W, h: PZ_H, key: { fill: VC.pauseBg, ring: VC.pauseRing, radius: VOICE_RADII.pause,
      ringW: 1 }, draw: drawCard }));
    W.pauseTitle = P.pause.add(paint({ x: PAD, y: px(26), w: PZ_W - PAD * 2, h: Math.round(T(2.0) * 1.4), key: {},
      draw: (ctx, b) => {
        const k = b.props.key || {};
        if (!k.title) return;
        let color = VC.pauseSoftTitle;
        if (!k.soft && ctx.createLinearGradient) {
          color = ctx.createLinearGradient(b.x + b.w * 0.3, b.y, b.x + b.w * 0.7, b.y + b.h);
          color.addColorStop(0, VC.pauseTitle[0]); color.addColorStop(1, VC.pauseTitle[1]);
        }
        drawText(ctx, k.title, b.x + b.w / 2, b.y + b.h / 2, { px: T(2.0), weight: 800, color, align: 'center', maxW: b.w });
      } }));
    let py = px(26) + Math.round(T(2.0) * 1.4) + px(4);
    W.pauseText = P.pause.add(text({ x: PAD, y: py, w: PZ_W - PAD * 2, h: Math.round(T('body') * 1.4), text: '', size: 'body',
      weight: 500, align: 'center', color: VC.pauseText }));
    py += Math.round(T('body') * 1.4);
    W.pauseHint = P.pause.add(text({ x: PAD, y: py, w: PZ_W - PAD * 2, h: Math.round(T('small') * 1.4), text: '', size: 'small',
      weight: 500, align: 'center', color: VC.pauseText, alpha: 0.6 }));
    py += Math.round(T('small') * 1.4) + px(10);
    const bH = Math.round(T('body') * 1.9), bW = Math.round((PZ_W - PAD * 2 - px(14)) / 2);
    W.pauseButtons = [0, 1].map((i) => P.pause.add(button({ x: PAD + i * (bW + px(14)), y: py, w: bW, h: bH, label: '',
      visible: false, enabled: false })));
    W.pauseRow = { x: PAD, gap: px(14), w: bW };

    // ---- the skip-video button ----
    const SK_W = 560, SK_H = Math.round(T('body') * 1.9);
    P.skip = createPanel(panelOpts({ name: 'xr-voice-skip', width: SK_W, height: SK_H, renderOrder: 21 }));
    W.skip = P.skip.add(button({ x: 0, y: 0, w: SK_W, h: SK_H, label: '', weight: 700, enabled: false }));

    // ---- the Ready beat (.cf-countdown-num) ----
    const RD_W = 1400, RD_H = Math.round(T('countdown') * 1.35);
    P.ready = createPanel(panelOpts({ name: 'xr-voice-ready', width: RD_W, height: RD_H, renderOrder: 20 }));
    W.ready = P.ready.add(text({ x: 0, y: 0, w: RD_W, h: RD_H, text: '', size: 'countdown', weight: 900, align: 'center',
      color: COLORS.countdown, glow: COLORS.countdownGlow, glowBlur: 40 }));

    for (const [name, p] of Object.entries(P)) {
      const at = name === 'storyFigure' ? VOICE_LAYOUT.storyFigure : VOICE_LAYOUT[name];
      // preview bug 11: the corner line's taller canvas stands on the same floor
      p.placeAt(name === 'say' ? { ...at, el: at.el + SAY_SHIFT_DEG } : at);
      p.setOpacity(0);
    }
    return { P, W, lay };
  }

  // ---------------- apply content to widgets ----------------
  const recOf = (id) => surfaces.get(id) || null;
  const upNow = (id) => { const r = recOf(id); return !!(r && !r.closing); };

  /** The story surface to show: the highest held one that is up, else the one still fading out. */
  function storyId() {
    for (const id of STORY) if (upNow(id)) return id;
    for (const id of STORY) if (recOf(id)) return id;
    return null;
  }

  function applySay() {
    const r = recOf('say');
    if (!w || !r) return;
    const c = r.c;
    w.sayName.set({ text: c.speaker || '' });
    if (lay && lay.say) lay.say(lay.sayGrow(c.text || ''));   // preview bug 11: the bubble grows to the whole line
    w.sayText.set({ key: { text: c.text || '', typed: null, color: null } });
    w.sayFig.set({ key: { url: c.figure || null, speaker: c.speaker || '' } });
    w.sayProp.set({ key: { prop: c.prop || null } });
  }

  let storyShown = null;
  function applyStory() {
    if (!w) return;
    const id = storyId();
    storyShown = id;
    if (!id) return;
    const c = recOf(id).c;
    const ring = c.accent ? `rgb(${c.accent})` : VC.ring;
    const fill = id === 'vn' ? VC.vnBg : id === 'overlay' ? VC.overlayBg : VC.sceneBg;
    w.storyCard.set({ key: { fill, ring, radius: VOICE_RADII[id] || 24, ringW: id === 'overlay' ? 2.5 : 3 } });
    w.storyName.set({ text: c.speaker || '', color: ring, glow: c.accent ? `rgba(${c.accent}, 0.75)` : VC.nameGlow });
    w.storyProp.set({ key: { prop: c.prop || null } });
    const hasSub = !!(c.sub);
    const bodyH = w.storySub.y - w.storyText.y;
    // wave 12: the headset's gesture words; the typed prefix (a string) is mapped too, so the typewriter keeps its place
    w.storyText.set({ h: hasSub ? bodyH : (w.storyHint.y - w.storyText.y - px(4)),
      key: { text: hw(c.text || ''), typed: c.typed == null ? null : hw(String(c.typed)), color: null } });
    w.storySub.set({ visible: hasSub, key: { text: hw(c.sub || ''), typed: null, color: null } });
    w.storyHint.set({ text: VOICE_HINTS[id] || '' });
    fig.want = c.figure || null;
    fig.speaker = c.speaker || '';
    if (fig.want === fig.shown) applyFigure();   // same portrait: keep it, refresh the name it falls back to
  }

  function applyLesson() {
    const r = recOf('lesson');
    if (!w || !r) return;
    const c = r.c;
    const accent = c.accent || VC.lessonAccent;
    w.lessonCard.set({ key: { fill: VC.lessonBg, ring: `rgb(${accent})`, radius: VOICE_RADII.lesson, ringW: 2.5 } });
    w.lessonKicker.set({ text: String(c.kicker || '').toUpperCase(), color: `rgb(${accent})`, glow: `rgba(${accent}, 0.7)`,
      glowBlur: 14 });
    w.lessonGlyph.set({ text: c.glyph || '', glow: `rgba(${accent}, 0.6)`, glowBlur: 18 });
    w.lessonName.set({ text: hw(c.name || ''), glow: `rgba(${accent}, 0.4)`, glowBlur: 22 });
    if (lay && lay.lesson) lay.lesson(lay.lessonFit(hw(c.desc || ''), c.flavor ? hw(c.flavor) : ''));   // preview bug 11
    w.lessonDesc.set({ key: { text: hw(c.desc || ''), typed: null, color: null } });
    w.lessonFlavor.set({ visible: !!c.flavor, key: { text: hw(c.flavor || ''), typed: null, color: null } });
  }

  function applyPause() {
    const r = recOf('pause');
    if (!w || !r) return;
    const c = r.c;
    w.pauseCard.set({ key: { fill: VC.pauseBg, ring: c.soft ? VC.pauseSoftRing : VC.pauseRing, radius: VOICE_RADII.pause, ringW: 1 } });
    w.pauseTitle.set({ key: { title: c.title || '', soft: !!c.soft } });
    w.pauseText.set({ text: c.text || '' });
    w.pauseHint.set({ text: c.hint || '' });
    const btns = (c.buttons || []).slice(0, 2);
    const row = w.pauseRow;
    w.pauseButtons.forEach((b, i) => {
      const it = btns[i];
      if (!it) { b.set({ visible: false, enabled: false, onPress: null }); return; }
      const alone = btns.length === 1;
      b.set({ visible: true, enabled: true, label: it.label, primary: !!it.primary, onPress: it.press,
        x: alone ? row.x + (row.w + row.gap) / 2 : row.x + i * (row.w + row.gap) });
    });
  }

  function applySkip() {
    const r = recOf('skip');
    if (!w || !r) return;
    w.skip.set({ label: r.c.label || '', enabled: !r.closing, onPress: r.c.press || null });
  }

  function applyReady() {
    const r = recOf('ready');
    if (!w || !r) return;
    const go = !!r.c.go;
    w.ready.set({ text: r.c.text || '', color: go ? COLORS.countdownGo : COLORS.countdown, letterSpacing: go ? 0.08 : 0 });
  }

  function apply(id) {
    if (!w) return;
    if (id === 'say') applySay();
    else if (STORY.includes(id)) applyStory();
    else if (id === 'lesson') applyLesson();
    else if (id === 'pause') applyPause();
    else if (id === 'skip') applySkip();
    else if (id === 'ready') applyReady();
  }

  // ---------------- the seam ----------------
  function handle(type, data, from) {
    const id = data && data.surface;
    if (!id) return;
    if (type === 'close') {
      const r = recOf(id);
      if (r) { r.closing = true; if (STORY.includes(id)) applyStory(); if (id === 'skip') applySkip(); }
      return;
    }
    let r = recOf(id);
    if (!r) { r = { c: null, alpha: 0, closing: false, from: from || SURFACE_SOURCE[id], hub: hub.shown, gen: 1 }; surfaces.set(id, r); }
    else if (r.closing) { r.hub = hub.shown; r.gen++; }   // a fresh open (not a change of the one up): the menu's or a run's
    r.c = data;
    r.closing = false;
    apply(id);
  }

  // ---------------- the menu (wave 10, lane X) ----------------
  /** The Warren went up or down. Up after a run: clear what the run left up (VOICE_HUB.leftovers). */
  function hubVisible(on) {
    const was = hub.shown;
    hub.shown = !!on;
    if (hub.shown && !was) clearRunLeftovers();
  }
  function clearRunLeftovers() {
    for (const id of VOICE_HUB.leftovers) {
      const r = recOf(id);
      if (!r || r.closing || r.hub) continue;
      hub.cleared++;
      const advance = r.c && typeof r.c.advance === 'function' ? r.c.advance : null;
      r.closing = true;   // out of the menu's way at once, fading over its own out time
      if (STORY.includes(id)) applyStory();
      if (advance && !runVerb(advance)) hub.leftovers.push({ id, r, gen: r.gen, advance, until: t + VOICE_HUB.retryMs });
    }
  }
  /** The card's own verb, as a click runs it; true when it took (a card still inside its arm guard answers false). */
  function runVerb(fn) {
    try { return fn() !== false; } catch (e) { return true; }
  }
  /** Follow the live Warren's seam (or none). Only its 'visible' record is read. */
  function setWarren(src) {
    if (hub.off) { try { hub.off(); } catch (e) { /* ignore */ } hub.off = null; }
    hub.src = src || null;
    if (!mounted) return;
    let vis = false;
    if (hub.src && typeof hub.src.snapshot === 'function') { try { vis = !!(hub.src.snapshot() || {}).visible; } catch (e) { vis = false; } }
    hub.shown = vis;   // where things stand when the session starts: nothing to clear
    if (hub.src && typeof hub.src.observe === 'function') {
      hub.off = hub.src.observe((type, data) => { if (type === 'visible') hubVisible(!!data); });
    }
  }
  /** Ease the standing cards between the run's places and the menu's; a card nobody sees moves at once. */
  function placeHub(ms) {
    const want = hub.shown ? 1 : 0;
    if (hub.mix !== want) {
      const seen = HUB_PANELS.some((n) => panels[n] && panels[n].opacity > 0.05);
      hub.mix = seen ? (want > hub.mix ? Math.min(1, hub.mix + ms / VOICE_HUB.moveMs) : Math.max(0, hub.mix - ms / VOICE_HUB.moveMs)) : want;
    }
    if (hub.mix === hub.placed) return;
    hub.placed = hub.mix;
    const k = hub.mix * hub.mix * (3 - 2 * hub.mix);   // smoothstep: eased in and out
    for (const n of HUB_PANELS) {
      const a = n === 'storyFigure' ? VOICE_LAYOUT.storyFigure : VOICE_LAYOUT[n], b = VOICE_HUB_LAYOUT[n];
      spot.az = a.az + (b.az - a.az) * k;
      spot.el = a.el + (b.el - a.el) * k;
      spot.distanceM = a.distanceM + (b.distanceM - a.distanceM) * k;
      panels[n].placeAt(spot);
    }
  }
  function retryLeftovers() {
    for (let i = hub.leftovers.length - 1; i >= 0; i--) {
      const l = hub.leftovers[i];
      const cur = recOf(l.id);
      // a new card of that kind opened since (the menu's own): the leftover is gone, and the page's verb (one tap for
      // whichever card is up) must never press the new one
      if (t > l.until || (cur && (cur !== l.r || cur.gen !== l.gen)) || runVerb(l.advance)) hub.leftovers.splice(i, 1);
    }
  }

  /** The surface that holds the run right now (the DOM's z order), or null. */
  function topHold() {
    for (const id of HOLD_ORDER) {
      const r = recOf(id);
      if (r && !r.closing && r.c && r.c.blocking !== false) return id;
    }
    return null;
  }

  /** A trigger press while a surface holds the run: the surface's own verb, exactly as a click on the page. */
  function press() {
    const id = topHold();
    if (!id) return false;
    const c = recOf(id).c;
    if (typeof c.advance === 'function') { try { c.advance(); } catch (e) { /* ignore */ } }
    return true;   // the pause card takes a press off its buttons and does nothing, as its dim does on the page
  }

  function prime(name, src) {
    if (!src || typeof src.snapshot !== 'function') return;
    let list = [];
    try { list = src.snapshot() || []; } catch (e) { list = []; }
    for (const c of list) {
      handle('open', c, name);
      const r = recOf(c.surface);
      if (r) r.alpha = 1;   // a line already up when the session starts appears at once
    }
    if (recOf('scene') || recOf('overlay') || recOf('vn')) { fig.shown = fig.want; fig.alpha = 1; applyFigure(); }
  }

  function setSource(name, src) {
    if (offs[name]) { try { offs[name](); } catch (e) { /* ignore */ } offs[name] = null; }
    // a source that went away (or was replaced) takes its surfaces with it
    for (const [id, r] of surfaces) if (r.from === name) r.closing = true;
    live[name] = src || null;
    if (!mounted || !src) return;
    prime(name, src);
    if (typeof src.observe === 'function') offs[name] = src.observe((type, data) => handle(type, data, name));
  }

  // ---------------- the page's own pause card and skip button ----------------
  function pollDom() {
    const pz = readPause(findPause());
    if (pz) {
      if (pz.key !== pauseKey || !upNow('pause')) { pauseKey = pz.key; handle('open', { surface: 'pause', blocking: true, ...pz }, 'dom'); }
    } else if (pauseKey !== null) { pauseKey = null; handle('close', { surface: 'pause' }); }
    const sk = readSkip(findSkip());
    if (sk) {
      if (sk.label !== skipLabel || !upNow('skip')) { skipLabel = sk.label; handle('open', { surface: 'skip', blocking: false, ...sk }, 'dom'); }
    } else if (skipLabel !== null) { skipLabel = null; handle('close', { surface: 'skip' }); }
  }

  // ---------------- lifecycle ----------------
  function mount() {
    if (mounted) return;
    const built = build();
    panels = built.P; w = built.W; lay = built.lay;
    const head = xr.headLocked, rig = xr.rigLocked;
    for (const name of ['say', 'skip', 'ready']) head.add(panels[name].mesh);
    for (const name of ['storyFigure', 'story', 'lesson', 'pause']) rig.add(panels[name].mesh);
    for (const p of Object.values(panels)) p.bindRays(xr);
    catchAll = createCatchAll({ THREE, isActive: () => mounted && !!topHold(), onPress: press });
    rig.add(catchAll.object3D);
    removeCatch = xr.addRayTarget({ object3D: catchAll.object3D, onRay: catchAll.onRay });
    mounted = true;
    setWarren(hub.src);   // first, so the cards already up are booked as the menu's or a run's
    hub.mix = hub.shown ? 1 : 0; hub.placed = -1;
    for (const name of Object.keys(live)) setSource(name, live[name]);
    pollDom();
    for (const r of surfaces.values()) if (r.alpha === 0 && r.from === 'dom') r.alpha = 1;
    tick(0);
  }

  function unmount() {
    if (!mounted) return;
    mounted = false;
    for (const name of Object.keys(offs)) { if (offs[name]) { try { offs[name](); } catch (e) { /* ignore */ } } offs[name] = null; }
    if (hub.off) { try { hub.off(); } catch (e) { /* ignore */ } hub.off = null; }
    hub.leftovers.length = 0; hub.placed = -1;
    if (removeCatch) { try { removeCatch(); } catch (e) { /* ignore */ } removeCatch = null; }
    if (catchAll && catchAll.object3D.parent) catchAll.object3D.parent.remove(catchAll.object3D);
    catchAll = null;
    for (const p of Object.values(panels)) p.dispose();
    panels = null; w = null; lay = null;
    surfaces.clear();
    pauseKey = null; skipLabel = null; storyShown = null;
    fig.want = null; fig.shown = undefined; fig.alpha = 1;
  }

  function applyFigure() {
    if (!w) return;
    w.storyFig.set({ key: { url: fig.shown || null, speaker: fig.speaker } });
  }

  function step(r, id, ms) {
    const [inMs, outMs] = VOICE_FADES[id] || [300, 300];
    if (r.closing) r.alpha = Math.max(0, r.alpha - ms / Math.max(1, outMs));
    else r.alpha = Math.min(1, r.alpha + ms / Math.max(1, inMs));
  }

  /** One session frame: dt in seconds (the xr 'frame' event). Reads the page's pause / skip, runs the fades, redraws. */
  function tick(dt) {
    const ms = Math.max(0, Math.min(0.1, Number(dt) || 0)) * 1000;
    t += ms;
    if (!mounted) return;
    pollDom();
    if (hub.leftovers.length) retryLeftovers();
    for (const [id, r] of surfaces) {
      step(r, id, ms);
      if (r.closing && r.alpha <= 0) {
        surfaces.delete(id);
        if (STORY.includes(id)) applyStory();
      }
    }
    const a = (id) => { const r = recOf(id); return r ? r.alpha : 0; };

    // the corner line, the skip button and the Ready beat
    panels.say.setOpacity(a('say'));
    panels.skip.setOpacity(a('skip'));
    panels.ready.setOpacity(a('ready'));

    // the story card: the shown surface's fade, faint while a scene cuts away to a demo
    const sid = storyShown;
    let storyA = sid ? a(sid) : 0;
    if (sid && recOf(sid) && recOf(sid).c && recOf(sid).c.cutaway) storyA *= CUTAWAY_ALPHA;
    // the lesson card is on top of everything (z 42): the story card under it stays, as on the page
    panels.story.setOpacity(storyA);
    // the portrait: out, swap, in when the pose changes; straight in when the card opens
    const [fIn, fOut] = VOICE_FADES.figure;
    if (fig.want !== fig.shown) {
      // nothing to fade from (a card just opening, or no portrait up yet): straight in
      if (storyA <= 0.05 || fig.shown == null) { fig.shown = fig.want; fig.alpha = 1; applyFigure(); }
      else {
        fig.alpha = Math.max(0, fig.alpha - ms / fOut);
        if (fig.alpha <= 0) { fig.shown = fig.want; applyFigure(); }
      }
    } else if (fig.alpha < 1) fig.alpha = Math.min(1, fig.alpha + ms / fIn);
    panels.storyFigure.setOpacity(storyA * fig.alpha);

    panels.lesson.setOpacity(a('lesson'));
    // the pause card sits under every narration card (z 20 against 40 and up), so it shows only when none is up
    const coveredPause = ['lesson', 'scene', 'overlay', 'vn'].some((id) => upNow(id));
    panels.pause.setOpacity(coveredPause ? 0 : a('pause'));
    placeHub(ms);

    for (const p of Object.values(panels)) if (p.mesh.visible) p.update(t);
  }

  return {
    mount, unmount, tick, handle, setSource, setWarren, press, topHold, hub,
    get panels() { return panels; },
    get widgets() { return w; },
    get catchAll() { return catchAll; },
    get mounted() { return mounted; },
    surfaces,
  };
}

/** The four seams, by source name. */
export const VOICE_SOURCES = Object.freeze({ chesh: onCheshireVn, lesson: onLessonCard, vn: onVnPortrait, overlays: onOverlays });

/**
 * Wire an xr session (engine/xr/session.js contract) to the narration seams: a presenter mounts on 'start', ticks
 * on 'frame' and unmounts on 'end' (a new one each session, so nothing outlives the session). Returns
 * { voice(), dispose() }.
 */
export function installXrVoice({ THREE, kit, xr, registries = VOICE_SOURCES, onWarren = null, ...opts } = {}) {
  if (!xr || typeof xr.on !== 'function') return null;
  const live = {};
  let liveWarren = null;
  let voice = null;
  let offFrame = null;
  const offRegs = Object.entries(registries).map(([name, on]) => on((src) => {
    live[name] = src || null;
    if (voice) voice.setSource(name, src || null);
  }));
  // wave 10 (lane X): the Warren's seam (game/warren.js onWarren), when the caller hands it in
  if (typeof onWarren === 'function') {
    offRegs.push(onWarren((w) => {
      liveWarren = w || null;
      if (voice) voice.setWarren(liveWarren);
    }));
  }
  const onStart = () => {
    if (voice) return;
    voice = createXrVoice({ THREE, kit, xr, sources: { ...live }, warren: liveWarren, ...opts });
    voice.mount();
    offFrame = xr.on('frame', (dt) => { if (voice) voice.tick(dt); });
  };
  const onEnd = () => {
    if (offFrame) { try { offFrame(); } catch (e) { /* ignore */ } offFrame = null; }
    if (voice) { voice.unmount(); voice = null; }
  };
  const offStart = xr.on('start', onStart);
  const offEnd = xr.on('end', onEnd);
  if (xr.presenting) onStart();
  return {
    voice: () => voice,
    dispose() {
      onEnd();
      for (const off of [...offRegs, offStart, offEnd]) { try { if (typeof off === 'function') off(); } catch (e) { /* ignore */ } }
    },
  };
}

let installed = null;
/** Loaded by the narration modules when the page is not hosted: bring in three, the session and the kit, then wait for 'start'. */
export async function autoInstall() {
  if (installed) return installed;
  installed = (async () => {
    const [THREE, session, kit, warren] = await Promise.all([
      import('three'),
      import('../engine/xr/session.js'),
      import('../engine/xr/ui/index.js'),
      import('./warren.js').catch(() => null),   // the menu's seam (wave 10): a failed import leaves the cards where they were
    ]);
    const xr = session && session.xr;
    if (!xr) return null;
    return installXrVoice({ THREE, kit, xr, onWarren: warren && typeof warren.onWarren === 'function' ? warren.onWarren : null });
  })().catch(() => null);
  return installed;
}
