/* ==========================================================================
 * dome/cut/play/laserSound.js - the Laser's own sounds (pass 24, director)
 * --------------------------------------------------------------------------
 * Five recorded files the owner picked by ear on 2026-12-13 (generated ahead
 * of time and shipped as files in dome/cut/sfx/, tags stripped; nothing is
 * made from a generator at run time):
 *   laser-on.mp3    once, when the beam appears
 *   laser-hum.mp3   a loop while the beam runs; a fast swing makes the hum a
 *                   little louder and higher (the beam's heat, 0..1)
 *   laser-cut.mp3   on each card the beam cuts and each bubble the beam pops
 *   laser-fizz.mp3  a quiet loop while the beam's tip touches the video, the
 *                   wall or the floor
 *   laser-off.mp3   once, when the beam goes
 * All of it plays into cut.audio.sfx (the game's own bus, so the game's mute
 * and levels hold). The two loops are kept alive by frame(): every call
 * books a fade to silence a moment ahead and the next call cancels that fade,
 * so a page that stops calling (a pause card, the Y menu, a lost session)
 * goes quiet by itself. Nobody who wrote this could hear it: the levels in
 * LASER_SOUND are first guesses for the owner's ear.
 * ==========================================================================*/

const here = (name) => new URL('../sfx/' + name, import.meta.url).href;
export const LASER_FILES = Object.freeze({
  on: here('laser-on.mp3'), hum: here('laser-hum.mp3'), cut: here('laser-cut.mp3'), fizz: here('laser-fizz.mp3'), off: here('laser-off.mp3'),
});
export const LASER_SOUND = Object.freeze({
  onGain: 0.5, offGain: 0.45,
  humGain: 0.2, humHot: 0.36,       // the hum's level at rest and in a full swing
  humRate: 0.96, humRateHot: 1.1,   // the hum's pitch at rest and in a full swing
  fizzGain: 0.6,                    // the file is quiet (about -35 dB mean)
  cutGain: 0.45, cutRates: Object.freeze([1, 1.08, 0.94]), cutGapS: 0.07,   // cuts closer than this share one sound
  easeS: 0.07,                      // how fast a loop's level follows
  keepS: 0.3,                       // a loop fades by itself this long after the last frame() call
});

const clamp01 = (v) => (v > 0 ? (v < 1 ? v : 1) : 0);

/** The hum for a heat (0 still, 1 a full swing): { gain, rate }. Pure. */
export function humLook(heat, out = { gain: 0, rate: 1 }) {
  const h = clamp01(Number(heat) || 0);
  out.gain = LASER_SOUND.humGain + (LASER_SOUND.humHot - LASER_SOUND.humGain) * h;
  out.rate = LASER_SOUND.humRate + (LASER_SOUND.humRateHot - LASER_SOUND.humRate) * h;
  return out;
}

