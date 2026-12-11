/* ============================================================================
 * dome/air/subliminal.js - the dome's subliminals (lane B, wave 2, family
 * `effects`, option `subframes`).
 *
 * The owner: "the subliminal need to be big and have a little snap sound on
 * them - 2frames work, adjustable". Wave 1 used the DtRH payload layer's word
 * (a 9 vmin panel held for at least 900 ms by the comfort floor), which read as
 * a small caption. Here a subliminal is ONE quad in the rig, placed straight
 * down the line of sight at 1.8 m the moment it fires: a word spans up to 80
 * degrees across (its letters about 13 degrees tall), a picture 52 degrees on
 * its long side. It is on screen for an exact number of rendered frames, 2 by
 * default (option `subframes`: 1, 2, 3, 4, 6, or gentle). On the Quest's 90 Hz
 * two frames are about 22 ms.
 *
 * Gentle: when the option says `gentle`, or the page's motion level is not
 * 'full' (the app's Motion setting, dtrh/shared/motion.js), the comfort floors
 * win: the subliminal fades in and out over at least 300 ms each and holds
 * between them (engine/xr/fx/ease.js comfortLife). Before a picture shows,
 * engine/xr/comfort.js allowFlash is asked (a picture covers about a quarter of
 * the view; a refused one is skipped, never queued); a word lights well under a
 * fifth of the view, so it is always allowed.
 *
 * Cost: the texture is drawn and uploaded (renderer.initTexture) when the
 * subliminal is armed, in the frame before it shows, so the frames it is on
 * screen carry no upload. One draw call while it shows, none otherwise; the
 * program is compiled at mount (warm). onShow(info) runs on its first frame:
 * the air emits dome 'subliminal' there and the sound lane's snap plays at it.
 *
 * Wave 3, the owner after wave 2: "I havent seen any subliminal flashing, tho i
 * heard the snap - the subliminals should be noticeable". The headset showed
 * they fired, for 2 frames, 22 ms, below what he notices. Now:
 *   - the default is 9 frames (a tenth of a second at 90 Hz, his survey
 *     answer), and `subframes` offers 2, 4, 6, 9, 14, 22 and gentle;
 *   - it rides the line of sight for its whole life: placed from THIS frame's
 *     head pose every frame it shows (yaw and pitch, never roll), so a turning
 *     head never slides it off the middle of the view;
 *   - a word reads over a busy, bright dome: a dark soft plate behind the
 *     letters (an ellipse that fades to nothing well inside the canvas, so no
 *     card edge), a dark rim round each letter and a stronger pink glow;
 *   - on the first frame the screen flash (flash.js, option `subflash`) may wash
 *     the whole view for one frame; effects.js wires it to onShow.
 *
 * Wave 4, the owner: "the subliminal bubbles should not show frames of images,
 * just the subliminal text and snap". The picture subliminal is gone from this
 * file (its canvas, its texture and showPicture): a subliminal is a word, with
 * its snap and its one-frame flash, exactly as the word was before. Where the
 * older notes above speak of a picture, they describe waves 2 and 3.
 *
 * Wave 5, the niche presets: the word's glow, its dark rim and the plate under
 * it are tones of the preset's palette (tones.js; `trance` gives the deep pink
 * glow and plum plate exactly), read when the word is drawn, so the next word
 * after a pick is in the new colours. The letters stay white.
 *
 * Wave 12, an admin on a Quest 3S: "The subliminal text is either too large or
 * too close to the viewer, anything longer then 1-2 words is impossible to
 * read". The quad always spanned 80 degrees at 1.8 m, so a phrase fitted to the
 * canvas ran across most of the view and no glance could take it in. Now the
 * phrase is sized to its length (phraseLayout, SUB_FIT): the whole of it fits
 * inside SUB_FIT.maxSpanDeg across, a short word keeps big letters (up to
 * maxEmDeg), a longer phrase breaks over two or three balanced lines before its
 * letters fall under minEmDeg, and it sits a little further out, at 2.2 m. It
 * stays as obvious as before in every other way: the plate, the glow, the
 * frames, the snap and the one-frame flash are unchanged.
 * ==========================================================================*/

