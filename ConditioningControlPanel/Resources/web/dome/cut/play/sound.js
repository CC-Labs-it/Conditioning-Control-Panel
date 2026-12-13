/* ============================================================================
 * dome/cut/play/sound.js - the game's own sounds, into cut.audio.sfx (round 4,
 * lane SHOOT: the shooter).
 *
 * The hits are CCP's own bubble pops (Resources/sounds/bubbles/Pop.mp3,
 * Pop2.mp3, Pop3.mp3, served by the kit at /__sounds/bubbles/), never
 * Burst.mp3 and nothing rendered from a generator. They are varied by playback
 * rate: the combo climbs the rate in musical steps (rules.js PITCH_STEPS), a
 * card sits a little higher than a bubble and is doubled by a softer, lower
 * copy of another pop for body, a word has a brighter top, and an on-beat hit
 * that came early is started ON its beat on the audio clock (rules.js
 * soundDelay). Each sound is panned toward where the hit was.
 *
 * The shot itself: Breakout's recorded finger snap (the app's
 * backroom/stations/breakout/assets/finger-snap.mp3, 0.27 s, the dome's own
 * subliminal snap, served by the kit at /__dome/sfx/), very quiet and a little
 * raised, so a trigger press has a soft tick under the hit. A shot that hits
 * nothing makes only that tick; what nobody shoots leaves in silence (zen: no
 * cue of failure, no dip in the music).
 *
 * Pass 20 (lane BUFF): the option snap (off until the owner has heard it) starts
 * a shot's tick and a hit's pop on the next quarter of a beat, on the audio
 * context's own clock (the play lane passes the wait, buff.js snapDelay, never
 * more than a quarter of a beat). Tuning them to the song's key is not done:
 * no level carries a key.
 *
 * Pass 24 (lane CUES): the ready chimes (the owner asked for "a little sfx too
 * for when ready"). CCP's own recorded chimes, served by the kit at /__sounds/:
 * chime1.mp3 when the slow-mo is ready, chime3.mp3 when the Laser is ready,
 * at SOUND.chimeGain (pass 24: about a third of a pop), a little toward that hand's
 * side, once per ready moment, into the same cut.audio.sfx bus as the pops (so
 * the game's own level, mute and the house's pause hold them too). The hud
 * lane plays them at the corner glow's moment (hud/index.js) and stops a chime
 * still sounding when a card or the Y menu comes up (hush). No generated tone.
 *
 * Pass 25 (lane CUES; the owner: "we should also make the chime even more
 * evident when they are ready"): the same two recordings, louder
 * (SOUND.chimeGain 0.6, was 0.26), and the song ducks under each chime: the
 * music bus's gain (cut.audio.music, core/audio.js) eases down by
 * SOUND.duckDb over SOUND.duckS, holds for the chime's own length, and eases
 * back over SOUND.duckS; a second chime inside a duck extends it, a card or the
 * Y menu (hush) lifts it at once. No other sound follows the chime: CCP's
 * other recordings were not heard by anyone here, so none was added.
 *
 * Nobody has heard any of this: every level here is the owner's ear to judge.
 * ==========================================================================*/

