/* ============================================================================
 * dome/air/effects.js - what a popped bubble does (lane B, family `effects`).
 *
 * The DtRH headset payload layer (dtrh/game/xrPayload.js, createXrPayload) is
 * reused as it stands: its wash shells round the eyes (pink, the melt, the
 * braindrain with its slow colour-split glitch, the faded gif wash), its Loom
 * spiral disc and its picture tiles for flash pictures, with every comfort
 * floor it already keeps. In the Descent it follows the DOM payload layer
 * through an observer seam; here it follows a small source of our own
 * (makeSource below) that this file feeds from pops, in the very message shapes
 * payloadFx.js sends ('hold', 'holdEnd', 'paint', 'glitch', 'flash').
 *
 * Two things differ from the tube, both at the edge and without a seam:
 *   - where it sits: the payload layer places its discs and tiles in
 *     xr.rigLocked, straight down the tube. The dome has no "ahead", so it is
 *     handed a stand-in xr whose rigLocked is an anchor of ours that follows the
 *     head's yaw and pitch (never roll) with a slow 0.7 s lag: the pictures land
 *     where the player looks and never ride the face;
 *   - how strong it may be: while dome.focus is set no payload may cover the
 *     watched tile at more than half strength. The payload layer multiplies
 *     every opacity by 1 - 0.85 * drain from its Surfacing door, so our source
 *     answers that door with an eased multiplier (1, or FOCUS_CAP while a tile is
 *     watched, falling to 0 on 'surface'); its 200 ms sampling clock is opened
 *     each frame through its public state so the change is a smooth ease.
 *
 * Wave 2 (the owner's first headset session):
 *   - the spiral is this lane's own near spiral (spiral.js): way bigger, closer,
 *     soft-rimmed, woven and compiled at mount, turned at the display's rate and
 *     held where he looked; option `spiral` keeps the wave 1 disc as `kit`;
 *   - subliminal words and pictures are this lane's own (subliminal.js): big,
 *     2 frames by default (option `subframes`), with a quiet snap, the words from
 *     his CCP active set (words.js);
 *   - one big effect at a time: a wash or a spiral fired while another shows
 *     takes its place (the old one eases out, the new one in), so the pop always
 *     fires the kind its bubble showed. Only engine/xr/comfort.js can still turn
 *     a wash down (three large changes a second at most); a refused wash becomes
 *     a word, counted in stats;
 *   - warm(): every payload program the layer will need is compiled, and every
 *     texture uploaded, at mount, so no effect's first use compiles a shader in
 *     the frame.
 *
 * Wave 3: the near spiral follows the view rigidly by default (spiral.js), a
 * subliminal shows 9 frames by default and rides the line of sight, a word is
 * as likely as a picture (curves.js), a subliminal picture that cannot be had
 * lands as a word, and the screen flash (flash.js, option `subflash`) fires
 * from the subliminal's first frame, ticked right after it.
 *
 * Wave 4: the spiral has real depth (spiral.js, option `spiraldepth`: flat |
 * funnel | deep), and the pictures a pop puts up are plainly visible over a
 * watched tile (option `poppics`: plain | faint, curves.js POP_PICTURES). The
 * watched-tile cap described above now holds for what has no picture in it (the
 * pink wash, the melt, the spiral); the flash picture, the glitch's picture and
 * the gif wash come at their own strength, and the glitch's picture, which the
 * Descent draws as a faint grey under a dark sheet, is given most of its sheet.
 * The payload layer has ONE door for all it draws, so the door now carries the
 * pictures' strength and tick() puts the cap back on the pink shell and the
 * kit's spiral disc through the layer's own public handles (presenter.world);
 * no DtRH file is touched. The comfort guard still decides whether a wash may
 * start (allowFlash), every wash still eases in over 800 ms or more, and the
 * surfacing still takes everything down.
 *
 * After the owner wore that cut: a subliminal is a word and never a picture
 * (the `subpic` payload is gone; an old caller that asks for it gets a word),
 * and a flash pop no longer sends the payload layer one small picture tile: it
 * puts up this lane's own batch (flashbatch.js, option `flashcount`), 3 to 5
 * larger pictures fixed in the room round the line of sight, drifting and
 * fading, each one sent away by a click. The batch takes the pictures' cap
 * (`poppics`) and the dome's quiet like the other pictures, and the comfort
 * guard is asked once for the whole batch; a batch it refuses, or one with no
 * picture to be had, lands as a word.
 *
 * Pictures come from media.pick (stills; a gif for the gif wash), each
 * released again after its effect; a Scrolller picture touches the page's
 * "via Scrolller" mark for its life.
 *
 * Wave 5, the niche presets. setPalette(pal) repaints every colour this
 * family draws from the preset's palette (tones.js, `trance` exactly as
 * before): the spiral weaves (spiralsFor below: each SPIRALS colour is a tone
 * of its nearest role), the subliminal's glow and plate, the one-frame flash,
 * the glitch's dark sheet, and the payload layer's washes, whose fixed deep
 * pinks and darks now come through the one additive change in the DtRH kit,
 * washLooks(accent, palette). A wash that is up when the pick lands eases to
 * the new colours over about a second; the payload called `pink` keeps its
 * name and washes in the preset's colour. setWords(list, source) takes the
 * preset's words, and setVeil(veil) its four veil words: where a pop of the
 * spiral, the pink wash or melt, the glitch or the flash lands as a word (the
 * comfort guard refused the wash, or the flash found no picture), the word is
 * the one DtRH's veil of that effect speaks, as the pack names it.
 *
 * Wave 12 (fit.js): the glitch's and the gif wash's picture is no longer
 * cropped to cover the whole view half a metre from the eyes. The loader this
 * file hands the payload layer lays such a picture whole on the layer's wash
 * canvas, at most PICTURE_FIT.maxLongDeg on its long side with a soft edge, and
 * tick() hangs those two shells at WASH_FIT.distM under the bubbles.
 * ==========================================================================*/

