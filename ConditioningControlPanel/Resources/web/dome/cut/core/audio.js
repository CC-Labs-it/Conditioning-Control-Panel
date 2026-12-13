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
 * ==========================================================================*/

export const LEVELS = Object.freeze({ music: 0.8, sfx: 0.9, master: 1 });

export function createAudio({ AudioContextCtor = (typeof window !== 'undefined' ? (window.AudioContext || window.webkitAudioContext) : null) } = {}) {
  let ctx = null;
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
    dispose() { if (ctx) { try { ctx.close(); } catch (e) { /* ignore */ } ctx = null; } },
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
      bus.music.connect(bus.master); bus.sfx.connect(bus.master);
      bus.master.connect(limiter); limiter.connect(ctx.destination);
    } catch (e) { ctx = null; }
    return ctx;
  }
  return bus;
}
