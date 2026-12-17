/* ============================================================================
 * dome/cut/core/audio.js - the cut game's sound bus (the director's, part of
 * the contract): one AudioContext, made on the first call that follows a user
 * gesture, with two inputs the lanes share.
 *
 *   const audio = createAudio();        // no context yet
 *   audio.resume();                     // on a click, a trigger press or the session's start
 *   audio.music                         // GainNode: the track's sound goes in here (stream lane)
 *   audio.sfx                           // GainNode: the game's own sounds (play lane)
 *   audio.master                        // GainNode before a soft limiter and the speakers
 *
 * The dome's own sound lane (lo-fi, speech, binaural) is not mounted on the
 * game page: the video is the music. Levels: music 0.8, sfx 0.9, master 1,
 * a compressor as a safety limiter so a stack of pops never clips.
 * Nobody has heard these levels: they are the owner's to judge.
 *
 * Round 12: the music passes a low pass on its way to the master, wide open
 * at rest. audio.setMuffle(k, rampS) closes it (k 0..1, 1 = down to floorHz)
 * for the Stillness: the song goes under, its tempo and pitch untouched.
 * ==========================================================================*/

export const LEVELS = Object.freeze({ music: 0.8, sfx: 0.9, master: 1 });
export const MUFFLE = Object.freeze({ openHz: 20000, floorHz: 700, rampS: 0.25 });
/** The low pass's corner for a muffle k 0..1: an even slide in octaves from open to the floor. */
export function muffleHz(k, M = MUFFLE) {
  const v = k < 0 || !(k === k) ? 0 : k > 1 ? 1 : k;
  return M.openHz * Math.pow(M.floorHz / M.openHz, v);
}

export function createAudio({ AudioContextCtor = (typeof window !== 'undefined' ? (window.AudioContext || window.webkitAudioContext) : null) } = {}) {
  let ctx = null;
  let lowpass = null, muffle = 0;
  const bus = {
    get ctx() { return ensure(); },
    music: null, sfx: null, master: null,
    get ready() { return !!ctx && ctx.state === 'running'; },
    /** Make the context if needed and ask it to run. Safe to call on every gesture. */
    resume() {
      const c = ensure();
      if (c && c.state !== 'running') { try { const p = c.resume(); if (p && p.catch) p.catch(() => {}); } catch (e) { /* stays suspended until a gesture */ } }
      return c;
    },
    /** Round 12: the song under a low pass, k 0..1 (0 clear). Safe before the context exists. */
    setMuffle(k, rampS = MUFFLE.rampS) {
      muffle = k;
      if (!ctx || !lowpass) return;
      try { lowpass.frequency.setTargetAtTime(muffleHz(k), ctx.currentTime, Math.max(0.01, rampS) / 3); } catch (e) { /* stays where it was */ }
    },
    dispose() { if (ctx) { try { ctx.close(); } catch (e) { /* ignore */ } ctx = null; lowpass = null; } },
  };
  function ensure() {
    if (ctx || !AudioContextCtor) return ctx;
    try {
      // preview bug 44 (owner's pick, 13 Dec): the larger 'playback' buffer, so a Quest window or passthrough
      // taking the headset's time never starves the sound into chops (the auto sound lag, sync/lag.js, follows it)
      ctx = new AudioContextCtor({ latencyHint: 'playback' });
      const limiter = ctx.createDynamicsCompressor();
      limiter.threshold.value = -6; limiter.knee.value = 6; limiter.ratio.value = 12; limiter.attack.value = 0.003; limiter.release.value = 0.12;
      bus.master = ctx.createGain(); bus.master.gain.value = LEVELS.master;
      bus.music = ctx.createGain(); bus.music.gain.value = LEVELS.music;
      bus.sfx = ctx.createGain(); bus.sfx.gain.value = LEVELS.sfx;
      lowpass = ctx.createBiquadFilter(); lowpass.type = 'lowpass'; lowpass.Q.value = 0.5; lowpass.frequency.value = muffleHz(muffle);
      bus.music.connect(lowpass); lowpass.connect(bus.master); bus.sfx.connect(bus.master);
      bus.master.connect(limiter); limiter.connect(ctx.destination);
    } catch (e) { ctx = null; }
    return ctx;
  }
  return bus;
}