export function createLaserSound({ cut, fetchFn = (typeof fetch === 'function' ? fetch.bind(globalThis) : null) }) {
  const names = Object.keys(LASER_FILES);
  const buf = { on: null, hum: null, cut: null, fizz: null, off: null };
  const st = { loaded: 0, failed: 0, ons: 0, offs: 0, cuts: 0, humOn: false, fizzOn: false };
  let bus = null, decoding = false, raw = null, was = false, lastCut = -1, nCut = 0;
  let hum = null, fizz = null;   // { src, g } while a loop exists
  const _hl = { gain: 0, rate: 1 };
  const get = (u) => fetchFn(u).then((r) => (r.ok ? r.arrayBuffer() : Promise.reject(new Error(String(r.status))))).catch(() => { st.failed++; return null; });
  if (fetchFn) raw = Promise.all(names.map((n) => get(LASER_FILES[n])));

  function ensure() {
    if (!cut.audio || !cut.audio.ready) return null;
    const c = cut.audio.ctx;
    if (!c || !cut.audio.sfx) return null;
    if (!bus) { bus = c.createGain(); bus.gain.value = 1; bus.connect(cut.audio.sfx); }
    if (!decoding && raw) {
      decoding = true;
      const dec = (b) => (b ? new Promise((res, rej) => c.decodeAudioData(b.slice(0), res, rej)).catch(() => { st.failed++; return null; }) : null);
      raw.then((list) => Promise.all(list.map(dec))).then((list) => { list.forEach((b, i) => { if (b) { buf[names[i]] = b; st.loaded++; } }); });
    }
    return c;
  }

  function once(c, b, gain, rate, pan) {
    if (!b) return false;
    const src = c.createBufferSource(); src.buffer = b; src.playbackRate.value = rate;
    const g = c.createGain(); g.gain.value = gain;
    let tail = g;
    if (pan && typeof c.createStereoPanner === 'function') { const p = c.createStereoPanner(); p.pan.value = Math.max(-0.8, Math.min(0.8, pan)); g.connect(p); tail = p; }
    src.connect(g); tail.connect(bus); src.start();
    return true;
  }
  function loopOf(c, b) {
    const src = c.createBufferSource(); src.buffer = b; src.loop = true;
    const g = c.createGain(); g.gain.value = 0;
    src.connect(g); g.connect(bus); src.start();
    return { src, g };
  }
  /** A loop's level now, with the fade to silence booked keepS ahead (the next call cancels the booking). */
  function hold(node, c, level) {
    const now = c.currentTime, p = node.g.gain;
    if (typeof p.cancelScheduledValues === 'function') p.cancelScheduledValues(now);
    p.setTargetAtTime(level, now, LASER_SOUND.easeS);
    p.setTargetAtTime(0, now + LASER_SOUND.keepS, LASER_SOUND.easeS);
  }
  function drop(node) { if (!node) return; try { node.src.stop(); } catch (e) { /* already stopped */ } try { node.g.disconnect(); } catch (e) { /* ignore */ } }

  /**
   * Once a frame. on: the beam is drawn and the level plays (false on a pause card); heat 0..1 from the swing;
   * touching: the beam's tip meets the video, the wall or the floor.
   */
  function frame(on, heat = 0, touching = false) {
    const c = ensure();
    if (!c) { was = false; return; }
    if (on && !was) { if (once(c, buf.on, LASER_SOUND.onGain, 1, 0)) st.ons++; }
    if (!on && was) { if (once(c, buf.off, LASER_SOUND.offGain, 1, 0)) st.offs++; }
    was = !!on;
    if (on) {
      if (!hum && buf.hum) hum = loopOf(c, buf.hum);
      if (!fizz && buf.fizz) fizz = loopOf(c, buf.fizz);
      if (hum) { humLook(heat, _hl); hold(hum, c, _hl.gain); hum.src.playbackRate.setTargetAtTime(_hl.rate, c.currentTime, 0.12); }
      if (fizz) hold(fizz, c, touching ? LASER_SOUND.fizzGain : 0);
      st.humOn = !!hum; st.fizzOn = !!fizz && !!touching;
    } else {
      if (hum) hold(hum, c, 0);
      if (fizz) hold(fizz, c, 0);
      st.humOn = false; st.fizzOn = false;
    }
  }

  /** The beam cut a card or popped a bubble (pan -1..1). Cuts closer together than cutGapS share one sound. */
  function cutAt(pan = 0) {
    const c = ensure();
    if (!c || !buf.cut) return false;
    if (c.currentTime - lastCut < LASER_SOUND.cutGapS) return false;
    lastCut = c.currentTime;
    const r = LASER_SOUND.cutRates[nCut++ % LASER_SOUND.cutRates.length];
    if (once(c, buf.cut, LASER_SOUND.cutGain, r, pan)) { st.cuts++; return true; }
    return false;
  }

  /**
   * Pass 31 (FX, review): the level stopped playing (its end, back to the doors). The loops go to silence and the
   * beam is forgotten WITHOUT the switch-off, so the next level's first frame does not play laser-off.mp3 for a beam
   * of the level before.
   */
  function quiet() {
    was = false;
    const c = cut.audio && cut.audio.ready ? cut.audio.ctx : null;
    if (c) { if (hum) hold(hum, c, 0); if (fizz) hold(fizz, c, 0); }
    st.humOn = false; st.fizzOn = false;
  }

  return {
    frame, cut: cutAt, quiet, warm: () => ensure(),
    stats: () => ({ ...st, ready: !!(cut.audio && cut.audio.ready) }),
    dispose() { drop(hum); drop(fizz); hum = null; fizz = null; try { if (bus) bus.disconnect(); } catch (e) { /* ignore */ } bus = null; was = false; },
  };
}