import { spanAt, lifeAlpha, comfortLife } from '../../dtrh/engine/xr/fx/index.js';
import { allowFlash } from '../../dtrh/engine/xr/comfort.js';
import { tone, rgbToHex } from './tones.js';
import { rgbOf } from '../core/palette.js';

export const SUB_FRAMES = Object.freeze(['2', '4', '6', '9', '14', '22', 'gentle']);
export const SUB_DEFAULT = '9';
export const SUB_LOOK = Object.freeze({ distanceM: 2.2, wordSpanDeg: 80, wordArea: 0.12 });   // wordSpanDeg: waves 2-11 only
export const WORD_CANVAS = Object.freeze({ w: 1024, h: 256, fontPx: 200, fitPx: 900 });
/**
 * Wave 12: how a phrase is sized. Its widest line spans at most maxSpanDeg; its letters (the em, the font size)
 * are at most maxEmDeg and the block at most maxBlockDeg tall; it breaks over up to maxLines balanced lines, taking
 * the fewest lines whose letters stay at least minEmDeg. lineH is the line pitch in ems.
 */
export const SUB_FIT = Object.freeze({ maxSpanDeg: 30, maxEmDeg: 10, minEmDeg: 4.5, maxBlockDeg: 22, maxLines: 3, lineH: 1.1, padPx: 16 });

/** The best way to break `words` over n lines: the split with the narrowest widest line. measure(str) = width. Pure. */
export function splitLines(words, n, measure) {
  const W = words.length;
  if (n <= 1 || W <= 1) return { lines: [words.join(' ')], widest: measure(words.join(' ')) };
  let best = null;
  const tryCuts = (cuts) => {
    const lines = [];
    let from = 0;
    for (const c of [...cuts, W]) { lines.push(words.slice(from, c).join(' ')); from = c; }
    const widest = Math.max(...lines.map(measure));
    if (!best || widest < best.widest - 1e-9) best = { lines, widest };
  };
  if (n === 2 || W === 2) for (let a = 1; a < W; a++) tryCuts([a]);
  else for (let a = 1; a < W - 1; a++) for (let b = a + 1; b < W; b++) tryCuts([a, b]);
  return best;
}

/**
 * phraseLayout(text, measure) -> { lines, emDeg, spanDeg, blockDeg, fontPx, degPerPx }. measure(str) gives the
 * width of str drawn at 100 px. emDeg is the letters' size in view, spanDeg the widest line across, fontPx the size
 * it is drawn at on the word canvas, degPerPx what one canvas pixel spans in view. Pure.
 */
export function phraseLayout(text, measure) {
  const words = String(text || '').trim().split(' ').filter(Boolean);
  const F = SUB_FIT;
  let pick = null;
  const most = Math.min(F.maxLines, Math.max(1, words.length));
  for (let n = 1; n <= most; n++) {
    const s = splitLines(words, n, measure);
    const per1 = Math.max(1e-3, s.widest / 100);   // the widest line in ems
    const em = Math.min(F.maxEmDeg, F.maxSpanDeg / per1, F.maxBlockDeg / (n * F.lineH));
    const cand = { lines: s.lines, per1, emDeg: em };
    if (em >= F.minEmDeg - 1e-9) { pick = cand; break; }
    if (!pick || em > pick.emDeg + 1e-9) pick = cand;
  }
  const n = pick.lines.length;
  const fontPx = Math.max(24, Math.floor(Math.min(WORD_CANVAS.fontPx, WORD_CANVAS.fitPx / pick.per1,
    (WORD_CANVAS.h - 2 * F.padPx) / (n * F.lineH))));
  const degPerPx = pick.emDeg / fontPx;
  return { lines: pick.lines, emDeg: pick.emDeg, spanDeg: pick.per1 * pick.emDeg, blockDeg: n * F.lineH * pick.emDeg, fontPx, degPerPx };
}
/** The word's plate: a dark plum ellipse, strongest behind the letters, nothing at its rim (alpha stops by radius). */
export const PLATE = Object.freeze({ rgb: [14, 3, 16], stops: [[0, 0.82], [0.6, 0.74], [0.85, 0.4], [1, 0]], padX: 90, ry: 122 });
export const GENTLE_HOLD_MS = 300;
const MAX_FRAMES = 30;
/** The word's colours as tones: the glow round the letters, their rim, and the plate (PLATE.rgb) under them. */
export const WORD_TONES = Object.freeze({ glow: ['#ff1493', 'hot'], rim: ['#1e041a', 'ink'], plate: [rgbToHex(PLATE.rgb.map((v) => v / 255)), 'ink'] });
/** The word's three canvas colours for a palette: { glow, rim, plate } as [r, g, b] 0..255. */
export function wordColours(pal) {
  const out = {};
  for (const k of Object.keys(WORD_TONES)) out[k] = rgbOf(tone(pal, WORD_TONES[k][0], WORD_TONES[k][1]));
  return out;
}