export const POP_FILES = Object.freeze(['/__sounds/bubbles/Pop.mp3', '/__sounds/bubbles/Pop2.mp3', '/__sounds/bubbles/Pop3.mp3']);
export const SHOT_FILE = '/__dome/sfx/finger-snap.mp3';
/** Pass 29 (the owner: "and an sfx" for a card or bubble that hits us): CCP's own thud (Resources/sounds/chaos/thud.mp3, 1.0 s, the Chaos game's). */
export const STRUCK_FILE = '/__sounds/chaos/thud.mp3';
export const STRUCK_SOUND = Object.freeze({ cardGain: 0.9, bubbleGain: 0.7, cardRate: 1, bubbleRate: 1.25 });
export const SOUND = Object.freeze({
  popGain: 0.75, cutGain: 0.9, bodyGain: 0.35, cutRate: 1.26, bodyRate: 0.75, beatRate: 1.06, beatGain: 1.15,
  wordRate: 1.5, wordGain: 0.5, shotGain: 0.16, shotRate: 1.12, edgeGain: 0.55, edgeRate: 0.9,
  chimeGain: 0.6, chimePan: 0.3,    // pass 25 (CUES): was 0.26 (about 0.35 of popGain); a little toward the power-up's hand
  duck: false,                      // pass 28 (the owner: "the chime for the powerups should not duck the audio"): off; the duck stays for a caller that asks
  duckDb: -5, duckS: 0.15,          // pass 25 (CUES): the song under a chime, eased down and back over duckS
});
/** Pass 25 (lane CUES): the music bus's share under a chime (duckDb as a gain). */
export const DUCK_K = Math.pow(10, SOUND.duckDb / 20);
/** Pass 24 (lane CUES): the ready chimes, CCP's own recordings (Resources/sounds/chime1.mp3 1.46 s, chime3.mp3 1.63 s). */
export const CHIME_FILES = Object.freeze({ slow: '/__sounds/chime1.mp3', laser: '/__sounds/chime3.mp3' });

/**
 * Pass 24 (lane CUES): createChimes({ cut, fetchFn }) -> { play('slow' | 'laser'), hush(), warm(), stats(), dispose() }.
 * Fetched at once, decoded once the bus's context runs, as the pops are; each chime plays once into cut.audio.sfx.
 */
