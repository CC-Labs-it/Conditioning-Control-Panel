/* ============================================================================
 * dome/house/hum.js - a very quiet low hum under every house screen, so the
 * player can tell the sound works (lane RAYHUM, pass 16, 2026-12-10).
 *
 * The owner, after pass 15: "to check if audio works, we should put a super
 * low hum tone in the background, removing it ducking it when other audios
 * like the video start". Made live with Web Audio, nothing recorded and no
 * noise: a low sine (HUM_PITCH) with a softer sine an octave above it (the
 * Quest's own speakers give little below about 100 Hz, so the octave is what
 * carries there), under one slow swell, at HUM_LEVEL. Nobody can hear: the
 * level and the pitch are the owner's to judge, the numbers below only prove
 * what the gain does over time.
 *
 * When it sounds (envelope u, 0 silent .. 1 full, the gain is HUM_LEVEL times
 * smoothstep(u)):
 *   on        the session presents, the room is not held (house.paused: a
 *             card, the options, the niche list), no Quest window sits over
 *             the dome (dome 'away') and the dome is not surfacing
 *   others    another sound plays in the house (hush.others: an element that
 *             plays aloud, a video, Drift's lo-fi and clips, or any other
 *             context louder than HUM.otherRms, a card's or a menu's sounds);
 *             the hum's own context is left out of that reading
 *   down      while off or others: u falls to 0 over HUM.duckS
 *   back      once on and everything else has been quiet for HUM.quietS, u
 *             rises to 1 over HUM.backS (from the doors on, the same way)
 *   cut       stop() (the CCP app's stop or panic) and the page leaving VR:
 *             u is 0 at once (a HUM.cutS ramp, no click); the context is
 *             suspended after leaving VR and resumed on the next start
 *   away      a Quest window or passthrough over the dome (preview bug 44):
 *             cut the same way, the context suspended until the session is
 *             visible again, then resumed and the envelope brings it back
 * The hum's context connects to its destination through the hush (hush.js
 * patches that door), so the pause's own duck holds it as well.
 *
 * createHumEnvelope() is pure (node tests step it); createHum({ hush, xr,
 * house, dome, AudioContextCtor }) -> { resume(), frame(dt), stop(), stats(),
 * dispose() } makes its context on the first resume() (a user gesture or the
 * session's start), and the gain stays 0 until a session presents. The fades
 * run on real time (now()), whatever the frame rate.
 * ==========================================================================*/

export const HUM_LEVEL = 0.025;   // the hum's gain at its loudest, linear (about -32 dBFS)
export const HUM_PITCH = 110;     // Hz, the low sine (A2); the second sine sits an octave above

export const HUM = Object.freeze({
  octave: 0.3,        // the octave sine's share of the hum (the low sine has the rest)
  swellS: 12,         // one slow swell every 12 s
  swellDepth: 0.2,    // the swell dips the level by up to a fifth and back
  duckS: 1,           // to silence when another sound plays, or the room is held
  backS: 3,           // back to full once everything else is quiet
  quietS: 1.5,        // everything else quiet this long before it comes back
  cutS: 0.06,         // the stop and leaving VR: gone at once, without a click
  otherRms: 0.004,    // another context counts as sounding from this level (RMS, about -48 dBFS)
});

const clamp01 = (v) => (v < 0 ? 0 : v > 1 ? 1 : v);
export const shape = (u) => { const x = clamp01(u); return x * x * (3 - 2 * x); };

/** The hum's envelope, stepped once a frame: step(dt, { on, others }) -> u; cut() -> silent at once. */
export function createHumEnvelope(h = HUM) {
  let u = 0;
  let quiet = h.quietS;   // seconds everything else has been quiet; the first start needs no wait
  return {
    step(dt, { on = false, others = false } = {}) {
      dt = Math.max(0, Number(dt) || 0);
      if (others || !on) quiet = 0; else quiet += dt;
      if (!on || others) u = Math.max(0, u - dt / h.duckS);
      else if (quiet >= h.quietS) u = Math.min(1, u + dt / h.backS);
      return u;
    },
    cut() { u = 0; quiet = 0; },
    get u() { return u; },
    get gain() { return shape(u); },
    get quiet() { return quiet; },
  };
}