/** How a subliminal is shown for an option value and a motion level: { frames } or { gentle: true }. */
export function subMode(value, motion = 'full') {
  if (motion !== 'full' || value === 'gentle') return { gentle: true, frames: 0 };
  const n = parseInt(value, 10);
  return { gentle: false, frames: n >= 1 && n <= MAX_FRAMES ? n : parseInt(SUB_DEFAULT, 10) };
}

/** The plate's ellipse radii (canvas px) for a word drawn `textW` px wide: wide enough to sit under every letter, inside the canvas. */
export function plateSize(textW, W = WORD_CANVAS.w, H = WORD_CANVAS.h) {
  const rx = Math.min(W / 2 - 4, Math.max(H * 0.6, (Number(textW) || 0) / 2 + PLATE.padX));
  return { rx, ry: Math.min(H / 2 - 4, PLATE.ry) };
}

/** The font size a word gets so it fills the canvas width at most (given its width at 1 px). */
export function fitFont(widthAt1px) {
  const w = Number(widthAt1px) > 0 ? Number(widthAt1px) : 1;
  return Math.max(24, Math.min(WORD_CANVAS.fontPx, Math.floor(WORD_CANVAS.fitPx / w)));
}

function defaultCanvas(w, h) {
  if (typeof document !== 'undefined' && document.createElement) {
    const c = document.createElement('canvas');
    c.width = w; c.height = h;
    return c;
  }
  if (typeof OffscreenCanvas !== 'undefined') return new OffscreenCanvas(w, h);
  throw new Error('dome subliminal: no canvas available');
}

const FONT = (px) => `900 ${px}px 'Segoe UI', 'Helvetica Neue', Arial, sans-serif`;

/**
 * createSubliminal({ THREE, renderer, xr, getMode, motion, onShow, createCanvas?, now?, allow? })
 * getMode() -> an option value of SUB_FRAMES. Returns { mesh, warm(scene), showWord(word), tick(mul), busy(), stats(),
 *   dispose() }.
 */
