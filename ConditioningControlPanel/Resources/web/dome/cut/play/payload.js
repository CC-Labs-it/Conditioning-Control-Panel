/* ============================================================================
 * dome/cut/play/payload.js - what a shot bubble sets off (round 4, lane
 * SHOOT; built by lane FLIGHT in round 3 for the uncut cards' edge pop).
 *
 * The owner, round 4: "Bubbles with effects (subliminals, spirals (the deep
 * one we are alredy using in the dtrh), fullscreengif image (the glitch bubble
 * from the dtrh), and a flash one that spowns 3 cards". A bubble shows its kind
 * and, when it is shot, plays it. The flash bubble throws its cards itself
 * (play/index.js); the other three are the Hypnodrome's own effects, played by
 * its own code: this file builds one dome effects family (dome/air/effects.js
 * createEffects, the same one the dome's air mounts) and asks it for:
 *   subliminal  the dome's subliminal word (air/subliminal.js), from the
 *               preset's pool; a bubble that carried a word flashes THAT word.
 *   spiral      the dome's near spiral (air/spiral.js, the Descent's deep
 *               spiral), cut short here to PAYLOAD.spiralS.
 *   glitch      the Descent's glitch bubble (the dome's BrainDrain wash: a
 *               real Scrolller still laid whole over the view with its slow
 *               colour-split), cut short to PAYLOAD.washS. It loads a picture
 *               as an image: it needs no video decoder.
 * The dome's comfort guard (engine/xr/comfort.js) still decides whether a
 * wash may start and turns a refused one into a word; the dome's options
 * (spiral, subframes, subflash) and its motion level apply as in the dome.
 *
 * Gentle spacing (kept from round 3): two effects are at least PAYLOAD.minGapS
 * apart. A bubble shot inside that gap still plays its own effect, a moment
 * later, when the gap is over; while one waits, another shot inside the gap is
 * merged (counted, no effect), so they never pile up.
 *
 * The headset draws the effects in the session's rig, where the dome puts
 * them. The flat page draws nothing of the rig (session.js hides it off a
 * session), so while an effect is up on the flat page the rig is shown and its
 * head follows the flat camera, and both go back as they were once the effect
 * is gone. Nothing here touches the camera or the rig's pose in the headset.
 *
 * Round 5, POWER (the owner: "the later we pop them ... the longer the effect
 * and stronger lasts"). fire() takes the bubble's power (0..1, how far along
 * its way it was) and rules.js powerShape turns it into a strength and a
 * length: at PLAY.powerFloor an effect is a brief, light touch, at 1 it is
 * what played before, a little longer. The dome's effects take no strength of
 * their own, so this file scales what they drew, after their tick, every
 * frame (each of them writes its opacity fresh every frame): the spiral's
 * sheet, its inner sheet and its motes; the glitch's picture shell; the
 * subliminal word, whose shown frames are also cut to its length (never more
 * than the dome shows). The lengths are this file's own cut-short times
 * (PAYLOAD.spiralS, washS), and every one still eases in and out through the
 * dome's own ramps: nothing here makes a light jump.
 *
 * Timing: the effects run on this file's own visual clock (ms, stepped by the
 * frame's dt); the spacing is on the game clock (cut.time()). The dome's
 * effects and its preset reader are imported when the page has a DOM, after
 * mount, so the lane still mounts in node and the deal goes on without them.
 * ==========================================================================*/

import * as switches from '../../../dtrh/engine/xr/switches.js';
import { motionK } from '../../core/motion.js';
import { powerShape } from './rules.js';

export const KINDS = Object.freeze(['subliminal', 'spiral', 'glitch']);
/** Which dome payload each kind plays (dome/air/curves.js PAYLOADS). */
export const DOME_KIND = Object.freeze({ subliminal: 'subword', spiral: 'spiral', glitch: 'glitch' });
/** How long each effect runs here (s), the least gap between two, and how long the flat page keeps the rig shown after one. */
export const PAYLOAD = Object.freeze({ minGapS: 2.4, spiralS: 3.2, washS: 3.2, flatHoldS: { subliminal: 1.6, spiral: 4.6, glitch: 4.6 } });

