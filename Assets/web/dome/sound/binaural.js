/* ============================================================================
 * dome/sound/binaural.js - the binaural bed (lane C point 4, family
 * `binaural`), the one generated tone of the dome (the owner asked for it by
 * name; every other sound is a recorded file).
 *
 * The graph is the Graded Intake bed of intake/render/audio.js (ensureGraph),
 * rebuilt here because that module's imports (intake/core, intake/ui) are not
 * in this page: two sine oscillators, the left on the carrier and the right a
 * beat above it, each at half gain into its own channel of a two-channel
 * merger, a 900 Hz lowpass (Q 0.6), the bed gain, then the mixer's binaural
 * bus. Its numbers are the intake's: the 174 Hz rest carrier (CARRIER_HZ.rest),
 * the 0.22 peak level (BINAURAL_GAIN_MAX). It is raw stereo and never meets a
 * panner (a panner would smear the two ears into each other).
 *
 * Presets at 4, 6 and 10 Hz on that low carrier; left and right in the menu
 * step the preset, and the right oscillator glides to the new beat over 2 s.
 * Switching the layer on or off is the mixer's 2 s fade; the oscillators stop
 * a moment after the fade out and start again before a fade in.
 * ==========================================================================*/

export const BINAURAL = Object.freeze({
  carrierHz: 174,          // intake CARRIER_HZ.rest
  gainMax: 0.22,           // intake BINAURAL_GAIN_MAX
  lowpassHz: 900, lowpassQ: 0.6,
  glideS: 2,
  stopAfterS: 2.3,         // after the mixer's 2 s fade out
  presets: Object.freeze([
    Object.freeze({ key: '4', beatHz: 4, label: '4 Hz' }),
    Object.freeze({ key: '6', beatHz: 6, label: '6 Hz' }),
    Object.freeze({ key: '10', beatHz: 10, label: '10 Hz' }),
  ]),
  fallback: '6',
});

export function presetOf(key) {
  return BINAURAL.presets.find((p) => p.key === String(key)) || BINAURAL.presets.find((p) => p.key === BINAURAL.fallback);
}
export function stepPreset(key, dir) {
  const list = BINAURAL.presets;
  const i = Math.max(0, list.findIndex((p) => p.key === presetOf(key).key));
  return list[(((i + (dir < 0 ? -1 : 1)) % list.length) + list.length) % list.length];
}
/** The two ear frequencies of a preset: the left on the carrier, the right one beat above. */
export function earsFor(key) {
  const p = presetOf(key);
  return { left: BINAURAL.carrierHz, right: BINAURAL.carrierHz + p.beatHz, beatHz: p.beatHz };
}

/** createBinaural({ ctx, bus, preset? }) -> { setOn(on), setPreset(key), step(dir), tick(dt), preset, stats(), dispose() } */
export function createBinaural({ ctx, bus, preset = BINAURAL.fallback }) {
  let current = presetOf(preset);
  let nodes = null;
  let on = false;
  let stopIn = 0;

  function build() {
    if (nodes) return nodes;
    const ears = earsFor(current.key);
    const oscL = ctx.createOscillator(); oscL.type = 'sine'; oscL.frequency.value = ears.left;
    const oscR = ctx.createOscillator(); oscR.type = 'sine'; oscR.frequency.value = ears.right;
    const gL = ctx.createGain(); gL.gain.value = 0.5;
    const gR = ctx.createGain(); gR.gain.value = 0.5;
    const merger = ctx.createChannelMerger(2);
    oscL.connect(gL); gL.connect(merger, 0, 0);
    oscR.connect(gR); gR.connect(merger, 0, 1);
    const lowpass = ctx.createBiquadFilter();
    lowpass.type = 'lowpass'; lowpass.frequency.value = BINAURAL.lowpassHz; lowpass.Q.value = BINAURAL.lowpassQ;
    const bed = ctx.createGain(); bed.gain.value = BINAURAL.gainMax;
    merger.connect(lowpass); lowpass.connect(bed); bed.connect(bus);
    oscL.start(); oscR.start();
    nodes = { oscL, oscR, gL, gR, merger, lowpass, bed };
    return nodes;
  }
  function teardown() {
    if (!nodes) return;
    for (const k of ['oscL', 'oscR']) { try { nodes[k].stop(); } catch (e) { /* ignore */ } }
    for (const n of Object.values(nodes)) { try { n.disconnect(); } catch (e) { /* ignore */ } }
    nodes = null;
  }

  function setPreset(key) {
    current = presetOf(key);
    if (nodes) {
      const t = ctx.currentTime || 0;
      const p = nodes.oscR.frequency;
      try { p.cancelScheduledValues(t); p.setValueAtTime(p.value, t); p.exponentialRampToValueAtTime(earsFor(current.key).right, t + BINAURAL.glideS); }
      catch (e) { p.value = earsFor(current.key).right; }
    }
    return current;
  }

  return {
    setOn(v) {
      on = !!v;
      if (on) { stopIn = 0; build(); } else if (nodes) stopIn = BINAURAL.stopAfterS;
      return on;
    },
    setPreset,
    step(dir) { return setPreset(stepPreset(current.key, dir).key); },
    tick(dt) {
      if (stopIn > 0) { stopIn -= Math.max(0, Number(dt) || 0); if (stopIn <= 0 && !on) teardown(); }
    },
    get preset() { return current; },
    get running() { return !!nodes; },
    nodes: () => nodes,
    stats: () => ({ on, running: !!nodes, preset: current.key, ...earsFor(current.key) }),
    dispose: teardown,
  };
}