export function createSubliminal({ THREE, renderer, xr, getMode = () => SUB_DEFAULT, motion = () => 'full', onShow = null,
  createCanvas = defaultCanvas, now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now()), allow = allowFlash,
  palette = null }) {
  let colours = wordColours(palette);
  const wordCanvas = createCanvas(WORD_CANVAS.w, WORD_CANVAS.h);
  const wordCtx = wordCanvas.getContext('2d');
  const tex = (c) => {
    const t = new THREE.CanvasTexture(c);
    if ('colorSpace' in t && THREE.SRGBColorSpace) t.colorSpace = THREE.SRGBColorSpace;
    return t;
  };
  const wordTex = tex(wordCanvas);
  const geo = new THREE.PlaneGeometry(1, 1);
  const material = new THREE.MeshBasicMaterial({ map: wordTex, transparent: true, depthWrite: false, depthTest: false,
    toneMapped: false, fog: false, opacity: 0 });
  const mesh = new THREE.Mesh(geo, material);
  mesh.name = 'dome-subliminal';
  mesh.renderOrder = 15;                     // xrPayload ORDER.text: over the washes and the spiral
  mesh.frustumCulled = false;
  mesh.visible = false;

  const st = { armed: false, kind: '', frames: 0, left: 0, gentle: false, born: 0, life: 0, inMs: 0, outMs: 0,
    shown: 0, words: 0, framesShown: 0, framesTotal: 0, lastFrames: 0, refused: 0, started: false };
  const _f = new THREE.Vector3();
  const info = { kind: '', frames: 0, gentle: false };

  /** On the line of sight from this frame's head pose: yaw and pitch, never roll. */
  function follow() {
    _f.set(0, 0, -1).applyQuaternion(xr.head.quaternion);
    const yaw = Math.atan2(-_f.x, -_f.z), pitch = Math.asin(Math.max(-1, Math.min(1, _f.y)));
    mesh.position.copy(xr.head.position).addScaledVector(_f, SUB_LOOK.distanceM);
    mesh.rotation.set(pitch, yaw, 0, 'YXZ');
  }
  function place(w, h) {
    if (mesh.parent !== xr.rig) xr.rig.add(mesh);
    mesh.scale.set(w, h, 1);
    follow();
  }
  const seen = () => { st.framesShown++; st.framesTotal++; };
  function arm(kind) {
    const m = subMode(getMode(), motion());
    st.armed = true; st.kind = kind; st.gentle = m.gentle; st.frames = m.frames; st.left = m.frames;
    st.started = false; st.framesShown = 0;
    if (m.gentle) {
      const c = comfortLife(0, GENTLE_HOLD_MS);
      st.life = c.life; st.inMs = c.inMs; st.outMs = c.outMs;
    }
    try { if (renderer && renderer.initTexture) renderer.initTexture(material.map); } catch (e) { /* uploaded on first frame instead */ }
    return true;
  }

  function showWord(word) {
    const text = String(word || '').trim();
    if (!text) return false;
    if (!allow(SUB_LOOK.wordArea)) { st.refused++; return false; }
    const W = WORD_CANVAS.w, H = WORD_CANVAS.h;
    wordCtx.clearRect(0, 0, W, H);
    // wave 12: sized to the phrase (phraseLayout): the whole of it inside SUB_FIT.maxSpanDeg, on up to three lines
    wordCtx.font = FONT(100);
    const lay = phraseLayout(text, (s) => wordCtx.measureText(s).width || s.length * 60);
    const px = lay.fontPx;
    wordCtx.font = FONT(px);
    wordCtx.textAlign = 'center';
    wordCtx.textBaseline = 'middle';
    let tw = 0;
    for (const line of lay.lines) tw = Math.max(tw, wordCtx.measureText(line).width || line.length * px * 0.6);
    // the plate: a dark soft ellipse under the letters, nothing at its rim, so bright tiles behind never wash the word
    const { rx, ry } = plateSize(tw, W, H);
    wordCtx.save();
    wordCtx.translate(W / 2, H / 2);
    wordCtx.scale(rx, ry);
    const g = wordCtx.createRadialGradient(0, 0, 0, 0, 0, 1);
    const [pr, pg, pb] = colours.plate;
    for (const [r, a] of PLATE.stops) g.addColorStop(r, `rgba(${pr}, ${pg}, ${pb}, ${a})`);
    wordCtx.fillStyle = g;
    wordCtx.beginPath();
    wordCtx.arc(0, 0, 1, 0, Math.PI * 2);
    wordCtx.fill();
    wordCtx.restore();
    const n = lay.lines.length;
    const yOf = (i) => H / 2 + px * 0.04 + (i - (n - 1) / 2) * px * SUB_FIT.lineH;
    // the DtRH word's look (xrPayload primeSub), stronger: a deep pink glow twice, a dark rim, then a clean white pass
    const pass = (fn) => { for (let i = 0; i < n; i++) fn(lay.lines[i], W / 2, yOf(i)); };
    wordCtx.fillStyle = '#ffffff';
    wordCtx.shadowColor = `rgba(${colours.glow[0]}, ${colours.glow[1]}, ${colours.glow[2]}, 1)`;
    wordCtx.shadowBlur = Math.round(px * 0.24);
    pass((t, x, y) => wordCtx.fillText(t, x, y));
    wordCtx.shadowBlur = Math.round(px * 0.1);
    pass((t, x, y) => wordCtx.fillText(t, x, y));
    wordCtx.shadowBlur = 0;
    wordCtx.lineJoin = 'round';
    wordCtx.lineWidth = Math.max(3, Math.round(px * 0.07));
    wordCtx.strokeStyle = `rgba(${colours.rim[0]}, ${colours.rim[1]}, ${colours.rim[2]}, 0.9)`;
    if (wordCtx.strokeText) pass((t, x, y) => wordCtx.strokeText(t, x, y));
    pass((t, x, y) => wordCtx.fillText(t, x, y));
    wordTex.needsUpdate = true;
    material.map = wordTex;
    // the canvas spans W and H pixels at lay.degPerPx each, flat at SUB_LOOK.distanceM
    place(spanAt(W * lay.degPerPx, SUB_LOOK.distanceM), spanAt(H * lay.degPerPx, SUB_LOOK.distanceM));
    st.words++;
    st.lastLayout = { lines: n, emDeg: +lay.emDeg.toFixed(2), spanDeg: +lay.spanDeg.toFixed(2) };
    return arm('word');
  }

  /** One rendered frame (call on the session's frame, before the render). mul = the payload layer's cap. */
  function tick(mul = 1) {
    const m = mul > 0 ? (mul < 1 ? mul : 1) : 0;
    if (!st.armed) { if (mesh.visible) mesh.visible = false; material.opacity = 0; return; }
    follow();
    if (!st.started) {
      st.started = true;
      st.born = now();
      st.shown++;
      info.kind = st.kind; info.frames = st.frames; info.gentle = st.gentle;
      if (onShow) { try { onShow(info, mesh); } catch (e) { /* a listener never stops the show */ } }
    }
    if (st.gentle) {
      const a = lifeAlpha(now() - st.born, st.life, st.inMs, st.outMs);
      material.opacity = a * m;
      mesh.visible = a > 0.002;
      if (a > 0.002) seen();
      if (now() - st.born >= st.life) { st.armed = false; st.lastFrames = st.framesShown; mesh.visible = false; }
      return;
    }
    if (st.left > 0) {
      st.left--;
      material.opacity = m;
      mesh.visible = m > 0.002;
      seen();
    } else {
      st.armed = false;
      st.lastFrames = st.framesShown;
      material.opacity = 0;
      mesh.visible = false;
    }
  }

  /** Compile the program and upload the word's texture before anything shows. */
  function warm(scene) {
    try { if (renderer && renderer.initTexture) renderer.initTexture(wordTex); } catch (e) { /* ignore */ }
    try { if (renderer && renderer.compile && scene && xr.head) renderer.compile(mesh, xr.head, scene); } catch (e) { /* ignore */ }
  }

  return {
    mesh, material, warm, showWord, tick,
    /** The next word is drawn in this palette (a word lasts a tenth of a second: no ease is needed). */
    setPalette(pal) { colours = wordColours(pal); },
    colours: () => ({ ...colours }),
    busy: () => st.armed,
    stats: () => ({ shown: st.shown, words: st.words, framesShown: st.framesTotal, lastFrames: st.lastFrames,
      refused: st.refused, armed: st.armed, layout: st.lastLayout || null, mode: st.gentle ? 'gentle' : String(st.frames || subMode(getMode(), motion()).frames) }),
    dispose() {
      if (mesh.parent) mesh.parent.remove(mesh);
      try { wordTex.dispose(); } catch (e) { /* ignore */ }
      try { material.dispose(); } catch (e) { /* ignore */ }
      try { geo.dispose(); } catch (e) { /* ignore */ }
    },
  };
}