import { createXrPayload, washLooks, TIMING, LAYOUT as PAYLOAD_LAYOUT } from '../../dtrh/game/xrPayload.js';
import { composeWashPicture, WASH_FIT } from './fit.js';
import * as kit from '../../dtrh/engine/xr/ui/index.js';
import { allowFlash } from '../../dtrh/engine/xr/comfort.js';
import { activeWords } from '../../dtrh/engine/settings.js';
import { sourceCredit } from '../../dtrh/shared/sourceCredit.js';
import { normalizeParams2 } from '../../dtrh/shared/loomField.js';
import { createImageLoader } from '../../dtrh/engine/xr/fx/tiles.js';
import { motionLevel } from '../../dtrh/shared/motion.js';
import * as switches from '../../dtrh/engine/xr/switches.js';
import { PAYLOADS, isWash, payloadMs, FOCUS_CAP, drainFor, POP_CHOICES, POP_DEFAULT, POP_PICTURES, pictureCap, motionShare } from './curves.js';
import { createNearSpiral, SPIRAL_CHOICES, HOLD_CHOICES, HOLD_DEFAULT, DEPTH_CHOICES, DEPTH_DEFAULT } from './spiral.js';
import { createSubliminal, SUB_FRAMES, SUB_DEFAULT } from './subliminal.js';
import { createFlash, flashPlan, FLASH_CHOICES, FLASH_DEFAULT } from './flash.js';
import { createFlashBatch, batchCount, COUNT_CHOICES, COUNT_DEFAULT, ON_SCREEN_MS, BATCH } from './flashbatch.js';
import { chooseWords } from './words.js';
import { tone, easeK, easeColor } from './tones.js';

export const ANCHOR_LAG_S = 0.7;
// the Loom spirals a spiral pop weaves (live, no gif needed): the page's pink on a deep plum ground
export const SPIRALS = Object.freeze([
  { layer: { style: 'log', arms: 3, turns: 2, duty: 0.5, colors: ['#ff69b4', '#ffe3f2'] }, speed: 2, bg: { kind: 'radial', color: '#2a0a24', outer: '#08040e' }, glow: 0.35 },
  { layer: { style: 'golden', arms: 5, turns: 2.5, duty: 0.45, colors: ['#e56cc0', '#8a5cff'] }, speed: 2, bg: { kind: 'radial', color: '#1d0a2a', outer: '#08040e' }, glow: 0.3 },
  { layer: { style: 'arch', arms: 4, turns: 3, duty: 0.4, colors: ['#ff69b4', '#ffffff'] }, layer2: { enabled: true, arms: 4, turns: 2, duty: 0.3, style: 'log', direction: -1, colors: ['#8a5cff'] }, speed: 1, bg: { kind: 'solid', color: '#14060f' }, glow: 0.25 },
]);
const FALLBACK_WORDS = ['Drop', 'Sink', 'Deeper', 'Blank', 'Empty', 'Obey'];
const HOLD_OF = { pink: 'pink', melt: 'pink', glitch: 'braindrain', gifwash: 'gifwash' };
export const isBig = (p) => isWash(p) || p === 'spiral';
export const OPTIONS = Object.freeze({ spiral: SPIRAL_CHOICES, spiralhold: HOLD_CHOICES, subframes: SUB_FRAMES, subflash: FLASH_CHOICES,
  spiraldepth: DEPTH_CHOICES, poppics: POP_CHOICES, flashcount: COUNT_CHOICES });
export const OPTION_DEFAULTS = Object.freeze({ spiral: 'near', spiralhold: HOLD_DEFAULT, subframes: SUB_DEFAULT, subflash: FLASH_DEFAULT,
  spiraldepth: DEPTH_DEFAULT, poppics: POP_DEFAULT, flashcount: COUNT_DEFAULT });
// the glitch's dark sheet (xrPayload washLooks().braindrain), whose alpha POP_PICTURES sets
const GLITCH_GROUND = '#0a0410';