export function createChimes({ cut, fetchFn = (typeof fetch === 'function' ? fetch.bind(globalThis) : null), duck: ducking = SOUND.duck }) {
  const bufs = { slow: null, laser: null };
  const live = [];
  let bus = null, decoding = false, failed = 0, played = 0, hushed = 0, refused = 0, raw = null;
  // pass 25: the duck of the song under a chime (the music bus's gain rides down and back on the audio clock)
  const D = { until: -1, base: 1, ducks: 0, lifts: 0, missing: 0 };
  const musicGain = () => { const m = cut.audio && cut.audio.music; return m && m.gain && typeof m.gain.linearRampToValueAtTime === 'function' ? m.gain : null; };
  function hold(g, now) {
    if (typeof g.cancelAndHoldAtTime === 'function') g.cancelAndHoldAtTime(now);
    else { const v = g.value; g.cancelScheduledValues(now); g.setValueAtTime(v, now); }
  }
  function duck(c, lenS) {
    const g = musicGain();
    if (!g) { D.missing++; return false; }
    const now = c.currentTime;
    if (!(now < D.until)) D.base = g.value;   // a fresh duck: the level the song sits at now
    const low = D.base * DUCK_K;
    const end = Math.max(D.until - SOUND.duckS, now + SOUND.duckS + Math.max(0, lenS));
    hold(g, now);
    g.linearRampToValueAtTime(low, now + SOUND.duckS);
    g.setValueAtTime(low, end);
    g.linearRampToValueAtTime(D.base, end + SOUND.duckS);
    D.until = end + SOUND.duckS;
    D.ducks++;
    return true;
  }
  function lift(c) {
    const g = musicGain();
    if (!g || !c || !(c.currentTime < D.until)) return;
    const now = c.currentTime;
    hold(g, now);
    g.linearRampToValueAtTime(D.base, now + SOUND.duckS);
    D.until = now + SOUND.duckS;
    D.lifts++;
  }
  const get = (u) => fetchFn(u).then((r) => (r.ok ? r.arrayBuffer() : Promise.reject(new Error(String(r.status))))).catch(() => { failed++; return null; });
  if (fetchFn) raw = Promise.all([get(CHIME_FILES.slow), get(CHIME_FILES.laser)]);
  function ensure() {
    if (!cut.audio || !cut.audio.ready) return null;
    const c = cut.audio.ctx;
    if (!c || !cut.audio.sfx) return null;
    if (!bus) { bus = c.createGain(); bus.gain.value = 1; bus.connect(cut.audio.sfx); }
    if (!decoding && raw) {
      decoding = true;
      const dec = (b) => (b ? new Promise((res, rej) => c.decodeAudioData(b.slice(0), res, rej)).catch(() => { failed++; return null; }) : null);
      raw.then((list) => Promise.all(list.map(dec))).then(([s, l]) => { bufs.slow = s; bufs.laser = l; });
    }
    return c;
  }
  return {
    /** One chime now: 'slow' (the slow-mo is ready) or 'laser'. False when the bus or the file is not there yet. */
    play(which) {
      const c = ensure();
      const k = which === 'laser' ? 'laser' : 'slow';
      if (!c || !bufs[k]) { refused++; return false; }
      const src = c.createBufferSource();
      src.buffer = bufs[k];
      const g = c.createGain();
      g.gain.value = SOUND.chimeGain;
      let tail = g;
      if (typeof c.createStereoPanner === 'function') { const p = c.createStereoPanner(); p.pan.value = k === 'slow' ? -SOUND.chimePan : SOUND.chimePan; g.connect(p); tail = p; }
      src.connect(g); tail.connect(bus);
      src.start(c.currentTime);
      const item = { src, g };
      live.push(item);
      src.onended = () => { const i = live.indexOf(item); if (i >= 0) live.splice(i, 1); };
      played++;
      if (ducking) { try { duck(c, Number(bufs[k].duration) || 1.5); } catch (e) { /* the song stays where it was */ } }
      return true;
    },
    /** A card or the Y menu came up: any chime still sounding stops (it never plays on under a card), the song comes back up. */
    hush() {
      const c = cut.audio && cut.audio.ctx;
      for (const it of live.splice(0)) {
        try { if (c) it.g.gain.setValueAtTime(0, c.currentTime); it.src.stop(); hushed++; } catch (e) { /* ignore */ }
      }
      try { lift(c); } catch (e) { /* ignore */ }
    },
    warm: () => ensure(),
    stats: () => ({ loaded: (bufs.slow ? 1 : 0) + (bufs.laser ? 1 : 0), failed, played, hushed, refused, sounding: live.length,
      gain: SOUND.chimeGain, duck: { db: SOUND.duckDb, easeS: SOUND.duckS, ducks: D.ducks, lifts: D.lifts, missing: D.missing,
        lens: { slow: bufs.slow ? +Number(bufs.slow.duration || 0).toFixed(2) : null, laser: bufs.laser ? +Number(bufs.laser.duration || 0).toFixed(2) : null } } }),
    dispose() {
      try { lift(cut.audio && cut.audio.ctx); } catch (e) { /* ignore */ }
      try { if (bus) bus.disconnect(); } catch (e) { /* ignore */ } bus = null; live.length = 0;
    },
  };
}