export function createHum({ hush = null, xr = null, house = null, dome = null, level = HUM_LEVEL, pitch = HUM_PITCH, h = HUM,
  AudioContextCtor = (typeof window !== 'undefined' ? (window.AudioContext || window.webkitAudioContext) : null),
  setTimer = (fn, ms) => setTimeout(fn, ms), now = () => (typeof performance !== 'undefined' ? performance.now() : Date.now()) } = {}) {
  const env = createHumEnvelope(h);
  let ctx = null, out = null, meter = null, buf = null, away = false, others = { playing: 0, rms: 0 }, sent = -1;
  const counts = { resumes: 0, cuts: 0, suspends: 0, ducks: 0, awaySuspends: 0, awayResumes: 0 };
  let ducking = false;
  let lastMs = null;   // the envelope runs on real time: a slow frame (or a capped dt) never stretches the fades
  const offs = [];

  function ensure() {
    if (ctx || !AudioContextCtor) return ctx;
    try {
      ctx = new AudioContextCtor({ latencyHint: 'playback' });
      const low = ctx.createOscillator(); low.type = 'sine'; low.frequency.value = pitch;
      const high = ctx.createOscillator(); high.type = 'sine'; high.frequency.value = pitch * 2;
      const gLow = ctx.createGain(); gLow.gain.value = 1 - h.octave;
      const gHigh = ctx.createGain(); gHigh.gain.value = h.octave;
      const swell = ctx.createGain(); swell.gain.value = 1 - h.swellDepth / 2;
      const lfo = ctx.createOscillator(); lfo.type = 'sine'; lfo.frequency.value = 1 / h.swellS;
      const lfoG = ctx.createGain(); lfoG.gain.value = h.swellDepth / 2;
      out = ctx.createGain(); out.gain.value = 0;
      low.connect(gLow); high.connect(gHigh); gLow.connect(swell); gHigh.connect(swell);
      lfo.connect(lfoG); lfoG.connect(swell.gain);
      swell.connect(out);
      out.connect(ctx.destination);   // through the hush's duck gain for this context
      if (typeof ctx.createAnalyser === 'function') { meter = ctx.createAnalyser(); meter.fftSize = 2048; out.connect(meter); buf = new Float32Array(meter.fftSize); }
      for (const o of [low, high, lfo]) o.start();
    } catch (e) { ctx = null; out = null; }
    return ctx;
  }
  /** Make the context if needed and ask it to run (a user gesture, or the session's start). */
  function resume() {
    const c = ensure();
    if (c && c.state !== 'running') { counts.resumes++; try { const p = c.resume(); if (p && p.catch) p.catch(() => {}); } catch (e) { /* waits for a gesture */ } }
    return c;
  }
  function send(v, ramp) {
    if (!ctx || !out) return;
    const t = ctx.currentTime || 0;
    try {
      if (ramp) { out.gain.cancelScheduledValues(t); out.gain.setValueAtTime(out.gain.value, t); out.gain.linearRampToValueAtTime(v, t + ramp); }
      else out.gain.setTargetAtTime(v, t, 0.02);
    } catch (e) { try { out.gain.value = v; } catch (err) { /* fine */ } }
    sent = v;
  }
  /** Silent at once: the CCP app's stop (panic), and the page leaving VR. */
  function stop() {
    env.cut();
    counts.cuts++;
    send(0, h.cutS);
  }

  if (xr && typeof xr.on === 'function') {
    offs.push(xr.on('start', () => resume()));
    offs.push(xr.on('end', () => {
      stop();
      setTimer(() => { if (ctx && !(xr && xr.presenting) && ctx.state === 'running') { counts.suspends++; try { const p = ctx.suspend(); if (p && p.catch) p.catch(() => {}); } catch (e) { /* fine */ } } }, Math.round(h.cutS * 1000) + 150);
    }));
  }
  // preview bug 44 (owner's pick, 13 Dec): while a Quest window or passthrough has the session the hum is silent
  // anyway, so its context is suspended after the cut ramp (one less context running then) and woken on return;
  // the envelope brings the hum back the usual way. Nothing else is paused or suspended here.
  if (dome && typeof dome.on === 'function') offs.push(dome.on('away', (c) => {
    const was = away;
    away = !!(c && c.away);
    if (away && !was) {
      env.cut();
      send(0, h.cutS);
      setTimer(() => { if (away && ctx && ctx.state === 'running') { counts.awaySuspends++; try { const p = ctx.suspend(); if (p && p.catch) p.catch(() => {}); } catch (e) { /* fine */ } } }, Math.round(h.cutS * 1000) + 150);
    } else if (!away && was && ctx && ctx.state === 'suspended' && xr && xr.presenting) {
      counts.awayResumes++;
      try { const p = ctx.resume(); if (p && p.catch) p.catch(() => {}); } catch (e) { /* waits for the next gesture or session */ }
    }
  }));

  return {
    resume,
    stop,
    /** Once a frame: what else sounds, the envelope, the gain. */
    frame(dt) {
      const t = Number(now());
      if (lastMs != null && t >= lastMs) dt = Math.min(0.25, (t - lastMs) / 1000);
      lastMs = t;
      const on = !!(xr && xr.presenting) && !(house && house.paused) && !away && !(dome && dome.surfacing);
      others = { playing: 0, rms: 0 };
      if (hush && typeof hush.others === 'function') { try { others = hush.others({ except: ctx }); } catch (e) { others = { playing: 0, rms: 0 }; } }
      const loud = others.playing > 0 || others.rms >= h.otherRms;
      if (loud && !ducking) counts.ducks++;
      ducking = loud;
      env.step(dt, { on, others: loud });
      const v = level * env.gain;
      if (Math.abs(v - sent) > 1e-6) send(v, 0);
      return v;
    },
    stats() {
      let rms = null;
      if (meter && buf) { try { meter.getFloatTimeDomainData(buf); let s = 0; for (let i = 0; i < buf.length; i++) s += buf[i] * buf[i]; rms = +Math.sqrt(s / buf.length).toFixed(5); } catch (e) { rms = null; } }
      return { level, pitch, u: +env.u.toFixed(3), want: +(level * env.gain).toFixed(5), gain: out ? +out.gain.value.toFixed(5) : null, rms, ctx: ctx ? ctx.state : null,
        others: { playing: others.playing, rms: +others.rms.toFixed(5) }, ducking, away, ...counts };
    },
    dispose() {
      for (const off of offs) { try { off(); } catch (e) { /* fine */ } }
      if (ctx) { try { ctx.close(); } catch (e) { /* fine */ } }
      ctx = null; out = null; meter = null;
    },
  };
}
