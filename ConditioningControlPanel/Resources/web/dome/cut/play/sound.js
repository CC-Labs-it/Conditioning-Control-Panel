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
 * Nobody has heard any of this: every level here is the owner's ear to judge.
 * ==========================================================================*/

export const POP_FILES = Object.freeze(['/__sounds/bubbles/Pop.mp3', '/__sounds/bubbles/Pop2.mp3', '/__sounds/bubbles/Pop3.mp3']);
export const SHOT_FILE = '/__dome/sfx/finger-snap.mp3';
export const SOUND = Object.freeze({
  popGain: 0.75, cutGain: 0.9, bodyGain: 0.35, cutRate: 1.26, bodyRate: 0.75, beatRate: 1.06, beatGain: 1.15,
  wordRate: 1.5, wordGain: 0.5, shotGain: 0.16, shotRate: 1.12, edgeGain: 0.55, edgeRate: 0.9,
});

export function createSound({ cut, fetchFn = (typeof fetch === 'function' ? fetch.bind(globalThis) : null) }) {
  const buffers = [];
  let shotBuf = null;
  let bus = null, decoding = false, failed = 0, played = 0, shots = 0, next = 0;
  // the files are fetched at once; they are decoded only once the bus's context runs (made by main.js on the first
  // gesture: this lane never makes the context itself)
  let raw = null, rawShot = null;
  const get = (u) => fetchFn(u).then((r) => (r.ok ? r.arrayBuffer() : Promise.reject(new Error(String(r.status))))).catch(() => { failed++; return null; });
  if (fetchFn) { raw = Promise.all(POP_FILES.map(get)); rawShot = get(SHOT_FILE); }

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

  return {
    hit, shot, warm: () => ensure(),
    stats: () => ({ loaded: buffers.length, shotLoaded: !!shotBuf, failed, played, shots, ready: !!(cut.audio && cut.audio.ready) }),
    dispose() { try { if (bus) bus.disconnect(); } catch (e) { /* ignore */ } bus = null; },
  };
}