/** A Loom param set with every colour in it turned into a tone of the palette (its nearest role). Pure. */
export function spiralFor(pal, p) {
  const t = (c) => (typeof c === 'string' && /^#[0-9a-f]{6}$/i.test(c) ? tone(pal, c) : c);
  const out = { ...p };
  if (p.layer) out.layer = { ...p.layer, colors: Array.isArray(p.layer.colors) ? p.layer.colors.map(t) : p.layer.colors };
  if (p.layer2) out.layer2 = { ...p.layer2, colors: Array.isArray(p.layer2.colors) ? p.layer2.colors.map(t) : p.layer2.colors };
  if (p.bg) { out.bg = { ...p.bg }; if (p.bg.color) out.bg.color = t(p.bg.color); if (p.bg.outer) out.bg.outer = t(p.bg.outer); }
  return out;
}
/** The spiral weaves in a palette's colours (the same weaves, the same count). */
export function spiralsFor(pal, base = SPIRALS) { return base.map((p) => spiralFor(pal, p)); }

/** The payload layer's wash colours for a palette: the accent and the kit's washLooks palette (trance: its own). */
export function washTones(pal) {
  return { accent: tone(pal, '#ff69b4', 'accent'),
    palette: { hot: tone(pal, '#ff1493', 'hot'), deep: tone(pal, '#d6087a', 'hot'), ink: tone(pal, '#0a0410', 'ink'), ground: tone(pal, '#120610', 'ink') },
    glitchGround: tone(pal, GLITCH_GROUND, 'ink') };
}

/** Which of the pack's veil words an effect speaks (DtRH's veils: spiral, pinkfilter, glitch, flash). */
export const VEIL_OF = Object.freeze({ spiral: 'spiral', pink: 'pinkfilter', melt: 'pinkfilter', glitch: 'glitch', flash: 'flash' });
/** The veil word for a payload, or null (no veil, or the pack has none for it). */
export function veilWord(veil, payload) {
  const k = VEIL_OF[payload];
  const w = k && veil && typeof veil[k] === 'string' ? veil[k].trim() : '';
  return w || null;
}

/** A source in the shape xrPayload follows: observe(), snapshot(), pickImage(), surfacing(). */
export function makeSource({ pickImage, mul }) {
  let fn = null;
  return {
    observe(f) { fn = f; return () => { if (fn === f) fn = null; }; },
    snapshot() { return null; },
    pickImage,
    surfacing(out) { out.melt = 0; out.drain = drainFor(mul()); return out; },
    send(type, data) { if (fn) fn(type, data); },
  };
}

/**
 * createEffects({ THREE, xr, dome, media, renderer?, scene?, rand, loadImage?, createCanvas?, fieldFactory?, now?, motion?,
 *   onSubliminal?, spirals?, world?, onFlashDismiss?, flashYield? }) -> { mount(), unmount(), tick(dt, s), fire(kind), washBusy(),
 *   setWords(list), anchor, stats() }.
 * s = { quiet } (the surfacing). onSubliminal(info, point) runs on a subliminal's first frame (point in the rig).
 * spirals = the Loom param sets a spiral pop weaves (SPIRALS unless a preset hands in its own: the one value that
 * sets the spiral's weave and colours, and the tint of the motes that ride it). world = the dome's world group (the
 * watched tile's direction is read in it, so a flash batch keeps that tile's middle clear). onFlashDismiss({ point
 * (world), hand }) runs when a click sends a flash picture away. flashYield(worldRay) is the flash batch's yieldRay
 * (flashbatch.js, lane CLICK): true lets a pointer's ray pass a picture to a bubble the eye sees uncovered.
 */
export function createEffects({ THREE, xr, dome, media, renderer = null, scene = null, rand = Math.random, loadImage, createCanvas,
  fieldFactory, now, motion = motionLevel, onSubliminal = null, warm = true, spirals = SPIRALS, world = null, onFlashDismiss = null,
  palette = null, flashYield = null } = {}) {
  // wave 5: the palette in force, the spiral weaves in its colours, the washes' colours, the pack's veil words
  let pal = palette;
  const baseSpirals = spirals;
  let curSpirals = spiralsFor(pal, baseSpirals);
  let wash = washTones(pal);
  let veil = null;
  let washEaseS = 0;                  // > 0 while a wash that is up eases to a new palette
  const anchor = new THREE.Group();
  anchor.name = 'dome-payload-anchor';
  const stand = { head: xr.head, rigLocked: anchor };
  const lent = [];                    // { id, at } pictures to hand back to media
  const fired = {}, refused = { wash: 0, picture: 0, subliminal: 0, flash: 0 };
  for (const k of PAYLOADS) fired[k] = 0;
  let mulNow = 1, clockMs = 0, mounted = false, quiet = false;
  // wave 4: the cap in its parts. quietNow falls to 0 with the surfacing; capNow is the watched-tile cap of what has
  // no picture; picCapNow is the pictures' own (POP_PICTURES); picMul = quietNow * picCapNow is what the payload
  // layer's door is told, and mulNow = quietNow * capNow is what the spiral and the plain washes get, as before.
  let quietNow = 1, capNow = 1, picCapNow = 1, picMul = 1, glitchLook = null;
  let glitchPhase = 0;                // wave 6: the glitch's colour drift, stepped at the motion share
  const yp = { yaw: 0, pitch: 0, snap: true };
  const _f = new THREE.Vector3();
  const clock = now || (() => (typeof performance !== 'undefined' ? performance.now() : Date.now()));
  const load = loadImage || createImageLoader();
  let wordList = chooseWords(null, safeDtrhWords());
  let warmed = null;
  let twin = null;                    // a stand-in tile material, kept so its compiled program stays alive

  function safeDtrhWords() {
    let w = null;
    try { w = activeWords(); } catch (e) { w = null; }
    return Array.isArray(w) && w.length ? w : FALLBACK_WORDS;
  }

  function lend(item, lifeMs) {
    if (!item) return null;
    lent.push({ id: item.id, at: clockMs + lifeMs + 1500 });
    if (item.remote) { try { sourceCredit.touch(lifeMs + 1500); } catch (e) { /* the mark is best effort */ } }
    return item.url;
  }
  async function pickUrl(kind, lifeMs) {
    if (!media || typeof media.pick !== 'function') return null;
    try {
      const got = await media.pick({ kind, count: 1 });
      return lend(got && got[0], lifeMs);
    } catch (e) { return null; }
  }

  const source = makeSource({ pickImage: () => pickUrl('still', 2600), mul: () => picMul });
  // wave 12 (fit.js): a picture the glitch or the gif wash paints reaches the payload layer already laid out whole
  // on its wash canvas, at most PICTURE_FIT.maxLongDeg on its long side, with a soft transparent edge; every other
  // picture the layer loads passes as it is
  const washUrls = new Set();
  const canvasFor = createCanvas || ((w, h) => { const c = document.createElement('canvas'); c.width = w; c.height = h; return c; });
  const fitted = { washes: 0, failed: 0 };
  const opts = { THREE, kit, xr: stand, source };
  opts.loadImage = (url, done) => load(url, (img) => {
    if (!washUrls.has(url)) { done(img); return; }
    washUrls.delete(url);
    if (!img) { done(null); return; }
    const c = composeWashPicture(img, canvasFor);
    if (c) fitted.washes++; else fitted.failed++;
    done(c);
  });
  if (createCanvas) opts.createCanvas = createCanvas;
  if (fieldFactory) opts.fieldFactory = fieldFactory;
  if (now) opts.now = now;
  const presenter = createXrPayload(opts);

  const spiralOpts = { THREE, renderer, xr, anchor, spirals: curSpirals, motion, rand };
  if (createCanvas) spiralOpts.createCanvas = createCanvas;
  if (fieldFactory) spiralOpts.fieldFactory = fieldFactory;
  if (now) spiralOpts.now = now;
  const near = createNearSpiral(spiralOpts);

  // wave 3: the one-frame screen flash on a subliminal's first frame (option subflash), a slow swell when gentle
  const flash = createFlash(now ? { THREE, xr, now, palette: pal } : { THREE, xr, palette: pal });
  const subOpts = { THREE, renderer, xr, motion, palette: pal, getMode: () => switches.optionValue('subframes') || OPTION_DEFAULTS.subframes,
    onShow: (info, mesh) => {
      flash.trigger(flashPlan(switches.optionValue('subflash') || OPTION_DEFAULTS.subflash, info.gentle, motion()));
      if (onSubliminal) { mesh.getWorldPosition(_f); onSubliminal(info, _f); }
    } };
  if (createCanvas) subOpts.createCanvas = createCanvas;
  if (now) subOpts.now = now;
  const sub = createSubliminal(subOpts);

  // wave 4: what a flash bubble puts up, a batch of pictures fixed in the room that a click sends away (flashbatch.js)
  const batchOpts = { THREE, renderer, xr, motion, rand, onDismiss: (e) => { if (onFlashDismiss) onFlashDismiss(e); } };
  if (createCanvas) batchOpts.createCanvas = createCanvas;
  if (now) batchOpts.now = now;
  if (flashYield) batchOpts.yieldRay = flashYield;
  const batch = createFlashBatch(batchOpts);
  let offBatchRay = null;
  const _kd = new THREE.Vector3(), _km = new THREE.Matrix4();
  /** The watched tile's middle as a direction in the rig, for the batch to keep clear (null: none, or not known). */
  function watchedDir() {
    const f = dome.focus;
    if (!f || !f.dir || !world) return null;
    world.updateWorldMatrix(true, false);
    xr.rig.updateWorldMatrix(true, false);
    _kd.set(f.dir.x, f.dir.y, f.dir.z).transformDirection(world.matrixWorld).transformDirection(_km.copy(xr.rig.matrixWorld).invert());
    return [_kd.x, _kd.y, _kd.z];
  }
  async function pickMany(kind, count, lifeMs) {
    if (!media || typeof media.pick !== 'function') return [];
    try {
      const got = await media.pick({ kind, count });
      return (got || []).slice(0, count).map((it) => lend(it, lifeMs)).filter(Boolean);
    } catch (e) { return []; }
  }
  // each picture is read for its own bars as it arrives (flashbatch.js prepare), not in the frame the batch appears
  const loadOne = (url) => new Promise((res) => { try { load(url, (img) => res(img ? batch.prepare(img) : null)); } catch (e) { res(null); } });

  const opt = (name) => switches.optionValue(name) || OPTION_DEFAULTS[name];
  const popLook = () => POP_PICTURES[opt('poppics')] || POP_PICTURES[POP_DEFAULT];
  const holdLive = (k) => { const h = presenter.state.holds[k]; return !!h && (h.ch.to > 0 || h.deadline !== Infinity); };
  const kitSpiralLive = () => holdLive('spiral');
  /** A full-view effect (a wash or a spiral) is showing. */
  function bigLive() {
    for (const k of ['pink', 'braindrain', 'gifwash']) if (holdLive(k)) return true;
    return near.live() || kitSpiralLive();
  }
  /** Ease every big effect out except the one this payload is about to take over. */
  function endBigExcept(k) {
    const keep = HOLD_OF[k] || null;
    for (const h of ['pink', 'braindrain', 'gifwash']) if (h !== keep && holdLive(h)) source.send('holdEnd', { kind: h });
    if (keep !== 'braindrain' && presenter.state.glitch.until) source.send('glitchEnd', {});
    if (k !== 'spiral') { if (near.live()) near.end(); if (kitSpiralLive()) source.send('holdEnd', { kind: 'spiral' }); }
  }

  function pickWord() {
    const w = wordList.words.length ? wordList.words : FALLBACK_WORDS;
    return w[Math.floor(rand() * w.length)];
  }
  /** The word a pop of `payload` speaks when it lands as a word: its veil word, else any word of the list. */
  function wordFor(payload) {
    const v = veilWord(veil, payload);
    if (v) { veilSpoken++; return v; }
    return pickWord();
  }
  let veilSpoken = 0;

  /** Fire one payload now. Returns the payload actually fired (a wash the comfort guard refuses becomes a word). */
  function fire(kind) {
    if (!mounted || quiet) return null;
    let k = PAYLOADS.includes(kind) ? kind : 'subword';
    const asked = k;
    const depth = dome.depth;
    if (isWash(k) && !(now ? allowFlash(1, now()) : allowFlash(1))) { refused.wash++; k = 'subword'; }
    if (isBig(k)) endBigExcept(k);
    const ms = payloadMs(k, depth);
    const send = (t, d) => source.send(t, d);
    switch (k) {
      case 'flash': {
        // a batch of real stills, fixed in the room where he looks when they have loaded. No picture to be had (an
        // empty pool, failed decodes) or a batch the comfort guard refuses: the pop still lands, as a word.
        const n = batchCount(opt('flashcount'), rand);
        const life = ON_SCREEN_MS + n * BATCH.staggerMs[1] + 1200;
        const asWord = (why) => { refused[why]++; if (mounted && !quiet && !sub.showWord(wordFor('flash'))) refused.subliminal++; };
        pickMany('still', n, life).then((urls) => {
          if (!mounted || quiet) return null;
          if (!urls.length) { asWord('picture'); return null; }
          return Promise.all(urls.map(loadOne)).then((imgs) => {
            if (!mounted || quiet) return;
            const ok = imgs.filter(Boolean);
            if (!ok.length) { asWord('picture'); return; }
            const keep = watchedDir();
            if (!batch.show(ok, { keepDirs: keep ? [keep] : null })) asWord('flash');
          });
        });
        break;
      }
      case 'subword':
        // a plain subliminal draws from the list; a wash the comfort guard turned into a word speaks its veil word
        if (!sub.showWord(asked === 'subword' ? pickWord() : wordFor(asked))) refused.subliminal++;
        break;
      case 'spiral': {
        const mode = opt('spiral');
        const i = Math.floor(rand() * curSpirals.length);
        if (mode === 'off') break;
        if (mode === 'kit') {
          const p = normalizeParams2(curSpirals[i]);
          send('paint', { kind: 'spiral', src: { loom: true, params: p, id: 'dome:spiral', href: null } });
          send('hold', { kind: 'spiral', opacity: 0.8, durMs: ms, rampMs: 1100 });
        } else near.fire(i, { durMs: ms, rampMs: 1100, opacity: 0.8, look: mode, hold: opt('spiralhold'), depth: opt('spiraldepth') });
        break;
      }
      case 'pink':
        send('hold', { kind: 'pink', opacity: 0.42, durMs: ms, rampMs: 900, melt: false });
        break;
      case 'melt':
        send('hold', { kind: 'pink', opacity: 0.5, durMs: ms, rampMs: 1200, melt: true });
        break;
      case 'glitch':
        pickUrl('still', ms).then((url) => {
          if (!mounted) return;
          if (url) { washUrls.add(url); send('paint', { kind: 'braindrain', src: url }); }
          send('hold', { kind: 'braindrain', opacity: popLook().glitch.hold, durMs: ms, rampMs: 800 });
          send('glitch', { ms: Math.round(ms * 0.8) });
        });
        break;
      case 'gifwash':
        // a pool with no GIF file in it (Scrolller alone holds stills, loops and clips) used to mean no wash at all:
        // the wash draws one frame of its picture either way, so it takes a still instead
        pickUrl('gif', ms).then((url) => url || pickUrl('still', ms)).then((url) => {
          if (!mounted) return;
          if (!url) { refused.picture++; return; }
          washUrls.add(url);
          send('paint', { kind: 'gifwash', src: url });
          send('hold', { kind: 'gifwash', opacity: popLook().gifwash.hold, durMs: ms, rampMs: 1000 });
        });
        break;
      default: break;
    }
    fired[k]++;
    return k;
  }

  /**
   * Compile every program the payloads will draw with and upload every texture they own, before any shows:
   * the near spiral (woven here), the subliminal quad, the wash shells round the eyes and the presenter's discs,
   * and a stand-in with the picture tiles' exact material settings (map + alpha map), whose program the first
   * flash then finds ready. Returns the milliseconds it took.
   */
  function warmAll() {
    const t0 = clock();
    const sc = scene;
    try { near.warm(sc); } catch (e) { /* the spiral warms on first use instead */ }
    try { sub.warm(sc); } catch (e) { /* ignore */ }
    try { flash.warm(sc, renderer); } catch (e) { /* ignore */ }
    try { if (batch.mesh.parent !== xr.rig) xr.rig.add(batch.mesh); batch.warm(sc); } catch (e) { /* the first batch compiles instead */ }
    if (renderer && typeof renderer.compile === 'function' && sc) {
      try {
        const c = (w, h) => { const cv = createCanvas ? createCanvas(w, h) : document.createElement('canvas'); cv.width = w; cv.height = h; return cv; };
        const map = new THREE.CanvasTexture(c(4, 4));
        if ('colorSpace' in map && THREE.SRGBColorSpace) map.colorSpace = THREE.SRGBColorSpace;
        const alphaMap = new THREE.CanvasTexture(c(4, 4));
        if ('colorSpace' in alphaMap && THREE.SRGBColorSpace) alphaMap.colorSpace = THREE.SRGBColorSpace;
        const mat = new THREE.MeshBasicMaterial({ map, alphaMap, transparent: true, depthWrite: false, depthTest: false, toneMapped: false, fog: false });
        twin = { mesh: new THREE.Mesh(new THREE.PlaneGeometry(1, 1), mat), map, alphaMap };
        renderer.compile(twin.mesh, xr.head, sc);
      } catch (e) { /* the first flash compiles instead */ }
      try { renderer.compile(anchor, xr.head, sc); } catch (e) { /* ignore */ }
      try { renderer.compile(xr.head, xr.head, sc); } catch (e) { /* ignore */ }
    }
    warmed = Math.round(clock() - t0);
    return warmed;
  }

  /** Wave 12: a picture shell at the fitted distance, order, scale and feather (cheap enough to say every frame). */
  const SHELL_SCALE = WASH_FIT.distM / PAYLOAD_LAYOUT.washRadiusM;
  function fitPictureShell(sh) {
    if (!sh || !sh.mesh) return;
    const m = sh.mesh;
    if (m.scale.x !== SHELL_SCALE) m.scale.setScalar(SHELL_SCALE);
    if (m.renderOrder !== WASH_FIT.renderOrder) m.renderOrder = WASH_FIT.renderOrder;
    const u = sh.uniforms;
    if (u && u.uMapOn.value > 0.5) {
      u.uMapScale.value = WASH_FIT.mapScale;
      u.uMapFeather.value.set(WASH_FIT.feather[0], WASH_FIT.feather[1]);
    }
  }

  /** The wash look each shell shows now (the pink shell's is the melt's while a melt holds), for the palette in force. */
  function washTargets() {
    const W = presenter.world;
    if (!W) return [];
    const g = popLook().glitch;
    return [
      [W.shells.pink, presenter.state.holds.pink.melt ? W.looks.melt : W.looks.pink],
      [W.shells.gifwash, W.looks.gifwash],
      [W.shells.braindrain, { a: [wash.glitchGround, g.ground], b: [wash.glitchGround, g.ground], centre: [0.5, 0.5], radius: [1, 1] }],
    ];
  }
  /** The layer's looks in the palette's colours; `ease` leaves the shells to tick(), which eases them over a second. */
  function paintWashes(ease) {
    const W = presenter.world;
    if (!W) return;
    W.looks = washLooks(wash.accent, wash.palette);
    if (ease) { washEaseS = 1.1; return; }
    washEaseS = 0;
    for (const [sh, look] of washTargets()) sh.setGradient(look);
    glitchLook = popLook().glitch;
  }
  const _wc = new THREE.Color();
  function easeWashes(step) {
    const k = easeK(step);
    washEaseS -= step;
    for (const [sh, look] of washTargets()) {
      if (washEaseS <= 0) { sh.setGradient(look); continue; }
      const u = sh.uniforms;
      easeColor(u.uColA.value, _wc.set(look.a[0]), k);
      easeColor(u.uColB.value, _wc.set(look.b[0]), k);
      easeColor(u.uColC.value, _wc.set((look.c || look.b)[0]), k);
    }
    if (washEaseS <= 0) { washEaseS = 0; glitchLook = popLook().glitch; }
  }

  /** Repaint every colour of this family for a palette: eased over about a second, or at once (`instant`). */
  function setPalette(next, instant = false) {
    pal = next;
    curSpirals = spiralsFor(pal, baseSpirals);
    near.setSpirals(curSpirals);
    sub.setPalette(pal);
    flash.setPalette(pal);
    wash = washTones(pal);
    if (mounted) paintWashes(!instant);
  }

  function mount() {
    if (mounted) return;
    xr.rig.add(anchor);
    presenter.mount();
    paintWashes(false);   // the layer's new shells, in the palette in force
    mounted = true;
    yp.snap = true;
    glitchLook = null;   // the layer's shells are new: the glitch's sheet takes its look again on the next frame
    // the flash pictures answer the pointers: a press on one is theirs, and the tile behind never sees it
    if (!offBatchRay && typeof xr.addRayTarget === 'function') offBatchRay = xr.addRayTarget({ object3D: batch.mesh, onRay: batch.onRay });
    if (warm) warmAll();
  }
  function unmount() {
    if (!mounted) return;
    mounted = false;
    presenter.unmount();
    if (anchor.parent) anchor.parent.remove(anchor);
    try { near.dispose(); } catch (e) { /* ignore */ }
    try { sub.dispose(); } catch (e) { /* ignore */ }
    try { flash.dispose(); } catch (e) { /* ignore */ }
    try { if (offBatchRay) offBatchRay(); } catch (e) { /* ignore */ }
    offBatchRay = null;
    try { batch.dispose(); } catch (e) { /* ignore */ }
    if (twin) {
      try { twin.mesh.geometry.dispose(); twin.mesh.material.dispose(); twin.map.dispose(); twin.alphaMap.dispose(); } catch (e) { /* ignore */ }
      twin = null;
    }
    for (const l of lent) { try { media && media.release && media.release(l.id); } catch (e) { /* ignore */ } }
    lent.length = 0;
  }

  /** One frame: the anchor eases after the head, the strength cap eases, the payload layer steps. */
  function tick(dt, s = {}) {
    if (!mounted) return;
    const step = Math.max(0, Math.min(0.1, Number(dt) || 0));
    clockMs += step * 1000;
    quiet = !!s.quiet;
    // the anchor: the head's place and its yaw and pitch, eased, never its roll
    anchor.position.copy(xr.head.position);
    _f.set(0, 0, -1).applyQuaternion(xr.head.quaternion);
    const yaw = Math.atan2(-_f.x, -_f.z), pitch = Math.asin(Math.max(-1, Math.min(1, _f.y)));
    const k = yp.snap ? 1 : 1 - Math.exp(-step / ANCHOR_LAG_S);
    let dy = yaw - yp.yaw; dy = Math.atan2(Math.sin(dy), Math.cos(dy));
    yp.yaw += dy * k; yp.pitch += (pitch - yp.pitch) * k; yp.snap = false;
    anchor.rotation.set(yp.pitch, yp.yaw, 0, 'YXZ');
    // the strength caps: nothing once the dome surfaces; half while a tile is watched for the spiral and the washes
    // with no picture in them; and for the pictures a pop puts up, what the `poppics` look says (all of it by default)
    const look = popLook(), watched = !!dome.focus;
    const ease = 1 - Math.exp(-step / 0.35);
    quietNow += ((quiet ? 0 : 1) - quietNow) * ease;
    capNow += ((watched ? FOCUS_CAP : 1) - capNow) * ease;
    picCapNow += (pictureCap(opt('poppics'), watched) - picCapNow) * ease;
    mulNow = quietNow * capNow;
    picMul = quietNow * picCapNow;
    if (presenter.state && presenter.state.surf) presenter.state.surf.next = 0;   // read the door every frame
    presenter.tick(step);
    const W = presenter.world;
    if (W) {
      // wave 12 (fit.js): the two shells that carry a picture hang at WASH_FIT.distM, not half a metre from the eyes,
      // under the bubbles, and lay their canvas (already fitted and feathered) over WASH_FIT.mapScale of the patch
      fitPictureShell(W.shells.braindrain);
      fitPictureShell(W.shells.gifwash);
      // the payload layer has one door for everything it draws, and it now carries the pictures' strength; the pink
      // wash, the melt and the kit's spiral disc have no picture, so the watched-tile cap is put back on them here
      const back = picCapNow > 1e-3 ? Math.min(1, capNow / picCapNow) : 1;
      if (back < 0.999) {
        W.shells.pink.setOpacity(W.shells.pink.uniforms.uOpacity.value * back);
        if (W.discs.spiral.mesh.visible) W.discs.spiral.mesh.material.opacity *= back;
      }
      // the glitch's picture: how much of the wash it is, how grey, and how dark the sheet round it is
      const g = look.glitch, drain = W.shells.braindrain;
      if (washEaseS > 0) easeWashes(step);   // a new palette: the shells ease to it, the glitch's sheet with them
      else if (glitchLook !== g) {
        glitchLook = g;
        drain.setGradient({ a: [wash.glitchGround, g.ground], b: [wash.glitchGround, g.ground], centre: [0.5, 0.5], radius: [1, 1] });
      }
      if (drain.uniforms.uMapOn.value > 0.5) { drain.uniforms.uMapMix.value = g.mix; drain.uniforms.uLuma.value = g.luma; }
      // wave 6, the low motion setting: the melt's sway and sag are scaled by the motion share (half in low), and the
      // glitch's colour bands drift on a phase of our own stepped at that share (one sweep in 5.2 s in full, as the
      // kit's own, 10.4 s in low). The kit's layer (dtrh/game/xrPayload.js) only knows `off`, so the dome does it here.
      const mk = motionShare(s);
      const pu = W.shells.pink.uniforms;
      pu.uDrip.value = 0.5 + (pu.uDrip.value - 0.5) * mk;
      pu.uSag.value *= mk;
      glitchPhase = (glitchPhase + (2 * Math.PI * step * mk) / (TIMING.glitchDriftMs / 1000)) % (2 * Math.PI);
      drain.uniforms.uPhase.value = glitchPhase;
    }
    near.tick(step, mulNow);
    // The subliminal and its flash last a tenth of a second and the owner asked for them to be noticeable, so the
    // watched-tile cap does not halve them (from wave 3 a tile is watched nearly always). Quiet still silences them.
    sub.tick(quietNow);
    flash.tick(quietNow, dome.dim);   // after the subliminal: a flash it triggered shows on this very frame
    batch.tick(picMul);               // the flash bubble's pictures: the pictures' own cap, and nothing once quiet
    // hand pictures back once their effect is long gone
    for (let i = lent.length - 1; i >= 0; i--) {
      if (clockMs >= lent[i].at) { try { media && media.release && media.release(lent[i].id); } catch (e) { /* ignore */ } lent.splice(i, 1); }
    }
  }

  return {
    anchor, presenter, source, near, sub, mount, unmount, tick, fire, setPalette,
    washBusy: bigLive,
    /** The words a subliminal draws from (a preset's, or his active set); `name` labels where they came from in stats. */
    setWords(active, name = null) {
      wordList = chooseWords(active, safeDtrhWords());
      if (name && wordList.source === 'ccp-active') wordList = { ...wordList, source: String(name) };
      return { source: wordList.source, count: wordList.words.length };
    },
    /** The pack's four veil words ({ spiral, pinkfilter, glitch, flash }), or null for none. */
    setVeil(v) { veil = v && typeof v === 'object' ? { ...v } : null; return veil; },
    get palette() { return pal; },
    get spirals() { return curSpirals; },
    get mul() { return mulNow; },
    meshes() {
      const out = [];
      anchor.traverse((o) => { if (o.isMesh) out.push(o); });
      for (const c of xr.head.children) if (c.isMesh && /^xr-wash/.test(c.name)) out.push(c);
      for (const o of [near.mesh, near.inner, near.motes]) if (o.parent === xr.rig) out.push(o);
      if (sub.mesh.parent === xr.rig) out.push(sub.mesh);
      if (flash.mesh.parent === xr.head) out.push(flash.mesh);
      if (batch.mesh.parent === xr.rig) out.push(batch.mesh);
      return out;
    },
    flash, batch,
    get picMul() { return picMul; },
    stats: () => ({ fired: { ...fired }, refused: { ...refused }, mul: Math.round(mulNow * 100) / 100, picMul: Math.round(picMul * 100) / 100,
      poppics: opt('poppics'), lent: lent.length, warmMs: warmed,
      words: { source: wordList.source, count: wordList.words.length, veil: !!veil, veilSpoken }, washEasing: washEaseS > 0,
      spiral: near.stats(), sub: sub.stats(), flash: flash.stats(),
      batch: batch.stats(), flashcount: opt('flashcount'), fitted: { ...fitted }, ...presenter.stats }),
  };
}