export function createSound({ cut, fetchFn = (typeof fetch === 'function' ? fetch.bind(globalThis) : null) }) {
  const buffers = [];
  let shotBuf = null, struckBuf = null, rawStruck = null, thuds = 0;
  let bus = null, decoding = false, failed = 0, played = 0, shots = 0, next = 0;
  // the files are fetched at once; they are decoded only once the bus's context runs (made by main.js on the first
  // gesture: this lane never makes the context itself)
  let raw = null, rawShot = null;
  const get = (u) => fetchFn(u).then((r) => (r.ok ? r.arrayBuffer() : Promise.reject(new Error(String(r.status))))).catch(() => { failed++; return null; });
  if (fetchFn) { raw = Promise.all(POP_FILES.map(get)); rawShot = get(SHOT_FILE); rawStruck = get(STRUCK_FILE); }

  function ensure() {
    if (!cut.audio || !cut.audio.ready) return null;
    const c = cut.audio.ctx;
    if (!c || !cut.audio.sfx) return null;
    if (!bus) { bus = c.createGain(); bus.gain.value = 1; bus.connect(cut.audio.sfx); }
    if (!decoding && !buffers.length && raw) {
      decoding = true;
      const dec = (b) => (b ? new Promise((res, rej) => c.decodeAudioData(b.slice(0), res, rej)).catch(() => { failed++; return null; }) : null);
      raw.then((list) => Promise.all(list.map(dec))).then((list) => { for (const b of list) if (b) buffers.push(b); });
      rawShot.then(dec).then((b) => { if (b) shotBuf = b; });
      rawStruck.then(dec).then((b) => { if (b) struckBuf = b; });
    }
    return c;
  }

  function one(c, buf, rate, gain, when, pan) {
    const src = c.createBufferSource();
    src.buffer = buf;
    src.playbackRate.value = rate;
    const g = c.createGain();
    g.gain.value = gain;
    let tail = g;
    if (typeof c.createStereoPanner === 'function') { const p = c.createStereoPanner(); p.pan.value = Math.max(-0.8, Math.min(0.8, pan)); g.connect(p); tail = p; }
    src.connect(g);
    tail.connect(bus);
    src.start(when);
    played++;
  }

  /**
   * A hit's sound. kind 'pop' (a bubble shot) | 'cut' (a card shot) | 'word', rate from the combo, delay in seconds
   * (an early on-beat hit is held to its beat), pan -1..1, gain a share of the usual level (round 5: a bubble that
   * pops itself at the edge plays the same pop, quieter and a little lower, SOUND.edgeGain and edgeRate).
   */
  function hit(kind, { rate = 1, delay = 0, onBeat = false, pan = 0, gain = 1 } = {}) {
    const c = ensure();
    if (!c || !buffers.length) return false;
    const when = c.currentTime + Math.max(0, Math.min(0.25, delay));
    const b = buffers[next++ % buffers.length];
    const lift = onBeat ? SOUND.beatRate : 1, louder = (onBeat ? SOUND.beatGain : 1) * Math.max(0, Math.min(1, Number(gain) || 0));
    if (kind === 'cut' || kind === 'word') {
      one(c, b, rate * SOUND.cutRate * lift, SOUND.cutGain * louder, when, pan);
      one(c, buffers[next % buffers.length], rate * SOUND.bodyRate, SOUND.bodyGain * louder, when, pan);
      if (kind === 'word') one(c, buffers[(next + 1) % buffers.length], rate * SOUND.wordRate * lift, SOUND.wordGain * louder, when, pan);
    } else {
      one(c, b, rate * lift, SOUND.popGain * louder, when, pan);
    }
    return true;
  }

  /** The trigger's own soft tick, at once (pass 20: or `delay` s later, the option snap), panned toward the hand that fired. */
  function shot(pan = 0, delay = 0) {
    const c = ensure();
    if (!c || !shotBuf) return false;
    one(c, shotBuf, SOUND.shotRate, SOUND.shotGain, c.currentTime + Math.max(0, Math.min(0.25, Number(delay) || 0)), pan);
    shots++;
    return true;
  }

  /** Pass 29: the thud of a target that reached the player unshot (by 'card' | 'bubble': a bubble's is lighter and higher), panned to its side. */
  function struck(by, pan = 0) {
    const c = ensure();
    if (!c || !struckBuf) return false;
    const card = by === 'card';
    one(c, struckBuf, card ? STRUCK_SOUND.cardRate : STRUCK_SOUND.bubbleRate, card ? STRUCK_SOUND.cardGain : STRUCK_SOUND.bubbleGain, c.currentTime, Number(pan) || 0);
    thuds++;
    return true;
  }

  return {
    hit, shot, struck, warm: () => ensure(),
    stats: () => ({ loaded: buffers.length, shotLoaded: !!shotBuf, struckLoaded: !!struckBuf, thuds, failed, played, shots, ready: !!(cut.audio && cut.audio.ready) }),
    dispose() { try { if (bus) bus.disconnect(); } catch (e) { /* ignore */ } bus = null; },
  };
}