/** A small seeded random (mulberry32). */
export function seededRand(seed = 1) {
  let a = seed >>> 0;
  return () => { a = (a + 0x6d2b79f5) >>> 0; let t = a; t = Math.imul(t ^ (t >>> 15), t | 1); t ^= t + Math.imul(t ^ (t >>> 7), t | 61); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
}

/**
 * When an effect asked at game time t may play, given the last one played at lastT and one already waiting (wait, a
 * time or null): { play: 'now' | 'later' | 'merge', at }. Pure. A clock that jumped back (a seek) plays at once.
 */
export function spacing(t, lastT, wait) {
  if (!(t - lastT < PAYLOAD.minGapS) || t < lastT) return { play: 'now', at: t };
  if (wait != null) return { play: 'merge', at: wait };
  return { play: 'later', at: lastT + PAYLOAD.minGapS };
}

/**
 * createPayload({ THREE, renderer, scene, world, xr, dome, media, cut, camera, rand?, factory? }) ->
 *   { fire({ id, kind, point, word, t, power }) -> 'now' | 'later' | 'merge' | null, frame(dt, presenting), stats(), dispose() }
 * fire asks for the shot bubble's own effect (kind one of KINDS); it plays now, or when the gap is over, and cut
 * 'payload' { id, kind, point, t, power } is emitted as it plays (power 1 when the caller gave none). factory(opts) builds the effects family (createEffects by
 * default; a test hands in a stand-in); with no DOM (node) and no factory there are no effects, and the spacing and
 * its events go on all the same.
 */
export function createPayload({ THREE, renderer = null, scene = null, world = null, xr, dome = null, media = null, cut, camera = null,
  rand = Math.random, factory = null, read = null }) {
  let clockMs = 0;
  const now = () => clockMs;
  const st = { dealt: 0, merged: 0, waited: 0, swapped: 0, skipped: 0, words: 0, played: {}, refused: 0, failed: null, flatShown: 0,
    last: null, subCut: 0 };
  for (const k of KINDS) st.played[k] = 0;
  let lastT = -1e9;
  let fx = null, disposed = false;
  const tickIn = { quiet: false, motion: 1 };   // pass 31: what the frame hands fx.tick, reused
  let readPreset = (p) => ({ id: 'trance', palette: null, words: [], veil: null, raw: p });
  function build(make, read) {
    if (disposed || !make || !xr || !xr.rig || !xr.head) return;
    if (read) readPreset = read;
    try {
      const preset = readPreset(dome && dome.preset);
      fx = make({ THREE, xr, dome: dome || { depth: 0, dim: 0, focus: null }, media, rand, renderer, scene, world, palette: preset.palette, now });
      if (fx.setWords) fx.setWords(preset.words, 'preset:' + preset.id);
      if (fx.setVeil) fx.setVeil(preset.veil);
      fx.mount();
    } catch (e) { st.failed = String(e && e.message || e); fx = null; }
  }
  let optDefaults = { spiral: 'near' };   // round 9: the dome's option defaults (air/effects.js), for a band's near spiral
  // lane MINE: a test may hand the dome's own preset reader (air/index.js readPreset) with its stand-in family
  const ready = factory ? Promise.resolve(build(factory, read))
    : typeof document === 'undefined' ? Promise.resolve()
      : Promise.all([import('../../air/effects.js'), import('../../air/index.js')])
        .then(([E, A]) => { if (E.OPTION_DEFAULTS) optDefaults = E.OPTION_DEFAULTS; build(E.createEffects, A.readPreset); })
        .catch((e) => { st.failed = String(e && e.message || e); });
  const offs = [];
  if (dome && typeof dome.on === 'function') {
    offs.push(dome.on('preset', (raw) => {
      if (!fx) return;
      const preset = readPreset(raw || dome.preset);
      try { fx.setPalette(preset.palette, false); fx.setWords(preset.words, 'preset:' + preset.id); fx.setVeil(preset.veil); } catch (e) { /* the effects keep their colours */ }
    }));
  }

  // ---- what can play now (a kind that cannot is played as the dome plays it anyway: the comfort guard and the
  // effects' own fallbacks turn it into a word, so a shot bubble always answers) ----
  function poolHas() {
    if (!media) return false;
    try {
      const c = typeof media.counts === 'function' ? media.counts() : null;
      if (c) return c.stills > 0;
      return Array.isArray(media.items) ? media.items.length > 0 : true;
    } catch (e) { return false; }
  }
  function playable(kind) {
    if (!fx) return kind;
    if (kind === 'spiral' && (switches.optionValue('spiral') || 'near') === 'off') return 'subliminal';
    if (kind === 'glitch' && !poolHas()) return 'subliminal';
    return kind;
  }

  // ---- the effects cut short here, on this clock ----
  const ends = { spiral: -1, glitch: -1 };
  let flatUntil = -1;
  // round 5: the strength each big effect plays at now (kept until the next one of its kind), and the subliminal's
  // word in flight: { k, frames (the most it shows), seen (frames counted since it showed), from (shows before it) }
  const strength = { spiral: 1, glitch: 1 };
  let subPlan = null;
  const shape = { strength: 1, length: 1 };
  function play(kind, word, power, cap = 1) {
    powerShape(power, shape);
    // round 9: a theater bubble's effect is held under the theater's cap (cap: the most strength, 0..1)
    const len = shape.length, k = Math.min(shape.strength, Number.isFinite(cap) ? Math.max(0, cap) : 1);
    st.last = { kind, strength: Math.round(k * 1000) / 1000, length: Math.round(len * 1000) / 1000 };
    if (!fx) return;
    try {
      if (kind === 'subliminal') {
        const from = subShown();
        if (word && fx.sub && typeof fx.sub.showWord === 'function') { if (!fx.sub.showWord(word)) st.refused++; st.words++; }
        else fx.fire(DOME_KIND.subliminal);
        subPlan = { k, len, seen: 0, from, frames: 0 };
      } else {
        const got = fx.fire(DOME_KIND[kind]);
        if (got && got !== DOME_KIND[kind]) st.refused++;   // the comfort guard turned a wash into a word
        if (got === 'subword') subPlan = { k, len, seen: 0, from: subShown(), frames: 0 };   // armed now, shown on the next tick
        if (kind === 'spiral') { ends.spiral = clockMs + PAYLOAD.spiralS * len * 1000; strength.spiral = k; }
        if (kind === 'glitch') { ends.glitch = clockMs + PAYLOAD.washS * len * 1000; strength.glitch = k; }
      }
    } catch (e) { st.failed = String(e && e.message || e); }
    flatUntil = Math.max(flatUntil, clockMs + (PAYLOAD.flatHoldS[kind] || 2) * Math.max(0.5, len) * 1000);
  }
  function subShown() {
    try { const s = fx && fx.sub && typeof fx.sub.stats === 'function' ? fx.sub.stats() : null; return s ? s.shown | 0 : 0; } catch (e) { return 0; }
  }
  /**
   * After the dome's tick: what it drew this frame, scaled to the strength of the bubble that set it off. The spiral's
   * three layers and the glitch's picture shell are written fresh by every tick, so this never compounds.
   */
  function scaleDrawn() {
    const near = fx.near;
    const ks = strength.spiral;
    if (ks < 0.999 && near && near.material) {
      near.material.opacity *= ks;
      if (near.material.uniforms && near.material.uniforms.uOpacity) near.material.uniforms.uOpacity.value *= ks;
      const inner = near.inner && near.inner.material;
      if (inner) { inner.opacity *= ks; if (inner.uniforms && inner.uniforms.uOpacity) inner.uniforms.uOpacity.value *= ks; }
      const mm = near.motes && near.motes.material;
      if (mm && mm.uniforms && mm.uniforms.uAlpha) mm.uniforms.uAlpha.value *= ks;
    }
    const W = fx.presenter && fx.presenter.world;
    if (W) {
      const disc = W.discs && W.discs.spiral;
      if (ks < 0.999 && disc && disc.mesh && disc.mesh.visible && disc.mesh.material) disc.mesh.material.opacity *= ks;
      const sh = W.shells && W.shells.braindrain;
      const kg = strength.glitch;
      if (kg < 0.999 && sh && sh.uniforms && sh.uniforms.uOpacity && typeof sh.setOpacity === 'function' && sh.uniforms.uOpacity.value > 0) {
        sh.setOpacity(sh.uniforms.uOpacity.value * kg);
      }
    }
    // the subliminal: its word at the bubble's strength, and shown for its length's share of the dome's frames
    if (subPlan && fx.sub && fx.sub.material) {
      const s = typeof fx.sub.stats === 'function' ? fx.sub.stats() : null;
      const started = s && (s.shown | 0) > subPlan.from;
      if (!started) { if (++subPlan.frames > 30) subPlan = null; return; }
      subPlan.seen++;
      const mode = s.mode;
      const m = fx.sub.material;
      if (mode !== 'gentle') {
        const most = Math.max(1, parseInt(mode, 10) || 9);
        const keep = Math.max(1, Math.min(most, Math.round(most * subPlan.len)));
        if (subPlan.seen > keep && m.opacity > 0) { m.opacity = 0; if (fx.sub.mesh) fx.sub.mesh.visible = false; st.subCut++; }
        else m.opacity *= subPlan.k;
      } else m.opacity *= subPlan.k;
      if (!s.armed) subPlan = null;
    }
  }

  let wait = null;   // { id, kind, point, word, at }: the one effect waiting for the gap to end
  function start(e, t) {
    const kind = playable(e.kind);
    lastT = t;
    st.dealt++; st.played[e.kind] = (st.played[e.kind] || 0) + 1;
    if (kind !== e.kind) st.swapped++;
    play(kind, e.word, e.power, e.cap);
    if (cut) cut.emit('payload', { id: e.id, kind: e.kind, point: e.point, t, power: e.power });
  }
  /** A bubble of kind subliminal, spiral or glitch was shot: its effect plays now, or when the gap is over. cap
   *  (round 9, theater): the most strength it may play at. */
  function fire({ id = '', kind = 'subliminal', point = null, word = null, t = cut ? cut.time() : 0, power = 1, cap = 1 } = {}) {
    if (!KINDS.includes(kind)) { st.skipped++; return null; }
    const pw = Number.isFinite(Number(power)) ? Math.max(0, Math.min(1, Number(power))) : 1;
    const e = { id, kind, point: point ? { x: point.x, y: point.y, z: point.z } : null, word, at: t, power: pw, cap: Number.isFinite(Number(cap)) ? Number(cap) : 1 };
    const s = spacing(t, lastT, wait ? wait.at : null);
    if (s.play === 'merge') { st.merged++; return 'merge'; }
    if (s.play === 'later') { e.at = s.at; wait = e; st.waited++; return 'later'; }
    start(e, t);
    return 'now';
  }
  /** The game clock moved: a waiting effect whose time has come plays (a seek back drops it). */
  function due(t) {
    if (!wait) return;
    if (t < lastT - 0.25) { wait = null; return; }
    if (t >= wait.at) { const e = wait; wait = null; start(e, t); }
  }

  // ---- round 9 (lane STAGE): the performance's own calls, outside the bubbles' gap ----
  const band = { on: false, k: 0, fired: 0, ended: 0, joined: 0 };
  /** A subliminal text of the performance: the author's words now, on the dome's own word, at strength k. */
  function say(text, k = 1) {
    st.stage = (st.stage || 0) + 1;
    if (!fx || !fx.sub || typeof fx.sub.showWord !== 'function') return false;
    try {
      const from = subShown();
      const ok = fx.sub.showWord(String(text || ''));
      if (!ok) { st.refused++; return false; }
      st.words++;
      subPlan = { k: Math.max(0.35, Math.min(1, Number(k) || 1)), len: 1, seen: 0, from, frames: 0 };
      flatUntil = Math.max(flatUntil, clockMs + PAYLOAD.flatHoldS.subliminal * 1000);
      return true;
    } catch (e) { st.failed = String(e && e.message || e); return false; }
  }
  /**
   * A spiral band of the performance: the Descent's near spiral at the theater's cap, rising over ramp seconds (never
   * quicker than the dome's own 1.1 s), held until bandOff, its strength k (0..1) eased in every frame. Returns false
   * when the spiral cannot show (the option 'spiral' is off, or no effects).
   */
  function bandOn({ k = 1, ramp = 0, cap = 0.45 } = {}) {
    const mode = switches.optionValue('spiral') || optDefaults.spiral || 'near';
    if (mode === 'off' || !fx || !fx.near || typeof fx.near.fire !== 'function') return false;
    try {
      ends.spiral = -1;
      fx.near.fire(Math.floor(rand() * 8), { durMs: 36e5, rampMs: Math.max(1100, (Number(ramp) || 0) * 1000), opacity: cap,
        look: mode === 'kit' ? 'near' : mode, hold: switches.optionValue('spiralhold') || optDefaults.spiralhold,
        depth: switches.optionValue('spiraldepth') || optDefaults.spiraldepth });
      band.on = true; band.k = Math.max(0, Math.min(1, Number(k) || 0)); band.fired++;
      strength.spiral = band.k;
      flatUntil = Infinity;
      return true;
    } catch (e) { st.failed = String(e && e.message || e); return false; }
  }
  /** A band joined by the next: the spiral keeps turning and eases to the new strength. */
  function bandTo(k) { if (!band.on) return; band.k = Math.max(0, Math.min(1, Number(k) || 0)); band.joined++; }
  /** The band is over (its last 'cueend', a seek, a new mode): the spiral fades out the dome's own way. */
  function bandOff() {
    if (!band.on) return;
    band.on = false; band.ended++;
    flatUntil = clockMs + 1500;
    try { if (fx && fx.near && fx.near.live && fx.near.live()) fx.near.end(); } catch (e) { /* ignore */ }
  }
  // ---- round 11 (lane BIRTH): the heads up picture of the performance ('glitch' cue) ----
  /**
   * The glitch bubble's own effect held for a show entry's span: the dome fires its glitch as for a shot bubble (a
   * Scrolller picture laid whole over the view, the colour split, the short shudder at its start), and from the frame
   * its hold is up this file keeps it up (its deadline lifted) until washOff. Every frame its opacity is held under
   * cap * k, rising over ramp seconds (never quicker than the dome's own 0.8 s), so the video still shows through.
   * The "via Scrolller" mark is touched while it shows (the dome's own lend covers only its usual length). Returns
   * false when it cannot show (no effects, no picture in the pool, or the comfort guard turned it into a word).
   */
  const wash = { on: false, k: 0, kNow: 0, cap: 0.45, t0: 0, rampMs: 800, held: false, touchedAt: -1e9, fired: 0, ended: 0, joined: 0, refused: 0 };
  let creditTouch = null;   // dtrh/shared/sourceCredit.js touch, loaded with the effects (a DOM page only)
  if (typeof document !== 'undefined') import('../../../dtrh/shared/sourceCredit.js').then((m) => { creditTouch = (ms) => m.sourceCredit.touch(ms); }).catch(() => {});
  function washOn({ k = 1, ramp = 0, cap = 0.45 } = {}) {
    if (!fx || typeof fx.fire !== 'function' || !poolHas()) { wash.refused++; return false; }
    try {
      ends.glitch = -1; strength.glitch = 1;
      const got = fx.fire(DOME_KIND.glitch);
      if (got !== DOME_KIND.glitch) { st.refused++; wash.refused++; return false; }
      wash.on = true; wash.held = false; wash.k = Math.max(0, Math.min(1, Number(k) || 0)); wash.kNow = wash.k;
      wash.cap = Math.max(0, Math.min(1, Number(cap) || 0)); wash.t0 = clockMs; wash.rampMs = Math.max(800, (Number(ramp) || 0) * 1000);
      wash.touchedAt = -1e9; wash.fired++;
      flatUntil = Infinity;
      return true;
    } catch (e) { st.failed = String(e && e.message || e); return false; }
  }
  /** A glitch span joined by the next: the picture stays and eases to the new strength. */
  function washTo(k) { if (!wash.on) return; wash.k = Math.max(0, Math.min(1, Number(k) || 0)); wash.joined++; }
  /** The span is over (its last 'cueend', a seek, a new mode): the picture fades out the dome's own way. */
  function washOff() {
    if (!wash.on) return;
    wash.on = false; wash.held = false; wash.ended++;
    flatUntil = clockMs + 1500;
    try { if (fx && fx.source) { fx.source.send('holdEnd', { kind: 'braindrain' }); fx.source.send('glitchEnd', {}); } } catch (e) { /* ignore */ }
  }
  /**
   * Pass 15 (JUICE): the run is over, so nothing of a shot bubble's effect may still show over the results card (the
   * subliminal word is a transparent layer that ignores depth, and the card is opaque, so the word drew on top of it).
   * The effect waiting for its gap is dropped, the band and the held picture end, and whatever is still in flight is
   * drawn at nothing from this frame (a strength of 0 here, the word cut through subPlan) until the next effect sets
   * its own; the flat page's rig is let go at once.
   */
  function hush() {
    wait = null;
    bandOff(); washOff();
    strength.spiral = 0; strength.glitch = 0;
    if (ends.spiral >= 0) ends.spiral = clockMs;
    if (ends.glitch >= 0) ends.glitch = clockMs;
    subPlan = { k: 0, len: 0, seen: 1e9, from: -1, frames: 0 };
    flatUntil = clockMs;
    try { if (fx && fx.sub && fx.sub.mesh) { if (fx.sub.material) fx.sub.material.opacity = 0; fx.sub.mesh.visible = false; } } catch (e) { /* ignore */ }
    st.hushed = (st.hushed || 0) + 1;
  }
  /** After the dome's tick: keep the held picture up and under its cap (the ramp and the strength), touch the mark. */
  function washFrame(step) {
    if (!wash.on || !fx) return;
    wash.kNow += (wash.k - wash.kNow) * Math.min(1, step / 0.8);
    const h = fx.presenter && fx.presenter.state && fx.presenter.state.holds ? fx.presenter.state.holds.braindrain : null;
    if (h && h.ch && h.ch.to > 0 && h.deadline !== Infinity) { h.deadline = Infinity; wash.held = true; }   // up until washOff
    const W = fx.presenter && fx.presenter.world;
    const sh = W && W.shells && W.shells.braindrain;
    const lim = wash.cap * wash.kNow * Math.min(1, (clockMs - wash.t0) / wash.rampMs);
    if (sh && sh.uniforms && sh.uniforms.uOpacity && typeof sh.setOpacity === 'function' && sh.uniforms.uOpacity.value > lim) sh.setOpacity(lim);
    if (wash.held && creditTouch && clockMs - wash.touchedAt > 2000) { wash.touchedAt = clockMs; try { creditTouch(4000); } catch (e) { /* the mark is best effort */ } }
  }

  /**
   * Whether an effect covers the view now (a spiral, or the glitch's picture, drawn at COVER_OPACITY or more, as this
   * file left it last frame): a gaze dwell does not count then. A soft one (a bubble gone off softly) does not cover.
   */
  const COVER_OPACITY = 0.15;
  function covering() {
    if (!fx) return false;
    try {
      const near = fx.near;
      if (near && near.live && near.live() && near.material) {
        const u = near.material.uniforms && near.material.uniforms.uOpacity;
        const op = u ? u.value : near.material.opacity;
        if (op >= COVER_OPACITY) return true;
      }
      const W = fx.presenter && fx.presenter.world;
      const sh = W && W.shells && W.shells.braindrain;
      return !!(sh && sh.uniforms && sh.uniforms.uOpacity && sh.uniforms.uOpacity.value >= COVER_OPACITY);
    } catch (e) { return false; }
  }

  // ---- the flat page: show the rig while an effect is up, its head where the flat camera is ----
  let shown = false;
  const _m = THREE ? new THREE.Matrix4() : null, _s = THREE ? new THREE.Vector3() : null;
  function flat(presenting) {
    if (!fx || !xr || !xr.rig) return;
    if (presenting) { shown = false; return; }
    const want = clockMs < flatUntil;
    if (want && camera && _m) {
      camera.updateMatrixWorld(true);
      xr.rig.updateMatrixWorld(true);
      _m.copy(xr.rig.matrixWorld).invert().multiply(camera.matrixWorld);
      _m.decompose(xr.head.position, xr.head.quaternion, _s);
      xr.head.updateMatrixWorld(true);
      if (!xr.rig.visible) { xr.rig.visible = true; shown = true; st.flatShown++; }
    } else if (shown) {
      xr.rig.visible = false; shown = false;
      xr.head.position.set(0, 0, 0); xr.head.quaternion.identity(); xr.head.updateMatrixWorld(true);
    }
  }
  if (xr && typeof xr.on === 'function') offs.push(xr.on('end', () => { shown = false; }));

  function frame(dt, presenting) {
    const step = Math.max(0, Math.min(0.1, Number(dt) || 0));
    clockMs += step * 1000;
    if (cut) due(cut.time());
    if (!fx) return;
    // round 9: a band's strength eases toward the cue's own (a joined band changes it), never a jump
    if (band.on) strength.spiral += (band.k - strength.spiral) * Math.min(1, step / 0.8);
    flat(!!presenting);
    try {
      if (ends.spiral >= 0 && clockMs >= ends.spiral) {
        ends.spiral = -1;
        if (fx.near && fx.near.live && fx.near.live()) fx.near.end();
        else if (fx.source) fx.source.send('holdEnd', { kind: 'spiral' });
      }
      if (ends.glitch >= 0 && clockMs >= ends.glitch) {
        ends.glitch = -1;
        if (fx.source) { fx.source.send('holdEnd', { kind: 'braindrain' }); fx.source.send('glitchEnd', {}); }
      }
      tickIn.motion = motionK(); fx.tick(step, tickIn);   // pass 31: one options object for the mount, none a frame
      scaleDrawn();
      washFrame(step);   // round 11: the held heads up picture, under its cap
    } catch (e) { if (!st.failed) st.failed = String(e && e.message || e); }
  }

  /** What shows now, for a probe: the gif wash's and the pink shell's opacity, the spiral, the subliminal, the batch. */
  function showing() {
    if (!fx) return null;
    try {
      const W = fx.presenter && fx.presenter.world;
      const op = (k) => (W && W.shells[k] ? Math.round(W.shells[k].uniforms.uOpacity.value * 100) / 100 : null);
      return { glitch: op('braindrain'), spiral: !!(fx.near && fx.near.live && fx.near.live()), word: !!(fx.sub && fx.sub.busy && fx.sub.busy()),
        pictures: fx.batch && fx.batch.mesh ? !!fx.batch.mesh.visible : null, rig: !!(xr && xr.rig && xr.rig.visible) };
    } catch (e) { return null; }
  }

  return {
    fire, frame, ready, say, bandOn, bandTo, bandOff, washOn, washTo, washOff, covering, hush,
    get effects() { return fx; },
    stats: () => ({ ...st, played: { ...st.played }, last: st.last ? { ...st.last } : null, strength: { ...strength }, waiting: wait ? wait.kind : null, effects: !!fx, now: showing(),
      band: { ...band }, wash: { on: wash.on, held: wash.held, k: Math.round(wash.kNow * 1000) / 1000, cap: wash.cap, fired: wash.fired, ended: wash.ended, joined: wash.joined, refused: wash.refused },
      fx: fx && fx.stats ? (() => { try { const s = fx.stats(); return { fired: s.fired, refused: s.refused, words: s.words }; } catch (e) { return null; } })() : null }),
    dispose() {
      disposed = true;
      for (const o of offs) { try { o(); } catch (e) { /* ignore */ } }
      if (shown && xr && xr.rig) { xr.rig.visible = false; shown = false; }
      if (fx) { try { fx.unmount(); } catch (e) { /* ignore */ } fx = null; }
    },
  };
}
